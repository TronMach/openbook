using System.Globalization;
using OpenBook.Application.Import;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Banking;

/// <summary>A bank's CSV with its columns worked out.</summary>
/// <param name="Body">The transactions' records, without the header and what stood above it.</param>
/// <param name="Names">What to call each column: its heading, or "Column 3 (first value)".</param>
/// <param name="Shape">See <see cref="BankCsvLayout.Shape"/>.</param>
/// <param name="Guessed">The file has no header, and the columns are what their contents look like.</param>
public sealed record BankCsvFile(IReadOnlyList<CsvRecord> Body, BankCsvColumns Columns, IReadOnlyList<string> Names, string Shape, bool Guessed);

/// <summary>
/// Finds which column of a bank's CSV holds the date, the money and the words: by its headings, as someone chose, or for a
/// file without headings (Wells Fargo's) by what the columns hold.
/// </summary>
public static class BankCsv
{
    private static readonly string[] DateHeaders = ["date", "transactiondate", "posteddate", "postingdate", "transdate", "bookingdate", "valuedate"];
    private static readonly string[] PayeeHeaders = ["payee", "name", "merchant", "counterparty", "payeename"];
    private static readonly string[] DescriptionHeaders =
        ["description", "details", "transactiondescription", "narrative", "particulars", "fulldescription", "originaldescription", "bankdescription"];
    private static readonly string[] MemoHeaders = ["memo", "notes", "note"];
    private static readonly string[] AmountHeaders = ["amount", "transactionamount", "value"];
    private static readonly string[] OutHeaders = ["debit", "debitamount", "withdrawal", "withdrawals", "withdrawalamount", "moneyout", "paidout", "charge", "charges"];
    private static readonly string[] InHeaders = ["credit", "creditamount", "deposit", "deposits", "depositamount", "moneyin", "paidin", "payment", "payments"];
    private static readonly string[] ReferenceHeaders =
        ["checknumber", "check", "checkno", "chequenumber", "cheque", "checkorslip", "reference", "ref", "refnumber", "referencenumber", "number", "num"];
    private static readonly string[] DirectionHeaders =
        ["transactiontype", "type", "debitcredit", "creditdebit", "debitorcredit", "creditordebit", "creditdebitindicator", "debitcreditindicator", "drcr", "crdr", "indicator", "details"];

    private static readonly HashSet<string> OutWords = ["debit", "dr", "d", "dbit", "withdrawal", "check", "purchase", "fee"];
    private static readonly HashSet<string> InWords = ["credit", "cr", "c", "deposit", "interest", "refund"];

    /// <summary>The file read with <paramref name="chosen"/> columns, or null: its own headings, else what its columns hold.</summary>
    public static BankCsvFile Read(IReadOnlyList<CsvRecord> records, BankCsvColumns? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
            throw new DomainException("import.empty", "The file needs a header row and at least one transaction.");
        if (chosen is not null)
            return Chosen(records, chosen);
        if (HeaderAt(records) is { } at)
            return ByHeadings(records, at);
        if (Guess(records) is { } guess)
            return Without(records, guess, guessed: true);

        var names = records[0].Fields.Select(Csv.Normalize).ToHashSet();
        if (!DateHeaders.Any(names.Contains))
            throw new DomainException("import.no_date_column", "The file needs a date column (\"Date\").");
        throw new DomainException("import.no_amount_column",
            "The file needs an \"Amount\" column, or both money-out and money-in columns (e.g. \"Debit\" and \"Credit\").");
    }

    /// <summary>What the file's columns are called and its first lines, for choosing which is which.</summary>
    public static (IReadOnlyList<string> Names, bool HasHeader, IReadOnlyList<IReadOnlyList<string>> Sample) Look(IReadOnlyList<CsvRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
            return ([], false, []);
        var start = HeaderAt(records) ?? Widest(records);
        // A first line with a date in it is a transaction, not headings.
        var header = !records[start].Fields.Any(IsDate);
        return (Names(records, start, header), header, [.. records.Skip(start).Take(4).Select(r => r.Fields)]);
    }

    /// <summary>The shape of the file with and without a heading line, to find a layout chosen before.</summary>
    public static string Shape(IReadOnlyList<CsvRecord> records, bool hasHeader)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
            return "";
        var start = HeaderAt(records) ?? Widest(records);
        var fields = records[start].Fields;
        var shape = hasHeader ? string.Join('|', fields.Select(Csv.Normalize)) : string.Create(CultureInfo.InvariantCulture, $"#{fields.Count}");
        return shape.Length <= BankCsvLayout.MaxShape ? shape : shape[..BankCsvLayout.MaxShape];
    }

    /// <summary>
    /// Whether every line says debit or credit in the column, and at least one says debit: then an amount without a sign
    /// takes it from there.
    /// </summary>
    public static bool SaysDirection(IReadOnlyList<CsvRecord> body, int column)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body.Count > 0 && body.All(r => IsOut(Field(r, column)) is not null) && body.Any(r => IsOut(Field(r, column)) == true);
    }

    /// <summary>True for a word that means money out, false for one that means money in, null for anything else.</summary>
    public static bool? IsOut(string? text)
    {
        if (text is null)
            return null;
        var word = Csv.Normalize(text);
        return OutWords.Contains(word) ? true : InWords.Contains(word) ? false : null;
    }

    public static string? Field(CsvRecord record, int? column)
    {
        ArgumentNullException.ThrowIfNull(record);
        return column is { } c && c >= 0 && c < record.Fields.Count && record.Fields[c].Length > 0 ? record.Fields[c] : null;
    }

    private static int? HeaderAt(IReadOnlyList<CsvRecord> records)
    {
        // A bank may put its own lines (account, balance, dates) above the header: start at the first that looks like one.
        for (var i = 0; i < Math.Min(20, records.Count); i++)
        {
            var names = records[i].Fields.Select(Csv.Normalize).ToHashSet();
            if (DateHeaders.Any(names.Contains) && (AmountHeaders.Any(names.Contains) || (OutHeaders.Any(names.Contains) && InHeaders.Any(names.Contains))))
                return i;
        }

        return null;
    }

    /// <summary>The first of the top lines with as many columns as any: lines above the transactions have fewer.</summary>
    private static int Widest(IReadOnlyList<CsvRecord> records)
    {
        var most = 0;
        for (var i = 1; i < Math.Min(20, records.Count); i++)
        {
            if (records[i].Fields.Count > records[most].Fields.Count)
                most = i;
        }

        return most;
    }

    private static BankCsvFile ByHeadings(IReadOnlyList<CsvRecord> records, int at)
    {
        var body = records.Skip(at + 1).ToList();
        var header = records[at].Fields.Select(Csv.Normalize).ToList();
        // In the order of the names, not the file: Chase has "Details" (DEBIT or CREDIT) before "Description".
        int? Col(string[] names) => names.Select(n => header.IndexOf(n)).Where(i => i >= 0).Cast<int?>().FirstOrDefault();

        var amount = Col(AmountHeaders);
        var payee = Col(PayeeHeaders);
        var description = Col(DescriptionHeaders);
        // With a payee column the description is the memo; without one, a second description-like column is.
        var second = DescriptionHeaders.Select(n => header.IndexOf(n)).Where(i => i >= 0 && i != description).Cast<int?>().FirstOrDefault();
        // Only for amounts without a sign of their own: Chase's "Details" repeats what the sign says.
        var direction = amount is { } a && !body.Any(r => TryReadAmount(Field(r, a), out var v, out var marked) && (marked || v < 0m))
            ? DirectionHeaders.Select(n => header.IndexOf(n)).Where(i => i >= 0 && SaysDirection(body, i)).Cast<int?>().FirstOrDefault()
            : null;
        var columns = new BankCsvColumns(true, Col(DateHeaders)!.Value, amount, amount is null ? Col(OutHeaders) : null, amount is null ? Col(InHeaders) : null,
            direction, payee ?? (description == direction ? second : description), Col(ReferenceHeaders),
            Col(MemoHeaders) ?? (payee is not null ? description : second == direction ? null : second));
        return new BankCsvFile(body, columns, Names(records, at, header: true), Shape(records, hasHeader: true), Guessed: false);
    }

    private static BankCsvFile Chosen(IReadOnlyList<CsvRecord> records, BankCsvColumns columns)
    {
        BankCsvLayout.Check(columns);
        var start = HeaderAt(records) ?? Widest(records);
        var width = records.Max(r => r.Fields.Count);
        int?[] all = [columns.Date, columns.Amount, columns.MoneyOut, columns.MoneyIn, columns.Direction, columns.Payee, columns.Reference, columns.Memo];
        if (all.Any(c => c >= width))
            throw new DomainException("import.column_unknown", "Choose columns the file has.");
        return columns.HasHeader
            ? new BankCsvFile([.. records.Skip(start + 1)], columns, Names(records, start, header: true), Shape(records, hasHeader: true), Guessed: false)
            : Without(records, columns, guessed: false);
    }

    private static BankCsvFile Without(IReadOnlyList<CsvRecord> records, BankCsvColumns columns, bool guessed)
    {
        var start = Widest(records);
        return new BankCsvFile([.. records.Skip(start)], columns, Names(records, start, header: false), Shape(records, hasHeader: false), guessed);
    }

    private static List<string> Names(IReadOnlyList<CsvRecord> records, int start, bool header)
    {
        var fields = records[start].Fields;
        var names = new List<string>(fields.Count);
        for (var i = 0; i < fields.Count; i++)
        {
            var example = Field(records[start], i) ?? records.Skip(start).Take(20).Select(r => Field(r, i)).FirstOrDefault(f => f is not null);
            if (example?.Length > 30)
                example = example[..30] + "…";
            names.Add(header && fields[i].Length > 0 ? fields[i]
                : string.Create(CultureInfo.InvariantCulture, $"Column {i + 1}") + (example is null ? "" : $" ({example})"));
        }

        return names;
    }

    /// <summary>The columns of a file without headings, by what they hold; null when it has no column of dates or of money.</summary>
    private static BankCsvColumns? Guess(IReadOnlyList<CsvRecord> records)
    {
        var start = Widest(records);
        var width = records[start].Fields.Count;
        var body = records.Skip(start).Where(r => r.Fields.Count == width).ToList();
        // Headings nobody here knows: their first line has no date, and which column is which is for the person to say.
        if (width > BankCsvLayout.MaxColumns || body.Count == 0 || !body[0].Fields.Any(IsDate))
            return null;
        bool Most(int column, Func<string, bool> fits, bool blanks = false)
        {
            var values = body.Select(r => r.Fields[column]).Where(f => f.Length > 0).ToList();
            return values.Count > 0 && (blanks || values.Count == body.Count) && values.Count(fits) * 10 >= values.Count * 9;
        }

        var all = Enumerable.Range(0, width).ToList();
        if (all.Where(c => Most(c, IsDate)).Cast<int?>().FirstOrDefault() is not { } date)
            return null;
        // Money has cents: a column of whole numbers is more likely check or account numbers.
        var money = all.Where(c => c != date && Most(c, IsMoney, blanks: true)).ToList();
        int? amount = null, moneyOut = null, moneyIn = null;
        if (money.Where(c => body.All(r => r.Fields[c].Length > 0)).Cast<int?>().FirstOrDefault() is { } whole
            && !(money.Count > 1 && money[0] < whole && OneOfTwo(body, money[0], money[1])))
            amount = whole;
        else if (money.Count > 1 && OneOfTwo(body, money[0], money[1]))
            (moneyOut, moneyIn) = (money[0], money[1]);
        else
            return null;

        var direction = amount is not null && !body.Any(r => TryReadAmount(r.Fields[amount.Value], out var v, out var marked) && (marked || v < 0m))
            ? all.Where(c => c != date && c != amount && SaysDirection(body, c)).Cast<int?>().FirstOrDefault()
            : null;
        var rest = all.Where(c => c != date && !money.Contains(c) && c != direction).ToList();
        var payee = rest.Select(c => (Column: c, Letters: body.Sum(r => (long)r.Fields[c].Count(char.IsLetter))))
            .Where(c => c.Letters > 0).OrderByDescending(c => c.Letters).Select(c => (int?)c.Column).FirstOrDefault();
        var reference = rest.Where(c => c != payee && Most(c, f => f.Length <= 15 && f.All(char.IsAsciiDigit), blanks: true)).Cast<int?>().FirstOrDefault();
        return new BankCsvColumns(false, date, amount, moneyOut, moneyIn, direction, payee, reference, null);
    }

    /// <summary>Each line has money in one of the two columns and not in the other.</summary>
    private static bool OneOfTwo(List<CsvRecord> body, int a, int b) => body.All(r => (r.Fields[a].Length > 0) != (r.Fields[b].Length > 0));

    private static bool IsDate(string text) => Enum.GetValues<DateOrder>().Any(o => StatementValues.TryParseDate(text, o, out _)) && !text.All(char.IsAsciiDigit);

    private static bool IsMoney(string text) =>
        TryReadAmount(text, out _, out _) && (text.Contains('.', StringComparison.Ordinal) || text.Contains(',', StringComparison.Ordinal));

    /// <summary>An amount, with "DR" or "CR" after it read as its sign (<paramref name="marked"/>): "2,120.37 DR" is money out.</summary>
    public static bool TryReadAmount(string? text, out decimal amount, out bool marked)
    {
        marked = false;
        if (StatementValues.TryParseAmount(text, out amount))
            return true;
        var value = text?.Trim() ?? "";
        var letters = 0;
        while (letters < value.Length && char.IsAsciiLetter(value[^(letters + 1)]))
            letters++;
        if (letters is 0 or > 6 || IsOut(value[^letters..]) is not { } isOut || !StatementValues.TryParseAmount(value[..^letters], out amount) || amount < 0m)
        {
            amount = 0m;
            return false;
        }

        marked = true;
        amount = isOut ? -amount : amount;
        return true;
    }
}
