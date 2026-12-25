using System.Globalization;
using OpenBook.Application.Import;
using OpenBook.Domain.Common;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Numbers typed into plain form fields. Blank is null, for the caller to treat as left out; text that can't be read is
/// refused, because read as blank it would mean something else: the whole balance written off, or a markup of nothing.
/// </summary>
internal static class FormNumbers
{
    public static decimal? Amount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return StatementValues.TryParseAmount(value, out var amount) ? amount : throw Unreadable(value);
    }

    /// <summary>A number with more decimals than an amount, such as a rate, quantity or percentage; a "$" or "%" is ignored.</summary>
    public static decimal? Number(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return TryNumber(value, out var number) ? number : throw Unreadable(value);
    }

    /// <summary>
    /// <see cref="Number"/> for a caller with its own answer to text that can't be read. A comma marks thousands only with
    /// three digits after each; "22,50" is 22.50, never 2250.
    /// </summary>
    public static bool TryNumber(string? value, out decimal number)
    {
        number = 0m;
        var text = (value ?? "").Replace("$", "", StringComparison.Ordinal).Replace("%", "", StringComparison.Ordinal).Trim();
        var (point, comma) = (text.LastIndexOf('.'), text.LastIndexOf(','));
        if (comma >= 0)
        {
            var whole = (point > comma ? text[..point] : point >= 0 ? text[..comma] : text).TrimStart('-', '+');
            var groups = whole.Split(',', '.');
            var grouped = groups.Length > 1 && groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3);
            if (comma > point && (point >= 0 ? grouped : groups.Length == 2 && !grouped))
                text = text[..comma].Replace(".", "", StringComparison.Ordinal) + "." + text[(comma + 1)..];
            else if (comma < point || point < 0)
                text = grouped ? text.Replace(",", "", StringComparison.Ordinal) : "";
            else
                text = "";
        }

        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowTrailingSign, CultureInfo.InvariantCulture, out number);
    }

    private static DomainException Unreadable(string value) =>
        new("form.number_unreadable", $"'{value.Trim()}' isn't a number OpenBook can read. Enter digits, such as 1250.50.");
}
