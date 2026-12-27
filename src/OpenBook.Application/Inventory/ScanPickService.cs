using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <summary>Where some of a product is to be taken from; <see cref="Lot"/> when it's kept in lots.</summary>
public sealed record PickPlace(string Name, string? Lot, decimal Quantity);

/// <summary>One product to pick for an order (a bundle's parts each on their own), in base units.</summary>
/// <param name="Left">What the order still has to deliver.</param>
/// <param name="InStock">How much of that the pick list gives it now; the rest is backordered.</param>
/// <param name="Places">Where to take it from, in the warehouse's place order; empty for products no stock is kept of.</param>
/// <param name="Lots">What was picked lot by lot, or serial by serial, for a product that goes by them.</param>
public sealed record PickProduct(Item Item, decimal Left, decimal InStock, decimal Picked, IReadOnlyList<PickPlace> Places, IReadOnlyList<ScannedLot> Lots)
{
    /// <summary>What to pick now: what's in stock for the order, or everything left once more than that has been picked.</summary>
    public decimal Wanted => Picked > InStock ? Left : InStock;

    public bool Done => Picked > 0m && Picked >= Wanted;

    public decimal Backordered => Math.Max(0m, Left - InStock);
}

/// <summary>An order being picked. No prices, whoever looks.</summary>
/// <param name="Lines">What's picked by the order's line numbers, in each line's unit, for its invoice.</param>
/// <param name="LeftOver">Picked, but not enough for a whole case or set of the line it's for, or no longer wanted.</param>
/// <param name="CanInvoice">The order is still open and approved.</param>
/// <param name="Numbers">The lots or serial numbers picked for the order's lines, by line number, for its invoice.</param>
/// <param name="Expired">Lots picked whose expiry date has passed.</param>
public sealed record PickView(
    ScanSession Session, SalesOrder Order, string CustomerName, IReadOnlyList<PickProduct> Products, IReadOnlyDictionary<int, decimal> Lines,
    IReadOnlyList<(Item Item, decimal Quantity)> LeftOver, int Entries, ScanEntry? Last, bool CanInvoice,
    IReadOnlyDictionary<int, string> Numbers, IReadOnlyList<ExpiringLot> Expired)
{
    public bool AnyPicked => Products.Any(p => p.Picked > 0m);

    /// <summary>Something in stock for the order hasn't been picked yet.</summary>
    public bool SomeUnpicked => Products.Any(p => p.Picked < p.InStock);
}

/// <summary>A session in a list.</summary>
public sealed record PickSummary(ScanSession Session, SalesOrder Order, string CustomerName);

/// <summary>
/// Picking a sales order by scanning (L25 I5). Each scan ticks off what <see cref="StockReservations.PickListAsync"/> says to
/// take, and what isn't on the order is refused. Scans collect in a <see cref="ScanSession"/> and change nothing: the
/// order's invoice, made by <see cref="SalesOrderService"/> with the picked quantities, is what takes the stock.
/// An order the person can't reach (their own customers only, L22) isn't found here either.
/// </summary>
public sealed class ScanPickService(
    IScanStore store, ScanSessions sessions, ISalesStore sales, SalesOrderService orders, StockReservations stock, IInventoryStore inventory, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    private static bool Handles(ScanPurpose purpose) => purpose == ScanPurpose.Pick;

    /// <summary>Orders being picked, newest first.</summary>
    public async Task<IReadOnlyList<PickSummary>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<PickSummary>();
        foreach (var session in (await store.ListActiveAsync(ct)).Where(s => Handles(s.Purpose)))
            if (session.SalesOrderId is { } orderId && await sales.GetSalesOrderAsync(orderId, ct) is { } order)
                list.Add(new PickSummary(session, order, await NameAsync(order, ct)));
        return list;
    }

    /// <summary>The order's pick going on, if any.</summary>
    public async Task<ScanSession?> GoingAsync(Guid orderId, CancellationToken ct = default) =>
        (await store.ListActiveAsync(ct)).FirstOrDefault(s => Handles(s.Purpose) && s.SalesOrderId == orderId);

    /// <summary>Orders with something in stock to pick, the oldest first, for choosing one.</summary>
    public async Task<IReadOnlyList<(OrderShipping Shipping, string CustomerName)>> OrdersToPickAsync(CancellationToken ct = default)
    {
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var list = new List<(OrderShipping, string)>();
        foreach (var order in await stock.ShippingAsync(ct: ct))
            if (order.Lines.Any(l => l.CanShip > 0m && Parts(l.Line, items).Count > 0))
                list.Add((order, await NameAsync(order.Order, ct)));
        return list;
    }

    /// <summary>Starts picking an order, or joins the picking of it already going on, so two people don't pick it twice.</summary>
    public async Task<ScanSession> StartAsync(Guid orderId, CancellationToken ct = default)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var order = await sales.GetSalesOrderAsync(orderId, ct) ?? throw new EntityNotFoundException(SalesOrderService.EntityType, orderId);
        EnsureOpen(order);
        if (await GoingAsync(orderId, ct) is { } going)
            return going;
        if ((await WantedAsync(order, ct)).Count == 0)
            throw new DomainException("scan.nothing_to_pick", $"Sales order {order.Number} has nothing left to pick.");
        var session = ScanSession.StartPicking(Guid.CreateVersion7(), order.Id, order.WarehouseId, user.Actor, clock.UtcNow);
        store.Add(session);
        store.Add(sessions.Audit(AuditAction.Created, session, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <param name="lastId">The entry to answer about: the scan just made.</param>
    public async Task<PickView?> GetAsync(Guid id, Guid? lastId = null, CancellationToken ct = default) =>
        await store.GetAsync(id, ct) is { SalesOrderId: { } orderId } session && Handles(session.Purpose) && await sales.GetSalesOrderAsync(orderId, ct) is { } order
            ? await ViewAsync(session, order, lastId, ct) : null;

    /// <summary>
    /// Ticks off a product. A code no product has, a product that isn't on the order and one more than it needs are refused
    /// and nothing is kept, since the goods go back on the shelf. When several products on the order have the code, they're
    /// returned to choose from.
    /// </summary>
    public async Task<IReadOnlyList<CodeMatch>> AddAsync(Guid sessionId, AddScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Quantity <= 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity above zero.");
        // In turn with invoicing, and with another phone picking the last one.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var (session, order) = await RequiredAsync(sessionId, ct);
        if (await sessions.AlreadyAddedAsync(sessionId, command.Id, ct))
            return [];
        session.EnsureScanning();
        EnsureOpen(order);
        if (PlaceCodes.Is(command.Code))
            throw new DomainException("scan.place_in_pick", "That's the label of a bin or warehouse, not of a product. Scan the products you take.");
        var reading = await sessions.ReadAsync(command, ct);
        var found = reading.Found;
        if (found.Count == 0 && reading.Label is not { Product: null })
            throw new DomainException("scan.code_unknown", $"No product has the barcode {reading.Code}, so it wasn't counted. Check that it's the right product.");
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var wanted = await WantedAsync(order, items, ct);
        // Of several products written with the same code, only those on the order can be meant.
        var here = found.Where(m => Parts(m.Item, 1m, items) is { Count: > 0 } p && p.Keys.All(wanted.ContainsKey)).ToList();
        if (here.Count == 0 && found.Count > 0)
            throw new DomainException("scan.not_on_order", $"{found[0].Item.Name} isn't on sales order {order.Number}, or none of it is left to pick. Put it back.");
        if (here.Count > 1)
            return here;
        var match = here.Count == 0 ? null : here[0];
        // A product only sold here as part of a set takes the oldest lots, as sets do, so nobody is asked for one.
        var asked = match is null || match.Item.Tracking == ItemTracking.None || order.Lines.Any(l => IsItem(l) && l.ItemId == match.Item.Id);
        var entry = await sessions.EntryAsync(session, asked ? command : command with { WithoutLot = true }, reading, match, lotOptional: !asked, ct);
        var entries = await store.ListEntriesAsync(sessionId, ct);
        var picked = Picked(entries, items);
        foreach (var (part, quantity) in Parts(match!.Item, entry.BaseQuantity, items))
        {
            var left = wanted[part] - picked.GetValueOrDefault(part);
            if (quantity <= left)
                continue;
            var name = items[part].Name;
            throw new DomainException("scan.enough_picked", left <= 0m
                ? $"All {Number(wanted[part])} of {name} on this order are picked. Put this one back."
                : $"That's {Number(quantity)} of {name}, and the order only needs {Number(left)} more. Scan single ones, or type the count.");
        }

        await EnsureLotHereAsync(order, match.Item, entry, entries, ct);
        await sessions.AddAsync(entry, ct);
        await turn.CommitAsync(ct);
        return [];
    }

    /// <summary>The invoice will take the lot picked, so the books have to have it in the order's warehouse: said now, while it's in someone's hand.</summary>
    private async Task EnsureLotHereAsync(SalesOrder order, Item item, ScanEntry entry, IReadOnlyList<ScanEntry> entries, CancellationToken ct)
    {
        if (!item.IsInventory || entry.NumberFor(item.Tracking) is not { } number)
            return;
        var held = (await inventory.ListMovementsAsync(item.Id, ct)).Where(m => m.WarehouseId == order.WarehouseId && ScanSessions.SameNumber(m.Lot, number)).Sum(m => m.Quantity);
        var all = entries.Where(e => e.ItemId == item.Id && ScanSessions.SameNumber(e.NumberFor(item.Tracking), number)).Sum(e => e.BaseQuantity) + entry.BaseQuantity;
        if (all > held)
            throw new DomainException("scan.lot_short", held <= 0m
                ? $"The books don't have {InventoryService.Describe(item.Tracking)} {number} of {item.Name} in this warehouse, so it can't be invoiced. Check the number, or take another."
                : $"The books have {Number(held)} of {InventoryService.Describe(item.Tracking)} {number} of {item.Name} in this warehouse, and this makes {Number(all)}. Take the rest from another.");
    }

    /// <summary>
    /// A count typed over what's been picked of a product, in base units. <paramref name="was"/> is what the person saw: only
    /// the difference is added, so scans made meanwhile on another phone still count.
    /// </summary>
    /// <param name="lot">The lot or serial number whose count it is, for a product that goes by them.</param>
    public async Task ChangeCountAsync(Guid sessionId, Guid entryId, Guid itemId, decimal was, decimal now, string? lot = null, CancellationToken ct = default)
    {
        if (now < 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity of zero or more.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var (session, order) = await RequiredAsync(sessionId, ct);
        if (now == was || await sessions.AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        session.EnsureScanning();
        EnsureOpen(order);
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var item = items.GetValueOrDefault(itemId) ?? throw new EntityNotFoundException("item", itemId);
        var left = (await WantedAsync(order, items, ct)).GetValueOrDefault(itemId);
        var entries = await store.ListEntriesAsync(sessionId, ct);
        var after = Picked(entries, items).GetValueOrDefault(itemId) + now - was;
        var ofLot = item.Tracking == ItemTracking.None ? after
            : entries.Where(e => e.ItemId == itemId && ScanSessions.SameNumber(e.NumberFor(item.Tracking), lot)).Sum(e => e.BaseQuantity) + now - was;
        if (after < 0m || ofLot < 0m)
            throw new DomainException("scan.below_zero", $"The count of {item.Name} has changed since. Look at it again, then correct it.");
        if (now > was && after > left)
            throw new DomainException("scan.enough_picked", $"The order only needs {Number(left)} of {item.Name}.");
        if (now > was && item.Tracking != ItemTracking.None && string.IsNullOrWhiteSpace(lot) && order.Lines.Any(l => IsItem(l) && l.ItemId == itemId))
            throw new ScanLotNeededException(new CodeMatch(item, null, 1m, item.Barcode ?? item.Name), item.Barcode ?? item.Name);
        var entry = sessions.Correction(session, entryId, item, null, 1m, was, now, lot);
        if (now > was)
            await EnsureLotHereAsync(order, item, entry, entries, ct);
        await sessions.AddAsync(entry, ct);
        await turn.CommitAsync(ct);
    }

    /// <summary>Done picking, for someone else to invoice.</summary>
    public Task MarkReadyAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, s => s.MarkReady(), ct);

    public Task GoOnAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, s => s.GoOn(), ct);

    public Task DropAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, s => s.Drop(user.Actor, clock.UtcNow), ct);

    /// <summary>
    /// Invoices the order and finishes its pick, both or neither. The quantities are the invoice form's, which started as what
    /// was picked and may have been corrected.
    /// </summary>
    /// <param name="seen">How many entries the pick had when the form was opened: more since then has to be looked at first.</param>
    public async Task<Invoice> InvoiceAsync(Guid sessionId, Guid orderId, int seen, InvoiceFromSourceCommand command, CancellationToken ct = default)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var (session, order) = await RequiredAsync(sessionId, ct);
        if (order.Id != orderId)
            throw new EntityNotFoundException(ScanSessions.EntityType, sessionId);
        session.EnsureActive();
        var view = await ViewAsync(session, order, null, ct);
        if (view.Entries != seen)
            throw new DomainException("scan.changed", "More has been picked since you opened this page. Check the quantities again, then create the invoice.");
        var invoice = await orders.InvoiceAsync(orderId, command, ct);
        var before = ScanSessions.Snapshot(session);
        session.FinishStock(invoice.Id, user.Actor, clock.UtcNow);
        store.Add(sessions.Audit(AuditAction.Updated, session, before, view.Products.Where(p => p.Picked != 0m).Select(p => new { ItemId = p.Item.Id, Scanned = p.Picked })));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return invoice;
    }

    // ---- What's been picked ----

    private async Task<PickView> ViewAsync(ScanSession session, SalesOrder order, Guid? lastId, CancellationToken ct)
    {
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var entries = await store.ListEntriesAsync(session.Id, ct);
        var picked = Picked(entries, items);
        // What was scanned of the product itself; as part of a set it has no number.
        var lots = entries.Where(e => e.ItemId is { } id && items.GetValueOrDefault(id) is { Tracking: not ItemTracking.None }).GroupBy(e => e.ItemId!.Value)
            .ToDictionary(g => g.Key, g => new Tallied(0m, [], default, default, [.. g.Select(e => (e, e.BaseQuantity))]).Lots(items[g.Key].Tracking));
        IReadOnlyList<ScannedLot> LotsOf(Guid id) => [.. lots.GetValueOrDefault(id, []).Where(l => l.Quantity != 0m)];
        var numbers = new Dictionary<int, string>();
        var products = new List<PickProduct>();
        var (lines, leftOver) = (new Dictionary<int, decimal>(), new List<(Item, decimal)>());
        var open = order.Status == SalesOrderStatus.Open && order.CanGoOut;
        if (session.IsActive && open)
        {
            var remaining = (await orders.ProgressAsync(order, ct)).Remaining;
            var wanted = Wanted(order, remaining, items);
            var list = await stock.PickListAsync([order.Id], ct);
            var places = list.Rows.GroupBy(r => r.Item.Id).ToDictionary(g => g.Key, g => g.GroupBy(r => (r.Place, r.Lot))
                .Select(p => new PickPlace(p.Key.Place, p.Key.Lot, p.Sum(r => r.Quantity))).ToList());
            // Products no stock is kept of are on no shelf the books know, and can always go.
            foreach (var (id, left) in wanted)
                products.Add(new PickProduct(items[id], left, items[id].IsInventory ? places.GetValueOrDefault(id)?.Sum(p => p.Quantity) ?? 0m : left, picked.GetValueOrDefault(id), places.GetValueOrDefault(id) ?? [], LotsOf(id)));
            (lines, var over) = Allocate(order, remaining, items, picked);
            foreach (var (lineNumber, text) in Numbers(order, lines, items, LotsOf))
                numbers[lineNumber] = text;
            leftOver.AddRange(over.Where(o => items.ContainsKey(o.Key)).Select(o => (items[o.Key], o.Value)));
            products.AddRange(picked.Where(p => p.Value != 0m && !wanted.ContainsKey(p.Key)).Select(p => new PickProduct(items[p.Key], 0m, 0m, p.Value, [], LotsOf(p.Key))));
        }
        else
        {
            products.AddRange(picked.Where(p => p.Value != 0m).Select(p => new PickProduct(items[p.Key], 0m, 0m, p.Value, [], LotsOf(p.Key))));
        }

        return new PickView(session, order, await NameAsync(order, ct),
            [.. products.OrderBy(p => p.Places.Count == 0).ThenBy(p => (p.Places.Count == 0 ? null : p.Places[0].Name), StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Item.Name, StringComparer.CurrentCultureIgnoreCase)],
            lines, leftOver, entries.Count, lastId is null ? null : entries.FirstOrDefault(e => e.Id == lastId), open, numbers,
            session.IsActive ? await ExpiredAsync(products, ct) : []);
    }

    /// <summary>
    /// The lots or serial numbers for each of the order's own lines, in the order they were picked, while they name all of what
    /// the line takes. Sets take the oldest, as always: there's no place on their line for a part's lots.
    /// </summary>
    private static Dictionary<int, string> Numbers(SalesOrder order, Dictionary<int, decimal> lines, Dictionary<Guid, Item> items, Func<Guid, IReadOnlyList<ScannedLot>> lotsOf)
    {
        var numbers = new Dictionary<int, string>();
        var free = new Dictionary<Guid, List<(string Lot, decimal Quantity)>>();
        foreach (var line in order.Lines.Where(l => IsItem(l) && lines.ContainsKey(l.LineNumber)).OrderBy(l => l.LineNumber))
        {
            if (items.GetValueOrDefault(line.ItemId!.Value) is not { IsInventory: true } item || item.Tracking == ItemTracking.None)
                continue;
            var left = free.TryGetValue(item.Id, out var some) ? some : [.. lotsOf(item.Id).Where(l => l.Number is not null).Select(l => (l.Number!, l.Quantity))];
            var units = lines[line.LineNumber] * line.UnitFactor;
            var (taken, rest) = LotText.Take(left, units);
            free[item.Id] = rest;
            if (taken.Sum(t => t.Quantity) == units)
                numbers[line.LineNumber] = LotText.FormatAll(taken, item.Tracking)!;
        }

        return numbers;
    }

    private async Task<IReadOnlyList<ExpiringLot>> ExpiredAsync(List<PickProduct> products, CancellationToken ct)
    {
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        var expired = new List<ExpiringLot>();
        foreach (var product in products.Where(p => p.Item.Tracking == ItemTracking.Lot && p.Lots.Count > 0))
        {
            var details = await inventory.ListLotDetailsAsync(product.Item.Id, ct);
            foreach (var lot in product.Lots)
                if ((details.FirstOrDefault(d => ScanSessions.SameNumber(d.Lot, lot.Number))?.ExpiresOn ?? lot.ExpiresOn) is { } on && on < today)
                    expired.Add(new ExpiringLot(product.Item, lot.Number!, on, lot.Quantity));
        }

        return expired;
    }

    /// <summary>
    /// Shares what was picked between the order's lines, cases and sets first, each up to what's left of it and whole when
    /// it was ordered whole. Services go along with the first goods, as they do when an order ships what's in stock; the
    /// vendor's own shipments (drop-ship lines) don't.
    /// </summary>
    private static (Dictionary<int, decimal> Lines, Dictionary<Guid, decimal> LeftOver) Allocate(
        SalesOrder order, IReadOnlyDictionary<int, decimal> remaining, Dictionary<Guid, Item> items, IReadOnlyDictionary<Guid, decimal> picked)
    {
        var free = picked.Where(p => p.Value > 0m).ToDictionary(p => p.Key, p => p.Value);
        var lines = new Dictionary<int, decimal>();
        var services = new List<SalesLine>();
        foreach (var line in order.Lines.Where(IsItem).OrderByDescending(l => items.GetValueOrDefault(l.ItemId!.Value) is { IsBundle: true }).ThenByDescending(l => l.UnitFactor).ThenBy(l => l.LineNumber))
        {
            if (remaining.GetValueOrDefault(line.LineNumber) is not (> 0m and var left))
                continue;
            var parts = Parts(line, items);
            if (parts.Count == 0)
            {
                services.Add(line);
                continue;
            }

            var take = left;
            foreach (var (part, per) in parts)
                take = Math.Min(take, Math.Floor(free.GetValueOrDefault(part) / per * 10000m) / 10000m);
            if ((items[line.ItemId!.Value].IsBundle || line.UnitFactor != 1m) && left == Math.Floor(left))
                take = Math.Floor(take);
            if (take <= 0m)
                continue;
            lines[line.LineNumber] = take;
            foreach (var (part, per) in parts)
                free[part] -= take * per;
        }

        if (lines.Count > 0)
            foreach (var line in services)
                lines[line.LineNumber] = remaining[line.LineNumber];
        return (lines, free.Where(f => f.Value > 0m).ToDictionary(f => f.Key, f => f.Value));
    }

    private static bool IsItem(SalesLine line) => line.Kind == SalesLineKind.Item && line.ItemId is not null && !line.DropShip;

    private async Task<Dictionary<Guid, decimal>> WantedAsync(SalesOrder order, CancellationToken ct) =>
        await WantedAsync(order, (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id), ct);

    private async Task<Dictionary<Guid, decimal>> WantedAsync(SalesOrder order, Dictionary<Guid, Item> items, CancellationToken ct) =>
        Wanted(order, (await orders.ProgressAsync(order, ct)).Remaining, items);

    /// <summary>Goods the order still has to deliver, in base units, a bundle as its parts.</summary>
    private static Dictionary<Guid, decimal> Wanted(SalesOrder order, IReadOnlyDictionary<int, decimal> remaining, Dictionary<Guid, Item> items)
    {
        var wanted = new Dictionary<Guid, decimal>();
        foreach (var line in order.Lines.Where(IsItem))
            if (remaining.GetValueOrDefault(line.LineNumber) is > 0m and var left)
                foreach (var (part, per) in Parts(line, items))
                    wanted[part] = wanted.GetValueOrDefault(part) + left * per;
        return wanted;
    }

    private static Dictionary<Guid, decimal> Picked(IReadOnlyList<ScanEntry> entries, Dictionary<Guid, Item> items)
    {
        var picked = new Dictionary<Guid, decimal>();
        foreach (var entry in entries)
            if (entry.ItemId is { } id && items.TryGetValue(id, out var item))
                AddParts(picked, item, entry.BaseQuantity, items);
        return picked;
    }

    private static Dictionary<Guid, decimal> Parts(SalesLine line, Dictionary<Guid, Item> items) =>
        items.TryGetValue(line.ItemId!.Value, out var item) ? Parts(item, line.UnitFactor, items) : [];

    private static Dictionary<Guid, decimal> Parts(Item item, decimal quantity, Dictionary<Guid, Item> items)
    {
        var parts = new Dictionary<Guid, decimal>();
        AddParts(parts, item, quantity, items);
        return parts;
    }

    // Everything a person takes off a shelf: a bundle's parts, and products no stock is kept of too, but no services.
    private static void AddParts(Dictionary<Guid, decimal> into, Item item, decimal quantity, Dictionary<Guid, Item> items)
    {
        if (item.IsBundle)
        {
            foreach (var c in item.Components)
                if (items.TryGetValue(c.ComponentItemId, out var part))
                    AddParts(into, part, quantity * c.Quantity, items);
        }
        else if (item.Type != ItemType.Service)
            into[item.Id] = into.GetValueOrDefault(item.Id) + quantity;
    }

    // ---- Small steps ----

    private async Task<string> NameAsync(SalesOrder order, CancellationToken ct) => (await sales.GetCustomerAsync(order.CustomerId, ct))?.DisplayName ?? "";

    private async Task<(ScanSession Session, SalesOrder Order)> RequiredAsync(Guid id, CancellationToken ct)
    {
        var session = await sessions.RequiredAsync(id, Handles, ct);
        return session.SalesOrderId is { } orderId && await sales.GetSalesOrderAsync(orderId, ct) is { } order
            ? (session, order) : throw new EntityNotFoundException(ScanSessions.EntityType, id);
    }

    private Task ChangeAsync(Guid id, Action<ScanSession> change, CancellationToken ct) => sessions.ChangeAsync(id, Handles, async session =>
    {
        await RequiredAsync(id, ct);
        change(session);
    }, ct);

    private static void EnsureOpen(SalesOrder order)
    {
        if (order.Status != SalesOrderStatus.Open)
            throw new DomainException("salesorder.not_open", $"Sales order {order.Number} is {order.Status.ToString().ToLowerInvariant()}.");
        order.EnsureCanGoOut();
    }

    private static string Number(decimal quantity) => quantity.ToString("#,0.####", System.Globalization.CultureInfo.CurrentCulture);
}
