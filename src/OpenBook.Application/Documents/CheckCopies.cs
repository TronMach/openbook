using OpenBook.Application.Nonprofit;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Application.Documents;

/// <summary>
/// Copies of a scanned check (L21 K6): other checks with the same check number, drawn on the same account (its keyed hash)
/// for the same amount, still waiting or recorded. That catches a check scanned twice, in one stack or two, and one
/// photographed on a phone and scanned again at the office. A dismissed check doesn't count, nor one whose payment or
/// gift was voided since (it may be recorded again, rightly). Checks without a number, an account or an amount can't be
/// compared; the same file is caught by its hash instead (<see cref="DocumentCaptureService"/>).
/// </summary>
public sealed class CheckCopies(IDocumentStore store, ISalesStore sales, INonprofitStore nonprofit)
{
    /// <summary>
    /// Every other check that is this one, oldest first.
    /// </summary>
    /// <param name="amount">The amount to compare; null takes the check's own (what it was recorded for, else its amount).</param>
    public async Task<IReadOnlyList<CapturedDocument>> OfAsync(CapturedDocument check, decimal? amount = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(check);
        var key = PayerAccounts.NumberKey(check.Number);
        amount ??= check.RecordedAmount ?? check.Total;
        if (check.Kind != DocumentKind.CustomerCheck || key is null || check.PayerAccountHash is not { } hash || amount is not { } wanted)
            return [];
        var copies = new List<CapturedDocument>();
        foreach (var other in await store.ListChecksByAccountAsync(hash, ct))
        {
            if (other.Id == check.Id || other.Status == CapturedDocumentStatus.Dismissed || PayerAccounts.NumberKey(other.Number) != key
                || (other.RecordedAmount ?? other.Total) != wanted)
                continue;
            if (other.Status == CapturedDocumentStatus.Done && !await StandsAsync(other, ct))
                continue;
            copies.Add(other);
        }

        return copies;
    }

    /// <summary>
    /// The copy that stops this check being recorded: one already recorded, else one waiting that was uploaded before it
    /// (of two copies waiting, the first is recorded and the second refused); null when there's none.
    /// </summary>
    public async Task<CapturedDocument?> BeforeAsync(CapturedDocument check, decimal? amount = null, CancellationToken ct = default)
    {
        var copies = await OfAsync(check, amount, ct);
        return copies.FirstOrDefault(c => c.Status == CapturedDocumentStatus.Done) ?? copies.FirstOrDefault(c => UploadedBefore(c, check));
    }

    /// <summary>
    /// Refuses recording a check that's a copy of another (<see cref="BeforeAsync"/>), naming the first so it can be found.
    /// </summary>
    public async Task EnsureNotCopyAsync(CapturedDocument check, decimal amount, CancellationToken ct = default)
    {
        if (await BeforeAsync(check, amount, ct) is { } first)
            throw new DomainException("check.duplicate", Why(first));
    }

    /// <summary>What a refusal says about the first copy.</summary>
    public static string Why(CapturedDocument first)
    {
        ArgumentNullException.ThrowIfNull(first);
        var when = first.CreatedAt.InCompanyTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture);
        return first.Status == CapturedDocumentStatus.Done
            ? $"Check {first.Number} from this account for {first.RecordedAmount ?? first.Total:0.00} was scanned on {when} and is already recorded. Dismiss this copy."
            : $"Check {first.Number} from this account for {first.Total:0.00} was scanned on {when} and is waiting to be recorded. Record that one, or dismiss it first.";
    }

    /// <summary>Uploaded first: by time, then by place in the same upload, then by id (time-ordered, as ids are made).</summary>
    private static bool UploadedBefore(CapturedDocument a, CapturedDocument b) =>
        a.CreatedAt < b.CreatedAt
        || (a.CreatedAt == b.CreatedAt && (a.StackId is not null && a.StackId == b.StackId ? (a.StackIndex ?? 0) < (b.StackIndex ?? 0) : a.Id.CompareTo(b.Id) < 0));

    /// <summary>Whether what a recorded check became still stands (not voided).</summary>
    private async Task<bool> StandsAsync(CapturedDocument check, CancellationToken ct)
    {
        if (check.ResultId is not { } id)
            return true;
        return check.ResultType switch
        {
            PaymentService.EntityType => await sales.GetPaymentAsync(id, ct) is not { Status: DocumentStatus.Voided },
            GiftService.DonationEntity => await nonprofit.GetDonationAsync(id, ct) is not { Status: DocumentStatus.Voided },
            _ => true,
        };
    }
}
