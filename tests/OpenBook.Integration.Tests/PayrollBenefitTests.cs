using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's deductions, benefits, tips and overtime (L10 P6) through the services: an employee's setups taken by each
/// paycheck on its pay date, a deduction typed over on a draft, approving (the benefit and tip accounts made, one
/// balanced entry, the books check), the year so far for the limits, the year's W-2 and file, and the audit trail.
/// </summary>
public sealed class PayrollBenefitTests : IAsyncLifetime
{
    private static readonly DateOnly PayDay = new(2026, 6, 12);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Benefits<T>(Func<PayrollBenefitService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollBenefitService>()));

    private static readonly W4Details SingleW4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);
    private static readonly G4Details SingleG4 = new(new DateOnly(2025, 6, 2), GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false);

    private Task<Employee> NewEmployee(decimal rate = 25m) =>
        In(s => s.CreateEmployeeAsync(new EmployeeDetails("Dana", "Reyes", "12 Peach St\nMacon, GA 31201", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate,
            PayFrequency.Weekly, DefaultHours: 40m, BirthDate: new DateOnly(1980, 3, 1)), "123-45-6789", SingleW4, SingleG4));

    private static PaycheckDraft Week(Guid employeeId, DateOnly? payDate = null, decimal overtime = 0m, decimal cashTips = 0m, decimal chargedTips = 0m,
        IReadOnlyDictionary<PayLineKind, decimal>? typed = null)
    {
        var date = payDate ?? PayDay;
        return new PaycheckDraft(employeeId, date.AddDays(-6), date, date, 40m, overtime, Typed: typed, CashTips: cashTips, ChargedTips: chargedTips);
    }

    private Task<EmployeeBenefit> Add(Guid employeeId, PayLineKind kind, BenefitMethod method, decimal value, decimal? upTo = null, string? description = null,
        DateOnly? starts = null, DateOnly? ends = null) =>
        Benefits(b => b.SaveAsync(employeeId, null, new EmployeeBenefitCommand(kind, method, value, upTo, description, starts, ends)));

    [Fact]
    public async Task A_paycheck_takes_the_deductions_running_on_its_pay_date_and_posts_them_to_their_accounts()
    {
        var employee = await NewEmployee();
        await Add(employee.Id, PayLineKind.Retirement401k, BenefitMethod.PercentOfPay, 5m);
        await Add(employee.Id, PayLineKind.HealthPremium, BenefitMethod.Amount, 45m);
        await Add(employee.Id, PayLineKind.Garnishment, BenefitMethod.Amount, 60m, description: "Order 26-CV-0042, Bibb County clerk");
        await Add(employee.Id, PayLineKind.EmployerRetirement, BenefitMethod.MatchOfDeferral, 50m, 6m);
        await Add(employee.Id, PayLineKind.EmployerHealth, BenefitMethod.Amount, 150m);
        await Add(employee.Id, PayLineKind.AfterTaxDeduction, BenefitMethod.Amount, 10m, ends: PayDay.AddDays(-1)); // ended before this paycheck

        // 40 hours at $25, 2 hours of overtime, $80 of cash tips and $50 of card tips.
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id, overtime: 2m, cashTips: 80m, chargedTips: 50m)));
        Assert.Equal(1_000m + 75m + 130m, draft.Gross);
        Assert.Equal(53.75m, draft.Amount(PayLineKind.Retirement401k)); // 5% of the $1,075 of pay, tips not counted
        Assert.Equal(45m, draft.Amount(PayLineKind.HealthPremium));
        Assert.Equal(60m, draft.Amount(PayLineKind.Garnishment));
        Assert.Equal(26.88m, draft.Amount(PayLineKind.EmployerRetirement)); // half of the $53.75 deferral (under 6% of pay)
        Assert.Equal(150m, draft.Amount(PayLineKind.EmployerHealth));
        Assert.Equal(0m, draft.Amount(PayLineKind.AfterTaxDeduction));
        Assert.Equal(25m, draft.QualifiedOvertime); // the half of time and a half: 2 hours × $12.50
        Assert.Equal(1_205m - 53.75m - 45m, draft.FederalIncomeWages);
        Assert.Equal(1_205m - 45m, draft.SocialSecurityWages);
        Assert.Equal(130m, draft.SocialSecurityTips);
        Assert.Equal(draft.Gross - 80m - draft.EmployeeTaxes - draft.Deductions, draft.Net);

        var approved = await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(approved.JournalEntryId!.Value));
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        decimal Posted(string name) => entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == name).Sum(l => l.Amount);
        Assert.Equal(1_075m, Posted("Salaries and Wages")); // tips aren't the business's wages
        Assert.Equal(50m, Posted("Tips Owed to Employees")); // card tips paid out of what's held for the staff
        Assert.Equal(176.88m, Posted("Employee Benefits"));
        Assert.Equal(-(53.75m + 26.88m), Posted("Retirement Plan Payable"));
        Assert.Equal(-(45m + 150m), Posted("Health Insurance Payable"));
        Assert.Equal(-60m, Posted("Garnishments Payable"));
        Assert.Equal(-approved.Net, Posted("Checking"));
        Assert.DoesNotContain(chart.Ordered().Select(x => x.Account), a => a.Name == "HSA Contributions Payable"); // only what's needed is made

        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }

    [Fact]
    public async Task A_deduction_typed_on_a_draft_keeps_the_usual_amount_and_counts_toward_the_years_limit()
    {
        var employee = await NewEmployee(rate: 1_000m);
        await Add(employee.Id, PayLineKind.Retirement401k, BenefitMethod.Amount, 100m);
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id, typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.Retirement401k] = 24_300m })));
        var line = draft.Lines.Single(l => l.Kind == PayLineKind.Retirement401k);
        Assert.Equal(24_300m, line.Amount);
        Assert.Equal(100m, line.Calculated);
        Assert.True(line.Overridden);
        Assert.Equal(40_000m - 24_300m, draft.FederalIncomeWages);
        await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));

        // The next week's usual $100 stays within 2026's $24,500 (no catch-up at 46); $300 goes past it and warns.
        var next = await In(s => s.CreateDraftAsync(Week(employee.Id, PayDay.AddDays(7))));
        Assert.DoesNotContain("401(k)", next.Warnings ?? "", StringComparison.Ordinal);
        next = await In(s => s.UpdateDraftAsync(next.Id, Week(employee.Id, PayDay.AddDays(7), typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.Retirement401k] = 300m })));
        Assert.Contains("24,600.00", next.Warnings ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Setups_are_audited_on_the_employee_and_tips_need_an_occupation_code_for_the_W2_file()
    {
        var employee = await NewEmployee(rate: 2.13m);
        var hsa = await Add(employee.Id, PayLineKind.HsaContribution, BenefitMethod.Amount, 20m);
        await Benefits(b => b.SaveAsync(employee.Id, hsa.Id, new EmployeeBenefitCommand(PayLineKind.HsaContribution, BenefitMethod.Amount, 25m, null, "HSA Bank", null, null, true)));
        var saved = Assert.Single(await Benefits(b => b.ListAsync(employee.Id)));
        Assert.Equal(25m, saved.Value);
        Assert.True(saved.HsaFamily);
        var audit = await _db.InDb(db => db.AuditRecords.Where(a => a.EntityType == PayrollService.EmployeeEntity && a.EntityId == employee.Id).ToListAsync());
        Assert.Contains(audit, a => a.After!.Contains("HSA (pre-tax)", StringComparison.Ordinal));

        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id, cashTips: 600m)));
        await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        var year = await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026));
        var w2 = Assert.Single(year.W2s);
        Assert.Equal(600m, w2.Code("TP"));
        Assert.Equal(25m, w2.Code("W"));
        Assert.Equal(600m, w2.SocialSecurityTips);
        Assert.Contains(year.FileProblems, p => p.Contains("tipped occupation code", StringComparison.Ordinal));

        await Benefits(b => b.SetTipOccupationAsync(employee.Id, "101"));
        year = await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026));
        Assert.DoesNotContain(year.FileProblems, p => p.Contains("tipped occupation code", StringComparison.Ordinal));

        await Benefits(b => b.RemoveAsync(saved.Id).ContinueWith(_ => 0));
        Assert.Empty(await Benefits(b => b.ListAsync(employee.Id)));
    }

    [Fact]
    public async Task Box_12_DD_is_shown_only_when_payroll_settings_ask_for_it()
    {
        var employee = await NewEmployee();
        await Add(employee.Id, PayLineKind.HealthPremium, BenefitMethod.Amount, 40m);
        await Add(employee.Id, PayLineKind.EmployerHealth, BenefitMethod.Amount, 160m);
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        Assert.Equal(0m, Assert.Single((await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026))).W2s).Code("DD"));
        await Benefits(b => b.SetReportHealthCoverageAsync(true));
        Assert.Equal(200m, Assert.Single((await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026))).W2s).Code("DD"));
    }

    [Fact]
    public async Task A_setup_needs_payroll_on_and_an_employee()
    {
        var ex = await Assert.ThrowsAsync<EntityNotFoundException>(() => Add(Guid.CreateVersion7(), PayLineKind.Roth401k, BenefitMethod.Amount, 10m));
        Assert.NotNull(ex);
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(false));
        var employee = await _db.InDb(db => db.Set<Employee>().FirstOrDefaultAsync());
        Assert.Null(employee);
        var off = await Assert.ThrowsAsync<DomainException>(() => Add(Guid.CreateVersion7(), PayLineKind.Roth401k, BenefitMethod.Amount, 10m));
        Assert.Equal("payroll.off", off.Code);
    }
}
