using System.Text;
using Microsoft.Data.Sqlite;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Web.Cli;

/// <summary>
/// <c>OpenBook.Web reset-password [username] [--clear-two-factor] [--restore-admin] [--allow-any-device]</c>: recovery for a forgotten password. Runs against the same
/// company file the web app would use (same configuration and arguments), then exits.
/// Reads the new password from the keyboard without echoing it, or one line per prompt when input is piped.
/// </summary>
public static class ResetPasswordCommand
{
    public const string Name = "reset-password";

    /// <summary>Also turns the user's two-factor sign-in off (lost phone and recovery codes). Not a configuration key.</summary>
    public const string ClearTwoFactor = "--clear-two-factor";

    /// <summary>Also makes them an active admin with no end date, for a company left with none.</summary>
    public const string RestoreAdmin = "--restore-admin";

    /// <summary>Also sets the device rule back to any device, for a company whose admins have no approved passkey left (2026-11-29).</summary>
    public const string AllowAnyDevice = "--allow-any-device";

    /// <summary>The command's own flags, which aren't configuration.</summary>
    public static bool IsFlag(string arg) =>
        string.Equals(arg, ClearTwoFactor, StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, RestoreAdmin, StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, AllowAnyDevice, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        // The username is the first bare word after the command; "--key=value" arguments are configuration.
        var username = args.Skip(1).FirstOrDefault(a => !a.StartsWith('-'));
        var clearTwoFactor = args.Contains(ClearTwoFactor, StringComparer.OrdinalIgnoreCase);
        var restoreAdmin = args.Contains(RestoreAdmin, StringComparer.OrdinalIgnoreCase);
        var allowAnyDevice = args.Contains(AllowAnyDevice, StringComparer.OrdinalIgnoreCase);

        var storage = services.GetRequiredService<OpenBookStorage>();
        Console.WriteLine("OpenBook password reset");
        var dataSource = storage.Provider == DatabaseProvider.Sqlite ? Path.GetFullPath(new SqliteConnectionStringBuilder(storage.ConnectionString).DataSource) : null;
        Console.WriteLine(dataSource is null ? "Company database: PostgreSQL" : $"Company file: {dataSource}");

        // Don't let a typo in the path or working folder silently create a new, empty company file.
        if (dataSource is not null && !File.Exists(dataSource))
        {
            Console.Error.WriteLine("No company file there. Run this from the folder you start OpenBook from, or pass --ConnectionStrings:OpenBook=\"Data Source=<path>\".");
            return 1;
        }

        try
        {
            await services.MigrateOpenBookDatabaseAsync();

            var password = ReadSecret("New password: ");
            if (ReadSecret("Confirm new password: ") != password)
            {
                Console.Error.WriteLine("The passwords don't match. Nothing was changed.");
                return 1;
            }

            await using var scope = services.CreateAsyncScope();
            var actor = $"console:{Environment.UserName}";
            var reset = await scope.ServiceProvider.GetRequiredService<AuthService>()
                .ResetPasswordAsync(username, password, actor, clearTwoFactor, restoreAdmin: restoreAdmin);

            Console.WriteLine($"Password reset for '{reset}'. Any signed-in sessions have been signed out.");
            if (allowAnyDevice)
                Console.WriteLine(await scope.ServiceProvider.GetRequiredService<TrustedDeviceService>().AllowAnyDeviceAsync(actor)
                    ? "Any device may sign in again. Choose where approved devices are needed in Settings → Sign-in once you're in."
                    : "Any device could already sign in.");
            if (restoreAdmin)
                Console.WriteLine("They're an active admin now.");
            if (clearTwoFactor)
                Console.WriteLine("Two-factor sign-in is off for them; they can set it up again after signing in.");
            return 0;
        }
        catch (DomainException ex)
        {
            Console.Error.WriteLine($"{ex.Message} Nothing was changed.");
            return 1;
        }
    }

    internal static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
        {
            var line = Console.ReadLine() ?? string.Empty;
            Console.WriteLine();
            return line;
        }

        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (secret.Length > 0)
                {
                    secret.Length--;
                    Console.Write("\b \b");
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                secret.Append(key.KeyChar);
                Console.Write('*');
            }
        }

        Console.WriteLine();
        return secret.ToString();
    }
}
