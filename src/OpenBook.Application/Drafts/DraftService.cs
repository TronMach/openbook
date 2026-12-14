using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Drafts;

namespace OpenBook.Application.Drafts;

public interface IDraftStore
{
    Task<DocumentDraft?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Drafts of <paramref name="owner"/> (everyone's when null), newest change first; discarded and saved ones too.</summary>
    Task<IReadOnlyList<DocumentDraft>> ListAsync(string? owner, CancellationToken ct);

    /// <summary>How many live drafts each person has (without their typing), for the top bar.</summary>
    Task<IReadOnlyDictionary<string, int>> CountLiveAsync(CancellationToken ct);

    /// <summary>Removes drafts discarded or saved as documents before <paramref name="before"/>.</summary>
    Task<int> RemoveEndedAsync(DateTimeOffset before, CancellationToken ct);

    void Add(DocumentDraft draft);
    void Remove(DocumentDraft draft);
    void Add(AuditRecord record);
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>What a form keeps: its fields as JSON and a summary for the list.</summary>
public sealed record KeepDraftCommand(
    Guid Id, Guid Holder, string FormKey, string Href, string Data, Guid? PartyId = null, decimal? Total = null, int LineCount = 0, bool Saved = false);

public enum KeepOutcome
{
    Kept,

    /// <summary>Another page took the draft over: the typing here goes on as a new draft.</summary>
    TakenOver,

    /// <summary>It was saved as a document (<see cref="KeepResult.Became"/>), or discarded, meanwhile.</summary>
    Ended,
}

public sealed record KeepResult(KeepOutcome Outcome, string? Became = null, string? By = null);

/// <summary>Whether a draft could be opened on this page, or who else has it open and since when.</summary>
public sealed record HoldResult(DocumentDraft Draft, string? HeldBy, DateTimeOffset? HeldSince)
{
    public bool Held => HeldBy is null;
}

/// <summary>
/// Saved drafts (L20 E6). Each person sees and continues only their own; someone who may see everyone's
/// (<c>seesAll</c>, from the access rule for <c>/drafts/everyone</c>: admins) sees, continues, discards and gives away
/// anyone's. Keeping a draft writes no audit record (it changes no books and happens every few seconds); discarding,
/// bringing back and giving one away do.
/// </summary>
public sealed class DraftService(IDraftStore store, ICurrentUser user, IClock clock, OpenBook.Application.Companies.ICompanyStore companies)
{
    public const string Entity = "document_draft";

    /// <summary>The live drafts the person may see: their own, or everyone's.</summary>
    public async Task<IReadOnlyList<DocumentDraft>> ListAsync(bool seesAll, CancellationToken ct = default) =>
        [.. (await store.ListAsync(seesAll ? null : user.Actor, ct)).Where(d => d.IsLive)];

    /// <summary>The person's live drafts, and (for someone who sees everyone's) everyone else's.</summary>
    public async Task<(int Yours, int Others)> CountAsync(bool seesAll, CancellationToken ct = default)
    {
        var counts = await store.CountLiveAsync(ct);
        var yours = counts.GetValueOrDefault(user.Actor);
        return (yours, seesAll ? counts.Values.Sum() - yours : 0);
    }

    /// <summary>Drafts discarded in the last 7 days the person may see, the most recently discarded first.</summary>
    public async Task<IReadOnlyList<DocumentDraft>> ListDiscardedAsync(bool seesAll, CancellationToken ct = default)
    {
        var since = clock.UtcNow - DocumentDraft.KeptAfterwards;
        return [.. (await store.ListAsync(seesAll ? null : user.Actor, ct)).Where(d => d.BecameAt is null && d.DiscardedAt >= since)
            .OrderByDescending(d => d.DiscardedAt)];
    }

    /// <summary>
    /// Removes discarded drafts for good, so they can't be brought back (2026-12-14): everyone's when
    /// <paramref name="everyone"/>, else the admin's own. Admins only (<paramref name="seesAll"/>). Each one removed
    /// writes an audit record. Returns how many went.
    /// </summary>
    public async Task<int> ClearDiscardedAsync(bool seesAll, bool everyone, CancellationToken ct = default)
    {
        if (!seesAll)
            throw new DomainException("draft.clear_not_allowed", "Only an admin can clear discarded drafts.");
        var discarded = (await store.ListAsync(everyone ? null : user.Actor, ct)).Where(d => d.BecameAt is null && d.DiscardedAt is not null).ToList();
        foreach (var draft in discarded)
        {
            store.Add(Audit(AuditAction.Deleted, draft, new { draft.FormKey, draft.Owner, Cleared = true }));
            store.Remove(draft);
        }

        if (discarded.Count > 0)
            await store.SaveChangesAsync(ct);
        return discarded.Count;
    }

    /// <summary>The person's own newest live draft of a form, to offer on a new one.</summary>
    public async Task<DocumentDraft?> LatestAsync(string formKey, CancellationToken ct = default) =>
        (await store.ListAsync(user.Actor, ct)).Where(d => d.IsLive && string.Equals(d.FormKey, formKey, StringComparison.Ordinal))
            .MaxBy(d => d.ChangedAt);

    /// <summary>A draft the person may see, live or not; null when there's none.</summary>
    public async Task<DocumentDraft?> GetAsync(Guid id, bool seesAll, CancellationToken ct = default) =>
        await store.GetAsync(id, ct) is { } draft && May(draft, seesAll) ? draft : null;

    /// <summary>
    /// Opens a draft on a page: refused when someone else's page has it, unless <paramref name="takeOver"/>, which
    /// takes it from them (their page then keeps their later typing as a new draft).
    /// </summary>
    public async Task<HoldResult> HoldAsync(Guid id, Guid holder, bool seesAll, bool takeOver, CancellationToken ct = default)
    {
        var draft = await Live(id, seesAll, ct);
        var now = clock.UtcNow;
        // The person's own other page (often one left behind, whose connection hasn't closed yet) is taken over without asking.
        if (draft.IsHeldByOther(holder, now) && !takeOver && !string.Equals(draft.HolderName, user.Actor, StringComparison.Ordinal))
            return new HoldResult(draft, draft.HolderName, draft.HeldSince);
        draft.Hold(holder, user.Actor, now);
        await store.SaveChangesAsync(ct);
        return new HoldResult(draft, null, null);
    }

    /// <summary>
    /// Keeps what's on a form, starting the draft (owned by the person) the first time. A draft another page has
    /// taken over, or one saved or discarded meanwhile, is left as it is and the outcome says so.
    /// </summary>
    public async Task<KeepResult> KeepAsync(KeepDraftCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = clock.UtcNow;
        var draft = await store.GetAsync(command.Id, ct);
        if (draft is null)
        {
            draft = DocumentDraft.Start(command.Id, command.FormKey, command.Href, user.Actor, now);
            store.Add(draft);
        }
        else if (!string.Equals(draft.Owner, user.Actor, StringComparison.Ordinal) && draft.HolderId != command.Holder)
        {
            // Someone else's draft is kept only by the page that opened it (an admin continuing it).
            return new KeepResult(KeepOutcome.TakenOver, By: draft.HolderName);
        }
        else if (!draft.IsLive)
        {
            return new KeepResult(KeepOutcome.Ended, draft.Became, draft.DiscardedBy);
        }
        else if (draft.IsHeldByOther(command.Holder, now))
        {
            return new KeepResult(KeepOutcome.TakenOver, By: draft.HolderName);
        }

        draft.Keep(command.Data, command.PartyId, command.Total, command.LineCount, command.Saved, user.Actor, now);
        draft.Hold(command.Holder, user.Actor, now);
        await store.SaveChangesAsync(ct);
        return new KeepResult(KeepOutcome.Kept);
    }

    /// <summary>The page with the draft closed: someone else may open it without taking it over.</summary>
    public async Task ReleaseAsync(Guid id, Guid holder, CancellationToken ct = default)
    {
        if (await store.GetAsync(id, ct) is not { } draft || draft.HolderId != holder)
            return;
        draft.Release(holder);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>The form was saved as a document: the draft goes, noting what it became for anyone still on it.</summary>
    public async Task BecomeAsync(Guid id, string label, CancellationToken ct = default)
    {
        if (await store.GetAsync(id, ct) is not { } draft || !draft.IsLive)
            return;
        draft.BecomeDocument(label, clock.UtcNow);
        await store.SaveChangesAsync(ct);
    }

    public async Task DiscardAsync(Guid id, bool seesAll, CancellationToken ct = default)
    {
        var draft = await Live(id, seesAll, ct);
        draft.Discard(user.Actor, clock.UtcNow);
        store.Add(Audit(AuditAction.Updated, draft, new { draft.FormKey, draft.Owner, Discarded = true }));
        await store.SaveChangesAsync(ct);
    }

    public async Task BringBackAsync(Guid id, bool seesAll, CancellationToken ct = default)
    {
        var draft = await store.GetAsync(id, ct) is { } found && May(found, seesAll) ? found
            : throw new EntityNotFoundException("draft", id);
        draft.BringBack(clock.UtcNow);
        store.Add(Audit(AuditAction.Restored, draft, new { draft.FormKey, draft.Owner }));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Gives a draft to someone else (admins: <paramref name="seesAll"/>).</summary>
    public async Task GiveAsync(Guid id, string toUsername, bool seesAll, CancellationToken ct = default)
    {
        if (!seesAll)
            throw new DomainException("draft.give_not_allowed", "Only an admin can give a draft to someone else.");
        var to = (await companies.ListUsersAsync(ct)).FirstOrDefault(u => u.IsActive && string.Equals(u.Username, toUsername?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainException("draft.person_unknown", "Choose someone who can sign in to give the draft to.");
        var draft = await Live(id, seesAll, ct);
        var before = draft.Owner;
        draft.GiveTo(to.Username, user.Actor, clock.UtcNow);
        store.Add(Audit(AuditAction.Updated, draft, new { draft.FormKey, From = before, To = draft.Owner }));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Removes drafts discarded or saved more than 7 days ago (the hourly job).</summary>
    public Task<int> RemoveEndedAsync(CancellationToken ct = default) => store.RemoveEndedAsync(clock.UtcNow - DocumentDraft.KeptAfterwards, ct);

    private bool May(DocumentDraft draft, bool seesAll) => seesAll || string.Equals(draft.Owner, user.Actor, StringComparison.Ordinal);

    private async Task<DocumentDraft> Live(Guid id, bool seesAll, CancellationToken ct)
    {
        var draft = await store.GetAsync(id, ct) is { } found && May(found, seesAll) ? found
            : throw new EntityNotFoundException("draft", id);
        if (draft.BecameAt is not null)
            throw new DomainException("draft.became_document", draft.Became is null ? "This draft has been saved as a document." : $"This draft became {draft.Became}.");
        if (draft.DiscardedAt is not null)
            throw new DomainException("draft.discarded", "This draft was discarded.");
        return draft;
    }

    // The typing itself stays out of the audit log: webhooks send audit snapshots.
    private AuditRecord Audit(AuditAction action, DocumentDraft draft, object after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, Entity, draft.Id, null, JsonSerializer.Serialize(after));
}
