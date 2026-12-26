using System.Text;
using OpenBook.Application.Documents;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>Reading a vendor's CSV or Excel file by its columns (L25 I3), without books.</summary>
public sealed class VendorFileTests
{
    private static VendorFileTable Look(string csv, int? headerRow = null, bool hasHeader = true) => VendorFile.Look(VendorFile.Records(Encoding.UTF8.GetBytes(csv)), headerRow, hasHeader);

    private static VendorFileLines Read(string csv, DocumentKind kind = DocumentKind.VendorInvoice)
    {
        var table = Look(csv);
        return VendorFile.Lines(table, VendorFile.Guess(table), kind);
    }

    [Fact]
    public void Headings_below_a_title_are_found_and_what_was_shipped_counts()
    {
        var table = Look(Fuzz.Seeds.VendorFile);
        Assert.Equal(1, table.HeaderRow);
        Assert.Equal(new VendorFileColumns(0, 1, 2, 3, 4, 5, 6), VendorFile.Guess(table));

        var both = Look("SKU,Qty Ordered,Qty Shipped,Name\nA,5,3,Mug\n");
        Assert.Equal(2, VendorFile.Guess(both).Quantity);
    }

    [Fact]
    public void Lines_keep_their_unit_and_barcode_and_leave_out_totals_and_zeros()
    {
        var read = Read("Item No,UPC,Description,Qty,UOM,Price,Total\nMG-1,36000291452,Mug,2,CS,24.125,48.25\nBW-2,,Bowl,0,EA,3,\n,,,,,,\nTotal,,,,,,48.25\n");
        var line = Assert.Single(read.Lines);
        // The zero the spreadsheet dropped is back, and the cost keeps its third decimal.
        Assert.Equal(new DocumentLineFields("Mug", "MG-1", 2m, 24.125m, 48.25m, "CS", "036000291452"), line);
        Assert.Contains("left out", Assert.Single(read.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_total_is_worked_out_and_a_packing_slip_has_no_costs()
    {
        const string csv = "SKU,Description,Qty,Unit Cost\nA,Mug,3,1.115\n";
        Assert.Equal((1.115m, 3.35m), (Read(csv).Lines[0].UnitPrice, Read(csv).Lines[0].Amount));
        Assert.Equal((null, null), (Read(csv, DocumentKind.PackingSlip).Lines[0].UnitPrice, Read(csv, DocumentKind.PackingSlip).Lines[0].Amount));
    }

    [Fact]
    public void A_figure_that_cant_be_read_is_said_and_never_guessed()
    {
        var read = Read("SKU,Description,Qty,Cost\nA,Mug,two,1\nB,Bowl,-3,1\nC,Plate,4,1\n");
        Assert.Equal([null, 4m], read.Lines.Where(l => l.Sku != "B").Select(l => l.Quantity));
        Assert.Contains("rows 2, 3 ", Assert.Single(read.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void A_barcode_a_spreadsheet_cut_short_is_left_out()
    {
        var read = Read("UPC,Description,Qty,Cost\n1.23E+11,Mug,2,1\n");
        Assert.Null(read.Lines[0].Barcode);
        Assert.Contains("cut them short", Assert.Single(read.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void Too_many_products_are_all_refused_rather_than_some_dropped()
    {
        var rows = string.Concat(Enumerable.Range(1, CapturedDocument.MaxLines + 1).Select(i => $"S{i},Thing {i},1,2\n"));
        var read = Read("SKU,Description,Qty,Cost\n" + rows);
        Assert.Empty(read.Lines);
        Assert.Contains("Split the file", Assert.Single(read.Notes), StringComparison.Ordinal);
        Assert.Equal(CapturedDocument.MaxLines, Read("SKU,Description,Qty,Cost\n" + rows[..rows.LastIndexOf("S201", StringComparison.Ordinal)]).Lines.Count);
    }

    [Fact]
    public void A_file_without_headings_can_still_be_read_but_not_recognised()
    {
        var table = Look("A,Mug,2\nB,Bowl,3\n", hasHeader: false);
        Assert.Null(table.Shape);
        Assert.Equal(["Column 1", "Column 2", "Column 3"], table.Names);
        Assert.Equal(2, VendorFile.Lines(table, new VendorFileColumns(Code: 0, Description: 1, Quantity: 2), DocumentKind.PackingSlip).Lines.Count);
    }

    [Theory]
    [InlineData("1,234.50", 1234.50)]
    [InlineData("1.234,50", 1234.50)]
    [InlineData("$ 12.5", 12.5)]
    [InlineData("1,234", 1234)]
    [InlineData("12,5", 12.5)]
    [InlineData("1.005", 1.005)]
    [InlineData("(3)", -3)]
    [InlineData("3-", -3)]
    [InlineData("1,234,567", 1234567)]
    public void Numbers_are_read_as_vendors_write_them(string text, decimal expected)
    {
        Assert.True(VendorFile.TryNumber(text, out var number));
        Assert.Equal(expected, number);
    }

    [Theory]
    [InlineData("two")]
    [InlineData("-")]
    [InlineData("1.23E+11")]
    [InlineData("999999999999999999")]
    public void What_isnt_a_number_is_refused(string text) => Assert.False(VendorFile.TryNumber(text, out _));

    [Fact]
    public void Columns_must_say_what_the_goods_are_and_cant_be_shared()
    {
        Assert.Equal("vendor_file.product_column", Assert.Throws<DomainException>(() => new VendorFileColumns(Quantity: 1).Check()).Code);
        Assert.Equal("vendor_file.column_twice", Assert.Throws<DomainException>(() => new VendorFileColumns(Code: 1, Quantity: 1).Check()).Code);
        Assert.Equal("vendor_file.column_unknown", Assert.Throws<DomainException>(() => new VendorFileColumns(Code: 4).Check(3)).Code);
    }

    [Theory]
    [InlineData(null, null, 1)]
    [InlineData("EA", null, 1)]
    [InlineData("CS", "case", 12)]
    [InlineData("Cases", "case", 12)]
    [InlineData("case", "case", 12)]
    public void A_printed_unit_is_the_items_unit(string? printed, string? name, int factor) => Assert.Equal((name, (decimal)factor), DocumentUnits.Find(Mug(null), printed));

    [Fact]
    public void A_unit_the_item_doesnt_have_is_unknown()
    {
        Assert.Null(DocumentUnits.Find(Mug(null), "BX"));
        // One "each" of a product counted by the box isn't a box.
        Assert.Null(DocumentUnits.Find(Mug("box"), "EA"));
        Assert.Equal((null, 1m), DocumentUnits.Find(Mug("box"), "bx"));
    }

    private static Item Mug(string? unit) => Item.Create(new ItemDetails("Mug", ItemType.NonInventory, Guid.NewGuid(), 5m, Unit: unit, Units: [new ItemUnit("case", 12m)]));
}
