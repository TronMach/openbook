using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Auditing;
using OpenBook.Application.Inventory;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Shipping sales orders (L17 W2): stock goes to the oldest orders first, what's short is backordered, a pick list walks
/// the bins, and each shipment is an invoice with its carrier, tracking number and shipping charge.
/// </summary>
public sealed class OrderShippingTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);

    private readonly LedgerDatabase _db = new();
    private Guid _sales;
    private Customer _acme = null!;
    private Customer _bolt = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _bolt = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Bolt Stores")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Item> Stocked(string name, params (StockPlace Place, decimal Quantity)[] stock) => _db.InScope(async sp =>
    {
        var item = await sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.Inventory, _sales, 20m, PurchaseCost: 4m));
        if (stock.Length > 0)
            await sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1,
                [.. stock.Select(s => new InventoryAdjustmentLineDraft(item.Id, s.Quantity, 4m, Place: s.Place))]));
        return item;
    });

    private Task<SalesOrder> Order(Customer customer, DateOnly date, params (Item Item, decimal Quantity)[] lines) =>
        In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(customer.Id, date,
            lines.Select(l => new SalesLineDraft(l.Item.Id, l.Item.Name, l.Quantity, 20m)).ToList())));

    private async Task<OrderShipping?> Shipping(SalesOrder order) =>
        (await In<StockReservations, IReadOnlyList<OrderShipping>>(s => s.ShippingAsync())).FirstOrDefault(o => o.Order.Id == order.Id);

    [Fact]
    public async Task Stock_goes_to_the_oldest_orders_first_and_the_rest_is_backordered()
    {
        var widget = await Stocked("Widget", (StockPlace.Default, 10m));
        var service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Setup", ItemType.Service, _sales, 50m)));
        // Bolt ordered later but is entered first: the date decides.
        var later = await Order(_bolt, Mar1.AddDays(5), (widget, 8m), (service, 1m));
        var older = await Order(_acme, Mar1.AddDays(1), (widget, 6m));

        var first = (await Shipping(older))!;
        Assert.Equal((ShipStatus.Ready, 6m), (first.Status, first.Lines[0].CanShip));
        var second = (await Shipping(later))!;
        Assert.Equal(ShipStatus.Part, second.Status);
        Assert.Equal([(8m, 4m, 4m), (1m, 1m, 0m)], second.Lines.Select(l => (l.Left, l.CanShip, l.Backordered)).ToArray());
        Assert.Equal([new InvoiceSourceLine(1, 4m), new InvoiceSourceLine(2, 1m)], second.ReadyLines);

        var report = await In<ReportCatalog, ReportTable>(s => s.RunAsync("backorders", ReportParameters.Parse("")));
        var row = Assert.Single(report.Rows, r => r.Style == ReportRowStyle.Normal);
        Assert.Equal(("Widget", 8m, 4m, 4m), (row.Cells[4].Value as string, (decimal)row.Cells[5].Value!, (decimal)row.Cells[6].Value!, (decimal)row.Cells[7].Value!));

        // Cancelling the older order frees its stock for the later one; nothing is left waiting.
        await In<SalesOrderService, SalesOrder>(s => s.CancelAsync(older.Id));
        Assert.Equal(ShipStatus.Ready, (await Shipping(later))!.Status);
        Assert.Null(await Shipping(older));
    }

    [Fact]
    public async Task A_bundle_ships_as_many_sets_as_all_its_parts_allow()
    {
        var cup = await Stocked("Cup", (StockPlace.Default, 10m));
        var saucer = await Stocked("Saucer", (StockPlace.Default, 6m));
        var set = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Tea set", ItemType.Bundle, _sales, 25m)));
        set = await In<ItemService, Item>(s => s.SetComponentsAsync(set.Id, [(cup.Id, 4m), (saucer.Id, 4m)]));
        var order = await Order(_acme, Mar1, (set, 2m), (cup, 3m));

        // One set (4 cups, 4 saucers), then 3 of the 6 cups left; the second set waits for saucers.
        var shipping = (await Shipping(order))!;
        Assert.Equal([(2m, 1m), (3m, 3m)], shipping.Lines.Select(l => (l.Left, l.CanShip)).ToArray());
        Assert.Equal(ShipStatus.Part, shipping.Status);
    }

    [Fact]
    public async Task The_pick_list_walks_the_bins_and_shares_the_shelves_between_orders()
    {
        var main = await In<WarehouseService, Warehouse>(s => s.DefaultAsync());
        var b2 = await In<WarehouseService, Bin>(s => s.AddBinAsync(main.Id, "B-2"));
        var a1 = await In<WarehouseService, Bin>(s => s.AddBinAsync(main.Id, "A-1"));
        var widget = await Stocked("Widget", (new StockPlace(null, b2.Id), 3m), (new StockPlace(null, a1.Id), 5m));
        var first = await Order(_acme, Mar1, (widget, 6m));
        var second = await Order(_bolt, Mar1.AddDays(1), (widget, 4m));

        var list = await In<StockReservations, PickList>(s => s.PickListAsync([]));
        Assert.Equal([first.Id, second.Id], list.Orders.Select(o => o.Order.Id));
        Assert.Equal([(first.Id, "Main · A-1", 5m), (first.Id, "Main · B-2", 1m), (second.Id, "Main · B-2", 2m)],
            list.Rows.Select(r => (r.Order.Id, r.Place, r.Quantity)).ToArray());

        // Ticking only the later order: it isn't served before the older one, so it gets what's left after it.
        var only = await In<StockReservations, PickList>(s => s.PickListAsync([second.Id]));
        Assert.Equal(2m, Assert.Single(only.Orders).Lines[0].CanShip);
    }

    [Fact]
    public async Task A_shipment_is_an_invoice_with_its_carrier_tracking_and_shipping_charge()
    {
        var widget = await Stocked("Widget", (StockPlace.Default, 4m));
        var order = await Order(_acme, Mar1, (widget, 6m));
        var ready = (await Shipping(order))!.ReadyLines;

        var invoice = await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(order.Id,
            new InvoiceFromSourceCommand(Mar1.AddDays(2), ready, ShipVia: " UPS Ground ", TrackingNumber: "1Z999", ShippingCharge: 12.50m)));
        Assert.Equal(("UPS Ground", "1Z999"), (invoice.ShipVia, invoice.TrackingNumber));
        var shipping = invoice.Lines[^1];
        Assert.Equal(("Shipping · UPS Ground", 12.50m, false), (shipping.Description, shipping.Amount, shipping.Taxable));
        Assert.Equal(4m * 20m + 12.50m, invoice.Total);
        var item = (await In<ItemService, IReadOnlyList<Item>>(s => s.ListAsync())).Single(i => i.Name == ItemService.ShippingItemName);
        Assert.Equal(item.Id, shipping.ItemId);

        // The other 2 are backordered; the order stays open, and the next shipment uses the same Shipping item.
        Assert.Equal((ShipStatus.Waiting, 2m), ((await Shipping(order))!.Status, (await Shipping(order))!.Lines[0].Backordered));
        await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1.AddDays(3), [new(widget.Id, 2m, 4m)])));
        var rest = await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(order.Id, new InvoiceFromSourceCommand(Mar1.AddDays(4), ShippingCharge: 5m)));
        Assert.Equal(item.Id, rest.Lines[^1].ItemId);
        Assert.Equal(SalesOrderStatus.Closed, (await In<SalesOrderService, SalesOrder?>(s => s.GetAsync(order.Id)))!.Status);

        var another = await Order(_bolt, Mar1, (widget, 1m));
        Assert.Equal("invoice.shipping_invalid", (await Assert.ThrowsAsync<DomainException>(() => In<SalesOrderService, Invoice>(s => s.InvoiceAsync(
            another.Id, new InvoiceFromSourceCommand(Mar1, ShippingCharge: -1m))))).Code);
    }

    [Fact]
    public async Task Shipping_details_can_be_added_later_and_are_audited()
    {
        var service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Repair", ItemType.Service, _sales, 50m)));
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(service.Id, null, 1m, 50m)])));
        Assert.Null(invoice.ShipVia);

        invoice = await In<InvoiceService, Invoice>(s => s.SetShippingAsync(invoice.Id, "FedEx", "7712"));
        Assert.Equal(("FedEx", "7712"), (invoice.ShipVia, invoice.TrackingNumber));
        var audit = await _db.InScope(async sp => (await sp.GetRequiredService<AuditLogQuery>().QueryAsync(new AuditFilter("invoice", invoice.Id, null, null, null, 0, 50), default)).Entries);
        Assert.Contains(audit, a => a.Record.Action == AuditAction.Updated && (a.Record.After ?? "").Contains("\"TrackingNumber\":\"7712\"", StringComparison.Ordinal));

        Assert.Equal("invoice.tracking_too_long", (await Assert.ThrowsAsync<DomainException>(() =>
            In<InvoiceService, Invoice>(s => s.SetShippingAsync(invoice.Id, null, new string('9', Invoice.MaxTrackingNumberLength + 1))))).Code);
        await In<InvoiceService, Invoice>(s => s.VoidAsync(invoice.Id, "Wrong customer"));
        Assert.Equal("invoice.already_voided", (await Assert.ThrowsAsync<DomainException>(() => In<InvoiceService, Invoice>(s => s.SetShippingAsync(invoice.Id, "UPS", null)))).Code);
    }

    [Fact]
    public async Task The_companys_own_shipping_item_is_used_and_a_stock_one_refused()
    {
        var own = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Shipping", ItemType.NonInventory, _sales, 9m, Taxable: true)));
        Assert.Equal(own.Id, (await In<ItemService, Item>(s => s.ShippingItemAsync())).Id);

        await In<ItemService, Item>(s => s.UpdateAsync(own.Id, new ItemDetails("Old shipping", ItemType.NonInventory, _sales, 9m)));
        await Stocked("Shipping");
        Assert.Equal("item.shipping_not_service", (await Assert.ThrowsAsync<DomainException>(() => In<ItemService, Item>(s => s.ShippingItemAsync()))).Code);
    }
}
