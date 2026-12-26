using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>Time off (2026-12-26): what policies allow, and a balance worked out from its start, paychecks, corrections and new years.</summary>
public class TimeOffTests
{
    private static readonly Guid Employee = Guid.CreateVersion7();
    private static readonly DateOnly Hired = new(2025, 11, 3);

    private static TimeOffPolicy Sick(decimal per = 40m, decimal? yearly = 40m, decimal? carry = null, decimal? most = null, int wait = 90) =>
        TimeOffPolicy.Create(new TimeOffPolicyCommand("Sick leave", TimeOffKind.Sick, TimeOffEarning.HoursWorked, per, null, yearly, carry, most, wait));

    private static TimeOffPolicy Yearly(decimal hours, decimal? carry = null, decimal? most = null) =>
        TimeOffPolicy.Create(new TimeOffPolicyCommand("Vacation", TimeOffKind.Vacation, TimeOffEarning.YearStart, null, hours, null, carry, most));

    private static TimeOffBalance Balance(TimeOffPolicy policy, DateOnly starts, decimal opening, DateOnly asOf, IEnumerable<TimeOffPay>? pays = null, IEnumerable<TimeOffEntry>? entries = null) =>
        TimeOffMath.Balance(policy, EmployeeTimeOff.Create(Employee, policy, starts, opening), Hired, entries ?? [], pays ?? [], asOf);

    private static TimeOffPay Pay(DateOnly date, int number, decimal earned, decimal used = 0m) => new(Guid.CreateVersion7(), date, number, earned, used);

    [Fact]
    public void A_balance_adds_what_was_earned_and_takes_what_was_used()
    {
        var balance = Balance(Sick(), new DateOnly(2026, 1, 1), 4m, new DateOnly(2026, 3, 1),
            [Pay(new DateOnly(2026, 1, 9), 1, 1m), Pay(new DateOnly(2026, 1, 16), 2, 0.8m, 8m), Pay(new DateOnly(2026, 3, 6), 3, 1m), Pay(new DateOnly(2025, 12, 31), 9, 1m)]);
        Assert.Equal(-2.2m, balance.Hours); // 4 + 1 - 8 + 0.8: the ones before the start and after the day don't count
        Assert.Equal(1.8m, balance.EarnedThisYear);
        Assert.Equal(8m, balance.UsedThisYear);
        Assert.Equal(new DateOnly(2026, 2, 1), balance.UsableFrom);
        Assert.Equal([4m, 5m, -3m, -2.2m], balance.Lines.Select(l => l.Balance));
    }

    [Fact]
    public void A_new_year_drops_hours_over_the_carryover_limit_and_gives_the_years()
    {
        var policy = Yearly(80m, carry: 16m, most: 90m);
        var pays = new[] { Pay(new DateOnly(2026, 6, 5), 4, 0m, 40m) };
        Assert.Equal(40m, Balance(policy, new DateOnly(2026, 1, 1), 80m, new DateOnly(2026, 12, 31), pays).Hours);

        var next = Balance(policy, new DateOnly(2026, 1, 1), 80m, new DateOnly(2027, 1, 1), pays);
        Assert.Equal(90m, next.Hours); // 40, 24 of them lost, then 80 up to the highest balance of 90
        Assert.Equal(new TimeOffTurn(2027, 24m, 74m), Assert.Single(next.Turns));
        Assert.Equal(74m, next.EarnedThisYear);
        Assert.Equal(0m, next.UsedThisYear);
    }

    [Fact]
    public void A_year_that_was_kept_doesnt_move_when_the_terms_change()
    {
        var starts = new DateOnly(2026, 1, 1);
        var kept = TimeOffEntry.Turn(Employee, TimeOffKind.Vacation, new TimeOffTurn(2027, 10m, 80m), DateTimeOffset.UnixEpoch, "test");
        var changed = Yearly(120m);
        Assert.Equal(20m - 10m + 80m, Balance(changed, starts, 20m, new DateOnly(2027, 6, 1), entries: [kept]).Hours);
        // The year after goes by the new terms.
        Assert.Equal(210m, Balance(changed, starts, 20m, new DateOnly(2028, 1, 1), entries: [kept]).Hours);
    }

    [Fact]
    public void Corrections_count_from_their_day()
    {
        var entry = TimeOffEntry.Correction(Employee, TimeOffKind.Sick, new DateOnly(2026, 2, 2), -3m, "Counted twice", DateTimeOffset.UnixEpoch, "test");
        Assert.Equal(5m, Balance(Sick(), new DateOnly(2026, 1, 1), 5m, new DateOnly(2026, 2, 1), entries: [entry]).Hours);
        Assert.Equal(2m, Balance(Sick(), new DateOnly(2026, 1, 1), 5m, new DateOnly(2026, 2, 2), entries: [entry]).Hours);
        Assert.Throws<DomainException>(() => TimeOffEntry.Correction(Employee, TimeOffKind.Sick, new DateOnly(2026, 2, 2), 1m, " ", DateTimeOffset.UnixEpoch, "test"));
        Assert.Throws<DomainException>(() => TimeOffEntry.Correction(Employee, TimeOffKind.Sick, new DateOnly(2026, 2, 2), 0m, "Why", DateTimeOffset.UnixEpoch, "test"));
    }

    [Theory]
    [InlineData(40, 0, 0, 1)]
    [InlineData(50, 0, 0, 1.25)]
    [InlineData(40, 39.5, 0, 0.5)] // the year's 40
    [InlineData(40, 40, 0, 0)]
    [InlineData(40, 0, 59.75, 0.25)] // the balance's 60
    [InlineData(40, 0, 61, 0)]
    public void Hours_worked_earn_up_to_the_years_and_the_balances_limits(double worked, double year, double balance, double earned) =>
        Assert.Equal((decimal)earned, TimeOffMath.Earned(Sick(most: 60m), (decimal)worked, true, (decimal)balance, (decimal)year));

    [Fact]
    public void A_paycheck_policy_earns_only_with_regular_pay()
    {
        var policy = TimeOffPolicy.Create(new TimeOffPolicyCommand("Vacation", TimeOffKind.Vacation, TimeOffEarning.PayPeriod, null, 3.08m, 80m));
        Assert.Equal(3.08m, TimeOffMath.Earned(policy, 0m, true, 0m, 0m));
        Assert.Equal(0m, TimeOffMath.Earned(policy, 0m, false, 0m, 0m)); // a bonus by itself
        Assert.Equal(1m, TimeOffMath.Earned(policy, 0m, true, 0m, 79m));
        Assert.Equal(0m, TimeOffMath.Earned(Yearly(80m), 40m, true, 0m, 0m));
    }

    [Fact]
    public void A_policy_says_what_it_needs()
    {
        static void Refused(TimeOffPolicyCommand command) => Assert.Throws<DomainException>(() => TimeOffPolicy.Create(command));
        Refused(new(null, TimeOffKind.Sick, TimeOffEarning.Typed));
        Refused(new("Holidays", TimeOffKind.Holiday, TimeOffEarning.Typed));
        Refused(new("Sick", TimeOffKind.Sick, TimeOffEarning.HoursWorked));
        Refused(new("Sick", TimeOffKind.Sick, TimeOffEarning.HoursWorked, 0m));
        Refused(new("Sick", TimeOffKind.Sick, TimeOffEarning.PayPeriod, HoursGiven: 0m));
        Refused(new("Sick", TimeOffKind.Sick, TimeOffEarning.HoursWorked, 40m, YearlyMax: -1m));
        Refused(new("Sick", TimeOffKind.Sick, TimeOffEarning.HoursWorked, 40m, WaitingDays: 400));
        Assert.Throws<DomainException>(() => Sick().Update(new("Vacation", TimeOffKind.Vacation, TimeOffEarning.Typed)));
        // Terms another way of earning doesn't use aren't kept.
        var typed = TimeOffPolicy.Create(new("PTO", TimeOffKind.Vacation, TimeOffEarning.Typed, 40m, 8m, 40m));
        Assert.Equal((null, null, null), (typed.HoursWorkedFor, typed.HoursGiven, typed.YearlyMax));
    }

    [Fact]
    public void Every_states_starting_point_makes_a_policy()
    {
        Assert.Equal(["AK", "AZ", "IL", "NV", "WA"], TimeOffRules.All.Select(r => r.State));
        foreach (var rule in TimeOffRules.All)
        {
            Assert.True(PayrollStates.IsCalculated(rule.State));
            Assert.Equal(TimeOffKind.Sick, TimeOffPolicy.Create(rule.Policy).Kind);
        }

        // Nevada asks for at least 0.01923 of an hour for each hour worked.
        Assert.True(1m / TimeOffRules.For("NV")!.Policy.HoursWorkedFor >= 0.01923m);
        Assert.Null(TimeOffRules.For("GA"));
    }

    [Fact]
    public void A_day_off_is_paid_once_until_its_paycheck_is_voided()
    {
        var day = TimeOffTaken.Create(Employee, TimeOffKind.Sick, new DateOnly(2026, 3, 4), 8m, "Flu", DateTimeOffset.UnixEpoch, "test");
        day.PaidOn(Guid.CreateVersion7());
        Assert.Throws<DomainException>(() => day.PaidOn(Guid.CreateVersion7()));
        day.Release();
        Assert.Null(day.PaycheckId);
        Assert.Throws<DomainException>(() => TimeOffTaken.Create(Employee, TimeOffKind.Sick, new DateOnly(2026, 3, 4), 25m, null, DateTimeOffset.UnixEpoch, "test"));
        Assert.Throws<DomainException>(() => TimeOffTaken.Create(Employee, TimeOffKind.Sick, new DateOnly(2026, 3, 4), 0m, null, DateTimeOffset.UnixEpoch, "test"));
    }
}
