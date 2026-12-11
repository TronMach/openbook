using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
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
/// Returns (L17 W5): customers' return authorizations, received into stock or written off, each receipt making its credit
/// memo less the restocking fee; and goods sent back to vendors the same way, each shipment making the vendor credit.
/// </summary>
public sealed class ReturnsTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar10 = new(2026, 3, 10);
    private static readonly DateOnly End = new(2026, 12, 31);

    private readonly LedgerDatabase _db = new();
    private Guid _sales;
    private Customer _acme = null!;
    private Vendor _supplier = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _supplier = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Widget Works")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    // A widget bought at 4.00 and sold at 10.00; 10 on hand unless asked otherwise.
    private async Task<Item> Widget(decimal onHand = 10m)
    {
        var item = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _sales, 10m, "Widget, blue", PurchaseCost: 4m,
            PreferredVendorId: _supplier.Id)));
        if (onHand > 0m)
            await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(Mar1, [new(item.Id, onHand, 4m)])));
        return item;
    }

    private async Task<decimal> Balance(Guid accountId) =>
        (await _db.InScope(sp => sp.GetRequiredService<ReportLedger>().LinesAsync(ReportBasis.Accrual, null, End))).Where(l => l.AccountId == accountId).Sum(l => l.Amount);

    private async Task<Guid> AccountNamed(string name) =>
        (await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync())).FindByFullName(name)!.Id;

    private async Task<decimal> OnHand(Item item) => (await In<InventoryService, StockLevel?>(s => s.StockForAsync(item.Id)))?.Quantity ?? 0m;

    private Task<int> Problems() => In<BooksCheckService, int>(async s => (await s.RunAsync()).Problems);

    private Task<ReturnAuthorization> Authorize(Invoice? invoice, IReadOnlyList<SalesLineDraft> lines, decimal fee = 0m) =>
        In<ReturnService, ReturnAuthorization>(s => s.CreateAsync(new SaveReturnCommand(_acme.Id, Mar10, lines, "Damaged in transit", invoice?.Id,
            CustomerReference: "THEIR-55", RestockingFeePercent: fee)));

    [Fact]
    public async Task Goods_back_in_stock_or_written_off_make_the_credit_memo_less_the_fee()
    {
        var widget = await Widget();
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 5m, 10m)])));
        Assert.Equal(20m, await Balance(widget.CostAccountId!.Value));

        // From the invoice: its line at its price; no more than it sold, counting its other returns.
        var line = (await In<ReturnService, IReadOnlyList<ReturnableLine>>(s => s.ReturnableAsync(invoice.Id))).Single();
        Assert.Equal(5m, line.Returnable);
        var authorization = await Authorize(invoice, [line.Line.ToDraft() with { Quantity = 3m }], fee: 10m);
        Assert.Equal(("RA-1001", 30m, ReturnStatus.Open), (authorization.Number, authorization.Total, authorization.Status));
        Assert.Equal(2m, (await In<ReturnService, IReadOnlyList<ReturnableLine>>(s => s.ReturnableAsync(invoice.Id))).Single().Returnable);
        Assert.Equal("return.more_than_sold", await Refused(() => Authorize(invoice, [line.Line.ToDraft() with { Quantity = 3m }])));
        Assert.Equal("return.reason_required", await Refused(() => In<ReturnService, ReturnAuthorization>(s =>
            s.CreateAsync(new SaveReturnCommand(_acme.Id, Mar10, [line.Line.ToDraft() with { Quantity = 1m }], " ", invoice.Id)))));

        // Two back on the shelf, one damaged: credited 30 less 10%, the damaged one's cost moved to shrinkage.
        var credit = await In<ReturnService, CreditMemo>(s => s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10, [new ReceivedLine(1, 2m, 1m)])));
        Assert.Equal(27m, credit.Total);
        Assert.Equal([(20m, false), (10m, true), (-3m, false)], credit.Lines.Where(l => l.Kind == SalesLineKind.Item).OrderBy(l => l.LineNumber).Select(l => (l.Amount, l.WriteOff)).ToArray());
        Assert.Contains("Return RA-1001 (your ref. THEIR-55): Damaged in transit", credit.Memo);
        Assert.Equal(authorization.Id, credit.ReturnAuthorizationId);
        Assert.Equal(7m, await OnHand(widget));
        Assert.Equal(8m, await Balance(widget.CostAccountId!.Value));
        // The opening stock's adjustment credited shrinkage 40.00; the damaged one's cost comes on top.
        Assert.Equal(-36m, await Balance(await AccountNamed(InventoryAccounts.ShrinkageName)));
        Assert.Equal(-3m, await Balance(await AccountNamed(ItemService.RestockingFeeAccountName)));
        Assert.Equal(ReturnStatus.Closed, (await In<ReturnService, ReturnAuthorization?>(s => s.GetAsync(authorization.Id)))!.Status);
        Assert.Equal(0, await Problems());

        // Prices and wording may change on the credit memo; what came back may not.
        var drafts = SalesLine.Drafts(credit.Lines);
        Assert.Equal("creditmemo.from_return", await Refused(() => In<CreditService, CreditMemo>(s => s.ChangeCreditMemoAsync(credit.Id,
            new ChangeCreditMemoCommand(Mar10, [.. drafts.Select(d => d.WriteOff ? d with { WriteOff = false } : d)], "Not damaged after all")))));
        await In<CreditService, CreditMemo>(s => s.ChangeCreditMemoAsync(credit.Id, new ChangeCreditMemoCommand(Mar10, drafts, "Typo", Memo: "Thanks for letting us know")));

        // Voiding it puts the goods back on the return, waiting.
        await In<CreditService, CreditMemo>(s => s.VoidCreditMemoAsync(credit.Id, "Wrong customer"));
        Assert.Equal(ReturnStatus.Open, (await In<ReturnService, ReturnAuthorization?>(s => s.GetAsync(authorization.Id)))!.Status);
        Assert.Equal((5m, 20m, -40m), (await OnHand(widget), await Balance(widget.CostAccountId!.Value), await Balance(await AccountNamed(InventoryAccounts.ShrinkageName))));
        Assert.Equal(0, await Problems());
    }

    [Fact]
    public async Task A_return_on_its_own_comes_back_in_parts_and_closes_for_the_rest()
    {
        var widget = await Widget();
        var authorization = await Authorize(null, [new SalesLineDraft(widget.Id, null, 4m, 0m, AutoPrice: true)]);
        Assert.Equal(40m, authorization.Total);

        var first = await In<ReturnService, CreditMemo>(s => s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10, [new ReceivedLine(1, 1m)])));
        Assert.Equal(10m, first.Total);
        Assert.Equal(11m, await OnHand(widget));
        Assert.Equal("return.exceeds_remaining", await Refused(() => In<ReturnService, CreditMemo>(s =>
            s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10, [new ReceivedLine(1, 2m, 2m)])))));
        Assert.Equal("return.received", await Refused(() => In<ReturnService, ReturnAuthorization>(s => s.UpdateAsync(authorization.Id,
            new SaveReturnCommand(_acme.Id, Mar10, [new SalesLineDraft(widget.Id, null, 1m, 10m)], "Changed")))));
        var progress = await In<ReturnService, ReturnProgress>(s => s.ProgressAsync(authorization.Id));
        Assert.Equal(3m, progress.Remaining[1]);

        // The rest won't come: closed, and nothing more can be received.
        Assert.Equal(ReturnStatus.Closed, (await In<ReturnService, ReturnAuthorization>(s => s.CloseAsync(authorization.Id))).Status);
        Assert.Equal("return.not_open", await Refused(() => In<ReturnService, CreditMemo>(s => s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10)))));

        // One nothing came back on is cancelled.
        var other = await Authorize(null, [new SalesLineDraft(widget.Id, null, 1m, 10m)]);
        Assert.Equal("RA-1002", other.Number);
        Assert.Equal(ReturnStatus.Cancelled, (await In<ReturnService, ReturnAuthorization>(s => s.CloseAsync(other.Id))).Status);
        Assert.Equal(0, await Problems());
    }

    [Fact]
    public async Task Drop_shipped_goods_go_back_to_the_vendor_not_into_stock()
    {
        var widget = await Widget(onHand: 0m);
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 2m, 10m, DropShip: true)])));
        var line = (await In<ReturnService, IReadOnlyList<ReturnableLine>>(s => s.ReturnableAsync(invoice.Id))).Single();
        var authorization = await Authorize(invoice, [line.Line.ToDraft()]);
        Assert.True(authorization.Lines.Single().DropShip);
        Assert.Equal("return.write_off_line", await Refused(() => In<ReturnService, CreditMemo>(s =>
            s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10, [new ReceivedLine(1, 1m, 1m)])))));

        var credit = await In<ReturnService, CreditMemo>(s => s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(Mar10)));
        Assert.True(credit.Lines.Single(l => l.Kind == SalesLineKind.Item).DropShip);
        Assert.Equal((0m, 0m), (await OnHand(widget), await Balance(widget.CostAccountId!.Value)));

        // The vendor takes them back from the customer: their credit comes off cost of goods sold.
        var vendorReturn = await In<VendorReturnService, VendorReturn>(s => s.CreateAsync(new SaveVendorReturnCommand(_supplier.Id, Mar10,
            [new VendorReturnLineDraft(widget.Id, 2m, 4m, DropShip: true)], "Customer sent them back")));
        var vendorCredit = await In<VendorReturnService, VendorCredit>(s => s.ShipAsync(vendorReturn.Id, new ShipVendorReturnCommand(Mar10)));
        Assert.True(vendorCredit.Lines.Single().DropShip);
        Assert.Equal((0m, -8m), (await OnHand(widget), await Balance(widget.CostAccountId!.Value)));
        Assert.Equal(0, await Problems());
    }

    [Fact]
    public async Task Any_credit_memo_line_can_keep_goods_out_of_stock_but_no_sale_can()
    {
        var widget = await Widget();
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 1m, 10m)])));
        var credit = await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, Mar10,
            [new SalesLineDraft(widget.Id, "Customer kept the dented one", 1m, 5m, WriteOff: true)])));
        Assert.True(credit.Lines.Single().WriteOff);
        Assert.Equal((9m, 0m, -36m), (await OnHand(widget), await Balance(widget.CostAccountId!.Value), await Balance(await AccountNamed(InventoryAccounts.ShrinkageName))));

        Assert.Equal("sales.write_off_not_return", await Refused(() => In<InvoiceService, Invoice>(s => s.CreateAsync(
            new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(widget.Id, null, 1m, 10m, WriteOff: true)])))));
        var service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Fitting", ItemType.Service, _sales, 50m)));
        Assert.Equal("sales.write_off_item", await Refused(() => In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, Mar10,
            [new SalesLineDraft(service.Id, null, 1m, 50m, WriteOff: true)])))));
        Assert.Equal(0, await Problems());
    }

    [Fact]
    public async Task Goods_sent_back_to_a_vendor_make_the_vendor_credit_less_their_fee()
    {
        var widget = await Widget(onHand: 0m);
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_supplier.Id, Mar1,
            [new BillLineDraft(Guid.Empty, 40m, null, widget.Id, 10m)])));
        Assert.Equal(10m, await OnHand(widget));

        var returnable = (await In<VendorReturnService, IReadOnlyList<ReturnableBillLine>>(s => s.ReturnableAsync(bill.Id))).Single();
        Assert.Equal(10m, returnable.Returnable);
        var vendorReturn = await In<VendorReturnService, VendorReturn>(s => s.CreateAsync(new SaveVendorReturnCommand(_supplier.Id, Mar10,
            [new VendorReturnLineDraft(widget.Id, 4m, 4m)], "Wrong colour", bill.Id, VendorReference: "VRA-881", RestockingFeePercent: 15m)));
        Assert.Equal(("VR-1001", 16m), (vendorReturn.Number, vendorReturn.Total));
        Assert.Equal("return.more_than_sold", await Refused(() => In<VendorReturnService, VendorReturn>(s => s.CreateAsync(new SaveVendorReturnCommand(_supplier.Id, Mar10,
            [new VendorReturnLineDraft(widget.Id, 7m, 4m)], "Too many", bill.Id)))));

        // Three go now: 12.00 credited less 15%; the stock leaves at its cost.
        var first = await In<VendorReturnService, VendorCredit>(s => s.ShipAsync(vendorReturn.Id, new ShipVendorReturnCommand(Mar10, [new ShippedLine(1, 3m)], "CM-1")));
        Assert.Equal(10.20m, first.Total);
        Assert.Equal(7m, await OnHand(widget));
        Assert.Equal(1.80m, await Balance(await AccountNamed(PurchaseAccounts.RestockingFeesPaidName)));
        Assert.Equal(ReturnStatus.Open, (await In<VendorReturnService, VendorReturn?>(s => s.GetAsync(vendorReturn.Id)))!.Status);

        // The last one closes it; voiding that credit opens it again.
        var last = await In<VendorReturnService, VendorCredit>(s => s.ShipAsync(vendorReturn.Id, new ShipVendorReturnCommand(Mar10)));
        Assert.Equal(6m, await OnHand(widget));
        Assert.Equal(ReturnStatus.Closed, (await In<VendorReturnService, VendorReturn?>(s => s.GetAsync(vendorReturn.Id)))!.Status);
        await In<VendorCreditService, VendorCredit>(s => s.VoidAsync(last.Id, "Vendor refused it"));
        Assert.Equal(ReturnStatus.Open, (await In<VendorReturnService, VendorReturn?>(s => s.GetAsync(vendorReturn.Id)))!.Status);
        Assert.Equal(7m, await OnHand(widget));
        Assert.Equal(0, await Problems());
    }
}
