using System.Net;
using System.Text.RegularExpressions;

namespace OpenBook.Integration.Tests;

/// <summary>What payroll's forms fill in and warn about: the salary in force for the period, and a payday the banks are closed on.</summary>
public sealed partial class PayrollFormsTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private Task<HttpResponseMessage> Post(string page, string action, params (string Name, string Value)[] fields)
    {
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value) };
        foreach (var (name, value) in fields)
            form[name] = value;
        return app.Browser.PostAsync(action, new FormUrlEncodedContent(form));
    }

    [GeneratedRegex("name=\"([^\"]+)\"[^>]*?value=\"([^\"]*)\"")]
    private static partial Regex FilledIn();

    /// <summary>What the form posting to <paramref name="action"/> sends when nothing on it is touched, with <paramref name="changes"/> typed over.</summary>
    private static (string Name, string Value)[] Untouched(string page, string action, params (string Name, string Value)[] changes)
    {
        var start = page.IndexOf($"action=\"{action}\"", StringComparison.Ordinal);
        var form = page[start..page.IndexOf("</form>", start, StringComparison.Ordinal)];
        var fields = Regex.Matches(form, "<input[^>]*>").Select(i => FilledIn().Match(i.Value)).Where(m => m.Success && !m.Value.Contains("checkbox", StringComparison.Ordinal))
            .GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value));
        fields.Remove("history");
        foreach (var (name, value) in changes)
            fields[name] = value;
        return [.. fields.Select(f => (f.Key, f.Value))];
    }

    [Fact]
    public async Task A_salary_filled_in_on_the_form_is_the_one_in_force_for_the_pay_period()
    {
        var browser = app.Browser;
        await Post(await browser.GetStringAsync("/payroll"), "/payroll/turn-on");
        var saved = await Post(await browser.GetStringAsync("/payroll/employees/new"), "/payroll/employees", ("firstName", "Rae"), ("lastName", "Stone"), ("hireDate", "2025-06-02"),
            ("payType", "Salary"), ("rate", "60000"), ("frequency", "Monthly"), ("workState", "GA"), ("overtimeExempt", "true"));
        var id = saved.Headers.Location!.OriginalString.Split('/')[3].Split('?')[0];
        // 72,000 a year from July 2026, and 84,000 from a year ahead, which nothing is paid at yet.
        foreach (var (from, rate) in new[] { ("2026-07-01", "72000"), (DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "84000") })
        {
            var changed = await Post(await browser.GetStringAsync($"/payroll/employees/{id}"), $"/payroll/employees/{id}/rate", ("from", from), ("rate", rate));
            Assert.DoesNotContain("error=", changed.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        var page = await browser.GetStringAsync($"/payroll/paychecks/new?employee={id}");
        Assert.Matches("id=\"pc-salary\"[^>]*value=\"6000.00\"", page);
        async Task<string> Made(string start, string end, params (string Name, string Value)[] typed)
        {
            var posted = await Post(page, "/payroll/paychecks", Untouched(page, "/payroll/paychecks", [("periodStart", start), ("periodEnd", end), ("payDate", end), .. typed]));
            return posted.Headers.Location!.OriginalString;
        }

        // The period moved on the form to one before the raise, the salary box untouched: the rate then. Typed over, it's what was typed.
        Assert.Contains("5,000.00", await browser.GetStringAsync(await Made("2026-06-01", "2026-06-30")), StringComparison.Ordinal);
        Assert.Contains("6,000.00", await browser.GetStringAsync(await Made("2026-07-01", "2026-07-31")), StringComparison.Ordinal);
        Assert.Contains("1,234.56", await browser.GetStringAsync(await Made("2026-06-01", "2026-06-30", ("salary", "1234.56"))), StringComparison.Ordinal);

        // A bonus on its own stays one when it's worked out again.
        var bonus = await Made("2026-07-01", "2026-07-31", ("salary", "0"), ("bonus", "500"));
        var draft = await browser.GetStringAsync(bonus);
        Assert.Matches("id=\"pc-salary\"[^>]*value=\"0.00\"", draft);
        await Post(draft, bonus, Untouched(draft, bonus));
        Assert.Matches("Gross pay</th><td></td><td class=\"num\">500.00", await browser.GetStringAsync(bonus));
    }

    [Fact]
    public async Task A_payday_on_a_bank_holiday_says_when_direct_deposits_arrive_and_in_which_year()
    {
        var browser = app.Browser;
        await Post(await browser.GetStringAsync("/payroll"), "/payroll/turn-on");
        var saved = await Post(await browser.GetStringAsync("/payroll/employees/new"), "/payroll/employees", ("firstName", "Ira"), ("lastName", "Vale"), ("hireDate", "2025-06-02"),
            ("payType", "Salary"), ("rate", "60000"), ("frequency", "Semimonthly"), ("workState", "GA"), ("overtimeExempt", "true"));
        var id = saved.Headers.Location!.OriginalString.Split('/')[3].Split('?')[0];
        async Task<string> Run(string start, string end, string payDate)
        {
            var started = await Post(await browser.GetStringAsync("/payroll/runs/new"), "/payroll/runs", ("frequency", "Semimonthly"), ("periodStart", start), ("periodEnd", end), ("payDate", payDate));
            var path = started.Headers.Location!.OriginalString;
            var page = await browser.GetStringAsync(path);
            await Post(page, $"{path}/discard");
            return page;
        }

        // By check nothing arrives early, so there's nothing to say.
        Assert.DoesNotContain("run-payday", await Run("2026-12-16", "2026-12-31", "2027-01-01"), StringComparison.Ordinal);
        var accounts = await browser.GetStringAsync($"/payroll/employees/{id}/direct-deposit");
        await Post(accounts, $"/payroll/employees/{id}/direct-deposit", ("routing", "021000021"), ("accountNumber", "123456789"), ("kind", "Checking"), ("split", "Rest"));

        // Friday, January 1, 2027 is a bank holiday: the money arrives on Thursday, in 2026.
        var newYear = await Run("2026-12-16", "2026-12-31", "2027-01-01");
        Assert.Contains("run-payday", newYear, StringComparison.Ordinal);
        Assert.Contains("12/31/2026", newYear, StringComparison.Ordinal);
        Assert.Contains("ask your accountant", newYear, StringComparison.Ordinal);
        // A Saturday inside a year: the day it arrives, nothing about the year. A banking day: nothing.
        var saturday = await Run("2027-01-01", "2027-01-15", "2027-01-16");
        Assert.Contains("1/15/2027", saturday, StringComparison.Ordinal);
        Assert.DoesNotContain("ask your accountant", saturday, StringComparison.Ordinal);
        Assert.DoesNotContain("run-payday", await Run("2027-01-01", "2027-01-15", "2027-01-15"), StringComparison.Ordinal);
    }
}
