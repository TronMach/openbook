namespace OpenBook.Domain.Payroll;

/// <summary>A tax with a yearly wage limit that an employee's standing paychecks have too few wages for.</summary>
public sealed record LimitGap(Guid EmployeeId, string Tax, decimal Taxed, decimal Expected)
{
    public decimal Missing => Expected - Taxed;
}

/// <summary>
/// Each employee's wages for the taxes with a yearly limit, worked out again across the year's standing paychecks. The
/// limit is taken paycheck by paycheck when each is approved, so voiding an early one that used it up leaves the later
/// ones without it (audit PL-6). The employee's next paycheck in the year takes what's missing by itself.
/// </summary>
public static class YearLimits
{
    /// <param name="paychecks">The approved paychecks paid in the year, from before OpenBook too.</param>
    public static IReadOnlyList<LimitGap> Gaps(int year, IEnumerable<Paycheck> paychecks, bool futaExempt)
    {
        ArgumentNullException.ThrowIfNull(paychecks);
        var gaps = new List<LimitGap>();
        // A year without its own federal table was typed whole.
        if (PayrollTables.Federal.FirstOrDefault(t => t.Year == year) is not { } federal)
            return gaps;
        foreach (var mine in paychecks.Where(p => p.Counts && p.PayDate.Year == year).GroupBy(p => p.EmployeeId))
        {
            // Medicare has no limit and is on the same wages, so it says what the others could have been on.
            var wages = mine.Sum(p => p.MedicareWages);
            void Check(string tax, decimal taxed, decimal limit)
            {
                var expected = Math.Min(wages, limit);
                if (expected - taxed >= 0.01m)
                    gaps.Add(new LimitGap(mine.Key, tax, taxed, expected));
            }

            Check("Social Security", mine.Sum(p => p.SocialSecurityWages), federal.SocialSecurityWageBase);
            if (!futaExempt)
                Check("federal unemployment (FUTA)", mine.Sum(p => p.FutaWages), federal.FutaWageBase);
            // One state all year: its unemployment has a limit of its own, on other wages in a few states.
            var states = mine.Select(p => p.WorkState ?? PayrollStates.Georgia).Distinct().ToList();
            if (states is [PayrollStates.Georgia])
                Check("Georgia unemployment", mine.Sum(p => p.GeorgiaSutaWages), PayrollTables.GeorgiaTableFor(year).SutaWageBase);
            else if (states.Count == 1 && PayrollStates.Find(states[0]) is { CafeteriaPlanIsWages: false } state && PayrollTables.StateFor(state.Code, new DateOnly(year, 12, 31)).Table is { } table)
                Check($"{state.Name} unemployment", mine.Sum(p => p.StateUnemploymentWages), table.WageBase);
        }

        return gaps;
    }
}
