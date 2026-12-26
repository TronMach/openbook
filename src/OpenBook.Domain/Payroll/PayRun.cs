using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

public enum PayRunStatus
{
    /// <summary>Worked out, its paychecks drafts: can be changed, worked out again or discarded.</summary>
    Draft,

    /// <summary>Every paycheck on it approved and posted in one save.</summary>
    Approved,

    /// <summary>Thrown away before approving; its draft paychecks were discarded with it.</summary>
    Discarded,
}

/// <summary>
/// One payday for everyone on a pay schedule (L10 P3): the period, the pay date and the paychecks worked out for it,
/// from salaries and approved time sheets. Its paychecks are drafts until <b>Approve all</b> posts every one of them in
/// one save. A run never posts anything itself: each paycheck posts its own entry.
/// </summary>
public sealed class PayRun
{
    public const int MaxNotesLength = 4000;

    private PayRun()
    {
        CreatedBy = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>The pay schedule: everyone paid this often is on the run.</summary>
    public PayFrequency Frequency { get; private set; }

    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }
    public DateOnly PayDate { get; private set; }
    public PayRunStatus Status { get; private set; }

    /// <summary>Who was left off and why, one a line, as of the last time it was worked out.</summary>
    public string? Notes { get; private set; }

    public string? Memo { get; private set; }
    public Guid? BankAccountId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public string? ApprovedBy { get; private set; }

    public static PayRun Create(PayFrequency frequency, DateOnly periodStart, DateOnly periodEnd, DateOnly payDate, string? memo, DateTimeOffset now, string actor)
    {
        if (!Enum.IsDefined(frequency))
            throw new DomainException("payrun.frequency", "Choose the pay schedule.");
        if (periodEnd < periodStart)
            throw new DomainException("payrun.period", "The pay period ends before it starts.");
        if (periodEnd.DayNumber - periodStart.DayNumber > 31)
            throw new DomainException("payrun.period_long", "A pay period is a month at most.");
        if (payDate < periodStart)
            throw new DomainException("payrun.pay_date", "The pay date is before the pay period starts.");
        return new PayRun
        {
            Id = Guid.CreateVersion7(),
            Frequency = frequency,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            PayDate = payDate,
            Status = PayRunStatus.Draft,
            Memo = Text.Optional(memo, Paycheck.MaxMemoLength, "payrun.memo_too_long", "Memo"),
            CreatedAt = now.ToUniversalTime(),
            CreatedBy = actor,
        };
    }

    public void SetNotes(IReadOnlyCollection<string> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        EnsureDraft();
        Notes = notes.Count == 0 ? null : TextCleaning.Cut(string.Join('\n', notes), MaxNotesLength);
    }

    public void Approve(Guid bankAccountId, DateTimeOffset now, string actor)
    {
        EnsureDraft();
        (Status, BankAccountId, ApprovedAt, ApprovedBy) = (PayRunStatus.Approved, bankAccountId, now.ToUniversalTime(), actor);
    }

    public void Discard()
    {
        EnsureDraft();
        Status = PayRunStatus.Discarded;
    }

    public void EnsureDraft()
    {
        if (Status != PayRunStatus.Draft)
            throw new DomainException("payrun.not_draft", Status == PayRunStatus.Approved
                ? "This pay run is approved. Void a paycheck on it to put it right."
                : "This pay run was discarded.");
    }
}

/// <summary>Pay periods by schedule: what comes after the last one, and a first guess from a day.</summary>
public static class PayPeriods
{
    /// <summary>The period after one that ended on <paramref name="lastEnd"/>.</summary>
    public static (DateOnly Start, DateOnly End) After(PayFrequency frequency, DateOnly lastEnd)
    {
        var start = lastEnd.AddDays(1);
        return (start, EndOf(frequency, start));
    }

    /// <summary>The period of a schedule that holds <paramref name="day"/>: weeks from a Monday, halves of a month, months.</summary>
    public static (DateOnly Start, DateOnly End) Holding(PayFrequency frequency, DateOnly day)
    {
        var start = frequency switch
        {
            PayFrequency.Weekly or PayFrequency.Biweekly => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
            PayFrequency.Semimonthly => new DateOnly(day.Year, day.Month, day.Day <= 15 ? 1 : 16),
            _ => new DateOnly(day.Year, day.Month, 1),
        };
        return (start, EndOf(frequency, start));
    }

    /// <summary>The last day of the period starting on <paramref name="start"/>.</summary>
    public static DateOnly EndOf(PayFrequency frequency, DateOnly start) => frequency switch
    {
        PayFrequency.Weekly => start.AddDays(6),
        PayFrequency.Biweekly => start.AddDays(13),
        // From the 1st to the 15th, from the 16th to the month's end; a period starting elsewhere runs to the next of those.
        PayFrequency.Semimonthly => start.Day <= 15
            ? new DateOnly(start.Year, start.Month, 15)
            : new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month)),
        _ => start.AddMonths(1).AddDays(-1),
    };
}

/// <summary>Time worked as payroll reads it: the day and the hours.</summary>
public sealed record WorkedTime(DateOnly Date, decimal Hours);

/// <summary>Regular and overtime hours of a pay period, and each workweek's share.</summary>
/// <param name="Weeks">Each FLSA workweek the period touches: its first day, the hours in the period, and the overtime among them.</param>
public sealed record PeriodHours(decimal Regular, decimal Overtime, IReadOnlyList<(DateOnly WeekStart, decimal Hours, decimal Overtime)> Weeks);

/// <summary>
/// Overtime by the FLSA workweek: hours over 40 in a workweek are overtime, whatever the pay period. A workweek that
/// starts before the period counts its earlier days first (they were paid as regular time on the period before), so the
/// period's hours past 40 for the week are its overtime.
/// </summary>
public static class Workweeks
{
    public const decimal OvertimeAfter = 40m;

    /// <summary>The first day of the workweek holding <paramref name="day"/>.</summary>
    public static DateOnly StartOf(DateOnly day, DayOfWeek workweekStart) => day.AddDays(-(((int)day.DayOfWeek - (int)workweekStart + 7) % 7));

    /// <param name="time">Time from the start of the first workweek the period touches (or a late day's) to the period's end; anything later is ignored.</param>
    /// <param name="dailyAfter">
    /// Where the state also counts overtime by the day (<see cref="DailyOvertime"/>), the hours a day it starts after; null
    /// elsewhere. A day's hours past it are overtime and don't count toward the week's 40 as well.
    /// </param>
    /// <param name="late">
    /// Days before the period paid now, because their time was approved after their own period was paid. Their workweek's
    /// overtime is worked out with them and without them, and the difference is paid now.
    /// </param>
    public static PeriodHours Split(IEnumerable<WorkedTime> time, DateOnly periodStart, DateOnly periodEnd, DayOfWeek workweekStart, decimal? dailyAfter = null,
        IReadOnlyCollection<DateOnly>? late = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        bool Now(DateOnly day) => day >= periodStart || late?.Contains(day) == true;
        decimal OvertimeIn(IEnumerable<decimal> days)
        {
            decimal straight = 0m, over = 0m;
            foreach (var hours in days)
            {
                var most = dailyAfter is { } limit ? Math.Min(hours, limit) : hours;
                straight += most;
                over += hours - most;
            }

            return over + Math.Max(0m, straight - OvertimeAfter);
        }

        var weeks = new List<(DateOnly, decimal, decimal)>();
        decimal regular = 0m, overtime = 0m;
        foreach (var week in time.Where(t => t.Date <= periodEnd && t.Hours > 0m)
                     .GroupBy(t => StartOf(t.Date, workweekStart)).OrderBy(g => g.Key))
        {
            var days = week.GroupBy(t => t.Date).Select(d => (Date: d.Key, Hours: d.Sum(t => t.Hours))).ToList();
            var paidNow = days.Where(d => Now(d.Date)).Sum(d => d.Hours);
            if (paidNow == 0m)
                continue;
            // The week's earlier days were paid before; what overtime they made went with them.
            var weekOvertime = OvertimeIn(days.Select(d => d.Hours)) - OvertimeIn(days.Where(d => !Now(d.Date)).Select(d => d.Hours));
            regular += paidNow - weekOvertime;
            overtime += weekOvertime;
            weeks.Add((week.Key, paidNow, weekOvertime));
        }

        return new PeriodHours(regular, overtime, weeks);
    }
}

/// <summary>
/// The two states OpenBook calculates that also count overtime by the day. Alaska: over 8 hours a day (AS 23.10.060;
/// employers of three or fewer people are exempt). Nevada: over 8 hours in a workday for someone paid less than one and a
/// half times the minimum wage (NRS 608.018; $18.00 with the $12.00 minimum in force since July 1, 2024, Labor
/// Commissioner's annual bulletin, June 29, 2026). An agreed four-day week, a union contract or another exemption is
/// noted on the employee (<see cref="Employee.NoDailyOvertime"/>).
/// </summary>
public static class DailyOvertime
{
    public const decimal Hours = 8m;
    public const decimal NevadaBelowRate = 18m;

    /// <summary>The hours a day overtime starts after for this employee on a day; null where only the week counts.</summary>
    public static decimal? After(Employee employee, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(employee);
        if (employee.OvertimeExempt || employee.NoDailyOvertime)
            return null;
        return employee.WorkState switch
        {
            "AK" => Hours,
            "NV" when employee.HourlyRateOn(day) < NevadaBelowRate => Hours,
            _ => null,
        };
    }
}
