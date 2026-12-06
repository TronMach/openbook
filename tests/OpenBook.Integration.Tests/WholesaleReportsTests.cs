using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Projects;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The wholesale edition's reports (L17 W6): margin by item, customer and sales rep with drop-shipped lines paired with
/// their bills, stock turnover and days on hand, and the fill rate of sales orders.
/// </summary>
public sealed class WholesaleReportsTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar31 = new(2026, 3, 31);

    private readonly LedgerDatabase _db = new();
    private Guid _sales;
    private Customer _acme = null!;
    private Customer _bolt = null!;
    private Vendor _supplier = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _bolt = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Bolt")));
        _supplier = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Widget Works")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    // A widget bought at 4.00 and sold at 10.00, with stock in on March 1.
    private async Task<Item> Widget(decimal onHand)
    {
        var item = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _sales, 10m, PurchaseCost: 4m, PreferredVendorId: _supplier.Id)));
        if (onHand > 0m)
            await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new(item.Id, onHand, 4m)])));
        return item;
    }

    private static List<object?> Row(ReportTable table, string first) =>
        table.Rows.Single(r => Equals(r.Cells[0]?.Value, first)).Cells.Select(c => c?.Value).ToList();

    [Fact]
    public async Task Margins_pair_drop_shipped_lines_with_what_the_vendor_billed()
    {
        var widget = await Widget(onHand: 10m);
        var rep = await In<WorkerService, Worker>(s => s.CreateAsync(new WorkerDetails("Dana")));
        // From stock: 2 sold for 20.00 that cost 8.00, Dana's sale.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1.AddDays(2), [new SalesLineDraft(widget.Id, null, 2m, 10m)], SalesRepId: rep.Id)));

        // Drop shipped: 3 sold for 30.00; the vendor bills 5.00 each in April, after the invoice.
        var order = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_bolt.Id, Mar1, [new SalesLineDraft(widget.Id, null, 3m, 10m, DropShip: true)])));
        var po = (await In<DropShipService, IReadOnlyList<PurchaseOrder>>(s => s.CreateOrdersAsync(order.Id, new DropShipOrderCommand(Mar1)))).Single();
        await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(order.Id, new InvoiceFromSourceCommand(Mar1.AddDays(5))));
        await In<PurchaseOrderService, int>(s => s.ReceiveAsync(po.Id, new ReceiveGoodsCommand(Mar1.AddDays(4), [new ReceiveLine(1, 3m)])));
        await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(po.Id, new BillFromOrderCommand(new DateOnly(2026, 4, 2), "WW-9", [new BillOrderLine(1, 3m, 5m)])));

        var byCustomer = await In<WholesaleReports, ReportTable>(s => s.MarginByCustomerAsync(Mar1, Mar31));
        Assert.Equal(new object?[] { "Acme", 1, 20m, 8m, 12m, 60m }, Row(byCustomer, "Acme"));
        Assert.Equal(new object?[] { "Bolt", 1, 30m, 15m, 15m, 50m }, Row(byCustomer, "Bolt"));
        Assert.Equal(new object?[] { "Total", 2, 50m, 23m, 27m, 54m }, Row(byCustomer, "Total"));

        var byRep = await In<WholesaleReports, ReportTable>(s => s.MarginByRepAsync(Mar1, Mar31));
        Assert.Equal(new object?[] { "Dana", 1, 20m, 8m, 12m, 60m }, Row(byRep, "Dana"));
        Assert.Equal(new object?[] { "No sales rep", 1, 30m, 15m, 15m, 50m }, Row(byRep, "No sales rep"));

        // By item, Profit by product counts the drop-shipped cost too.
        var byItem = await In<ActivityReports, ReportTable>(s => s.ProfitByProductAsync(Mar1, Mar31));
        Assert.Equal(new object?[] { 5m, 50m, 23m, 27m, 54m }, Row(byItem, "Widget").Skip(1).ToArray());
    }

    [Fact]
    public async Task Stock_turnover_is_cost_of_sales_over_average_stock_value()
    {
        var widget = await Widget(onHand: 10m);
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1.AddDays(9), [new SalesLineDraft(widget.Id, null, 5m, 10m)])));

        // March: 5 sold costing 20.00; stock worth 0.00 at the start and 20.00 at the end, so 10.00 on average.
        var table = await In<WholesaleReports, ReportTable>(s => s.StockTurnoverAsync(Mar1, Mar31));
        Assert.Equal(new object?[] { "Widget", 5m, 20m, 5m, 10m, 2m, 16m }, Row(table, "Widget"));
        Assert.Equal(new object?[] { "Total", null, 20m, null, 10m, 2m, 16m }, Row(table, "Total"));
    }

    [Fact]
    public async Task Fill_rate_counts_first_shipments_against_what_was_ordered()
    {
        var widget = await Widget(onHand: 8m);
        // Acme orders 10 with 8 in stock: 6 go first (Bolt's 2 are older), the rest later.
        var bolts = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_bolt.Id, Mar1, [new SalesLineDraft(widget.Id, null, 2m, 10m)])));
        var acmes = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_acme.Id, Mar1.AddDays(1), [new SalesLineDraft(widget.Id, null, 10m, 10m)])));
        await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(bolts.Id, new InvoiceFromSourceCommand(Mar1.AddDays(2))));
        await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(acmes.Id, new InvoiceFromSourceCommand(Mar1.AddDays(2), [new InvoiceSourceLine(1, 6m)])));
        await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1.AddDays(10), [new(widget.Id, 4m, 4m)])));
        await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(acmes.Id, new InvoiceFromSourceCommand(Mar1.AddDays(11))));

        var table = await In<WholesaleReports, ReportTable>(s => s.FillRateAsync(Mar1, Mar31));
        Assert.Equal(new object?[] { "Acme", 1, 10m, 6m, 10m, 60m, 0, 0m }, Row(table, "Acme"));
        Assert.Equal(new object?[] { "Bolt", 1, 2m, 2m, 2m, 100m, 1, 100m }, Row(table, "Bolt"));
        Assert.Equal(new object?[] { "Total", 2, 12m, 8m, 12m, 66.7m, 1, 50m }, Row(table, "Total"));
    }
}
