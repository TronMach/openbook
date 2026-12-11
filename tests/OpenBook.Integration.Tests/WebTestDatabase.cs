using Microsoft.AspNetCore.Hosting;
using Npgsql;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The database a test's web app runs on: a SQLite file in the test's folder, or, when the suite runs on PostgreSQL
/// (<see cref="LedgerDatabase.OnPostgres"/>), a new PostgreSQL database that <see cref="DropAsync"/> removes.
/// <para>
/// It starts as a copy of the template this run migrated once (T2, <c>docs/dev/test-speed-plan.md</c>): the SQLite
/// backup API into the test's file, <c>CREATE DATABASE … TEMPLATE</c> on PostgreSQL. The app still migrates on startup
/// as it does in real use, and finds nothing to do, which is most of a web test's old setup cost. No company is set
/// up, so tests go on setting one up through <c>/setup</c> as before. With <paramref name="migrateForReal"/> the
/// database is made empty and the app migrates it for real, for a test that is about that (<c>SetupWebTests</c>).
/// </para>
/// </summary>
public sealed class WebTestDatabase(string folder, string file = "web.db", bool migrateForReal = false)
{
    // Not "openbook_test_": LedgerDatabase drops leftovers with that prefix when a run starts.
    private readonly string _database = $"openbook_pgtest_{Guid.NewGuid():N}";

    /// <summary>Makes the database the app will open: a copy of this run's migrated template unless it is to migrate for real.</summary>
    public async Task CreateAsync()
    {
        if (LedgerDatabase.OnPostgres)
        {
            await LedgerDatabase.CreatePostgresDatabaseAsync(
                _database, migrateForReal ? null : await LedgerDatabase.PostgresTemplateAsync(withCompany: false));
            return;
        }

        if (!migrateForReal)
            await LedgerDatabase.CopyTemplateToFileAsync(Path.Combine(folder, file));
    }

    /// <summary>The setup code every web test app is given (OpenBook:SetupCode), for the setup page.</summary>
    public const string SetupCode = "TEST-SETUP";

    public void Apply(IWebHostBuilder builder)
    {
        builder.UseSetting("OpenBook:SetupCode", SetupCode);
        if (LedgerDatabase.OnPostgres)
        {
            builder.UseSetting("OpenBook:Database", "Postgres");
            builder.UseSetting("ConnectionStrings:OpenBook", Connection(_database));
        }
        else
        {
            builder.UseSetting("ConnectionStrings:OpenBook", $"Data Source={Path.Combine(folder, file)}");
        }
    }

    public async Task DropAsync()
    {
        if (!LedgerDatabase.OnPostgres)
            return;
        NpgsqlConnection.ClearAllPools();
        await LedgerDatabase.DropPostgresDatabaseAsync(_database);
    }

    private static string Connection(string database) => new NpgsqlConnectionStringBuilder(PostgresFactAttribute.ConnectionString)
    {
        Database = database,
        Timeout = 120,
        CommandTimeout = 120,
    }.ToString();
}
