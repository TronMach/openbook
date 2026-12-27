using System.Globalization;

namespace OpenBook.Domain.Inventory;

/// <summary>
/// What a GS1 label says about the goods it's on (L25 I6): the case barcodes and square codes on food, medicine and
/// shipping cartons, which carry the lot and expiry date beside the product.
/// </summary>
/// <param name="Product">The 14-digit product number; null on a label that holds only a lot, say.</param>
/// <param name="Contents">The number is of what's inside (a pallet or carton without a number of its own), <see cref="Count"/> of them.</param>
/// <param name="Count">How many products are in it, when the label says.</param>
/// <param name="Weight">The net weight, when the label says; in pounds when <paramref name="InPounds"/>, else kilograms.</param>
public sealed record Gs1Label(
    string? Product, bool Contents = false, string? Lot = null, string? Serial = null, DateOnly? ExpiresOn = null, decimal? Count = null, decimal? Weight = null, bool InPounds = false)
{
    /// <summary>The label's number for goods tracked this way: their lot, or their serial number.</summary>
    public string? NumberFor(ItemTracking tracking) => tracking switch { ItemTracking.Lot => Lot, ItemTracking.Serial => Serial, _ => null };
}

/// <summary>
/// Reads GS1 application identifiers, from what a camera gives ("(01)09506000134352(10)A-1") or a scanner types
/// ("010950600013435210A-1"). Pure: an unreadable text is null, and is then an ordinary code.
/// </summary>
public static class Gs1
{
    /// <summary>The longest text looked at; a label holds less.</summary>
    public const int MaxLength = 200;

    /// <summary>What ends a field of no fixed length, as the standard has it; and as our pages show it, since it can't be seen.</summary>
    private const char Separator = '\u001d';
    private const char SeparatorShown = '\u241d';

    // The length of an identifier, by its first two digits.
    private static readonly Dictionary<string, int> IdentifierLengths = Lengths(
        (2, "00 01 02 03 10 11 12 13 15 16 17 20 21 22 30 37 90 91 92 93 94 95 96 97 98 99"), (3, "23 24 25 40 41 42 71"), (4, "31 32 33 34 35 36 39 43 70 72 80 81 82"));

    // Identifiers whose value always has the same length, by their first two digits. Nothing separates these from what follows.
    private static readonly Dictionary<string, int> ValueLengths = Lengths(
        (18, "00"), (14, "01 02 03"), (6, "11 12 13 15 16 17 31 32 33 34 35 36"), (2, "20"), (13, "41"));

    /// <param name="text">The code as it was read.</param>
    /// <param name="today">Labels give a year two digits: it's the one nearest this date.</param>
    /// <returns>Null when it isn't a GS1 label, or any part of it can't be read.</returns>
    public static Gs1Label? Read(string? text, DateOnly today)
    {
        var code = text?.Trim(' ', '\t', '\r', '\n') ?? "";
        if (code.Length is < 4 or > MaxLength)
            return null;
        // Some scanners say first what kind of barcode it was.
        var said = code.StartsWith("]C1", StringComparison.Ordinal) || code.StartsWith("]e0", StringComparison.Ordinal)
            || code.StartsWith("]d2", StringComparison.Ordinal) || code.StartsWith("]Q3", StringComparison.Ordinal);
        if (said)
            code = code[3..];
        code = code.Replace(SeparatorShown, Separator);
        var fields = code.StartsWith('(') ? Bracketed(code) : said || code.Contains(Separator, StringComparison.Ordinal) || StartsWithProduct(code) ? Plain(code) : null;
        return fields is null ? null : Label(fields, today);
    }

    /// <summary>Digits alone could be anything: they're a GS1 label only when they begin with a product number whose check digit is right.</summary>
    private static bool StartsWithProduct(string code) =>
        code.Length > 16 && (code.StartsWith("01", StringComparison.Ordinal) || code.StartsWith("02", StringComparison.Ordinal)) && Sales.Barcodes.IsRetail(code[2..16]);

    private static List<(string Identifier, string Value)>? Bracketed(string code)
    {
        var fields = new List<(string, string)>();
        var at = 0;
        while (at < code.Length)
        {
            if (Identifier(code, at) is not { } identifier)
                return null;
            var from = at + identifier.Length + 2;
            // Up to the next identifier in brackets: a lot may have a bracket in it.
            var next = from;
            while (next < code.Length && Identifier(code, next) is null)
                next++;
            fields.Add((identifier, code[from..next].Trim(Separator)));
            at = next;
        }

        return fields;
    }

    /// <summary>The identifier in brackets at <paramref name="at"/>, or null.</summary>
    private static string? Identifier(string code, int at)
    {
        if (code[at] != '(')
            return null;
        var close = code.IndexOf(')', at);
        var length = close - at - 1;
        return length is >= 2 and <= 4 && Digits(code.AsSpan(at + 1, length)) && IdentifierLengths.GetValueOrDefault(code[(at + 1)..(at + 3)]) == length ? code[(at + 1)..close] : null;
    }

    private static List<(string Identifier, string Value)>? Plain(string code)
    {
        var fields = new List<(string, string)>();
        var at = 0;
        while (at < code.Length)
        {
            if (code[at] == Separator)
            {
                at++;
                continue;
            }

            if (code.Length - at < 2 || !IdentifierLengths.TryGetValue(code[at..(at + 2)], out var length) || code.Length - at <= length || !Digits(code.AsSpan(at, length)))
                return null;
            var identifier = code[at..(at + length)];
            at += length;
            int end;
            if (ValueLengths.TryGetValue(identifier[..2], out var fixedLength))
                end = at + fixedLength;
            else
                end = code.IndexOf(Separator, at) is >= 0 and var stop ? stop : code.Length;
            if (end > code.Length)
                return null;
            fields.Add((identifier, code[at..end]));
            at = end;
        }

        return fields;
    }

    private static Gs1Label? Label(List<(string Identifier, string Value)> fields, DateOnly today)
    {
        var label = new Gs1Label(null);
        DateOnly? expires = null, best = null;
        decimal? pieces = null, inside = null;
        foreach (var (identifier, value) in fields)
        {
            if (value.Length == 0)
                return null;
            switch (identifier)
            {
                case "01" or "02":
                    if (value.Length != 14 || !Sales.Barcodes.IsRetail(value))
                        return null;
                    // Its own number wins over what's inside it.
                    if (identifier == "01" || label.Product is null)
                        label = label with { Product = value, Contents = identifier == "02" };
                    break;
                case "10" or "21":
                    if (value.Length > 20 || value.Any(char.IsControl))
                        return null;
                    label = identifier == "10" ? label with { Lot = value } : label with { Serial = value };
                    break;
                case "15" or "17":
                    if (Date(value, today) is not { } date)
                        return null;
                    if (identifier == "17") expires = date; else best = date;
                    break;
                case "30" or "37":
                    if (value.Length > 8 || !Digits(value))
                        return null;
                    var count = decimal.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
                    if (identifier == "30") pieces = count; else inside = count;
                    break;
                case { Length: 4 } weight when weight.StartsWith("310", StringComparison.Ordinal) || weight.StartsWith("320", StringComparison.Ordinal):
                    if (value.Length != 6 || !Digits(value) || weight[3] > '5')
                        return null;
                    var amount = decimal.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
                    for (var n = '0'; n < weight[3]; n++)
                        amount /= 10m;
                    label = label with { Weight = decimal.Round(amount, 4, MidpointRounding.AwayFromZero), InPounds = weight[1] == '2' };
                    break;
            }
        }

        label = label with { ExpiresOn = expires ?? best, Count = label.Contents ? inside : pieces };
        // Counts of nothing, and labels that say nothing we use (a shipment's number), aren't of any help.
        return label.Count == 0m || label.Weight == 0m || (label.Product is null && label.Lot is null && label.Serial is null) ? null : label;
    }

    /// <summary>YYMMDD, the year within fifty of today's; day 00 is the end of the month.</summary>
    private static DateOnly? Date(string value, DateOnly today)
    {
        if (value.Length != 6 || !Digits(value))
            return null;
        var (year, month, day) = (Number(value, 0), Number(value, 2), Number(value, 4));
        year += today.Year / 100 * 100;
        if (year - today.Year > 50)
            year -= 100;
        else if (year - today.Year < -49)
            year += 100;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day > DateTime.DaysInMonth(year, month))
            return null;
        return new DateOnly(year, month, day == 0 ? DateTime.DaysInMonth(year, month) : day);
    }

    private static int Number(string digits, int at) => (digits[at] - '0') * 10 + digits[at + 1] - '0';

    private static bool Digits(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (!char.IsAsciiDigit(c))
                return false;
        return true;
    }

    private static Dictionary<string, int> Lengths(params (int Length, string Identifiers)[] groups) =>
        groups.SelectMany(g => g.Identifiers.Split(' ').Select(i => (i, g.Length))).ToDictionary(x => x.i, x => x.Length);
}
