using System.Globalization;
using OpenBook.Application.Accounts;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Import;

public enum OpenDocumentKind
{
    Invoices,
    Bills,
}

/// <summary>An unpaid invoice or bill in a file.</summary>
public sealed record OpenDocumentRow(int Line, string? Party, bool NewParty, string? Number, DateOnly? Date, DateOnly? DueDate, decimal Amount, ImportRowStatus Status, string? Message);

public sealed record OpenDocumentPlan(IReadOnlyList<OpenDocumentRow> Rows, int NewCount, int ExistingCount, int ErrorCount, decimal Total, int NewParties, decimal BalanceInBooks, IReadOnlyList<string> Warnings,
    decimal Unexplained = 0m, bool InHistory = false)
{
    public bool CanImport => ErrorCount == 0 && NewCount > 0;
}

/// <summary>
/// What customers and vendors still owe and are owed when starting fresh, from a CSV, all or nothing: real invoices and
/// bills for the unpaid amounts, so the agings list them and payments apply. Each is one line for what's unpaid,
/// to an income account or category chosen for the file. A name that isn't on the list is added; a number that's
/// taken is skipped. The accounts receivable and payable accounts get their balances this way, not from opening balances.
/// </summary>
public sealed class OpenDocumentImportService(
    ISalesStore sales,
    IPurchasesStore purchases,
    CustomerService customers,
    VendorService vendors,
    ItemService items,
    InvoiceService invoices,
    BillService bills,
    AccountService accounts,
    ReceivablesService receivables,
    PayablesService payables,
    Reporting.ReportLedger ledger,
    HistoryDocuments history,
    IUnitOfWork unitOfWork)
{
    public const int MaxRows = 5000;
    public const string OpeningItemName = "Opening balance";

    public Task<OpenDocumentPlan> PreviewAsync(OpenDocumentKind kind, string csv, CancellationToken ct = default) => PlanAsync(kind, csv, false, ct);

    public Task<OpenDocumentPlan> PreviewAsync(OpenDocumentKind kind, string csv, bool inHistory, CancellationToken ct = default) => PlanAsync(kind, csv, inHistory, ct);

    /// <param name="kind">Unpaid invoices or unpaid bills.</param>
    /// <param name="csv">The file.</param>
    /// <param name="accountId">The income account for invoices, the category for bills.</param>
    /// <param name="acceptUnexplained">
    /// The receivables or payables accounts hold money no open invoice or bill explains (imported history, a journal
    /// entry): importing would count it twice, so the import is refused unless this says it's been checked (C050).
    /// </param>
    /// <param name="inHistory">
    /// The imported history already holds these invoices or bills as entries: each is made a document, and what's unpaid of it
    /// comes out of the history again on the same day, so nothing is counted twice and no balance changes.
    /// </param>
    /// <param name="ct">Cancels the import.</param>
    public async Task<OpenDocumentPlan> ImportAsync(OpenDocumentKind kind, string csv, Guid accountId, bool acceptUnexplained = false, bool inHistory = false, CancellationToken ct = default)
    {
        var plan = await PlanAsync(kind, csv, inHistory, ct);
        SalesImport.EnsureImportable(plan.ErrorCount, plan.NewCount);
        if (inHistory && Held(kind, plan) < plan.Total)
            throw new DomainException("opendocs.not_in_history",
                $"The {(kind == OpenDocumentKind.Invoices ? "receivables" : "payables")} accounts hold {Math.Max(Held(kind, plan), 0m):N2} that no {(kind == OpenDocumentKind.Invoices ? "invoice" : "bill")} explains, less than the {plan.Total:N2} in this file, so the history can't hold all of these. Import the rest of the history first, or import only the ones it has.");
        if (!inHistory && plan.Unexplained != 0m && !acceptUnexplained)
            throw new DomainException("opendocs.balance_unexplained",
                $"The {(kind == OpenDocumentKind.Invoices ? "receivables" : "payables")} accounts already hold {Math.Abs(plan.Unexplained):N2} that no {(kind == OpenDocumentKind.Invoices ? "invoice" : "bill")} explains. Importing would count it twice. Check where it came from (imported history or a journal entry) and, if these documents are still right, confirm and import again.");
        await using var transaction = await unitOfWork.BeginAsync(ct);
        await MakeAsync([.. plan.Rows.Where(r => r.Status == ImportRowStatus.New)
            .Select(r => new HistoryDocument(kind, r.Line, r.Party!, r.Number, r.Date!.Value, r.DueDate, r.Amount))], accountId, inHistory, ct);
        await transaction.CommitAsync(ct);
        return plan;
    }

    /// <summary>What the accounts hold that no document explains, as money owed.</summary>
    private static decimal Held(OpenDocumentKind kind, OpenDocumentPlan plan) => kind == OpenDocumentKind.Invoices ? plan.Unexplained : -plan.Unexplained;

    /// <summary>
    /// Makes each a document of one line for what's unpaid. One from the history goes to the accounts its entry there used,
    /// and is taken out of it.
    /// </summary>
    /// <param name="accountId">Where one goes that the history doesn't say, or that isn't in it.</param>
    internal async Task MakeAsync(IReadOnlyList<HistoryDocument> documents, Guid accountId, bool inHistory, CancellationToken ct)
    {
        var buyers = documents.Any(d => d.Kind == OpenDocumentKind.Invoices)
            ? (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.DisplayName, StringComparer.OrdinalIgnoreCase) : [];
        var suppliers = documents.Any(d => d.Kind == OpenDocumentKind.Bills)
            ? (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.DisplayName, StringComparer.OrdinalIgnoreCase) : [];
        var openingItems = new Dictionary<Guid, Item>();
        foreach (var d in documents)
        {
            var entry = inHistory ? await history.FindAsync(d, ct) : null;
            var account = entry?.AccountId ?? accountId;
            Guid control;
            if (d.Kind == OpenDocumentKind.Invoices)
            {
                if (!buyers.TryGetValue(d.Party, out var customer))
                    buyers[d.Party] = customer = await customers.CreateAsync(new CustomerDetails(d.Party), ct);
                if (!openingItems.TryGetValue(account, out var item))
                    openingItems[account] = item = await OpeningItemAsync(account, ct);
                control = (await Named(d.Line, () => invoices.CreateAsync(new CreateInvoiceCommand(customer.Id, d.Date,
                    [new SalesLineDraft(item.Id, "Unpaid when moving in", 1m, d.Amount)], d.DueDate, d.Number, TaxCodeId: Guid.Empty), ct))).ReceivableAccountId;
            }
            else
            {
                if (!suppliers.TryGetValue(d.Party, out var vendor))
                    suppliers[d.Party] = vendor = await vendors.CreateAsync(new VendorDetails(d.Party), ct);
                control = (await Named(d.Line, () => bills.CreateAsync(new CreateBillCommand(vendor.Id, d.Date,
                    [new BillLineDraft(account, d.Amount, "Unpaid when moving in")], d.DueDate, d.Number), ct))).PayableAccountId;
            }

            if (inHistory)
                await history.TakeOutAsync(d, entry?.ControlAccountId ?? control, account, ct);
        }
    }

    /// <summary>
    /// The "Opening balance" service that posts to the income account chosen, made when there's none: an earlier file's
    /// may be on another account, and takes the account's name after it then.
    /// </summary>
    private async Task<Item> OpeningItemAsync(Guid accountId, CancellationToken ct)
    {
        var all = await sales.ListItemsAsync(ct);
        var found = all.Where(i => i.Type == ItemType.Service && i.IncomeAccountId == accountId && !i.IsRetainage
                && (string.Equals(i.Name, OpeningItemName, StringComparison.OrdinalIgnoreCase) || i.Name.StartsWith(OpeningItemName + " (", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(i => i.IsActive).ThenBy(i => i.Id).FirstOrDefault();
        if (found is not null)
            return found.IsActive ? found : await items.SetActiveAsync(found.Id, true, ct);

        bool Taken(string name) => all.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        var account = (await accounts.GetChartAsync(ct)).Get(accountId).Name;
        var name = OpeningItemName;
        for (var n = 1; Taken(name); n++)
            name = $"{OpeningItemName} ({(account.Length > 60 ? account[..60].TrimEnd() : account)}{(n == 1 ? "" : $" {n}")})";
        return await items.CreateAsync(new ItemDetails(name, ItemType.Service, accountId, Taxable: false), ct);
    }

    private static async Task<T> Named<T>(int line, Func<Task<T>> make)
    {
        try
        {
            return await make();
        }
        catch (DomainException ex) when (ex is not ConcurrencyConflictException)
        {
            throw new DomainException(ex.Code, $"Line {line}: {ex.Message}");
        }
    }

    private async Task<OpenDocumentPlan> PlanAsync(OpenDocumentKind kind, string csv, bool inHistory, CancellationToken ct)
    {
        var isInvoice = kind == OpenDocumentKind.Invoices;
        // A report grouped by customer or vendor (QuickBooks' Open Invoices, Unpaid Bills) becomes a plain list first.
        var records = GroupedReport.Flatten(csv, isInvoice ? "Customer" : "Vendor", out var leftOut) ?? SalesImport.Records(csv, MaxRows);
        if (records.Count - 1 > MaxRows)
            throw new DomainException("import.too_many_rows", $"Import at most {MaxRows:N0} rows at a time.");
        var cols = new CsvColumns(records[0]);
        var partyColumn = (isInvoice ? cols.Find("customer", "name", "customername", "client") : cols.Find("vendor", "name", "vendorname", "supplier"))
            ?? throw new DomainException("import.no_name_column", $"The file needs a {(isInvoice ? "Customer" : "Vendor")} column.");
        var dateColumn = cols.Find("date", "invoicedate", "billdate", "txndate") ?? throw new DomainException("import.no_date_column", "The file needs a date column.");
        var amountColumn = cols.Find("openbalance", "balance", "amountdue", "due", "amount", "total", "unpaid", "openamount")
            ?? throw new DomainException("import.no_amount_column", "The file needs an amount column (\"Open balance\" or \"Amount\").");
        var numberColumn = cols.Find("number", "num", "no", "invoicenumber", "invoiceno", "billnumber", "billno", "reference", "refno");
        var dueColumn = cols.Find("duedate", "due");

        var warnings = new List<string>();
        if (leftOut.Count > 0)
            warnings.Add($"{leftOut.Count} {(leftOut.Count == 1 ? "line isn't" : "lines aren't")} {(isInvoice ? "an invoice" : "a bill")} (credits and money on account, {leftOut.Amount:N2} in all), so {(leftOut.Count == 1 ? "it's" : "they're")} left out. Enter them on their own if they can still be used.");
        var dateTexts = records.Skip(1).SelectMany(r => new[] { CsvColumns.Field(r, dateColumn), CsvColumns.Field(r, dueColumn) }).OfType<string>().ToList();
        var order = StatementValues.DetectDateOrder(dateTexts, CultureInfo.CurrentCulture, out var ambiguous);
        if (ambiguous)
            warnings.Add($"Every date could be read either day-first or month-first; they were read {(order == DateOrder.DayFirst ? "day-first" : "month-first")}. Check them.");

        var parties = isInvoice
            ? (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.DisplayName, c => c.Id, StringComparer.OrdinalIgnoreCase)
            : (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.DisplayName, v => v.Id, StringComparer.OrdinalIgnoreCase);
        var taken = isInvoice
            ? (await sales.ListInvoiceNumbersAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : (await purchases.ListBillsAsync(null, ct)).Where(b => b.Status == DocumentStatus.Posted && b.Reference is not null).Select(b => $"{b.VendorId}|{b.Reference}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newParties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A job ("Acme:Kitchen") is here under its own name, or with its customer's in front where that was taken.
        string? Called(string? name)
        {
            if (name is null || parties.ContainsKey(name) || name.LastIndexOf(':') is var cut && cut < 0)
                return name;
            var (parent, leaf) = (name[..cut][(name[..cut].LastIndexOf(':') + 1)..].Trim(), name[(cut + 1)..].Trim());
            return parties.ContainsKey($"{parent} - {leaf}") ? $"{parent} - {leaf}" : leaf;
        }

        var rows = new List<OpenDocumentRow>();
        foreach (var r in records.Skip(1))
        {
            string? F(int? c) => CsvColumns.Field(r, c);
            var party = Called(F(partyColumn)?.Trim());
            var number = F(numberColumn)?.Trim();
            var hasDate = StatementValues.TryParseDate(F(dateColumn), order, out var date);
            var hasAmount = StatementValues.TryParseAmount(F(amountColumn), out var amount);
            DateOnly? due = StatementValues.TryParseDate(F(dueColumn), order, out var dueOn) ? dueOn : null;
            var message = !hasDate ? "The date can't be read."
                : string.IsNullOrEmpty(party) ? $"There's no {(isInvoice ? "customer" : "vendor")}."
                : !hasAmount ? "The amount can't be read."
                : amount < 0m ? "Enter credits on their own: this imports what's owed."
                : isInvoice && string.IsNullOrEmpty(number) ? "An invoice needs a number."
                : null;
            if (message is not null)
            {
                rows.Add(new OpenDocumentRow(r.Line, party, false, number, hasDate ? date : null, due, 0m, ImportRowStatus.Error, message));
                continue;
            }

            var isNew = !parties.TryGetValue(party!, out var partyId);
            var key = isInvoice ? number! : $"{partyId}|{number}";
            if (amount == 0m || (number is not null && !isNew && taken.Contains(key)) || (isInvoice && taken.Contains(key)))
            {
                rows.Add(new OpenDocumentRow(r.Line, party, false, number, date, due, amount, ImportRowStatus.Exists, amount == 0m ? "Nothing owed." : "That number is already in the books."));
                continue;
            }

            if (number is not null)
                taken.Add(key);
            if (isNew)
                newParties.Add(party!);
            rows.Add(new OpenDocumentRow(r.Line, party, isNew, number, date, due, amount, ImportRowStatus.New, null));
        }

        // What's already in the account would be doubled.
        var type = isInvoice ? AccountType.AccountsReceivable : AccountType.AccountsPayable;
        var chart = await accounts.GetChartAsync(ct);
        var held = chart.Ordered(includeInactive: true).Where(x => x.Account.Type == type).Select(x => x.Account.Id).ToHashSet();
        var today = CompanyTime.Today;
        var balance = (await ledger.TotalsAsync(Domain.Ledger.ReportBasis.Accrual, today, today, ct)).Where(l => held.Contains(l.AccountId)).Sum(l => l.Amount);
        // As the agings have it on the same day: money on account and open credits explain the accounts too.
        var inDocuments = isInvoice
            ? (await receivables.AgingAsync(today, ct)).Totals.Total
            : -(await payables.AgingAsync(today, ct)).Totals.Total;
        var unexplained = (isInvoice ? 1m : -1m) * (balance - inDocuments);
        if (inHistory)
        {
            var coming = rows.Where(r => r.Status == ImportRowStatus.New).Sum(r => r.Amount);
            if (unexplained < coming)
                warnings.Add($"The {(isInvoice ? "receivables" : "payables")} accounts hold {Math.Max(unexplained, 0m):N2} that no {(isInvoice ? "invoice" : "bill")} explains, less than the {coming:N2} here, so the history doesn't hold all of these.");
            else if (unexplained > coming)
                warnings.Add($"After this, {unexplained - coming:N2} in the {(isInvoice ? "receivables" : "payables")} accounts still has no {(isInvoice ? "invoice" : "bill")} behind it: credits, payments on account, or ones this file doesn't have.");
        }
        else if (balance != inDocuments)
            warnings.Add($"The {(isInvoice ? "receivables" : "payables")} accounts hold {Math.Abs(balance - inDocuments):N2} that no {(isInvoice ? "invoice" : "bill")} explains, from imported history or a journal entry. Importing these adds to that, so check it first.");
        var added = rows.Where(r => r.Status == ImportRowStatus.New).ToList();
        return new OpenDocumentPlan(rows, added.Count, rows.Count(r => r.Status == ImportRowStatus.Exists), rows.Count(r => r.Status == ImportRowStatus.Error),
            added.Sum(r => r.Amount), newParties.Count, balance, warnings, balance - inDocuments, inHistory);
    }
}
