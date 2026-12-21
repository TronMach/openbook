using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll in South Carolina (L10 P9) through the services: an employee with an SC W-4, paychecks that withhold South
/// Carolina income tax on its brackets and its unemployment with the contingency assessment; the withholding's deposits
/// on the federal schedule, the WH-1605 for the first three quarters and the WH-1606 for the fourth and the year, the
/// W-2 file named as MyDORWAY wants it, and the books check.
/// </summary>
public sealed class PayrollSouthCarolinaTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    private static DateOnly D(int month, int day) => new(2026, month, day);

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        await _db.InDb(async db =>
        {
            var company = await db.Companies.SingleAsync();
            company.UpdateDetails("Peachtree Test Bakery", company.BusinessType, "Peachtree Test Bakery LLC", null, "404-555-0100", "12 Peach St\nAtlanta, GA 30303");
            company.SetTaxId("12-3456789");
            await db.SaveChangesAsync();
            return 0;
        });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private Task<T> Years<T>(Func<PayrollYearService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollYearService>()));

    private static readonly W4Details SingleW4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);

    private Task<Employee> Hire(string first, decimal rate, StateW4Details? scW4) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Park", "1 Elm St\nColumbia, SC 29201", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, WorkState: "SC"),
            "123-45-6789", SingleW4, null, scW4));

    private async Task<Paycheck> Paid(Guid employeeId, DateOnly payDate)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employeeId, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    [Fact]
    public async Task A_South_Carolina_paycheck_withholds_its_income_tax_and_files_through_the_year()
    {
        await Payroll(s => s.SetStateAsync("SC", null, null, null, null, false, (StatePayer.Semiweekly, "250012345")));
        var lee = await Hire("Lee", 25m, new StateW4Details(new DateOnly(2025, 6, 2), StateFilingStatus.SingleFiler, 3, 0m, false)); // $1,000 a week

        var first = await Paid(lee.Id, D(1, 9));
        // 2026 (WH-1603F): $52,000 − 3 × $5,000 − 10% ($5,200) = $31,800; ($31,800 − $18,230) × 6% + $437.70 = $1,251.90 ÷ 52 = $24.075, so $24.08.
        Assert.Equal(24.08m, first.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(10.00m, first.Amount(PayLineKind.StateUnemployment)); // the new employer rate, 1%
        Assert.Equal(0.60m, first.Amount(PayLineKind.StateUnemploymentAssessment)); // 0.06%
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(first.JournalEntryId!.Value));
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        Assert.Equal(-24.08m, entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == "South Carolina Withholding Payable").Sum(l => l.Amount));

        await Paid(lee.Id, D(1, 16));
        await Paid(lee.Id, D(2, 6));
        await Paid(lee.Id, D(10, 2));

        // South Carolina follows the federal schedule (monthly by default here), whatever payer type the setup holds.
        var liabilities = await Quarters(q => q.LiabilitiesAsync());
        var sc = Assert.Single(liabilities.Agencies, a => a.Agency == PayrollAgency.WithholdingSC);
        Assert.Equal((D(2, 16), 48.16m), (sc.Deposits[0].Deposit.Due, sc.Deposits[0].Deposit.Amount)); // February 15 is a Sunday
        Assert.Contains(PayrollAgency.UnemploymentSC, await Quarters(q => q.AgenciesAsync()));

        var report = await Quarters(q => q.QuarterAsync(2026, 1));
        Assert.Equal(72.24m, report.Reported(PayrollForm.WithholdingSC));
        var due = await Quarters(q => q.ReturnsDueAsync(D(4, 20)));
        Assert.Contains(due, r => r.Form == PayrollForm.WithholdingSC && r.Quarter == 1 && r.Due == D(4, 30));
        Assert.Contains(due, r => r.Form == PayrollForm.UnemploymentSC && r.Due == D(4, 30));

        // The fourth quarter has no WH-1605: the WH-1606 covers it and the year.
        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        var january = await Quarters(q => q.ReturnsDueAsync(new DateOnly(2027, 1, 10)));
        Assert.DoesNotContain(january, r => r.Form == PayrollForm.WithholdingSC && r.Quarter == 4);
        Assert.Contains(january, r => r.Form == PayrollForm.AnnualSC && r.Quarter == 0 && r.Due == new DateOnly(2027, 2, 1));

        var year = await Years(y => y.YearAsync(2026));
        Assert.Equal(new W2State("SC", 4_000m, 96.32m), Assert.Single(Assert.Single(year.W2s).States));
        Assert.Equal("250012345", year.StateIds!["SC"]);
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "404-555-0100", "pat@bakery.test", "ab12cd34", 'N'));
        var (name, content) = await Years(y => y.StateW2FileAsync(2026, "SC"));
        Assert.Equal("W2Report_26.txt", name);
        var rs = Assert.Single(Encoding.ASCII.GetString(content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries), r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal("45", rs.Substring(2, 2));
        Assert.Equal("00000009632", rs.Substring(286, 11));
        await AssertBooksAgree();
    }

    private Task<decimal> Balance(Guid accountId) => _db.InDb(async db =>
        (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
