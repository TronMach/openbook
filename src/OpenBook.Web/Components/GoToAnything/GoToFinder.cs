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
/// as Search finds them). <paramref name="MoreRecords"/> when Search has more than these. <paramref name="NothingMatched"/>
/// when nothing did and <paramref name="Places"/> holds only the places to look next (the guide, settings, the AI guide).
/// </summary>
public sealed record GoToResults(string Query, IReadOnlyList<GoToPlace> Places, IReadOnlyList<GoToPlace> Records, bool MoreRecords, bool NothingMatched = false);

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
            q = q[..(char.IsHighSurrogate(q[MaxQueryLength - 1]) ? MaxQueryLength - 1 : MaxQueryLength)]; // Never half an emoji: it can't be folded.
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

        // Nothing found: offer the guide's search and the settings rather than an empty box (first-look review, 2026-12-21).
        var nothing = places.Count == 0 && records.Count == 0;
        if (nothing)
        {
            places.Add(new GoToPlace($"/help?q={Uri.EscapeDataString(q)}", L["Search the user guide for “{0}”", q], L["Help"]));
            if (user.CanReach("/settings"))
                places.Add(new GoToPlace("/settings", L["All settings"], L["Settings"]));
            places.Add(new GoToPlace("/help/ai-guide", L["Ask an AI assistant, with the OpenBook guide"], L["Help"]));
        }

        return new GoToResults(q, places, records, more, nothing);
    }

    /// <summary>
    /// Everyday words for the jobs people look for most (first-look review, 2026-12-21), searched with the page's own
    /// name: "pay my employees" finds Run payroll, "add bank account" the new bank account page.
    /// </summary>
    private static readonly Dictionary<string, string> Everyday = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/sales/invoices/new"] = "bill a customer send an invoice charge",
        ["/sales/payments/new"] = "get paid money received check cash customer paid payment",
        ["/sales/receipts/new"] = "paid on the spot cash sale",
        ["/purchases/bills/new"] = "enter a bill vendor invoice expense owe",
        ["/purchases/pay-bills"] = "pay bills vendors suppliers",
        ["/banking/write-checks"] = "write a check expense spend pay",
        ["/banking/deposits/new"] = "deposit bank money",
        ["/payroll/runs/new"] = "pay employees staff wages salary paychecks run payroll",
        ["/payroll"] = "pay employees staff wages salary set up payroll turn on",
        ["/payroll/employees/new"] = "hire add employee staff worker",
        ["/payroll/employees"] = "raise change of pay rate w-4 address staff workers",
        ["/payroll/paychecks"] = "fix correct void a paycheck pay stub check",
        ["/payroll/liabilities"] = "payroll taxes owed deposit irs eftps 941 940 futa withholding unemployment late",
        ["/payroll/quarters"] = "file form 941 940 w-2 w-3 year end payroll taxes g-7 dol-4 g-1003",
        ["/reports/january"] = "1099 1099-nec 1099-misc w-2 year end irs iris file contractors deadline due dates",
        ["/payroll/direct-deposit"] = "pay employees bank file ach nacha prenote",
        ["/payroll/import"] = "import pay register payroll history from gusto adp paychex quickbooks previous paychecks year to date",
        ["/payroll/compare"] = "parallel run check payroll against gusto adp paychex old service",
        ["/payroll/reports"] = "payroll register summary wages by employee",
        ["/accounts/new?type=Bank"] = "add bank account credit card checking savings new",
        ["/settings/forms"] = "logo colors invoice look",
        ["/sales-tax"] = "tax rate sales tax set up agency",
        ["/settings/email"] = "email send set up smtp gmail outlook",
        ["/backup"] = "backup copy save restore",
        ["/settings/users"] = "invite user staff access accountant bookkeeper people",
        ["/customers/new"] = "add customer client new",
        ["/vendors/new"] = "add vendor supplier new",
        ["/items/new"] = "add product service item price new",
        ["/settings/company"] = "time zone address company name ein stock payroll sales tax uses",
    };

    private sealed record Candidate(GoToPlace Place, string Extra, int Penalty);

    // Every place the person can open, each address once: the areas, the menus' pages (their edition's first), the
    // centers, the reports, the settings, their own account's pages and the guide's chapters.
    private async Task<List<Candidate>> CandidatesAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var view = await views.CurrentAsync(ct);
        var catalog = new PageCatalog(L);
        var list = new List<Candidate>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Add(string href, string label, string where, string extra = "", int penalty = 0)
        {
            if (string.IsNullOrWhiteSpace(label) || !user.CanReach(href))
                return;
            // A page listed twice (a menu and the settings) keeps its first name, and gains the second's keywords.
            if (seen.TryGetValue(href.Split('#')[0], out var at))
            {
                list[at] = list[at] with { Extra = $"{list[at].Extra} {where} {extra}" };
                return;
            }

            seen[href.Split('#')[0]] = list.Count;
            list.Add(new Candidate(new GoToPlace(href, label, where), $"{where} {extra} {Everyday.GetValueOrDefault(href)}", penalty));
        }

        foreach (var area in Editions.Menu(view.Edition, view.Settlements, view.Dispatch, view.Payroll, view.Stock).Append("/settings"))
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
        Add("/account/accessibility", L["Accessibility"], account, "bigger larger big buttons targets text size zoom dark light theme colors voice dictation numbers eye tracker gaze touch simple");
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
        if (words.All(w => allWords.Any(n => n.StartsWith(w, StringComparison.Ordinal))))
            return 30;
        // Plain phrases ("how do I add my bank account"): the little words don't have to match, and most of the rest
        // is enough (first-look review, 2026-12-21).
        var meaningful = words.Where(w => !LittleWords.Contains(w)).ToList();
        if (meaningful.Count == 0)
            return 0;
        var matched = meaningful.Count(w => allWords.Any(n => n.StartsWith(w, StringComparison.Ordinal)));
        if (matched == meaningful.Count)
            return 25;
        return meaningful.Count >= 2 && matched * 3 >= meaningful.Count * 2 ? 10 + matched : 0;
    }

    /// <summary>Words a phrase can leave out of a match ("pay my employees" is "pay employees").</summary>
    private static readonly HashSet<string> LittleWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "my", "our", "your", "i", "we", "to", "do", "how", "can", "where", "is", "are", "for", "of", "in", "on", "and", "or", "with", "set", "up", "find", "get", "change", "make", "want",
    };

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
