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

/// <summary>
/// Stock held for open sales orders (<see cref="Domain.Companies.Company.ReservesStockForOrders"/>): what each open order
/// still has to deliver (its lines less what's been invoiced; bundles as their components) is promised to it. Worked out
/// from the orders each time, never stored, so invoicing, cancelling or closing an order frees its stock with nothing to
/// undo. Only warns: sales still take what they take.
/// </summary>
public sealed class StockReservations(ISalesStore sales, SalesOrderService orders, InventoryService inventory, ICompanyStore companies)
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
            foreach (var line in order.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null))
                if (progress.Remaining.GetValueOrDefault(line.LineNumber) is > 0m and var left)
                    Add(promised, items, line.ItemId!.Value, left);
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
