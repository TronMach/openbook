using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Restoring over a company file SQLite can't open (audit 2026-12-18, R4-1 and R4-2): an encrypted file read without the
/// key is refused, not taken for damage.
/// </summary>
public sealed class RestoreSafetyTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-restore-safety-{Guid.NewGuid():N}");
    private readonly List<ServiceProvider> _services = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var services in _services)
            await services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        TestFolder.Delete(_folder);
    }

    private ServiceProvider Services(string file, string? key = null, string? backups = null)
    {
        var services = new ServiceCollection()
            .AddOpenBookApplication()
            .AddOpenBookInfrastructure($"Data Source={file}", backups ?? Path.Combine(_folder, "backups"), key)
            .AddSingleton<IClock>(new NowClock())
            .AddSingleton<ICurrentUser, TestUser>()
            .AddSingleton<ISecretProtector>(new TestSecrets())
            .AddSingleton<IEmailSender, RecordingEmailSender>()
            .BuildServiceProvider();
        _services.Add(services);
        return services;
    }

    private async Task NewCompanyAsync(string file, string name, string? key = null, string? backups = null)
    {
        var services = Services(file, key, backups);
        await services.MigrateOpenBookDatabaseAsync();
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CompanySetupService>().SetUpAsync(
                new SetUpCompanyCommand(name, BusinessType.SoleProprietorship, "USD", 1, "owner", "correct horse battery"));
        await services.DisposeAsync();
        _services.Remove(services);
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// restore-backup run without the encryption key (an admin who forgot it, or a shell without the service's settings):
    /// the healthy encrypted company file reads as SQLITE_NOTADB, as a damaged one does. It's refused, naming the key, and
    /// nothing changes (it had been kept as "…-unreadable" and replaced by a plain backup).
    /// </summary>
    [SqliteFact]
    public async Task A_restore_without_the_key_doesnt_replace_a_healthy_encrypted_company()
    {
        var plain = Path.Combine(_folder, "plain.db");
        await NewCompanyAsync(plain, "Plain Books");
        string backup;
        {
            var services = Services(plain);
            await using var scope = services.CreateAsyncScope();
            var made = await scope.ServiceProvider.GetRequiredService<IBackupService>().CreateAsync(CancellationToken.None);
            backup = Path.Combine(_folder, "plain-backup.openbook.db");
            File.Move(made.Path, backup);
        }
        SqliteConnection.ClearAllPools();

        var company = Path.Combine(_folder, "company.db");
        await NewCompanyAsync(company, "Encrypted Books", key: "the-right-key-123");
        var before = await File.ReadAllBytesAsync(company);

        // As restore-backup would run it without OpenBook:EncryptionKey.
        var noKey = Services(company);
        await using (var scope = noKey.CreateAsyncScope())
        {
            var error = await Record.ExceptionAsync(() =>
                scope.ServiceProvider.GetRequiredService<IBackupService>().RestoreAsync(backup, "plain-backup.openbook.db", CancellationToken.None));
            SqliteConnection.ClearAllPools();
            var after = await File.ReadAllBytesAsync(company);
            var kept = Directory.GetFiles(Path.Combine(_folder, "backups"), "*-unreadable.openbook.db");
            Assert.Equal("backup.company_file_encrypted", Assert.IsType<DomainException>(error).Code);
            Assert.Contains("OpenBook:EncryptionKey", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, after);
            Assert.Empty(kept);
        }
    }

    /// <summary>A damaged company file with its header gone is still replaced without a key: its tables can be read in it.</summary>
    [SqliteFact]
    public async Task A_damaged_plain_file_without_its_header_is_still_restored_over()
    {
        var company = Path.Combine(_folder, "damaged.db");
        await NewCompanyAsync(company, "Harbor Books");
        string backup;
        {
            var services = Services(company);
            await using var scope = services.CreateAsyncScope();
            backup = (await scope.ServiceProvider.GetRequiredService<IBackupService>().CreateAsync(CancellationToken.None)).Path;
        }
        SqliteConnection.ClearAllPools();
        foreach (var side in new[] { "-wal", "-shm" })
            File.Delete(company + side);
        using (var stream = new FileStream(company, FileMode.Open, FileAccess.ReadWrite))
            stream.Write(Enumerable.Repeat((byte)0x5A, 4096).ToArray());

        await using (var scope = Services(company).CreateAsyncScope())
        {
            var kept = await scope.ServiceProvider.GetRequiredService<IBackupService>().RestoreAsync(backup, "harbor.openbook.db", CancellationToken.None);
            Assert.EndsWith("-unreadable.openbook.db", kept, StringComparison.Ordinal);
        }

        SqliteConnection.ClearAllPools();
        Assert.False(File.Exists(company + ".restoring"));
        var fresh = Services(company);
        await fresh.MigrateOpenBookDatabaseAsync();
        await using var check = fresh.CreateAsyncScope();
        Assert.Equal("Harbor Books", (await check.ServiceProvider.GetRequiredService<ICompanyStore>().GetCompanyAsync(CancellationToken.None))!.Name);
    }

    private sealed class NowClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
