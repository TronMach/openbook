using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll in Illinois, Virginia and Arizona (2026-12-26). Each state's withholding is checked against its own answers:
/// the example in Booklet IL-700-T, the example and wage bracket rows in Virginia's withholding guides for 2026 and 2027,
/// and Arizona's percent of the pay (Form A-4). Read 2026-12-26 from the states' own pages.
/// </summary>
public class PayrollThreeStatesTests
{
    private static readonly DateOnly In2026 = new(2026, 6, 12);
    private static readonly DateOnly In2027 = new(2027, 3, 12);

    private static decimal Tax(StateIncomeSetup certificate, decimal wages, DateOnly date, PayFrequency frequency) =>
        PayCalculator.Calculate(new PayInput(frequency, date, [(PayLineKind.Regular, wages)], new FederalSetup(W4Version.From2020), null, YearToDate.Zero, 2.64m,
            State: new StateSetup(certificate.Code), StateIncome: certificate)).Amount(PayLineKind.StateIncomeTax);

    private static StateIncomeSetup On(string state, int allowances = 0, int others = 0, decimal? percent = null, decimal extra = 0m, bool exempt = false) =>
        new(state, true, StateFilingStatus.SingleFiler, allowances, extra, exempt, others, percent);

    [Fact]
    public void Illinois_example_with_two_allowances_on_each_line()
    {
        // Booklet IL-700-T: $800 a week with 2 on line 1 and 2 on line 2 withholds $32.13 in 2026.
        Assert.Equal(32.13m, Tax(On("IL", 2, 2), 800m, In2026, PayFrequency.Weekly));
        // 4.95% of 800 less (2 × 3,025 + 2 × 1,000) ÷ 52 in 2027.
        Assert.Equal(31.94m, Tax(On("IL", 2, 2), 800m, In2027, PayFrequency.Weekly));
        // Without an IL-W-4 there are no allowances.
        Assert.Equal(39.60m, Tax(new StateIncomeSetup("IL", false, StateFilingStatus.SingleFiler, 5, 0m, false, 3), 800m, In2026, PayFrequency.Weekly));
        Assert.Equal(0m, Tax(On("IL", exempt: true), 800m, In2026, PayFrequency.Weekly));
        Assert.Equal(42.13m, Tax(On("IL", 2, 2, extra: 10m), 800m, In2026, PayFrequency.Weekly));
    }

    [Theory]
    [InlineData(2026, 8_750, 109.48, 109.50)]
    [InlineData(2027, 9_200, 108.41, 108.42)]
    public void Virginias_example_and_its_yearly_deduction(int year, int deduction, double exact, double printed)
    {
        // $2,649 twice a month with 5 exemptions. The guide's example rounds the year's tax to the dollar before it divides by 24.
        Assert.Equal((decimal)exact, Tax(On("VA", 5), 2_649m, new DateOnly(year, 6, 15), PayFrequency.Semimonthly));
        var yearly = 720m + decimal.Round((2_649m * 24 - deduction - 5 * 930m - 17_000m) * 0.0575m, 0, MidpointRounding.AwayFromZero);
        Assert.Equal((decimal)printed, decimal.Round(yearly / 24, 2, MidpointRounding.AwayFromZero));
    }

    [Theory]
    // Weekly wage brackets for 2027 as printed: at least 650 but less than 660, and 1,000 to 1,010. Each is the formula at the band's top.
    [InlineData(660, 0, "22.83")]
    [InlineData(660, 1, "21.80")]
    [InlineData(660, 2, "20.77")]
    [InlineData(1010, 0, "42.95")]
    public void Virginias_weekly_rows_match_the_wage_bracket_table(int top, int exemptions, string amount) =>
        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), Tax(On("VA", exemptions), top, In2027, PayFrequency.Weekly));

    [Fact]
    public void Arizona_takes_the_percent_chosen_on_the_A4_or_two_percent()
    {
        Assert.Equal(20.00m, Tax(new StateIncomeSetup("AZ", false, StateFilingStatus.SingleFiler), 1_000m, In2026, PayFrequency.Weekly));
        Assert.Equal(35.00m, Tax(On("AZ", percent: 3.5m), 1_000m, In2027, PayFrequency.Weekly));
        Assert.Equal(10.00m, Tax(On("AZ", percent: 0.5m, extra: 5m), 1_000m, In2026, PayFrequency.Weekly));
        Assert.Equal(0m, Tax(On("AZ", percent: 3m, exempt: true), 1_000m, In2026, PayFrequency.Weekly));
    }

    [Theory]
    [InlineData("IL", 2026, 14_250, 3.35)]
    [InlineData("IL", 2027, 14_592, 3.75)]
    [InlineData("VA", 2026, 8_000, 2.5)]
    [InlineData("AZ", 2026, 8_000, 2.0)]
    [InlineData("AZ", 2027, 8_000, 2.0)]
    public void Unemployment_stops_at_the_states_wage_base(string state, int year, int wageBase, double newRate)
    {
        var result = PayCalculator.Calculate(new PayInput(PayFrequency.Monthly, new DateOnly(year, 5, 29), [(PayLineKind.Regular, 20_000m)], new FederalSetup(W4Version.From2020), null,
            YearToDate.Zero, 2.64m, State: new StateSetup(state), StateIncome: On(state)));
        Assert.Equal(wageBase, result.Taxable.StateUnemployment);
        var owed = result.Amount(PayLineKind.StateUnemployment);
        if (state == "VA")
            Assert.True(owed >= decimal.Round(wageBase * 0.025m, 2)); // plus the year's add-ons
        else
            Assert.Equal(decimal.Round(wageBase * (decimal)newRate / 100m, 2, MidpointRounding.AwayFromZero), owed);
    }

    [Fact]
    public void The_three_are_calculated_states_with_their_own_forms()
    {
        foreach (var code in new[] { "IL", "VA", "AZ" })
        {
            var state = PayrollStates.FindIncomeTax(code)!;
            Assert.True(PayrollStates.IsCalculated(code));
            Assert.Contains(code, PayrollStates.Calculated);
            foreach (var year in new[] { 2026, 2027 })
            {
                var (table, rates, warning) = PayrollTables.StateIncomeFor(code, new DateOnly(year, 6, 1));
                Assert.Null(warning);
                Assert.NotNull(rates);
                Assert.StartsWith("https://", table!.Url, StringComparison.Ordinal);
            }

            Assert.False(string.IsNullOrWhiteSpace(state.Paying));
        }

        // The Virginia monthly payer's 25th, and Illinois's and Arizona's 15th.
        DateOnly Due(string code) => PayrollStates.WithholdingDue(PayrollStates.FindIncomeTax(code)!, StatePayer.Monthly, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));
        Assert.Equal(new DateOnly(2026, 6, 25), Due("VA"));
        Assert.Equal(new DateOnly(2026, 6, 15), Due("IL"));
        Assert.Equal(new DateOnly(2026, 6, 15), Due("AZ"));
    }
}
