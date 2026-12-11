using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Auditing;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;
using OpenBook.Web.Components;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The wholesale edition (L17 W1): stock held for open sales orders, worked out from the orders (never stored), the
/// setting the edition turns on, and the edition's menu and accounts.
/// </summary>
public sealed class StockReservationTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly string[] WholesaleLines = ["Shipping and Delivery Income", "Sales Returns and Allowances", "Freight In", "Freight and Delivery"];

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

    private Task<Item> Stocked(string name, decimal onHand, Guid? warehouseId = null) => _db.InScope(async sp =>
    {
        var item = await sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.Inventory, _sales, 20m, PurchaseCost: 4m));
        if (onHand > 0m)
            await sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new(item.Id, onHand, 4m, Place: new StockPlace(warehouseId, null))]));
        return item;
    });

    private Task<SalesOrder> Order(Customer customer, Guid? warehouseId = null, params (Item Item, decimal Quantity)[] lines) =>
        In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(customer.Id, Mar1,
            lines.Select(l => new SalesLineDraft(l.Item.Id, l.Item.Name, l.Quantity, 20m)).ToList(), WarehouseId: warehouseId)));

    private Task<Company> Save(Edition? edition = null, bool? reserves = null) => In<CompanySettingsService, Company>(async service =>
    {
        var c = await service.GetAsync();
        return await service.UpdateAsync(new UpdateCompanySettingsCommand(c.Name, c.BusinessType, c.LegalName, c.Email, c.Phone, c.Address, c.FiscalYearStartMonth,
            c.UseAccountNumbers, c.DefaultReportBasis, edition, ReservesStockForOrders: reserves));
    });

    private Task<StockHold?> Hold(Guid? warehouseId = null, Guid? exceptOrderId = null) =>
        In<StockReservations, StockHold?>(s => s.HoldAsync(warehouseId, exceptOrderId));

    [Fact]
    public async Task Open_orders_hold_what_they_still_have_to_deliver()
    {
        var widget = await Stocked("Widget", 10m);
        // Off, as for every company until it's chosen: nothing is held and nothing warns.
        Assert.Null(await Hold());
        Assert.False((await In<CompanySettingsService, Company>(s => s.GetAsync())).ReservesStockForOrders);
        await Save(reserves: true);

        var acme = await Order(_acme, null, (widget, 6m));
        var bolt = await Order(_bolt, null, (widget, 3m));
        var hold = (await Hold())!;
        Assert.Equal((10m, 9m, 1m), (hold.OnHand[widget.Id], hold.Promised[widget.Id], hold.Free(widget.Id)));

        // Invoicing 4 of Acme's 6 takes them from stock and leaves 2 held: 6 on hand, 5 held.
        await In<SalesOrderService, Invoice>(s => s.InvoiceAsync(acme.Id, new InvoiceFromSourceCommand(Mar1.AddDays(1), [new InvoiceSourceLine(1, 4m)])));
        hold = (await Hold())!;
        Assert.Equal((6m, 5m), (hold.OnHand[widget.Id], hold.Promised[widget.Id]));

        // An order's own held stock is its to take; a cancelled order holds nothing.
        Assert.Equal(3m, (await Hold(exceptOrderId: acme.Id))!.Promised[widget.Id]);
        await In<SalesOrderService, SalesOrder>(s => s.CancelAsync(bolt.Id));
        Assert.Equal(2m, (await Hold())!.Promised[widget.Id]);
    }

    [Fact]
    public async Task A_sale_wanting_held_stock_is_warned_with_what_is_free()
    {
        await Save(reserves: true);
        var cup = await Stocked("Cup", 10m);
        var saucer = await Stocked("Saucer", 10m);
        var wrap = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Gift wrap", ItemType.Service, _sales, 1m)));
        var set = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Tea set", ItemType.Bundle, _sales, 25m)));
        set = await In<ItemService, Item>(s => s.SetComponentsAsync(set.Id, [(cup.Id, 4m), (saucer.Id, 4m), (wrap.Id, 1m)]));

        // A bundle holds its components: two sets hold 8 cups and 8 saucers.
        await Order(_acme, null, (set, 2m));
        var hold = (await Hold())!;
        Assert.Equal((8m, 8m), (hold.Promised[cup.Id], hold.Promised[saucer.Id]));
        Assert.False(hold.Promised.ContainsKey(wrap.Id));

        var items = (await In<ItemService, IReadOnlyList<Item>>(s => s.ListAsync(includeInactive: true))).ToDictionary(i => i.Id);
        // 3 cups and a set (4 more) want 7 of the 2 free; saucers want 4 of the 2 free; the wrap isn't stock.
        var shortages = StockReservations.Shortages([(cup.Id, 3m), (set.Id, 1m), (wrap.Id, 5m)], items, hold);
        Assert.Equal([("Cup", 7m, 10m, 8m, 2m), ("Saucer", 4m, 10m, 8m, 2m)], shortages.Select(s => (s.Item.Name, s.Wanted, s.OnHand, s.Promised, s.Free)).ToArray());
        Assert.Empty(StockReservations.Shortages([(cup.Id, 2m)], items, hold));
        Assert.Empty(StockReservations.Shortages([(cup.Id, 50m)], items, null));

        // Nothing is refused: the sale goes through and takes the stock.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_bolt.Id, Mar1, [new SalesLineDraft(cup.Id, null, 5m, 20m)])));
        Assert.Equal((5m, 8m), ((await Hold())!.OnHand[cup.Id], (await Hold())!.Promised[cup.Id]));
    }

    [Fact]
    public async Task Each_warehouse_holds_for_its_own_orders()
    {
        await Save(reserves: true);
        var east = await In<WarehouseService, Warehouse>(s => s.CreateAsync("East"));
        var widget = await Stocked("Widget", 10m);
        await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(
            new CreateInventoryAdjustmentCommand(Mar1, [new(widget.Id, 4m, 4m, Place: new StockPlace(east.Id, null))])));
        await Order(_acme, null, (widget, 7m));
        await Order(_bolt, east.Id, (widget, 3m));

        Assert.Equal((10m, 7m), ((await Hold())!.OnHand[widget.Id], (await Hold())!.Promised[widget.Id]));
        var there = (await Hold(east.Id))!;
        Assert.Equal((east.Id, 4m, 3m), (there.WarehouseId!.Value, there.OnHand[widget.Id], there.Promised[widget.Id]));
        // Reordering still counts every warehouse's orders.
        Assert.Equal(10m, (await In<StockReservations, IReadOnlyDictionary<Guid, decimal>>(s => s.PromisedAsync(null, allWarehouses: true)))[widget.Id]);
    }

    [Fact]
    public async Task The_wholesale_edition_turns_holding_on_and_it_can_be_turned_off()
    {
        Assert.True((await Save(Edition.Wholesale, reserves: false)).ReservesStockForOrders);
        // Staying in the edition keeps what was chosen.
        Assert.False((await Save(Edition.Wholesale, reserves: false)).ReservesStockForOrders);
        Assert.True((await Save(reserves: true)).ReservesStockForOrders);
        Assert.True((await Save()).ReservesStockForOrders);

        var company = await In<CompanySettingsService, Company>(s => s.GetAsync());
        var audit = await _db.InScope(async sp => (await sp.GetRequiredService<AuditLogQuery>().QueryAsync(new AuditFilter("company", company.Id, null, null, null, 0, 50), default)).Entries);
        Assert.Contains(audit, a => a.Record.Action == AuditAction.Updated && (a.Record.After ?? "").Contains("\"ReservesStockForOrders\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_wholesale_edition_leads_with_stock_and_orders()
    {
        Assert.Equal(["/", "/sales", "/inventory", "/purchases"], Editions.Menu(Edition.Wholesale).Take(4));
        Assert.Equal("Inventory", Editions.ReportGroupsFirst(Edition.Wholesale)[0]);
        Assert.Contains(Editions.Shortcuts(Edition.Wholesale), s => s.Href == "/sales/orders/new");
        Assert.Equal("Wholesale", Editions.Label(Edition.Wholesale));
        Assert.Equal("Customers", Editions.Terms(Edition.Wholesale).Customers);
        // Every edition has its own name and description.
        Assert.Equal(Enum.GetValues<Edition>().Length, Enum.GetValues<Edition>().Select(Editions.Label).Distinct().Count());
        Assert.Equal(Enum.GetValues<Edition>().Length, Enum.GetValues<Edition>().Select(Editions.Description).Distinct().Count());

        // The edition's accounts, with the lines on the company's tax form; added once.
        var added = await In<ChartTemplates, ChartImportResult>(s => s.AddWholesaleAsync());
        Assert.Equal(5, added.NewCount);
        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        Assert.Equal((AccountType.CostOfGoodsSold, "c.4"), (chart.FindByFullName("Freight In")!.Type, chart.FindByFullName("Freight In")!.TaxLineKey));
        Assert.Equal(("c.2", AccountType.OtherCurrentAsset), (chart.FindByFullName("Sales Returns and Allowances")!.TaxLineKey, chart.FindByFullName(InventoryAccounts.AssetName)!.Type));
        Assert.Equal(0, (await In<ChartTemplates, ChartImportResult>(s => s.AddWholesaleAsync())).NewCount);
    }

    [Fact]
    public async Task A_corporation_gets_its_own_form_lines()
    {
        var c = await In<CompanySettingsService, Company>(s => s.GetAsync());
        await In<CompanySettingsService, Company>(s => s.UpdateAsync(new UpdateCompanySettingsCommand(c.Name, BusinessType.SCorporation, c.LegalName, c.Email, c.Phone, c.Address,
            c.FiscalYearStartMonth, c.UseAccountNumbers, c.DefaultReportBasis)));
        await In<ChartTemplates, ChartImportResult>(s => s.AddWholesaleAsync());
        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        Assert.Equal(["s.1a", "s.1b", "s.2", "s.20"], WholesaleLines.Select(n => chart.FindByFullName(n)!.TaxLineKey));
    }
}

/// <summary>Setting a company up in the wholesale edition holds stock for orders from the start.</summary>
public sealed class WholesaleSetupTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new(setUpCompany: false);

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Setting_up_in_the_wholesale_edition_holds_stock_for_orders()
    {
        await _db.InScope(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Bulk Goods", BusinessType.SingleMemberLlc, "USD", 1, "owner", "correct horse battery", Edition: Edition.Wholesale)));
        var company = await _db.InScope(sp => sp.GetRequiredService<CompanySettingsService>().GetAsync());
        Assert.Equal((Edition.Wholesale, true, false), (company.Edition, company.ReservesStockForOrders, company.UsesSettlements));
    }
}
