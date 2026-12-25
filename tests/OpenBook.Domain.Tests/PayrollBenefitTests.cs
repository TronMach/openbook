using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll's deductions, benefits, tips and overtime (L10 P6): which wages each kind lowers (IRS Publication 15 (2026),
/// section 15's table; Georgia starts from federal wages; Georgia's DOL-4 wages are "gross wages (including tips) minus
/// 125 cafeteria plan", DOL-4606), the 2026 and 2027 limits (IRS Notices 2025-67 and 2026-66, Publication 15-B (2026),
/// Rev. Proc. 2026-24), tips as Social Security tips, the W-2's box 7, 12 and 13 (2026 General Instructions for Forms
/// W-2 and W-3), the 941's line 5b, Form 940's line 4, and the W-2 file's RW, RO, RT and RU records checked position by
/// position against SSA Publication 42-007 for tax year 2026 (read 2026-12-20).
/// </summary>
public class PayrollBenefitTests
{
    private static readonly DateOnly In2027 = new(2027, 1, 15);
    private static readonly DateOnly In2026 = new(2026, 6, 12);
    private static readonly FederalSetup Single = new(W4Version.From2020);
    private static readonly GeorgiaSetup GeorgiaSingle = new(true);

    private static PayResult Pay(decimal regular, IReadOnlyList<BenefitLine>? benefits = null, YearToDate? ytd = null, DateOnly? date = null, decimal cashTips = 0m,
        decimal chargedTips = 0m, decimal bonus = 0m, int? age = null, bool hsaFamily = false, PayFrequency frequency = PayFrequency.Weekly)
    {
        var earnings = new List<(PayLineKind, decimal)> { (PayLineKind.Regular, regular) };
        if (cashTips > 0m)
            earnings.Add((PayLineKind.CashTips, cashTips));
        if (chargedTips > 0m)
            earnings.Add((PayLineKind.ChargedTips, chargedTips));
        if (bonus > 0m)
            earnings.Add((PayLineKind.Bonus, bonus));
        return PayCalculator.Calculate(new PayInput(frequency, date ?? In2027, earnings, Single, GeorgiaSingle, ytd ?? YearToDate.Zero, 2.64m, benefits, age, hsaFamily));
    }

    private static BenefitLine B(PayLineKind kind, decimal amount) => new(kind, amount, amount);

    [Fact]
    public void A_traditional_401k_lowers_income_tax_wages_only()
    {
        // $1,100 a week less $105 of 401(k): $995 of federal income wages, which Pub 15-T (2027)'s weekly wage bracket
        // table (single, standard, $990-$1,000) withholds $76 on.
        var result = Pay(1_100m, [B(PayLineKind.Retirement401k, 105m)]);
        Assert.Equal(995m, result.Taxable.FederalIncome);
        Assert.Equal(995m, result.Taxable.GeorgiaIncome);
        Assert.Equal(1_100m, result.Taxable.SocialSecurity);
        Assert.Equal(1_100m, result.Taxable.Medicare);
        Assert.Equal(1_100m, result.Taxable.Futa);
        Assert.Equal(1_100m, result.Taxable.GeorgiaSuta);
        Assert.Equal(76m, decimal.Round(PayCalculator.Worksheet1AExact(PayrollTables.FederalFor(In2027), Single, 995m, 52), 0, MidpointRounding.AwayFromZero));
        Assert.Equal(PayCalculator.Worksheet1A(PayrollTables.FederalFor(In2027), Single, 995m, 52), result.Amount(PayLineKind.FederalIncomeTax));
        Assert.Equal(68.20m, result.Amount(PayLineKind.SocialSecurity)); // 6.2% of the whole $1,100
        Assert.Equal(105m, result.Amount(PayLineKind.Retirement401k));
        Assert.Equal(1_100m - 105m - result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount), result.Net);
    }

    [Fact]
    public void Cafeteria_plan_premiums_and_HSA_lower_every_tax()
    {
        var result = Pay(1_000m, [B(PayLineKind.HealthPremium, 60m), B(PayLineKind.HsaContribution, 40m)]);
        Assert.Equal(900m, result.Taxable.FederalIncome);
        Assert.Equal(900m, result.Taxable.SocialSecurity);
        Assert.Equal(900m, result.Taxable.Medicare);
        Assert.Equal(900m, result.Taxable.Futa);
        Assert.Equal(900m, result.Taxable.GeorgiaIncome);
        Assert.Equal(900m, result.Taxable.GeorgiaSuta);
        Assert.Equal(55.80m, result.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(13.05m, result.Amount(PayLineKind.Medicare));
    }

    [Fact]
    public void Roth_deferrals_garnishments_and_other_deductions_come_out_after_every_tax()
    {
        var plain = Pay(1_000m);
        var result = Pay(1_000m, [B(PayLineKind.Roth401k, 50m), B(PayLineKind.AfterTaxDeduction, 10m), B(PayLineKind.Garnishment, 25m)]);
        Assert.Equal(plain.Taxable, result.Taxable);
        Assert.Equal(plain.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)), result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)));
        Assert.Equal(plain.Net - 85m, result.Net);
    }

    [Fact]
    public void Employer_contributions_are_not_wages_and_dont_change_the_net()
    {
        var plain = Pay(1_000m);
        var result = Pay(1_000m, [B(PayLineKind.EmployerRetirement, 30m), B(PayLineKind.EmployerHsa, 20m), B(PayLineKind.EmployerHealth, 200m)]);
        Assert.Equal(plain.Taxable, result.Taxable);
        Assert.Equal(plain.Net, result.Net);
        Assert.Equal(200m, result.Amount(PayLineKind.EmployerHealth));
    }

    [Fact]
    public void Deductions_before_tax_come_off_regular_pay_first_then_the_bonus()
    {
        // $300 of regular pay, a $1,000 bonus and $500 of 401(k): regular wages are 0 and $800 of the bonus is taxed.
        var result = Pay(300m, [B(PayLineKind.Retirement401k, 500m)], new YearToDate(FederalIncomeTaxWithheld: 50m), bonus: 1_000m);
        Assert.Equal(800m, result.Taxable.FederalIncome);
        Assert.Equal(176m, result.Amount(PayLineKind.FederalIncomeTax)); // 22% of $800, nothing on $0 of regular wages
        Assert.Equal(1_300m, result.Taxable.SocialSecurity);
    }

    [Fact]
    public void Deductions_before_tax_over_the_pay_are_refused()
    {
        var ex = Assert.Throws<DomainException>(() => Pay(100m, [B(PayLineKind.HealthPremium, 150m)], cashTips: 500m));
        Assert.Equal("payroll.deductions_over_pay", ex.Code);
    }

    [Fact]
    public void Tips_are_wages_for_every_tax_and_Social_Security_tips_on_their_own()
    {
        // A server: $90 of wages, $400 of cash tips reported, $100 of card tips.
        var result = Pay(90m, cashTips: 400m, chargedTips: 100m);
        Assert.Equal(590m, result.Taxable.FederalIncome);
        Assert.Equal(590m, result.Taxable.SocialSecurity);
        Assert.Equal(500m, result.Taxable.SocialSecurityTips);
        Assert.Equal(590m, result.Taxable.Futa);
        Assert.Equal(590m, result.Taxable.GeorgiaSuta);
        // The net leaves out the cash tips the server already has.
        Assert.Equal(190m - result.Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount), result.Net);
    }

    [Fact]
    public void When_the_pay_cant_cover_the_tax_on_tips_the_rest_is_uncollected()
    {
        // A server at $2.13 an hour: $85.20 of wages. Pub 15: taxes on the wages first, then Social Security and Medicare
        // on the tips, then income tax on the tips, as far as the pay goes. With $600 of tips, holding back some income tax
        // on them is enough.
        var some = Pay(85.20m, cashTips: 600m);
        Assert.Equal(0m, some.Net);
        Assert.Equal(0m, some.UncollectedSocialSecurity + some.UncollectedMedicare);
        Assert.Contains(some.Steps, s => s.Tax == "Tips" && s.Line == "Income tax");

        // With $2,000 of tips the pay can't cover Social Security and Medicare on them either.
        var result = Pay(85.20m, cashTips: 2_000m);
        Assert.Equal(0m, result.Net);
        Assert.True(result.UncollectedSocialSecurity > 0m);
        var ss = result.Lines.Where(l => l.Kind == PayLineKind.SocialSecurity).Sum(l => l.Amount);
        var medicare = result.Lines.Where(l => l.Kind == PayLineKind.Medicare).Sum(l => l.Amount);
        Assert.Equal(129.28m, ss + result.UncollectedSocialSecurity); // 6.2% of $2,085.20, withheld or owed
        Assert.Equal(30.24m, medicare + result.UncollectedMedicare); // 1.45%
        Assert.True(ss >= 5.28m && medicare >= 1.24m); // the tax on the $85.20 of wages is always withheld
        Assert.Contains(result.Warnings, w => w.Contains("box 12 A and B", StringComparison.Ordinal));

        // With pay enough to cover it, nothing is uncollected.
        var covered = Pay(400m, cashTips: 600m);
        Assert.Equal(0m, covered.UncollectedSocialSecurity + covered.UncollectedMedicare);
    }

    [Fact]
    public void At_the_wage_base_Social_Security_takes_wages_before_tips()
    {
        // $184,000 of 2026 Social Security wages so far: $500 of room, which the $300 of wages fill first, then $200 of tips.
        var result = Pay(300m, ytd: new YearToDate(SocialSecurityWages: 184_000m, MedicareWages: 184_000m, FutaWages: 7_000m, GeorgiaSutaWages: 9_500m), date: In2026, cashTips: 400m);
        Assert.Equal(500m, result.Taxable.SocialSecurity);
        Assert.Equal(200m, result.Taxable.SocialSecurityTips);
        Assert.Equal(700m, result.Taxable.Medicare);
    }

    [Fact]
    public void Deferrals_past_the_402g_limit_warn_with_the_catch_up_for_the_age()
    {
        // 2026: $24,500, plus $8,000 at 50 or older, or $11,250 at 60 to 63 (Notice 2025-67).
        var ytd = new YearToDate(ElectiveDeferrals: 24_000m);
        Assert.Contains(Pay(2_000m, [B(PayLineKind.Retirement401k, 600m)], ytd, In2026, age: 45).Warnings, w => w.Contains("24,500.00", StringComparison.Ordinal));
        Assert.DoesNotContain(Pay(2_000m, [B(PayLineKind.Retirement401k, 600m)], ytd, In2026, age: 52).Warnings, w => w.Contains("401(k)", StringComparison.Ordinal));
        Assert.Contains(Pay(2_000m, [B(PayLineKind.Roth401k, 500m)], ytd with { ElectiveDeferrals = 35_300m }, In2026, age: 61).Warnings, w => w.Contains("35,750.00", StringComparison.Ordinal));
        Assert.Contains(Pay(2_000m, [B(PayLineKind.Roth401k, 500m)], new YearToDate(ElectiveDeferrals: 25_200m), In2027, age: 30).Warnings, w => w.Contains("25,500.00", StringComparison.Ordinal));
        Assert.Equal(24_500m, PayrollTables.FederalFor(In2026).Limits!.DeferralLimit(null));
        Assert.Equal(25_500m + 8_500m, PayrollTables.FederalFor(In2027).Limits!.DeferralLimit(50));
        Assert.Equal(25_500m + 11_750m, PayrollTables.FederalFor(In2027).Limits!.DeferralLimit(63));
        Assert.Equal(25_500m + 8_500m, PayrollTables.FederalFor(In2027).Limits!.DeferralLimit(64));
    }

    [Fact]
    public void HSA_contributions_past_the_limit_warn_by_coverage()
    {
        // 2026: $4,400 self-only, $8,750 family, $1,000 more at 55 (Pub 15-B); 2027: $4,500 and $9,000 (Rev. Proc. 2026-24).
        var ytd = new YearToDate(HsaContributions: 4_300m);
        Assert.Contains(Pay(2_000m, [B(PayLineKind.HsaContribution, 100m), B(PayLineKind.EmployerHsa, 50m)], ytd, In2026).Warnings, w => w.Contains("4,400.00", StringComparison.Ordinal));
        Assert.DoesNotContain(Pay(2_000m, [B(PayLineKind.HsaContribution, 100m), B(PayLineKind.EmployerHsa, 50m)], ytd, In2026, hsaFamily: true).Warnings, w => w.Contains("HSA", StringComparison.Ordinal));
        Assert.DoesNotContain(Pay(2_000m, [B(PayLineKind.HsaContribution, 100m), B(PayLineKind.EmployerHsa, 50m)], ytd, In2026, age: 55).Warnings, w => w.Contains("HSA", StringComparison.Ordinal));
        Assert.Equal(9_000m, PayrollTables.FederalFor(In2027).Limits!.HsaLimit(true, 40));
        Assert.Equal(5_500m, PayrollTables.FederalFor(In2027).Limits!.HsaLimit(false, 70));
    }

    [Fact]
    public void A_garnishment_over_a_quarter_of_the_pay_after_taxes_warns()
    {
        Assert.Contains(Pay(1_000m, [B(PayLineKind.Garnishment, 300m)]).Warnings, w => w.Contains("garnishment", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Pay(1_000m, [B(PayLineKind.Garnishment, 100m)]).Warnings, w => w.Contains("garnishment", StringComparison.OrdinalIgnoreCase));
        // Under a quarter, but it leaves less than 30 × $7.25 for the week (15 U.S.C. 1673(a)(2)).
        Assert.Contains(Pay(250m, [B(PayLineKind.Garnishment, 50m)]).Warnings, w => w.Contains("protects 217.50", StringComparison.Ordinal));
    }

    [Fact]
    public void A_typed_deduction_keeps_the_usual_amount_beside_it()
    {
        var result = Pay(1_000m, [new BenefitLine(PayLineKind.Retirement401k, 0m, 60m)]);
        Assert.Equal(0m, result.Amount(PayLineKind.Retirement401k));
        Assert.Equal(60m, result.Planned![PayLineKind.Retirement401k]);
        Assert.Equal(1_000m, result.Taxable.FederalIncome);
    }

    // The employee's setup.

    private static EmployeeBenefit Setup(PayLineKind kind, BenefitMethod method, decimal value, decimal? upTo = null, string? description = null, DateOnly? starts = null, DateOnly? ends = null) =>
        EmployeeBenefit.Create(Guid.CreateVersion7(), new EmployeeBenefitCommand(kind, method, value, upTo, description, starts, ends), DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_setup_works_out_a_fixed_amount_a_percent_of_pay_or_a_match()
    {
        Assert.Equal(85m, Setup(PayLineKind.HealthPremium, BenefitMethod.Amount, 85m).AmountFor(1_234.56m, 0m));
        Assert.Equal(74.07m, Setup(PayLineKind.Retirement401k, BenefitMethod.PercentOfPay, 6m).AmountFor(1_234.56m, 0m));
        // 50% of deferrals up to 6% of pay: a $100 deferral on $1,000 of pay matches $30 (half of the first $60).
        var match = Setup(PayLineKind.EmployerRetirement, BenefitMethod.MatchOfDeferral, 50m, 6m);
        Assert.Equal(30m, match.AmountFor(1_000m, 100m));
        Assert.Equal(15m, match.AmountFor(1_000m, 30m));
    }

    [Fact]
    public void A_setup_refuses_what_doesnt_fit_its_kind()
    {
        Assert.Equal("benefit.percent", Assert.Throws<DomainException>(() => Setup(PayLineKind.HealthPremium, BenefitMethod.PercentOfPay, 5m)).Code);
        Assert.Equal("benefit.match", Assert.Throws<DomainException>(() => Setup(PayLineKind.Retirement401k, BenefitMethod.MatchOfDeferral, 50m, 6m)).Code);
        Assert.Equal("benefit.match_up_to", Assert.Throws<DomainException>(() => Setup(PayLineKind.EmployerRetirement, BenefitMethod.MatchOfDeferral, 50m)).Code);
        Assert.Equal("benefit.order", Assert.Throws<DomainException>(() => Setup(PayLineKind.Garnishment, BenefitMethod.Amount, 100m)).Code);
        Assert.Equal("benefit.kind", Assert.Throws<DomainException>(() => Setup(PayLineKind.Bonus, BenefitMethod.Amount, 100m)).Code);
        Assert.Equal("benefit.percent_value", Assert.Throws<DomainException>(() => Setup(PayLineKind.Roth401k, BenefitMethod.PercentOfPay, 101m)).Code);
        Assert.Equal("benefit.dates", Assert.Throws<DomainException>(() => Setup(PayLineKind.AfterTaxDeduction, BenefitMethod.Amount, 5m, starts: In2027, ends: In2026)).Code);
        var garnishment = Setup(PayLineKind.Garnishment, BenefitMethod.Amount, 100m, description: "Order 26-DR-104, Georgia DHS");
        Assert.True(garnishment.RunsOn(In2027));
        garnishment.End(In2027.AddDays(-1), DateTimeOffset.UnixEpoch);
        Assert.False(garnishment.RunsOn(In2027));
        Assert.Equal("benefit.kind_changed", Assert.Throws<DomainException>(() =>
            garnishment.Update(new EmployeeBenefitCommand(PayLineKind.AfterTaxDeduction, BenefitMethod.Amount, 5m, null, null, null, null), DateTimeOffset.UnixEpoch)).Code);
    }

    [Fact]
    public void The_tipped_occupation_code_is_three_digits()
    {
        var e = Employee.Create(new EmployeeDetails("Sam", "Lee", null, new DateOnly(2025, 1, 6), null, PayType.Hourly, 2.13m, PayFrequency.Weekly, BirthDate: new DateOnly(1970, 5, 1)));
        e.SetTipOccupation("101");
        Assert.Equal("101", e.TipOccupationCode);
        e.SetTipOccupation(" ");
        Assert.Null(e.TipOccupationCode);
        Assert.Equal("employee.tip_occupation", Assert.Throws<DomainException>(() => e.SetTipOccupation("1a1")).Code);
        Assert.Equal(56, e.AgeAtEndOf(2026));
    }

    // The forms.

    private static readonly Guid Ana = Guid.CreateVersion7();
    private static readonly Guid Ben = Guid.CreateVersion7();

    /// <summary>A 2026 paycheck with its deductions, tips and overtime, taxed as the calculator would.</summary>
    private static QuarterCheck Check(Guid employee, DateOnly payDate, decimal gross, Dictionary<PayLineKind, decimal> benefits, decimal tips = 0m, decimal overtime = 0m)
    {
        var income = gross - benefits.Where(b => PayLineKinds.BeforeIncomeTax(b.Key)).Sum(b => b.Value);
        var fica = gross - benefits.Where(b => PayLineKinds.BeforeFica(b.Key)).Sum(b => b.Value);
        var ss = decimal.Round(fica * 0.062m, 2, MidpointRounding.AwayFromZero);
        var med = decimal.Round(fica * 0.0145m, 2, MidpointRounding.AwayFromZero);
        return new QuarterCheck(employee, payDate, payDate.AddDays(-6), payDate, false, true, gross, income, 50m, fica, fica, 0m, ss, med, 0m, ss, med,
            20m, fica, 0m, 0m, fica, decimal.Round(fica * 0.006m, 2, MidpointRounding.AwayFromZero), income,
            tips, benefits.Where(b => PayLineKinds.BeforeFica(b.Key)).Sum(b => b.Value), benefits.Where(b => PayLineKinds.IsEmployerContribution(b.Key)).Sum(b => b.Value),
            benefits, tips, overtime);
    }

    private static List<QuarterCheck> Year() =>
    [
        Check(Ana, new DateOnly(2026, 3, 6), 2_000m, new() { [PayLineKind.Retirement401k] = 120m, [PayLineKind.HealthPremium] = 80m, [PayLineKind.HsaContribution] = 40m,
            [PayLineKind.EmployerHsa] = 25m, [PayLineKind.EmployerRetirement] = 60m, [PayLineKind.EmployerHealth] = 300m, [PayLineKind.Roth401k] = 10m }, overtime: 45.50m),
        Check(Ben, new DateOnly(2026, 3, 6), 900m, new() { [PayLineKind.Garnishment] = 50m }, tips: 600m),
    ];

    [Fact]
    public void The_W2_has_box_7_12_and_13_from_the_paychecks()
    {
        var forms = YearForms.W2s(2026, Year());
        var ana = forms.Single(f => f.EmployeeId == Ana);
        Assert.Equal(1_760m, ana.Wages); // less 401(k), premiums and HSA
        Assert.Equal(1_880m, ana.SocialSecurityWages); // less premiums and HSA only
        Assert.Equal(1_880m, ana.MedicareWages);
        Assert.Equal(["D", "W", "AA", "TT"], ana.Codes.Select(c => c.Code));
        Assert.Equal(120m, ana.Code("D"));
        Assert.Equal(65m, ana.Code("W"));
        Assert.Equal(10m, ana.Code("AA"));
        Assert.Equal(45.50m, ana.Code("TT"));
        Assert.True(ana.RetirementPlan);

        var ben = forms.Single(f => f.EmployeeId == Ben);
        Assert.Equal(300m, ben.SocialSecurityWages); // box 3 without the tips
        Assert.Equal(600m, ben.SocialSecurityTips); // box 7
        Assert.Equal(900m, ben.MedicareWages); // box 5 with them
        Assert.Equal(["TP"], ben.Codes.Select(c => c.Code));
        Assert.False(ben.RetirementPlan);

        // Box 12 DD only when the company reports it: both shares of the premiums.
        Assert.Equal(380m, YearForms.W2s(2026, Year(), healthCoverage: true).Single(f => f.EmployeeId == Ana).Code("DD"));
        var w3 = YearForms.W3(2026, forms);
        Assert.Equal(600m, w3.SocialSecurityTips);
    }

    [Fact]
    public void The_941_puts_tips_on_line_5b_and_the_W3_agrees()
    {
        var checks = Year();
        var form = Form941.Build(2026, 1, checks, 0m, DepositSchedule.Monthly, null);
        Assert.Equal(1_880m + 300m, form.SocialSecurityWages);
        Assert.Equal(600m, form.SocialSecurityTips);
        Assert.Equal(74.40m, form.SocialSecurityTipsTax); // 12.4% of $600
        Assert.Equal(form.SocialSecurityTax + form.SocialSecurityTipsTax + form.MedicareTax + form.AdditionalMedicareTax, form.SocialSecurityAndMedicare);
        Assert.Equal(0m, form.FractionsOfCents);
        Assert.Empty(YearForms.Reconcile(YearForms.W3(2026, YearForms.W2s(2026, checks)), [form]));
    }

    [Fact]
    public void Uncollected_tax_on_tips_goes_on_941_line_9_and_W2_box_12_A_and_B()
    {
        var checks = Year();
        var ben = checks[1];
        checks[1] = ben with { SocialSecurity = ben.SocialSecurity - 10m, Medicare = ben.Medicare - 2.50m, UncollectedSocialSecurity = 10m, UncollectedMedicare = 2.50m };
        var before = Form941.Build(2026, 1, Year(), 0m, DepositSchedule.Monthly, null);
        var form = Form941.Build(2026, 1, checks, 0m, DepositSchedule.Monthly, null);
        Assert.Equal(-12.50m, form.TipsAdjustment);
        Assert.Equal(0m, form.FractionsOfCents);
        Assert.Equal(before.TotalTaxes - 12.50m, form.TotalTaxes); // what's left on the books to deposit

        var w2 = YearForms.W2s(2026, checks).Single(f => f.EmployeeId == Ben);
        Assert.Equal(["A", "B", "TP"], w2.Codes.Select(c => c.Code));
        Assert.Equal(10m, w2.Code("A"));
        Assert.Equal(2.50m, w2.Code("B"));
        Assert.Empty(YearForms.Reconcile(YearForms.W3(2026, YearForms.W2s(2026, checks)), [form]));

        var records = Efw2.Build(2026, Employer, [Person("123456788", w2, "101")]).Split("\r\n")[..^1];
        Assert.Equal(["RA", "RE", "RW", "RO", "RS", "RT", "RU", "RF"], records.Select(r => r[..2]));
        Assert.Equal(Cents(0m, 11), Field(records[3], 23, 33)); // the combined field, valid only through 2025
        Assert.Equal(Cents(10m, 11), Field(records[3], 155, 165));
        Assert.Equal(Cents(2.50m, 11), Field(records[3], 166, 176));
        Assert.Equal(Cents(10m, 15), Field(records[6], 205, 219));
        Assert.Equal(Cents(2.50m, 15), Field(records[6], 220, 234));
    }

    [Fact]
    public void The_940_counts_premiums_HSA_and_contributions_as_exempt_payments()
    {
        var form = Form940.Build(2026, Year(), 0m, 7_000m);
        Assert.Equal(2_900m + 385m, form.TotalPayments); // gross pay and the employer's contributions
        Assert.Equal(120m + 385m, form.ExemptPayments); // 4a: premiums and HSA ($120) and the employer's ($325); 4c: the match ($60)
        Assert.Equal(0m, form.OverWageBase);
        Assert.Equal(2_780m, form.TaxableWages);
        Assert.Contains(form.Warnings, w => w.Contains("4a", StringComparison.Ordinal));
        Assert.Contains(form.Warnings, w => w.Contains("4c", StringComparison.Ordinal));
    }

    [Fact]
    public void The_DOL4_gross_leaves_out_the_cafeteria_plan()
    {
        var form = FormDol4.Build(2026, 1, Year(), 2.64m, 0.06m);
        Assert.Equal(1_880m, form.Rows.Single(r => r.EmployeeId == Ana).Gross);
        Assert.Equal(900m, form.Rows.Single(r => r.EmployeeId == Ben).Gross); // tips included
    }

    // The W-2 file.

    private static readonly Efw2Employer Employer = new("12-3456789", "Peachtree Test Bakery LLC", new Efw2Address("12 Peach St", "Atlanta", "GA", "30303-1234"),
        "ab12cd34", "Pat Rivera", "(404) 555-0100", "Pat@Bakery.example", 'N', "1234567AB");

    private static Efw2Employee Person(string ssn, W2Form w2, string? tipCode = null) =>
        new(ssn, "Ana", "Diaz", new Efw2Address("1 Oak St", "Decatur", "GA", "30030"), w2, tipCode);

    private static string Field(string record, int start, int end) => record.Substring(start - 1, end - start + 1);

    private static string Cents(decimal amount, int width) => decimal.ToInt64(amount * 100m).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0');

    [Fact]
    public void The_W2_file_carries_box_7_12_and_13_and_the_RO_and_RU_records()
    {
        var forms = YearForms.W2s(2026, Year(), healthCoverage: true);
        var ana = forms.Single(f => f.EmployeeId == Ana);
        var ben = forms.Single(f => f.EmployeeId == Ben);
        var file = Efw2.Build(2026, Employer, [Person("123456789", ana), Person("123456788", ben, "101")]);
        var records = file.Split("\r\n")[..^1];
        Assert.All(records, r => Assert.Equal(Efw2.RecordLength, r.Length));
        Assert.Equal(["RA", "RE", "RW", "RO", "RS", "RW", "RO", "RS", "RT", "RU", "RF"], records.Select(r => r[..2]));

        var rw = records[2];
        Assert.Equal(Cents(120m, 11), Field(rw, 287, 297)); // D
        Assert.Equal(Cents(0m, 11), Field(rw, 298, 308)); // E
        Assert.Equal(Cents(65m, 11), Field(rw, 364, 374)); // W
        Assert.Equal(Cents(10m, 11), Field(rw, 441, 451)); // AA
        Assert.Equal(Cents(380m, 11), Field(rw, 463, 473)); // DD
        Assert.Equal("1", Field(rw, 488, 488));
        Assert.Equal("   ", Field(rw, 490, 492)); // no tips, no code

        var ro = records[3];
        Assert.Equal(new string(' ', 9), Field(ro, 3, 11));
        Assert.Equal(Cents(0m, 11), Field(ro, 12, 22));
        Assert.Equal(Cents(0m, 11), Field(ro, 23, 33));
        Assert.Equal(new string(' ', 11), Field(ro, 100, 110));
        Assert.Equal(Cents(0m, 11), Field(ro, 232, 242)); // TP
        Assert.Equal(Cents(45.50m, 11), Field(ro, 243, 253)); // TT
        Assert.Equal(new string(' ', 21), Field(ro, 254, 274));
        Assert.Equal(new string(' ', 11), Field(ro, 352, 362));
        Assert.Equal(new string(' ', 128), Field(ro, 385, 512));

        var benRw = records[5];
        Assert.Equal(Cents(300m, 11), Field(benRw, 210, 220)); // box 3
        Assert.Equal(Cents(600m, 11), Field(benRw, 254, 264)); // box 7
        Assert.Equal(Cents(900m, 11), Field(benRw, 232, 242)); // box 5
        Assert.Equal("0", Field(benRw, 488, 488));
        Assert.Equal("101", Field(benRw, 490, 492));
        Assert.Equal(Cents(600m, 11), Field(records[6], 232, 242)); // TP

        var rt = records[8];
        Assert.Equal(Cents(600m, 15), Field(rt, 100, 114));
        Assert.Equal(Cents(120m, 15), Field(rt, 145, 159));
        Assert.Equal(Cents(65m, 15), Field(rt, 250, 264));
        Assert.Equal(Cents(380m, 15), Field(rt, 295, 309));
        Assert.Equal(Cents(10m, 15), Field(rt, 370, 384));
        Assert.Equal(Cents(0m, 15), Field(rt, 385, 399));

        var ru = records[9];
        Assert.Equal("0000002", Field(ru, 3, 9));
        Assert.Equal(Cents(0m, 15), Field(ru, 10, 24));
        Assert.Equal(new string(' ', 15), Field(ru, 130, 144));
        Assert.Equal(Cents(600m, 15), Field(ru, 310, 324));
        Assert.Equal(Cents(45.50m, 15), Field(ru, 325, 339));
        Assert.Equal(new string(' ', 15), Field(ru, 340, 354));
        Assert.Equal(Cents(0m, 15), Field(ru, 475, 489));
        Assert.Equal(new string(' ', 23), Field(ru, 490, 512));
    }

    [Fact]
    public void Without_tips_or_overtime_there_is_no_RO_or_RU_and_tips_need_a_code()
    {
        var plain = new W2Form(Ana, 2026, 52_000m, 4_100m, 52_000m, 3_224m, 52_000m, 754m, 52_000m, 2_100m);
        var records = Efw2.Build(2026, Employer, [Person("123456789", plain)]).Split("\r\n")[..^1];
        Assert.Equal(["RA", "RE", "RW", "RS", "RT", "RF"], records.Select(r => r[..2]));
        var tipped = YearForms.W2s(2026, Year()).Single(f => f.EmployeeId == Ben);
        Assert.Equal("efw2.tip_occupation", Assert.Throws<DomainException>(() => Efw2.Build(2026, Employer, [Person("123456788", tipped)])).Code);
    }
}
