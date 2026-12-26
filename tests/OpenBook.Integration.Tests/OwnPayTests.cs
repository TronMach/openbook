using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Payroll;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

internal static class OwnPayPeople
{
    public const string Password = "correct horse battery";

    public static Task<Employee> AddAsync(IServiceProvider sp, string first, decimal rate, string ssn) =>
        sp.GetRequiredService<PayrollService>().CreateEmployeeAsync(
            new EmployeeDetails(first, "Reyes", "12 Peach St, Macon GA", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly, DefaultHours: 40m, Email: $"{first.ToLowerInvariant()}@example.com"), ssn,
            new W4Details(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(new DateOnly(2025, 6, 2), GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false));

    public static async Task<Paycheck> PayAsync(IServiceProvider sp, Guid employee, DateOnly date, Guid bank)
    {
        var payroll = sp.GetRequiredService<PayrollService>();
        var draft = await payroll.CreateDraftAsync(new PaycheckDraft(employee, date.AddDays(-6), date, date, 40m, 0m));
        return await payroll.ApproveAsync(draft.Id, bank, null);
    }

    /// <summary>Invites an employee and accepts for them.</summary>
    public static async Task<AuthenticatedUser> SignUpAsync(IServiceProvider sp, Employee employee)
    {
        var invites = sp.GetRequiredService<InviteService>();
        var sent = await invites.InviteAsync(new InviteCommand(employee.Email!, UserRole.Admin, employee.Name, SendEmail: false, EmployeeId: employee.Id), "https://books.example.com");
        return (await invites.AcceptAsync(sent.Link.Split("/invite/")[1], employee.FirstName, Password)).User;
    }
}

/// <summary>Employees seeing their own pay (2026-12-26): the service gives a user only the employee they are.</summary>
public sealed class OwnPayTests : IAsyncLifetime
{
    private static readonly DateOnly PayDay = new(2027, 1, 15);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Employee _dana = null!;
    private Employee _bo = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        _dana = await _db.InScope(sp => OwnPayPeople.AddAsync(sp, "Dana", 25m, "123-45-6789"));
        _bo = await _db.InScope(sp => OwnPayPeople.AddAsync(sp, "Bob", 40m, "123-45-6780"));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Mine<T>(Func<OwnPayService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<OwnPayService>()));

    private Task<T> Users<T>(Func<UserService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<UserService>()));

    private Task<Paycheck> Pay(Guid employee, DateOnly date) => _db.InScope(sp => OwnPayPeople.PayAsync(sp, employee, date, _checking.Id));

    [Fact]
    public async Task Someone_sees_their_own_paychecks_and_nobody_elses()
    {
        var own = await Pay(_dana.Id, PayDay);
        var later = await Pay(_dana.Id, PayDay.AddDays(14));
        var others = await Pay(_bo.Id, PayDay);
        var user = await _db.InScope(sp => OwnPayPeople.SignUpAsync(sp, _dana));
        // The invitation said admin: an employee's never carries a role.
        Assert.Equal((UserRole.ViewOnly, true, _dana.Id), (user.Role, user.OwnPayOnly, user.EmployeeId));
        Assert.Empty(user.Areas!);

        Assert.Null(await Mine(s => s.MineAsync(user.Id)));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => Mine(s => s.StubAsync(user.Id, own.Id)));

        await Mine(s => s.SetOnAsync(true));
        var pay = (await Mine(s => s.MineAsync(user.Id)))!;
        Assert.Equal(_dana.Id, pay.Employee.Id);
        Assert.Equal([own.Id], pay.Paychecks.Select(p => p.Id));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await Mine(s => s.StubAsync(user.Id, own.Id))).Pdf, 0, 4), StringComparison.Ordinal);
        foreach (var hidden in new[] { others.Id, later.Id, Guid.NewGuid() })
            await Assert.ThrowsAsync<EntityNotFoundException>(() => Mine(s => s.StubAsync(user.Id, hidden)));

        // Voided: gone from here. The owner, no employee, has none.
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().VoidAsync(own.Id, "Wrong hours"));
        Assert.Empty((await Mine(s => s.MineAsync(user.Id)))!.Paychecks);
        await Assert.ThrowsAsync<EntityNotFoundException>(() => Mine(s => s.StubAsync(user.Id, own.Id)));
        Assert.Null(await Mine(s => s.MineAsync(_db.Owner!.Id)));

        // Made inactive, or turned off: nothing.
        await Mine(s => s.SetOnAsync(false));
        Assert.Null(await Mine(s => s.MineAsync(user.Id)));
        await Mine(s => s.SetOnAsync(true));
        await Users(s => s.SetActiveAsync(user.Id, false));
        Assert.Null(await Mine(s => s.MineAsync(user.Id)));
    }

    /// <summary>Behind the path check: what reads the user's row and not the sign-in's claims gives them nothing either.</summary>
    [Fact]
    public async Task Their_row_reaches_no_customer_cost_or_price()
    {
        var user = await _db.InScope(sp => OwnPayPeople.SignUpAsync(sp, _dana));
        TestUser.Acting.Value = user.Username;
        try
        {
            var access = await _db.InScope(async sp =>
            {
                var a = sp.GetRequiredService<OpenBook.Application.Sales.CustomerAccess>();
                return ((await a.CurrentAsync()).All, await a.HideCostAsync(), await a.HideListPriceAsync());
            });
            Assert.Equal((false, true, true), access);
        }
        finally
        {
            TestUser.Acting.Value = null;
        }
    }

    [Fact]
    public async Task W2s_show_once_the_company_says_so()
    {
        await Pay(_dana.Id, new DateOnly(2026, 12, 18));
        await Pay(_bo.Id, PayDay);
        var user = await _db.InScope(sp => OwnPayPeople.SignUpAsync(sp, _dana));
        var bo = await _db.InScope(sp => OwnPayPeople.SignUpAsync(sp, _bo));
        await Mine(s => s.SetOnAsync(true));
        Assert.Empty((await Mine(s => s.MineAsync(user.Id)))!.W2Years);
        Assert.Equal("ownpay.no_w2", (await Assert.ThrowsAsync<DomainException>(() => Mine(s => s.W2Async(user.Id, 2026)))).Code);
        Assert.Equal("formw2.year_not_over", (await Assert.ThrowsAsync<DomainException>(() => Mine(s => s.ShowW2sAsync(2027, true)))).Code);

        await Mine(s => s.ShowW2sAsync(2026, true));
        Assert.Equal([2026], (await Mine(s => s.MineAsync(user.Id)))!.W2Years);
        var (name, pdf) = await Mine(s => s.W2Async(user.Id, 2026));
        Assert.Contains("2026", name, StringComparison.Ordinal);
        Assert.True(pdf.Length > 1_000);
        // Not paid in 2026.
        Assert.Empty((await Mine(s => s.MineAsync(bo.Id)))!.W2Years);
        await Assert.ThrowsAsync<DomainException>(() => Mine(s => s.W2Async(bo.Id, 2026)));

        await Mine(s => s.ShowW2sAsync(2026, false));
        Assert.Empty((await Mine(s => s.MineAsync(user.Id)))!.W2Years);
    }

    [Fact]
    public async Task One_sign_in_an_employee_and_never_a_role_by_accident()
    {
        var user = await _db.InScope(sp => OwnPayPeople.SignUpAsync(sp, _dana));
        var clerk = await Users(s => s.CreateAsync("clerk", OwnPayPeople.Password, UserRole.Standard));
        Assert.Equal("user.employee_taken", (await Assert.ThrowsAsync<DomainException>(() => Users(s => s.LinkEmployeeAsync(clerk.Id, _dana.Id, false)))).Code);
        Assert.Equal("user.employee_taken", (await Assert.ThrowsAsync<DomainException>(() => _db.InScope(sp =>
            sp.GetRequiredService<InviteService>().InviteAsync(new InviteCommand("dana2@example.com", UserRole.ViewOnly, SendEmail: false, EmployeeId: _dana.Id), "https://x")))).Code);
        // Taking the employee away doesn't leave view-only behind, which reads everything.
        Assert.Equal("user.own_pay_role", (await Assert.ThrowsAsync<DomainException>(() => Users(s => s.LinkEmployeeAsync(user.Id, null, false)))).Code);
        Assert.Equal("user.own_pay_employee", (await Assert.ThrowsAsync<DomainException>(() => Users(s => s.LinkEmployeeAsync(clerk.Id, null, true)))).Code);

        // Someone in the office keeps their role and sees their own pay too; a role given on purpose lifts "only".
        var linked = await Users(s => s.LinkEmployeeAsync(clerk.Id, _bo.Id, false));
        Assert.Equal((UserRole.Standard, false, (Guid?)_bo.Id), (linked.Role, linked.OwnPayOnly, linked.EmployeeId));
        // Putting back the role a list shows (view-only) is refused: it would open the books.
        Assert.Equal("user.own_pay_only", (await Assert.ThrowsAsync<DomainException>(() => Users(s => s.ChangeRoleAsync(user.Id, UserRole.ViewOnly)))).Code);
        // Nobody's: they see nothing, and the employee can have another sign-in.
        var nobody = await Users(s => s.LinkEmployeeAsync(user.Id, null, true));
        Assert.Equal((true, (Guid?)null), (nobody.OwnPayOnly, nobody.EmployeeId));
        await Users(s => s.LinkEmployeeAsync(user.Id, _dana.Id, true));
        var promoted = await Users(s => s.ChangeRoleAsync(user.Id, UserRole.ViewOnly, leaveOwnPay: true));
        Assert.Equal((false, (Guid?)_dana.Id), (promoted.OwnPayOnly, promoted.EmployeeId));
        // The only admin can't be turned into one.
        await Assert.ThrowsAsync<DomainException>(() => Users(s => s.LinkEmployeeAsync(_db.Owner!.Id, _dana.Id, true)));
    }
}

/// <summary>What someone who sees only their own pay can open: a short list, and nothing that's added later by itself.</summary>
public sealed class OwnPayPagesTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = app.App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private async Task<HttpClient> SignInAsync(string username)
    {
        var browser = app.App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value)),
            new("Input.Username", username), new("Input.Password", OwnPayPeople.Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    [Fact]
    public async Task An_employee_signs_in_to_their_own_pay_and_nothing_else()
    {
        var bank = await In(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand("Payroll checking", AccountType.Bank, "1099")));
        await In(async sp =>
        {
            await sp.GetRequiredService<PayrollService>().SetOnAsync(true);
            return 0;
        });
        var dana = await In(sp => OwnPayPeople.AddAsync(sp, "Dana", 25m, "123-45-6789"));
        var bo = await In(sp => OwnPayPeople.AddAsync(sp, "Bob", 40m, "123-45-6780"));
        var payday = CompanyTime.Today.AddDays(-7);
        var own = await In(sp => OwnPayPeople.PayAsync(sp, dana.Id, payday, bank.Id));
        var others = await In(sp => OwnPayPeople.PayAsync(sp, bo.Id, payday, bank.Id));

        // The admin turns it on, and the invitation is the employee's.
        var settings = await app.Browser.GetStringAsync("/payroll/settings");
        Assert.Contains("Let employees see their own pay", settings, StringComparison.Ordinal);
        await app.Browser.PostAsync("/settings/employee-pay", new FormUrlEncodedContent([new("on", "true"),
            new("__RequestVerificationToken", WebUtility.HtmlDecode(PageSmokeTests.Token().Match(settings).Groups[1].Value))]));
        Assert.Contains($"/settings/users?employee={dana.Id}#invites", WebUtility.HtmlDecode(await app.Browser.GetStringAsync($"/payroll/employees/{dana.Id}")), StringComparison.Ordinal);
        var invite = await app.Browser.GetStringAsync($"/settings/users?employee={dana.Id}");
        Assert.Contains("Invite Dana Reyes to see their pay", invite, StringComparison.Ordinal);
        Assert.Contains($"name=\"InviteEmployee\" value=\"{dana.Id}\"", invite, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"InviteRole\"", invite, StringComparison.Ordinal);
        var user = await In(sp => OwnPayPeople.SignUpAsync(sp, dana));

        var browser = await SignInAsync("dana");
        Assert.Equal("/my-pay", (await browser.GetAsync("/")).Headers.Location?.OriginalString);
        var answer = await browser.GetAsync("/my-pay");
        Assert.Contains("no-store", answer.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var mine = await answer.Content.ReadAsStringAsync();
        Assert.Contains($"/my-pay/stubs/{own.Id}", mine, StringComparison.Ordinal);
        Assert.DoesNotContain(others.Id.ToString(), mine, StringComparison.Ordinal);
        // The short bar: no search box, no company menus.
        foreach (var link in new[] { "href=\"/customers\"", "href=\"/payroll\"", "href=\"/settings\"", "href=\"/reports\"", "data-goto" })
            Assert.DoesNotContain(link, mine, StringComparison.Ordinal);
        var stub = await browser.GetAsync($"/my-pay/stubs/{own.Id}");
        Assert.Equal(("application/pdf", true), (stub.Content.Headers.ContentType?.MediaType, stub.Headers.CacheControl?.NoStore));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"/my-pay/stubs/{others.Id}")).StatusCode);
        Assert.StartsWith("/my-pay?error=", (await browser.GetAsync($"/my-pay/w2/{payday.Year}")).Headers.Location?.OriginalString, StringComparison.Ordinal);

        foreach (var page in new[] { "/customers", "/payroll", $"/payroll/employees/{dana.Id}", $"/payroll/paychecks/{own.Id}", $"/payroll/paychecks/{own.Id}/stub", "/reports", "/accounts", "/search?q=a",
                     "/settings", "/settings/api-keys", "/drafts", "/account/top-bar", "/attachments/11111111-1111-1111-1111-111111111111", "/time", "/dashboard", "/shortcuts" })
            Assert.StartsWith("/access-denied", (await browser.GetAsync(page)).Headers.Location?.OriginalString, StringComparison.Ordinal);
        foreach (var api in new[] { "/api/me", "/api/customers", "/api/accounts", "/api/search?q=a", "/api/payroll" })
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(api)).StatusCode);
        foreach (var account in new[] { "/account/password", "/account/two-factor", "/account/passkeys", "/account/region", "/account/accessibility", "/help" })
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(account)).StatusCode);

        // On the Users page they aren't "view-only", which reads everything.
        var users = await app.Browser.GetStringAsync("/settings/users");
        Assert.Contains("Their own pay only", users, StringComparison.Ordinal);
        Assert.DoesNotContain($"role-{user.Id}", users, StringComparison.Ordinal);
        // The pages' own styles and scripts load; a file address of the company's doesn't.
        var style = System.Text.RegularExpressions.Regex.Match(mine, "href=\"/?(app[^\"]*[.]css)\"").Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/" + style)).StatusCode);
        Assert.StartsWith("/access-denied", (await browser.GetAsync("/inventory/items.csv")).Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Contains("They see their own pay and nothing else.", await app.Browser.GetStringAsync($"/settings/users/{user.Id}"), StringComparison.Ordinal);
        Assert.Contains("signs in as dana", await app.Browser.GetStringAsync($"/payroll/employees/{dana.Id}"), StringComparison.Ordinal);
    }

    /// <summary>Every page and endpoint there is, so one added later stays closed to employees until it's put on the list on purpose.</summary>
    [Fact]
    public void Every_other_page_and_endpoint_is_closed_to_them()
    {
        var employee = new ClaimsPrincipal(new ClaimsIdentity(WebSecurity.Claims(new AuthenticatedUser(Guid.NewGuid(), "dana", "stamp", UserRole.ViewOnly, new Dictionary<string, UserRole>(),
            CustomerScope.Own, true, true, Guid.NewGuid(), true)), "test"));
        string[] open =
        [
            "my-pay", "my-pay/stubs/{id:guid}", "my-pay/w2/{year:int}", "logout", "access-denied", "not-found", "help", "help/{Chapter}",
            "account/password", "account/two-factor", "account/passkeys", "account/region", "account/accessibility",
        ];
        // Open without signing in, so signing in can't close them.
        string[] anonymous = ["login", "invite", "portal", "pay", "give", "view", "Error", "error"];
        string[] ownSignIn = ["account/password", "account/two-factor", "account/passkeys", "account/sessions", "account/sso", "account/region", "account/accessibility"];
        var extra = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor>() is null)
            .Select(e => (Pattern: e.RoutePattern.RawText!.Trim('/'), Methods: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]))
            .SelectMany(e => e.Methods.Select(m => (e.Pattern, Method: m)))
            .Where(e => AccessRules.Allows(employee, "/" + System.Text.RegularExpressions.Regex.Replace(e.Pattern, @"\{[^}]*\}", "x"), e.Method, out _))
            .Select(e => e.Pattern)
            .Where(p => !open.Contains(p) && !anonymous.Contains(p.Split('/')[0]) && !ownSignIn.Any(s => p == s || p.StartsWith(s + "/", StringComparison.Ordinal)))
            .Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Empty(extra);
    }
}
