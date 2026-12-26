using System.Security.Claims;
using Microsoft.Extensions.Localization;
using OpenBook.Application;
using OpenBook.Application.Banking;
using OpenBook.Application.Companies;
using OpenBook.Application.CustomFields;
using OpenBook.Application.Documents;
using OpenBook.Application.Forms;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Plugins;
using OpenBook.Application.Pricing;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Application.Segments;
using OpenBook.Application.Webhooks;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Email;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Localization;
using OpenBook.Web.Security;

namespace OpenBook.Web.Components;

/// <summary>
/// A group of settings on the Settings page. <paramref name="Key"/> is its anchor there (<c>/settings#settings-sales</c>),
/// the same in every language, so the boxes under the search bar can jump to it.
/// </summary>
public sealed record SettingsSection(string Key, string Title, string? About, List<SettingsEntry> Entries);

/// <summary>
/// A setting: where it is, what it's for, and how it's set now (<paramref name="Status"/>, worked out only when
/// asked: the Settings page shows it, an area page's Set up group doesn't).
/// </summary>
public sealed record SettingsEntry(string Href, string Title, string About, Func<Task<SettingsStatus?>>? Status = null, string? Keywords = null)
{
    /// <summary>The area pages whose Set up group lists this setting (<see cref="SetUpAreas"/>).</summary>
    public IReadOnlyList<string> Areas => SetUpAreas.Of(Href);
}

/// <summary>How a setting is set now; Attention when it's something people usually want to fix.</summary>
public sealed record SettingsStatus(string Text, bool Attention = false);

/// <summary>
/// Every setting, once: the Settings page shows them all by section, and each area page's Set up group
/// (<c>Components/SetUp</c>) shows the ones <see cref="SetUpAreas"/> files under that area, so the two can't drift
/// apart. The localizer is named L so <c>tools/extract-strings.py</c> finds these texts as it does the pages'.
/// </summary>
public sealed class SettingsCatalog(IStringLocalizer<SharedResource> L, IServiceProvider services, OpenBookStorage storage)
{
    private ClaimsPrincipal _user = new();

    public async Task<IReadOnlyList<SettingsSection>> BuildAsync(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        _user = user;
        var company = await Get<CompanySettingsService>().GetAsync();
        var nonprofit = company.Edition == Edition.Nonprofit;
        var services = company.Edition == Edition.ProfessionalServices;

        var sections = new List<SettingsSection>
        {
            new("company", L["Company"], L["Who you are and how your books are kept."],
            [
                new("/settings/company", L["Company details"],
                    L["Name, address and contact details printed on forms; legal structure; fiscal year; time zone; report basis; account numbers; the menu and view people start with; selling more stock than is on hand."],
                    Status("/settings/company", () => Task.FromResult<string?>(L["{0} · year starts in {1} · {2} menu", company.Name, Labels.Month(company.FiscalYearStartMonth), Editions.Label(company.Edition)].Value)),
                    Keywords: "name address phone email fiscal year time zone accrual cash basis account numbers edition menu view simple full stock selling short legal structure business type"),
                new("/settings/close-books", L["Closing date"],
                    L["Locks the books up to a date so nobody changes a period you've finished, with an optional password; also the year-end close."],
                    Status("/settings/close-books", async () =>
                    {
                        var closing = await Get<CloseBooksService>().GetAsync();
                        return closing.ClosingDate is { } date
                            ? L["Closed through {0}{1}", Labels.Date(date), closing.HasPassword ? L[" (with a password)"].Value : ""].Value
                            : L["Not closed: every date is open"].Value;
                    }),
                    Keywords: "lock period year end password close"),
                new("/settings/custom-fields", L["Custom fields"],
                    L["Extra boxes for products, customers, vendors and documents (like a pack size or sales rep), which can print on invoices and orders."],
                    Status("/settings/custom-fields", async () => Count((await Get<CustomFieldService>().ListAsync(activeOnly: true)).Count, L["No custom fields"], L["1 field"], L["{0} fields"])),
                    Keywords: "extra fields"),
                new("/account/region", L["Your language and region"],
                    L["How dates and numbers look for you, and the language of the screens that are translated."],
                    () => Task.FromResult<SettingsStatus?>(new SettingsStatus(System.Globalization.CultureInfo.CurrentCulture.DisplayName)),
                    Keywords: "language locale date format"),
                new("/account/accessibility", L["Accessibility"],
                    L["Bigger buttons and boxes, numbers to say or type, and light or dark. Kept in this browser."],
                    Keywords: "large targets eye tracker voice dictation theme dark bigger"),
            ]),
            new("sales", L["Sales and getting paid"], L["How invoices look, how they're sent and paid, and what you charge."],
            [
                new("/settings/communications", L["Communications center"],
                    L["Everything that goes out to customers and vendors in one place: email and texts, how invoices look, what each message says, reminders, and a log of what was sent."],
                    Keywords: "communications email text sms invoice look design wording messages log sent history outbox reminders"),
                new("/settings/forms", L["Invoice and form designs"],
                    L["The look of printed invoices, estimates, statements and purchase orders: logo, colors, fonts, columns and wording."],
                    Status("/settings/forms", async () =>
                    {
                        var designs = (await Get<FormDesignService>().ListAsync()).Where(d => d.IsActive).ToList();
                        return L["{0} · used unless a customer or document has another", designs.FirstOrDefault(d => d.IsDefault)?.Name ?? L["Standard"]].Value
                            + (designs.Count > 1 ? L[" · {0} designs", designs.Count].Value : "");
                    }),
                    Keywords: "logo template layout print pdf font columns"),
                new("/settings/email", L["Email"],
                    L["How OpenBook sends invoices, statements, reminders and invitations: through your email provider's server, or saved to a folder while you try things out."],
                    Status("/settings/email", async () =>
                    {
                        var email = await Get<EmailService>().GetSettingsAsync();
                        return email.Delivery switch
                        {
                            EmailDelivery.Smtp => L["Sending through {0}, from {1}", email.Host ?? "", email.FromAddress ?? ""].Value,
                            EmailDelivery.Folder => L["Saving messages to a folder (nothing is sent)"].Value,
                            _ => L["Off: nothing can be emailed yet"].Value,
                        };
                    }, attentionWhen: s => s == L["Off: nothing can be emailed yet"].Value),
                    Keywords: "smtp mail send gmail outlook"),
                new("/settings/email-templates", L["Email messages"],
                    L["The wording of each email (invoices, statements, reminders and more), with a live preview in your design's look."],
                    Status("/settings/email-templates", async () =>
                    {
                        var changed = (await Get<EmailService>().TemplatesAsync()).Count(t => !t.IsUsual);
                        return changed == 0 ? L["The usual wording"].Value : L["{0} changed", changed].Value;
                    }),
                    Keywords: "email wording message template subject body preview"),
                new("/settings/texts", L["Text messages"],
                    L["Your company's Twilio account, so invoices, estimates, credit memos and receipts can be texted to customers with a link."],
                    Status("/settings/texts", async () => (await Get<TextMessageService>().GetSettingsAsync()) is { IsReady: true } texts
                        ? L["Sending from {0}", texts.Sender ?? ""].Value
                        : L["Not set up"].Value),
                    Keywords: "sms text message twilio phone mobile"),
                new("/settings/online-payments", L["Online card payments"],
                    L["A \"Pay now\" link on invoices so customers pay by card through Stripe, PayPal or Square; payments are recorded by themselves."],
                    Status("/settings/online-payments", async () => (await Get<OnlinePaymentService>().GetSettingsAsync()).IsReady
                        ? L["On: invoices can be paid online"].Value : L["Not set up"].Value),
                    Keywords: "stripe paypal square card pay online"),
                new("/settings/plaid", L["Plaid bank feeds"],
                    L["Your company's Plaid keys, so bank and card transactions arrive in the bank feed by themselves."],
                    Status("/settings/plaid", async () => (await Get<PlaidSettingsService>().GetSettingsAsync()) is { IsReady: true } plaid
                        ? (plaid.Environment == PlaidEnvironment.Production ? L["Set up: real banks"].Value : L["Set up: Plaid's test banks"].Value)
                        : L["Not set up"].Value),
                    Keywords: "plaid bank feed connection keys"),
                new("/sales-tax", L["Sales tax"],
                    L["The agencies you pay, the rates they charge and the tax codes customers and invoices use."],
                    Status("/sales-tax", async () =>
                    {
                        var tax = Get<SalesTaxService>();
                        var agencies = (await tax.ListAgenciesAsync()).Count(a => a.IsActive);
                        var codes = (await tax.ListCodesAsync()).Count(c => c.IsActive);
                        return agencies == 0 ? L["Not set up: no sales tax is charged"].Value : L["{0} agencies · {1} tax codes", agencies, codes].Value;
                    }),
                    Keywords: "tax vat rates agency codes"),
                new("/pricing", L["Price levels and rules"],
                    L["Customer price levels, quantity breaks, promotions and how prices round."],
                    Status("/pricing", async () =>
                    {
                        var pricing = Get<PricingService>();
                        var levels = (await pricing.ListLevelsAsync(includeInactive: false)).Count;
                        var rules = (await pricing.ListRulesAsync()).Count(r => r.IsActive);
                        return levels + rules == 0 ? L["Everyone pays the item's price"].Value : L["{0} price levels · {1} rules", levels, rules].Value;
                    }),
                    Keywords: "discount price list promotion rounding"),
                new("/sales/collections/settings", L["Late fees and reminders"],
                    L["Reminder emails before and after invoices fall due, and late fees on overdue balances."],
                    Status("/sales/collections/settings", async () =>
                    {
                        var c = await Get<CollectionService>().GetAsync();
                        return (c.RemindersEnabled ? L["Reminders are on"].Value : L["Reminders are off"].Value) + " · " + (c.LateFeesEnabled ? L["late fees are on"].Value : L["late fees are off"].Value);
                    }),
                    Keywords: "collections overdue dunning late fee reminder"),
                new("/sales/commissions/settings", L["Sales commissions"],
                    L["What sales reps earn on what they sell, and whether it's earned when invoiced or when paid."],
                    Status("/sales/commissions/settings", async () => Count((await Get<CommissionService>().ListRatesAsync()).Count, L["No rates"], L["1 rate"], L["{0} rates"])),
                    Keywords: "sales rep commission salesperson percent"),
            ]),
            new("purchases", L["Purchases and stock"], null,
            [
                new("/purchases/approvals/settings", L["Bill approvals and matching"],
                    L["Which bills wait for someone's approval before they can be paid, and how closely bills must match purchase orders."],
                    Status("/purchases/approvals/settings", async () => (await Get<BillApprovalService>().GetSettingsAsync()).ApprovalThreshold is { } threshold
                        ? L["Bills of {0} or more need approval", Labels.Amount(threshold)].Value : L["No approval needed"].Value),
                    Keywords: "approve hold three way match purchase order receipt tolerance"),
                new("/purchases/ach", L["ACH payments"],
                    L["Your bank's details for paying vendors by direct deposit with a NACHA file."],
                    Keywords: "nacha direct deposit bank file"),
                new("/inventory/warehouses", L["Warehouses and bins"],
                    L["The places you keep stock, and the bins inside them."],
                    Status("/inventory/warehouses", async () => Count((await Get<WarehouseService>().ListAsync()).Count, L["One place (Main)"], L["One place (Main)"], L["{0} warehouses"])),
                    Keywords: "location stock inventory"),
            ]),
            new("banking", L["Banking"], null,
            [
                new("/banking/rules", L["Bank rules"],
                    L["Categorize bank lines by themselves: when a payee or memo contains some text, pick the category and vendor."],
                    Status("/banking/rules", async () => Count((await Get<BankRuleService>().ListAsync()).Count(r => r.IsActive), L["No rules yet"], L["1 rule"], L["{0} rules"])),
                    Keywords: "categorize automatic feed"),
                new("/banking/connections", L["Bank connections"],
                    L["Bring bank and card transactions in automatically (through SimpleFIN) instead of importing statement files."],
                    Status("/banking/connections", async () => Count((await Get<BankConnectionService>().ListAsync()).Count, L["None: statements are imported by hand"], L["1 connection"], L["{0} connections"])),
                    Keywords: "simplefin feed sync"),
                new("/banking/positive-pay", L["Positive pay"],
                    L["The check file some banks want before they'll cash your checks."],
                    Keywords: "checks fraud"),
            ]),
            new("accounting", L["Accounting"], L["For whoever keeps the books."],
            [
                new("/accounts", L["Your chart of accounts"], L["The accounts every amount is filed under."], Keywords: "accounts chart"),
                new("/segments", L["Classes, locations and tags"],
                    L["Extra ways to slice reports: by department, branch, project or anything you choose."],
                    Status("/segments", async () =>
                    {
                        var tracking = await Get<SegmentService>().GetTrackingAsync();
                        return (tracking.Classes ? L["Classes are on"].Value : L["Classes are off"].Value) + " · " + (tracking.Locations ? L["{0}s are on", tracking.LocationLabel].Value : L["{0}s are off", tracking.LocationLabel].Value);
                    }),
                    Keywords: "class location department tag segment"),
                new("/reports/tax-lines", L["Tax lines"],
                    L["Which line of your tax form each income and expense account goes on, for the tax summary."],
                    Keywords: "schedule c 1120 1065 990 tax form"),
                new("/journal/opening-balances", L["Opening balances"], L["Starting balances when you move your books to OpenBook."], Keywords: "start move in"),
                new("/journal/recurring", L["Recurring journal entries"], L["Entries that post on a schedule, like monthly rent or depreciation."], Keywords: "schedule automatic"),
                new("/reports/budgets", L["Budgets"], L["Monthly amounts to compare the profit and loss against."], Keywords: "budget plan"),
            ]),
            new("people", L["People and security"], null,
            [
                new("/payroll/settings", L["Payroll"],
                    L["Turn payroll on or off, your Georgia unemployment rate, deposit schedules and Georgia account numbers, payroll's accounts and the tax tables in this version."],
                    Status("/payroll/settings", async () =>
                    {
                        var payroll = Get<OpenBook.Application.Payroll.PayrollService>();
                        return await payroll.IsOnAsync()
                            ? L["On · Georgia unemployment {0}%", (await payroll.GetSettingsAsync()).SutaPercentFor(CompanyTime.Today.Year)].Value
                            : L["Off"].Value;
                    }),
                    Keywords: "payroll employees paychecks wages w-4 g-4 suta withholding tax tables deposit schedule 941 g-7 dol-4 semiweekly nonprofit 501c3 futa exempt seasonal closed"),
                new("/settings/users", L["Users and invitations"],
                    L["Who can sign in and what each person may do; invite someone by email."],
                    Status("/settings/users", async () =>
                    {
                        var users = (await Get<UserService>().ListAsync()).Count(u => u.IsActive);
                        var invites = (await Get<InviteService>().ListAsync()).Count(i => i.Status == InviteStatus.Pending);
                        return L["{0} people can sign in", users].Value + (invites > 0 ? L[" · {0} invitations waiting", invites].Value : "");
                    }),
                    Keywords: "users roles invite people access"),
                new("/settings/permission-sets", L["Permission sets"],
                    L["Access by area for people who need some parts but not others (for example sales, but not banking)."],
                    Status("/settings/permission-sets", async () => Count((await Get<PermissionSetService>().ListAsync()).Count(s => s.IsActive), L["None: everyone has one of the four roles"], L["1 set"], L["{0} sets"])),
                    Keywords: "roles areas access"),
                new("/settings/sign-in", L["Sign-in and two-factor"],
                    L["Who must use an authenticator code when signing in, single sign-on with Microsoft, Google or another provider, and where only approved devices may sign in."],
                    Status("/settings/sign-in", async () =>
                    {
                        var signIn = await Get<TwoFactorService>().SettingsAsync();
                        var twoFactor = signIn.TwoFactorRequiredFrom is { } from
                            ? L["Two-factor required for {0} and up", AccessMiddleware.Describe(from)].Value
                            : L["Two-factor optional"].Value;
                        var devices = signIn.DeviceRule switch
                        {
                            DeviceRule.OutsideTrustedNetworks => L[" · approved devices outside the trusted networks"].Value,
                            DeviceRule.Everywhere => L[" · approved devices only"].Value,
                            _ => "",
                        };
                        return twoFactor + (signIn.SsoEnabled ? L[" · single sign-on on"].Value : "") + devices;
                    }),
                    Keywords: "2fa mfa authenticator sso microsoft google security trusted devices passkeys allowlist whitelist internet"),
                new("/account/password", L["Your password and sessions"], L["Change your password and see where you're signed in."], Keywords: "password sessions sign out"),
                new("/account/two-factor", L["Your two-factor sign-in"], L["Ask for a code from an authenticator app as well as your password."], Keywords: "2fa authenticator"),
            ]),
            new("data", L["Your data"], null,
            [
                new("/backup", L["Backups"],
                    L["Copies of your company file: download one now, schedule them, or restore one."],
                    Status("/backup", BackupStatus, attentionWhen: s => s.StartsWith(L["No automatic"].Value, StringComparison.Ordinal) || s.StartsWith(L["Failing"].Value, StringComparison.Ordinal)),
                    Keywords: "backup restore copy schedule export"),
                .. (Switch() is { Companies: { } companies }
                    ? [new SettingsEntry("/settings/companies", L["Companies"], L["Open another company, start a new one, or archive one you no longer use."],
                        Status("/settings/companies", () => Task.FromResult<string?>(L["{0} open · {1}", companies.Open.DisplayName,
                            Count(companies.Shown.Count, L["no companies"], L["1 company"], L["{0} companies"])].Value)),
                        Keywords: "company companies switch open new second another file multiple")]
                    : Array.Empty<SettingsEntry>()),
                new("/import/migrate", L["Move in from another program"], L["QuickBooks Desktop or Online, GnuCash, Xero, Wave or FreshBooks."], Keywords: "import quickbooks migrate"),
                new("/journal/import", L["Import transactions"], L["Journal entries or opening balances from a spreadsheet (CSV)."], Keywords: "csv import"),
                new("/payroll/import", L["Bring in past pay"], L["Paychecks from the payroll service you used before, from its pay register, compared with OpenBook's own calculation."], Keywords: "import payroll history gusto adp paychex pay register"),
                new("/import/open-documents", L["Import unpaid invoices and bills"], L["What's owed when starting fresh, from a CSV."], Keywords: "csv import open invoices bills opening"),
                new("/audit", L["Audit log"], L["Every change, who made it and when."], Keywords: "history changes who"),
            ]),
            new("connections", L["Connections"], L["For linking OpenBook to other programs."],
            [
                new("/settings/document-reading", L["Document reading"],
                    L["How the document inbox reads scanned bills and orders: on this server, or by Claude for better results."],
                    Status("/settings/document-reading", async () => (await Get<DocumentCaptureService>().GetSettingsAsync()).IsReady
                        ? L["Claude reads documents"].Value : L["Read on this server"].Value),
                    Keywords: "claude ocr scan inbox ai"),
                new("/settings/bills-mailbox", L["Bills by email"],
                    L["A mailbox bills are forwarded to: what's attached goes in the document inbox by itself."],
                    Status("/settings/bills-mailbox", async () => (await Get<BillsMailboxService>().GetAsync()) is { Enabled: true } mailbox
                        ? L["Reading {0}", mailbox.Username ?? ""].Value : L["Off"].Value),
                    Keywords: "forward email inbox imap invoices receipts mailbox"),
                new("/settings/api-keys", L["API keys"], L["Keys that let other programs use OpenBook as you."],
                    Status("/settings/api-keys", async () =>
                    {
                        var me = (await Get<UserService>().ListAsync()).FirstOrDefault(u => u.Username == user.Identity?.Name);
                        return me is null ? null : Count((await Get<ApiKeyService>().ListAsync(me.Id)).Count(k => k.RevokedAt is null), L["You have no keys"], L["You have 1 key"], L["You have {0} keys"]);
                    }),
                    Keywords: "api rest integration key"),
                new("/settings/webhooks", L["Webhooks"], L["Tell other systems about changes as they happen."],
                    Status("/settings/webhooks", async () => Count((await Get<WebhookService>().ListAsync()).Count, L["None"], L["1 webhook"], L["{0} webhooks"])),
                    Keywords: "integration notify"),
                new("/settings/plugins", L["Add-ins"], L["Reports and import formats added to OpenBook."],
                    Status("/settings/plugins", () => Task.FromResult<string?>(Count(Get<PluginRegistry>().Plugins.Count, L["None installed"], L["1 add-in"], L["{0} add-ins"]))),
                    Keywords: "plugins extensions"),
                new("/settings/system", L["System"], L["Version, database, background jobs and recent errors."], Keywords: "version logs errors jobs"),
                new("/settings/system/outside", L["Reach from outside"], L["Let your own people work from home, and customers open their links, step by step."],
                    Keywords: "remote access home internet tailscale vpn funnel outside away"),
            ]),
        };

        sections = Regroup(sections);

        // Settings for the other kinds of business: first for theirs, folded last for everyone else.
        var nonprofitEntries = new List<SettingsEntry>
        {
            new("/nonprofit/settings", L["Donor letters"], L["Your EIN and who signs acknowledgment letters and year-end giving statements."], Keywords: "nonprofit donor letter ein"),
        };
        var servicesEntries = new List<SettingsEntry>
        {
            new("/time/rates", L["Rate card"], L["Hourly rates by client, person, role or service."], Keywords: "billing rates hourly"),
            new("/time/people", L["People who track time"], L["Who enters time, their cost and bill rates, roles and weekly hours."], Keywords: "workers employees"),
            new("/mileage", L["Mileage rates"], L["The per-mile rate for each year (the IRS business rates are filled in)."], Keywords: "irs mileage"),
        };
        if (nonprofit)
            sections.Insert(1, new("nonprofit", L["Nonprofit"], null, nonprofitEntries));
        if (services)
            sections.Insert(1, new("time", L["Time and billing"], null, servicesEntries));
        var others = (nonprofit ? [] : nonprofitEntries).Concat(services ? [] : servicesEntries).ToList();
        sections.Add(new("other", L["For other kinds of business"], L["Settings for areas your menu doesn't lead with."], others));
        return sections;
    }

    /// <summary>
    /// The groups as a new owner looks for them (first-look review, 2026-12-21): sales tax and payroll get groups of their
    /// own, both ways of linking a bank sit under Bank, and the closing date goes with the rest of the accounting. An
    /// entry not named here stays in the group it was written in, so nothing drops off the page.
    /// </summary>
    private List<SettingsSection> Regroup(List<SettingsSection> built)
    {
        var entries = built.SelectMany(s => s.Entries).ToList();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var about = built.ToDictionary(s => s.Key, s => s.About);
        SettingsSection Section(string key, string title, string? text, params string[] hrefs)
        {
            var list = hrefs.Select(h => entries.FirstOrDefault(e => e.Href == h)).OfType<SettingsEntry>().Where(e => placed.Add(e.Href)).ToList();
            return new(key, title, text, list);
        }

        var regrouped = new List<SettingsSection>
        {
            Section("company", L["Your company"], about.GetValueOrDefault("company"), "/settings/company", "/settings/custom-fields", "/account/region", "/account/accessibility"),
            Section("sales", L["Invoices and getting paid"], about.GetValueOrDefault("sales"), "/settings/communications", "/settings/forms", "/settings/email",
                "/settings/email-templates", "/settings/texts", "/settings/online-payments", "/pricing", "/sales/collections/settings", "/sales/commissions/settings"),
            Section("sales-tax", L["Sales tax"], L["The agencies you pay, the rates they charge and the tax codes customers and invoices use."], "/sales-tax"),
            Section("purchases", L["Bills, paying and stock"], null, "/purchases/approvals/settings", "/purchases/ach", "/inventory/warehouses"),
            Section("banking", L["Bank"], L["Bank connections (through SimpleFIN) brings bank and card lines in with the least setting up; Plaid bank feeds need your company's own Plaid keys. Use one or the other."],
                "/banking/connections", "/settings/plaid", "/banking/rules", "/banking/positive-pay"),
            Section("payroll", L["Payroll and employees"], null, "/payroll/settings"),
            Section("accounting", L["Accounting"], about.GetValueOrDefault("accounting"), "/accounts", "/settings/close-books", "/segments", "/reports/tax-lines",
                "/journal/opening-balances", "/journal/recurring", "/reports/budgets"),
            Section("people", L["Users and sign-in"], null, "/settings/users", "/settings/permission-sets", "/settings/sign-in", "/account/password", "/account/two-factor"),
            Section("data", L["Backups and data"], null),
            Section("connections", L["Connecting other programs"], about.GetValueOrDefault("connections")),
        };

        // Whatever the list above doesn't name stays in its own group (backups, imports, the connections and any new setting).
        foreach (var section in built)
        {
            var left = section.Entries.Where(e => placed.Add(e.Href)).ToList();
            if (left.Count == 0)
                continue;
            if (regrouped.FirstOrDefault(r => r.Key == section.Key) is { } same)
                same.Entries.AddRange(left);
            else
                regrouped.Add(new(section.Key, section.Title, section.About, left));
        }

        return [.. regrouped.Where(r => r.Entries.Count > 0)];
    }

    /// <summary>The settings filed under an area page, in the order the Settings page lists them, each once.</summary>
    public async Task<IReadOnlyList<SettingsEntry>> ForAreaAsync(ClaimsPrincipal user, string area) =>
        [.. (await BuildAsync(user)).SelectMany(s => s.Entries).Where(e => e.Areas.Contains(area)).DistinctBy(e => e.Href)];

    private T Get<T>() where T : notnull => services.GetRequiredService<T>();

    // Several companies (L19): Desktop and Server for Windows only.
    private OpenBook.Web.Hosting.CompanySwitch? Switch() => services.GetService<OpenBook.Web.Hosting.CompanySwitch>();

    /// <summary>The status line, worked out only for settings the person can open (so it never shows more than they may see).</summary>
    private Func<Task<SettingsStatus?>> Status(string href, Func<Task<string?>> status, Func<string, bool>? attentionWhen = null) => async () =>
    {
        if (!_user.CanReach(href))
            return new(AccessRules.NeedsText(_user, href, HttpMethods.Get));
        return await status() is { } text ? new(text, attentionWhen?.Invoke(text) == true) : null;
    };

    private static string Count(int n, string none, string one, string many) => n switch
    {
        0 => none,
        1 => one,
        _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, many, n),
    };

    private async Task<string?> BackupStatus()
    {
        if (storage.Provider == DatabaseProvider.Postgres)
            return L["Backed up with PostgreSQL's own tools (pg_dump)"];
        var schedule = await Get<ScheduledBackupService>().GetAsync();
        if (!schedule.Enabled)
            return L["No automatic backups"];
        if (schedule.IsFailing(DateTimeOffset.UtcNow))
            return schedule.LastSuccessAt is { } good
                ? L["Failing · last good backup {0}", Labels.Date(DateOnly.FromDateTime(good.InCompanyTime().DateTime))].Value
                : L["Failing · no backup has worked yet"].Value;
        var when = schedule.Frequency == BackupFrequency.Daily
            ? L["Every day at {0:00}:00", schedule.Hour].Value
            : L["Every {0} at {1:00}:00", schedule.Weekday, schedule.Hour].Value;
        return schedule.LastSuccessAt is { } last
            ? L["{0} · last {1}", when, Labels.Date(DateOnly.FromDateTime(last.InCompanyTime().DateTime))].Value
            : when;
    }
}
