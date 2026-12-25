namespace OpenBook.Web.Help;

/// <summary>What kind of feedback someone sends from Help > Send feedback (2026-12-21).</summary>
public enum FeedbackKind
{
    /// <summary>Something OpenBook could do, or do differently.</summary>
    Idea,

    /// <summary>A screen that's hard to use, a button in the wrong place, or wording that's unclear.</summary>
    Screen,

    /// <summary>Something that doesn't work.</summary>
    Bug,
}

/// <summary>
/// Send feedback (2026-12-21): turns what someone wrote into GitHub's "new issue" page for the OpenBook repository,
/// with the matching issue form (<c>.github/ISSUE_TEMPLATE</c>) and its fields filled in, the page they came from and the
/// version included. OpenBook sends nothing itself: the person reads the issue on GitHub and submits it there, signed in
/// to their own GitHub account. Nothing from the books goes in.
/// </summary>
public static class Feedback
{
    /// <summary>Where issues are opened.</summary>
    public const string NewIssue = "https://github.com/TronMach/openbook/issues/new";

    public const int MaxTitle = 120;

    public const int MaxText = 3000;

    /// <summary>
    /// The longest address handed to GitHub, which refuses one over about 8 KB with an empty page. Letters outside plain
    /// English take six to twelve characters each in an address, so it's the finished address that's measured.
    /// </summary>
    public const int MaxAddress = 7000;

    /// <summary>What a text cut to fit ends with, on GitHub's page; the whole text is still on OpenBook's own.</summary>
    public const string CutNote = "\n\n(Cut to fit. Paste the rest here from OpenBook's Send feedback page.)";

    public const int MaxPage = 200;

    /// <summary>The issue form each kind opens; each form sets its own label (enhancement, interface, bug).</summary>
    public static string Template(FeedbackKind kind) => kind switch
    {
        FeedbackKind.Bug => "bug_report.yml",
        FeedbackKind.Screen => "screen_or_wording.yml",
        _ => "feature_request.yml",
    };

    /// <summary>The kind from the form's value; anything else is an idea.</summary>
    public static FeedbackKind Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "bug" => FeedbackKind.Bug,
        "screen" => FeedbackKind.Screen,
        _ => FeedbackKind.Idea,
    };

    /// <summary>
    /// The address of GitHub's new-issue page with the form filled in. The page they came from is reduced to its path
    /// (no query, which can hold a record's id or a search), and every value is cut to its limit.
    /// </summary>
    public static string IssueUrl(FeedbackKind kind, string? title, string? text, string? page, string version, Hosting.InstallKind install)
    {
        var cleanText = Cut(text, MaxText);
        var address = Address(cleanText);
        if (address.Length <= MaxAddress)
            return address;

        var room = MaxAddress - (Address("x" + CutNote).Length - 1);
        var kept = 0;
        foreach (var rune in cleanText.EnumerateRunes())
        {
            room -= Uri.EscapeDataString(rune.ToString()).Length;
            if (room < 0)
                break;
            kept += rune.Utf16SequenceLength;
        }

        return Address(cleanText[..kept].TrimEnd() + CutNote);

        string Address(string words) => IssueUrlOf(kind, Cut(title, MaxTitle), words, PagePath(page), version, install);
    }

    private static string IssueUrlOf(FeedbackKind kind, string cleanTitle, string cleanText, string cleanPage, string version, Hosting.InstallKind install)
    {
        var fields = new List<(string Key, string Value)> { ("template", Template(kind)) };
        if (cleanTitle.Length > 0)
            fields.Add(("title", cleanTitle));
        switch (kind)
        {
            case FeedbackKind.Bug:
                // bug_report.yml's own fields: what happened, the version and the install.
                if (cleanText.Length > 0)
                    fields.Add(("what", cleanText + (cleanPage.Length > 0 ? $"\n\nPage: {cleanPage}" : "")));
                fields.Add(("version", version));
                fields.Add(("install", InstallName(install)));
                break;
            case FeedbackKind.Screen:
                if (cleanText.Length > 0)
                    fields.Add(("what", cleanText));
                if (cleanPage.Length > 0)
                    fields.Add(("page", cleanPage));
                fields.Add(("version", version));
                break;
            default:
                if (cleanText.Length > 0)
                    fields.Add(("idea", cleanText));
                if (cleanPage.Length > 0)
                    fields.Add(("page", cleanPage));
                fields.Add(("version", version));
                break;
        }

        return NewIssue + "?" + string.Join('&', fields.Select(f => f.Key + "=" + Uri.EscapeDataString(f.Value)));
    }

    /// <summary>File name of <see cref="AsText"/> when it's saved.</summary>
    public const string FileName = "openbook-feedback.txt";

    /// <summary>
    /// The same feedback as a short text file, for someone without a GitHub account to send by email or any other way
    /// (first-look review, 2026-12-21). Cut and cleaned as <see cref="IssueUrl"/> does.
    /// </summary>
    public static string AsText(FeedbackKind kind, string? title, string? text, string? page, string version, Hosting.InstallKind install)
    {
        var lines = new List<string>
        {
            "OpenBook feedback",
            "Kind: " + kind switch { FeedbackKind.Bug => "Something that doesn't work", FeedbackKind.Screen => "A screen or wording that could be better", _ => "An idea or something missing" },
        };
        if (Cut(title, MaxTitle) is { Length: > 0 } cleanTitle)
            lines.Add("In a few words: " + cleanTitle);
        if (PagePath(page) is { Length: > 0 } cleanPage)
            lines.Add("Page: " + cleanPage);
        lines.Add("Version: " + version);
        lines.Add("Install: " + InstallName(install));
        if (Cut(text, MaxText) is { Length: > 0 } cleanText)
            lines.AddRange(["", cleanText]);
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>The install as bug_report.yml's list names it.</summary>
    public static string InstallName(Hosting.InstallKind install) => install switch
    {
        Hosting.InstallKind.Desktop => "OpenBook Desktop (Windows installer)",
        Hosting.InstallKind.WindowsServer => "OpenBook Server for Windows",
        _ => "OpenBook Server (Docker)",
    };

    /// <summary>The address of the page someone came from, as a path only: "/sales/invoices/new", never a query or a host.</summary>
    public static string PagePath(string? page)
    {
        var text = (page ?? string.Empty).Trim();
        var cut = text.IndexOfAny(['?', '#']);
        if (cut >= 0)
            text = text[..cut];
        if (text.Length == 0 || text[0] != '/' || text.StartsWith("//", StringComparison.Ordinal) || text.Contains('\\', StringComparison.Ordinal))
            return string.Empty;
        // A record's id says nothing about the screen and is private: "/sales/invoices/{id}".
        var parts = text.Split('/').Select(p => Guid.TryParse(p, out _) || (p.Length > 0 && p.All(char.IsAsciiDigit)) ? "{id}" : p);
        return Cut(string.Join('/', parts), MaxPage);
    }

    private static string Cut(string? text, int max)
    {
        var clean = (text ?? string.Empty).Trim().Replace("\r\n", "\n", StringComparison.Ordinal);
        clean = new string([.. clean.Where(c => c == '\n' || c == '\t' || !char.IsControl(c))]);
        return clean.Length <= max ? clean : clean[..max];
    }
}
