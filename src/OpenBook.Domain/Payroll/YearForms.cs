namespace OpenBook.Domain.Payroll;

/// <summary>A W-2 box 12 entry: its code and amount.</summary>
public sealed record W2Code(string Code, decimal Amount);

/// <summary>
/// One employee's W-2 for a year, added up from their approved paychecks (typed, imported, calculated or from before
/// OpenBook alike). Box 3 is Social Security wages without tips, box 7 the tips; box 6 holds Medicare and Additional
/// Medicare withheld. Box 12 has the deferrals, HSA, health coverage (when reported), tips (TP) and qualified overtime
/// (TT), and uncollected Social Security and Medicare on tips (A, B); box 13 is ticked for a retirement plan. Boxes 8, 10, 11 and 14a are empty; state boxes 15 to 17 are Georgia's
/// when there are Georgia wages or withholding.
/// </summary>
public sealed record W2Form(
    Guid EmployeeId, int Year, decimal Wages, decimal FederalIncomeTax, decimal SocialSecurityWages, decimal SocialSecurityTax,
    decimal MedicareWages, decimal MedicareTax, decimal StateWages, decimal StateTax,
    decimal SocialSecurityTips = 0m, IReadOnlyList<W2Code>? Box12 = null, bool RetirementPlan = false, IReadOnlyList<W2State>? OtherStates = null)
{
    /// <summary>Georgia's line (boxes 15 to 17): <see cref="StateWages"/> and <see cref="StateTax"/> are Georgia's.</summary>
    public bool HasGeorgia => StateWages != 0m || StateTax != 0m;

    /// <summary>The lines for states with income tax other than Georgia (L10 P9), after Georgia's.</summary>
    public IReadOnlyList<W2State> States => OtherStates ?? [];

    /// <summary>Every state line, Georgia's first: the W-2 has room for two.</summary>
    public IReadOnlyList<W2State> AllStates => [.. HasGeorgia ? [new W2State(PayrollStates.Georgia, StateWages, StateTax)] : Array.Empty<W2State>(), .. States];

    public W2State? StateLine(string code) => AllStates.FirstOrDefault(s => s.Code == code);

    public IReadOnlyList<W2Code> Codes => Box12 ?? [];

    public decimal Code(string code) => Codes.Where(c => c.Code == code).Sum(c => c.Amount);
}

/// <summary>A W-2's state line (boxes 15 to 17): the state, its wages and the tax withheld for it.</summary>
public sealed record W2State(string Code, decimal Wages, decimal Tax);

/// <summary>The W-3: the W-2s' totals, which go to the SSA with them (the W-2 file's RT record carries them).</summary>
public sealed record FormW3(
    int Year, int Forms, decimal Wages, decimal FederalIncomeTax, decimal SocialSecurityWages, decimal SocialSecurityTax,
    decimal MedicareWages, decimal MedicareTax, decimal StateWages, decimal StateTax, decimal SocialSecurityTips = 0m);

/// <summary>Georgia's G-1003: the year's W-2s with Georgia wages, their Georgia wages and withholding.</summary>
public sealed record FormG1003(int Year, int Forms, decimal Wages, decimal Withheld);

/// <summary>Form 940's figures for one year, line by line ("940 for 2026"). Lines 9 and 10 are the filer's; line 11 applies only in a credit reduction state.</summary>
public sealed class Form940
{
    public const decimal Rate = 0.006m;

    /// <summary>Part 5 (the liability by quarter) is filled when line 12 is over this.</summary>
    public const decimal QuarterLimit = 500m;

    private Form940() { }

    public int Year { get; private init; }

    /// <summary>Line 1a: the state whose unemployment tax was paid (one state only).</summary>
    public string? State { get; private init; }

    /// <summary>Line 1b: wages in more than one state (Schedule A, which OpenBook doesn't fill).</summary>
    public bool MultiState { get; private init; }

    /// <summary>Line 3.</summary>
    public decimal TotalPayments { get; private init; }

    /// <summary>Line 4: payments not subject to FUTA (the filer ticks 4a to 4e).</summary>
    public decimal ExemptPayments { get; private init; }

    /// <summary>The part of line 4 that is health premiums and HSA contributions (box 4a, fringe benefits).</summary>
    public decimal FringeBenefits { get; private init; }

    /// <summary>The part of line 4 that is the employer's retirement plan contributions (box 4c, retirement/pension).</summary>
    public decimal RetirementPension { get; private init; }

    /// <summary>The rest of line 4: other payments that weren't FUTA wages, whose box the filer chooses.</summary>
    public decimal OtherExempt { get; private init; }

    /// <summary>Line 5: each employee's payments over the wage base, added up.</summary>
    public decimal OverWageBase { get; private init; }

    /// <summary>Line 6.</summary>
    public decimal Subtotal => ExemptPayments + OverWageBase;

    /// <summary>Line 7.</summary>
    public decimal TaxableWages { get; private init; }

    /// <summary>Line 8, and line 12 (no adjustments on lines 9 to 11).</summary>
    public decimal Tax { get; private init; }

    /// <summary>Line 13: deposits recorded for the year.</summary>
    public decimal Deposits { get; private init; }

    /// <summary>Line 14.</summary>
    public decimal BalanceDue { get; private init; }

    /// <summary>Line 15.</summary>
    public decimal Overpayment { get; private init; }

    /// <summary>Part 5, lines 16a to 16d (only when line 12 is over $500), adding up to line 17 = line 12.</summary>
    public IReadOnlyList<decimal> QuarterLiability { get; private init; } = [];

    public bool HasPart5 => Tax > QuarterLimit;

    public IReadOnlyList<string> Warnings { get; private init; } = [];

    public static Form940 Build(int year, IReadOnlyList<QuarterCheck> checks, decimal deposits, decimal wageBase)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var mine = checks.Where(c => c.PayDate.Year == year).ToList();
        var warnings = new List<string>();
        decimal exempt = 0m, over = 0m;
        // Per employee: cafeteria plan deductions and the employer's contributions are exempt payments; what else isn't
        // FUTA wages is either over the wage base (once the base is reached) or exempt.
        var fringe = mine.Sum(c => c.CafeteriaPlan + c.EmployerContributions - c.Benefit(PayLineKind.EmployerRetirement));
        var retirement = mine.Sum(c => c.Benefit(PayLineKind.EmployerRetirement));
        foreach (var employee in mine.GroupBy(c => c.EmployeeId))
        {
            var gross = employee.Sum(c => c.Gross - c.CafeteriaPlan);
            var futa = employee.Sum(c => c.FutaWages);
            var rest = Math.Max(0m, gross - futa);
            if (futa >= wageBase)
                over += rest;
            else
                exempt += rest;
        }

        var other = exempt;
        exempt += fringe + retirement;

        var taxable = mine.Sum(c => c.FutaWages);
        var tax = Cents(taxable * Rate);
        var quarters = Enumerable.Range(1, 4).Select(q => mine.Where(c => PayrollCalendar.QuarterOf(c.PayDate) == q).Sum(c => c.Futa)).ToList();
        if (quarters.Sum() != tax)
        {
            // The paychecks' FUTA is rounded check by check; the return's line 12 is on the year's wages. The difference goes
            // on the last quarter with any liability, so line 17 equals line 12.
            var last = quarters.FindLastIndex(q => q != 0m);
            quarters[last < 0 ? 3 : last] += tax - quarters.Sum();
        }

        // Line 1a is the one state unemployment tax was paid to; more than one is line 1b and Schedule A (L10 P7).
        var states = mine.Where(c => c.FutaWages > 0m).Select(c => c.WorkState ?? (c.InGeorgia ? PayrollStates.Georgia : "")).Distinct().ToList();
        var multiState = states.Count > 1 || states.Contains("");
        if (multiState)
            warnings.Add("FUTA wages were paid in more than one state. A business paying unemployment tax in more than one state ticks line 1b and files Schedule A (Form 940), which OpenBook doesn't fill.");
        if (fringe > 0m)
            warnings.Add($"Line 4 includes {fringe:N2} of health premiums and HSA contributions (the cafeteria plan's and yours): tick 4a, fringe benefits.");
        if (retirement > 0m)
            warnings.Add($"Line 4 includes {retirement:N2} of your contributions to employees' retirement plans: tick 4c, retirement/pension.");
        if (other > 0m)
            warnings.Add($"Line 4 has {other:N2} of other payments that weren't FUTA wages. On the form, tick the box on line 4 that says why (4a fringe benefits, 4b group-term life insurance, 4c retirement, 4d dependent care, 4e other).");
        if (mine.Any(c => c.IsHistory))
            warnings.Add("Some paychecks this year are from before OpenBook. Record the FUTA deposits your previous payroll service made for them (Pay liabilities, Record a payment, made outside OpenBook) so line 13 counts them.");
        var balance = Math.Max(0m, tax - deposits);
        if (balance > QuarterLimit)
            warnings.Add($"Line 14 is {balance:N2}: over $500, so FUTA should have been deposited during the year. Deposit it now; a late deposit can bring a penalty.");

        return new Form940
        {
            Year = year,
            State = !multiState && states.Count == 1 ? states[0] : mine.Any(c => c.InGeorgia) ? PayrollStates.Georgia : null,
            MultiState = multiState,
            TotalPayments = mine.Sum(c => c.Gross + c.EmployerContributions),
            ExemptPayments = exempt,
            FringeBenefits = fringe,
            RetirementPension = retirement,
            OtherExempt = other,
            OverWageBase = over,
            TaxableWages = taxable,
            Tax = tax,
            Deposits = deposits,
            BalanceDue = balance,
            Overpayment = Math.Max(0m, deposits - tax),
            QuarterLiability = quarters,
            Warnings = warnings,
        };
    }

    private static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}

public static class YearForms
{
    /// <summary>The W-2 forms' due date: January 31 after the year (to employees, the SSA and Georgia), the next business day when it falls on a weekend or holiday.</summary>
    public static DateOnly W2Due(int year, HolidayCalendar calendar) => PayrollCalendar.OnOrAfter(new DateOnly(year + 1, 1, 31), calendar);

    /// <summary>Form 940's due date: January 31 after the year (February 10 when every deposit was made on time), moved past a weekend or holiday.</summary>
    public static DateOnly Form940Due(int year) => W2Due(year, HolidayCalendar.DistrictOfColumbia);

    /// <summary>The order box 12's codes go in: one-letter codes first, then two-letter ones, each alphabetical.</summary>
    public static readonly IReadOnlyList<string> Box12Order = ["A", "B", "D", "E", "W", "AA", "BB", "DD", "TP", "TT"];

    /// <summary>
    /// One W-2 for each employee with an approved paycheck in the year, in no particular order. <paramref name="healthCoverage"/>
    /// reports box 12 DD, the cost of health coverage (the employee's cafeteria plan premiums and the employer's share).
    /// </summary>
    public static IReadOnlyList<W2Form> W2s(int year, IReadOnlyList<QuarterCheck> checks, bool healthCoverage = false)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return [.. checks.Where(c => c.PayDate.Year == year).GroupBy(c => c.EmployeeId).Select(g =>
        {
            decimal Sum(params PayLineKind[] kinds) => g.Sum(c => kinds.Sum(c.Benefit));
            var amounts = new Dictionary<string, decimal>
            {
                ["A"] = g.Sum(c => c.UncollectedSocialSecurity),
                ["B"] = g.Sum(c => c.UncollectedMedicare),
                ["D"] = Sum(PayLineKind.Retirement401k),
                ["E"] = Sum(PayLineKind.Retirement403b),
                ["W"] = Sum(PayLineKind.HsaContribution, PayLineKind.EmployerHsa),
                ["AA"] = Sum(PayLineKind.Roth401k),
                ["BB"] = Sum(PayLineKind.Roth403b),
                ["DD"] = healthCoverage ? Sum(PayLineKind.HealthPremium, PayLineKind.EmployerHealth) : 0m,
                ["TP"] = g.Sum(c => c.Tips),
                ["TT"] = g.Sum(c => c.QualifiedOvertime),
            };
            var tips = g.Sum(c => c.SocialSecurityTips);
            return new W2Form(g.Key, year,
                g.Sum(c => c.FederalIncomeWages), g.Sum(c => c.FederalIncomeTax), g.Sum(c => c.SocialSecurityWages) - tips, g.Sum(c => c.SocialSecurity),
                g.Sum(c => c.MedicareWages), g.Sum(c => c.Medicare + c.AdditionalMedicare), g.Sum(c => c.GeorgiaIncomeWages), g.Sum(c => c.GeorgiaIncomeTax),
                tips, [.. Box12Order.Where(code => amounts[code] != 0m).Select(code => new W2Code(code, amounts[code]))],
                Sum(PayLineKind.Retirement401k, PayLineKind.Retirement403b, PayLineKind.Roth401k, PayLineKind.Roth403b, PayLineKind.EmployerRetirement) > 0m,
                [.. g.Where(c => PayrollStates.FindIncomeTax(c.WorkState) is not null).GroupBy(c => c.WorkState!).OrderBy(s => s.Key)
                    .Select(s => new W2State(s.Key, s.Sum(c => c.StateIncomeWages), s.Sum(c => c.StateIncomeTax)))
                    .Where(s => s.Wages != 0m || s.Tax != 0m)]);
        })];
    }

    public static FormW3 W3(int year, IReadOnlyList<W2Form> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        return new FormW3(year, forms.Count, forms.Sum(f => f.Wages), forms.Sum(f => f.FederalIncomeTax), forms.Sum(f => f.SocialSecurityWages),
            forms.Sum(f => f.SocialSecurityTax), forms.Sum(f => f.MedicareWages), forms.Sum(f => f.MedicareTax),
            forms.Sum(f => f.StateWages + f.States.Sum(s => s.Wages)), forms.Sum(f => f.StateTax + f.States.Sum(s => s.Tax)), forms.Sum(f => f.SocialSecurityTips));
    }

    public static FormG1003 G1003(int year, IReadOnlyList<W2Form> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        var georgia = forms.Where(f => f.HasGeorgia).ToList();
        return new FormG1003(year, georgia.Count, georgia.Sum(f => f.StateWages), georgia.Sum(f => f.StateTax));
    }

    /// <summary>
    /// Where the W-3 and the year's four 941s don't agree, as the W-3's instructions ask the filer to check: box 1 against
    /// line 2, box 2 against line 3, box 3 against line 5a, box 5 against line 5c. Empty when they match.
    /// </summary>
    public static IReadOnlyList<string> Reconcile(FormW3 w3, IReadOnlyList<Form941> quarters)
    {
        ArgumentNullException.ThrowIfNull(w3);
        ArgumentNullException.ThrowIfNull(quarters);
        var differences = new List<string>();
        Check("Box 1 (wages)", w3.Wages, "line 2", quarters.Sum(q => q.Wages));
        Check("Box 2 (federal income tax withheld)", w3.FederalIncomeTax, "line 3", quarters.Sum(q => q.FederalIncomeTax));
        Check("Box 3 (Social Security wages)", w3.SocialSecurityWages, "line 5a", quarters.Sum(q => q.SocialSecurityWages));
        Check("Box 7 (Social Security tips)", w3.SocialSecurityTips, "line 5b", quarters.Sum(q => q.SocialSecurityTips));
        Check("Box 5 (Medicare wages)", w3.MedicareWages, "line 5c", quarters.Sum(q => q.MedicareWages));
        return differences;

        void Check(string box, decimal w3Amount, string line, decimal quarterAmount)
        {
            if (w3Amount != quarterAmount)
                differences.Add($"{box} is {w3Amount:N2}; the four 941s' {line} add up to {quarterAmount:N2}.");
        }
    }
}
