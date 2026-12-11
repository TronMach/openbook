using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Purchases;

/// <summary>A drop-ship line of a sales order still to be ordered from a vendor, in the item's base units.</summary>
/// <param name="VendorId">The item's preferred vendor; null when it has none.</param>
public sealed record DropShipNeed(SalesLine Line, Item Item, decimal Quantity, Guid? VendorId);

/// <summary>What a sales order's drop-ship lines need from vendors, and the purchase orders made for them so far.</summary>
public sealed record DropShipStatus(IReadOnlyList<DropShipNeed> ToOrder, IReadOnlyList<PurchaseOrder> Orders);

/// <param name="VendorId">For lines whose item has no preferred vendor; null refuses them.</param>
public sealed record DropShipOrderCommand(DateOnly Date, Guid? VendorId = null, DateOnly? ExpectedDate = null);

/// <summary>
/// Drop shipping (L17 W4): a sales order's drop-ship lines (<see cref="SalesLine.DropShip"/>) bought from vendors on
/// purchase orders that ship to the customer. The invoice takes no stock for those lines; the vendor's bill posts their
/// cost to cost of goods sold (<see cref="BillLine.DropShip"/>).
/// </summary>
public sealed class DropShipService(ISalesStore sales, IPurchasesStore purchases, SalesOrderService salesOrders, PurchaseOrderService orders, IUnitOfWork unitOfWork)
{
    /// <summary>
    /// The order's drop-ship lines still to order (what's left to invoice of each, less what its purchase orders that
    /// aren't cancelled already order of the item), and those purchase orders.
    /// </summary>
    public async Task<DropShipStatus> StatusAsync(Guid salesOrderId, CancellationToken ct = default)
    {
        var order = await sales.GetSalesOrderAsync(salesOrderId, ct) ?? throw new EntityNotFoundException("sales_order", salesOrderId);
        var made = await purchases.ListPurchaseOrdersForSalesOrderAsync(order.Id, ct);
        var dropShip = order.Lines.Where(l => l.DropShip && l.ItemId is not null).OrderBy(l => l.LineNumber).ToList();
        if (dropShip.Count == 0 || order.Status != SalesOrderStatus.Open)
            return new DropShipStatus([], made);

        var progress = await salesOrders.ProgressAsync(order, ct);
        var items = await sales.GetItemsAsync([.. dropShip.Select(l => l.ItemId!.Value).Distinct()], ct);
        // What the order's live purchase orders buy of each item, shared out over its lines in order.
        var ordered = made.Where(o => o.Status != PurchaseOrderStatus.Cancelled).SelectMany(o => o.Lines)
            .Where(l => l.ItemId is not null).GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity * l.UnitFactor));
        var needs = new List<DropShipNeed>();
        foreach (var line in dropShip)
        {
            if (!items.TryGetValue(line.ItemId!.Value, out var item))
                continue;
            var left = progress.Remaining.GetValueOrDefault(line.LineNumber) * line.UnitFactor;
            var covered = Math.Min(left, ordered.GetValueOrDefault(item.Id));
            ordered[item.Id] = ordered.GetValueOrDefault(item.Id) - covered;
            if (left - covered > 0m)
                needs.Add(new DropShipNeed(line, item, left - covered, item.PreferredVendorId));
        }

        return new DropShipStatus(needs, made);
    }

    /// <summary>
    /// One purchase order per vendor (each item's preferred vendor, else <see cref="DropShipOrderCommand.VendorId"/>) for
    /// what the order's drop-ship lines still need, at the items' purchase costs, shipping to the customer's shipping
    /// address and linked to the order; all or none.
    /// </summary>
    public async Task<IReadOnlyList<PurchaseOrder>> CreateOrdersAsync(Guid salesOrderId, DropShipOrderCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var order = await sales.GetSalesOrderAsync(salesOrderId, ct) ?? throw new EntityNotFoundException("sales_order", salesOrderId);
        if (order.Status != SalesOrderStatus.Open)
            throw new DomainException("dropship.order_not_open", $"Sales order {order.Number} isn't open.");
        var needs = (await StatusAsync(order.Id, ct)).ToOrder;
        if (needs.Count == 0)
            throw new DomainException("dropship.nothing_to_order", $"Sales order {order.Number} has no drop-ship lines left to order.");
        if (needs.Where(n => (n.VendorId ?? command.VendorId) is null).Select(n => n.Item.Name).Distinct().ToList() is { Count: > 0 } orphans)
            throw new DomainException("dropship.vendor_required",
                $"Choose a vendor for {string.Join(", ", orphans)}: no preferred vendor is set.");

        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id);
        var groups = needs.GroupBy(n => (n.VendorId ?? command.VendorId)!.Value)
            .Select(g => (Vendor: vendors.GetValueOrDefault(g.Key) ?? throw new EntityNotFoundException("vendor", g.Key), Needs: g.ToList()))
            .OrderBy(g => g.Vendor.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var made = new List<PurchaseOrder>();
        await using var transaction = await unitOfWork.BeginAsync(ct);
        foreach (var (vendor, vendorNeeds) in groups)
        {
            var lines = vendorNeeds.Select(n => new PurchaseOrderLineDraft(n.Item.Id, null, n.Item.Description ?? n.Item.Name, n.Quantity, n.Item.PurchaseCost)).ToList();
            try
            {
                made.Add(await orders.CreateDropShipAsync(new SavePurchaseOrderCommand(vendor.Id, command.Date, lines, command.ExpectedDate,
                    Memo: $"Drop ship for sales order {order.Number}" + (order.CustomerReference is { } theirs ? $" (their PO {theirs})" : ""),
                    LocationId: order.LocationId, DropShipCustomerId: order.CustomerId), order.Id, ct));
            }
            catch (DomainException ex) when (ex is not ConcurrencyConflictException and not EntityNotFoundException)
            {
                throw new DomainException(ex.Code, $"{vendor.DisplayName}: {ex.Message} No purchase orders were made.");
            }
        }

        await transaction.CommitAsync(ct);
        return made;
    }
}
