using System.Globalization;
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
/// <param name="Lot">The lot or serial number, typed or scanned when the code doesn't say it.</param>
/// <param name="WithoutLot">The person doesn't have the number: a delivery takes the goods anyway, to be numbered later.</param>
/// <param name="At">When it was scanned, if that was earlier: without a connection.</param>
public sealed record AddScanCommand(
    Guid Id, string Code, decimal Quantity = 1m, Guid? ItemId = null, string? Unit = null, string? Lot = null, bool WithoutLot = false, DateTimeOffset? At = null);

/// <summary>What's to be done with goods the order doesn't cover: kept on a new order, or left out (they're going back).</summary>
/// <param name="Cost">What one <see cref="ScannedRow.CountUnit"/> costs, for an item we've no cost for.</param>
public sealed record ExtraChoice(Guid ItemId, bool? Keep, decimal? Cost = null);

/// <param name="Seen">How many entries the session had when the person checked it: more since then has to be looked at first.</param>
/// <param name="Lots">By product, the lots or serial numbers received as the person checked them ("A-1 x 3; B-2 x 2"), in base units; blank leaves
/// them for the bill. A product not here takes what was scanned.</param>
public sealed record FinishReceivingCommand(DateOnly Date, int Seen, IReadOnlyList<ExtraChoice> Extras, IReadOnlyDictionary<Guid, string?>? Lots = null);

/// <summary>One product of a delivery: what's expected and what's been scanned, in base units.</summary>
/// <param name="Unit">The unit it's ordered in (null: single ones, or several lines in different units); <paramref name="Factor"/> is its size.</param>
/// <param name="Expected">Still to come on the order; 0 when it isn't on it, or there's no order.</param>
/// <param name="OnSlip">What the packing slip says came, when there's one.</param>
/// <param name="Extra">Scanned units the order doesn't take: more than ordered, not on it, or not an exact part of the unit ordered.</param>
/// <param name="KnownCost">What a base unit costs by the order, the last bill, or the item; null when nothing says.</param>
/// <param name="Lots">What was scanned lot by lot, or serial by serial, for a product that goes by them.</param>
public sealed record ScannedRow(
    Item Item, string? Unit, decimal Factor, bool OnOrder, decimal Expected, decimal? OnSlip, decimal Scanned, decimal Extra, decimal? KnownCost, IReadOnlyList<ScannedLot> Lots)
{
    /// <summary>Scanned without the lot or serial number it goes by.</summary>
    public decimal WithoutLot => Lots.Where(l => l.Number is null).Sum(l => l.Quantity);

    /// <summary>The numbers scanned, as a person can check and correct them.</summary>
    public string? LotText => Domain.Inventory.LotText.FormatAll(Lots.Where(l => l.Number is not null && l.Quantity > 0m).Select(l => (l.Number!, l.Quantity)), Item.Tracking);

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
/// <param name="Tracked">Products here that go by lot or serial number. Without the numbers they come into stock with the bill either way.</param>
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
    IScanStore store, ScanSessions entries, IPurchasesStore purchases, IDocumentStore documents, ISalesStore sales, ItemService items, PurchaseOrderService orders, DocumentConversionService conversions,
    WarehouseService warehouses, InventoryService inventory, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string EntityType = ScanSessions.EntityType;

    private static bool Handles(ScanPurpose purpose) => purpose == ScanPurpose.Receive;

    /// <summary>Deliveries being scanned or waiting to be checked, newest first.</summary>
    public async Task<IReadOnlyList<ReceivingSummary>> ListAsync(CancellationToken ct = default)
    {
        var sessions = (await store.ListActiveAsync(ct)).Where(s => Handles(s.Purpose)).ToList();
        if (sessions.Count == 0)
            return [];
        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
        var list = new List<ReceivingSummary>();
        foreach (var session in sessions)
        {
            var order = session.PurchaseOrderId is { } orderId ? await purchases.GetPurchaseOrderAsync(orderId, ct) : null;
            list.Add(new ReceivingSummary(session, vendors.GetValueOrDefault(VendorOf(session), ""), order?.Number, await store.CountEntriesAsync(session.Id, ct)));
        }

        return list;
    }

    /// <summary>Those waiting for someone to check and finish them (the home page), without reading what's in them.</summary>
    public async Task<IReadOnlyList<ScanSession>> ListReadyAsync(CancellationToken ct = default) =>
        (await store.ListActiveAsync(ct)).Where(s => Handles(s.Purpose) && s.Status == ScanSessionStatus.Ready).ToList();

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
                    var before = ScanSessions.Snapshot(going);
                    going.WithSlip(slip);
                    store.Add(entries.Audit(AuditAction.Updated, going, before));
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
        store.Add(entries.Audit(AuditAction.Created, session, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <param name="lastId">The entry to answer about: the scan just made.</param>
    public async Task<ReceivingView?> GetAsync(Guid id, Guid? lastId = null, CancellationToken ct = default) =>
        await store.GetAsync(id, ct) is { } session && Handles(session.Purpose) ? await ViewAsync(session, lastId, ct) : null;

    /// <summary>
    /// Adds a scan. A code no product has is kept as it is, for someone to settle. When several products have it, nothing is
    /// added and they're returned to choose from; when the product goes by lot or serial number and neither the label nor
    /// the person says which, <see cref="ScanLotNeededException"/>.
    /// </summary>
    public async Task<IReadOnlyList<CodeMatch>> AddAsync(Guid sessionId, AddScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Quantity <= 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity above zero.");
        // In turn with finishing the session, so nothing is added to one that's just been received.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await entries.AlreadyAddedAsync(sessionId, command.Id, ct))
            return [];
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();

        if (PlaceCodes.Is(command.Code))
            throw new DomainException("scan.place_in_delivery", "That's the label of a bin or warehouse, not of a product. Scan the goods that arrived.");
        var reading = await entries.ReadAsync(command, ct);
        if (reading.Found.Count > 1)
            return reading.Found;
        var match = reading.Found.Count == 1 ? reading.Found[0] : null;
        if (match is not null)
            EnsureStocked(match.Item);
        await entries.AddAsync(await entries.EntryAsync(session, command, reading, match, lotOptional: true, ct), ct);
        await turn.CommitAsync(ct);
        return [];
    }

    /// <summary>
    /// A count typed over what's been scanned of a product. <paramref name="was"/> is what the person saw: only the
    /// difference is added, so scans made meanwhile on another phone still count.
    /// </summary>
    /// <param name="lot">The lot or serial number whose count it is; null for what was scanned without one.</param>
    public async Task ChangeCountAsync(Guid sessionId, Guid entryId, Guid itemId, string? unit, decimal was, decimal now, string? lot = null, CancellationToken ct = default)
    {
        if (now < 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity of zero or more.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (now == was || await entries.AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        var item = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
        EnsureStocked(item);
        var (name, factor) = item.UnitFor(unit);
        var row = (await ViewAsync(session, null, ct)).RowOf(itemId);
        var scanned = item.Tracking == ItemTracking.None ? row?.Scanned ?? 0m : (row?.Lots ?? []).Where(l => ScanSessions.SameNumber(l.Number, lot)).Sum(l => l.Quantity);
        if (scanned + (now - was) * factor < 0m)
            throw new DomainException("scan.below_zero", $"The count of {item.Name} has changed since. Look at it again, then correct it.");
        await entries.AddAsync(entries.Correction(session, entryId, item, name, factor, was, now, lot), ct);
        await turn.CommitAsync(ct);
    }

    /// <summary>Takes a code no product has off the session: goods that were scanned by mistake or are going back.</summary>
    public async Task RemoveUnknownAsync(Guid sessionId, Guid entryId, string code, CancellationToken ct = default)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await entries.AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        await entries.RemoveUnknownAsync(session, entryId, code, (await ViewAsync(session, null, ct)).Unknown, ct);
        await turn.CommitAsync(ct);
    }

    public Task MarkReadyAsync(Guid id, CancellationToken ct = default) => entries.ChangeAsync(id, Handles, async session =>
    {
        if (await store.CountEntriesAsync(id, ct) == 0)
            throw new DomainException("scan.empty", "Nothing has been scanned yet.");
        session.MarkReady();
    }, ct);

    public Task GoOnAsync(Guid id, CancellationToken ct = default) => entries.ChangeAsync(id, Handles, session =>
    {
        session.GoOn();
        return Task.CompletedTask;
    }, ct);

    public Task DropAsync(Guid id, CancellationToken ct = default) => entries.ChangeAsync(id, Handles, session =>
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

        // Lots go to the order's lines first, then to the new order's, in the order they were scanned.
        var numbers = new Dictionary<Guid, List<(string Lot, decimal Quantity)>>();
        foreach (var row in view.Rows.Where(r => r.Item.Tracking != ItemTracking.None))
        {
            var kept = view.Lines.Join(view.Order?.Lines ?? [], l => l.LineNumber, o => o.LineNumber, (l, o) => (o.ItemId, Units: l.Quantity * o.UnitFactor)).Where(l => l.ItemId == row.Item.Id).Sum(l => l.Units)
                + (drafts.Exists(d => d.ItemId == row.Item.Id) ? row.Extra : 0m);
            if (kept > 0m)
                numbers[row.Item.Id] = [.. LotsReceived(row, kept, command.Lots)];
        }

        string? LotsFor(Guid? itemId, decimal units, ItemTracking tracking)
        {
            if (itemId is not { } id || !numbers.TryGetValue(id, out var left) || left.Count == 0)
                return null;
            (var taken, numbers[id]) = LotText.Take(left, units);
            return LotText.FormatAll(taken, tracking);
        }

        var tracking = view.Rows.ToDictionary(r => r.Item.Id, r => r.Item.Tracking);
        List<ReceiveLine> WithLots(PurchaseOrder on, IEnumerable<ReceiveLine> lines) => [.. lines.Select(l =>
        {
            var line = on.Lines.First(o => o.LineNumber == l.LineNumber);
            return l with { Lots = LotsFor(line.ItemId, l.Quantity * line.UnitFactor, line.ItemId is { } itemId ? tracking.GetValueOrDefault(itemId) : ItemTracking.None) };
        })];

        var note = view.Slip?.Number is { } number ? $"Scanned, packing slip {number}" : "Scanned";
        if (view.Order is { } order && view.Lines.Count > 0)
            await orders.ReceiveAsync(order.Id, new ReceiveGoodsCommand(command.Date, WithLots(order, view.Lines), note, LotsWithBill: true), ct);
        PurchaseOrder? made = null;
        if (drafts.Count > 0)
        {
            made = await orders.CreateFromScanAsync(new SavePurchaseOrderCommand(VendorOf(session), command.Date, drafts,
                WarehouseId: view.Order is { } from ? from.WarehouseId : session.WarehouseId, LocationId: view.Order?.LocationId), ct);
            await orders.ReceiveAsync(made.Id, new ReceiveGoodsCommand(command.Date, WithLots(made, made.Lines.OrderBy(l => l.LineNumber).Select(l => new ReceiveLine(l.LineNumber, l.Quantity))), note, LotsWithBill: true), ct);
        }

        foreach (var row in view.Rows.Where(r => r.Item.Tracking == ItemTracking.Lot && numbers.ContainsKey(r.Item.Id)))
            await inventory.LearnExpiriesAsync(row.Item, row.Lots, ct);

        if (session.DocumentId is { } slipId)
            await conversions.FinishScannedAsync(slipId, view.Lines.Count > 0 ? view.Order!.Id : made!.Id, ct);

        var before = ScanSessions.Snapshot(session);
        session.Finish(made?.Id, user.Actor, clock.UtcNow);
        store.Add(entries.Audit(AuditAction.Updated, session, before, view.Rows.Where(r => r.Scanned != 0m).Select(r => new { ItemId = r.Item.Id, r.Scanned })));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <summary>The lots or serial numbers of what's received of a product, adding up to <paramref name="kept"/>; none when they're left for the bill.</summary>
    private static IReadOnlyList<(string Lot, decimal Quantity)> LotsReceived(ScannedRow row, decimal kept, IReadOnlyDictionary<Guid, string?>? typed)
    {
        if (typed?.TryGetValue(row.Item.Id, out var text) == true)
            return LotText.Parse(text, row.Item.Tracking, kept, row.Item.Name);
        var named = row.Lots.Where(l => l.Number is not null && l.Quantity > 0m).Select(l => (l.Number!, l.Quantity)).ToList();
        return named.Count == 0 || named.Sum(l => l.Quantity) == kept ? named
            : throw new DomainException("scan.lots_left", $"{row.Item.Name}: the numbers scanned are for {named.Sum(l => l.Quantity):0.####} of the {kept:0.####} received. Say which they are, or leave them all for the bill.");
    }

    /// <summary>Clears sessions dropped more than <see cref="ScanSession.DroppedKept"/> ago (the hourly job).</summary>
    public Task<int> RemoveDroppedAsync(CancellationToken ct = default) => store.RemoveDroppedAsync(clock.UtcNow - ScanSession.DroppedKept, ct);

    // ---- What's been scanned against what's expected ----

    private async Task<ReceivingView> ViewAsync(ScanSession session, Guid? lastId, CancellationToken ct)
    {
        var vendor = await purchases.GetVendorAsync(VendorOf(session), ct) ?? throw new EntityNotFoundException("vendor", VendorOf(session));
        var order = session.PurchaseOrderId is { } orderId ? await purchases.GetPurchaseOrderAsync(orderId, ct) : null;
        var made = session.MadeOrderId is { } madeId ? await purchases.GetPurchaseOrderAsync(madeId, ct) : null;
        var slip = session.DocumentId is { } documentId ? await documents.GetDocumentAsync(documentId, ct) : null;
        var scans = await store.ListEntriesAsync(session.Id, ct);

        var (counted, unknown) = await entries.TallyAsync(scans, i => i.IsInventory && !i.IsAssembly, ct);
        var orderLines = (order?.Lines ?? []).Where(l => l.IsItem).ToList();
        var ids = counted.Keys.Union(orderLines.Select(l => l.ItemId!.Value)).ToList();
        var products = await sales.GetItemsAsync(ids, ct);
        var onSlip = slip is null ? null : slip.Lines.Where(l => l.ItemId is not null && l.Quantity is > 0m).GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        var received = order?.Received ?? new Dictionary<int, decimal>();
        var receive = new List<ReceiveLine>();
        var rows = new List<ScannedRow>();
        var costs = await KnownCostsAsync(vendor.Id, products, orderLines, ct);
        foreach (var id in ids)
        {
            if (!products.TryGetValue(id, out var item))
                continue;
            var lines = orderLines.Where(l => l.ItemId == id).Select(l => (Line: l, Left: Math.Max(0m, l.Quantity - received.GetValueOrDefault(l.LineNumber)))).ToList();
            var scanned = counted.GetValueOrDefault(id)?.Quantity ?? 0m;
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
                : counted.GetValueOrDefault(id)?.Units is { Count: 1 } only ? only.First() : (null, 1m);
            // Typed counts name the unit, so it has to be one the item still has, at the size it was ordered in.
            if (unit is not null && !item.Units.Any(u => u.Factor == factor && string.Equals(u.Name, unit, StringComparison.OrdinalIgnoreCase)))
                (unit, factor) = (null, 1m);
            var slipFactor = lines.Count > 0 ? lines[0].Line.UnitFactor : 1m;
            rows.Add(new ScannedRow(item, unit, factor, lines.Count > 0, lines.Sum(l => l.Left * l.Line.UnitFactor),
                // A slip's line that names its unit is in that; any other counts as the order does.
                onSlip is null ? null : onSlip.GetValueOrDefault(id, []).Sum(l => l.Quantity!.Value * (l.Unit is not null && DocumentUnits.Find(item, l.Unit) is { } u ? u.Factor : slipFactor)), scanned, left, costs.GetValueOrDefault(id),
                counted.GetValueOrDefault(id)?.Lots(item.Tracking) ?? []));
        }

        var last = lastId is null ? null : scans.FirstOrDefault(e => e.Id == lastId);
        return new ReceivingView(session, order, made, vendor, slip, rows.Where(r => r.OnOrder || r.Scanned != 0m).ToList(), unknown, receive, scans.Count, last,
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

    private Task<ScanSession> SessionAsync(Guid id, CancellationToken ct) => entries.RequiredAsync(id, Handles, ct);

    /// <summary>A delivery always has one.</summary>
    private static Guid VendorOf(ScanSession session) => session.VendorId!.Value;

    private async Task<CapturedDocument> OpenSlipAsync(Guid id, CancellationToken ct)
    {
        var document = await documents.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(DocumentCaptureService.EntityType, id);
        if (document.Kind != DocumentKind.PackingSlip)
            throw new DomainException("document.wrong_kind", $"This is a {DocumentKinds.Label(document.Kind).ToLowerInvariant()}.");
        return document.Status == CapturedDocumentStatus.New ? document : throw new DomainException("document.done", "This document has already been dealt with.");
    }
}
