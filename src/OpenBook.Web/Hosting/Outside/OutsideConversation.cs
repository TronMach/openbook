namespace OpenBook.Web.Hosting.Outside;

/// <summary>One line from the Cloudflare set-up to the helper's window.</summary>
/// <param name="Step"><c>open</c> (a page for the person's browser), <c>progress</c>, <c>choose</c> (wants a reply), <c>done</c> or <c>error</c>.</param>
/// <param name="NeedsName">With <c>choose</c>: a name for customers' links has to be chosen.</param>
/// <param name="NeedsStaffName">The same for OpenBook's own people.</param>
public sealed record OutsideMessage(string Step, string? Text = null, string? Url = null, IReadOnlyList<CloudflareDomain>? Domains = null, OutsideResult? Result = null,
    bool NeedsName = false, bool NeedsStaffName = false);

/// <summary>
/// What the person chose: the domain and the names in front of it, for customers and for OpenBook's own people as
/// <see cref="OutsideMessage"/> asked; or <paramref name="Again"/>, to list the domains again.
/// </summary>
public sealed record OutsideReply(string? Domain, string? Name, bool Again = false, string? StaffName = null);

/// <summary>
/// The set-up talks with the window while it runs, rather than in one command after another, so Cloudflare's access stays
/// in one process's memory and is never written down or passed along.
/// </summary>
public interface IOutsideConversation
{
    Task SayAsync(OutsideMessage message, CancellationToken ct);

    Task<OutsideReply> AskAsync(OutsideMessage message, CancellationToken ct);
}
