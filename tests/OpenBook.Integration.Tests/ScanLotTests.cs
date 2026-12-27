using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>Lot and serial numbers on deliveries, counts, moves and picks, GS1 case labels, and scans made without a connection (L25 I6).</summary>
public sealed class ScanLotTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar5 = new(2026, 3, 5);
    private static readonly DateOnly Today = new(2026, 3, 10);
    private const string Gtin = "09506000134352";

    private readonly LedgerDatabase _db = new();
    private Account _sales = null!;
    private Vendor _vendor = null!;
    private Item _paint = null!;
    private Item _drill = null!;
    private Item _bowl = null!;
    private long _ticks = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero).Ticks;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.OnRead = () => _db.Clock.UtcNow = new DateTimeOffset(Interlocked.Add(ref _ticks, TimeSpan.TicksPerSecond), TimeSpan.Zero);
        _sales = await _db.CreateAccount("Sales", AccountType.Income, "4000");
        _vendor = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Parts Supply Co")));
        _paint = await Create("Paint", Gtin, ItemTracking.Lot, new ItemUnit("case", 4m, null, "PAINT-CASE"));
        _drill = await Create("Drill", "DRILL-1", ItemTracking.Serial);
        _bowl = await Create("Bowl", "BOWL-1", ItemTracking.None);
        await In<BillApprovalService, PurchasingSettings>(s => s.SaveSettingsAsync(new PurchasingSettingsCommand(null, 0m, false, false, ReceiveIntoStock: true)));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Item> Create(string name, string barcode, ItemTracking tracking, params ItemUnit[] units) =>
        In<ItemService, Item>(s => s.CreateAsync(new ItemDetails(name, ItemType.Inventory, _sales.Id, 9m, PurchaseCost: 2m, Barcode: barcode, Units: units, Tracking: tracking)));

    private Task<PurchaseOrder> Buy(params PurchaseOrderLineDraft[] lines) => In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(_vendor.Id, Mar1, lines)));

    private static PurchaseOrderLineDraft Line(Item item, decimal quantity, decimal cost, string? unit = null) => new(item.Id, null, null, quantity, cost, unit);

    private Task<int> Receive(PurchaseOrder order, params ReceiveLine[] lines) => In<PurchaseOrderService, int>(s => s.ReceiveAsync(order.Id, new ReceiveGoodsCommand(Mar5, lines, LotsWithBill: true)));

    private Task<Bill> BillFor(PurchaseOrder order, params BillOrderLine[] lines) => In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(order.Id, new BillFromOrderCommand(Mar5, Lines: lines)));

    private async Task<PurchaseOrder> Order(PurchaseOrder order) => (await In<PurchaseOrderService, PurchaseOrder?>(s => s.GetAsync(order.Id)))!;

    /// <summary>What the books have, lot by lot: "A-1 x 3; B-2 x 2".</summary>
    private Task<string> Stock(Item item) => In<InventoryService, string>(async s => string.Join("; ", (await s.StockByPlaceAsync(item.Id)).Where(p => p.Quantity != 0m)
        .GroupBy(p => p.Lot).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} x {g.Sum(p => p.Quantity):0.####}")));

    private async Task<decimal> Balance(string account)
    {
        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        return chart.FindByFullName(account) is not { } found ? 0m
            : (await _db.InScope(sp => sp.GetRequiredService<ReportLedger>().LinesAsync(ReportBasis.Accrual, null, new DateOnly(2026, 12, 31)))).Where(l => l.AccountId == found.Id).Sum(l => l.Amount);
    }

    private Task<decimal> NotBilled() => Balance(PurchaseOrderService.ReceivedNotBilledName);

    private async Task BooksAreRight() => Assert.Equal(0, (await In<BooksCheckService, BooksCheckReport>(s => s.RunAsync())).Problems);

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<DomainException>(action)).Code;

    private static AddScanCommand Scan(string code, string? lot = null, bool without = false) => new(Guid.NewGuid(), code, Lot: lot, WithoutLot: without);

    private Task Arrive(ScanSession session, params AddScanCommand[] scans) => Each(scans, scan => In<ScanReceivingService, IReadOnlyList<CodeMatch>>(s => s.AddAsync(session.Id, scan)));

    private Task Shelf(ScanSession session, params AddScanCommand[] scans) => Each(scans, scan => In<ScanStockService, StockScanAnswer>(s => s.AddAsync(session.Id, scan)));

    private Task Pick(ScanSession session, params AddScanCommand[] scans) => Each(scans, scan => In<ScanPickService, IReadOnlyList<CodeMatch>>(s => s.AddAsync(session.Id, scan)));

    private static async Task Each(AddScanCommand[] scans, Func<AddScanCommand, Task> add)
    {
        foreach (var scan in scans)
            await add(scan);
    }

    private async Task<ScanSession> Arrived(ScanSession session, Dictionary<Guid, string?>? lots = null, params ExtraChoice[] extras)
    {
        var seen = (await In<ScanReceivingService, ReceivingView?>(s => s.GetAsync(session.Id)))!.Entries;
        return await In<ScanReceivingService, ScanSession>(s => s.FinishAsync(session.Id, new FinishReceivingCommand(Mar5, seen, extras, lots)));
    }

    private Task<StockScanView?> Counted(ScanSession session) => In<ScanStockService, StockScanView?>(s => s.GetAsync(session.Id, check: true));

    private async Task<ScanSession> Done(ScanSession session, params NoneLeft[] none)
    {
        var seen = (await Counted(session))!.Entries;
        return await In<ScanStockService, ScanSession>(s => s.FinishAsync(session.Id, new FinishStockScanCommand(Today, seen, Reason: "Damaged", SetToNone: none)));
    }

    [Fact]
    public async Task A_delivery_typed_with_its_lots_goes_into_stock_and_comes_out_when_voided()
    {
        var order = await Buy(Line(_paint, 3m, 8m, "case"), Line(_drill, 2m, 50m));
        var number = await Receive(order, new ReceiveLine(1, 2m, "A-1 x 5; B-2 x 3"), new ReceiveLine(2, 2m, "S1, S2"));
        Assert.Equal(("A-1 x 5; B-2 x 3", "S1 x 1; S2 x 1"), (await Stock(_paint), await Stock(_drill)));
        Assert.Equal(-116m, await NotBilled());
        Assert.Equal(["A-1 x 5; B-2 x 3", "S1, S2"], (await Order(order)).Receipts.OrderBy(r => r.LineNumber).Select(r => r.Lots));
        await BooksAreRight();

        await In<PurchaseOrderService, PurchaseOrder>(s => s.VoidReceiptAsync(order.Id, number));
        Assert.Equal(("", "", 0m), (await Stock(_paint), await Stock(_drill), await NotBilled()));

        // Lots have to add up to what arrived, and a serial number can't be in stock twice.
        Assert.StartsWith("lot.", await Refused(() => Receive(order, new ReceiveLine(1, 1m, "A-1 x 3"))), StringComparison.Ordinal);
        await Receive(order, new ReceiveLine(2, 1m, "S1"));
        Assert.StartsWith("lot.", await Refused(() => Receive(order, new ReceiveLine(2, 1m, "s1"))), StringComparison.Ordinal);
        await BooksAreRight();
    }

    [Fact]
    public async Task Bills_for_part_of_what_arrived_settle_it_without_a_second_stock_entry()
    {
        var order = await Buy(Line(_paint, 10m, 3m));
        await Receive(order, new ReceiveLine(1, 6m, "A-1 x 4; B-2 x 2"));
        var first = await BillFor(order, new BillOrderLine(1, 4m));
        Assert.Equal(("A-1 x 4; B-2 x 2", -6m), (await Stock(_paint), await NotBilled()));

        // Billed beyond what arrived: only the rest comes in with the bill, which needs its number.
        Assert.StartsWith("lot.", await Refused(() => BillFor(order, new BillOrderLine(1, 5m))), StringComparison.Ordinal);
        await BillFor(order, new BillOrderLine(1, 5m, Lots: "C-3 x 3"));
        Assert.Equal(("A-1 x 4; B-2 x 2; C-3 x 3", 0m), (await Stock(_paint), await NotBilled()));

        // Those three turn up, with one more: only the new one goes into stock.
        await Receive(order, new ReceiveLine(1, 4m, "C-3 x 3; D-4 x 1"));
        Assert.Equal(("A-1 x 4; B-2 x 2; C-3 x 3; D-4 x 1", -3m), (await Stock(_paint), await NotBilled()));
        await BooksAreRight();

        // A bill voided leaves the goods in stock, waiting to be billed again.
        await In<BillService, Bill>(s => s.VoidAsync(first.Id, "Entered twice"));
        Assert.Equal(("A-1 x 4; B-2 x 2; C-3 x 3; D-4 x 1", -15m), (await Stock(_paint), await NotBilled()));
        await BooksAreRight();
    }

    [Fact]
    public async Task Numbers_left_out_come_with_the_bill_and_those_that_arrived_are_offered_to_it()
    {
        var order = await Buy(Line(_paint, 5m, 3m));
        await Receive(order, new ReceiveLine(1, 5m));
        Assert.Equal(("", 0m), (await Stock(_paint), await NotBilled()));
        await BillFor(order, new BillOrderLine(1, 5m, Lots: "A-1 x 5"));
        Assert.Equal("A-1 x 5", await Stock(_paint));

        // Without "into stock when it arrives", the lots typed at the door are the bill's when it says nothing else.
        await In<BillApprovalService, PurchasingSettings>(s => s.SaveSettingsAsync(new PurchasingSettingsCommand(null, 0m, false, false, ReceiveIntoStock: false)));
        var later = await Buy(Line(_paint, 4m, 3m));
        await Receive(later, new ReceiveLine(1, 4m, "B-2 x 3; C-3 x 1"));
        Assert.Equal("A-1 x 5", await Stock(_paint));
        await BillFor(later, new BillOrderLine(1, 2m));
        Assert.Equal("A-1 x 5; B-2 x 2", await Stock(_paint));
        await BillFor(later, new BillOrderLine(1, 2m));
        Assert.Equal("A-1 x 5; B-2 x 3; C-3 x 1", await Stock(_paint));
        await BooksAreRight();
    }

    [Fact]
    public async Task The_numbers_on_a_bill_say_which_delivery_it_is_for()
    {
        var order = await Buy(Line(_paint, 10m, 3m), Line(_drill, 2m, 50m));
        await Receive(order, new ReceiveLine(1, 5m), new ReceiveLine(2, 1m));
        await Receive(order, new ReceiveLine(1, 5m, "D-2 x 5"), new ReceiveLine(2, 1m, "S2"));
        // The second delivery's bill comes first: its goods are in stock already.
        await BillFor(order, new BillOrderLine(1, 5m, Lots: "D-2 x 5"), new BillOrderLine(2, 1m, Lots: "S2"));
        Assert.Equal(("D-2 x 5", "S2 x 1", 0m), (await Stock(_paint), await Stock(_drill), await NotBilled()));
        await BillFor(order, new BillOrderLine(1, 5m, Lots: "D-1 x 5"), new BillOrderLine(2, 1m, Lots: "S1"));
        Assert.Equal(("D-1 x 5; D-2 x 5", "S1 x 1; S2 x 1", 0m), (await Stock(_paint), await Stock(_drill), await NotBilled()));
        await BooksAreRight();

        // Other numbers than those that came with the delivery aren't dropped without a word.
        var other = await Buy(Line(_paint, 4m, 3m));
        await Receive(other, new ReceiveLine(1, 4m, "E-5 x 4"));
        Assert.Equal("purchaseorder.lots_not_delivered", await Refused(() => BillFor(other, new BillOrderLine(1, 4m, Lots: "E-6 x 4"))));
        await BillFor(other, new BillOrderLine(1, 4m, Lots: "e-5 x 4"));
        Assert.Equal(("D-1 x 5; D-2 x 5; E-5 x 4", 0m), (await Stock(_paint), await NotBilled()));
        await BooksAreRight();
    }

    [Fact]
    public async Task A_bill_that_brought_in_goods_delivered_without_numbers_can_be_changed_and_voided()
    {
        var order = await Buy(Line(_drill, 6m, 50m));
        await Receive(order, new ReceiveLine(1, 4m));
        var bill = await BillFor(order, new BillOrderLine(1, 4m, Lots: "S1, S2, S3, S4"));
        await In<PurchaseOrderService, Bill>(s => s.ChangeBillAsync(bill.Id, new ChangeBillFromOrderCommand(Mar5, [new BillOrderLine(1, 3m, Lots: "S1, S2, S3")], "One wasn't billed")));
        Assert.Equal("S1 x 1; S2 x 1; S3 x 1", await Stock(_drill));
        await In<BillService, Bill>(s => s.VoidAsync(bill.Id, "Entered twice"));
        Assert.Equal(("", 0m), (await Stock(_drill), await NotBilled()));
        await BooksAreRight();

        // Billed ahead, a delivery does count on the bill, with or without its numbers.
        var next = await Buy(Line(_drill, 6m, 50m));
        var ahead = await BillFor(next, new BillOrderLine(1, 2m, Lots: "S5, S6"));
        await Receive(next, new ReceiveLine(1, 2m));
        Assert.Equal("purchaseorder.delivery_counted_on", await Refused(() => In<BillService, Bill>(s => s.VoidAsync(ahead.Id, "Entered twice"))));
        // Goods that waited for a bill of their own leave that as it is.
        await Receive(next, new ReceiveLine(1, 3m));
        var own = await BillFor(next, new BillOrderLine(1, 3m, Lots: "S7, S8, S9"));
        await In<BillService, Bill>(s => s.VoidAsync(own.Id, "Entered twice"));
        Assert.Equal("S5 x 1; S6 x 1", await Stock(_drill));
        Assert.Equal("purchaseorder.delivery_counted_on", await Refused(() => In<BillService, Bill>(s => s.VoidAsync(ahead.Id, "Entered twice"))));
        await BooksAreRight();
    }

    [Fact]
    public async Task A_bill_takes_as_many_lines_as_a_long_list_of_serial_numbers_needs()
    {
        await In<BillApprovalService, PurchasingSettings>(s => s.SaveSettingsAsync(new PurchasingSettingsCommand(null, 0m, false, false, ReceiveIntoStock: false)));
        var serials = Enumerable.Range(1, 150).Select(n => $"DRILL-SN-{n:0000}").ToList();
        var order = await Buy(Line(_drill, 150m, 1.01m));
        await Receive(order, new ReceiveLine(1, 150m, string.Join(", ", serials)));
        var bill = await BillFor(order, new BillOrderLine(1, 150m));
        Assert.Equal((3, 150m, 151.50m), (bill.Lines.Count, bill.Lines.Sum(l => l.Quantity), bill.Total));
        Assert.Equal(serials, (await In<InventoryService, List<string?>>(async s => [.. (await s.StockByPlaceAsync(_drill.Id)).Where(p => p.Quantity != 0m).Select(p => p.Lot)])).Order(StringComparer.Ordinal));
        // And it can be corrected as it stands.
        var parts = await In<PurchaseOrderService, BillFromOrderParts>(s => s.BillPartsAsync(bill.Id));
        await In<PurchaseOrderService, Bill>(s => s.ChangeBillAsync(bill.Id, new ChangeBillFromOrderCommand(new DateOnly(2026, 3, 6), parts.Picks, "Dated wrong")));
        Assert.Equal(150m, await In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(_drill.Id)).Sum(p => p.Quantity)));
        await BooksAreRight();
    }

    [Fact]
    public async Task Another_products_label_is_no_lot_and_an_unknown_label_is_taken_off_lot_by_lot()
    {
        const string next = "05012345678900";
        var count = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.Count)));
        Assert.Equal("scan.lot_is_product", await Refused(() => Shelf(count, Scan("PAINT-CASE", $"(01){next}(10)X-1"))));
        Assert.Equal("scan.lot_is_product", await Refused(() => Shelf(count, Scan("PAINT-CASE", $"(01){next}"))));
        Assert.Equal("scan.lot_needed", await Refused(() => Shelf(count, Scan(Gtin, $"(01){Gtin}"))));
        await Shelf(count, Scan(Gtin, $"(01){Gtin}(10)X-1"));
        Assert.Equal(1m, (await Counted(count))!.RowOf(_paint.Id, "X-1")!.Scanned);

        // How many are inside is in single ones: not kept for a code that may turn out to be a case's.
        Assert.Equal("scan.weight_unknown", await Refused(() => Shelf(count, Scan($"(01){next}(30)24"))));
        await Shelf(count, Scan($"(01){next}(10)A-1"), Scan($"(01){next}(10)B-2"));
        await In<ScanStockService, bool>(async s => { await s.RemoveUnknownAsync(count.Id, Guid.NewGuid(), Assert.Single((await s.GetAsync(count.Id))!.Unknown).Code); return true; });
        Assert.Empty((await Counted(count))!.Unknown);
        await Shelf(count, Scan($"(01){next}(10)A-1"));
        var tape = await Create("Tape", next, ItemTracking.Lot);
        var view = (await Counted(count))!;
        Assert.Equal((1m, "A-1"), (view.RowOf(tape.Id, "A-1")!.Scanned, Assert.Single(view.Rows, r => r.Item.Id == tape.Id).Lot));
        await Done(count);
        Assert.Equal("A-1 x 1", await Stock(tape));
        await BooksAreRight();
    }

    [Fact]
    public async Task Landed_cost_is_spread_over_the_lots_a_delivery_brought_in()
    {
        var freight = await _db.CreateAccount("Freight", AccountType.Expense, "6100");
        var order = await Buy(Line(_paint, 6m, 3m));
        await Receive(order, new ReceiveLine(1, 6m, "A-1 x 4; B-2 x 2"));
        var bill = await BillFor(order, new BillOrderLine(1, 6m));
        await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(Mar5, 12m, [bill.Id], FromAccountId: freight.Id)));
        var values = await In<InventoryService, Dictionary<string, decimal>>(async s => (await s.StockByPlaceAsync(_paint.Id)).ToDictionary(p => p.Lot!, p => p.Value));
        Assert.Equal((20m, 10m), (values["A-1"], values["B-2"]));
        await BooksAreRight();
    }

    [Fact]
    public async Task A_delivery_is_scanned_lot_by_lot_from_case_labels()
    {
        var order = await Buy(Line(_paint, 6m, 3m), Line(_drill, 2m, 50m));
        var session = await In<ScanReceivingService, ScanSession>(s => s.StartAsync(new StartReceivingCommand(order.Id)));

        // An ordinary barcode doesn't say which lot: it's asked for, and nothing is on the list meanwhile.
        var asked = await Assert.ThrowsAsync<ScanLotNeededException>(() => Arrive(session, Scan(Gtin)));
        Assert.Equal((_paint.Id, Gtin), (asked.Match.Item.Id, asked.Scanned));
        await Arrive(session, Scan(Gtin, "A-1"), Scan($"(01){Gtin}(17)270331(10)A-1"), Scan($"02{Gtin}3703\u001d10B-2"), Scan(Gtin, "(10)B-2"));
        await Arrive(session, Scan("DRILL-1", "S1"));
        Assert.Equal("scan.serial_twice", await Refused(() => Arrive(session, Scan("DRILL-1", "s1"))));
        Assert.Equal("scan.lot_alone", await Refused(() => Arrive(session, Scan("(10)A-1"))));
        Assert.Equal("scan.lot_is_product", await Refused(() => Arrive(session, Scan("DRILL-1", "DRILL-1"))));
        Assert.Equal("scan.lot_is_product", await Refused(() => Arrive(session, Scan("DRILL-1", Gtin))));
        await Arrive(session, Scan("DRILL-1", without: true));

        var view = (await In<ScanReceivingService, ReceivingView?>(s => s.GetAsync(session.Id)))!;
        Assert.Equal(("A-1 x 2; B-2 x 4", 6m, "S1", 1m), (view.RowOf(_paint.Id)!.LotText, view.RowOf(_paint.Id)!.Scanned, view.RowOf(_drill.Id)!.LotText, view.RowOf(_drill.Id)!.WithoutLot));

        // One lot's count corrected.
        await In<ScanReceivingService, bool>(async s => { await s.ChangeCountAsync(session.Id, Guid.NewGuid(), _paint.Id, null, was: 4m, now: 3m, lot: "B-2"); return true; });
        // Some numbers and not others would leave it unsaid which came: all of them, or none until the bill.
        Assert.Equal("scan.lots_left", await Refused(() => Arrived(session)));
        await Arrived(session, new() { [_drill.Id] = null });
        Assert.Equal(("A-1 x 2; B-2 x 3", ""), (await Stock(_paint), await Stock(_drill)));
        Assert.Equal(new DateOnly(2027, 3, 31), (await In<InventoryService, IReadOnlyDictionary<string, DateOnly>>(s => s.ExpiriesAsync(_paint.Id)))["A-1"]);
        Assert.Equal((5m, 2m), ((await Order(order)).Received[1], (await Order(order)).Received[2]));

        // The drills wait for the bill.
        await BillFor(order, new BillOrderLine(2, 2m, Lots: "S1, S2"));
        Assert.Equal("S1 x 1; S2 x 1", await Stock(_drill));
        await BooksAreRight();
    }

    [Fact]
    public async Task Lots_are_corrected_as_text_when_a_delivery_is_checked_and_extras_take_theirs_along()
    {
        var order = await Buy(Line(_paint, 2m, 3m));
        var session = await In<ScanReceivingService, ScanSession>(s => s.StartAsync(new StartReceivingCommand(order.Id)));
        await Arrive(session, Scan(Gtin, "A-1"), Scan(Gtin, "A-1"), Scan(Gtin, "B-2"));
        Assert.StartsWith("lot.", await Refused(() => Arrived(session, new() { [_paint.Id] = "A-1 x 9" }, new ExtraChoice(_paint.Id, true))), StringComparison.Ordinal);
        var done = await Arrived(session, new() { [_paint.Id] = "A-1 x 2; B-22 x 1" }, new ExtraChoice(_paint.Id, true));
        Assert.Equal("A-1 x 2; B-22 x 1", await Stock(_paint));
        var made = (await In<PurchaseOrderService, PurchaseOrder?>(s => s.GetAsync(done.MadeOrderId!.Value)))!;
        Assert.Equal(("A-1 x 2", "B-22 x 1"), ((await Order(order)).Receipts.Single().Lots, made.Receipts.Single().Lots));
        await BooksAreRight();
    }

    [Fact]
    public async Task A_count_finds_which_lots_are_short_and_a_move_and_a_write_off_take_the_lot_scanned()
    {
        var order = await Buy(Line(_paint, 8m, 3m), Line(_drill, 2m, 50m));
        await Receive(order, new ReceiveLine(1, 8m, "A-1 x 5; B-2 x 3"), new ReceiveLine(2, 2m, "S1, S2"));

        var count = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.Count)));
        Assert.Equal("scan.lot_needed", await Refused(() => Shelf(count, Scan(Gtin, without: true))));
        await Shelf(count, Scan("PAINT-CASE", "A-1"), Scan(Gtin, "C-3"), Scan("DRILL-1", "S1"));
        var view = (await Counted(count))!;
        Assert.Equal((4m, 5m, -1m), (view.RowOf(_paint.Id, "A-1")!.Scanned, view.RowOf(_paint.Id, "A-1")!.Books, view.RowOf(_paint.Id, "A-1")!.Difference));
        // Lots nobody scanned are said, and stay unless chosen.
        Assert.Equal([("Drill", "S2"), ("Paint", "B-2")], view.Unscanned.Select(u => (u.Item.Name, u.Lot)));
        await Done(count, new NoneLeft(_drill.Id, 1m, "S2"));
        Assert.Equal(("A-1 x 4; B-2 x 3; C-3 x 1", "S1 x 1"), (await Stock(_paint), await Stock(_drill)));

        var bin = await In<WarehouseService, Bin>(async s => await s.AddBinAsync((await s.DefaultAsync()).Id, "A-1"));
        var places = await In<ScanStockService, IReadOnlyList<NamedPlace>>(s => s.PlacesAsync());
        string Code(StockPlace place) => places.Single(p => p.Place == place).Code;
        var move = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.Move)));
        await Shelf(move, Scan(Code(StockPlace.Default)), Scan(Gtin, "B-2"), Scan("DRILL-1", "S1"), Scan(Code(new StockPlace(null, bin.Id))));
        await Done(move);
        var there = await In<InventoryService, List<string>>(async s => [.. (await s.StockByPlaceAsync()).Where(p => p.Place.BinId == bin.Id && p.Quantity != 0m).Select(p => $"{p.Lot} x {p.Quantity:0.####}").Order(StringComparer.Ordinal)]);
        Assert.Equal(["B-2 x 1", "S1 x 1"], there);

        var broken = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.TakeOut)));
        await Shelf(broken, Scan(Gtin, "A-1"));
        await Done(broken);
        Assert.Equal("A-1 x 3; B-2 x 3; C-3 x 1", await Stock(_paint));
        await BooksAreRight();
    }

    [Fact]
    public async Task A_picked_lot_is_the_one_invoiced()
    {
        var bought = await Buy(Line(_paint, 8m, 3m), Line(_bowl, 5m, 1m));
        await Receive(bought, new ReceiveLine(1, 8m, "A-1 x 5; B-2 x 3"), new ReceiveLine(2, 5m));
        var acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        var order = await In<SalesOrderService, SalesOrder>(s => s.CreateAsync(new SaveSalesOrderCommand(acme.Id, Mar5,
            [new SalesLineDraft(_paint.Id, "Paint", 4m, 9m), new SalesLineDraft(_bowl.Id, "Bowl", 1m, 9m)])));
        var pick = await In<ScanPickService, ScanSession>(s => s.StartAsync(order.Id));
        Assert.Equal("scan.lot_needed", await Refused(() => Pick(pick, Scan(Gtin))));
        Assert.Equal("scan.lot_short", await Refused(() => Pick(pick, Scan(Gtin, "Z-9"))));
        // The newer lot is taken first here, whatever is oldest.
        await Pick(pick, Scan($"(02){Gtin}(37)3(10)B-2"), Scan(Gtin, "A-1"), Scan("BOWL-1"));
        Assert.Equal("scan.enough_picked", await Refused(() => Pick(pick, Scan(Gtin, "A-1"))));

        var view = (await In<ScanPickService, PickView?>(s => s.GetAsync(pick.Id)))!;
        Assert.Equal("B-2 x 3; A-1 x 1", view.Numbers.Single().Value);
        await In<ScanPickService, Invoice>(s => s.InvoiceAsync(pick.Id, order.Id, view.Entries,
            new InvoiceFromSourceCommand(Today, [.. view.Lines.Select(l => new InvoiceSourceLine(l.Key, l.Value))], Lots: view.Numbers)));
        Assert.Equal("A-1 x 4", await Stock(_paint));
        await BooksAreRight();
    }

    [Fact]
    public async Task Scans_made_without_a_connection_are_added_once_by_the_same_rules()
    {
        await Receive(await Buy(Line(_bowl, 5m, 1m)), new ReceiveLine(1, 5m));
        var count = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.Count)));
        var lists = await In<ScanOfflineService, OfflineScanLists>(s => s.ListsAsync());
        Assert.Equal(count.Id, Assert.Single(lists.Sessions).Id);
        var paint = lists.Products.Single(p => p.Id == _paint.Id);
        Assert.Equal(("Lot", 4m), (paint.Tracking, paint.Codes.Single(c => c.Unit == "case").Factor));

        // The phone's clock is an hour slow; the scans were made five and four minutes ago by it.
        var phone = _db.Clock.UtcNow.AddHours(-1);
        OfflineScan[] scans =
        [
            new(Guid.NewGuid(), count.Id, "BOWL-1", phone.AddMinutes(-5)), new(Guid.NewGuid(), count.Id, "BOWL-1", phone.AddMinutes(-4)),
            new(Guid.NewGuid(), count.Id, Gtin, phone), new(Guid.NewGuid(), count.Id, Gtin, phone, Lot: "A-1"),
            new(Guid.NewGuid(), count.Id, "(10)A-1", phone), new(Guid.NewGuid(), Guid.NewGuid(), "BOWL-1", phone), new(Guid.NewGuid(), count.Id, "NEW-1", phone),
        ];
        Task<IReadOnlyList<OfflineScanOutcome>> Send() => In<ScanOfflineService, IReadOnlyList<OfflineScanOutcome>>(s => s.AddAsync(scans, phone));
        var outcomes = await Send();
        Assert.Equal(["Added", "Added", "Lot", "Added", "Refused", "Refused", "Added"], outcomes.Select(o => o.Status));
        Assert.Equal("scan.lot_alone", outcomes[4].Code);
        Assert.Equal(outcomes.Select(o => o.Status), (await Send()).Select(o => o.Status));

        var view = (await Counted(count))!;
        Assert.Equal((2m, 1m), (view.RowOf(_bowl.Id)!.Scanned, view.RowOf(_paint.Id, "A-1")!.Scanned));
        Assert.Equal("NEW-1", Assert.Single(view.Unknown).Code);
        // Never from before the list was started, or later than now.
        var entries = await _db.InScope(sp => sp.GetRequiredService<IScanStore>().ListEntriesAsync(count.Id, default));
        Assert.All(entries, e => Assert.InRange(e.At, count.StartedAt, _db.Clock.UtcNow));
        Assert.Equal("scan.too_many_sent", await Refused(() => In<ScanOfflineService, IReadOnlyList<OfflineScanOutcome>>(s => s.AddAsync([.. Enumerable.Repeat(scans[0], 201)], phone))));
        // A wild clock is no reason to lose them.
        Assert.Equal("Added", (await In<ScanOfflineService, IReadOnlyList<OfflineScanOutcome>>(s => s.AddAsync([new(Guid.NewGuid(), count.Id, "BOWL-1", DateTimeOffset.MinValue)], DateTimeOffset.MaxValue))).Single().Status);
    }

    [Fact]
    public async Task Places_scanned_without_a_connection_keep_their_order_and_can_be_sent_twice()
    {
        await Receive(await Buy(Line(_bowl, 5m, 1m)), new ReceiveLine(1, 5m));
        var bin = await In<WarehouseService, Bin>(async s => await s.AddBinAsync((await s.DefaultAsync()).Id, "A-1"));
        var places = await In<ScanStockService, IReadOnlyList<NamedPlace>>(s => s.PlacesAsync());
        string Code(StockPlace place) => places.Single(p => p.Place == place).Code;
        var move = await In<ScanStockService, ScanSession>(s => s.StartAsync(new StartStockScanCommand(ScanPurpose.Move)));
        var now = _db.Clock.UtcNow;
        OfflineScan[] scans = [new(Guid.NewGuid(), move.Id, Code(StockPlace.Default), now), new(Guid.NewGuid(), move.Id, "BOWL-1", now), new(Guid.NewGuid(), move.Id, Code(new StockPlace(null, bin.Id)), now)];
        for (var time = 0; time < 2; time++)
            Assert.All(await In<ScanOfflineService, IReadOnlyList<OfflineScanOutcome>>(s => s.AddAsync(scans, now)), o => Assert.Equal("Added", o.Status));
        await Done(move);
        Assert.Equal(1m, await In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(_bowl.Id)).Where(p => p.Place.BinId == bin.Id).Sum(p => p.Quantity)));
    }
}
