using System.Globalization;
using System.Text.Json;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Application.Documents;

/// <summary>
/// A check as read (by Claude, L21 K1), before it's stored. It holds the payer's full account number, which is never
/// stored, logged, audited or sent anywhere: <see cref="DocumentCaptureService"/> keeps only its last four digits and a
/// keyed hash, and <see cref="ToString"/> leaves it out.
/// </summary>
public sealed record CheckReading(
    string? Payer,
    string? PayerAddress,
    string? Number,
    DateOnly? Date,
    decimal? AmountInFigures,
    string? AmountInWords,
    string? Memo,
    string? BankName,
    string? RoutingNumber,
    string? AccountNumber)
{
    public static readonly CheckReading Empty = new(null, null, null, null, null, null, null, null, null, null);

    // A record would print every property, the account number with them, into a log or an exception.
    public override string ToString() => $"Check {Number ?? "(no number)"} from {Payer ?? "(no name)"}";

    /// <summary>
    /// Maps Claude's JSON answer to a reading; anything malformed is a <see cref="DocumentReadException"/>. Amounts past
    /// <see cref="Money.MaxAmount"/> or below zero are left out, text is trimmed and cut to what the document keeps, and
    /// the MICR numbers keep only their digits (a routing number that isn't 9 of them, or an account number outside
    /// 4–17, is left out).
    /// </summary>
    public static CheckReading Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new DocumentReadException("the answer wasn't in the expected form");
            return From(root);
        }
        catch (JsonException)
        {
            throw new DocumentReadException("the answer wasn't in the expected form");
        }
    }

    /// <summary>One check's fields from an object of the answer (a whole answer, or one check of a page).</summary>
    internal static CheckReading From(JsonElement root) =>
        new(
            ReadText(root, "payer", 200), ReadText(root, "payer_address", CapturedDocument.MaxPayerAddress), ReadText(root, "check_number", 50), ReadDate(root, "date"),
            ReadAmount(root, "amount_figures"), ReadText(root, "amount_words", CapturedDocument.MaxAmountInWords), ReadText(root, "memo", CapturedDocument.MaxMemo),
            ReadText(root, "bank_name", CapturedDocument.MaxBankName), PayerAccounts.Routing(ReadText(root, "routing_number", 64)), PayerAccounts.Account(ReadText(root, "account_number", 64)));

    internal static string? ReadText(JsonElement e, string name, int max)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String || v.GetString() is not { } s)
            return null;
        var trimmed = s.Trim();
        if (trimmed.Length == 0)
            return null;
        return trimmed.Length > max ? trimmed[..max].Trim() : trimmed;
    }

    private static decimal? ReadAmount(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d >= 0m && d <= Money.MaxAmount ? d : null;

    private static DateOnly? ReadDate(JsonElement e, string name) =>
        ReadText(e, name, 20) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
