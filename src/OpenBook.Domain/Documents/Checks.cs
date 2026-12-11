using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Documents;

/// <summary>
/// What was read from a check, as stored: the payer's account is only its last four digits and a keyed hash
/// (<see cref="PayerAccounts"/>), never the full number. Every field may be missing.
/// </summary>
public sealed record CheckFields(
    string? Payer,
    string? PayerAddress,
    string? Number,
    DateOnly? Date,
    decimal? AmountInFigures,
    string? AmountInWords,
    string? Memo,
    string? BankName,
    string? RoutingNumber,
    string? AccountLast4,
    string? AccountHash)
{
    public static readonly CheckFields Empty = new(null, null, null, null, null, null, null, null, null, null, null);
}

/// <summary>A check's fields as checked by a person: the payer chosen from the customers, and the amount to record.</summary>
public sealed record CheckReview(
    string? Payer,
    Guid? CustomerId,
    string? Number,
    DateOnly? Date,
    decimal? Amount,
    string? PayerAddress,
    string? AmountInWords,
    string? Memo,
    string? BankName,
    string? RoutingNumber);

/// <summary>Whether a check's amount in figures and in words agree, and so which amount may be recorded.</summary>
public static class CheckAmounts
{
    /// <summary>
    /// The amount to record and what to tell the person. Both read and equal: that amount. Both read and different: none
    /// (the words win in law, but a misread is likelier, so a person types it). Only one of them read, or words that can't
    /// be worked out: that one, with a note to check it.
    /// </summary>
    public static (decimal? Amount, string? Note) Agree(decimal? figures, string? words)
    {
        var fromWords = CheckAmountWords.Parse(words);
        return (figures, words, fromWords) switch
        {
            ({ } f, _, { } w) when f == w => (f, null),
            ({ } f, _, { } w) => (null, $"The amount in figures ({f:0.00}) and the amount in words ({w:0.00}) don't agree, so the amount is left blank: type it from the check."),
            ({ } f, not null, null) => (f, "The amount in words couldn't be worked out to check the figures against: check the amount."),
            ({ } f, null, _) => (f, "The amount in words wasn't read: check the amount against the check."),
            (null, _, { } w) => (w, "Only the amount in words was read: check the amount."),
            _ => (null, null),
        };
    }
}

/// <summary>
/// Reads the amount a check writes in words ("One thousand two hundred thirty-four and 56/100 dollars") as a number. Null
/// when it can't be worked out: a word it doesn't know, no number at all, or more than <see cref="Money.MaxAmount"/>.
/// </summary>
public static partial class CheckAmountWords
{
    private const int MaxWords = 40;

    private static readonly Dictionary<string, int> Small = new(StringComparer.Ordinal)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17,
        ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fourty"] = 40, ["fifty"] = 50, ["sixty"] = 60,
        ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };

    private static readonly Dictionary<string, decimal> Scales = new(StringComparer.Ordinal)
    {
        ["thousand"] = 1_000m, ["million"] = 1_000_000m, ["billion"] = 1_000_000_000m, ["trillion"] = 1_000_000_000_000m,
    };

    // Words that carry no amount: the currency, "only", "exactly", and the filler checks print.
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal) { "and", "dollar", "dollars", "only", "exactly", "usd", "us", "no" };

    [GeneratedRegex(@"(?<cents>\d{1,2}|no|xx|x{1,2}|oo)\s*/\s*100", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Fraction();

    public static decimal? Parse(string? words)
    {
        if (string.IsNullOrWhiteSpace(words) || words.Length > CapturedDocument.MaxAmountInWords)
            return null;
        var text = words.ToLowerInvariant();
        var cents = 0m;
        var fraction = Fraction().Matches(text);
        if (fraction.Count > 1)
            return null;
        if (fraction.Count == 1)
        {
            var c = fraction[0].Groups["cents"].Value;
            cents = c.All(char.IsAsciiDigit) ? int.Parse(c, System.Globalization.CultureInfo.InvariantCulture) / 100m : 0m;
            text = text.Remove(fraction[0].Index, fraction[0].Length);
        }
        else if (text.Contains("cent", StringComparison.Ordinal))
        {
            // "… and fifty-six cents": the words after the last "and" before "cents" are the cents.
            var at = text.IndexOf("cent", StringComparison.Ordinal);
            var and = text.LastIndexOf(" and ", at, StringComparison.Ordinal);
            if (and < 0)
                return null;
            if (Whole(text[(and + 5)..at]) is not { } c || c > 99m)
                return null;
            cents = c / 100m;
            // What follows "cents" ("only") carries no amount.
            text = text[..and];
        }

        if (Whole(text) is not { } whole)
            return null;
        var amount = whole + cents;
        return amount <= Money.MaxAmount ? amount : null;
    }

    /// <summary>A whole number in words (digits allowed for a group, as in "12 hundred"); null when it isn't one.</summary>
    private static decimal? Whole(string text)
    {
        var tokens = new StringBuilder(text.Length);
        foreach (var ch in text)
            tokens.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        var words = tokens.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > MaxWords)
            return null;
        decimal total = 0m, current = 0m;
        var any = false;
        foreach (var word in words)
        {
            if (Filler.Contains(word))
                continue;
            if (Small.TryGetValue(word, out var small))
            {
                current += small;
            }
            else if (word.All(char.IsAsciiDigit) && word.Length <= 6)
            {
                current += decimal.Parse(word, System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (word == "hundred")
            {
                current = (current == 0m ? 1m : current) * 100m;
            }
            else if (Scales.TryGetValue(word, out var scale))
            {
                total += (current == 0m ? 1m : current) * scale;
                current = 0m;
            }
            else
            {
                return null;
            }

            any = true;
            if (current > Money.MaxAmount || total > Money.MaxAmount)
                return null;
        }

        return any ? total + current : null;
    }
}

/// <summary>
/// The payer's account on a check: the routing number is kept, the account number only as its last four digits and a
/// keyed hash of routing and account together (HMAC-SHA256 with the install's own key), enough to notice the same account
/// on a later check without keeping a number that could be used to draw on it.
/// </summary>
public static class PayerAccounts
{
    public const int MinAccountDigits = 4;
    public const int MaxAccountDigits = 17;

    /// <summary>The routing number's 9 digits, or null when it isn't one (spaces, dashes and MICR symbols are dropped).</summary>
    public static string? Routing(string? value)
    {
        var digits = Digits(value);
        return digits.Length == 9 ? digits : null;
    }

    /// <summary>The account number's digits, or null when it isn't one.</summary>
    public static string? Account(string? value)
    {
        var digits = Digits(value);
        return digits.Length is >= MinAccountDigits and <= MaxAccountDigits ? digits : null;
    }

    public static string Last4(string account) => account[^4..];

    /// <summary>
    /// Whether a routing number's ninth digit checks out (ABA: 3 × the 1st, 4th and 7th digits, 7 × the 2nd, 5th and 8th,
    /// plus the rest, is a multiple of ten, and not all zeros). A failure means a misreading or a typing slip; on a check
    /// it's a warning, never a refusal (L21 K6). False for anything that isn't 9 digits.
    /// </summary>
    public static bool RoutingChecksumOk(string? routing)
    {
        if (routing is not { Length: 9 } || !routing.All(char.IsAsciiDigit) || routing.All(c => c == '0'))
            return false;
        var d = routing.Select(c => c - '0').ToArray();
        return (3 * (d[0] + d[3] + d[6]) + 7 * (d[1] + d[4] + d[7]) + d[2] + d[5] + d[8]) % 10 == 0;
    }

    /// <summary>
    /// A check number as compared for duplicates (L21 K6): its digits without leading zeros (the MICR line pads them, the
    /// corner doesn't), or the number upper-cased when it has no digits; null when blank.
    /// </summary>
    public static string? NumberKey(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return null;
        var digits = new string(number.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        return number.Any(char.IsAsciiDigit) ? (digits.Length == 0 ? "0" : digits) : number.Trim().ToUpperInvariant();
    }

    /// <summary>Lower-case hex HMAC-SHA256 of "routing:account" (digits only) under <paramref name="key"/>.</summary>
    public static string Hash(ReadOnlySpan<byte> key, string routing, string account)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(account);
        if (key.Length < 32)
            throw new ArgumentException("The key is too short.", nameof(key));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes($"{Digits(routing)}:{Digits(account)}")));
    }

    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static string Digits(string? value) =>
        value is null || value.Length > 64 ? string.Empty : new string(value.Where(char.IsAsciiDigit).ToArray());
}

/// <summary>
/// Where one check sits on a scanned page holding several (L21 K4: a flatbed scan), in thousandths of the page's width and
/// height from its top left corner. The page itself is kept whole; the crop is only drawn on it.
/// </summary>
public sealed record CheckCrop(int Left, int Top, int Width, int Height)
{
    /// <summary>The whole page's width and height.</summary>
    public const int Scale = 1000;

    /// <summary>A crop narrower or shorter than this (2% of the page) can't be a check: it's a misreading.</summary>
    public const int MinSize = 20;

    /// <summary>
    /// A crop within the page, or null when the numbers can't be one: rounded to whole thousandths and cut at the page's
    /// edges; anything not a number, or narrower or shorter than <see cref="MinSize"/> once cut, gives none.
    /// </summary>
    public static CheckCrop? Bounded(decimal? left, decimal? top, decimal? width, decimal? height)
    {
        if (left is not { } l || top is not { } t || width is not { } w || height is not { } h)
            return null;
        if (Math.Abs(l) > 1_000_000m || Math.Abs(t) > 1_000_000m || Math.Abs(w) > 1_000_000m || Math.Abs(h) > 1_000_000m)
            return null;
        static int OnPage(decimal value) => (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0m, Scale);
        var (x, y) = (OnPage(l), OnPage(t));
        var (cw, ch) = (OnPage(l + w) - x, OnPage(t + h) - y);
        return cw >= MinSize && ch >= MinSize ? new CheckCrop(x, y, cw, ch) : null;
    }

    /// <summary>The share of the two crops' area they have in common (intersection over union), 0 to 1.</summary>
    public decimal Overlap(CheckCrop other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var w = Math.Max(0, Math.Min(Left + Width, other.Left + other.Width) - Math.Max(Left, other.Left));
        var h = Math.Max(0, Math.Min(Top + Height, other.Top + other.Height) - Math.Max(Top, other.Top));
        var common = (long)w * h;
        var union = (long)Width * Height + (long)other.Width * other.Height - common;
        return union <= 0 ? 0m : (decimal)common / union;
    }
}
