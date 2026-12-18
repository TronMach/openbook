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
/// key is refused, not taken for damage; a damaged one is replaced only once the restored books are whole beside it.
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

    /// <summary>A small disk of its own (OPENBOOK_TEST_TINY_DISK, such as a 64 MB tmpfs), so a full disk can be made for real; skipped without it.</summary>
    private static string? Tiny() => Environment.GetEnvironmentVariable("OPENBOOK_TEST_TINY_DISK") is { Length: > 0 } t && Directory.Exists(t)
        ? Directory.CreateDirectory(Path.Combine(t, Guid.NewGuid().ToString("N"))).FullName : null;

    private static void Fill(string folder, long leave)
    {
        var free = new DriveInfo(folder).AvailableFreeSpace;
        var size = free - leave;
        if (size <= 0)
            return;
        using var filler = new FileStream(Path.Combine(folder, "filler.bin"), FileMode.Create);
        var chunk = new byte[64 * 1024];
        for (long written = 0; written < size; written += chunk.Length)
            filler.Write(chunk, 0, (int)Math.Min(chunk.Length, size - written));
    }

    /// <summary>
    /// restore-backup over a damaged company file on a disk with room for the work copy and the kept copy, but not for
    /// the restored file. The restored books are written beside the damaged file first, so it stays in its place when
    /// that runs out of room, and "Your books are as they were before" is true (the damaged file had been deleted first,
    /// leaving an empty file the next start took for a new install).
    /// </summary>
    [SqliteFact]
    public async Task A_restore_over_a_damaged_file_that_runs_out_of_room_leaves_the_company_file_as_it_was()
    {
        if (Tiny() is not { } dir)
            return;
        var company = Path.Combine(dir, "company.db");
        var backups = Path.Combine(dir, "backups");
        await NewCompanyAsync(company, "Harbor Books", backups: backups);
        string backup;
        {
            var services = Services(company, backups: backups);
            await using var scope = services.CreateAsyncScope();
            var made = await scope.ServiceProvider.GetRequiredService<IBackupService>().CreateAsync(CancellationToken.None);
            backup = Path.Combine(_folder, "harbor.openbook.db");
            File.Move(made.Path, backup);
        }
        SqliteConnection.ClearAllPools();
        foreach (var side in new[] { "-wal", "-shm" })
            File.Delete(company + side);
        using (var stream = new FileStream(company, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Write(Enumerable.Repeat((byte)0x5A, 100).ToArray());
            stream.SetLength(64 * 1024);
        }
        var before = await File.ReadAllBytesAsync(company);
        var b = new FileInfo(backup).Length;
        Fill(dir, b + before.Length + b / 2);

        var error = await Record.ExceptionAsync(async () =>
        {
            await using var scope = Services(company, backups: backups).CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IBackupService>().RestoreAsync(backup, "harbor.openbook.db", CancellationToken.None);
        });
        SqliteConnection.ClearAllPools();
        File.Delete(Path.Combine(dir, "filler.bin"));
        var now = File.Exists(company) ? await File.ReadAllBytesAsync(company) : null;
        Assert.Equal("backup.restore_failed", Assert.IsType<DomainException>(error).Code);
        Assert.Contains("as they were before", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, now);
        Assert.Empty(Directory.GetFiles(dir, "*.restoring*"));
        Assert.Empty(Directory.GetFiles(backups, "*-unreadable*"));
    }

    private sealed class NowClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
