using OpenBook.Domain.Common;

namespace OpenBook.Domain.Sales;

/// <summary>
/// Whether a quote or sales order priced past its maker's discount limit (L22 S6) may go to the customer. Only
/// <see cref="NotRequired"/> and <see cref="Approved"/> may be sent, printed, offered in the portal or invoiced.
/// </summary>
public enum PriceApproval
{
    /// <summary>Within the limit of whoever saved it last, or saved by someone with none.</summary>
    NotRequired,

    /// <summary>Past the limit: waiting for someone with accountant level in sales.</summary>
    Pending,

    Approved,

    /// <summary>Turned down with a note: change it and save it again, which asks again if it's still past the limit.</summary>
    SentBack,
}

/// <summary>The rules shared by quotes and sales orders for <see cref="PriceApproval"/>.</summary>
public static class PriceApprovals
{
    public const int MaxReasonLength = 2000;

    public static bool CanGoOut(PriceApproval approval) => approval is PriceApproval.NotRequired or PriceApproval.Approved;

    /// <summary>One reason per line, as many as fit.</summary>
    public static string ReasonText(IReadOnlyList<string> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        var text = string.Join('\n', reasons);
        if (text.Length <= MaxReasonLength)
            return text;
        var kept = new List<string>();
        var length = 0;
        foreach (var reason in reasons)
        {
            if (length + reason.Length + 1 > MaxReasonLength - 40)
                break;
            kept.Add(reason);
            length += reason.Length + 1;
        }

        kept.Add($"... and {reasons.Count - kept.Count} more.");
        return string.Join('\n', kept);
    }

    /// <summary>The note a decision takes: required to send it back.</summary>
    public static string? Note(string? note, bool required) =>
        Text.Optional(note, 500, "approval.note_too_long", "Note")
        ?? (required ? throw new DomainException("approval.reason_required", "Say why it's sent back, so they know what to change.") : null);

    /// <summary>The error for a document that has to be approved first.</summary>
    public static DomainException NotApproved(string what, string number, PriceApproval approval) => new(
        "sales.not_approved",
        approval == PriceApproval.SentBack
            ? $"{what} {number} was sent back for its prices: change it and save it again."
            : $"{what} {number} is waiting for approval of its prices.");
}
