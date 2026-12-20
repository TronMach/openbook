namespace OpenBook.Domain.Payroll;

/// <summary>
/// One employee's line on a state's quarterly wage report (L10 P7): the quarter's wages (gross less cafeteria plan
/// deductions), the part up to the year's wage base, the employee's own contribution (Alaska) and the hours on the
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
public sealed record StateUnemploymentReport(
    PayrollState State, int Year, int Quarter, DateOnly Due, IReadOnlyList<StateWageRow> Rows, IReadOnlyList<int> Workers, decimal? RatePercent,
    decimal AssessmentPercent, decimal EmployeePercent, decimal OnPaychecks)
{
    public decimal Gross => Rows.Sum(r => r.Gross);
    public decimal Excess => Rows.Sum(r => r.Excess);
    public decimal Taxable => Rows.Sum(r => r.Taxable);
    public decimal Contributions => Cents(Taxable * (RatePercent ?? 0m) / 100m);
    public decimal Assessment => Cents(Taxable * AssessmentPercent / 100m);
    public decimal EmployeeContributions => Cents(Taxable * EmployeePercent / 100m);
    public decimal Total => Contributions + Assessment + EmployeeContributions;

    public static StateUnemploymentReport Build(PayrollState state, int year, int quarter, IReadOnlyList<QuarterCheck> checks, decimal? ratePercent,
        decimal assessmentPercent, decimal employeePercent)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(checks);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.WorkState == state.Code).ToList();
        return new StateUnemploymentReport(state, year, quarter, PayrollStates.QuarterDue(state, year, quarter),
            [.. mine.GroupBy(c => c.EmployeeId).Select(g => new StateWageRow(g.Key, g.Sum(c => c.Gross - c.CafeteriaPlan), g.Sum(c => c.StateUnemploymentWages),
                g.Sum(c => c.StateUnemploymentEmployee), g.Sum(c => c.Hours)))],
            [.. Enumerable.Range(0, 3).Select(m => mine.Where(c => c.Covers(new DateOnly(year, start.Month + m, 12))).Select(c => c.EmployeeId).Distinct().Count())],
            ratePercent, assessmentPercent, employeePercent, mine.Sum(c => c.StateUnemploymentOwed));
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
