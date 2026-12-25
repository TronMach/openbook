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
/// Payroll in the states with no income tax (L10 P7) through the services: a Texas and a Washington employee's paychecks
/// worked out with the company's state figures, approved (each state's payables made, one balanced entry, the books
/// check), the state's year to date for its wage base, the quarter's reports, deposits due and returns to file, a
/// payment to a state agency, the 940's state, and new hires due in 20 days.
/// </summary>
public sealed class PayrollStateTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    private static DateOnly D(int month, int day) => new(2026, month, day);

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private static readonly W4Details SingleW4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);

    private Task<Employee> Hire(string first, string state, decimal rate, DateOnly? hired = null, bool caresExempt = false) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Lopez", "5 Elm St\nAustin, TX 78701", hired ?? new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, WorkState: state, JobTitle: "Baker", CaresExempt: caresExempt),
            "123-45-6789", SingleW4, null));

    private async Task<Paycheck> Paid(Guid employeeId, DateOnly payDate, decimal hours = 40m)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employeeId, payDate.AddDays(-6), payDate, payDate, hours)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    [Fact]
    public async Task A_Texas_paycheck_posts_its_unemployment_to_the_states_own_payable_up_to_the_wage_base()
    {
        await Payroll(s => s.SetStateAsync("TX", 1.5m, 2026, null, "99-123456-7", false));
        var ana = await Hire("Ana", "TX", 50m); // $2,000 a week

        var first = await Paid(ana.Id, D(1, 9));
        Assert.Equal("TX", first.WorkState);
        Assert.Equal(30.00m, first.Amount(PayLineKind.StateUnemployment)); // 1.5% of $2,000
        Assert.Equal(2_000m, first.StateUnemploymentWages);
        Assert.Equal(0m, first.GeorgiaSutaWages);
        Assert.DoesNotContain(first.Lines, l => l.Kind is PayLineKind.GeorgiaIncomeTax or PayLineKind.GeorgiaSuta);

        // $9,000 base: $2,000 a week for four more weeks leaves $1,000 for the fifth paycheck, then none.
        for (var week = 1; week <= 3; week++)
            await Paid(ana.Id, D(1, 9).AddDays(7 * week));
        var fifth = await Paid(ana.Id, D(2, 6));
        Assert.Equal(1_000m, fifth.StateUnemploymentWages);
        Assert.Equal(15.00m, fifth.Amount(PayLineKind.StateUnemployment));
        var sixth = await Paid(ana.Id, D(2, 13));
        Assert.Equal(0m, sixth.Amount(PayLineKind.StateUnemployment));

        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(first.JournalEntryId!.Value));
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        Assert.Equal(-30.00m, entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == "Texas Unemployment Payable").Sum(l => l.Amount));
        Assert.Contains(chart.Find(entry.Lines.First(l => chart.Find(l.AccountId)!.Name == "Texas Unemployment Payable").AccountId)!.Name, "Texas Unemployment Payable");

        // The quarter's report, the deposit due with it, a payment against it and the return to file.
        var report = await Quarters(q => q.QuarterAsync(2026, 1));
        var texas = Assert.Single(report.States!);
        Assert.Equal("TX", texas.State.Code);
        Assert.Equal(12_000m, texas.Gross);
        Assert.Equal(9_000m, texas.Taxable);
        Assert.Equal(135.00m, texas.Total);
        Assert.Equal(135.00m, texas.OnPaychecks);
        Assert.Equal(D(4, 30), texas.Due);
        Assert.Null(report.Washington);
        Assert.Equal(135.00m, report.Reported(PayrollForm.UnemploymentTX));

        var liabilities = await Quarters(q => q.LiabilitiesAsync());
        var owed = Assert.Single(liabilities.Agencies, a => a.Agency == PayrollAgency.UnemploymentTX);
        Assert.Equal(135.00m, owed.Owed);
        Assert.Contains(PayrollAgency.UnemploymentTX, await Quarters(q => q.AgenciesAsync()));
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.UnemploymentTX, D(1, 9), D(2, 13), D(4, 20), 135.00m, _checking.Id)));
        Assert.True(Assert.Single((await Quarters(q => q.LiabilitiesAsync())).Agencies, a => a.Agency == PayrollAgency.UnemploymentTX).Owed == 0m);
        var payable = chart.Ordered(includeInactive: false).Select(x => x.Account).Single(a => a.Name == "Texas Unemployment Payable");
        Assert.Equal(0m, await Balance(payable.Id));

        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form == PayrollForm.UnemploymentTX && r.Due == D(4, 30));
        Assert.DoesNotContain(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form is PayrollForm.GeorgiaDol4 or PayrollForm.GeorgiaG7);
        _db.Clock.UtcNow = new DateTimeOffset(2026, 4, 20, 15, 0, 0, TimeSpan.Zero);
        await Quarters(q => q.MarkFiledAsync(2026, 1, PayrollForm.UnemploymentTX, D(4, 20), false, "TWC-1"));
        Assert.DoesNotContain(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form == PayrollForm.UnemploymentTX);

        var year = await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026));
        Assert.Equal("TX", year.Federal.State);
        Assert.False(year.Federal.MultiState);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task A_Washington_paycheck_withholds_paid_leave_and_WA_Cares_and_the_quarter_reports_them()
    {
        await Payroll(s => s.SetStateAsync("WA", 1.2m, 2026, null, null, largeEmployer: true));
        var bo = await Hire("Bo", "WA", 50m);
        var cy = await Hire("Cy", "WA", 25m, caresExempt: true);
        Assert.True(cy.CaresExempt);

        var boPay = await Paid(bo.Id, D(4, 10));
        Assert.Equal(16.14m, boPay.Amount(PayLineKind.WaPaidLeave)); // $2,000 × 1.13% × 71.43%
        Assert.Equal(6.46m, boPay.Amount(PayLineKind.WaPaidLeaveEmployer));
        Assert.Equal(11.60m, boPay.Amount(PayLineKind.WaCares));
        Assert.Equal(24.00m, boPay.Amount(PayLineKind.StateUnemployment)); // 1.2%
        Assert.Equal(2_000m, boPay.PaidLeaveWages);
        var cyPay = await Paid(cy.Id, D(4, 10));
        Assert.Equal(0m, cyPay.Amount(PayLineKind.WaCares));

        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(boPay.JournalEntryId!.Value));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        decimal Posted(string name) => entry!.Lines.Where(l => chart.Find(l.AccountId)!.Name == name).Sum(l => l.Amount);
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        Assert.Equal(-(16.14m + 6.46m), Posted("Washington Paid Leave Payable"));
        Assert.Equal(-11.60m, Posted("WA Cares Payable"));
        Assert.Equal(-24.00m, Posted("Washington Unemployment Payable"));

        var report = await Quarters(q => q.QuarterAsync(2026, 2));
        var wa = report.Washington!;
        Assert.Equal(2, wa.Rows.Count);
        Assert.Equal(3_000m, wa.Wages);
        Assert.Equal(11.60m, wa.Cares);
        Assert.Equal(80m, wa.Rows.Sum(r => r.Hours));
        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(D(7, 20))), r => r.Form == PayrollForm.WashingtonPaidLeave && r.Due == D(7, 31));
        var agencies = await Quarters(q => q.LiabilitiesAsync());
        Assert.Equal(11.60m, Assert.Single(agencies.Agencies, a => a.Agency == PayrollAgency.WashingtonCares).Owed);
        Assert.Equal(boPay.Amount(PayLineKind.WaPaidLeave) + boPay.Amount(PayLineKind.WaPaidLeaveEmployer) + cyPay.Amount(PayLineKind.WaPaidLeave) + cyPay.Amount(PayLineKind.WaPaidLeaveEmployer),
            Assert.Single(agencies.Agencies, a => a.Agency == PayrollAgency.WashingtonPaidLeave).Owed);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task Washington_counts_cafeteria_plan_pay_and_the_quarter_says_what_earlier_paychecks_left_out()
    {
        await Payroll(s => s.SetStateAsync("WA", 2m, 2026, null, "1", false));
        var ana = await Hire("Ana", "WA", 25m);
        await _db.InScope(sp => sp.GetRequiredService<PayrollBenefitService>().SaveAsync(ana.Id, null,
            new EmployeeBenefitCommand(PayLineKind.HealthPremium, BenefitMethod.Amount, 100m, null, "Plan", null, null)));
        await Paid(ana.Id, D(1, 9));
        var report = await Quarters(q => q.QuarterAsync(2026, 1));
        var washington = Assert.Single(report.States!);
        Assert.Equal((1_000m, 1_000m, 20m), (washington.Gross, washington.Taxable, washington.Total));
        Assert.DoesNotContain(report.Warnings, w => w.Contains("cafeteria", StringComparison.Ordinal));

        // One approved when the premium was still left out.
        await _db.InDb(db => db.Database.ExecuteSqlAsync($"UPDATE \"Paychecks\" SET \"StateUnemploymentWagesMinor\" = 90000"));
        Assert.Contains((await Quarters(q => q.QuarterAsync(2026, 1))).Warnings, w => w.Contains("left 100.00 of cafeteria plan deductions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task State_settings_are_audited_and_new_hires_are_due_in_20_days()
    {
        var setup = await Payroll(s => s.SetStateAsync("nv", 2.1m, 2026, 0m, "123", false));
        Assert.Equal("NV", setup.State);
        await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.SetStateAsync("GA", 1m, 2026, null, null, false)));
        var audits = await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(a => a.EntityType == PayrollService.SettingsEntity && a.EntityId == setup.Id).ToListAsync());
        Assert.Single(audits, a => a.Action == AuditAction.Created);

        var hire = await Hire("Di", "NV", 20m, hired: D(3, 2));
        Assert.Equal(D(3, 22), hire.NewHireDue);
        Assert.Contains(await Quarters(q => q.NewHiresAsync(D(3, 10))), e => e.Id == hire.Id);

        // A typed rate and no assessment: no Career Enhancement Program line.
        var pay = await Paid(hire.Id, D(3, 13));
        Assert.Equal(16.80m, pay.Amount(PayLineKind.StateUnemployment)); // 2.1% of $800
        Assert.Equal(0m, pay.Amount(PayLineKind.StateUnemploymentAssessment));
    }

    private Task<decimal> Balance(Guid accountId) => _db.InDb(async db =>
        (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
