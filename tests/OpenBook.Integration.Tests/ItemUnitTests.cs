using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Pricing;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Units of measure (L17 W3), sales side: an item's other units with their own price and barcode, lines in a unit, and
/// stock, prices, reports and shipping counting base units.
/// </summary>
public sealed class ItemUnitTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);

    private readonly LedgerDatabase _db = new();
    private Guid _sales;
    private Customer _acme = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static Task<DomainException> Refused(Func<Task> action) => Assert.ThrowsAsync<DomainException>(action);

    // Widgets at 1.00 each, in cases of 12 at 11.00 (a case is cheaper) and boxes of 6 at the each price; 100 in stock.
    private async Task<Item> Widget(decimal onHand = 100m)
    {
        var item = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _sales, 1m, PurchaseCost: 0.5m, Unit: "each",
            Units: [new ItemUnit("case", 12m, 11m, "CASE-12"), new ItemUnit("box", 6m)])));
        if (onHand > 0m)
            await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new(item.Id, onHand, 0.5m)])));
        return item;
    }

    [Fact]
    public async Task Units_are_checked_and_found_by_barcode()
    {
        var widget = await Widget(0m);
        Assert.Equal([("box", 6m, (decimal?)null), ("case", 12m, (decimal?)11m)], widget.Units.Select(u => (u.Name, u.Factor, u.Price)).ToArray());
        Assert.Equal((6m, 11m, 1m), (widget.PriceIn("box"), widget.PriceIn("CASE"), widget.PriceIn("each")));
        Assert.Equal(widget.Id, (await In<ItemService, Item?>(s => s.FindByBarcodeAsync(" case-12 ")))!.Id);

        Task<Item> Units(params ItemUnit[] units) => In<ItemService, Item>(s => s.SetUnitsAsync(widget.Id, units));
        Assert.Equal("item.unit_duplicate", (await Refused(() => Units(new ItemUnit("Each", 2m)))).Code);
        Assert.Equal("item.unit_duplicate", (await Refused(() => Units(new ItemUnit("case", 12m), new ItemUnit("CASE", 24m)))).Code);
        Assert.Equal("item.unit_factor", (await Refused(() => Units(new ItemUnit("pair", 1m)))).Code);
        Assert.Equal("item.unit_factor", (await Refused(() => Units(new ItemUnit("pair", 2.00001m)))).Code);
        var gadget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Gadget", ItemType.NonInventory, _sales, 5m, Barcode: "G-1")));
        Assert.Equal("item.barcode_taken", (await Refused(() => Units(new ItemUnit("case", 12m, null, "G-1")))).Code);
        Assert.Equal("item.barcode_taken", (await Refused(() => In<ItemService, Item>(s => s.UpdateAsync(gadget.Id, gadget.Details() with { Barcode = "CASE-12" })))).Code);

        // Removing them leaves the base unit only.
        Assert.Empty((await Units()).Units);
        Assert.Equal("sales.unit_unknown", (await Refused(() => In<InvoiceService, Invoice>(s => s.CreateAsync(
            new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 1m, 11m, Unit: "case")]))))).Code);
    }

    [Fact]
    public async Task A_line_in_cases_is_priced_per_case_and_takes_its_eaches_from_stock()
    {
        var widget = await Widget();
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 2m, 11m, Unit: "case"), new SalesLineDraft(widget.Id, null, 1m, 6m, Unit: "box"), new SalesLineDraft(widget.Id, null, 3m, 1m)])));
        var lines = invoice.Lines.Where(l => l.Kind == SalesLineKind.Item).OrderBy(l => l.LineNumber).ToList();
        Assert.Equal([("case", 12m, 24m, 22m, 11m), ("box", 6m, 6m, 6m, 6m), ((string?)null, 1m, 3m, 3m, 1m)],
            lines.Select(l => (l.UnitName, l.UnitFactor, l.BaseQuantity, l.Amount, l.ListRate!.Value)).ToArray());
        Assert.All(lines, l => Assert.Null(l.PriceSource));
        Assert.Equal("case of 12 each", lines[0].UnitLabel("each"));

        // 24 + 6 + 3 eaches left stock, and the report counts eaches.
        Assert.Equal(67m, (await In<InventoryService, StockLevel?>(s => s.StockForAsync(widget.Id)))!.Quantity);
        var report = await In<ReportCatalog, ReportTable>(s => s.RunAsync("sales-by-item", ReportParameters.Parse("preset=Custom&from=2026-03-01&to=2026-03-31")));
        Assert.Equal(33m, report.Rows.First(r => r.Cells[0].Value as string == "Widget").Cells[1].Value);
    }

    [Fact]
    public async Task Automatic_prices_follow_the_unit_and_breaks_count_base_units()
    {
        var widget = await Widget();
        // 10% off from 24 eaches: two cases are 24.
        await In<PricingService, Item>(s => s.SetQuantityBreaksAsync(widget.Id, [(24m, QuantityBreakKind.PercentOff, 10m)]));
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 2m, 0m, AutoPrice: true, Unit: "case")])));
        var line = invoice.Lines.Single(l => l.Kind == SalesLineKind.Item);
        Assert.Equal((9.9m, 11m, 19.8m), (line.Rate, line.ListRate!.Value, line.Amount));
        Assert.NotNull(line.PriceSource);

        // One case alone is 12 eaches: no break, the case's own price.
        var single = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 1m, 0m, AutoPrice: true, Unit: "case")])));
        Assert.Equal(11m, single.Lines.Single(l => l.Kind == SalesLineKind.Item).Rate);
    }

    [Fact]
    public async Task Orders_in_cases_hold_and_ship_whole_cases()
    {
        var widget = await Widget(30m);
        var order = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 3m, 11m, Unit: "case")])));

        // 36 eaches held; 30 on hand ships two whole cases and backorders one.
        Assert.Equal(36m, (await In<StockReservations, IReadOnlyDictionary<Guid, decimal>>(s => s.PromisedAsync(null, allWarehouses: true)))[widget.Id]);
        var shipping = (await In<StockReservations, IReadOnlyList<OrderShipping>>(s => s.ShippingAsync())).Single();
        Assert.Equal((3m, 2m, 1m), (shipping.Lines[0].Left, shipping.Lines[0].CanShip, shipping.Lines[0].Backordered));
        var list = await In<StockReservations, PickList>(s => s.PickListAsync([]));
        Assert.Equal(24m, list.Rows.Sum(r => r.Quantity));

        // The shipment's invoice is in cases too, and takes 24 eaches.
        var invoice = await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(order.Id, new InvoiceFromSourceCommand(Mar1.AddDays(1), shipping.ReadyLines)));
        Assert.Equal(("case", 2m, 22m), (invoice.Lines[0].UnitName, invoice.Lines[0].Quantity, invoice.Lines[0].Amount));
        Assert.Equal(6m, (await In<InventoryService, StockLevel?>(s => s.StockForAsync(widget.Id)))!.Quantity);
    }

    private async Task<Vendor> Supplier() => await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Widget Works")));

    private Task<decimal> OnHand(Item item) => _db.InScope(async sp => (await sp.GetRequiredService<InventoryService>().StockForAsync(item.Id))!.Quantity);

    [Fact]
    public async Task Bought_by_the_case_on_an_order_and_its_bill()
    {
        var widget = await Widget(0m);
        var vendor = await Supplier();
        var order = await In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(vendor.Id, Mar1,
            [new PurchaseOrderLineDraft(widget.Id, null, null, 3m, 6m, Unit: "case")])));
        var line = order.Lines.Single();
        Assert.Equal(("case", 12m, 3m, 18m), (line.UnitName, line.UnitFactor, line.Quantity, line.Amount));

        // Three cases on order are 36 eaches coming.
        var outlook = Assert.Single(await In<ReorderService, IReadOnlyList<StockOutlook>>(s => s.OutlookAsync()));
        Assert.Equal(36m, outlook.OnPurchaseOrders);

        // Billing two cases brings 24 eaches in, at the line's case cost; the order counts two of its three cases billed.
        var bill = await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(order.Id, new BillFromOrderCommand(Mar1.AddDays(2), "B-1", [new BillOrderLine(1, 2m)])));
        var billed = bill.Lines.Single(l => l.ItemId is not null);
        Assert.Equal((24m, "case", 2m, 12m), (billed.Quantity!.Value, billed.UnitName, billed.QuantityInUnit!.Value, billed.Amount));
        Assert.Equal(24m, await OnHand(widget));
        var progress = await In<PurchaseOrderService, PurchaseOrderProgress>(s => s.ProgressAsync(order.Id));
        Assert.Equal(2m, progress.Lines.Single().BilledQuantity);
        Assert.Equal(12m, Assert.Single(await In<ReorderService, IReadOnlyList<StockOutlook>>(s => s.OutlookAsync())).OnPurchaseOrders);
    }

    [Fact]
    public async Task A_bill_and_a_vendor_credit_in_cases_move_their_eaches()
    {
        var widget = await Widget(0m);
        var vendor = await Supplier();
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(vendor.Id, Mar1, [new BillLineDraft(Guid.Empty, 12m, null, widget.Id, 2m, Unit: "case")])));
        var line = bill.Lines.Single();
        Assert.Equal((24m, "case", 12m), (line.Quantity!.Value, line.UnitName, line.UnitFactor));
        Assert.Equal(new BillLineDraft(line.AccountId, 12m, line.Description, widget.Id, 2m, null, null, "case", 12m), line.ToDraft());
        Assert.Equal(24m, await OnHand(widget));

        // Corrected from its own lines (as the edit page does), it still holds 24.
        bill = await In<BillService, Bill>(s => s.ChangeAsync(bill.Id, new ChangeBillCommand(Mar1, [.. bill.Lines.Select(l => l.ToDraft() with { Amount = 13m })], "Freight added")));
        Assert.Equal((24m, 13m), (bill.Lines.Single().Quantity!.Value, bill.Lines.Single().Amount));
        Assert.Equal(24m, await OnHand(widget));

        // A case sent back takes 12 out.
        await In<VendorCreditService, VendorCredit>(s => s.CreateAsync(new CreateVendorCreditCommand(vendor.Id, Mar1.AddDays(1), [new BillLineDraft(Guid.Empty, 6m, null, widget.Id, 1m, Unit: "case")])));
        Assert.Equal(12m, await OnHand(widget));
        Assert.Equal("sales.unit_unknown", (await Refused(() => In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(vendor.Id, Mar1,
            [new BillLineDraft(Guid.Empty, 12m, null, widget.Id, 2m, Unit: "pallet")]))))).Code);
    }
}
