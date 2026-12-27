using OpenBook.Application.Companies;
using OpenBook.Application.Sales;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <summary>One warehouse's stock of each tracked item beside what open sales orders still have to deliver from it.</summary>
/// <param name="WarehouseId">The warehouse as documents store it: null for the default one.</param>
public sealed record StockHold(Guid? WarehouseId, IReadOnlyDictionary<Guid, decimal> OnHand, IReadOnlyDictionary<Guid, decimal> Promised)
{
    /// <summary>On hand less what's promised: what a sale can take without using another order's stock.</summary>
    public decimal Free(Guid itemId) => OnHand.GetValueOrDefault(itemId) - Promised.GetValueOrDefault(itemId);
}

/// <summary>An item a document wants more of than is free (<see cref="StockHold.Free"/>).</summary>
public sealed record StockShortage(Item Item, decimal Wanted, decimal OnHand, decimal Promised)
{
    public decimal Free => OnHand - Promised;
}

/// <summary>How far an open order's stock lets it ship now.</summary>
public enum ShipStatus
{
    /// <summary>Everything still to deliver is in stock for it.</summary>
    Ready,

    /// <summary>Some of it is; the rest is backordered.</summary>
    Part,

    /// <summary>Nothing it still needs is in stock for it.</summary>
    Waiting,
}

/// <summary>One item line of an open order: what's left to deliver and how much of that the stock covers now.</summary>
public sealed record ShipLine(SalesLine Line, decimal Left, decimal CanShip)
{
    public decimal Backordered => Left - CanShip;
}

/// <summary>An open order with what each of its item lines can ship now (<see cref="StockReservations.ShippingAsync"/>).</summary>
public sealed record OrderShipping(SalesOrder Order, IReadOnlyList<ShipLine> Lines)
{
    public ShipStatus Status =>
        Lines.All(l => l.Backordered <= 0m) ? ShipStatus.Ready
        : Lines.Any(l => l.CanShip > 0m) ? ShipStatus.Part
        : ShipStatus.Waiting;

    /// <summary>The quantities to invoice to ship what's in stock, by the order's line numbers.</summary>
    public IReadOnlyList<InvoiceSourceLine> ReadyLines => [.. Lines.Where(l => l.CanShip > 0m).Select(l => new InvoiceSourceLine(l.Line.LineNumber, l.CanShip))];
}

/// <summary>One thing to take off a shelf for an order: a tracked item (a bundle line's part) from a place, in a lot.</summary>
/// <param name="Place">The warehouse and bin as people read it ("Main · A-1").</param>
public sealed record PickRow(SalesOrder Order, SalesLine Line, Item Item, string Place, string? Lot, decimal Quantity);

/// <summary>The orders on a pick list and what to take for them, in order (<see cref="StockReservations.PickListAsync"/>).</summary>
public sealed record PickList(IReadOnlyList<OrderShipping> Orders, IReadOnlyList<PickRow> Rows);

/// <summary>
/// Stock held for open sales orders (<see cref="Domain.Companies.Company.ReservesStockForOrders"/>): what each open order
/// still has to deliver (its lines less what's been invoiced; bundles as their components) is promised to it. Worked out
/// from the orders each time, never stored, so invoicing, cancelling or closing an order frees its stock with nothing to
/// undo. Only warns: sales still take what they take.
/// </summary>
public sealed class StockReservations(ISalesStore sales, SalesOrderService orders, InventoryService inventory, ICompanyStore companies, WarehouseService warehouses)
{
    /// <summary>
    /// Units still to deliver on open sales orders, by tracked item: in every warehouse when <paramref name="allWarehouses"/>,
    /// else only orders for <paramref name="warehouseId"/> (null = the default); without <paramref name="exceptOrderId"/>'s.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, decimal>> PromisedAsync(
        Guid? warehouseId, bool allWarehouses, Guid? exceptOrderId = null, CancellationToken ct = default)
    {
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var promised = new Dictionary<Guid, decimal>();
        foreach (var order in (await sales.ListOpenSalesOrdersAsync(ct)).Where(o => o.Id != exceptOrderId && (allWarehouses || o.WarehouseId == warehouseId)))
        {
            var progress = await orders.ProgressAsync(order, ct);
            // Drop-shipped lines (L17 W4) come from the vendor, not from stock.
            foreach (var line in order.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null && !l.DropShip))
                if (progress.Remaining.GetValueOrDefault(line.LineNumber) is > 0m and var left)
                    Add(promised, items, line.ItemId!.Value, left * line.UnitFactor);
        }

        return promised;
    }

    /// <summary>
    /// The warehouse's stock and what's promised from it, for warning a document that would use held stock; null when
    /// the company doesn't hold stock for orders. <paramref name="exceptOrderId"/> is the order being invoiced or
    /// changed, whose own stock is its to take.
    /// </summary>
    public async Task<StockHold?> HoldAsync(Guid? warehouseId, Guid? exceptOrderId = null, CancellationToken ct = default)
    {
        if ((await companies.GetCompanyAsync(ct))?.ReservesStockForOrders != true)
            return null;
        var key = warehouseId == Guid.Empty ? null : warehouseId;
        var onHand = (await inventory.StockByPlaceAsync(null, null, ct)).Where(s => s.Place.WarehouseId == key)
            .GroupBy(s => s.Item.Id).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        return new StockHold(key, onHand, await PromisedAsync(key, allWarehouses: false, exceptOrderId, ct));
    }

    /// <summary>
    /// The tracked items <paramref name="lines"/> want more of than is free, by name. Bundles count as their components;
    /// services, non-inventory items and unknown ids are ignored.
    /// </summary>
    public static IReadOnlyList<StockShortage> Shortages(
        IEnumerable<(Guid ItemId, decimal Quantity)> lines, IReadOnlyDictionary<Guid, Item> items, StockHold? hold)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(items);
        if (hold is null)
            return [];
        var wanted = new Dictionary<Guid, decimal>();
        foreach (var (itemId, quantity) in lines)
            Add(wanted, items, itemId, quantity);
        return wanted
            .Where(w => w.Value > 0m && w.Value > hold.Free(w.Key))
            .Select(w => new StockShortage(items[w.Key], w.Value, hold.OnHand.GetValueOrDefault(w.Key), hold.Promised.GetValueOrDefault(w.Key)))
            .OrderBy(s => s.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Every open order with something left to deliver, oldest first, with what each item line can ship now: each
    /// warehouse's stock goes to its orders in order date (then number) order, so an older order is filled before a
    /// newer one and what's short is backordered. A bundle line ships as many whole sets' worth as all its parts allow;
    /// services and non-inventory items always can. Works whatever <see cref="Domain.Companies.Company.ReservesStockForOrders"/> says.
    /// </summary>
    /// <param name="onlyFor">Only what this order's answer rests on: it and the older orders that share its stock.</param>
    public async Task<IReadOnlyList<OrderShipping>> ShippingAsync(Guid? onlyFor = null, CancellationToken ct = default)
    {
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var free = (await inventory.StockByPlaceAsync(null, null, ct))
            .GroupBy(s => (s.Item.Id, s.Place.WarehouseId)).ToDictionary(g => g.Key, g => Math.Max(0m, g.Sum(s => s.Quantity)));
        var result = new List<OrderShipping>();
        // An order waiting for a discount approval (L22 S6) can't be invoiced, so it isn't shipped or picked, nor served stock first.
        var open = (await sales.ListOpenSalesOrdersAsync(ct)).Where(o => o.CanGoOut).OrderBy(o => o.Date).ThenBy(o => o.Number, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var order in onlyFor is { } one ? Before(one, open, items) : open)
        {
            var progress = await orders.ProgressAsync(order, ct);
            var lines = new List<ShipLine>();
            foreach (var line in order.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null).OrderBy(l => l.LineNumber))
            {
                if (progress.Remaining.GetValueOrDefault(line.LineNumber) is not (> 0m and var left))
                    continue;
                // The vendor ships a drop-ship line (L17 W4): never waiting for stock of ours, never picked.
                if (line.DropShip)
                {
                    lines.Add(new ShipLine(line, left, left));
                    continue;
                }

                // Base units of each tracked part in one of the line's unit (a case of 12, a set's parts).
                var parts = new Dictionary<Guid, decimal>();
                Add(parts, items, line.ItemId!.Value, line.UnitFactor);
                var canShip = left;
                foreach (var (part, per) in parts.Where(p => p.Value > 0m))
                    canShip = Math.Min(canShip, Math.Floor(free.GetValueOrDefault((part, order.WarehouseId)) / per * 10000m) / 10000m);
                // Sets (and cases) ordered in whole numbers ship whole.
                if ((items.GetValueOrDefault(line.ItemId!.Value) is { IsBundle: true } || line.UnitFactor != 1m) && left == Math.Floor(left))
                    canShip = Math.Floor(canShip);
                foreach (var (part, per) in parts)
                    free[(part, order.WarehouseId)] = free.GetValueOrDefault((part, order.WarehouseId)) - canShip * per;
                lines.Add(new ShipLine(line, left, canShip));
            }

            if (lines.Count > 0)
                result.Add(new OrderShipping(order, lines));
        }

        return result;
    }

    /// <summary>
    /// The order and the older ones that can change what's left for it, oldest first: those taking the same stock, and those
    /// taking stock that decides how much of it they take (a bundle short of one part leaves the others).
    /// </summary>
    private static List<SalesOrder> Before(Guid orderId, List<SalesOrder> open, IReadOnlyDictionary<Guid, Item> items)
    {
        var at = open.FindIndex(o => o.Id == orderId);
        if (at < 0)
            return [];
        var chosen = new List<SalesOrder>();
        var taken = new HashSet<Guid>();
        for (var i = at; i >= 0; i--)
        {
            if (open[i].WarehouseId != open[at].WarehouseId)
                continue;
            var parts = new Dictionary<Guid, decimal>();
            foreach (var line in open[i].Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null && !l.DropShip))
                Add(parts, items, line.ItemId!.Value, line.UnitFactor);
            if (i != at && !parts.Keys.Any(taken.Contains))
                continue;
            taken.UnionWith(parts.Keys);
            chosen.Insert(0, open[i]);
        }

        return chosen;
    }

    /// <summary>
    /// What to pick for <paramref name="orderIds"/> (every open order that can ship something when empty), oldest order
    /// first: each line's quantity that can ship now (<see cref="ShippingAsync"/>), its tracked items (a bundle's parts)
    /// taken from the order's warehouse bin by bin in name order, oldest lot first, as a sale takes them. Orders
    /// share the shelves, so an earlier order's picks leave less for a later one's.
    /// </summary>
    public async Task<PickList> PickListAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orderIds);
        var orders = (await ShippingAsync(orderIds.Count == 1 ? orderIds.First() : null, ct))
            .Where(o => orderIds.Count == 0 ? o.Status != ShipStatus.Waiting : orderIds.Contains(o.Order.Id)).ToList();
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var name = await warehouses.NamerAsync(ct);
        var shelves = (await inventory.StockByPlaceAsync(null, null, ct)).Where(s => s.Quantity > 0m)
            .GroupBy(s => (s.Item.Id, s.Place.WarehouseId))
            .ToDictionary(g => g.Key, g => g.OrderBy(s => name(s.Place), StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Received).ThenBy(s => s.Lot)
                .Select(s => new Shelf(s.Place, s.Lot, s.Quantity)).ToList());
        var rows = new List<PickRow>();
        foreach (var order in orders)
        {
            foreach (var line in order.Lines.Where(l => l.CanShip > 0m && !l.Line.DropShip))
            {
                var parts = new Dictionary<Guid, decimal>();
                Add(parts, items, line.Line.ItemId!.Value, line.CanShip * line.Line.UnitFactor);
                foreach (var (part, wanted) in parts.OrderBy(p => items[p.Key].Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var need = wanted;
                    foreach (var shelf in shelves.GetValueOrDefault((part, order.Order.WarehouseId)) ?? [])
                    {
                        if (need <= 0m)
                            break;
                        var take = Math.Min(need, shelf.Left);
                        if (take <= 0m)
                            continue;
                        shelf.Left -= take;
                        need -= take;
                        rows.Add(new PickRow(order.Order, line.Line, items[part], name(shelf.Place), shelf.Lot, take));
                    }
                }
            }
        }

        return new PickList(orders, rows);
    }

    private sealed class Shelf(StockPlace place, string? lot, decimal left)
    {
        public StockPlace Place { get; } = place;
        public string? Lot { get; } = lot;
        public decimal Left { get; set; } = left;
    }

    // Tracked items count as themselves, bundles as their components (a bundle holds no stock of its own).
    private static void Add(Dictionary<Guid, decimal> into, IReadOnlyDictionary<Guid, Item> items, Guid itemId, decimal quantity)
    {
        if (!items.TryGetValue(itemId, out var item))
            return;
        if (item.IsBundle)
        {
            foreach (var c in item.Components)
                Add(into, items, c.ComponentItemId, quantity * c.Quantity);
        }
        else if (item.IsInventory)
            into[itemId] = into.GetValueOrDefault(itemId) + quantity;
    }
}
