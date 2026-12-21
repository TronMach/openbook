using OpenBook.Domain.Common;

namespace OpenBook.Domain.Companies;

/// <summary>
/// A page on a person's own top bar (<see cref="ViewPreference.Pins"/>): where it goes, where it stands, and the name
/// they gave it (null: the page's usual name).
/// </summary>
public sealed class PinnedPage
{
    private PinnedPage()
    {
        Path = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>0 for the first entry after Home.</summary>
    public int Position { get; internal set; }

    /// <summary>A local path, as <see cref="TopBar.Normalize"/> leaves it.</summary>
    public string Path { get; private set; }

    /// <summary>The person's own name for it; null shows the page's usual name.</summary>
    public string? Name { get; internal set; }

    internal static PinnedPage Create(int position, string path, string? name) =>
        new() { Id = Guid.NewGuid(), Position = position, Path = path, Name = name };
}

/// <summary>The rules of a person's own top bar: what may go on it, and how much.</summary>
public static class TopBar
{
    /// <summary>Entries between Home and Settings.</summary>
    public const int MaxPins = 20;

    public const int MaxNameLength = 40;

    public const int MaxPathLength = 300;

    /// <summary>Rows of links the bar may take on a wide screen (2026-12-21): two unless the person chose.</summary>
    public const int DefaultRows = 2;

    public const int MinRows = 1;

    public const int MaxRows = 3;

    /// <summary>Always on the bar, first and last, so nobody loses the way home or to settings.</summary>
    public static readonly IReadOnlyList<string> Fixed = ["/", "/settings"];

    /// <summary>
    /// The path as it's kept: local (one leading slash, no scheme or host), without a fragment, no blanks or control
    /// characters, and not one of the fixed entries. Throws <c>topbar.path_invalid</c> otherwise.
    /// </summary>
    public static string Normalize(string? path)
    {
        var text = (path ?? string.Empty).Trim();
        var hash = text.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
            text = text[..hash];
        if (text.Length > 1 && text.EndsWith('/') && !text.Contains('?', StringComparison.Ordinal))
            text = text.TrimEnd('/');
        var local = text.Length is > 1 and <= MaxPathLength && text[0] == '/' && text[1] != '/' && text[1] != '\\'
            && text.All(c => c > ' ' && c != '\\' && c != 0x7f && !char.IsWhiteSpace(c));
        if (!local)
            throw new DomainException("topbar.path_invalid", "That isn't a page of OpenBook.");
        if (Fixed.Contains(text.Split('?')[0], StringComparer.OrdinalIgnoreCase))
            throw new DomainException("topbar.path_fixed", "Home and Settings are always on the bar.");
        return text;
    }

    /// <summary>The name trimmed; null when blank. Throws <c>topbar.name_too_long</c> past <see cref="MaxNameLength"/>.</summary>
    public static string? CleanName(string? name) =>
        Text.Optional(name, MaxNameLength, "topbar.name_too_long", "Name");
}
