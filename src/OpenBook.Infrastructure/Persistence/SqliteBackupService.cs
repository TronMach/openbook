using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;

namespace OpenBook.Infrastructure.Persistence;

/// <summary>Where the company file lives and where safety copies go.</summary>
/// <param name="ConnectionString">Includes the encryption key (as Password) when the file is encrypted.</param>
/// <param name="Encrypted">The company file is encrypted with SQLCipher; backups and safety copies are encrypted with the same key.</param>
/// <param name="RestoreHint">How to put a backup back when OpenBook can't start, up to the file's name: the host knows its own command.</param>
public sealed record OpenBookStorage(string ConnectionString, string BackupDirectory, bool Encrypted = false, DatabaseProvider Provider = DatabaseProvider.Sqlite,
    string RestoreHint = OpenBookStorage.PlainRestoreHint)
{
    public const string PlainRestoreHint = "with OpenBook stopped, run: restore-backup";

    /// <summary>Where "save to folder" email delivery writes messages: a "mail" folder beside the backups folder.</summary>
    public string MailDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(BackupDirectory)) ?? ".", "mail");
}

/// <summary>PostgreSQL has its own tools for this (pg_dump, point-in-time recovery), which do it better than an app can.</summary>
internal sealed class UnsupportedBackupService : IBackupService
{
    public bool Supported => false;

    private static DomainException NotHere() => new(
        "backup.not_supported",
        "This company is in PostgreSQL. Back it up with pg_dump (or your server's backups) and restore with pg_restore.");

    public Task<BackupFile> CreateAsync(CancellationToken ct) => throw NotHere();

    public Task<string> RestoreAsync(string backupPath, string originalFileName, CancellationToken ct) => throw NotHere();
}

/// <summary>
/// Backups are SQLite files made with SQLite's online backup API, so they're consistent while the app is
/// running and open in any SQLite tool (SQLCipher-aware, with the key, when the company file is encrypted).
/// Restore validates the file, keeps a safety copy of the current data, then copies the backup over the
/// live database in place. An encrypted company restores only backups encrypted with the same key.
/// </summary>
internal sealed class SqliteBackupService(
    OpenBookStorage storage,
    DbContextOptions<OpenBookDbContext> dbOptions,
    IClock clock,
    ICurrentUser user) : IBackupService
{
    public async Task<BackupFile> CreateAsync(CancellationToken ct)
    {
        string companyName;
        await using (var db = new OpenBookDbContext(dbOptions))
            companyName = (await db.Companies.AsNoTracking().SingleOrDefaultAsync(ct))?.Name ?? "openbook";

        var path = Path.Combine(Path.GetTempPath(), $"openbook-backup-{Guid.NewGuid():N}.db");
        try
        {
            await CopyAsync(storage.ConnectionString, FileConnectionString(path, readOnly: false), ct);
        }
        catch (Exception ex) when (ex is DbException or IOException)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
            throw new DomainException("backup.failed", $"The backup couldn't be made: {ex.Message}");
        }

        return new BackupFile(path, $"{Slug(companyName)}-{clock.UtcNow:yyyyMMdd-HHmmss}.openbook.db");
    }

    public async Task CheckAsync(string backupPath, CancellationToken ct)
    {
        IReadOnlySet<string> known;
        await using (var context = new OpenBookDbContext(dbOptions))
            known = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        try
        {
            await ValidateAsync(FileConnectionString(backupPath, readOnly: true), known, storage.Encrypted, ct);
        }
        finally
        {
            // The caller deletes the file next; a pooled connection would hold it open.
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// The backup is brought up to date and checked as a copy, and only then replaces the live file, so a migration that
    /// fails (or a closed browser) leaves the books as they were.
    /// </summary>
    public async Task<string> RestoreAsync(string backupPath, string originalFileName, CancellationToken ct)
    {
        var backup = FileConnectionString(backupPath, readOnly: true);
        IReadOnlySet<string> known;
        await using (var context = new OpenBookDbContext(dbOptions))
        {
            known = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            await ValidateAsync(backup, known, storage.Encrypted, ct);
        }

        Directory.CreateDirectory(storage.BackupDirectory);
        var work = Path.Combine(storage.BackupDirectory, $"restoring-{Guid.NewGuid():N}.db");
        var workConnection = FileConnectionString(work, readOnly: false);
        try
        {
            await CopyAsync(backup, workConnection, ct);
            await using (var migrating = new OpenBookDbContext(new DbContextOptionsBuilder<OpenBookDbContext>().UseSqlite(workConnection).Options))
                await migrating.Database.MigrateAsync(ct);
            await ValidateAsync(workConnection, known, storage.Encrypted, ct);

            var safetyCopy = Path.Combine(storage.BackupDirectory, $"pre-restore-{clock.UtcNow:yyyyMMdd-HHmmss-fff}.openbook.db");
            string? unreadable = null;
            try
            {
                await CopyAsync(storage.ConnectionString, FileConnectionString(safetyCopy, readOnly: false), ct);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase && LiveFile(storage.ConnectionString) is { } live)
            {
                SqliteConnection.ClearAllPools();
                File.Delete(safetyCopy);
                // Without the key an encrypted company file can't be told from a damaged one by SQLite: it's replaced only
                // when it plainly isn't encrypted.
                if (ex.SqliteErrorCode == SqliteNotADatabase && !storage.Encrypted && !LooksUnencrypted(live))
                {
                    throw new DomainException("backup.company_file_encrypted",
                        $"The company file {live} can't be read without a key: it looks encrypted. Give OpenBook:EncryptionKey, as OpenBook itself has it, and run the restore again.");
                }

                // The company file itself is damaged (the reason for restoring, often), so it can't be copied the usual way:
                // it's kept byte for byte instead, and the backup goes into a new file in its place.
                safetyCopy = Path.Combine(storage.BackupDirectory, $"pre-restore-{clock.UtcNow:yyyyMMdd-HHmmss-fff}-unreadable.openbook.db");
                KeepCopy(live, safetyCopy);
                unreadable = live;
            }
            catch (Exception ex) when (ex is DbException or IOException)
            {
                // A full disk: half a copy is no use, and it's taking the room.
                SqliteConnection.ClearAllPools();
                File.Delete(safetyCopy);
                throw;
            }

            // From here it finishes even if the browser goes away.
            if (unreadable is null)
                await CopyAsync(workConnection, storage.ConnectionString, CancellationToken.None);
            else
                await ReplaceAsync(unreadable, safetyCopy, workConnection);
            SqliteConnection.ClearAllPools();
            // The books are whole and up to date now, whatever an update that didn't finish had left.
            if (LiveFile(storage.ConnectionString) is { } restored)
                UpdateMarker.Delete(restored);

            await using var db = new OpenBookDbContext(dbOptions);
            var company = await db.Companies.AsNoTracking().SingleAsync(CancellationToken.None);

            // Everyone starts again on the restored books, and a session ended after the backup was taken stays ended.
            foreach (var session in await db.UserSessions.Where(s => s.EndedAt == null).ToListAsync(CancellationToken.None))
                session.End(clock.UtcNow);
            db.AuditRecords.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Restored, "company", company.Id, null,
                JsonSerializer.Serialize(new { Backup = Path.GetFileName(originalFileName), SafetyCopy = Path.GetFileName(safetyCopy) })));
            await db.SaveChangesAsync(CancellationToken.None);
            return safetyCopy;
        }
        catch (Exception ex) when (ex is DbException or IOException or InvalidOperationException)
        {
            throw new DomainException("backup.restore_failed", $"The backup couldn't be restored: {ex.Message} Your books are as they were before.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { work, work + "-wal", work + "-shm" })
                File.Delete(file);
        }
    }

    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private static readonly string[] Companions = ["-journal", "-wal", "-shm"];

    /// <summary>
    /// Copies a company file that can't be opened, with the journal or write-ahead log that belongs to it, to
    /// <paramref name="keptAs"/>, byte for byte. Nothing has it open: OpenBook is stopped, or couldn't open it either. A
    /// copy that doesn't finish (a full disk) is deleted.
    /// </summary>
    private static void KeepCopy(string live, string keptAs)
    {
        try
        {
            File.Copy(live, keptAs);
            foreach (var companion in new[] { "-journal", "-wal" })
            {
                if (File.Exists(live + companion))
                    File.Copy(live + companion, keptAs + companion);
            }
        }
        catch (IOException)
        {
            foreach (var file in new[] { keptAs, keptAs + "-journal", keptAs + "-wal" })
                File.Delete(file);
            throw;
        }
    }

    /// <summary>
    /// Puts the restored books in place of a company file that can't be opened (kept at <paramref name="keptAs"/>): written
    /// whole to a file beside it first, which then takes its place, so a copy that fails (a full disk) leaves the damaged
    /// file where it was, and the kept copy is deleted again.
    /// </summary>
    private async Task ReplaceAsync(string live, string keptAs, string workConnection)
    {
        var next = live + ".restoring";
        var touched = false;
        try
        {
            foreach (var file in Companions.Select(c => next + c).Prepend(next))
                File.Delete(file);
            await CopyAsync(workConnection, FileConnectionString(next, readOnly: false), CancellationToken.None);
            SqliteConnection.ClearAllPools();
            // The old file's journal or log would be played into the new one.
            touched = true;
            foreach (var companion in Companions)
                File.Delete(live + companion);
            File.Move(next, live, overwrite: true);
        }
        catch (Exception ex) when (ex is DbException or IOException)
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in Companions.Select(c => next + c).Prepend(next))
                File.Delete(file);
            // Not even its log touched: the damaged file is as it was, and its copy only takes room.
            if (!touched)
            {
                foreach (var file in new[] { keptAs, keptAs + "-journal", keptAs + "-wal" })
                    File.Delete(file);
                throw;
            }

            throw new DomainException("backup.restore_incomplete",
                $"The backup couldn't be put in place of the damaged company file: {ex.Message} The damaged file, as it was, is kept at {keptAs}.");
        }
    }

    /// <summary>
    /// Whether a company file SQLite can't open without a key is plainly not encrypted: its header is SQLite's, or the
    /// tables' definitions can be read in it (an encrypted file holds no readable text). A damaged plain file keeps one or
    /// the other; an encrypted one has neither.
    /// </summary>
    internal static bool LooksUnencrypted(string file)
    {
        ReadOnlySpan<byte> header = "SQLite format 3\0"u8;
        ReadOnlySpan<byte> table = "CREATE TABLE"u8;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[1024 * 1024 + table.Length];
        var held = 0;
        for (long read = 0; read < 256L * 1024 * 1024;)
        {
            var got = stream.Read(buffer, held, buffer.Length - held);
            if (got == 0)
                return false;
            if (read == 0 && held + got >= header.Length && buffer.AsSpan(0, header.Length).SequenceEqual(header))
                return true;
            var span = buffer.AsSpan(0, held + got);
            if (span.IndexOf(table) >= 0)
                return true;
            read += got;
            // The last few bytes go round again, so a definition across two reads is still found.
            held = Math.Min(table.Length - 1, span.Length);
            span[^held..].CopyTo(buffer);
        }

        return false;
    }

    private const int PreUpgradeCopiesKept = 3;

    /// <summary>What a start is about to update: the company file, and the copy made of it before the update began.</summary>
    /// <param name="Copy">Null when the copy isn't there any more, or was never needed (<paramref name="HasCompany"/> false).</param>
    /// <param name="HasCompany">False for a new file, or one whose company isn't set up yet: nothing in it to lose.</param>
    internal sealed record Update(string File, string? Copy, bool HasCompany);

    /// <summary>
    /// Before migrating a company file at start: a lock row left by an upgrade that was killed would hang every later start,
    /// and only one OpenBook runs on a SQLite file, so it can only be stale; and a <c>pre-upgrade-</c> copy beside the other
    /// backups, with an <see cref="UpdateMarker"/> naming it, so an update that's cut short or fails can be undone. An update
    /// already marked as unfinished keeps its copy: another would be of a half-updated file, and push the good one out.
    /// </summary>
    /// <returns>Null for a database in memory.</returns>
    internal static async Task<Update?> PrepareToMigrateAsync(OpenBookDbContext db, OpenBookStorage storage, CancellationToken ct)
    {
        var connection = new SqliteConnectionStringBuilder(storage.ConnectionString);
        if (string.IsNullOrEmpty(connection.DataSource) || connection.Mode == SqliteOpenMode.Memory || connection.DataSource == ":memory:")
            return null;
        var file = Path.GetFullPath(connection.DataSource);
        if (!File.Exists(file))
            return new Update(file, null, HasCompany: false);

        bool hasCompany;
        List<string> applied;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var open = (SqliteConnection)db.Database.GetDbConnection();
            var tables = await ListAsync(open, "SELECT name FROM sqlite_master WHERE type = 'table';", ct);
            if (tables.Contains("__EFMigrationsLock"))
            {
                await using var clear = open.CreateCommand();
                clear.CommandText = """DELETE FROM "__EFMigrationsLock";""";
                await clear.ExecuteNonQueryAsync(ct);
            }

            applied = tables.Contains("__EFMigrationsHistory") ? await ListAsync(open, """SELECT "MigrationId" FROM "__EFMigrationsHistory";""", ct) : [];
            hasCompany = tables.Contains("Companies") && await ScalarAsync<long>(open, """SELECT COUNT(*) FROM "Companies";""", ct) > 0;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        var newest = db.Database.GetMigrations().Max(StringComparer.Ordinal)!;
        if (UpdateMarker.Read(file) is { } marker && marker.Unfinished(applied))
        {
            // This version may be a newer one than the one that was cut short.
            if (marker.To != newest)
                (marker with { To = newest }).Write(file);
            var kept = Path.Combine(storage.BackupDirectory, marker.Copy);
            return new Update(file, marker.Copy.Length > 0 && File.Exists(kept) ? kept : null, HasCompany: true);
        }

        if (!hasCompany)
            return new Update(file, null, HasCompany: false);

        Directory.CreateDirectory(storage.BackupDirectory);

        // Half a copy left by a start that was stopped or ran out of room: never a backup, and it takes the room.
        foreach (var stale in Directory.GetFiles(storage.BackupDirectory, "pre-upgrade-*" + PartSuffix + "*"))
            File.Delete(stale);

        // Made under another name and renamed when whole, so a file called pre-upgrade-… is always a complete copy.
        var copy = Path.Combine(storage.BackupDirectory, $"pre-upgrade-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.openbook.db");
        var part = copy + PartSuffix;
        try
        {
            await CopyAsync(storage.ConnectionString, FileConnectionString(part, readOnly: false, connection.Password), ct);
            File.Move(part, copy, overwrite: true);
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            SqliteConnection.ClearAllPools();
            foreach (var made in new[] { part, part + "-journal", part + "-wal", part + "-shm" })
                File.Delete(made);

            // A damaged company file is said as such by the caller.
            if (ex is SqliteException { SqliteErrorCode: SqliteCorrupt or SqliteNotADatabase })
                throw;
            var size = File.Exists(connection.DataSource) ? new FileInfo(connection.DataSource).Length : 0;
            throw new DomainException("company.pre_upgrade_copy_failed", StorageErrors.IsDiskFull(ex)
                ? $"This version of OpenBook needs to update the company file, and it first makes a copy of it in {storage.BackupDirectory}, but there isn't room on that disk (the copy needs about {Megabytes(size)} MB). So it hasn't updated it, and the company file hasn't been changed. Free up space there and start OpenBook again."
                : $"This version of OpenBook needs to update the company file, and it first makes a copy of it in {storage.BackupDirectory}, but the copy couldn't be made: {ex.Message} So it hasn't updated it, and the company file hasn't been changed.");
        }

        ct.ThrowIfCancellationRequested();
        new UpdateMarker(Path.GetFileName(copy), applied.Max(StringComparer.Ordinal) ?? "", newest).Write(file);
        return new Update(file, copy, HasCompany: true);
    }

    /// <summary>
    /// After an update that finished: the marker goes, and older pre-upgrade copies, the newest few and the one just made
    /// kept. (One with a later name was made while the computer's clock was ahead, so it counts as older.)
    /// </summary>
    /// <returns>False when the marker couldn't be deleted.</returns>
    internal static bool FinishUpdate(Update update, OpenBookStorage storage)
    {
        var deleted = UpdateMarker.Delete(update.File);
        if (update.Copy is not null)
        {
            var own = Path.GetFileName(update.Copy);
            foreach (var old in Directory.GetFiles(storage.BackupDirectory, "pre-upgrade-*.openbook.db")
                .OrderByDescending(f => string.CompareOrdinal(Path.GetFileName(f), own) <= 0).ThenByDescending(f => f, StringComparer.Ordinal).Skip(PreUpgradeCopiesKept))
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use or protected: only an old copy too many. The next update tries again.
                }
            }
        }

        return deleted;
    }

    /// <summary>What to do when the update of <paramref name="update"/> failed, now or because an earlier one was cut short.</summary>
    internal static DomainException UpdateFailed(Update update, OpenBookStorage storage, string why)
    {
        if (!update.HasCompany)
        {
            return new DomainException("company.not_finished",
                $"OpenBook couldn't finish making the company file {update.File}: {why} No company is set up in it, so nothing is lost: delete or rename that file and start OpenBook again.");
        }

        var goBack = update.Copy is { } copy
            ? $"put back the copy OpenBook made before the update ({Path.GetFileName(copy)}): {storage.RestoreHint} \"{copy}\" (if that's refused, use your newest backup from before the update)"
            : $"put back your newest backup, since the copy OpenBook made before the update isn't in {storage.BackupDirectory} any more: {storage.RestoreHint} <the backup file>";
        return new DomainException("company.update_unfinished",
            $"OpenBook couldn't finish updating the company file {update.File}: {why} It keeps the copy from before the update, and doesn't open the file half updated. "
            + $"Start OpenBook again. If it says this again, {goBack}");
    }

    private const string PartSuffix = ".part";

    private static long Megabytes(long bytes) => Math.Max(1, (bytes + (1 << 20) - 1) >> 20);

    /// <summary>The company file's path, or null when it's in memory (tests) or not there.</summary>
    private static string? LiveFile(string connectionString)
    {
        var connection = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(connection.DataSource) || connection.Mode == SqliteOpenMode.Memory || connection.DataSource == ":memory:"
            || connection.DataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(connection.DataSource) ? Path.GetFullPath(connection.DataSource) : null;
    }

    /// <summary>
    /// Refuses a company file that isn't a whole, trustworthy OpenBook company: damaged, from a newer version (a migration
    /// not in <paramref name="knownMigrations"/>), its ledger triggers removed, without a company, with broken references,
    /// or with entries that are unsealed or don't balance. Used by restore and by the move to PostgreSQL.
    /// </summary>
    internal static async Task ValidateAsync(string backupConnectionString, IReadOnlySet<string> knownMigrations, bool encrypted, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(backupConnectionString);
        try
        {
            await connection.OpenAsync(ct);

            if (await ScalarAsync<string>(connection, "PRAGMA integrity_check;", ct) != "ok")
                throw Invalid("backup.integrity", "The backup file is damaged.");

            var tables = await ListAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'table';", ct);
            if (!tables.Contains("__EFMigrationsHistory") || !tables.Contains("Companies"))
                throw Invalid("backup.invalid_file", "This file is not an OpenBook backup.");

            var applied = await ListAsync(connection, """SELECT "MigrationId" FROM "__EFMigrationsHistory";""", ct);
            if (applied.Any(m => !knownMigrations.Contains(m)))
                throw Invalid("backup.newer_version", "This backup was made by a newer version of OpenBook. Update OpenBook first.");

            var triggers = await ListAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'trigger';", ct);
            if (SqliteLedgerTriggers.Names.Any(n => !triggers.Contains(n) && (!SqliteLedgerTriggers.AddedBy.TryGetValue(n, out var migration) || applied.Contains(migration))))
                throw Invalid("backup.missing_safeguards", "This backup's ledger safeguards were removed, so its data can't be trusted.");

            if (await ScalarAsync<long>(connection, """SELECT COUNT(*) FROM "Companies";""", ct) != 1)
                throw Invalid("backup.no_company", "This backup doesn't contain a set-up company.");

            if ((await ListAsync(connection, "PRAGMA foreign_key_check;", ct)).Count > 0)
                throw Invalid("backup.integrity", "The backup has broken references between records.");

            const string unbalanced = """
                SELECT COUNT(*) FROM "JournalEntries" e
                WHERE e."IsSealed" = 0
                   OR (SELECT COALESCE(SUM(l."AmountMinor"), 0) FROM "JournalLines" l WHERE l."JournalEntryId" = e."Id") <> 0;
                """;
            if (await ScalarAsync<long>(connection, unbalanced, ct) != 0)
                throw Invalid("backup.ledger_corrupt", "The backup contains journal entries that don't balance.");
        }
        catch (SqliteException)
        {
            throw encrypted
                ? Invalid("backup.invalid_file", "This file can't be read: it's not an OpenBook backup, or it's encrypted with a different key (or not at all).")
                : Invalid("backup.invalid_file", "This file is not an OpenBook backup.");
        }
    }

    private static async Task CopyAsync(string sourceConnectionString, string destinationConnectionString, CancellationToken ct)
    {
        await using var source = new SqliteConnection(sourceConnectionString);
        await using var destination = new SqliteConnection(destinationConnectionString);
        await source.OpenAsync(ct);
        await destination.OpenAsync(ct);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                source.BackupDatabase(destination);
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < CopyAttempts)
            {
                // Someone is saving: it's over in a moment.
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    private const int CopyAttempts = 4;

    // No pooling, so the file handle is released as soon as the connection closes. Same key as the company file.
    private string FileConnectionString(string path, bool readOnly) =>
        FileConnectionString(path, readOnly, new SqliteConnectionStringBuilder(storage.ConnectionString).Password);

    private static string FileConnectionString(string path, bool readOnly, string password) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
        Password = password,
    }.ToString();

    private static async Task<T?> ScalarAsync<T>(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T?)await command.ExecuteScalarAsync(ct);
    }

    private static async Task<List<string>> ListAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var values = new List<string>();
        while (await reader.ReadAsync(ct))
            values.Add(reader.IsDBNull(0) ? string.Empty : reader.GetValue(0).ToString() ?? string.Empty);
        return values;
    }

    private static DomainException Invalid(string code, string message) => new(code, message);

    private static string Slug(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        return slug.Length == 0 ? "openbook" : slug;
    }
}
