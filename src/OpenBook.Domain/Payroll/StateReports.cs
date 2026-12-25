namespace OpenBook.Domain.Payroll;

/// <summary>
/// One employee's line on a state's quarterly wage report (L10 P7): the quarter's wages (gross less cafeteria plan
/// deductions, unless the state counts them), the part up to the year's wage base, the employee's own contribution (Alaska) and the hours on the
/// paychecks (Washington asks for them; salaried hours aren't kept, so they're 0).
/// </summary>
public sealed record StateWageRow(Guid EmployeeId, decimal Gross, decimal Taxable, decimal EmployeeShare, decimal Hours)
{
    public decimal Excess => Gross - Taxable;
}

/// <summary>
/// A state with no income tax's quarterly unemployment report (L10 P7), like Georgia's DOL-4: each employee's wages,
/// the workers in the pay period that includes the 12th of each month, and the tax at the company's rate on the
/// quarter's taxable wages, with any assessment and the employees' share. <see cref="OnPaychecks"/> is what the
/// paychecks took, rounded check by check. A null <see cref="RatePercent"/> is a rate OpenBook doesn't know.
/// </summary>
/// <param name="PaycheckTotals">What the paychecks took, shown instead when no one rate gives it (the settings' rate is already a later year's).</param>
public sealed record StateUnemploymentReport(
    PayrollState State, int Year, int Quarter, DateOnly Due, IReadOnlyList<StateWageRow> Rows, IReadOnlyList<int> Workers, decimal? RatePercent,
    decimal AssessmentPercent, decimal EmployeePercent, decimal OnPaychecks, (decimal Contributions, decimal Assessment)? PaycheckTotals = null)
{
    public decimal Gross => Rows.Sum(r => r.Gross);
    public decimal Excess => Rows.Sum(r => r.Excess);
    public decimal Taxable => Rows.Sum(r => r.Taxable);
    public decimal Contributions => PaycheckTotals?.Contributions ?? Cents(Taxable * (RatePercent ?? 0m) / 100m);
    public decimal Assessment => PaycheckTotals?.Assessment ?? Cents(Taxable * AssessmentPercent / 100m);
    public decimal EmployeeContributions => Cents(Taxable * EmployeePercent / 100m);
    public decimal Total => Contributions + Assessment + EmployeeContributions;

    public static StateUnemploymentReport Build(PayrollState state, int year, int quarter, IReadOnlyList<QuarterCheck> checks, decimal? ratePercent,
        decimal assessmentPercent, decimal employeePercent, bool paycheckTotals = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(checks);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.WorkState == state.Code).ToList();
        return new StateUnemploymentReport(state, year, quarter, PayrollStates.QuarterDue(state, year, quarter),
            [.. mine.GroupBy(c => c.EmployeeId).Select(g => new StateWageRow(g.Key, g.Sum(c => state.UnemploymentWages(c.Gross, c.CafeteriaPlan)), g.Sum(c => c.StateUnemploymentWages),
                g.Sum(c => c.StateUnemploymentEmployee), g.Sum(c => c.Hours)))],
            [.. Enumerable.Range(0, 3).Select(m => checks.Where(c => c.WorkState == state.Code && c.Covers(new DateOnly(year, start.Month + m, 12))).Select(c => c.EmployeeId).Distinct().Count())],
            ratePercent, assessmentPercent, employeePercent, mine.Sum(c => c.StateUnemploymentOwed),
            paycheckTotals ? (mine.Sum(c => c.StateUnemployment), mine.Sum(c => c.StateUnemploymentAssessment)) : null);
    }

    private static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>One employee's line on Washington's paid leave report: wages without tips up to the cap, hours, both premiums and WA Cares.</summary>
public sealed record PaidLeaveRow(Guid EmployeeId, decimal Wages, decimal Hours, decimal EmployeePremium, decimal EmployerPremium, decimal Cares);

/// <summary>
/// Washington's quarterly Paid Family and Medical Leave report, which carries WA Cares (L10 P7): each employee's wages
/// (without tips, up to the cap), hours, and the premiums the paychecks took. ESD works the premium out on the quarter's
/// wages, so its total can be a few cents from the paychecks'; WA Cares is paid separately from paid leave.
/// </summary>
public sealed record WashingtonPremiumsReport(int Year, int Quarter, DateOnly Due, IReadOnlyList<PaidLeaveRow> Rows)
{
    public decimal Wages => Rows.Sum(r => r.Wages);
    public decimal EmployeePremium => Rows.Sum(r => r.EmployeePremium);
    public decimal EmployerPremium => Rows.Sum(r => r.EmployerPremium);
    public decimal PaidLeave => EmployeePremium + EmployerPremium;
    public decimal Cares => Rows.Sum(r => r.Cares);

    public static WashingtonPremiumsReport Build(int year, int quarter, IReadOnlyList<QuarterCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.WorkState == PayrollStates.Washington).ToList();
        return new WashingtonPremiumsReport(year, quarter, PayrollStates.WashingtonPremiumsDue(year, quarter),
            [.. mine.GroupBy(c => c.EmployeeId).Select(g => new PaidLeaveRow(g.Key, g.Sum(c => c.PaidLeaveWages), g.Sum(c => c.Hours), g.Sum(c => c.PaidLeave),
                g.Sum(c => c.PaidLeaveEmployer), g.Sum(c => c.Cares)))]);
    }
}

/// <summary>
/// A state with income tax's withholding for one quarter (L10 P9), like Georgia's G-7: what the paychecks withheld each
/// month, what was paid for each month, each payday's withholding for a semiweekly payer, and when the quarter's return
/// (North Carolina's NC-5 or NC-5Q) is due.
/// </summary>
public sealed record StateWithholdingReport(
    IncomeTaxState State, int Year, int Quarter, StatePayer Payer, DateOnly Due, IReadOnlyList<decimal> Withheld, IReadOnlyList<decimal> Paid,
    IReadOnlyList<(DateOnly Day, decimal Amount)> Paydays, decimal Wages)
{
    public decimal TotalWithheld => Withheld.Sum();
    public decimal TotalPaid => Paid.Sum();
    public decimal BalanceDue => Math.Max(0m, TotalWithheld - TotalPaid);

    /// <param name="payments">Each payment of the state's withholding recorded for the quarter, by the last day of the period it paid for.</param>
    public static StateWithholdingReport Build(IncomeTaxState state, int year, int quarter, IReadOnlyList<QuarterCheck> checks,
        IReadOnlyList<(DateOnly PeriodEnd, decimal Amount)> payments, StatePayer payer)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(payments);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.WorkState == state.Code).ToList();
        return new StateWithholdingReport(state, year, quarter, payer, PayrollStates.WithholdingDue(state, StatePayer.Quarterly, start, end),
            [.. Enumerable.Range(0, 3).Select(m => mine.Where(c => c.PayDate.Month == start.Month + m).Sum(c => c.StateIncomeTax))],
            [.. Enumerable.Range(0, 3).Select(m => payments.Where(p => p.PeriodEnd >= start && p.PeriodEnd <= end && p.PeriodEnd.Month == start.Month + m).Sum(p => p.Amount))],
            [.. mine.Where(c => c.StateIncomeTax != 0m).GroupBy(c => c.PayDate).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(c => c.StateIncomeTax)))],
            mine.Sum(c => c.StateIncomeWages));
    }
}

/// <summary>
/// A state with income tax's yearly reconciliation (L10 P9), North Carolina's NC-3: the year's withholding by month (the
/// form's twelve amounts), what was paid for the year, and the W-2s with the state's wages and tax that go with it.
/// </summary>
public sealed record StateAnnualReturn(
    IncomeTaxState State, int Year, DateOnly Due, IReadOnlyList<decimal> Withheld, decimal Paid, int Forms, decimal W2Wages, decimal W2Tax)
{
    public decimal TotalWithheld => Withheld.Sum();
    public decimal BalanceDue => Math.Max(0m, W2Tax - Paid);
    public decimal Overpaid => Math.Max(0m, Paid - W2Tax);

    public static StateAnnualReturn Build(IncomeTaxState state, int year, IReadOnlyList<QuarterCheck> checks, IReadOnlyList<W2Form> forms, decimal paid)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(forms);
        var mine = checks.Where(c => c.PayDate.Year == year && c.WorkState == state.Code).ToList();
        var lines = forms.Select(f => f.StateLine(state.Code)).Where(l => l is not null).Select(l => l!).ToList();
        return new StateAnnualReturn(state, year, PayrollStates.AnnualDue(state, year),
            [.. Enumerable.Range(1, 12).Select(m => mine.Where(c => c.PayDate.Month == m).Sum(c => c.StateIncomeTax))], paid,
            lines.Count, lines.Sum(l => l.Wages), lines.Sum(l => l.Tax));
    }
}
