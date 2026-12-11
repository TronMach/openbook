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

namespace OpenBook.Integration.Tests;

/// <summary>
/// L22 S6 on the pages and the API: a salesperson's quote past their discount limit waits for approval, shows why, can't
/// be printed, and is approved by the office from its page (<c>docs/dev/sales-access-plan.md</c>).
/// </summary>
public sealed partial class DiscountApprovalWebTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-discounts-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _setId;
    private Guid _customerId;
    private Guid _itemId;
    private string _repKey = "";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "discounts.db");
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
            new SetUpCompanyCommand("Discount Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync(
            "Salespeople", null, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard }, maxDiscountPercent: 10m));
        _setId = set.Id;
        var rep = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("rep", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(rep.Id, set.Id));
        _repKey = (await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(rep.Id, "script"))).Token;
        var income = await In(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand("Sales", AccountType.Income, "4000")));
        _itemId = (await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Widget", ItemType.Service, income.Id, 100m)))).Id;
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

    [Fact]
    public async Task A_quote_past_the_limit_shows_why_and_is_approved_from_its_page()
    {
        var created = await Rep().PostAsJsonAsync("/api/sales/estimates", new
        {
            customerId = _customerId, date = OpenBook.Application.CompanyTime.Today, lines = new[] { new { itemId = _itemId, description = "Widgets", quantity = 2, rate = 80 } },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var quote = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = quote.GetProperty("id").GetGuid();
        Assert.Equal("Pending", quote.GetProperty("approval").GetString());
        Assert.Equal("rep", quote.GetProperty("approvalAskedBy").GetString());

        // Its PDF is refused, and only the office reaches the approvals.
        var pdf = await Rep().GetAsync($"/api/sales/estimates/{id}/pdf");
        Assert.Equal(HttpStatusCode.BadRequest, pdf.StatusCode);
        Assert.Contains("sales.not_approved", await pdf.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await Rep().GetAsync("/api/sales/approvals")).StatusCode);

        var owner = await SignInAsync("owner");
        Assert.Contains("Quotes and orders waiting for approval", await owner.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("Line 1 (Widgets): 2 at 80.00 is 20% below Acme", await owner.GetStringAsync("/sales/approvals"), StringComparison.Ordinal);
        var page = await owner.GetStringAsync($"/sales/estimates/{id}");
        Assert.Contains("Waiting for approval of its prices.", page, StringComparison.Ordinal);
        Assert.Contains("Line 1 (Widgets): 2 at 80.00 is 20% below Acme", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"/api/sales/estimates/{id}/pdf", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Turn into an invoice", page, StringComparison.Ordinal);

        var approve = await owner.PostAsync($"/sales/approvals/estimates/{id}", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("decision", "approve"), new("note", "Fine this once"), new("back", $"/sales/estimates/{id}"),
        ]));
        Assert.Equal($"/sales/estimates/{id}?done=approved", approve.Headers.Location!.OriginalString);
        var approved = await owner.GetStringAsync($"/sales/estimates/{id}");
        Assert.Contains("Prices approved by owner.", approved, StringComparison.Ordinal);
        Assert.Contains($"/api/sales/estimates/{id}/pdf", approved, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await Rep().GetAsync($"/api/sales/estimates/{id}/pdf")).StatusCode);
        Assert.Equal("Approved", (await Rep().GetFromJsonAsync<JsonElement>($"/api/sales/estimates/{id}")).GetProperty("approval").GetString());
    }

    [Fact]
    public async Task The_salesperson_sees_the_approval_greyed_out_and_the_limit_is_set_on_the_set_and_the_api()
    {
        var order = await Rep().PostAsJsonAsync("/api/sales/orders", new
        {
            customerId = _customerId, date = OpenBook.Application.CompanyTime.Today, lines = new[] { new { itemId = _itemId, description = "Widgets", quantity = 1, rate = 50 } },
        });
        Assert.Equal(HttpStatusCode.Created, order.StatusCode);
        var id = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var invoice = await Rep().PostAsJsonAsync($"/api/sales/orders/{id}/invoice", new { date = OpenBook.Application.CompanyTime.Today });
        Assert.Equal(HttpStatusCode.BadRequest, invoice.StatusCode);
        Assert.Contains("sales.not_approved", await invoice.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var rep = await SignInAsync("rep");
        var page = await rep.GetStringAsync($"/sales/orders/{id}");
        Assert.Contains("Waiting for approval of its prices.", page, StringComparison.Ordinal);
        Assert.Contains("unavailable-form", page, StringComparison.Ordinal);
        Assert.Contains("/access-denied", (await rep.GetAsync("/sales/approvals")).Headers.Location!.OriginalString, StringComparison.Ordinal);

        var owner = await SignInAsync("owner");
        Assert.Contains("value=\"10\"", await owner.GetStringAsync($"/settings/permission-sets/{_setId}"), StringComparison.Ordinal);

        // Through the API: null keeps the limit, noDiscountLimit takes it away.
        var admin = _app.CreateClient();
        var ownerId = await In(async sp => (await sp.GetRequiredService<OpenBookDbContext>().Users.SingleAsync(u => u.Username == "owner")).Id);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(ownerId, "admin"))).Token);
        var kept = await admin.PutAsJsonAsync($"/api/users/permission-sets/{_setId}", new { name = "Salespeople", levels = new { sales = "Standard" } });
        Assert.Equal(10m, (await kept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maxDiscountPercent").GetDecimal());
        var changed = await admin.PutAsJsonAsync($"/api/users/permission-sets/{_setId}", new { name = "Salespeople", levels = new { sales = "Standard" }, maxDiscountPercent = 15 });
        Assert.Equal(15m, (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maxDiscountPercent").GetDecimal());
        var removed = await admin.PutAsJsonAsync($"/api/users/permission-sets/{_setId}", new { name = "Salespeople", levels = new { sales = "Standard" }, noDiscountLimit = true });
        Assert.Equal(JsonValueKind.Null, (await removed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maxDiscountPercent").ValueKind);
    }
}
