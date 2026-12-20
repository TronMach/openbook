using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Projects;

namespace OpenBook.Domain.Tests;

/// <summary>Pay runs' pure parts (L10 P3): overtime by the FLSA workweek, pay periods by schedule, a salary's share for part of a period.</summary>
public class PayRunTests
{
    // Monday.
    private static readonly DateOnly Jan4 = new(2027, 1, 4);

    private static IEnumerable<WorkedTime> Days(DateOnly from, params decimal[] hours) => hours.Select((h, i) => new WorkedTime(from.AddDays(i), h));

    [Fact]
    public void Overtime_is_counted_week_by_week()
    {
        var time = Days(Jan4, 9m, 9m, 9m, 9m, 9m, 0m, 0m, 7m, 7m, 7m, 7m, 7m);
        var hours = Workweeks.Split(time, Jan4, Jan4.AddDays(13), DayOfWeek.Monday);
        Assert.Equal((75m, 5m), (hours.Regular, hours.Overtime));
        Assert.Equal([(Jan4, 45m, 5m), (Jan4.AddDays(7), 35m, 0m)], hours.Weeks);
    }

    [Fact]
    public void A_workweek_starting_before_the_period_counts_its_earlier_days_first()
    {
        // Monday to Friday paid on the last period (40 hours), Saturday and Sunday on this one.
        var time = Days(new DateOnly(2027, 1, 11), 8m, 8m, 8m, 8m, 8m, 5m, 3m);
        var hours = Workweeks.Split(time, new DateOnly(2027, 1, 16), new DateOnly(2027, 1, 31), DayOfWeek.Monday);
        Assert.Equal((0m, 8m), (hours.Regular, hours.Overtime));

        // 30 hours before the period: the first 10 after are regular, the rest overtime.
        time = Days(new DateOnly(2027, 1, 11), 6m, 6m, 6m, 6m, 6m, 12m, 3m);
        hours = Workweeks.Split(time, new DateOnly(2027, 1, 16), new DateOnly(2027, 1, 31), DayOfWeek.Monday);
        Assert.Equal((10m, 5m), (hours.Regular, hours.Overtime));
    }

    [Fact]
    public void The_workweek_start_decides_which_days_go_together()
    {
        // Wednesday to the next Tuesday, 8 hours a day: from Monday that's weeks of 40 and 16; from Wednesday one week of 56.
        var time = Days(Jan4.AddDays(2), 8m, 8m, 8m, 8m, 8m, 8m, 8m).ToList();
        var period = (Jan4, Jan4.AddDays(13));
        var monday = Workweeks.Split(time, period.Item1, period.Item2, DayOfWeek.Monday);
        Assert.Equal((56m, 0m), (monday.Regular, monday.Overtime));
        var wednesday = Workweeks.Split(time, period.Item1, period.Item2, DayOfWeek.Wednesday);
        Assert.Equal((40m, 16m), (wednesday.Regular, wednesday.Overtime));
        Assert.Equal(Jan4.AddDays(-5), Workweeks.StartOf(Jan4, DayOfWeek.Wednesday));
        Assert.Equal(Jan4, Workweeks.StartOf(Jan4, DayOfWeek.Monday));
        Assert.Equal(Jan4.AddDays(-1), Workweeks.StartOf(Jan4, DayOfWeek.Sunday));
    }

    [Fact]
    public void Time_after_the_period_is_left_for_the_next()
    {
        var hours = Workweeks.Split(Days(Jan4, 10m, 10m, 10m, 10m, 10m), Jan4, Jan4.AddDays(2), DayOfWeek.Monday);
        Assert.Equal((30m, 0m), (hours.Regular, hours.Overtime));
    }

    [Theory]
    [InlineData(PayFrequency.Weekly, "2027-01-06", "2027-01-04", "2027-01-10")]
    [InlineData(PayFrequency.Biweekly, "2027-01-06", "2027-01-04", "2027-01-17")]
    [InlineData(PayFrequency.Semimonthly, "2027-02-20", "2027-02-16", "2027-02-28")]
    [InlineData(PayFrequency.Semimonthly, "2027-02-02", "2027-02-01", "2027-02-15")]
    [InlineData(PayFrequency.Monthly, "2028-02-20", "2028-02-01", "2028-02-29")]
    public void A_schedules_period_holds_the_day(PayFrequency frequency, string day, string start, string end) =>
        Assert.Equal((DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture)), PayPeriods.Holding(frequency, DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void The_next_period_follows_the_last()
    {
        Assert.Equal((new DateOnly(2027, 2, 16), new DateOnly(2027, 2, 28)), PayPeriods.After(PayFrequency.Semimonthly, new DateOnly(2027, 2, 15)));
        Assert.Equal((new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15)), PayPeriods.After(PayFrequency.Semimonthly, new DateOnly(2027, 2, 28)));
        Assert.Equal((new DateOnly(2027, 1, 18), new DateOnly(2027, 1, 31)), PayPeriods.After(PayFrequency.Biweekly, new DateOnly(2027, 1, 17)));
        Assert.Equal((new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28)), PayPeriods.After(PayFrequency.Monthly, new DateOnly(2027, 1, 31)));
    }

    [Fact]
    public void A_salary_is_shared_by_the_weekdays_employed()
    {
        static Employee Salaried(DateOnly hired, DateOnly? left = null) =>
            Employee.Create(new EmployeeDetails("Pat", "Lee", null, hired, left, PayType.Salary, 52_000m, PayFrequency.Biweekly));
        var (start, end) = (Jan4, Jan4.AddDays(13));
        Assert.Equal(2000m, Salaried(new DateOnly(2020, 1, 1)).SalaryFor(start, end));
        Assert.Equal(1600m, Salaried(Jan4.AddDays(2)).SalaryFor(start, end));
        Assert.Equal(1400m, Salaried(new DateOnly(2020, 1, 1), Jan4.AddDays(8)).SalaryFor(start, end));
        // Hired on a Saturday: the same as hired on the Monday after.
        Assert.Equal(1000m, Salaried(Jan4.AddDays(5)).SalaryFor(start, end));
        Assert.Equal(0m, Salaried(Jan4.AddDays(14)).SalaryFor(start, end));
        Assert.Equal(0m, Salaried(new DateOnly(2020, 1, 1), Jan4.AddDays(-1)).SalaryFor(start, end));
        // Monthly: $4,333.33 for January 2027's 21 weekdays; hired Monday the 25th, 5 of them, to the cent.
        var monthly = Employee.Create(new EmployeeDetails("Pat", "Lee", null, new DateOnly(2027, 1, 25), null, PayType.Salary, 52_000m, PayFrequency.Monthly));
        Assert.Equal(1031.75m, monthly.SalaryFor(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)));
    }

    [Fact]
    public void A_pay_run_checks_its_dates_and_changes_only_while_a_draft()
    {
        var now = DateTimeOffset.UnixEpoch;
        Assert.Equal("payrun.period", Assert.Throws<DomainException>(() => PayRun.Create(PayFrequency.Weekly, Jan4, Jan4.AddDays(-1), Jan4, null, now, "me")).Code);
        Assert.Equal("payrun.period_long", Assert.Throws<DomainException>(() => PayRun.Create(PayFrequency.Weekly, Jan4, Jan4.AddDays(40), Jan4.AddDays(40), null, now, "me")).Code);
        Assert.Equal("payrun.pay_date", Assert.Throws<DomainException>(() => PayRun.Create(PayFrequency.Weekly, Jan4, Jan4.AddDays(6), Jan4.AddDays(-1), null, now, "me")).Code);
        var run = PayRun.Create(PayFrequency.Weekly, Jan4, Jan4.AddDays(6), Jan4.AddDays(8), null, now, "me");
        run.Approve(Guid.NewGuid(), now, "me");
        Assert.Equal("payrun.not_draft", Assert.Throws<DomainException>(() => run.Discard()).Code);
    }

    [Fact]
    public void A_paid_time_sheet_cant_be_returned_until_its_paycheck_is_voided()
    {
        var now = DateTimeOffset.UnixEpoch;
        var sheet = TimeSheet.Submit(Guid.NewGuid(), Jan4, 40m, now, "me");
        Assert.Equal("timesheet.not_approved", Assert.Throws<DomainException>(sheet.MarkPaid).Code);
        sheet.Approve(now, "boss", null);
        sheet.MarkPaid();
        Assert.Equal("timesheet.paid", Assert.Throws<DomainException>(() => sheet.Return(now, "boss", "Fix Friday")).Code);
        sheet.ClearPaid();
        sheet.Return(now, "boss", "Fix Friday");
        Assert.Equal(TimeSheetStatus.Returned, sheet.Status);
    }
}
