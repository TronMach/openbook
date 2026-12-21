using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>Changes of pay from a date (L10, "still to do in P1 + P2"): the old rate stays for paychecks before it.</summary>
public class PayrollRateChangeTests
{
    private static Employee Hire(PayType type = PayType.Hourly, decimal rate = 20m) =>
        Employee.Create(new EmployeeDetails("Lee", "Park", null, new DateOnly(2026, 1, 5), null, type, rate, PayFrequency.Weekly));

    [Fact]
    public void A_raise_keeps_the_old_rate_before_its_date()
    {
        var lee = Hire();
        lee.ChangeRate(new DateOnly(2026, 7, 1), 22m);
        lee.ChangeRate(new DateOnly(2027, 1, 1), 23.5m);
        Assert.Equal(23.5m, lee.Rate);
        Assert.Equal(20m, lee.RateOn(new DateOnly(2026, 6, 30)));
        Assert.Equal(22m, lee.RateOn(new DateOnly(2026, 7, 1)));
        Assert.Equal(22m, lee.HourlyRateOn(new DateOnly(2026, 12, 31)));
        Assert.Equal(23.5m, lee.RateOn(new DateOnly(2027, 3, 1)));
        Assert.Equal(new DateOnly(2026, 7, 1), lee.RateChangeInside(new DateOnly(2026, 6, 28), new DateOnly(2026, 7, 4))!.EffectiveFrom);
        Assert.Null(lee.RateChangeInside(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 7))); // starts on the period's first day

        Assert.Throws<DomainException>(() => lee.ChangeRate(new DateOnly(2026, 12, 1), 30m)); // before the latest change
        Assert.Throws<DomainException>(() => lee.ChangeRate(new DateOnly(2026, 1, 5), 30m)); // the hire date
        Assert.Throws<DomainException>(() => lee.ChangeRate(new DateOnly(2027, 6, 1), 23.5m)); // the same rate
        lee.UndoLastRateChange();
        Assert.Equal(22m, lee.Rate);
        Assert.Single(lee.RateChanges);
    }

    [Fact]
    public void A_salary_uses_the_rate_on_the_periods_last_day()
    {
        var kim = Hire(PayType.Salary, 52_000m);
        kim.ChangeRate(new DateOnly(2026, 7, 1), 57_200m);
        Assert.Equal(1_000m, kim.SalaryPerPeriodOn(new DateOnly(2026, 6, 26)));
        Assert.Equal(1_100m, kim.SalaryFor(new DateOnly(2026, 6, 29), new DateOnly(2026, 7, 5)));
        Assert.Equal(1_000m, kim.SalaryFor(new DateOnly(2026, 6, 22), new DateOnly(2026, 6, 28)));

        // Changing between hourly and salary drops the old rates, which meant something else.
        kim.Update(new EmployeeDetails("Kim", "Park", null, new DateOnly(2026, 1, 5), null, PayType.Hourly, 30m, PayFrequency.Weekly));
        Assert.Empty(kim.RateChanges);
        Assert.Equal(30m, kim.RateOn(new DateOnly(2026, 2, 1)));
    }
}
