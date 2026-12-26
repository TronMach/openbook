using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Documents;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

public interface IScanStore
{
    /// <summary>Tracked.</summary>
    Task<ScanSession?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked: sessions being scanned or waiting to be checked, newest first.</summary>
    Task<IReadOnlyList<ScanSession>> ListActiveAsync(CancellationToken ct);

    /// <summary>In the order they were scanned.</summary>
    Task<IReadOnlyList<ScanEntry>> ListEntriesAsync(Guid sessionId, CancellationToken ct);

    Task<ScanEntry?> GetEntryAsync(Guid id, CancellationToken ct);

    Task<int> CountEntriesAsync(Guid sessionId, CancellationToken ct);

    /// <summary>Removes sessions dropped before <paramref name="before"/>, with what was scanned in them.</summary>
    Task<int> RemoveDroppedAsync(DateTimeOffset before, CancellationToken ct);

    void Add(ScanSession session);
    void Add(ScanEntry entry);
    void Add(AuditRecord record);
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>What goods are arriving: on an order, with a packing slip in the inbox (which names its order), or from a vendor without one.</summary>
/// <param name="WarehouseId">Where they go when there's no order to say so.</param>
public sealed record StartReceivingCommand(Guid? PurchaseOrderId = null, Guid? DocumentId = null, Guid? VendorId = null, Guid? WarehouseId = null);

/// <param name="Id">Made by the device for this one scan: sent again, it adds nothing.</param>
/// <param name="ItemId">The product chosen when several have the code; null to look the code up.</param>
/// <param name="Unit">With <paramref name="ItemId"/>, the unit the code is on; null for a single one.</param>
public sealed record AddScanCommand(Guid Id, string Code, decimal Quantity = 1m, Guid? ItemId = null, string? Unit = null);

/// <summary>What's to be done with goods the order doesn't cover: kept on a new order, or left out (they're going back).</summary>
/// <param name="Cost">What one <see cref="ScannedRow.CountUnit"/> costs, for an item we've no cost for.</param>
public sealed record ExtraChoice(Guid ItemId, bool? Keep, decimal? Cost = null);

/// <param name="Seen">How many entries the session had when the person checked it: more since then has to be looked at first.</param>
public sealed record FinishReceivingCommand(DateOnly Date, int Seen, IReadOnlyList<ExtraChoice> Extras);

/// <summary>One product of a delivery: what's expected and what's been scanned, in base units.</summary>
/// <param name="Unit">The unit it's ordered in (null: single ones, or several lines in different units); <paramref name="Factor"/> is its size.</param>
/// <param name="Expected">Still to come on the order; 0 when it isn't on it, or there's no order.</param>
/// <param name="OnSlip">What the packing slip says came, when there's one.</param>
/// <param name="Extra">Scanned units the order doesn't take: more than ordered, not on it, or not an exact part of the unit ordered.</param>
/// <param name="KnownCost">What a base unit costs by the order, the last bill, or the item; null when nothing says.</param>
public sealed record ScannedRow(Item Item, string? Unit, decimal Factor, bool OnOrder, decimal Expected, decimal? OnSlip, decimal Scanned, decimal Extra, decimal? KnownCost)
{
    /// <summary>The unit counts of this product are typed in: the order's, unless what's scanned isn't an exact number of them.</summary>
    public string? CountUnit => IsExact(Scanned, Factor) && IsExact(Extra, Factor) ? Unit : null;

    public decimal CountFactor => CountUnit is null ? 1m : Factor;

    /// <summary>What's scanned, in <see cref="CountUnit"/>.</summary>
    public decimal Count => Scanned / CountFactor;

    public decimal Missing => Math.Max(0m, Expected - Scanned);

    /// <summary>Extra only because so many single ones can't be written as part of the unit ordered (7 of a case of 12).</summary>
    public bool NotWhole => OnOrder && Extra > 0m && Scanned <= Expected;

    internal static bool IsExact(decimal quantity, decimal factor) => decimal.Round(quantity / factor, 4) * factor == quantity;
}

/// <summary>A scanned code no product has (or several have), and how many times it was scanned.</summary>
public sealed record UnknownCode(string Code, decimal Quantity, bool Several);

/// <summary>A delivery being scanned. It holds no costs to show: <see cref="ScannedRow.KnownCost"/> only says whether one is needed.</summary>
/// <param name="Lines">What the order takes, line by line, when the session is finished.</param>
/// <param name="Entries">How many scans and corrections it's made of.</param>
/// <param name="StockNow">Finishing puts the goods in stock; otherwise the bill does.</param>
/// <param name="Tracked">Products here with lot or serial numbers, which come into stock with the bill either way.</param>
public sealed record ReceivingView(
    ScanSession Session, PurchaseOrder? Order, PurchaseOrder? MadeOrder, Vendor Vendor, CapturedDocument? Slip, IReadOnlyList<ScannedRow> Rows, IReadOnlyList<UnknownCode> Unknown,
    IReadOnlyList<ReceiveLine> Lines, int Entries, ScanEntry? Last, bool StockNow, IReadOnlyList<Item> Tracked)
{
    public ScannedRow? RowOf(Guid? itemId) => itemId is { } id ? Rows.FirstOrDefault(r => r.Item.Id == id) : null;

    public IEnumerable<ScannedRow> Extras => Rows.Where(r => r.Extra > 0m);
}

/// <summary>A session in a list.</summary>
public sealed record ReceivingSummary(ScanSession Session, string VendorName, string? OrderNumber, int Entries);

/// <summary>
/// Receiving goods by scanning them (L25 I2). Scans collect in a <see cref="ScanSession"/> and change nothing; finishing
/// one receives the goods on their purchase order through <see cref="PurchaseOrderService"/>, exactly as typing the
/// quantities does. Goods the order doesn't cover, or that came without one, go on a new order made from the scan, so the
/// bill later matches an order as usual and nothing here writes stock or journal lines itself.
/// </summary>
public sealed class ScanReceivingService(
    IScanStore store, IPurchasesStore purchases, IDocumentStore documents, ISalesStore sales, ItemService items, PurchaseOrderService orders, DocumentConversionService conversions,
    WarehouseService warehouses, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string EntityType = "scan_session";

    /// <summary>What a typed correction is kept under when the session has no scan of the product to name.</summary>
    private const string Typed = "typed";

    /// <summary>Deliveries being scanned or waiting to be checked, newest first.</summary>
    public async Task<IReadOnlyList<ReceivingSummary>> ListAsync(CancellationToken ct = default)
    {
        var sessions = await store.ListActiveAsync(ct);
        if (sessions.Count == 0)
            return [];
        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
        var list = new List<ReceivingSummary>();
        foreach (var session in sessions)
        {
            var order = session.PurchaseOrderId is { } orderId ? await purchases.GetPurchaseOrderAsync(orderId, ct) : null;
            list.Add(new ReceivingSummary(session, vendors.GetValueOrDefault(session.VendorId, ""), order?.Number, await store.CountEntriesAsync(session.Id, ct)));
        }

        return list;
    }

    /// <summary>Those waiting for someone to check and finish them (the home page), without reading what's in them.</summary>
    public async Task<IReadOnlyList<ScanSession>> ListReadyAsync(CancellationToken ct = default) =>
        (await store.ListActiveAsync(ct)).Where(s => s.Status == ScanSessionStatus.Ready).ToList();

    /// <summary>Orders with goods still to come here, for choosing one: newest first.</summary>
    public async Task<IReadOnlyList<(PurchaseOrder Order, string VendorName)>> OrdersToReceiveAsync(CancellationToken ct = default)
    {
        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
        return (await purchases.ListOpenPurchaseOrdersAsync(ct)).Where(o => !o.IsDropShip && ToCome(o))
            .OrderByDescending(o => o.Date).ThenByDescending(o => o.Number, StringComparer.Ordinal)
            .Select(o => (o, vendors.GetValueOrDefault(o.VendorId, ""))).ToList();
    }

    /// <summary>Whether an order still has goods to come to our own door.</summary>
    public static bool CanReceive(PurchaseOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Status != PurchaseOrderStatus.Cancelled && !order.IsDropShip && ToCome(order);
    }

    private static bool ToCome(PurchaseOrder order) => order.Received is var received && order.Lines.Any(l => l.IsItem && received.GetValueOrDefault(l.LineNumber) < l.Quantity);

    /// <summary>Starts scanning a delivery, or joins the scanning of the same order already going on, so two phones don't count it twice.</summary>
    public async Task<ScanSession> StartAsync(StartReceivingCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var orderId = command.PurchaseOrderId;
        if (command.DocumentId is { } documentId)
            orderId = (await OpenSlipAsync(documentId, ct)).PurchaseOrderId
                ?? throw new DomainException("document.order_required", "Choose the purchase order these goods were ordered on.");

        Guid vendorId;
        Guid? warehouseId = null;
        if (orderId is { } id)
        {
            var order = await purchases.GetPurchaseOrderAsync(id, ct) ?? throw new EntityNotFoundException("purchase_order", id);
            if (order.Status == PurchaseOrderStatus.Cancelled)
                throw new DomainException("purchaseorder.not_open", $"Purchase order {order.Number} is cancelled.");
            if (order.IsDropShip)
                throw new DomainException("scan.drop_ship", $"The goods on purchase order {order.Number} go straight to the customer, so they don't arrive here.");
            if (!ToCome(order))
                throw new DomainException("scan.nothing_to_come", $"Everything on purchase order {order.Number} has been received.");
            if ((await store.ListActiveAsync(ct)).FirstOrDefault(s => s.PurchaseOrderId == id) is { } going)
            {
                if (command.DocumentId is { } slip && going.DocumentId is null)
                {
                    var before = Snapshot(going);
                    going.WithSlip(slip);
                    store.Add(Audit(AuditAction.Updated, going, before));
                    await store.SaveChangesAsync(ct);
                    await turn.CommitAsync(ct);
                }

                return going;
            }

            vendorId = order.VendorId;
        }
        else
        {
            vendorId = command.VendorId is { } v && v != Guid.Empty ? v : throw new DomainException("scan.vendor_required", "Choose the order the goods are on, or the vendor they came from.");
            var vendor = await purchases.GetVendorAsync(vendorId, ct) ?? throw new EntityNotFoundException("vendor", vendorId);
            if (!vendor.IsActive)
                throw new DomainException("vendor.inactive", $"{vendor.DisplayName} is inactive.");
            warehouseId = await warehouses.CheckAsync(command.WarehouseId, ct);
        }

        var session = ScanSession.StartReceiving(Guid.CreateVersion7(), vendorId, orderId, command.DocumentId, warehouseId, user.Actor, clock.UtcNow);
        store.Add(session);
        store.Add(Audit(AuditAction.Created, session, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <param name="lastId">The entry to answer about: the scan just made.</param>
    public async Task<ReceivingView?> GetAsync(Guid id, Guid? lastId = null, CancellationToken ct = default) =>
        await store.GetAsync(id, ct) is { } session ? await ViewAsync(session, lastId, ct) : null;

    /// <summary>
    /// Adds a scan. A code no product has is kept as it is, for someone to settle. When several products have it, nothing is
    /// added and they're returned to choose from.
    /// </summary>
    public async Task<IReadOnlyList<CodeMatch>> AddAsync(Guid sessionId, AddScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Quantity <= 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity above zero.");
        // In turn with finishing the session, so nothing is added to one that's just been received.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await AlreadyAddedAsync(sessionId, command.Id, ct))
            return [];
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();

        CodeMatch? match = null;
        if (command.ItemId is { } itemId)
        {
            var chosen = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
            var (unit, factor) = chosen.UnitFor(command.Unit);
            match = new CodeMatch(chosen, unit, factor, command.Code);
        }
        else
        {
            var found = await items.FindCodeAsync(command.Code, ct);
            if (found.Count > 1)
                return found;
            match = found.Count == 1 ? found[0] : null;
        }

        if (match is not null)
            EnsureStocked(match.Item);
        await AddEntryAsync(ScanEntry.Create(command.Id, sessionId, command.Code, match?.Item.Id, match?.Unit, match?.Factor ?? 1m, command.Quantity, user.Actor, clock.UtcNow), ct);
        await turn.CommitAsync(ct);
        return [];
    }

    /// <summary>
    /// A count typed over what's been scanned of a product. <paramref name="was"/> is what the person saw: only the
    /// difference is added, so scans made meanwhile on another phone still count.
    /// </summary>
    public async Task ChangeCountAsync(Guid sessionId, Guid entryId, Guid itemId, string? unit, decimal was, decimal now, CancellationToken ct = default)
    {
        if (now < 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity of zero or more.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (now == was || await AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        var item = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
        EnsureStocked(item);
        var (name, factor) = item.UnitFor(unit);
        var view = await ViewAsync(session, null, ct);
        if ((view.RowOf(itemId)?.Scanned ?? 0m) + (now - was) * factor < 0m)
            throw new DomainException("scan.below_zero", $"The count of {item.Name} has changed since. Look at it again, then correct it.");
        await AddEntryAsync(ScanEntry.Create(entryId, sessionId, Typed, itemId, name, factor, now - was, user.Actor, clock.UtcNow), ct);
        await turn.CommitAsync(ct);
    }

    /// <summary>Takes a code no product has off the session: goods that were scanned by mistake or are going back.</summary>
    public async Task RemoveUnknownAsync(Guid sessionId, Guid entryId, string code, CancellationToken ct = default)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        var unknown = (await ViewAsync(session, null, ct)).Unknown.FirstOrDefault(u => string.Equals(u.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainException("scan.code_settled", "That code isn't on the list any more.");
        await AddEntryAsync(ScanEntry.Create(entryId, sessionId, unknown.Code, null, null, 1m, -unknown.Quantity, user.Actor, clock.UtcNow), ct);
        await turn.CommitAsync(ct);
    }

    public Task MarkReadyAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, async session =>
    {
        if (await store.CountEntriesAsync(id, ct) == 0)
            throw new DomainException("scan.empty", "Nothing has been scanned yet.");
        session.MarkReady();
    }, ct);

    public Task GoOnAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, session =>
    {
        session.GoOn();
        return Task.CompletedTask;
    }, ct);

    public Task DropAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, session =>
    {
        session.Drop(user.Actor, clock.UtcNow);
        return Task.CompletedTask;
    }, ct);

    /// <summary>
    /// Receives what was scanned, all or nothing: on the order what it still expects, and what the person keeps of the rest
    /// on a new order. The turn is begun before the session is read, so two people can't finish it twice.
    /// </summary>
    public async Task<ScanSession> FinishAsync(Guid id, FinishReceivingCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var session = await SessionAsync(id, ct);
        session.EnsureActive();
        var view = await ViewAsync(session, null, ct);
        if (view.Entries != command.Seen)
            throw new DomainException("scan.changed", "More has been scanned since you opened this page. Check it again, then finish.");
        if (view.Unknown.Count > 0)
            throw new DomainException("scan.unknown_left", $"No product has the barcode {view.Unknown[0].Code}. Put it on a product, or take it off the list.");

        var choices = (command.Extras ?? []).GroupBy(c => c.ItemId).ToDictionary(g => g.Key, g => g.Last());
        var drafts = new List<PurchaseOrderLineDraft>();
        foreach (var row in view.Extras)
        {
            var choice = choices.GetValueOrDefault(row.Item.Id);
            // Without an order everything goes on the new one: a count of zero is how something is left out.
            var keep = view.Order is null ? true : choice?.Keep ?? throw new DomainException("scan.choice_required", $"Choose whether to keep the extra {row.Item.Name} or leave it out.");
            if (!keep)
                continue;
            var cost = choice?.Cost ?? (row.KnownCost is { } known ? decimal.Round(known * row.CountFactor, 4, MidpointRounding.AwayFromZero) : (decimal?)null)
                ?? throw new DomainException("scan.cost_required", $"Enter what {row.Item.Name} costs: nothing in the books says, and it would go into stock at zero.");
            drafts.Add(new PurchaseOrderLineDraft(row.Item.Id, null, row.Item.Description, row.Extra / row.CountFactor, cost, row.CountUnit));
        }

        if (view.Lines.Count == 0 && drafts.Count == 0)
            throw new DomainException("scan.nothing_to_receive", "There's nothing to receive. Scan what arrived, or drop this delivery.");

        var note = view.Slip?.Number is { } number ? $"Scanned, packing slip {number}" : "Scanned";
        if (view.Order is { } order && view.Lines.Count > 0)
            await orders.ReceiveAsync(order.Id, new ReceiveGoodsCommand(command.Date, view.Lines, note, LotsWithBill: true), ct);
        PurchaseOrder? made = null;
        if (drafts.Count > 0)
        {
            made = await orders.CreateFromScanAsync(new SavePurchaseOrderCommand(session.VendorId, command.Date, drafts,
                WarehouseId: view.Order is { } from ? from.WarehouseId : session.WarehouseId, LocationId: view.Order?.LocationId), ct);
            await orders.ReceiveAsync(made.Id, new ReceiveGoodsCommand(command.Date, made.Lines.Select(l => new ReceiveLine(l.LineNumber, l.Quantity)).ToList(), note, LotsWithBill: true), ct);
        }

        if (session.DocumentId is { } slipId)
            await conversions.FinishScannedAsync(slipId, view.Lines.Count > 0 ? view.Order!.Id : made!.Id, ct);

        var before = Snapshot(session);
        session.Finish(made?.Id, user.Actor, clock.UtcNow);
        store.Add(Audit(AuditAction.Updated, session, before, view.Rows.Where(r => r.Scanned != 0m).Select(r => new { ItemId = r.Item.Id, r.Scanned })));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <summary>Clears sessions dropped more than <see cref="ScanSession.DroppedKept"/> ago (the hourly job).</summary>
    public Task<int> RemoveDroppedAsync(CancellationToken ct = default) => store.RemoveDroppedAsync(clock.UtcNow - ScanSession.DroppedKept, ct);

    // ---- What's been scanned against what's expected ----

    private async Task<ReceivingView> ViewAsync(ScanSession session, Guid? lastId, CancellationToken ct)
    {
        var vendor = await purchases.GetVendorAsync(session.VendorId, ct) ?? throw new EntityNotFoundException("vendor", session.VendorId);
        var order = session.PurchaseOrderId is { } orderId ? await purchases.GetPurchaseOrderAsync(orderId, ct) : null;
        var made = session.MadeOrderId is { } madeId ? await purchases.GetPurchaseOrderAsync(madeId, ct) : null;
        var slip = session.DocumentId is { } documentId ? await documents.GetDocumentAsync(documentId, ct) : null;
        var entries = await store.ListEntriesAsync(session.Id, ct);

        var (counted, unknown, units) = await CountAsync(entries, ct);
        var orderLines = (order?.Lines ?? []).Where(l => l.IsItem).ToList();
        var ids = counted.Keys.Union(orderLines.Select(l => l.ItemId!.Value)).ToList();
        var products = await sales.GetItemsAsync(ids, ct);
        var onSlip = slip is null ? null : slip.Lines.Where(l => l.ItemId is not null && l.Quantity is > 0m).GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        var received = order?.Received ?? new Dictionary<int, decimal>();
        var receive = new List<ReceiveLine>();
        var rows = new List<ScannedRow>();
        var costs = await KnownCostsAsync(session.VendorId, products, orderLines, ct);
        foreach (var id in ids)
        {
            if (!products.TryGetValue(id, out var item))
                continue;
            var lines = orderLines.Where(l => l.ItemId == id).Select(l => (Line: l, Left: Math.Max(0m, l.Quantity - received.GetValueOrDefault(l.LineNumber)))).ToList();
            var scanned = counted.GetValueOrDefault(id);
            var left = Math.Max(0m, scanned);
            foreach (var (line, toCome) in lines)
            {
                var taken = Part(left, line.UnitFactor, toCome);
                if (taken <= 0m)
                    continue;
                receive.Add(new ReceiveLine(line.LineNumber, taken));
                left -= taken * line.UnitFactor;
            }

            // In the unit it's ordered in; without an order, in the one it was scanned in.
            var (unit, factor) = lines.Count > 0
                ? lines.Select(l => (l.Line.UnitName, l.Line.UnitFactor)).Distinct().ToList() is [var one] ? one : (null, 1m)
                : units.GetValueOrDefault(id) is { Count: 1 } only ? only.First() : (null, 1m);
            // Typed counts name the unit, so it has to be one the item still has, at the size it was ordered in.
            if (unit is not null && !item.Units.Any(u => u.Factor == factor && string.Equals(u.Name, unit, StringComparison.OrdinalIgnoreCase)))
                (unit, factor) = (null, 1m);
            var slipFactor = lines.Count > 0 ? lines[0].Line.UnitFactor : 1m;
            rows.Add(new ScannedRow(item, unit, factor, lines.Count > 0, lines.Sum(l => l.Left * l.Line.UnitFactor),
                // A slip's line that names its unit is in that; any other counts as the order does.
                onSlip is null ? null : onSlip.GetValueOrDefault(id, []).Sum(l => l.Quantity!.Value * (l.Unit is not null && DocumentUnits.Find(item, l.Unit) is { } u ? u.Factor : slipFactor)), scanned, left, costs.GetValueOrDefault(id)));
        }

        var last = lastId is null ? null : entries.FirstOrDefault(e => e.Id == lastId);
        return new ReceivingView(session, order, made, vendor, slip, rows.Where(r => r.OnOrder || r.Scanned != 0m).ToList(), unknown, receive, entries.Count, last,
            (await purchases.GetPurchasingSettingsAsync(ct))?.ReceiveIntoStock == true, rows.Where(r => r.Item.Tracking != ItemTracking.None).Select(r => r.Item).ToList());
    }

    /// <summary>
    /// How much of a line <paramref name="units"/> base units fill, in the line's own unit: all of them when they're an
    /// exact part of it, else the whole ones. The rest is left over, since rounding it would put a wrong quantity in stock.
    /// </summary>
    internal static decimal Part(decimal units, decimal factor, decimal toCome)
    {
        if (units >= toCome * factor)
            return toCome;
        return ScannedRow.IsExact(units, factor) ? units / factor : Math.Floor(units / factor);
    }

    /// <summary>Base units by product. A code nothing had when it was scanned counts for the product that has it now.</summary>
    private async Task<(Dictionary<Guid, decimal> Counted, List<UnknownCode> Unknown, Dictionary<Guid, HashSet<(string?, decimal)>> Units)> CountAsync(IReadOnlyList<ScanEntry> entries, CancellationToken ct)
    {
        var counted = new Dictionary<Guid, decimal>();
        var units = new Dictionary<Guid, HashSet<(string?, decimal)>>();
        void Count(Guid itemId, string? unit, decimal factor, decimal quantity)
        {
            counted[itemId] = counted.GetValueOrDefault(itemId) + quantity * factor;
            if (!units.TryGetValue(itemId, out var used))
                units[itemId] = used = [];
            used.Add((unit, factor));
        }

        foreach (var entry in entries.Where(e => e.ItemId is not null))
            Count(entry.ItemId!.Value, entry.Unit, entry.Factor, entry.Quantity);
        var unknown = new List<UnknownCode>();
        foreach (var group in entries.Where(e => e.ItemId is null).GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase))
        {
            var quantity = group.Sum(e => e.Quantity);
            if (quantity == 0m)
                continue;
            var found = await items.FindCodeAsync(group.Key, ct);
            if (found is [{ Item: { IsInventory: true, IsAssembly: false } item } match])
                Count(item.Id, match.Unit, match.Factor, quantity);
            else
                unknown.Add(new UnknownCode(group.Key, quantity, found.Count > 1));
        }

        return (counted, unknown, units);
    }

    /// <summary>What a base unit costs: by the order, else this vendor's last bill, else anyone's, else the item's purchase cost.</summary>
    private async Task<Dictionary<Guid, decimal?>> KnownCostsAsync(Guid vendorId, IReadOnlyDictionary<Guid, Item> products, List<PurchaseOrderLine> orderLines, CancellationToken ct)
    {
        var billed = (await purchases.ListBillCostsAsync([.. products.Keys], ct)).ToLookup(b => b.ItemId);
        return products.Values.ToDictionary(i => i.Id, i =>
            orderLines.FirstOrDefault(l => l.ItemId == i.Id && l.UnitCost > 0m) is { } line ? line.UnitCost / line.UnitFactor
            : billed[i.Id].OrderByDescending(b => b.VendorId == vendorId).ThenByDescending(b => b.Date).FirstOrDefault() is { } bill ? bill.Amount / bill.Quantity
            : i.PurchaseCost > 0m ? i.PurchaseCost : (decimal?)null);
    }

    // ---- Small steps ----

    private static void EnsureStocked(Item item)
    {
        if (!item.IsInventory || item.IsAssembly)
            throw new DomainException("scan.not_stocked", $"{item.Name} isn't a product you buy and keep in stock, so it isn't received here. It goes on the vendor's bill.");
    }

    private async Task<bool> AlreadyAddedAsync(Guid sessionId, Guid entryId, CancellationToken ct) =>
        await store.GetEntryAsync(entryId, ct) is { } entry
        && (entry.SessionId == sessionId ? true : throw new DomainException("scan.id_used", "That scan belongs to another delivery."));

    private async Task AddEntryAsync(ScanEntry entry, CancellationToken ct)
    {
        if (await store.CountEntriesAsync(entry.SessionId, ct) >= ScanEntry.MaxEntries)
            throw new DomainException("scan.too_many", string.Create(CultureInfo.CurrentCulture, $"One delivery takes up to {ScanEntry.MaxEntries:#,0} scans. Finish this one and start another."));
        store.Add(entry);
        await store.SaveChangesAsync(ct);
    }

    private async Task<ScanSession> SessionAsync(Guid id, CancellationToken ct) => await store.GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);

    private async Task<CapturedDocument> OpenSlipAsync(Guid id, CancellationToken ct)
    {
        var document = await documents.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(DocumentCaptureService.EntityType, id);
        if (document.Kind != DocumentKind.PackingSlip)
            throw new DomainException("document.wrong_kind", $"This is a {DocumentKinds.Label(document.Kind).ToLowerInvariant()}.");
        return document.Status == CapturedDocumentStatus.New ? document : throw new DomainException("document.done", "This document has already been dealt with.");
    }

    private async Task ChangeAsync(Guid id, Func<ScanSession, Task> change, CancellationToken ct)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var session = await SessionAsync(id, ct);
        var before = Snapshot(session);
        await change(session);
        store.Add(Audit(AuditAction.Updated, session, before));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
    }

    private AuditRecord Audit(AuditAction action, ScanSession session, string? before, object? scanned = null) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, session.Id, before, Snapshot(session, scanned));

    private static string Snapshot(ScanSession s, object? scanned = null) => JsonSerializer.Serialize(new
    {
        Purpose = s.Purpose.ToString(),
        Status = s.Status.ToString(),
        s.PurchaseOrderId,
        s.DocumentId,
        s.VendorId,
        s.WarehouseId,
        s.MadeOrderId,
        Scanned = scanned,
    });
}
