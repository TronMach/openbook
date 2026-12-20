namespace OpenBook.Domain.Payroll;

/// <summary>
/// One employee's W-2 for a year, added up from their approved paychecks (typed, imported, calculated or from before
/// OpenBook alike). Box 6 holds Medicare and Additional Medicare withheld. Boxes OpenBook keeps nothing for yet (7, 8, 10,
/// 11, 12, 13, 14) are empty; state boxes 15 to 17 are Georgia's when there are Georgia wages or withholding.
/// </summary>
public sealed record W2Form(
    Guid EmployeeId, int Year, decimal Wages, decimal FederalIncomeTax, decimal SocialSecurityWages, decimal SocialSecurityTax,
    decimal MedicareWages, decimal MedicareTax, decimal StateWages, decimal StateTax)
{
    public bool HasGeorgia => StateWages != 0m || StateTax != 0m;
}

/// <summary>The W-3: the W-2s' totals, which go to the SSA with them (the W-2 file's RT record carries them).</summary>
public sealed record FormW3(
    int Year, int Forms, decimal Wages, decimal FederalIncomeTax, decimal SocialSecurityWages, decimal SocialSecurityTax,
    decimal MedicareWages, decimal MedicareTax, decimal StateWages, decimal StateTax);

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
        // Per employee: what isn't FUTA wages is either over the wage base (once the base is reached) or exempt.
        foreach (var employee in mine.GroupBy(c => c.EmployeeId))
        {
            var gross = employee.Sum(c => c.Gross);
            var futa = employee.Sum(c => c.FutaWages);
            var rest = Math.Max(0m, gross - futa);
            if (futa >= wageBase)
                over += rest;
            else
                exempt += rest;
        }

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

        var multiState = mine.Any(c => !c.InGeorgia && c.FutaWages > 0m);
        if (multiState)
            warnings.Add("Some FUTA wages were paid outside Georgia. A business paying unemployment tax in more than one state ticks line 1b and files Schedule A (Form 940), which OpenBook doesn't fill.");
        if (exempt > 0m)
            warnings.Add($"Line 4 has {exempt:N2} of payments that weren't FUTA wages. On the form, tick the box on line 4 that says why (4a fringe benefits, 4b group-term life insurance, 4c retirement, 4d dependent care, 4e other).");
        if (mine.Any(c => c.IsHistory))
            warnings.Add("Some paychecks this year are from before OpenBook. Record the FUTA deposits your previous payroll service made for them (Pay liabilities, Record a payment, made outside OpenBook) so line 13 counts them.");
        var balance = Math.Max(0m, tax - deposits);
        if (balance > QuarterLimit)
            warnings.Add($"Line 14 is {balance:N2}: over $500, so FUTA should have been deposited during the year. Deposit it now; a late deposit can bring a penalty.");

        return new Form940
        {
            Year = year,
            State = mine.Any(c => c.InGeorgia) ? "GA" : null,
            MultiState = multiState,
            TotalPayments = mine.Sum(c => c.Gross),
            ExemptPayments = exempt,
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

    /// <summary>One W-2 for each employee with an approved paycheck in the year, in no particular order.</summary>
    public static IReadOnlyList<W2Form> W2s(int year, IReadOnlyList<QuarterCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return [.. checks.Where(c => c.PayDate.Year == year).GroupBy(c => c.EmployeeId).Select(g => new W2Form(g.Key, year,
            g.Sum(c => c.FederalIncomeWages), g.Sum(c => c.FederalIncomeTax), g.Sum(c => c.SocialSecurityWages), g.Sum(c => c.SocialSecurity),
            g.Sum(c => c.MedicareWages), g.Sum(c => c.Medicare + c.AdditionalMedicare), g.Sum(c => c.GeorgiaIncomeWages), g.Sum(c => c.GeorgiaIncomeTax)))];
    }

    public static FormW3 W3(int year, IReadOnlyList<W2Form> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        return new FormW3(year, forms.Count, forms.Sum(f => f.Wages), forms.Sum(f => f.FederalIncomeTax), forms.Sum(f => f.SocialSecurityWages),
            forms.Sum(f => f.SocialSecurityTax), forms.Sum(f => f.MedicareWages), forms.Sum(f => f.MedicareTax), forms.Sum(f => f.StateWages), forms.Sum(f => f.StateTax));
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
        Check("Box 5 (Medicare wages)", w3.MedicareWages, "line 5c", quarters.Sum(q => q.MedicareWages));
        return differences;

        void Check(string box, decimal w3Amount, string line, decimal quarterAmount)
        {
            if (w3Amount != quarterAmount)
                differences.Add($"{box} is {w3Amount:N2}; the four 941s' {line} add up to {quarterAmount:N2}.");
        }
    }
}
