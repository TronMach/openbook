using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Forms;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Lists;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Customer terms (L17 W4): customers' own item numbers and descriptions, case packs and minimum orders, the price list,
/// and drop shipping (stock never passes through: the bill posts cost of goods sold, the invoice income only).
/// </summary>
public sealed class CustomerTermsTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly End = new(2026, 12, 31);

    private readonly LedgerDatabase _db = new();
    private Guid _sales;
    private Customer _acme = null!;
    private Vendor _supplier = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme", CompanyName: "Acme Stores Ltd",
            BillingAddress: "1 Head Office Way", ShippingAddress: "Dock 4, 250 Commerce Drive")));
        _supplier = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Widget Works")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    // A widget bought at 4.00 and sold at 10.00, from the supplier; no stock unless asked for.
    private async Task<Item> Widget(decimal onHand = 0m, string? pack = null, decimal? packSize = null, decimal? minimum = null, bool wholePacks = false)
    {
        var item = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _sales, 10m, "Widget, blue", PurchaseCost: 4m,
            PreferredVendorId: _supplier.Id, Unit: "each", PackUnit: pack, PackSize: packSize, MinimumOrder: minimum, SellsInWholePacks: wholePacks)));
        if (onHand > 0m)
            await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new(item.Id, onHand, 4m)])));
        return item;
    }

    private async Task<decimal> Balance(Guid accountId) =>
        (await _db.InScope(sp => sp.GetRequiredService<ReportLedger>().LinesAsync(ReportBasis.Accrual, null, End))).Where(l => l.AccountId == accountId).Sum(l => l.Amount);

    private async Task<decimal> OnHand(Item item) => (await In<InventoryService, StockLevel?>(s => s.StockForAsync(item.Id)))?.Quantity ?? 0m;

    private Task<int> Problems() => In<BooksCheckService, int>(async s => (await s.RunAsync()).Problems);

    [Fact]
    public async Task Their_item_numbers_start_their_lines_and_print_on_their_documents()
    {
        var widget = await Widget(onHand: 10m);
        var rows = await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.SetAsync(_acme.Id, [new CustomerItemDraft(widget.Id, " AC-7 ", "Blue widget to spec 12")]));
        Assert.Equal([("AC-7", "Blue widget to spec 12")], rows.Select(r => (r.Number, r.Description)).ToArray());

        // A line without a description takes theirs; one typed keeps its own.
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 2m, 10m), new SalesLineDraft(widget.Id, "As typed", 1m, 10m)])));
        Assert.Equal(["Blue widget to spec 12", "As typed"], invoice.Lines.Where(l => l.Kind == SalesLineKind.Item).OrderBy(l => l.LineNumber).Select(l => l.Description!).ToArray());

        // Their number goes on the printed lines (a "Your item no." column, or after the description).
        var form = await In<FormService, SalesForm>(s => s.BuildAsync(FormKind.Invoice, invoice.Id));
        Assert.All(form.Lines.Where(l => l.LineNumber is not null), l => Assert.Equal("AC-7", l.Cell(FormColumns.CustomerItem)));
        Assert.Equal("Your item no.", FormColumns.DefaultLabel(FormColumns.CustomerItem));

        // A sub-customer billed with Acme uses Acme's; another customer has none.
        var branch = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme Branch", ParentId: _acme.Id, BillWithParent: true)));
        Assert.Equal("AC-7", (await In<CustomerItemService, IReadOnlyDictionary<Guid, CustomerItem>>(s => s.ForCustomerAsync(branch.Id)))[widget.Id].Number);
        var other = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Other")));
        var plain = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(other.Id, Mar1, [new SalesLineDraft(widget.Id, null, 1m, 10m)])));
        Assert.Equal("Widget, blue", plain.Lines.Single(l => l.Kind == SalesLineKind.Item).Description);

        // Both blank removes it; nothing at all is refused only when creating one.
        Assert.Equal("customer_item.number_too_long", await Refused(() => In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s =>
            s.SetAsync(_acme.Id, [new CustomerItemDraft(widget.Id, new string('9', 51), null)]))));
        Assert.Empty(await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.SetAsync(_acme.Id, [new CustomerItemDraft(widget.Id, " ", null)])));
        Assert.Equal("customer_item.empty", Assert.Throws<DomainException>(() => CustomerItem.Create(_acme.Id, widget.Id, null, " ")).Code);
    }

    [Fact]
    public async Task Merging_customers_keeps_the_numbers_of_the_one_kept()
    {
        var widget = await Widget();
        var gadget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Gadget", ItemType.NonInventory, _sales, 5m)));
        var copy = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme (copy)")));
        await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.SetAsync(_acme.Id, [new CustomerItemDraft(widget.Id, "AC-7", null)]));
        await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.SetAsync(copy.Id, [new CustomerItemDraft(widget.Id, "OLD-7", null), new CustomerItemDraft(gadget.Id, "AC-9", null)]));
        var order = await In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(_supplier.Id, Mar1,
            [new PurchaseOrderLineDraft(widget.Id, null, null, 1m, 4m)], DropShipCustomerId: copy.Id)));

        await In<MergeService, MergeResult>(s => s.MergeCustomersAsync(copy.Id, _acme.Id));
        var kept = await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.ListAsync(_acme.Id));
        Assert.Equal([("Gadget", "AC-9"), ("Widget", "AC-7")], kept.Select(r => (r.Item.Name, r.Number)).ToArray());
        Assert.Equal(_acme.Id, (await In<PurchaseOrderService, PurchaseOrder?>(s => s.GetAsync(order.Id)))!.DropShipCustomerId);
    }

    [Fact]
    public async Task Minimum_orders_and_case_packs_only_warn()
    {
        var widget = await Widget(onHand: 200m, pack: "carton", packSize: 24m, minimum: 48m, wholePacks: true);
        var items = new Dictionary<Guid, Item> { [widget.Id] = widget };

        var both = Assert.Single(OrderQuantities.Problems([(widget.Id, 30m)], items));
        Assert.Equal((48m, (decimal?)48m), (both.Minimum!.Value, both.UpToPacks));
        Assert.Contains("below the minimum order of 48 each", both.Describe(), StringComparison.Ordinal);
        Assert.Contains("not whole cartons of 24", both.Describe(), StringComparison.Ordinal);
        // An item's lines count together.
        Assert.Empty(OrderQuantities.Problems([(widget.Id, 24m), (widget.Id, 24m)], items));
        var packs = Assert.Single(OrderQuantities.Problems([(widget.Id, 50m)], items));
        Assert.Equal(((decimal?)null, (decimal?)72m), (packs.Minimum, packs.UpToPacks));
        Assert.Empty(OrderQuantities.Problems([(widget.Id, -5m)], items));

        // Nothing refuses the sale itself.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 5m, 10m)])));

        // Whole packs need a pack; 0 clears the minimum; the API and spreadsheet see both.
        Assert.Equal("item.whole_packs_without_pack", await Refused(() => In<ItemService, Item>(s => s.UpdateAsync(widget.Id, widget.Details() with { PackUnit = "" }))));
        var cleared = await In<ItemService, Item>(s => s.UpdateAsync(widget.Id, widget.Details() with { MinimumOrder = 0m, SellsInWholePacks = false }));
        Assert.Equal(((decimal?)null, false, 24m), (cleared.MinimumOrder, cleared.SellsInWholePacks, cleared.PackSize!.Value));
        Assert.Equal("item.minimum_order", await Refused(() => In<ItemService, Item>(s => s.UpdateAsync(widget.Id, cleared.Details() with { MinimumOrder = -1m }))));

        var file = await In<ItemFileService, string>(s => s.ExportAsync());
        Assert.Contains("Whole packs only,Minimum order", file, StringComparison.Ordinal);
        var header = file.Split("\r\n")[0];
        var row = file.Split("\r\n")[1].Replace(",No,,", ",Yes,36,", StringComparison.Ordinal);
        Assert.Contains(",Yes,36,", row, StringComparison.Ordinal);
        await In<ItemFileService, ItemFilePlan>(s => s.ImportAsync($"{header}\r\n{row}\r\n", new ItemFileOptions(Mar1)));
        var imported = (await In<ItemService, Item?>(s => s.GetAsync(widget.Id)))!;
        Assert.Equal((36m, true), (imported.MinimumOrder!.Value, imported.SellsInWholePacks));
    }

    [Fact]
    public async Task The_price_list_shows_their_numbers_units_packs_and_minimums()
    {
        var widget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _sales, 1m, Unit: "each",
            PackUnit: "carton", PackSize: 24m, MinimumOrder: 48m, SellsInWholePacks: true, Units: [new ItemUnit("case", 12m, 11m)])));
        await In<CustomerItemService, IReadOnlyList<CustomerItemRow>>(s => s.SetAsync(_acme.Id, [new CustomerItemDraft(widget.Id, "AC-7", null)]));

        var list = await In<ReportCatalog, ReportTable>(s => s.RunAsync("price-list", ReportParameters.Parse($"customerId={_acme.Id}&asOf=2026-03-01")));
        Assert.Equal(["Product or service", "Your item no.", "Unit", "List price", "Price", "Change", "Quantity breaks", "Case pack", "Minimum order", "Priced by"],
            list.Columns.Select(c => c.Header).ToArray());
        Assert.Equal(["Widget", "AC-7", "each", 1m, 1m, null, null, "carton of 24, whole only", 48m, null], list.Rows[0].Cells.Select(c => c.Value).ToArray());
        Assert.Equal(["case of 12", null, "case", 11m, 11m], list.Rows[1].Cells.Take(5).Select(c => c.Value).ToArray());
        Assert.Equal(1, list.Rows[1].Depth);

        // Without any of them, the columns are as before.
        var plain = await In<ReportCatalog, ReportTable>(s => s.RunAsync("price-list", ReportParameters.Parse("asOf=2026-03-01")));
        Assert.DoesNotContain("Your item no.", plain.Columns.Select(c => c.Header));
    }

    [Fact]
    public async Task A_drop_shipped_order_never_passes_through_stock()
    {
        var widget = await Widget();
        await In<BillApprovalService, PurchasingSettings>(s => s.SaveSettingsAsync(new PurchasingSettingsCommand(null, 0m, false, false, ReceiveIntoStock: true)));
        var order = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 5m, 10m, DropShip: true)], CustomerReference: "P-881")));

        // Nothing held, waiting or picked for it.
        Assert.False((await In<StockReservations, IReadOnlyDictionary<Guid, decimal>>(s => s.PromisedAsync(null, allWarehouses: true))).ContainsKey(widget.Id));
        var shipping = (await In<StockReservations, IReadOnlyList<OrderShipping>>(s => s.ShippingAsync())).Single();
        Assert.Equal(ShipStatus.Ready, shipping.Status);
        Assert.Empty((await In<StockReservations, PickList>(s => s.PickListAsync([order.Id]))).Rows);

        // One purchase order to the preferred vendor, shipping to the customer, for the order.
        var needs = await In<DropShipService, DropShipStatus>(s => s.StatusAsync(order.Id));
        Assert.Equal(5m, Assert.Single(needs.ToOrder).Quantity);
        var made = Assert.Single(await In<DropShipService, IReadOnlyList<PurchaseOrder>>(s => s.CreateOrdersAsync(order.Id, new DropShipOrderCommand(Mar1))));
        Assert.Equal((_supplier.Id, _acme.Id, order.Id, true), (made.VendorId, made.DropShipCustomerId, made.SalesOrderId, made.IsDropShip));
        Assert.Equal("Acme\nAcme Stores Ltd\nDock 4, 250 Commerce Drive", made.DropShipAddress);
        Assert.Contains("their PO P-881", made.Memo, StringComparison.Ordinal);
        Assert.Equal((5m, 4m), (made.Lines.Single().Quantity, made.Lines.Single().UnitCost));
        Assert.Empty((await In<DropShipService, DropShipStatus>(s => s.StatusAsync(order.Id))).ToOrder);
        Assert.Equal("dropship.nothing_to_order", await Refused(() => In<DropShipService, IReadOnlyList<PurchaseOrder>>(s => s.CreateOrdersAsync(order.Id, new DropShipOrderCommand(Mar1)))));
        // Not counted as stock on its way.
        var outlook = await In<ReorderService, IReadOnlyList<StockOutlook>>(s => s.OutlookAsync());
        Assert.Equal((0m, 0m), outlook.Where(o => o.Item.Id == widget.Id).Select(o => (o.OnPurchaseOrders, o.OnSalesOrders)).Single());
        var printed = await In<PurchaseOrderForms, RenderedForm>(s => s.RenderAsync(made.Id));
        Assert.NotEmpty(printed.Pdf);

        // The vendor ships: receiving puts nothing in stock, even when deliveries go into stock.
        await In<PurchaseOrderService, int>(s => s.ReceiveAsync(made.Id, new ReceiveGoodsCommand(Mar1.AddDays(2), [new ReceiveLine(1, 5m)])));
        Assert.Equal(0m, await OnHand(widget));

        // Their bill posts the cost to cost of goods sold, with no stock.
        var bill = await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(made.Id, new BillFromOrderCommand(Mar1.AddDays(3), "WW-1")));
        var line = bill.Lines.Single();
        Assert.Equal((true, widget.CostAccountId!.Value, 5m, 20m), (line.DropShip, line.AccountId, line.Quantity!.Value, line.Amount));
        Assert.Equal(0m, await OnHand(widget));
        Assert.Equal(20m, await Balance(widget.CostAccountId!.Value));
        Assert.Equal(0m, await Balance(widget.InventoryAssetAccountId!.Value));

        // The invoice from the order takes no stock (there is none) and posts only its income.
        var invoice = await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(order.Id, new InvoiceFromSourceCommand(Mar1.AddDays(3))));
        Assert.True(invoice.Lines.Single(l => l.Kind == SalesLineKind.Item).DropShip);
        Assert.Equal(20m, await Balance(widget.CostAccountId!.Value));
        Assert.Equal(-50m, await Balance(_sales));
        Assert.Equal(0, await Problems());

        // Voiding both leaves nothing behind.
        await In<InvoiceService, Invoice>(s => s.VoidAsync(invoice.Id, "Wrong customer"));
        await In<BillService, Bill>(s => s.VoidAsync(bill.Id, "Entered twice"));
        Assert.Equal((0m, 0m), (await Balance(widget.CostAccountId!.Value), await OnHand(widget)));
        Assert.Equal(0, await Problems());
    }

    [Fact]
    public async Task Drop_ship_lines_are_inventory_products_and_purchase_orders_can_ship_to_a_customer()
    {
        var widget = await Widget(onHand: 3m);
        var service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Fitting", ItemType.Service, _sales, 50m)));
        Assert.Equal("sales.drop_ship_item", await Refused(() => In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(service.Id, null, 1m, 50m, DropShip: true)])))));

        // A drop-shipped invoice line leaves the stock that's there alone.
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1,
            [new SalesLineDraft(widget.Id, null, 10m, 10m, Lots: "ignored", DropShip: true)])));
        Assert.Null(invoice.Lines.Single(l => l.Kind == SalesLineKind.Item).Lots);
        Assert.Equal(3m, await OnHand(widget));

        // Any purchase order can ship to a customer, and back to you again.
        var order = await In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(_supplier.Id, Mar1,
            [new PurchaseOrderLineDraft(widget.Id, null, null, 2m, 4m)], DropShipCustomerId: _acme.Id, DropShipAddress: "Site office, Pier 9")));
        Assert.Equal("Acme\nAcme Stores Ltd\nSite office, Pier 9", order.DropShipAddress);
        var command = new SavePurchaseOrderCommand(_supplier.Id, Mar1, [new PurchaseOrderLineDraft(widget.Id, null, null, 2m, 4m)]);
        Assert.True((await In<PurchaseOrderService, PurchaseOrder>(s => s.UpdateAsync(order.Id, command))).IsDropShip);
        var home = await In<PurchaseOrderService, PurchaseOrder>(s => s.UpdateAsync(order.Id, command with { DropShipCustomerId = Guid.Empty }));
        Assert.Equal(((Guid?)null, (string?)null), (home.DropShipCustomerId, home.DropShipAddress));
    }

    [Fact]
    public async Task Bills_and_credits_for_drop_shipped_goods_use_cost_of_goods_sold()
    {
        var widget = await Widget(onHand: 2m);
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_supplier.Id, Mar1,
            [new BillLineDraft(Guid.Empty, 12m, null, widget.Id, 3m, DropShip: true)])));
        Assert.Equal(widget.CostAccountId, bill.Lines.Single().AccountId);
        var credit = await In<VendorCreditService, VendorCredit>(s => s.CreateAsync(new CreateVendorCreditCommand(_supplier.Id, Mar1,
            [new BillLineDraft(Guid.Empty, 4m, null, widget.Id, 1m, DropShip: true)])));
        Assert.True(credit.Lines.Single().DropShip);
        Assert.Equal((8m, 2m), (await Balance(widget.CostAccountId!.Value), await OnHand(widget)));
        Assert.Equal(0, await Problems());
    }
}
