using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Localization;
using OpenBook.Application.Companies;
using OpenBook.Application.Reporting;
using OpenBook.Application.Search;
using OpenBook.Domain.Companies;
using OpenBook.Web.Help;
using OpenBook.Web.Localization;
using OpenBook.Web.Security;

namespace OpenBook.Web.Components.GoToAnything;

/// <summary>A place the Go to anything box can open: its address, its name and where it lives ("Sales", "Settings: Company").</summary>
public sealed record GoToPlace(string Href, string Label, string Where);

/// <summary>
/// What the Go to anything box found for what was typed: pages, reports, settings and guide chapters
/// (<paramref name="Places"/>, best first), then customers, vendors, items and documents (<paramref name="Records"/>,
/// as Search finds them). <paramref name="MoreRecords"/> when Search has more than these.
/// </summary>
public sealed record GoToResults(string Query, IReadOnlyList<GoToPlace> Places, IReadOnlyList<GoToPlace> Records, bool MoreRecords);

/// <summary>
/// Go to anything (Ctrl + K): finds any page, report, setting or record by part of its name. The pages come from the
/// menus (<see cref="PageCatalog"/>, every edition's, the person's own first), the reports from
/// <see cref="ReportCatalog"/>, the settings from <see cref="SettingsCatalog"/> (with their keywords), the guide's
/// chapters from <see cref="HelpGuide"/>, and records from <see cref="SearchService"/>; only what the person can open
/// (<see cref="AccessRules.CanReach"/>) is offered. Reads nothing that changes the books.
/// </summary>
public sealed class GoToFinder(
    IStringLocalizer<SharedResource> L,
    ViewModeService views,
    ReportCatalog reports,
    SettingsCatalog settings,
    SearchService search,
    HelpGuide guide)
{
    /// <summary>How many places and records the box shows; the Go to page shows more.</summary>
    public const int BoxPlaces = 8;
    public const int BoxRecords = 8;

    /// <summary>The longest text looked for, so a pasted page of text doesn't become a long search.</summary>
    public const int MaxQueryLength = 100;

    public async Task<GoToResults> FindAsync(ClaimsPrincipal user, string? query, int maxPlaces = BoxPlaces, int maxRecords = BoxRecords, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var q = OpenBook.Domain.Common.TextCleaning.Clean(query ?? string.Empty).Trim();
        if (q.Length > MaxQueryLength)
            q = q[..MaxQueryLength];
        if (Fold(q).Length == 0)
            return new GoToResults(q, [], [], false);

        var candidates = await CandidatesAsync(user, ct);
        var places = candidates
            .Select((c, index) => (c.Place, Score: Score(q, c.Place.Label, c.Extra) - c.Penalty, index))
            .Where(c => c.Score > 0)
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Place.Label.Length)
            .ThenBy(c => c.index)
            .Take(maxPlaces)
            .Select(c => c.Place)
            .ToList();

        var records = new List<GoToPlace>();
        var more = false;
        if (q.Length >= 2 && maxRecords > 0)
        {
            var found = await search.SearchAsync(q, ct);
            var reachable = found.Hits.Select(h => (Hit: h, Href: SearchLinks.Href(h))).Where(h => user.CanReach(h.Href)).ToList();
            records.AddRange(reachable.Take(maxRecords).Select(h => new GoToPlace(h.Href, h.Hit.Title,
                string.IsNullOrWhiteSpace(h.Hit.Detail) ? SearchLinks.Heading(h.Hit.Kind, L) : $"{SearchLinks.Heading(h.Hit.Kind, L)} · {h.Hit.Detail}")));
            more = found.Truncated || reachable.Count > maxRecords;
        }

        return new GoToResults(q, places, records, more);
    }

    private sealed record Candidate(GoToPlace Place, string Extra, int Penalty);

    // Every place the person can open, each address once: the areas, the menus' pages (their edition's first), the
    // centers, the reports, the settings, their own account's pages and the guide's chapters.
    private async Task<List<Candidate>> CandidatesAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var view = await views.CurrentAsync(ct);
        var catalog = new PageCatalog(L);
        var list = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string href, string label, string where, string extra = "", int penalty = 0)
        {
            if (string.IsNullOrWhiteSpace(label) || !user.CanReach(href) || !seen.Add(href.Split('#')[0]))
                return;
            list.Add(new Candidate(new GoToPlace(href, label, where), $"{where} {extra}", penalty));
        }

        foreach (var area in Editions.Menu(view.Edition, view.Settlements, view.Dispatch, view.Payroll).Append("/settings"))
            Add(area, catalog.AreaLabel(area, view.Edition) ?? PageCatalog.Humanize(area), L["Area"]);
        foreach (var group in catalog.Groups(view.Edition, view.Settlements, view.Dispatch, view.Payroll))
        {
            foreach (var link in group.Links.OfType<PageLink>())
                Add(link.Href, link.Label, group.Title);
        }

        foreach (var report in reports.All)
            Add(report.Path, report.Title, L["Reports: {0}", report.Group], report.Description);

        foreach (var section in await settings.BuildAsync(user))
        {
            foreach (var entry in section.Entries)
                Add(entry.Href, entry.Title, L["Settings: {0}", section.Title], entry.Keywords ?? string.Empty);
        }

        var account = (string)L["Your account"];
        Add("/account/password", L["Password and sessions"], account, "sign out signed in devices");
        Add("/account/two-factor", L["Two-factor sign-in"], account, "2fa authenticator code");
        Add("/account/passkeys", L["Passkeys"], account, "passkey security key windows hello");
        Add("/account/region", L["Language and region"], account, "locale date format");
        Add("/account/top-bar", L["Customize the top bar"], account, "menu pin pages");
        Add("/drafts", L["Saved drafts"], account, "unsaved finish later");
        Add("/capture", L["Offline capture on your phone"], account, "receipt photo phone");
        Add("/search", L["Search"], L["Help"], "find");
        Add("/shortcuts", L["Keyboard shortcuts"], L["Help"], "keys");
        Add("/help", L["The whole user guide"], L["Help"], "manual documentation");
        Add("/help/feedback", L["Send feedback"], L["Help"], "idea suggestion bug report problem issue github improve");
        Add("/help/ai-guide", L["Use with an AI"], L["Help"], "claude gemini chatgpt openai llm assistant download guide file");

        // Pages only another edition's menus list still open; they come after the person's own.
        foreach (var edition in Enum.GetValues<Edition>().Where(e => e != view.Edition))
        {
            foreach (var group in catalog.Groups(edition, settlements: true, dispatch: true, payroll: true))
            {
                foreach (var link in group.Links.OfType<PageLink>())
                    Add(link.Href, link.Label, group.Title, penalty: 15);
            }
        }

        // The guide's chapters (in English, like the guide), after the pages they explain.
        foreach (var chapter in guide.Chapters)
            Add($"/help/{chapter.Key}", chapter.Title, L["User guide"], penalty: 10);
        return list;
    }

    /// <summary>
    /// How well a place's name matches what was typed, 0 for not at all: the whole name, then its start, then every word
    /// typed starting a word of the name, then the text anywhere in it, then every word found in where it lives or its
    /// keywords. Case, accents and punctuation inside a word ("A/R") don't count.
    /// </summary>
    public static int Score(string query, string label, string extra = "")
    {
        var q = Fold(query);
        if (q.Length == 0)
            return 0;
        var name = Fold(label);
        if (name == q)
            return 100;
        if (name.StartsWith(q, StringComparison.Ordinal))
            return 90;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var nameWords = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.All(w => nameWords.Any(n => n.StartsWith(w, StringComparison.Ordinal))))
            return nameWords.Length > 0 && nameWords[0].StartsWith(words[0], StringComparison.Ordinal) ? 75 : 70;
        if (name.Contains(q, StringComparison.Ordinal))
            return 50;
        var allWords = $"{name} {Fold(extra)}".Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.All(w => allWords.Any(n => n.StartsWith(w, StringComparison.Ordinal))) ? 30 : 0;
    }

    /// <summary>Lower case without accents; "/", "." and "'" vanish ("A/R" is "ar"), other punctuation is a space.</summary>
    public static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '/' or '.' or '\'' or '’')
                continue;
            builder.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
