using System.Globalization;

namespace OpenBook.Web.Components;

/// <summary>
/// Numbers typed into the line grids' text boxes (<see cref="DecimalBox"/>), read in the person's region. A number box
/// (<c>type="number"</c>) changed its value with the arrow keys and the scroll wheel, so the grids use text boxes and
/// read them here instead.
/// </summary>
/// <remarks>
/// The region's decimal mark is always a decimal mark. The other mark (a dot where the region writes a comma, or the
/// other way round) is read as a thousands separator only where it could be one: followed by groups of exactly three
/// digits, with no decimal mark before it. So "1.5" and "12.50" are one and a half and twelve fifty in every region,
/// "1,250" is twelve hundred and fifty in English, "1.250,5" in German, and "12,5" is twelve and a half in German and
/// French. Spaces (French groups), a currency sign and a percent sign are ignored.
/// </remarks>
public static class TypedNumbers
{
    public static bool TryRead(string? text, CultureInfo culture, out decimal? value)
    {
        ArgumentNullException.ThrowIfNull(culture);
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var format = culture.NumberFormat;
        var decimalMark = format.NumberDecimalSeparator is "," ? ',' : '.';
        var otherMark = decimalMark == ',' ? '.' : ',';
        var cleaned = new System.Text.StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            if (char.IsWhiteSpace(c) || c is ' ' or ' ' or '\'' or '%' or '$' or '€' or '£' or '¥')
                continue;
            if (format.CurrencySymbol.Length == 1 && c == format.CurrencySymbol[0])
                continue;
            cleaned.Append(c is '−' ? '-' : c);
        }

        var typed = cleaned.ToString();
        var negative = false;
        if (typed.StartsWith('(') && typed.EndsWith(')') && typed.Length > 2)
            (negative, typed) = (true, typed[1..^1]);
        if (typed.StartsWith('-') || typed.StartsWith('+'))
            (negative, typed) = (negative ^ typed[0] == '-', typed[1..]);
        if (typed.Length == 0)
            return false;

        var digits = new System.Text.StringBuilder(typed.Length);
        var seenDecimal = false;
        for (var i = 0; i < typed.Length; i++)
        {
            var c = typed[i];
            if (char.IsAsciiDigit(c))
            {
                digits.Append(c);
            }
            else if (c == decimalMark || (c == otherMark && !IsGrouping(typed, i, seenDecimal, otherMark)))
            {
                if (seenDecimal)
                    return false;
                seenDecimal = true;
                digits.Append('.');
            }
            else if (c != otherMark)
            {
                return false;
            }
        }

        if (!decimal.TryParse(digits.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return false;
        value = negative ? -number : number;
        return true;
    }

    /// <summary>The other mark is a thousands separator: digits before it, then only three-digit groups up to the end or a decimal mark.</summary>
    private static bool IsGrouping(string typed, int at, bool seenDecimal, char mark)
    {
        if (seenDecimal || at == 0 || !char.IsAsciiDigit(typed[at - 1]))
            return false;
        var i = at;
        while (i < typed.Length && typed[i] == mark)
        {
            var run = 0;
            i++;
            while (i < typed.Length && char.IsAsciiDigit(typed[i]))
            {
                run++;
                i++;
            }

            if (run != 3)
                return false;
        }

        return i == typed.Length || typed[i] != mark;
    }

    /// <summary>How a value is shown in a box: the region's decimal mark, no thousands separators (so it reads back the same), no trailing zeros.</summary>
    public static string Show(decimal? value, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return value is { } v ? v.ToString("0.############", culture) : string.Empty;
    }
}
