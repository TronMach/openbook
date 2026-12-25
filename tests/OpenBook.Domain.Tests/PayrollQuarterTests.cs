using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll's quarterly side (L10 P4a): legal holidays, deposit due dates checked against the examples in Pub 15 (2027)
/// section 11 and Notice 931, FUTA's $500 rule, and the 941, G-7 and DOL-4 figures.
/// </summary>
public class PayrollQuarterTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void The_2027_legal_holidays_are_the_ones_Pub_15_lists()
    {
        // Pub 15 (2027), section 11, "Legal holiday".
        Assert.Equal(
            [D(2027, 1, 1), D(2027, 1, 18), D(2027, 2, 15), D(2027, 4, 16), D(2027, 5, 31), D(2027, 6, 18), D(2027, 7, 5), D(2027, 9, 6), D(2027, 10, 11),
                D(2027, 11, 11), D(2027, 11, 25), D(2027, 12, 24), D(2027, 12, 31)],
            PayrollCalendar.Holidays(2027, HolidayCalendar.DistrictOfColumbia).Select(h => h.Date));
    }

    [Fact]
    public void Inauguration_Day_counts_in_the_District_and_Georgia_keeps_fewer_holidays()
    {
        // January 20, 2029 is a Saturday: not kept. 2033: a Thursday.
        Assert.DoesNotContain(PayrollCalendar.Holidays(2029, HolidayCalendar.DistrictOfColumbia), h => h.Name == "Inauguration Day");
        Assert.Contains(PayrollCalendar.Holidays(2033, HolidayCalendar.DistrictOfColumbia), h => h.Date == D(2033, 1, 20));
        var georgia = PayrollCalendar.Holidays(2027, HolidayCalendar.Georgia).Select(h => h.Date).ToList();
        Assert.DoesNotContain(D(2027, 4, 16), georgia);
        Assert.DoesNotContain(D(2027, 10, 11), georgia);
        Assert.Contains(D(2027, 7, 5), georgia);
    }

    [Fact]
    public void Due_dates_move_past_weekends_and_holidays()
    {
        Assert.Equal(D(2027, 1, 19), PayrollCalendar.OnOrAfter(D(2027, 1, 18), HolidayCalendar.DistrictOfColumbia));
        Assert.Equal(D(2027, 4, 30), PayrollCalendar.QuarterReturnDue(2027, 1, HolidayCalendar.DistrictOfColumbia)); // a Friday
        Assert.Equal(D(2027, 2, 1), PayrollCalendar.QuarterReturnDue(2026, 4, HolidayCalendar.DistrictOfColumbia)); // January 31, 2027 is a Sunday
        Assert.Equal(D(2027, 8, 2), PayrollCalendar.QuarterReturnDue(2027, 2, HolidayCalendar.Georgia)); // July 31, 2027 is a Saturday
    }

    [Fact]
    public void A_semiweekly_period_across_a_quarter_end_is_two_deposits_due_the_same_day()
    {
        // Pub 15: pay dates Wednesday, September 29, 2027 and Friday, October 1, 2027: two deposits, both due Wednesday, October 6.
        var plan = Deposits.Federal([new Liability(D(2027, 9, 29), 3_000m), new Liability(D(2027, 10, 1), 4_000m)], DepositSchedule.Semiweekly);
        Assert.Equal(2, plan.Deposits.Count);
        Assert.All(plan.Deposits, d => Assert.Equal(D(2027, 10, 6), d.Due));
        Assert.Equal([3_000m, 4_000m], plan.Deposits.Select(d => d.Amount));
    }

    [Fact]
    public void A_Friday_payday_is_due_the_next_Wednesday_and_a_Monday_holiday_adds_a_day()
    {
        // Pub 15: Green, Inc.'s April 30, 2027 (Friday) payday is due May 5, 2027 (Wednesday).
        Assert.Equal(D(2027, 5, 5), Deposits.Federal([new Liability(D(2027, 4, 30), 10_000m)], DepositSchedule.Semiweekly).Deposits.Single().Due);
        // Friday, May 28, 2027, then Memorial Day: due Thursday, June 3.
        Assert.Equal(D(2027, 6, 3), Deposits.Federal([new Liability(D(2027, 5, 28), 10_000m)], DepositSchedule.Semiweekly).Deposits.Single().Due);
        // A Tuesday payday is due the Friday.
        Assert.Equal(D(2027, 3, 12), Deposits.Federal([new Liability(D(2027, 3, 9), 10_000m)], DepositSchedule.Semiweekly).Deposits.Single().Due);
    }

    [Fact]
    public void A_monthly_depositor_deposits_by_the_15th_and_a_month_without_pay_owes_nothing()
    {
        // Pub 15: Spruce Co. pays each Friday in February and nothing in March: February's taxes by March 15.
        var fridays = Enumerable.Range(0, 4).Select(i => new Liability(D(2027, 2, 5 + 7 * i), 1_000m));
        var plan = Deposits.Federal(fridays, DepositSchedule.Monthly);
        var deposit = Assert.Single(plan.Deposits);
        Assert.Equal((D(2027, 3, 15), 4_000m, DepositKind.Monthly), (deposit.Due, deposit.Amount, deposit.Kind));
        // August 15, 2027 is a Sunday.
        Assert.Equal(D(2027, 8, 16), Deposits.Federal([new Liability(D(2027, 7, 30), 500m)], DepositSchedule.Monthly).Deposits.Single().Due);
    }

    [Fact]
    public void A_hundred_thousand_dollar_day_is_due_the_next_business_day_and_makes_a_monthly_depositor_semiweekly()
    {
        // Pub 15: Elm, Inc. pays $40,000 of tax on Wednesday, May 5, 2027 and $60,000 on Friday, May 7: the $100,000 is due Monday, May 10,
        // and it's a semiweekly depositor from May 8.
        var plan = Deposits.Federal(
            [new Liability(D(2027, 5, 5), 40_000m), new Liability(D(2027, 5, 7), 60_000m), new Liability(D(2027, 5, 14), 5_000m)], DepositSchedule.Monthly);
        Assert.Equal((D(2027, 5, 10), 100_000m, DepositKind.NextDay), (plan.Deposits[0].Due, plan.Deposits[0].Amount, plan.Deposits[0].Kind));
        Assert.Equal((D(2027, 5, 19), 5_000m, DepositKind.Semiweekly), (plan.Deposits[1].Due, plan.Deposits[1].Amount, plan.Deposits[1].Kind));
        Assert.Contains(plan.Warnings, w => w.Contains("semiweekly depositor", StringComparison.Ordinal));
    }

    [Fact]
    public void After_a_hundred_thousand_dollar_day_the_accumulating_starts_again()
    {
        // Pub 15: Fir Co. (semiweekly) accumulates $110,000 on a Monday, due Tuesday; $30,000 on the Tuesday is due Friday.
        var plan = Deposits.Federal([new Liability(D(2027, 3, 8), 110_000m), new Liability(D(2027, 3, 9), 30_000m)], DepositSchedule.Semiweekly);
        Assert.Equal([(D(2027, 3, 9), 110_000m), (D(2027, 3, 12), 30_000m)], plan.Deposits.Select(d => (d.Due, d.Amount)));
        // Pub 15: $95,000 on a Tuesday and $10,000 on the Wednesday are two periods, no next-day deposit.
        plan = Deposits.Federal([new Liability(D(2027, 3, 9), 95_000m), new Liability(D(2027, 3, 10), 10_000m)], DepositSchedule.Semiweekly);
        Assert.Equal([(D(2027, 3, 12), 95_000m), (D(2027, 3, 17), 10_000m)], plan.Deposits.Select(d => (d.Due, d.Amount)));
    }

    [Fact]
    public void Taxes_paid_with_the_return_are_due_with_the_941_and_over_2500_is_warned()
    {
        var plan = Deposits.Federal([new Liability(D(2027, 1, 15), 800m), new Liability(D(2027, 2, 15), 800m)], DepositSchedule.WithReturn);
        Assert.Equal((D(2027, 4, 30), 1_600m), (plan.Deposits.Single().Due, plan.Deposits.Single().Amount));
        Assert.Empty(plan.Warnings);
        plan = Deposits.Federal([new Liability(D(2027, 1, 15), 2_000m), new Liability(D(2027, 2, 15), 800m)], DepositSchedule.WithReturn);
        Assert.Single(plan.Warnings);
    }

    [Fact]
    public void FUTA_is_deposited_once_the_year_passes_500_dollars()
    {
        var plan = Deposits.Futa([new Liability(D(2027, 2, 1), 300m), new Liability(D(2027, 5, 1), 300m), new Liability(D(2027, 8, 1), 100m), new Liability(D(2027, 11, 1), 50m)]);
        // Q1 $300 is carried; with Q2 it's $600, due July 31 (a Saturday in 2027, so August 2); Q3 and Q4 together $150, due by January 31.
        Assert.Equal([(D(2027, 8, 2), 600m, false), (D(2028, 1, 31), 150m, false)], plan.Deposits.Select(d => (d.Due, d.Amount, d.Carried)));
        // Partway through a year, what's carried shows as due with the fourth quarter's.
        plan = Deposits.Futa([new Liability(D(2027, 2, 1), 300m)]);
        Assert.Equal((D(2028, 1, 31), 300m, true), (plan.Deposits.Single().Due, plan.Deposits.Single().Amount, plan.Deposits.Single().Carried));
    }

    [Fact]
    public void Georgia_withholding_follows_its_payer_type()
    {
        Assert.Equal(D(2027, 2, 15), Deposits.Georgia([new Liability(D(2027, 1, 29), 400m)], GeorgiaPayer.Monthly).Deposits.Single().Due);
        // A Friday payday by the next Wednesday; a Tuesday by the Friday.
        Assert.Equal(D(2027, 2, 3), Deposits.Georgia([new Liability(D(2027, 1, 29), 400m)], GeorgiaPayer.Semiweekly).Deposits.Single().Due);
        Assert.Equal(D(2027, 3, 12), Deposits.Georgia([new Liability(D(2027, 3, 9), 400m)], GeorgiaPayer.Semiweekly).Deposits.Single().Due);
        Assert.Equal(D(2027, 4, 30), Deposits.Georgia([new Liability(D(2027, 1, 29), 400m), new Liability(D(2027, 3, 26), 400m)], GeorgiaPayer.Quarterly).Deposits.Single().Due);
        var big = Deposits.Georgia([new Liability(D(2027, 1, 29), 100_000.01m)], GeorgiaPayer.Monthly).Deposits.Single();
        Assert.Equal((D(2027, 2, 1), DepositKind.NextDay), (big.Due, big.Kind));
    }

    [Fact]
    public void Georgia_unemployment_is_due_with_the_quarters_DOL_4()
    {
        var plan = Deposits.Unemployment([new Liability(D(2027, 4, 2), 30m), new Liability(D(2027, 6, 25), 20m)]);
        Assert.Equal((D(2027, 8, 2), 50m), (plan.Deposits.Single().Due, plan.Deposits.Single().Amount));
    }

    private static QuarterCheck Check(Guid employee, DateOnly payDate, decimal gross, decimal fit, decimal ga = 0m, decimal ssWages = -1m, decimal addWages = 0m, bool history = false)
    {
        ssWages = ssWages < 0m ? gross : ssWages;
        var ss = decimal.Round(ssWages * 0.062m, 2, MidpointRounding.AwayFromZero);
        var med = decimal.Round(gross * 0.0145m, 2, MidpointRounding.AwayFromZero);
        var add = decimal.Round(addWages * 0.009m, 2, MidpointRounding.AwayFromZero);
        var suta = Math.Min(gross, 9_500m);
        return new QuarterCheck(employee, payDate, payDate.AddDays(-13), payDate, history, true, gross, gross, fit, ssWages, gross, addWages, ss, med, add, ss, med,
            ga, suta, decimal.Round(suta * 0.027m, 2, MidpointRounding.AwayFromZero), decimal.Round(suta * 0.0006m, 2, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public void The_941_adds_up_the_quarters_paychecks_line_by_line()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        // Six biweekly paydays of $1,234.57 (A) and $2,000.03 (B): rounding check by check makes line 7.
        var checks = Enumerable.Range(0, 6).SelectMany(i => new[]
        {
            Check(a, D(2027, 1, 8).AddDays(14 * i), 1_234.57m, 90m, 40m),
            Check(b, D(2027, 1, 8).AddDays(14 * i), 2_000.03m, 180m, 75m),
        }).ToList();
        var form = Form941.Build(2027, 1, checks, 0m, DepositSchedule.Monthly, null);
        Assert.Equal(2, form.Employees); // the March 19 payday's period, March 6 to 19, includes March 12
        Assert.Equal(6 * 3_234.60m, form.Wages);
        Assert.Equal(6 * 270m, form.FederalIncomeTax);
        Assert.Equal(form.Wages, form.SocialSecurityWages);
        Assert.Equal(decimal.Round(form.Wages * 0.124m, 2), form.SocialSecurityTax);
        Assert.Equal(decimal.Round(form.Wages * 0.029m, 2), form.MedicareTax);
        Assert.Equal(form.SocialSecurityTax + form.MedicareTax, form.SocialSecurityAndMedicare);
        var withheld = checks.Sum(c => c.SocialSecurity + c.Medicare);
        Assert.Equal(withheld - (form.SocialSecurityAndMedicare - decimal.Round(form.Wages * 0.062m, 2) - decimal.Round(form.Wages * 0.0145m, 2)), form.FractionsOfCents);
        Assert.Equal(form.TaxesBeforeAdjustments + form.FractionsOfCents, form.TotalTaxes);
        Assert.Equal(Form941Schedule.Monthly, form.Schedule);
        Assert.Equal(form.TotalTaxes, form.MonthLiability.Sum());
        Assert.Equal(form.TotalTaxes, form.BalanceDue);
        Assert.Contains(form.Warnings, w => w.Contains("short", StringComparison.Ordinal));
    }

    [Fact]
    public void Line_1_counts_who_was_paid_for_the_period_that_includes_the_12th()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var checks = new List<QuarterCheck>
        {
            Check(a, D(2027, 3, 19), 1_000m, 50m), // period March 6–19
            Check(b, D(2027, 3, 5), 1_000m, 50m), // period February 20–March 5: not the 12th
        };
        Assert.Equal(1, Form941.Build(2027, 1, checks, 0m, DepositSchedule.Monthly, null).Employees);
    }

    [Fact]
    public void Schedule_B_and_the_months_add_up_to_line_12_with_the_rounding_on_the_last_payday()
    {
        var a = Guid.NewGuid();
        var checks = Enumerable.Range(0, 13).Select(i => Check(a, D(2027, 1, 1).AddDays(7 * i), 1_111.11m, 101m)).ToList();
        var form = Form941.Build(2027, 1, checks, 10_000m, DepositSchedule.Semiweekly, 60_000m);
        Assert.Equal(Form941Schedule.Semiweekly, form.Schedule);
        Assert.Equal(13, form.DayLiability.Count);
        Assert.Equal(form.TotalTaxes, form.DayLiability.Sum(d => d.Amount));
        Assert.Equal(form.TotalTaxes - checks.Sum(c => c.Liability941), form.RoundingOnLastDay);
        Assert.Equal(10_000m, form.Deposits);
    }

    [Fact]
    public void A_small_quarter_needs_no_liability_record()
    {
        var a = Guid.NewGuid();
        var form = Form941.Build(2027, 2, [Check(a, D(2027, 5, 7), 1_500m, 100m)], 0m, DepositSchedule.Monthly, null);
        Assert.Equal(Form941Schedule.UnderLimit, form.Schedule);
        // A big quarter after a small one may still pay with the return (line 12 of the quarter before was under $2,500).
        var big = Enumerable.Range(0, 6).Select(i => Check(a, D(2027, 4, 2).AddDays(14 * i), 3_000m, 300m)).ToList();
        Assert.Equal(Form941Schedule.UnderLimit, Form941.Build(2027, 2, big, 0m, DepositSchedule.Monthly, 1_000m).Schedule);
        Assert.Equal(Form941Schedule.Monthly, Form941.Build(2027, 2, big, 0m, DepositSchedule.Monthly, 9_000m).Schedule);
    }

    [Fact]
    public void Additional_Medicare_wages_are_the_part_over_200000_in_the_year()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var over = QuarterForms.AdditionalMedicareWages(
            [(ids[0], a, 2027, 150_000m), (ids[1], b, 2027, 150_000m), (ids[2], a, 2027, 75_000m), (ids[3], a, 2027, 10_000m), (ids[4], a, 2028, 210_000m)], 200_000m);
        Assert.Equal([0m, 0m, 25_000m, 10_000m, 10_000m], ids.Select(i => over[i]));
    }

    [Fact]
    public void The_G_7_and_DOL_4_add_up_Georgias_figures()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var checks = new List<QuarterCheck>
        {
            Check(a, D(2027, 1, 15), 6_000m, 0m, 250m),
            Check(a, D(2027, 2, 12), 6_000m, 0m, 250m),
            Check(b, D(2027, 2, 12), 1_000m, 0m, 20m),
        };
        var g7 = FormG7.Build(2027, 1, checks, [(D(2027, 1, 31), 250m)], GeorgiaPayer.Monthly);
        Assert.Equal([250m, 270m, 0m], g7.Withheld);
        Assert.Equal([250m, 0m, 0m], g7.Paid);
        Assert.Equal(270m, g7.BalanceDue);

        // A's second check: $3,500 left under the $9,500 base (this test's checks cap each one, so type it in).
        checks[1] = checks[1] with { GeorgiaSutaWages = 3_500m };
        var dol4 = FormDol4.Build(2027, 1, checks, 2.7m, 0.06m);
        Assert.Equal(13_000m, dol4.Gross);
        Assert.Equal(10_500m, dol4.Taxable);
        Assert.Equal(2_500m, dol4.Excess);
        Assert.Equal(283.50m, dol4.Contributions);
        Assert.Equal(6.30m, dol4.Assessment);
        // Paid for the period including January 12 and February 12; nobody in March.
        Assert.Equal([1, 2, 0], dol4.Workers);
    }

    [Fact]
    public void The_rate_paychecks_used_is_the_one_that_gives_each_ones_tax()
    {
        static (decimal, decimal) At(decimal wages, decimal rate) => (wages, decimal.Round(wages * rate / 100m, 2, MidpointRounding.AwayFromZero));
        foreach (var rate in new[] { 2.64m, 0.04m, 1.235m, 3.1234m, 0m })
            Assert.Equal(rate, QuarterForms.RateUsed([At(1_237.41m, rate), At(983.07m, rate), At(7_279.52m, rate), At(9_500m, rate)]));
        // Typed over on one paycheck, two rates, or no taxable wages: no one rate.
        Assert.Null(QuarterForms.RateUsed([At(1_000m, 2.64m), (1_000m, 25m)]));
        Assert.Null(QuarterForms.RateUsed([At(1_000m, 2.64m), At(1_000m, 4m)]));
        Assert.Null(QuarterForms.RateUsed([(0m, 5m)]));
        Assert.Null(QuarterForms.RateUsed([]));
    }

    [Fact]
    public void A_100000_day_makes_later_quarters_semiweekly_through_the_next_year()
    {
        bool Since(DateOnly quarter) => Deposits.SemiweeklySince100000Day([new Liability(D(2026, 2, 6), 150_000m)], DepositSchedule.Monthly, quarter);
        Assert.Equal([false, true, true, false], new[] { D(2026, 1, 1), D(2026, 4, 1), D(2027, 10, 1), D(2028, 1, 1) }.Select(Since));
    }

    [Fact]
    public void Line_16_needs_the_liability_at_100000_even_after_a_quarter_under_2500()
    {
        // Form 941 (Rev. March 2026), line 16's first box.
        var a = Guid.NewGuid();
        Form941 With(decimal each) => Form941.Build(2027, 2, [Check(a, D(2027, 4, 9), 60_000m, each), Check(a, D(2027, 5, 7), 60_000m, each), Check(a, D(2027, 6, 4), 60_000m, each)],
            0m, DepositSchedule.Monthly, 2_000m);
        Assert.Equal(Form941Schedule.UnderLimit, With(1_000m).Schedule);
        Assert.True(With(30_000m).TotalTaxes >= 100_000m);
        Assert.Equal(Form941Schedule.Monthly, With(30_000m).Schedule);
    }

    [Fact]
    public void A_payment_is_for_one_quarter_in_cents()
    {
        Assert.Throws<DomainException>(() => PayrollPayment.Validate(PayrollAgency.Irs941, D(2027, 3, 31), D(2027, 4, 1), 10m));
        Assert.Throws<DomainException>(() => PayrollPayment.Validate(PayrollAgency.Irs941, D(2027, 3, 1), D(2027, 3, 31), 10.001m));
        Assert.Throws<DomainException>(() => PayrollPayment.Validate(PayrollAgency.Irs941, D(2027, 3, 1), D(2027, 3, 31), 0m));
        PayrollPayment.Validate(PayrollAgency.Irs941, D(2027, 3, 1), D(2027, 3, 31), 10.01m);
        // Carried FUTA is for several quarters of one year.
        PayrollPayment.Validate(PayrollAgency.Irs940, D(2027, 1, 8), D(2027, 12, 31), 84m);
        Assert.Throws<DomainException>(() => PayrollPayment.Validate(PayrollAgency.Irs940, D(2026, 12, 31), D(2027, 1, 8), 84m));
    }
}
