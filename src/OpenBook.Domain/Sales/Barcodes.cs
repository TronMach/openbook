namespace OpenBook.Domain.Sales;

/// <summary>
/// How scanned codes are compared (L25). One retail code is written with 12 digits (UPC-A), 13 (EAN-13, a zero in front) or
/// 14 (GTIN-14, two), so those count as the same code when the check digit is right. Anything else is compared as text,
/// ignoring case. Eight digits are left alone: EAN-8 and UPC-E can't be told apart from the digits
/// (the camera reader writes UPC-E out in full itself).
/// </summary>
public static class Barcodes
{
    private const int Longest = 14;

    /// <summary>What a code is compared by: 14 digits for a retail code, else the code itself in capitals.</summary>
    public static string Key(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var text = code.Trim();
        return IsRetail(text) ? text.PadLeft(Longest, '0') : text.ToUpperInvariant();
    }

    public static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(Key(a), Key(b), StringComparison.Ordinal);

    /// <summary>Every way the code may have been kept: itself first, then a retail code's 12, 13 and 14 digit forms.</summary>
    public static IReadOnlyList<string> Forms(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var text = code.Trim();
        if (!IsRetail(text))
            return [text];
        var full = text.PadLeft(Longest, '0');
        var forms = new List<string> { text };
        for (var length = 12; length <= Longest; length++)
        {
            var form = full[(Longest - length)..];
            if (form != text && full.AsSpan(0, Longest - length).TrimStart('0').IsEmpty)
                forms.Add(form);
        }

        return forms;
    }

    /// <summary>12, 13 or 14 digits ending in the right check digit.</summary>
    public static bool IsRetail(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length is >= 12 and <= Longest && HasCheckDigit(code);
    }

    // GS1's check digit: from the right, digits count 1, 3, 1, 3… and the sum is a multiple of ten.
    private static bool HasCheckDigit(string code)
    {
        var sum = 0;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[code.Length - 1 - i];
            if (!char.IsAsciiDigit(c))
                return false;
            sum += (c - '0') * (i % 2 == 0 ? 1 : 3);
        }

        return sum % 10 == 0;
    }
}

/// <summary>
/// Another code the same product arrives with (L25): a second maker's, or an old one still on the shelf.
/// <paramref name="Unit"/> is the item's unit it's printed on ("case"), null for a single one.
/// </summary>
public sealed record ItemBarcode(string Code, string? Unit = null);

/// <summary>A code an item goes by, and the unit it's for (null: a single one, the base unit).</summary>
public sealed record ItemCode(string Code, string? Unit);
