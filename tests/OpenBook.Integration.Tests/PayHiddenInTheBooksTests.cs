using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Pay hidden from people without payroll access: every GET address of the app opened as each kind of user, looking for
/// an employee's made-up name and amounts; and the totals they see, which are everyone else's.
/// </summary>
public sealed partial class PayHiddenInTheBooksTests : IAsyncLifetime
{
    private const string Password = "a long password";

    // Made-up values that only payroll should show, and nothing else served has (the Social Security number is one the SSA voided).
    private static readonly string[] Canaries =
        ["Quillfeather", "zq@canary.test", "77 Canary Lane", "ORDER-77421", "219-09-9999", "219099999", "998877665544", "2,927.60", "2927.6", "111.37", "1,974.61", "1974.61"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-paysec-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private Guid _checking, _wages, _garnishments, _employee, _paycheck, _depositCheck, _entry, _run, _batch, _bankAccount, _benefit;
    private Guid _owner;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "paysec.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
        });
        _ = _app.Server;
        await In<CompanySetupService, object?>(async s =>
        {
            await s.SetUpAsync(new SetUpCompanyCommand("Pages Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password));
            return null;
        });
        _checking = (await In<AccountService, Account>(s => s.CreateAsync(new CreateAccountCommand("Payroll Checking", AccountType.Bank)))).Id;
        await In<PayrollService, object?>(async s => { await s.SetOnAsync(true); return null; });
        await In<AchService, AchSettings>(s => s.SaveSettingsAsync(_checking,
            new AchSettingsCommand("011000015", "Federal Reserve Bank", "1404404404", "Peachtree Bakery", "1404404404", "Peachtree Bakery")));

        var zelda = await Hire("Zelda", "Quillfeather", 73.19m, "219-09-9999", "zq@canary.test", "77 Canary Lane\nAtlanta, GA 30303");
        var lee = await Hire("Lee", "Other", 20.33m, "123-45-6788", null, "1 Oak St\nAtlanta, GA 30303");
        _employee = zelda.Id;
        _benefit = (await In<PayrollBenefitService, EmployeeBenefit>(s => s.SaveAsync(zelda.Id, null,
            new EmployeeBenefitCommand(PayLineKind.Garnishment, BenefitMethod.Amount, 111.37m, null, "Child support ORDER-77421", null, null)))).Id;
        // Lee has the same kind of deduction, and a deposit in the same file: with one person in it, a total is that person's.
        await In<PayrollBenefitService, EmployeeBenefit>(s => s.SaveAsync(lee.Id, null,
            new EmployeeBenefitCommand(PayLineKind.Garnishment, BenefitMethod.Amount, 21.05m, null, "Child support", null, null)));
        var pay1 = new DateOnly(2026, 12, 4);
        await Pay(lee, pay1);
        _paycheck = (await Pay(zelda, pay1)).Id;
        await In<DirectDepositService, EmployeeBankAccount>(s => s.SaveAccountAsync(zelda.Id, null,
            new EmployeeBankAccountCommand("021000021", "998877665544", BankAccountKind.Checking, DepositSplit.Rest, null, false)));
        await In<DirectDepositService, EmployeeBankAccount>(s => s.SaveAccountAsync(lee.Id, null,
            new EmployeeBankAccountCommand("021000021", "112233445566", BankAccountKind.Checking, DepositSplit.Rest, null, false)));
        var run = await In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Weekly, new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 11), new DateOnly(2026, 12, 11))));
        await In<PayRunService, PayRun>(s => s.ApproveAllAsync(run.Id, _checking));
        _run = run.Id;
        (_depositCheck, _entry, _wages, _garnishments, _bankAccount) = await Db(async db =>
        {
            var set = await db.PayrollSettings.SingleAsync();
            var dd = (await db.Paychecks.Where(p => p.EmployeeId == zelda.Id && p.PayRunId == run.Id).ToListAsync()).Single();
            return (dd.Id, dd.JournalEntryId!.Value, set.WagesAccountId!.Value,
                (await db.Accounts.SingleAsync(a => a.Name == "Garnishments Payable")).Id, (await db.EmployeeBankAccounts.SingleAsync(a => a.EmployeeId == zelda.Id)).Id);
        });
        var day = OpenBook.Application.CompanyTime.Today;
        while (!DirectDeposits.IsBankingDay(day)) day = day.AddDays(1);
        var others = await Db(db => db.Paychecks.Where(p => p.EmployeeId == lee.Id && p.PayRunId == run.Id).Select(p => p.Id).ToListAsync());
        _batch = (await In<DirectDepositService, AchBatch>(s => s.CreatePayFileAsync(_checking, day, [_depositCheck, .. others]))).Id;

        _owner = await Db(async db => (await db.Users.SingleAsync()).Id);
        await In<UserService, User>(s => s.CreateAsync("viewer", Password, UserRole.ViewOnly));
        await In<UserService, User>(s => s.CreateAsync("clerk", Password, UserRole.Standard));
        await In<UserService, User>(s => s.CreateAsync("accountant", Password, UserRole.Accountant));
        await WithSet("banker", new() { ["banking"] = UserRole.Accountant });
        await WithSet("reporter", new() { ["reports"] = UserRole.ViewOnly });
        await WithSet("bookkeeper", ApiScopes.Areas.Keys.Where(a => a != "payroll").ToDictionary(a => a, _ => UserRole.Accountant));
        var own = await In<PermissionSetService, PermissionSet>(s => s.CreateAsync("seller set", null, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard }, customerScope: CustomerScope.Own));
        var seller = await In<UserService, User>(s => s.CreateAsync("seller", Password, UserRole.ViewOnly));
        await In<UserService, User>(s => s.AssignPermissionSetAsync(seller.Id, own.Id));
        await WithSet("payview", new() { ["payroll"] = UserRole.ViewOnly });
        await WithSet("paystandard", new() { ["payroll"] = UserRole.Standard });
        await WithSet("payonly", new() { ["payroll"] = UserRole.Accountant });
    }

    private async Task WithSet(string name, Dictionary<string, UserRole> levels)
    {
        var set = await In<PermissionSetService, PermissionSet>(s => s.CreateAsync(name + " set", null, levels));
        var user = await In<UserService, User>(s => s.CreateAsync(name, Password, UserRole.ViewOnly));
        await In<UserService, User>(s => s.AssignPermissionSetAsync(user.Id, set.Id));
    }

    private Task<Employee> Hire(string first, string last, decimal rate, string ssn, string? email, string address) =>
        In<PayrollService, Employee>(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, last, address, new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly, DefaultHours: 40m,
                BirthDate: new DateOnly(1990, 1, 1), Email: email), ssn,
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)));

    private async Task<Paycheck> Pay(Employee e, DateOnly payDate)
    {
        var draft = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(e.Id, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await In<PayrollService, Paycheck>(s => s.ApproveAsync(draft.Id, _checking, null));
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

    private Task<T> Db<T>(Func<OpenBookDbContext, Task<T>> work) => In(work);

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private async Task<HttpClient> SignIn(string username)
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

    private async Task<HttpClient> WithKey(params string[]? scopes)
    {
        var key = await In<ApiKeyService, CreatedApiKey>(s => s.CreateAsync(_owner, "k" + Guid.NewGuid().ToString("N")[..6], null, scopes));
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", key.Token);
        return client;
    }

    private Guid[] IdsFor(string path) =>
        path.StartsWith("payroll/employees", StringComparison.Ordinal) ? [_employee]
        : path.StartsWith("payroll/paychecks", StringComparison.Ordinal) ? [_paycheck, _depositCheck]
        : path.StartsWith("payroll/runs", StringComparison.Ordinal) ? [_run]
        : path.Contains("{employeeId", StringComparison.Ordinal) ? [_employee]
        : path.StartsWith("payroll/direct-deposit/files", StringComparison.Ordinal) ? [_batch]
        : path.StartsWith("payroll/direct-deposit/accounts", StringComparison.Ordinal) ? [_bankAccount]
        : path.StartsWith("payroll/deductions", StringComparison.Ordinal) ? [_benefit]
        : [_entry, _checking, _wages, _garnishments, _paycheck, _employee, _batch];

    private List<string> Paths(string method, Func<string, bool> which)
    {
        var paths = new List<string>();
        foreach (var e in _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || !methods.Contains(method))
                continue;
            var raw = e.RoutePattern.RawText!.TrimStart('/');
            if (!which(raw) || raw.Contains("**", StringComparison.Ordinal))
                continue;
            var hasGuid = e.RoutePattern.Parameters.Any(p => p.ParameterPolicies.Any(x => x.Content == "guid"));
            foreach (var id in hasGuid ? IdsFor(raw) : [Guid.Empty])
            {
                string[] words = raw.StartsWith("reports/{key}", StringComparison.Ordinal) || raw.StartsWith("api/reports/{key}", StringComparison.Ordinal)
                    ? [.. ReportKeys()]
                    : raw.Contains("{entityType}", StringComparison.Ordinal) ? ["employee", "paycheck", "journal_entry"] : raw.Contains("{state", StringComparison.Ordinal) ? ["nc"] : ["nothing-here"];
                foreach (var word in words)
                    paths.Add("/" + string.Join('/', e.RoutePattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
                    {
                        RoutePatternLiteralPart literal => literal.Content,
                        RoutePatternSeparatorPart separator => separator.Content,
                        RoutePatternParameterPart p when p.ParameterPolicies.Any(x => x.Content == "guid") => id.ToString(),
                        RoutePatternParameterPart { Name: "quarter" } => "4",
                        RoutePatternParameterPart p when p.ParameterPolicies.Any(x => x.Content == "int") => "2026",
                        _ => word,
                    })))));
            }
        }

        return [.. paths.Distinct().Order(StringComparer.Ordinal)];
    }

    private IReadOnlyList<string> ReportKeys()
    {
        using var scope = _app.Services.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<ReportCatalog>().All.Select(r => r.Key)];
    }

    private static bool Skip(string raw) =>
        raw.StartsWith("log", StringComparison.Ordinal) || raw.StartsWith('_') || raw.StartsWith("companies", StringComparison.Ordinal)
        || raw.StartsWith("hooks", StringComparison.Ordinal) || raw.StartsWith("setup", StringComparison.Ordinal) || raw.StartsWith("account/", StringComparison.Ordinal);

    private async Task<List<(string Path, string Found)>> Crawl(HttpClient browser, IEnumerable<string> paths)
    {
        var leaks = new List<(string, string)>();
        foreach (var path in paths)
        {
            HttpResponseMessage response;
            try
            {
                response = await browser.GetAsync(path);
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                leaks.Add((path, "threw " + ex.GetType().Name + " " + ex.Message.Split('\n')[0]));
                continue;
            }

            if (!response.IsSuccessStatusCode)
                continue;
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            var text = type.Contains("pdf", StringComparison.Ordinal) ? Pdf(bytes) : type.Contains("zip", StringComparison.Ordinal) || type.Contains("openxml", StringComparison.Ordinal) ? Zip(bytes) : WebUtility.HtmlDecode(Encoding.UTF8.GetString(bytes));
            // What was typed in the search box comes back on the page: that's no leak.
            if (path.IndexOf("q=", StringComparison.Ordinal) is var q and >= 0)
                text = text.Replace(path[(q + 2)..], "", StringComparison.Ordinal);

            // A bank account's own pages have each check's amount, as the bank's statement does, never whose it is.
            var bank = path.Contains(_checking.ToString(), StringComparison.Ordinal);
            var found = Canaries.Where(c => text.Contains(c, StringComparison.Ordinal) && !(bank && c is "1,974.61" or "1974.61")).ToList();
            if (found.Count > 0)
                leaks.Add((path, string.Join(" | ", found)));
        }

        return leaks;
    }

    private static string Pdf(byte[] bytes)
    {
        try
        {
            using var d = UglyToad.PdfPig.PdfDocument.Open(bytes);
            return string.Join('\n', d.GetPages().Select(p => p.Text));
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string Zip(byte[] bytes)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
        return string.Join('\n', zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }));
    }

    private static readonly string[] Extra =
    [
        "/search?q=Quillfeather", "/api/search?q=Quillfeather", "/api/search?q=2927.60", "/search?q=2927.60", "/go/find?q=Quillfeather",
        "/audit?entityType=paycheck", "/audit?entityType=employee", "/api/audit?entityType=paycheck", "/api/audit?entityType=employee&take=100", "/api/audit?take=500",
        "/reports/builder?from=2026-12-01&to=2026-12-31", "/reports/general-ledger?from=2026-12-01&to=2026-12-31", "/journal?q=Quillfeather",
        "/api/reports/general-ledger/table?from=2026-12-01&to=2026-12-31", "/settings/communications",
        "/api/notes/employee/00000000-0000-0000-0000-000000000000",
    ];

    /// <summary>Every GET route of the app as people who have no payroll access: no page or answer shows Zelda's name with her pay.</summary>
    [Fact]
    public async Task Nobody_without_payroll_access_reads_a_persons_pay_anywhere()
    {
        await SendStubs();
        var paths = Paths("GET", r => !Skip(r)).Concat(Extra).Concat([$"/api/accounts/{_wages}/register", $"/accounts/{_garnishments}", $"/audit?entityType=employee&entityId={_employee}"]).Distinct().ToList();
        var all = new List<string>();
        var total = 0;
        foreach (var who in new[] { "viewer", "clerk", "banker", "reporter", "bookkeeper", "seller" })
        {
            var leaks = await Crawl(await SignIn(who), paths);
            total += leaks.Count;
            all.Add($"== {who}: {leaks.Count}");
            foreach (var (p, f) in leaks)
                all.Add($"{p}  ->  {f}");
        }

        foreach (var scopes in new[] { new[] { "ledger:read" }, ["reports:read"], ["banking:read"], ["data:read"] })
        {
            // The backup and the export are the whole company, which is what a key for "data" is given out for.
            var leaks = (await Crawl(await WithKey(scopes), paths.Where(p => p.StartsWith("/api", StringComparison.Ordinal))))
                .Where(l => !(scopes is ["data:read"] && l.Path is "/api/backup" or "/api/export")).ToList();
            total += leaks.Count;
            all.Add($"== key {string.Join(',', scopes)}: {leaks.Count}");
            foreach (var (p, f) in leaks)
                all.Add($"{p}  ->  {f}");
        }

        Assert.True(total == 0, string.Join('\n', all));
    }

    private async Task SendStubs()
    {
        await In<EmailService, EmailSettings>(s => s.SaveSettingsAsync(new EmailSettingsCommand(
            EmailDelivery.Folder, null, 587, SmtpSecurity.Auto, null, null, false, "books@company.test", "Company", "sales-team@company.test")));
        await In<EmailService, EmailRun>(s => s.SendEachAsync([new EmailSource(OpenBook.Domain.Email.EmailKind.PayStub, _paycheck)]));
    }

    [Fact]
    public async Task What_they_see_instead_adds_up_to_the_same()
    {
        var (from, to) = (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        async Task<T> As<T>(bool hidden, Func<IServiceProvider, Task<T>> work)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            if (hidden)
                scope.ServiceProvider.GetRequiredService<IPayrollSight>().Hide();
            return await work(scope.ServiceProvider);
        }

        Task<IReadOnlyList<LedgerLine>> Lines(IServiceProvider sp) => sp.GetRequiredService<ILedgerStore>().GetLinesAsync(from, to, default);
        var every = await As(false, Lines);
        var hidden = await As(true, Lines);
        Assert.True(hidden.Count < every.Count);
        Assert.Equal(every.GroupBy(l => (l.AccountId, l.Date)).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount)), hidden.GroupBy(l => (l.AccountId, l.Date)).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount)));
        Assert.All(hidden.GroupBy(l => l.JournalEntryId), g => Assert.Equal(0m, g.Sum(l => l.Amount)));
        Assert.Contains(hidden, l => l.EntryMemo == "Payroll, 2 paychecks");
        Assert.DoesNotContain(hidden, l => l.EntryMemo?.Contains("Quillfeather", StringComparison.Ordinal) == true || l.LineMemo?.Contains("ORDER", StringComparison.Ordinal) == true);

        // The bank account keeps each check to tick, without a name; the wages account has the day's as one line.
        Task<IReadOnlyList<OpenBook.Application.Banking.AccountLine>> Bank(IServiceProvider sp, Guid account) => sp.GetRequiredService<OpenBook.Application.Banking.IBankingStore>().GetAccountLinesAsync(account, default);
        var checks = await As(true, sp => Bank(sp, _checking));
        Assert.Equal((await As(false, sp => Bank(sp, _checking))).Select(l => (l.JournalLineId, l.Amount)), checks.Select(l => (l.JournalLineId, l.Amount)));
        Assert.All(checks.Where(l => l.Source == Paycheck.Source), l => Assert.StartsWith("Paycheck", l.EntryMemo, StringComparison.Ordinal));
        Assert.Equal((await As(false, sp => Bank(sp, _wages))).Sum(l => l.Amount), (await As(true, sp => Bank(sp, _wages))).Sum(l => l.Amount));

        // The books check still reads every line, and finds nothing wrong, for someone who can't see pay.
        var books = await As(true, sp => sp.GetRequiredService<OpenBook.Application.Ledger.BooksCheckService>().RunAsync());
        Assert.DoesNotContain(books.Results, r => r.Outcome == OpenBook.Application.Ledger.CheckOutcome.Problem);
        // A report sent in someone's name shows what they may see.
        Assert.False(await In<PayrollReaders, bool>(s => s.SeesPayAsync("bookkeeper")));
        Assert.False(await In<PayrollReaders, bool>(s => s.SeesPayAsync("clerk")));
        Assert.False(await In<PayrollReaders, bool>(s => s.SeesPayAsync("nobody")));
        Assert.True(await In<PayrollReaders, bool>(s => s.SeesPayAsync("payonly")));
        Assert.True(await In<PayrollReaders, bool>(s => s.SeesPayAsync("accountant")));
    }
}
