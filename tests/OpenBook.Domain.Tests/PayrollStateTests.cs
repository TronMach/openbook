using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll in the states with no income tax on wages (L10 P7): unemployment to each state's wage base at the company's
/// rate or the new employer rate (2026 and 2027 figures from each agency's own pages, read 2026-12-20; sources in
/// <c>states-YYYY.json</c>), Nevada's Career Enhancement Program, Alaska's employee share, Washington's paid leave split
/// (ESD: total = wages × rate; employee = wages × rate × the employee share; the employer pays the rest with 50 or more
/// employees) and WA Cares, the quarterly reports and their due dates.
/// </summary>
public class PayrollStateTests
{
    private static readonly DateOnly In2026 = new(2026, 6, 12);
    private static readonly DateOnly In2027 = new(2027, 1, 15);
    private static readonly FederalSetup Single = new(W4Version.From2020);

    private static PayResult Pay(StateSetup state, decimal regular, YearToDate? ytd = null, DateOnly? date = null, decimal cashTips = 0m)
    {
        var earnings = new List<(PayLineKind, decimal)> { (PayLineKind.Regular, regular) };
        if (cashTips > 0m)
            earnings.Add((PayLineKind.CashTips, cashTips));
        return PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, date ?? In2026, earnings, Single, null, ytd ?? YearToDate.Zero, 2.64m, State: state));
    }

    [Theory] // WA: ESD's employer tax handbook; NV: DETR's employer handbook; AL: the Department of Workforce's FAQ. The others leave them out, as Social Security does.
    [InlineData("WA", 1_000)]
    [InlineData("NV", 1_000)]
    [InlineData("AL", 1_000)]
    [InlineData("TX", 900)]
    [InlineData("AK", 900)]
    public void Cafeteria_plan_deductions_are_unemployment_wages_where_the_state_says_so(string state, int wages)
    {
        PayResult On(decimal soFar) => PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, new DateOnly(2026, 9, 4), [(PayLineKind.Regular, 1_000m)],
            new FederalSetup(W4Version.From2020), null, new YearToDate(StateUnemploymentWages: soFar), 0m, [new BenefitLine(PayLineKind.HealthPremium, 100m, 100m)],
            State: new StateSetup(state, RatePercent: 2m)));
        var result = On(0m);
        Assert.Equal((wages, wages * 0.02m), (result.Taxable.StateUnemployment, result.Amount(PayLineKind.StateUnemployment)));
        Assert.Equal((900m, 900m, state == "WA" ? 900m : 0m), (result.Taxable.SocialSecurity, result.Taxable.Futa, result.Taxable.PaidLeave));
        Assert.Equal(50m, On(PayrollTables.StateFor(state, new DateOnly(2026, 9, 4)).Table!.WageBase - 50m).Taxable.StateUnemployment);
    }

    [Fact]
    public void Every_state_but_New_Hampshire_has_its_2026_wage_base_with_a_source()
    {
        foreach (var state in PayrollStates.NoIncomeTax.Where(s => s.Code != "NH"))
        {
            var (table, warning) = PayrollTables.StateFor(state.Code, In2026);
            Assert.NotNull(table);
            Assert.Null(warning);
            Assert.StartsWith("https://", table.Url, StringComparison.Ordinal);
            Assert.True(table.WageBase > 0m);
        }

        Assert.Equal(54_200m, PayrollTables.StateFor("AK", In2026).Table!.WageBase);
        Assert.Equal(7_000m, PayrollTables.StateFor("FL", In2026).Table!.WageBase);
        Assert.Equal(43_700m, PayrollTables.StateFor("NV", In2026).Table!.WageBase);
        Assert.Equal(15_000m, PayrollTables.StateFor("SD", In2026).Table!.WageBase);
        Assert.Equal(7_000m, PayrollTables.StateFor("TN", In2026).Table!.WageBase);
        Assert.Equal(9_000m, PayrollTables.StateFor("TX", In2026).Table!.WageBase);
        Assert.Equal(78_200m, PayrollTables.StateFor("WA", In2026).Table!.WageBase);
        Assert.Equal(33_800m, PayrollTables.StateFor("WY", In2026).Table!.WageBase);
        Assert.Equal((34_900m, null), (PayrollTables.StateFor("WY", new DateOnly(2027, 1, 8)).Table!.WageBase, PayrollTables.StateFor("WY", new DateOnly(2027, 1, 8)).Warning));
        Assert.Equal(56_900m, PayrollTables.StateFor("AK", In2027).Table!.WageBase);
        Assert.Equal(45_400m, PayrollTables.StateFor("NV", In2027).Table!.WageBase);
        Assert.Equal(82_000m, PayrollTables.StateFor("WA", In2027).Table!.WageBase);
        Assert.Null(PayrollTables.StateFor("NH", In2026).Table);
    }

    [Fact]
    public void Texas_takes_the_new_employer_rate_to_its_wage_base_and_withholds_nothing_for_the_state()
    {
        var result = Pay(new StateSetup("TX"), 1_000m);
        Assert.Equal(27.00m, result.Amount(PayLineKind.StateUnemployment)); // 2.7% of $1,000
        Assert.Equal(1_000m, result.Taxable.StateUnemployment);
        Assert.Equal(0m, result.Taxable.GeorgiaSuta);
        Assert.DoesNotContain(result.Lines, l => l.Kind is PayLineKind.GeorgiaIncomeTax or PayLineKind.GeorgiaSuta or PayLineKind.StateUnemploymentEmployee);
        Assert.Contains(result.Warnings, w => w.Contains("new employer rate of 2.7%", StringComparison.Ordinal));
        Assert.Contains("Texas unemployment 2026", result.TablesUsed, StringComparison.Ordinal);
        Assert.Equal(1_000m - result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount), result.Net);

        // $8,500 earlier this year: only $500 left under the $9,000 base, at the company's own rate.
        var capped = Pay(new StateSetup("TX", RatePercent: 1.25m), 1_000m, new YearToDate(StateUnemploymentWages: 8_500m));
        Assert.Equal(500m, capped.Taxable.StateUnemployment);
        Assert.Equal(6.25m, capped.Amount(PayLineKind.StateUnemployment));
        Assert.DoesNotContain(capped.Warnings, w => w.Contains("new employer", StringComparison.Ordinal));
    }

    [Fact]
    public void Alaska_withholds_the_employees_half_percent_beside_the_employers_tax()
    {
        // $53,000 earlier in 2026, $2,000 now: $1,200 left under the $54,200 base. Employer 1.00% (new), employee 0.50%.
        var result = Pay(new StateSetup("AK"), 2_000m, new YearToDate(StateUnemploymentWages: 53_000m));
        Assert.Equal(1_200m, result.Taxable.StateUnemployment);
        Assert.Equal(12.00m, result.Amount(PayLineKind.StateUnemployment));
        Assert.Equal(6.00m, result.Amount(PayLineKind.StateUnemploymentEmployee));
        Assert.True(PayLineKinds.IsEmployeeTax(PayLineKind.StateUnemploymentEmployee));
        Assert.Equal(2_000m - result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount), result.Net);
        Assert.Contains(result.Lines, l => l.Kind == PayLineKind.StateUnemploymentEmployee);
    }

    [Fact]
    public void Nevada_adds_its_Career_Enhancement_Program_on_the_same_wages()
    {
        var result = Pay(new StateSetup("NV"), 1_000m);
        Assert.Equal(29.50m, result.Amount(PayLineKind.StateUnemployment)); // 2.95%
        Assert.Equal(0.50m, result.Amount(PayLineKind.StateUnemploymentAssessment)); // 0.05%
        var typed = Pay(new StateSetup("NV", RatePercent: 5.4m, AssessmentPercent: 0m), 1_000m);
        Assert.Equal(54.00m, typed.Amount(PayLineKind.StateUnemployment));
        Assert.Equal(0m, typed.Amount(PayLineKind.StateUnemploymentAssessment));
    }

    [Fact]
    public void Washington_splits_the_paid_leave_premium_and_withholds_WA_Cares()
    {
        // 2026: 1.13% of $2,000 = $22.60; the employee's 71.43% = $16.14; WA Cares 0.58% = $11.60. Washington gives a new
        // employer its industry's rate, so without a typed rate there's no unemployment line, only a warning.
        var small = Pay(new StateSetup("WA"), 2_000m);
        Assert.Equal(16.14m, small.Amount(PayLineKind.WaPaidLeave));
        Assert.Equal(0m, small.Amount(PayLineKind.WaPaidLeaveEmployer));
        Assert.Equal(11.60m, small.Amount(PayLineKind.WaCares));
        Assert.Equal(0m, small.Amount(PayLineKind.StateUnemployment));
        Assert.Contains(small.Warnings, w => w.Contains("Type your Washington unemployment rate", StringComparison.Ordinal));
        Assert.Equal(2_000m, small.Taxable.PaidLeave);

        var large = Pay(new StateSetup("WA", RatePercent: 1.5m, LargeEmployer: true), 2_000m);
        Assert.Equal(16.14m, large.Amount(PayLineKind.WaPaidLeave));
        Assert.Equal(6.46m, large.Amount(PayLineKind.WaPaidLeaveEmployer));
        Assert.Equal(30.00m, large.Amount(PayLineKind.StateUnemployment));
        Assert.True(PayLineKinds.IsEmployerTax(PayLineKind.WaPaidLeaveEmployer));
    }

    [Fact]
    public void Washington_premiums_leave_out_tips_stop_at_the_cap_and_skip_an_exempt_employee()
    {
        // Tips are unemployment wages but not paid leave or WA Cares wages.
        var tips = Pay(new StateSetup("WA", RatePercent: 1m), 1_000m, cashTips: 200m);
        Assert.Equal(1_200m, tips.Taxable.StateUnemployment);
        Assert.Equal(1_000m, tips.Taxable.PaidLeave);
        Assert.Equal(8.07m, tips.Amount(PayLineKind.WaPaidLeave)); // 1,000 × 1.13% × 71.43% = 8.0716
        Assert.Equal(5.80m, tips.Amount(PayLineKind.WaCares));

        // $184,000 of 2026's $184,500 cap already taken: $500 left; WA Cares has no cap.
        var capped = Pay(new StateSetup("WA", RatePercent: 1m), 1_000m, new YearToDate(PaidLeaveWages: 184_000m));
        Assert.Equal(500m, capped.Taxable.PaidLeave);
        Assert.Equal(4.04m, capped.Amount(PayLineKind.WaPaidLeave)); // 500 × 1.13% × 71.43% = 4.0358
        Assert.Equal(5.80m, capped.Amount(PayLineKind.WaCares));
        Assert.Contains(capped.Warnings, w => w.Contains("paid leave cap", StringComparison.Ordinal));

        var exempt = Pay(new StateSetup("WA", RatePercent: 1m, CaresExempt: true), 1_000m);
        Assert.Equal(0m, exempt.Amount(PayLineKind.WaCares));
        Assert.Contains(exempt.Steps, s => s.Text.Contains("exemption", StringComparison.Ordinal));
    }

    [Fact]
    public void Washington_2027_uses_its_new_premium_and_split()
    {
        // 1.2% of $1,000 = $12.00; the employee's 70.7% = $8.484, so $8.48; the employer's (50 or more) $3.52.
        var result = Pay(new StateSetup("WA", RatePercent: 1m, LargeEmployer: true), 1_000m, date: In2027);
        Assert.Equal(8.48m, result.Amount(PayLineKind.WaPaidLeave));
        Assert.Equal(3.52m, result.Amount(PayLineKind.WaPaidLeaveEmployer));
        Assert.Equal(5.80m, result.Amount(PayLineKind.WaCares));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("hasn't published", StringComparison.Ordinal));
    }

    [Fact]
    public void A_state_without_figures_says_so_and_a_late_year_falls_back_with_a_warning()
    {
        var nh = Pay(new StateSetup("NH", RatePercent: 2.7m), 1_000m);
        Assert.Equal(0m, nh.Amount(PayLineKind.StateUnemployment));
        Assert.Contains(nh.Warnings, w => w.Contains("doesn't have New Hampshire's unemployment wage base", StringComparison.Ordinal));

        // Tennessee hasn't published 2027 yet: 2026's $7,000 is used.
        var tn = Pay(new StateSetup("TN", RatePercent: 2.7m), 1_000m, date: In2027);
        Assert.Equal(27.00m, tn.Amount(PayLineKind.StateUnemployment));
        Assert.Contains(tn.Warnings, w => w.Contains("hasn't published its 2027", StringComparison.Ordinal));
    }

    [Fact]
    public void A_state_rate_must_be_a_sensible_percent()
    {
        var setup = StatePayrollSetup.Create("TX");
        Assert.Throws<DomainException>(() => setup.Set(16m, 2026, null, null, false));
        Assert.Throws<DomainException>(() => setup.Set(1.23456m, 2026, null, null, false));
        Assert.Throws<DomainException>(() => StatePayrollSetup.Create("GA"));
        setup.Set(1.25m, 2026, null, "12-345678", largeEmployer: true);
        Assert.False(setup.LargeEmployer); // only Washington
        var wa = StatePayrollSetup.Create("WA");
        wa.Set(null, null, null, null, largeEmployer: true);
        Assert.True(wa.LargeEmployer);
    }

    [Fact]
    public void Quarterly_reports_are_due_at_the_end_of_the_next_month_moved_past_a_weekend_where_the_state_says()
    {
        // October 31, 2027 is a Sunday: Texas (next business day) moves it to Monday, November 1; Alaska's rules name no move.
        Assert.Equal(new DateOnly(2027, 11, 1), PayrollStates.QuarterDue(PayrollStates.Find("TX")!, 2027, 3));
        Assert.Equal(new DateOnly(2027, 10, 31), PayrollStates.QuarterDue(PayrollStates.Find("AK")!, 2027, 3));
        // July 31, 2027 is a Saturday: Washington's paid leave report moves to Monday, August 2.
        Assert.Equal(new DateOnly(2027, 8, 2), PayrollStates.WashingtonPremiumsDue(2027, 2));
        Assert.Equal(new DateOnly(2027, 4, 30), PayrollStates.QuarterDue(PayrollStates.Find("FL")!, 2027, 1));

        var plan = Deposits.Quarterly(PayrollAgency.UnemploymentTX,
            [new Liability(new DateOnly(2027, 7, 9), 27m), new Liability(new DateOnly(2027, 9, 24), 13.5m), new Liability(new DateOnly(2027, 10, 1), 10m)],
            (y, q) => PayrollStates.QuarterDue(PayrollStates.Find("TX")!, y, q));
        Assert.Equal(2, plan.Deposits.Count);
        Assert.Equal((40.5m, new DateOnly(2027, 11, 1)), (plan.Deposits[0].Amount, plan.Deposits[0].Due));
        Assert.Equal(PayrollAgency.UnemploymentTX, plan.Deposits[1].Agency);
    }

    [Fact]
    public void New_hires_are_due_in_20_days_outside_Georgia()
    {
        var hired = new DateOnly(2026, 3, 2);
        var texas = Employee.Create(new EmployeeDetails("Ana", "Ruiz", null, hired, null, PayType.Hourly, 20m, PayFrequency.Weekly, WorkState: "TX", CaresExempt: true));
        var georgia = Employee.Create(new EmployeeDetails("Bo", "Lee", null, hired, null, PayType.Hourly, 20m, PayFrequency.Weekly));
        var washington = Employee.Create(new EmployeeDetails("Cy", "Moe", null, hired, null, PayType.Hourly, 20m, PayFrequency.Weekly, WorkState: "wa", JobTitle: "Cook", CaresExempt: true));
        Assert.Equal(hired.AddDays(20), texas.NewHireDue);
        Assert.Equal(hired.AddDays(10), georgia.NewHireDue);
        Assert.False(texas.CaresExempt);
        Assert.True(washington.CaresExempt);
        Assert.Equal("Cook", washington.JobTitle);
        Assert.Null(georgia.StateFor(null));
        Assert.Equal(new StateSetup("WA", CaresExempt: true), washington.StateFor(null));
    }

    private static QuarterCheck Check(Guid employee, DateOnly payDate, string state, decimal gross, decimal taxable, decimal suta, decimal employeeShare = 0m,
        decimal paidLeave = 0m, decimal cares = 0m, decimal hours = 0m) =>
        new(employee, payDate, payDate.AddDays(-6), payDate, false, false, gross, gross, 0m, gross, gross, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
            FutaWages: Math.Min(gross, 7_000m), WorkState: state, StateUnemploymentWages: taxable, StateUnemployment: suta, StateUnemploymentEmployee: employeeShare,
            PaidLeaveWages: state == "WA" ? gross : 0m, PaidLeave: paidLeave, Cares: cares, Hours: hours);

    [Fact]
    public void A_states_quarterly_report_adds_up_its_employees_and_works_the_tax_out_on_the_quarters_wages()
    {
        var (ana, bo) = (Guid.NewGuid(), Guid.NewGuid());
        var checks = new List<QuarterCheck>
        {
            Check(ana, new DateOnly(2026, 1, 9), "TX", 5_000m, 5_000m, 135m),
            Check(ana, new DateOnly(2026, 2, 13), "TX", 5_000m, 4_000m, 108m),
            Check(bo, new DateOnly(2026, 3, 13), "TX", 1_000m, 1_000m, 27m, hours: 40m),
            Check(bo, new DateOnly(2026, 4, 10), "TX", 1_000m, 1_000m, 27m),
            Check(bo, new DateOnly(2026, 3, 13), "GA", 300m, 300m, 0m),
        };
        var report = StateUnemploymentReport.Build(PayrollStates.Find("TX")!, 2026, 1, checks, 2.7m, 0m, 0m);
        Assert.Equal(2, report.Rows.Count);
        Assert.Equal(11_000m, report.Gross);
        Assert.Equal(10_000m, report.Taxable);
        Assert.Equal(1_000m, report.Excess);
        Assert.Equal(270m, report.Contributions);
        Assert.Equal(270m, report.OnPaychecks);
        Assert.Equal([0, 1, 1], report.Workers.ToArray()); // January's check covered the 3rd to the 9th
        Assert.Equal(40m, report.Rows.Single(r => r.EmployeeId == bo).Hours);
        Assert.Equal(new DateOnly(2026, 4, 30), report.Due);

        var alaska = StateUnemploymentReport.Build(PayrollStates.Find("AK")!, 2026, 1,
            [Check(ana, new DateOnly(2026, 1, 9), "AK", 2_000m, 2_000m, 20m, employeeShare: 10m)], 1m, 0m, 0.5m);
        Assert.Equal(30m, alaska.Total); // 1% + 0.5% of $2,000
        Assert.Equal(10m, alaska.EmployeeContributions);
    }

    [Fact]
    public void Washingtons_premiums_report_and_the_940_name_the_one_state()
    {
        var ana = Guid.NewGuid();
        var checks = new List<QuarterCheck>
        {
            Check(ana, new DateOnly(2026, 4, 10), "WA", 2_000m, 2_000m, 30m, paidLeave: 16.14m, cares: 11.6m, hours: 80m),
            Check(ana, new DateOnly(2026, 5, 8), "WA", 2_000m, 2_000m, 30m, paidLeave: 16.14m, cares: 11.6m, hours: 80m),
        };
        var wa = WashingtonPremiumsReport.Build(2026, 2, checks);
        Assert.Equal(4_000m, wa.Wages);
        Assert.Equal(32.28m, wa.PaidLeave);
        Assert.Equal(23.2m, wa.Cares);
        Assert.Equal(160m, wa.Rows.Single().Hours);
        Assert.Equal(new DateOnly(2026, 7, 31), wa.Due);

        var form = Form940.Build(2026, checks, 0m, 7_000m);
        Assert.Equal("WA", form.State);
        Assert.False(form.MultiState);
        var two = Form940.Build(2026, [.. checks, Check(Guid.NewGuid(), new DateOnly(2026, 5, 8), "TX", 1_000m, 1_000m, 27m)], 0m, 7_000m);
        Assert.True(two.MultiState);
    }
}
