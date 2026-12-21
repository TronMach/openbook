using OpenBook.Domain.Common;

namespace OpenBook.Domain.Companies;

/// <summary>
/// How the screens are laid out for a person: the full menu, or the simple view for a one-person business (a task
/// menu bar, a workflow home page). Only what's shown changes; every page, rule and permission is the same in both.
/// </summary>
public enum ViewMode
{
    Full,
    Simple,
}

/// <summary>
/// How the full view's main menu is drawn: a bar of area links (the default), or a drop-down per area listing its
/// pages. Like the view, only what's shown changes.
/// </summary>
public enum MenuStyle
{
    Bar,
    DropDowns,
}

/// <summary>
/// A person's own choices of how the screens look, one row per user (not audited, like dashboard panels): their view
/// (null = the company's default), the full view's menu style, whether
/// the menus show each area's picture beside its name, whether the home page shows the keyboard card, and their own
/// top bar.
/// </summary>
public sealed class ViewPreference
{
    private readonly List<PinnedPage> _pins = [];

    private ViewPreference()
    {
        Username = string.Empty;
    }

    public string Username { get; private set; }

    /// <summary>The view they chose; null when they've only chosen a menu style and follow the company's default view.</summary>
    public ViewMode? Mode { get; private set; }

    public MenuStyle Menu { get; private set; }

    /// <summary>True when they'd rather the menus showed only names, without each area's picture.</summary>
    public bool HideIcons { get; private set; }

    /// <summary>True when they've put away the home page's "Work faster with the keyboard" card.</summary>
    public bool HideShortcutsCard { get; private set; }

    /// <summary>
    /// True once they've changed their top bar: then <see cref="Pins"/> is the whole bar between Home and Settings (it
    /// may be empty). False: the bar is the edition's usual one.
    /// </summary>
    public bool OwnBar { get; private set; }

    /// <summary>
    /// How many rows of links the bar may take on a wide screen before the rest go under More ▾ (1 to 3; 2 unless they
    /// chose, 2026-12-21). Phones keep one row whatever this says.
    /// </summary>
    public int BarRows { get; private set; } = TopBar.DefaultRows;

    /// <summary>Their own top bar between Home and Settings, in order (only while <see cref="OwnBar"/>).</summary>
    public IReadOnlyList<PinnedPage> Pins => [.. _pins.OrderBy(p => p.Position)];

    public static ViewPreference Create(string username) => new()
    {
        Username = Text.Optional(username, 100, "view.user_invalid", "User") ?? throw new DomainException("view.user_invalid", "No user."),
    };

    public static ViewPreference Create(string username, ViewMode mode)
    {
        var preference = Create(username);
        preference.Set(mode);
        return preference;
    }

    public void Set(ViewMode mode) =>
        Mode = Enum.IsDefined(mode) ? mode : throw new DomainException("view.invalid", $"Unknown view {mode}.");

    public void Set(MenuStyle menu) =>
        Menu = Enum.IsDefined(menu) ? menu : throw new DomainException("view.menu_invalid", $"Unknown menu style {menu}.");

    public void ShowIcons(bool show) => HideIcons = !show;

    public void ShowShortcutsCard(bool show) => HideShortcutsCard = !show;

    /// <summary>The most reports a person can star.</summary>
    public const int MaxStarred = 20;

    /// <summary>
    /// The reports they starred for the Reports front page (first-look review, 2026-12-21): report keys, comma-separated,
    /// in the order starred. Null when none.
    /// </summary>
    public string? StarredReports { get; private set; }

    /// <summary>The starred report keys, in the order starred.</summary>
    public IReadOnlyList<string> Starred => (StarredReports ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Stars a report (at the end) or takes its star off. A key is lower-case letters, digits and dashes.</summary>
    public void Star(string key, bool starred)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 60 || !key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            throw new DomainException("reports.star_invalid", "That isn't a report.");
        var keys = Starred.Where(k => k != key).ToList();
        if (starred)
        {
            if (keys.Count >= MaxStarred)
                throw new DomainException("reports.star_limit", $"Up to {MaxStarred} reports can be starred. Take a star off one first.");
            keys.Add(key);
        }

        StarredReports = keys.Count == 0 ? null : string.Join(',', keys);
    }

    /// <summary>How many rows of links their top bar may take (<see cref="TopBar.MinRows"/> to <see cref="TopBar.MaxRows"/>).</summary>
    public void SetBarRows(int rows) =>
        BarRows = rows is >= TopBar.MinRows and <= TopBar.MaxRows
            ? rows
            : throw new DomainException("topbar.rows_invalid", $"The top bar takes {TopBar.MinRows} to {TopBar.MaxRows} rows.");

    /// <summary>
    /// Adds a page at the end of their bar; nothing happens when it's there already. The first change to the bar
    /// starts from <paramref name="usual"/> (the edition's areas), so pinning one page keeps the rest.
    /// </summary>
    public void Pin(string path, string? name, IEnumerable<string> usual)
    {
        var clean = TopBar.Normalize(path);
        var cleanName = TopBar.CleanName(name);
        StartOwnBar(usual);
        if (Find(clean) is not null)
            return;
        if (_pins.Count >= TopBar.MaxPins)
            throw new DomainException("topbar.full", $"The top bar holds at most {TopBar.MaxPins} pages besides Home and Settings.");
        _pins.Add(PinnedPage.Create(_pins.Count, clean, cleanName));
    }

    /// <summary>Takes a page off their bar; nothing happens when it isn't on it.</summary>
    public void Unpin(string path, IEnumerable<string> usual)
    {
        var clean = TopBar.Normalize(path);
        StartOwnBar(usual);
        if (Find(clean) is { } pin)
        {
            _pins.Remove(pin);
            Renumber(Pins);
        }
    }

    /// <summary>Moves a page one place earlier (<paramref name="by"/> −1) or later (+1); the ends stay where they are.</summary>
    public void Move(string path, int by, IEnumerable<string> usual)
    {
        if (by is not (-1 or 1))
            throw new DomainException("topbar.move_invalid", "A page moves one place at a time.");
        var clean = TopBar.Normalize(path);
        StartOwnBar(usual);
        var order = Pins.ToList();
        var at = order.FindIndex(p => Same(p.Path, clean));
        if (at < 0)
            throw new DomainException("topbar.not_pinned", "That page isn't on your top bar.");
        var to = at + by;
        if (to < 0 || to >= order.Count)
            return;
        (order[at], order[to]) = (order[to], order[at]);
        Renumber(order);
    }

    /// <summary>Gives a page on their bar a name of their own (blank: its usual name again).</summary>
    public void Rename(string path, string? name, IEnumerable<string> usual)
    {
        var clean = TopBar.Normalize(path);
        var cleanName = TopBar.CleanName(name);
        StartOwnBar(usual);
        var pin = Find(clean) ?? throw new DomainException("topbar.not_pinned", "That page isn't on your top bar.");
        pin.Name = cleanName;
    }

    /// <summary>
    /// Makes <paramref name="pages"/> their whole bar between Home and Settings, in that order (an import from a file).
    /// Everything is checked before anything changes: a page that can't go on the bar, a name too long or more than
    /// <see cref="TopBar.MaxPins"/> pages leaves the bar as it was. A page listed twice is kept once, where it first comes.
    /// </summary>
    public void ReplaceBar(IEnumerable<(string Path, string? Name)> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var clean = new List<(string Path, string? Name)>();
        foreach (var (path, name) in pages)
        {
            var cleanPath = TopBar.Normalize(path);
            var cleanName = TopBar.CleanName(name);
            if (clean.Exists(p => Same(p.Path, cleanPath)))
                continue;
            clean.Add((cleanPath, cleanName));
        }

        if (clean.Count > TopBar.MaxPins)
            throw new DomainException("topbar.full", $"The top bar holds at most {TopBar.MaxPins} pages besides Home and Settings.");
        OwnBar = true;
        _pins.Clear();
        foreach (var (path, name) in clean)
            _pins.Add(PinnedPage.Create(_pins.Count, path, name));
    }

    /// <summary>Goes back to the edition's usual bar, following its changes from now on.</summary>
    public void ResetBar()
    {
        _pins.Clear();
        OwnBar = false;
    }

    private void StartOwnBar(IEnumerable<string> usual)
    {
        ArgumentNullException.ThrowIfNull(usual);
        if (OwnBar)
            return;
        OwnBar = true;
        _pins.Clear();
        foreach (var path in usual.Where(p => !TopBar.Fixed.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(TopBar.MaxPins))
            _pins.Add(PinnedPage.Create(_pins.Count, TopBar.Normalize(path), null));
    }

    private PinnedPage? Find(string path) => _pins.FirstOrDefault(p => Same(p.Path, path));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void Renumber(IEnumerable<PinnedPage> order)
    {
        var i = 0;
        foreach (var pin in order)
            pin.Position = i++;
    }
}
