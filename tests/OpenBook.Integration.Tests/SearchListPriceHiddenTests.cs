using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Search, the API's search and Go to anything for someone whose permission set hides items' list prices (L22 S4; audit
/// 2026-12-18, R3-1): no price beside an item, and typing a price doesn't find the items listed at it.
/// </summary>
public sealed partial class SearchListPriceHiddenTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-search-price-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _itemId;
    private string _hiderKey = "";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "search-price.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
        });
        _ = _app.Server;
        await In(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Search Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));

        // "hider": sales and inventory, items' list prices hidden.
        var hide = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Hide prices", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["inventory"] = UserRole.Standard }, hideListPrice: true));
        var hider = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("hider", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(hider.Id, hide.Id));
        _hiderKey = (await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(hider.Id, "script"))).Token;

        var income = await In(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand("Sales", AccountType.Income, "4000")));
        _itemId = (await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Widget", ItemType.Service, income.Id, 123.45m)))).Id;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private async Task<HttpClient> SignInAsync(string username)
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("Input.Username", username), new("Input.Password", Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    private static async Task<string> Get(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Search_page_hides_the_list_price_from_someone_whose_set_hides_it()
    {
        var hider = await SignInAsync("hider");
        // The item's own page leaves the price out (L22 S4)...
        Assert.DoesNotContain("123.45", await Get(hider, $"/items/{_itemId}"), StringComparison.Ordinal);
        // ...and so does Search.
        var search = await Get(hider, "/search?q=Widget");
        Assert.Contains("Widget", search, StringComparison.Ordinal);
        Assert.DoesNotContain("123.45", search, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_search_hides_the_list_price_from_someone_whose_set_hides_it()
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _hiderKey);
        var body = await Get(client, "/api/search?q=Widget");
        using var json = JsonDocument.Parse(body);
        var item = json.RootElement.GetProperty("hits").EnumerateArray().Single(h => h.GetProperty("title").GetString() == "Widget");
        Assert.Equal(JsonValueKind.Null, item.GetProperty("amount").ValueKind);
    }

    // Otherwise trying amounts would tell the price.
    [Fact]
    public async Task Typing_a_price_does_not_find_items_by_their_hidden_list_price()
    {
        var hider = await SignInAsync("hider");
        var go = await Get(hider, "/go/find?q=123.45");
        Assert.DoesNotContain($"/items/{_itemId}", go, StringComparison.Ordinal);
        var search = await Get(hider, "/search?q=123.45");
        Assert.DoesNotContain($"/items/{_itemId}", search, StringComparison.Ordinal);
    }

    // Everyone else is as before: the price beside the item, and the item found by it.
    [Fact]
    public async Task Others_still_see_and_find_items_by_their_price()
    {
        var owner = await SignInAsync("owner");
        Assert.Contains("123.45", await Get(owner, "/search?q=Widget"), StringComparison.Ordinal);
        Assert.Contains($"/items/{_itemId}", await Get(owner, "/search?q=123.45"), StringComparison.Ordinal);
        Assert.Contains($"/items/{_itemId}", await Get(owner, "/go/find?q=123.45"), StringComparison.Ordinal);
    }
}
