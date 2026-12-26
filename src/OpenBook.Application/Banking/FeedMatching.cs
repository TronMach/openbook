using System.Text.RegularExpressions;
using OpenBook.Domain.Banking;

namespace OpenBook.Application.Banking;

/// <summary>What a bank's line says about itself: its check number, who it was, and whether it's money taken back.</summary>
public static partial class FeedText
{
    /// <summary>Words a bank puts on lines of every kind, which say nothing of who was paid.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "ACH", "ATM", "AUTH", "BILL", "BILLPAY", "CARD", "CARDS", "CHECK", "CHECKCARD", "CHK", "CK", "CO", "CREDIT", "CRD", "DBT", "DDA", "DEBIT", "DEPOSIT", "DES", "DIRECT", "EFT",
        "ELECTRONIC", "ENTRY", "EXTERNAL", "FROM", "ID", "INDN", "INTERNET", "MOBILE", "NO", "NUMBER", "ON", "ONLINE", "PAID", "PAYMENT", "PAYMENTS", "PMT", "POS", "PPD", "CCD", "WEB",
        "PURCHASE", "RECURRING", "REF", "THE", "TO", "TRANSACTION", "TRANSFER", "TYPE", "VISA", "MASTERCARD", "WIRE", "WITHDRAWAL", "XX", "XXX", "XXXX",
    };

    /// <summary>The check number of a line of money going out: its reference, or the number after "Check" in its text. Without leading zeros.</summary>
    public static string? CheckNumber(BankFeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.IsMoneyIn)
            return null;
        if (Number(item.Reference) is { } reference)
            return reference;
        foreach (var text in new[] { item.Payee, item.Memo })
        {
            if (text is not null && CheckText().Match(text) is { Success: true } match)
                return Number(match.Groups[1].Value);
        }

        return null;
    }

    /// <summary>A number of up to 15 figures as it's compared, or null for anything else.</summary>
    public static string? Number(string? text) =>
        PositivePayService.IsCheckNumber(text) && text!.Trim().TrimStart('0') is { Length: > 0 } number ? number : null;

    /// <summary>
    /// Who a line is from or to, as lines of the same payee share it: its words without numbers, store codes and what banks
    /// add to every line. Null when nothing is left ("CHECK 1042", "ATM WITHDRAWAL").
    /// </summary>
    public static string? Who(BankFeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var words = NotWord().Split((item.Payee ?? item.Memo ?? "").ToUpperInvariant())
            .Where(w => w.Length > 1 && !w.Any(char.IsDigit) && !Common.Contains(w)).ToList();
        return words.Sum(w => w.Length) < 3 ? null : string.Join(' ', words);
    }

    /// <summary>A line of money the bank took back: a returned deposit, not a payment made.</summary>
    public static bool IsReturn(BankFeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return !item.IsMoneyIn && Returned().IsMatch($"{item.Payee} {item.Memo}");
    }

    [GeneratedRegex(@"^\s*(?:CHECK|CHEQUE|CHK|CK)\s*(?:PAID)?\s*(?:#|NO\.?|NUMBER)?\s*(\d{2,15})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex CheckText();

    [GeneratedRegex(@"[^\p{L}\p{N}&']+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NotWord();

    [GeneratedRegex(@"\b(?:RETURN|RETURNED|RETD|RTND|RTN|RTD|NSF|BOUNCED|CHARGE\s?BACK|UNPAID|REVERSAL|REVERSED|DISHONOU?RED|DEPOSITED\s+ITEM|INSUFFICIENT|UNCOLLECTED)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Returned();
}

/// <summary>Which of an entry's lines on the account the bank's lines already stand for.</summary>
public static class FeedCoverage
{
    /// <summary>
    /// The lines still waiting for the bank, given the amounts of the bank's lines matched to the entry: one for the whole
    /// entry leaves none; one for a single line (a returned check and the bank's fee for it, which the bank lists apart)
    /// leaves the others.
    /// </summary>
    public static IReadOnlyList<AccountLine> Left(IReadOnlyList<AccountLine> lines, IEnumerable<decimal> matched)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(matched);
        var left = lines.ToList();
        foreach (var amount in matched)
        {
            var at = left.Count > 1 && left.Sum(l => l.Amount) != amount ? left.FindIndex(l => l.Amount == amount) : -1;
            if (at < 0)
                return [];
            left.RemoveAt(at);
        }

        return left;
    }

    /// <summary>The amounts matched to each entry: a line matched to several entries stands for the whole of each, given as null.</summary>
    public static IReadOnlyDictionary<Guid, List<decimal?>> ByEntry(IEnumerable<BankFeedItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var found = new Dictionary<Guid, List<decimal?>>();
        foreach (var item in items.Where(i => i.Status == BankFeedStatus.Matched))
        {
            var entries = item.MatchedEntryIds;
            foreach (var entry in entries)
            {
                if (!found.TryGetValue(entry, out var amounts))
                    found[entry] = amounts = [];
                amounts.Add(entries.Count == 1 ? item.Amount : null);
            }
        }

        return found;
    }

    /// <inheritdoc cref="Left(IReadOnlyList{AccountLine}, IEnumerable{decimal})"/>
    public static IReadOnlyList<AccountLine> Left(IReadOnlyList<AccountLine> lines, List<decimal?>? matched) =>
        matched is null ? lines : matched.Contains(null) ? [] : Left(lines, matched.Select(a => a!.Value));
}
