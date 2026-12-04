using System.Globalization;
using OpenBook.Web.Components;
using OpenBook.Web.Components.Banking;
using OpenBook.Web.Components.Lines;

namespace OpenBook.Integration.Tests;

/// <summary>L20 E3: the line grids' numbers typed as text, read in each region, and their list rules. No database.</summary>
public sealed class LineGridTests
{
    [Theory]
    [InlineData("en-US", "1250.50", "1250.50")]
    [InlineData("en-US", "1,250.50", "1250.50")]
    [InlineData("en-US", "1,250", "1250")]
    [InlineData("en-US", "12,5", "12.5")]
    [InlineData("en-US", "$40", "40")]
    [InlineData("en-US", "-3.25", "-3.25")]
    [InlineData("en-US", "(3.25)", "-3.25")]
    [InlineData("en-US", " 7 ", "7")]
    [InlineData("en-US", ".5", "0.5")]
    [InlineData("de-DE", "12,5", "12.5")]
    [InlineData("de-DE", "1.250,5", "1250.5")]
    [InlineData("de-DE", "1.250", "1250")]
    [InlineData("de-DE", "1.5", "1.5")]
    [InlineData("de-DE", "12.50", "12.50")]
    [InlineData("de-DE", "1.250.000", "1250000")]
    [InlineData("de-DE", "40 €", "40")]
    [InlineData("fr-FR", "1 250,75", "1250.75")]
    [InlineData("fr-FR", "1 250,75", "1250.75")]
    [InlineData("fr-FR", "3,5", "3.5")]
    [InlineData("de-CH", "1'250.50", "1250.50")]
    public void Typed_numbers_are_read_in_the_persons_region(string culture, string typed, string expected) =>
        Assert.True(TypedNumbers.TryRead(typed, CultureInfo.GetCultureInfo(culture), out var value)
            && value == decimal.Parse(expected, CultureInfo.InvariantCulture), $"{typed} read as {value}");

    [Theory]
    [InlineData("abc")]
    [InlineData("1.2.3")]
    [InlineData("12,50,1")]
    [InlineData("1..5")]
    [InlineData("-")]
    [InlineData("99999999999999999999999999999999")]
    public void Text_that_isnt_a_number_is_refused(string typed) =>
        Assert.False(TypedNumbers.TryRead(typed, CultureInfo.GetCultureInfo("en-US"), out _));

    [Fact]
    public void A_blank_box_is_no_number()
    {
        Assert.True(TypedNumbers.TryRead("  ", CultureInfo.InvariantCulture, out var value));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("en-US", "1250.5")]
    [InlineData("de-DE", "1250,5")]
    public void Numbers_are_shown_so_they_read_back_the_same(string culture, string shown)
    {
        var region = CultureInfo.GetCultureInfo(culture);
        Assert.Equal(shown, TypedNumbers.Show(1250.50m, region));
        Assert.True(TypedNumbers.TryRead(shown, region, out var value) && value == 1250.5m);
    }

    private sealed class Line
    {
        public string? Text { get; set; }
    }

    private static bool Blank(Line line) => string.IsNullOrEmpty(line.Text);

    [Fact]
    public void A_blank_line_always_waits_at_the_end()
    {
        var lines = new List<Line>();
        Assert.True(LineGrid.EnsureBlank(lines, Blank, () => new Line()));
        Assert.False(LineGrid.EnsureBlank(lines, Blank, () => new Line()));
        lines[0].Text = "a";
        Assert.True(LineGrid.EnsureBlank(lines, Blank, () => new Line()));
        Assert.Equal(2, lines.Count);
        Assert.True(LineGrid.IsWaiting(lines, lines[1], Blank));
        Assert.False(LineGrid.IsWaiting(lines, lines[0], Blank));
    }

    [Fact]
    public void Lines_move_and_copy_without_passing_the_blank_line()
    {
        var (a, b, blank) = (new Line { Text = "a" }, new Line { Text = "b" }, new Line());
        var lines = new List<Line> { a, b, blank };

        Assert.False(LineGrid.Move(lines, b, 1, Blank));
        Assert.False(LineGrid.Move(lines, blank, -1, Blank));
        Assert.False(LineGrid.Move(lines, a, -1, Blank));
        Assert.True(LineGrid.Move(lines, b, -1, Blank));
        Assert.Equal([b, a, blank], lines);

        Assert.Null(LineGrid.Duplicate(lines, blank, Blank, l => new Line { Text = l.Text }));
        var copy = LineGrid.Duplicate(lines, b, Blank, l => new Line { Text = l.Text });
        Assert.NotNull(copy);
        Assert.Equal(["b", "b", "a", null], lines.Select(l => l.Text));
        Assert.Same(copy, lines[1]);
    }

    [Fact]
    public void A_bank_entrys_blank_line_isnt_saved_and_a_half_filled_one_stops_the_save()
    {
        var account = Guid.NewGuid();
        var lines = new List<BankLineModel> { new() { AccountId = account, Amount = 18.40m } };
        Assert.True(LineGrid.EnsureBlank(lines, BankLines.IsBlank, () => new BankLineModel()));
        Assert.True(BankLines.IsComplete(lines));
        Assert.Equal([new OpenBook.Domain.Banking.BankSplit(account, 18.40m, null, null)], BankLines.Splits(lines));

        // A memo alone keeps the line out of the save but isn't the blank line any more; an amount without a category stops it.
        lines[1].Memo = "note";
        Assert.False(BankLines.IsBlank(lines[1]));
        Assert.True(BankLines.IsComplete(lines));
        lines[1].Amount = 2m;
        Assert.False(BankLines.IsComplete(lines));

        // A negative line may reduce the total, but the total must stay above nothing.
        lines[1] = new() { AccountId = account, Amount = -20m };
        Assert.False(BankLines.IsComplete(lines));
    }
}
