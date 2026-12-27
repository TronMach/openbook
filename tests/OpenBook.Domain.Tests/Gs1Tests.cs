using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;

namespace OpenBook.Domain.Tests;

/// <summary>GS1 labels (L25 I6): what a case's barcode says beside the product.</summary>
public class Gs1Tests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    [Theory]
    [InlineData("(01)09506000134352(17)270331(10)A-1")]
    [InlineData("01095060001343521727033110A-1")]
    [InlineData("]C101095060001343521727033110A-1")]
    [InlineData("]d201095060001343521727033110A-1\u001d")]
    [InlineData("010950600013435210A-1\u001d17270331")]
    [InlineData("010950600013435210A-1\u241d17270331")]
    [InlineData("  (01)09506000134352(15)270201(17)270331(10)A-1 ")]
    public void The_product_lot_and_expiry_are_read_however_the_scanner_gives_them(string text)
    {
        var label = Gs1.Read(text, Today)!;
        Assert.Equal(("09506000134352", "A-1", new DateOnly(2027, 3, 31)), (label.Product, label.Lot, label.ExpiresOn!.Value));
        Assert.Equal(("A-1", null, null), (label.NumberFor(ItemTracking.Lot), label.NumberFor(ItemTracking.Serial), label.NumberFor(ItemTracking.None)));
    }

    [Fact]
    public void Counts_serials_weights_and_labels_without_a_product()
    {
        var pallet = Gs1.Read("(02)09506000134352(37)24(10)B 7(X)", Today)!;
        Assert.Equal((true, 24m, "B 7(X)"), (pallet.Contents, pallet.Count, pallet.Lot));
        Assert.Equal(6m, Gs1.Read("(01)09506000134352(30)6", Today)!.Count);
        // The count of what's inside says nothing on a label that has a number of its own.
        Assert.Null(Gs1.Read("(01)09506000134352(37)6", Today)!.Count);
        Assert.Equal("S-9", Gs1.Read("(01)09506000134352(21)S-9", Today)!.Serial);
        Assert.Equal((1.25m, false), (Gs1.Read("(01)09506000134352(3103)001250", Today)!.Weight, Gs1.Read("(01)09506000134352(3103)001250", Today)!.InPounds));
        Assert.Equal((12.5m, true), (Gs1.Read("0109506000134352" + "3201000125" + "10L", Today)!.Weight, Gs1.Read("0109506000134352" + "3201000125" + "10L", Today)!.InPounds));
        var alone = Gs1.Read("(10)A-1(17)270300", Today)!;
        Assert.Equal((null, "A-1", new DateOnly(2027, 3, 31)), (alone.Product, alone.Lot, alone.ExpiresOn));
    }

    [Theory]
    [InlineData("260101", 2026)]
    [InlineData("760101", 2076)]
    [InlineData("770101", 1977)]
    public void Two_digit_years_are_the_nearest(string date, int year) =>
        Assert.Equal(year, Gs1.Read($"(10)A(17){date}", Today)!.ExpiresOn!.Value.Year);

    [Theory]
    [InlineData("")]
    [InlineData("MUG-1")]
    [InlineData("9506000134352")]                       // an ordinary barcode
    [InlineData("(A) shelf")]
    [InlineData("010950600013435110A-1")]               // wrong check digit: digits like any others
    [InlineData("(01)09506000134351(10)A-1")]
    [InlineData("(01)09506000134352(17)271331")]        // no thirteenth month
    [InlineData("(01)09506000134352(17)270231")]
    [InlineData("(01)09506000134352(10)")]
    [InlineData("(01)09506000134352(10)123456789012345678901")]
    [InlineData("(01)09506000134352(30)0")]
    [InlineData("(00)395011010013000129")]              // a shipment's number: nothing to look up
    [InlineData("]C1019506")]
    public void Anything_else_is_an_ordinary_code(string text) => Assert.Null(Gs1.Read(text, Today));

    [Fact]
    public void Lists_of_lots_are_read_taken_from_and_split_without_losing_any()
    {
        var lots = LotText.Read("A-1 x 3; B x 2 x 1.5", ItemTracking.Lot);
        Assert.Equal([("A-1", 3m), ("B x 2", 1.5m)], lots);
        Assert.Equal([("S1", 1m), ("S2", 1m)], LotText.Read("S1, S2", ItemTracking.Serial));
        Assert.Empty(LotText.Read("A-1 x 3", ItemTracking.None));

        var (taken, left) = LotText.Take(lots, 3.5m);
        Assert.Equal([("A-1", 3m), ("B x 2", 0.5m)], taken);
        Assert.Equal([("B x 2", 1m)], left);
        Assert.Equal([("A-1", 1m), ("B x 2", 1.5m)], LotText.Less(lots, [("a-1", 2m), ("C", 9m)]));

        var many = Enumerable.Range(1, 400).Select(n => ($"LOT-{n:0000}", 2m)).ToList();
        var lines = LotText.Lines(many, ItemTracking.Lot).ToList();
        Assert.True(lines.Count > 1);
        Assert.Equal(many, lines.SelectMany(l => LotText.Read(LotText.Format(l, ItemTracking.Lot), ItemTracking.Lot)));
        // One cut to fit reads as those that are whole.
        var cut = LotText.Read(LotText.Format(many, ItemTracking.Lot), ItemTracking.Lot);
        Assert.Equal(many.Take(cut.Count), cut);
    }

    [Fact]
    public void A_number_cant_hold_what_separates_numbers()
    {
        Assert.Equal("A,1", LotText.One(" A,1 ", ItemTracking.Lot, "Paint"));
        Assert.Equal("lot.separator", Assert.Throws<DomainException>(() => LotText.One("A;1", ItemTracking.Lot, "Paint")).Code);
        Assert.Equal("lot.separator", Assert.Throws<DomainException>(() => LotText.One("A,1", ItemTracking.Serial, "Drill")).Code);
    }
}
