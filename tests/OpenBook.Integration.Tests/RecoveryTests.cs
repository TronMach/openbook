using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Diagnostics;

namespace OpenBook.Integration.Tests;

/// <summary>
/// When the company file is damaged, newer than this version, or the disk is full: OpenBook stops with a message that
/// says what to do, changes nothing, and the restore can still put a backup back over a file SQLite can't open.
/// </summary>
public sealed class RecoveryTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-recovery-{Guid.NewGuid():N}");
    private readonly List<ServiceProvider> _services = [];

    private string Company => Path.Combine(_folder, "company.db");
    private string Backups => Path.Combine(_folder, "backups");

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

    [SqliteFact]
    public async Task A_damaged_company_file_stops_startup_with_what_to_do_and_is_left_as_it_was()
    {
        await NewCompanyAsync();
        SqliteConnection.ClearAllPools();
        Damage(Company, header: true);
        var before = await File.ReadAllBytesAsync(Company);

        var error = await Assert.ThrowsAsync<DomainException>(() => Services().MigrateOpenBookDatabaseAsync());

        Assert.Equal("company.file_damaged", error.Code);
        Assert.Contains("restore-backup", error.Message, StringComparison.Ordinal);
        Assert.Contains(Company, error.Message, StringComparison.Ordinal);
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, await File.ReadAllBytesAsync(Company));
    }

    [SqliteTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_backup_restores_over_a_company_file_that_wont_open_and_the_damaged_file_is_kept(bool header)
    {
        await NewCompanyAsync();
        var backup = await InScope(Services(), sp => sp.GetRequiredService<IBackupService>().CreateAsync(CancellationToken.None));
        SqliteConnection.ClearAllPools();
        Damage(Company, header);

        var kept = await InScope(Services(), sp => sp.GetRequiredService<IBackupService>().RestoreAsync(backup.Path, backup.FileName, CancellationToken.None));

        Assert.EndsWith("-unreadable.openbook.db", kept, StringComparison.Ordinal);
        Assert.True(File.Exists(kept));
        SqliteConnection.ClearAllPools();
        var fresh = Services();
        await fresh.MigrateOpenBookDatabaseAsync();
        Assert.Equal("Harbor Books", (await InScope(fresh, sp => sp.GetRequiredService<ICompanyStore>().GetCompanyAsync(CancellationToken.None)))!.Name);
    }

    [SqliteFact]
    public async Task Books_from_a_newer_version_are_not_opened()
    {
        await NewCompanyAsync();
        await using (var connection = new SqliteConnection($"Data Source={Company}"))
        {
            await connection.OpenAsync();
            await using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO \"__EFMigrationsHistory\" VALUES ('29991231000000_FromTheFuture', '10.0.0')";
            await insert.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var error = await Assert.ThrowsAsync<DomainException>(() => Services().MigrateOpenBookDatabaseAsync());

        Assert.Equal("company.newer_version", error.Code);
        Assert.Contains("29991231000000_FromTheFuture", error.Message, StringComparison.Ordinal);
    }

    [SqliteFact]
    public async Task An_update_leaves_no_half_made_copy_behind()
    {
        await NewCompanyAsync();
        Directory.CreateDirectory(Backups);
        var stale = Path.Combine(Backups, "pre-upgrade-20260101-000000.openbook.db.part");
        await File.WriteAllTextAsync(stale, "left by a copy that didn't finish");
        await using (var connection = new SqliteConnection($"Data Source={Company}"))
        {
            // One migration short, so the next start updates the file and copies it first.
            await connection.OpenAsync();
            await using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = (SELECT MAX(\"MigrationId\") FROM \"__EFMigrationsHistory\")";
            await delete.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        try
        {
            await Services().MigrateOpenBookDatabaseAsync();
        }
        catch (Exception ex) when (ex is DbException or DomainException)
        {
            // Re-running the newest migration can clash with what it already made; the copy is what this test is about.
        }

        Assert.False(File.Exists(stale));
        Assert.Empty(Directory.EnumerateFiles(Backups, "*.part"));
        Assert.Single(Directory.EnumerateFiles(Backups, "pre-upgrade-*.openbook.db"));
    }

    [Fact]
    public void A_full_disk_is_recognised_from_SQLite_and_from_the_file_system()
    {
        Assert.True(StorageErrors.IsDiskFull(new SqliteException("database or disk is full", 13)));
        Assert.True(StorageErrors.IsDiskFull(new InvalidOperationException("save failed", new IOException("no room", unchecked((int)0x80070070)))));
        Assert.False(StorageErrors.IsDiskFull(new SqliteException("database is locked", 5)));
        Assert.False(StorageErrors.IsDiskFull(new IOException("in use")));
        Assert.False(StorageErrors.IsDiskFull(null));
    }

    [Fact]
    public void Disk_space_wants_a_gigabyte_or_twice_the_company_file_and_names_each_disk_once()
    {
        Assert.Equal(DiskSpace.Gigabyte, DiskSpace.Needed(10 * 1024 * 1024));
        Assert.Equal(6 * DiskSpace.Gigabyte, DiskSpace.Needed(3 * DiskSpace.Gigabyte));

        var lines = DiskSpace.ShortOfSpace(
            [("company file", "/data", "/data", 200L * 1024 * 1024), ("backups", "/data/backups", "/data", 200L * 1024 * 1024),
             ("other", "/mnt/big", "/mnt/big", 5 * DiskSpace.Gigabyte), ("share", @"\\server\books", null, null)],
            DiskSpace.Gigabyte);

        Assert.Equal("200 MB free on the disk with the company file (/data), and OpenBook wants at least 1024 MB", Assert.Single(lines));
    }

    [Fact]
    public void A_disk_space_warning_alerts_at_once()
    {
        var alerts = new AdminAlerts(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenBook:Alerts:To"] = "admin@harbor.test" }).Build());
        new JobStatus(alerts).Record("Disk space", DateTimeOffset.UtcNow, TimeSpan.Zero, "The disk is nearly full");
        Assert.Equal(1, alerts.Pending);
    }

    private async Task NewCompanyAsync()
    {
        var services = Services();
        await services.MigrateOpenBookDatabaseAsync();
        await InScope(services, sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Harbor Books", BusinessType.SoleProprietorship, "USD", 1, "owner", "correct horse battery")));
        await services.DisposeAsync();
        _services.Remove(services);
    }

    /// <summary>Garbage over the header (SQLite: "not a database"), or half the file cut off ("malformed").</summary>
    private static void Damage(string file, bool header)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite);
        if (header)
            stream.Write(Enumerable.Repeat((byte)0x5A, 100).ToArray());
        else
            stream.SetLength(stream.Length / 2);
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection()
            .AddOpenBookApplication()
            .AddOpenBookInfrastructure($"Data Source={Company}", Backups)
            .AddSingleton<IClock>(new NowClock())
            .AddSingleton<ICurrentUser, TestUser>()
            .AddSingleton<ISecretProtector>(new TestSecrets())
            .AddSingleton<IEmailSender, RecordingEmailSender>()
            .BuildServiceProvider();
        _services.Add(services);
        return services;
    }

    private static async Task<T> InScope<T>(ServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private sealed class NowClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
