using OpenBook.Domain.Common;

namespace OpenBook.Application.Import;

/// <summary>
/// QuickBooks' own reports of what's unpaid (Open Invoices and Unpaid Bills, Desktop's and Online's), saved as CSV or Excel:
/// a title, the column names, then each customer's or vendor's name on a line of its own with their documents under it and a
/// total after. Turned into a plain list with the name on every line.
/// </summary>
public static class GroupedReport
{
    /// <summary>The report's documents under Customer or Vendor, Number, Date, Due date and Open balance; null for any other file.</summary>
    /// <param name="leftOut">How many lines were credits, payments or something else that isn't an invoice or bill, and what they came to.</param>
    public static IReadOnlyList<CsvRecord>? Flatten(string csv, string party, out (int Count, decimal Amount) leftOut)
    {
        leftOut = default;
        var records = Csv.Parse(csv);
        var at = -1;
        Dictionary<string, int> columns = [];
        for (var i = 0; i < Math.Min(20, records.Count) && at < 0; i++)
        {
            columns = [];
            foreach (var (name, c) in records[i].Fields.Select((f, c) => (Csv.Normalize(f), c)))
                columns.TryAdd(name, c);
            if (columns.ContainsKey("openbalance") && Column("date") is not null && (Column("type") ?? Column("transactiontype")) is not null
                && Column("customer") is null && Column("vendor") is null && Column("customerfullname") is null)
                at = i;
        }

        int? Column(string name) => columns.TryGetValue(name, out var c) ? c : null;
        if (at < 0)
            return null;

        var (balance, date) = (Column("openbalance")!.Value, Column("date") ?? 0);
        var type = (Column("type") ?? Column("transactiontype"))!.Value;
        var number = Column("num") ?? Column("no") ?? Column("number");
        var due = Column("duedate");
        var found = new List<CsvRecord> { new(records[at].Line, [party, "Number", "Date", "Due date", "Open balance"]) };
        // A customer's job is a line of its own a column further in.
        var under = new List<(int Column, string Name)>();
        var (count, amount) = (0, 0m);
        foreach (var record in records.Skip(at + 1))
        {
            string? F(int? c) => c is { } i && i < record.Fields.Count && record.Fields[i].Trim() is { Length: > 0 } v ? v : null;
            if (F(date) is null)
            {
                var first = Enumerable.Range(0, record.Fields.Count).FirstOrDefault(c => F(c) is not null, -1);
                if (first < 0 || first == balance || F(balance) is not null || F(first)!.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
                    continue;
                under.RemoveAll(u => u.Column >= first);
                // Online writes how many lines follow after the name: "Acme (3)".
                var name = F(first)!;
                if (name.EndsWith(')') && name.LastIndexOf(" (", StringComparison.Ordinal) is var open and > 0 && name[(open + 2)..^1].All(char.IsAsciiDigit))
                    name = name[..open].TrimEnd();
                under.Add((first, name));
                continue;
            }

            var isDocument = F(type) is { } kind && (kind.Equals("Invoice", StringComparison.OrdinalIgnoreCase) || kind.Equals("Bill", StringComparison.OrdinalIgnoreCase));
            var hasAmount = StatementValues.TryParseAmount(F(balance), out var owed);
            if (!isDocument || (hasAmount && owed < 0m))
            {
                count++;
                amount += hasAmount ? owed : 0m;
                continue;
            }

            found.Add(new CsvRecord(record.Line, [string.Join(':', under.Select(u => u.Name)), F(number) ?? "", F(date)!, F(due) ?? "", F(balance) ?? ""]));
        }

        if (found.Count == 1)
            throw new DomainException("import.empty", "The report lists no unpaid invoices or bills.");
        leftOut = (count, amount);
        return found;
    }
}
