using System.Net;
using System.Text.RegularExpressions;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll through its pages (L10 P1 + P2): turned off it says what it does, turning it on puts it in the menu, an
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
        Assert.DoesNotContain("href=\"/payroll\" class=\"area-link", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        var on = await Post(off, "/payroll/turn-on");
        Assert.Equal("/payroll?on=1", on.Headers.Location?.OriginalString);
        var home = await browser.GetStringAsync("/payroll?on=1");
        Assert.Contains("Preview:", home, StringComparison.Ordinal);
        Assert.Contains("href=\"/payroll\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        var newEmployee = await browser.GetStringAsync("/payroll/employees/new");
        var saved = await Post(newEmployee, "/payroll/employees",
            ("firstName", "Dana"), ("lastName", "Reyes"), ("ssn", "123-45-6789"), ("hireDate", "2026-06-01"), ("payType", "Hourly"), ("rate", "25"),
            ("frequency", "Weekly"), ("defaultHours", "40"), ("workState", "GA"),
            ("hasW4", "true"), ("w4Version", "From2020"), ("w4Status", "SingleOrSeparate"), ("hasG4", "true"), ("g4Status", "SingleFiler"));
        var employeePath = saved.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith("/payroll/employees/", employeePath, StringComparison.Ordinal);
        var employeePage = await browser.GetStringAsync(employeePath);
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
        var posted = await browser.GetStringAsync(paycheckPath);
        Assert.Contains("Paycheck 1 for Dana Reyes", posted, StringComparison.Ordinal);
        Assert.Contains("Journal entry", posted, StringComparison.Ordinal);
        Assert.Contains("Void paycheck", posted, StringComparison.Ordinal);

        Assert.Contains("Dana Reyes", await browser.GetStringAsync("/payroll/paychecks"), StringComparison.Ordinal);
        Assert.Contains("Reyes, Dana", await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
        var settings = await browser.GetStringAsync("/payroll/settings");
        Assert.Contains("FICA Payable", settings, StringComparison.Ordinal);
        Assert.Contains("Publication 15-T (2027)", settings, StringComparison.Ordinal);

        var voided = await Post(posted, $"{paycheckPath}/void", ("reason", "Wrong week"));
        Assert.Equal($"{paycheckPath}?voided=1", voided.Headers.Location?.OriginalString);
        Assert.Contains("Wrong week", await browser.GetStringAsync(paycheckPath), StringComparison.Ordinal);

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
}
