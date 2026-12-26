using System.Globalization;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Import.Migration;

public enum MigrationKind
{
    Account,
    Customer,
    Vendor,
    Item,
    Transaction,

    /// <summary>An invoice still unpaid in the old program, made one here and taken out of the history.</summary>
    OpenInvoice,

    /// <summary>A bill still unpaid in the old program, made one here and taken out of the history.</summary>
    OpenBill,
}

public enum MigrationRowStatus
{
    New,

    /// <summary>Already in OpenBook (same name, or a transaction imported before); left as it is.</summary>
    Exists,

    /// <summary>Something OpenBook doesn't import, such as an estimate or a non-posting account.</summary>
    Skipped,

    Error,
}

public sealed record MigrationRow(MigrationKind Kind, int Line, string Name, string? Detail, MigrationRowStatus Status, string? Message = null);

public sealed record MigrationResult(IReadOnlyList<MigrationRow> Rows, IReadOnlyList<string> Warnings)
{
    public int Count(MigrationKind kind, MigrationRowStatus status) => Rows.Count(r => r.Kind == kind && r.Status == status);
    public int NewCount => Rows.Count(r => r.Status == MigrationRowStatus.New);
    public int ErrorCount => Rows.Count(r => r.Status == MigrationRowStatus.Error);
    public bool CanImport => ErrorCount == 0 && NewCount > 0;

    /// <summary>
    /// The file brings stock on hand with a value but no transactions: whoever imports it says whether the history
    /// comes in another file (<c>historyInAnotherFile</c>), so the stock's value isn't counted twice.
    /// </summary>
    public bool StockWithoutHistory { get; init; }
}

/// <summary>
/// Moving in from another program: a reader (<see cref="MigrationReaders"/>) turns the export into <see cref="MigrationData"/>,
/// which this checks against the books and imports. Accounts, customers, vendors and products already in OpenBook (same
/// name, ignoring case) are left alone, and so are transactions imported before (<see cref="ImportedBefore"/>), so
/// importing a file again adds nothing. Transactions become journal entries (source "ledger.import", one batch per file,
/// positive amounts debits); they don't become invoices or bills, so A/R and A/P aging won't list them. Everything imports
/// in one database transaction, or nothing does.
/// </summary>
public sealed class MigrationImportService(
    AccountService accounts,
    CustomerService customers,
    VendorService vendors,
    ItemService items,
    ISalesStore sales,
    IPurchasesStore purchases,
    PostingEngine engine,
    ICompanyStore companies,
    IUnitOfWork unitOfWork,
    Inventory.OpeningStockService openingStock,
    Plugins.PluginRegistry plugins,
    Segments.SegmentService segments,
    ILedgerStore ledger,
    OpenDocumentImportService openDocuments,
    HistoryDocuments history)
{
    /// <summary>Largest export accepted (decompressed).</summary>
    public const int MaxBytes = 20 * 1024 * 1024;

    public async Task<MigrationResult> PreviewAsync(MigrationSource source, byte[] content, CancellationToken ct = default) =>
        (await PlanAsync(MigrationReaders.Read(source, content, await HomeCurrencyAsync(ct)), ct)).Result;

    /// <param name="historyInAnotherFile">
    /// For a file with stock on hand and no transactions: true when the history (which already carries the stock's value)
    /// comes in another file, before or after; false to post the stock against Opening Balance Equity; null to decide
    /// from the books (history imported earlier that posts to the inventory account).
    /// </param>
    public async Task<MigrationResult> ImportAsync(MigrationSource source, byte[] content, bool? historyInAnotherFile, CancellationToken ct = default) =>
        await ImportAsync(MigrationReaders.Read(source, content, await HomeCurrencyAsync(ct)), historyInAnotherFile, ct);

    public Task<MigrationResult> ImportAsync(MigrationSource source, byte[] content, CancellationToken ct = default) => ImportAsync(source, content, null, ct);

    /// <summary>The formats to move in from: the built-in ones (by <see cref="MigrationSource"/> name), then add-ins' (by key).</summary>
    public IReadOnlyList<(string Key, string Label)> Sources() =>
        [.. Enum.GetValues<MigrationSource>().Select(s => (s.ToString(), MigrationReaders.Describe(s))), .. plugins.Importers.Select(i => (i.Key, i.Label))];

    /// <summary>A built-in source by its name, or an add-in's import format by its key.</summary>
    public async Task<MigrationResult> PreviewAsync(string source, byte[] content, CancellationToken ct = default) =>
        (await PlanAsync(await ReadAsync(source, content, ct), ct)).Result;

    public async Task<MigrationResult> ImportAsync(string source, byte[] content, bool? historyInAnotherFile, CancellationToken ct = default) =>
        await ImportAsync(await ReadAsync(source, content, ct), historyInAnotherFile, ct);

    public Task<MigrationResult> ImportAsync(string source, byte[] content, CancellationToken ct = default) => ImportAsync(source, content, null, ct);

    private async Task<MigrationData> ReadAsync(string source, byte[] content, CancellationToken ct) => Read(source, content, await HomeCurrencyAsync(ct));

    /// <summary>What an export holds, read without the books (company setup reads the file before there's a company).</summary>
    public MigrationData Read(string source, byte[] content, string currency)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(source);
        // The short names the guide and the command line use.
        source = source.ToUpperInvariant() switch
        {
            "IIF" => nameof(MigrationSource.QuickBooksIif),
            "QBXML" => nameof(MigrationSource.QuickBooksQbxml),
            "QBO" => nameof(MigrationSource.QuickBooksOnline),
            _ => source,
        };
        if (Enum.TryParse<MigrationSource>(source, ignoreCase: true, out var builtIn) && Enum.IsDefined(builtIn))
            return MigrationReaders.Read(builtIn, content, currency);
        var importer = plugins.Importer(source)
            ?? throw new DomainException("import.source_unknown", $"Unknown source '{source}'. Use one of: {string.Join(", ", Sources().Select(s => s.Key))}.");
        if (content.Length == 0)
            throw new DomainException("import.empty", "The file is empty.");
        if (content.Length > MaxBytes)
            throw new DomainException("import.too_large", "The file is larger than 20 MB. Export in smaller parts.");
        try
        {
            return importer.Read(content, currency);
        }
        catch (Exception ex) when (ex is not DomainException and not OutOfMemoryException)
        {
            throw new DomainException("import.plugin_failed", $"The {importer.Label} add-in couldn't read the file: {ex.Message}");
        }
    }

    public async Task<MigrationResult> PreviewAsync(MigrationData data, CancellationToken ct = default) => (await PlanAsync(data, ct)).Result;

    public Task<MigrationResult> ImportAsync(MigrationData data, CancellationToken ct = default) => ImportAsync(data, null, ct);

    public async Task<MigrationResult> ImportAsync(MigrationData data, bool? historyInAnotherFile, CancellationToken ct = default)
    {
        var plan = await PlanAsync(data, ct);
        if (plan.Result.ErrorCount > 0)
            throw new DomainException("import.has_errors", $"{plan.Result.ErrorCount} row(s) have errors. Fix them and import again; nothing was imported.");
        if (plan.Result.NewCount == 0)
            throw new DomainException("import.nothing_new", "Everything in this file is already in OpenBook.");

        await using var transaction = await unitOfWork.BeginAsync(ct);

        // Parents before children; each new account is saved so the next can refer to it.
        var taxLines = new Dictionary<Guid, string?>();
        // The chart as it was, and the accounts made here by full name: a parent is one or the other, so the chart isn't read again per account.
        var chart = await accounts.GetChartAsync(ct);
        static string Key(string fullName) => string.Join(Account.PathSeparator, fullName.Split(Account.PathSeparator).Select(p => p.Trim()));
        var madeHere = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in plan.Accounts.OrderBy(a => a.FullName.Count(c => c == Account.PathSeparator)))
        {
            var cut = a.FullName.LastIndexOf(Account.PathSeparator);
            var parentId = cut < 0 ? null
                : madeHere.TryGetValue(Key(a.FullName[..cut]), out var newParent) ? newParent : chart.FindByFullName(a.FullName[..cut])?.Id;
            var made = await accounts.CreateAsync(new CreateAccountCommand(a.FullName[(cut + 1)..], a.Type, a.Number, parentId, a.Description, ImportCode: a.ImportCode), ct);
            madeHere[Key(a.FullName)] = made.Id;
            if (a.TaxLine is not null)
                taxLines[made.Id] = a.TaxLine;
        }

        // The tax lines the old program gave them, where one of this company's form fits.
        if (taxLines.Count > 0)
            await accounts.MapTaxLinesAsync(taxLines, ct);

        // Accounts here already by name keep the file's code, for journal files that name them by it.
        if (plan.KeptCodes.Count > 0)
            await accounts.KeepImportCodesAsync(plan.KeptCodes.ToDictionary(k => chart.FindByFullName(k.FullName)!.Id, k => k.Code), ct);

        // Parents before their jobs. A job's parent is new in this file, or already in the books.
        var madeCustomers = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var heldCustomers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.DisplayName, c => c.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var c in plan.Customers.OrderBy(c => c.FullName.Count(x => x == ':')))
        {
            Guid? parent = c.Parent is null ? null : madeCustomers.TryGetValue(c.Parent, out var made) ? made : heldCustomers.GetValueOrDefault(c.ParentName!);
            var created = await customers.CreateAsync(parent is { } id && id != Guid.Empty ? c.Details with { ParentId = id, BillWithParent = true } : c.Details, ct);
            madeCustomers[c.FullName] = created.Id;
        }

        var madeVendors = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in plan.Vendors)
            madeVendors[v.DisplayName] = (await vendors.CreateAsync(v, ct)).Id;

        var final = await accounts.GetChartAsync(ct);
        var madeItems = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var stock = new List<Inventory.OpeningStockLine>();
        var inventoryOf = new Dictionary<Guid, Guid>(); // item → its inventory account
        foreach (var (details, incomeAccount, quantity) in plan.Items)
        {
            var item = await items.CreateAsync(details with { IncomeAccountId = final.FindByFullName(incomeAccount)!.Id }, ct);
            madeItems[item.Name] = item.Id;
            inventoryOf[item.Id] = item.InventoryAssetAccountId ?? Guid.Empty;
            if (quantity > 0m)
                stock.Add(new Inventory.OpeningStockLine(item.Id, quantity, details.PurchaseCost));
        }


        // The old program's classes: found by full name, else created (parents first), and class tracking turned on.
        var classes = await ClassesAsync(plan.Transactions.SelectMany(t => t.Lines).Select(l => l.Class), ct);
        Guid? ClassOf(SourceLine l) => l.Class is { Length: > 0 } c && classes.TryGetValue(c.Trim(), out var id) ? id : null;

        var batch = Guid.CreateVersion7();
        foreach (var t in plan.Transactions)
        {
            var lines = t.Lines.Select(l => l.Amount > 0m
                ? JournalLineDraft.Dr(final.FindByFullName(l.Account)!.Id, l.Amount, LineMemo(l.Memo), ClassOf(l))
                : JournalLineDraft.Cr(final.FindByFullName(l.Account)!.Id, -l.Amount, LineMemo(l.Memo), ClassOf(l))).ToList();
            await engine.StageAsync(new PostJournalEntryCommand(t.Date, lines, JournalEntry.Fit(t.Memo), JournalEntry.ImportSource, batch), ct);
        }

        if (plan.Transactions.Count > 0)
            await engine.SaveAsync(ct);

        // What was still unpaid, each with its entry in the history above or from an earlier file.
        if (plan.OpenDocuments.Count > 0)
            await openDocuments.MakeAsync(plan.OpenDocuments, await UnsortedAsync(ct), inHistory: true, ct);

        // Stock on hand: on the last date of the history, whose inventory account already holds its value. Without history
        // in this file, it's held when the history comes in another file (as the QuickBooks export helper and IIF lists
        // then transactions do), said by whoever imports, or found already in the books; otherwise it's new value.
        if (stock.Any(l => Worth(l.Quantity, l.UnitCost) != 0m))
        {
            var held = plan.Transactions.Count > 0
                || (historyInAnotherFile ?? await HistoryHoldsStockAsync(stock.Select(l => inventoryOf[l.ItemId]).Distinct().ToList(), ct));
            await openingStock.RecordAsync(plan.Transactions.Count > 0 ? plan.Transactions.Max(t => t.Date) : CompanyTime.Today, stock, alreadyInBooks: held, ct);
        }

        // Inactive ones last, jobs before their customers (a customer with active jobs stays active).
        foreach (var c in plan.Customers.Where(c => plan.Inactive.Contains(("c", c.Details.DisplayName))).OrderByDescending(c => c.FullName.Count(x => x == ':')))
            await customers.SetActiveAsync(madeCustomers[c.FullName], false, ct);
        foreach (var (kind, name) in plan.Inactive)
        {
            if (kind == "v" && madeVendors.TryGetValue(name, out var vendorId))
                await vendors.SetActiveAsync(vendorId, false, ct);
            else if (kind == "i" && madeItems.TryGetValue(name, out var itemId))
                await items.SetActiveAsync(itemId, false, ct);
        }

        await transaction.CommitAsync(ct);
        return plan.Result;
    }

    /// <summary>For an unpaid document whose entry in the history went to an account a document can't post to.</summary>
    private async Task<Guid> UnsortedAsync(CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        return (chart.Ordered(includeInactive: false).Select(x => x.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income), ct)).Id;
    }

    /// <summary>History imported earlier posts to these inventory accounts, so it already carries the stock's value.</summary>
    private async Task<bool> HistoryHoldsStockAsync(IReadOnlyList<Guid> inventoryAccounts, CancellationToken ct)
    {
        if ((await engine.ListAsync(new JournalEntryFilter(Source: JournalEntry.ImportSource, Take: 1), ct)).Total == 0)
            return false;
        foreach (var account in inventoryAccounts.Where(a => a != Guid.Empty))
            if (await ledger.HasPostingsAsync(account, ct))
                return true;
        return false;
    }

    private async Task<Dictionary<string, Guid>> ClassesAsync(IEnumerable<string?> names, CancellationToken ct)
    {
        var wanted = names.OfType<string>().Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0)
            return known;
        foreach (var c in await segments.ListAsync(Domain.Segments.SegmentKind.Class, ct: ct))
            known[c.FullName] = c.Segment.Id;
        foreach (var full in wanted)
        {
            var parts = full.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Guid? parent = null;
            for (var i = 0; i < parts.Length; i++)
            {
                var path = string.Join(':', parts[..(i + 1)]);
                if (!known.TryGetValue(path, out var id))
                    known[path] = id = (await segments.CreateAsync(Domain.Segments.SegmentKind.Class, parts[i], parent, ct)).Id;
                parent = id;
            }

            known[full] = parent!.Value;
        }

        var tracking = await segments.GetTrackingAsync(ct);
        if (!tracking.Classes)
            await segments.SetTrackingAsync(tracking with { Classes = true }, ct);
        return known;
    }

    private async Task<string> HomeCurrencyAsync(CancellationToken ct) => (await companies.GetRequiredCompanyAsync(ct)).HomeCurrency.Code;

    /// <param name="ImportCode">The file's code for it, kept because it couldn't be the number (see <see cref="Account.ImportCode"/>).</param>
    private sealed record PlannedAccount(string FullName, AccountType Type, string? Number, string? Description, string? TaxLine = null, string? ImportCode = null);

    /// <param name="ParentName">What the parent is called here: a repeated job name is told apart from the source's.</param>
    private sealed record PlannedCustomer(CustomerDetails Details, string FullName, string? Parent, string? ParentName);

    private static decimal Worth(decimal quantity, decimal unitCost) => decimal.Round(quantity * unitCost, 2, MidpointRounding.AwayFromZero);

    private static string? LineMemo(string? memo) => memo is { Length: > 1000 } ? memo[..1000] : memo;

    private sealed record PlannedTransaction(DateOnly Date, string? Memo, IReadOnlyList<SourceLine> Lines);

    private sealed record Plan(
        MigrationResult Result,
        List<PlannedAccount> Accounts,
        List<PlannedCustomer> Customers,
        List<VendorDetails> Vendors,
        List<(ItemDetails Details, string IncomeAccount, decimal Quantity)> Items,
        List<PlannedTransaction> Transactions,
        HashSet<(string Kind, string Name)> Inactive,
        List<(string FullName, string Code)> KeptCodes,
        List<HistoryDocument> OpenDocuments);

    private async Task<Plan> PlanAsync(MigrationData data, CancellationToken ct)
    {
        var rows = new List<MigrationRow>();
        var warnings = data.Warnings.ToList();
        var chart = await accounts.GetChartAsync(ct);
        var company = await companies.GetRequiredCompanyAsync(ct);
        var form = TaxLines.FormFor(company.BusinessType);

        // Accounts: what the file adds, so later rows can refer to them.
        var plannedAccounts = new List<PlannedAccount>();
        var types = new Dictionary<string, AccountType?>(StringComparer.OrdinalIgnoreCase); // null = not part of the books
        // The file's codes that can't be account numbers here, and the account each names: journal lines that name an
        // account by code ("#090") mean that one, not whichever account here has the number (Xero).
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keptCodes = new List<(string FullName, string Code)>();
        bool CodeFree(string code) => !codes.ContainsKey(code) && !chart.All.Any(x => string.Equals(x.ImportCode, code, StringComparison.OrdinalIgnoreCase));
        foreach (var a in data.Accounts)
        {
            var name = a.FullName;
            if (a.SkipReason is not null)
            {
                types[name] = null;
                rows.Add(new MigrationRow(MigrationKind.Account, a.Line, name, a.TypeLabel, MigrationRowStatus.Skipped, a.SkipReason));
                continue;
            }

            var existing = chart.FindByFullName(name);
            if (existing is not null)
            {
                types[name] = existing.Type;
                string? kept = null;
                if (Try(() => Account.NormalizeNumber(a.Number)) is null && Account.NormalizeNumber(a.Number) is { } code
                    && !string.Equals(existing.Number, code, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(existing.ImportCode, code, StringComparison.OrdinalIgnoreCase) && CodeFree(code))
                {
                    codes[code] = name;
                    keptCodes.Add((name, code));
                    kept = $"Its code {code} is kept, so journals from the same program that name it by code find it.";
                }

                rows.Add(new MigrationRow(MigrationKind.Account, a.Line, name, existing.Type.Describe(), MigrationRowStatus.Exists, kept));
                continue;
            }

            var error = a.Type is null ? $"Unknown account type '{a.TypeLabel}'." : ValidateAccountName(name);
            var number = a.Number;
            string? importCode = null;
            var note = a.Note;
            if (error is null && number is not null)
                error = Try(() => Account.NormalizeNumber(number));
            if (error is null && number is not null && (chart.All.Any(x => string.Equals(x.Number, number, StringComparison.OrdinalIgnoreCase))
                || plannedAccounts.Any(p => string.Equals(p.Number, number, StringComparison.OrdinalIgnoreCase))))
            {
                // A file from another program can't be edited, and the starter chart uses the common numbers.
                note = $"Number {number} is already used here, so it comes in without a number (journals that name it by code still find it).";
                if (CodeFree(number))
                {
                    codes[number] = name;
                    importCode = number;
                }

                number = null;
            }

            if (error is null && a.Type is { } accountType)
                error = Try(() => Account.Create(name[(name.LastIndexOf(Account.PathSeparator) + 1)..], accountType, null, null, a.Description));
            var cut = name.LastIndexOf(Account.PathSeparator);
            if (error is null && cut >= 0)
            {
                var parentName = name[..cut];
                var parentType = chart.FindByFullName(parentName)?.Type ?? plannedAccounts.FirstOrDefault(p => string.Equals(p.FullName, parentName, StringComparison.OrdinalIgnoreCase))?.Type;
                error = parentType is null ? $"Its parent '{parentName}' isn't in the file (before it) or the chart."
                    : parentType != a.Type ? $"A subaccount must have its parent's type ({parentType.Value.Describe()})." : null;
            }

            if (error is null && plannedAccounts.Any(p => string.Equals(p.FullName, name, StringComparison.OrdinalIgnoreCase)))
                error = "This account appears twice.";
            if (error is null)
            {
                plannedAccounts.Add(new PlannedAccount(name, a.Type!.Value, number, a.Description, a.Type!.Value.IsBalanceSheet() ? null : TaxLines.FromName(a.TaxLine, form)?.Key, importCode));
                types[name] = a.Type;
            }

            rows.Add(new MigrationRow(MigrationKind.Account, a.Line, name, a.Type?.Describe() ?? a.TypeLabel,
                error is null ? MigrationRowStatus.New : MigrationRowStatus.Error, error ?? note));
        }

        // Some sources name accounts by number ("#4000"): the account that kept that code from the same program (in this
        // file or an earlier one), else the chart's account with that number, or one the file adds.
        string Resolve(string name) => !name.StartsWith('#') ? name
            : codes.TryGetValue(name[1..], out var kept) ? kept
            : chart.All.FirstOrDefault(a => string.Equals(a.ImportCode, name[1..], StringComparison.OrdinalIgnoreCase)) is { } coded ? chart.FullName(coded.Id)
            : chart.All.FirstOrDefault(a => string.Equals(a.Number, name[1..], StringComparison.OrdinalIgnoreCase)) is { } numbered ? chart.FullName(numbered.Id)
            : plannedAccounts.FirstOrDefault(p => string.Equals(p.Number, name[1..], StringComparison.OrdinalIgnoreCase))?.FullName ?? name;
        AccountType? TypeOf(string name) => types.TryGetValue(name, out var t) ? t : chart.FindByFullName(name)?.Type;
        bool Known(string name) => types.ContainsKey(name) || chart.FindByFullName(name) is not null;

        // Customers and vendors: new names only.
        // What was inactive in the old program comes in, then is made inactive, so its history still has somewhere to go.
        var inactive = new HashSet<(string Kind, string Name)>();
        var existingCustomers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.DisplayName, StringComparer.OrdinalIgnoreCase);
        var customerNames = existingCustomers.Values.ToDictionary(c => c.Id, c => c.DisplayName);
        // What each of the file's customers is called here, by its full name there.
        var calledHere = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var plannedCustomers = new List<PlannedCustomer>();
        foreach (var c in data.Customers)
        {
            var name = c.Details.DisplayName;
            if (c.SkipReason is not null)
            {
                rows.Add(new MigrationRow(MigrationKind.Customer, c.Line, name, c.Details.CompanyName, MigrationRowStatus.Skipped, c.SkipReason));
                continue;
            }

            // Names are unique across all customers, so a job called "Kitchen" under two customers needs telling apart.
            var fullName = c.Parent is null ? name.Trim() : $"{c.Parent}:{name.Trim()}";
            var parentName = c.Parent is null ? null : calledHere.GetValueOrDefault(c.Parent) ?? c.Parent[(c.Parent.LastIndexOf(':') + 1)..].Trim();
            bool Taken(string n) => existingCustomers.ContainsKey(n) || plannedCustomers.Any(p => string.Equals(p.Details.DisplayName, n, StringComparison.OrdinalIgnoreCase));
            // Their job by that name came in with an earlier import.
            bool IsThatJob(string n) => existingCustomers.TryGetValue(n, out var held) && held.ParentId is { } parentId
                && string.Equals(customerNames.GetValueOrDefault(parentId), parentName, StringComparison.OrdinalIgnoreCase);
            var taken = Taken(name.Trim());
            if (taken && c.Parent is not null && !IsThatJob(name.Trim()))
            {
                name = $"{parentName} - {name.Trim()}";
                taken = Taken(name);
            }

            calledHere[fullName] = name.Trim();
            if (taken)
            {
                rows.Add(new MigrationRow(MigrationKind.Customer, c.Line, name, null, MigrationRowStatus.Exists));
                continue;
            }

            var error = Try(() => Customer.Create(c.Details with { DisplayName = name }));
            if (error is null)
            {
                plannedCustomers.Add(new PlannedCustomer(c.Details with { DisplayName = name.Trim() }, fullName, c.Parent, parentName));
                if (c.Inactive)
                    inactive.Add(("c", name.Trim()));
            }

            rows.Add(new MigrationRow(MigrationKind.Customer, c.Line, name, c.Parent is null ? c.Details.CompanyName : $"Job of {c.Parent}", error is null ? MigrationRowStatus.New : MigrationRowStatus.Error, error));
        }

        var existingVendors = (await purchases.ListVendorsAsync(ct)).Select(v => v.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannedVendors = new List<VendorDetails>();
        foreach (var v in data.Vendors)
        {
            var name = v.Details.DisplayName;
            if (v.SkipReason is not null)
            {
                rows.Add(new MigrationRow(MigrationKind.Vendor, v.Line, name, v.Details.CompanyName, MigrationRowStatus.Skipped, v.SkipReason));
                continue;
            }

            if (existingVendors.Contains(name.Trim()) || plannedVendors.Any(p => string.Equals(p.DisplayName, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                rows.Add(new MigrationRow(MigrationKind.Vendor, v.Line, name, null, MigrationRowStatus.Exists));
                continue;
            }

            var error = Try(() => Vendor.Create(v.Details));
            if (error is null)
            {
                plannedVendors.Add(v.Details with { DisplayName = name.Trim() });
                if (v.Inactive)
                    inactive.Add(("v", name.Trim()));
            }

            rows.Add(new MigrationRow(MigrationKind.Vendor, v.Line, name, v.Details.CompanyName, error is null ? MigrationRowStatus.New : MigrationRowStatus.Error, error));
        }

        // Products and services.
        var existingItems = (await sales.ListItemsAsync(ct)).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannedItems = new List<(ItemDetails, string, decimal)>();
        foreach (var i in data.Items)
        {
            var name = i.Name;
            if (existingItems.Contains(name) || plannedItems.Any(p => string.Equals(p.Item1.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                rows.Add(new MigrationRow(MigrationKind.Item, i.Line, name, i.KindLabel, MigrationRowStatus.Exists));
                continue;
            }

            if (i.Type is null)
            {
                rows.Add(new MigrationRow(MigrationKind.Item, i.Line, name, i.KindLabel, MigrationRowStatus.Skipped, i.Note));
                continue;
            }

            // No transaction depends on an item, so one OpenBook can't use is left out rather than stopping the move-in.
            var income = Resolve(i.IncomeAccount ?? string.Empty);
            if (string.IsNullOrWhiteSpace(i.IncomeAccount) || (Known(income) && TypeOf(income)?.ClassOf() != AccountClass.Income))
            {
                rows.Add(new MigrationRow(MigrationKind.Item, i.Line, name, i.KindLabel, MigrationRowStatus.Skipped,
                    string.IsNullOrWhiteSpace(i.IncomeAccount) ? "It has no income account. Add it by hand if you sell it." : $"'{income}' isn't an income account. Add it by hand if you sell it."));
                continue;
            }

            // To four decimals, as quantities and costs are kept; only what's counted has stock.
            var unitCost = decimal.Round(Math.Max(i.UnitCost, 0m), SalesLine.Precision, MidpointRounding.AwayFromZero);
            var quantity = Item.IsTracked(i.Type.Value) ? decimal.Round(Math.Max(i.Quantity, 0m), SalesLine.Precision, MidpointRounding.AwayFromZero) : 0m;
            var error = Try(() => Item.NormalizeName(name))
                ?? (!Known(income) ? $"Its income account '{income}' isn't in the file or the chart." : null)
                ?? Try(() => SalesLine.ValidRate(i.Price))
                ?? Try(() => SalesLine.ValidRate(unitCost))
                ?? Try(() => SalesLine.ValidQuantity(quantity))
                ?? Try(() => Item.Create(new ItemDetails(name, i.Type.Value, Guid.NewGuid(), i.Price, i.Description, InventoryAssetAccountId: Guid.NewGuid(), CostAccountId: Guid.NewGuid())));
            if (error is null)
            {
                plannedItems.Add((new ItemDetails(name, i.Type.Value, Guid.Empty, i.Price, i.Description, PurchaseCost: unitCost, Taxable: i.Taxable ?? true),
                    income, quantity));
                if (i.Inactive)
                    inactive.Add(("i", name));
            }

            rows.Add(new MigrationRow(MigrationKind.Item, i.Line, name, i.KindLabel, error is null ? MigrationRowStatus.New : MigrationRowStatus.Error, error ?? i.Note));
        }

        if (plannedItems.Any(p => p.Item3 > 0m) && plannedItems.All(p => Worth(p.Item3, p.Item1.PurchaseCost) == 0m))
            warnings.Add("The file says how much is on hand but not what it cost, so no stock comes in. Bring it in under Inventory → Import stock on hand, with a unit cost.");

        // Transactions: one journal entry each, unless an earlier import brought it in.
        var plannedTransactions = new List<PlannedTransaction>();
        var dated = data.Transactions.Where(t => t.Date is not null).Select(t => t.Date!.Value).ToList();
        var before = dated.Count == 0 ? null : await ImportedBefore.LoadAsync(engine, dated.Min(), dated.Max(), ct);
        var repeats = 0;
        foreach (var source in data.Transactions)
        {
            var t = source with { Lines = source.Lines.Select(l => l with { Account = Resolve(l.Account) }).ToList() };
            var amount = t.Lines.Where(l => l.Amount > 0m).Sum(l => l.Amount);
            var detail = $"{t.DateText ?? t.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} · {amount.ToString("N2", CultureInfo.CurrentCulture)}";
            if (t.SkipReason is not null || t.Lines.Any(l => types.TryGetValue(l.Account, out var at) && at is null))
            {
                rows.Add(new MigrationRow(MigrationKind.Transaction, t.Line, t.Label, detail, MigrationRowStatus.Skipped,
                    t.SkipReason ?? "It uses an account that isn't part of the books (such as a non-posting account)."));
                continue;
            }

            var errors = (t.Errors ?? []).ToList();
            if (errors.Count == 0 && t.Lines.All(l => l.Amount == 0m))
            {
                rows.Add(new MigrationRow(MigrationKind.Transaction, t.Line, t.Label, detail, MigrationRowStatus.Skipped, "Nothing posted: every amount is zero."));
                continue;
            }

            if (t.Date is not { } date)
            {
                if (errors.Count == 0)
                    errors.Add($"the date '{t.DateText}' can't be read");
                date = default;
            }
            else if (company.IsClosed(date))
                errors.Add($"{date:yyyy-MM-dd} is on or before the closing date");

            var lines = t.Lines.Where(l => l.Amount != 0m).ToList();
            foreach (var l in lines.Where(l => !Known(l.Account)))
                errors.Add($"no account '{l.Account}' in the file or the chart");
            foreach (var l in lines.Where(l => chart.FindByFullName(l.Account) is { IsActive: false }))
                errors.Add($"the account '{l.Account}' is inactive");
            if (lines.Any(l => decimal.Round(l.Amount, 2) != l.Amount))
                errors.Add("amounts can have at most 2 decimal places");
            if (lines.Count < 2)
                errors.Add("it needs at least two lines with amounts");
            if (lines.Sum(l => l.Amount) != 0m)
                errors.Add($"its lines don't balance (off by {Math.Abs(lines.Sum(l => l.Amount)).ToString("N2", CultureInfo.CurrentCulture)})");

            var memo = t.Memo is { Length: > 1000 } full ? full[..1000] : t.Memo;
            if (errors.Count == 0 && before is not null && lines.All(l => chart.FindByFullName(l.Account) is not null)
                && before.Take(date, memo, lines.Select(l => (chart.FindByFullName(l.Account)!.Id, l.Amount))))
            {
                repeats++;
                rows.Add(new MigrationRow(MigrationKind.Transaction, t.Line, t.Label, detail, MigrationRowStatus.Exists, "Imported before: the same date, memo, accounts and amounts."));
                continue;
            }

            if (errors.Count == 0)
                plannedTransactions.Add(new PlannedTransaction(date, memo, lines));
            rows.Add(new MigrationRow(MigrationKind.Transaction, t.Line, t.Label, detail, errors.Count == 0 ? MigrationRowStatus.New : MigrationRowStatus.Error,
                errors.Count == 0 ? null : string.Join("; ", errors.Distinct())));
        }

        if (repeats > 0)
            warnings.Add($"{repeats} transaction{(repeats == 1 ? " matches an entry" : "s match entries")} from an earlier import (same date, memo, accounts and amounts), so {(repeats == 1 ? "it's" : "they're")} left out. If one is a genuine repeat, enter it by hand.");
        if (plannedTransactions.Any(t => t.Lines.Any(l => TypeOf(l.Account) is AccountType.AccountsReceivable or AccountType.AccountsPayable)))
            warnings.Add("On the cash basis these count when they were entered, not when they were paid: take the move-in year's cash-basis figures from your old program.");
        if (plannedTransactions.Any(t => t.Lines.Any(l => TypeOf(l.Account) is AccountType.AccountsReceivable or AccountType.AccountsPayable)))
            warnings.Add(data.OpenDocuments.Count > 0
                ? "Transactions come in as journal entries, so only the invoices and bills still unpaid are on the customers' and vendors' pages."
                : "Some transactions post to A/R or A/P. They come in as journal entries, so they change balances but won't appear as open invoices or bills in aging and statements. For what's still unpaid, import the Open Invoices and Unpaid Bills reports afterwards under Unpaid invoices and bills, ticking \"I've imported the history these are in\".");

        // Unpaid invoices and bills, after the history that has their entries.
        var plannedDocuments = new List<HistoryDocument>();
        if (data.OpenDocuments.Count > 0)
        {
            var numbers = (await sales.ListInvoiceNumbersAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var held = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
            var bills = (await purchases.ListBillsAsync(null, ct)).Where(b => b.Status == DocumentStatus.Posted)
                .Select(b => $"{held.GetValueOrDefault(b.VendorId)}|{b.Reference}|{(b.Reference is null ? $"{b.Date:yyyy-MM-dd}|{b.Total}" : "")}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var d in data.OpenDocuments)
            {
                var invoice = d.Kind == OpenDocumentKind.Invoices;
                var party = (invoice ? calledHere.GetValueOrDefault(d.Party) : null) ?? d.Party[(d.Party.LastIndexOf(':') + 1)..].Trim();
                var number = string.IsNullOrWhiteSpace(d.Number) ? null : d.Number.Trim();
                var key = $"{party}|{number}|{(number is null ? $"{d.Date:yyyy-MM-dd}|{d.Unpaid}" : "")}";
                var document = d.Date is { } on && d.Unpaid is { } unpaid ? new HistoryDocument(d.Kind, d.Line, party, number, on, d.DueDate < on ? on : d.DueDate, unpaid) : null;
                var here = invoice ? number is not null && numbers.Contains(number) : bills.Contains(key);
                string? why = party.Length == 0 ? $"It has no {(invoice ? "customer" : "vendor")}."
                    : document is null ? "Its date or what's unpaid can't be read."
                    : document.Amount <= 0m ? "Nothing is unpaid."
                    : here ? null
                    : invoice && number is null ? "An invoice needs a number. Enter it by hand."
                    : company.IsClosed(document.Date) ? $"{document.Date:yyyy-MM-dd} is on or before the closing date. Enter it by hand."
                    : plannedTransactions.Any(t => t.Date == document.Date && HistoryDocuments.Names(t.Memo, d.Kind, number, party)
                        && t.Lines.Where(l => TypeOf(l.Account) == (invoice ? AccountType.AccountsReceivable : AccountType.AccountsPayable)).Sum(l => l.Amount) * (invoice ? 1m : -1m) >= document.Amount)
                        || await history.FindAsync(document, ct) is not null ? null
                    : "Its transaction isn't in the history, so it stays out: enter it by hand.";
                var name = $"{(invoice ? "Invoice" : "Bill")} {number}".Trim() + $" · {party}";
                if (why is null && !here)
                {
                    plannedDocuments.Add(document!);
                    _ = invoice ? numbers.Add(number!) : bills.Add(key);
                }

                rows.Add(new MigrationRow(invoice ? MigrationKind.OpenInvoice : MigrationKind.OpenBill, d.Line, name,
                    $"{d.Date:yyyy-MM-dd} · {(d.Unpaid ?? 0m).ToString("N2", CultureInfo.CurrentCulture)} unpaid",
                    here ? MigrationRowStatus.Exists : why is null ? MigrationRowStatus.New : MigrationRowStatus.Skipped, why));
            }

            if (plannedDocuments.Count > 0)
                warnings.Add($"{plannedDocuments.Count} unpaid invoice{(plannedDocuments.Count == 1 ? " or bill becomes a document" : "s and bills become documents")} here, so the agings list {(plannedDocuments.Count == 1 ? "it" : "them")} and payments apply. What's unpaid comes out of the imported history on the same day, so no balance changes.");
        }

        if (inactive.Count > 0)
            warnings.Add($"{inactive.Count} customer(s), vendor(s) or item(s) were inactive in the old program; they come in inactive.");
        var stockWithoutHistory = plannedTransactions.Count == 0 && plannedItems.Any(p => Worth(p.Item3, p.Item1.PurchaseCost) != 0m);
        if (stockWithoutHistory)
            warnings.Add("This file brings stock on hand but no transactions. If its history comes in another file (before or after this one), say so when you import, so the stock's value isn't counted twice: the history carries it already.");
        return new Plan(new MigrationResult(rows, warnings) { StockWithoutHistory = stockWithoutHistory }, plannedAccounts, plannedCustomers, plannedVendors, plannedItems, plannedTransactions, inactive, keptCodes, plannedDocuments);
    }

    private static string? ValidateAccountName(string fullName)
    {
        if (fullName.Length == 0)
            return "An account needs a name.";
        foreach (var part in fullName.Split(Account.PathSeparator))
        {
            if (Try(() => Account.NormalizeName(part)) is { } error)
                return error;
        }

        return fullName.Count(c => c == Account.PathSeparator) >= 5 ? "Accounts can be at most 5 levels deep." : null;
    }

    internal static string? Try(Action check)
    {
        try
        {
            check();
            return null;
        }
        catch (DomainException ex)
        {
            return ex.Message;
        }
    }
}
