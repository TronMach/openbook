using System.Data.Common;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// An update of a SQLite company file that's stopped or cut short. SQLite rebuilds a table outside a transaction, so a file
/// cut short there can't be updated again: the copy made before the update has to stay, and the message has to name it.
/// </summary>
public sealed class InterruptedUpdateTests : IAsyncLifetime
{
    /// <summary>What EF runs, outside any transaction, just before it swaps a rebuilt table in.</summary>
    private const string TableRebuild = "PRAGMA foreign_keys = 0";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-interrupted-{Guid.NewGuid():N}");
    private readonly List<ServiceProvider> _services = [];

    private string Company => Path.Combine(_folder, "openbook.db");
    private string Backups => Path.Combine(_folder, "backups");
    private string Marker => Company + ".updating";

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Backups);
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
    public async Task OpenBook_told_to_stop_while_it_updates_finishes_the_update_first()
    {
        UnpackOldCompany();
        using var stop = new CancellationTokenSource();

        await Services(new AtTableRebuild(stop.Cancel)).MigrateOpenBookDatabaseAsync(stop.Token);

        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(await KnownAsync(), await AppliedAsync(Company));
        Assert.False(File.Exists(Marker));
    }

    [SqliteFact]
    public async Task An_update_cut_short_keeps_the_copy_from_before_it_however_often_OpenBook_starts_and_says_how_to_put_it_back()
    {
        UnpackOldCompany();
        var before = await AppliedAsync(Company);
        await Assert.ThrowsAsync<DomainException>(() => Services(new AtTableRebuild(PowerCut)).MigrateOpenBookDatabaseAsync());
        var copy = Assert.Single(Directory.GetFiles(Backups, "pre-upgrade-*"));

        for (var start = 1; start <= 4; start++)
        {
            var error = await Assert.ThrowsAsync<DomainException>(() => Services().MigrateOpenBookDatabaseAsync());
            Assert.Equal("company.update_unfinished", error.Code);
            Assert.Contains($"restore-backup \"{copy}\"", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(copy, Assert.Single(Directory.GetFiles(Backups, "pre-upgrade-*")));
        Assert.Equal(before, await AppliedAsync(copy));

        // What the message says to do.
        await InScope(Services(), sp => sp.GetRequiredService<IBackupService>().RestoreAsync(copy, Path.GetFileName(copy), CancellationToken.None));
        Assert.False(File.Exists(Marker));
        await Services().MigrateOpenBookDatabaseAsync();
        Assert.Equal(await KnownAsync(), await AppliedAsync(Company));
        Assert.True(await InScope(Services(), sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.CountAsync()) > 20);
    }

    [SqliteFact]
    public async Task An_update_cut_short_before_it_changed_anything_goes_on_at_the_next_start()
    {
        UnpackOldCompany();
        await Assert.ThrowsAsync<DomainException>(() => Services(new AtTableRebuild(PowerCut, "CREATE TABLE")).MigrateOpenBookDatabaseAsync());
        var copy = Assert.Single(Directory.GetFiles(Backups, "pre-upgrade-*"));

        await Services().MigrateOpenBookDatabaseAsync();

        Assert.Equal(await KnownAsync(), await AppliedAsync(Company));
        Assert.Equal(copy, Assert.Single(Directory.GetFiles(Backups, "pre-upgrade-*")));
        Assert.False(File.Exists(Marker));
    }

    [SqliteFact]
    public async Task A_finished_update_leaves_no_marker_and_the_newest_three_copies_its_own_among_them()
    {
        UnpackOldCompany();
        // The last three were made while the computer's clock was years ahead: older than they look.
        foreach (var old in new[] { "20260101-000000", "20260201-000000", "20260301-000000", "20990101-000000", "20990102-000000", "20990103-000000" })
            await File.WriteAllTextAsync(Path.Combine(Backups, $"pre-upgrade-{old}.openbook.db"), old);

        await Services().MigrateOpenBookDatabaseAsync();

        Assert.False(File.Exists(Marker));
        var kept = Directory.GetFiles(Backups, "pre-upgrade-*").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["pre-upgrade-20260201-000000.openbook.db", "pre-upgrade-20260301-000000.openbook.db"], kept.Take(2));
        Assert.Equal(3, kept.Count);
    }

    /// <summary>One that couldn't be deleted: trusting it would name a copy from before months of work.</summary>
    [SqliteFact]
    public async Task A_marker_left_by_an_update_that_finished_doesnt_stop_the_next_one_making_a_copy()
    {
        UnpackOldCompany();
        var applied = await AppliedAsync(Company);
        var old = Path.Combine(Backups, "pre-upgrade-20260101-000000.openbook.db");
        await File.WriteAllTextAsync(old, "from the update before");
        await WriteMarkerAsync(Path.GetFileName(old), applied[0], applied[^1]);

        var error = await Assert.ThrowsAsync<DomainException>(() => Services(new AtTableRebuild(PowerCut)).MigrateOpenBookDatabaseAsync());

        var made = Assert.Single(Directory.GetFiles(Backups, "pre-upgrade-*"), f => f != old);
        Assert.Contains(made, error.Message, StringComparison.Ordinal);
        Assert.Equal(applied, await AppliedAsync(made));
    }

    [SqliteFact]
    public async Task An_older_version_doesnt_open_books_a_newer_one_began_to_update()
    {
        await Services().MigrateOpenBookDatabaseAsync();
        await WriteMarkerAsync("pre-upgrade-20270101-000000.openbook.db", (await KnownAsync())[^1], "29991231000000_FromTheFuture");

        var error = await Assert.ThrowsAsync<DomainException>(() => Services().MigrateOpenBookDatabaseAsync());

        Assert.Equal("company.newer_version", error.Code);
        Assert.Contains("pre-upgrade-20270101-000000.openbook.db", error.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Marker));
    }

    [SqliteFact]
    public async Task A_new_file_cut_short_while_it_was_made_says_nothing_is_lost()
    {
        await Assert.ThrowsAsync<DomainException>(() => Services(new AtTableRebuild(PowerCut)).MigrateOpenBookDatabaseAsync());

        var error = await Assert.ThrowsAsync<DomainException>(() => Services().MigrateOpenBookDatabaseAsync());

        Assert.Equal("company.not_finished", error.Code);
        Assert.Contains(Company, error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Backups));
        File.Delete(Company);
        await Services().MigrateOpenBookDatabaseAsync();
        Assert.Equal(await KnownAsync(), await AppliedAsync(Company));
    }

    /// <summary>With an update waiting and without: opened, it would refuse every save.</summary>
    [SqliteTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_company_file_OpenBook_may_only_read_is_refused_with_what_to_do(bool waiting)
    {
        UnpackOldCompany();
        if (!waiting)
            await Services().MigrateOpenBookDatabaseAsync();
        SqliteConnection.ClearAllPools();

        var error = await Assert.ThrowsAsync<DomainException>(() => Services(mode: ";Mode=ReadOnly").MigrateOpenBookDatabaseAsync());

        Assert.Equal("company.file_readonly", error.Code);
        Assert.Contains(Company, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker));
    }

    /// <summary>As an update leaves it that began with <paramref name="from"/> as the file's newest migration and ends with <paramref name="to"/>.</summary>
    private Task WriteMarkerAsync(string copy, string from, string to) =>
        File.WriteAllTextAsync(Marker, JsonSerializer.Serialize(new { Copy = copy, From = from, To = to }));

    private static void PowerCut() => throw new InvalidOperationException("cut short");

    /// <summary>Does something at the first command with <paramref name="text"/> in it, which hasn't run yet.</summary>
    private sealed class AtTableRebuild(Action act, string text = TableRebuild) : DbCommandInterceptor
    {
        private bool _done;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done && command.CommandText.Contains(text, StringComparison.Ordinal))
            {
                _done = true;
                act();
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>A company made by 0.23.0, which several later versions' table rebuilds are still to be run on.</summary>
    private void UnpackOldCompany()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "OpenBook.slnx")))
            root = root.Parent!;
        using var source = File.OpenRead(Path.Combine(root.FullName, "tests", "OpenBook.Integration.Tests", "Samples", "Releases", "v0.23.0.openbook.db.gz"));
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        using var target = File.Create(Company);
        gzip.CopyTo(target);
    }

    private static async Task<List<string>> AppliedAsync(string file)
    {
        await using var db = new OpenBookDbContext(new DbContextOptionsBuilder<OpenBookDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
        return [.. await db.Database.GetAppliedMigrationsAsync()];
    }

    private Task<List<string>> KnownAsync() =>
        InScope(Services(), sp => Task.FromResult(sp.GetRequiredService<OpenBookDbContext>().Database.GetMigrations().ToList()));

    private ServiceProvider Services(IInterceptor? interceptor = null, string mode = "")
    {
        var services = new ServiceCollection()
            .AddOpenBookApplication()
            .AddOpenBookInfrastructure($"Data Source={Company}{mode}", Backups)
            .AddSingleton<ICurrentUser, TestUser>()
            .AddSingleton<ISecretProtector>(new TestSecrets())
            .AddSingleton<IEmailSender, RecordingEmailSender>();
        if (interceptor is not null)
            services.ConfigureDbContext<OpenBookDbContext>(o => o.AddInterceptors(interceptor));
        var provider = services.BuildServiceProvider();
        _services.Add(provider);
        return provider;
    }

    private static async Task<T> InScope<T>(ServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }
}
