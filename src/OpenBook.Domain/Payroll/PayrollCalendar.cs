namespace OpenBook.Domain.Payroll;

/// <summary>Whose legal holidays move a due date.</summary>
public enum HolidayCalendar
{
    /// <summary>
    /// The IRS's: "any legal holiday in the District of Columbia" (Pub 15 section 11), so the federal holidays plus DC
    /// Emancipation Day (April 16) and Inauguration Day.
    /// </summary>
    DistrictOfColumbia,

    /// <summary>
    /// Georgia's due dates: only the holidays Georgia surely keeps as state holidays as well, so a date OpenBook moves is
    /// never later than Georgia allows (a state holiday it leaves out makes a date a day early, not late).
    /// </summary>
    Georgia,

    /// <summary>
    /// Banking days for ACH files: the Federal Reserve's holidays (the federal ones). A holiday on a Sunday is kept the
    /// Monday after; one on a Saturday isn't moved, since the Federal Reserve is open the Friday before.
    /// </summary>
    FederalReserve,

    /// <summary>
    /// Saturdays and Sundays only, for a state's quarterly due dates (L10 P7): none of the four (April 30, July 31,
    /// October 31, January 31) is a holiday, and a state holiday on a Monday after would only make the date a day early.
    /// </summary>
    WeekendsOnly,
}

/// <summary>
/// Legal holidays and business days for payroll due dates. A holiday on a Saturday is kept the Friday before, one on a
/// Sunday the Monday after, as Pub 15's list shows (2027: Juneteenth June 18, Independence Day July 5, Christmas
/// December 24, New Year's Day 2028 on December 31).
/// </summary>
public static class PayrollCalendar
{
    public static IReadOnlyList<(DateOnly Date, string Name)> Holidays(int year, HolidayCalendar calendar)
    {
        if (year is < 1990 or > 2200)
            throw new ArgumentOutOfRangeException(nameof(year));
        // Next year's New Year's Day falls on this year's December 31 when it's a Saturday.
        return [.. Observed(year, calendar).Concat(Observed(year + 1, calendar)).Where(h => h.Date.Year == year).OrderBy(h => h.Date)];
    }

    public static bool IsBusinessDay(DateOnly day, HolidayCalendar calendar) =>
        day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Holidays(day.Year, calendar).Any(h => h.Date == day);

    /// <summary>The day itself when it's a business day, else the next one: a due date that falls on a weekend or holiday.</summary>
    public static DateOnly OnOrAfter(DateOnly day, HolidayCalendar calendar)
    {
        while (!IsBusinessDay(day, calendar))
            day = day.AddDays(1);
        return day;
    }

    /// <summary>The day itself when it's a business day, else the one before: money due by a day that's a weekend or holiday.</summary>
    public static DateOnly OnOrBefore(DateOnly day, HolidayCalendar calendar)
    {
        while (!IsBusinessDay(day, calendar))
            day = day.AddDays(-1);
        return day;
    }

    /// <summary>The <paramref name="count"/>th business day before <paramref name="day"/>.</summary>
    public static DateOnly SubtractBusinessDays(DateOnly day, int count, HolidayCalendar calendar)
    {
        for (var i = 0; i < count; i++)
            day = OnOrBefore(day.AddDays(-1), calendar);
        return day;
    }

    /// <summary>The first business day after <paramref name="day"/>.</summary>
    public static DateOnly NextBusinessDay(DateOnly day, HolidayCalendar calendar) => OnOrAfter(day.AddDays(1), calendar);

    /// <summary>The <paramref name="count"/>th business day after <paramref name="day"/>.</summary>
    public static DateOnly AddBusinessDays(DateOnly day, int count, HolidayCalendar calendar)
    {
        for (var i = 0; i < count; i++)
            day = NextBusinessDay(day, calendar);
        return day;
    }

    public static int QuarterOf(DateOnly day) => (day.Month - 1) / 3 + 1;

    public static DateOnly QuarterStart(int year, int quarter) => new(year, CheckQuarter(quarter) * 3 - 2, 1);

    public static DateOnly QuarterEnd(int year, int quarter) => QuarterStart(year, quarter).AddMonths(3).AddDays(-1);

    /// <summary>The last day of the month after the quarter (April 30, July 31, October 31, January 31), moved past weekends and holidays.</summary>
    public static DateOnly QuarterReturnDue(int year, int quarter, HolidayCalendar calendar) =>
        OnOrAfter(QuarterEnd(year, quarter).AddDays(1).AddMonths(1).AddDays(-1), calendar);

    /// <summary>The date in the quarter's last month that the 941's line 1 counts employees on (March 12, June 12, September 12, December 12).</summary>
    public static DateOnly Line1Date(int year, int quarter) => new(year, CheckQuarter(quarter) * 3, 12);

    private static int CheckQuarter(int quarter) =>
        quarter is >= 1 and <= 4 ? quarter : throw new Common.DomainException("payroll.quarter", "A quarter is 1, 2, 3 or 4.");

    private static IEnumerable<(DateOnly Date, string Name)> Observed(int year, HolidayCalendar calendar)
    {
        if (calendar == HolidayCalendar.WeekendsOnly)
            yield break;
        var fed = calendar == HolidayCalendar.FederalReserve;
        DateOnly Shift(DateOnly d) => d.DayOfWeek switch
        {
            DayOfWeek.Saturday => fed ? d : d.AddDays(-1),
            DayOfWeek.Sunday => d.AddDays(1),
            _ => d,
        };

        var dc = calendar == HolidayCalendar.DistrictOfColumbia;
        var federal = dc || fed;
        yield return (Shift(new DateOnly(year, 1, 1)), "New Year's Day");
        yield return (Nth(year, 1, DayOfWeek.Monday, 3), "Birthday of Martin Luther King, Jr.");
        // Inauguration Day (January 20 every four years since 1965) is a DC holiday; on a Sunday it's kept on the Monday.
        if (dc && (year - 1965) % 4 == 0 && new DateOnly(year, 1, 20) is var inauguration && inauguration.DayOfWeek != DayOfWeek.Saturday)
            yield return (inauguration.DayOfWeek == DayOfWeek.Sunday ? inauguration.AddDays(1) : inauguration, "Inauguration Day");
        if (federal)
            yield return (Nth(year, 2, DayOfWeek.Monday, 3), "Washington's Birthday");
        if (dc)
            yield return (Shift(new DateOnly(year, 4, 16)), "District of Columbia Emancipation Day");

        yield return (Last(year, 5, DayOfWeek.Monday), "Memorial Day");
        yield return (Shift(new DateOnly(year, 6, 19)), "Juneteenth National Independence Day");
        yield return (Shift(new DateOnly(year, 7, 4)), "Independence Day");
        yield return (Nth(year, 9, DayOfWeek.Monday, 1), "Labor Day");
        if (federal)
            yield return (Nth(year, 10, DayOfWeek.Monday, 2), "Indigenous Peoples' Day (Columbus Day)");
        yield return (Shift(new DateOnly(year, 11, 11)), "Veterans Day");
        yield return (Nth(year, 11, DayOfWeek.Thursday, 4), "Thanksgiving Day");
        yield return (Shift(new DateOnly(year, 12, 25)), "Christmas Day");
    }

    private static DateOnly Nth(int year, int month, DayOfWeek day, int n)
    {
        var first = new DateOnly(year, month, 1);
        return first.AddDays(((int)day - (int)first.DayOfWeek + 7) % 7 + 7 * (n - 1));
    }

    private static DateOnly Last(int year, int month, DayOfWeek day)
    {
        var last = new DateOnly(year, month, 1).AddMonths(1).AddDays(-1);
        return last.AddDays(-(((int)last.DayOfWeek - (int)day + 7) % 7));
    }
}
