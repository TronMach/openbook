using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Finding payroll's tax pages (Go to anything, the AI guide file, the menu), what's late set apart on Payroll and in
/// words on Home, the plain e-file box, and the paychecks the positive pay file leaves out.
/// </summary>
public sealed partial class PayrollDuePagesTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private Task<HttpResponseMessage> Post(string page, string action, params (string Name, string Value)[] fields)
    {
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value) };
        foreach (var (name, value) in fields)
            form[name] = value;
        return app.Browser.PostAsync(action, new FormUrlEncodedContent(form));
    }

    [GeneratedRegex("<option value=\"([0-9a-f-]+)\"[^>]*>Payroll Checking</option>")]
    private static partial Regex Bank();

    [Fact]
    public async Task Payroll_taxes_are_found_marked_late_and_explained_in_plain_words()
    {
        var browser = app.Browser;
        await Post(await browser.GetStringAsync("/payroll"), "/payroll/turn-on");

        // Go to anything and the AI guide know the pages for paying and filing.
        foreach (var (words, page) in new[]
        {
            ("pay liabilities", "/payroll/liabilities"), ("payroll taxes", "/payroll/liabilities"), ("quarterly returns", "/payroll/quarters"), ("941", "/payroll/quarters"),
            ("w-2", "/payroll/quarters"), ("direct deposit", "/payroll/direct-deposit"), ("payroll reports", "/payroll/reports"), ("void a paycheck", "/payroll/paychecks"),
        })
            Assert.Contains($"\"{page}\"", await browser.GetStringAsync($"/go/find?q={Uri.EscapeDataString(words)}"), StringComparison.Ordinal);
        var guide = await browser.GetStringAsync("/help/ai-guide.md");
        foreach (var page in new[] { "/payroll/liabilities", "/payroll/quarters", "/payroll/direct-deposit", "/payroll/reports" })
            Assert.Contains($"`{page}`", guide, StringComparison.Ordinal);

        // A paycheck of September 2026, paid by check: its 941 deposit was due October 15.
        var saved = await Post(await browser.GetStringAsync("/payroll/employees/new"), "/payroll/employees",
            ("firstName", "Dana"), ("lastName", "Reyes"), ("hireDate", "2026-06-01"), ("payType", "Hourly"), ("rate", "25"), ("frequency", "Weekly"), ("defaultHours", "40"), ("workState", "GA"));
        var id = saved.Headers.Location!.OriginalString.Split('/')[3].Split('?')[0];
        await Post(await browser.GetStringAsync("/accounts/new"), "/accounts/new", ("_handler", "account"), ("Input.Name", "Payroll Checking"), ("Input.Type", "Bank"));
        var drafted = await Post(await browser.GetStringAsync($"/payroll/paychecks/new?employee={id}"), "/payroll/paychecks",
            ("employeeId", id), ("periodStart", "2026-09-14"), ("periodEnd", "2026-09-20"), ("payDate", "2026-09-21"), ("regularHours", "40"));
        var paycheck = drafted.Headers.Location!.OriginalString.Split('?')[0];
        var draft = await browser.GetStringAsync(paycheck);
        await Post(draft, $"{paycheck}/approve", ("bankAccountId", Bank().Match(draft).Groups[1].Value), ("checkNumber", "1001"));

        var payroll = await browser.GetStringAsync("/payroll");
        var late = payroll.IndexOf("id=\"late-title\"", StringComparison.Ordinal);
        Assert.True(late > 0, "Nothing is listed as late.");
        Assert.Contains("IRS (941): it was due 10/15/2026", payroll[late..], StringComparison.Ordinal);
        Assert.Contains("Late: ", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        // The e-file box says there's nothing to do; the developer's part is shut.
        var quarter = await browser.GetStringAsync("/payroll/quarters/2026/3");
        Assert.Contains("There&#x27;s nothing you need to do here.", quarter, StringComparison.Ordinal);
        Assert.Matches("<details class=\"more-options\">\\s*<summary>Form 941 as IRS e-file data", quarter);

        // The positive pay page has the paycheck's check among the others, for someone who may open paychecks.
        var account = Bank().Match(await browser.GetStringAsync("/banking/positive-pay")).Groups[1].Value;
        var positive = await browser.GetStringAsync($"/banking/positive-pay?accountId={account}&from=2026-09-01&to=2026-09-30");
        Assert.DoesNotContain("Paychecks aren&#x27;t in this file.", positive, StringComparison.Ordinal);
        Assert.Contains("1001", positive, StringComparison.Ordinal);
        Assert.Contains("Dana Reyes", positive, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Past_pay_is_brought_in_compared_and_the_preview_notice_goes()
    {
        var browser = app.Browser;
        var home = await browser.GetStringAsync("/payroll");
        if (home.Contains("action=\"/payroll/turn-on\"", StringComparison.Ordinal))
            await Post(home, "/payroll/turn-on");
        var import = await browser.GetStringAsync("/payroll/import");
        Assert.Contains("Pay register (CSV or Excel)", import, StringComparison.Ordinal);
        Assert.Contains("There&#x27;s no past pay to compare yet.", await browser.GetStringAsync("/payroll/compare"), StringComparison.Ordinal);

        await using (var scope = app.App.Services.CreateAsyncScope())
        {
            var payroll = scope.ServiceProvider.GetRequiredService<PayrollService>();
            await payroll.CreateEmployeeAsync(new EmployeeDetails("Bo", "Hale", null, new DateOnly(2025, 6, 2), null, PayType.Salary, 104_000m, PayFrequency.Weekly, OvertimeExempt: true), null, null, null);
            await scope.ServiceProvider.GetRequiredService<PayRegisterImportService>().ImportAsync(new PayRegisterRequest("august.csv",
                "Employee,Period Begin,Period End,Pay Date,Gross Pay,Federal Income Tax,Social Security,Medicare\nBo Hale,08/03/2026,08/09/2026,08/14/2026,2000.00,900.00,124.00,29.00"));
        }

        var compare = await browser.GetStringAsync("/payroll/compare");
        Assert.Contains("0 of 1 match", compare, StringComparison.Ordinal);
        Assert.Contains("no W-4", compare, StringComparison.Ordinal);
        Assert.Contains("Preview:", await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
        Assert.Equal("/payroll/compare?saved=1", (await Post(compare, "/payroll/compare", ("accepted", "true"))).Headers.Location?.OriginalString);
        Assert.DoesNotContain("Preview:", await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
        Assert.Contains("august.csv", await browser.GetStringAsync("/payroll/import"), StringComparison.Ordinal);

        // What kind of business it is, on the settings page.
        var settings = await browser.GetStringAsync("/payroll/settings");
        Assert.Equal("/payroll/settings?saved=1", (await Post(settings, "/payroll/settings/employer", ("futaExempt", "true"), ("wagesStoppedOn", ""))).Headers.Location?.OriginalString);
        Assert.Contains("owes no federal unemployment tax and files no Form 940", await browser.GetStringAsync("/payroll/years/2026"), StringComparison.Ordinal);
        Assert.Contains("Not owed", await browser.GetStringAsync("/payroll/quarters"), StringComparison.Ordinal);
        await Post(settings, "/payroll/settings/employer", ("wagesStoppedOn", ""));
    }

    [Fact]
    public async Task The_guide_says_there_is_payroll()
    {
        var guide = await app.Browser.GetStringAsync("/help/user-guide.md");
        Assert.DoesNotContain("**No payroll", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("Run payroll in a payroll service", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("One company per installation", guide, StringComparison.Ordinal);
    }
}
