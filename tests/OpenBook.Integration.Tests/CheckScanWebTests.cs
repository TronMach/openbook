using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Application.Sales;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L21 K1 on the pages: Sales → Scan checks uploads checks from customers into the document inbox, whose page checks a
/// check's own fields; a typed account number is kept only as its last four digits and keyed hash.
/// </summary>
public sealed partial class CheckScanWebTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private const string Account = "987654321012";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-checks-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _customerId;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "checks.db");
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
            new SetUpCompanyCommand("Check Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync(
            "Sales desk", null, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard }));
        var clerk = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("clerk", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(clerk.Id, set.Id));
        _customerId = (await In(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Ana Lopez")))).Id;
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

    private static string TokenOf(string page) => WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value);

    private async Task<HttpClient> SignInAsync(string username)
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", TokenOf(page)),
            new("Input.Username", username), new("Input.Password", Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient browser, string page)
    {
        var form = new MultipartFormDataContent { { new StringContent(TokenOf(page)), "__RequestVerificationToken" } };
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "check.jpg");
        return await browser.PostAsync("/sales/payments/scan", form);
    }

    [Fact]
    public async Task A_check_is_scanned_from_sales_and_checked_on_its_page()
    {
        var owner = await SignInAsync("owner");
        var home = await owner.GetStringAsync("/sales/payments/new");
        Assert.Contains("href=\"/sales/payments/scan\"", home, StringComparison.Ordinal);

        var scan = await owner.GetStringAsync("/sales/payments/scan");
        Assert.Contains("Checks are read with Claude", scan, StringComparison.Ordinal);
        Assert.Contains("No checks waiting.", scan, StringComparison.Ordinal);

        var uploaded = await UploadAsync(owner, scan);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var at = uploaded.Headers.Location!.OriginalString;
        Assert.StartsWith("/documents/", at, StringComparison.Ordinal);

        var page = await owner.GetStringAsync(at);
        Assert.Contains("Check from a customer", page, StringComparison.Ordinal);
        Assert.Contains("name=\"routingNumber\"", page, StringComparison.Ordinal);
        Assert.Contains("Record the payment", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Read again on the server", page, StringComparison.Ordinal);
        Assert.Contains("Nothing was read from this check.", page, StringComparison.Ordinal);

        var saved = await owner.PostAsync($"{at}/check", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", TokenOf(page)), new("partyId", _customerId.ToString()), new("party", "Ana Lopez"),
            new("number", "1042"), new("date", "2026-12-01"), new("total", "125.50"), new("amountInWords", "One hundred twenty-five and 50/100"),
            new("routingNumber", "021000021"), new("accountNumber", Account),
        ]));
        Assert.Equal($"{at}?done=saved", saved.Headers.Location?.OriginalString);

        var check = await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync());
        Assert.Equal((DocumentKind.CustomerCheck, _customerId, 125.50m, "021000021", "1012"), (check.Kind, check.CustomerId, check.Total, check.RoutingNumber, check.PayerAccountLast4));
        Assert.True(PayerAccounts.IsHash(check.PayerAccountHash));
        var after = await owner.GetStringAsync(at);
        Assert.Contains("ending in 1012", after, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, after, StringComparison.Ordinal);

        // It waits on the scan page until it's dealt with.
        Assert.Contains("Ana Lopez", await owner.GetStringAsync("/sales/payments/scan"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Someone_who_works_only_in_sales_can_scan_checks()
    {
        var clerk = await SignInAsync("clerk");
        var scan = await clerk.GetAsync("/sales/payments/scan");
        Assert.Equal(HttpStatusCode.OK, scan.StatusCode);
        var uploaded = await UploadAsync(clerk, await scan.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        Assert.Equal(1, await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.CountAsync(d => d.Kind == DocumentKind.CustomerCheck)));
    }

    [Fact]
    public async Task The_checks_page_and_the_scan_list_show_who_sent_it_and_what_it_pays()
    {
        var income = await In(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Service Revenue", OpenBook.Domain.Accounts.AccountType.Income, "4000")));
        var item = await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Service", ItemType.Service, income.Id, 1m)));
        var invoice = await In(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(_customerId, new DateOnly(2026, 11, 2),
            [new SalesLineDraft(item.Id, "Work", 1m, 125.50m)])));
        var other = (await In(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Bea Lopez")))).Id;

        var owner = await SignInAsync("owner");
        var uploaded = await UploadAsync(owner, await owner.GetStringAsync("/sales/payments/scan"));
        var at = uploaded.Headers.Location!.OriginalString;
        var page = await owner.GetStringAsync(at);
        Assert.Contains("No payer was read", page, StringComparison.Ordinal);

        // The fields typed as read: the name and amount find Ana and her invoice.
        await owner.PostAsync($"{at}/check", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", TokenOf(page)), new("party", "Ana Lopez"), new("number", "1042"), new("total", "125.50"),
            new("routingNumber", "021000021"), new("accountNumber", Account),
        ]));
        page = await owner.GetStringAsync(at);
        Assert.Contains("The name on the check is this customer", page, StringComparison.Ordinal);
        Assert.Contains("One open invoice is for exactly this amount.", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/sales/invoices/{invoice.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("remembers the account ending 1012", page, StringComparison.Ordinal);
        Assert.Contains($"Invoice {invoice.Number}", await owner.GetStringAsync("/sales/payments/scan"), StringComparison.Ordinal);

        // Choosing a customer from the suggestion makes it the check's and remembers the account.
        var chosen = await owner.PostAsync($"{at}/check/payer", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", TokenOf(page)), new("customerId", other.ToString())]));
        Assert.Equal($"{at}?done=payer", chosen.Headers.Location?.OriginalString);
        Assert.Equal(other, (await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync())).CustomerId);
        Assert.Equal(other, (await In(sp => sp.GetRequiredService<OpenBookDbContext>().CheckPayerLinks.AsNoTracking().SingleAsync())).CustomerId);

        // The API gives the suggestion too: Bea now by the account remembered, with nothing open.
        var ownerId = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Users.Where(u => u.Username == "owner").Select(u => u.Id).SingleAsync());
        var key = await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(ownerId, "checks"));
        var api = _app.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Token);
        var json = await api.GetStringAsync($"/api{at}/check/suggestion");
        Assert.Contains("\"payerRule\":\"sameAccount\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"customerId\":\"{other}\"", json, StringComparison.Ordinal);
        Assert.Contains("\"invoiceRule\":\"none\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, json, StringComparison.Ordinal);
        var put = await api.PutAsJsonAsync($"/api{at}/check/payer", new { customerId = _customerId });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
    }
}
