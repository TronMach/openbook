using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>What a day off is paid as. Sick and vacation come off a balance; a holiday doesn't.</summary>
public enum TimeOffKind
{
    Sick,

    /// <summary>Vacation, or paid time off used for anything: the policy's name says which.</summary>
    Vacation,
    Holiday,
}

/// <summary>How a policy gives hours.</summary>
public enum TimeOffEarning
{
    /// <summary>One hour for every so many hours worked, on each paycheck.</summary>
    HoursWorked,

    /// <summary>The same hours on every paycheck with regular pay.</summary>
    PayPeriod,

    /// <summary>All of the year's hours each January 1.</summary>
    YearStart,

    /// <summary>None by itself: the balance is what's typed.</summary>
    Typed,
}

/// <summary>What the policy form sends.</summary>
/// <param name="HoursWorkedFor">With <see cref="TimeOffEarning.HoursWorked"/>: the hours worked that earn one hour.</param>
/// <param name="HoursGiven">With <see cref="TimeOffEarning.PayPeriod"/> or <see cref="TimeOffEarning.YearStart"/>: the hours given each time.</param>
/// <param name="YearlyMax">The most earned in a calendar year from hours worked or paychecks; null for no limit.</param>
/// <param name="CarryoverMax">The most kept past December 31; null keeps everything.</param>
/// <param name="BalanceMax">Earning stops at this balance; null for no limit.</param>
/// <param name="WaitingDays">Days after the hire date before it can be used.</param>
public sealed record TimeOffPolicyCommand(
    string? Name, TimeOffKind Kind, TimeOffEarning Earning, decimal? HoursWorkedFor = null, decimal? HoursGiven = null, decimal? YearlyMax = null,
    decimal? CarryoverMax = null, decimal? BalanceMax = null, int WaitingDays = 0, bool IsActive = true);

/// <summary>
/// A sick leave or vacation policy (2026-12-26): how hours are earned, the most a year and in all, what carries into the
/// next year, and how long after the hire date they can be used. An employee is on one policy of each kind at most.
/// </summary>
public sealed class TimeOffPolicy
{
    public const int MaxNameLength = 60;
    public const decimal MaxHours = 2_000m;

    private TimeOffPolicy()
    {
        Name = string.Empty;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public TimeOffKind Kind { get; private set; }
    public TimeOffEarning Earning { get; private set; }
    public decimal? HoursWorkedFor { get; private set; }
    public decimal? HoursGiven { get; private set; }
    public decimal? YearlyMax { get; private set; }
    public decimal? CarryoverMax { get; private set; }
    public decimal? BalanceMax { get; private set; }
    public int WaitingDays { get; private set; }
    public bool IsActive { get; private set; }

    public static TimeOffPolicy Create(TimeOffPolicyCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Kind is not (TimeOffKind.Sick or TimeOffKind.Vacation))
            throw new DomainException("time_off.kind", "A policy is for sick leave or vacation.");
        var policy = new TimeOffPolicy { Id = Guid.CreateVersion7(), Kind = command.Kind };
        policy.Update(command);
        return policy;
    }

    /// <summary>Changes the terms; the kind stays, since balances are kept by kind.</summary>
    public void Update(TimeOffPolicyCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Kind != Kind)
            throw new DomainException("time_off.kind", "A policy keeps its kind. Add another policy instead.");
        if (!Enum.IsDefined(command.Earning))
            throw new DomainException("time_off.earning", "Choose how the hours are earned.");
        var name = Text.Optional(command.Name, MaxNameLength, "time_off.name_too_long", "Name") ?? throw new DomainException("time_off.name", "Name the policy.");
        var worked = command.Earning == TimeOffEarning.HoursWorked
            ? command.HoursWorkedFor is > 0m and <= 1_000m and { } per && decimal.Round(per, 4) == per ? per
                : throw new DomainException("time_off.hours_worked", "Enter how many hours of work earn one hour off, up to 1,000.")
            : (decimal?)null;
        var given = command.Earning is TimeOffEarning.PayPeriod or TimeOffEarning.YearStart
            ? Limit(command.HoursGiven, "Hours given") is { } hours and > 0m ? hours : throw new DomainException("time_off.hours_given", "Enter the hours given each time.")
            : (decimal?)null;
        var (yearly, carry, most) = (Limit(command.YearlyMax, "The most in a year"), Limit(command.CarryoverMax, "The most carried over"), Limit(command.BalanceMax, "The highest balance"));
        if (command.WaitingDays is < 0 or > 366)
            throw new DomainException("time_off.waiting", "The wait before it can be used is 0 to 366 days.");
        (Name, Earning, HoursWorkedFor, HoursGiven) = (name, command.Earning, worked, given);
        YearlyMax = command.Earning is TimeOffEarning.HoursWorked or TimeOffEarning.PayPeriod ? yearly : null;
        (CarryoverMax, BalanceMax, WaitingDays, IsActive) = (carry, most, command.WaitingDays, command.IsActive);
    }

    private static decimal? Limit(decimal? hours, string what) =>
        hours is null ? null : TimeOffHours.Check(hours.Value, MaxHours, what);
}

/// <summary>Sick, vacation and holiday hours on one paycheck.</summary>
public sealed record TimeOffHours(decimal Sick = 0m, decimal Vacation = 0m, decimal Holiday = 0m)
{
    public static TimeOffHours None { get; } = new();

    public decimal Total => Sick + Vacation + Holiday;

    public decimal For(TimeOffKind kind) => kind switch { TimeOffKind.Sick => Sick, TimeOffKind.Vacation => Vacation, _ => Holiday };

    public static TimeOffHours Of(Func<TimeOffKind, decimal> hours)
    {
        ArgumentNullException.ThrowIfNull(hours);
        return new(hours(TimeOffKind.Sick), hours(TimeOffKind.Vacation), hours(TimeOffKind.Holiday));
    }

    /// <summary>Hours from zero to <paramref name="most"/>, to two decimals.</summary>
    internal static decimal Check(decimal hours, decimal most, string what) =>
        hours >= 0m && hours <= most && decimal.Round(hours, 2) == hours ? hours
            : throw new DomainException("time_off.hours", $"{what}: enter hours from 0 to {most:N0}, to two decimals.");
}

/// <summary>An employee's place on a policy: from when, and the balance they started with.</summary>
public sealed class EmployeeTimeOff
{
    private EmployeeTimeOff() { }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public TimeOffKind Kind { get; private set; }
    public Guid PolicyId { get; private set; }

    /// <summary>Paychecks paid from this day earn and use hours; what came before is in <see cref="OpeningHours"/>.</summary>
    public DateOnly StartsOn { get; private set; }

    public decimal OpeningHours { get; private set; }

    public static EmployeeTimeOff Create(Guid employeeId, TimeOffPolicy policy, DateOnly startsOn, decimal openingHours)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var place = new EmployeeTimeOff { Id = Guid.CreateVersion7(), EmployeeId = employeeId, Kind = policy.Kind };
        place.Update(policy, startsOn, openingHours);
        return place;
    }

    public void Update(TimeOffPolicy policy, DateOnly startsOn, decimal openingHours)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.Kind != Kind)
            throw new DomainException("time_off.kind", "Choose a policy of the same kind.");
        if (startsOn.Year is < 2000 or > 2100)
            throw new DomainException("time_off.starts", "Enter the day the balance starts from.");
        (PolicyId, StartsOn, OpeningHours) = (policy.Id, startsOn, TimeOffHours.Check(openingHours, TimeOffPolicy.MaxHours, "Starting balance"));
    }
}

/// <summary>
/// A change to a balance that no paycheck made: a correction someone typed, or a new year's hours given and lost, kept
/// as they were worked out when the policy's terms changed later (<see cref="IsYearTurn"/>). Never changed or deleted.
/// </summary>
public sealed class TimeOffEntry
{
    public const int MaxNoteLength = 200;

    private TimeOffEntry()
    {
        CreatedBy = string.Empty;
    }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public TimeOffKind Kind { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>Hours added, or taken off when negative.</summary>
    public decimal Hours { get; private set; }

    /// <summary>On a year's turn: the hours over the carryover limit, lost.</summary>
    public decimal Lost { get; private set; }

    public bool IsYearTurn { get; private set; }
    public string? Note { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; }

    public static TimeOffEntry Correction(Guid employeeId, TimeOffKind kind, DateOnly date, decimal hours, string? note, DateTimeOffset now, string actor)
    {
        if (hours == 0m || Math.Abs(hours) > TimeOffPolicy.MaxHours || decimal.Round(hours, 2) != hours)
            throw new DomainException("time_off.correction", $"Enter the hours to add, or to take off with a minus sign, up to {TimeOffPolicy.MaxHours:N0} and to two decimals.");
        return new TimeOffEntry
        {
            Id = Guid.CreateVersion7(), EmployeeId = employeeId, Kind = kind, Date = date, Hours = hours, CreatedAt = now.ToUniversalTime(), CreatedBy = actor,
            Note = Text.Optional(note, MaxNoteLength, "time_off.note_too_long", "Note") ?? throw new DomainException("time_off.note", "Say why the balance is being corrected."),
        };
    }

    public static TimeOffEntry Turn(Guid employeeId, TimeOffKind kind, TimeOffTurn turn, DateTimeOffset now, string actor)
    {
        ArgumentNullException.ThrowIfNull(turn);
        return new TimeOffEntry
        {
            Id = Guid.CreateVersion7(), EmployeeId = employeeId, Kind = kind, Date = new DateOnly(turn.Year, 1, 1), Hours = turn.Given, Lost = turn.Lost, IsYearTurn = true,
            CreatedAt = now.ToUniversalTime(), CreatedBy = actor,
        };
    }
}

/// <summary>
/// A day an employee was off (or a holiday the business was closed). It waits until a paycheck for its period pays it;
/// voiding that paycheck makes it wait again. Removed and typed again rather than changed.
/// </summary>
public sealed class TimeOffTaken
{
    private TimeOffTaken()
    {
        CreatedBy = string.Empty;
    }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public TimeOffKind Kind { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Hours { get; private set; }
    public string? Note { get; private set; }

    /// <summary>The approved paycheck that paid it; null while it waits.</summary>
    public Guid? PaycheckId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; }

    public static TimeOffTaken Create(Guid employeeId, TimeOffKind kind, DateOnly date, decimal hours, string? note, DateTimeOffset now, string actor)
    {
        if (!Enum.IsDefined(kind))
            throw new DomainException("time_off.kind", "Choose sick leave, vacation or a holiday.");
        if (TimeOffHours.Check(hours, 24m, "Hours in a day") == 0m)
            throw new DomainException("time_off.hours", "Enter the hours taken.");
        return new TimeOffTaken
        {
            Id = Guid.CreateVersion7(), EmployeeId = employeeId, Kind = kind, Date = date, Hours = hours, CreatedAt = now.ToUniversalTime(), CreatedBy = actor,
            Note = Text.Optional(note, TimeOffEntry.MaxNoteLength, "time_off.note_too_long", "Note"),
        };
    }

    public void PaidOn(Guid paycheckId) =>
        PaycheckId = PaycheckId is null ? paycheckId : throw new DomainException("time_off.paid", "This time off was already paid on another paycheck.");

    public void Release() => PaycheckId = null;
}

/// <summary>What one approved paycheck did to a balance.</summary>
public sealed record TimeOffPay(Guid PaycheckId, DateOnly PayDate, int Number, decimal Earned, decimal Used);

/// <summary>A new year on a balance: hours over the carryover limit lost, then the year's hours given.</summary>
public sealed record TimeOffTurn(int Year, decimal Lost, decimal Given);

/// <summary>One line of a balance's history, with the balance after it.</summary>
public sealed record TimeOffLine(DateOnly Date, TimeOffLineKind What, decimal Change, decimal Balance, Guid? PaycheckId = null, int Number = 0, string? Note = null);

public enum TimeOffLineKind
{
    Opening,
    Earned,
    Used,
    Correction,
    Lost,
    Given,
}

/// <summary>An employee's balance of one kind as of a day, with what this calendar year added and used, and how it came about.</summary>
/// <param name="Turns">The years' turns worked out here (not those kept already), to keep before the terms change.</param>
public sealed record TimeOffBalance(TimeOffKind Kind, decimal Hours, decimal EarnedThisYear, decimal UsedThisYear, DateOnly UsableFrom, IReadOnlyList<TimeOffTurn> Turns,
    IReadOnlyList<TimeOffLine> Lines);

/// <summary>
/// The arithmetic of time off. A balance is worked out from what's on file each time (the starting hours, corrections, each
/// approved paycheck's hours earned and used, and each January 1), so a voided paycheck needs nothing taken back. What a
/// paycheck earned is fixed when it's approved, so a change of terms doesn't change it.
/// </summary>
public static class TimeOffMath
{
    /// <param name="pays">The employee's approved paychecks (any order); those before the start are left out here.</param>
    public static TimeOffBalance Balance(TimeOffPolicy policy, EmployeeTimeOff place, DateOnly hired, IEnumerable<TimeOffEntry> entries, IEnumerable<TimeOffPay> pays, DateOnly asOf)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(place);
        var lines = new List<TimeOffLine>();
        var balance = 0m;
        void Add(DateOnly date, TimeOffLineKind what, decimal change, Guid? paycheck = null, int number = 0, string? note = null)
        {
            if (change == 0m && what != TimeOffLineKind.Opening)
                return;
            balance += change;
            lines.Add(new TimeOffLine(date, what, change, balance, paycheck, number, note));
        }

        Add(place.StartsOn, TimeOffLineKind.Opening, place.OpeningHours);
        var mine = entries.Where(e => e.EmployeeId == place.EmployeeId && e.Kind == place.Kind && e.Date >= place.StartsOn && e.Date <= asOf).ToList();
        var kept = mine.Where(e => e.IsYearTurn).GroupBy(e => e.Date.Year).ToDictionary(g => g.Key, g => g.First());
        var paid = pays.Where(p => p.PayDate >= place.StartsOn && p.PayDate <= asOf).ToList();
        var turns = new List<TimeOffTurn>();
        for (var year = place.StartsOn.Year; year <= asOf.Year; year++)
        {
            if (year > place.StartsOn.Year)
            {
                var first = new DateOnly(year, 1, 1);
                TimeOffTurn turn;
                if (kept.TryGetValue(year, out var entry))
                    turn = new TimeOffTurn(year, entry.Lost, entry.Hours);
                else
                {
                    var lost = policy.CarryoverMax is { } keep ? Math.Max(0m, balance - keep) : 0m;
                    var given = policy is { Earning: TimeOffEarning.YearStart, HoursGiven: { } hours } ? Room(policy, balance - lost, hours) : 0m;
                    turn = new TimeOffTurn(year, lost, given);
                    turns.Add(turn);
                }

                Add(first, TimeOffLineKind.Lost, -turn.Lost);
                Add(first, TimeOffLineKind.Given, turn.Given);
            }

            foreach (var (date, _, pay, entry) in paid.Where(p => p.PayDate.Year == year).Select(p => (Date: p.PayDate, Order: p.Number, Pay: (TimeOffPay?)p, Entry: (TimeOffEntry?)null))
                         .Concat(mine.Where(e => !e.IsYearTurn && e.Date.Year == year).Select(e => (Date: e.Date, Order: 0, Pay: (TimeOffPay?)null, Entry: (TimeOffEntry?)e)))
                         .OrderBy(x => x.Date).ThenBy(x => x.Order))
            {
                if (entry is not null)
                    Add(date, TimeOffLineKind.Correction, entry.Hours, note: entry.Note);
                if (pay is not null)
                {
                    Add(date, TimeOffLineKind.Used, -pay.Used, pay.PaycheckId, pay.Number);
                    Add(date, TimeOffLineKind.Earned, pay.Earned, pay.PaycheckId, pay.Number);
                }
            }
        }

        bool ThisYear(TimeOffLine l) => l.Date.Year == asOf.Year;
        return new TimeOffBalance(place.Kind, balance, lines.Where(l => (l.What is TimeOffLineKind.Earned or TimeOffLineKind.Given) && ThisYear(l)).Sum(l => l.Change),
            -lines.Where(l => ThisYear(l) && l.What == TimeOffLineKind.Used).Sum(l => l.Change), hired.AddDays(policy.WaitingDays), turns, lines);
    }

    /// <summary>What a paycheck earns, given the balance once its own time off is taken and what the year has earned already.</summary>
    /// <param name="worked">Hours worked, time off not counted.</param>
    /// <param name="regular">Whether it has regular pay: a bonus by itself is no pay period.</param>
    public static decimal Earned(TimeOffPolicy policy, decimal worked, bool regular, decimal balanceAfterUse, decimal earnedThisYear)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var hours = policy.Earning switch
        {
            TimeOffEarning.HoursWorked when policy.HoursWorkedFor is { } per => decimal.Round(Math.Max(0m, worked) / per, 4, MidpointRounding.AwayFromZero),
            TimeOffEarning.PayPeriod when regular => policy.HoursGiven ?? 0m,
            _ => 0m,
        };
        if (policy.YearlyMax is { } most)
            hours = Math.Min(hours, Math.Max(0m, most - earnedThisYear));
        return Room(policy, balanceAfterUse, hours);
    }

    private static decimal Room(TimeOffPolicy policy, decimal balance, decimal hours) =>
        policy.BalanceMax is { } most ? Math.Min(hours, Math.Max(0m, most - balance)) : hours;

    /// <summary>The hours a salary pays for in one pay period: 40 a week.</summary>
    public static decimal StandardHours(PayFrequency frequency) => 2_080m / (int)frequency;

    /// <summary>
    /// The hours worked on a paycheck: its regular and overtime hours. A salary with no hours on it, and anyone exempt from
    /// overtime, is taken as 40 hours a week less the time off, as the sick leave laws count them; in part for part of a salary.
    /// </summary>
    public static decimal HoursWorked(Employee employee, Paycheck paycheck)
    {
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(paycheck);
        var overtime = paycheck.Lines.Where(l => l.Kind == PayLineKind.Overtime).Sum(l => l.Hours ?? 0m);
        var regular = paycheck.Lines.Where(l => l.Kind is PayLineKind.Regular or PayLineKind.Salary).Sum(l => l.Hours ?? 0m);
        if (employee.PayType == PayType.Hourly || regular > 0m && !employee.OvertimeExempt)
            return regular + overtime;
        var full = employee.SalaryPerPeriodOn(paycheck.PeriodEnd);
        var paid = paycheck.Amount(PayLineKind.Salary) + paycheck.Lines.Where(l => PayLineKinds.IsTimeOff(l.Kind)).Sum(l => l.Amount);
        var share = full > 0m ? Math.Min(1m, paid / full) : 0m;
        return Math.Max(0m, StandardHours(employee.Frequency) * share - paycheck.TimeOff.Total) + overtime;
    }
}

/// <summary>
/// The least a state's paid sick leave law asks for, to start a policy from (each state labor department's own page, read
/// 2026-12-26). Cities and counties can ask for more. OpenBook doesn't check a policy against it.
/// </summary>
public sealed record TimeOffRule(string State, string Agency, string Summary, TimeOffPolicyCommand Policy);

public static class TimeOffRules
{
    private static TimeOffPolicyCommand Sick(string name, decimal per, decimal? yearly = null, decimal? carry = null, int wait = 0) =>
        new(name, TimeOffKind.Sick, TimeOffEarning.HoursWorked, per, null, yearly, carry, null, wait);

    public static IReadOnlyList<TimeOffRule> All { get; } =
    [
        new("AK", "Alaska Department of Labor and Workforce Development",
            "One hour for every 30 worked, up to 56 hours a year (40 with fewer than 15 employees).", Sick("Alaska sick leave", 30m, 56m)),
        new(PayrollStates.Arizona, "Industrial Commission of Arizona",
            "One hour for every 30 worked, up to 40 hours a year (24 with fewer than 15 employees). Each paycheck shows the balance, the hours used this year and the sick pay this year.",
            Sick("Arizona sick time", 30m, 40m)),
        new(PayrollStates.Illinois, "Illinois Department of Labor",
            "One hour for every 40 worked, up to 40 hours a year, for any reason; it can be used from the 90th day. Chicago and Cook County have their own rules.",
            Sick("Illinois paid leave", 40m, 40m, wait: 90)),
        new("NV", "Nevada Office of the Labor Commissioner",
            "With 50 or more employees: 0.01923 of an hour for each hour worked, up to 40 hours a year; it can be used from the 90th day. Each payday shows the balance.", Sick("Nevada paid leave", 52m, 40m, wait: 90)),
        new(PayrollStates.Washington, "Washington State Department of Labor & Industries",
            "One hour for every 40 worked, with no yearly limit; up to 40 unused hours carry over; it can be used from the 90th day. Not for employees exempt from overtime.",
            Sick("Washington paid sick leave", 40m, null, 40m, 90)),
    ];

    public static TimeOffRule? For(string? state) => All.FirstOrDefault(r => r.State == state);
}
