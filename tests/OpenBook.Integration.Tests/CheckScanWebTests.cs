using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenBook.Application.Companies;
using OpenBook.Application.Documents;
using OpenBook.Application.Nonprofit;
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

    /// <summary>What Tesseract would read off a check on this server (L21 K6).</summary>
    private readonly FakeCheckText _checkText = new();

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
            b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<ICheckTextReader>(_checkText)));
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

    private static Task<HttpResponseMessage> UploadAsync(HttpClient browser, string page) => UploadAsync(browser, page, TestChecks.Photo());

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient browser, string page, byte[] photo)
    {
        var form = new MultipartFormDataContent { { new StringContent(TokenOf(page)), "__RequestVerificationToken" } };
        var file = new ByteArrayContent(photo);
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
        Assert.Contains("Checks are read best with Claude", scan, StringComparison.Ordinal);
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

    // L21 K3: recording a check.

    /// <summary>A check typed in as read (no reading here): Ana's, for the amount, with her account.</summary>
    private async Task<CapturedDocument> CheckAsync(decimal amount, string memo = "Thank you")
    {
        var check = await In(sp => sp.GetRequiredService<DocumentCaptureService>().UploadAsync(DocumentKind.CustomerCheck, "check.jpg", new MemoryStream(TestChecks.Photo()), false));
        return await In(sp => sp.GetRequiredService<DocumentCaptureService>().ReviewCheckAsync(check.Id, new CheckReviewCommand(
            new CheckReview("Ana Lopez", _customerId, "1042", new DateOnly(2026, 11, 28), amount, null, null, memo, "First Bank", "021000021"), Account)));
    }

    private async Task<Guid> InvoiceAsync(decimal amount)
    {
        var income = await In(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Service Revenue", OpenBook.Domain.Accounts.AccountType.Income, "4000")));
        var item = await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Service", ItemType.Service, income.Id, 1m)));
        return (await In(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(_customerId, new DateOnly(2026, 11, 2),
            [new SalesLineDraft(item.Id, "Work", 1m, amount)])))).Id;
    }

    private Task<OpenBook.Domain.Accounts.Account> UndepositedAsync() =>
        In(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Undeposited Funds", OpenBook.Domain.Accounts.AccountType.OtherCurrentAsset, "1200")));

    [Fact]
    public async Task Record_payment_opens_the_receive_payment_form_filled_in_from_the_check()
    {
        var invoice = await InvoiceAsync(125.50m);
        var undeposited = await UndepositedAsync();
        var check = await CheckAsync(125.50m);
        var owner = await SignInAsync("owner");

        // The check's page and the scan list offer Record payment.
        Assert.Contains($"href=\"/sales/payments/new?check={check.Id}\"", await owner.GetStringAsync($"/documents/{check.Id}"), StringComparison.Ordinal);
        Assert.Contains($"href=\"/sales/payments/new?check={check.Id}\"", await owner.GetStringAsync("/sales/payments/scan"), StringComparison.Ordinal);

        // The form, as first drawn: the check beside it, the reference, method and memo filled in, the invoice paid, into Undeposited Funds.
        var form = await owner.GetStringAsync($"/sales/payments/new?check={check.Id}");
        Assert.Contains("From a scanned check", form, StringComparison.Ordinal);
        Assert.Contains("value=\"1042\"", form, StringComparison.Ordinal);
        Assert.Contains("Check dated", form, StringComparison.Ordinal);
        Assert.Contains("Thank you", form, StringComparison.Ordinal);
        Assert.Contains("value=\"125.50\"", form, StringComparison.Ordinal);
        Assert.Matches($"<option value=\"{undeposited.Id}\" selected", form);
        Assert.Contains($"value=\"{OpenBook.Application.CompanyTime.Today:yyyy-MM-dd}\"", form, StringComparison.Ordinal);
        var file = await In(sp => sp.GetRequiredService<OpenBook.Application.Attachments.AttachmentService>().ListAsync(DocumentCaptureService.EntityType, check.Id));
        Assert.Contains($"src=\"/attachments/{Assert.Single(file).Id}\"", form, StringComparison.Ordinal);
        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().CustomerPayments.CountAsync()));
        _ = invoice;

        // Someone who works only in sales sees the check's picture too, though not other documents'.
        var clerk = await SignInAsync("clerk");
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync($"/attachments/{file[0].Id}")).StatusCode);
        var bill = await In(sp => sp.GetRequiredService<DocumentCaptureService>().UploadAsync(DocumentKind.VendorInvoice, "bill.jpg", new MemoryStream([0xFF, 0xD8, 0xFF, 0xE0, 9]), false));
        var billFile = Assert.Single(await In(sp => sp.GetRequiredService<OpenBook.Application.Attachments.AttachmentService>().ListAsync(DocumentCaptureService.EntityType, bill.Id)));
        Assert.NotEqual(HttpStatusCode.OK, (await clerk.GetAsync($"/attachments/{billFile.Id}")).StatusCode);

        // A check already recorded isn't filled in again.
        await In(sp => sp.GetRequiredService<DocumentConversionService>().RecordPaymentAsync(check.Id, new ReceivePaymentCommand(_customerId,
            OpenBook.Application.CompanyTime.Today, undeposited.Id, [new ApplyToInvoice(invoice, 125.50m)], "1042", null, 125.50m, PaymentMethod.Check)));
        var again = await owner.GetStringAsync($"/sales/payments/new?check={check.Id}");
        Assert.Contains("That check has already been recorded.", again, StringComparison.Ordinal);
        Assert.DoesNotContain("From a scanned check", again, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_payment_recorded_from_a_check_shows_the_check_and_opens_it_once_the_bank_returns_it()
    {
        var bank = await In(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Checking", OpenBook.Domain.Accounts.AccountType.Bank, "1000")));
        var check = await CheckAsync(60m);
        var payment = await In(sp => sp.GetRequiredService<DocumentConversionService>().RecordPaymentAsync(check.Id, new ReceivePaymentCommand(_customerId,
            OpenBook.Application.CompanyTime.Today, bank.Id, [], "1042", null, 60m, PaymentMethod.Check)));
        var owner = await SignInAsync("owner");

        var page = await owner.GetStringAsync($"/sales/payments/{payment.Id}");
        Assert.Contains("The scanned check", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"scanned-check\" open", page, StringComparison.Ordinal);
        var copy = Assert.Single(await In(sp => sp.GetRequiredService<OpenBook.Application.Attachments.AttachmentService>().ListAsync("payment", payment.Id)));
        Assert.Contains($"src=\"/attachments/{copy.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("ending in 1012", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/sales/payments/{payment.Id}\"", await owner.GetStringAsync($"/documents/{check.Id}"), StringComparison.Ordinal);

        await In(sp => sp.GetRequiredService<PaymentService>().ReturnAsync(payment.Id, OpenBook.Application.CompanyTime.Today, 0m, null, "Insufficient funds"));
        var returned = await owner.GetStringAsync($"/sales/payments/{payment.Id}");
        Assert.Contains("Returned by the bank", returned, StringComparison.Ordinal);
        Assert.Contains("id=\"scanned-check\" open", returned, StringComparison.Ordinal);
        Assert.Contains($"src=\"/attachments/{copy.Id}\"", returned, StringComparison.Ordinal);
    }

    // L21 K5: depositing scanned checks.

    [Fact]
    public async Task Make_deposit_picks_the_checks_scanned_today_and_the_deposit_shows_them_with_a_slip()
    {
        var bank = await In(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Checking", OpenBook.Domain.Accounts.AccountType.Bank, "1000")));
        var undeposited = await UndepositedAsync();
        var check = await CheckAsync(60m);
        var payment = await In(sp => sp.GetRequiredService<DocumentConversionService>().RecordPaymentAsync(check.Id, new ReceivePaymentCommand(_customerId,
            OpenBook.Application.CompanyTime.Today, undeposited.Id, [], "1042", null, 60m, PaymentMethod.Check)));
        var cash = await In(sp => sp.GetRequiredService<PaymentService>().ReceiveAsync(new ReceivePaymentCommand(_customerId,
            OpenBook.Application.CompanyTime.Today, undeposited.Id, [], null, null, 15m, PaymentMethod.Cash)));
        var owner = await SignInAsync("owner");

        // The form offers the scanned check as a pick, and marks its row.
        var form = await owner.GetStringAsync("/banking/deposits/new");
        Assert.Contains("Checks scanned today (1)", form, StringComparison.Ordinal);
        Assert.Contains("title=\"Recorded from a scanned check\"", form, StringComparison.Ordinal);
        Assert.DoesNotContain("Every scanned check", form, StringComparison.Ordinal);

        var deposit = await In(sp => sp.GetRequiredService<DepositService>().DepositAsync(new MakeDepositCommand(bank.Id, OpenBook.Application.CompanyTime.Today,
            [(OpenBook.Domain.Sales.DepositedKind.Payment, payment.Id), (OpenBook.Domain.Sales.DepositedKind.Payment, cash.Id)])));

        // The deposit shows the check from the payment's copy, and links its slip.
        var page = await owner.GetStringAsync($"/banking/deposits/{deposit.Id}");
        Assert.Contains("Scanned checks (1)", page, StringComparison.Ordinal);
        var copy = Assert.Single(await In(sp => sp.GetRequiredService<OpenBook.Application.Attachments.AttachmentService>().ListAsync("payment", payment.Id)));
        Assert.Contains($"src=\"/attachments/{copy.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/banking/deposits/{deposit.Id}/slip\"", page, StringComparison.Ordinal);
        var slip = await owner.GetAsync($"/banking/deposits/{deposit.Id}/slip");
        Assert.Equal(("application/pdf", "%PDF"), (slip.Content.Headers.ContentType?.MediaType, System.Text.Encoding.ASCII.GetString(await slip.Content.ReadAsByteArrayAsync(), 0, 4)));

        // Someone who works only in banking sees what was read but not the picture, which is the payment's (sales).
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync(
            "Bank desk", null, new Dictionary<string, UserRole> { ["banking"] = UserRole.Standard }));
        var teller = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("teller", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(teller.Id, set.Id));
        var seen = await (await SignInAsync("teller")).GetStringAsync($"/banking/deposits/{deposit.Id}");
        Assert.Contains("Scanned checks (1)", seen, StringComparison.Ordinal);
        Assert.DoesNotContain($"src=\"/attachments/{copy.Id}\"", seen, StringComparison.Ordinal);
        Assert.Matches("class=\"unavailable\"[^>]*>Open the payment", seen);
    }

    [Fact]
    public async Task In_the_nonprofit_edition_record_gift_fills_in_the_gift_form_and_its_post_records_the_check()
    {
        await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.Nonprofit);
            return await db.SaveChangesAsync();
        });
        var undeposited = await UndepositedAsync();
        var check = await CheckAsync(250m);
        var owner = await SignInAsync("owner");
        Assert.Contains($"href=\"/nonprofit/gifts/new?check={check.Id}\"", await owner.GetStringAsync($"/documents/{check.Id}"), StringComparison.Ordinal);

        var form = await owner.GetStringAsync($"/nonprofit/gifts/new?check={check.Id}");
        Assert.Contains("From a scanned check", form, StringComparison.Ordinal);
        Assert.Contains($"name=\"checkId\" value=\"{check.Id}\"", form, StringComparison.Ordinal);
        Assert.Matches($"<option value=\"{_customerId}\" selected", form);
        Assert.Matches($"<option value=\"{undeposited.Id}\" selected", form);
        Assert.Matches("<option value=\"Check\" selected", form);
        Assert.Contains("value=\"250.00\"", form, StringComparison.Ordinal);

        var posted = await owner.PostAsync("/nonprofit/gifts", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", TokenOf(form)), new("checkId", check.Id.ToString()), new("donorId", _customerId.ToString()),
            new("amount", "250.00"), new("date", OpenBook.Application.CompanyTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), new("kind", "Cash"),
            new("debitAccountId", undeposited.Id.ToString()), new("method", "Check"), new("reference", "1042"),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        var at = posted.Headers.Location!.OriginalString;
        Assert.StartsWith("/nonprofit/gifts/", at, StringComparison.Ordinal);
        var done = await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id));
        Assert.Equal((CapturedDocumentStatus.Done, GiftService.DonationEntity), (done.Status, done.ResultType));
        Assert.Equal(at, $"/nonprofit/gifts/{done.ResultId}");
        Assert.Contains("The scanned check", await owner.GetStringAsync(at), StringComparison.Ordinal);

        // Posting the same check again is refused and goes back to the form.
        var again = await owner.PostAsync("/nonprofit/gifts", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", TokenOf(form)), new("checkId", check.Id.ToString()), new("donorId", _customerId.ToString()),
            new("amount", "250.00"), new("kind", "Cash"), new("debitAccountId", undeposited.Id.ToString()),
        ]));
        Assert.Contains($"check={check.Id}", again.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("error=", again.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_api_records_a_check_as_a_payment()
    {
        var undeposited = await UndepositedAsync();
        var check = await CheckAsync(80m);
        var ownerId = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Users.Where(u => u.Username == "owner").Select(u => u.Id).SingleAsync());
        var key = await In(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(ownerId, "checks"));
        var api = _app.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Token);

        var response = await api.PostAsJsonAsync($"/api/documents/{check.Id}/payment", new
        {
            customerId = _customerId, date = OpenBook.Application.CompanyTime.Today, depositAccountId = undeposited.Id, applications = Array.Empty<object>(),
            reference = "1042", amount = 80m, method = "Check",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var payment = await In(sp => sp.GetRequiredService<OpenBookDbContext>().CustomerPayments.AsNoTracking().SingleAsync());
        Assert.Equal($"/api/sales/payments/{payment.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal((80m, undeposited.Id), (payment.Amount, payment.DepositAccountId));
        Assert.Equal(CapturedDocumentStatus.Done, (await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsJsonAsync($"/api/documents/{check.Id}/payment", new
        {
            customerId = _customerId, date = OpenBook.Application.CompanyTime.Today, depositAccountId = undeposited.Id, applications = Array.Empty<object>(), amount = 80m,
        })).StatusCode);
    }

    /// <summary>Several files in one post from Scan checks (L21 K4).</summary>
    private static async Task<HttpResponseMessage> UploadManyAsync(HttpClient browser, string page, params string[] names)
    {
        var form = new MultipartFormDataContent { { new StringContent(TokenOf(page)), "__RequestVerificationToken" } };
        for (var i = 0; i < names.Length; i++)
        {
            var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, (byte)i]);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "file", names[i]);
        }

        return await browser.PostAsync("/sales/payments/scan", form);
    }

    [Fact]
    public async Task A_stack_of_checks_goes_to_its_review_list_with_next_to_check_and_its_totals()
    {
        var owner = await SignInAsync("owner");
        var uploaded = await UploadManyAsync(owner, await owner.GetStringAsync("/sales/payments/scan"), "first.jpg", "second.jpg");
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var at = uploaded.Headers.Location!.OriginalString;
        Assert.Matches(@"^/sales/payments/scan/[0-9a-f-]{36}\?uploaded=2$", at);
        var checks = await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().OrderBy(d => d.StackIndex).ToListAsync());
        Assert.Equal(["first.jpg", "second.jpg"], checks.Select(c => c.FileName));

        var page = await owner.GetStringAsync(at);
        Assert.Contains("2 checks were found and read.", page, StringComparison.Ordinal);
        Assert.Contains("Still to record", page, StringComparison.Ordinal);
        // Next to check opens the first one's form filled in; each row records its own.
        Assert.Contains($"href=\"/sales/payments/new?check={checks[0].Id}\">Next to check", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/sales/payments/new?check={checks[1].Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("Recent uploads", await owner.GetStringAsync("/sales/payments/scan"), StringComparison.Ordinal);
        // The check's own page steps through its upload.
        var first = await owner.GetStringAsync($"/documents/{checks[0].Id}");
        Assert.Contains($"href=\"/documents/{checks[1].Id}\">Next to check", first, StringComparison.Ordinal);
        Assert.Contains($"href=\"/sales/payments/scan/{checks[0].StackId}\"", first, StringComparison.Ordinal);

        // Someone who works only in sales reviews it too; a picture inside a PDF is only for PDFs.
        var clerk = await SignInAsync("clerk");
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync(at.Split('?')[0])).StatusCode);
        var file = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Attachments.AsNoTracking().FirstAsync(a => a.EntityId == checks[0].Id));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/attachments/{file.Id}/picture")).StatusCode);
        Assert.Contains("That upload of checks doesn", await owner.GetStringAsync($"/sales/payments/scan/{Guid.NewGuid()}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gift_recorded_from_a_stack_goes_back_to_its_review_list()
    {
        await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.Nonprofit);
            return await db.SaveChangesAsync();
        });
        var undeposited = await UndepositedAsync();
        var owner = await SignInAsync("owner");
        var at = (await UploadManyAsync(owner, await owner.GetStringAsync("/sales/payments/scan"), "first.jpg", "second.jpg")).Headers.Location!.OriginalString.Split('?')[0];
        var check = await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync(d => d.StackIndex == 1));

        var form = await owner.GetStringAsync($"/nonprofit/gifts/new?check={check.Id}");
        var posted = await owner.PostAsync("/nonprofit/gifts", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", TokenOf(form)), new("checkId", check.Id.ToString()), new("donorId", _customerId.ToString()),
            new("amount", "75.00"), new("date", OpenBook.Application.CompanyTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), new("kind", "Cash"),
            new("debitAccountId", undeposited.Id.ToString()), new("method", "Check"),
        ]));
        var back = posted.Headers.Location!.OriginalString;
        Assert.StartsWith($"{at}?done=gift&record=", back, StringComparison.Ordinal);
        var page = await owner.GetStringAsync(back);
        Assert.Contains("The gift is recorded.", page, StringComparison.Ordinal);
        Assert.Equal(75m, (await In(sp => sp.GetRequiredService<OpenBookDbContext>().CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id))).RecordedAmount);
    }

    [Fact]
    public async Task A_check_read_on_this_computer_asks_for_the_amount_flags_the_routing_number_and_the_same_file_again_links_to_the_first()
    {
        _checkText.Printed = CheckSafeguardTests.Printed;
        // One digit off a real routing number: its checksum fails.
        _checkText.Micr = $"A021000022A {Account}C 1001";
        var owner = await SignInAsync("owner");
        var photo = TestChecks.Photo();

        var scan = await owner.GetStringAsync("/sales/payments/scan");
        Assert.Contains("id=\"read-here\"", scan, StringComparison.Ordinal);
        var uploaded = await UploadAsync(owner, scan, photo);
        Assert.Equal(HttpStatusCode.Redirect, uploaded.StatusCode);
        var page = await owner.GetStringAsync(uploaded.Headers.Location!.OriginalString);
        Assert.Contains("id=\"type-amount\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"routing-checksum\"", page, StringComparison.Ordinal);
        Assert.Contains("Read again on this computer", page, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, page, StringComparison.Ordinal);

        // The same file again is refused, and Scan checks links to the first.
        var again = await UploadAsync(owner, await owner.GetStringAsync("/sales/payments/scan"), photo);
        var location = again.Headers.Location!.OriginalString;
        Assert.StartsWith("/sales/payments/scan?", location, StringComparison.Ordinal);
        Assert.Contains("copy=", location, StringComparison.Ordinal);
        var refused = await owner.GetStringAsync(location);
        Assert.Contains("id=\"check-copies\"", refused, StringComparison.Ordinal);
        Assert.Contains("waiting to be recorded", refused, StringComparison.Ordinal);
        Assert.Single(await In(sp => sp.GetRequiredService<DocumentCaptureService>().ListAsync()), d => d.Kind == DocumentKind.CustomerCheck);
    }
}
