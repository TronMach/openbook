using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Documents;
using OpenBook.Application.Inventory;
using OpenBook.Application.Lists;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>A vendor's CSV or Excel file in the inbox (L25 I3): columns remembered, units kept, products made from its lines.</summary>
public sealed class VendorFileDocumentTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private const string Odd = "Ref,What,Num,Per,Each Cost\nMG-1,Mug,2,CS,24\n";
    private static readonly VendorFileColumns OddColumns = new(Code: 0, Description: 1, Quantity: 2, Unit: 3, Cost: 4);

    private readonly LedgerDatabase _db = new();
    private Vendor _vendor = null!;
    private Item _mug = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        var sales = await _db.CreateAccount("Sales", AccountType.Income, "4000");
        _vendor = await Vendor("Parts Supply Co");
        _mug = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Mug", ItemType.Inventory, sales.Id, 9m, PurchaseCost: 2m, Barcode: "036000291452", Units: [new("case", 12m, null, "MUG-CASE")])));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Vendor> Vendor(string name) => In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails(name)));

    private Task<CapturedDocument> Upload(string csv, DocumentKind kind = DocumentKind.VendorInvoice, string name = "file.csv") =>
        In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(kind, name, new MemoryStream(Encoding.UTF8.GetBytes(csv)), useClaude: false));

    private Task<CapturedDocument> Read(CapturedDocument document, VendorFileColumns columns, Guid? vendorId) =>
        In<DocumentCaptureService, CapturedDocument>(s => s.ReadColumnsAsync(document.Id, new ReadColumnsCommand(columns, vendorId)));

    /// <summary>Saves the document as checked, on this vendor, order and date.</summary>
    private Task<CapturedDocument> Check(CapturedDocument d, PurchaseOrder? order = null, string? unit = null) =>
        In<DocumentCaptureService, CapturedDocument>(s => s.ReviewAsync(d.Id, new DocumentReview(d.Party, _vendor.Id, null, "INV-1", Mar1, null, null, order?.Id, null, null, null, null,
            [.. d.Lines.Select(l => new DocumentReviewLine(l.Description, l.Sku, l.Quantity, l.UnitPrice, l.Amount, l.ItemId, unit ?? l.Unit, l.Barcode))])));

    private Task<PurchaseOrder> Order(decimal quantity, decimal cost, string? unit) =>
        In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(_vendor.Id, Mar1, [new(_mug.Id, null, null, quantity, cost, unit)])));

    private Task<IReadOnlyList<Item>> Make(CapturedDocument d, MakeProductsCommand command) => In<DocumentProductService, IReadOnlyList<Item>>(s => s.MakeAsync(d.Id, command));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<DomainException>(action)).Code;

    [Fact]
    public async Task Known_headings_are_read_at_once_and_marked_to_check()
    {
        var document = await Upload("Item No,UPC,Description,Qty,UOM,Price\nMG-1,36000291452,Blue mug,2,CS,24\nNEW-1,,Vase,1,EA,7\n");
        Assert.Equal(DocumentReadMethods.Headings, document.ReadBy);
        Assert.True(DocumentCaptureService.NeedsColumns(document));
        Assert.Equal((_mug.Id, "CS", 48m), (document.Lines[0].ItemId, document.Lines[0].Unit, document.Lines[0].Amount));
        Assert.Null(document.Lines[1].ItemId);
    }

    [Fact]
    public async Task A_cases_barcode_counts_cases_when_the_file_names_no_unit()
    {
        var document = await Upload("Barcode,Description,Qty,Price\nMUG-CASE,Mug,2,24\n");
        Assert.Equal((_mug.Id, "case"), (document.Lines[0].ItemId, document.Lines[0].Unit));
    }

    [Fact]
    public async Task Chosen_columns_are_remembered_for_the_vendors_next_file()
    {
        var first = await Upload(Odd);
        Assert.NotEqual(DocumentReadMethods.Columns, first.ReadBy);
        first = await Read(first, OddColumns, _vendor.Id);
        Assert.Equal((DocumentReadMethods.Columns, _vendor.Id, "CS"), (first.ReadBy, first.VendorId, first.Lines.Single().Unit));

        var next = await Upload("Ref,What,Num,Per,Each Cost\nMG-1,Mug,5,CS,25\n");
        Assert.Equal((DocumentReadMethods.Columns, _vendor.Id), (next.ReadBy, next.VendorId));
        Assert.Equal((5m, 25m, 125m), (next.Lines.Single().Quantity, next.Lines.Single().UnitPrice, next.Lines.Single().Amount));
        Assert.False(DocumentCaptureService.NeedsColumns(next));
        Assert.True((await In<DocumentCaptureService, VendorFileView>(s => s.ColumnsAsync(next.Id))).Remembered);

        // Choosing again changes the one layout, and it's in the vendor's history.
        await Read(next, OddColumns with { Unit = null }, _vendor.Id);
        Assert.Null((await _db.InDb(db => db.VendorFileLayouts.SingleAsync())).UnitColumn);
        Assert.Equal(2, await _db.InDb(db => db.AuditRecords.CountAsync(a => a.EntityId == _vendor.Id && a.After!.Contains("FileColumns"))));
    }

    [Fact]
    public async Task An_Excel_file_is_read_with_its_numbers_as_barcodes()
    {
        static string Text(string cell, string text) => $"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
        var book = Fuzz.Seeds.Workbook(sheet: "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
            + $"<row r=\"1\">{Text("A1", "UPC")}{Text("B1", "Description")}{Text("C1", "Qty")}{Text("D1", "Price")}</row>"
            // Excel keeps a barcode as a number, without its leading zero.
            + $"<row r=\"2\"><c r=\"A2\"><v>36000291452</v></c>{Text("B2", "A mug")}<c r=\"C2\"><v>3</v></c><c r=\"D2\"><v>2.125</v></c></row></sheetData></worksheet>");
        var document = await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.VendorInvoice, "list.xlsx", new MemoryStream(book)));
        var line = Assert.Single(document.Lines);
        Assert.Equal((_mug.Id, "036000291452", 3m, 2.125m), (line.ItemId, line.Barcode, line.Quantity, line.UnitPrice));

        // One it can't make sense of still opens, to choose its columns.
        var unknown = await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.VendorInvoice, "other.xlsx", new MemoryStream(Fuzz.Seeds.Workbook())));
        Assert.Empty(unknown.Lines);
        Assert.True(DocumentCaptureService.NeedsColumns(unknown));
        Assert.Contains("Customer", (await In<DocumentCaptureService, VendorFileView>(s => s.ColumnsAsync(unknown.Id))).Table.Names);
    }

    [Fact]
    public async Task Headings_two_vendors_share_say_nothing_about_who_sent_the_file()
    {
        var other = await Vendor("Other Goods");
        await Read(await Upload(Odd), OddColumns, _vendor.Id);
        await Read(await Upload(Odd + "X,Y,1,EA,1\n"), OddColumns, other.Id);
        var next = await Upload(Odd + "Z,Y,1,EA,1\n");
        Assert.Null(next.VendorId);
        Assert.NotEqual(DocumentReadMethods.Columns, next.ReadBy);

        // Merged, they are one vendor again.
        await _db.InScope(sp => sp.GetRequiredService<MergeService>().MergeVendorsAsync(other.Id, _vendor.Id));
        Assert.Equal(_vendor.Id, (await Upload(Odd + "W,Y,1,EA,1\n")).VendorId);
    }

    [Fact]
    public async Task Only_a_vendors_table_has_columns()
    {
        var text = await Upload("Packing slip", DocumentKind.PackingSlip, "slip.txt");
        Assert.Equal("vendor_file.not_a_table", await Refused(() => Read(text, OddColumns, null)));
    }

    [Theory]
    [InlineData("CS", 2, "case", 2)]
    [InlineData("EA", 24, "case", 2)]
    [InlineData("CS", 2, null, 24)]
    public async Task A_delivery_counts_in_the_orders_unit(string unit, int shipped, string? orderUnit, int received)
    {
        var order = await Order(100m, 2m, orderUnit);
        var document = await Upload($"UPC,Description,Qty,UOM\n036000291452,Mug,{shipped},{unit}\n", DocumentKind.PackingSlip);
        await Check(document, order);
        var after = await In<DocumentConversionService, PurchaseOrder>(s => s.ReceiveAsync(document.Id, Mar1));
        Assert.Equal(received, after.Received[1]);
    }

    [Fact]
    public async Task Units_that_dont_come_out_even_or_arent_known_are_refused()
    {
        var order = await Order(5m, 24m, "case");
        var document = await Upload("UPC,Description,Qty,UOM\n036000291452,Mug,7,EA\n", DocumentKind.PackingSlip);
        await Check(document, order);
        Assert.Equal("document.unit_not_exact", await Refused(() => In<DocumentConversionService, PurchaseOrder>(s => s.ReceiveAsync(document.Id, Mar1))));
        await Check(document, order, unit: "PLT");
        Assert.Equal("document.unit_unknown", await Refused(() => In<DocumentConversionService, PurchaseOrder>(s => s.ReceiveAsync(document.Id, Mar1))));
        Assert.Empty((await In<PurchaseOrderService, PurchaseOrder?>(s => s.GetAsync(order.Id)))!.Receipts);
    }

    [Fact]
    public async Task A_bill_for_cases_brings_in_single_ones()
    {
        var document = await Upload("UPC,Description,Qty,UOM,Price\n036000291452,Mug,2,CS,24\n");
        await Check(document);
        var bill = await In<DocumentConversionService, Bill>(s => s.MakeBillAsync(document.Id, new DocumentAccounts()));
        Assert.Equal((48m, "case"), (bill.Total, bill.Lines.Single().UnitName));
        Assert.Equal(24m, await In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(_mug.Id)).Sum(p => p.Quantity)));
    }

    [Fact]
    public async Task A_scanned_deliverys_slip_is_counted_in_its_own_unit()
    {
        var order = await Order(100m, 2m, null);
        var document = await Upload("UPC,Description,Qty,UOM\n036000291452,Mug,2,CS\n", DocumentKind.PackingSlip);
        await Check(document, order);
        var session = await In<ScanReceivingService, ScanSession>(s => s.StartAsync(new StartReceivingCommand(null, document.Id, null)));
        Assert.Equal(24m, (await In<ScanReceivingService, ReceivingView?>(s => s.GetAsync(session.Id)))!.RowOf(_mug.Id)!.OnSlip);
    }

    [Fact]
    public async Task Products_are_made_from_the_lines_that_have_none()
    {
        var document = await Upload("Item No,UPC,Description,Qty,UOM,Price\nVS-1,10614141000415,Vase,2,CS,30\nVS-1,10614141000415,Vase,1,CS,30\nBX-9,,Gift box,3,CS,8\nMG-1,036000291452,Mug,1,EA,2\n");
        await Check(document);
        var offered = await In<DocumentProductService, IReadOnlyList<NewProduct>>(s => s.ProposeAsync(document.Id));
        Assert.Equal(["Vase", "Gift box"], offered.Select(p => p.Name));
        Assert.Equal([1, 2], offered[0].Lines);
        Assert.Equal(("case", 30m), (offered[0].Unit, offered[0].Cost));

        var made = await Make(document, new MakeProductsCommand(
            [new(1, "Vase", offered[0].Barcode, 30m, PerUnit: 6m), new(3, "Gift box", null, 8m)], Category: "Gifts", Unit: "each", MarkupPercent: 50m));

        // Six in a case: stock counts vases, and the case's code is the case's.
        Assert.Equal((5m, 7.5m, "each", null, "Gifts", _vendor.Id), (made[0].PurchaseCost, made[0].Rate, made[0].Unit, made[0].Barcode, made[0].Category, made[0].PreferredVendorId));
        Assert.Equal(new ItemUnit("case", 6m, null, "10614141000415"), Assert.Single(made[0].Units));
        // Nobody said how many are in the other's case, so the case is what's counted.
        Assert.Equal((8m, "case"), (made[1].PurchaseCost, made[1].Unit));

        document = (await In<DocumentCaptureService, CapturedDocument?>(s => s.GetAsync(document.Id)))!;
        Assert.Equal([made[0].Id, made[0].Id, made[1].Id, _mug.Id], document.Lines.Select(l => l.ItemId!.Value));
        var bill = await In<DocumentConversionService, Bill>(s => s.MakeBillAsync(document.Id, new DocumentAccounts()));
        Assert.Equal(116m, bill.Total);
        Assert.Equal(18m, await In<InventoryService, decimal>(async s => (await s.StockByPlaceAsync(made[0].Id)).Sum(p => p.Quantity)));

        // The vendor's own codes are known from now on.
        Assert.Contains(await In<DocumentCaptureService, IReadOnlyList<LearnedItemCode>>(s => s.ItemCodesAsync(_vendor.Id)), c => c.ItemName == "Vase");
    }

    [Fact]
    public async Task All_the_products_are_made_or_none()
    {
        var document = await Upload("SKU,Description,Qty,Price\nA-1,Vase,2,3\nB-1,Jug,1,4\n");
        Assert.Equal("item.name_taken", await Refused(() => Make(document, new MakeProductsCommand([new(1, "Vase"), new(2, "Mug")]))));
        Assert.Equal("item.name_taken", await Refused(() => Make(document, new MakeProductsCommand([new(1, "Vase"), new(2, "vase")]))));
        Assert.Equal("item.barcode_taken", await Refused(() => Make(document, new MakeProductsCommand([new(1, "Vase"), new(2, "Jug", "0036000291452")]))));
        Assert.Equal("document_products.none", await Refused(() => Make(document, new MakeProductsCommand([]))));
        Assert.Equal(1, await _db.InDb(db => db.Items.CountAsync()));

        await Make(document, new MakeProductsCommand([new(1, "Vase")]));
        Assert.Equal("document_products.changed", await Refused(() => Make(document, new MakeProductsCommand([new(1, "Vase again")]))));
    }
}
