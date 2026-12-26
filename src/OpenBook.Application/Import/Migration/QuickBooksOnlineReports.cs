using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Import.Migration;

/// <summary>
/// What QuickBooks Online exports to Excel by itself: the zip from Settings › Export data, and single reports (Journal,
/// Account List, Trial Balance, the customer and vendor lists), as workbooks or CSV. The Journal has every posting, so it
/// brings the history; accounts get their type from the Account List, or from the headings they're under on the Balance
/// Sheet and Profit and Loss; and the Trial Balance checks the result. Reports are told apart by their columns, wherever
/// the title above them ends.
/// </summary>
internal static partial class QuickBooksOnlineReports
{
    private const int MaxFiles = 60;

    /// <summary>Headings of the statements, and the types the Account List writes, without what's in brackets and the last s.</summary>
    private static readonly Dictionary<string, AccountType> Sections = new(StringComparer.Ordinal)
    {
        ["bankaccount"] = AccountType.Bank, ["bank"] = AccountType.Bank, ["cashandcashequivalent"] = AccountType.Bank,
        ["accountsreceivable"] = AccountType.AccountsReceivable, ["othercurrentasset"] = AccountType.OtherCurrentAsset, ["fixedasset"] = AccountType.FixedAsset,
        ["otherasset"] = AccountType.OtherAsset, ["accountspayable"] = AccountType.AccountsPayable, ["creditcard"] = AccountType.CreditCard,
        ["othercurrentliabilitie"] = AccountType.OtherCurrentLiability, ["othercurrentliability"] = AccountType.OtherCurrentLiability,
        ["longtermliabilitie"] = AccountType.LongTermLiability, ["longtermliability"] = AccountType.LongTermLiability,
        ["equity"] = AccountType.Equity, ["income"] = AccountType.Income, ["costofgoodssold"] = AccountType.CostOfGoodsSold, ["costofsale"] = AccountType.CostOfGoodsSold,
        ["expense"] = AccountType.Expense, ["otherincome"] = AccountType.OtherIncome, ["otherexpense"] = AccountType.OtherExpense,
    };

    private static readonly string[] DateNames = ["date", "transactiondate"];
    private static readonly string[] TypeNames = ["transactiontype", "type"];
    private static readonly string[] NumberNames = ["num", "no", "number", "#"];
    private static readonly string[] PartyNames = ["name", "customervendor", "payee"];
    private static readonly string[] MemoNames = ["memodescription", "memo", "linedescription", "description"];
    private static readonly string[] AccountNames = ["account", "accountfullname", "distributionaccount", "accountname", "fullname"];

    /// <summary>One sheet or file, from its column names on. Columns are found by name; "#" keeps its own.</summary>
    private sealed record Table(string Name, string Title, IReadOnlyList<CsvRecord> Rows, int Header, Dictionary<string, int> Columns)
    {
        public int? Find(params string[] names) => names.Where(Columns.ContainsKey).Select(n => (int?)Columns[n]).FirstOrDefault();
        public IEnumerable<CsvRecord> Body => Rows.Skip(Header + 1);
        public static string? Text(CsvRecord row, int? column) => column is { } c && c < row.Fields.Count && row.Fields[c].Trim() is { Length: > 0 } v ? v : null;
    }

    /// <summary>Whether the upload is one of these rather than the API's JSON.</summary>
    public static bool Is(byte[] content)
    {
        if (ExcelFiles.Is(content))
            return true;
        var first = MigrationReaders.Decode(content[..Math.Min(content.Length, 200)], TextFiles.Windows1252).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return first.Length > 0 && first[0] is not ('{' or '[' or '/');
    }

    public static MigrationData Read(byte[] content)
    {
        var data = new MigrationData();
        var tables = Files(content, data.Warnings).Select(f => Shape(f.Name, f.Csv)).ToList();
        var types = new Dictionary<string, AccountType>(StringComparer.OrdinalIgnoreCase);
        var journals = new List<Table>();
        var trials = new List<Table>();
        var ledger = false;
        var used = 0;
        // The Account List first: it says more than the statements' headings.
        foreach (var t in tables.OrderBy(t => IsAccountList(t) ? 0 : 1))
        {
            used++;
            if (IsAccountList(t))
                AccountList(t, data, types);
            else if (IsJournal(t))
                journals.Add(t);
            else if (t.Find("split") is not null && t.Find("balance") is not null)
                (ledger, used) = (true, used - 1);
            else if (t.Find("debit") is not null && t.Find("credit") is not null)
                trials.Add(t);
            else if (IsPeople(t, "customer"))
                Customers(t, data);
            else if (IsPeople(t, "vendor", "supplier"))
                Vendors(t, data);
            else if (Statement(t, data, types))
                continue;
            else
            {
                used--;
                if (!t.Title.Contains("employee", StringComparison.OrdinalIgnoreCase) && t.Rows.Count > 0)
                    data.Warnings.Add($"'{t.Name}' was left out: OpenBook doesn't know this report.");
            }
        }

        if (ledger && journals.Count == 0)
            data.Warnings.Add("The General Ledger was left out, because it doesn't say which lines belong together. For the history, export the Journal in QuickBooks Online (Reports › Journal, All Dates, Export to Excel) and upload it next.");
        if (used == 0)
            throw new DomainException("import.not_qbo", "OpenBook found none of QuickBooks Online's reports in this file. Upload the zip from Settings › Export data, or the Journal, Account List, Customer Contact List or Vendor Contact List exported to Excel.");

        if (journals.Count > 0)
            Journals(journals, trials, types, data);
        return data;
    }

    // ---- The files ----

    private static List<(string Name, string Csv)> Files(byte[] content, List<string> warnings)
    {
        if (!ExcelFiles.Is(content))
            return [("the file", MigrationReaders.Decode(content, TextFiles.Windows1252))];
        if (ExcelFiles.IsWorkbook(content))
            return [.. ExcelFiles.Sheets(content)];

        var files = new List<(string, string)>();
        using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
        var room = MigrationImportService.MaxBytes * 2L;
        foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0 && !e.FullName.StartsWith("__MACOSX", StringComparison.Ordinal)).Take(MaxFiles))
        {
            if (Path.GetExtension(entry.Name).ToUpperInvariant() is not (".XLSX" or ".XLS" or ".CSV"))
                continue;
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                copy.Write(buffer, 0, read);
                if ((room -= read) < 0)
                    throw new DomainException("import.too_large", "The export unpacks to more than 40 MB. Upload its reports one at a time.");
            }

            var bytes = copy.ToArray();
            var name = Path.GetFileNameWithoutExtension(entry.Name).Replace('_', ' ');
            try
            {
                if (!ExcelFiles.Is(bytes))
                    files.Add((name, TextFiles.Decode(bytes)));
                else
                    files.AddRange(ExcelFiles.Sheets(bytes).Select((s, i) => (i == 0 ? name : $"{name}, {s.Name}", s.Csv)));
            }
            catch (DomainException ex)
            {
                warnings.Add($"'{entry.Name}' was left out: {ex.Message}");
            }
        }

        return files;
    }

    private static Table Shape(string name, string csv)
    {
        var rows = Csv.Parse(csv);
        var best = (At: -1, Known: 1);
        for (var i = 0; i < Math.Min(15, rows.Count); i++)
        {
            var known = rows[i].Fields.Select(Key).Where(k => k.Length > 0).Distinct().Count(k => Known.Contains(k));
            if (known > best.Known)
                best = (i, known);
        }

        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        if (best.At >= 0)
        {
            for (var c = 0; c < rows[best.At].Fields.Count; c++)
                columns.TryAdd(Key(rows[best.At].Fields[c]), c);
            columns.Remove("");
        }

        var title = name + " " + string.Join(' ', rows.Take(Math.Max(best.At, 0)).SelectMany(r => r.Fields));
        return new Table(name, title, rows, best.At, columns);
    }

    private static string Key(string heading) => heading.Trim() == "#" ? "#" : Csv.Normalize(heading);

    private static readonly HashSet<string> Known =
    [
        .. DateNames, .. TypeNames, .. NumberNames, .. PartyNames, .. MemoNames, .. AccountNames, "debit", "credit", "split", "amount", "balance", "detailtype", "accounttype",
        "customer", "customerfullname", "vendor", "supplier", "email", "phone", "phonenumbers", "phonenumber", "company", "companyname", "billingaddress", "shippingaddress", "address", "streetaddress",
        "city", "state", "zip", "country", "openbalance", "class", "accountnumber", "taxresaleno", "accountno",
    ];

    // ---- Accounts ----

    private static bool IsAccountList(Table t) =>
        t.Find("detailtype") is not null && t.Find("type", "accounttype") is not null && t.Find("fullname", "account", "accountname", "name") is not null && t.Find("debit") is null;

    private static string SectionKey(string text) => Csv.Normalize(Brackets().Replace(text, "")).TrimEnd('s');

    private static void AccountList(Table t, MigrationData data, Dictionary<string, AccountType> types)
    {
        var name = t.Find("fullname", "account", "accountname", "name");
        var type = t.Find("accounttype", "type");
        var number = t.Find("accountnumber", "accountno", "number", "#");
        var description = t.Find("description");
        foreach (var row in t.Body)
        {
            if (Table.Text(row, name) is not { } text || Table.Text(row, type) is not { } label)
                continue;
            var (full, own) = Unnumbered(text);
            AccountType? known = Sections.TryGetValue(SectionKey(label), out var found) ? found : null;
            if (!data.Accounts.Any(a => string.Equals(a.FullName, full, StringComparison.OrdinalIgnoreCase)))
                data.Accounts.Add(new SourceAccount(row.Line, full, label, known, Table.Text(row, number) ?? own, Table.Text(row, description)));
            if (known is { } k)
                types.TryAdd(full, k);
        }

        // Parents before their subaccounts, however the list was sorted.
        var sorted = data.Accounts.OrderBy(a => a.FullName.Count(c => c == ':')).ToList();
        data.Accounts.Clear();
        data.Accounts.AddRange(sorted);
    }

    /// <summary>The accounts on a Balance Sheet or Profit and Loss, by the heading each is under. False when it's neither.</summary>
    private static bool Statement(Table t, MigrationData data, Dictionary<string, AccountType> types)
    {
        static string Label(CsvRecord r) => r.Fields.FirstOrDefault(f => f.Trim().Length > 0)?.Trim() ?? "";
        static string? TotalOf(string label) => label.StartsWith("Total for ", StringComparison.OrdinalIgnoreCase) ? label[10..].Trim()
            : label.StartsWith("Total ", StringComparison.OrdinalIgnoreCase) ? label[6..].Trim() : null;
        var totals = t.Rows.Select(r => TotalOf(Label(r))).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!totals.Any(x => Sections.ContainsKey(SectionKey(x))))
            return false;

        string? section = null;
        AccountType type = default;
        var under = new List<string>();
        foreach (var row in t.Rows)
        {
            var label = Label(row);
            if (label.Length == 0)
                continue;
            if (TotalOf(label) is { } ended)
            {
                if (under.FindLastIndex(u => string.Equals(u, ended, StringComparison.OrdinalIgnoreCase)) is var at and >= 0)
                    under.RemoveRange(at, under.Count - at);
                else if (string.Equals(section, ended, StringComparison.OrdinalIgnoreCase))
                    (section, under) = (null, []);
                continue;
            }

            if (under.Count == 0 && totals.Contains(label) && Sections.TryGetValue(SectionKey(label), out var found) && !(section is not null && found == type))
            {
                (section, type) = (label, found);
                continue;
            }

            // The year's profit is worked out, not an account.
            if (section is null || Csv.Normalize(label) is "netincome" or "profitfortheyear")
                continue;
            var (full, number) = Unnumbered(string.Join(':', [.. under, label]));
            if (types.TryAdd(full, type) && !data.Accounts.Any(a => string.Equals(a.FullName, full, StringComparison.OrdinalIgnoreCase)))
                data.Accounts.Add(new SourceAccount(row.Line, full, type.Describe(), type, number));
            if (totals.Contains(label))
                under.Add(label);
        }

        return true;
    }

    /// <summary>"6100 Utilities:6110 Electric" as "Utilities:Electric" and 6110: the reports put the numbers in front when they're on.</summary>
    private static (string Name, string? Number) Unnumbered(string text)
    {
        var parts = text.Split(':').Select(p => (Raw: p.Trim(), Match: Numbered().Match(p.Trim()))).ToList();
        return (string.Join(':', parts.Select(p => p.Match.Success ? p.Match.Groups[2].Value.Trim() : p.Raw)), parts[^1].Match.Success ? parts[^1].Match.Groups[1].Value : null);
    }

    // ---- Customers and vendors ----

    private static bool IsPeople(Table t, params string[] words) =>
        (t.Find("email", "phone", "phonenumbers", "phonenumber", "billingaddress", "address", "streetaddress") is not null)
        && (words.Any(w => t.Find(w, w + "fullname") is not null) || words.Any(w => t.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))
        && t.Find([.. words, .. words.Select(w => w + "fullname"), "name"]) is not null;

    private static string? AddressOf(Table t, CsvRecord row, string whole) =>
        Table.Text(row, t.Find(whole, "address")) ?? MigrationReaders.Address(Table.Text(row, t.Find("streetaddress", "street")),
            string.Join(' ', new[] { Table.Text(row, t.Find("city")), Table.Text(row, t.Find("state")), Table.Text(row, t.Find("zip", "zipcode")) }.OfType<string>()), Table.Text(row, t.Find("country")));

    private static void Customers(Table t, MigrationData data)
    {
        var name = t.Find("customerfullname", "customer", "name");
        foreach (var row in t.Body)
        {
            if (Table.Text(row, name) is not { } full || full.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
                continue;
            var cut = full.LastIndexOf(':');
            data.Customers.Add(new SourceCustomer(row.Line, new CustomerDetails(full[(cut + 1)..].Trim(), Table.Text(row, t.Find("companyname", "company")), Table.Text(row, t.Find("email")),
                Phone(t, row), AddressOf(t, row, "billingaddress"), Table.Text(row, t.Find("shippingaddress"))), Parent: cut < 0 ? null : full[..cut].Trim()));
        }
    }

    private static void Vendors(Table t, MigrationData data)
    {
        var name = t.Find("vendorfullname", "vendor", "supplier", "name");
        foreach (var row in t.Body)
        {
            if (Table.Text(row, name) is { } full && !full.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
                data.Vendors.Add(new SourceVendor(row.Line, new VendorDetails(full, Table.Text(row, t.Find("companyname", "company")), Table.Text(row, t.Find("email")),
                    Phone(t, row), AddressOf(t, row, "address"), AccountNumber: Table.Text(row, t.Find("accountno", "accountnumber", "account")),
                    Track1099: MigrationReaders.Yes(Table.Text(row, t.Find("1099tracking", "track1099"))))));
        }
    }

    /// <summary>The contact lists write "Phone: (404) 555-0100 Mobile: …" in one cell: the first number.</summary>
    private static string? Phone(Table t, CsvRecord row)
    {
        var text = Table.Text(row, t.Find("phone", "phonenumber", "phonenumbers"));
        return text is null ? null : PhoneText().Match(text) is { Success: true } m ? m.Groups[1].Value.Trim() : text;
    }

    // ---- The history ----

    private static bool IsJournal(Table t) =>
        t.Find("debit") is not null && t.Find("credit") is not null && t.Find(DateNames) is not null && t.Find(AccountNames) is not null;

    private sealed class Entry(int line, string? date, string? type, string? number)
    {
        public int Line { get; } = line;
        public string? Date { get; } = date;
        public string? Type { get; } = type;
        public string? Number { get; } = number;
        public string? Name { get; set; }
        public string? Memo { get; set; }
        public List<SourceLine> Lines { get; } = [];
        public List<string> Errors { get; } = [];
    }

    private static void Journals(List<Table> journals, List<Table> trials, Dictionary<string, AccountType> types, MigrationData data)
    {
        var name = Names(types.Keys);
        var entries = new List<Entry>();
        foreach (var t in journals)
            entries.AddRange(Entries(t, name));
        entries.RemoveAll(e => e.Lines.Count == 0 && e.Errors.Count == 0);

        var date = MigrationReaders.DateReader(entries.Select(e => e.Date), data.Warnings, "journal's");
        foreach (var e in entries)
        {
            var label = $"{e.Type ?? "Transaction"} {e.Number}".Trim();
            data.Transactions.Add(new SourceTransaction(e.Line, label, e.Date, date(e.Date),
                string.Join(" · ", new[] { label, e.Name, e.Memo }.Where(s => !string.IsNullOrWhiteSpace(s))), e.Lines, null, e.Errors));
        }

        if (types.Count > 0)
        {
            var unknown = entries.SelectMany(e => e.Lines).Select(l => l.Account).Distinct(StringComparer.OrdinalIgnoreCase).Where(a => !types.ContainsKey(a)).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (unknown.Count > 0)
                data.Warnings.Add($"This export doesn't say what kind of account {string.Join(", ", unknown.Take(5).Select(u => $"'{u}'"))}{(unknown.Count > 5 ? $" and {unknown.Count - 5} more" : "")} {(unknown.Count == 1 ? "is" : "are")}. Unless they're in OpenBook already, upload the Account List first (in QuickBooks Online, Reports › Account List, Export to Excel).");
        }

        foreach (var trial in trials)
            Check(trial, name, types, data);
    }

    /// <summary>
    /// The Journal's rows as transactions. The first row of one has its date, type and number and the others may leave them
    /// blank or repeat them; a row without an account (its total, a blank line, a heading) ends it, and so does a new date,
    /// type or number, or a new start once what came before balances.
    /// </summary>
    private static IEnumerable<Entry> Entries(Table t, Func<string, string> account)
    {
        int? dateAt = t.Find(DateNames), typeAt = t.Find(TypeNames), numberAt = t.Find(NumberNames), nameAt = t.Find(PartyNames), memoAt = t.Find(MemoNames),
            accountAt = t.Find("account", "accountfullname", "distributionaccount", "accountname", "fullname"), debitAt = t.Find("debit"), creditAt = t.Find("credit"), classAt = t.Find("class", "classfullname");
        Entry? current = null;
        foreach (var row in t.Body)
        {
            if (Table.Text(row, accountAt) is not { } on)
            {
                if (current is not null)
                    yield return current;
                current = null;
                continue;
            }

            var (date, type, number) = (Table.Text(row, dateAt), Table.Text(row, typeAt), Table.Text(row, numberAt));
            if (current is null || (date is not null && (date != current.Date || type != current.Type || number != current.Number || (current.Lines.Count > 1 && current.Lines.Sum(l => l.Amount) == 0m))))
            {
                if (current is not null)
                    yield return current;
                current = new Entry(row.Line, date, type, number);
            }

            current.Name ??= Table.Text(row, nameAt);
            current.Memo ??= Table.Text(row, memoAt);
            var (debitText, creditText) = (Table.Text(row, debitAt), Table.Text(row, creditAt));
            var (debit, credit) = (MigrationReaders.Amount(debitText), MigrationReaders.Amount(creditText));
            if ((debitText is not null && debit is null) || (creditText is not null && credit is null))
            {
                current.Errors.Add($"line {row.Line}: the amount can't be read");
                continue;
            }

            if ((debit ?? 0m) - (credit ?? 0m) is var amount && amount != 0m)
                current.Lines.Add(new SourceLine(account(on), amount, Table.Text(row, memoAt) ?? Table.Text(row, nameAt), Table.Text(row, classAt)));
        }

        if (current is not null)
            yield return current;
    }

    /// <summary>An account as the reports write it, by its full name: without its number, and by its last part alone where only one account ends so.</summary>
    private static Func<string, string> Names(IEnumerable<string> known)
    {
        var all = known.ToDictionary(k => k, StringComparer.OrdinalIgnoreCase);
        var leaves = all.Keys.GroupBy(k => k[(k.LastIndexOf(':') + 1)..], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return text =>
        {
            if (all.TryGetValue(text, out var full))
                return full;
            var plain = Unnumbered(text).Name;
            return all.TryGetValue(plain, out full) || leaves.TryGetValue(plain, out full) ? full : plain;
        };
    }

    /// <summary>What the history comes to on each balance sheet account, against the Trial Balance that came with it.</summary>
    private static void Check(Table trial, Func<string, string> account, Dictionary<string, AccountType> types, MigrationData data)
    {
        var nameAt = trial.Find([.. AccountNames, "name"]) ?? 0;
        var (debitAt, creditAt) = (trial.Find("debit"), trial.Find("credit"));
        var history = data.Transactions.SelectMany(t => t.Lines).GroupBy(l => l.Account, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount), StringComparer.OrdinalIgnoreCase);
        var off = new List<string>();
        foreach (var row in trial.Body)
        {
            if (Table.Text(row, nameAt) is not { } text || text.StartsWith("Total", StringComparison.OrdinalIgnoreCase) || account(text) is not { } name
                // Income and expenses start again each year, and last years' profit goes to retained earnings by itself.
                || !types.TryGetValue(name, out var type) || !type.IsBalanceSheet() || type == AccountType.Equity)
                continue;
            var shown = (MigrationReaders.Amount(Table.Text(row, debitAt)) ?? 0m) - (MigrationReaders.Amount(Table.Text(row, creditAt)) ?? 0m);
            if (history.GetValueOrDefault(name) != shown)
                off.Add($"{name} ({history.GetValueOrDefault(name).ToString("N2", CultureInfo.CurrentCulture)} here, {shown.ToString("N2", CultureInfo.CurrentCulture)} there)");
        }

        if (off.Count > 0)
            data.Warnings.Add($"The journal doesn't come to the Trial Balance on {string.Join(", ", off.Take(5))}{(off.Count > 5 ? $" and {off.Count - 5} more accounts" : "")}. Export both again for All Dates, or the balances will be off by that much.");
    }

    [GeneratedRegex(@"\([^)]*\)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Brackets();

    [GeneratedRegex(@"^(\d[\d.\-]{1,9})\s+(?:·\s+|-\s+)?(\D.*)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^\s*(?:Phone|Mobile)\s*:\s*([^A-Za-z]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PhoneText();
}
