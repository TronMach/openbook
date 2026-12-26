using System.Globalization;
using System.Security.Claims;
using System.Text;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.CustomFields;
using OpenBook.Application.Import;
using OpenBook.Application.Pricing;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.CustomFields;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

public enum ItemFileRowStatus
{
    New,
    Changed,
    Unchanged,
    Error,
    /// <summary>A row that isn't a product or service (a QuickBooks sales tax item, subtotal, payment...): left out, with why in the message.</summary>
    Skipped,
}

/// <param name="Changes">What the row changes, as people read it ("Price: 10.00 → 12.00").</param>
public sealed record ItemFileRow(int Line, string? Item, ItemFileRowStatus Status, IReadOnlyList<string> Changes, string? Message)
{
    /// <summary>How the row was read, where it isn't plain (below-zero stock brought in as 0, a QuickBooks type taken as another).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>A column the file has that nothing in OpenBook takes, which the import can make an item custom field (text) for.</summary>
/// <param name="Column">The header, as the file has it: what <see cref="ItemFileOptions.NewFields"/> names.</param>
/// <param name="Name">The field's name (the header without a "Field: " in front).</param>
/// <param name="Filled">How many rows have something in it.</param>
/// <param name="Chosen">Whether this import makes it.</param>
public sealed record ItemFileNewField(string Column, string Name, int Filled, string? Sample, bool Chosen);

/// <summary>An account the file names that the chart doesn't have; <see cref="ItemFileOptions.Accounts"/> says which account takes its place.</summary>
/// <param name="Key">What <see cref="ItemFileOptions.Accounts"/> is keyed by: the kind, a colon and the name.</param>
/// <param name="Kind">"income", "inventory asset" or "cost".</param>
/// <param name="Choices">Accounts that can take its place (for stock accounts, <see cref="Guid.Empty"/> is the usual one, made on first use).</param>
/// <param name="Suggested">The likeliest choice, for a page to start with.</param>
public sealed record ItemFileMissingAccount(string Key, string Name, string Kind, IReadOnlyList<ItemFileAccountChoice> Choices, Guid? Suggested, Guid? Chosen);

public sealed record ItemFileAccountChoice(Guid Id, string Name);

/// <summary>A row whose On hand was below zero: it comes in as 0, since stock can't start below zero.</summary>
public sealed record ItemFileBelowZero(int Line, string? Item, decimal Quantity);

/// <param name="Problem">A refusal the rows themselves pass but the import as a whole hit (found by trying it).</param>
/// <param name="ProblemCode">The refusal's code, so a page can ask for the closing date password.</param>
public sealed record ItemFilePlan(IReadOnlyList<ItemFileRow> Rows, int StockChanges, string? Problem, string? ProblemCode = null)
{
    public int NewCount => Rows.Count(r => r.Status == ItemFileRowStatus.New);
    public int ChangedCount => Rows.Count(r => r.Status == ItemFileRowStatus.Changed);
    public int UnchangedCount => Rows.Count(r => r.Status == ItemFileRowStatus.Unchanged);
    public int ErrorCount => Rows.Count(r => r.Status == ItemFileRowStatus.Error);
    public int SkippedCount => Rows.Count(r => r.Status == ItemFileRowStatus.Skipped);
    public bool CanImport => ErrorCount == 0 && Problem is null && NewCount + ChangedCount > 0;

    /// <summary>Whether the file was read as a QuickBooks Desktop item list (its column names, and columns OpenBook doesn't have as custom fields).</summary>
    public bool QuickBooks { get; init; }

    /// <summary>Columns nothing takes, which can become item custom fields.</summary>
    public IReadOnlyList<ItemFileNewField> NewFields { get; init; } = [];

    /// <summary>Columns left out, each with why ("Tax Agency: a QuickBooks sales tax setting").</summary>
    public IReadOnlyList<string> IgnoredColumns { get; init; } = [];

    /// <summary>Preferred vendors the file names that aren't in OpenBook (made when <see cref="ItemFileOptions.AddMissingVendors"/>).</summary>
    public IReadOnlyList<string> MissingVendors { get; init; } = [];

    public IReadOnlyList<ItemFileMissingAccount> MissingAccounts { get; init; } = [];

    public IReadOnlyList<ItemFileBelowZero> BelowZero { get; init; } = [];
}

/// <param name="Date">The date of the stock adjustment made for changed quantities.</param>
/// <param name="WarehouseId">Whose stock the On hand column is: null for the default warehouse.</param>
/// <param name="AdjustmentAccountId">Where stock changes are counted: null for "Inventory Shrinkage", <see cref="Guid.Empty"/> for Opening Balance Equity.</param>
public sealed record ItemFileOptions(DateOnly Date, Guid? WarehouseId = null, Guid? AdjustmentAccountId = null)
{
    /// <summary>Headers of columns to make item custom fields (text) for, from <see cref="ItemFilePlan.NewFields"/>.</summary>
    public IReadOnlyCollection<string> NewFields { get; init; } = [];

    /// <summary>Make the preferred vendors that aren't in OpenBook (by name only); otherwise their rows are refused.</summary>
    public bool AddMissingVendors { get; init; }

    /// <summary>Which account takes the place of each of <see cref="ItemFilePlan.MissingAccounts"/>, by its key.</summary>
    public IReadOnlyDictionary<string, Guid> Accounts { get; init; } = new Dictionary<string, Guid>();
}

/// <summary>
/// Products and services as one spreadsheet that goes out and comes back: details, pricing (price, cost, quantity
/// breaks, a column per per-item price level), stock on hand in one warehouse and a column per item custom field.
/// Rows match items by the Item ID column, else by name; others are new. Columns left out of the file change nothing;
/// a blank cell keeps the type, active, prices, taxable, accounts, cost method and tracking, and clears everything else
/// (a blank On hand leaves stock alone). A changed On hand becomes one stock adjustment, like a physical count. All or
/// nothing, in one transaction; the preview tries the whole import and rolls it back.
/// It also reads a QuickBooks Desktop item list as QuickBooks exports it (<see cref="QuickBooksLayout"/>): its column names,
/// "Not-active" and Tax/Non, Other Charge as a service, sales tax and other non-product rows skipped, below-zero stock
/// brought in as 0, and its other columns (Pack Size, MPN...) offered as new item custom fields. Any file can have
/// missing preferred vendors made and missing accounts stood in for (<see cref="ItemFileOptions"/>).
/// </summary>
public sealed class ItemFileService(
    ISalesStore sales,
    IPurchasesStore purchases,
    IInventoryStore stock,
    ItemService items,
    PricingService pricing,
    CustomFieldService fields,
    InventoryService inventory,
    InventoryAdjustmentService adjustments,
    WarehouseService warehouses,
    AccountService accounts,
    VendorService vendors,
    IUnitOfWork unitOfWork)
{
    public const int MaxRows = 5000;
    public const string AdjustmentReference = "Item file";

    /// <summary>The most item custom fields one import makes: each is a value on every row.</summary>
    public const int MaxNewFields = 100;

    private const string IdHeader = "Item ID";
    private const string LevelPrefix = "Price level: ";
    private const string FieldPrefix = "Field: ";

    private static readonly string[] BuiltInHeaders =
    [
        IdHeader, "Item", "Type", "Active", "Description", "Category", "Barcode", "Price", "Purchase cost", "Taxable", "Income account",
        "Inventory asset account", "Cost account", "Cost method", "Tracking", "Preferred vendor", "Reorder point", "Reorder quantity",
        "Lead time days", "Weight", "Volume", "Unit", "Pack", "Pack size", "Whole packs only", "Minimum order", "Other barcodes", "Quantity breaks", "On hand",
    ];

    /// <summary>Every item (inactive ones too) as CSV, with the On hand of <paramref name="warehouseId"/> (null: the default warehouse).</summary>
    public async Task<string> ExportAsync(Guid? warehouseId = null, CancellationToken ct = default)
    {
        var context = await LoadAsync(warehouseId, ct);
        var all = context.Items.Values.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var header = new List<string>(BuiltInHeaders[..^1]);
        header.AddRange(context.Levels.Select(l => LevelPrefix + l.Name));
        header.Add("On hand");
        header.AddRange(context.Fields.Select(FieldHeader));

        var text = new StringBuilder();
        text.Append(string.Join(',', header.Select(ReportCsv.Quote))).Append("\r\n");
        foreach (var item in all)
        {
            var cells = new List<string?>
            {
                item.Id.ToString(),
                item.Name,
                TypeText(item.Type),
                item.IsActive ? "Yes" : "No",
                item.Description,
                item.Category,
                item.Barcode,
                Number(item.Rate),
                Number(item.PurchaseCost),
                item.Taxable ? "Yes" : "No",
                AccountText(context.Chart, item.IncomeAccountId),
                item.InventoryAssetAccountId is { } asset ? AccountText(context.Chart, asset) : null,
                item.CostAccountId is { } cost ? AccountText(context.Chart, cost) : null,
                item.IsInventory ? item.CostMethod == InventoryCostMethod.Average ? "Average" : "FIFO" : null,
                item.IsInventory ? item.Tracking.ToString() : null,
                item.PreferredVendorId is { } v ? context.Vendors.GetValueOrDefault(v)?.DisplayName : null,
                item.ReorderPoint is { } point ? Number(point) : null,
                item.ReorderQuantity is { } quantity ? Number(quantity) : null,
                item.LeadTimeDays?.ToString(CultureInfo.InvariantCulture),
                item.Weight is { } weight ? Number(weight) : null,
                item.Volume is { } volume ? Number(volume) : null,
                item.Unit,
                item.PackUnit,
                item.PackSize is { } packSize ? Number(packSize) : null,
                item.SellsInWholePacks ? "Yes" : "No",
                item.MinimumOrder is { } minimum ? Number(minimum) : null,
                BarcodesText(item.OtherBarcodes),
                BreaksText(item.QuantityBreaks),
            };
            cells.AddRange(context.Levels.Select(l => l.LineFor(item.Id) is { } line ? LevelText(line.Kind, line.Value) : null));
            cells.Add(item.IsInventory ? Number(context.OnHand.GetValueOrDefault(item.Id)) : null);
            var values = context.Values.GetValueOrDefault(item.Id);
            cells.AddRange(context.Fields.Select(f => values?.GetValueOrDefault(f.Id)));
            text.Append(string.Join(',', cells.Select(c => ReportCsv.Quote(c ?? string.Empty)))).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>What the file would do, row by row; when the rows are good, the import is tried and rolled back to find anything else in the way.</summary>
    /// <param name="tryIt">False leaves that try out, which makes every item: enough to see what the file asks to be chosen.</param>
    public async Task<ItemFilePlan> PreviewAsync(string csv, ItemFileOptions options, bool tryIt = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var plan = await PlanAsync(csv, options, ct);
        var result = plan.Result();
        if (!tryIt || result.ErrorCount > 0 || result.NewCount + result.ChangedCount == 0)
            return result;

        // Without a commit, disposing the transaction rolls everything back.
        await using var transaction = await unitOfWork.BeginAsync(ct);
        try
        {
            await ApplyAsync(plan, options, ct);
        }
        catch (DomainException ex)
        {
            return result with { Problem = ex.Message, ProblemCode = ex.Code };
        }

        return result;
    }

    /// <summary>Makes the file's changes, all or nothing.</summary>
    public async Task<ItemFilePlan> ImportAsync(string csv, ItemFileOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var plan = await PlanAsync(csv, options, ct);
        var result = plan.Result();
        if (result.ErrorCount > 0)
            throw new DomainException("import.has_errors", $"{result.ErrorCount} row(s) have errors. Fix them and import again; nothing was imported.");
        if (result.NewCount + result.ChangedCount == 0)
            throw new DomainException("import.nothing_new", "Nothing in the file is different from the books.");

        await using var transaction = await unitOfWork.BeginAsync(ct);
        await ApplyAsync(plan, options, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task ApplyAsync(Plan plan, ItemFileOptions options, CancellationToken ct)
    {
        // What the rows refer to by stand-in ids until it's made: vendors first, then custom fields.
        var made = new Dictionary<Guid, Guid>();
        foreach (var (name, standIn) in plan.NewVendors)
            made[standIn] = (await vendors.CreateAsync(new VendorDetails(name), ct)).Id;
        var madeFields = await fields.CreateManyAsync(CustomFieldTarget.Item, [.. plan.NewFields.Select(f => new CustomFieldDetails(f.Name, CustomFieldType.Text))], ct);
        for (var i = 0; i < madeFields.Count; i++)
            made[plan.NewFields[i].Id] = madeFields[i].Id;

        // Everything the rows are checked against is read once, after the usual stock accounts are made: a read for each row
        // made the time grow with the square of the list.
        var changed = plan.Rows.Where(r => r.Status is ItemFileRowStatus.New or ItemFileRowStatus.Changed).ToList();
        foreach (var row in changed.Where(r => r.Existing is null || r.DetailsChanged))
            row.Details = await items.WithInventoryAccountsAsync(row.Details!, ct);
        var known = await items.ReadKnownAsync(ct);

        var ids = new Dictionary<RowPlan, Guid>();
        // Made inactive after the stock adjustment, so an inactive item's starting stock still comes in.
        var deactivate = new List<(RowPlan Row, Guid Id)>();
        foreach (var row in changed)
        {
            try
            {
                var details = row.Details!;
                if (details.PreferredVendorId is { } vendorId && made.TryGetValue(vendorId, out var madeVendor))
                    details = details with { PreferredVendorId = madeVendor };
                Item item;
                if (row.Existing is null)
                    item = await items.StageAsync(details, known, ct);
                else
                {
                    item = row.Existing;
                    if (row.DetailsChanged)
                        item = await items.UpdateAsync(item.Id, details, known, ct);
                }

                if (row.Active is { } active && active != item.IsActive)
                {
                    if (active)
                        await items.StageActiveAsync(item.Id, active, ct);
                    else
                        deactivate.Add((row, item.Id));
                }

                ids[row] = item.Id;
            }
            catch (DomainException ex)
            {
                throw new DomainException(ex.Code, $"Line {row.Line} ({row.Name}): {ex.Message}");
            }
        }

        await items.SaveStagedAsync(ct);
        foreach (var row in changed.Where(r => r.Breaks is { } breaks && !SameBreaks(r.Existing?.QuantityBreaks ?? [], breaks)))
        {
            try
            {
                await pricing.SetQuantityBreaksAsync(ids[row], row.Breaks!, ct);
            }
            catch (DomainException ex)
            {
                throw new DomainException(ex.Code, $"Line {row.Line} ({row.Name}): {ex.Message}");
            }
        }

        // All the rows' values in one save: a save each reads every field again and looks through everything saved before it.
        await fields.SaveManyAsync("item", ids.Where(x => x.Key.FieldChanges.Count > 0).ToDictionary(x => x.Value,
            x => (IReadOnlyDictionary<Guid, string?>)x.Key.FieldChanges.ToDictionary(kv => made.GetValueOrDefault(kv.Key, kv.Key), kv => kv.Value)), ct);

        foreach (var level in plan.Levels)
        {
            // Only what the sheet changes: lines keep their field values (L20 E9), and a line that only changes fields
            // (shown blank) stays when its cell is blank.
            var put = new List<PriceLevelLine>();
            var remove = new List<Guid>();
            foreach (var row in plan.Rows.Where(r => ids.ContainsKey(r) && r.LevelPrices.ContainsKey(level.Id)))
            {
                var id = ids[row];
                var price = row.LevelPrices[level.Id];
                var had = level.LineFor(id);
                if (price is null)
                {
                    if (had is not null && had.Kind != PriceLevelLineKind.Unchanged)
                        remove.Add(id);
                }
                else if (had is null || (had.Kind, had.Value) != price.Value)
                {
                    put.Add(new PriceLevelLine(id, price.Value.Kind, price.Value.Value));
                }
            }

            if (put.Count > 0)
                await pricing.PutLevelLinesAsync(level.Id, put, ct);
            if (remove.Count > 0)
                await pricing.RemoveLevelItemsAsync(level.Id, remove, ct);
        }

        // By what each cell was changed by, not a count on the date: the cell shows all the stock there is, whatever its date.
        var place = new StockPlace(options.WarehouseId, null);
        var changes = plan.Rows.Where(r => ids.ContainsKey(r) && r.Counted is not null && r.Counted != r.OnHand)
            .Select(r => new InventoryAdjustmentLineDraft(ids[r], r.Counted!.Value - r.OnHand, null, place)).ToList();
        if (changes.Count > 0)
        {
            await adjustments.CreateAsync(new CreateInventoryAdjustmentCommand(
                options.Date, changes, options.AdjustmentAccountId, AdjustmentReference, "On hand changed in the items spreadsheet"), ct);
        }

        foreach (var (row, id) in deactivate)
        {
            try
            {
                await items.StageActiveAsync(id, false, ct);
            }
            catch (DomainException ex)
            {
                throw new DomainException(ex.Code, $"Line {row.Line} ({row.Name}): {ex.Message}");
            }
        }

        if (deactivate.Count > 0)
            await items.SaveStagedAsync(ct);
    }

    private sealed class RowPlan
    {
        public int Line { get; init; }
        public string? Name { get; init; }
        public ItemFileRowStatus Status { get; set; }
        public List<string> Changes { get; } = [];
        public string? Message { get; set; }
        public Item? Existing { get; init; }
        public ItemDetails? Details { get; set; }
        public bool DetailsChanged { get; set; }
        public bool? Active { get; set; }
        public IReadOnlyList<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)>? Breaks { get; set; }
        /// <summary>Each level column's line: a price or a percent or amount off (L20 E8); null takes the item off.</summary>
        public Dictionary<Guid, (PriceLevelLineKind Kind, decimal Value)?> LevelPrices { get; } = [];
        public Dictionary<Guid, string?> FieldChanges { get; } = [];
        public decimal? Counted { get; set; }
        public decimal OnHand { get; set; }
        public List<string> Notes { get; } = [];
    }

    private sealed class Plan(List<RowPlan> rows, IReadOnlyList<PriceLevel> levels)
    {
        public List<RowPlan> Rows { get; } = rows;
        public IReadOnlyList<PriceLevel> Levels { get; } = levels;
        public bool QuickBooks { get; init; }
        /// <summary>Vendors to make, by name, with the stand-in id the rows use until then.</summary>
        public IReadOnlyDictionary<string, Guid> NewVendors { get; init; } = new Dictionary<string, Guid>();
        /// <summary>Custom fields to make; rows use these (unsaved) fields' ids until then.</summary>
        public List<CustomField> NewFields { get; init; } = [];
        public IReadOnlyList<ItemFileNewField> OfferedFields { get; init; } = [];
        public IReadOnlyList<string> IgnoredColumns { get; init; } = [];
        public IReadOnlyList<string> MissingVendors { get; init; } = [];
        public IReadOnlyList<ItemFileMissingAccount> MissingAccounts { get; init; } = [];
        public IReadOnlyList<ItemFileBelowZero> BelowZero { get; init; } = [];

        public ItemFilePlan Result() => new(
            Rows.Select(r => new ItemFileRow(r.Line, r.Name, r.Status, r.Changes, r.Message) { Notes = r.Notes }).ToList(),
            Rows.Count(r => r.Status is ItemFileRowStatus.New or ItemFileRowStatus.Changed && r.Counted is { } c && c != r.OnHand),
            null)
        {
            QuickBooks = QuickBooks,
            NewFields = OfferedFields,
            IgnoredColumns = IgnoredColumns,
            MissingVendors = MissingVendors,
            MissingAccounts = MissingAccounts,
            BelowZero = BelowZero,
        };
    }

    private sealed record Context(
        IReadOnlyDictionary<Guid, Item> Items,
        ChartOfAccounts Chart,
        IReadOnlyDictionary<Guid, Domain.Purchases.Vendor> Vendors,
        IReadOnlyList<PriceLevel> Levels,
        IReadOnlyList<CustomField> Fields,
        IReadOnlyDictionary<Guid, Dictionary<Guid, string>> Values,
        IReadOnlyDictionary<Guid, decimal> OnHand,
        IReadOnlyList<CustomField> InactiveFields);

    private async Task<Context> LoadAsync(Guid? warehouseId, CancellationToken ct)
    {
        var place = await warehouses.CheckAsync(new StockPlace(warehouseId, null), ct);
        var all = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var onHand = (await inventory.StockByPlaceAsync(null, null, ct)).Where(s => s.Place.WarehouseId == place.WarehouseId)
            .GroupBy(s => s.Item.Id).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        var allItemFields = await fields.ListAsync(CustomFieldTarget.Item, activeOnly: false, ct);
        var itemFields = allItemFields.Where(f => f.IsActive).ToList();
        var values = (await fields.ValuesByRecordAsync(["item"], ct))
            .ToDictionary(kv => kv.Key, kv => kv.Value.Where(e => e.Value is not null).ToDictionary(e => e.Field.Id, e => e.Value!));
        var levels = (await pricing.ListLevelsAsync(includeInactive: false, ct)).Where(l => l.Kind == PriceLevelKind.PerItem).ToList();
        return new Context(all, await accounts.GetChartAsync(ct), (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id), levels, itemFields, values, onHand,
            allItemFields.Where(f => !f.IsActive).ToList());
    }

    private async Task<Plan> PlanAsync(string csv, ItemFileOptions options, CancellationToken ct)
    {
        var records = Csv.Parse(csv ?? string.Empty);
        if (records.Count < 2)
            throw new DomainException("import.empty", "The file needs a header row and at least one row.");
        if (records.Count - 1 > MaxRows)
            throw new DomainException("import.too_many_rows", $"Import at most {MaxRows} rows at a time.");

        var context = await LoadAsync(options.WarehouseId, ct);
        var cols = new CsvColumns(records[0]);
        var quickBooks = QuickBooksLayout.Is(cols);
        var used = new HashSet<int>();
        int? Col(params string[] names)
        {
            var column = cols.Find([.. names.Select(Csv.Normalize)]);
            if (column is { } c)
                used.Add(c);
            return column;
        }

        // What only OpenBook's own file has: in a QuickBooks list, a column with such a name is one of its custom fields.
        int? Ours(params string[] names) => quickBooks ? null : Col(names);
        int? Either(string[] ours, string[] quickBooksNames) => Col(quickBooks ? quickBooksNames : ours);

        var idCol = Ours(IdHeader, "id");
        var nameCol = Either(["Item", "Name", "Product", "Item name"], ["Item", "Item name"])
            ?? throw new DomainException("import.no_name_column", "The file needs an Item column with each item's name.");
        var typeCol = Col("Type", "Item type");
        var activeCol = Col("Active", "Is active", "Active status");
        var descriptionCol = Col("Description", "Sales description");
        var categoryCol = Ours("Category");
        var barcodeCol = Either(["Barcode", "UPC", "SKU"], ["Barcode"]);
        var priceCol = Either(["Price", "Rate", "Sales price"], ["Price", "Sales price"]);
        var costCol = Col("Purchase cost", "Cost", "Unit cost");
        var taxableCol = Col("Taxable", "Sales tax code");
        var incomeCol = Either(["Income account"], ["Income account", "Account"]);
        var assetCol = Col("Inventory asset account", "Asset account");
        var costAccountCol = Col("Cost account", "COGS account", "Cost of goods sold account");
        var methodCol = Ours("Cost method", "Costing");
        var trackingCol = Ours("Tracking");
        var vendorCol = Either(["Preferred vendor", "Vendor"], ["Preferred vendor"]);
        var pointCol = Col("Reorder point", "Reorder pt (min)", "Reorder pt");
        var reorderQtyCol = Ours("Reorder quantity");
        var leadCol = Ours("Lead time days", "Lead time");
        var weightCol = Ours("Weight", "Weight per unit");
        var volumeCol = Ours("Volume", "Volume per unit");
        var unitCol = Ours("Unit", "U/M", "Unit of measure");
        var packCol = Ours("Pack", "Purchase unit");
        var packSizeCol = Ours("Pack size", "Units per pack");
        var wholePacksCol = Ours("Whole packs only");
        var minimumCol = Ours("Minimum order");
        var otherBarcodesCol = Ours("Other barcodes");
        var breaksCol = Ours("Quantity breaks");
        var onHandCol = Either(["On hand", "Quantity on hand", "Qty on hand", "Quantity"], ["Quantity on hand", "On hand"]);
        var levelCols = quickBooks ? [] : context.Levels.Select(l => (Level: l, Column: Col(LevelPrefix + l.Name))).Where(x => x.Column is not null).ToList();

        // A custom field takes "Field: <name>", or its own name where no built-in column already took that column.
        int? Unused(string header)
        {
            var normalized = Csv.Normalize(header);
            for (var i = 0; i < cols.Count; i++)
            {
                if (!used.Contains(i) && Csv.Normalize(cols.HeaderAt(i)) == normalized)
                {
                    used.Add(i);
                    return i;
                }
            }

            return null;
        }

        var fieldCols = context.Fields.Select(f => (Field: f, Column: Col(FieldPrefix + f.Name) ?? Unused(f.Name))).Where(x => x.Column is not null).ToList();

        // Every other column with a header: a custom field to make, or left out with why.
        var offered = new List<ItemFileNewField>();
        var newFields = new List<CustomField>();
        var ignored = new List<string>();
        var dataRows = records.Skip(1).Where(r => !r.Fields.All(string.IsNullOrWhiteSpace)).ToList();
        var taken = new HashSet<string>(context.Fields.Select(f => Csv.Normalize(f.Name)));
        for (var i = 0; i < cols.Count; i++)
        {
            var header = cols.HeaderAt(i).Trim();
            if (used.Contains(i) || header.Length == 0)
                continue;
            var normalized = Csv.Normalize(header);
            if (quickBooks && QuickBooksLayout.Unused.TryGetValue(normalized, out var why))
            {
                ignored.Add($"{header}: {why}");
                continue;
            }

            if (normalized.StartsWith(Csv.Normalize(LevelPrefix), StringComparison.Ordinal))
            {
                ignored.Add($"{header}: there's no active per-item price level with that name");
                continue;
            }

            var name = header.StartsWith(FieldPrefix, StringComparison.OrdinalIgnoreCase) ? header[FieldPrefix.Length..].Trim() : header;
            var filled = dataRows.Count(r => Cell(r, i) is not null);
            if (name.Length == 0 || filled == 0)
            {
                ignored.Add($"{header}: empty");
                continue;
            }

            if (name.Length > CustomField.MaxNameLength)
            {
                ignored.Add($"{header}: too long for a custom field's name");
                continue;
            }

            if (context.InactiveFields.Any(f => Csv.Normalize(f.Name) == Csv.Normalize(name)))
            {
                ignored.Add($"{header}: the item custom field with this name is inactive; make it active to bring this column in");
                continue;
            }

            if (!taken.Add(Csv.Normalize(name)))
            {
                ignored.Add($"{header}: another column already goes to {name}");
                continue;
            }

            var chosen = options.NewFields.Contains(header, StringComparer.OrdinalIgnoreCase);
            offered.Add(new ItemFileNewField(header, name, filled, dataRows.Select(r => Cell(r, i)).FirstOrDefault(v => v is not null), chosen));
            if (chosen)
            {
                // Not saved: it stands in for the field the import makes, so the rows can be read and checked as text.
                var field = CustomField.Create(CustomFieldTarget.Item, new CustomFieldDetails(name, CustomFieldType.Text), DateTimeOffset.UnixEpoch);
                newFields.Add(field);
                fieldCols.Add((field, i));
            }
        }

        if (newFields.Count > MaxNewFields)
            throw new DomainException("import.too_many_fields", $"One import can make at most {MaxNewFields} item custom fields, and {newFields.Count} are chosen. Delete the columns you don't need from the file, or choose fewer.");

        var missingVendors = new List<string>();
        var newVendors = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var missingAccounts = new Dictionary<string, ItemFileMissingAccount>(StringComparer.OrdinalIgnoreCase);
        var belowZero = new List<ItemFileBelowZero>();

        // Every vendor and account the file names that isn't here is listed, though a row may be refused for something else first.
        foreach (var record in dataRows)
        {
            if (Cell(record, typeCol) is { } kindText && QuickBooksLayout.Skips(kindText) is not null)
                continue;
            Try(() => Cell(record, vendorCol) is { } text ? VendorFor(text) : Guid.Empty);
            Try(() => Cell(record, incomeCol) is { } text ? AccountFor(text, Kinds.Income) : null);
            var tracked = Cell(record, typeCol) is not { } typeName || Try(() => Item.IsTracked(ParseType(typeName)));
            if (tracked)
            {
                Try(() => Cell(record, assetCol) is { } text ? AccountFor(text, Kinds.Asset) : null);
                Try(() => Cell(record, costAccountCol) is { } text ? AccountFor(text, Kinds.Cost) : null);
            }
        }

        var byName = context.Items.Values.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var moved = new Dictionary<Guid, bool>();
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var barcodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<Guid>();
        var rows = new List<RowPlan>();

        foreach (var record in records.Skip(1))
        {
            string? F(int? c) => Cell(record, c);
            if (record.Fields.All(string.IsNullOrWhiteSpace))
                continue;
            var name = F(nameCol);
            var idText = F(idCol);
            Item? existing = null;
            if (idText is not null)
            {
                existing = Guid.TryParse(idText, out var id) && context.Items.TryGetValue(id, out var found)
                    ? found
                    : null;
                if (existing is null)
                {
                    rows.Add(Failed(record.Line, name, "There's no item with this Item ID. Clear the ID to add it as a new item."));
                    continue;
                }
            }
            else if (name is not null)
                existing = byName.GetValueOrDefault(name);

            var row = new RowPlan { Line = record.Line, Name = name ?? existing?.Name, Existing = existing };
            rows.Add(row);
            try
            {
                var typeText = F(typeCol);
                if (typeText is not null && QuickBooksLayout.Skips(typeText) is { } skipped)
                {
                    row.Status = ItemFileRowStatus.Skipped;
                    row.Message = skipped;
                    continue;
                }

                if (name is null)
                    throw new DomainException("import.name_missing", "Give the item's name.");
                if (existing is not null && !targets.Add(existing.Id))
                    throw new DomainException("import.duplicate_row", $"{existing.Name} appears more than once in the file.");

                var before = existing?.Details();
                var type = typeText is not null ? ParseType(typeText) : before?.Type ?? ItemType.Service;
                if (typeText is not null && Csv.Normalize(typeText) == "othercharge")
                    row.Notes.Add("A QuickBooks Other Charge: it comes in as a service.");
                var tracked = Item.IsTracked(type);
                var details = new ItemDetails(
                    name,
                    type,
                    F(incomeCol) is { } incomeText ? AccountFor(incomeText, Kinds.Income)!.Value
                        : before?.IncomeAccountId ?? throw new DomainException("import.no_income_account", "A new item needs an income account."),
                    F(priceCol) is { } p ? Rate(p, "price") : before?.Rate ?? 0m,
                    Present(descriptionCol) ? F(descriptionCol) : before?.Description,
                    F(taxableCol) is { } tx ? YesNo(tx, "Taxable") : before?.Taxable ?? true,
                    PurchaseCost: F(costCol) is { } c ? Rate(c, "purchase cost") : before?.PurchaseCost ?? 0m,
                    Barcode: Present(barcodeCol) ? F(barcodeCol) : before?.Barcode,
                    PreferredVendorId: Present(vendorCol) ? F(vendorCol) is { } vendorText ? (Guid?)VendorFor(vendorText) : null : before?.PreferredVendorId,
                    Category: Present(categoryCol) ? F(categoryCol) ?? string.Empty : before?.Category,
                    // A blank cell in a present column clears the measure (0); an absent column keeps it.
                    Weight: Present(weightCol) ? F(weightCol) is { } w ? Rate(w, "weight") : 0m : null,
                    Volume: Present(volumeCol) ? F(volumeCol) is { } v ? Rate(v, "volume") : 0m : null,
                    Unit: Present(unitCol) ? F(unitCol) ?? string.Empty : before?.Unit,
                    PackUnit: Present(packCol) ? F(packCol) ?? string.Empty : before?.PackUnit,
                    PackSize: Present(packSizeCol) ? F(packSizeCol) is { } ps ? Rate(ps, "pack size") : null : before?.PackSize,
                    // L17 W4: a blank cell clears them; an absent column keeps them.
                    MinimumOrder: Present(minimumCol) ? F(minimumCol) is { } mo ? Rate(mo, "minimum order") : 0m : null,
                    SellsInWholePacks: Present(wholePacksCol) ? F(wholePacksCol) is { } wp && YesNo(wp, "Whole packs only") : null,
                    OtherBarcodes: Present(otherBarcodesCol) ? ParseBarcodes(F(otherBarcodesCol)) : before?.OtherBarcodes,
                    // The file has no units: an item keeps its own, which its other barcodes are checked against.
                    Units: before?.Units,
                    AutoBuild: before?.AutoBuild ?? false,
                    SellShort: before?.SellShort ?? ShortStock.Company);
                if (tracked)
                {
                    details = details with
                    {
                        InventoryAssetAccountId = (F(assetCol) is { } assetText ? AccountFor(assetText, Kinds.Asset) : null) ?? before?.InventoryAssetAccountId,
                        CostAccountId = (F(costAccountCol) is { } costText ? AccountFor(costText, Kinds.Cost) : null) ?? before?.CostAccountId,
                        CostMethod = F(methodCol) is { } method ? ParseMethod(method) : before?.CostMethod ?? InventoryCostMethod.Fifo,
                        Tracking = F(trackingCol) is { } tracking ? ParseTracking(tracking) : before?.Tracking ?? ItemTracking.None,
                        ReorderPoint = Present(pointCol) ? F(pointCol) is { } point ? (decimal?)Rate(point, "reorder point") : null : before?.ReorderPoint,
                        ReorderQuantity = Present(reorderQtyCol) ? F(reorderQtyCol) is { } q ? (decimal?)Rate(q, "reorder quantity") : null : before?.ReorderQuantity,
                        LeadTimeDays = Present(leadCol) ? F(leadCol) is { } lead ? (int?)Days(lead) : null : before?.LeadTimeDays,
                    };
                }

                Check(context, details);
                var normalizedName = Item.NormalizeName(details.Name);
                if (names.TryGetValue(normalizedName, out var nameLine))
                    throw new DomainException("import.duplicate_row", $"Line {nameLine} has the same name.");
                names[normalizedName] = record.Line;
                if (byName.TryGetValue(normalizedName, out var other) && other.Id != existing?.Id && !targets.Contains(other.Id)
                    && rows.All(r => r.Existing?.Id != other.Id))
                    throw new DomainException("item.name_taken", $"There's already a product or service named '{normalizedName}'.");
                foreach (var code in new[] { details.Barcode }.Concat((details.OtherBarcodes ?? []).Select(b => b.Code)).Select(Item.NormalizeBarcode).OfType<string>())
                {
                    if (barcodes.TryGetValue(code, out var codeLine))
                        throw new DomainException("import.barcode_taken", $"Line {codeLine} has the barcode {code} too.");
                    barcodes[code] = record.Line;
                    if (context.Items.Values.FirstOrDefault(i => i.Id != existing?.Id && i.HasAnyCode([code])) is { } holder
                        && rows.All(r => r.Existing?.Id != holder.Id))
                        throw new DomainException("item.barcode_taken", $"{holder.Name} already has the barcode {code}.");
                }

                if (existing is not null && (existing.IsInventory || tracked)
                    && (details.Type != existing.Type || details.InventoryAssetAccountId != existing.InventoryAssetAccountId
                        || details.CostMethod != existing.CostMethod || details.Tracking != existing.Tracking))
                {
                    if (!moved.TryGetValue(existing.Id, out var hasMoved))
                        moved[existing.Id] = hasMoved = await stock.HasMovementsAsync(existing.Id, ct);
                    if (hasMoved)
                        throw new DomainException("item.locked", $"{existing.Name} has stock history, so its type, inventory asset account, cost method and tracking can't change.");
                }

                row.Details = details;
                if (before is null)
                    row.Changes.Add("New item");
                else
                    Describe(row.Changes, context, before, details, VendorName);
                row.DetailsChanged = before is not null && row.Changes.Count > 0;

                if (F(activeCol) is { } activeText)
                {
                    var active = ParseActive(activeText);
                    if (existing is null ? !active : active != existing.IsActive)
                        row.Changes.Add(active ? "Made active" : "Made inactive");
                    row.Active = active;
                }

                if (Present(breaksCol))
                {
                    var breaks = ParseBreaks(F(breaksCol));
                    Prices.Breaks(breaks);
                    if (!SameBreaks(existing?.QuantityBreaks ?? [], breaks))
                        row.Changes.Add($"Quantity breaks: {Shown(BreaksText(existing?.QuantityBreaks ?? []))} → {Shown(BreaksText(Prices.Breaks(breaks)))}");
                    row.Breaks = breaks;
                }

                foreach (var (level, column) in levelCols)
                {
                    var price = F(column) is { } text ? LevelPrice(text, level.Name) : ((PriceLevelLineKind, decimal)?)null;
                    var old = existing is null ? null : level.LineFor(existing.Id) is { Kind: not PriceLevelLineKind.Unchanged } line ? (line.Kind, line.Value) : ((PriceLevelLineKind, decimal)?)null;
                    if (price != old)
                        row.Changes.Add($"{level.Name} price: {Shown(old is { } o ? LevelText(o.Item1, o.Item2) : null)} → {Shown(price is { } np ? LevelText(np.Item1, np.Item2) : null)}");
                    row.LevelPrices[level.Id] = price;
                }

                var stored = existing is null ? null : context.Values.GetValueOrDefault(existing.Id);
                foreach (var (field, column) in fieldCols)
                {
                    var raw = F(column);
                    var value = field.Normalize(raw);
                    if (value is null && field.IsRequired)
                        throw new DomainException("customfield.required", $"{field.Name} is required.");
                    var old = stored?.GetValueOrDefault(field.Id);
                    if (value != old)
                    {
                        row.FieldChanges[field.Id] = value;
                        row.Changes.Add($"{field.Name}: {Shown(old is null ? null : field.Display(old))} → {Shown(value is null ? null : field.Display(value))}");
                    }
                }

                if (F(onHandCol) is { } onHandText)
                {
                    var counted = Rate(onHandText, "quantity on hand");
                    var held = existing is null ? 0m : context.OnHand.GetValueOrDefault(existing.Id);
                    // What was sold short comes back as it went out. Another count below zero is refused for an item here,
                    // as a count would be; for a new item, or any in a QuickBooks list (which lets stock go below zero), it
                    // comes in as 0, since stock here can't start below zero.
                    if (counted < 0m && counted != held && existing is not null && !quickBooks)
                        throw new DomainException("count.quantity_invalid", "The quantity on hand can't be below zero.");
                    if (counted < 0m && counted != held)
                    {
                        belowZero.Add(new ItemFileBelowZero(record.Line, row.Name, counted));
                        row.Notes.Add($"On hand is {counted:0.####} in the file, below zero, so it comes in as 0.");
                        counted = 0m;
                    }
                    if (!tracked)
                    {
                        if (counted != 0m)
                            throw new DomainException("import.not_stocked", "Only inventory products and assemblies have stock on hand. Clear the On hand cell.");
                    }
                    else if (counted != held)
                    {
                        if (details.Tracking != ItemTracking.None)
                            throw new DomainException("count.tracked", "This item has lot or serial numbers: change its stock on an inventory adjustment, lot by lot.");
                        row.Counted = counted;
                        row.OnHand = held;
                        row.Changes.Add($"On hand: {held:0.####} → {counted:0.####}");
                    }
                }

                row.Status = existing is null ? ItemFileRowStatus.New : row.Changes.Count > 0 ? ItemFileRowStatus.Changed : ItemFileRowStatus.Unchanged;
            }
            catch (DomainException ex)
            {
                row.Status = ItemFileRowStatus.Error;
                row.Message = ex.Message;
                row.Changes.Clear();
                row.Notes.Clear();
            }
        }

        return new Plan(rows, context.Levels)
        {
            QuickBooks = quickBooks,
            NewVendors = newVendors,
            NewFields = newFields,
            OfferedFields = offered,
            IgnoredColumns = ignored,
            MissingVendors = missingVendors,
            MissingAccounts = [.. missingAccounts.Values],
            BelowZero = belowZero,
        };

        bool Present(int? column) => column is not null;

        static T? Try<T>(Func<T> work)
        {
            try
            {
                return work();
            }
            catch (DomainException)
            {
                return default;
            }
        }

        string? VendorName(Guid? id) => id is not { } v ? null
            : context.Vendors.GetValueOrDefault(v)?.DisplayName ?? newVendors.FirstOrDefault(kv => kv.Value == v).Key;

        // A preferred vendor by name; one not in OpenBook is made on import when the options say so.
        Guid VendorFor(string text)
        {
            if (context.Vendors.Values.FirstOrDefault(v => string.Equals(v.DisplayName, text, StringComparison.OrdinalIgnoreCase)) is { } vendor)
                return vendor.Id;
            if (!missingVendors.Contains(text, StringComparer.OrdinalIgnoreCase))
                missingVendors.Add(text);
            if (!options.AddMissingVendors)
                throw new DomainException("import.unknown_vendor", $"There's no vendor named '{text}'. Add the vendor first, or have the import add it.");
            if (!newVendors.TryGetValue(text, out var standIn))
                newVendors[text] = standIn = Guid.NewGuid();
            return standIn;
        }

        // An account by full name or number; else the one chosen to stand in for it; else, for a stock account with the
        // usual name, null (that account is made on first use); else it's listed as missing and the row refused.
        Guid? AccountFor(string text, (string Kind, Action<Account> Fits, string? Usual) kind)
        {
            // QuickBooks can hold an account of the wrong kind on an item (an income account as its asset account): that's
            // stood in for like one that isn't there.
            var found = FindAccount(context.Chart, text);
            if (found is not null && Fits(found, kind))
                return found.Id;
            var key = $"{kind.Kind}:{text.Trim()}";
            var choices = AccountChoices(context.Chart, kind);
            // The usual stock account (Guid.Empty) stays a choice once it's been made.
            if (options.Accounts.TryGetValue(key, out var chosen) && (choices.Any(c => c.Id == chosen) || (chosen == Guid.Empty && kind.Usual is not null)))
            {
                Remember(key, text, kind.Kind, choices, chosen);
                return chosen == Guid.Empty ? null : chosen;
            }

            if (kind.Usual is { } usual && string.Equals(text.Trim(), usual, StringComparison.OrdinalIgnoreCase))
                return null;
            Remember(key, text, kind.Kind, choices, null);
            throw new DomainException("import.unknown_account", found is null
                ? $"There's no {kind.Kind} account '{text}'. Choose the account that takes its place, or use an account's full name or number."
                : $"'{text}' isn't an account an item can use as its {kind.Kind} account. Choose the account that takes its place.");
        }

        void Remember(string key, string text, string kind, IReadOnlyList<ItemFileAccountChoice> choices, Guid? chosen)
        {
            if (!missingAccounts.ContainsKey(key))
                missingAccounts[key] = new ItemFileMissingAccount(key, text.Trim(), kind, choices, Suggest(text, choices), chosen);
        }
    }

    /// <summary>The kinds of account a row names: what fits, and the usual stock account made on first use.</summary>
    private static class Kinds
    {
        public static readonly (string Kind, Action<Account> Fits, string? Usual) Income = ("income", a => Item.EnsureIncomeAccount(a), null);
        public static readonly (string Kind, Action<Account> Fits, string? Usual) Asset = ("inventory asset", Item.EnsureInventoryAssetAccount, InventoryAccounts.AssetName);
        public static readonly (string Kind, Action<Account> Fits, string? Usual) Cost = ("cost", Item.EnsureCostAccount, InventoryAccounts.CostName);
    }

    private static bool Fits(Account account, (string Kind, Action<Account> Fits, string? Usual) kind)
    {
        try
        {
            kind.Fits(account);
            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    private static List<ItemFileAccountChoice> AccountChoices(ChartOfAccounts chart, (string Kind, Action<Account> Fits, string? Usual) kind)
    {
        var choices = new List<ItemFileAccountChoice>();
        if (kind.Usual is { } usual && chart.All.All(a => !string.Equals(a.Name, usual, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new ItemFileAccountChoice(Guid.Empty, $"{usual} (added on first use)"));
        choices.AddRange(chart.Ordered(includeInactive: false).Select(x => x.Account).Where(a => Fits(a, kind))
            .Select(a => new ItemFileAccountChoice(a.Id, chart.FullName(a.Id))));

        return choices;
    }

    /// <summary>The likeliest stand-in: one whose name holds the missing name ("Product Sales" for "Sales") or the other way round, else the first.</summary>
    private static Guid? Suggest(string text, IReadOnlyList<ItemFileAccountChoice> choices)
    {
        var name = text.Trim();
        return (choices.FirstOrDefault(c => c.Id != Guid.Empty && c.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(c => c.Id != Guid.Empty && name.Contains(c.Name, StringComparison.OrdinalIgnoreCase))
            ?? (choices.Count > 0 ? choices[0] : null))?.Id;
    }

    /// <summary>What <see cref="ItemService"/> would refuse about the details alone, with stand-ins for stock accounts made on import.</summary>
    private static void Check(Context context, ItemDetails details)
    {
        Item.EnsureIncomeAccount(context.Chart.Get(details.IncomeAccountId), details.Type);
        if (Item.IsTracked(details.Type))
        {
            if (details.InventoryAssetAccountId is { } asset)
                Item.EnsureInventoryAssetAccount(context.Chart.Get(asset));
            if (details.CostAccountId is { } cost)
                Item.EnsureCostAccount(context.Chart.Get(cost));
        }

        Item.Create(Item.IsTracked(details.Type)
            ? details with { InventoryAssetAccountId = details.InventoryAssetAccountId ?? Guid.NewGuid(), CostAccountId = details.CostAccountId ?? Guid.NewGuid() }
            : details);
    }

    private static void Describe(List<string> changes, Context context, ItemDetails before, ItemDetails after, Func<Guid?, string?> vendorName)
    {
        void Add(string label, string? old, string? now)
        {
            if (!string.Equals(old ?? string.Empty, now ?? string.Empty, StringComparison.Ordinal))
                changes.Add($"{label}: {Shown(old)} → {Shown(now)}");
        }

        string? Account(Guid? id) => id is { } a ? AccountText(context.Chart, a) : null;

        Add("Name", before.Name, Item.NormalizeName(after.Name));
        Add("Type", TypeText(before.Type), TypeText(after.Type));
        Add("Description", before.Description, string.IsNullOrWhiteSpace(after.Description) ? null : after.Description.Trim());
        Add("Category", before.Category, after.Category is { Length: > 0 } c ? c.Trim() : null);
        Add("Barcode", before.Barcode, Item.NormalizeBarcode(after.Barcode));
        if (after.OtherBarcodes is not null)
            Add("Other barcodes", BarcodesText(before.OtherBarcodes ?? []), BarcodesText(after.OtherBarcodes));
        Add("Price", Number(before.Rate), Number(after.Rate));
        Add("Purchase cost", Number(before.PurchaseCost), Number(after.PurchaseCost));
        Add("Taxable", before.Taxable ? "Yes" : "No", after.Taxable ? "Yes" : "No");
        Add("Income account", Account(before.IncomeAccountId), Account(after.IncomeAccountId));
        Add("Preferred vendor", vendorName(before.PreferredVendorId), vendorName(after.PreferredVendorId));
        if (Item.IsTracked(after.Type))
        {
            if (after.InventoryAssetAccountId is not null)
                Add("Inventory asset account", Account(before.InventoryAssetAccountId), Account(after.InventoryAssetAccountId));
            if (after.CostAccountId is not null)
                Add("Cost account", Account(before.CostAccountId), Account(after.CostAccountId));
            Add("Cost method", before.CostMethod.ToString(), after.CostMethod.ToString());
            Add("Tracking", before.Tracking.ToString(), after.Tracking.ToString());
            Add("Reorder point", before.ReorderPoint is { } p ? Number(p) : null, after.ReorderPoint is { } q ? Number(q) : null);
            Add("Reorder quantity", before.ReorderQuantity is { } r ? Number(r) : null, after.ReorderQuantity is { } s ? Number(s) : null);
            Add("Lead time days", before.LeadTimeDays?.ToString(CultureInfo.InvariantCulture), after.LeadTimeDays?.ToString(CultureInfo.InvariantCulture));
        }

        if (after.Weight is { } newWeight)
            Add("Weight", Shown(before.Weight), Shown(newWeight == 0m ? null : newWeight));
        if (after.Volume is { } newVolume)
            Add("Volume", Shown(before.Volume), Shown(newVolume == 0m ? null : newVolume));
        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (after.Unit is not null)
            Add("Unit", Text(before.Unit), Text(after.Unit));
        if (after.PackUnit is not null)
        {
            Add("Pack", Text(before.PackUnit), Text(after.PackUnit));
            Add("Pack size", Shown(before.PackSize), Shown(Text(after.PackUnit) is null ? null : after.PackSize));
        }

        if (after.SellsInWholePacks is { } whole)
            Add("Whole packs only", before.SellsInWholePacks == true ? "Yes" : "No", whole ? "Yes" : "No");
        if (after.MinimumOrder is { } newMinimum)
            Add("Minimum order", Shown(before.MinimumOrder), Shown(newMinimum == 0m ? null : newMinimum));
    }

    /// <summary>"5012345678900; 15012345678907 = case": each other barcode, with the unit it's printed on when that isn't a single one.</summary>
    private static string? BarcodesText(IReadOnlyList<ItemBarcode> barcodes) =>
        barcodes.Count == 0 ? null : string.Join("; ", barcodes.OrderBy(b => b.Code, StringComparer.Ordinal).Select(b => b.Unit is null ? b.Code : $"{b.Code} = {b.Unit}"));

    private static List<ItemBarcode> ParseBarcodes(string? text) =>
        [.. (text ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2, StringSplitOptions.TrimEntries))
            .Select(part => new ItemBarcode(part[0], part.Length > 1 && part[1].Length > 0 ? part[1] : null))];

    private static RowPlan Failed(int line, string? name, string message) =>
        new() { Line = line, Name = name, Status = ItemFileRowStatus.Error, Message = message };

    /// <summary>A trimmed cell, null when blank; a leading quote the export put before a formula-like text is taken off.</summary>
    private static string? Cell(CsvRecord record, int? column)
    {
        var text = CsvColumns.Field(record, column)?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return text.Length > 1 && text[0] == '\'' && "=+@-".Contains(text[1], StringComparison.Ordinal) ? text[1..] : text;
    }

    private static bool Clashes(CustomField field)
    {
        var name = Csv.Normalize(field.Name);
        return BuiltInHeaders.Any(h => Csv.Normalize(h) == name) || name is "id" or "name" or "rate" or "cost" or "sku" or "upc" or "vendor" or "quantity";
    }

    private static string FieldHeader(CustomField field) => Clashes(field) ? FieldPrefix + field.Name : field.Name;

    internal static string TypeText(ItemType type) => type switch
    {
        ItemType.Service => "Service",
        ItemType.Inventory => "Inventory",
        ItemType.Bundle => "Bundle",
        ItemType.Assembly => "Assembly",
        _ => "Non-inventory",
    };

    private static ItemType ParseType(string text) => Csv.Normalize(text) switch
    {
        "bundle" or "kit" or "group" => ItemType.Bundle,
        "assembly" or "inventoryassembly" => ItemType.Assembly,
        "inventoryproduct" => ItemType.Inventory,
        "noninventoryproduct" => ItemType.NonInventory,
        // QuickBooks: a charge such as delivery or a fuel surcharge, kept in no stock.
        "othercharge" => ItemType.Service,
        _ => ItemImportService.ParseType(text),
    };

    private static InventoryCostMethod ParseMethod(string text) => Csv.Normalize(text) switch
    {
        "fifo" or "firstinfirstout" => InventoryCostMethod.Fifo,
        "average" or "averagecost" or "weightedaverage" or "avg" => InventoryCostMethod.Average,
        _ => throw new DomainException("import.cost_method_invalid", $"'{text}' isn't a cost method. Use FIFO or Average."),
    };

    private static ItemTracking ParseTracking(string text) => Csv.Normalize(text) switch
    {
        "none" or "no" => ItemTracking.None,
        "lot" or "lots" or "lotnumbers" => ItemTracking.Lot,
        "serial" or "serials" or "serialnumbers" => ItemTracking.Serial,
        _ => throw new DomainException("import.tracking_invalid", $"'{text}' isn't a tracking choice. Use None, Lot or Serial."),
    };

    private static decimal Rate(string text, string what)
    {
        try
        {
            return ItemImportService.ParseRate(text);
        }
        catch (DomainException)
        {
            throw new DomainException("import.number_invalid", $"Couldn't read the {what} '{text}'. Use a number with up to 4 decimal places.");
        }
    }

    /// <summary>A level column: a price, or "10% off" / "2.50 off" (L20 E8), checked when the level is saved.</summary>
    private static (PriceLevelLineKind Kind, decimal Value) LevelPrice(string text, string level)
    {
        if (PriceLevelLines.Parse(text) is not { } line)
            throw new DomainException("import.number_invalid", $"Couldn't read the {level} price '{text}'. Use a price, or a percent or amount off such as 10% off.");
        return line.Kind == PriceLevelLineKind.Price && line.Value < 0m
            ? throw new DomainException("pricing.price_invalid", "Prices must be zero or more, with up to 4 decimal places.")
            : line;
    }

    private static string LevelText(PriceLevelLineKind kind, decimal value) => kind == PriceLevelLineKind.Price ? Number(value) : PriceLevelLines.Format(kind, value);

    private static bool YesNo(string text, string what)
    {
        try
        {
            return ItemImportService.ParseTaxable(text);
        }
        catch (DomainException)
        {
            throw new DomainException("import.yes_no_invalid", $"'{text}' isn't a choice for {what}; use Yes or No.");
        }
    }

    private static int Days(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            ? days
            : throw new DomainException("import.number_invalid", $"Couldn't read the lead time '{text}'. Use a whole number of days.");

    /// <summary>"10: 5%; 50: 8.00": from 10 units 5% off, from 50 units 8.00 each. Blank is none.</summary>
    internal static IReadOnlyList<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)> ParseBreaks(string? text)
    {
        var list = new List<(decimal, QuantityBreakKind, decimal)>();
        if (string.IsNullOrWhiteSpace(text))
            return list;
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split(':', 2, StringSplitOptions.TrimEntries);
            if (pieces.Length != 2)
                throw new DomainException("import.breaks_invalid", $"Couldn't read the quantity break '{part}'. Write them like \"10: 5%; 50: 8.00\".");
            var from = Rate(pieces[0].TrimEnd('+'), "quantity break");
            var percent = pieces[1].EndsWith('%');
            var value = Rate(percent ? pieces[1][..^1] : pieces[1], "quantity break");
            list.Add((from, percent ? QuantityBreakKind.PercentOff : QuantityBreakKind.Price, value));
        }

        return list;
    }

    internal static string? BreaksText(IEnumerable<QuantityBreak> breaks)
    {
        var parts = breaks.Select(b => b.Kind == QuantityBreakKind.PercentOff
            ? string.Create(CultureInfo.InvariantCulture, $"{b.FromQuantity:0.####}: {b.Value:0.####}%")
            : string.Create(CultureInfo.InvariantCulture, $"{b.FromQuantity:0.####}: {b.Value:0.00##}")).ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static bool SameBreaks(IReadOnlyList<QuantityBreak> current, IReadOnlyList<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)> wanted) =>
        current.Count == wanted.Count
        && current.Zip(wanted.OrderBy(w => w.FromQuantity)).All(p => p.First.FromQuantity == p.Second.FromQuantity && p.First.Kind == p.Second.Kind && p.First.Value == p.Second.Value);

    private static string Number(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);

    private static string Shown(string? text) => string.IsNullOrEmpty(text) ? "(blank)" : text;

    private static string Shown(decimal? value) => value is { } v ? Number(v) : "(none)";

    private static string AccountText(ChartOfAccounts chart, Guid id) => chart.Find(id) is { } a ? chart.FullName(a.Id) : string.Empty;

    private static Account? FindAccount(ChartOfAccounts chart, string text) =>
        chart.FindByFullName(text)
        ?? chart.All.FirstOrDefault(a => a.Number is not null && string.Equals(a.Number, text, StringComparison.OrdinalIgnoreCase));

    private static bool ParseActive(string text) => Csv.Normalize(text) switch
    {
        "active" => true,
        "notactive" or "inactive" => false,
        _ => YesNo(text, "Active"),
    };
}

/// <summary>
/// How a QuickBooks Desktop item list reads (Lists &gt; Item List &gt; Excel &gt; Export all items): a file with an
/// "Active Status" column, or "Sales Tax Code" with "Account". Only QuickBooks' own column names are read as built-in
/// fields; its other columns are its custom fields (and MPN, which OpenBook doesn't have), offered as new ones.
/// </summary>
public static class QuickBooksLayout
{
    /// <summary>QuickBooks columns with no place on an OpenBook item, by normalized header, with why.</summary>
    public static readonly IReadOnlyDictionary<string, string> Unused = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["accumulateddepreciation"] = "for QuickBooks fixed asset items",
        ["taxagency"] = "a QuickBooks sales tax setting; sales tax agencies are set up under Sales tax",
        ["umset"] = "QuickBooks units of measure don't come across; set units on each item",
        ["um"] = "QuickBooks units of measure don't come across; set units on each item",
    };

    public static bool Is(CsvColumns columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return columns.Find("activestatus") is not null || (columns.Find("salestaxcode") is not null && columns.Find("account") is not null);
    }

    /// <summary>Why a row of this type isn't brought in as a product or service, or null when it is.</summary>
    public static string? Skips(string type) => Csv.Normalize(type) switch
    {
        "salestaxitem" or "salestaxgroup" => "A QuickBooks sales tax item. Sales tax is set up under Sales tax, so it isn't a product here.",
        "subtotal" => "A QuickBooks subtotal item. OpenBook's forms add up their own subtotals.",
        "discount" => "A QuickBooks discount item. It isn't brought in as a product.",
        "payment" => "A QuickBooks payment item. Payments are recorded under Receive payment, not as a product.",
        "fixedasset" => "A QuickBooks fixed asset item. Fixed assets go under Fixed assets, not products.",
        _ => null,
    };
}

/// <summary>How the item file goes over the wire.</summary>
public static class ItemFiles
{
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>UTF-8 with a byte order mark, so a spreadsheet opens names with accents as written.</summary>
    public static byte[] Bytes(string csv) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv)];

    /// <summary>Whether the user may have an import make item custom fields: what Settings, Custom fields needs (accountant, in Imports and data).</summary>
    public static bool MayAddFields(ClaimsPrincipal user) =>
        AuthClaims.MayWrite(user, "data") && AuthClaims.LevelIn(user, "data") >= UserRole.Accountant;

    /// <summary>Whether the user may have an import make vendors: entering records under purchases.</summary>
    public static bool MayAddVendors(ClaimsPrincipal user) => AuthClaims.MayWrite(user, "purchases");
}
