namespace OpenBook.Web.Components.Shortcuts;

/// <summary>
/// One keyboard shortcut as the shortcuts page lists it. <paramref name="Keys"/> is written as the keys are pressed:
/// <c>+</c> joins keys held together, a space separates keys pressed one after the other ("g s": g, then s), and
/// <c>|</c> separates alternatives ("Up|Down"). Key names are the ones <see cref="KeyboardShortcuts.Names"/> knows, or a
/// single character.
/// </summary>
/// <param name="OnCard">What the home page's keyboard card says it does, for the few shown there (it lists them without
/// their group's heading); null for the rest.</param>
public sealed record Shortcut(string Keys, string What, string? OnCard = null)
{
    public bool Featured => OnCard is not null;
}

/// <summary>
/// A group of shortcuts on the page. <paramref name="Scripts"/> are the files in wwwroot whose key handling the group
/// lists: <c>ShortcutListTests</c> checks every key those files handle is in one of their groups.
/// </summary>
public sealed record ShortcutGroup(string Id, string Title, string? Note, IReadOnlyList<Shortcut> Shortcuts, IReadOnlyList<string> Scripts);
