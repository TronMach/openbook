using OpenBook.Domain.Documents;

namespace OpenBook.Application.Documents;

/// <summary>
/// One upload of checks (L21 K4) as its review list: every check in the order it came, what was read against what was
/// recorded, and the next one to check.
/// </summary>
public sealed record CheckStackReview(Guid Id, DateTimeOffset UploadedAt, string? UploadedBy, IReadOnlyList<CapturedDocument> Parts)
{
    /// <summary>The checks found, leaving out pages set aside as a check's back with no front.</summary>
    public IEnumerable<CapturedDocument> Checks => Parts.Where(p => !p.BackOnly);

    public IEnumerable<CapturedDocument> Waiting => Checks.Where(p => p.Status == CapturedDocumentStatus.New);

    public IEnumerable<CapturedDocument> Recorded => Checks.Where(p => p.Status == CapturedDocumentStatus.Done);

    public IEnumerable<CapturedDocument> Dismissed => Checks.Where(p => p.Status == CapturedDocumentStatus.Dismissed);

    /// <summary>What was read from every check that wasn't dismissed (the amount to record; blank ones count nothing).</summary>
    public decimal ReadTotal => Checks.Where(p => p.Status != CapturedDocumentStatus.Dismissed).Sum(p => p.Total ?? 0m);

    /// <summary>What the recorded checks were read as, to weigh against <see cref="RecordedTotal"/>.</summary>
    public decimal RecordedReadTotal => Recorded.Sum(p => p.Total ?? 0m);

    /// <summary>What the recorded checks were recorded for (as read, for a check recorded before it was kept).</summary>
    public decimal RecordedTotal => Recorded.Sum(p => p.RecordedAmount ?? p.Total ?? 0m);

    public decimal WaitingTotal => Waiting.Sum(p => p.Total ?? 0m);

    /// <summary>Checks not dismissed whose amount is still blank (not read, or the figures and words disagree).</summary>
    public int WithoutAmount => Checks.Count(p => p.Status != CapturedDocumentStatus.Dismissed && p.Total is null);

    /// <summary>The first check still to record, in the upload's order.</summary>
    public CapturedDocument? Next => Waiting.FirstOrDefault();

    /// <summary>The next still to record after this one, going round to the start; null when it's the only one left.</summary>
    public CapturedDocument? NextAfter(Guid id)
    {
        var at = Parts.FirstOrDefault(p => p.Id == id)?.StackIndex ?? 0;
        return Waiting.Where(p => p.Id != id).OrderBy(p => p.StackIndex <= at ? 1 : 0).ThenBy(p => p.StackIndex).FirstOrDefault();
    }
}

/// <summary>An upload of checks in a list of recent ones.</summary>
public sealed record CheckStackSummary(Guid Id, DateTimeOffset UploadedAt, string? UploadedBy, int Checks, int Waiting);

public sealed class CheckStackService(DocumentCaptureService documents)
{
    /// <summary>An upload of checks, or null when there's none (or nothing of it this person reaches).</summary>
    public async Task<CheckStackReview?> GetAsync(Guid stackId, CancellationToken ct = default)
    {
        var parts = (await documents.ListStackAsync(stackId, ct)).Where(d => d.Kind == DocumentKind.CustomerCheck).ToList();
        return parts.Count == 0 ? null : new CheckStackReview(stackId, parts.Min(p => p.CreatedAt), parts[0].CreatedBy, parts);
    }

    /// <summary>The latest uploads of more than one check, newest first.</summary>
    public async Task<IReadOnlyList<CheckStackSummary>> RecentAsync(int count = 10, CancellationToken ct = default) =>
        [.. (await documents.ListAsync(ct)).Where(d => d.StackId is not null && d.Kind == DocumentKind.CustomerCheck)
            .GroupBy(d => d.StackId!.Value)
            .Select(g => new CheckStackSummary(g.Key, g.Min(d => d.CreatedAt), g.OrderBy(d => d.StackIndex).First().CreatedBy,
                g.Count(d => !d.BackOnly), g.Count(d => !d.BackOnly && d.Status == CapturedDocumentStatus.New)))
            .Where(s => s.Checks > 1).OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id).Take(count)];
}
