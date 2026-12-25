using System.Globalization;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll's tax math (L10 P2) against answers the IRS and the Georgia Department of Revenue computed themselves:
/// rows of Pub 15-T's wage bracket tables and of the Georgia guide's Tables A and B, which match the percentage method
/// at the middle of each federal band (rounded to the dollar) and the top of each Georgia band (to the cent). Then
/// hand-worked Worksheet 1A cases, the wage bases crossed mid-check, and properties over a year of paychecks.
/// </summary>
public class PayCalculatorTests
{
    private static readonly DateOnly In2027 = new(2027, 3, 5);
    private static readonly DateOnly In2026 = new(2026, 9, 4);

    private static PayResult Pay(decimal regular, PayFrequency frequency = PayFrequency.Weekly, FederalSetup? w4 = null, GeorgiaSetup? g4 = null, DateOnly? date = null,
        YearToDate? ytd = null, decimal bonus = 0m, decimal suta = 2.64m, bool georgia = true) =>
        PayCalculator.Calculate(new PayInput(frequency, date ?? In2027,
            bonus > 0m ? [(PayLineKind.Regular, regular), (PayLineKind.Bonus, bonus)] : [(PayLineKind.Regular, regular)],
            w4 ?? new FederalSetup(W4Version.From2020), georgia ? g4 ?? GeorgiaSetup.None : null, ytd ?? YearToDate.Zero, suta));

    private static decimal Federal(DateOnly date, decimal wages, FederalFilingStatus status, bool step2, PayFrequency frequency = PayFrequency.Weekly) =>
        PayCalculator.Worksheet1AExact(PayrollTables.FederalFor(date), new FederalSetup(W4Version.From2020, status, step2), wages, (int)frequency);

    [Fact]
    public void Every_table_has_its_source_and_rows_that_follow_on()
    {
        Assert.Contains(PayrollTables.Federal, t => t.Year == 2026);
        Assert.Contains(PayrollTables.Federal, t => t.Year == 2027);
        Assert.Contains(PayrollTables.Georgia, t => t.Year == 2026);
        foreach (var table in PayrollTables.Federal)
        {
            Assert.StartsWith("https://www.irs.gov/", table.Url, StringComparison.Ordinal);
            Assert.Contains("15-T", table.Source, StringComparison.Ordinal);
            foreach (var schedule in table.Schedules.Values.SelectMany(s => new[] { s.Standard, s.Step2 }))
            {
                Assert.Equal(8, schedule.Count);
                Assert.Equal(0m, schedule[0].From);
                for (var i = 1; i < schedule.Count; i++)
                {
                    Assert.True(schedule[i].From > schedule[i - 1].From);
                    Assert.True(schedule[i].Percent > schedule[i - 1].Percent);
                    // Column C is the tax at the row's start: the row before's base plus its rate on the band. The Step 2
                    // schedules round their halved bands to the dollar, so allow half a dollar at the row before's rate.
                    var expected = schedule[i - 1].Base + (schedule[i].From - schedule[i - 1].From) * schedule[i - 1].Percent / 100m;
                    Assert.True(Math.Abs(expected - schedule[i].Base) <= 0.5m * schedule[i - 1].Percent / 100m + 0.005m,
                        $"{table.Year}: row at {schedule[i].From} has base {schedule[i].Base}, expected {expected}.");
                }
            }
        }
    }

    // Pub 15-T (2027) section 2, Weekly payroll period, Forms W-4 from 2020 or later: band, then MFJ standard, MFJ Step 2,
    // head of household standard, HOH Step 2, single standard ("alone"), single Step 2.
    [Theory]
    [InlineData(500, 510, 0, 19, 3, 28, 19, 39)]
    [InlineData(750, 760, 12, 47, 28, 58, 47, 78)]
    [InlineData(1200, 1210, 58, 101, 80, 142, 101, 177)]
    [InlineData(1500, 1510, 94, 156, 116, 212, 156, 249)]
    [InlineData(1920, 1930, 145, 248, 177, 313, 248, 350)]
    public void Weekly_2027_matches_the_IRS_wage_bracket_table(int from, int to, int mfj, int mfj2, int hoh, int hoh2, int alone, int alone2)
    {
        var middle = (from + to) / 2m;
        decimal Rounded(FederalFilingStatus status, bool step2) => decimal.Round(Federal(In2027, middle, status, step2), 0, MidpointRounding.AwayFromZero);
        Assert.Equal(mfj, Rounded(FederalFilingStatus.MarriedJointly, false));
        Assert.Equal(mfj2, Rounded(FederalFilingStatus.MarriedJointly, true));
        Assert.Equal(hoh, Rounded(FederalFilingStatus.HeadOfHousehold, false));
        Assert.Equal(hoh2, Rounded(FederalFilingStatus.HeadOfHousehold, true));
        Assert.Equal(alone, Rounded(FederalFilingStatus.SingleOrSeparate, false));
        Assert.Equal(alone2, Rounded(FederalFilingStatus.SingleOrSeparate, true));
    }

    // Pub 15-T (2026) section 2, Weekly, same columns.
    [Theory]
    [InlineData(495, 505, 0, 19, 4, 29, 19, 39)]
    [InlineData(1195, 1205, 60, 102, 81, 145, 102, 180)]
    public void Weekly_2026_matches_the_IRS_wage_bracket_table(int from, int to, int mfj, int mfj2, int hoh, int hoh2, int alone, int alone2)
    {
        var middle = (from + to) / 2m;
        decimal Rounded(FederalFilingStatus status, bool step2) => decimal.Round(Federal(In2026, middle, status, step2), 0, MidpointRounding.AwayFromZero);
        Assert.Equal(mfj, Rounded(FederalFilingStatus.MarriedJointly, false));
        Assert.Equal(mfj2, Rounded(FederalFilingStatus.MarriedJointly, true));
        Assert.Equal(hoh, Rounded(FederalFilingStatus.HeadOfHousehold, false));
        Assert.Equal(hoh2, Rounded(FederalFilingStatus.HeadOfHousehold, true));
        Assert.Equal(alone, Rounded(FederalFilingStatus.SingleOrSeparate, false));
        Assert.Equal(alone2, Rounded(FederalFilingStatus.SingleOrSeparate, true));
    }

    /// <summary>
    /// Rows from every wage bracket table of Pub 15-T for 2026 and 2027 (sections 2 and 3, weekly to monthly): the year, the
    /// Form W-4, pay periods, the 2019-or-earlier table's status, the band, then the withholding the IRS prints. For a 2020 or
    /// later W-4 the columns are married jointly, head of household and single, each standard then Step 2; for an earlier
    /// one, 0 allowances and up.
    /// </summary>
    private const string BracketRows = """
        2026 new 52 - 235 245 0 0 0 1 0 9
        2026 new 52 - 685 695 7 41 23 52 41 67
        2026 new 52 - 1215 1225 63 104 84 149 104 184
        2026 new 52 - 1835 1845 137 235 166 297 235 333
        2026 new 26 - 390 400 0 0 0 0 0 9
        2026 new 26 - 985 1000 0 37 6 57 37 77
        2026 new 26 - 1945 1965 72 151 110 191 151 260
        2026 new 26 - 3605 3635 267 457 319 580 457 652
        2026 new 24 - 430 440 0 0 0 0 0 10
        2026 new 24 - 1025 1040 0 36 3 56 36 78
        2026 new 24 - 2000 2020 67 150 106 184 150 258
        2026 new 24 - 3835 3870 281 480 330 612 480 690
        2026 new 12 - 855 875 0 0 0 0 0 19
        2026 new 12 - 2065 2095 0 74 7 114 74 159
        2026 new 12 - 4025 4065 136 304 214 373 304 522
        2026 new 12 - 7695 7765 564 965 666 1230 965 1386
        2026 old 52 MFJ 845 855 48 40 31 23 15 7 0 0 0 0 0
        2026 old 52 MFJ 1740 1755 156 146 136 126 116 106 96 86 76 66 56
        2026 old 52 S 775 790 72 62 52 42 32 22 14 6 0 0 0
        2026 old 52 S 1735 1750 250 232 214 195 177 159 141 123 108 98 88
        2026 old 26 MFJ 1275 1285 54 37 21 4 0 0 0 0 0 0 0
        2026 old 26 MFJ 2905 2955 243 224 204 184 164 144 124 105 86 70 53
        2026 old 26 S 800 830 54 36 20 3 0 0 0 0 0 0 0
        2026 old 26 S 2990 3040 396 360 324 287 251 218 199 179 159 139 119
        2026 old 24 MFJ 1375 1385 58 40 22 4 0 0 0 0 0 0 0
        2026 old 24 MFJ 3095 3145 257 236 214 193 171 150 128 107 88 70 52
        2026 old 24 S 815 825 51 33 15 0 0 0 0 0 0 0 0
        2026 old 24 S 3635 3675 515 476 436 397 357 318 279 240 219 197 176
        2026 old 12 MFJ 3650 3690 206 170 135 99 63 27 0 0 0 0 0
        2026 old 12 MFJ 7530 7590 673 630 587 544 501 458 415 372 329 286 243
        2026 old 12 S 2640 2700 225 182 139 97 61 25 0 0 0 0 0
        2026 old 12 S 7100 7180 993 914 835 756 677 598 520 460 417 374 331
        2027 new 52 - 240 250 0 0 0 1 0 9
        2027 new 52 - 690 700 6 40 22 51 40 65
        2027 new 52 - 1220 1230 61 104 82 146 104 182
        2027 new 52 - 1840 1850 135 231 159 294 231 331
        2027 new 26 - 400 410 0 0 0 0 0 9
        2027 new 26 - 960 975 0 33 1 52 33 73
        2027 new 26 - 1880 1900 61 140 98 169 140 241
        2027 new 26 - 3410 3440 238 403 282 524 403 598
        2027 new 24 - 430 440 0 0 0 0 0 9
        2027 new 24 - 1015 1030 0 33 0 53 33 76
        2027 new 24 - 1935 1955 56 140 94 163 140 238
        2027 new 24 - 3580 3615 244 412 292 541 412 621
        2027 new 12 - 855 875 0 0 0 0 0 17
        2027 new 12 - 2015 2045 0 65 0 104 65 150
        2027 new 12 - 3845 3885 110 276 184 324 276 471
        2027 new 12 - 7135 7205 486 818 581 1075 818 1236
        2027 old 52 MFJ 865 875 48 40 31 23 15 7 0 0 0 0 0
        2027 old 52 MFJ 1755 1770 155 145 135 125 115 105 95 85 75 66 56
        2027 old 52 S 780 795 71 61 51 41 31 22 14 5 0 0 0
        2027 old 52 S 1740 1755 246 227 209 191 173 155 136 118 107 97 87
        2027 old 26 MFJ 1315 1325 54 37 21 4 0 0 0 0 0 0 0
        2027 old 26 MFJ 2825 2875 229 209 189 169 149 129 110 91 75 58 42
        2027 old 26 S 800 830 51 34 18 1 0 0 0 0 0 0 0
        2027 old 26 S 2930 2980 372 336 300 263 228 209 189 169 149 129 109
        2027 old 24 MFJ 1420 1430 58 40 22 4 0 0 0 0 0 0 0
        2027 old 24 MFJ 3060 3110 247 226 204 183 161 140 118 99 81 63 45
        2027 old 24 S 835 845 51 33 15 0 0 0 0 0 0 0 0
        2027 old 24 S 3605 3645 497 457 418 378 339 300 260 234 212 191 169
        2027 old 12 MFJ 3735 3775 206 171 135 99 63 27 0 0 0 0 0
        2027 old 12 MFJ 7575 7635 667 624 581 538 495 452 409 366 323 280 237
        2027 old 12 S 2650 2710 220 177 134 94 58 22 0 0 0 0 0
        2027 old 12 S 7050 7130 958 879 801 722 643 564 491 448 405 362 319
        """;

    [Fact]
    public void Every_pay_frequency_matches_the_IRS_wage_bracket_tables()
    {
        var wrong = new List<string>();
        foreach (var row in BracketRows.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var f = row.Split(' ');
            var table = PayrollTables.Federal.Single(t => t.Year == int.Parse(f[0], CultureInfo.InvariantCulture));
            var periods = int.Parse(f[2], CultureInfo.InvariantCulture);
            var figures = f[4..].Select(x => decimal.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            for (var i = 0; i < figures.Length - 2; i++)
            {
                var w4 = f[1] == "old"
                    ? new FederalSetup(W4Version.Before2020, f[3] == "MFJ" ? FederalFilingStatus.MarriedJointly : FederalFilingStatus.SingleOrSeparate, Allowances: i)
                    : new FederalSetup(W4Version.From2020, (i / 2) switch { 0 => FederalFilingStatus.MarriedJointly, 1 => FederalFilingStatus.HeadOfHousehold, _ => FederalFilingStatus.SingleOrSeparate }, i % 2 == 1);
                var withheld = decimal.Round(PayCalculator.Worksheet1AExact(table, w4, (figures[0] + figures[1]) / 2m, periods), 0, MidpointRounding.AwayFromZero);
                if (withheld != figures[i + 2])
                    wrong.Add($"{row}: column {i + 1} is {withheld}");
            }
        }

        Assert.Empty(wrong);
    }

    // The 2027 weekly rows the payroll plan checked by hand on 2026-12-17 (docs/dev/payroll-plan.md, Verified test data 1).
    [Theory]
    [InlineData(320, FederalFilingStatus.SingleOrSeparate, 1)]
    [InlineData(330, FederalFilingStatus.SingleOrSeparate, 2)]
    [InlineData(990, FederalFilingStatus.SingleOrSeparate, 76)]
    [InlineData(1000, FederalFilingStatus.SingleOrSeparate, 77)]
    [InlineData(1100, FederalFilingStatus.SingleOrSeparate, 89)]
    [InlineData(1000, FederalFilingStatus.MarriedJointly, 37)]
    public void Weekly_2027_rows_checked_by_hand_in_the_plan(int from, FederalFilingStatus status, int expected) =>
        Assert.Equal(expected, decimal.Round(Federal(In2027, from + 5m, status, false), 0, MidpointRounding.AwayFromZero));

    // Georgia 2026 Employer's Tax Guide (June 2026), Table A, single, weekly: top of the band and the amount for 0, 1, 2 allowances.
    [Theory]
    [InlineData(510, 11.05, 6.26, 1.46)]
    [InlineData(525, 11.80, 7.01, 2.21)]
    [InlineData(540, 12.55, 7.75, 2.96)]
    [InlineData(555, 13.30, 8.50, 3.70)]
    [InlineData(570, 14.05, 9.25, 4.45)]
    public void Georgia_single_weekly_matches_Table_A(int top, decimal none, decimal one, decimal two)
    {
        var (_, rates, _) = PayrollTables.GeorgiaFor(In2026);
        decimal Tax(int allowances) => PayCalculator.GeorgiaIncomeTax(rates!, new GeorgiaSetup(true, GeorgiaFilingStatus.SingleFiler, AdditionalAllowances: allowances), top, 0m, 52);
        Assert.Equal(none, Tax(0));
        Assert.Equal(one, Tax(1));
        Assert.Equal(two, Tax(2));
    }

    // The plan's further Table A checks (0 allowances), and Table B "married filing separate or joint, both working", weekly.
    [Theory]
    [InlineData(584, GeorgiaFilingStatus.SingleFiler, 0, 14.75)]
    [InlineData(653, GeorgiaFilingStatus.SingleFiler, 0, 18.19)]
    [InlineData(907, GeorgiaFilingStatus.MarriedJointBothWorking, 0, 30.87)]
    [InlineData(907, GeorgiaFilingStatus.MarriedJointBothWorking, 2, 21.27)]
    [InlineData(907, GeorgiaFilingStatus.MarriedSeparate, 2, 21.27)]
    public void Georgia_weekly_matches_the_guide(int top, GeorgiaFilingStatus status, int allowances, decimal expected)
    {
        var (_, rates, _) = PayrollTables.GeorgiaFor(In2026);
        Assert.Equal(expected, PayCalculator.GeorgiaIncomeTax(rates!, new GeorgiaSetup(true, status, DependentAllowances: allowances), top, 0m, 52));
    }

    [Fact]
    public void Georgia_married_one_income_uses_the_larger_standard_deduction()
    {
        // ($1,000 × 26 − $30,000) is below zero: nothing withheld; with both working, ($26,000 − $15,000) × 4.99% ÷ 26 = $21.11.
        var (_, rates, _) = PayrollTables.GeorgiaFor(In2026);
        Assert.Equal(0m, PayCalculator.GeorgiaIncomeTax(rates!, new GeorgiaSetup(true, GeorgiaFilingStatus.MarriedJointOneIncome), 1000m, 0m, 26));
        Assert.Equal(21.11m, PayCalculator.GeorgiaIncomeTax(rates!, new GeorgiaSetup(true, GeorgiaFilingStatus.MarriedJointBothWorking), 1000m, 0m, 26));
    }

    // Worksheet 1A worked by hand from the 2027 tables (each case writes out the lines it rests on).
    [Fact]
    public void Worksheet_1A_with_credits_and_extra_withholding()
    {
        // Single, biweekly $3,000: 1c 78,000 − 1g 8,600 = 69,400; row 60,025: 5,987 + 22% × 9,375 = 8,049.50; ÷ 26 = 309.5962;
        // step 3 $2,000 ÷ 26 = 76.9231; 232.6731 + step 4(c) $20 = $252.67.
        var w4 = new FederalSetup(W4Version.From2020, FederalFilingStatus.SingleOrSeparate, Step3Credits: 2000m, ExtraPerPeriod: 20m);
        Assert.Equal(252.67m, Pay(3000m, PayFrequency.Biweekly, w4).Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void Worksheet_1A_with_other_income_and_deductions()
    {
        // Married filing jointly, semimonthly $4,000: 1c 96,000 + 4(a) 10,000 = 106,000; − (4(b) 5,000 + 12,900) = 88,100;
        // row 45,900: 2,560 + 12% × 42,200 = 7,624; ÷ 24 = $317.67.
        var w4 = new FederalSetup(W4Version.From2020, FederalFilingStatus.MarriedJointly, Step4aOtherIncome: 10000m, Step4bDeductions: 5000m);
        Assert.Equal(317.67m, Pay(4000m, PayFrequency.Semimonthly, w4).Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void Worksheet_1A_with_the_step_2_box()
    {
        // Head of household, Step 2 ticked, monthly $6,000: 1c 72,000, 1g 0; Step 2 row 67,013: 8,336 + 24% × 4,987 = 9,532.88; ÷ 12 = $794.41.
        var w4 = new FederalSetup(W4Version.From2020, FederalFilingStatus.HeadOfHousehold, Step2: true);
        Assert.Equal(794.41m, Pay(6000m, PayFrequency.Monthly, w4).Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void A_2019_or_earlier_W4_uses_allowances_and_the_standard_schedule()
    {
        // Married, 2 allowances, weekly $1,005: 52,260 − 2 × 4,300 = 43,660; MFJ row 20,300: 10% × 23,360 = 2,336; ÷ 52 = 44.923;
        // + $5 additional = $49.92.
        var w4 = new FederalSetup(W4Version.Before2020, FederalFilingStatus.MarriedJointly, Allowances: 2, ExtraPerPeriod: 5m);
        Assert.Equal(49.92m, Pay(1005m, w4: w4).Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void No_W4_on_file_withholds_as_single_with_no_adjustments()
    {
        var none = Pay(1005m, w4: FederalSetup.None).Amount(PayLineKind.FederalIncomeTax);
        var single = Pay(1005m, w4: new FederalSetup(W4Version.From2020)).Amount(PayLineKind.FederalIncomeTax);
        Assert.Equal(single, none);
        Assert.Equal(77.37m, none);
    }

    [Fact]
    public void Exempt_withholds_no_income_tax_but_still_Social_Security_and_Medicare()
    {
        var result = Pay(1000m, w4: new FederalSetup(W4Version.From2020, Exempt: true), g4: new GeorgiaSetup(true, Exempt: true));
        Assert.Equal(0m, result.Amount(PayLineKind.FederalIncomeTax));
        Assert.Equal(0m, result.Amount(PayLineKind.GeorgiaIncomeTax));
        Assert.Equal(62m, result.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(14.50m, result.Amount(PayLineKind.Medicare));
    }

    [Fact]
    public void Social_Security_stops_at_the_wage_base_and_Additional_Medicare_starts_at_200000()
    {
        // 2027 base $192,300: with $190,000 earlier, $2,300 of a $5,000 check is taxed: $142.60. Medicare wages pass $200,000
        // by $0 here; then a check taking them from $198,000 to $203,000 has $3,000 over: $27.00.
        var crossing = Pay(5000m, ytd: new YearToDate(SocialSecurityWages: 190000m, MedicareWages: 190000m, FutaWages: 7000m, GeorgiaSutaWages: 9500m));
        Assert.Equal(142.60m, crossing.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(142.60m, crossing.Amount(PayLineKind.EmployerSocialSecurity));
        Assert.Equal(2300m, crossing.Taxable.SocialSecurity);
        Assert.Equal(0m, crossing.Amount(PayLineKind.AdditionalMedicare));
        Assert.Equal(0m, crossing.Amount(PayLineKind.Futa));
        Assert.Equal(0m, crossing.Amount(PayLineKind.GeorgiaSuta));
        Assert.Contains(crossing.Warnings, w => w.Contains("wage base", StringComparison.Ordinal));

        var additional = Pay(5000m, ytd: new YearToDate(SocialSecurityWages: 198000m, MedicareWages: 198000m));
        Assert.Equal(27m, additional.Amount(PayLineKind.AdditionalMedicare));
        Assert.Equal(72.50m, additional.Amount(PayLineKind.Medicare));
        Assert.Equal(72.50m, additional.Amount(PayLineKind.EmployerMedicare));

        var past = Pay(5000m, ytd: new YearToDate(SocialSecurityWages: 192300m, MedicareWages: 250000m));
        Assert.Equal(0m, past.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(45m, past.Amount(PayLineKind.AdditionalMedicare));
    }

    [Fact]
    public void FUTA_and_Georgia_unemployment_stop_at_their_wage_bases()
    {
        // FUTA: $500 left of $7,000 × 0.6% = $3.00. Georgia: $500 left of $9,500 × 2.64% = $13.20, assessment 0.06% = $0.30.
        var result = Pay(1000m, date: In2026, ytd: new YearToDate(FutaWages: 6500m, GeorgiaSutaWages: 9000m));
        Assert.Equal(3m, result.Amount(PayLineKind.Futa));
        Assert.Equal(13.20m, result.Amount(PayLineKind.GeorgiaSuta));
        Assert.Equal(0.30m, result.Amount(PayLineKind.GeorgiaSutaAssessment));
        Assert.Equal(500m, result.Taxable.Futa);
        Assert.Equal(500m, result.Taxable.GeorgiaSuta);
    }

    [Fact]
    public void Georgias_assessment_ends_with_2026_and_the_new_employer_rate_goes_back_to_2_70()
    {
        // O.C.G.A. 34-8-180 and 34-8-185 (the assessment), 34-8-151 (the rate): 2.64 + 0.06 = 2.70 before and after.
        var georgia = PayrollTables.GeorgiaTableFor(2027);
        Assert.Equal((2.64m, 2.7m), (georgia.NewEmployerPercentIn(2026), georgia.NewEmployerPercentIn(2027)));
        PayResult On(DateOnly date) => Pay(1000m, date: date, suta: georgia.NewEmployerPercentIn(date.Year));
        var last = On(new DateOnly(2026, 12, 31));
        var first = On(new DateOnly(2027, 1, 1));
        Assert.Equal((26.40m, 0.60m), (last.Amount(PayLineKind.GeorgiaSuta), last.Amount(PayLineKind.GeorgiaSutaAssessment)));
        Assert.Equal((27.00m, 0m), (first.Amount(PayLineKind.GeorgiaSuta), first.Amount(PayLineKind.GeorgiaSutaAssessment)));
        Assert.Contains(first.Steps, s => s.Tax == "Georgia SUTA" && s.Text.Contains("ended", StringComparison.Ordinal));
    }

    [Theory] // O.C.G.A. 34-8-180(a)(2): employers at the minimum positive or maximum deficit rate don't owe it.
    [InlineData(0.04)]
    [InlineData(8.1)]
    public void Georgias_assessment_isnt_owed_at_the_lowest_or_highest_rate(double rate) =>
        Assert.Equal(0m, Pay(1000m, date: In2026, suta: (decimal)rate).Amount(PayLineKind.GeorgiaSutaAssessment));

    [Fact]
    public void An_unemployment_rate_with_no_figure_for_the_year_is_warned_about_and_a_typed_one_never_changes()
    {
        var settings = PayrollSettings.Create();
        Assert.Equal((2.64m, 2.7m), (settings.SutaPercentFor(2026), settings.SutaPercentFor(2027)));
        Assert.Null(settings.SutaWarning(2026));
        Assert.Contains("new employer's 2.7%", settings.SutaWarning(2027), StringComparison.Ordinal);

        settings.SetSuta(2.64m, 2026);
        Assert.Equal(2.64m, settings.SutaPercentFor(2027));
        Assert.Null(settings.SutaWarning(2026));
        var warning = settings.SutaWarning(2027)!;
        Assert.Contains("is for 2026, not 2027", warning, StringComparison.Ordinal);
        Assert.Contains("ended December 31, 2026", warning, StringComparison.Ordinal);
        Assert.Contains("it's 2.7% now", warning, StringComparison.Ordinal);

        settings.SetSuta(1.5m, 2027);
        Assert.Null(settings.SutaWarning(2027));
        Assert.Contains("is for 2027, not 2028", settings.SutaWarning(2028), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bonus_goes_at_the_flat_22_percent_once_income_tax_is_withheld_from_regular_pay()
    {
        var regularOnly = Pay(1005m).Amount(PayLineKind.FederalIncomeTax);
        var withBonus = Pay(1005m, bonus: 500m);
        Assert.Equal(regularOnly + 110m, withBonus.Amount(PayLineKind.FederalIncomeTax));
        Assert.Equal(1505m, withBonus.Gross);
        // Georgia: the regular pay's amount plus 4.99% of the bonus ($24.95).
        Assert.Equal(Pay(1005m).Amount(PayLineKind.GeorgiaIncomeTax) + 24.95m, withBonus.Amount(PayLineKind.GeorgiaIncomeTax));
    }

    [Fact]
    public void A_bonus_alone_with_nothing_withheld_this_year_is_added_to_regular_wages()
    {
        // No regular pay and nothing withheld yet: the aggregate method, $1,000 as a week's wages.
        var aggregate = PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, In2027, [(PayLineKind.Bonus, 1000m)],
            new FederalSetup(W4Version.From2020), null, YearToDate.Zero, 0m));
        Assert.Equal(decimal.Round(Federal(In2027, 1000m, FederalFilingStatus.SingleOrSeparate, false), 2), aggregate.Amount(PayLineKind.FederalIncomeTax));

        var flat = PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, In2027, [(PayLineKind.Bonus, 1000m)],
            new FederalSetup(W4Version.From2020), null, new YearToDate(FederalIncomeTaxWithheld: 500m), 0m));
        Assert.Equal(220m, flat.Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void A_bonus_on_its_own_check_takes_the_flat_rate_and_not_the_periods_extra_again()
    {
        PayResult Bonus(YearToDate ytd, StateIncomeSetup? state = null, params BenefitLine[] benefits) => PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, In2026,
            [(PayLineKind.Bonus, 1000m)], new FederalSetup(W4Version.From2020, Step4aOtherIncome: 40_000m, ExtraPerPeriod: 100m),
            state is null ? new GeorgiaSetup(true, ExtraPerPeriod: 25m) : null, ytd, 0m, benefits, StateIncome: state));
        var paid = new YearToDate(FederalIncomeTaxWithheld: 900m, StateIncomeTaxWithheld: 300m);
        // Pub 15 section 7, 1a: a flat 22%, no other percentage. Georgia's 4.99% on the bonus.
        Assert.Equal((220m, 49.90m), (Bonus(paid).Amount(PayLineKind.FederalIncomeTax), Bonus(paid).Amount(PayLineKind.GeorgiaIncomeTax)));
        Assert.Equal(198m, Bonus(paid, null, new BenefitLine(PayLineKind.Retirement401k, 100m, 100m)).Amount(PayLineKind.FederalIncomeTax));
        // NC-30 section 12 and Alabama's booklet: their flat rates, once their tax was withheld from regular pay.
        decimal State(string code, YearToDate ytd) => Bonus(ytd, new StateIncomeSetup(code, true, ExtraPerPeriod: 10m)).Amount(PayLineKind.StateIncomeTax);
        Assert.Equal((40.90m, 50m), (State("NC", paid), State("AL", paid)));
        // Nothing withheld yet: worked out as the period's pay, with the extra (NC: (52,000 − 12,750) × 4.09% ÷ 52 = 31, plus 10).
        Assert.Equal(41m, State("NC", YearToDate.Zero));
        Assert.Equal(State("SC", YearToDate.Zero) - 10m, State("SC", paid));
    }

    [Fact]
    public void A_years_Social_Security_comes_to_exactly_the_wage_bases_tax()
    {
        // W-2 box 4 for 2026 should not exceed $11,439. Each week's 6.2% of $3,999.60 rounds up.
        var ytd = YearToDate.Zero with { SocialSecurityTax = 0m };
        for (var week = 0; week < 52; week++)
        {
            var result = Pay(3_999.60m, date: new DateOnly(2026, 1, 2).AddDays(7 * week), ytd: ytd);
            Assert.Equal(result.Amount(PayLineKind.SocialSecurity), result.Amount(PayLineKind.EmployerSocialSecurity));
            ytd = ytd with { SocialSecurityWages = ytd.SocialSecurityWages + result.Taxable.SocialSecurity, SocialSecurityTax = ytd.SocialSecurityTax + result.Amount(PayLineKind.SocialSecurity) };
        }

        Assert.Equal((184_500m, 11_439m), (ytd.SocialSecurityWages, ytd.SocialSecurityTax));
        // Tax typed short earlier isn't collected on the last check: that isn't rounding.
        Assert.Equal(31m, Pay(1_000m, date: In2026, ytd: new YearToDate(SocialSecurityWages: 184_000m, SocialSecurityTax: 9_000m)).Amount(PayLineKind.SocialSecurity));
    }

    [Fact]
    public void Supplemental_wages_over_a_million_in_the_year_go_at_37_percent()
    {
        var result = PayCalculator.Calculate(new PayInput(PayFrequency.Monthly, In2027, [(PayLineKind.Bonus, 100000m)],
            new FederalSetup(W4Version.From2020), null, new YearToDate(SupplementalWages: 950000m, FederalIncomeTaxWithheld: 1m), 0m));
        // $50,000 × 22% + $50,000 × 37% = $29,500.
        Assert.Equal(29500m, result.Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public void Pay_dates_past_the_tables_are_refused_and_Georgia_before_its_2026_table_is_left_to_type()
    {
        var ex = Assert.Throws<DomainException>(() => Pay(1000m, date: new DateOnly(2028, 1, 7)));
        Assert.Equal("payroll.no_federal_table", ex.Code);
        Assert.Contains("through 2027", ex.Message, StringComparison.Ordinal);

        var early = Pay(1000m, date: new DateOnly(2026, 2, 6));
        Assert.Equal(0m, early.Amount(PayLineKind.GeorgiaIncomeTax));
        Assert.Equal(1000m, early.Taxable.GeorgiaIncome);
        Assert.Contains(early.Warnings, w => w.Contains("Georgia", StringComparison.Ordinal));
        Assert.True(early.Amount(PayLineKind.FederalIncomeTax) > 0m);
    }

    [Fact]
    public void A_year_without_Georgia_tables_uses_the_last_one_with_a_warning()
    {
        var result = Pay(1000m, date: In2027);
        Assert.Contains(result.Warnings, w => w.Contains("2026 rate", StringComparison.Ordinal));
        Assert.True(result.Amount(PayLineKind.GeorgiaIncomeTax) > 0m);
        Assert.Contains("Georgia 2026", result.TablesUsed, StringComparison.Ordinal);
    }

    [Fact]
    public void An_employee_outside_Georgia_gets_no_Georgia_lines()
    {
        var result = Pay(1000m, georgia: false);
        Assert.DoesNotContain(result.Lines, l => l.Kind is PayLineKind.GeorgiaIncomeTax or PayLineKind.GeorgiaSuta or PayLineKind.GeorgiaSutaAssessment);
        Assert.Equal(0m, result.Taxable.GeorgiaIncome);
    }

    [Fact]
    public void Show_the_math_lists_each_worksheet_line()
    {
        var result = Pay(1005m);
        var lines = result.Steps.Where(s => s.Tax == "Federal income tax").Select(s => s.Line).ToList();
        Assert.Equal(["1a", "1b", "1c", "1d", "1e", "1f", "1g", "1h", "1i", "2a", "2b", "2c", "2d", "2e", "2f", "2g", "2h", "3a", "3b", "3c", "4a", "4b"], lines);
        Assert.Equal(result.Amount(PayLineKind.FederalIncomeTax), result.Steps.Single(s => s.Line == "4b").Amount);
    }

    [Fact]
    public void A_year_of_paychecks_keeps_every_cap_and_adds_up()
    {
        // $9,000 a week for 52 weeks (2027): $468,000 crosses the Social Security base, Additional Medicare, FUTA and SUTA.
        var ytd = YearToDate.Zero;
        decimal ss = 0m, futa = 0m, suta = 0m, additional = 0m, gross = 0m;
        for (var week = 0; week < 52; week++)
        {
            var result = Pay(9000m, date: new DateOnly(2027, 1, 1).AddDays(7 * week), ytd: ytd);
            Assert.All(result.Lines, l => Assert.True(l.Amount >= 0m, $"{l.Kind} is negative"));
            Assert.Equal(result.Gross - result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount), result.Net);
            Assert.Equal(result.Amount(PayLineKind.SocialSecurity), result.Amount(PayLineKind.EmployerSocialSecurity));
            ss += result.Taxable.SocialSecurity;
            futa += result.Taxable.Futa;
            suta += result.Taxable.GeorgiaSuta;
            additional += result.Amount(PayLineKind.AdditionalMedicare);
            gross += result.Gross;
            ytd = ytd with
            {
                SocialSecurityWages = ytd.SocialSecurityWages + result.Taxable.SocialSecurity,
                MedicareWages = ytd.MedicareWages + result.Taxable.Medicare,
                FutaWages = ytd.FutaWages + result.Taxable.Futa,
                GeorgiaSutaWages = ytd.GeorgiaSutaWages + result.Taxable.GeorgiaSuta,
                FederalIncomeTaxWithheld = ytd.FederalIncomeTaxWithheld + result.Amount(PayLineKind.FederalIncomeTax),
            };
        }

        Assert.Equal(468000m, gross);
        Assert.Equal(192300m, ss);
        Assert.Equal(7000m, futa);
        Assert.Equal(9500m, suta);
        Assert.Equal(decimal.Round((468000m - 200000m) * 0.009m, 2), additional);
    }

    [Fact]
    public void Earnings_must_be_cents_and_not_below_zero()
    {
        Assert.Equal("payroll.earning_amount", Assert.Throws<DomainException>(() => Pay(-1m)).Code);
        Assert.Equal("payroll.earning_amount", Assert.Throws<DomainException>(() => Pay(10.001m)).Code);
    }
}
