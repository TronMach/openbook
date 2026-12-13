using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Components.Search;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L22 S4's last two pieces: a permission set can hide items' own (list) prices on pages, reports and the API, and the
/// line picker shows the price a line would start at (<c>docs/dev/sales-access-plan.md</c>).
/// </summary>
public sealed partial class ListPriceHiddenTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private const string ListPrice = "123.45";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-list-price-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _setId;
    private Guid _itemId;
    private Guid _customerId;
    private string _repKey = "";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "list-price.db");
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
            new SetUpCompanyCommand("List Price Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Salespeople", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["inventory"] = UserRole.Standard, ["reports"] = UserRole.ViewOnly }, hideListPrice: true));
        _setId = set.Id;
        var rep = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("rep", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(rep.Id, set.Id));
        _repKey = (await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(rep.Id, "script"))).Token;
        var income = await In(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand("Sales", AccountType.Income, "4000")));
        _itemId = (await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Widget", ItemType.Service, income.Id, 123.45m)))).Id;
        _customerId = (await In(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Acme")))).Id;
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

    private HttpClient Rep()
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _repKey);
        return client;
    }

    /// <summary>
    /// Pricing lives under Products and services: the item list and the pricing page share tabs, the item's own page
    /// sets its price on each level, and a level opened from there leads back. None of it is for someone whose list
    /// prices are hidden.
    /// </summary>
    [Fact]
    public async Task An_items_page_sets_its_price_on_each_level_and_the_level_leads_back()
    {
        var pricing = (Func<Func<OpenBook.Application.Pricing.PricingService, Task<OpenBook.Domain.Pricing.PriceLevel>>, Task<OpenBook.Domain.Pricing.PriceLevel>>)(work =>
            In(sp => work(sp.GetRequiredService<OpenBook.Application.Pricing.PricingService>())));
        var wholesale = await pricing(s => s.CreateLevelAsync(new("Wholesale", OpenBook.Domain.Pricing.PriceLevelKind.PerItem)));
        var gold = await pricing(s => s.CreateLevelAsync(new("Gold", OpenBook.Domain.Pricing.PriceLevelKind.FixedPercent, -10m)));
        var owner = await SignInAsync("owner");

        // The tabs join the two pages.
        Assert.Contains("href=\"/pricing\"", await owner.GetStringAsync("/items"), StringComparison.Ordinal);
        Assert.Contains("href=\"/items\"", await owner.GetStringAsync("/pricing"), StringComparison.Ordinal);

        var item = await owner.GetStringAsync($"/items/{_itemId}");
        Assert.Contains("Prices by level", item, StringComparison.Ordinal);
        Assert.Contains($"name=\"l:{wholesale.Id}\"", item, StringComparison.Ordinal);
        Assert.DoesNotContain($"name=\"l:{gold.Id}\"", item, StringComparison.Ordinal);
        Assert.Contains("111.11", item, StringComparison.Ordinal); // Gold: 123.45 less 10%, to the cent.

        async Task<HttpResponseMessage> SaveAsync(HttpClient browser, string page, string typed) => await browser.PostAsync($"/pricing/items/{_itemId}/levels",
            new FormUrlEncodedContent([new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)), new($"l:{wholesale.Id}", typed)]));

        var saved = await SaveAsync(owner, item, "99.50");
        Assert.Equal($"/items/{_itemId}?levels=saved#levels", saved.Headers.Location?.OriginalString);
        Assert.Equal(99.5m, (await pricing(s => s.GetLevelAsync(wholesale.Id)!))!.LineFor(_itemId)!.Price);
        item = await owner.GetStringAsync($"/items/{_itemId}?levels=saved");
        Assert.Contains("Prices by level saved.", item, StringComparison.Ordinal);
        Assert.Contains("value=\"99.50\"", item, StringComparison.Ordinal);

        // A percent off works as it does on the level's own grid; something that isn't a price changes nothing.
        await SaveAsync(owner, item, "10% off");
        var line = (await pricing(s => s.GetLevelAsync(wholesale.Id)!))!.LineFor(_itemId)!;
        Assert.Equal((OpenBook.Domain.Pricing.PriceLevelLineKind.PercentOff, 10m), (line.Kind, line.Value));
        var wrong = await SaveAsync(owner, item, "cheap");
        Assert.Contains("levelError=", wrong.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.NotNull((await pricing(s => s.GetLevelAsync(wholesale.Id)!))!.LineFor(_itemId));

        // Blank: the item goes back to the price before the level.
        await SaveAsync(owner, item, "");
        Assert.Null((await pricing(s => s.GetLevelAsync(wholesale.Id)!))!.LineFor(_itemId));

        // The level, opened from the item, leads back to it, and only to a page of this site.
        var back = Uri.EscapeDataString($"/items/{_itemId}");
        var level = await owner.GetStringAsync($"/pricing/levels/{wholesale.Id}?back={back}");
        Assert.Contains($"href=\"/items/{_itemId}\"", level, StringComparison.Ordinal);
        Assert.Contains("Back to the item", level, StringComparison.Ordinal);
        foreach (var elsewhere in new[] { "//example.com/items/", "https://example.com/items/1", "/settings" })
        {
            var other = await owner.GetStringAsync($"/pricing/levels/{wholesale.Id}?back={Uri.EscapeDataString(elsewhere)}");
            Assert.DoesNotContain("Back to the item", other, StringComparison.Ordinal);
            if (elsewhere.Contains("example.com", StringComparison.Ordinal))
                Assert.DoesNotContain($"href=\"{elsewhere}\"", other, StringComparison.Ordinal);
        }

        // Hidden list prices: no card, and the save is refused.
        var rep = await SignInAsync("rep");
        var hidden = await rep.GetStringAsync($"/items/{_itemId}");
        Assert.DoesNotContain("Prices by level", hidden, StringComparison.Ordinal);
        var refused = await SaveAsync(rep, hidden, "1.00");
        Assert.Contains("reason=hide-list-price", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Null((await pricing(s => s.GetLevelAsync(wholesale.Id)!))!.LineFor(_itemId));
    }

    [Fact]
    public async Task A_set_that_hides_list_prices_leaves_them_out_of_pages_reports_and_the_api()
    {
        var owner = await SignInAsync("owner");
        var rep = await SignInAsync("rep");

        // The office sees the price; the salesperson doesn't, on any item page.
        Assert.Contains(ListPrice, await owner.GetStringAsync("/items"), StringComparison.Ordinal);
        foreach (var page in new[] { "/items", $"/items/{_itemId}", "/items/center", $"/items/center?id={_itemId}" })
        {
            var response = await rep.GetAsync(page);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(ListPrice, text, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"rate\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Quantity breaks", text, StringComparison.Ordinal);
        }

        // What shows or sets list prices is refused, with the reason.
        foreach (var page in new[] { "/pricing", "/items/batch", "/items/import", "/inventory/items.csv", "/reports/price-list" })
        {
            var refused = await rep.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Contains("reason=hide-list-price", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
        }

        Assert.Contains("list prices, and that shows or sets them", await rep.GetStringAsync("/access-denied?reason=hide-list-price"), StringComparison.Ordinal);

        // The product list loses its price column, on screen and exported.
        var report = await rep.GetStringAsync("/api/reports/product-list/table");
        Assert.DoesNotContain(ListPrice, report, StringComparison.Ordinal);
        Assert.Contains("Widget", report, StringComparison.Ordinal);
        var csv = await rep.GetStringAsync("/api/reports/product-list/export?format=csv");
        Assert.DoesNotContain("Price", csv.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains(ListPrice, await owner.GetStringAsync("/api/reports/product-list/table"), StringComparison.Ordinal);

        // The API: no price on the item, none in a quote's list price; price levels closed.
        var item = await Rep().GetFromJsonAsync<JsonElement>($"/api/items/{_itemId}");
        Assert.Equal(JsonValueKind.Null, item.GetProperty("rate").ValueKind);
        var quote = await Rep().GetFromJsonAsync<JsonElement>($"/api/pricing/quote?itemId={_itemId}&customerId={_customerId}");
        Assert.Equal(JsonValueKind.Null, quote.GetProperty("listPrice").ValueKind);
        Assert.Equal(123.45m, quote.GetProperty("price").GetDecimal());
        var levels = await Rep().GetAsync("/api/pricing/levels");
        Assert.Equal(HttpStatusCode.Forbidden, levels.StatusCode);
        Assert.Contains("auth.hide_list_price", await levels.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await Rep().GetAsync("/api/inventory/items/file")).StatusCode);

        // Saving the item through the API keeps the price they never saw.
        var saved = await Rep().PutAsJsonAsync($"/api/items/{_itemId}", new { name = "Widget, blue", type = "Service", incomeAccountId = item.GetProperty("incomeAccountId").GetGuid(), rate = 1m });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var stored = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Items.AsNoTracking().SingleAsync(i => i.Id == _itemId));
        Assert.Equal("Widget, blue", stored.Name);
        Assert.Equal(123.45m, stored.Rate);
    }

    [Fact]
    public async Task The_setting_is_saved_audited_and_signs_its_people_in_again()
    {
        var owner = await SignInAsync("owner");
        var page = await owner.GetStringAsync($"/settings/permission-sets/{_setId}");
        Assert.Contains("name=\"HideListPrice\" value=\"true\" checked", page, StringComparison.Ordinal);

        var rep = await SignInAsync("rep");
        Assert.Equal(HttpStatusCode.Redirect, (await rep.GetAsync("/pricing")).StatusCode);
        await In(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(_setId, "Salespeople", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["inventory"] = UserRole.Standard }, hideListPrice: false));

        // A change rotates the set's users' stamps, so the old session is over; signed in again, the price shows.
        Assert.Equal(HttpStatusCode.Redirect, (await rep.GetAsync("/items")).StatusCode);
        Assert.Contains(ListPrice, await (await SignInAsync("rep")).GetStringAsync("/items"), StringComparison.Ordinal);
        var audit = await In(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords.AsNoTracking()
            .Where(a => a.EntityId == _setId).OrderBy(a => a.Id).ToListAsync());
        Assert.Contains("\"HideListPrice\":true", audit[0].After, StringComparison.Ordinal);
        Assert.Contains("\"HideListPrice\":false", audit[^1].After, StringComparison.Ordinal);

    }

    [Fact]
    public void The_picker_shows_each_items_price_when_given_one()
    {
        var account = Guid.NewGuid();
        var items = new[]
        {
            Item.Create(new ItemDetails("Widget", ItemType.Service, account, 12.5m)),
            Item.Create(new ItemDetails("Gadget", ItemType.Service, account, 3m)),
        };

        Assert.All(PickerOptions.Items(items), o => Assert.Null(o.Price));
        var priced = PickerOptions.Items(items, i => i.Name == "Widget" ? 10m : null);
        Assert.Equal(Labels(10m), priced[0].Price);
        Assert.Null(priced[1].Price);

        // The price is shown, not searched: typing it finds nothing.
        Assert.Empty(PickerOptions.Filter(priced, "10"));
    }

    private static string Labels(decimal price) => OpenBook.Web.Components.Labels.Price(price);
}
