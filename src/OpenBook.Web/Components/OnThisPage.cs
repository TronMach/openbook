using Microsoft.AspNetCore.Components;
using OpenBook.Web.Security;

namespace OpenBook.Web.Components;

/// <summary>
/// Links to a part of the page they're on. A bare <c>#void</c> leads to the home page, because pages have
/// <c>&lt;base href="/"&gt;</c>: the page's own address goes before the <c>#</c>, query included, or the page would load
/// again without it.
/// </summary>
public static class OnThisPage
{
    public static string Part(NavigationManager navigation, string id)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        return Part("/" + navigation.ToBaseRelativePath(navigation.Uri).Split('#')[0], id);
    }

    public static string Part(string page, string id) => (AccessRules.LocalPath(page) ?? "/") + "#" + id;
}
