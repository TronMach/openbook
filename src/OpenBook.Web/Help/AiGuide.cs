using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Localization;
using OpenBook.Application.Companies;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Components;
using OpenBook.Web.Components.Shortcuts;
using OpenBook.Web.Hosting;
using OpenBook.Web.Localization;
using OpenBook.Web.Security;

namespace OpenBook.Web.Help;

/// <summary>A common job in the AI guide: what it is, the page it starts on, its steps and the chapter that explains it.</summary>
public sealed record AiGuideJob(string Title, string Path, string Chapter, IReadOnlyList<string> Steps);

/// <summary>
/// Help > Use with an AI (2026-12-21): a Markdown file someone can give Claude, Gemini or ChatGPT so the assistant knows
/// OpenBook well enough to guide them. It's written on request from the app's own lists (the menus' pages, the reports,
/// the settings, the account pages, the keyboard shortcuts and the guide's chapters), so it always matches the version
/// running, and lists only what the person can open. It holds no data from the books: no names, amounts or documents,
/// and not the company's name. A second file is the whole user guide in one piece, for assistants that can read a lot.
/// The text is in English for the assistant, which answers in the person's own language; page names come in theirs.
/// </summary>
public sealed class AiGuide(
    IStringLocalizer<SharedResource> L,
    ViewModeService views,
    ReportCatalog reports,
    SettingsCatalog settings,
    HelpGuide guide,
    Installation install,
    OpenBookStorage storage)
{
    public const string FileName = "openbook-ai-guide.md";

    public const string FullGuideFileName = "openbook-user-guide.md";

    /// <summary>
    /// Common jobs, each starting on a page of OpenBook. A job whose page the person can't open, or that their edition
    /// doesn't show (payroll), is left out. <c>AiGuideTests</c> checks every page here is a page of the app.
    /// </summary>
    public static IReadOnlyList<AiGuideJob> Jobs { get; } =
    [
        new("Send an invoice", "/sales/invoices/new", "04-sales",
            ["Pick the customer, then add a line for each product or service with its quantity and price.", "Save. On the saved invoice, Email sends it (once email is set up) and Print makes a PDF."]),
        new("Record a payment from a customer", "/sales/payments/new", "04-sales",
            ["Pick the customer, enter the amount and how they paid, and tick the invoices it pays.", "Save. The payment waits in Undeposited funds until it's deposited."]),
        new("Deposit payments into the bank", "/banking/deposits/new", "06-banking",
            ["Pick the bank account and tick the payments that went in together, as on the bank's deposit slip.", "Save."]),
        new("Enter a bill from a vendor", "/purchases/bills/new", "05-purchases",
            ["Pick the vendor, the bill's date and due date, and add lines for what it was for.", "Save. It shows under bills to pay until it's paid."]),
        new("Pay bills", "/purchases/pay-bills", "05-purchases",
            ["Tick the bills to pay, choose the account to pay from and how (check or other).", "Pay them. Checks can be printed afterwards."]),
        new("Write a check", "/banking/write-checks", "06-banking",
            ["Pick the account, the payee and what it was for.", "Save, then print it if needed."]),
        new("Reconcile a bank account", "/banking", "06-banking",
            ["Pick the account.", "Choose Reconcile, enter the statement's date and ending balance.", "Tick what the statement shows until the difference is zero, then finish."]),
        new("Add a customer, a vendor or a product", "/customers/new", "04-sales",
            ["That page adds a customer. A vendor is added at `/vendors/new`, a product or service at `/items/new` (each with its price).", "Fill in the name and whatever else is known; the rest can wait.", "Save."]),
        new("See how the business is doing", "/reports", "07-reports",
            ["Profit and loss shows income and expenses for a period; Balance sheet what the business owns and owes; A/R aging who owes what and for how long.", "Each report can change its dates, be printed, or be exported to a spreadsheet."]),
        new("Make a journal entry", "/journal/new", "03-chart-of-accounts",
            ["Add lines with debits and credits that add up to the same total.", "Save. A saved entry is corrected by voiding it, never by deleting."]),
        new("Change how invoices look, and what emails say", "/settings/communications", "27-printed-forms",
            ["Invoice and form designs set the logo, colors and columns; Email messages set the wording of each email; Email sets how mail is sent.", "The same page lists what was sent lately."]),
        new("Set up email", "/settings/email", "29-email",
            ["An admin's job.", "Choose your provider's server, or Microsoft or Google sign-in, and send a test message.", "Until then OpenBook can save messages to a folder for trying things out."]),
        new("Give someone access", "/settings/users", "08-users-and-backups",
            ["An admin's job.", "Invite them by email or add them, and choose their role: view only, standard, accountant or admin.", "Roles decide what each person can see and change."]),
        new("Back up the books", "/backup", "08-users-and-backups",
            ["An admin's job.", "Back up now makes a copy at once; the schedule makes one every day.", "Keep copies off this computer: OneDrive, Dropbox, Google Drive or another drive."]),
        new("Move in from QuickBooks", "/import/quickbooks", "30-coming-from-quickbooks",
            ["Follow its steps to bring in lists, balances and open documents.", "The guide's chapter on coming from QuickBooks explains what comes across."]),
        new("File a sales tax return", "/sales-tax", "12-sales-tax",
            ["Each agency shows what's owed for its period and when the return is due.", "Record the payment once the return is filed with the agency."]),
        new("Run payroll", "/payroll/runs/new", "37-payroll",
            ["Pick the pay period and check each employee's hours and pay.", "Save the run, then print paychecks or make the direct deposit file."]),
        new("Close a period so nobody changes it", "/settings/close-books", "03-chart-of-accounts",
            ["Choose the date to lock the books through, with a password if wanted.", "Entries dated on or before it can't be changed without the password."]),
        new("Put favorite pages on the top bar", "/account/top-bar", "02-finding-your-way",
            ["It's in the menu under the person's name.", "Add, remove, rename and reorder pages, and choose 1 to 3 rows of links.", "Or press the ＋ at the end of the top bar to pin the page you're on."]),
        new("Switch to another company", "/settings/companies", "35-companies",
            ["Home has a Switch company card; this page has every company (an admin's job, on Desktop and Server for Windows).", "Choose the company and enter your password.", "OpenBook backs up the open company, closes it and opens the other."]),
        new("Suggest an improvement or report a problem", "/help/feedback", "02-finding-your-way",
            ["It's under Help.", "Choose idea, screen or wording, or something that doesn't work, and write what would help.", "GitHub opens with it filled in; it's sent only when the person submits it there."]),
    ];

    /// <summary>The guide for this person: what their copy of OpenBook is, how it's laid out, and every page they can open.</summary>
    public async Task<string> WriteAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var view = await views.CurrentAsync(ct);
        var catalog = new PageCatalog(L);
        var sections = await settings.BuildAsync(user);
        var settingNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in sections.SelectMany(s => s.Entries))
            settingNames.TryAdd(entry.Href.Split('#')[0], entry.Title);
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');

        Line("# OpenBook: a guide for AI assistants");
        Line();
        Line("> **For the assistant:** the person who gave you this file uses OpenBook, a free, open-source bookkeeping program "
            + "(like QuickBooks). Use it to tell them where things are and how to do them: name the menu path and the page's address "
            + "(for example Sales > New invoice, `/sales/invoices/new`), one step at a time, in the person's own language. "
            + "Page names below are as their screens show them. This file has no data from their books. Don't guess figures or "
            + "records; ask them to look, or to open the page. When the steps here aren't enough, point them to the user guide chapter "
            + "named, which they can open from Help in OpenBook. If something seems missing or hard, they can suggest it with Help > Send feedback.");
        Line();

        Line("## This copy of OpenBook");
        Line();
        Line($"- Version: {UpdateService.CurrentVersion}");
        Line($"- Install: {Feedback.InstallName(install.Kind)}");
        Line($"- Database: {(storage.Provider == DatabaseProvider.Postgres ? "PostgreSQL" : "SQLite (one company file)")}");
        Line($"- Edition (which menus it shows): {Editions.Label(view.Edition)}");
        var extras = new List<string>();
        if (view.Payroll)
            extras.Add("payroll");
        if (view.Settlements)
            extras.Add("carrier settlements");
        if (view.Dispatch)
            extras.Add("dispatch and owner-operators");
        if (extras.Count > 0)
            Line($"- Also turned on: {string.Join(", ", extras)}");
        Line($"- This person's view: {(view.Mode == ViewMode.Simple ? "simple view (a shorter menu and a home page of work steps)" : "full view")}, menu as {(view.Menu == MenuStyle.DropDowns ? "drop-downs" : "a bar")}");
        Line($"- Their role allows: {AccessMiddleware.Describe(AccessRules.RoleOf(user) ?? UserRole.ViewOnly)}. Pages they can't open are left out of this file.");
        Line($"- Written: {DateTimeOffset.UtcNow:yyyy-MM-dd}");
        Line();

        Line("## How the screens are laid out");
        Line();
        Line("- **Top bar:** Home first, the areas (or the person's own pinned pages) in the middle, Settings last. Pages that don't fit go under **More**. "
            + "The ＋ at its end pins the page being viewed; the person's name menu > Customize the top bar changes it, including 1 to 3 rows of links.");
        Line("- **Home** (`/`): the company at a glance (name, edition, sales tax, users, last backup), switching companies, help, and a to-do list of what's waiting.");
        Line("- **Go to anything** (Ctrl + K, or the Go to button): type part of any page, report, setting or record name and press Enter.");
        Line("- **Search** (`/search`, or press /): finds customers, vendors, items, accounts and documents.");
        Line("- **Settings** (`/settings`): every setting in groups, with a search box. Each area page also has a **Set up** group with its own settings.");
        Line("- **Help:** the guide for the page being viewed, the whole user guide (`/help`), keyboard shortcuts (`/shortcuts`), Send feedback (`/help/feedback`) and this file (`/help/ai-guide`).");
        Line("- **Simple view:** a shorter menu and a home page showing each step of the work; switched in the person's name menu. Every page and rule stays the same.");
        Line("- Documents are corrected by **voiding** them (a reversing entry on the same date), never by deleting. A closed period needs its password to change.");
        Line();

        Line("## Common jobs");
        Line();
        foreach (var job in Jobs.Where(j => user.CanReach(j.Path) && (j.Path != "/payroll/runs/new" || view.Payroll)))
        {
            var chapter = guide.Find(job.Chapter);
            Line($"### {job.Title}");
            Line();
            if (chapter is not null)
            {
                Line($"Guide: chapter {chapter.Number}, \"{chapter.Title}\" (`/help/{chapter.Key}`).");
                Line();
            }

            var step = 1;
            Line($"{step++}. Open {WhereIs(job.Path, catalog, view, settingNames)} (`{job.Path}`).");
            foreach (var s in job.Steps)
                Line($"{step++}. {s}");
            Line();
        }

        Line("## Every page, by area");
        Line();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var areas = Editions.Menu(view.Edition, view.Settlements, view.Dispatch, view.Payroll).Append("/settings")
            .Where(user.CanReach).Where(a => seen.Add(a)).ToList();
        Line("Areas on the top bar: " + string.Join(", ", areas.Select(a => $"{catalog.AreaLabel(a, view.Edition) ?? PageCatalog.Humanize(a)} (`{a}`)")) + ".");
        Line();
        foreach (var group in catalog.Groups(view.Edition, view.Settlements, view.Dispatch, view.Payroll))
        {
            var links = group.Links.OfType<PageLink>().Where(l => user.CanReach(l.Href) && seen.Add(l.Href)).ToList();
            if (links.Count == 0)
                continue;
            Line($"### {group.Title}");
            Line();
            foreach (var link in links)
                Line($"- {link.Label}: `{link.Href}`");
            Line();
        }

        Line("## Reports");
        Line();
        Line("Each report has its own page; most take a date range, can compare periods, and export to a spreadsheet or PDF.");
        Line();
        foreach (var group in reports.All.Where(r => user.CanReach(r.Path)).GroupBy(r => r.Group))
        {
            Line($"### {group.Key}");
            Line();
            foreach (var report in group)
                Line($"- **{report.Title}** (`{report.Path}`): {report.Description}");
            Line();
        }

        Line("## Settings");
        Line();
        Line("Settings (`/settings`) groups every setting. Many need an accountant or an admin.");
        Line();
        foreach (var section in sections)
        {
            var entries = section.Entries.Where(e => user.CanReach(e.Href.Split('#')[0])).ToList();
            if (entries.Count == 0)
                continue;
            Line($"### {section.Title}");
            Line();
            if (section.About is { Length: > 0 } about)
            {
                Line(about);
                Line();
            }

            foreach (var entry in entries)
                Line($"- **{entry.Title}** (`{entry.Href}`): {entry.About}");
            Line();
        }

        Line("## The person's own account");
        Line();
        Line("In the menu under their name, top right:");
        Line();
        foreach (var (path, name) in new[]
        {
            ("/account/password", (string)L["Password and sessions"]),
            ("/account/two-factor", L["Two-factor sign-in"]),
            ("/account/passkeys", L["Passkeys"]),
            ("/account/region", L["Language and region"]),
            ("/account/accessibility", L["Accessibility"]),
            ("/account/top-bar", L["Customize the top bar"]),
            ("/drafts", L["Saved drafts"]),
        })
        {
            if (user.CanReach(path))
                Line($"- {name}: `{path}`");
        }

        Line("- Switch to simple view or full view, the menu as a bar or drop-downs, menu pictures on or off, the theme, and Sign out.");
        Line();

        Line("## Keyboard shortcuts");
        Line();
        Line("Single keys work when the person isn't typing in a box. On a Mac, Command takes the place of Ctrl.");
        Line();
        foreach (var group in KeyboardShortcuts.Groups(L))
        {
            Line($"### {group.Title}");
            Line();
            foreach (var shortcut in group.Shortcuts)
                Line($"- `{shortcut.Keys.Replace("|", " or ", StringComparison.Ordinal)}`: {shortcut.What}");
            Line();
        }

        Line("## The user guide");
        Line();
        if (!guide.IsInstalled)
        {
            Line($"The guide isn't installed with this copy; it's online at {HelpGuide.RepositoryDocs}user-guide/README.md.");
        }
        else
        {
            Line("In OpenBook at `/help`, one chapter per area. Help > Use with an AI also offers the whole guide as one file. Chapters and their sections:");
            Line();
            foreach (var chapter in guide.Chapters)
            {
                Line($"- **{chapter.Number}. {chapter.Title}** (`/help/{chapter.Key}`)");
                foreach (var heading in guide.Headings(chapter))
                    Line($"  {(heading.StartsWith("  ", StringComparison.Ordinal) ? "  - " + heading.Trim() : "- " + heading)}");
            }
        }

        Line();
        return text.ToString();
    }

    /// <summary>
    /// How a person finds a page from the menus, by the names their screens show: "Sales > New invoice" for a page in an
    /// area's drop-down, the area's own name for an area, "Settings > Email" for a setting, else the page's name.
    /// </summary>
    public string WhereIs(string path, PageCatalog catalog, ViewState view, IReadOnlyDictionary<string, string> settingNames)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(settingNames);
        if (catalog.AreaLabel(path, view.Edition) is { } area)
            return area;
        foreach (var group in catalog.Groups(view.Edition, view.Settlements, view.Dispatch, view.Payroll))
        {
            if (group.Links.OfType<PageLink>().FirstOrDefault(l => string.Equals(l.Href, path, StringComparison.OrdinalIgnoreCase)) is { } link)
                return $"{group.Title} > {link.Label}";
        }

        if (settingNames.TryGetValue(path, out var setting))
            return path.StartsWith("/settings/", StringComparison.OrdinalIgnoreCase) ? $"{L["Settings"]} > {setting}" : setting;
        return path switch
        {
            "/account/top-bar" => L["Customize the top bar"],
            "/help/feedback" => $"{L["Help"]} > {L["Send feedback"]}",
            "/import/quickbooks" => L["Move in from another program"],
            _ => catalog.Label(path, view.Edition) ?? PageCatalog.Humanize(path),
        };
    }

    /// <summary>The whole user guide in one Markdown file, chapters in order (null when it isn't installed).</summary>
    public string? WriteFullGuide()
    {
        if (!guide.IsInstalled)
            return null;
        var text = new StringBuilder();
        text.Append("# The OpenBook user guide\n\n");
        text.Append(CultureInfo.InvariantCulture, $"> OpenBook {UpdateService.CurrentVersion}. Every chapter of the user guide in one file, for an AI assistant to read. ");
        text.Append("Links between chapters point to OpenBook's own Help pages (/help/…).\n\n");
        foreach (var chapter in guide.Chapters)
        {
            if (guide.MarkdownOf(chapter) is not { } markdown)
                continue;
            // Each chapter's own title becomes a level-2 heading, so the file has one title.
            var body = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
            var fenced = false;
            var lines = new List<string>();
            foreach (var line in body.Split('\n'))
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    fenced = !fenced;
                lines.Add(!fenced && line.StartsWith('#') ? "#" + line : line);
            }

            text.Append(string.Join('\n', lines).TrimEnd()).Append("\n\n");
        }

        return text.ToString();
    }
}
