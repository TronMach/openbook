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
/// Payroll in Alabama (L10 P9) through the services: an employee with an A-4, paychecks that withhold Alabama income tax
/// after their own federal tax and its unemployment; the withholding's deposits for a monthly payer (A-6, with the
/// third month on the A-1), the A-1 for each quarter and the A-3 for the year, the Form 10 W-2 file, and the books check.
/// </summary>
public sealed class PayrollAlabamaTests : IAsyncLifetime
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

    private Task<Employee> Hire(string first, decimal rate, StateW4Details? a4) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Park", "1 Elm St\nMobile, AL 36602", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, WorkState: "AL"),
            "123-45-6789", SingleW4, null, a4));

    private async Task<Paycheck> Paid(Guid employeeId, DateOnly payDate)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employeeId, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    [Fact]
    public async Task An_Alabama_paycheck_withholds_its_income_tax_after_the_federal_tax_and_files_through_the_year()
    {
        await Payroll(s => s.SetStateAsync("AL", null, null, null, null, false, (StatePayer.Monthly, "R123456789")));
        var lee = await Hire("Lee", 25m, new StateW4Details(new DateOnly(2025, 6, 2), StateFilingStatus.SingleFiler, 1, 0m, false)); // $1,000 a week

        var first = await Paid(lee.Id, D(1, 9));
        var federal = first.Amount(PayLineKind.FederalIncomeTax);
        var rates = PayrollTables.StateIncomeFor("AL", D(1, 9)).Rates!;
        var expected = PayCalculator.StateIncomeTax(PayrollStates.FindIncomeTax("AL")!, rates, new StateIncomeSetup("AL", true, StateFilingStatus.SingleFiler, 1), 1_000m, 0m, 52,
            null, federal);
        Assert.True(expected > 0m);
        Assert.Equal(expected, first.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(27.00m, first.Amount(PayLineKind.StateUnemployment)); // the new account rate, 2.7%
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(first.JournalEntryId!.Value));
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        Assert.Equal(-expected, entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == "Alabama Withholding Payable").Sum(l => l.Amount));

        await Paid(lee.Id, D(1, 16));
        await Paid(lee.Id, D(3, 6));

        // Monthly payer: January's by February 16 (the 15th is a Sunday); March, the quarter's third month, with the A-1 by April 30.
        var al = Assert.Single((await Quarters(q => q.LiabilitiesAsync())).Agencies, a => a.Agency == PayrollAgency.WithholdingAL);
        Assert.Equal([(D(2, 16), expected * 2), (D(4, 30), expected)], al.Deposits.Select(d => (d.Deposit.Due, d.Deposit.Amount)));
        Assert.Contains(PayrollAgency.UnemploymentAL, await Quarters(q => q.AgenciesAsync()));
        Assert.Equal(expected * 3, (await Quarters(q => q.QuarterAsync(2026, 1))).Reported(PayrollForm.WithholdingAL));
        var due = await Quarters(q => q.ReturnsDueAsync(D(4, 20)));
        Assert.Contains(due, r => r.Form == PayrollForm.WithholdingAL && r.Quarter == 1 && r.Due == D(4, 30));
        Assert.Contains(due, r => r.Form == PayrollForm.UnemploymentAL);

        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(new DateOnly(2027, 1, 10))), r => r.Form == PayrollForm.AnnualAL && r.Quarter == 0);
        var year = await Years(y => y.YearAsync(2026));
        Assert.Equal(new W2State("AL", 3_000m, expected * 3), Assert.Single(Assert.Single(year.W2s).States));
        Assert.Equal("R123456789", year.StateIds!["AL"]);
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "404-555-0100", "pat@bakery.test", "ab12cd34", 'N'));
        var (name, content) = await Years(y => y.StateW2FileAsync(2026, "AL"));
        Assert.Equal("W2Report.txt", name);
        var text = Encoding.ASCII.GetString(content);
        Assert.DoesNotContain('\n', text);
        var rs = Enumerable.Range(0, text.Length / 512).Select(i => text.Substring(i * 512, 512)).Single(r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal("R123456789", rs.Substring(247, 10));
        Assert.Equal("01", rs.Substring(273, 2));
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
