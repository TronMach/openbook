using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Forms sent with a token that no longer fits, as an installed copy answers them: the app runs as it does outside
/// development here, where the framework writes its own words into such an answer and the status and error pages
/// aren't the same ones.
/// </summary>
public sealed class OutOfDateFormTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-stale-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder);
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseEnvironment("Production");
        });
        _browser = await PageSmokeTests.SetUpAsync(_app);
    }

    public async Task DisposeAsync()
    {
        _browser.Dispose();
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    /// <summary>
    /// A form whose token no longer fits (the page sat open past a sign-in, a sign-out or a restart) is refused, and
    /// the person gets a page that says so and leads back. Before 0.24.1 a page's form and sign-out answered a blank
    /// page, and an endpoint that binds a form a blank 500 with three stack traces in the log (the status page read
    /// the refused form again).
    /// </summary>
    [Theory]
    [InlineData("/customers/new")] // a page's own form
    [InlineData("/account/view")] // an endpoint that binds its form
    [InlineData("/logout")] // an endpoint that checks the token by hand
    public async Task An_out_of_date_form_is_refused_with_a_page_that_says_so(string path)
    {
        using var stale = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent([new("_handler", "save"), new("view", "simple"), new("__RequestVerificationToken", "stale")]),
        };
        stale.Headers.Referrer = new Uri(_browser.BaseAddress!, "/customers?show=all");
        using var refused = await _browser.SendAsync(stale);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var page = await refused.Content.ReadAsStringAsync();
        Assert.Contains("This page is out of date", page, StringComparison.Ordinal);
        Assert.Contains("Nothing was saved.", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/customers?show=all\"", page, StringComparison.Ordinal);

        // Still signed in, and still in the full view: the refused form did nothing.
        var home = await _browser.GetAsync("/customers");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
    }

    [Fact]
    public async Task An_out_of_date_form_leads_back_only_to_a_page_of_this_site()
    {
        // No page named by the browser: a page's form leads back to itself, anything else to Home.
        using var fromPage = await _browser.PostAsync("/customers/new", new FormUrlEncodedContent([new("_handler", "save")]));
        Assert.Equal(HttpStatusCode.BadRequest, fromPage.StatusCode);
        Assert.Contains("href=\"/customers/new\"", await fromPage.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var elsewhere = new HttpRequestMessage(HttpMethod.Post, "/account/view") { Content = new FormUrlEncodedContent([new("view", "simple")]) };
        elsewhere.Headers.Referrer = new Uri("https://elsewhere.example/customers");
        using var fromElsewhere = await _browser.SendAsync(elsewhere);
        Assert.Equal(HttpStatusCode.BadRequest, fromElsewhere.StatusCode);
        var page = await fromElsewhere.Content.ReadAsStringAsync();
        Assert.Contains("This page is out of date", page, StringComparison.Ordinal);
        Assert.DoesNotContain("elsewhere.example", page, StringComparison.Ordinal);
        Assert.Contains("Go to Home", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_out_of_date_sign_in_form_gets_the_same_page_signed_out()
    {
        using var anonymous = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var refused = await anonymous.PostAsync("/login", new FormUrlEncodedContent(
            [new("_handler", "login"), new("Input.Username", "owner"), new("Input.Password", "correct horse battery")]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var page = await refused.Content.ReadAsStringAsync();
        Assert.Contains("This page is out of date", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/login\"", page, StringComparison.Ordinal);
    }
}
