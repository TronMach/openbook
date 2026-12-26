using System.Text.Json;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>A row of an annual percentage method schedule: wages of at least <see cref="From"/> owe <see cref="Base"/> plus <see cref="Percent"/> of the excess.</summary>
public sealed record WithholdingRow(decimal From, decimal Base, decimal Percent);

/// <summary>One filing status's two schedules (Pub 15-T, Worksheet 1A step 2).</summary>
public sealed record WithholdingSchedules(IReadOnlyList<WithholdingRow> Standard, IReadOnlyList<WithholdingRow> Step2);

/// <summary>
/// A year's federal figures, typed from IRS Publication 15-T and the SSA's wage base (each file names its source).
/// Amounts are yearly; rates are percents.
/// </summary>
public sealed record FederalTable(
    int Year, string Source, string Url, DateOnly CheckedOn,
    decimal DeductionMarriedJointly, decimal DeductionOther, decimal Allowance,
    decimal SupplementalPercent, decimal SupplementalOverMillionPercent,
    decimal SocialSecurityPercent, decimal SocialSecurityWageBase, decimal MedicarePercent,
    decimal AdditionalMedicarePercent, decimal AdditionalMedicareThreshold,
    decimal FutaPercent, decimal FutaWageBase,
    IReadOnlyDictionary<FederalFilingStatus, WithholdingSchedules> Schedules,
    BenefitLimits? Limits = null);

/// <summary>
/// A year's limits on what employees put into retirement plans and HSAs (IRS notices and revenue procedures; each file
/// names its source). OpenBook warns when a paycheck goes past them; it doesn't stop the deduction.
/// </summary>
/// <param name="ElectiveDeferral">The section 402(g) limit on 401(k) and 403(b) deferrals, traditional and Roth together.</param>
/// <param name="CatchUp50">The extra an employee who is 50 or older by the year's end may defer.</param>
/// <param name="CatchUp60To63">The higher extra for those who are 60, 61, 62 or 63 at the year's end, in place of <paramref name="CatchUp50"/>.</param>
/// <param name="HsaCatchUp55">The extra HSA contribution for someone 55 or older by the year's end.</param>
public sealed record BenefitLimits(decimal ElectiveDeferral, decimal CatchUp50, decimal CatchUp60To63, decimal HsaSelfOnly, decimal HsaFamily, decimal HsaCatchUp55, string Source)
{
    /// <summary>How much this employee may defer in the year, with the catch-up their age at the year's end allows.</summary>
    public decimal DeferralLimit(int? ageAtYearEnd) => ElectiveDeferral + ageAtYearEnd switch
    {
        >= 60 and <= 63 => CatchUp60To63,
        >= 50 => CatchUp50,
        _ => 0m,
    };

    public decimal HsaLimit(bool family, int? ageAtYearEnd) => (family ? HsaFamily : HsaSelfOnly) + (ageAtYearEnd >= 55 ? HsaCatchUp55 : 0m);
}

/// <summary>Georgia's percentage method from one date on (a year can have several: HB 463 changed the rate on May 11, 2026).</summary>
public sealed record GeorgiaRates(DateOnly EffectiveFrom, decimal Percent, decimal Allowance, IReadOnlyDictionary<GeorgiaFilingStatus, decimal> StandardDeduction);

/// <summary>A year's Georgia figures, typed from the Department of Revenue's Employer's Tax Guide.</summary>
/// <param name="SutaAssessmentThrough">The last pay date the administrative assessment is owed on; null while the law has no end for it.</param>
/// <param name="SutaAssessmentNotAtRates">The lowest and highest unemployment rates, whose employers don't owe the assessment.</param>
/// <param name="SutaNewEmployerPercent">A new employer's rate, through <paramref name="SutaAssessmentThrough"/>.</param>
/// <param name="SutaNewEmployerPercentAfter">A new employer's rate once the assessment has ended (it takes in what the assessment was); null when it doesn't change.</param>
public sealed record GeorgiaTable(int Year, string Source, string Url, DateOnly CheckedOn, decimal SutaWageBase, decimal SutaAssessmentPercent, IReadOnlyList<GeorgiaRates> Entries,
    DateOnly? SutaAssessmentThrough, IReadOnlyList<decimal> SutaAssessmentNotAtRates, decimal SutaNewEmployerPercent, decimal? SutaNewEmployerPercentAfter)
{
    /// <summary>The administrative assessment an employer at <paramref name="ratePercent"/> owes on wages paid on <paramref name="payDate"/>, in percent; 0 once it has ended.</summary>
    public decimal AssessmentPercentOn(DateOnly payDate, decimal ratePercent) =>
        payDate > SutaAssessmentThrough || SutaAssessmentNotAtRates.Contains(ratePercent) ? 0m : SutaAssessmentPercent;

    /// <summary>Whether the assessment has ended by the start of <paramref name="year"/>.</summary>
    public bool AssessmentEndedBefore(int year) => new DateOnly(year, 1, 1) > SutaAssessmentThrough;

    public decimal NewEmployerPercentIn(int year) => AssessmentEndedBefore(year) ? SutaNewEmployerPercentAfter ?? SutaNewEmployerPercent : SutaNewEmployerPercent;
}

/// <summary>
/// The tax tables that ship with OpenBook: one JSON file per jurisdiction and year in <c>Payroll/Tables</c>, embedded in
/// the build. No federal table for a pay date's year means no calculation (amounts can still be typed); a missing
/// Georgia year falls back to the latest one, with a warning, since Georgia's guide has come out late before.
/// </summary>
public static class PayrollTables
{
    private static readonly Lazy<(IReadOnlyList<FederalTable> Federal, IReadOnlyList<GeorgiaTable> Georgia, IReadOnlyList<StateTable> States,
        IReadOnlyList<WashingtonTable> Washington, IReadOnlyList<StateIncomeTable> Income)> Loaded = new(Load);

    public static IReadOnlyList<FederalTable> Federal => Loaded.Value.Federal;

    public static IReadOnlyList<GeorgiaTable> Georgia => Loaded.Value.Georgia;

    /// <summary>The unemployment figures of the states with no income tax, every year OpenBook has (L10 P7).</summary>
    public static IReadOnlyList<StateTable> States => Loaded.Value.States;

    public static IReadOnlyList<WashingtonTable> Washington => Loaded.Value.Washington;

    /// <summary>The withholding figures of the states with income tax other than Georgia, every year OpenBook has (L10 P9).</summary>
    public static IReadOnlyList<StateIncomeTable> Income => Loaded.Value.Income;

    /// <summary>
    /// A state with income tax's withholding rates for a pay date (L10 P9): that year's entry in effect on the day, else
    /// the latest earlier year's with a warning; null rates with a warning before the first.
    /// </summary>
    public static (StateIncomeTable? Table, StateIncomeRates? Rates, string? Warning) StateIncomeFor(string state, DateOnly payDate)
    {
        var name = PayrollStates.Name(state);
        var table = Income.Where(t => t.State == state && t.Year <= payDate.Year).OrderByDescending(t => t.Year).FirstOrDefault();
        var rates = table?.Entries.Where(e => e.EffectiveFrom <= payDate).OrderByDescending(e => e.EffectiveFrom).FirstOrDefault();
        if (table is null || rates is null)
            return (null, null, $"OpenBook has no {name} withholding table for {payDate:MMM d, yyyy}, so {name} income tax wasn't worked out. Type it in.");
        return (table, rates, table.Year < payDate.Year
            ? $"{name} hasn't published its {payDate.Year} withholding tables in this version of OpenBook, so the {table.Year} rate ({rates.Rates}) is used. Check the state's employer instructions."
            : null);
    }

    /// <summary>
    /// A state's unemployment figures for a pay date: that year's, else the latest earlier year's with a warning (states
    /// publish late, and some wage bases are set by law); null with a warning when OpenBook has none for the state.
    /// </summary>
    public static (StateTable? Table, string? Warning) StateFor(string state, DateOnly payDate)
    {
        var name = PayrollStates.Name(state);
        var table = States.Where(t => t.State == state && t.Year <= payDate.Year).OrderByDescending(t => t.Year).FirstOrDefault();
        if (table is null)
            return (null, $"This version of OpenBook doesn't have {name}'s unemployment wage base for {payDate.Year}, so {name} unemployment wasn't worked out. Type it in.");
        return (table, table.Year < payDate.Year
            ? $"{name} hasn't published its {payDate.Year} unemployment wage base in this version of OpenBook, so {table.Year}'s ({table.WageBase:N0}) is used. Check {name}'s figures."
            : null);
    }

    /// <summary>The new employer rate a state gives everyone, from the latest year at or before <paramref name="year"/> that has one; null where it goes by industry.</summary>
    public static decimal? NewEmployerPercent(string state, int year) =>
        States.Where(t => t.State == state && t.Year <= year && t.NewEmployerPercent is not null).OrderByDescending(t => t.Year).FirstOrDefault()?.NewEmployerPercent
        ?? States.Where(t => t.State == state && t.NewEmployerPercent is not null).OrderBy(t => t.Year).FirstOrDefault()?.NewEmployerPercent;

    /// <summary>Washington's premiums for a pay date: that year's, else the latest earlier year's with a warning; null before the first.</summary>
    public static (WashingtonTable? Table, string? Warning) WashingtonFor(DateOnly payDate)
    {
        var table = Washington.Where(t => t.Year <= payDate.Year).OrderByDescending(t => t.Year).FirstOrDefault();
        if (table is null)
            return (null, $"This version of OpenBook has no Washington paid leave rates for {payDate.Year}. Type the premiums in.");
        return (table, table.Year < payDate.Year
            ? $"This version of OpenBook doesn't have Washington's {payDate.Year} paid leave rates, so {table.Year}'s are used. Check the Employment Security Department's rates."
            : null);
    }

    /// <summary>The last year OpenBook has federal tables for.</summary>
    public static int LastFederalYear => Federal.Max(t => t.Year);

    public static FederalTable FederalFor(DateOnly payDate) =>
        Federal.FirstOrDefault(t => t.Year == payDate.Year)
        ?? throw new DomainException("payroll.no_federal_table",
            payDate.Year > LastFederalYear
                ? $"This version of OpenBook has federal tax tables through {LastFederalYear}. Update OpenBook to calculate paychecks dated in {payDate.Year}, or type the amounts."
                : $"OpenBook has no federal tax tables for {payDate.Year}. Type this paycheck's amounts instead.");

    /// <summary>The Georgia table a year uses: its own, else the latest earlier one, else the first.</summary>
    public static GeorgiaTable GeorgiaTableFor(int year) => Georgia.Where(t => t.Year <= year).OrderByDescending(t => t.Year).FirstOrDefault() ?? Georgia.OrderBy(t => t.Year).First();

    /// <summary>Georgia's rates for a pay date, and a warning when they're last year's; null rates when none apply yet.</summary>
    public static (GeorgiaTable? Table, GeorgiaRates? Rates, string? Warning) GeorgiaFor(DateOnly payDate)
    {
        var table = Georgia.Where(t => t.Year <= payDate.Year).OrderByDescending(t => t.Year).FirstOrDefault();
        var rates = table?.Entries.Where(e => e.EffectiveFrom <= payDate).OrderByDescending(e => e.EffectiveFrom).FirstOrDefault();
        if (table is null || rates is null)
            return (null, null, $"OpenBook has no Georgia tax table for {payDate:MMM d, yyyy}, so Georgia withholding wasn't calculated. Type it in.");
        var warning = table.Year < payDate.Year
            ? $"Georgia hasn't published its {payDate.Year} tables in this version of OpenBook, so the {table.Year} rate ({rates.Percent}%) is used. Check the Department of Revenue's guide."
            : null;
        return (table, rates, warning);
    }

    private static (IReadOnlyList<FederalTable>, IReadOnlyList<GeorgiaTable>, IReadOnlyList<StateTable>, IReadOnlyList<WashingtonTable>, IReadOnlyList<StateIncomeTable>) Load()
    {
        var assembly = typeof(PayrollTables).Assembly;
        var federal = new List<FederalTable>();
        var georgia = new List<GeorgiaTable>();
        var states = new List<StateTable>();
        var washington = new List<WashingtonTable>();
        var income = new List<StateIncomeTable>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("OpenBook.Domain.Payroll.Tables.", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            if (name.Contains(".federal-", StringComparison.Ordinal))
                federal.Add(ReadFederal(JsonSerializer.Deserialize<FederalFile>(stream, Json)!));
            else if (name.Contains(".georgia-", StringComparison.Ordinal))
                georgia.Add(ReadGeorgia(JsonSerializer.Deserialize<GeorgiaFile>(stream, Json)!));
            else if (name.Contains(".income-", StringComparison.Ordinal))
            {
                var file = JsonSerializer.Deserialize<IncomeFile>(stream, Json)!;
                income.AddRange(file.States.Select(s => new StateIncomeTable(file.Year, s.State, s.Source, s.Url, file.CheckedOn,
                    [.. s.Entries.Select(e => new StateIncomeRates(e.EffectiveFrom, e.Percent, e.Allowance, e.StandardDeduction is { } d
                        ? new Dictionary<StateFilingStatus, decimal>
                        {
                            [StateFilingStatus.SingleFiler] = d.Single,
                            [StateFilingStatus.MarriedJointly] = d.MarriedJointly,
                            [StateFilingStatus.HeadOfHousehold] = d.HeadOfHousehold,
                        }
                        : new Dictionary<StateFilingStatus, decimal>(), e.RoundToDollar,
                        e.Brackets is { } b ? [.. b.Select(r => new WithholdingRow(r[0], r[1], r[2]))] : null,
                        e.DeductionPercent, e.DeductionCap, e.DeductionNeedsAllowance,
                        e.StatusBrackets?.ToDictionary(k => Enum.Parse<StateFilingStatus>(k.Key), k => (IReadOnlyList<WithholdingRow>)[.. k.Value.Select(r => new WithholdingRow(r[0], r[1], r[2]))]),
                        e.PhasedDeductions?.ToDictionary(k => Enum.Parse<StateFilingStatus>(k.Key), k => k.Value),
                        e.PersonalExemption?.ToDictionary(k => Enum.Parse<StateFilingStatus>(k.Key), k => k.Value),
                        e.DependentTiers, e.DeductsFederalTax, e.SupplementalPercent, e.OtherAllowance)).OrderBy(e => e.EffectiveFrom)])));
            }
            else if (name.Contains(".states-", StringComparison.Ordinal))
            {
                var file = JsonSerializer.Deserialize<StatesFile>(stream, Json)!;
                states.AddRange(file.States.Select(s => new StateTable(file.Year, s.State, s.WageBase, s.EmployeePercent, s.NewEmployerPercent, s.AssessmentPercent,
                    s.AssessmentName, s.Source, s.Url, file.CheckedOn)));
                if (file.Washington is { } w)
                    washington.Add(new WashingtonTable(file.Year, w.PaidLeavePercent, w.EmployeeSharePercent, w.PaidLeaveWageCap, w.CaresPercent, w.Source, w.Url, file.CheckedOn));
            }
        }

        return ([.. federal.OrderBy(t => t.Year)], [.. georgia.OrderBy(t => t.Year)], [.. states.OrderBy(t => t.State).ThenBy(t => t.Year)], [.. washington.OrderBy(t => t.Year)],
            [.. income.OrderBy(t => t.State).ThenBy(t => t.Year)]);
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    private static FederalTable ReadFederal(FederalFile f)
    {
        WithholdingSchedules Pair(SchedulePair p) => new(Rows(p.Standard), Rows(p.Step2));
        static IReadOnlyList<WithholdingRow> Rows(decimal[][] rows) => [.. rows.Select(r => new WithholdingRow(r[0], r[1], r[2]))];
        return new FederalTable(f.Year, f.Source, f.Url, f.CheckedOn, f.DeductionMarriedJointly, f.DeductionOther, f.Allowance,
            f.SupplementalPercent, f.SupplementalOverMillionPercent, f.SocialSecurityPercent, f.SocialSecurityWageBase, f.MedicarePercent,
            f.AdditionalMedicarePercent, f.AdditionalMedicareThreshold, f.FutaPercent, f.FutaWageBase,
            new Dictionary<FederalFilingStatus, WithholdingSchedules>
            {
                [FederalFilingStatus.MarriedJointly] = Pair(f.Schedules.MarriedJointly),
                [FederalFilingStatus.SingleOrSeparate] = Pair(f.Schedules.Single),
                [FederalFilingStatus.HeadOfHousehold] = Pair(f.Schedules.HeadOfHousehold),
            },
            f.Limits is { } l ? new BenefitLimits(l.ElectiveDeferral, l.CatchUp50, l.CatchUp60To63, l.HsaSelfOnly, l.HsaFamily, l.HsaCatchUp55, l.Source) : null);
    }

    private static GeorgiaTable ReadGeorgia(GeorgiaFile f) =>
        new(f.Year, f.Source, f.Url, f.CheckedOn, f.SutaWageBase, f.SutaAssessmentPercent,
            [.. f.Entries.Select(e => new GeorgiaRates(e.EffectiveFrom, e.Percent, e.Allowance, new Dictionary<GeorgiaFilingStatus, decimal>
            {
                [GeorgiaFilingStatus.SingleFiler] = e.StandardDeduction.Single,
                [GeorgiaFilingStatus.HeadOfHousehold] = e.StandardDeduction.HeadOfHousehold,
                [GeorgiaFilingStatus.MarriedSeparate] = e.StandardDeduction.MarriedSeparate,
                [GeorgiaFilingStatus.MarriedJointBothWorking] = e.StandardDeduction.MarriedJointBothWorking,
                [GeorgiaFilingStatus.MarriedJointOneIncome] = e.StandardDeduction.MarriedJointOneIncome,
            })).OrderBy(e => e.EffectiveFrom)],
            f.SutaAssessmentThrough, f.SutaAssessmentNotAtRates ?? [], f.SutaNewEmployerPercent, f.SutaNewEmployerPercentAfter);

    private sealed record SchedulePair(decimal[][] Standard, decimal[][] Step2);

    private sealed record FederalSchedules(SchedulePair MarriedJointly, SchedulePair Single, SchedulePair HeadOfHousehold);

    private sealed record FederalFile(
        int Year, string Source, string Url, DateOnly CheckedOn, decimal DeductionMarriedJointly, decimal DeductionOther, decimal Allowance,
        decimal SupplementalPercent, decimal SupplementalOverMillionPercent, decimal SocialSecurityPercent, decimal SocialSecurityWageBase,
        decimal MedicarePercent, decimal AdditionalMedicarePercent, decimal AdditionalMedicareThreshold, decimal FutaPercent, decimal FutaWageBase,
        FederalSchedules Schedules, LimitsFile? Limits);

    private sealed record LimitsFile(decimal ElectiveDeferral, decimal CatchUp50, decimal CatchUp60To63, decimal HsaSelfOnly, decimal HsaFamily, decimal HsaCatchUp55, string Source);

    private sealed record Deductions(decimal Single, decimal HeadOfHousehold, decimal MarriedSeparate, decimal MarriedJointBothWorking, decimal MarriedJointOneIncome);

    private sealed record GeorgiaEntry(DateOnly EffectiveFrom, decimal Percent, decimal Allowance, Deductions StandardDeduction);

    private sealed record StateEntry(string State, decimal WageBase, decimal EmployeePercent, decimal? NewEmployerPercent, decimal AssessmentPercent, string? AssessmentName,
        string Source, string Url);

    private sealed record WashingtonEntry(decimal PaidLeavePercent, decimal EmployeeSharePercent, decimal PaidLeaveWageCap, decimal CaresPercent, string Source, string Url);

    private sealed record IncomeDeductions(decimal Single, decimal MarriedJointly, decimal HeadOfHousehold);

    private sealed record IncomeEntry(DateOnly EffectiveFrom, decimal Percent, decimal Allowance, bool RoundToDollar, IncomeDeductions? StandardDeduction,
        decimal[][]? Brackets, decimal? DeductionPercent, decimal? DeductionCap, bool DeductionNeedsAllowance,
        Dictionary<string, decimal[][]>? StatusBrackets, Dictionary<string, PhasedDeduction>? PhasedDeductions, Dictionary<string, decimal>? PersonalExemption,
        DependentTier[]? DependentTiers, bool DeductsFederalTax, decimal? SupplementalPercent, decimal OtherAllowance);

    private sealed record IncomeState(string State, string Source, string Url, IncomeEntry[] Entries);

    private sealed record IncomeFile(int Year, DateOnly CheckedOn, IncomeState[] States);

    private sealed record StatesFile(int Year, DateOnly CheckedOn, StateEntry[] States, WashingtonEntry? Washington);

    private sealed record GeorgiaFile(int Year, string Source, string Url, DateOnly CheckedOn, decimal SutaWageBase, decimal SutaAssessmentPercent, GeorgiaEntry[] Entries,
        DateOnly? SutaAssessmentThrough, decimal[]? SutaAssessmentNotAtRates, decimal SutaNewEmployerPercent, decimal? SutaNewEmployerPercentAfter);
}
