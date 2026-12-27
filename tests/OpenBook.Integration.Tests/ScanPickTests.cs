using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>Picking sales orders by scanning, and invoicing what was picked (L25 I5).</summary>
public sealed class ScanPickTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar5 = new(2026, 3, 5);

    private readonly LedgerDatabase _db = new();
    private Guid _income;
    private Customer _acme = null!;
    private Item _mug = null!;
    private Item _bowl = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _income = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _mug = await Create("Mug", "MUG-1", units: [new("case", 12m, null, "MUG-CASE")]);
        _bowl = await Create("Bowl", "BOWL-1");
        await Stock(_mug, 30m);
        await Stock(_bowl, 3m);
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<bool> Do(Func<ScanPickService, Task> work) => In<ScanPickService, bool>(async s => { await work(s); return true; });

    private Task<Item> Create(string name, string? barcode, ItemType type = ItemType.Inventory, IReadOnlyList<ItemUnit>? units = null) =>
        In<ItemService, Item>(s => s.CreateAsync(new ItemDetails(name, type, _income, 9m, PurchaseCost: type == ItemType.Inventory ? 2m : 0m, Barcode: barcode, Units: units)));

    private async Task<Item> Bundle(string name, string? barcode, params (Guid ItemId, decimal Quantity)[] parts)
    {
        var bundle = await Create(name, barcode, ItemType.Bundle);
        return await In<ItemService, Item>(s => s.SetComponentsAsync(bundle.Id, parts));
    }

    private Task<InventoryAdjustment> Stock(Item item, decimal quantity, StockPlace? place = null) => In<InventoryAdjustmentService, InventoryAdjustment>(s =>
        s.CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new InventoryAdjustmentLineDraft(item.Id, quantity, 2m, Place: place)])));

    private Task<SalesOrder> Order(params SalesLineDraft[] lines) => Order(Mar5, lines);

    private Task<SalesOrder> Order(DateOnly date, params SalesLineDraft[] lines) =>
        In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(_acme.Id, date, lines)));

    private static SalesLineDraft Line(Item item, decimal quantity, string? unit = null) => new(item.Id, item.Name, quantity, 9m, Unit: unit);

    private Task<ScanSession> Start(SalesOrder order) => In<ScanPickService, ScanSession>(s => s.StartAsync(order.Id));

    private async Task Scan(ScanSession session, params string[] codes)
    {
        foreach (var code in codes)
            Assert.Empty(await In<ScanPickService, IReadOnlyList<CodeMatch>>(s => s.AddAsync(session.Id, new AddScanCommand(Guid.NewGuid(), code))));
    }

    private Task<string> ScanRefused(ScanSession session, string code) => Refused(() => Scan(session, code));

    private Task<bool> Set(ScanSession session, Item item, decimal was, decimal now) => Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), item.Id, was, now));

    private async Task<PickView> View(ScanSession session) => (await In<ScanPickService, PickView?>(s => s.GetAsync(session.Id)))!;

    private static PickProduct Row(PickView view, Item item) => view.Products.Single(p => p.Item.Id == item.Id);

    /// <summary>As the order's page does it: the quantities the form starts with.</summary>
    private async Task<Invoice> Invoice(ScanSession session, int? seen = null)
    {
        var view = await View(session);
        return await In<ScanPickService, Invoice>(s => s.InvoiceAsync(session.Id, view.Order.Id, seen ?? view.Entries,
            new InvoiceFromSourceCommand(Mar5, [.. view.Lines.Select(l => new InvoiceSourceLine(l.Key, l.Value))])));
    }

    private Task<decimal> OnHand(Item item) => In<InventoryService, decimal>(async s => (await s.StockForAsync(item.Id))!.Quantity);

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<DomainException>(action)).Code;

    [Fact]
    public async Task What_is_picked_is_invoiced_and_a_short_pick_stays_on_the_order()
    {
        var order = await Order(Line(_mug, 2m), Line(_bowl, 5m));
        var session = await Start(order);
        Assert.Equal(session.Id, (await Start(order)).Id);
        await Scan(session, "MUG-1", "BOWL-1", "MUG-1");

        var view = await View(session);
        Assert.Equal((2m, 2m, true), (Row(view, _mug).Wanted, Row(view, _mug).Picked, Row(view, _mug).Done));
        // Three bowls in stock of the five ordered.
        Assert.Equal((5m, 3m, 2m, 1m, false), (Row(view, _bowl).Left, Row(view, _bowl).Wanted, Row(view, _bowl).Backordered, Row(view, _bowl).Picked, Row(view, _bowl).Done));
        Assert.True(view.SomeUnpicked);
        Assert.Equal((30m, 3m), (await OnHand(_mug), await OnHand(_bowl)));

        var invoice = await Invoice(session);
        Assert.Equal([(_mug.Id, 2m), (_bowl.Id, 1m)], invoice.Lines.Select(l => (l.ItemId!.Value, l.Quantity)).ToArray());
        Assert.Equal((28m, 2m), (await OnHand(_mug), await OnHand(_bowl)));
        var done = (await View(session)).Session;
        Assert.Equal((ScanSessionStatus.Done, invoice.Id), (done.Status, done.MadeId!.Value));
        Assert.Equal(2, await _db.InDb(db => db.AuditRecords.CountAsync(a => a.EntityType == ScanSessions.EntityType && a.EntityId == session.Id)));

        // The rest is picked on its own, later.
        var next = await Start(order);
        Assert.NotEqual(session.Id, next.Id);
        Assert.Equal((4m, 2m), (Assert.Single((await View(next)).Products).Left, Assert.Single((await View(next)).Products).Wanted));
        Assert.Equal("scan.done", await Refused(() => Invoice(session, 3)));
    }

    [Fact]
    public async Task The_wrong_product_one_too_many_and_an_unknown_code_are_refused_and_not_counted()
    {
        await Create("Plate", "PLATE-1");
        var session = await Start(await Order(Line(_mug, 5m)));
        Assert.Equal("scan.not_on_order", await ScanRefused(session, "PLATE-1"));
        Assert.Equal("scan.code_unknown", await ScanRefused(session, "NOBODY"));
        Assert.Equal("scan.place_in_pick", await ScanRefused(session, PlaceCodes.For(Guid.NewGuid())));
        // A case of 12 for an order of 5.
        Assert.Equal("scan.enough_picked", await ScanRefused(session, "MUG-CASE"));
        Assert.Equal(0, (await View(session)).Entries);

        await Set(session, _mug, 0m, 5m);
        Assert.Equal("scan.enough_picked", await ScanRefused(session, "MUG-1"));
        Assert.Equal("scan.enough_picked", await Refused(() => Set(session, _mug, 5m, 6m)));
        await Set(session, _mug, 5m, 4m);
        await Scan(session, "MUG-1");
        Assert.Equal(5m, Row(await View(session), _mug).Picked);
    }

    [Fact]
    public async Task Cases_and_singles_go_to_the_lines_they_were_ordered_on()
    {
        var order = await Order(Line(_mug, 3m), Line(_mug, 1m, "case"));
        var session = await Start(order);
        await Scan(session, "MUG-1", "MUG-1");
        Assert.Equal([(1, 2m)], (await View(session)).Lines.Select(l => (l.Key, l.Value)).ToArray());
        await Scan(session, "MUG-CASE");
        var view = await View(session);
        Assert.Equal([(1, 2m), (2, 1m)], view.Lines.OrderBy(l => l.Key).Select(l => (l.Key, l.Value)).ToArray());
        Assert.Empty(view.LeftOver);

        await Invoice(session);
        Assert.Equal(16m, await OnHand(_mug));
    }

    [Fact]
    public async Task Part_of_a_case_isnt_invoiced_and_is_said()
    {
        var session = await Start(await Order(Line(_mug, 1m, "case")));
        await Set(session, _mug, 0m, 7m);
        var view = await View(session);
        Assert.Empty(view.Lines);
        Assert.Equal((_mug.Id, 7m), (view.LeftOver.Single().Item.Id, view.LeftOver.Single().Quantity));
        await Set(session, _mug, 7m, 12m);
        Assert.Equal((1, 1m), ((await View(session)).Lines.Single().Key, (await View(session)).Lines.Single().Value));
    }

    [Fact]
    public async Task A_set_is_picked_by_its_parts_and_services_go_along()
    {
        var set = await Bundle("Breakfast set", "SET-1", (_mug.Id, 2m), (_bowl.Id, 1m));
        var bag = await Create("Paper bag", "BAG-1", ItemType.NonInventory);
        var wrapping = await Create("Gift wrapping", "WRAP-1", ItemType.Service);
        var session = await Start(await Order(Line(set, 2m), Line(wrapping, 1m), Line(bag, 1m)));
        Assert.Empty((await View(session)).Lines);
        await Scan(session, "MUG-1", "MUG-1", "MUG-1", "BOWL-1");
        Assert.Equal("scan.not_on_order", await ScanRefused(session, "WRAP-1"));

        // One whole set, a mug over, the wrapping with it, and no bag until it's picked.
        var view = await View(session);
        Assert.Equal([(1, 1m), (2, 1m)], view.Lines.OrderBy(l => l.Key).Select(l => (l.Key, l.Value)).ToArray());
        Assert.Equal((_mug.Id, 1m), (view.LeftOver.Single().Item.Id, view.LeftOver.Single().Quantity));
        // The set's own code would take three mugs too many for what's left.
        Assert.Equal("scan.enough_picked", await ScanRefused(session, "SET-1"));
        await Set(session, _mug, 3m, 2m);
        await Scan(session, "SET-1", "BAG-1");
        Assert.Equal([(1, 2m), (2, 1m), (3, 1m)], (await View(session)).Lines.OrderBy(l => l.Key).Select(l => (l.Key, l.Value)).ToArray());
        await Invoice(session);
        Assert.Equal((26m, 1m), (await OnHand(_mug), await OnHand(_bowl)));
    }

    [Fact]
    public async Task Products_are_listed_in_the_warehouses_place_order()
    {
        var bins = await _db.InScope(async sp =>
        {
            var warehouses = sp.GetRequiredService<WarehouseService>();
            var home = await warehouses.DefaultAsync();
            return (A: await warehouses.AddBinAsync(home.Id, "A-1"), Z: await warehouses.AddBinAsync(home.Id, "Z-9"));
        });
        var (apple, zebra) = (await Create("Apple", "APPLE"), await Create("Zebra", "ZEBRA"));
        await Stock(apple, 4m, new StockPlace(null, bins.Z.Id));
        await Stock(zebra, 4m, new StockPlace(null, bins.A.Id));
        var view = await View(await Start(await Order(Line(apple, 1m), Line(zebra, 1m))));
        Assert.Equal(["Zebra", "Apple"], view.Products.Select(p => p.Item.Name).ToArray());
        Assert.EndsWith("A-1", Assert.Single(view.Products[0].Places).Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_phones_dont_pick_the_last_one_twice_and_a_scan_sent_again_counts_once()
    {
        var session = await Start(await Order(Line(_mug, 3m)));
        var id = Guid.NewGuid();
        for (var n = 0; n < 3; n++)
            await Do(s => s.AddAsync(session.Id, new AddScanCommand(id, "MUG-1")));
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            try { await Scan(session, "MUG-1"); return "ok"; }
            catch (DomainException ex) { return ex.Code; }
        }));
        Assert.Equal((2, 3), (outcomes.Count(o => o == "ok"), outcomes.Count(o => o == "scan.enough_picked")));
        Assert.Equal(3m, Row(await View(session), _mug).Picked);
    }

    [Fact]
    public async Task More_picked_since_the_form_was_opened_has_to_be_looked_at_and_only_one_invoice_is_made()
    {
        var order = await Order(Line(_mug, 3m));
        var session = await Start(order);
        await Scan(session, "MUG-1");
        var seen = (await View(session)).Entries;
        await Scan(session, "MUG-1");
        Assert.Equal("scan.changed", await Refused(() => Invoice(session, seen)));
        Assert.Equal(30m, await OnHand(_mug));

        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { await In<ScanPickService, Invoice>(s => s.InvoiceAsync(session.Id, order.Id, 2, new InvoiceFromSourceCommand(Mar5, [new InvoiceSourceLine(1, 2m)]))); return "ok"; }
            catch (DomainException ex) { return ex.Code; }
        }));
        Assert.Equal(["ok", "scan.done"], both.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(28m, await OnHand(_mug));
    }

    [Fact]
    public async Task An_invoice_that_cant_be_made_leaves_the_pick_as_it_was()
    {
        var order = await Order(Line(_mug, 3m));
        var session = await Start(order);
        await Scan(session, "MUG-1");
        await Assert.ThrowsAnyAsync<DomainException>(() => In<ScanPickService, Invoice>(s => s.InvoiceAsync(session.Id, order.Id, 1, new InvoiceFromSourceCommand(Mar5, [new InvoiceSourceLine(1, 99m)]))));
        Assert.Equal(ScanSessionStatus.Open, (await View(session)).Session.Status);
        var other = await Order(Line(_mug, 1m));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => In<ScanPickService, Invoice>(s => s.InvoiceAsync(session.Id, other.Id, 1, new InvoiceFromSourceCommand(Mar5, [new InvoiceSourceLine(1, 1m)]))));
    }

    [Fact]
    public async Task A_cancelled_order_takes_no_more_scans_and_its_pick_can_be_dropped()
    {
        var order = await Order(Line(_mug, 3m));
        var session = await Start(order);
        await Scan(session, "MUG-1");
        await In<SalesOrderService, SalesOrder>(s => s.CancelAsync(order.Id));
        Assert.Equal("salesorder.not_open", await ScanRefused(session, "MUG-1"));
        Assert.False((await View(session)).CanInvoice);
        await Do(s => s.DropAsync(session.Id));
        Assert.Equal(ScanSessionStatus.Dropped, (await View(session)).Session.Status);
        Assert.Equal("salesorder.not_open", await Refused(() => Start(order)));
        var service = await Create("Advice", null, ItemType.Service);
        Assert.Equal("scan.nothing_to_pick", await Refused(async () => await Start(await Order(Line(service, 1m)))));
    }

    [Fact]
    public async Task Marked_ready_it_waits_for_someone_who_invoices()
    {
        var session = await Start(await Order(Line(_mug, 1m)));
        await Scan(session, "MUG-1");
        await Do(s => s.MarkReadyAsync(session.Id));
        Assert.Equal("scan.ready", await ScanRefused(session, "MUG-1"));
        Assert.Equal(ScanSessionStatus.Ready, (await In<ScanPickService, IReadOnlyList<PickSummary>>(s => s.ListAsync())).Single().Session.Status);
        await Invoice(session);
        Assert.Empty(await In<ScanPickService, IReadOnlyList<PickSummary>>(s => s.ListAsync()));
    }

    [Fact]
    public async Task A_salesperson_finds_only_their_own_customers_picks()
    {
        var bolt = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Bolt")));
        var order = await Order(Line(_mug, 2m));
        var session = await Start(order);
        Task<T> Limited<T>(Func<ScanPickService, Task<T>> work) => _db.InScope(sp =>
        {
            sp.GetRequiredService<ICustomerFilter>().Limit([bolt.Id]);
            return work(sp.GetRequiredService<ScanPickService>());
        });
        Assert.Null(await Limited(s => s.GetAsync(session.Id)));
        Assert.Empty(await Limited(s => s.ListAsync()));
        Assert.Empty(await Limited(s => s.OrdersToPickAsync()));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => Limited(s => s.StartAsync(order.Id)));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => Limited(s => s.AddAsync(session.Id, new AddScanCommand(Guid.NewGuid(), "MUG-1"))));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => Limited(async s => { await s.DropAsync(session.Id); return true; }));
        Assert.Equal(0, (await View(session)).Entries);
    }

    [Fact]
    public async Task One_orders_share_of_the_stock_is_the_same_worked_out_alone()
    {
        var set = await Bundle("Pair", null, (_mug.Id, 1m), (_bowl.Id, 1m));
        var plate = await Create("Plate", null);
        await Stock(plate, 2m);
        // The oldest takes the bowls, so the sets behind it take fewer mugs, so the newest gets more of them.
        await Order(new DateOnly(2026, 3, 2), Line(_bowl, 2m));
        await Order(new DateOnly(2026, 3, 2), Line(plate, 1m));
        await Order(new DateOnly(2026, 3, 3), Line(set, 3m));
        var newest = await Order(new DateOnly(2026, 3, 4), Line(_mug, 40m), Line(plate, 5m));
        await Order(Mar5, Line(_mug, 4m));
        async Task<(int, decimal, decimal)[]> Share(Guid? only) => (await In<StockReservations, IReadOnlyList<OrderShipping>>(s => s.ShippingAsync(only)))
            .Single(o => o.Order.Id == newest.Id).Lines.Select(l => (l.Line.LineNumber, l.Left, l.CanShip)).ToArray();
        Assert.Equal([(1, 40m, 29m), (2, 5m, 1m)], await Share(null));
        Assert.Equal(await Share(null), await Share(newest.Id));
    }
}
