using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;

namespace OpenBook.Application.Import;

/// <summary>An invoice or bill still unpaid in the old program, whose entry came in with the history.</summary>
/// <param name="Party">The customer or vendor by the name they have here.</param>
/// <param name="Amount">What's still unpaid of it.</param>
public sealed record HistoryDocument(OpenDocumentKind Kind, int Line, string Party, string? Number, DateOnly Date, DateOnly? DueDate, decimal Amount);

/// <summary>The history's entry for a document: the receivables or payables account it's on, and the account most of it went to.</summary>
public sealed record HistoryEntry(Guid ControlAccountId, Guid? AccountId, string Memo, decimal Amount);

/// <summary>
/// Finds the imported history's entry for an unpaid invoice or bill, and takes what's unpaid out of it again on the same
/// day, so the document made for it isn't counted twice: every account and every date stays as the old program had it, and
/// the agings list the document.
/// </summary>
public sealed class HistoryDocuments(PostingEngine engine, AccountService accounts)
{
    private readonly Dictionary<DateOnly, IReadOnlyList<JournalEntry>> _days = [];

    /// <summary>How the readers of QuickBooks files begin a transaction's memo: "Invoice 1001 · Acme".</summary>
    public static bool Names(string? memo, OpenDocumentKind kind, string? number, string party)
    {
        ArgumentNullException.ThrowIfNull(party);
        if (memo is null)
            return false;
        var label = $"{(kind == OpenDocumentKind.Invoices ? "Invoice" : "Bill")} {number}".Trim();
        if (!memo.Equals(label, StringComparison.OrdinalIgnoreCase) && !memo.StartsWith(label + " · ", StringComparison.OrdinalIgnoreCase))
            return false;
        // An invoice's number is its own. Bills without one, or with one two vendors use, need the name.
        return kind == OpenDocumentKind.Invoices && number is not null || memo.Contains(party[(party.LastIndexOf(':') + 1)..].Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The standing entry, or null when the history has none for it that covers what's unpaid.</summary>
    public async Task<HistoryEntry?> FindAsync(HistoryDocument document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!_days.TryGetValue(document.Date, out var entries))
            _days[document.Date] = entries = [.. (await engine.ListAllAsync(new JournalEntryFilter(document.Date, document.Date, Source: JournalEntry.ImportSource), ct))
                .Where(e => e.Status == JournalEntryStatus.Posted && e.Kind != JournalEntryKind.Reversal)];
        var chart = await accounts.GetChartAsync(ct);
        foreach (var entry in entries.Where(e => Names(e.Memo, document.Kind, document.Number, document.Party)))
        {
            if (From(chart, document.Kind, entry.Memo!, [.. entry.Lines.Select(l => (l.AccountId, l.Amount))]) is { } found && found.Amount >= document.Amount)
                return found;
        }

        return null;
    }

    /// <summary>What an entry's lines say of the document, or null when none is on receivables (or payables).</summary>
    public static HistoryEntry? From(ChartOfAccounts chart, OpenDocumentKind kind, string memo, IReadOnlyList<(Guid AccountId, decimal Amount)> lines)
    {
        ArgumentNullException.ThrowIfNull(chart);
        ArgumentNullException.ThrowIfNull(lines);
        var invoice = kind == OpenDocumentKind.Invoices;
        var sign = invoice ? 1m : -1m;
        var control = lines.Where(l => chart.Find(l.AccountId)?.Type == (invoice ? AccountType.AccountsReceivable : AccountType.AccountsPayable)).ToList();
        if (control.Count == 0 || control.Sum(l => l.Amount) * sign <= 0m)
            return null;
        // Where most of it went, if a document may post there; tax and shipping lines follow the largest.
        var other = lines.Where(l => l.Amount * sign < 0m && chart.Find(l.AccountId) is { IsActive: true } a
                && (invoice ? a.Type.ClassOf() == AccountClass.Income : a.Type is not (AccountType.AccountsReceivable or AccountType.AccountsPayable or AccountType.Bank or AccountType.CreditCard)))
            .OrderByDescending(l => Math.Abs(l.Amount)).Select(l => (Guid?)l.AccountId).FirstOrDefault();
        return new HistoryEntry(control[0].AccountId, other, memo, control.Sum(l => l.Amount) * sign);
    }

    /// <summary>Takes the document's unpaid amount out of the history on its day: the reverse of what the document posts.</summary>
    public async Task TakeOutAsync(HistoryDocument document, Guid controlAccountId, Guid accountId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var invoice = document.Kind == OpenDocumentKind.Invoices;
        var (debit, credit) = invoice ? (accountId, controlAccountId) : (controlAccountId, accountId);
        var name = $"{(invoice ? "Invoice" : "Bill")} {document.Number}".Trim();
        await engine.PostAsync(new PostJournalEntryCommand(document.Date,
            [JournalLineDraft.Dr(debit, document.Amount), JournalLineDraft.Cr(credit, document.Amount)],
            JournalEntry.Fit($"{name} · {document.Party}: unpaid when moving in, so it's {(invoice ? "an invoice" : "a bill")} of its own now and comes out of the imported history")), ct);
    }
}
