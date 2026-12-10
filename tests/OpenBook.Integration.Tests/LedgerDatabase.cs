using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A fresh, fully migrated in-memory SQLite database (triggers included) per test,
/// with a company already set up unless the test opts out. With OPENBOOK_TEST_ALL_ON_POSTGRES=1 (and
/// OPENBOOK_TEST_POSTGRES set, see <see cref="PostgresFactAttribute"/>) each test gets a new PostgreSQL database
/// instead, so the whole suite runs on that provider; tests of SQLite-only features are then expected to fail.
/// Migrating (and setting up the company) happens once per test run into a template database, which each test then
/// copies: the SQLite backup API in memory, <c>CREATE DATABASE … TEMPLATE</c> on PostgreSQL. Tests that need
/// migrations to run for real (<c>MigrationTests</c>) make their own databases.
/// </summary>
public sealed class LedgerDatabase(bool setUpCompany = true) : IAsyncLifetime
{
    public const string OwnerUsername = "owner";
    public const string OwnerPassword = "correct horse battery";

    public static bool OnPostgres =>
        Environment.GetEnvironmentVariable("OPENBOOK_TEST_ALL_ON_POSTGRES") == "1" && PostgresFactAttribute.ConnectionString is { Length: > 0 };

    // One template per kind (with and without a company), made on first use and kept for the whole run.
    private static readonly SemaphoreSlim TemplateLock = new(1, 1);
    private static readonly Dictionary<bool, SqliteConnection> SqliteTemplates = [];
    private static readonly Dictionary<bool, string> PostgresTemplates = [];

    private readonly string _postgresDatabase = $"openbook_test_{Guid.NewGuid():N}";
    private readonly string _connectionString = OnPostgres
        ? string.Empty
        : $"Data Source=file:openbook-{Guid.NewGuid():N}?mode=memory&cache=shared";
    private SqliteConnection? _keepAlive;

    public ServiceProvider Services { get; private set; } = null!;
    public FixedClock Clock { get; } = new();

    /// <summary>Every email "sent" in the test.</summary>
    public RecordingEmailSender Mail { get; } = new();

    /// <summary>Every webhook request "sent" in the test.</summary>
    public RecordingWebhookSender Webhooks { get; } = new();

    /// <summary>Stands in for SimpleFIN Bridge behind the real HTTP client.</summary>
    public FakeSimpleFinBridge Bridge { get; } = new();

    /// <summary>Stands in for Plaid behind the real HTTP client.</summary>
    public FakePlaid Plaid { get; } = new();

    /// <summary>Stands in for Twilio behind the real text sender.</summary>
    public FakeTwilio Twilio { get; } = new();

    /// <summary>Stands in for Stripe behind the real payment gateway.</summary>
    public FakeStripe Stripe { get; } = new();

    /// <summary>Stands in for PayPal behind the real payment gateway.</summary>
    public FakePayPal PayPal { get; } = new();

    /// <summary>Stands in for Square behind the real payment gateway.</summary>
    public FakeSquare Square { get; } = new();

    /// <summary>Stands in for the mailbox bills are forwarded to.</summary>
    public FakeMailbox Mailbox { get; } = new();

    /// <summary>Stands in for Stripe's and Shopify's payout APIs behind the real channel client.</summary>
    public FakeChannelApis ChannelApis { get; } = new();

    /// <summary>Stands in for Claude reading documents.</summary>
    public FakeClaude Claude { get; } = new();

    /// <summary>Stands in for the OCR program behind the real reader of statements' pages.</summary>
    public FakeStatementPages Statement { get; } = new();

    /// <summary>What Tesseract would read off a check (L21 K6); nothing until a test says.</summary>
    public FakeCheckText CheckText { get; } = new();

    /// <summary>Stands in for Google Fonts behind the real client.</summary>
    public FakeGoogleFonts GoogleFonts { get; } = new();
    public string ConnectionString => _connectionString;
    public string BackupDirectory { get; } = Path.Combine(Path.GetTempPath(), $"openbook-tests-{Guid.NewGuid():N}");
    public User? Owner { get; private set; }

    public async Task InitializeAsync()
    {
        string connectionString;
        DatabaseProvider provider;
        if (OnPostgres)
        {
            await CreatePostgresDatabaseAsync(_postgresDatabase, await PostgresTemplateAsync(setUpCompany));
            connectionString = PostgresConnection(_postgresDatabase);
            provider = DatabaseProvider.Postgres;
        }
        else
        {
            _keepAlive = new SqliteConnection(_connectionString);
            await _keepAlive.OpenAsync();
            await CopySqliteTemplateAsync(setUpCompany, _keepAlive);
            connectionString = _connectionString;
            provider = DatabaseProvider.Sqlite;
        }

        Services = BuildServices(connectionString, provider, Clock, Mail, Webhooks, Bridge, BackupDirectory, Stripe, ChannelApis, Claude, GoogleFonts, Plaid, PayPal, Square, Twilio, Mailbox, Statement, CheckText);
        if (setUpCompany)
            Owner = await InDb(db => db.Users.SingleAsync(u => u.Username == OwnerUsername));
    }

    public async Task DisposeAsync()
    {
        await Services.DisposeAsync();
        if (_keepAlive is not null)
            await _keepAlive.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (OnPostgres)
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await DropPostgresDatabaseAsync(_postgresDatabase);
        }
        if (Directory.Exists(BackupDirectory))
            Directory.Delete(BackupDirectory, recursive: true);
    }

    /// <summary>
    /// Drops a test database. A login that isn't a superuser can't end an autovacuum worker that's still busy in it
    /// (42501 on PostgreSQL 17), so the drop is retried while the worker finishes. On a machine busy with a full run
    /// that can take well over 5 seconds (two full runs failed at 5), so it keeps trying for up to a minute.
    /// </summary>
    internal static async Task DropPostgresDatabaseAsync(string database)
    {
        await using var admin = new Npgsql.NpgsqlConnection(AdminConnection());
        await admin.OpenAsync();
        var giveUp = DateTime.UtcNow + DropRetryWindow;
        var wait = TimeSpan.FromMilliseconds(250);
        while (true)
        {
            try
            {
                await using var drop = new Npgsql.NpgsqlCommand($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE);""", admin);
                await drop.ExecuteNonQueryAsync();
                return;
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "42501" && DateTime.UtcNow < giveUp)
            {
                await Task.Delay(wait);
                wait = TimeSpan.FromMilliseconds(Math.Min(wait.TotalMilliseconds * 2, 2000));
            }
        }
    }

    /// <summary>How long a drop refused because an autovacuum worker is still busy keeps being retried.</summary>
    internal static readonly TimeSpan DropRetryWindow = TimeSpan.FromSeconds(60);

    public Task<User> SetUpCompany(string name = "Test Co") =>
        InScope(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand(name, BusinessType.SingleMemberLlc, "USD", 1, OwnerUsername, OwnerPassword)));

    /// <summary>Runs <paramref name="work"/> in its own scope, like one HTTP request.</summary>
    public async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    public Task InScope(Func<IServiceProvider, Task> work) => InScope(async sp => { await work(sp); return 0; });

    public Task<T> InDb<T>(Func<OpenBookDbContext, Task<T>> work) =>
        InScope(sp => work(sp.GetRequiredService<OpenBookDbContext>()));

    public Task<Account> CreateAccount(string name, AccountType type, string? number = null) =>
        InScope(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand(name, type, number)));

    private static ServiceProvider BuildServices(
        string connectionString, DatabaseProvider provider, FixedClock clock, RecordingEmailSender mail, RecordingWebhookSender webhooks,
        FakeSimpleFinBridge bridge, string backupDirectory, FakeStripe? stripe = null, FakeChannelApis? channels = null, FakeClaude? claude = null,
        FakeGoogleFonts? googleFonts = null, FakePlaid? plaid = null, FakePayPal? payPal = null, FakeSquare? square = null, FakeTwilio? twilio = null,
        FakeMailbox? mailbox = null, FakeStatementPages? statement = null, FakeCheckText? checkText = null) =>
        new ServiceCollection()
            .AddOpenBookApplication()
            .AddOpenBookInfrastructure(connectionString, backupDirectory, provider: provider)
            .AddSingleton<IClock>(clock)
            .AddSingleton<ICurrentUser, TestUser>()
            .AddSingleton<ISecretProtector, TestSecrets>()
            .AddSingleton<IEmailSender>(mail)
            .AddSingleton<OpenBook.Application.Webhooks.IWebhookSender>(webhooks)
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Banking.IBankConnectionClient>(new OpenBook.Infrastructure.Banking.SimpleFinClient(bridge)))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Sales.IPaymentGateway>(new OpenBook.Infrastructure.Payments.StripeGateway(stripe ?? new FakeStripe())))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Channels.IChannelClient>(new OpenBook.Infrastructure.Channels.ChannelClient(channels ?? new FakeChannelApis())))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Documents.IClaudeDocumentReader>(claude ?? new FakeClaude()))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Settlements.IClaudeSettlementReader>(claude ?? new FakeClaude()))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Settlements.IStatementPages>(statement ?? new FakeStatementPages()))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Documents.ICheckTextReader>(checkText ?? new FakeCheckText()))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Forms.IGoogleFonts>(new OpenBook.Infrastructure.Forms.GoogleFontsClient(googleFonts ?? new FakeGoogleFonts())))
            .Replace(ServiceDescriptor.Singleton(new OpenBook.Infrastructure.Banking.PlaidTransport(plaid ?? new FakePlaid())))
            .Replace(ServiceDescriptor.Singleton(new OpenBook.Infrastructure.Payments.PayPalGateway(payPal ?? new FakePayPal())))
            .Replace(ServiceDescriptor.Singleton(new OpenBook.Infrastructure.Payments.SquareGateway(square ?? new FakeSquare())))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Documents.IMailboxReader>(mailbox ?? new FakeMailbox()))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Forms.IMicrosoftMailClient>(new OpenBook.Infrastructure.Forms.MicrosoftMailClient(new FakeMicrosoft())))
            .Replace(ServiceDescriptor.Singleton<OpenBook.Application.Forms.ITextSender>(new OpenBook.Infrastructure.Forms.TwilioTextSender(twilio ?? new FakeTwilio())))
            .BuildServiceProvider(validateScopes: true);

    /// <summary>Migrates a database (and sets up the company), exactly as each test used to do for itself.</summary>
    private static async Task PrepareAsync(string connectionString, DatabaseProvider provider, bool withCompany)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"openbook-template-{Guid.NewGuid():N}");
        await using (var services = BuildServices(
            connectionString, provider, new FixedClock(), new RecordingEmailSender(), new RecordingWebhookSender(), new FakeSimpleFinBridge(), directory))
        {
            await services.MigrateOpenBookDatabaseAsync();
            if (withCompany)
            {
                await using var scope = services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CompanySetupService>().SetUpAsync(
                    new SetUpCompanyCommand("Test Co", BusinessType.SingleMemberLlc, "USD", 1, OwnerUsername, OwnerPassword));
            }
        }

        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    /// <summary>
    /// Copies this run's migrated template, with no company set up, into a file for a web test's own database (T2,
    /// <c>docs/dev/test-speed-plan.md</c>): the app then finds nothing to migrate when it starts, which is most of what
    /// a web test used to spend its time on. The file is written and closed before the app opens it.
    /// <para>
    /// The copy is then put into WAL, the one thing it can't inherit: a file the app migrates itself ends up in WAL,
    /// while an in-memory database can't be, so the backup leaves the file in rollback-journal mode, where a writer
    /// locks the whole file instead of working beside the readers. Measured on the real schema with 8 connections
    /// writing at once: WAL 1.2 s, rollback journal 3.2 s. In a running app that difference comes out as SQLITE_BUSY
    /// and the save refusing with "OpenBook is busy with a long job": without this,
    /// <c>DocumentNumberTests.Many_invoices_posted_at_once…</c> and <c>BankFeedFlowTests</c> failed every time
    /// (2026-12-10).
    /// </para>
    /// </summary>
    internal static async Task CopyTemplateToFileAsync(string path)
    {
        await using var target = new SqliteConnection($"Data Source={path}");
        await target.OpenAsync();
        await CopySqliteTemplateAsync(withCompany: false, target);
        await using var wal = target.CreateCommand();
        wal.CommandText = "PRAGMA journal_mode = WAL;";
        await wal.ExecuteNonQueryAsync();
    }

    /// <summary>Copies the migrated in-memory template into the test's database (held open by <paramref name="target"/>).</summary>
    private static async Task CopySqliteTemplateAsync(bool withCompany, SqliteConnection target)
    {
        await TemplateLock.WaitAsync();
        try
        {
            if (!SqliteTemplates.TryGetValue(withCompany, out var template))
            {
                var connectionString = $"Data Source=file:openbook-template-{Guid.NewGuid():N}?mode=memory&cache=shared";
                template = new SqliteConnection(connectionString);
                await template.OpenAsync();
                await PrepareAsync(connectionString, DatabaseProvider.Sqlite, withCompany);
                SqliteTemplates[withCompany] = template;
            }

            // A connection isn't thread-safe, so copies go one at a time (each takes milliseconds).
            template.BackupDatabase(target);
        }
        finally
        {
            TemplateLock.Release();
        }
    }

    /// <summary>This run's template database, migrated on first use and dropped when the test process exits.</summary>
    internal static async Task<string> PostgresTemplateAsync(bool withCompany)
    {
        await TemplateLock.WaitAsync();
        try
        {
            if (PostgresTemplates.TryGetValue(withCompany, out var existing))
                return existing;
            // Not when several test processes share the login at once (OPENBOOK_TEST_KEEP_LEFTOVERS=1): each would drop the others'.
            if (PostgresTemplates.Count == 0 && Environment.GetEnvironmentVariable("OPENBOOK_TEST_KEEP_LEFTOVERS") != "1")
                await DropLeftoversAsync();
            var name = $"openbook_test_template_{Guid.NewGuid():N}";
            await CreatePostgresDatabaseAsync(name, template: null);
            await PrepareAsync(PostgresConnection(name), DatabaseProvider.Postgres, withCompany);
            // A database can only be copied while nobody is connected to it.
            Npgsql.NpgsqlConnection.ClearAllPools();
            PostgresTemplates[withCompany] = name;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => DropPostgresDatabaseAsync(name).GetAwaiter().GetResult();
            return name;
        }
        finally
        {
            TemplateLock.Release();
        }
    }

    /// <summary>
    /// Test databases (and templates) an earlier run left behind, e.g. when it was stopped part-way: dropped before this
    /// run makes its first template, while none of its own exist yet. Only databases this login owns.
    /// </summary>
    private static async Task DropLeftoversAsync()
    {
        var names = new List<string>();
        await using (var admin = new Npgsql.NpgsqlConnection(AdminConnection()))
        {
            await admin.OpenAsync();
            await using var list = new Npgsql.NpgsqlCommand(
                "SELECT datname FROM pg_database WHERE datname LIKE 'openbook\\_test\\_%' AND datdba = (SELECT oid FROM pg_roles WHERE rolname = current_user)", admin);
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                names.Add(reader.GetString(0));
        }

        foreach (var name in names)
            await DropPostgresDatabaseAsync(name);
    }

    /// <summary>A whole suite creates hundreds of databases at once, so connections get longer than the default 15 s.</summary>
    private static string PostgresConnection(string database) =>
        new Npgsql.NpgsqlConnectionStringBuilder(PostgresFactAttribute.ConnectionString) { Database = database, Timeout = 120, CommandTimeout = 120 }.ToString();

    private static string AdminConnection() =>
        new Npgsql.NpgsqlConnectionStringBuilder(PostgresFactAttribute.ConnectionString) { Timeout = 120, CommandTimeout = 120 }.ToString();

    /// <summary>
    /// How PostgreSQL copies the template, from <c>OPENBOOK_TEST_PG_COPY</c> (<c>FILE_COPY</c> or <c>WAL_LOG</c>; unset:
    /// the server's default, WAL_LOG). FILE_COPY copies the files and forces two checkpoints, so it suits only a server
    /// that doesn't wait for the disk (tools/pgtest.ps1, where run-tests.ps1 sets it): on an ordinary one it took 15.7 s
    /// a copy against WAL_LOG's 4.5 s.
    /// </summary>
    private static string CopyStrategy => Environment.GetEnvironmentVariable("OPENBOOK_TEST_PG_COPY")?.ToUpperInvariant() switch
    {
        "FILE_COPY" => " STRATEGY FILE_COPY",
        "WAL_LOG" => " STRATEGY WAL_LOG",
        _ => "",
    };

    /// <summary>Creates an empty database, or a copy of <paramref name="template"/>; retried while something still holds the template.</summary>
    internal static async Task CreatePostgresDatabaseAsync(string database, string? template)
    {
        await using var admin = new Npgsql.NpgsqlConnection(AdminConnection());
        await admin.OpenAsync();
        var sql = template is null ? $"""CREATE DATABASE "{database}";""" : $"""CREATE DATABASE "{database}" TEMPLATE "{template}"{CopyStrategy};""";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var create = new Npgsql.NpgsqlCommand(sql, admin);
                await create.ExecuteNonQueryAsync();
                return;
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "55006" && attempt < 40)
            {
                // "Source database is being accessed by other users": an autovacuum worker or a closing connection.
                await Task.Delay(250);
            }
        }
    }
}

public sealed class FixedClock : IClock
{
    private DateTimeOffset _now = new(2026, 1, 31, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Called on every read, for a test that needs something to happen part way through an operation.</summary>
    public Action? OnRead { get; set; }

    public DateTimeOffset UtcNow
    {
        get
        {
            OnRead?.Invoke();
            return _now;
        }

        set => _now = value;
    }
}

public sealed class TestUser : ICurrentUser
{
    /// <summary>Someone else acting, for the work started while it's set (it flows into that work only); null for the owner.</summary>
    public static readonly AsyncLocal<string?> Acting = new();

    public string Actor => Acting.Value ?? LedgerDatabase.OwnerUsername;
}

/// <summary>Marks secrets instead of encrypting them, so tests can see they were never stored in plain text.</summary>
public sealed class TestSecrets : ISecretProtector
{
    public string Protect(string plaintext) => "protected:" + plaintext;

    public string? Unprotect(string protectedText) =>
        protectedText.StartsWith("protected:", StringComparison.Ordinal) ? protectedText["protected:".Length..] : null;
}

public sealed class RecordingWebhookSender : OpenBook.Application.Webhooks.IWebhookSender
{
    public List<(string Url, string Body, IReadOnlyDictionary<string, string> Headers)> Sent { get; } = [];

    /// <summary>The status code the receiver answers with; null for no response.</summary>
    public int? Status { get; set; } = 200;

    public Task<OpenBook.Application.Webhooks.WebhookResponse> SendAsync(string url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        Sent.Add((url, body, headers));
        return Task.FromResult(new OpenBook.Application.Webhooks.WebhookResponse(Status, Status is null ? "Connection refused" : null));
    }
}

public sealed class RecordingEmailSender : IEmailSender
{
    public List<(EmailMessage Message, string? Password)> Sent { get; } = [];

    /// <summary>Set to make the next sends fail, like an unreachable server.</summary>
    public string? Failure { get; set; }

    public Task SendAsync(OpenBook.Domain.Companies.EmailSettings settings, string? password, EmailMessage message, CancellationToken ct)
    {
        if (Failure is { } failure)
            throw new IOException(failure);
        Sent.Add((message, password));
        return Task.CompletedTask;
    }
}
