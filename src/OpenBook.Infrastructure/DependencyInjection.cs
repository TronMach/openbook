using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OpenBook.Application;
using OpenBook.Application.Banking;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Infrastructure.Forms;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Infrastructure.Security;

namespace OpenBook.Infrastructure;

/// <summary>Which database holds the company. SQLite is one file (optionally encrypted); PostgreSQL is for servers and several users.</summary>
public enum DatabaseProvider
{
    Sqlite,
    Postgres,
}

public static class DatabaseProviders
{
    /// <summary>PostgreSQL migrations live in their own assembly; the host must reference it.</summary>
    public const string PostgresMigrationsAssembly = "OpenBook.Infrastructure.Postgres";

    /// <summary>"Postgres"/"PostgreSQL" (any case) or a connection string starting "Host=" means PostgreSQL; anything else SQLite.</summary>
    public static DatabaseProvider Parse(string? configured, string connectionString) =>
        configured?.Trim().ToLowerInvariant() switch
        {
            "postgres" or "postgresql" or "npgsql" => DatabaseProvider.Postgres,
            "sqlite" => DatabaseProvider.Sqlite,
            _ => connectionString.TrimStart().StartsWith("Host=", StringComparison.OrdinalIgnoreCase) ? DatabaseProvider.Postgres : DatabaseProvider.Sqlite,
        };
}

public static partial class DependencyInjection
{
    /// <summary>
    /// The host registers <see cref="ICurrentUser"/> and <see cref="ISecretProtector"/>. <paramref name="backupDirectory"/> defaults to a
    /// "backups" folder next to the company file and is required for in-memory databases. With <paramref name="encryptionKey"/> the
    /// company file is opened (and created) encrypted with SQLCipher. <paramref name="restoreHint"/> is how this install's
    /// <c>restore-backup</c> is run (<see cref="OpenBookStorage.RestoreHint"/>).
    /// </summary>
    public static IServiceCollection AddOpenBookInfrastructure(
        this IServiceCollection services,
        string connectionString,
        string? backupDirectory = null,
        string? encryptionKey = null,
        DatabaseProvider provider = DatabaseProvider.Sqlite,
        string restoreHint = OpenBookStorage.PlainRestoreHint)
    {
        if (provider == DatabaseProvider.Postgres)
        {
            if (!string.IsNullOrEmpty(encryptionKey))
                throw new ArgumentException("OpenBook:EncryptionKey is for SQLite files; encrypt PostgreSQL with its own storage encryption.", nameof(encryptionKey));
            services.AddSingleton(new OpenBookStorage(connectionString, backupDirectory ?? Path.GetFullPath("backups"), Provider: DatabaseProvider.Postgres));
            services.AddDbContext<OpenBookDbContext>(o => QueryWarnings(o.UseNpgsql(connectionString, x => x.MigrationsAssembly(DatabaseProviders.PostgresMigrationsAssembly))));
            services.AddScoped<IBackupService, UnsupportedBackupService>();
        }
        else
        {
            connectionString = WithKey(connectionString, encryptionKey);
            services.AddSingleton(new OpenBookStorage(connectionString, backupDirectory ?? DefaultBackupDirectory(connectionString), !string.IsNullOrEmpty(encryptionKey),
                RestoreHint: restoreHint));
            // One JSON parameter for a list of ids: SQLite stops at 32,766 parameters, which a busy account's register passes.
            services.AddDbContext<OpenBookDbContext>(o => QueryWarnings(o.UseSqlite(connectionString, x => x.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter))));
            services.AddScoped<IBackupService, SqliteBackupService>();
        }

        services.AddScoped<ILedgerStore, EfLedgerStore>();
        services.AddSingleton<IJobLeases, EfJobLeases>();
        services.AddSingleton<IIdempotencyStore, EfIdempotencyStore>();
        services.AddScoped<ICompanyStore, EfCompanyStore>();
        services.AddScoped<OpenBook.Application.Payroll.IPayrollSight>(sp => sp.GetRequiredService<OpenBookDbContext>());
        services.AddScoped<OpenBook.Application.Sales.ICustomerFilter>(sp => sp.GetRequiredService<OpenBookDbContext>());
        services.AddScoped<IBankingStore, EfBankingStore>();
        services.AddScoped<ISalesStore, EfSalesStore>();
        services.AddScoped<IOnlineMoneyStore, EfOnlineMoneyStore>();
        services.AddScoped<ICommissionStore, EfCommissionStore>();
        services.AddScoped<IPurchasesStore, EfPurchasesStore>();
        services.AddScoped<OpenBook.Application.SalesTax.ISalesTaxStore, EfSalesTaxStore>();
        services.AddScoped<OpenBook.Application.Pricing.IPricingStore, EfPricingStore>();
        services.AddScoped<OpenBook.Application.Attachments.IAttachmentStore, EfAttachmentStore>();
        services.AddScoped<OpenBook.Application.Reporting.IReportingStore, EfReportingStore>();
        services.AddScoped<OpenBook.Application.Inventory.IInventoryStore, EfInventoryStore>();
        services.AddScoped<OpenBook.Application.Webhooks.IWebhookStore, EfWebhookStore>();
        services.AddScoped<OpenBook.Application.Auditing.IAuditChainStore, EfAuditChainStore>();
        services.AddScoped<OpenBook.Application.Auditing.IAuditChainFiles, SqliteAuditChainFiles>();
        services.AddScoped<OpenBook.Application.Notes.INoteStore, EfNoteStore>();
        services.AddScoped<OpenBook.Application.Projects.IProjectStore, EfProjectStore>();
        services.AddScoped<OpenBook.Application.Assets.IAssetStore, EfAssetStore>();
        services.AddScoped<OpenBook.Application.Channels.IChannelStore, EfChannelStore>();
        services.AddScoped<OpenBook.Application.Settlements.ISettlementStore, EfSettlementStore>();
        services.AddScoped<OpenBook.Application.Settlements.IOwnerStore, EfOwnerStore>();
        services.AddScoped<OpenBook.Application.Payroll.IPayrollStore, EfPayrollStore>();
        services.AddSingleton<OpenBook.Application.Payroll.IPayrollFormFiller, OpenBook.Infrastructure.Forms.PayrollFormFiller>();
        services.AddSingleton<OpenBook.Application.Purchases.IForm1099Filler, OpenBook.Infrastructure.Forms.PayrollFormFiller>();
        // The IRS's 94x schemas (L10 P8): the host registers its own folder first; otherwise irs-schemas in the working folder.
        services.TryAddSingleton<OpenBook.Application.Payroll.IIrsSchemas>(new OpenBook.Infrastructure.Forms.IrsSchemaFolder("irs-schemas"));
        services.AddScoped<OpenBook.Application.Settlements.ITruckReceiptStore, EfTruckReceiptStore>();
        services.AddScoped<OpenBook.Application.Accounts.IPartnerStore, EfPartnerStore>();
        services.AddScoped<OpenBook.Application.Channels.IChannelOrderStore, EfChannelOrderStore>();
        services.AddScoped<OpenBook.Application.Nonprofit.INonprofitStore, EfNonprofitStore>();
        services.AddScoped<OpenBook.Application.Capture.ICaptureStore, EfCaptureStore>();
        services.AddScoped<OpenBook.Application.Drafts.IDraftStore, EfDraftStore>();
        services.AddScoped<OpenBook.Application.Inventory.IScanStore, EfScanStore>();
        services.AddScoped<OpenBook.Application.Documents.IDocumentStore, EfDocumentStore>();
        services.AddScoped<OpenBook.Application.CustomFields.ICustomFieldStore, EfCustomFieldStore>();
        services.AddScoped<OpenBook.Application.Forms.IFormDesignStore, EfFormDesignStore>();
        services.AddScoped<OpenBook.Application.Forms.IFormFontStore, EfFormFontStore>();
        services.AddScoped<OpenBook.Application.Forms.IPrintQueueStore, EfPrintQueueStore>();
        services.AddScoped<IEmailStore, EfEmailStore>();
        services.AddSingleton<OpenBook.Application.Forms.IBundledFonts, Forms.BundledFonts>();
        services.AddSingleton<OpenBook.Application.Forms.IBuiltInFont, Forms.BuiltInFont>();
        services.TryAddSingleton<OpenBook.Application.Forms.IGoogleFonts>(_ => new Forms.GoogleFontsClient());
        services.AddSingleton<SaveTurns>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IRecordVersions, EfRecordVersions>();
        services.AddScoped<Application.Lists.IRecordMerger, EfRecordMerger>();
        services.AddScoped<Application.Lists.IRecordEraser, EfRecordEraser>();
        services.AddScoped<IDataExporter, DataExporter>();
        services.TryAddSingleton(new Net.OutboundPolicy());
        services.AddSingleton<OpenBook.Application.Webhooks.IWebhookSender, HttpWebhookSender>();
        services.AddSingleton<OpenBook.Application.Companies.IBackupTarget, Backups.FolderBackupTarget>();
        services.AddSingleton<OpenBook.Application.Companies.IBackupTarget, Backups.S3BackupTarget>();
        services.AddSingleton<OpenBook.Application.Banking.IBankConnectionClient>(sp => new Banking.SimpleFinClient(sp.GetRequiredService<Net.OutboundPolicy>()));
        // Plaid's keys are in the company file, so its client is scoped; the HTTP client underneath is shared.
        services.TryAddSingleton<Banking.PlaidTransport>();
        services.AddScoped<OpenBook.Application.Banking.IBankConnectionClient, Banking.PlaidClient>();
        // Stripe first: tests put their stand-in in place of the first gateway.
        services.AddSingleton<OpenBook.Application.Sales.IPaymentGateway, Payments.StripeGateway>();
        services.TryAddSingleton<Payments.PayPalGateway>();
        services.AddSingleton<OpenBook.Application.Sales.IPaymentGateway>(sp => sp.GetRequiredService<Payments.PayPalGateway>());
        services.AddSingleton<OpenBook.Application.Sales.IPayPalWebhooks>(sp => sp.GetRequiredService<Payments.PayPalGateway>());
        services.TryAddSingleton<Payments.SquareGateway>();
        services.AddSingleton<OpenBook.Application.Sales.IPaymentGateway>(sp => sp.GetRequiredService<Payments.SquareGateway>());
        services.AddSingleton<OpenBook.Application.Channels.IChannelClient, Channels.ChannelClient>();
        services.TryAddSingleton<OpenBook.Application.Purchases.IReceiptTextExtractor>(new Payments.ReceiptTextExtractor(null));
        services.TryAddSingleton<OpenBook.Application.Documents.IClaudeDocumentReader, Documents.ClaudeDocumentReader>();
        services.TryAddSingleton<OpenBook.Application.Settlements.IClaudeSettlementReader, Documents.ClaudeSettlementReader>();
        services.TryAddSingleton<OpenBook.Application.Settlements.IStatementPages>(new Documents.StatementPages(null));
        services.TryAddSingleton<OpenBook.Application.Documents.ICheckPages, Documents.CheckPages>();
        services.TryAddSingleton<OpenBook.Application.Documents.ICheckTextReader>(new Documents.CheckTextReader(null, null));
        services.TryAddSingleton<OpenBook.Application.Documents.IMailboxReader, Documents.ImapMailboxReader>();
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IFormRenderer, MigraDocFormRenderer>();
        services.AddSingleton<OpenBook.Application.Inventory.ILabelRenderer, Forms.LabelRenderer>();
        services.AddSingleton<OpenBook.Application.Reporting.IReportExporter, ReportExporter>();
        services.AddSingleton<IEmailSender, MailKitEmailSender>();
        services.AddSingleton<IEmailDraftWriter, MailKitEmailSender>();
        services.TryAddSingleton<IMicrosoftMailClient>(_ => new Forms.MicrosoftMailClient());
        services.AddSingleton<IMicrosoftMailTokens, Forms.MicrosoftMailTokens>();
        services.AddSingleton<ITextSender, Forms.TwilioTextSender>();
        return services;
    }

    public static async Task MigrateOpenBookDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenBookDbContext>();
        var storage = scope.ServiceProvider.GetService<OpenBookStorage>();
        SqliteBackupService.Update? update = null;
        try
        {
            // Only when there's something to apply: MigrateAsync first compares the whole model with the last migration's, which
            // took seconds of every start. A new database and every update still do.
            var pending = await RefuseNewerAsync(db, storage, ct);
            if (storage is not { Provider: DatabaseProvider.Sqlite })
            {
                if (pending)
                    await db.Database.MigrateAsync(ct);
                return;
            }

            // A file that isn't there yet is left to MigrateAsync, which makes it the way it should be.
            if (File.Exists(CompanyFile(storage)))
                await CheckWritableAsync(db, ct);
            if (!pending)
                return;

            update = await SqliteBackupService.PrepareToMigrateAsync(db, storage, ct);
            // Not the caller's token: stopping between a table rebuild's steps leaves a file that can't be updated again, so an
            // ordinary stop (the Windows service's, a restart) waits for the update instead.
            await db.Database.MigrateAsync(CancellationToken.None);
            if (update is not null && !SqliteBackupService.FinishUpdate(update, storage)
                && scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("OpenBook.Update") is { } logger)
                LogMarkerLeft(logger, UpdateMarker.PathFor(update.File));
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 26 && storage is { Encrypted: true })
        {
            // SQLITE_NOTADB with a key: encrypted with another key, or not a company file.
            throw new Domain.Common.DomainException("company.file_unreadable", "The company file can't be opened: it's encrypted and OpenBook:EncryptionKey is wrong, or it isn't a company file. The file hasn't been changed.");
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            // SQLITE_CORRUPT, or SQLITE_NOTADB without a key: its first page is damaged, or it's encrypted and the key is missing.
            // Let go of the file, so a restore (or a copy of it) can be made while this process is still around.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            throw new Domain.Common.DomainException("company.file_damaged",
                $"The company file {CompanyFile(storage)} is damaged{(ex.SqliteErrorCode == 26 ? " (or encrypted, and OpenBook:EncryptionKey isn't set)" : "")}, so OpenBook didn't open it, and hasn't changed it. "
                + $"With OpenBook stopped, put back your newest backup with the restore-backup command; the copies OpenBook made itself are in {storage?.BackupDirectory}. The command keeps the damaged file there too.");
        }
        catch (Exception ex) when (ex is not Domain.Common.DomainException && Persistence.StorageErrors.IsDiskFull(ex))
        {
            throw new Domain.Common.DomainException("company.disk_full",
                "The disk with the company's data is full, so OpenBook couldn't open or update it. Free up space on it and start OpenBook again. "
                + (update?.Copy is { } copy ? $"It goes on with the update then; the books as they were before it are in {copy}." : "Nothing you entered is lost."));
        }
        catch (Exception ex) when (storage is { Provider: DatabaseProvider.Sqlite } && Persistence.StorageErrors.IsReadOnly(ex))
        {
            throw new Domain.Common.DomainException("company.file_readonly",
                $"OpenBook may not write to the company file {CompanyFile(storage)} or to its folders, so it didn't open it. "
                + $"The file mustn't be read-only, and the account OpenBook runs as ({Environment.UserName}) must be allowed to change it, its folder and {storage.BackupDirectory}. Put that right and start OpenBook again. ({ex.Message})");
        }
        catch (Exception ex) when (update is not null && ex is not (Domain.Common.DomainException or OperationCanceledException))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            throw SqliteBackupService.UpdateFailed(update, storage!, ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The company file's update finished, but {File}, which marks an update under way, couldn't be deleted. Nothing is wrong with the books: delete that file.")]
    private static partial void LogMarkerLeft(ILogger logger, string file);

    /// <summary>
    /// A company file OpenBook may only read would open and then fail every save. A delete that finds nothing shows it without
    /// changing the file; a file someone else is saving to at the moment can be written to.
    /// </summary>
    private static async Task CheckWritableAsync(OpenBookDbContext db, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            // Any table will do, and this one every company file has. (BEGIN IMMEDIATE isn't refused on a read-only file.)
            command.CommandText = """SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';""";
            if (await command.ExecuteScalarAsync(ct) is not 1L)
                return;
            command.CommandText = """DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '';""";
            await command.ExecuteNonQueryAsync(ct);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// A database a newer OpenBook has updated would be misread, and could be damaged, by this one, which knows nothing of
    /// what changed. Going back a version means going back to the data from before the update too.
    /// </summary>
    /// <returns>Whether this version has migrations the database hasn't had yet.</returns>
    private static async Task<bool> RefuseNewerAsync(OpenBookDbContext db, OpenBookStorage? storage, CancellationToken ct)
    {
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        var newer = applied.Where(m => !known.Contains(m)).ToList();
        if (newer.Count == 0)
        {
            var pending = applied.Count < known.Count;
            // An update to a newer version was cut short before its first step was noted, and this version would open the file
            // as if nothing had happened. Left behind by an update that did finish, the marker is only a file to tidy away.
            if (storage is { Provider: DatabaseProvider.Sqlite } && !pending && CompanyFile(storage) is { Length: > 0 } file && UpdateMarker.Read(file) is { } marker)
            {
                if (marker.To.Length == 0 || applied.Contains(marker.To) || !marker.Unfinished(applied))
                    UpdateMarker.Delete(file);
                else
                    throw new Domain.Common.DomainException("company.newer_version",
                        "A newer version of OpenBook than this one began updating these books and didn't finish, so this one didn't open them. Install the newer version again. "
                        + $"To go back to this version anyway, put back the copy made before that update: {storage.RestoreHint} \"{Path.Combine(storage.BackupDirectory, marker.Copy)}\"");
            }

            return pending;
        }

        var goBack = storage is { Provider: DatabaseProvider.Sqlite }
            ? $"the newest pre-upgrade-… copy in {storage.BackupDirectory}, with the restore-backup command"
            : "the backup you took before that update, with pg_restore";
        throw new Domain.Common.DomainException("company.newer_version",
            $"These books were updated by a newer version of OpenBook than this one, which would misread them, so it didn't open them. Nothing was changed. "
            + $"Install the newer version again. To go back to this version anyway, put back the books from before that update: {goBack}. (The newer version's changes: {string.Join(", ", newer.Order(StringComparer.Ordinal))}.)");
    }

    private static string CompanyFile(OpenBookStorage? storage) =>
        storage is null ? "" : new SqliteConnectionStringBuilder(storage.ConnectionString).DataSource;

    /// <summary>The key goes in as the connection's Password, which Microsoft.Data.Sqlite applies with PRAGMA key on open.</summary>
    public static string WithKey(string connectionString, string? encryptionKey) =>
        string.IsNullOrEmpty(encryptionKey)
            ? connectionString
            : new SqliteConnectionStringBuilder(connectionString) { Password = encryptionKey }.ToString();

    /// <summary>
    /// Records whose owned collections grow together (grants, loans, purchase orders) are read with split queries in
    /// their stores; the rest load their collections in one query on purpose (measured faster when the second is
    /// small or empty, as an invoice's source lines usually are). So EF's warning about it is only noise on the System page.
    /// </summary>
    private static DbContextOptionsBuilder QueryWarnings(DbContextOptionsBuilder options) =>
        options.ConfigureWarnings(w => w.Log((Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.MultipleCollectionIncludeWarning, Microsoft.Extensions.Logging.LogLevel.Debug)));

    private static string DefaultBackupDirectory(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (builder.Mode == SqliteOpenMode.Memory || builder.DataSource is "" or ":memory:" || builder.DataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("In-memory databases need an explicit backup directory.", nameof(connectionString));
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(builder.DataSource)) ?? ".", "backups");
    }
}

internal sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Used by <c>dotnet ef</c> when generating migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<OpenBookDbContext>
{
    public OpenBookDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<OpenBookDbContext>().UseSqlite("Data Source=openbook.db").Options);
}
