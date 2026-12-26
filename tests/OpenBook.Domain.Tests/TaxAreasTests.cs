using OpenBook.Domain.Common;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Domain.Tests;

/// <summary>Sales tax by address: the rate and boundary files Streamlined Sales Tax states publish, as its Technology Guide lays them out.</summary>
public sealed class TaxAreasTests
{
    private static readonly DateOnly Dec26 = new(2026, 12, 26);
    private static readonly DateOnly KeepFrom = new(2025, 1, 1);

    private const string Rates =
        "13,45,13,0.0400,0.0400,0.0000,0.0000,20040101,29991231\n" +
        "13,00,121,0.0300,0.0300,0.0300,0.0300,20040101,20261231\n" +
        "13,00,121,0.0325,0.0325,0.0300,0.0300,20270101,29991231\n" +
        "13,00,089,0.0300,0.0200,0.0300,0.0300,20040101,29991231\n" +
        "13,01,04000,0.0190,0.0190,0.0000,0.0000,20200101,29991231\n" +
        "13,63,00077,0.0100,0.0100,0.0100,0.0100,20200101,29991231\n" +
        "13,00,121,0.0200,0.0200,0.0200,0.0200,19990101,20031231\n";

    /// <summary>A boundary row: 18 fields to the first ZIP, then as the guide has them.</summary>
    internal static string Row(string type, string low, string lowExt, string high, string highExt, string county, string place, string districts = "", string reporting = "", string from = "20200101", string to = "29991231", string state = "13") =>
        string.Join(',', new[] { type, from, to }.Concat(Enumerable.Repeat("", 14)).Concat([low, lowExt, high, highExt, reporting, state, "13", county, place, "", "", ""])) + districts + "\n";

    private static readonly string Boundaries =
        Row("Z", "30303", "", "30303", "", "121", "04000", ",SC,00077,63", "A1") +
        Row("Z", "30030", "", "30030", "", "089", "") +
        Row("4", "30303", "0001", "30303", "4999", "121", "04000", ",SC,00077,63", "A1") +
        Row("4", "30303", "5000", "30303", "9999", "121", "04000", ",SC,00077,63", "A1") +
        Row("4", "30030", "0001", "30030", "2000", "089", "") +
        Row("4", "30030", "2001", "30030", "3000", "121", "", "", "B2") +
        Row("4", "30030", "2001", "30030", "3000", "089", "04000", from: "20100101", to: "20191231") +
        "A,20200101,29991231,1,,99,B,PEACHTREE,ST,,,,,,ATLANTA,30303,,,,,,,13,13,121,04000,,,\n";

    private static TaxAreas Read(string? rates = null, string? boundaries = null) =>
        TaxAreas.Read(new StringReader(rates ?? Rates), new StringReader(boundaries ?? Boundaries), KeepFrom);

    [Fact]
    public void A_zip_code_gets_every_jurisdiction_that_taxes_it()
    {
        var areas = Read();
        Assert.Equal(("GA", 2, 1), (areas.State, areas.Zips, areas.ByAddress));
        // The two halves of 30303 are in the same jurisdictions, so they're one range; the span that ended in 2019 is gone.
        Assert.Equal(3, areas.Plus4Ranges);

        var atlanta = areas.Find("30303-1234", Dec26, withinState: true)!;
        Assert.Equal([("GA:S", 4m), ("GA:C:121", 3m), ("GA:P:04000", 1.9m), ("GA:D:63:00077", 1m)], atlanta.Areas.Select(a => (a.Area.Key("GA"), a.Percent)));
        Assert.Equal((9.9m, true, false, "A1"), (atlanta.Total, atlanta.ByPlus4, atlanta.NeedsPlus4, atlanta.ReportingCode));
        Assert.Equal(10.15m, areas.Find("30303", new DateOnly(2027, 1, 1), true)!.Total);
        Assert.Null(areas.Find("90210", Dec26, true));
        Assert.Null(areas.Find("3030", Dec26, true));
        Assert.Null(areas.Find(null, Dec26, true));
    }

    [Fact]
    public void A_zip_code_that_crosses_a_line_asks_for_its_last_four_digits()
    {
        var areas = Read();
        // DeKalb charges 7% from inside the state and 6% on what's shipped in.
        Assert.Equal(6m, areas.Find("300301000", Dec26, withinState: false)!.Total);
        var split = areas.Find("30030", new DateOnly(2027, 2, 1), withinState: true)!;
        Assert.Equal((7m, false, true, 7m, 7.25m), (split.Total, split.ByPlus4, split.NeedsPlus4, split.Lowest, split.Highest));
        Assert.Equal(7.25m, areas.Find("30030-2500", new DateOnly(2027, 2, 1), true)!.Total);
        // Last four digits the file doesn't have: the ZIP code's own row.
        Assert.False(areas.Find("30030-9000", Dec26, true)!.ByPlus4);
    }

    [Fact]
    public void Packed_and_read_back_it_answers_the_same()
    {
        var areas = Read();
        var back = TaxAreas.Unpack(areas.Pack());
        foreach (var zip in new[] { "30303", "30303-7000", "30030", "30030-2500", "30030-9999" })
        {
            var (a, b) = (areas.Find(zip, Dec26, true)!, back.Find(zip, Dec26, true)!);
            Assert.Equal(a.Areas, b.Areas);
            Assert.Equal((a.Lowest, a.Highest, a.ByPlus4, a.ReportingCode), (b.Lowest, b.Highest, b.ByPlus4, b.ReportingCode));
        }

        Assert.Equal((areas.State, areas.Zips, areas.Plus4Ranges, areas.ByAddress, areas.Rates.Count), (back.State, back.Zips, back.Plus4Ranges, back.ByAddress, back.Rates.Count));
    }

    [Fact]
    public void Rates_announced_for_later_are_known_with_their_dates()
    {
        var areas = Read();
        var fulton = areas.Area("GA:C:121")!;
        Assert.Equal((3m, new DateOnly(2004, 1, 1)), areas.RateOn(fulton, Dec26, true));
        Assert.Equal([(new DateOnly(2027, 1, 1), 3.25m)], areas.Coming(fulton, Dec26, true));
        Assert.Null(areas.Area("GA:C:999"));
    }

    [Theory]
    [InlineData("hello,world\n", null, "tax_areas.not_the_file")]
    [InlineData("13,45,13,4.0,4.0,0,0,20040101,29991231\n", null, "tax_areas.rate")]
    [InlineData("13,45,13,0.04,0.04,0,0,2004-01-01,29991231\n", null, "tax_areas.date")]
    [InlineData("13,45,13,0.04,0.04,0,0,20040101,20101231\n", null, "tax_areas.nothing")]
    [InlineData("99,45,13,0.04,0.04,0,0,20040101,29991231\n", null, null)]
    [InlineData(null, "13,45,13,0.04,0.04,0,0,20040101,29991231\n", "tax_areas.not_the_file")]
    [InlineData(null, "", "tax_areas.nothing")]
    [InlineData("", null, "tax_areas.nothing")]
    public void Another_file_is_refused_with_what_to_choose(string? rates, string? boundaries, string? code)
    {
        var refused = Assert.Throws<DomainException>(() => Read(rates, boundaries));
        if (code is not null)
            Assert.Equal(code, refused.Code);
    }

    [Fact]
    public void The_two_files_must_be_the_same_states() =>
        Assert.Equal("tax_areas.other_state", Assert.Throws<DomainException>(() => Read(boundaries: Row("Z", "37011", "", "37011", "", "037", "", state: "47"))).Code);

    [Fact]
    public void The_quarter_comes_from_the_files_name()
    {
        var file = TaxAreaFile.Create("GA");
        file.Replace(Read(), "GAR2027Q1DEC10.zip", "GAB2027Q1DEC10.zip", Dec26, DateTimeOffset.UnixEpoch, "owner");
        Assert.Equal(new DateOnly(2027, 1, 1), file.QuarterFrom);
        file.Replace(Read(), "rates.csv", "boundaries.csv", Dec26, DateTimeOffset.UnixEpoch, "owner");
        Assert.Equal(new DateOnly(2026, 10, 1), file.QuarterFrom);
    }
}
