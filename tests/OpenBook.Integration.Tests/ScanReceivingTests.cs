using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Documents;
using OpenBook.Application.Inventory;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>Receiving goods by scanning (L25 I2): sessions, what the order takes, what it doesn't, and finishing once.</summary>
public sealed class ScanReceivingTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar5 = new(2026, 3, 5);

    private readonly LedgerDatabase _db = new();
    private Account _sales = null!;
    private Vendor _vendor = null!;
    private Item _mug = null!;
    private Item _bowl = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = await _db.CreateAccount("Sales", AccountType.Income, "4000");
        _vendor = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Parts Supply Co")));
        _mug = await Create("Mug", "MUG-1", units: [new("case", 12m, null, "MUG-CASE")]);
        _bowl = await Create("Bowl", "BOWL-1", cost: 2.5m);
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<bool> Do(Func<ScanReceivingService, Task> work) => In<ScanReceivingService, bool>(async s => { await work(s); return true; });

    private Task<Item> Create(string name, string barcode, decimal cost = 0m, IReadOnlyList<ItemUnit>? units = null, ItemType type = ItemType.Inventory, ItemTracking tracking = ItemTracking.None) =>
        In<ItemService, Item>(s => s.CreateAsync(new ItemDetails(name, type, _sales.Id, 9m, PurchaseCost: cost, Barcode: barcode, Units: units, Tracking: tracking)));

    private Task<PurchaseOrder> Order(params PurchaseOrderLineDraft[] lines) =>
        In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(_vendor.Id, Mar1, lines)));

    private static PurchaseOrderLineDraft Line(Item item, decimal quantity, decimal cost, string? unit = null) => new(item.Id, null, null, quantity, cost, unit);

    private async Task<PurchaseOrder> Order(Guid id) => (await In<PurchaseOrderService, PurchaseOrder?>(s => s.GetAsync(id)))!;

    private Task<PurchasingSettings> StockOnArrival() =>
        In<BillApprovalService, PurchasingSettings>(s => s.SaveSettingsAsync(new PurchasingSettingsCommand(null, 0m, false, false, ReceiveIntoStock: true)));

    private Task<ScanSession> Start(Guid? order = null, Guid? document = null) =>
        In<ScanReceivingService, ScanSession>(s => s.StartAsync(new StartReceivingCommand(order, document, order is null && document is null ? _vendor.Id : null)));

    private async Task Scan(ScanSession session, params string[] codes)
    {
        foreach (var code in codes)
            Assert.Empty(await In<ScanReceivingService, IReadOnlyList<CodeMatch>>(s => s.AddAsync(session.Id, new AddScanCommand(Guid.NewGuid(), code))));
    }

    private async Task<ReceivingView> View(ScanSession session) => (await In<ScanReceivingService, ReceivingView?>(s => s.GetAsync(session.Id)))!;

    private async Task<ScanSession> Finish(ScanSession session, params ExtraChoice[] extras)
    {
        var seen = (await View(session)).Entries;
        return await In<ScanReceivingService, ScanSession>(s => s.FinishAsync(session.Id, new FinishReceivingCommand(Mar5, seen, extras)));
    }

    private Task<decimal> OnHand(Item item) => In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(item.Id)).Sum(p => p.Quantity));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<DomainException>(action)).Code;

    [Fact]
    public async Task A_delivery_is_received_on_its_order_once_its_finished()
    {
        await StockOnArrival();
        var order = await Order(Line(_mug, 3m, 24m, "case"), Line(_bowl, 5m, 2m));
        var session = await Start(order.Id);
        await Scan(session, "MUG-CASE", "mug-case", "BOWL-1", "BOWL-1");

        var view = await View(session);
        Assert.Equal(("case", 36m, 24m, 0m), (view.RowOf(_mug.Id)!.CountUnit, view.RowOf(_mug.Id)!.Expected, view.RowOf(_mug.Id)!.Scanned, view.RowOf(_mug.Id)!.Extra));
        Assert.Equal((2m, 3m), (view.RowOf(_bowl.Id)!.Count, view.RowOf(_bowl.Id)!.Missing));
        Assert.True(view.StockNow);
        // Nothing has changed yet.
        Assert.Empty((await Order(order.Id)).Receipts);
        Assert.Equal(0m, await OnHand(_mug));

        var done = await Finish(session);
        Assert.Equal((ScanSessionStatus.Done, (Guid?)null), (done.Status, done.MadeOrderId));
        var after = await Order(order.Id);
        Assert.Equal((2m, 2m), (after.Received[1], after.Received[2]));
        Assert.All(after.Receipts, r => Assert.Equal((Mar5, "Scanned", true), (r.Date, r.Note, r.InStock)));
        Assert.Equal((24m, 2m), (await OnHand(_mug), await OnHand(_bowl)));

        Assert.Equal("scan.done", await Refused(() => Scan(session, "BOWL-1")));
        Assert.Equal("scan.done", await Refused(() => Finish(session)));
        // Started and finished are recorded, each scan isn't.
        Assert.Equal(2, await _db.InDb(db => db.AuditRecords.CountAsync(a => a.EntityType == ScanReceivingService.EntityType && a.EntityId == session.Id)));
    }

    [Fact]
    public async Task The_same_scan_sent_again_counts_once_and_two_phones_share_a_session()
    {
        var order = await Order(Line(_bowl, 10m, 2m));
        var session = await Start(order.Id);
        Assert.Equal(session.Id, (await Start(order.Id)).Id);
        var id = Guid.NewGuid();
        for (var n = 0; n < 3; n++)
            await Do(s => s.AddAsync(session.Id, new AddScanCommand(id, "BOWL-1")));
        Assert.Equal(1m, (await View(session)).RowOf(_bowl.Id)!.Scanned);
        Assert.Equal("scan.id_used", await Refused(async () => await Do(async s => await s.AddAsync((await Start()).Id, new AddScanCommand(id, "BOWL-1")))));

        // One phone scans while the other types what it saw: the scan isn't lost.
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Scan(session, "BOWL-1")));
        await Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), _bowl.Id, null, was: 1m, now: 4m));
        Assert.Equal(10m, (await View(session)).RowOf(_bowl.Id)!.Scanned);
        Assert.Equal("scan.below_zero", await Refused(() => Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), _bowl.Id, null, was: 50m, now: 0m))));
    }

    [Fact]
    public async Task Two_people_finishing_at_once_receive_the_goods_once()
    {
        var order = await Order(Line(_bowl, 10m, 2m));
        var session = await Start(order.Id);
        await Scan(session, "BOWL-1", "BOWL-1");
        var tries = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await In<ScanReceivingService, ScanSession>(s => s.FinishAsync(session.Id, new FinishReceivingCommand(Mar5, 2, [])));
                return "";
            }
            catch (DomainException ex)
            {
                return ex.Code;
            }
        }));
        Assert.Single(tries, "");
        Assert.Equal(3, tries.Count(t => t == "scan.done"));
        Assert.Equal(2m, (await Order(order.Id)).Received[1]);
    }

    [Fact]
    public async Task Scans_made_after_the_check_have_to_be_looked_at_first()
    {
        var session = await Start((await Order(Line(_bowl, 10m, 2m))).Id);
        await Scan(session, "BOWL-1", "BOWL-1");
        Assert.Equal("scan.changed", await Refused(() => In<ScanReceivingService, ScanSession>(s => s.FinishAsync(session.Id, new FinishReceivingCommand(Mar5, 1, [])))));
    }

    [Fact]
    public async Task What_the_order_doesnt_cover_is_left_out_or_kept_on_a_new_order()
    {
        await StockOnArrival();
        var plate = await Create("Plate", "PLATE-1");
        var order = await Order(Line(_bowl, 2m, 2m));
        var session = await Start(order.Id);
        await Scan(session, "BOWL-1", "BOWL-1", "BOWL-1", "PLATE-1");
        var view = await View(session);
        Assert.Equal((1m, 1m), (view.RowOf(_bowl.Id)!.Extra, view.RowOf(plate.Id)!.Extra));

        Assert.Equal("scan.choice_required", await Refused(() => Finish(session)));
        Assert.Equal("scan.cost_required", await Refused(() => Finish(session, new ExtraChoice(_bowl.Id, true), new ExtraChoice(plate.Id, true))));
        // Refused part-way, nothing was kept.
        Assert.Empty((await Order(order.Id)).Receipts);

        var done = await Finish(session, new ExtraChoice(_bowl.Id, false), new ExtraChoice(plate.Id, true, 4m));
        Assert.Equal(2m, (await Order(order.Id)).Received[1]);
        var made = await Order(done.MadeOrderId!.Value);
        Assert.True(made.MadeFromScan);
        Assert.Equal((_vendor.Id, Mar5, 4m, 1m), (made.VendorId, made.Date, made.Total, made.Received[1]));
        Assert.Equal((2m, 1m), (await OnHand(_bowl), await OnHand(plate)));
    }

    [Fact]
    public async Task Single_ones_that_arent_an_exact_part_of_a_case_are_never_rounded()
    {
        await StockOnArrival();
        var order = await Order(Line(_mug, 2m, 24m, "case"));
        var session = await Start(order.Id);
        await Scan(session, "MUG-CASE");
        await Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), _mug.Id, null, was: 12m, now: 18m));
        Assert.Equal((1.5m, 0m), ((await View(session)).Lines.Single().Quantity, (await View(session)).RowOf(_mug.Id)!.Extra));

        await Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), _mug.Id, null, was: 18m, now: 19m));
        var row = (await View(session)).RowOf(_mug.Id)!;
        Assert.Equal((true, 7m, 19m, (string?)null), (row.NotWhole, row.Extra, row.Scanned, row.CountUnit));

        var done = await Finish(session, new ExtraChoice(_mug.Id, true));
        Assert.Equal(1m, (await Order(order.Id)).Received[1]);
        var line = Assert.Single((await Order(done.MadeOrderId!.Value)).Lines);
        Assert.Equal((7m, 2m, (string?)null), (line.Quantity, line.UnitCost, line.UnitName));
        Assert.Equal(19m, await OnHand(_mug));
    }

    [Fact]
    public async Task Goods_without_an_order_make_one_that_the_bill_then_matches()
    {
        await StockOnArrival();
        // Billed at 30 a case before, so that's what a case costs; the bowl only has its own purchase cost.
        var earlier = await Order(Line(_mug, 1m, 30m, "case"));
        await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(earlier.Id, new BillFromOrderCommand(Mar1)));
        var session = await Start();
        await Scan(session, "MUG-CASE", "MUG-CASE", "BOWL-1");

        var made = await Order((await Finish(session)).MadeOrderId!.Value);
        Assert.Equal([("case", 2m, 30m), (null, 1m, 2.5m)], made.Lines.OrderBy(l => l.UnitName is null).Select(l => (l.UnitName, l.Quantity, l.UnitCost)));
        Assert.Equal(36m, await OnHand(_mug));

        var bill = await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(made.Id, new BillFromOrderCommand(Mar5, "INV-1", [.. made.Lines.Select(l => new BillOrderLine(l.LineNumber, l.Quantity, l.UnitCost + 1m))])));
        Assert.Equal(65.5m, bill.Total);
        Assert.Equal(PurchaseOrderStatus.Closed, (await Order(made.Id)).Status);
        Assert.Equal((36m, 1m), (await OnHand(_mug), await OnHand(_bowl)));
        Assert.True((await In<Application.Ledger.BooksCheckService, Application.Ledger.BooksCheckReport>(s => s.RunAsync())).Problems == 0);
    }

    [Fact]
    public async Task An_unknown_code_stays_until_a_product_has_it()
    {
        var session = await Start((await Order(Line(_bowl, 5m, 2m))).Id);
        await Scan(session, "NEW-1", "new-1", "NEW-2", "BOWL-1");
        Assert.Equal([("NEW-1", 2m), ("NEW-2", 1m)], (await View(session)).Unknown.Select(u => (u.Code, u.Quantity)));
        Assert.Equal("scan.unknown_left", await Refused(() => Finish(session)));

        await In<ItemService, Item>(s => s.AddCodeAsync(_bowl.Id, "NEW-1"));
        await Do(s => s.RemoveUnknownAsync(session.Id, Guid.NewGuid(), "NEW-2"));
        var view = await View(session);
        Assert.Empty(view.Unknown);
        Assert.Equal(3m, view.RowOf(_bowl.Id)!.Scanned);
        await Finish(session);
    }

    [Fact]
    public async Task Lot_items_come_into_stock_with_the_bill()
    {
        await StockOnArrival();
        var paint = await Create("Paint", "PAINT-1", tracking: ItemTracking.Lot);
        var order = await Order(Line(paint, 2m, 6m), Line(_bowl, 1m, 2m));
        // Typed on the order's own form it's refused, as before.
        Assert.StartsWith("lot.", await Refused(() => In<PurchaseOrderService, int>(s => s.ReceiveAsync(order.Id, new ReceiveGoodsCommand(Mar5, [new ReceiveLine(1, 2m)])))), StringComparison.Ordinal);

        var session = await Start(order.Id);
        Assert.Equal(["Paint"], (await View(session)).Tracked.Select(i => i.Name));
        // Scanned without the number on them, because it isn't known yet.
        for (var n = 0; n < 2; n++)
            await In<ScanReceivingService, IReadOnlyList<CodeMatch>>(s => s.AddAsync(session.Id, new AddScanCommand(Guid.NewGuid(), "PAINT-1", WithoutLot: true)));
        await Scan(session, "BOWL-1");
        await Finish(session);
        Assert.Equal((2m, 0m, 1m), ((await Order(order.Id)).Received[1], await OnHand(paint), await OnHand(_bowl)));

        await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(order.Id, new BillFromOrderCommand(Mar5, Lines: [new BillOrderLine(1, 2m, Lots: "A-1 x 2"), new BillOrderLine(2, 1m)])));
        Assert.Equal((2m, 1m), (await OnHand(paint), await OnHand(_bowl)));
        Assert.True((await In<Application.Ledger.BooksCheckService, Application.Ledger.BooksCheckReport>(s => s.RunAsync())).Problems == 0);
    }

    [Fact]
    public async Task A_packing_slip_is_checked_by_the_scan_and_marked_done()
    {
        var order = await Order(Line(_bowl, 10m, 2m));
        var slip = await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.PackingSlip, "slip.jpg", new MemoryStream([0xFF, 0xD8, 0xFF, 0xE0])));
        var review = new DocumentReview("Parts Supply Co", _vendor.Id, null, "PS-1", Mar5, null, null, null, null, null, null, null, [new DocumentReviewLine("Bowl", null, 3m, null, null, _bowl.Id)]);
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewAsync(slip.Id, review));
        Assert.Equal("document.order_required", await Refused(() => Start(document: slip.Id)));
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewAsync(slip.Id, review with { PurchaseOrderId = order.Id }));

        var session = await Start(document: slip.Id);
        await Scan(session, "BOWL-1", "BOWL-1");
        Assert.Equal((3m, 2m), ((await View(session)).RowOf(_bowl.Id)!.OnSlip, (await View(session)).RowOf(_bowl.Id)!.Scanned));
        await Finish(session);

        // What was counted is received, not what the slip said.
        var after = await Order(order.Id);
        Assert.Equal((2m, "Scanned, packing slip PS-1"), (after.Received[1], after.Receipts.Single().Note));
        var done = (await In<DocumentCaptureService, CapturedDocument?>(s => s.GetAsync(slip.Id)))!;
        Assert.Equal((CapturedDocumentStatus.Done, order.Id), (done.Status, done.ResultId));
    }

    [Fact]
    public async Task What_cant_be_received_by_scanning_is_refused_in_words()
    {
        await Create("Repair", "REPAIR-1", type: ItemType.Service);
        var session = await Start();
        Assert.Equal("scan.not_stocked", await Refused(() => Scan(session, "REPAIR-1")));
        Assert.Equal("scan.nothing_to_receive", await Refused(() => Finish(session)));
        Assert.Equal("scan.empty", await Refused(() => Do(s => s.MarkReadyAsync(session.Id))));

        await Scan(session, "BOWL-1");
        await Do(s => s.MarkReadyAsync(session.Id));
        Assert.Equal(session.Id, Assert.Single(await In<ScanReceivingService, IReadOnlyList<ScanSession>>(s => s.ListReadyAsync())).Id);
        Assert.Equal("scan.ready", await Refused(() => Scan(session, "BOWL-1")));
        await Do(s => s.GoOnAsync(session.Id));
        await Scan(session, "BOWL-1");

        var order = await Order(Line(_bowl, 1m, 2m));
        await In<PurchaseOrderService, PurchaseOrder>(s => s.CancelAsync(order.Id));
        Assert.Equal("purchaseorder.not_open", await Refused(() => Start(order.Id)));
    }

    [Fact]
    public async Task A_dropped_session_receives_nothing_and_is_cleared_in_time()
    {
        var order = await Order(Line(_bowl, 1m, 2m));
        var session = await Start(order.Id);
        await Scan(session, "BOWL-1");
        await Do(s => s.DropAsync(session.Id));
        Assert.Equal("scan.dropped", await Refused(() => Finish(session)));
        Assert.Empty((await Order(order.Id)).Receipts);
        Assert.NotEqual(session.Id, (await Start(order.Id)).Id);

        Assert.Equal(0, await In<ScanReceivingService, int>(s => s.RemoveDroppedAsync()));
        Assert.Equal(1, await In<IScanStore, int>(s => s.RemoveDroppedAsync(DateTimeOffset.UtcNow.AddYears(50), default)));
        Assert.Equal(0, await _db.InDb(db => db.ScanEntries.CountAsync()));
    }
}
