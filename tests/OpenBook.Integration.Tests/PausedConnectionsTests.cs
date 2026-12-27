using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Diagnostics;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A company started from a backup (audit R1-01, R1-02, 2026-12-18): it's a copy of another company's books, with its saved
/// cards, payment keys and webhook secrets, so until an admin turns its connections on it charges no cards, sends no
/// emails and turns payment providers' calls away with 503 (they come again, for the original); then what's due goes at once.
/// </summary>
public sealed partial class PausedConnectionsTests : IAsyncLifetime
{
    private const string PublicUrl = "https://books.studio.test";
    private const string WebhookSecret = "whsec_test";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-paused-{Guid.NewGuid():N}");
    private readonly RecordingEmailSender _email = new();
    private readonly FakeStripe _stripe = new();
    private readonly OutgoingWork _outgoing = new(paused: true);
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Account _undeposited = null!;
    private Customer _acme = null!;
    private Item _consulting = null!;

    private static DateOnly Today => CompanyTime.Today;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "copy.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.ConfigureTestServices(s =>
            {
                s.Replace(ServiceDescriptor.Singleton<IEmailSender>(_email));
                s.Replace(ServiceDescriptor.Singleton<IPaymentGateway>(new OpenBook.Infrastructure.Payments.StripeGateway(_stripe)));
                // As Program does for a company just started from a backup, before its jobs start.
                s.Replace(ServiceDescriptor.Singleton(_outgoing));
            });
        });
        _ = _app.Server;
        await In<CompanySetupService, object?>(async s =>
        {
            await s.SetUpAsync(new SetUpCompanyCommand("Studio", BusinessType.Other, "USD", 1, "owner", "a long password"));
            return null;
        });
        _undeposited = await In<AccountService, Account>(s => s.CreateAsync(new CreateAccountCommand("Undeposited Funds", AccountType.OtherCurrentAsset)));
        var income = await In<AccountService, Account>(s => s.CreateAsync(new CreateAccountCommand("Service Revenue", AccountType.Income)));
        _consulting = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Consulting", ItemType.Service, income.Id, 100m)));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme Corp", Email: "ap@acme.test")));
        await In<OnlinePaymentService, OnlinePaymentSettings>(s => s.SaveSettingsAsync(new OnlinePaymentSettingsCommand(
            true, _undeposited.Id, PublicUrl, FakeStripe.SecretKey, WebhookSecret, Provider: PaymentProvider.Stripe)));
        await In<EmailService, EmailSettings>(s => s.SaveSettingsAsync(new EmailSettingsCommand(
            EmailDelivery.Smtp, "smtp.test", 587, SmtpSecurity.Auto, "books", "s3cret-pass", false, "books@studio.test", "Studio", null)));
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private async Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task RunHourlyAsync() => _app.Services.GetServices<IHostedService>().OfType<RecurringPostingService>().Single().RunOnceAsync(default);

    private JobRun? Job(string name) => _app.Services.GetRequiredService<JobStatus>().Runs.SingleOrDefault(r => r.Job == name);

    private static async Task<bool> Eventually(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
            await Task.Delay(100);
        return done();
    }

    /// <summary>Acme agrees to have its card charged automatically (the card's setup event comes straight to the service).</summary>
    private async Task AgreedAsync()
    {
        var (_, token) = await In<CustomerPortalService, (PortalAccess, string)>(s => s.CreateAsync(_acme.Id));
        var url = await In<CustomerPortalService, string?>(s => s.AgreeToCardAsync(token, CardAgreement.Portal));
        var session = url![(url!.LastIndexOf('/') + 1)..];
        _stripe.EnterCard(session);
        var setup = _stripe.SetupEvent(session);
        Assert.Equal(WebhookOutcome.Handled, await In<OnlinePaymentService, WebhookOutcome>(s =>
            s.HandleWebhookAsync(setup, StripeSignature.Sign(setup, WebhookSecret, DateTimeOffset.UtcNow))));
    }

    [Fact]
    public async Task A_paused_company_charges_no_cards_and_sends_no_scheduled_emails_until_its_connections_are_turned_on()
    {
        await AgreedAsync();
        var due = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Today.AddDays(-30),
            [new SalesLineDraft(_consulting.Id, null, 3m, 100m)], Today.AddDays(-1))));
        var later = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Today,
            [new SalesLineDraft(_consulting.Id, null, 1m, 100m)], Today.AddDays(30))));
        await In<ScheduledEmailService, ScheduledEmail>(s => s.ScheduleAsync(later.Id,
            new EmailDraft("ap@acme.test", $"Invoice {later.Number}", "Attached."), DateTimeOffset.UtcNow.AddSeconds(1)));

        // The hour comes while paused: recurring entries and the rest run, nothing is charged.
        await RunHourlyAsync();
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Empty(_stripe.Intents);
        Assert.Null(Job("Automatic card payments"));
        Assert.True(Job("Recurring entries")?.Succeeded);
        Assert.DoesNotContain(_email.Sent.ToList(), s => s.Message.Subject == $"Invoice {later.Number}");
        Assert.True((await In<InvoiceService, Invoice?>(s => s.GetAsync(due.Id)))!.IsOpen);

        // Turned on: what waited goes at once, not at the next tick (an hour away for the card charges).
        Assert.True(_outgoing.Resume());
        Assert.True(await Eventually(() => _stripe.Intents.Count == 1), "The due invoice wasn't charged once connections were on.");
        Assert.Equal(30000L, Assert.Single(_stripe.Intents).Cents);
        // By index: the hourly job adds to the list while this looks, which ToList can't copy.
        Assert.True(await Eventually(() => Enumerable.Range(0, _email.Sent.Count).Any(i => _email.Sent[i].Message?.Subject == $"Invoice {later.Number}")),
            "The scheduled email didn't go once connections were on.");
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
            new("Input.Username", username), new("Input.Password", "a long password"),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    [Fact]
    public async Task An_admin_turns_connections_on_from_the_banner_with_their_password()
    {
        const string Banner = "This company was started from a backup, so its connections are paused";
        await In<UserService, User>(s => s.CreateAsync("clerk", "a long password", UserRole.Standard));
        var clerk = await SignInAsync("clerk");
        Assert.DoesNotContain(Banner, await clerk.GetStringAsync("/"), StringComparison.Ordinal);

        var owner = await SignInAsync("owner");
        var home = await owner.GetStringAsync("/sales");
        Assert.Contains(Banner, home, StringComparison.Ordinal);
        var token = WebUtility.HtmlDecode(Token().Match(home).Groups[1].Value);
        FormUrlEncodedContent Form(string password) => new([new("__RequestVerificationToken", token), new("password", password), new("returnUrl", "/sales")]);

        var wrong = await owner.PostAsync("/settings/companies/connections-on", Form("not the password"));
        Assert.Equal("/sales?connections=wrong-password", wrong.Headers.Location!.OriginalString);
        Assert.True(_outgoing.Paused);

        var on = await owner.PostAsync("/settings/companies/connections-on", Form("a long password"));
        Assert.Equal("/sales?connections=on", on.Headers.Location!.OriginalString);
        Assert.False(_outgoing.Paused);
        var record = await In<OpenBookDbContext, OpenBook.Domain.Auditing.AuditRecord>(db =>
            db.AuditRecords.AsNoTracking().SingleAsync(a => a.After != null && a.After.Contains("ConnectionsPaused")));
        Assert.Equal(("owner", "company"), (record.Actor, record.EntityType));
        var after = await owner.GetStringAsync("/sales?connections=on");
        Assert.DoesNotContain(Banner, after, StringComparison.Ordinal);
        Assert.Contains("Connections are on.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_paused_copy_turns_the_originals_payment_events_away_so_the_provider_brings_them_again()
    {
        // The original: the same keys and signing secret (the copy is its backup), and a link made after the backup.
        var original = new LedgerDatabase();
        await original.InitializeAsync();
        try
        {
            var undeposited = await original.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
            var income = await original.CreateAccount("Service Revenue", AccountType.Income, "4000");
            var item = await original.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Consulting", ItemType.Service, income.Id, 100m)));
            var acme = await original.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Acme Corp", Email: "ap@acme.test")));
            await original.InScope(sp => sp.GetRequiredService<OnlinePaymentService>().SaveSettingsAsync(new OnlinePaymentSettingsCommand(
                true, undeposited.Id, PublicUrl, FakeStripe.SecretKey, WebhookSecret)));
            var invoice = await original.InScope(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(
                new CreateInvoiceCommand(acme.Id, new DateOnly(2026, 1, 10), [new SalesLineDraft(item.Id, null, 3m, 100m)])));
            var link = await original.InScope(sp => sp.GetRequiredService<OnlinePaymentService>().LinkForInvoiceAsync(invoice.Id));
            original.Stripe.Pay(link.SessionId);
            var paid = original.Stripe.Event("checkout.session.completed", link.SessionId);

            // Stripe calls while the copy is the company open: it answers "later", without handling the event.
            using var client = _app.CreateClient();
            using var copy = await client.SendAsync(Signed(paid, DateTimeOffset.UtcNow));
            Assert.True(copy.StatusCode == HttpStatusCode.ServiceUnavailable, $"{copy.StatusCode}: {await copy.Content.ReadAsStringAsync()}");
            Assert.Equal(TimeSpan.FromSeconds(OpenBook.Web.Endpoints.OnlineEndpoints.PausedRetryAfterSeconds), copy.Headers.RetryAfter?.Delta);
            foreach (var hook in new[] { "/hooks/square", "/hooks/paypal" })
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync(hook, new StringContent("{}"))).StatusCode);

            // Stripe tries again once the original is open: recorded there.
            Assert.Equal(WebhookOutcome.Handled, await original.InScope(sp => sp.GetRequiredService<OnlinePaymentService>().HandleWebhookAsync(
                paid, StripeSignature.Sign(paid, WebhookSecret, original.Clock.UtcNow))));
            Assert.False((await original.InScope(sp => sp.GetRequiredService<InvoiceService>().GetAsync(invoice.Id)))!.IsOpen);

            // With its connections on, the company answers as any company does: an event that isn't its own is passed over.
            _outgoing.Resume();
            using var on = await client.SendAsync(Signed(paid, DateTimeOffset.UtcNow));
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
            Assert.Contains("Ignored", await on.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await original.DisposeAsync();
        }

        static HttpRequestMessage Signed(string payload, DateTimeOffset at)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/hooks/stripe") { Content = new StringContent(payload) };
            request.Headers.TryAddWithoutValidation("Stripe-Signature", StripeSignature.Sign(payload, WebhookSecret, at));
            return request;
        }
    }
}

/// <summary>The paused flag in <c>companies.json</c> (R1-02).</summary>
public sealed class CompanyListPausedTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-paused-list-{Guid.NewGuid():N}");

    public CompanyListPausedTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => TestFolder.Delete(_folder);

    [Fact]
    public void A_company_started_from_a_backup_stays_paused_when_the_list_is_read_again_until_it_is_turned_on()
    {
        var list = CompanyList.Load(_folder);
        var copy = list.Add("Test copy");
        Assert.False(copy.OutgoingPaused);

        list.SetOutgoingPaused(copy.Id, true);
        var again = CompanyList.Load(_folder);
        Assert.True(again.Find(copy.Id)!.OutgoingPaused);
        Assert.False(again.Find(CompanyList.FirstId)!.OutgoingPaused);

        // Opening it (which keeps its name and when) doesn't turn it on.
        again.Opened(copy.Id, "Test copy, LLC", DateTimeOffset.UtcNow);
        Assert.True(CompanyList.Load(_folder).Find(copy.Id)!.OutgoingPaused);

        again.SetOutgoingPaused(copy.Id, false);
        Assert.False(CompanyList.Load(_folder).Find(copy.Id)!.OutgoingPaused);
    }

    [Fact]
    public void A_list_written_before_the_flag_reads_as_not_paused()
    {
        File.WriteAllText(Path.Combine(_folder, CompanyList.FileName), """
            {"Open":"main","Companies":[{"Id":"main","Name":"Main","Folder":""},{"Id":"other","Name":"Other","Folder":"Companies/Other"}]}
            """);
        Assert.All(CompanyList.Load(_folder).All, c => Assert.False(c.OutgoingPaused));
    }
}
