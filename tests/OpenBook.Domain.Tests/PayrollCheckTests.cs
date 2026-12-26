using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>Overtime by the day and for time approved late, and who South Carolina's withholding due dates come from (payroll you can check, 2026-12-26).</summary>
public sealed class PayrollCheckTests
{
    // Monday.
    private static readonly DateOnly Jan4 = new(2027, 1, 4);

    private static IEnumerable<WorkedTime> Days(DateOnly from, params decimal[] hours) => hours.Select((h, i) => new WorkedTime(from.AddDays(i), h));

    [Fact]
    public void Hours_over_8_in_a_day_are_overtime_once_where_the_state_counts_days()
    {
        // Four tens: 8 over the day limit, none over the week's 40.
        Assert.Equal((32m, 8m), Split(Days(Jan4, 10m, 10m, 10m, 10m), 8m));
        Assert.Equal((40m, 0m), Split(Days(Jan4, 10m, 10m, 10m, 10m), null));
        // Six nines: 6 by the day; the 48 left are 8 over the week.
        Assert.Equal((40m, 14m), Split(Days(Jan4, 9m, 9m, 9m, 9m, 9m, 9m), 8m));
        // Two entries on one day are one day's hours.
        Assert.Equal((8m, 2m), Split([new(Jan4, 6m), new(Jan4, 4m)], 8m));

        static (decimal, decimal) Split(IEnumerable<WorkedTime> time, decimal? daily)
        {
            var hours = Workweeks.Split(time, Jan4, Jan4.AddDays(6), DayOfWeek.Monday, daily);
            return (hours.Regular, hours.Overtime);
        }
    }

    [Fact]
    public void Late_days_are_paid_with_the_overtime_they_add_to_their_own_week()
    {
        // Four nines were paid as 36 hours; Friday's 9 were approved too late. They make that week 45: 4 regular and 5 overtime.
        var time = Days(Jan4, 9m, 9m, 9m, 9m, 9m).Concat(Days(Jan4.AddDays(7), 8m, 8m)).ToList();
        var next = Workweeks.Split(time, Jan4.AddDays(7), Jan4.AddDays(13), DayOfWeek.Monday, null, [Jan4.AddDays(4)]);
        Assert.Equal((20m, 5m), (next.Regular, next.Overtime));
        // Without the late day, the earlier week counts for nothing here.
        var without = Workweeks.Split(time, Jan4.AddDays(7), Jan4.AddDays(13), DayOfWeek.Monday);
        Assert.Equal((16m, 0m), (without.Regular, without.Overtime));
    }

    [Theory]
    [InlineData("AK", 40, false, true)]
    [InlineData("AK", 40, true, false)]
    [InlineData("NV", 17.99, false, true)]
    [InlineData("NV", 18, false, false)]
    [InlineData("GA", 10, false, false)]
    public void Alaska_and_lower_paid_Nevada_employees_have_daily_overtime(string state, double rate, bool agreed, bool daily)
    {
        var employee = Employee.Create(new EmployeeDetails("Dana", "Reyes", null, new DateOnly(2025, 1, 1), null, PayType.Hourly, (decimal)rate, PayFrequency.Weekly, WorkState: state,
            NoDailyOvertime: agreed));
        Assert.Equal(daily ? 8m : null, DailyOvertime.After(employee, Jan4));
    }

    [Fact]
    public void South_Carolina_follows_the_federal_schedule_only_for_a_business_based_there()
    {
        var sc = PayrollStates.IncomeTax.Single(s => s.Code == "SC");
        var here = PayrollStates.PayerFor(sc, null, DepositSchedule.Semiweekly, "SC");
        Assert.Equal(PayrollStates.PayerFor(sc, null, DepositSchedule.Semiweekly), here);
        Assert.NotEqual(StatePayer.Monthly, here);
        Assert.Equal(StatePayer.Monthly, PayrollStates.PayerFor(sc, null, DepositSchedule.Semiweekly, "GA"));
        Assert.Equal(StatePayer.Quarterly, PayrollStates.PayerFor(sc, StatePayer.Quarterly, DepositSchedule.Semiweekly, "GA"));
    }
}
