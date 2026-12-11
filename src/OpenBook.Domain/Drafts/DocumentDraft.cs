using OpenBook.Domain.Common;

namespace OpenBook.Domain.Drafts;

/// <summary>
/// A document not yet saved (L20 E6): what was typed on a new invoice, bill, payment or other form, kept on the server
/// so it outlives the tab and can be continued later. Not books: no journal entry, no number (taken on the real save),
/// not in reports, the books check or the data export. One person owns it; admins see everyone's and may give one to
/// someone else. One person has it open at a time (<see cref="HolderId"/>); someone else may take it over.
/// </summary>
public sealed class DocumentDraft
{
    public const int MaxData = 2 * 1024 * 1024;
    public const int MaxFormKey = 100;
    public const int MaxHref = 500;
    public const int MaxName = 100;

    /// <summary>How long a discarded draft can be brought back, and a saved one's "became" note is kept.</summary>
    public static readonly TimeSpan KeptAfterwards = TimeSpan.FromDays(7);

    /// <summary>Drafts untouched this long are flagged on the list (never removed without asking).</summary>
    public static readonly TimeSpan Old = TimeSpan.FromDays(30);

    /// <summary>Someone counts as having a draft open while their page has said so within this time.</summary>
    public static readonly TimeSpan HeldFor = TimeSpan.FromMinutes(2);

    private DocumentDraft()
    {
        FormKey = Href = Owner = StartedBy = Data = ChangedBy = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>Which form, as <c>FormDraft</c> names it ("invoice-new", "bank-spend-{account}").</summary>
    public string FormKey { get; private set; }

    /// <summary>The form's address, where Continue goes (with <c>?draft=</c> added).</summary>
    public string Href { get; private set; }

    /// <summary>The username of the person whose draft it is.</summary>
    public string Owner { get; private set; }

    public string StartedBy { get; private set; }

    /// <summary>The form's fields as JSON; emptied once the draft became a document.</summary>
    public string Data { get; private set; }

    /// <summary>The customer or vendor chosen, for the list and for erasure.</summary>
    public Guid? PartyId { get; private set; }

    public decimal? Total { get; private set; }

    public int LineCount { get; private set; }

    /// <summary>Saved with "Finish later" (once "Save as draft"), rather than kept automatically.</summary>
    public bool IsSaved { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }
    public string ChangedBy { get; private set; }

    public DateTimeOffset? DiscardedAt { get; private set; }
    public string? DiscardedBy { get; private set; }

    /// <summary>The open page that has it (one page at a time), who that is and when the page last said so.</summary>
    public Guid? HolderId { get; private set; }
    public string? HolderName { get; private set; }
    public DateTimeOffset? HeldSince { get; private set; }
    public DateTimeOffset? HeldAt { get; private set; }

    /// <summary>What it became once saved ("invoice 1043"), and when.</summary>
    public string? Became { get; private set; }
    public DateTimeOffset? BecameAt { get; private set; }

    public bool IsLive => DiscardedAt is null && BecameAt is null;

    public static DocumentDraft Start(Guid id, string formKey, string href, string owner, DateTimeOffset now)
    {
        if (id == Guid.Empty)
            throw new DomainException("draft.id_required", "A draft needs an id.");
        var draft = new DocumentDraft
        {
            Id = id,
            FormKey = Text(formKey, MaxFormKey, "form"),
            Href = Href_(href),
            Owner = Text(owner, MaxName, "owner"),
            StartedBy = owner,
            ChangedBy = owner,
            CreatedAt = now,
            ChangedAt = now,
        };
        return draft;
    }

    /// <summary>Keeps what's on the form now; <paramref name="saved"/> marks it saved on purpose (it stays so).</summary>
    public void Keep(string data, Guid? partyId, decimal? total, int lineCount, bool saved, string by, DateTimeOffset now)
    {
        EnsureLive();
        if (string.IsNullOrEmpty(data) || data.Length > MaxData)
            throw new DomainException("draft.data_invalid", "The draft is empty or larger than 2 MB.");
        Data = data;
        PartyId = partyId == Guid.Empty ? null : partyId;
        Total = total is { } t ? Math.Clamp(decimal.Round(t, 2), -Money.MaxAmount, Money.MaxAmount) : null;
        LineCount = Math.Max(0, lineCount);
        IsSaved |= saved;
        ChangedBy = Text(by, MaxName, "person");
        ChangedAt = now;
    }

    /// <summary>Whether another page than <paramref name="holder"/> has it open now.</summary>
    public bool IsHeldByOther(Guid holder, DateTimeOffset now) =>
        HolderId is { } other && other != holder && HeldAt is { } at && now - at < HeldFor;

    /// <summary>The page <paramref name="holder"/> has it open (taking it over from any other page).</summary>
    public void Hold(Guid holder, string name, DateTimeOffset now)
    {
        if (HolderId != holder)
            HeldSince = now;
        HolderId = holder;
        HolderName = Text(name, MaxName, "person");
        HeldAt = now;
    }

    public void Release(Guid holder)
    {
        if (HolderId != holder)
            return;
        HolderId = null;
        HolderName = null;
        HeldSince = null;
        HeldAt = null;
    }

    public void Discard(string by, DateTimeOffset now)
    {
        EnsureLive();
        DiscardedAt = now;
        DiscardedBy = Text(by, MaxName, "person");
        HolderId = null;
    }

    /// <summary>Brings a discarded draft back within <see cref="KeptAfterwards"/>.</summary>
    public void BringBack(DateTimeOffset now)
    {
        if (DiscardedAt is not { } at || BecameAt is not null)
            throw new DomainException("draft.not_discarded", "This draft wasn't discarded.");
        if (now - at > KeptAfterwards)
            throw new DomainException("draft.gone", "This draft was discarded more than 7 days ago.");
        DiscardedAt = null;
        DiscardedBy = null;
        ChangedAt = now;
    }

    public void GiveTo(string owner, string by, DateTimeOffset now)
    {
        EnsureLive();
        Owner = Text(owner, MaxName, "person");
        ChangedBy = Text(by, MaxName, "person");
        ChangedAt = now;
        HolderId = null;
    }

    /// <summary>The real save: the typing goes, a note of what it became stays for <see cref="KeptAfterwards"/>.</summary>
    public void BecomeDocument(string label, DateTimeOffset now)
    {
        if (BecameAt is not null)
            return;
        Became = string.IsNullOrWhiteSpace(label) ? null : label.Trim()[..Math.Min(label.Trim().Length, MaxName)];
        BecameAt = now;
        Data = "{}";
        HolderId = null;
    }

    private void EnsureLive()
    {
        if (BecameAt is not null)
            throw new DomainException("draft.became_document", Became is null ? "This draft has been saved as a document." : $"This draft became {Became}.");
        if (DiscardedAt is not null)
            throw new DomainException("draft.discarded", "This draft was discarded.");
    }

    private static string Text(string? value, int max, string what)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            throw new DomainException("draft.text_required", $"A draft needs its {what}.");
        return text.Length > max ? text[..max] : text;
    }

    // Only the app's own pages: a draft's Continue link must never lead elsewhere.
    private static string Href_(string? href)
    {
        var text = href?.Trim() ?? "";
        if (!text.StartsWith('/') || text.StartsWith("//", StringComparison.Ordinal) || text.StartsWith("/\\", StringComparison.Ordinal) || text.Length > MaxHref)
            throw new DomainException("draft.href_invalid", "A draft's form must be a page of OpenBook.");
        return text;
    }
}
