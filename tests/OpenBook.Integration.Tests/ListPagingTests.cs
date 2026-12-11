using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Sales;
using OpenBook.Web.Components;
using Xunit;

namespace OpenBook.Integration.Tests;

/// <summary>Lists drawn 100 rows at a time with a search over all of them (L20 E7).</summary>
public sealed partial class ListPagingTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-paging-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder);
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
        });
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    [Fact]
    public void Pages_and_searches_are_worked_out_from_every_row()
    {
        var rows = Enumerable.Range(1, 250).ToList();
        Assert.Equal(Enumerable.Range(1, 100), ListPaging.Page(rows, null).Rows);
        Assert.Equal(Enumerable.Range(201, 50), ListPaging.Page(rows, 3).Rows);
        // Past the end shows the last page; before the start, the first.
        Assert.Equal(3, ListPaging.Page(rows, 9).Number);
        Assert.Equal(1, ListPaging.Page(rows, -2).Number);
        Assert.Equal(1, ListPaging.Page(Array.Empty<int>(), 4).Number);

        Assert.True(ListPaging.Matches(null, "anything"));
        Assert.True(ListPaging.Matches("blue WIDGET", "Widget", "Blue, large"));
        Assert.True(ListPaging.Matches("cafe", "Café crème"));
        Assert.False(ListPaging.Matches("blue widget", "Widget", null));
        Assert.Null(ListPaging.Query("   "));
        Assert.Equal(200, ListPaging.Query(new string('x', 300))!.Length);
    }

    [Fact]
    public async Task Products_and_services_show_100_at_a_time_and_tick_all_that_match()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var income = await sp.GetRequiredService<Application.Accounts.AccountService>().CreateAsync(new Application.Accounts.CreateAccountCommand("Sales", AccountType.Income));
            var items = sp.GetRequiredService<ItemService>();
            for (var i = 1; i <= 230; i++)
                await items.CreateAsync(new ItemDetails($"Part {i:000}", ItemType.NonInventory, income.Id, i) { Category = i <= 120 ? "Bolts" : "Nuts" });
        }

        var first = await Read(browser, "/items");
        Assert.Contains("1–100 of 230", first, StringComparison.Ordinal);
        Assert.Contains(">Part 100<", first, StringComparison.Ordinal);
        Assert.DoesNotContain(">Part 101<", first, StringComparison.Ordinal);
        Assert.Contains("href=\"/items?page=2\"", first, StringComparison.Ordinal);

        var last = await Read(browser, "/items?page=3");
        Assert.Contains("201–230 of 230", last, StringComparison.Ordinal);
        Assert.Contains(">Part 230<", last, StringComparison.Ordinal);

        // The search runs over every item before the page is cut, and the page links keep it.
        var bolts = await Read(browser, "/items?q=bolts");
        Assert.Contains("1–100 of 120", bolts, StringComparison.Ordinal);
        Assert.Contains("href=\"/items?q=bolts&page=2\"", bolts, StringComparison.Ordinal);
        Assert.Contains("Tick all 120 that match", bolts, StringComparison.Ordinal);
        Assert.Contains("Nothing matches", await Read(browser, "/items?q=washers"), StringComparison.Ordinal);

        // "Tick all N that match" posts the filter, and the batch change finds all of them again.
        var review = await browser.PostAsync("/items/batch", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(bolts),
            ["_handler"] = "batch",
            ["Input.Back"] = "/items?q=bolts",
            ["Input.All"] = "true",
            ["Input.MatchQuery"] = "bolts",
            ["Input.MatchType"] = "",
            ["Input.MatchInactive"] = "",
        }));
        var page = await review.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        Assert.Equal(120, Regex.Count(page, "name=\"Input.Ids\""));
    }

    [Fact]
    public async Task Customers_and_the_center_list_page_and_search()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser);
        Guid late;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var customers = scope.ServiceProvider.GetRequiredService<CustomerService>();
            for (var i = 1; i <= 149; i++)
                await customers.CreateAsync(new CustomerDetails($"Customer {i:000}"));
            late = (await customers.CreateAsync(new CustomerDetails("Zebra Stores") { Email = "orders@zebra.example" })).Id;
        }

        var list = await Read(browser, "/customers");
        Assert.Contains("1–100 of 150", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Zebra Stores", list, StringComparison.Ordinal);
        Assert.Contains("Zebra Stores", await Read(browser, "/customers?page=2"), StringComparison.Ordinal);
        var found = await Read(browser, "/customers?q=zebra.example");
        Assert.Contains("1–1 of 1", found, StringComparison.Ordinal);

        // The center opens on the page of names holding the chosen customer.
        var center = await Read(browser, $"/customers/center?id={late}");
        Assert.Contains("<h2>Zebra Stores</h2>", center, StringComparison.Ordinal);
        Assert.Contains("101–150 of 150", center, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_search_that_finds_nothing_on_sales_or_purchases_says_so()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser);

        // Not "No estimates yet": the list may be full, only the search found nothing.
        var estimates = await Read(browser, "/sales?show=estimates&q=zzz");
        Assert.Contains("Nothing matches \"zzz\".", estimates, StringComparison.Ordinal);
        Assert.Contains("href=\"/sales?show=estimates\"", estimates, StringComparison.Ordinal);
        Assert.DoesNotContain("No estimates yet", estimates, StringComparison.Ordinal);
        Assert.Contains("No estimates yet", await Read(browser, "/sales?show=estimates"), StringComparison.Ordinal);
        Assert.Contains("Nothing matches \"zzz\".", await Read(browser, "/purchases?show=all-bills&q=zzz"), StringComparison.Ordinal);
    }

    // Blazor writes "–" as an entity: pages are read decoded.
    private static async Task<string> Read(HttpClient browser, string path) => WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private static string TokenIn(string page) => WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value);

    private static async Task SetUp(HttpClient browser)
    {
        var setup = await Read(browser, "/setup");
        var created = await browser.PostAsync("/setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "setup",
            ["Input.SetupCode"] = WebTestDatabase.SetupCode,
            ["__RequestVerificationToken"] = TokenIn(setup),
            ["Input.CompanyName"] = "Corner Shop",
            ["Input.FiscalYearStartMonth"] = "1",
            ["Input.HomeCurrency"] = "USD",
            ["Input.Username"] = "owner",
            ["Input.Password"] = "correct horse battery",
            ["Input.ConfirmPassword"] = "correct horse battery",
            ["Input.DefaultViewMode"] = "Full",
        }));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
    }
}
