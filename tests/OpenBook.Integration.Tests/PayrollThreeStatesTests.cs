using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll in Illinois, Virginia and Arizona (2026-12-26) through the services: what each certificate asks for is kept and
/// used, the withholding is owed in the state's own payable, its deposits come due on the state's day, the quarter's
/// return and the year's W-2 file are there, and the books agree.
/// </summary>
public sealed class PayrollThreeStatesTests : IAsyncLifetime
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
            company.UpdateDetails("Prairie Test Bakery", company.BusinessType, "Prairie Test Bakery LLC", null, "312-555-0100", "12 Lake St\nChicago, IL 60601");
            company.SetTaxId("12-3456789");
            await db.SaveChangesAsync();
            return 0;
        });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private Task<T> Years<T>(Func<PayrollYearService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollYearService>()));

    [Theory]
    // $1,000 a week for three weeks in January.
    [InlineData("IL", StatePayer.Monthly, "17", 2, 16)]
    [InlineData("VA", StatePayer.Monthly, "51", 2, 25)]
    [InlineData("AZ", StatePayer.Monthly, "04", 2, 16)]
    public async Task A_states_withholding_is_owed_deposited_and_filed(string code, StatePayer payer, string fips, int dueMonth, int dueDay)
    {
        var state = PayrollStates.FindIncomeTax(code)!;
        await Payroll(s => s.SetStateAsync(code, null, null, null, null, false, (payer, "123456789")));
        var certificate = code == "AZ" ? new StateW4Details(D(1, 2), StateFilingStatus.SingleFiler, 0, 0m, false, 0, 2.5m) : new StateW4Details(D(1, 2), StateFilingStatus.SingleFiler, 2, 0m, false, 1);
        var lee = await Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails("Lee", "Park", "1 Elm St\nSpringfield, IL 62701", new DateOnly(2025, 6, 2), null, PayType.Hourly, 25m, PayFrequency.Weekly, DefaultHours: 40m, WorkState: code),
            "123-45-6789", new W4Details(D(1, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false), null, certificate));
        var kept = (await Payroll(s => s.GetEmployeeAsync(lee.Id)))!;
        Assert.Equal(code == "AZ" ? (0, 2.5m) : (1, (decimal?)null), (kept.StateW4OtherAllowances, kept.StateW4Percent));

        var paid = new List<Paycheck>();
        foreach (var date in new[] { D(1, 9), D(1, 16), D(1, 23) })
        {
            var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(lee.Id, date.AddDays(-6), date, date, 40m)));
            paid.Add(await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null)));
        }

        var each = paid[0].Amount(PayLineKind.StateIncomeTax);
        var expected = PayCalculator.StateIncomeTax(state, PayrollTables.StateIncomeFor(code, D(1, 9)).Rates!, kept.StateIncome!, 1_000m, 0m, 52);
        Assert.Equal(expected, each);
        Assert.True(each > 0m);
        if (code == "AZ")
            Assert.Equal(25.00m, each);

        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(paid[0].JournalEntryId!.Value));
        Assert.Equal(-each, entry!.Lines.Where(l => chart.Find(l.AccountId)!.Name == $"{state.Name} Withholding Payable").Sum(l => l.Amount));

        var agency = Assert.Single((await Quarters(q => q.LiabilitiesAsync())).Agencies, a => a.Agency == state.Withholding);
        var deposit = Assert.Single(agency.Deposits);
        Assert.Equal((D(dueMonth, dueDay), each * 3), (deposit.Deposit.Due, deposit.Deposit.Amount));
        Assert.Equal(each * 3, (await Quarters(q => q.QuarterAsync(2026, 1))).Reported(state.QuarterForm));
        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form == state.QuarterForm && r.Quarter == 1);

        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        var year = await Years(y => y.YearAsync(2026));
        Assert.Equal(new W2State(code, 3_000m, each * 3), Assert.Single(Assert.Single(year.W2s).States));
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "312-555-0100", "pat@bakery.test", "ab12cd34", 'N'));
        var (_, content) = await Years(y => y.StateW2FileAsync(2026, code));
        var text = Encoding.ASCII.GetString(content).Replace("\r\n", "", StringComparison.Ordinal);
        var rs = Enumerable.Range(0, text.Length / 512).Select(i => text.Substring(i * 512, 512)).Single(r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal(fips, rs.Substring(2, 2));

        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }

    [Fact]
    public async Task Arizona_offers_only_its_own_percentages()
    {
        var details = new EmployeeDetails("Lee", "Park", null, new DateOnly(2025, 6, 2), null, PayType.Hourly, 25m, PayFrequency.Weekly, WorkState: "AZ");
        await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.CreateEmployeeAsync(details, null, null, null, new StateW4Details(D(1, 2), StateFilingStatus.SingleFiler, 0, 0m, false, 0, 2.2m))));
    }
}
