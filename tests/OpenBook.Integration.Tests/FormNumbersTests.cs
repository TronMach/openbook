using OpenBook.Domain.Common;
using OpenBook.Web.Endpoints;

namespace OpenBook.Integration.Tests;

/// <summary>Rates, hours and percentages typed into forms: a comma for the decimal point isn't dropped.</summary>
public sealed class FormNumbersTests
{
    [Theory]
    [InlineData("22,50", "22.50")]
    [InlineData("1,5%", "1.5")]
    [InlineData(",5", "0.5")]
    [InlineData("1,250", "1250")]
    [InlineData("$1,234,567.891", "1234567.891")]
    [InlineData("1.234,5", "1234.5")]
    [InlineData("-37.25", "-37.25")]
    [InlineData("0.0725", "0.0725")]
    public void A_comma_marks_thousands_only_with_three_digits_after_it(string typed, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), FormNumbers.Number(typed));

    [Theory]
    [InlineData("1,23,4")]
    [InlineData("12,34.5")]
    [InlineData("1.5,25")]
    [InlineData("ten")]
    public void What_could_be_two_numbers_is_refused(string typed) =>
        Assert.Equal("form.number_unreadable", Assert.Throws<DomainException>(() => FormNumbers.Number(typed)).Code);
}
