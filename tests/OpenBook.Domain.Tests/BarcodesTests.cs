using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Domain.Tests;

/// <summary>How scanned codes are compared, and the codes an item may have (L25 I1).</summary>
public sealed class BarcodesTests
{
    [Theory]
    [InlineData("036000291452", "0036000291452", true)]     // UPC-A and the EAN-13 a scanner may send for it
    [InlineData("036000291452", "00036000291452", true)]    // and its GTIN-14
    [InlineData("036000291452", "10036000291459", false)]   // a case of them is another code
    [InlineData("036000291453", "0036000291453", false)]    // a wrong check digit: not a retail code, so compared as text
    [InlineData("mug-1", " MUG-1 ", true)]
    [InlineData("01234565", "012345000065", false)]         // eight digits: EAN-8 or UPC-E, nobody can tell
    [InlineData("123", "0123", false)]
    [InlineData("", "", false)]
    [InlineData(null, "1", false)]
    public void Codes_are_the_same_however_a_retail_code_is_written(string? a, string? b, bool same)
    {
        Assert.Equal(same, Barcodes.Same(a, b));
        Assert.Equal(same, Barcodes.Same(b, a));
    }

    [Fact]
    public void Every_way_of_writing_a_code_is_looked_for_and_no_digits_are_lost()
    {
        Assert.Equal(["036000291452", "0036000291452", "00036000291452"], Barcodes.Forms(" 036000291452 "));
        Assert.Equal(["00036000291452", "036000291452", "0036000291452"], Barcodes.Forms("00036000291452"));
        Assert.Equal(["4006381333931", "04006381333931"], Barcodes.Forms("4006381333931"));
        Assert.Equal(["10036000291459"], Barcodes.Forms("10036000291459"));
        Assert.Equal(["MUG/1"], Barcodes.Forms("MUG/1"));
        Assert.All(Barcodes.Forms("036000291452"), f => Assert.Equal("00036000291452", Barcodes.Key(f)));
    }

    private static readonly Guid Income = Guid.NewGuid();

    private static ItemDetails Details(string? barcode = null, IReadOnlyList<ItemUnit>? units = null, IReadOnlyList<ItemBarcode>? others = null) =>
        new("Mug", ItemType.NonInventory, Income, 5m, Barcode: barcode, Units: units, OtherBarcodes: others);

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    [Fact]
    public void An_item_is_found_by_any_of_its_codes_with_the_unit_each_is_for()
    {
        var mug = Item.Create(Details("036000291452", [new("case", 12m, null, "CASE-1")], [new("OLD-1"), new("CASE-2", "CASE")]));

        Assert.Equal(new ItemCode("036000291452", null), mug.FindCode("0036000291452"));
        Assert.Equal(new ItemCode("CASE-1", "case"), mug.FindCode("case-1"));
        Assert.Equal(new ItemCode("CASE-2", "case"), mug.FindCode("CASE-2"));   // the unit's own spelling is kept
        Assert.Null(mug.FindCode("CASE-3"));
        Assert.True(mug.HasBaseCode("old-1"));
        Assert.False(mug.HasBaseCode("CASE-2"));

        // Null leaves them, an empty list removes them.
        mug.Update(mug.Details() with { OtherBarcodes = null });
        Assert.Equal(2, mug.OtherBarcodes.Count);
        mug.Update(mug.Details() with { OtherBarcodes = [] });
        Assert.Empty(mug.OtherBarcodes);
    }

    [Fact]
    public void A_code_means_one_thing_and_its_unit_must_exist()
    {
        Assert.Equal("item.barcode_taken", Code(() => Item.Create(Details("A-1", others: [new("a-1")]))));
        Assert.Equal("item.barcode_taken", Code(() => Item.Create(Details("036000291452", others: [new("0036000291452")]))));
        Assert.Equal("item.barcode_taken", Code(() => Item.Create(Details(others: [new("A-1"), new("A-1")]))));
        Assert.Equal("item.barcode_invalid", Code(() => Item.Create(Details(others: [new("A;1")]))));
        Assert.Equal("item.barcode_required", Code(() => Item.Create(Details(others: [new(" ")]))));
        Assert.Equal("item.barcode_unit", Code(() => Item.Create(Details(others: [new("A-1", "case")]))));
        Assert.Equal("item.too_many_barcodes", Code(() => Item.Create(Details(others: [.. Enumerable.Range(0, 21).Select(n => new ItemBarcode($"A-{n}"))]))));

        var mug = Item.Create(Details(units: [new("case", 12m)], others: [new("A-1", "case")]));
        Assert.Equal("item.barcode_unit", Code(() => mug.Update(mug.Details() with { Units = [] })));
    }

    [Fact]
    public void Merging_takes_the_codes_the_kept_item_can_use()
    {
        var kept = Item.Create(Details(units: [new("case", 12m, null, "C-1")]));
        var merged = Item.Create(Details("M-1", [new("case", 12m, null, "C-2"), new("box", 6m, null, "B-1")], [new("M-2")]));
        kept.TakeCodesOf(merged);

        Assert.Equal("M-1", kept.Barcode);
        Assert.Equal([new ItemBarcode("C-2", "case"), new ItemBarcode("M-2")], kept.OtherBarcodes);
        // No "box" on the kept one: the code stays where it was.
        Assert.Equal([new ItemCode("B-1", "box")], merged.Codes);
    }
}
