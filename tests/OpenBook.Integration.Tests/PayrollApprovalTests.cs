using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Application.Segments;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Segments;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Approving looks again: a draft whose amounts would be different now (another paycheck approved since, a deduction, a
/// certificate or a rate changed), someone already paid for the period or no longer employed in it is refused by name
/// with nothing posted, and working it out again is always enough to approve it.
/// </summary>
public sealed class PayrollApprovalTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static EmployeeDetails Details(string first, PayType type = PayType.Salary, decimal rate = 96_000m, PayFrequency frequency = PayFrequency.Monthly, DateOnly? left = null,
        string state = "GA", Guid? classId = null) =>
        new(first, "Baker", null, new DateOnly(2025, 6, 2), left, type, rate, frequency, OvertimeExempt: type == PayType.Salary, DefaultHours: type == PayType.Hourly ? 40m : null,
            WorkState: state, ClassId: classId);

    private Task<Employee> Hire(EmployeeDetails details, W4Details? w4 = null) => In<PayrollService, Employee>(s => s.CreateEmployeeAsync(details, null, w4, null));

    private Task<PayRun> Start(DateOnly start, DateOnly end, PayFrequency frequency = PayFrequency.Monthly) =>
        In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(frequency, start, end, end)));

    private Task<PayRun> WorkOutAgain(PayRun run) => In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));

    private Task<PayRun> ApproveAll(PayRun run) => In<PayRunService, PayRun>(s => s.ApproveAllAsync(run.Id, _checking.Id));

    private Task<PayRunView> View(PayRun run) => In<PayRunService, PayRunView>(async s => (await s.GetAsync(run.Id))!);

    private Task<Paycheck> Draft(PaycheckDraft draft) => In<PayrollService, Paycheck>(s => s.CreateDraftAsync(draft));

    private Task<Paycheck> Approve(Paycheck paycheck) => In<PayrollService, Paycheck>(s => s.ApproveAsync(paycheck.Id, _checking.Id, null));

    private Task<EmployeeBenefit> Deduct(Employee employee, PayLineKind kind, decimal amount) =>
        In<PayrollBenefitService, EmployeeBenefit>(s => s.SaveAsync(employee.Id, null, new EmployeeBenefitCommand(kind, BenefitMethod.Amount, amount, null, "Order 12", null, null)));

    private async Task<List<Paycheck>> Posted(Guid employeeId) =>
        [.. (await In<PayrollService, IReadOnlyList<PaycheckView>>(s => s.ListPaychecksAsync(employeeId))).Select(p => p.Paycheck).Where(p => p.Counts)];

    private Task<int> Entries() => _db.InDb(db => db.JournalEntries.CountAsync());

    private async Task<DomainException> Refused(string code, Func<Task> work)
    {
        var before = await Entries();
        var ex = await Assert.ThrowsAsync<DomainException>(work);
        Assert.Equal(code, ex.Code);
        Assert.Equal(before, await Entries());
        return ex;
    }

    [Fact]
    public async Task Two_runs_worked_out_together_keep_the_years_wage_limits()
    {
        var ana = await Hire(Details("Ana"));
        var bo = await Hire(Details("Bo"));
        await Hire(Details("Cy", rate: 12_000m)); // 1,000 a month: nowhere near a limit, so nothing changes for Cy
        var january = await Start(D(1, 1), D(1, 31));
        var february = await Start(D(2, 1), D(2, 28));
        await ApproveAll(january);

        // One message names everyone it's about, and nobody it isn't.
        var ex = await Refused("payrun.changed", () => ApproveAll(february));
        Assert.Contains("Ana Baker", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Bo Baker", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Cy Baker", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Work it out again", ex.Message, StringComparison.Ordinal);

        await WorkOutAgain(february);
        await ApproveAll(february);
        foreach (var employee in new[] { ana, bo })
        {
            var posted = await Posted(employee.Id);
            Assert.Equal((2, 7_000m, 9_500m), (posted.Count, posted.Sum(p => p.FutaWages), posted.Sum(p => p.GeorgiaSutaWages)));
        }
    }

    [Fact]
    public async Task A_bonus_and_a_paycheck_worked_out_together_stop_Social_Security_at_the_base()
    {
        var rich = await Hire(Details("Rich", rate: 2_040_000m)); // 170,000 a month of the year's 184,500
        await Approve(await Draft(new PaycheckDraft(rich.Id, D(1, 1), D(1, 31), D(1, 31))));
        var bonus = await Draft(new PaycheckDraft(rich.Id, D(2, 1), D(2, 28), D(2, 28), SalaryAmount: 0m, Bonus: 20_000m));
        var pay = new PaycheckDraft(rich.Id, D(2, 1), D(2, 28), D(2, 28), SalaryAmount: 20_000m);
        var second = await Draft(pay);
        await Approve(bonus);
        await Refused("paycheck.changed", () => Approve(second));

        await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(second.Id, pay));
        await Approve(second);
        Assert.Equal((184_500m, 11_439m), ((await Posted(rich.Id)).Sum(p => p.SocialSecurityWages), (await Posted(rich.Id)).Sum(p => p.Amount(PayLineKind.SocialSecurity))));
    }

    [Theory]
    [InlineData("deduction")]
    [InlineData("w4")]
    [InlineData("suta")]
    [InlineData("rate")]
    public async Task What_changed_since_the_draft_is_taken_in_before_it_can_be_approved(string change)
    {
        var ana = await Hire(Details("Ana", PayType.Hourly, 25m, PayFrequency.Weekly));
        await Hire(Details("Bo", PayType.Hourly, 25m, PayFrequency.Weekly));
        var run = await Start(D(1, 5), D(1, 11), PayFrequency.Weekly);
        var draft = await Draft(new PaycheckDraft(ana.Id, D(1, 12), D(1, 18), D(1, 18), 40m));
        switch (change)
        {
            case "deduction":
                await Deduct(ana, PayLineKind.Garnishment, 50m);
                break;
            case "w4":
                await In<PayrollService, Employee>(s => s.UpdateEmployeeAsync(ana.Id, Details("Ana", PayType.Hourly, 25m, PayFrequency.Weekly), null,
                    new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 35m, 0, false), null));
                break;
            case "suta":
                await In<PayrollService, PayrollSettings>(s => s.SetSutaAsync(1.5m, 2026));
                break;
            default:
                await In<PayrollService, Employee>(s => s.UpdateEmployeeAsync(ana.Id, Details("Ana", PayType.Hourly, 30m, PayFrequency.Weekly), null, null, null));
                break;
        }

        var ex = await Refused("payrun.changed", () => ApproveAll(run));
        Assert.Contains("Ana Baker", ex.Message, StringComparison.Ordinal);
        await Refused("paycheck.changed", () => Approve(draft));
        await WorkOutAgain(run);
        await ApproveAll(run);
        var paid = Assert.Single(await Posted(ana.Id));
        Assert.True(change switch
        {
            "deduction" => paid.Amount(PayLineKind.Garnishment) == 50m,
            "w4" => paid.Amount(PayLineKind.FederalIncomeTax) >= 35m,
            "suta" => paid.Amount(PayLineKind.GeorgiaSuta) == 15m,
            _ => paid.Gross == 1_200m,
        });
    }

    [Fact]
    public async Task Someone_paid_by_hand_while_the_run_waits_isnt_paid_again_by_it()
    {
        var ana = await Hire(Details("Ana"));
        var bo = await Hire(Details("Bo"));
        var run = await Start(D(1, 1), D(1, 31));
        var byHand = await Approve(await Draft(new PaycheckDraft(ana.Id, D(1, 1), D(1, 31), D(1, 31))));
        var ex = await Refused("payrun.already_paid", () => ApproveAll(run));
        Assert.Contains($"Ana Baker (paycheck {byHand.Number}", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Bo Baker", ex.Message, StringComparison.Ordinal);

        await WorkOutAgain(run);
        Assert.Contains((await View(run)).Notes, n => n.StartsWith("Ana Baker already has a paycheck", StringComparison.Ordinal));
        await ApproveAll(run);
        Assert.Equal(8_000m, (await Posted(ana.Id)).Sum(p => p.Gross));
        Assert.Equal(8_000m, (await Posted(bo.Id)).Sum(p => p.Gross));

        // More pay for the same period by hand, meant this time, is still possible.
        await Approve(await Draft(new PaycheckDraft(bo.Id, D(1, 1), D(1, 31), D(1, 31), SalaryAmount: 250m)));
        Assert.Equal(8_250m, (await Posted(bo.Id)).Sum(p => p.Gross));
    }

    [Fact]
    public async Task A_bonus_paid_while_the_run_waits_doesnt_keep_the_run_from_paying_the_period()
    {
        var ana = await Hire(Details("Ana"));
        var run = await Start(D(1, 1), D(1, 31));
        await Approve(await Draft(new PaycheckDraft(ana.Id, D(1, 1), D(1, 31), D(1, 31), SalaryAmount: 0m, Bonus: 500m)));
        await Refused("payrun.changed", () => ApproveAll(run)); // the bonus used some of the wage limits
        await WorkOutAgain(run);
        await ApproveAll(run);
        var posted = await Posted(ana.Id);
        Assert.Equal((8_500m, 7_000m), (posted.Sum(p => p.Gross), posted.Sum(p => p.FutaWages)));
    }

    [Fact]
    public async Task Someone_who_left_before_the_period_is_taken_off_and_a_kept_salary_is_named()
    {
        var ana = await Hire(Details("Ana"));
        var bo = await Hire(Details("Bo"));
        var cy = await Hire(Details("Cy"));
        var run = await Start(D(1, 1), D(1, 31));
        // Bo's salary is typed on the paycheck; Ana's and Cy's are worked out.
        var typed = (await View(run)).Paychecks.Single(p => p.Paycheck.EmployeeId == bo.Id).Paycheck;
        await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(typed.Id, new PaycheckDraft(bo.Id, D(1, 1), D(1, 31), D(1, 31), SalaryAmount: 7_000m)));
        var alone = await Draft(new PaycheckDraft(ana.Id, D(2, 1), D(2, 28), D(2, 28)));
        await In<PayrollService, Employee>(s => s.UpdateEmployeeAsync(ana.Id, Details("Ana", left: new DateOnly(2025, 12, 31)), null, null, null));
        await In<PayrollService, Employee>(s => s.UpdateEmployeeAsync(bo.Id, Details("Bo", left: D(1, 15)), null, null, null));
        await In<PayrollService, Employee>(s => s.UpdateEmployeeAsync(cy.Id, Details("Cy", rate: 14_400m, frequency: PayFrequency.Weekly), null, null, null));

        var ex = await Refused("payrun.not_on_schedule", () => ApproveAll(run));
        Assert.Contains("Ana Baker", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Cy Baker", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Bo Baker", ex.Message, StringComparison.Ordinal);
        await Refused("paycheck.not_employed", () => Approve(alone));

        await WorkOutAgain(run);
        var view = await View(run);
        Assert.Equal(bo.Id, Assert.Single(view.Paychecks).Paycheck.EmployeeId);
        Assert.Contains(view.Notes, n => n.StartsWith("Ana Baker", StringComparison.Ordinal) && n.Contains("taken off", StringComparison.Ordinal));
        Assert.Contains(view.Notes, n => n.StartsWith("Cy Baker", StringComparison.Ordinal) && n.Contains("taken off", StringComparison.Ordinal));
        // Bo left on the 15th: 11 of January's 22 weekdays. The salary on the paycheck was typed, so it stays and is named.
        Assert.Contains(view.Notes, n => n.StartsWith("Bo Baker", StringComparison.Ordinal) && n.Contains("7,000.00", StringComparison.Ordinal) && n.Contains("4,000.00", StringComparison.Ordinal));
        await ApproveAll(run);
        Assert.Empty(await Posted(ana.Id));
    }

    [Fact]
    public async Task One_employees_problem_leaves_them_off_the_run_by_name_and_the_others_are_paid()
    {
        var kitchen = await In<SegmentService, Segment>(s => s.CreateAsync(SegmentKind.Class, "Kitchen", null));
        var bar = await In<SegmentService, Segment>(s => s.CreateAsync(SegmentKind.Class, "Bar", null));
        var ana = await Hire(Details("Ana", PayType.Hourly, 2m, PayFrequency.Weekly));
        await Deduct(ana, PayLineKind.Garnishment, 100m); // more than the 80.00 earned
        var bo = await Hire(Details("Bo", PayType.Hourly, 25m, PayFrequency.Weekly, classId: kitchen.Id));
        var cy = await Hire(Details("Cy", PayType.Hourly, 25m, PayFrequency.Weekly, classId: bar.Id));
        var di = await Hire(Details("Di", PayType.Hourly, 25m, PayFrequency.Weekly));
        await In<SegmentService, Segment>(s => s.SetActiveAsync(kitchen.Id, false));

        var run = await Start(D(1, 5), D(1, 11), PayFrequency.Weekly);
        var view = await View(run);
        Assert.Equal([cy.Id, di.Id], view.Paychecks.Select(p => p.Paycheck.EmployeeId));
        Assert.Contains(view.Notes, n => n.StartsWith("Ana Baker isn't on this run", StringComparison.Ordinal) && n.Contains("more than the gross pay", StringComparison.Ordinal));
        Assert.Contains(view.Notes, n => n.StartsWith("Bo Baker isn't on this run", StringComparison.Ordinal) && n.Contains("Kitchen", StringComparison.Ordinal));

        // Problems that came up after the run was worked out: named together on approval, left off by working it out again.
        await In<SegmentService, Segment>(s => s.SetActiveAsync(bar.Id, false));
        await Deduct(di, PayLineKind.Garnishment, 5_000m);
        var ex = await Refused("payrun.changed", () => ApproveAll(run));
        Assert.Contains("Cy Baker", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Di Baker", ex.Message, StringComparison.Ordinal);
        await WorkOutAgain(run);
        view = await View(run);
        Assert.Empty(view.Paychecks);
        Assert.Contains(view.Notes, n => n.StartsWith("Cy Baker", StringComparison.Ordinal) && n.Contains("Bar", StringComparison.Ordinal));
        Assert.Contains(view.Notes, n => n.StartsWith("Di Baker", StringComparison.Ordinal));

        // Put right, they're back on it.
        await In<SegmentService, Segment>(s => s.SetActiveAsync(bar.Id, true));
        await WorkOutAgain(run);
        await ApproveAll(run);
        Assert.Single(await Posted(cy.Id));
        Assert.Empty(await Posted(bo.Id));
    }

    [Fact]
    public async Task Working_it_out_again_is_always_enough_to_approve_whatever_was_typed()
    {
        // Every kind of figure someone can type, in states with and without income tax, each near a limit.
        var staff = new List<Employee>();
        foreach (var (name, state, rate) in new[] { ("Ana", "GA", 96_000m), ("Bo", "NC", 120_000m), ("Cy", "WA", 1_500_000m), ("Di", "AL", 66_666.67m), ("Ed", "TX", 48_000m), ("Fy", "SC", 2_190_000m) })
            staff.Add(await Hire(Details(name, rate: rate, state: state)));
        await Deduct(staff[1], PayLineKind.Retirement401k, 300m);
        await Deduct(staff[2], PayLineKind.HealthPremium, 85.17m);
        await Deduct(staff[4], PayLineKind.HsaContribution, 40m);
        var (start, end) = (D(3, 1), D(3, 31));
        var run = await Start(start, end);
        var typed = new Dictionary<PayLineKind, decimal>[]
        {
            new() { [PayLineKind.FederalIncomeTax] = 12.34m, [PayLineKind.Futa] = 0m },
            new() { [PayLineKind.Retirement401k] = 0m, [PayLineKind.StateIncomeTax] = 1m },
            new() { [PayLineKind.HealthPremium] = 100m, [PayLineKind.SocialSecurity] = 5m, [PayLineKind.EmployerSocialSecurity] = 5m },
            new(),
            new() { [PayLineKind.AfterTaxDeduction] = 20m, [PayLineKind.HsaContribution] = 0m },
            new() { [PayLineKind.AdditionalMedicare] = 0m, [PayLineKind.Medicare] = 1.45m },
        };
        PaycheckDraft Varied(int i) => new(staff[i].Id, start, end, end, SalaryAmount: i switch { 3 => 0m, 5 => 1_234.56m, _ => null }, Bonus: i % 2 == 1 ? 700m : 0m,
            Commission: i == 2 ? 50.01m : 0m, Typed: typed[i], CashTips: i == 3 ? 2_000m : i == 0 ? 33.33m : 0m, ChargedTips: i == 4 ? 10m : 0m);
        foreach (var check in (await View(run)).Paychecks.Select(p => p.Paycheck))
            await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(check.Id, Varied(staff.FindIndex(e => e.Id == check.EmployeeId))));
        await WorkOutAgain(run);
        var before = (await View(run)).Paychecks.Select(p => p.Paycheck).ToDictionary(p => p.EmployeeId, p => (p.Gross, p.Net));
        await WorkOutAgain(run);
        Assert.Equal(before, (await View(run)).Paychecks.Select(p => p.Paycheck).ToDictionary(p => p.EmployeeId, p => (p.Gross, p.Net)));

        // Everyone's year so far moves, then the run and a second paycheck each, worked out before it moved, are worked out again.
        var alone = new List<Paycheck>();
        for (var i = 0; i < staff.Count; i++)
            alone.Add(await Draft(Varied(i) with { PeriodStart = D(4, 1), PeriodEnd = D(4, 30), PayDate = D(4, 30) }));
        foreach (var employee in staff)
            await Approve(await Draft(new PaycheckDraft(employee.Id, D(1, 1), D(1, 31), D(1, 31))));
        await Refused("payrun.changed", () => ApproveAll(run));
        await WorkOutAgain(run);
        await ApproveAll(run);
        for (var i = 0; i < staff.Count; i++)
        {
            var again = Varied(i) with { PeriodStart = D(4, 1), PeriodEnd = D(4, 30), PayDate = D(4, 30) };
            await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(alone[i].Id, again));
            var approved = await Approve(alone[i]);
            Assert.All(typed[i], t => Assert.Equal(t.Value, approved.Amount(t.Key)));
        }

        foreach (var employee in staff)
            Assert.Equal(3, (await Posted(employee.Id)).Count);
    }

    [Fact]
    public async Task Two_people_starting_the_same_run_at_once_make_one()
    {
        await Hire(Details("Ana"));
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            try
            {
                await Start(D(1, 1), D(1, 31));
                return "ok";
            }
            catch (DomainException ex)
            {
                return ex.Code;
            }
        })));
        Assert.Equal(["ok", "payrun.waiting", "payrun.waiting", "payrun.waiting"], results.Order());
        Assert.Single(await In<PayRunService, IReadOnlyList<PayRunView>>(s => s.ListAsync()));
    }
}
