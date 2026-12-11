using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace OpenBook.Integration.Tests;

/// <summary>
/// One app, one empty company and one signed-in browser for a whole test class (T3, <c>docs/dev/test-speed-plan.md</c>),
/// instead of each test building its own: the sweeps that take it only read pages, or post forms and API requests that
/// are refused, so no test leaves anything behind for the next. Add it only to a class whose tests write nothing;
/// one that saves keeps its own app, as before. xUnit runs a class's tests one at a time, so the client is never used
/// from two threads at once. The database starts from the migrated template like every other web test
/// (<see cref="WebTestDatabase"/>).
/// </summary>
public sealed class EmptyCompanyApp : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-shared-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;

    /// <summary>The host itself, for tests that read the endpoint list rather than call it.</summary>
    public WebApplicationFactory<Program> App { get; private set; } = null!;

    /// <summary>Signed in as the company's owner, following no redirects, and warm (<see cref="PageSmokeTests.SetUpAsync"/>).</summary>
    public HttpClient Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "pages.db");
        await _database.CreateAsync();
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
        });
        Browser = await PageSmokeTests.SetUpAsync(App);
    }

    public async Task DisposeAsync()
    {
        Browser.Dispose();
        await App.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }
}
