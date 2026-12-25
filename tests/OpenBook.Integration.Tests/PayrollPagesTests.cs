using System.Net;
using System.Text.RegularExpressions;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll through its pages (L10 P1 + P2, and P5 direct deposit): turned off it says what it does, turning it on puts it in the menu, an
/// employee and a paycheck are made, worked out, shown with their math, approved and voided, and the full Social
/// Security number never reaches a page.
/// </summary>
public sealed partial class PayrollPagesTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    [GeneratedRegex("<select id=\"approve-bank\" name=\"bankAccountId\" required>\\s*<option value=\"([0-9a-f-]+)\"")]
    private static partial Regex FirstBank();

    private Task<HttpResponseMessage> Post(string page, string action, params (string Name, string Value)[] fields)
    {
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value) };
        foreach (var (name, value) in fields)
            form[name] = value;
        return app.Browser.PostAsync(action, new FormUrlEncodedContent(form));
    }

    [Fact]
    public async Task Payroll_is_turned_on_then_an_employee_is_paid_through_the_pages()
    {
        var browser = app.Browser;
        var off = await browser.GetStringAsync("/payroll");
        Assert.Contains("Turn on payroll", off, StringComparison.Ordinal);
        // Payroll is in the menu while it's off too, so it can be found (first-look review, 2026-12-21).
        Assert.Contains("href=\"/payroll\" class=\"area-link", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        var on = await Post(off, "/payroll/turn-on");
        Assert.Equal("/payroll?on=1", on.Headers.Location?.OriginalString);
        var home = await browser.GetStringAsync("/payroll?on=1");
        Assert.Contains("Preview:", home, StringComparison.Ordinal);
        Assert.Contains("href=\"/payroll\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        var newEmployee = await browser.GetStringAsync("/payroll/employees/new");
        // A new employee is entered in three steps (first-look review, 2026-12-21); shortcuts.js shows one at a time.
        Assert.Contains("data-steps=\"true\"", newEmployee, StringComparison.Ordinal);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(newEmployee, "<section class=\"form-step\" data-step"));
        var saved = await Post(newEmployee, "/payroll/employees",
            ("firstName", "Dana"), ("lastName", "Reyes"), ("ssn", "123-45-6789"), ("hireDate", "2026-06-01"), ("payType", "Hourly"), ("rate", "25"),
            ("frequency", "Weekly"), ("defaultHours", "40"), ("workState", "GA"),
            ("hasW4", "true"), ("w4Version", "From2020"), ("w4Status", "SingleOrSeparate"), ("hasG4", "true"), ("g4Status", "SingleFiler"));
        var employeePath = saved.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith("/payroll/employees/", employeePath, StringComparison.Ordinal);
        var employeePage = await browser.GetStringAsync(employeePath);
        // Changing someone shows the whole form at once.
        Assert.DoesNotContain("data-steps=\"true\"", employeePage, StringComparison.Ordinal);
        Assert.Contains("Dana Reyes", employeePage, StringComparison.Ordinal);
        var list = await browser.GetStringAsync("/payroll/employees");
        Assert.Contains("-6789", list, StringComparison.Ordinal);
        Assert.DoesNotContain("123-45-6789", employeePage + list, StringComparison.Ordinal);
        Assert.DoesNotContain("123456789", employeePage + list, StringComparison.Ordinal);

        var id = employeePath.Split('/')[3].Split('?')[0];
        var newPaycheck = await browser.GetStringAsync($"/payroll/paychecks/new?employee={id}");
        Assert.Contains("New paycheck for Dana Reyes", newPaycheck, StringComparison.Ordinal);
        var drafted = await Post(newPaycheck, "/payroll/paychecks",
            ("employeeId", id), ("periodStart", "2027-01-09"), ("periodEnd", "2027-01-15"), ("payDate", "2027-01-15"), ("regularHours", "40"), ("overtimeHours", "2"));
        var paycheckPath = drafted.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith("/payroll/paychecks/", paycheckPath, StringComparison.Ordinal);
        var draft = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("1,075.00", draft, StringComparison.Ordinal);
        Assert.Contains("Show the math", draft, StringComparison.Ordinal);
        Assert.Contains("Federal income tax", draft, StringComparison.Ordinal);
        Assert.Contains("Approve and post", draft, StringComparison.Ordinal);

        // With no bank account yet the page says where to add one; then one is added on the chart of accounts.
        Assert.Contains("Add a bank account", draft, StringComparison.Ordinal);
        var accountPage = await browser.GetStringAsync("/accounts/new");
        await Post(accountPage, "/accounts/new", ("_handler", "account"), ("Input.Name", "Payroll Checking"), ("Input.Type", "Bank"));

        // Type over the federal tax, then approve from the bank account.
        var typed = await Post(draft, paycheckPath, ("periodStart", "2027-01-09"), ("periodEnd", "2027-01-15"), ("payDate", "2027-01-15"),
            ("regularHours", "40"), ("overtimeHours", "2"), ("typed:FederalIncomeTax", "100.00"));
        Assert.Equal($"{paycheckPath}?saved=1", typed.Headers.Location?.OriginalString);
        draft = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("Typed over", draft, StringComparison.Ordinal);
        var bank = FirstBank().Match(draft);
        Assert.True(bank.Success, "No bank account to pay from.");
        var approved = await Post(draft, $"{paycheckPath}/approve", ("bankAccountId", bank.Groups[1].Value), ("checkNumber", "1001"));
        Assert.Equal($"{paycheckPath}?approved=1", approved.Headers.Location?.OriginalString);
        Assert.Matches("re due\\. +<a[^>]* href=\"/payroll/liabilities\"",
            await browser.GetStringAsync($"{paycheckPath}?approved=1"));
        var posted = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("Paycheck 1 for Dana Reyes", posted, StringComparison.Ordinal);
        Assert.Contains("Journal entry", posted, StringComparison.Ordinal);
        Assert.Contains("Void paycheck", posted, StringComparison.Ordinal);

        Assert.Matches("<a href=\"/payroll/paychecks/[0-9a-f-]+\">Dana Reyes<span class=\"visually-hidden\">, paid ", await browser.GetStringAsync("/payroll/paychecks"));
        Assert.Contains("Reyes, Dana", await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
        var settings = await browser.GetStringAsync("/payroll/settings");
        Assert.Contains("FICA Payable", settings, StringComparison.Ordinal);
        Assert.Contains("Publication 15-T (2027)", settings, StringComparison.Ordinal);

        var voided = await Post(posted, $"{paycheckPath}/void", ("reason", "Wrong week"));
        Assert.Equal($"{paycheckPath}?voided=1", voided.Headers.Location?.OriginalString);
        var voidedPage = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("Wrong week", voidedPage, StringComparison.Ordinal);

        // The next step: a replacement for the same period, pay date and hours.
        var replace = $"/payroll/paychecks/new?employee={id}&replace={paycheckPath.Split('/')[3]}";
        Assert.Contains("Make the replacement", voidedPage, StringComparison.Ordinal);
        Assert.Contains(replace, WebUtility.HtmlDecode(voidedPage), StringComparison.Ordinal);
        var replacement = await browser.GetStringAsync(replace);
        Assert.Contains("replaces voided paycheck 1", replacement, StringComparison.Ordinal);
        Assert.Contains("name=\"periodStart\" type=\"date\" required value=\"2027-01-09\"", replacement, StringComparison.Ordinal);
        Assert.Contains("name=\"payDate\" type=\"date\" required value=\"2027-01-15\"", replacement, StringComparison.Ordinal);
        Assert.Contains("name=\"overtimeHours\" inputmode=\"decimal\" value=\"2\"", replacement, StringComparison.Ordinal);
        Assert.Contains("They aren&#x27;t copied", replacement, StringComparison.Ordinal);

        // A pay run (L10 P3): started for the weekly schedule, reviewed, approved all, then its checks and stubs printed.
        var workweek = await Post(settings, "/payroll/settings", ("workweekStart", "Sunday"));
        Assert.Equal("/payroll/settings?saved=1", workweek.Headers.Location?.OriginalString);
        Assert.Contains("<option value=\"Sunday\" selected", await browser.GetStringAsync("/payroll/settings"), StringComparison.Ordinal);
        var start = await browser.GetStringAsync("/payroll/runs/new");
        Assert.Contains("Work out the paychecks", start, StringComparison.Ordinal);
        var started = await Post(start, "/payroll/runs", ("frequency", "Weekly"), ("periodStart", "2027-01-16"), ("periodEnd", "2027-01-22"), ("payDate", "2027-01-22"));
        var runPath = started.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith("/payroll/runs/", runPath, StringComparison.Ordinal);
        var run = await browser.GetStringAsync(runPath);
        Assert.Contains("Reyes, Dana", run, StringComparison.Ordinal);
        Assert.Contains("1,000.00", run, StringComparison.Ordinal);
        Assert.Contains("Approve all", run, StringComparison.Ordinal);
        // What "See notes" stands for is on the page, not in a tooltip, and each row's links say whose they are.
        Assert.Contains("Notes on these paychecks", run, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"badge\" title=", run, StringComparison.Ordinal);
        Assert.Contains("Change<span class=\"visually-hidden\"> Reyes, Dana</span>", run, StringComparison.Ordinal);
        Assert.Contains(runPath, await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
        bank = FirstBank().Match(run);
        Assert.True(bank.Success, "No bank account to pay from on the run.");
        var all = await Post(run, $"{runPath}/approve", ("bankAccountId", bank.Groups[1].Value));
        Assert.Equal($"{runPath}?approved=1", all.Headers.Location?.OriginalString);
        run = await browser.GetStringAsync($"{runPath}?approved=1");
        Assert.Contains("Print paychecks", run, StringComparison.Ordinal);
        Assert.Contains("Email pay stubs", run, StringComparison.Ordinal);
        // The next check after the one typed on the first paycheck.
        Assert.Contains("value=\"1002\"", run, StringComparison.Ordinal);

        var checks = await Post(run, $"{runPath}/checks", ("firstNumber", "1002"));
        Assert.Equal("application/pdf", checks.Content.Headers.ContentType?.MediaType);
        var stubs = await browser.GetAsync($"{runPath}/stubs");
        Assert.Equal("application/pdf", stubs.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Pay runs", await browser.GetStringAsync("/payroll/runs"), StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"effectiveDate\" type=\"date\" required value=\"([0-9-]+)\"")]
    private static partial Regex EffectiveDate();

    [GeneratedRegex("href=\"(/payroll/direct-deposit/files/[0-9a-f-]+)\"")]
    private static partial Regex FileLink();

    [Fact]
    public async Task An_employee_is_paid_by_direct_deposit_through_the_pages()
    {
        var browser = app.Browser;
        var home = await browser.GetStringAsync("/payroll");
        if (home.Contains("Turn on payroll", StringComparison.Ordinal))
            await Post(home, "/payroll/turn-on");
        var saved = await Post(await browser.GetStringAsync("/payroll/employees/new"), "/payroll/employees",
            ("firstName", "Robin"), ("lastName", "Diaz"), ("ssn", "123-45-6788"), ("hireDate", "2026-06-01"), ("payType", "Hourly"), ("rate", "20"),
            ("frequency", "Weekly"), ("defaultHours", "40"), ("workState", "GA"),
            ("hasW4", "true"), ("w4Version", "From2020"), ("w4Status", "SingleOrSeparate"), ("hasG4", "true"), ("g4Status", "SingleFiler"));
        var employeePath = saved.Headers.Location!.OriginalString.Split('?')[0];
        var id = employeePath.Split('/')[3];
        Assert.Contains("Set up direct deposit", await browser.GetStringAsync(employeePath), StringComparison.Ordinal);

        // The account, typed on the employee's direct deposit page: kept as its last four.
        var depositPath = $"{employeePath}/direct-deposit";
        var page = await browser.GetStringAsync(depositPath);
        var added = await Post(page, depositPath, ("routing", "021000021"), ("accountNumber", "4455667788"), ("kind", "Checking"), ("split", "Rest"));
        Assert.Equal($"{depositPath}?saved=1", added.Headers.Location?.OriginalString);
        page = await browser.GetStringAsync(depositPath);
        Assert.Contains("7788", page, StringComparison.Ordinal);
        Assert.DoesNotContain("4455667788", page, StringComparison.Ordinal);

        // A bank account with the bank's ACH details.
        var accounts = await browser.GetStringAsync("/accounts/new");
        await Post(accounts, "/accounts/new", ("_handler", "account"), ("Input.Name", "Deposit Checking"), ("Input.Type", "Bank"));
        var drafted = await Post(await browser.GetStringAsync($"/payroll/paychecks/new?employee={id}"), "/payroll/paychecks",
            ("employeeId", id), ("periodStart", "2027-01-09"), ("periodEnd", "2027-01-15"), ("payDate", "2027-01-15"), ("regularHours", "40"));
        var paycheckPath = drafted.Headers.Location!.OriginalString.Split('?')[0];
        var draft = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("By direct deposit", draft, StringComparison.Ordinal);
        var bankId = Regex.Match(draft, "<option value=\"([0-9a-f-]+)\">Deposit Checking</option>").Groups[1].Value;
        await Post(draft, "/purchases/ach/settings", ("accountId", bankId), ("destinationRouting", "011000015"), ("destinationName", "Federal Reserve Bank"),
            ("originId", "1123456789"), ("originName", "Test Company"), ("companyId", "1123456789"), ("companyName", "Test Company"));
        await Post(draft, $"{paycheckPath}/approve", ("bankAccountId", bankId));
        var posted = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("not in a bank file yet", posted, StringComparison.Ordinal);
        Assert.DoesNotContain("Print check", posted, StringComparison.Ordinal);

        // The bank file, made and downloaded from the Direct deposit page.
        var files = await browser.GetStringAsync("/payroll/direct-deposit");
        Assert.Contains("Robin Diaz", files, StringComparison.Ordinal);
        var made = await Post(files, "/payroll/direct-deposit/file", ("bankAccountId", bankId), ("effectiveDate", EffectiveDate().Match(files).Groups[1].Value),
            ("pick", paycheckPath.Split('/')[3]));
        Assert.Equal("/payroll/direct-deposit?done=file#files", made.Headers.Location?.OriginalString);
        files = await browser.GetStringAsync("/payroll/direct-deposit?done=file");
        var file = await browser.GetStringAsync(FileLink().Match(files).Groups[1].Value);
        Assert.Contains("PPDPAYROLL", file, StringComparison.Ordinal);
        Assert.Contains("4455667788", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_IRS_e_file_details_are_saved_and_the_returns_show_their_e_file_data()
    {
        var browser = app.Browser;
        var home = await browser.GetStringAsync("/payroll");
        // The first test here starts with payroll off: leave it as it was found.
        var wasOff = home.Contains("Turn on payroll", StringComparison.Ordinal);
        if (wasOff)
            await Post(home, "/payroll/turn-on");
        var settings = await browser.GetStringAsync("/payroll/settings");
        Assert.Contains("IRS e-file", settings, StringComparison.Ordinal);
        var saved = await Post(settings, "/payroll/settings/efile", ("nameControl", "test"), ("softwareId", ""), ("signerName", "Pat Owner"),
            ("signerTitle", "Owner"), ("signerPhone", "404-555-0100"));
        Assert.Equal("/payroll/settings?saved=1#efile", saved.Headers.Location?.OriginalString);
        settings = await browser.GetStringAsync("/payroll/settings");
        Assert.Contains("value=\"TEST\"", settings, StringComparison.Ordinal);
        Assert.Contains("value=\"4045550100\"", settings, StringComparison.Ordinal);
        var refused = await Post(settings, "/payroll/settings/efile", ("nameControl", "TOO.LONG"), ("softwareId", ""), ("signerName", ""), ("signerTitle", ""), ("signerPhone", ""));
        Assert.Contains("error=", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);

        Assert.Contains("Form 941 as IRS e-file data", await browser.GetStringAsync("/payroll/quarters/2026/1"), StringComparison.Ordinal);
        Assert.Contains("Form 940 as IRS e-file data", await browser.GetStringAsync("/payroll/years/2026"), StringComparison.Ordinal);
        if (wasOff)
            await Post(await browser.GetStringAsync("/payroll/settings"), "/payroll/turn-off");
    }
}
