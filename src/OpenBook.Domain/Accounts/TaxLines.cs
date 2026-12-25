using OpenBook.Domain.Companies;

namespace OpenBook.Domain.Accounts;

/// <summary>The federal income tax return a business files, which decides the tax lines its accounts map to.</summary>
public enum TaxForm
{
    /// <summary>Schedule C (Form 1040): sole proprietors and single-member LLCs.</summary>
    ScheduleC,

    /// <summary>Form 1065: partnerships and multi-member LLCs.</summary>
    Form1065,

    /// <summary>Form 1120-S: S corporations.</summary>
    Form1120S,

    /// <summary>Form 1120: C corporations.</summary>
    Form1120,

    /// <summary>Form 990: tax-exempt organizations.</summary>
    Form990,
}

/// <param name="Key">Stable identifier stored on accounts, e.g. "c.8".</param>
/// <param name="Line">The line as printed on the form, e.g. "8" or "16a".</param>
/// <param name="IsIncome">Income lines come first in the tax summary and are shown credit-positive.</param>
/// <param name="SeparatelyStated">A Schedule K item (partnerships and S corporations): reported to the owners apart, so not in page 1's ordinary income.</param>
/// <param name="HalfDeductible">Meals: half is deductible, so the tax summary takes half off.</param>
/// <param name="BalanceSheet">
/// A line of the return's balance sheet (Schedule L, or Part X of Form 990) for balance sheet accounts (C347, C074);
/// <see cref="IsIncome"/> then means a liability or equity line, shown credit-positive.
/// </param>
public sealed record TaxLine(string Key, TaxForm Form, string Line, string Name, bool IsIncome, bool SeparatelyStated = false, bool HalfDeductible = false,
    bool BalanceSheet = false)
{
    public string Label => SeparatelyStated ? $"Schedule K line {Line}: {Name}"
        : BalanceSheet ? $"{(Form == TaxForm.Form990 ? "Part X" : "Schedule L")} line {Line}: {Name}"
        : Line.Length == 0 ? Name : $"Line {Line}: {Name}";

    /// <summary>This line with the number it has on the form for the tax year starting on the date: <see cref="Line"/> is the newest form's.</summary>
    public TaxLine For(DateOnly yearStart) => yearStart.Year < 2026 && TaxLines.Before2026.TryGetValue(Key, out var line) ? this with { Line = line } : this;
}

/// <summary>
/// The income and deduction lines of each return that profit and loss accounts can be mapped to, so the tax
/// summary can total them. Line numbers follow the 2026 forms (the 2025 one for Form 1120); a changed form
/// keeps its keys and changes labels (<see cref="Moved"/>), and <see cref="TaxLine.For"/> gives an earlier year's number.
/// </summary>
public static class TaxLines
{
    /// <summary>For expenses the return doesn't allow, such as fines and penalties.</summary>
    public const string NonDeductibleKey = "nondeductible";

    /// <summary>Belongs to no form: <see cref="For"/> offers it on every one.</summary>
    public static readonly TaxLine NonDeductible = new(NonDeductibleKey, TaxForm.ScheduleC, "", "Not deductible", false);

    /// <summary>
    /// Lines whose number on the form changed after accounts were mapped to their key: 2026's Schedule C put vehicle loans
    /// on 16b (2025's had put energy efficient buildings on 27a already), and 2026's Form 990 put general funding
    /// contributions on line 3 of Part IX, so every line from there on is one higher than its key.
    /// </summary>
    private static readonly Dictionary<string, string> Moved = new(StringComparer.Ordinal)
    {
        ["c.16b"] = "16c", ["c.27a"] = "27b",
        ["n.9.3g"] = "IX 3", ["n.9.3"] = "IX 4", ["n.9.4"] = "IX 5", ["n.9.5"] = "IX 6", ["n.9.6"] = "IX 7", ["n.9.7"] = "IX 8", ["n.9.8"] = "IX 9", ["n.9.9"] = "IX 10",
        ["n.9.10"] = "IX 11", ["n.9.11"] = "IX 12", ["n.9.12"] = "IX 13", ["n.9.13"] = "IX 14", ["n.9.14"] = "IX 15", ["n.9.15"] = "IX 16",
        ["n.9.16"] = "IX 17", ["n.9.17"] = "IX 18", ["n.9.18"] = "IX 19", ["n.9.19"] = "IX 20", ["n.9.20"] = "IX 21", ["n.9.21"] = "IX 22",
        ["n.9.22"] = "IX 23", ["n.9.23"] = "IX 24", ["n.9.24"] = "IX 25",
    };

    /// <summary>The numbers those lines had on the forms for tax years that started in 2025. A July year that ends in June 2026 still uses them.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Before2026 = Moved.Keys
        .Where(k => k != "n.9.3g") // New on the 2026 form.
        .ToDictionary(k => k, k => k switch { "c.16b" => "16b", "c.27a" => "27b", _ => "IX " + k["n.9.".Length..] }, StringComparer.Ordinal);

    public static readonly IReadOnlyList<TaxLine> All =
    [
        .. Form(TaxForm.ScheduleC, "c",
            ("1", "Gross receipts or sales", true), ("2", "Returns and allowances", true), ("4", "Cost of goods sold", false),
            ("6", "Other income", true), ("8", "Advertising", false), ("9", "Car and truck expenses", false),
            ("10", "Commissions and fees", false), ("11", "Contract labor", false), ("12", "Depletion", false),
            ("13", "Depreciation", false), ("14", "Employee benefit programs", false), ("15", "Insurance (other than health)", false),
            ("16a", "Mortgage interest", false), ("16b", "Other interest", false), ("17", "Legal and professional services", false),
            ("18", "Office expense", false), ("19", "Pension and profit-sharing plans", false),
            ("20a", "Rent: vehicles, machinery and equipment", false), ("20b", "Rent: other business property", false),
            ("21", "Repairs and maintenance", false), ("22", "Supplies", false), ("23", "Taxes and licenses", false),
            ("24a", "Travel", false), ("24b", "Deductible meals", false), ("25", "Utilities", false), ("26", "Wages", false),
            ("27a", "Other expenses", false), ("30", "Business use of home", false)),
        .. Form(TaxForm.Form1065, "p",
            ("1a", "Gross receipts or sales", true), ("1b", "Returns and allowances", true), ("2", "Cost of goods sold", false),
            ("7", "Other income", true), ("9", "Salaries and wages", false), ("10", "Guaranteed payments to partners", false),
            ("11", "Repairs and maintenance", false), ("12", "Bad debts", false), ("13", "Rent", false),
            ("14", "Taxes and licenses", false), ("15", "Interest", false), ("16a", "Depreciation", false),
            ("18", "Retirement plans", false), ("19", "Employee benefit programs", false), ("21", "Other deductions", false)),
        .. Form(TaxForm.Form1120S, "s",
            ("1a", "Gross receipts or sales", true), ("1b", "Returns and allowances", true), ("2", "Cost of goods sold", false),
            ("5", "Other income", true), ("7", "Compensation of officers", false), ("8", "Salaries and wages", false),
            ("9", "Repairs and maintenance", false), ("10", "Bad debts", false), ("11", "Rents", false),
            ("12", "Taxes and licenses", false), ("13", "Interest", false), ("14", "Depreciation", false),
            ("16", "Advertising", false), ("17", "Pension and profit-sharing plans", false), ("18", "Employee benefit programs", false),
            ("20", "Other deductions", false)),
        .. Form(TaxForm.Form1120, "k",
            ("1a", "Gross receipts or sales", true), ("1b", "Returns and allowances", true), ("2", "Cost of goods sold", false),
            ("10", "Other income", true), ("12", "Compensation of officers", false), ("13", "Salaries and wages", false),
            ("14", "Repairs and maintenance", false), ("15", "Bad debts", false), ("16", "Rents", false),
            ("17", "Taxes and licenses", false), ("18", "Interest", false), ("19", "Charitable contributions", false),
            ("20", "Depreciation", false), ("22", "Advertising", false), ("23", "Pension and profit-sharing plans", false),
            ("24", "Employee benefit programs", false), ("26", "Other deductions", false)),
        .. ScheduleK(TaxForm.Form1065, "p"),
        .. ScheduleK(TaxForm.Form1120S, "s"),
        new("p.meals", TaxForm.Form1065, "21", "Meals (in other deductions, 50% deductible)", false, HalfDeductible: true),
        new("s.meals", TaxForm.Form1120S, "20", "Meals (in other deductions, 50% deductible)", false, HalfDeductible: true),
        new("k.meals", TaxForm.Form1120, "26", "Meals (in other deductions, 50% deductible)", false, HalfDeductible: true),
        .. Form(TaxForm.Form990, "n",
            ("VIII 1", "Contributions, gifts and grants", true), ("VIII 2", "Program service revenue", true),
            ("VIII 3", "Investment income", true), ("VIII 5", "Royalties", true), ("VIII 6", "Net rental income", true),
            ("VIII 7", "Net gain from sales of assets other than inventory", true), ("VIII 8", "Net income from fundraising events", true),
            ("VIII 9", "Net income from gaming activities", true), ("VIII 10", "Net income from sales of inventory", true), ("VIII 11", "Other revenue", true),
            ("IX 1", "Grants to domestic organizations and governments", false), ("IX 2", "Grants and other assistance to domestic individuals", false),
            ("IX 3g", "General funding contributions (Trump accounts)", false),
            ("IX 3", "Grants and other assistance to foreign organizations and individuals", false), ("IX 4", "Benefits paid to or for members", false),
            ("IX 5", "Compensation of officers and directors", false), ("IX 6", "Compensation of disqualified persons", false),
            ("IX 7", "Other salaries and wages", false), ("IX 8", "Pension plan accruals and contributions", false),
            ("IX 9", "Other employee benefits", false), ("IX 10", "Payroll taxes", false),
            ("IX 11", "Fees for services", false), ("IX 12", "Advertising and promotion", false), ("IX 13", "Office expenses", false), ("IX 14", "Information technology", false), ("IX 15", "Royalties", false),
            ("IX 16", "Occupancy", false), ("IX 17", "Travel", false), ("IX 18", "Payments of travel or entertainment expenses for public officials", false), ("IX 19", "Conferences and meetings", false),
            ("IX 20", "Interest", false), ("IX 21", "Payments to affiliates", false), ("IX 22", "Depreciation", false), ("IX 23", "Insurance", false),
            ("IX 24", "Other expenses", false)),
        NonDeductible,
        .. ScheduleL(TaxForm.Form1065, "p"),
        .. ScheduleL(TaxForm.Form1120S, "s"),
        .. ScheduleL(TaxForm.Form1120, "k"),
        .. Balance(TaxForm.Form990, "n.10.",
            ("1", "Cash, non-interest-bearing", false), ("2", "Savings and temporary cash investments", false),
            ("3", "Pledges and grants receivable, net", false), ("4", "Accounts receivable, net", false),
            ("5", "Loans and other receivables from officers, directors and other interested persons", false),
            ("6", "Loans and other receivables from other disqualified persons", false), ("7", "Notes and loans receivable, net", false),
            ("8", "Inventories for sale or use", false), ("9", "Prepaid expenses and deferred charges", false),
            ("10a", "Land, buildings and equipment: cost or other basis", false), ("10b", "Less accumulated depreciation", false),
            ("11", "Investments: publicly traded securities", false), ("12", "Investments: other securities", false),
            ("13", "Investments: program-related", false), ("14", "Intangible assets", false), ("15", "Other assets", false),
            ("17", "Accounts payable and accrued expenses", true), ("18", "Grants payable", true), ("19", "Deferred revenue", true),
            ("20", "Tax-exempt bond liabilities", true), ("21", "Escrow or custodial account liability", true),
            ("22", "Loans and other payables to officers, directors and other interested persons", true),
            ("23", "Secured mortgages and notes payable to unrelated third parties", true),
            ("24", "Unsecured notes and loans payable to unrelated third parties", true), ("25", "Other liabilities", true),
            ("27", "Net assets without donor restrictions", true), ("28", "Net assets with donor restrictions", true),
            ("29", "Capital stock or trust principal, or current funds", true), ("30", "Paid-in or capital surplus", true),
            ("31", "Retained earnings, endowment, accumulated income, or other funds", true)),
    ];

    /// <summary>
    /// Schedule L (Balance Sheets per Books) of Forms 1065, 1120-S and 1120, as on the 2025 forms: keys "p.L1", "s.L22".
    /// The assets match apart from line 7 and the numbering after it; liabilities and equity differ by form.
    /// </summary>
    private static IEnumerable<TaxLine> ScheduleL(TaxForm form, string prefix)
    {
        var partnership = form == TaxForm.Form1065;
        // From line 7 on, the corporations' lines are one higher: 1065 has 7a/7b where they have 7 and 8.
        string N(int line) => (partnership ? line : line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lines = new List<(string Line, string Name, bool Credit)>
        {
            ("1", "Cash", false), ("2a", "Trade notes and accounts receivable", false), ("2b", "Less allowance for bad debts", false),
            ("3", "Inventories", false), ("4", "U.S. government obligations", false), ("5", "Tax-exempt securities", false),
            ("6", "Other current assets", false),
        };
        lines.AddRange(partnership
            ? [("7a", "Loans to partners (or persons related to partners)", false), ("7b", "Mortgage and real estate loans", false)]
            : [("7", "Loans to shareholders", false), ("8", "Mortgage and real estate loans", false)]);
        lines.AddRange([
            (N(8), "Other investments", false), ($"{N(9)}a", "Buildings and other depreciable assets", false), ($"{N(9)}b", "Less accumulated depreciation", false),
            ($"{N(10)}a", "Depletable assets", false), ($"{N(10)}b", "Less accumulated depletion", false), (N(11), "Land (net of any amortization)", false),
            ($"{N(12)}a", "Intangible assets (amortizable only)", false), ($"{N(12)}b", "Less accumulated amortization", false), (N(13), "Other assets", false),
            (N(15), "Accounts payable", true), (N(16), "Mortgages, notes, bonds payable in less than 1 year", true), (N(17), "Other current liabilities", true),
        ]);
        lines.AddRange(form switch
        {
            TaxForm.Form1065 =>
            [
                ("18", "All nonrecourse loans", true), ("19a", "Loans from partners (or persons related to partners)", true),
                ("19b", "Mortgages, notes, bonds payable in 1 year or more", true), ("20", "Other liabilities", true), ("21", "Partners' capital accounts", true),
            ],
            TaxForm.Form1120S =>
            [
                ("19", "Loans from shareholders", true), ("20", "Mortgages, notes, bonds payable in 1 year or more", true), ("21", "Other liabilities", true),
                ("22", "Capital stock", true), ("23", "Additional paid-in capital", true), ("24", "Retained earnings", true),
                ("25", "Adjustments to shareholders' equity", true), ("26", "Less cost of treasury stock", true),
            ],
            _ =>
            [
                ("19", "Loans from shareholders", true), ("20", "Mortgages, notes, bonds payable in 1 year or more", true), ("21", "Other liabilities", true),
                ("22a", "Capital stock: preferred stock", true), ("22b", "Capital stock: common stock", true), ("23", "Additional paid-in capital", true),
                ("24", "Retained earnings, appropriated", true), ("25", "Retained earnings, unappropriated", true),
                ("26", "Adjustments to shareholders' equity", true), ("27", "Less cost of treasury stock", true),
            ],
        });
        return Balance(form, $"{prefix}.L", [.. lines]);
    }

    private static IEnumerable<TaxLine> Balance(TaxForm form, string prefix, params (string Line, string Name, bool Credit)[] lines) =>
        lines.Select(l => new TaxLine($"{prefix}{l.Line}", form, l.Line, l.Name, l.Credit, BalanceSheet: true));

    /// <summary>The balance sheet lines of a form (Schedule L, or Part X of Form 990), in print order.</summary>
    public static IReadOnlyList<TaxLine> BalanceSheetFor(TaxForm form) => [.. All.Where(l => l.Form == form && l.BalanceSheet)];


    private static readonly Dictionary<string, TaxLine> ByKey = All.ToDictionary(l => l.Key, StringComparer.Ordinal);

    public static TaxLine? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var line) ? line : null;

    /// <summary>The income and deduction lines of one form in print order, then "Not deductible".</summary>
    public static IReadOnlyList<TaxLine> For(TaxForm form) =>
        [.. All.Where(l => l.Form == form && !l.BalanceSheet && l.Key != NonDeductibleKey), NonDeductible];

    /// <summary>The line of that name on another form; null for a key that isn't a form's line, or a name it hasn't.</summary>
    public static TaxLine? Equivalent(string? key, TaxForm form) =>
        Find(key) is { } line && line.Key != NonDeductibleKey ? All.FirstOrDefault(l => l.Form == form && l.BalanceSheet == line.BalanceSheet && l.Name == line.Name) : null;

    /// <summary>
    /// The line of <paramref name="form"/> another program's tax line name means, such as QuickBooks' "Sch C: Advertising"
    /// or "Form 1120S: Rents": the part after the colon, matched by its words. Null when no line clearly fits.
    /// </summary>
    public static TaxLine? FromName(string? name, TaxForm form)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("B/S", StringComparison.OrdinalIgnoreCase))
            return null;
        var text = name[(name.LastIndexOf(':') + 1)..];
        static HashSet<string> Words(string s) =>
            [.. s.ToUpperInvariant().Split([' ', '-', '/', ',', '.', '(', ')', '&'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 4 && w is not "OTHER" and not "PAID" and not "FEES" and not "EXPENSES" and not "EXPENSE")
                .Select(w => w.TrimEnd('S'))];
        var wanted = Words(text);
        if (wanted.Count == 0)
            return null;
        var exact = For(form).FirstOrDefault(l => string.Equals(l.Name, text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;
        var scored = For(form).Select(l => (Line: l, Score: Words(l.Name).Intersect(wanted).Count())).Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ToList();
        return scored.Count > 0 && (scored.Count == 1 || scored[0].Score > scored[1].Score) ? scored[0].Line : null;
    }

    public static TaxForm FormFor(BusinessType type) => type switch
    {
        BusinessType.MultiMemberLlc or BusinessType.Partnership => TaxForm.Form1065,
        BusinessType.SCorporation => TaxForm.Form1120S,
        BusinessType.CCorporation => TaxForm.Form1120,
        BusinessType.Nonprofit => TaxForm.Form990,
        _ => TaxForm.ScheduleC,
    };

    public static string Describe(TaxForm form) => form switch
    {
        TaxForm.ScheduleC => "Schedule C (Form 1040)",
        TaxForm.Form1065 => "Form 1065",
        TaxForm.Form1120S => "Form 1120-S",
        TaxForm.Form1120 => "Form 1120",
        _ => "Form 990",
    };

    /// <summary>The Schedule K items most books hold, kept out of page 1: keys "p.k5", "s.k13a".</summary>
    private static IEnumerable<TaxLine> ScheduleK(TaxForm form, string prefix) =>
        (form == TaxForm.Form1065
            ? new (string Line, string Name, bool IsIncome)[]
            {
                ("5", "Interest income", true), ("6a", "Ordinary dividends", true), ("8", "Net short-term capital gain (loss)", true),
                ("9a", "Net long-term capital gain (loss)", true), ("11", "Other income (loss)", true), ("12", "Section 179 deduction", false),
                ("13a", "Charitable contributions", false),
            }
            : [
                ("4", "Interest income", true), ("5a", "Ordinary dividends", true), ("7", "Net short-term capital gain (loss)", true),
                ("8a", "Net long-term capital gain (loss)", true), ("10", "Other income (loss)", true), ("11", "Section 179 deduction", false),
                ("12a", "Charitable contributions", false),
            ])
         .Select(l => new TaxLine($"{prefix}.k{l.Line}", form, l.Line, l.Name, l.IsIncome, SeparatelyStated: true));

    private static IEnumerable<TaxLine> Form(TaxForm form, string prefix, params (string Line, string Name, bool IsIncome)[] lines) =>
        from l in lines
        let key = $"{prefix}.{l.Line.Replace("VIII ", "8.", StringComparison.Ordinal).Replace("IX ", "9.", StringComparison.Ordinal)}"
        select new TaxLine(key, form, Moved.GetValueOrDefault(key, l.Line), l.Name, l.IsIncome);
}
