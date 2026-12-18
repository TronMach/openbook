using System.Text;
using System.Text.Json;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Channels;

public interface IChannelOrderStore
{
    Task<IReadOnlyList<ChannelOrderBatch>> ListBatchesAsync(Guid? channelId, CancellationToken ct);
    Task<ChannelOrderBatch?> GetBatchAsync(Guid id, CancellationToken ct);

    /// <summary>The channel's order ids; those of dismissed batches only with <paramref name="dismissed"/>.</summary>
    Task<IReadOnlySet<string>> OrderIdsAsync(Guid channelId, bool dismissed, CancellationToken ct);

    /// <summary>The ship-to state of each of these orders that has one (C052).</summary>
    Task<IReadOnlyDictionary<string, string>> OrderRegionsAsync(Guid channelId, IReadOnlyCollection<string> orderIds, CancellationToken ct);
    Task<IReadOnlyList<ChannelSku>> ListSkusAsync(Guid channelId, CancellationToken ct);

    /// <summary>Batches holding an order whose id contains <paramref name="text"/> (lower case), newest first, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<ChannelOrderBatch>> SearchOrdersAsync(string text, int take, CancellationToken ct);

    Task<IReadOnlyList<ChannelReturn>> ListReturnsAsync(Guid batchId, CancellationToken ct);
    Task<ChannelReturn?> GetReturnAsync(Guid id, CancellationToken ct);

    void Add(ChannelOrderBatch batch);
    void Add(ChannelReturn channelReturn);
    void Add(ChannelSku sku);
    void Add(AuditRecord record);
    Task SaveChangesAsync(CancellationToken ct);
}

public sealed record OrderImportResult(int Orders, int AlreadyImported, IReadOnlyList<ChannelOrderBatch> Saved, IReadOnlyList<string> Warnings);

/// <summary>What became of a returns report row: ready (or recorded), already recorded, or why it can't be.</summary>
public sealed record ReturnImportRow(int Row, string OrderId, string? Sku, decimal Quantity, DateOnly Date, bool Restock, string Status, Guid? BatchId, Guid? ReturnId = null)
{
    public const string Ready = "Ready";
    public const string Recorded = "Recorded";
    public const string AlreadyRecorded = "Already recorded";

    public bool IsProblem => Status is not (Ready or Recorded or AlreadyRecorded);
}

/// <param name="Imported">Whether the returns were recorded (false for a preview, or when a row has a problem).</param>
public sealed record ReturnImportResult(IReadOnlyList<ReturnImportRow> Rows, IReadOnlyList<string> Warnings, bool Imported)
{
    public int Recorded => Rows.Count(r => r.Status == ReturnImportRow.Recorded);
    public int AlreadyRecorded => Rows.Count(r => r.Status == ReturnImportRow.AlreadyRecorded);
    public IEnumerable<ReturnImportRow> Problems => Rows.Where(r => r.IsProblem);
}

/// <summary>What a channel sold of one thing in a period, less what came back. No item: a SKU that isn't stocked.</summary>
public sealed record ChannelSold(Guid? ItemId, string Name, decimal Quantity, decimal Amount);

/// <summary>A SKU seen in a channel's orders and what it maps to (null item: not stocked, or not mapped yet).</summary>
public sealed record SkuChoice(string Sku, string? Title, Guid? ItemId, bool Mapped, bool Automatic);

/// <summary>
/// Channel orders: imported (or fetched) into one batch per date, skipping orders seen before; posted to move stock
/// and cost of goods sold, with every SKU mapped to an item first. Also sales tax by state from the orders.
/// </summary>
public sealed class ChannelOrderService(
    IChannelOrderStore store, IChannelStore channels, ISalesStore sales, InventoryService inventory, PostingEngine engine,
    OpenBook.Application.Companies.ICompanyStore companies, IClock clock, ICurrentUser user, IUnitOfWork unitOfWork,
    Inventory.WarehouseService warehouses)
{
    public const string BatchEntity = "channel_orders";

    public Task<IReadOnlyList<ChannelOrderBatch>> BatchesAsync(Guid? channelId = null, CancellationToken ct = default) => store.ListBatchesAsync(channelId, ct);

    public Task<ChannelOrderBatch?> GetBatchAsync(Guid id, CancellationToken ct = default) => store.GetBatchAsync(id, ct);

    public async Task<OrderImportResult> ImportAsync(Guid channelId, byte[] content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var channel = await RequiredChannelAsync(channelId, ct);
        var text = OpenBook.Application.Import.TextFiles.Decode(content);
        ChannelCurrency.Check(text, (await OpenBook.Application.Companies.CompanyStoreExtensions.GetRequiredCompanyAsync(companies, ct)).HomeCurrency.Code);
        var read = ChannelOrderReports.Read(channel.Kind, text);
        return await AddAsync(channel, read.Lines, read.Warnings, ct, read.Cancelled);
    }

    /// <summary>Saves order lines whose orders weren't seen before, one batch per date (live connections use this too).</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="lines">What the report or sync says.</param>
    /// <param name="warnings">What reading it found.</param>
    /// <param name="ct">Cancels it.</param>
    /// <param name="cancelled">Orders it shows cancelled.</param>
    /// <param name="live">From a live connection, which fetches the last weeks every time: orders dismissed stay out (an imported file can bring them back).</param>
    internal async Task<OrderImportResult> AddAsync(
        SalesChannel channel, IReadOnlyList<ChannelOrderDraft> lines, IReadOnlyList<string> warnings, CancellationToken ct, IReadOnlyList<string>? cancelled = null,
        bool live = false)
    {
        // Orders waiting to be posted follow what the channel says now; posted ones can only be pointed out.
        var waiting = (await store.ListBatchesAsync(channel.Id, ct)).Where(b => b.Status == PayoutStatus.Pending).ToList();
        var batches = new Dictionary<Guid, ChannelOrderBatch>();
        async Task<ChannelOrderBatch> TrackedAsync(Guid id) => batches.TryGetValue(id, out var found) ? found : batches[id] = (await store.GetBatchAsync(id, ct))!;
        var updated = 0;
        foreach (var batch in waiting)
        {
            foreach (var order in batch.Lines.GroupBy(l => l.OrderId).ToList())
            {
                var now = lines.Where(l => l.OrderId == order.Key).ToList();
                var gone = cancelled?.Contains(order.Key) == true;
                if (!gone && (now.Count == 0 || Same(order, now)))
                    continue;
                (await TrackedAsync(batch.Id)).ReplaceOrder(order.Key, gone ? [] : now);
                updated++;
            }
        }

        foreach (var tracked in batches.Values)
            store.Add(Audit(AuditAction.Updated, tracked, channel, null));
        var unposted = waiting.SelectMany(b => b.Lines).Select(l => l.OrderId).ToHashSet(StringComparer.Ordinal);
        var known = await store.OrderIdsAsync(channel.Id, dismissed: false, ct);
        var taken = (cancelled ?? []).Where(id => known.Contains(id) && !unposted.Contains(id)).ToList();
        warnings =
        [
            .. warnings,
            .. updated == 0 ? [] : new[] { $"{updated} order(s) waiting to be posted were updated from this report." },
            .. taken.Count == 0 ? [] : new[] { $"Already posted, and cancelled since: {string.Join(", ", taken.Take(10))}{(taken.Count > 10 ? " and more" : "")}. Their stock and sales tax stay until you record a return." },
        ];
        if (live)
            known = await store.OrderIdsAsync(channel.Id, dismissed: true, ct);
        // An order can be known by another name: a store's exports say "#1001" where its live connection says a long number.
        bool Known(ChannelOrderDraft l) => known.Contains(l.OrderId) || (l.OtherId is { } other && known.Contains(other));
        var fresh = lines.Where(l => !Known(l)).ToList();
        var old = lines.Where(Known).Select(l => l.OrderId).Distinct().Count();
        var saved = new List<ChannelOrderBatch>();
        foreach (var day in fresh.GroupBy(l => l.Date).OrderBy(g => g.Key))
        {
            var batch = ChannelOrderBatch.Import(channel.Id, day.Key, day.ToList(), clock.UtcNow);
            store.Add(batch);
            store.Add(Audit(AuditAction.Created, batch, channel, null));
            saved.Add(batch);
        }

        if (saved.Count > 0 || updated > 0)
            await store.SaveChangesAsync(ct);
        return new OrderImportResult(fresh.Select(l => l.OrderId).Distinct().Count(), old, saved, warnings);
    }

    private static bool Same(IEnumerable<ChannelOrderLine> held, IReadOnlyList<ChannelOrderDraft> now)
    {
        // The amounts as they're kept, whatever decimals they came with: 40.00 is 40.
        static string Key(string? sku, decimal quantity, decimal sales, decimal shipping, decimal tax, DateOnly date, bool? byMarketplace) =>
            FormattableString.Invariant($"{sku?.Trim()}|{quantity:0.####}|{Cents(sales):0.##}|{Cents(shipping):0.##}|{Cents(tax):0.##}|{date}|{byMarketplace}");
        static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        return held.Select(l => Key(l.Sku, l.Quantity, l.Sales, l.Shipping, l.Tax, l.Date, l.ByMarketplace)).Order(StringComparer.Ordinal)
            .SequenceEqual(now.Select(l => Key(l.Sku, l.Quantity, l.Sales, l.Shipping, l.Tax, l.Date, l.ByMarketplace)).Order(StringComparer.Ordinal));
    }

    /// <summary>Every SKU in the channel's orders, with its mapping: chosen, automatic (an item's barcode or name), or none yet.</summary>
    public async Task<IReadOnlyList<SkuChoice>> SkusAsync(Guid channelId, CancellationToken ct = default)
    {
        var mapped = (await store.ListSkusAsync(channelId, ct)).ToDictionary(s => s.Sku, StringComparer.OrdinalIgnoreCase);
        var items = await sales.ListItemsAsync(ct);
        var seen = (await store.ListBatchesAsync(channelId, ct)).SelectMany(b => b.Lines)
            .GroupBy(l => l.MappingKey, StringComparer.OrdinalIgnoreCase).Select(g => (Sku: g.Key, g.First().Title));
        return seen.Concat(mapped.Keys.Select(k => (Sku: k, Title: (string?)null))).DistinctBy(s => s.Sku, StringComparer.OrdinalIgnoreCase)
            .Select(s => mapped.TryGetValue(s.Sku, out var m) ? new SkuChoice(s.Sku, s.Title, m.ItemId, true, false)
                : Automatic(s.Sku, items) is { } auto ? new SkuChoice(s.Sku, s.Title, auto.Id, true, true)
                : new SkuChoice(s.Sku, s.Title, null, false, false))
            .OrderBy(s => s.Mapped).ThenBy(s => s.Sku, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Posted orders dated in the period, by item, at what the orders show (after discounts, without shipping and tax), less returns.</summary>
    public async Task<IReadOnlyList<ChannelSold>> SoldAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var sold = new Dictionary<(Guid? Item, string Name), (decimal Quantity, decimal Amount)>();
        var posted = (await store.ListBatchesAsync(null, ct)).Where(b => b.Status == PayoutStatus.Posted).ToList();
        foreach (var channel in posted.GroupBy(b => b.ChannelId))
        {
            var mapping = (await SkusAsync(channel.Key, ct)).ToDictionary(s => s.Sku, StringComparer.OrdinalIgnoreCase);
            void Add(ChannelOrderLine line, decimal quantity, decimal amount)
            {
                var item = mapping.GetValueOrDefault(line.MappingKey)?.ItemId;
                var key = (item, item is null ? line.Title ?? line.MappingKey : string.Empty);
                var (q, a) = sold.GetValueOrDefault(key);
                sold[key] = (q + quantity, a + amount);
            }

            foreach (var batch in channel)
            {
                if (batch.Date >= from && batch.Date <= to)
                {
                    foreach (var line in batch.Lines)
                        Add(line, line.Quantity, line.Sales);
                }

                foreach (var back in (await store.ListReturnsAsync(batch.Id, ct)).Where(r => r.Status == DocumentStatus.Posted && r.Date >= from && r.Date <= to))
                {
                    foreach (var returned in back.Lines)
                    {
                        if (batch.Lines.FirstOrDefault(l => l.LineNumber == returned.OrderLine) is { Quantity: > 0m } line)
                            Add(line, -returned.Quantity, -decimal.Round(line.Sales * returned.Quantity / line.Quantity, 2, MidpointRounding.AwayFromZero));
                    }
                }
            }
        }

        return sold.Select(s => new ChannelSold(s.Key.Item, s.Key.Name, s.Value.Quantity, s.Value.Amount)).ToList();
    }

    public const string NotStocked = "Not stocked";

    /// <summary>The channel's SKUs as CSV (SKU, as sold, item): edit the item column and import it back.</summary>
    public async Task<string> SkusCsvAsync(Guid channelId, CancellationToken ct = default)
    {
        await RequiredChannelAsync(channelId, ct);
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id, i => i.Name);
        var csv = new System.Text.StringBuilder("SKU,As sold,Item\r\n");
        foreach (var s in await SkusAsync(channelId, ct))
        {
            var item = !s.Mapped ? "" : s.ItemId is { } id ? items.GetValueOrDefault(id) ?? "" : NotStocked;
            csv.Append(string.Join(',', new[] { s.Sku, s.Title ?? "", item }.Select(ReportCsv.Quote))).Append("\r\n");
        }

        return csv.ToString();
    }

    /// <summary>
    /// Maps SKUs from a CSV (a SKU column and an item column: an item's name or barcode, or "Not stocked"), all or nothing:
    /// a row naming no item is left as it is, and one naming an item that doesn't exist stops the whole file.
    /// </summary>
    public async Task<int> ImportSkusCsvAsync(Guid channelId, string csv, CancellationToken ct = default)
    {
        await RequiredChannelAsync(channelId, ct);
        var records = Import.Csv.Parse(csv ?? "");
        if (records.Count < 2)
            throw new DomainException("import.empty", "The file needs a header row and at least one SKU.");
        var cols = new Import.CsvColumns(records[0]);
        var skuColumn = cols.Find("sku", "sellersku", "variantsku") ?? throw new DomainException("import.no_sku_column", "The file needs a SKU column.");
        var itemColumn = cols.Find("item", "product", "itemname") ?? throw new DomainException("import.no_item_column", "The file needs an Item column.");
        var items = await sales.ListItemsAsync(ct);
        var plan = new List<(string Sku, Guid? ItemId)>();
        foreach (var r in records.Skip(1))
        {
            var sku = Unquote(Import.CsvColumns.Field(r, skuColumn));
            var name = Unquote(Import.CsvColumns.Field(r, itemColumn));
            if (string.IsNullOrEmpty(sku) || string.IsNullOrEmpty(name))
                continue;
            if (string.Equals(name, NotStocked, StringComparison.OrdinalIgnoreCase) || string.Equals(name, "none", StringComparison.OrdinalIgnoreCase))
            {
                plan.Add((sku, null));
                continue;
            }

            var item = items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(i => string.Equals(i.Barcode, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainException("channel.sku_item_unknown", $"Line {r.Line}: there's no item named \"{name}\".");
            plan.Add((sku, item.Id));
        }

        return await MapSkusAsync(channelId, plan, ct);
    }

    /// <summary>
    /// Maps several SKUs in one save (item id, or null for not stocked), with one audit record listing them; SKUs whose
    /// mapping doesn't change are left out. Returns how many changed.
    /// </summary>
    public async Task<int> MapSkusAsync(Guid channelId, IReadOnlyList<(string Sku, Guid? ItemId)> mappings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        var channel = await RequiredChannelAsync(channelId, ct);
        var wanted = mappings.Select(m => (Sku: m.Sku?.Trim() ?? "", ItemId: m.ItemId == Guid.Empty ? null : m.ItemId))
            .DistinctBy(m => m.Sku, StringComparer.OrdinalIgnoreCase).ToList();
        var ids = wanted.Where(m => m.ItemId is not null).Select(m => m.ItemId!.Value).Distinct().ToList();
        var found = await sales.GetItemsAsync(ids, ct);
        if (ids.FirstOrDefault(id => found.GetValueOrDefault(id) is null) is var missing && missing != Guid.Empty)
            throw new EntityNotFoundException("item", missing);
        var existing = (await store.ListSkusAsync(channelId, ct)).ToDictionary(s => s.Sku, StringComparer.OrdinalIgnoreCase);
        var changed = new List<object>();
        foreach (var (sku, itemId) in wanted)
        {
            if (existing.TryGetValue(sku, out var mapped))
            {
                if (mapped.ItemId == itemId)
                    continue;
                mapped.MapTo(itemId);
            }
            else
            {
                store.Add(ChannelSku.Create(channelId, sku, itemId));
            }

            changed.Add(new { Sku = sku, ItemId = itemId });
        }

        if (changed.Count == 0)
            return 0;
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, ChannelService.ChannelEntity, channel.Id, null,
            JsonSerializer.Serialize(new { Skus = changed })));
        await store.SaveChangesAsync(ct);
        return changed.Count;
    }

    // The export guards text a spreadsheet would read as a formula with a leading apostrophe; take it back off.
    private static string? Unquote(string? field)
    {
        var text = field?.Trim();
        return text is ['\'', '=' or '+' or '-' or '@', ..] ? text[1..] : text;
    }

    /// <summary>Maps a SKU to an item, or (null) marks it not stocked.</summary>
    public async Task MapSkuAsync(Guid channelId, string sku, Guid? itemId, CancellationToken ct = default)
    {
        var channel = await RequiredChannelAsync(channelId, ct);
        if (itemId is { } id && id != Guid.Empty && (await sales.GetItemsAsync([id], ct)).GetValueOrDefault(id) is null)
            throw new EntityNotFoundException("item", id);
        var existing = (await store.ListSkusAsync(channelId, ct)).FirstOrDefault(s => string.Equals(s.Sku, sku?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (existing is null)
            store.Add(ChannelSku.Create(channelId, sku ?? "", itemId));
        else
            existing.MapTo(itemId);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, ChannelService.ChannelEntity, channel.Id, null,
            JsonSerializer.Serialize(new { Sku = sku?.Trim(), ItemId = itemId == Guid.Empty ? null : itemId })));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Takes the batch's stocked items out of stock on its date at their cost (one entry: Dr cost of goods sold, Cr
    /// inventory asset), refused while any SKU isn't mapped. A batch with nothing stocked is marked posted without an entry.
    /// </summary>
    public async Task<ChannelOrderBatch> PostAsync(Guid batchId, CancellationToken ct = default)
    {
        var batch = await store.GetBatchAsync(batchId, ct) ?? throw new EntityNotFoundException(BatchEntity, batchId);
        var channel = await RequiredChannelAsync(batch.ChannelId, ct);
        if (batch.Status != PayoutStatus.Pending)
            throw new DomainException("channel.orders_not_pending", "Only orders waiting to be posted can be posted.");

        var mapping = (await SkusAsync(channel.Id, ct)).ToDictionary(s => s.Sku, StringComparer.OrdinalIgnoreCase);
        var unmapped = batch.Lines.Where(l => !mapping.TryGetValue(l.MappingKey, out var m) || !m.Mapped)
            .Select(l => l.MappingKey).Distinct().ToList();
        if (unmapped.Count > 0)
            throw new DomainException("channel.sku_unmapped", $"Say which item each SKU is first (or that it isn't stocked): {string.Join(", ", unmapped.Take(10))}{(unmapped.Count > 10 ? "…" : "")}.");

        // Each line from the warehouse of whoever fulfilled it: the marketplace's own, or the channel's (C072).
        var stocked = batch.Lines.Where(l => l.Quantity > 0m && mapping[l.MappingKey].ItemId is not null)
            .GroupBy(l => (Warehouse: channel.WarehouseFor(l.ByMarketplace), ItemId: mapping[l.MappingKey].ItemId!.Value))
            .Select(g => (g.Key.Warehouse, g.Key.ItemId, Quantity: g.Sum(l => l.Quantity))).ToList();
        var items = await sales.GetItemsAsync(stocked.Select(s => s.ItemId).Distinct().ToList(), ct);
        var before = Snapshot(batch, channel);
        var plan = InventoryPlan.None;
        foreach (var place in stocked.GroupBy(s => s.Warehouse))
        {
            var lines = place.Select((s, i) => SalesLine.Create(i + 1, new SalesLineDraft(s.ItemId, null, s.Quantity, 0m), items.GetValueOrDefault(s.ItemId))).ToList();
            var part = await inventory.PlanSaleAsync(lines, batch.Date, await warehouses.CheckAsync(place.Key, ct), ct);
            plan = new InventoryPlan([.. plan.Postings, .. part.Postings], [.. plan.Movements, .. part.Movements]) { Later = [.. plan.Later, .. part.Later] };
        }
        Guid? entryId = null;
        if (plan.Postings.Count > 0)
        {
            var entry = await engine.StageAsync(new PostJournalEntryCommand(batch.Date, channel.Classed(plan.Postings), $"{channel.Name} orders {batch.Date:MMM d, yyyy}",
                ChannelOrderBatch.Source, batch.Id, LocationId: channel.LocationId), ct);
            entryId = entry.Id;
        }

        await inventory.ApplyAsync(plan, InventorySources.ChannelOrders, batch.Id, ct);
        batch.Posted(entryId);
        store.Add(Audit(AuditAction.Updated, batch, channel, before));
        await store.SaveChangesAsync(ct);
        return batch;
    }

    /// <summary>Puts the stock back (refused once a layer it took from has moved again, as for invoices) and the batch waits again.</summary>
    public async Task<ChannelOrderBatch> VoidAsync(Guid batchId, string reason, CancellationToken ct = default)
    {
        var batch = await store.GetBatchAsync(batchId, ct) ?? throw new EntityNotFoundException(BatchEntity, batchId);
        var channel = await RequiredChannelAsync(batch.ChannelId, ct);
        if (batch.Status != PayoutStatus.Posted)
            throw new DomainException("channel.orders_not_posted", "Those orders aren't posted.");
        if ((await store.ListReturnsAsync(batch.Id, ct)).Any(r => r.Status == DocumentStatus.Posted))
            throw new DomainException("channel.orders_have_returns", "Returns from these orders are recorded. Void them first.");
        var before = Snapshot(batch, channel);
        var stock = await inventory.PlanReversalAsync(InventorySources.ChannelOrders, batch.Id, batch.Date, $"{channel.Name} orders of {batch.Date:MMM d}", ct);
        if (batch.JournalEntryId is { } entryId)
            await engine.StageVoidAsync(entryId, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(stock, InventorySources.ChannelOrders, batch.Id, ct);
        batch.Unpost();
        store.Add(Audit(AuditAction.Voided, batch, channel, before));
        await store.SaveChangesAsync(ct);
        return batch;
    }

    public const string ReturnEntity = "channel_return";

    /// <summary>What's been returned so far from each order line of the batch (posted returns).</summary>
    public async Task<IReadOnlyDictionary<int, decimal>> ReturnedAsync(Guid batchId, CancellationToken ct = default) =>
        (await store.ListReturnsAsync(batchId, ct)).Where(r => r.Status == DocumentStatus.Posted).SelectMany(r => r.Lines)
            .GroupBy(l => l.OrderLine).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

    public Task<IReadOnlyList<ChannelReturn>> ListReturnsAsync(Guid batchId, CancellationToken ct = default) => store.ListReturnsAsync(batchId, ct);

    public Task<ChannelReturn?> GetReturnAsync(Guid id, CancellationToken ct = default) => store.GetReturnAsync(id, ct);

    /// <summary>
    /// Puts returned items back in stock (default warehouse) at each item's latest sale cost: Dr inventory asset / Cr cost
    /// of goods sold. Only posted orders, stocked SKUs, items without lot or serial tracking (use a credit memo or an
    /// adjustment for those), and no more than was sold on each line less what's already back.
    /// </summary>
    /// <param name="notRestocked">Order lines whose goods came back damaged or weren't sent back: counted as returned, but nothing goes into stock.</param>
    public async Task<ChannelReturn> ReturnAsync(Guid batchId, DateOnly date, IReadOnlyList<(int OrderLine, decimal Quantity)> lines, string? memo = null,
        IReadOnlySet<int>? notRestocked = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var batch = await store.GetBatchAsync(batchId, ct) ?? throw new EntityNotFoundException(BatchEntity, batchId);
        var channel = await RequiredChannelAsync(batch.ChannelId, ct);
        if (batch.Status != PayoutStatus.Posted)
            throw new DomainException("channel.orders_not_posted", "Post the orders before recording returns from them.");
        if (date < batch.Date)
            throw new DomainException("channel.return_before_order", "Items can't come back before they were sold.");

        var mapping = (await SkusAsync(channel.Id, ct)).ToDictionary(s => s.Sku, StringComparer.OrdinalIgnoreCase);
        var returned = await ReturnedAsync(batch.Id, ct);
        if (lines.Any(l => l.Quantity < 0m))
            throw new DomainException("channel.return_too_many", "Enter how many came back: a quantity can't be below zero.");
        // A line named twice (the API takes a list) is checked once, for the two together.
        var wanted = lines.Where(l => l.Quantity != 0m).GroupBy(l => l.OrderLine).Select(g => (OrderLine: g.Key, Quantity: g.Sum(l => l.Quantity))).ToList();
        var byItem = new List<(Guid ItemId, decimal Quantity)>();
        foreach (var (orderLine, quantity) in wanted)
        {
            var line = batch.Lines.FirstOrDefault(l => l.LineNumber == orderLine) ?? throw new DomainException("channel.return_line", "That order line isn't in these orders.");
            if (quantity < 0m || quantity > line.Quantity - returned.GetValueOrDefault(orderLine))
                throw new DomainException("channel.return_too_many", $"Order {line.OrderId}: at most {line.Quantity - returned.GetValueOrDefault(orderLine):0.####} can come back.");
            if (notRestocked?.Contains(orderLine) == true)
                continue;
            if (!mapping.TryGetValue(line.MappingKey, out var sku) || sku.ItemId is not { } itemId)
                throw new DomainException("channel.return_not_stocked", $"Order {line.OrderId}: {line.Sku ?? line.Title} isn't a stocked item.");
            byItem.Add((itemId, quantity));
        }

        var stocked = byItem.GroupBy(b => b.ItemId).Select(g => (ItemId: g.Key, Quantity: g.Sum(b => b.Quantity))).ToList();
        var items = await sales.GetItemsAsync(stocked.Select(s => s.ItemId).ToList(), ct);
        if (items.Values.FirstOrDefault(i => i.Tracking != ItemTracking.None) is { } tracked)
            throw new DomainException("channel.return_tracked", $"{tracked.Name} is tracked by lot or serial number: record its return with a credit memo or an inventory adjustment.");
        var salesLines = stocked.Select((s, i) => SalesLine.Create(i + 1, new SalesLineDraft(s.ItemId, null, s.Quantity, 0m), items.GetValueOrDefault(s.ItemId))).ToList();

        var id = Guid.CreateVersion7();
        ChannelReturn.Create(id, channel.Id, batch.Id, date, wanted, memo, null, clock.UtcNow); // checks before anything is staged
        var plan = salesLines.Count == 0 ? InventoryPlan.None : await inventory.PlanReturnAsync(salesLines, date, channel.WarehouseId, ct);
        Guid? entryId = null;
        if (plan.Postings.Count > 0)
            entryId = (await engine.StageAsync(new PostJournalEntryCommand(date, channel.Classed(plan.Postings), $"{channel.Name} returns", ChannelReturn.Source, id, LocationId: channel.LocationId), ct)).Id;
        await inventory.ApplyAsync(plan, InventorySources.ChannelReturn, id, ct);
        var channelReturn = ChannelReturn.Create(id, channel.Id, batch.Id, date, wanted, memo, entryId, clock.UtcNow);
        store.Add(channelReturn);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, ReturnEntity, id, null, ReturnSnapshot(channelReturn)));
        await store.SaveChangesAsync(ct);
        return channelReturn;
    }

    /// <summary>
    /// Records a returns report: each row becomes a return from the posted batch holding its order (by SKU when the order
    /// has several lines), restocked unless its condition says otherwise. A row recorded before (same batch, date and
    /// memo, which names the order and SKU) is left alone, so an overlapping report can come in again. With
    /// <paramref name="dryRun"/>, or when any row can't be matched, nothing is recorded; otherwise all of them in one transaction.
    /// </summary>
    public async Task<ReturnImportResult> ImportReturnsAsync(Guid channelId, byte[] content, bool dryRun = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var channel = await RequiredChannelAsync(channelId, ct);
        var read = ChannelOrderReports.ReadReturns(OpenBook.Application.Import.TextFiles.Decode(content));
        var byOrder = new Dictionary<string, ChannelOrderBatch>(StringComparer.Ordinal);
        foreach (var batch in (await store.ListBatchesAsync(channel.Id, ct)).Where(b => b.Status == PayoutStatus.Posted))
            foreach (var line in batch.Lines)
                byOrder.TryAdd(line.OrderId, batch);
        var returnedBy = new Dictionary<Guid, Dictionary<int, decimal>>();
        var existing = new Dictionary<Guid, IReadOnlyList<ChannelReturn>>();
        var recordedBefore = new Dictionary<(Guid Batch, DateOnly Date, string Key), decimal>();

        var planned = new List<(ReturnImportRow Row, List<(int OrderLine, decimal Quantity)> Lines, string Memo)>();
        foreach (var row in read.Rows)
        {
            ReturnImportRow Result(string status, Guid? batchId = null) => new(row.Row, row.OrderId, row.Sku, row.Quantity, row.Date, row.Restock, status, batchId);
            if (!byOrder.TryGetValue(row.OrderId, out var batch))
            {
                planned.Add((Result($"Order {row.OrderId} isn't in this channel's posted orders."), [], ""));
                continue;
            }

            // The memo names the row, so the same row in a later report is known.
            var key = $"Returns report: order {row.OrderId}{(row.Sku is null ? "" : $", {row.Sku}")}.";
            var memo = row.Reason is null ? key : $"{key} {row.Reason}";
            if (memo.Length > ChannelReturn.MaxMemoLength)
                memo = memo[..ChannelReturn.MaxMemoLength];
            if (!existing.TryGetValue(batch.Id, out var returns))
                existing[batch.Id] = returns = await store.ListReturnsAsync(batch.Id, ct);
            // A report can have a row for each unit, so what's recorded already answers for as many units and no more.
            if (!recordedBefore.TryGetValue((batch.Id, row.Date, key), out var recordedUnits))
                recordedUnits = returns.Where(r => r.Status == DocumentStatus.Posted && r.Date == row.Date && r.Memo is not null && r.Memo.StartsWith(key, StringComparison.Ordinal))
                    .SelectMany(r => r.Lines).Sum(l => l.Quantity);
            var answered = Math.Min(recordedUnits, row.Quantity);
            recordedBefore[(batch.Id, row.Date, key)] = recordedUnits - answered;
            if (answered == row.Quantity)
            {
                planned.Add((Result(ReturnImportRow.AlreadyRecorded, batch.Id), [], memo));
                continue;
            }

            if (row.Date < batch.Date)
            {
                planned.Add((Result($"Order {row.OrderId} was sold on {batch.Date:yyyy-MM-dd}, after this return's date.", batch.Id), [], memo));
                continue;
            }
            var candidates = batch.Lines.Where(l => l.OrderId == row.OrderId
                && (row.Sku is null || string.Equals(l.Sku, row.Sku, StringComparison.OrdinalIgnoreCase) || string.Equals(l.MappingKey, row.Sku, StringComparison.OrdinalIgnoreCase))).ToList();
            if (candidates.Count == 0)
            {
                planned.Add((Result($"Order {row.OrderId} has no line for {row.Sku}.", batch.Id), [], memo));
                continue;
            }

            if (!returnedBy.TryGetValue(batch.Id, out var returned))
                returnedBy[batch.Id] = returned = new Dictionary<int, decimal>(await ReturnedAsync(batch.Id, ct));
            var left = row.Quantity - answered;
            var lines = new List<(int OrderLine, decimal Quantity)>();
            foreach (var line in candidates)
            {
                var take = Math.Min(left, line.Quantity - returned.GetValueOrDefault(line.LineNumber));
                if (take <= 0m)
                    continue;
                lines.Add((line.LineNumber, take));
                returned[line.LineNumber] = returned.GetValueOrDefault(line.LineNumber) + take;
                left -= take;
                if (left == 0m)
                    break;
            }
            planned.Add(left > 0m
                ? (Result($"Order {row.OrderId}: more came back than is left to return.", batch.Id), [], memo)
                : (Result(ReturnImportRow.Ready, batch.Id), lines, memo));
        }

        if (dryRun || planned.Any(p => p.Row.IsProblem) || planned.All(p => p.Row.Status != ReturnImportRow.Ready))
            return new ReturnImportResult([.. planned.Select(p => p.Row)], read.Warnings, Imported: false);

        var stocked = (await SkusAsync(channel.Id, ct)).Where(s => s.ItemId is not null).Select(s => s.Sku).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<ReturnImportRow>();
        await using (var tx = await unitOfWork.BeginAsync(ct))
        {
            foreach (var (row, lines, memo) in planned)
            {
                if (row.Status != ReturnImportRow.Ready)
                {
                    rows.Add(row);
                    continue;
                }

                try
                {
                    // Lines whose SKU isn't stocked come back without moving stock, as on the page.
                    var batch = byOrder[row.OrderId];
                    var offShelf = lines.Select(l => l.OrderLine)
                        .Where(n => !row.Restock || !stocked.Contains(batch.Lines.First(l => l.LineNumber == n).MappingKey)).ToHashSet();
                    var recorded = await ReturnAsync(row.BatchId!.Value, row.Date, lines, memo, offShelf, ct);
                    rows.Add(row with { Status = ReturnImportRow.Recorded, ReturnId = recorded.Id });
                }
                catch (DomainException ex)
                {
                    throw new DomainException(ex.Code, $"Row {row.Row}: {ex.Message}");
                }
            }

            await tx.CommitAsync(ct);
        }

        return new ReturnImportResult(rows, read.Warnings, Imported: true);
    }

    /// <summary>Takes the returned stock out again (refused once it has been sold or moved).</summary>
    public async Task<ChannelReturn> VoidReturnAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var channelReturn = await store.GetReturnAsync(id, ct) ?? throw new EntityNotFoundException(ReturnEntity, id);
        if (channelReturn.Status == DocumentStatus.Voided)
            throw new DomainException("channel.return_voided", "This return is already voided.");
        var before = ReturnSnapshot(channelReturn);
        var stock = await inventory.PlanReversalAsync(InventorySources.ChannelReturn, id, channelReturn.Date, "the channel return", ct);
        if (channelReturn.JournalEntryId is { } entryId)
            await engine.StageVoidAsync(entryId, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(stock, InventorySources.ChannelReturn, id, ct);
        channelReturn.Void();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, ReturnEntity, id, before, ReturnSnapshot(channelReturn)));
        await store.SaveChangesAsync(ct);
        return channelReturn;
    }

    private static string ReturnSnapshot(ChannelReturn r) => JsonSerializer.Serialize(new
    {
        r.BatchId,
        r.Date,
        r.Memo,
        Status = r.Status.ToString(),
        Lines = r.Lines.Select(l => new { l.OrderLine, l.Quantity }),
    });

    public async Task<ChannelOrderBatch> SetDismissedAsync(Guid batchId, bool dismissed, CancellationToken ct = default)
    {
        var batch = await store.GetBatchAsync(batchId, ct) ?? throw new EntityNotFoundException(BatchEntity, batchId);
        var channel = await RequiredChannelAsync(batch.ChannelId, ct);
        var before = Snapshot(batch, channel);
        if (dismissed)
            batch.Dismiss();
        else
        {
            // A file imported again brings dismissed orders back in a new batch: restoring this one would count them twice.
            var orders = batch.Lines.Select(l => l.OrderId).ToHashSet(StringComparer.Ordinal);
            if ((await store.ListBatchesAsync(channel.Id, ct)).Where(b => b.Id != batch.Id && b.Status != PayoutStatus.Dismissed)
                .SelectMany(b => b.Lines).FirstOrDefault(l => orders.Contains(l.OrderId)) is { } again)
                throw new DomainException("channel.orders_imported_again", $"Order {again.OrderId} was brought in again since these were dismissed. Dismiss that batch first.");
            batch.Restore();
        }

        store.Add(Audit(AuditAction.Updated, batch, channel, before));
        await store.SaveChangesAsync(ct);
        return batch;
    }

    /// <summary>
    /// Sales tax by ship-to state from the channels' orders (not dismissed) dated in the period: what you collected
    /// (yours to file and pay) apart from what marketplaces collected and paid for you.
    /// </summary>
    public async Task<ReportTable> TaxByStateAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await OpenBook.Application.Companies.CompanyStoreExtensions.GetRequiredCompanyAsync(companies, ct);
        var byId = (await channels.ListChannelsAsync(ct)).ToDictionary(c => c.Id);
        var lines = (await store.ListBatchesAsync(null, ct)).Where(b => b.Status != PayoutStatus.Dismissed)
            .SelectMany(b => b.Lines.Select(l => (Line: l, Marketplace: byId.TryGetValue(b.ChannelId, out var c) && c.MarketplaceCollectsTax)))
            .Where(x => x.Line.Date >= from && x.Line.Date <= to).ToList();

        var rows = new List<ReportTableRow>();
        foreach (var (title, marketplace) in new[] { ("You collected: file and pay these", false), ("Marketplaces collected and paid", true) })
        {
            var part = lines.Where(x => x.Marketplace == marketplace).Select(x => x.Line).ToList();
            if (part.Count == 0)
                continue;
            rows.Add(new ReportTableRow([title], 0, ReportRowStyle.Section));
            foreach (var state in part.GroupBy(l => l.Region ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
                rows.Add(Row(state.Key.Length == 0 ? "Not given" : state.Key, state.ToList(), 1, ReportRowStyle.Normal));
            rows.Add(Row($"Total {(marketplace ? "marketplaces collected" : "you collected")}", part, 0, ReportRowStyle.Subtotal));
        }

        rows.Add(Row("Total", lines.Select(x => x.Line).ToList(), 0, ReportRowStyle.Total));

        return new ReportTable(
            "Sales tax by state (online orders)",
            [company.Name, Comparisons.Describe(from, to)],
            [new("State"), new("Orders", ColumnFormat.Number), new("Sales", ColumnFormat.Money), new("Shipping", ColumnFormat.Money), new("Tax charged", ColumnFormat.Money)],
            rows,
            Note: "From the channels' order reports, by ship-to state and order date. Whether a marketplace collects the tax is set on each channel. Check each state's rules (taxable shipping, thresholds) before filing.");

        static ReportTableRow Row(string label, List<ChannelOrderLine> l, int depth, ReportRowStyle style) =>
            new([label, new ReportCell((decimal)l.Select(x => x.OrderId).Distinct().Count()), l.Sum(x => x.Sales), l.Sum(x => x.Shipping), l.Sum(x => x.Tax)], depth, style);
    }

    private static Item? Automatic(string sku, IReadOnlyList<Item> items) =>
        items.FirstOrDefault(i => i.IsActive && i.Barcode is { } code && string.Equals(code, sku, StringComparison.OrdinalIgnoreCase))
        ?? items.FirstOrDefault(i => i.IsActive && string.Equals(i.Name, sku, StringComparison.OrdinalIgnoreCase));

    private async Task<SalesChannel> RequiredChannelAsync(Guid id, CancellationToken ct) =>
        await channels.GetChannelAsync(id, ct) ?? throw new EntityNotFoundException(ChannelService.ChannelEntity, id);

    private AuditRecord Audit(AuditAction action, ChannelOrderBatch b, SalesChannel c, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, BatchEntity, b.Id, before, Snapshot(b, c));

    private static string Snapshot(ChannelOrderBatch b, SalesChannel c) => JsonSerializer.Serialize(new
    {
        Channel = c.Name,
        b.Date,
        Status = b.Status.ToString(),
        b.Orders,
        Lines = b.Lines.Count,
        b.JournalEntryId,
    });
}
