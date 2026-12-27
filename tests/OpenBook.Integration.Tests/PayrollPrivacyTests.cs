using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Application.Webhooks;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Email;
using OpenBook.Domain.Payroll;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// What someone is paid stays with those who may open payroll: the audit log, the copy of every email, webhooks for every
/// event, files while payroll is off, and what a browser keeps of a download.
/// </summary>
public sealed partial class PayrollPrivacyTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-payroll-privacy-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _checking, _employee, _paycheck;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "privacy.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
            b.ConfigureServices(s => s.AddSingleton<IWebhookSender>(new RecordingWebhookSender()));
        });
        _ = _app.Server;
        await In<CompanySetupService, object?>(async s =>
        {
            await s.SetUpAsync(new SetUpCompanyCommand("Peachtree Bakery", BusinessType.SoleProprietorship, "USD", 1, "owner", Password));
            return null;
        });
        _checking = (await In<AccountService, Account>(s => s.CreateAsync(new CreateAccountCommand("Payroll Checking", AccountType.Bank)))).Id;
        await In<PayrollService, object?>(async s => { await s.SetOnAsync(true); return null; });
        _employee = (await In<PayrollService, Employee>(s => s.CreateEmployeeAsync(
            new EmployeeDetails("Zelda", "Quillfeather", "77 Canary Lane\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Hourly, 73.19m, PayFrequency.Weekly,
                DefaultHours: 40m, BirthDate: new DateOnly(1990, 1, 1), Email: "zelda@home.test"), "123-45-6789",
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)))).Id;
        _paycheck = await PayAsync(new DateOnly(2026, 12, 4));
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private async Task<Guid> PayAsync(DateOnly day)
    {
        var draft = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(_employee, day.AddDays(-6), day, day, 40m)));
        return (await In<PayrollService, Paycheck>(s => s.ApproveAsync(draft.Id, _checking, null))).Id;
    }

    private async Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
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

    private async Task<HttpClient> WithSetAsync(string name, Dictionary<string, UserRole> levels)
    {
        var set = await In<PermissionSetService, PermissionSet>(s => s.CreateAsync(name + " set", null, levels));
        var user = await In<UserService, User>(s => s.CreateAsync(name, Password, UserRole.ViewOnly));
        await In<UserService, User>(s => s.AssignPermissionSetAsync(user.Id, set.Id));
        return await SignInAsync(name);
    }

    /// <summary>Every area of the books at accountant level; payroll at the level given.</summary>
    private static Dictionary<string, UserRole> Books(UserRole? payroll = null)
    {
        var levels = ApiScopes.Areas.Keys.Where(a => a != "payroll").ToDictionary(a => a, _ => UserRole.Accountant);
        if (payroll is { } level)
            levels["payroll"] = level;
        return levels;
    }

    [Fact]
    public async Task The_audit_log_leaves_payroll_out_for_people_without_payroll()
    {
        await In<PayrollBenefitService, EmployeeBenefit>(s => s.SaveAsync(_employee, null,
            new EmployeeBenefitCommand(PayLineKind.Garnishment, BenefitMethod.Amount, 111.37m, null, "Child support ORDER-77421", null, null)));
        string[] addresses = ["/audit?entityType=employee", $"/audit?entityId={_employee}", $"/audit?entityId={_paycheck}", "/api/audit?entityType=employee", $"/api/audit?entityId={_employee}",
            $"/api/audit?entityId={_paycheck}", "/api/audit?entityType=paycheck"];

        // Reading payroll takes accountant level there, on the payroll pages as here.
        foreach (var browser in new[] { await WithSetAsync("bookkeeper", Books()), await WithSetAsync("lookon", Books(UserRole.Standard)) })
        {
            foreach (var address in addresses)
            {
                var found = await browser.GetStringAsync(address);
                foreach (var secret in new[] { "Quillfeather", "zelda@home.test", "ORDER-77421", "73.19" })
                    Assert.DoesNotContain(secret, found, StringComparison.Ordinal);
            }

            var log = await browser.GetStringAsync("/audit");
            Assert.DoesNotContain("value=\"paycheck\"", log, StringComparison.Ordinal);
            Assert.DoesNotContain("ORDER-77421", log, StringComparison.Ordinal);
            // The rest of the log is there as before.
            Assert.Contains("value=\"company\"", log, StringComparison.Ordinal);
            Assert.Contains("Payroll Checking", await browser.GetStringAsync("/audit?entityType=account"), StringComparison.Ordinal);
        }

        await In<UserService, User>(s => s.CreateAsync("accountant", Password, UserRole.Accountant));
        foreach (var browser in new[] { await SignInAsync("accountant"), await WithSetAsync("payclerk", Books(UserRole.Accountant)) })
        {
            Assert.Contains("ORDER-77421", await browser.GetStringAsync("/audit?entityType=employee"), StringComparison.Ordinal);
            Assert.Contains("Quillfeather", await browser.GetStringAsync($"/api/audit?entityId={_paycheck}"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Pay_stubs_and_w2s_go_to_the_employee_alone()
    {
        await In<EmailService, EmailSettings>(s => s.SaveSettingsAsync(new EmailSettingsCommand(
            EmailDelivery.Folder, null, 587, SmtpSecurity.Auto, null, null, false, "books@company.test", "Peachtree Bakery", "sales-team@company.test")));
        var folder = _app.Services.GetRequiredService<OpenBookStorage>().MailDirectory;
        var before = Directory.Exists(folder) ? Directory.GetFiles(folder).ToHashSet() : [];
        async Task<string> HeadersOfNew()
        {
            var file = Assert.Single(Directory.GetFiles(folder), f => !before.Contains(f));
            before.Add(file);
            var headers = string.Join('\n', (await File.ReadAllLinesAsync(file)).TakeWhile(l => l.Length > 0));
            File.Delete(file);
            return headers;
        }

        var stub = new EmailSource(EmailKind.PayStub, _paycheck);
        await In<EmailService, EmailRun>(s => s.SendEachAsync([stub]));
        var headers = await HeadersOfNew();
        Assert.Contains("zelda@home.test", headers, StringComparison.Ordinal);
        Assert.DoesNotContain("sales-team@company.test", headers, StringComparison.Ordinal);

        await In<EmailService, object?>(async s =>
        {
            await s.SendWordedAsync(EmailKind.W2Copy, "zelda@home.test", new Dictionary<string, string> { ["employee"] = "Zelda", ["year"] = "2026", ["company"] = "Peachtree Bakery" },
                [], null, PayrollService.EmployeeEntity, _employee);
            return null;
        });
        Assert.DoesNotContain("sales-team@company.test", await HeadersOfNew(), StringComparison.Ordinal);

        // Everything else is copied as before.
        await In<EmailService, object?>(async s => { await s.SendTestAsync("pat@example.test"); return null; });
        Assert.Contains("sales-team@company.test", await HeadersOfNew(), StringComparison.Ordinal);

        // A test of the message goes to whoever asks for it, never to the shared from address for want of theirs.
        var draft = await In<EmailService, EmailDraft>(s => s.DraftAsync(stub));
        var refused = await Assert.ThrowsAsync<Domain.Common.DomainException>(() => In<EmailService, string>(s => s.SendTestAsync(stub, draft)));
        Assert.Equal("email.test_needs_own_address", refused.Code);
    }

    [Fact]
    public async Task A_webhook_gets_payroll_only_when_it_names_it()
    {
        (string Events, bool Paychecks, bool Entries, bool Accounts)[] hooks =
        [
            ("*", false, false, true),
            ("*.created, *.posted", false, false, true),
            ("*, paycheck.*", true, false, true),
            ("*, journal_entry.*", false, true, true),
            ("paycheck.created", true, false, false),
        ];
        var ids = new List<Guid>();
        foreach (var hook in hooks)
            ids.Add((await In<WebhookService, CreatedWebhook>(s => s.CreateAsync("https://hooks.example.com/x", hook.Events, null))).Subscription.Id);
        await PayAsync(new DateOnly(2026, 12, 18));
        await In<AccountService, Account>(s => s.CreateAsync(new CreateAccountCommand("Petty Cash", AccountType.Bank)));

        // The app's own dispatcher takes them up every few seconds.
        var last = await In<IWebhookStore, long>(s => s.LatestAuditIdAsync(default));
        for (var tries = 0; await In<OpenBookDbContext, bool>(db => db.WebhookSubscriptions.AnyAsync(s => s.Cursor < last)); tries++)
        {
            Assert.True(tries < 120, "The webhooks weren't dispatched.");
            await Task.Delay(500);
        }

        var all = await In<OpenBookDbContext, List<Domain.Webhooks.WebhookDelivery>>(db => db.WebhookDeliveries.ToListAsync());
        foreach (var ((events, paychecks, entries, accounts), id) in hooks.Zip(ids))
        {
            var sent = all.Where(d => d.SubscriptionId == id).ToList();
            Assert.True(paychecks == sent.Any(d => d.EventType == "paycheck.created"), events);
            Assert.True(entries == sent.Any(d => d.EventType == "journal_entry.posted" && d.Payload.Contains("payroll.paycheck", StringComparison.Ordinal)), events);
            Assert.True((paychecks || entries) == sent.Any(d => d.Payload.Contains("Quillfeather", StringComparison.Ordinal)), events);
            Assert.True(accounts == sent.Any(d => d.EventType == "account.created"), events);
        }
    }

    [Fact]
    public async Task With_payroll_off_its_files_stop_and_its_records_still_open()
    {
        var owner = await SignInAsync("owner");
        string[] files = ["/payroll/quarters/2026/4/941.pdf", "/payroll/quarters/2026/4/dol4.csv", "/payroll/years/2026/940.pdf", "/payroll/years/2026/w2-copies.pdf"];
        foreach (var file in files)
        {
            using var download = await owner.GetAsync(file);
            Assert.True(download.StatusCode == HttpStatusCode.OK, $"{file}: {(int)download.StatusCode} {download.Headers.Location}");
            // These hold Social Security numbers and pay: the browser keeps no copy.
            Assert.Equal("no-store", download.Headers.CacheControl?.ToString());
        }

        await In<PayrollService, object?>(async s => { await s.SetOnAsync(false); return null; });
        foreach (var file in files)
        {
            using var refused = await owner.GetAsync(file);
            Assert.True(refused.StatusCode == HttpStatusCode.Redirect, $"{file}: {(int)refused.StatusCode}");
            Assert.Contains("turned%20off", refused.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        var codes = new[]
        {
            await Refused<PayrollYearService>(s => s.G1003FileAsync(2026)),
            await Refused<PayrollEfileService>(s => s.File941Async(2026, 4, false)),
            await Refused<PayrollEfileService>(s => s.File940Async(2026, false)),
            await Refused<DirectDepositService>(s => s.DownloadAsync(Guid.NewGuid())),
        };
        Assert.All(codes, c => Assert.Equal("payroll.off", c));
        Assert.Contains("Quillfeather", await owner.GetStringAsync($"/payroll/paychecks/{_paycheck}"), StringComparison.Ordinal);
    }

    private async Task<string> Refused<TService>(Func<TService, Task> work) where TService : notnull =>
        (await Assert.ThrowsAsync<Domain.Common.DomainException>(() => In<TService, object?>(async s => { await work(s); return null; }))).Code;
}
