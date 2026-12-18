using Microsoft.Data.Sqlite;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Web.Cli;

/// <summary>
/// <c>OpenBook.Web restore-backup &lt;file&gt;</c>: restores a backup too large to upload on the Backup page, with OpenBook
/// stopped. The same checks and safety copy as the page, because it's the same service; SQLite only, like the page.
/// </summary>
public static class RestoreBackupCommand
{
    public const string Name = "restore-backup";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        // The file is the first bare word after the command; "--key=value" arguments are configuration.
        var file = args.Skip(1).FirstOrDefault(a => !a.StartsWith('-'));
        if (file is null)
        {
            Console.Error.WriteLine("Say which backup: restore-backup <file>. Stop OpenBook first.");
            return 2;
        }

        // .NET reads "/name value" as a setting, so "/backups/x.db --ConnectionStrings:…=…" loses the
        // setting after it and the restore would go into the default company file. Options come first.
        var at = Array.IndexOf(args, file);
        if (file.StartsWith('/') && at + 1 < args.Length)
        {
            Console.Error.WriteLine("Put the options before the backup file: restore-backup --option=value … " + file + ". Nothing was changed.");
            return 2;
        }

        if (!File.Exists(file))
        {
            Console.Error.WriteLine($"There's no file {file}.");
            return 1;
        }

        if (services.GetRequiredService<OpenBookStorage>().Provider != DatabaseProvider.Sqlite)
        {
            Console.Error.WriteLine("This company is in PostgreSQL: restore it with pg_restore.");
            return 1;
        }

        await using var scope = services.CreateAsyncScope();
        try
        {
            var safety = await scope.ServiceProvider.GetRequiredService<IBackupService>().RestoreAsync(Path.GetFullPath(file), Path.GetFileName(file), CancellationToken.None);
            var company = Path.GetFullPath(new SqliteConnectionStringBuilder(services.GetRequiredService<OpenBookStorage>().ConnectionString).DataSource);
            Console.WriteLine($"Restored {Path.GetFileName(file)} into the company file {company}. The data it replaced is saved at {safety}.");
            return 0;
        }
        catch (DomainException ex)
        {
            // Only a restore stopped halfway over a damaged file says itself what's where.
            Console.Error.WriteLine(ex.Code == "backup.restore_incomplete" ? ex.Message : $"Nothing was changed: {ex.Message}");
            return 1;
        }
    }
}
