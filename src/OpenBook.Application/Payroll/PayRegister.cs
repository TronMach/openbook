using System.Globalization;
using System.Text.RegularExpressions;
using OpenBook.Application.Import;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>What a column of a pay register holds. Several columns may hold the same thing: their amounts add up.</summary>
public enum PayRegisterField
{
    /// <summary>Not used: a total, a rate, taxable wages, a year-to-date figure, or something OpenBook doesn't keep.</summary>
    Ignore,

    Employee,
    FirstName,
    LastName,

    /// <summary>The pay period's two dates in one column.</summary>
    Period,
    PeriodStart,
    PeriodEnd,
    PayDate,
    CheckNumber,

    RegularHours,
    OvertimeHours,

    /// <summary>Regular pay: hourly pay, a salary, and paid time off (vacation, sick, holiday).</summary>
    RegularPay,
    OvertimePay,
    Bonus,
    Commission,
    CashTips,
    ChargedTips,

    /// <summary>The gross pay as the file has it: a check on the columns, and the regular pay when no column has that.</summary>
    Gross,

    /// <summary>The net pay as the file has it: a check that no tax or deduction was missed.</summary>
    Net,

    /// <summary>Money paid back to the employee with the pay: not wages, so only the check on the net pay counts it.</summary>
    Reimbursement,

    FederalIncomeTax,
    SocialSecurity,
    Medicare,
    AdditionalMedicare,

    /// <summary>State income tax, whichever state the employee works in.</summary>
    StateIncomeTax,
    StateUnemploymentEmployee,
    WaPaidLeave,
    WaCares,

    Retirement401k,
    Retirement403b,
    Roth401k,
    Roth403b,
    HealthPremium,
    HsaContribution,
    AfterTaxDeduction,
    Garnishment,

    EmployerSocialSecurity,
    EmployerMedicare,
    Futa,

    /// <summary>State unemployment the employer pays, whichever state the employee works in.</summary>
    StateUnemployment,
    StateUnemploymentAssessment,
    WaPaidLeaveEmployer,
    EmployerRetirement,
    EmployerHsa,
    EmployerHealth,
}

/// <summary>A row of a pay register once its layout is evened out: one employee on one payday (or one line of it).</summary>
/// <param name="PeriodStart">Dates written above the row or the table, used when its own columns have none.</param>
public sealed record PayRegisterRow(int Line, IReadOnlyList<string> Cells, DateOnly? PeriodStart = null, DateOnly? PeriodEnd = null, DateOnly? PayDate = null);

/// <summary>A pay register as columns and rows, whatever way round the file had them.</summary>
public sealed record PayRegisterTable(IReadOnlyList<string> Headers, IReadOnlyList<PayRegisterRow> Rows)
{
    /// <summary>What each column looks like it holds, by its heading.</summary>
    public IReadOnlyList<PayRegisterField> Guesses { get; init; } = [];

    /// <summary>The columns were lines of a paycheck in the file, so "Hourly Rate" among them is pay and not a rate.</summary>
    public bool FromItems { get; init; }
}

/// <summary>One paycheck read from a pay register.</summary>
/// <param name="Amounts">Hours and amounts by what they are, added up.</param>
/// <param name="Problem">A cell that couldn't be read; null when all could.</param>
public sealed record RegisterPaycheck(int Line, string Name, DateOnly? PeriodStart, DateOnly? PeriodEnd, DateOnly? PayDate, string? CheckNumber,
    IReadOnlyDictionary<PayRegisterField, decimal> Amounts, string? Problem)
{
    public decimal this[PayRegisterField field] => Amounts.GetValueOrDefault(field);

    public bool Has(PayRegisterField field) => Amounts.ContainsKey(field);
}

/// <summary>
/// Reads a pay register or payroll summary from another payroll service (CSV, or an Excel file turned into CSV). No
/// service publishes its file's layout and each lets people choose columns, so nothing here is tied to one: columns are
/// known by the words in their headings, and the person can correct any of them. Three ways round are understood: a row
/// for each paycheck; a row for each line of a paycheck (a "payroll item" or "description" column); and pay items down
/// the side with employees across (QuickBooks' payroll summary). Social Security numbers are never read.
/// </summary>
public static partial class PayRegister
{
    public const int MaxRows = 20_000;
    public const int MaxColumns = 400;
    private const int HeaderWithin = 60;
    private const char NoBreakSpace = '\u00a0';

    private static readonly HashSet<string> ItemHeadings = ["payrollitem", "item", "itemname", "payitem", "earning", "earnings", "earningtype", "earningcode", "earningdescription", "paytype", "description", "code", "category", "earningordeduction", "earningdeductiontax"];
    private static readonly HashSet<string> AmountHeadings = ["amount", "currentamount", "current", "total", "totalamount"];

    public static PayRegisterTable Read(string text)
    {
        var records = Csv.Parse(text ?? "").Where(r => r.Fields.Any(f => !string.IsNullOrWhiteSpace(f))).ToList();
        if (records.Count < 2)
            throw new DomainException("payregister.empty", "This file has no rows of pay in it.");
        if (records.Count > MaxRows)
            throw new DomainException("payregister.too_long", $"This file has more than {MaxRows:N0} rows. Export fewer paydays at a time.");
        if (records.Any(r => r.Fields.Count > MaxColumns))
            throw new DomainException("payregister.too_wide", $"This file has more than {MaxColumns} columns.");
        var table = Long(records) ?? Wide(records) ?? Sideways(records)
            ?? throw new DomainException("payregister.not_recognised",
                "OpenBook couldn't find the pay in this file. It needs a row of headings with the employee's name and the pay and taxes under their own names, or a payroll summary with the employees across the top. Export the register with each tax and deduction in its own column, as CSV or Excel.");
        if (table.Rows.Count == 0)
            throw new DomainException("payregister.empty", "This file has headings but no rows of pay under them.");
        return table with { Guesses = GuessAll(table) };
    }

    // Layouts.

    /// <summary>A row for each paycheck, its pay and taxes in columns.</summary>
    private static PayRegisterTable? Wide(List<CsvRecord> records)
    {
        var header = -1;
        var best = 0;
        for (var i = 0; i < Math.Min(records.Count, HeaderWithin); i++)
        {
            var guesses = records[i].Fields.Select(f => Guess(f)).ToList();
            var known = guesses.Count(g => g != PayRegisterField.Ignore);
            if (guesses.Any(IsName) && guesses.Any(IsMoney) && known > best)
                (header, best) = (i, known);
        }

        if (header < 0)
            return null;
        var headers = Unique(records[header].Fields);
        var names = NameColumns(headers);
        var dates = new Dates();
        foreach (var above in records.Take(header))
            dates.Note(above);
        var rows = new List<PayRegisterRow>();
        foreach (var record in records.Skip(header + 1))
        {
            if (dates.Note(record) || IsHeaderAgain(record, records[header]))
                continue;
            var name = NameIn(record, names);
            if (name.Length > 0 && !IsTotal(record))
                rows.Add(dates.Row(record.Line, [.. record.Fields]));
        }

        return new PayRegisterTable(headers, rows);
    }

    /// <summary>A row for each line of a paycheck: the item's name in one column, its amount (and hours) in others.</summary>
    private static PayRegisterTable? Long(List<CsvRecord> records)
    {
        for (var i = 0; i < Math.Min(records.Count, HeaderWithin); i++)
        {
            var fields = records[i].Fields;
            var item = IndexOf(fields, ItemHeadings);
            var amount = IndexOf(fields, AmountHeadings);
            var guesses = fields.Select(f => Guess(f)).ToList();
            if (item < 0 || amount < 0 || !guesses.Any(IsName) || guesses.Any(g => g is PayRegisterField.FederalIncomeTax or PayRegisterField.SocialSecurity or PayRegisterField.Medicare))
                continue;
            var hours = guesses.FindIndex(g => g is PayRegisterField.RegularHours);
            if (hours < 0)
                hours = IndexOf(fields, ["qty", "quantity", "units", "totalhours"]);
            var kept = Enumerable.Range(0, fields.Count).Where(c => IsWhoOrWhen(guesses[c])).ToList();
            var names = NameColumns(fields);
            var dates = new Dates();
            foreach (var above in records.Take(i))
                dates.Note(above);
            var items = new List<string>();
            var checks = new List<(PayRegisterRow Row, Dictionary<string, decimal> Values)>();
            var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
            var last = kept.ToDictionary(c => c, _ => "");
            foreach (var record in records.Skip(i + 1))
            {
                if (dates.Note(record) || IsHeaderAgain(record, records[i]))
                    continue;
                // Reports grouped by employee write the name once: rows under it carry it down.
                if (NameIn(record, names) is { Length: > 0 } && !IsTotal(record))
                {
                    foreach (var c in kept)
                        last[c] = Cell(record, c);
                }

                var label = Cell(record, item);
                if (label.Length == 0 || IsTotal(record) || label.StartsWith("total", StringComparison.OrdinalIgnoreCase) || names.All(n => last.GetValueOrDefault(n, "").Length == 0))
                    continue;
                var cells = kept.Select(c => Cell(record, c) is { Length: > 0 } own ? own : last[c]).ToList();
                var key = string.Join('\u001f', cells);
                if (!byKey.TryGetValue(key, out var row))
                {
                    row = byKey[key] = checks.Count;
                    checks.Add((dates.Row(record.Line, cells), []));
                }

                void Put(string heading, string value)
                {
                    if (!Number(value, out var number) || number == 0m)
                        return;
                    if (!items.Contains(heading))
                        items.Add(heading);
                    var sum = checks[row].Values.GetValueOrDefault(heading) + number;
                    checks[row].Values[heading] = Math.Clamp(sum, -Money.MaxAmount, Money.MaxAmount);
                }

                Put(label, Cell(record, amount));
                if (hours >= 0 && Guess(label, item: true) is PayRegisterField.RegularPay or PayRegisterField.OvertimePay)
                    Put($"{label} (Hours)", Cell(record, hours));
            }

            if (items.Count > MaxColumns)
                throw new DomainException("payregister.too_wide", $"This file has more than {MaxColumns} kinds of pay, tax and deduction.");
            if (checks.Count == 0 || items.Count(x => IsMoney(Guess(x, item: true))) < 2)
                continue;
            return new PayRegisterTable(Unique([.. kept.Select(c => fields[c]), .. items]),
                [.. checks.Select(c => c.Row with { Cells = [.. c.Row.Cells, .. items.Select(x => c.Values.TryGetValue(x, out var v) ? v.ToString(CultureInfo.InvariantCulture) : "")] })]) { FromItems = true };
        }

        return null;
    }

    /// <summary>Pay items down the side and employees across: QuickBooks' payroll summary, each employee with hours, a rate and an amount, or only the amount.</summary>
    private static PayRegisterTable? Sideways(List<CsvRecord> records)
    {
        static int LabelAt(CsvRecord r) => r.Fields.ToList().FindIndex(f => !string.IsNullOrWhiteSpace(f));
        var items = records.Select((r, i) => (Record: r, Index: i, At: LabelAt(r))).Where(x => Guess(x.Record.Fields[x.At], item: true) is var g && (IsMoney(g) || g is PayRegisterField.RegularHours)
            && x.Record.Fields.Skip(x.At + 1).Any(f => Number(f, out _))).ToList();
        if (items.Count < 3)
            return null;
        var labelEnd = items.Max(x => x.At) + 1;
        var first = items[0].Index;
        // The names are on the last line above the first item with words over the figures; a line under them may say which are hours.
        var named = -1;
        for (var i = first - 1; i >= 0; i--)
        {
            var over = records[i].Fields.Skip(labelEnd).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (over.Count > 0 && over.Any(f => !Number(f, out _) && !IsFigureHeading(f) && !LooksLikeDates(f)))
            {
                named = i;
                break;
            }
        }

        if (named < 0)
            return null;
        var figures = records.Skip(named + 1).Take(first - named - 1).LastOrDefault(r => r.Fields.Skip(labelEnd).Any(IsFigureHeading));
        var people = new List<(string Name, int Column, bool Hours)>();
        var current = "";
        for (var c = labelEnd; c < records.Max(r => r.Fields.Count); c++)
        {
            if (Cell(records[named], c) is { Length: > 0 } name)
                current = name;
            if (current.Length == 0 || TotalWords().IsMatch(current))
                continue;
            var figure = figures is null ? "" : Csv.Normalize(Cell(figures, c));
            if (figure is not ("rate" or "payrate" or "hourlyrate"))
                people.Add((current, c, figure is "hours" or "hrs" or "qty"));
        }

        var dates = new Dates();
        foreach (var above in records.Take(first))
            dates.Note(above);
        var headers = new List<string> { "Employee" };
        var values = people.Select(p => p.Name).Distinct().ToDictionary(n => n, _ => new Dictionary<int, string>());
        var employer = false;
        foreach (var record in records.Skip(named + 1))
        {
            var at = LabelAt(record);
            var label = record.Fields[at].Trim();
            if (at >= labelEnd)
                continue;
            if (!record.Fields.Skip(labelEnd).Any(f => Number(f, out _)))
            {
                // A heading: the lines under "Employer taxes" are the employer's, though they're named like the employee's.
                employer = EmployerSection().IsMatch(label);
                continue;
            }

            var heading = employer && !EmployerWords().IsMatch(label) ? $"Employer {label}" : label;
            foreach (var hours in new[] { false, true })
            {
                var cells = people.Where(p => p.Hours == hours).Select(p => (p.Name, Value: Cell(record, p.Column))).Where(p => Number(p.Value, out var n) && n != 0m).ToList();
                if (cells.Count == 0 || hours && Guess(label, item: true) is not (PayRegisterField.RegularPay or PayRegisterField.OvertimePay))
                    continue;
                if (headers.Count >= MaxColumns)
                    throw new DomainException("payregister.too_wide", $"This file has more than {MaxColumns} kinds of pay, tax and deduction.");
                headers.Add(hours ? $"{heading} (Hours)" : heading);
                foreach (var (name, value) in cells)
                    values[name][headers.Count - 1] = value;
            }
        }

        return new PayRegisterTable(Unique(headers), [.. values.Where(v => v.Value.Count > 0)
            .Select(v => dates.Row(records[named].Line, [v.Key, .. Enumerable.Range(1, headers.Count - 1).Select(c => v.Value.GetValueOrDefault(c, ""))]))]) { FromItems = true };
    }

    /// <summary>Dates written on lines of their own: a pay period or a pay date over the table, or over each payroll in it.</summary>
    private sealed class Dates
    {
        private DateOnly? _start, _end, _paid;

        /// <summary>Takes the dates from a line that's about them; whether it was.</summary>
        public bool Note(CsvRecord record)
        {
            var filled = record.Fields.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (filled.Count > 6)
                return false;
            var line = string.Join(' ', filled);
            if (line.Length > 300)
                return false;
            var found = false;
            foreach (Match m in PeriodText().Matches(line))
            {
                if (TryDate(m.Groups[1].Value, out var start) && TryDate(m.Groups[2].Value, out var end) && end >= start)
                    (_start, _end, found) = (start, end, true);
            }

            foreach (Match m in PayDateText().Matches(line))
            {
                if (TryDate(m.Groups[1].Value, out var paid))
                    (_paid, found) = (paid, true);
            }

            return found;
        }

        public PayRegisterRow Row(int line, IReadOnlyList<string> cells) => new(line, cells, _start, _end, _paid);
    }

    // The paychecks.

    /// <summary>The paychecks in the rows, by what each column was said to hold. Rows for the same person and payday are added together.</summary>
    /// <param name="columns">What each column holds, in the table's order.</param>
    public static IReadOnlyList<RegisterPaycheck> Paychecks(PayRegisterTable table, IReadOnlyList<PayRegisterField> columns, out bool ambiguousDates)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        int At(PayRegisterField field) => columns.ToList().IndexOf(field);
        string Value(PayRegisterRow row, int column) => column >= 0 && column < row.Cells.Count ? Clean(row.Cells[column]) : "";
        var (name, first, lastName) = (At(PayRegisterField.Employee), At(PayRegisterField.FirstName), At(PayRegisterField.LastName));
        if (name < 0 && lastName < 0)
            throw new DomainException("payregister.no_name", "Choose which column has the employee's name.");
        var (period, start, end, paid, number) = (At(PayRegisterField.Period), At(PayRegisterField.PeriodStart), At(PayRegisterField.PeriodEnd), At(PayRegisterField.PayDate), At(PayRegisterField.CheckNumber));
        var written = table.Rows.SelectMany(r => new[] { Value(r, start), Value(r, end), Value(r, paid) }).Where(v => v.Length > 0).Select(DayOnly).ToList();
        ambiguousDates = false;
        var order = written.Count == 0 ? DateOrder.MonthFirst : StatementValues.DetectDateOrder(written, CultureInfo.CurrentCulture, out ambiguousDates);
        // Some services write what's taken out as negative amounts: a column that only has those is turned round.
        var money = Enumerable.Range(0, Math.Min(columns.Count, table.Headers.Count)).Where(c => IsMoney(columns[c]) || columns[c] is PayRegisterField.RegularHours or PayRegisterField.OvertimeHours).ToList();
        var negative = money.Where(c => IsTakenOrOwed(columns[c]) && table.Rows.Select(r => Number(Value(r, c), out var n) ? n : 0m).Where(n => n != 0m).ToList() is { Count: > 0 } all && all.All(n => n < 0m)).ToHashSet();

        var checks = new List<RegisterPaycheck>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in table.Rows)
        {
            var who = name >= 0 ? Value(row, name) : "";
            if (who.Length == 0 && lastName >= 0)
                who = $"{Value(row, first)} {Value(row, lastName)}".Trim();
            if (who.Length == 0)
                continue;
            string? problem = null;
            DateOnly? Date(int column, DateOnly? otherwise)
            {
                var text = Value(row, column);
                if (text.Length == 0)
                    return otherwise;
                if (StatementValues.TryParseDate(DayOnly(text), order, out var date))
                    return date;
                problem ??= $"\u201c{Short(text)}\u201d under {table.Headers[column]} isn't a date OpenBook can read.";
                return otherwise;
            }

            var (from, to, payDate) = (Date(start, row.PeriodStart), Date(end, row.PeriodEnd), Date(paid, row.PayDate));
            if (Value(row, period) is { Length: > 0 } both && TwoDates().Match(both) is { Success: true } two && TryDate(two.Groups[1].Value, out var a) && TryDate(two.Groups[2].Value, out var b))
                (from, to) = (a, b);
            var amounts = new Dictionary<PayRegisterField, decimal>();
            foreach (var c in money)
            {
                var text = Value(row, c);
                if (text.Length == 0)
                {
                    amounts.TryAdd(columns[c], 0m);
                    continue;
                }

                if (!Number(text, out var amount) || Math.Abs(amount) > Money.MaxAmount)
                {
                    problem ??= $"\u201c{Short(text)}\u201d under {table.Headers[c]} isn't an amount.";
                    continue;
                }

                amounts[columns[c]] = Bounded(amounts.GetValueOrDefault(columns[c]) + decimal.Round(negative.Contains(c) ? -amount : amount, 2, MidpointRounding.AwayFromZero));
            }

            var check = Value(row, number);
            var key = $"{Csv.Normalize(who)}|{from:O}|{to:O}|{payDate:O}|{check}";
            if (seen.TryGetValue(key, out var same))
            {
                var sum = new Dictionary<PayRegisterField, decimal>(checks[same].Amounts);
                foreach (var (field, amount) in amounts)
                    sum[field] = Bounded(sum.GetValueOrDefault(field) + amount);
                checks[same] = checks[same] with { Amounts = sum, Problem = checks[same].Problem ?? problem };
                continue;
            }

            seen[key] = checks.Count;
            checks.Add(new RegisterPaycheck(row.Line, who, from, to, payDate, check.Length == 0 ? null : Short(check), amounts, problem));
        }

        return checks;
    }

    private static decimal Bounded(decimal amount) => Math.Clamp(amount, -Money.MaxAmount, Money.MaxAmount);

    // What a heading means.

    private static List<PayRegisterField> GuessAll(PayRegisterTable table)
    {
        var headers = table.Headers;
        var guesses = headers.Select(h => Guess(h, table.FromItems)).ToList();
        // The same tax twice: the second is the employer's half.
        void Twice(PayRegisterField employee, PayRegisterField employer)
        {
            var at = guesses.FindIndex(g => g == employee);
            var again = at < 0 ? -1 : guesses.FindIndex(at + 1, g => g == employee);
            if (again >= 0 && !guesses.Contains(employer) && Csv.Normalize(headers[at]) == Csv.Normalize(RepeatMark().Replace(headers[again], "")))
                guesses[again] = employer;
        }

        Twice(PayRegisterField.SocialSecurity, PayRegisterField.EmployerSocialSecurity);
        Twice(PayRegisterField.Medicare, PayRegisterField.EmployerMedicare);
        // The whole gross and the net pay itself, where a subtotal or the check's own amount is there too.
        void Prefer(PayRegisterField field, string words)
        {
            if (headers.ToList().FindIndex(h => Csv.Normalize(h).Contains(words, StringComparison.Ordinal)) is var best and >= 0 && guesses[best] == field)
            {
                for (var i = 0; i < guesses.Count; i++)
                {
                    if (guesses[i] == field && i != best)
                        guesses[i] = PayRegisterField.Ignore;
                }
            }
        }

        Prefer(PayRegisterField.Gross, "totalgross");
        Prefer(PayRegisterField.Net, "netpay");
        // A plain "Hours" beside hours of a kind is their total.
        if (guesses.Count(g => g is PayRegisterField.RegularHours or PayRegisterField.OvertimeHours) > 1
            && headers.ToList().FindIndex(h => Csv.Normalize(h) is "hours" or "hrs" or "hoursworked") is var plain and >= 0)
            guesses[plain] = PayRegisterField.Ignore;
        // Only one column can say who, when and which check, and the gross and net are one figure each.
        foreach (var single in new[]
        {
            PayRegisterField.Employee, PayRegisterField.FirstName, PayRegisterField.LastName, PayRegisterField.Period, PayRegisterField.PeriodStart, PayRegisterField.PeriodEnd, PayRegisterField.PayDate,
            PayRegisterField.CheckNumber, PayRegisterField.Gross, PayRegisterField.Net,
        })
        {
            for (int i = 0, found = 0; i < guesses.Count; i++)
            {
                if (guesses[i] == single && found++ > 0)
                    guesses[i] = PayRegisterField.Ignore;
            }
        }

        // First and last names in their own columns say more than a column called "employee" that may hold a number.
        if (guesses.Contains(PayRegisterField.LastName) && guesses.Contains(PayRegisterField.FirstName) && guesses.IndexOf(PayRegisterField.Employee) is var whole and >= 0)
            guesses[whole] = PayRegisterField.Ignore;
        return guesses;
    }

    /// <summary>What a heading's words say its column holds.</summary>
    /// <param name="item">It names a line of pay ("Hourly Rate" is then hourly pay, not a rate).</param>
    public static PayRegisterField Guess(string? heading, bool item = false)
    {
        var text = Clean(heading);
        if (text.Length is 0 or > 120)
            return PayRegisterField.Ignore;
        var original = Words().Matches(text).Select(m => m.Value).ToList();
        var words = original.Select(w => w.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var all = string.Concat(original).ToLowerInvariant();
        bool Has(params string[] any) => any.Any(words.Contains);
        bool In(params string[] any) => any.Any(a => all.Contains(a, StringComparison.Ordinal));

        if (Has("ssn", "ytd", "taxable", "subject", "basis", "ein", "id", "department", "dept", "location", "title", "status", "frequency") || In("yeartodate", "socialsecuritynumber", "wagebase", "lastfour", "last4"))
            return PayRegisterField.Ignore;
        if (Has("total", "totals", "subtotal") && !Has("gross", "net") || text.Contains('#', StringComparison.Ordinal) && !Has("check", "cheque"))
            return PayRegisterField.Ignore;

        // Who, when and which check.
        if (all is "employee" or "employeename" or "name" or "employeefullname" or "fullname" or "payee" or "worker" or "workername" or "teammember" or "legalname")
            return PayRegisterField.Employee;
        if (In("firstname", "givenname"))
            return PayRegisterField.FirstName;
        if (In("lastname", "surname", "familyname"))
            return PayRegisterField.LastName;
        var period = Has("period") || In("payperiod", "payrollperiod");
        if (period && Has("start", "begin", "beginning", "begins", "from", "starting") || all is "startdate" or "begindate" or "fromdate" or "periodbegin")
            return PayRegisterField.PeriodStart;
        if (period && Has("end", "ending", "ends", "to", "through", "thru") || all is "enddate" or "todate" or "weekending" or "periodending")
            return PayRegisterField.PeriodEnd;
        if (all is "payperiod" or "period" or "payrollperiod" or "payperioddates" or "perioddates" or "daterange")
            return PayRegisterField.Period;
        if (Has("date", "day", "payday") && Has("pay", "check", "cheque", "payroll", "paycheck", "payment", "payday", "paid") || all is "date" or "payday" or "paydate" or "checkdate")
            return PayRegisterField.PayDate;
        if (Has("check", "cheque", "paycheck") && Has("number", "no", "num") || all is "num" or "checknumber" or "checkno" or "check")
            return PayRegisterField.CheckNumber;

        var employer = Has("employer", "er", "company", "co") || In("employerpaid", "companypaid");
        var employee = Has("employee", "ee");
        var hours = Has("hours", "hrs") || Has("hour", "hr") && !Has("rate");

        // Taxes.
        var wagesOf = Has("wages", "wage", "earnings") && !Has("tax", "withholding", "withheld");
        var security = In("socialsecurity", "socsec", "oasdi") || Has("ss", "fss", "ssee", "sser") || Has("soc") && Has("sec");
        if (security)
            return wagesOf || hours ? PayRegisterField.Ignore : employer || Has("sser") ? PayRegisterField.EmployerSocialSecurity : PayRegisterField.SocialSecurity;
        if (In("medicare") || Has("med", "medi", "medee", "meder", "fmed") && (employer || employee || Has("tax", "fica", "medee", "meder", "fmed")))
        {
            if (wagesOf || hours)
                return PayRegisterField.Ignore;
            return Has("additional", "addl", "add", "surtax", "surcharge") ? PayRegisterField.AdditionalMedicare
                : employer || Has("meder") ? PayRegisterField.EmployerMedicare : PayRegisterField.Medicare;
        }

        var jobless = Has("unemployment", "unemp", "unemploy", "ui", "sui", "suta", "sutaer", "suier", "futa", "futaer", "fui") || In("unemployment");
        if (jobless)
        {
            if (wagesOf || hours)
                return PayRegisterField.Ignore;
            if (Has("futa", "futaer", "fui", "federal", "fed"))
                return PayRegisterField.Futa;
            return employee && !employer ? PayRegisterField.StateUnemploymentEmployee : PayRegisterField.StateUnemployment;
        }

        if (Has("assessment", "surcharge") || In("careerenhancement", "investmentfee"))
            return PayRegisterField.StateUnemploymentAssessment;
        if (Has("cares") || In("wacares", "longtermcare") && Has("wa", "washington"))
            return PayRegisterField.WaCares;
        if (Has("pfml") || In("paidfamily"))
            return employer ? PayRegisterField.WaPaidLeaveEmployer : PayRegisterField.WaPaidLeave;
        var taxWords = Has("tax", "taxes", "income", "withholding", "withheld", "wh", "wt", "mwt", "pit", "itw");
        if (Has("fit", "fitw", "fwt", "fitwh", "fedwt") || Has("federal", "fed") && taxWords)
            return wagesOf || hours ? PayRegisterField.Ignore : PayRegisterField.FederalIncomeTax;
        var stateNamed = Has("state", "sit", "swt", "sitw") || original.Any(IsStateCode) || StateNames().IsMatch(text);
        if (Has("sit", "swt", "sitw") || stateNamed && taxWords)
            return wagesOf || hours || Has("local", "city", "county") ? PayRegisterField.Ignore : PayRegisterField.StateIncomeTax;

        // Deductions and what the employer pays beside them.
        var matched = employer || Has("match", "matching");
        if (In("401k"))
            return matched ? PayRegisterField.EmployerRetirement : Has("roth") ? PayRegisterField.Roth401k : PayRegisterField.Retirement401k;
        if (In("403b"))
            return matched ? PayRegisterField.EmployerRetirement : Has("roth") ? PayRegisterField.Roth403b : PayRegisterField.Retirement403b;
        if (Has("hsa") || In("healthsavings"))
            return matched ? PayRegisterField.EmployerHsa : PayRegisterField.HsaContribution;
        if (Has("health", "medical", "dental", "vision") || In("section125", "cafeteria"))
            return employer ? PayRegisterField.EmployerHealth : PayRegisterField.HealthPremium;
        if (Has("garnishment", "garnishments", "levy", "lien") || In("childsupport", "wageattachment"))
            return PayRegisterField.Garnishment;
        if (In("reimburse", "expensereport", "mileagepaid"))
            return PayRegisterField.Reimbursement;

        // Totals: only the gross and the net are any use, as a check.
        if (Has("gross"))
            return hours || Has("adjusted", "less") ? PayRegisterField.Ignore : PayRegisterField.Gross;
        if (Has("net") || In("takehome", "checkamount", "directdepositamount"))
            return PayRegisterField.Net;
        if (Has("total", "totals", "subtotal", "cost", "deductions", "contributions", "adjustments"))
            return PayRegisterField.Ignore;
        if (Has("dues", "union", "loan", "advance", "charity", "donation", "uniform", "life", "disability", "aflac", "parking", "deduction") || In("aftertax", "posttax"))
            return employer ? PayRegisterField.Ignore : PayRegisterField.AfterTaxDeduction;

        // Pay.
        if (Has("tips", "tip"))
            return hours ? PayRegisterField.Ignore : Has("cash", "reported", "declared") ? PayRegisterField.CashTips : PayRegisterField.ChargedTips;
        if (Has("overtime", "ot", "doubletime", "dt") || In("overtime", "doubletime"))
            return hours ? PayRegisterField.OvertimeHours : Has("rate") && !item ? PayRegisterField.Ignore : PayRegisterField.OvertimePay;
        if (Has("bonus", "bonuses"))
            return hours ? PayRegisterField.Ignore : PayRegisterField.Bonus;
        if (Has("commission", "commissions"))
            return hours ? PayRegisterField.Ignore : PayRegisterField.Commission;
        if (Has("regular", "reg", "salary", "hourly", "wages", "vacation", "sick", "holiday", "pto", "bereavement", "jury", "training") || In("timeoff", "basepay", "straighttime"))
            return hours ? PayRegisterField.RegularHours : Has("rate") && !item || Has("balance", "accrued", "available") ? PayRegisterField.Ignore : PayRegisterField.RegularPay;
        return all is "hours" or "hoursworked" or "hrs" ? PayRegisterField.RegularHours : PayRegisterField.Ignore;
    }

    /// <summary>The paycheck line a column's amounts go on, for an employee who works in <paramref name="workState"/>; null for hours, names, dates and checks.</summary>
    public static PayLineKind? LineFor(PayRegisterField field, string workState) => field switch
    {
        PayRegisterField.StateIncomeTax => workState == PayrollStates.Georgia ? PayLineKind.GeorgiaIncomeTax : PayLineKind.StateIncomeTax,
        PayRegisterField.StateUnemployment => workState == PayrollStates.Georgia ? PayLineKind.GeorgiaSuta : PayLineKind.StateUnemployment,
        PayRegisterField.StateUnemploymentAssessment => workState == PayrollStates.Georgia ? PayLineKind.GeorgiaSutaAssessment : PayLineKind.StateUnemploymentAssessment,
        >= PayRegisterField.FederalIncomeTax => Enum.TryParse<PayLineKind>(field.ToString(), out var kind) ? kind : null,
        _ => null,
    };

    public static bool IsName(PayRegisterField field) => field is PayRegisterField.Employee or PayRegisterField.LastName;

    /// <summary>An amount of money: pay, a tax, a deduction, or the gross or net to check against.</summary>
    public static bool IsMoney(PayRegisterField field) => field >= PayRegisterField.RegularPay;

    private static bool IsWhoOrWhen(PayRegisterField field) => field is >= PayRegisterField.Employee and <= PayRegisterField.CheckNumber;

    /// <summary>A tax or deduction, or what the employer owes: written as a negative amount by some services.</summary>
    private static bool IsTakenOrOwed(PayRegisterField field) => field >= PayRegisterField.FederalIncomeTax;

    // Reading cells.

    private static string Clean(string? text) => (text ?? "").Replace(NoBreakSpace, ' ').Trim();

    private static string Cell(CsvRecord record, int column) => column >= 0 && column < record.Fields.Count ? Clean(record.Fields[column]) : "";

    private static string Short(string text) => text.Length <= 40 ? text : text[..39] + "\u2026";

    /// <summary>An amount or hours; a dash alone, which reports use for nothing, is zero.</summary>
    private static bool Number(string? text, out decimal number)
    {
        var value = Clean(text);
        number = 0m;
        if (value is "-" or "\u2013" or "\u2014" or "$ -" or "$-" or "- 0 -" or "-0-")
            return true;
        // Hours to four places, and the long decimals a spreadsheet keeps.
        if (value.Length < 40 && ManyDecimals().IsMatch(value) && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out number))
        {
            number = decimal.Round(number, 2, MidpointRounding.AwayFromZero);
            return Math.Abs(number) <= Money.MaxAmount;
        }

        return value.Length is > 0 and < 40 && value.Any(char.IsAsciiDigit) && !value.Contains('/', StringComparison.Ordinal) && StatementValues.TryParseAmount(value, out number);
    }

    /// <summary>The date in a cell that may have a time behind it ("1/16/2026 0:00", as Excel writes dates).</summary>
    private static string DayOnly(string text) => Clean(text).Split(' ', 'T') is [var day, var rest, ..] && day.Length >= 6 && rest.Contains(':', StringComparison.Ordinal) ? day : Clean(text);

    private static bool TryDate(string text, out DateOnly date) =>
        StatementValues.TryParseDate(text, text.Length > 4 && text[4] == '-' ? DateOrder.YearFirst : DateOrder.MonthFirst, out date)
        || DateOnly.TryParse(text, CultureInfo.GetCultureInfo("en-US"), out date);

    private static bool LooksLikeDates(string text) => OneDate().IsMatch(text);

    private static bool IsFigureHeading(string text) => Csv.Normalize(text) is "hours" or "hrs" or "qty" or "rate" or "amount" or "payrate" or "hourlyrate";

    private static bool IsHeaderAgain(CsvRecord record, CsvRecord header) =>
        record.Fields.Count(f => f.Trim().Length > 0) > 1 && record.Fields.Select(f => f.Trim()).SequenceEqual(header.Fields.Select(f => f.Trim()), StringComparer.OrdinalIgnoreCase);

    private static bool IsTotal(CsvRecord record) => record.Fields.FirstOrDefault(f => f.Trim().Length > 0) is { } first && TotalWords().IsMatch(first.Trim());

    private static List<int> NameColumns(IReadOnlyList<string> headers) =>
        [.. Enumerable.Range(0, headers.Count).Where(c => IsName(Guess(headers[c])) || Guess(headers[c]) == PayRegisterField.FirstName)];

    private static string NameIn(CsvRecord record, List<int> columns) => string.Concat(columns.Select(c => Cell(record, c)));

    private static int IndexOf(IReadOnlyList<string> fields, HashSet<string> names) => fields.ToList().FindIndex(f => names.Contains(Csv.Normalize(f)));

    /// <summary>Headings made different from each other, and named when blank.</summary>
    private static List<string> Unique(IReadOnlyList<string> headings)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        for (var i = 0; i < headings.Count; i++)
        {
            var heading = Clean(headings[i]).ReplaceLineEndings(" ");
            heading = heading.Length == 0 ? $"Column {i + 1}" : heading.Length > 100 ? heading[..100] : heading;
            var name = heading;
            for (var n = 2; !used.Add(name); n++)
                name = $"{heading} [{n}]";
            result.Add(name);
        }

        return result;
    }

    private static readonly HashSet<string> StateCodes =
    [
        "AL", "AK", "AZ", "AR", "CA", "CO", "CT", "DE", "DC", "FL", "GA", "HI", "ID", "IL", "IN", "IA", "KS", "KY", "LA", "ME", "MD", "MA", "MI", "MN", "MS", "MO", "MT", "NE", "NV", "NH", "NJ", "NM", "NY",
        "NC", "ND", "OH", "OK", "OR", "PA", "RI", "SC", "SD", "TN", "TX", "UT", "VT", "VA", "WA", "WV", "WI", "WY",
    ];

    private static bool IsStateCode(string word) => StateCodes.Contains(word);

    private const string DatePattern = @"(\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|\d{4}-\d{2}-\d{2}|(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]{0,6}\.? \d{1,2},? \d{4})";
    private const int MatchTimeout = 1000;

    [GeneratedRegex(DatePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex OneDate();

    [GeneratedRegex(DatePattern + @"\s{0,3}(?:-|\u2013|to|through|thru)\s{0,3}" + DatePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex TwoDates();

    [GeneratedRegex(@"period[^0-9]{0,30}?" + DatePattern + @"\s{0,3}(?:-|\u2013|to|through|thru)\s{0,3}" + DatePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex PeriodText();

    [GeneratedRegex(@"(?:pay ?day|pay ?date|check date|payment date)[^0-9]{0,12}?" + DatePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex PayDateText();

    [GeneratedRegex(@"^-?[\d,]{0,20}\.\d{3,}$", RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex ManyDecimals();

    [GeneratedRegex(@"[A-Za-z]+|\d+[A-Za-z]?", RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex Words();

    [GeneratedRegex(@"^(grand |report |company |payroll |sub)?-?totals?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex TotalWords();

    [GeneratedRegex(@"\b(employer|company)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex EmployerWords();

    [GeneratedRegex(@"\b(employer|company)\b.*\b(tax|taxes|contribution|contributions|cost|paid)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex EmployerSection();

    [GeneratedRegex(@"\b(Alabama|Alaska|Arizona|Arkansas|California|Colorado|Connecticut|Delaware|Georgia|Hawaii|Idaho|Illinois|Indiana|Iowa|Kansas|Kentucky|Louisiana|Maine|Maryland|Massachusetts|Michigan|Minnesota|Mississippi|Missouri|Montana|Nebraska|New Jersey|New Mexico|New York|North Carolina|North Dakota|Ohio|Oklahoma|Oregon|Pennsylvania|Rhode Island|South Carolina|Utah|Vermont|Virginia|West Virginia|Wisconsin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex StateNames();

    [GeneratedRegex(@" \[\d+\]$", RegexOptions.CultureInvariant, MatchTimeout)]
    private static partial Regex RepeatMark();
}
