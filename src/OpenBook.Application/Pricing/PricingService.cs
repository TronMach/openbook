using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.CustomFields;
using OpenBook.Application.Import;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.CustomFields;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Pricing;

public interface IPricingStore
{
    /// <summary>Tracked, with item prices.</summary>
    Task<IReadOnlyList<PriceLevel>> ListLevelsAsync(CancellationToken ct);

    Task<PriceLevel?> GetLevelAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, with targets.</summary>
    Task<IReadOnlyList<PriceRule>> ListRulesAsync(CancellationToken ct);

    Task<PriceRule?> GetRuleAsync(Guid id, CancellationToken ct);

    void Add(PriceLevel level);
    void Add(PriceRule rule);
    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

/// <param name="BasedOnId">Per item levels: the list this one builds on (L20 E10); null for the list price.</param>
public sealed record PriceLevelDetails(string Name, PriceLevelKind Kind, decimal Percent = 0m, Guid? BasedOnId = null);

/// <summary>The last price a customer was charged for an item, from their posted invoices and sales receipts.</summary>
public sealed record LastPrice(DateOnly Date, decimal Rate, string DocumentNumber);

/// <summary>Everything needed to price lines for one customer; the sales forms keep one to preview prices as the server will.</summary>
public sealed record PricingContext(Guid? CustomerId, PriceLevel? Level, IReadOnlyList<PriceRule> Rules, PriceRounding Rounding)
{
    public static PricingContext ListPrices { get; } = new(null, null, [], PriceRounding.Cent);

    /// <summary>Every price level, so <see cref="Chain"/> can follow the lists <see cref="Level"/> is based on (L20 E10).</summary>
    public IReadOnlyList<PriceLevel> AllLevels { get; init; } = [];

    /// <summary>The customer's list and the lists it's based on, the customer's first; empty without one or when it's inactive.</summary>
    public IReadOnlyList<PriceLevel> Chain => Level is { IsActive: true } level
        ? PriceLevels.Chain(level, AllLevels).TakeWhile(l => l.IsActive).ToList()
        : [];

    public PriceQuote Quote(Item item, DateOnly date, decimal quantity) => Prices.Quote(item, Chain, Rules, CustomerId, date, quantity, Rounding);

    /// <summary>The item custom field values the customer's price list (and its bases) give the item (L20 E9, E10); empty for none.</summary>
    public IReadOnlyDictionary<Guid, string> ListFields(Guid itemId) => PriceLevels.Fields(Chain, itemId);

    /// <summary>Every item's list field values, by item id; for the entry grids.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, string>> AllListFields()
    {
        var chain = Chain;
        var all = new Dictionary<Guid, IReadOnlyDictionary<Guid, string>>();
        foreach (var itemId in chain.SelectMany(l => l.Items).Where(i => i.Fields.Count > 0).Select(i => i.ItemId).Distinct())
            all[itemId] = PriceLevels.Fields(chain, itemId);
        return all;
    }

    /// <summary>Each item's quantity across a document's lines: quantity breaks and rule ranges look at the total.</summary>
    public static IReadOnlyDictionary<Guid, decimal> Quantities(IEnumerable<(Guid? ItemId, decimal Quantity)> lines) =>
        lines.Where(l => l.ItemId is not null).GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
}

public sealed record LevelPriceImport(int Imported, IReadOnlyList<string> Errors);

/// <summary>
/// Price levels (each customer's baseline), price rules (promotions and exceptions), item quantity breaks and the
/// company's price rounding. Prices themselves are worked out by <see cref="Prices.Quote"/>.
/// </summary>
public sealed class PricingService(IPricingStore store, ISalesStore sales, ICompanyStore companies, ICustomFieldStore customFields, IClock clock, ICurrentUser user)
{
    public const string LevelEntity = "price_level";
    public const string RuleEntity = "price_rule";

    public async Task<IReadOnlyList<PriceLevel>> ListLevelsAsync(bool includeInactive = true, CancellationToken ct = default) =>
        (await store.ListLevelsAsync(ct)).Where(l => includeInactive || l.IsActive).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task<PriceLevel?> GetLevelAsync(Guid id, CancellationToken ct = default) => store.GetLevelAsync(id, ct);

    public async Task<PriceLevel> CreateLevelAsync(PriceLevelDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var level = PriceLevel.Create(details.Name, details.Kind, details.Percent, details.BasedOnId);
        var all = await store.ListLevelsAsync(ct);
        EnsureUnique(all.Select(l => (l.Id, l.Name)), level.Id, level.Name, "pricing.level_name_taken", "price level");
        PriceLevels.CheckBase(level, level.BasedOnId, all);
        store.Add(level);
        store.Add(Audit(AuditAction.Created, LevelEntity, level.Id, null, Snapshot(level)));
        await store.SaveChangesAsync(ct);
        return level;
    }

    public async Task<PriceLevel> UpdateLevelAsync(Guid id, PriceLevelDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var level = await RequiredLevelAsync(id, ct);
        var before = Snapshot(level);
        var all = await store.ListLevelsAsync(ct);
        // A change of base is checked; keeping one that's gone inactive since is allowed.
        if (details.BasedOnId != level.BasedOnId)
            PriceLevels.CheckBase(level, details.BasedOnId == Guid.Empty ? null : details.BasedOnId, all);
        level.Update(details.Name, details.Kind, details.Percent, details.BasedOnId);
        EnsureUnique(all.Select(l => (l.Id, l.Name)), id, level.Name, "pricing.level_name_taken", "price level");
        return await SaveLevelAsync(level, before, ct);
    }

    public async Task<PriceLevel> SetLevelActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var level = await RequiredLevelAsync(id, ct);
        var before = Snapshot(level);
        if (active)
        {
            level.Reactivate();
        }
        else
        {
            // L20 E10: a base that active lists build on stays on; the message names them.
            var builtOn = (await store.ListLevelsAsync(ct)).Where(l => l.IsActive && l.BasedOnId == id).ToList();
            if (builtOn.Count > 0)
                throw new DomainException("pricing.base_in_use", $"{Names(builtOn)} {(builtOn.Count == 1 ? "is" : "are")} based on '{level.Name}'. Base {(builtOn.Count == 1 ? "it" : "them")} on another list, or make {(builtOn.Count == 1 ? "it" : "them")} inactive, first.");
            level.Deactivate();
        }

        return await SaveLevelAsync(level, before, ct);
    }

    /// <summary>Per item levels: replaces the item prices with set prices.</summary>
    /// <param name="prices">The prices to keep.</param>
    /// <param name="shown">The items the form listed; prices of others (inactive items) stay. Null replaces them all.</param>
    /// <param name="ct">Cancels the save.</param>
    public Task<PriceLevel> SetLevelPricesAsync(Guid id, IReadOnlyCollection<(Guid ItemId, decimal Price)> prices, IReadOnlyCollection<Guid>? shown = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prices);
        return ChangeLinesAsync(id, prices.Select(p => PriceLevelLine.SetPrice(p.ItemId, p.Price)).ToList(), (level, lines) =>
        {
            if (shown is not null)
                lines = [.. lines, .. level.Items.Where(i => !shown.Contains(i.ItemId)).Select(i => i.ToLine())];
            level.SetLines(lines);
        }, ct);
    }

    /// <summary>Per item levels: replaces every line; items left out go back to their own price.</summary>
    public Task<PriceLevel> SetLevelLinesAsync(Guid id, IReadOnlyCollection<PriceLevelLine> lines, CancellationToken ct = default) =>
        ChangeLinesAsync(id, lines, (level, given) => level.SetLines(given), ct);

    /// <summary>Per item levels: adds these lines ("Add several"), replacing those for the same items; the rest stay.</summary>
    public Task<PriceLevel> PutLevelLinesAsync(Guid id, IReadOnlyCollection<PriceLevelLine> lines, CancellationToken ct = default) =>
        ChangeLinesAsync(id, lines, (level, given) => level.PutLines(given), ct);

    /// <summary>Per item levels: takes items off the list, so they go back to their own price.</summary>
    public async Task<PriceLevel> RemoveLevelItemsAsync(Guid id, IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var level = await RequiredLevelAsync(id, ct);
        var before = Snapshot(level);
        level.RemoveItems(itemIds);
        return await SaveLevelAsync(level, before, ct);
    }

    /// <summary>
    /// One item's line on several per item levels at once (the item page's "Prices by level"): a line given is put on
    /// its level, keeping the field values the level already gives the item; null takes the item off the level, so it
    /// goes back to the price before it. Levels whose line is as given aren't saved again.
    /// </summary>
    /// <returns>How many levels changed.</returns>
    public async Task<int> SetItemLevelLinesAsync(Guid itemId, IReadOnlyDictionary<Guid, (PriceLevelLineKind Kind, decimal Value)?> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!(await sales.GetItemsAsync([itemId], ct)).ContainsKey(itemId))
            throw new EntityNotFoundException("item", itemId);
        var changed = 0;
        foreach (var (levelId, line) in lines)
        {
            var level = await RequiredLevelAsync(levelId, ct);
            if (level.Kind != PriceLevelKind.PerItem)
                throw new DomainException("pricing.level_not_per_item", $"'{level.Name}' changes every item by a percent; it has no price for one item.");
            var now = level.LineFor(itemId);
            if (line is { } given)
            {
                if (now is not null && now.Kind == given.Kind && now.Value == given.Value)
                    continue;
                await PutLevelLinesAsync(levelId, [new PriceLevelLine(itemId, given.Kind, given.Value)], ct);
            }
            else
            {
                // A line that only gives field values stays: it never had a price to clear.
                if (now is null || now.Kind == PriceLevelLineKind.Unchanged)
                    continue;
                if (now.Fields.Count > 0)
                    await PutLevelLinesAsync(levelId, [new PriceLevelLine(itemId, PriceLevelLineKind.Unchanged, 0m)], ct);
                else
                    await RemoveLevelItemsAsync(levelId, [itemId], ct);
            }

            changed++;
        }

        return changed;
    }

    private async Task<PriceLevel> ChangeLinesAsync(Guid id, IReadOnlyCollection<PriceLevelLine> lines, Action<PriceLevel, IReadOnlyCollection<PriceLevelLine>> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var level = await RequiredLevelAsync(id, ct);
        var ids = lines.Select(p => p.ItemId).Where(i => i != Guid.Empty).Distinct().ToList();
        var items = await sales.GetItemsAsync(ids, ct);
        if (ids.FirstOrDefault(i => !items.ContainsKey(i)) is var missing && missing != Guid.Empty)
            throw new EntityNotFoundException("item", missing);
        lines = await CheckFieldsAsync(level, lines, ct);
        var before = Snapshot(level);
        change(level, lines);
        return await SaveLevelAsync(level, before, ct);
    }

    /// <summary>
    /// The item fields a price list may change (L20 E9): active item fields marked for any sales document, the same the
    /// stamper copies onto those documents' lines.
    /// </summary>
    public async Task<IReadOnlyList<CustomField>> ListFieldsAsync(CancellationToken ct = default) =>
        (await customFields.ListFieldsAsync(ct))
            .Where(f => f.IsActive && f.Target == CustomFieldTarget.Item && (f.Documents & CustomField.SalesDocuments) != 0)
            .OrderBy(f => f.Position).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// Each line's field values in their stored form (<see cref="CustomField.Normalize"/>), blanks dropped. A value the
    /// line already holds stays as it is, so a field switched off or unmarked since doesn't stop the list being saved.
    /// </summary>
    private async Task<IReadOnlyCollection<PriceLevelLine>> CheckFieldsAsync(PriceLevel level, IReadOnlyCollection<PriceLevelLine> lines, CancellationToken ct)
    {
        if (lines.All(l => l.Fields is null))
            return lines;
        var fields = (await ListFieldsAsync(ct)).ToDictionary(f => f.Id);
        return lines.Select(line =>
        {
            if (line.Fields is null)
                return line;
            var had = level.LineFor(line.ItemId)?.Fields;
            var values = new Dictionary<Guid, string>();
            foreach (var (fieldId, value) in line.Fields)
            {
                if (had is not null && had.TryGetValue(fieldId, out var old) && old == value)
                {
                    values[fieldId] = value;
                    continue;
                }

                if (!fields.TryGetValue(fieldId, out var field))
                    throw new DomainException("pricing.level_field_invalid", "Only active item fields shown on sales documents can be changed on a price list.");
                if (field.Normalize(value) is { } stored)
                    values[fieldId] = stored;
            }

            return line with { Fields = values };
        }).ToList();
    }

    /// <summary>
    /// Lines for a per item level from CSV: an item column by name, and a Price column (a set price) or an Adjustment
    /// column ("10% off", "2.50 off", or a price), which wins when it isn't blank. A column named after an item field the
    /// list may change (L20 E9) gives the list's value (blank for none); with no price or adjustment the line keeps the
    /// item's price. All or nothing: any error and nothing is saved. Items not in the file keep their line, and lines
    /// keep their field values when the file has no field columns.
    /// </summary>
    public async Task<LevelPriceImport> ImportLevelPricesAsync(Guid id, string csv, CancellationToken ct = default)
    {
        _ = await RequiredLevelAsync(id, ct);
        var records = Csv.Parse(csv ?? "");
        if (records.Count == 0)
            return new LevelPriceImport(0, ["The file is empty."]);
        var columns = new CsvColumns(records[0]);
        var itemColumn = columns.Find("item", "name", "product", "productservice", "itemname");
        var priceColumn = columns.Find("price", "levelprice", "rate", "customprice");
        var adjustmentColumn = columns.Find("adjustment", "change");
        var fieldColumns = (await ListFieldsAsync(ct)).Select(f => (Field: f, Column: columns.Find(Csv.Normalize(f.Name)))).Where(x => x.Column is not null).ToList();
        if (itemColumn is null || (priceColumn is null && adjustmentColumn is null && fieldColumns.Count == 0))
            return new LevelPriceImport(0, ["The file needs an Item column and a Price or Adjustment column."]);

        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var lines = new List<PriceLevelLine>();
        var errors = new List<string>();
        foreach (var record in records.Skip(1))
        {
            var name = CsvColumns.Field(record, itemColumn);
            var priceText = priceColumn is null ? null : CsvColumns.Field(record, priceColumn);
            var adjustmentText = adjustmentColumn is null ? null : CsvColumns.Field(record, adjustmentColumn);
            var fieldTexts = fieldColumns.Select(x => (x.Field, Text: CsvColumns.Field(record, x.Column!)?.Trim() ?? "")).ToList();
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(priceText) && string.IsNullOrWhiteSpace(adjustmentText) && fieldTexts.All(f => f.Text.Length == 0))
                continue;
            // The export marks a name that would read as a formula with a leading quote.
            if (name is null || !(items.TryGetValue(name.Trim(), out var item) || items.TryGetValue(name.Trim().TrimStart('\''), out item)))
            {
                errors.Add($"Line {record.Line}: no item named '{name}'.");
                continue;
            }

            Dictionary<Guid, string>? values = null;
            if (fieldColumns.Count > 0)
            {
                values = [];
                try
                {
                    foreach (var (field, fieldText) in fieldTexts)
                    {
                        if (field.Normalize(fieldText) is { } stored)
                            values[field.Id] = stored;
                    }
                }
                catch (DomainException ex)
                {
                    errors.Add($"Line {record.Line}: {ex.Message}");
                    continue;
                }
            }

            var text = string.IsNullOrWhiteSpace(adjustmentText) ? priceText : adjustmentText;
            if (string.IsNullOrWhiteSpace(text) && values is { Count: > 0 })
            {
                lines.Add(new PriceLevelLine(item.Id, PriceLevelLineKind.Unchanged, 0m, values));
                continue;
            }

            if (PriceLevelLines.Parse(text) is not { } line)
            {
                errors.Add($"Line {record.Line}: '{text}' isn't a price or an adjustment such as 10% off.");
                continue;
            }

            lines.Add(new PriceLevelLine(item.Id, line.Kind, line.Value, values));
        }

        if (errors.Count > 0)
            return new LevelPriceImport(0, errors);
        try
        {
            await PutLevelLinesAsync(id, lines.GroupBy(l => l.ItemId).Select(g => g.Last()).ToList(), ct);
        }
        catch (DomainException ex)
        {
            return new LevelPriceImport(0, [ex.Message]);
        }

        return new LevelPriceImport(lines.Count, []);
    }

    /// <summary>
    /// The level's lines as CSV (Item, List price, Price, Adjustment), in item name order: Price is the price worked out,
    /// Adjustment the line as set ("10% off"; blank for a set price or one that keeps the price), then a column for each
    /// item field the list may change (L20 E9: the list's value, blank for the item's), so exporting and importing again
    /// changes nothing. Every item for a fixed percent level.
    /// </summary>
    public async Task<string> ExportLevelPricesAsync(Guid id, DateOnly date, CancellationToken ct = default)
    {
        var level = await RequiredLevelAsync(id, ct);
        var items = (await sales.ListItemsAsync(ct)).Where(i => i.IsActive).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
        var context = new PricingContext(null, level, [], (await companies.GetRequiredCompanyAsync(ct)).PriceRounding) { AllLevels = await store.ListLevelsAsync(ct) };
        var fields = level.Kind == PriceLevelKind.PerItem ? await ListFieldsAsync(ct) : [];
        var text = new StringBuilder("Item,List price,Price,Adjustment");
        foreach (var field in fields)
            text.Append(',').Append(Reporting.ReportCsv.Quote(field.Name));
        text.Append("\r\n");
        foreach (var item in items)
        {
            var line = level.LineFor(item.Id);
            if (level.Kind == PriceLevelKind.PerItem && line is null)
                continue;
            var price = line?.Price ?? context.Quote(item, date, 1m).Price;
            var adjustment = line is { Price: null } ? PriceLevelLines.Format(line.Kind, line.Value) : "";
            // A line that keeps the price has no price of its own to give back.
            var priceText = line?.Kind == PriceLevelLineKind.Unchanged ? "" : price.ToString("0.00##", CultureInfo.InvariantCulture);
            text.Append(CultureInfo.InvariantCulture, $"{Reporting.ReportCsv.Quote(item.Name)},{item.Rate:0.00##},{priceText},{adjustment}");
            foreach (var field in fields)
                text.Append(',').Append(Reporting.ReportCsv.Quote(line?.Fields.GetValueOrDefault(field.Id) ?? ""));
            text.Append("\r\n");
        }

        return text.ToString();
    }

    public async Task<IReadOnlyList<PriceRule>> ListRulesAsync(CancellationToken ct = default) =>
        (await store.ListRulesAsync(ct)).OrderBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task<PriceRule?> GetRuleAsync(Guid id, CancellationToken ct = default) => store.GetRuleAsync(id, ct);

    public async Task<PriceRule> CreateRuleAsync(PriceRuleDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var rule = PriceRule.Create(details);
        await CheckRuleAsync(rule, ct);
        store.Add(rule);
        store.Add(Audit(AuditAction.Created, RuleEntity, rule.Id, null, Snapshot(rule)));
        await store.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<PriceRule> UpdateRuleAsync(Guid id, PriceRuleDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var rule = await store.GetRuleAsync(id, ct) ?? throw new EntityNotFoundException(RuleEntity, id);
        var before = Snapshot(rule);
        rule.Update(details);
        await CheckRuleAsync(rule, ct);
        store.Add(Audit(AuditAction.Updated, RuleEntity, id, before, Snapshot(rule)));
        await store.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<PriceRule> SetRuleActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var rule = await store.GetRuleAsync(id, ct) ?? throw new EntityNotFoundException(RuleEntity, id);
        var before = Snapshot(rule);
        if (active)
            rule.Reactivate();
        else
            rule.Deactivate();
        store.Add(Audit(AuditAction.Updated, RuleEntity, id, before, Snapshot(rule)));
        await store.SaveChangesAsync(ct);
        return rule;
    }

    /// <summary>Replaces an item's quantity breaks; audited as a change to the item.</summary>
    public async Task<Item> SetQuantityBreaksAsync(
        Guid itemId, IReadOnlyCollection<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)> breaks, CancellationToken ct = default)
    {
        var item = (await sales.GetItemsAsync([itemId], ct)).GetValueOrDefault(itemId) ?? throw new EntityNotFoundException("item", itemId);
        var before = Breaks(item);
        item.SetQuantityBreaks(breaks);
        var after = Breaks(item);
        if (before != after)
        {
            store.Add(Audit(AuditAction.Updated, "item", itemId, before, after));
            await store.SaveChangesAsync(ct);
        }

        return item;
    }

    public async Task<PriceRounding> GetRoundingAsync(CancellationToken ct = default) => (await companies.GetRequiredCompanyAsync(ct)).PriceRounding;

    public async Task SetRoundingAsync(PriceRounding rounding, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        if (company.PriceRounding == rounding)
            return;
        var before = JsonSerializer.Serialize(new { PriceRounding = company.PriceRounding.ToString() });
        company.SetPriceRounding(rounding);
        store.Add(Audit(AuditAction.Updated, "company", company.Id, before, JsonSerializer.Serialize(new { PriceRounding = rounding.ToString() })));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>The customer's level (null for none or an unknown customer), the active rules and the company's rounding.</summary>
    public async Task<PricingContext> ContextAsync(Guid? customerId, CancellationToken ct = default)
    {
        var customer = customerId is { } id ? await sales.GetCustomerAsync(id, ct) : null;
        return await ContextAsync(customer, ct);
    }

    public async Task<PricingContext> ContextAsync(Customer? customer, CancellationToken ct = default)
    {
        var levels = await store.ListLevelsAsync(ct);
        var rules = (await store.ListRulesAsync(ct)).Where(r => r.IsActive).ToList();
        var company = await companies.GetRequiredCompanyAsync(ct);
        var level = customer?.PriceLevelId is { } levelId ? levels.FirstOrDefault(l => l.Id == levelId && l.IsActive) : null;
        return new PricingContext(customer?.Id, level, rules, company.PriceRounding) { AllLevels = levels };
    }

    /// <summary>One item's price for a customer (null for a walk-in sale).</summary>
    public async Task<PriceQuote> QuoteAsync(Guid? customerId, Guid itemId, decimal quantity, DateOnly date, CancellationToken ct = default)
    {
        var item = (await sales.GetItemsAsync([itemId], ct)).GetValueOrDefault(itemId) ?? throw new EntityNotFoundException("item", itemId);
        return (await ContextAsync(customerId, ct)).Quote(item, date, quantity);
    }

    /// <summary>The latest price charged to the customer for each item, from posted invoices and sales receipts.</summary>
    public async Task<IReadOnlyDictionary<Guid, LastPrice>> LastPricesAsync(Guid customerId, CancellationToken ct = default)
    {
        var invoices = (await sales.ListInvoicesAsync(customerId, ct)).Where(i => i.Status == DocumentStatus.Posted)
            .SelectMany(i => i.Lines.Select(l => (i.Date, i.Number, i.CreatedAt, Line: l)));
        var receipts = (await sales.ListReceiptsForCustomerAsync(customerId, ct)).Where(r => r.Status == DocumentStatus.Posted)
            .SelectMany(r => r.Lines.Select(l => (r.Date, r.Number, r.CreatedAt, Line: l)));
        return invoices.Concat(receipts)
            .Where(x => x.Line.Kind == SalesLineKind.Item && x.Line.ItemId is not null)
            .GroupBy(x => x.Line.ItemId!.Value)
            .ToDictionary(g => g.Key, g =>
            {
                var last = g.OrderByDescending(x => x.Date).ThenByDescending(x => x.CreatedAt).First();
                return new LastPrice(last.Date, last.Line.Rate, last.Number);
            });
    }

    private async Task<PriceLevel> RequiredLevelAsync(Guid id, CancellationToken ct) =>
        await store.GetLevelAsync(id, ct) ?? throw new EntityNotFoundException(LevelEntity, id);

    private async Task<PriceLevel> SaveLevelAsync(PriceLevel level, string before, CancellationToken ct)
    {
        var after = Snapshot(level);
        if (after != before)
        {
            store.Add(Audit(AuditAction.Updated, LevelEntity, level.Id, before, after));
            await store.SaveChangesAsync(ct);
        }

        return level;
    }

    private async Task CheckRuleAsync(PriceRule rule, CancellationToken ct)
    {
        EnsureUnique((await store.ListRulesAsync(ct)).Select(r => (r.Id, r.Name)), rule.Id, rule.Name, "pricing.rule_name_taken", "price rule");
        var itemIds = rule.TargetIds(RuleTargetKind.Item);
        var items = await sales.GetItemsAsync(itemIds, ct);
        if (itemIds.FirstOrDefault(i => !items.ContainsKey(i)) is var item && item != Guid.Empty)
            throw new EntityNotFoundException("item", item);
        foreach (var customerId in rule.TargetIds(RuleTargetKind.Customer))
            _ = await sales.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException("customer", customerId);
        var levels = await store.ListLevelsAsync(ct);
        if (rule.TargetIds(RuleTargetKind.PriceLevel).FirstOrDefault(l => levels.All(x => x.Id != l)) is var level && level != Guid.Empty)
            throw new EntityNotFoundException(LevelEntity, level);
    }

    private static string Names(IEnumerable<PriceLevel> levels) => string.Join(", ", levels.Select(l => $"'{l.Name}'").Order(StringComparer.CurrentCulture));

    /// <summary>The level and the lists it's based on, the level first (L20 E10).</summary>
    public async Task<IReadOnlyList<PriceLevel>> ChainAsync(Guid id, CancellationToken ct = default)
    {
        var all = await store.ListLevelsAsync(ct);
        return all.FirstOrDefault(l => l.Id == id) is { } level ? PriceLevels.Chain(level, all) : [];
    }

    /// <summary>The lists built on each level, directly or through others (L20 E10): rules aimed at a level reach them too.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<PriceLevel>>> BuiltOnAsync(CancellationToken ct = default)
    {
        var all = await store.ListLevelsAsync(ct);
        return all.ToDictionary(l => l.Id, l => (IReadOnlyList<PriceLevel>)all
            .Where(other => other.Id != l.Id && other.IsActive && PriceLevels.Chain(other, all).Skip(1).Any(b => b.Id == l.Id))
            .OrderBy(other => other.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    private static void EnsureUnique(IEnumerable<(Guid Id, string Name)> existing, Guid id, string name, string code, string what)
    {
        if (existing.Any(e => e.Id != id && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException(code, $"There's already a {what} named '{name}'.");
    }

    private AuditRecord Audit(AuditAction action, string entityType, Guid id, string? before, string after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, entityType, id, before, after);

    private static string Breaks(Item item) => JsonSerializer.Serialize(new
    {
        QuantityBreaks = item.QuantityBreaks.Select(b => new { b.FromQuantity, Kind = b.Kind.ToString(), b.Value }).ToList(),
    });

    private static string Snapshot(PriceLevel l) => JsonSerializer.Serialize(new
    {
        l.Name,
        Kind = l.Kind.ToString(),
        l.Percent,
        l.BasedOnId,
        l.IsActive,
        Items = l.Items.Select(i => new { i.ItemId, Kind = i.Kind.ToString(), i.Value, Fields = i.Fields.Count == 0 ? null : i.Fields }).ToList(),
    });

    private static string Snapshot(PriceRule r) => JsonSerializer.Serialize(new
    {
        r.Name,
        r.Priority,
        r.IsActive,
        r.IsExclusive,
        r.StartsOn,
        r.EndsOn,
        Customers = r.Customers.ToString(),
        r.MinQuantity,
        r.MaxQuantity,
        Adjustment = r.Adjustment.ToString(),
        r.Value,
        Rounding = r.Rounding?.ToString(),
        Items = r.TargetIds(RuleTargetKind.Item),
        Targets = r.Targets.Where(t => t.Kind != RuleTargetKind.Item).Select(t => t.TargetId).ToList(),
    });
}
