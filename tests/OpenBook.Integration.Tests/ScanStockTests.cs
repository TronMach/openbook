using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>Counting stock, moving it and taking out what's damaged, by scanning (L25 I4).</summary>
public sealed class ScanStockTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar5 = new(2026, 3, 5);
    private static readonly DateOnly Today = new(2026, 3, 10);

    private readonly LedgerDatabase _db = new();
    private Account _sales = null!;
    private Account _checking = null!;
    private Item _mug = null!;
    private Item _bowl = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        // Time has to pass here: what was recorded before and after a scan is told apart by it.
        var ticks = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero).Ticks;
        _db.Clock.OnRead = () => _db.Clock.UtcNow = new DateTimeOffset(Interlocked.Add(ref ticks, TimeSpan.TicksPerSecond), TimeSpan.Zero);
        _sales = await _db.CreateAccount("Sales", AccountType.Income, "4000");
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _mug = await Create("Mug", "MUG-1", category: "Kitchen", units: [new("case", 12m, null, "MUG-CASE")]);
        _bowl = await Create("Bowl", "BOWL-1");
        await Adjust((_mug, 30m), (_bowl, 10m));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<bool> Do(Func<ScanStockService, Task> work) => In<ScanStockService, bool>(async s => { await work(s); return true; });

    private Task<Item> Create(string name, string barcode, string? category = null, IReadOnlyList<ItemUnit>? units = null, ItemType type = ItemType.Inventory, ItemTracking tracking = ItemTracking.None) =>
        In<ItemService, Item>(s => s.CreateAsync(new ItemDetails(name, type, _sales.Id, 9m, PurchaseCost: 2m, Barcode: barcode, Units: units, Tracking: tracking, Category: category)));

    private Task<InventoryAdjustment> Adjust(params (Item Item, decimal Change)[] lines) => In<InventoryAdjustmentService, InventoryAdjustment>(s =>
        s.CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [.. lines.Select(l => new InventoryAdjustmentLineDraft(l.Item.Id, l.Change, l.Change > 0m ? 2m : null))])));

    private Task<SalesReceipt> Sell(Item item, decimal quantity) => In<SalesReceiptService, SalesReceipt>(s =>
        s.CreateAsync(new CreateSalesReceiptCommand(null, Mar5, _checking.Id, [new SalesLineDraft(item.Id, null, quantity, 9m)])));

    private Task<ScanSession> Start(ScanPurpose purpose, Guid? place = null, string? category = null) =>
        In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(purpose, place, Category: category)));

    private async Task Scan(ScanSession session, params string[] codes)
    {
        foreach (var code in codes)
            Assert.Empty((await In<ScanStockService, StockScanAnswer>(s => s.AddAsync(session.Id, new AddScanCommand(Guid.NewGuid(), code)))).Several);
    }

    private Task<bool> Set(ScanSession session, Item item, decimal was, decimal now) => Do(s => s.ChangeCountAsync(session.Id, Guid.NewGuid(), item.Id, was, now));

    private async Task<StockScanView> View(ScanSession session, bool check = true) => (await In<ScanStockService, StockScanView?>(s => s.GetAsync(session.Id, check: check)))!;

    private async Task<ScanSession> Finish(ScanSession session, string? reason = null, Dictionary<Guid, decimal>? none = null)
    {
        var seen = (await View(session)).Entries;
        return await In<ScanStockService, ScanSession>(s => s.FinishAsync(session.Id, new FinishStockScanCommand(Today, seen, Reason: reason, SetToNone: none?.Select(n => new NoneLeft(n.Key, n.Value)).ToList())));
    }

    private Task<decimal> OnHand(Item item, StockPlace? place = null) =>
        In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(item.Id)).Where(p => place is null || p.Place == place).Sum(p => p.Quantity));

    private async Task<InventoryAdjustment> Adjustment(ScanSession session) => (await In<InventoryAdjustmentService, InventoryAdjustment?>(s => s.GetAsync(session.MadeId!.Value)))!;

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<DomainException>(action)).Code;

    [Fact]
    public async Task A_count_corrects_only_what_differs_and_leaves_what_nobody_scanned()
    {
        var plate = await Create("Plate", "PLATE-1");
        await Adjust((plate, 4m));
        var session = await Start(ScanPurpose.Count);
        await Scan(session, "MUG-CASE", "MUG-CASE", "MUG-1", "BOWL-1");
        await Set(session, _bowl, 1m, 10m);

        // Someone counting isn't told what the books hold.
        Assert.All((await View(session, check: false)).Rows, r => Assert.Equal(0m, r.Books));
        var view = await View(session);
        Assert.Equal((25m, 30m, -5m, -10m, false), (view.RowOf(_mug.Id)!.Scanned, view.RowOf(_mug.Id)!.Books, view.RowOf(_mug.Id)!.Difference, view.RowOf(_mug.Id)!.Value, view.RowOf(_mug.Id)!.Moved));
        Assert.Equal(0m, view.RowOf(_bowl.Id)!.Difference);
        Assert.Equal((plate.Id, 4m, 8m), (view.Unscanned.Single().Item.Id, view.Unscanned.Single().Held, view.Unscanned.Single().Value));
        Assert.Equal(30m, await OnHand(_mug));

        var line = Assert.Single((await Adjustment(await Finish(session))).Lines);
        Assert.Equal((_mug.Id, -5m), (line.ItemId, line.QuantityChange));
        Assert.Equal((25m, 10m, 4m), (await OnHand(_mug), await OnHand(_bowl), await OnHand(plate)));
        Assert.Equal("scan.done", await Refused(() => Finish(session)));
        Assert.Equal(2, await _db.InDb(db => db.AuditRecords.CountAsync(a => a.EntityType == ScanSessions.EntityType && a.EntityId == session.Id)));
    }

    [Fact]
    public async Task What_is_sold_during_a_count_doesnt_look_found_or_missing()
    {
        var session = await Start(ScanPurpose.Count);
        await Sell(_mug, 2m);
        await Scan(session, "MUG-1");
        await Set(session, _mug, 1m, 27m);
        await Sell(_mug, 5m);

        var row = (await View(session)).RowOf(_mug.Id)!;
        Assert.Equal((28m, -1m, true), (row.Books, row.Difference, row.Moved));
        await Finish(session);
        // 27 on the shelf when it was counted, and 5 sold since.
        Assert.Equal(22m, await OnHand(_mug));
    }

    [Fact]
    public async Task A_product_counted_again_is_compared_with_the_books_as_they_are_then()
    {
        var session = await Start(ScanPurpose.Count);
        await Scan(session, "BOWL-1");
        await Set(session, _bowl, 1m, 8m);
        await Adjust((_bowl, -2m));
        Assert.True((await View(session)).RowOf(_bowl.Id)!.Adjusted);
        Assert.Equal("scan.adjusted_since", await Refused(() => Finish(session)));

        // The same number set again says it was looked at now.
        await Set(session, _bowl, 8m, 8m);
        var row = (await View(session)).RowOf(_bowl.Id)!;
        Assert.Equal((false, 8m, 0m), (row.Adjusted, row.Scanned, row.Difference));
        Assert.Null((await Finish(session)).MadeId);
        Assert.Equal(8m, await OnHand(_bowl));
    }

    [Fact]
    public async Task Setting_what_nobody_scanned_to_none_is_a_choice_made_on_what_was_seen()
    {
        var session = await Start(ScanPurpose.Count);
        await Scan(session, "MUG-1");
        await Set(session, _mug, 1m, 30m);
        await Sell(_bowl, 1m);
        Assert.Equal("scan.changed", await Refused(() => Finish(session, none: new() { [_bowl.Id] = 10m })));
        Assert.Equal("scan.changed", await Refused(() => Finish(session, none: new() { [_mug.Id] = 30m })));
        await Finish(session, none: new() { [_bowl.Id] = 9m });
        Assert.Equal((30m, 0m), (await OnHand(_mug), await OnHand(_bowl)));
    }

    [Fact]
    public async Task Two_phones_share_a_count_and_a_scan_sent_again_counts_once()
    {
        var session = await Start(ScanPurpose.Count);
        Assert.Equal(session.Id, (await Start(ScanPurpose.Count)).Id);
        var id = Guid.NewGuid();
        for (var n = 0; n < 3; n++)
            await Do(s => s.AddAsync(session.Id, new AddScanCommand(id, "BOWL-1")));
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Scan(session, "BOWL-1")));
        await Set(session, _bowl, 1m, 3m);
        Assert.Equal(8m, (await View(session)).RowOf(_bowl.Id)!.Scanned);

        var seen = (await View(session)).Entries;
        await Scan(session, "BOWL-1");
        Task<ScanSession> At(int entries) => In<ScanStockService, ScanSession>(s => s.FinishAsync(session.Id, new FinishStockScanCommand(Today, entries)));
        Assert.Equal("scan.changed", await Refused(() => At(seen)));
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { await At(seen + 1); return "ok"; }
            catch (DomainException ex) { return ex.Code; }
        }));
        Assert.Equal(["ok", "scan.done"], both.Order());
        Assert.Equal(9m, await OnHand(_bowl));
    }

    [Fact]
    public async Task A_count_of_one_category_or_warehouse_takes_only_that()
    {
        var east = await In<WarehouseService, Warehouse>(s => s.CreateAsync("East"));
        var bin = await In<WarehouseService, Bin>(s => s.AddBinAsync(east.Id, "E-1"));
        await In<StockTransferService, StockTransfer>(s => s.CreateAsync(new CreateStockTransferCommand(Mar1,
            [new StockTransferLineDraft(_mug.Id, 4m, StockPlace.Default, new StockPlace(east.Id, null)), new StockTransferLineDraft(_mug.Id, 3m, StockPlace.Default, new StockPlace(east.Id, bin.Id))])));

        var kitchen = await Start(ScanPurpose.Count, category: "kitchen");
        Assert.Equal("scan.other_category", await Refused(() => Scan(kitchen, "BOWL-1")));
        Assert.Equal([_mug.Id], (await View(kitchen)).Unscanned.Select(u => u.Item.Id));

        Assert.Equal("scan.count_warehouse", await Refused(() => Start(ScanPurpose.Count, bin.Id)));
        var session = await Start(ScanPurpose.Count, east.Id);
        await Scan(session, "MUG-1");
        await Set(session, _mug, 1m, 6m);
        var row = (await View(session)).RowOf(_mug.Id)!;
        Assert.Equal((7m, 2), (row.Books, row.Bins.Count));
        await Finish(session);
        Assert.Equal((29m, 23m), (await OnHand(_mug), await OnHand(_mug, StockPlace.Default)));
    }

    [Fact]
    public async Task Codes_are_settled_before_finishing_and_odd_products_are_refused()
    {
        await Create("Serial", "SER-1", tracking: ItemTracking.Serial);
        await Create("Advice", "ADV-1", type: ItemType.Service);
        var session = await Start(ScanPurpose.Count);
        Assert.Equal("scan.lot_needed", await Refused(() => Scan(session, "SER-1")));
        Assert.Equal("scan.not_stocked", await Refused(() => Scan(session, "ADV-1")));
        Assert.Equal("scan.place_unknown", await Refused(() => Scan(session, "OBP:0000000000000000")));
        await Scan(session, "NEW-1", "NEW-1", "NOPE");
        Assert.Equal("scan.unknown_left", await Refused(() => Finish(session)));
        await Do(s => s.RemoveUnknownAsync(session.Id, Guid.NewGuid(), "nope"));
        var made = await Create("New", "NEW-1");
        Assert.Equal(2m, (await View(session)).RowOf(made.Id)!.Scanned);
        await Finish(session);
        Assert.Equal(2m, await OnHand(made));

        Assert.Equal("item.barcode_place", await Refused(() => Create("Odd", "obp:12")));
        Assert.Equal("scan.empty", await Refused(async () => await Finish(await Start(ScanPurpose.Count))));
    }

    [Fact]
    public async Task Goods_are_moved_by_scanning_the_places_labels()
    {
        var bin = await In<WarehouseService, Bin>(async s => await s.AddBinAsync((await s.DefaultAsync()).Id, "A-1"));
        var places = await In<ScanStockService, IReadOnlyList<NamedPlace>>(s => s.PlacesAsync());
        string Code(StockPlace place) => places.Single(p => p.Place == place).Code;
        var shelf = new StockPlace(null, bin.Id);

        var session = await Start(ScanPurpose.Move);
        Assert.Equal("scan.from_first", await Refused(() => Scan(session, "MUG-1")));
        await Scan(session, Code(StockPlace.Default).ToLowerInvariant(), "MUG-CASE", "BOWL-1");
        Assert.Equal("scan.places_required", await Refused(() => Finish(session)));
        Assert.Equal("transfer.same_place", await Refused(() => Scan(session, Code(StockPlace.Default))));
        await Scan(session, Code(shelf));

        var done = await Finish(session);
        Assert.Equal((12m, 1m, 18m), (await OnHand(_mug, shelf), await OnHand(_bowl, shelf), await OnHand(_mug, StockPlace.Default)));
        Assert.Equal(2, (await In<StockTransferService, StockTransfer?>(s => s.GetAsync(done.MadeId!.Value)))!.Lines.Count);

        // More than is there: nothing moves and the list stays open.
        var again = await Start(ScanPurpose.Move);
        await Do(s => s.SetPlacesAsync(again.Id, bin.Id, places.Single(p => p.Place == StockPlace.Default).Id));
        await Scan(again, "BOWL-1", "BOWL-1");
        await Refused(() => Finish(again));
        Assert.Equal(ScanSessionStatus.Open, (await View(again)).Session.Status);
        Assert.Equal(1m, await OnHand(_bowl, shelf));
    }

    [Fact]
    public async Task Damaged_goods_are_taken_out_with_a_reason()
    {
        var session = await Start(ScanPurpose.TakeOut);
        await Scan(session, "BOWL-1", "BOWL-1");
        Assert.Equal("scan.reason_required", await Refused(() => Finish(session)));
        var adjustment = await Adjustment(await Finish(session, "Dropped"));
        Assert.Equal(("Dropped", -2m, -4m), (adjustment.Memo, adjustment.Lines.Single().QuantityChange, adjustment.Lines.Single().ValueChange));
        Assert.Equal(8m, await OnHand(_bowl));
    }

    [Fact]
    public async Task A_dropped_list_changes_nothing_and_deliveries_stay_apart()
    {
        var session = await Start(ScanPurpose.TakeOut);
        await Scan(session, "BOWL-1");
        Assert.Null(await In<ScanReceivingService, ReceivingView?>(s => s.GetAsync(session.Id)));
        Assert.Empty(await In<ScanReceivingService, IReadOnlyList<ReceivingSummary>>(s => s.ListAsync()));
        Assert.Single(await In<ScanStockService, IReadOnlyList<StockScanSummary>>(s => s.ListAsync()));
        await Do(s => s.DropAsync(session.Id));
        Assert.Equal("scan.dropped", await Refused(() => Finish(session, "Broken")));
        Assert.Equal(10m, await OnHand(_bowl));
        Assert.Empty(await In<ScanStockService, IReadOnlyList<StockScanSummary>>(s => s.ListAsync()));
    }
}
