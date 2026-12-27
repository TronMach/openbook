using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using OpenBook.Application.Companies;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Companies;

namespace OpenBook.Web.Security;

/// <summary>
/// Which role a request needs, decided by path and method in one place for pages, form endpoints and the API.
/// Reading needs <see cref="UserRole.ViewOnly"/> unless a rule says otherwise; changing anything (any method but
/// GET/HEAD, or opening a page whose purpose is to change something) needs <see cref="UserRole.Standard"/>.
/// The first matching rule wins, so specific paths come before general ones.
/// </summary>
public static class AccessRules
{
    private static readonly (string Prefix, UserRole Read, UserRole Write)[] Rules =
    [
        // The connection of interactive pages. Reaching a page is checked when it's opened, and everything it does then
        // goes through Operations, which checks the session each time.
        ("/_blazor", UserRole.ViewOnly, UserRole.ViewOnly),

        // Everyone: their own password and API keys, saved reports, signing out.
        ("/account", UserRole.ViewOnly, UserRole.ViewOnly),
        // Their own pay stubs and W-2s; the service gives a user only the employee they are.
        ("/my-pay", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/settings/api-keys", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/api/api-keys", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/api/me", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/logout", UserRole.ViewOnly, UserRole.ViewOnly),
        // Only opens GitHub's page with what the person wrote.
        ("/help/feedback", UserRole.ViewOnly, UserRole.ViewOnly),
        // Signing in (again, perhaps as someone else) is open to anyone.
        ("/login", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/reports/saved", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/dashboard", UserRole.ViewOnly, UserRole.ViewOnly),
        // Saved drafts (L20 E6): everyone their own (the service checks whose); admins everyone's, and giving one away.
        ("/drafts/everyone", UserRole.Admin, UserRole.Admin),
        ("/drafts/give", UserRole.Admin, UserRole.Admin),
        ("/drafts/clear-discarded", UserRole.Admin, UserRole.Admin),
        ("/drafts", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/api/saved-reports", UserRole.ViewOnly, UserRole.ViewOnly),

        // Customers and the payment provider, without signing in (the portal checks its token, the webhook its signature).
        ("/portal", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/pay", UserRole.ViewOnly, UserRole.ViewOnly),
        // The public giving page (C091).
        ("/give", UserRole.ViewOnly, UserRole.ViewOnly),
        ("/hooks", UserRole.ViewOnly, UserRole.ViewOnly),
        // A "View" link from an email (the endpoint checks its token).
        ("/view", UserRole.ViewOnly, UserRole.ViewOnly),
        // Accepting an invitation (the page checks its token), even while signed in as someone else.
        ("/invite", UserRole.ViewOnly, UserRole.ViewOnly),
        // Coming into a company that was just opened (the endpoint checks the switch's token), signed in to the one before.
        ("/companies", UserRole.ViewOnly, UserRole.ViewOnly),

        // Admins: people, data as a whole, outgoing connections.
        ("/settings/online-payments", UserRole.Admin, UserRole.Admin),
        ("/settings/plaid", UserRole.Admin, UserRole.Admin),
        ("/api/settings/plaid", UserRole.Admin, UserRole.Admin),
        ("/settings/document-reading", UserRole.Admin, UserRole.Admin),
        ("/api/settings/document-reading", UserRole.Admin, UserRole.Admin),
        ("/settings/bills-mailbox", UserRole.Admin, UserRole.Admin),
        ("/api/settings/bills-mailbox", UserRole.Admin, UserRole.Admin),
        ("/api/settings/online-payments", UserRole.Admin, UserRole.Admin),
        ("/settings/users", UserRole.Admin, UserRole.Admin),
        ("/settings/sign-in", UserRole.Admin, UserRole.Admin),
        ("/settings/permission-sets", UserRole.Admin, UserRole.Admin),
        ("/api/settings/sign-in", UserRole.Admin, UserRole.Admin),
        ("/settings/plugins", UserRole.Admin, UserRole.Admin),
        ("/settings/system", UserRole.Admin, UserRole.Admin),
        // Letting employees see their own pay.
        ("/settings/employee-pay", UserRole.Admin, UserRole.Admin),
        // A company started from a backup: turning its connections on lets it charge cards and email customers.
        ("/settings/companies/connections-on", UserRole.Admin, UserRole.Admin),
        // Several companies (L19): opening another closes this one for everyone.
        ("/settings/companies", UserRole.Admin, UserRole.Admin),
        ("/api/users", UserRole.Admin, UserRole.Admin),
        ("/settings/webhooks", UserRole.Admin, UserRole.Admin),
        ("/api/webhooks", UserRole.Admin, UserRole.Admin),
        ("/settings/email", UserRole.Admin, UserRole.Admin),
        ("/settings/texts", UserRole.Admin, UserRole.Admin),
        ("/api/settings/texts", UserRole.Admin, UserRole.Admin),
        ("/api/settings/email", UserRole.Admin, UserRole.Admin),
        ("/backup", UserRole.Admin, UserRole.Admin),
        ("/api/backup", UserRole.Admin, UserRole.Admin),
        ("/export", UserRole.Admin, UserRole.Admin),
        ("/api/export", UserRole.Admin, UserRole.Admin),
        // Erasing someone's personal details can't be undone.
        ("/erase", UserRole.Admin, UserRole.Admin),
        ("/api/erase", UserRole.Admin, UserRole.Admin),

        // Accountants: the books themselves.
        ("/audit", UserRole.Accountant, UserRole.Accountant),
        ("/api/audit", UserRole.Accountant, UserRole.Accountant),
        ("/settings", UserRole.Accountant, UserRole.Accountant),
        ("/api/company", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/closing", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/settings", UserRole.ViewOnly, UserRole.Accountant),
        ("/accounts", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/accounts", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/chart-templates", UserRole.ViewOnly, UserRole.Accountant),
        ("/journal", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/journal-entries", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/recurring-entries", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/opening-balances", UserRole.ViewOnly, UserRole.Accountant),
        ("/reports/tax-lines", UserRole.ViewOnly, UserRole.Accountant),
        ("/reports/budgets", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/budgets", UserRole.ViewOnly, UserRole.Accountant),
        ("/import", UserRole.Accountant, UserRole.Accountant),
        ("/merge", UserRole.Accountant, UserRole.Accountant),
        ("/api/merge", UserRole.Accountant, UserRole.Accountant),
        ("/banking/connections", UserRole.Accountant, UserRole.Accountant),
        ("/api/banking/connections", UserRole.Accountant, UserRole.Accountant),
        ("/pricing/rounding", UserRole.Accountant, UserRole.Accountant),
        ("/sales/collections/settings", UserRole.Accountant, UserRole.Accountant),
        // Payroll (L10): what each person is paid and their Social Security number, for accountants and admins only.
        ("/payroll", UserRole.Accountant, UserRole.Accountant),
        ("/api/payroll", UserRole.Accountant, UserRole.Accountant),
        // What people are paid.
        ("/sales/commissions", UserRole.Accountant, UserRole.Accountant),
        ("/api/sales/commissions", UserRole.Accountant, UserRole.Accountant),
        ("/purchases/approvals", UserRole.Accountant, UserRole.Accountant),
        ("/api/purchases/approvals", UserRole.Accountant, UserRole.Accountant),
        // Discounts past a salesperson's limit (L22 S6).
        ("/sales/approvals", UserRole.Accountant, UserRole.Accountant),
        ("/api/sales/approvals", UserRole.Accountant, UserRole.Accountant),
        // Sales territories (L22 S7), and putting a customer in one (/sales/territories/customer), decide who reaches which customers.
        ("/sales/territories", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/sales/territories", UserRole.ViewOnly, UserRole.Accountant),
        ("/purchases/ach", UserRole.Accountant, UserRole.Accountant),
        ("/api/purchases/ach", UserRole.Accountant, UserRole.Accountant),
        ("/purchases/backup-withholding", UserRole.Accountant, UserRole.Accountant),
        ("/api/purchases/backup-withholding", UserRole.Accountant, UserRole.Accountant),
        ("/api/sales/collections/settings", UserRole.ViewOnly, UserRole.Accountant),
        ("/segments/tracking", UserRole.Accountant, UserRole.Accountant),
        ("/segments/reclassify", UserRole.Accountant, UserRole.Accountant),
        ("/api/segments/tracking", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/segments/reclassify", UserRole.Accountant, UserRole.Accountant),
        ("/api/pricing/rounding", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/import", UserRole.Accountant, UserRole.Accountant),
        ("/mileage/rates", UserRole.ViewOnly, UserRole.Accountant),
        ("/time/rates", UserRole.ViewOnly, UserRole.Accountant),
        ("/time/lock", UserRole.Accountant, UserRole.Accountant),
        // Approving or returning an expense claim (C345); handing one in is standard.
        ("/time/review", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/projects/time-review", UserRole.ViewOnly, UserRole.Accountant),
        ("/time/defaults", UserRole.Accountant, UserRole.Accountant),
        ("/api/projects/time/lock", UserRole.ViewOnly, UserRole.Accountant),
        // Repricing unbilled time is part of the rate card, as /time/rates/reprice is.
        ("/api/projects/time/reprice", UserRole.ViewOnly, UserRole.Accountant),
        ("/time/people", UserRole.ViewOnly, UserRole.Accountant),
        ("/sales/channels/connections", UserRole.Accountant, UserRole.Accountant),
        // Carriers and what their codes stand for decide the accounts; entering and posting settlements is standard.
        ("/settlements/carriers", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/settlements/carriers", UserRole.ViewOnly, UserRole.Accountant),
        // An owner-operator's accounts and reserves decide where its settlements post; trucks, charges and runs are standard.
        ("/dispatch/owners", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/dispatch/owners", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/channels/connections", UserRole.Accountant, UserRole.Accountant),
        ("/reports/schedules", UserRole.Accountant, UserRole.Accountant),
        ("/accountant", UserRole.Accountant, UserRole.Accountant),
        ("/api/accountant", UserRole.Accountant, UserRole.Accountant),
        ("/reports/trial-balance-worksheet", UserRole.Accountant, UserRole.Accountant),
        ("/reports/adjusting-entries", UserRole.Accountant, UserRole.Accountant),
        ("/api/reports/trial-balance-worksheet", UserRole.Accountant, UserRole.Accountant),
        ("/api/reports/adjusting-entries", UserRole.Accountant, UserRole.Accountant),
        ("/api/reports/schedules", UserRole.Accountant, UserRole.Accountant),
        ("/nonprofit/gifts", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit/pledges", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit/thanks", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit/recurring", UserRole.ViewOnly, UserRole.Standard),
        ("/api/nonprofit/recurring-gifts", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit/statements", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit/households", UserRole.ViewOnly, UserRole.Standard),
        ("/api/nonprofit/households", UserRole.ViewOnly, UserRole.Standard),
        ("/api/nonprofit/gifts", UserRole.ViewOnly, UserRole.Standard),
        ("/api/nonprofit/pledges", UserRole.ViewOnly, UserRole.Standard),
        ("/api/nonprofit/statements", UserRole.ViewOnly, UserRole.Standard),
        ("/nonprofit", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/nonprofit", UserRole.ViewOnly, UserRole.Accountant),
        ("/assets", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/assets", UserRole.ViewOnly, UserRole.Accountant),
        ("/loans", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/projects/mileage-rates", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/projects/rates", UserRole.ViewOnly, UserRole.Accountant),
        ("/api/projects/workers", UserRole.ViewOnly, UserRole.Accountant),
    ];

    /// <summary>Path segments of pages that exist to change something (forms, imports, interactive editors).</summary>
    private static readonly HashSet<string> WritePageSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "new", "edit", "import", "apply", "pay", "pay-bills", "transfer", "reconcile", "feed", "record", "opening-balances", "opening-stock", "email", "text", "batch",
    };

    /// <summary>
    /// A limited key never reaches what only admins may do, whatever area its path falls in: sign-in, Stripe and email
    /// settings all sit under an area's prefix. Whole-company copies are the exception: a key can be given the "data" area for them.
    /// </summary>
    public static bool ClosedToLimitedKeys(PathString path, string method) =>
        Required(path, method) == UserRole.Admin
        && !path.StartsWithSegments("/api/backup", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWithSegments("/api/export", StringComparison.OrdinalIgnoreCase);

    public static UserRole Required(PathString path, string method)
    {
        var value = path.Value ?? "/";
        var write = !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) || IsWritePage(value);
        // The settings index is a list of links, each checked on its own, so everyone may read it.
        if (IsSettingsIndex(path))
            return write ? UserRole.Accountant : UserRole.ViewOnly;
        foreach (var (prefix, read, change) in Rules)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return write ? change : read;
        }

        return write ? UserRole.Standard : UserRole.ViewOnly;
    }

    private static bool IsSettingsIndex(PathString path) =>
        string.Equals((path.Value ?? "/").TrimEnd('/'), "/settings", StringComparison.OrdinalIgnoreCase);

    private static bool IsWritePage(string path)
    {
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            return false;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Recurring templates open in an editor: /sales/recurring/{id}.
        var recurringEditor = segments.Length >= 3 && segments[^2].Equals("recurring", StringComparison.OrdinalIgnoreCase);
        return recurringEditor || segments.Any(WritePageSegments.Contains);
    }

    /// <summary>
    /// What a session that must set up two-factor sign-in may reach: the setup page, signing out, and the
    /// framework's and site's static files (a last segment with an extension, and no endpoint that asks for a sign-in:
    /// downloads such as /inventory/items.csv have an extension too).
    /// </summary>
    public static bool AllowedBeforeTwoFactorSetup(PathString path, Endpoint? endpoint) =>
        path.StartsWithSegments("/account/two-factor", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/logout", StringComparison.OrdinalIgnoreCase)
        || IsStaticFile(path, endpoint);

    /// <summary>
    /// What a session without the approved device the device rule asks for may reach (2026-11-29): the passkeys page and
    /// adding one (not removing one: someone with only the password mustn't be able to sign the owner's devices out),
    /// signing in again with a passkey, signing out, static files, and the two-factor setup a role may require first.
    /// </summary>
    public static bool AllowedWithoutApprovedDevice(PathString path, string method, Endpoint? endpoint, bool mustSetUpTwoFactor) =>
        (path.Equals("/account/passkeys", StringComparison.OrdinalIgnoreCase) && (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)))
        || (path.Equals("/account/passkeys/add", StringComparison.OrdinalIgnoreCase) && HttpMethods.IsPost(method))
        || path.StartsWithSegments("/login", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/logout", StringComparison.OrdinalIgnoreCase)
        || (mustSetUpTwoFactor && path.StartsWithSegments("/account/two-factor", StringComparison.OrdinalIgnoreCase))
        || IsStaticFile(path, endpoint);

    // The framework's and site's static files: a last segment with an extension, and no endpoint that asks for a sign-in
    // (downloads such as /inventory/items.csv have an extension too).
    private static bool IsStaticFile(PathString path, Endpoint? endpoint) =>
        path.StartsWithSegments("/_framework", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/_content", StringComparison.OrdinalIgnoreCase)
        || (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) && Path.HasExtension(path.Value ?? string.Empty)
            && endpoint?.Metadata.GetMetadata<IAuthorizeData>() is null);

    /// <summary>
    /// The area each page and form endpoint belongs to, for permission sets (API paths use <see cref="ApiScopes.Areas"/>,
    /// so both lists agree). First match wins; a null area means "no area": a permission set reaches it only for what
    /// view-only users may do there. <c>AccessRulesTests</c> checks every page route is listed or known to need none.
    /// </summary>
    private static readonly (string Prefix, string? Area)[] PageAreas =
    [
        ("/settings/api-keys", null),
        ("/settings/custom-fields", "data"),
        ("/api/settings/custom-fields", "data"),
        ("/sales/channels", "channels"),
        ("/settlements", "settlements"),
        ("/dispatch", "settlements"),
        ("/sales", "sales"),
        ("/customers", "sales"),
        ("/items", "sales"),
        ("/pricing", "sales"),
        ("/sales-tax", "sales"),
        ("/purchases", "purchases"),
        ("/vendors", "purchases"),
        ("/documents", "documents"),
        ("/banking", "banking"),
        ("/checks", "banking"),
        ("/inventory", "inventory"),
        ("/projects", "projects"),
        ("/time", "projects"),
        ("/mileage", "projects"),
        ("/payroll", "payroll"),
        ("/assets", "assets"),
        ("/loans", "assets"),
        ("/nonprofit", "nonprofit"),
        ("/reports", "reports"),
        ("/dashboard", "reports"),
        ("/accountant", "reports"),
        ("/capture", "capture"),
        ("/import", "data"),
        ("/merge", "data"),
        ("/erase", "data"),
        ("/export", "data"),
        ("/backup", "data"),
        ("/print", "sales"),
        ("/notes", "data"),
        ("/attachments", "data"),
        ("/custom-fields", "data"),
        ("/accounts", "ledger"),
        ("/journal", "ledger"),
        ("/segments", "ledger"),
        ("/audit", "ledger"),
        ("/settings", "ledger"),
        ("/api/audit", "ledger"),
    ];

    /// <summary>The area a path belongs to (pages, form endpoints and the API); null when it has none.</summary>
    public static string? AreaOf(PathString path)
    {
        // Search is open to everyone, like the page; its results are filtered by area.
        if (path.StartsWithSegments("/api/search") || IsSettingsIndex(path))
            return null;
        if (path.StartsWithSegments("/api") && ApiScopes.AreaOf(path.Value ?? "/") is { } apiArea)
            return apiArea;
        if (ApiScopes.DocumentConversionArea(path.Value ?? "/") is { } conversion)
            return conversion;
        foreach (var (prefix, area) in PageAreas)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return area;
        }

        return null;
    }

    /// <summary>
    /// Whether the user may make this request: their role against <see cref="Required"/>, or with a permission set,
    /// their level in the path's area (admin things never; paths with no area only for what view-only may do).
    /// </summary>
    public static bool Allows(ClaimsPrincipal user, PathString path, string method, out UserRole needed)
    {
        ArgumentNullException.ThrowIfNull(user);
        needed = Required(path, method);
        if (RoleOf(user) is not { } role)
            return false;
        // First, and by a list of what's open: nothing added later opens to employees by itself.
        if (AuthClaims.SeesOnlyOwnPay(user))
            return role >= needed && OpenWithOwnPayOnly(path);
        if (!user.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim))
            return role >= needed;
        if (needed == UserRole.Admin)
            return false;
        // Reading a file follows the record it's on, which the endpoint checks.
        if (HttpMethods.IsGet(method) && path.StartsWithSegments("/attachments"))
            return true;
        if (user.HasClaim(c => c.Type == AuthClaims.OwnCustomers) && !OpenToOwnCustomers(path))
            return false;
        if (AuthClaims.HidesCost(user) && !OpenWithCostHidden(path))
            return false;
        if (AuthClaims.HidesListPrice(user) && !OpenWithListPriceHidden(path))
            return false;
        // A phone that scans without a connection is registered with inventory access alone (L25), so its owner can take that away
        // again if it's lost: the page lists their own phones, and the endpoint takes only those.
        if ((path.Equals("/capture", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/capture/devices", StringComparison.OrdinalIgnoreCase))
            && LevelIn(user, "inventory") >= UserRole.Standard)
            return true;
        return AreaOf(path) is { } area
            ? LevelIn(user, area) is { } level && level >= needed
            : needed == UserRole.ViewOnly;
    }

    /// <summary>
    /// The only paths someone who sees just their own pay may open: that page, their own sign-in, how the pages look to them,
    /// the guide, and what's open without signing in. No API at all, whatever key they hold.
    /// </summary>
    public static bool OpenWithOwnPayOnly(PathString path)
    {
        var segments = (path.Value ?? "/").Trim('/').ToLowerInvariant().Split('/');
        return segments switch
        {
            ["my-pay", ..] or ["logout"] or ["login", ..] or ["invite", ..] or ["access-denied"] or ["not-found"] or ["error"] => true,
            ["account", "password" or "two-factor" or "passkeys" or "sessions" or "sso" or "region" or "accessibility", ..] => true,
            // The guide's chapters; the pages for an assistant and for feedback say things about the installation.
            ["help"] => true,
            ["help", var chapter] => chapter is not ("ai-guide" or "feedback") && !chapter.Contains('.', StringComparison.Ordinal),
            ["portal" or "pay" or "give" or "view", ..] => true,
            _ => false,
        };
    }

    /// <summary>
    /// Whether someone limited to their own customers (L22) may open the path: everything except what covers the whole
    /// business. Of the reports area they get the hub, saved reports and the reports in <see cref="CustomerScopedReports.Keys"/>
    /// (pages <c>/reports/{key}</c>, API <c>/api/reports/{key}/table|export</c>); of sales tax, which is owed and filed for
    /// everyone's sales, only the codes, rates and agencies the API offers for entering sales; of pricing (S4), whose price
    /// lists are other customers' prices, only a quote and the last prices charged, for a customer of theirs.
    /// </summary>
    /// <summary>
    /// Whether someone whose permission set hides what items cost (L22 S5) may open the path: everything except what is
    /// about cost (landed costs, opening stock, the item batch change and import, which set costs, the inventory API's
    /// adjustments, builds, cost layers, movements and items spreadsheet, and the reports in <see cref="CostHiddenReports.RefusedKeys"/>).
    /// Other pages leave their cost out themselves.
    /// </summary>
    public static bool OpenWithCostHidden(PathString path)
    {
        var segments = (path.Value ?? "/").Trim('/').ToLowerInvariant().Split('/');
        return segments switch
        {
            ["inventory", "landed-costs" or "opening-stock" or "items.csv", ..] or ["inventory", "items", "import"] or ["items", "batch" or "import", ..] => false,
            ["api", "inventory", "landed-costs" or "adjustments" or "builds", ..] or ["api", "inventory", "items", "file"] => false,
            ["api", "inventory", "items", _, "layers" or "movements"] or ["api", "items", "batch", ..] => false,
            ["reports", var key] => !CostHiddenReports.RefusedKeys.Contains(key),
            ["api", "reports", var key, ..] => !CostHiddenReports.RefusedKeys.Contains(key),
            _ => true,
        };
    }

    /// <summary>
    /// Whether someone whose permission set hides items' list prices (L22 S4) may open the path: everything except the items
    /// spreadsheet, its import and the item batch change (which show or set prices), price levels, rules and quantity breaks
    /// (all but a quote and the last prices in the API), and the reports in
    /// <see cref="ListPriceHiddenReports.RefusedKeys"/>. Other pages leave the price out themselves.
    /// </summary>
    public static bool OpenWithListPriceHidden(PathString path)
    {
        var segments = (path.Value ?? "/").Trim('/').ToLowerInvariant().Split('/');
        return segments switch
        {
            ["inventory", "items.csv", ..] or ["inventory", "items", "import"] or ["items", "batch" or "import", ..] => false,
            ["api", "inventory", "items", "file"] or ["api", "items", "batch", ..] => false,
            // Price levels and rules are set against list prices; a quote and the last prices charged stay open.
            ["pricing", ..] => false,
            ["api", "pricing", ..] => segments is ["api", "pricing", "quote" or "last-prices", ..],
            ["reports", var key] => !ListPriceHiddenReports.RefusedKeys.Contains(key),
            ["api", "reports", var key, ..] => !ListPriceHiddenReports.RefusedKeys.Contains(key),
            _ => true,
        };
    }

    public static bool OpenToOwnCustomers(PathString path)
    {
        var segments = (path.Value ?? "/").Trim('/').ToLowerInvariant().Split('/');
        if (segments is ["sales-tax", ..])
            return false;
        if (segments is ["api", "sales-tax", ..])
            return segments is ["api", "sales-tax", "codes" or "rates" or "agencies", ..];
        if (segments is ["pricing", ..])
            return false;
        // Scanned checks (L21) come from anyone who pays, so their payers are other people's customers too.
        if (segments is ["sales", "payments", "scan", ..])
            return false;
        if (segments is ["api", "pricing", ..])
            return segments is ["api", "pricing", "quote" or "last-prices", ..];
        if (AreaOf(path) != "reports")
            return true;
        return segments switch
        {
            ["reports"] or ["reports", "saved", ..] or ["api", "saved-reports", ..] or ["api", "reports", "catalog"] => true,
            ["reports", var key] => CustomerScopedReports.Keys.Contains(key),
            ["api", "reports", var key, "table" or "export"] => CustomerScopedReports.Keys.Contains(key),
            _ => false,
        };
    }

    /// <summary>A permission set's level in an area (null: none); for users with a built-in role, their role.</summary>
    public static UserRole? LevelIn(ClaimsPrincipal user, string area) => AuthClaims.LevelIn(user, area);

    /// <summary>Whether a link to <paramref name="href"/> would open for the user (menus, shortcuts, search results).</summary>
    public static bool CanReach(this ClaimsPrincipal user, string href)
    {
        ArgumentNullException.ThrowIfNull(href);
        var path = href.Split('?', '#')[0];
        return Allows(user, new PathString(path.Length == 0 ? "/" : path), HttpMethods.Get, out _);
    }

    /// <summary>Whether a form posting to <paramref name="action"/> would be accepted for the user (to show or hide it).</summary>
    public static bool CanPost(this ClaimsPrincipal user, string action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Allows(user, new PathString(action.Split('?', '#')[0]), HttpMethods.Post, out _);
    }

    /// <summary>
    /// The access denied page for a request the user isn't allowed (what it needs, the area for someone with a
    /// permission set, and where to go back to: a local path only).
    /// </summary>
    public static string DeniedUrl(ClaimsPrincipal user, PathString path, UserRole needed, string? back)
    {
        ArgumentNullException.ThrowIfNull(user);
        // The area only matters to someone with a permission set (the page explains their level there).
        var area = user.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim) ? AreaOf(path) : null;
        var url = $"/access-denied?needed={needed}";
        if (area is not null)
            url += $"&area={Uri.EscapeDataString(area)}";
        if (user.HasClaim(c => c.Type == AuthClaims.OwnCustomers) && !OpenToOwnCustomers(path))
            url += "&reason=own-customers";
        else if (AuthClaims.HidesCost(user) && !OpenWithCostHidden(path))
            url += "&reason=hide-cost";
        else if (AuthClaims.HidesListPrice(user) && !OpenWithListPriceHidden(path))
            url += "&reason=hide-list-price";
        if (LocalPath(back) is { } local)
            url += $"&back={Uri.EscapeDataString(local)}";
        return url;
    }

    /// <summary>What a greyed-out action says about itself: the access it needs.</summary>
    public static string NeedsText(ClaimsPrincipal user, string href, string method)
    {
        ArgumentNullException.ThrowIfNull(user);
        var path = new PathString(href.Split('?', '#')[0]);
        Allows(user, path, method, out var needed);
        return user.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim) && needed != UserRole.Admin && AreaOf(path) is { } area
            && ApiScopes.Areas.TryGetValue(area, out var info)
            ? $"Needs {PermissionSet.Describe(needed)} access to {info.Label}. Ask an admin."
            : $"Needs the {AccessMiddleware.Describe(needed)} role. Ask an admin.";
    }

    /// <summary>A path on this site (starts with one slash), or null: never another site.</summary>
    /// <remarks>Browsers drop tabs and newlines and read a backslash as a slash, so "/&lt;tab&gt;/evil" and "/\\evil" lead away too.</remarks>
    public static string? LocalPath(string? url) =>
        url is { Length: > 0 } && url[0] == '/' && !url.StartsWith("//", StringComparison.Ordinal) && !url.Any(c => c == '\\' || char.IsControl(c))
            ? url
            : null;

    public static UserRole? RoleOf(ClaimsPrincipal user) =>
        Enum.TryParse<UserRole>(user.FindFirstValue(ClaimTypes.Role), out var role) ? role : null;

    public static bool Can(this ClaimsPrincipal user, UserRole needed) => RoleOf(user) is { } role && role >= needed;
}

/// <summary>Refuses signed-in requests the user's role doesn't allow: 403 for the API, the access denied page otherwise.</summary>
public sealed class AccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            if (IsCrossSiteApiWrite(http))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { code = "auth.cross_site", message = "Another site can't change the books through your sign-in. Programs use an API key." });
                return;
            }

            // From the internet the approved device comes first: someone with only a password mustn't be able to set up
            // two-factor sign-in on the owner's account.
            var deviceFirst = http.CameFromOutside() && http.User.NeedsApprovedDevice();
            if (!deviceFirst && http.User.MustSetUpTwoFactor() && !AccessRules.AllowedBeforeTwoFactorSetup(http.Request.Path, http.GetEndpoint()))
            {
                if (http.Request.Path.StartsWithSegments("/api"))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = "auth.two_factor_setup", message = "Set up two-factor sign-in first: it's required for your role." });
                }
                else
                {
                    http.Response.Redirect("/account/two-factor?required=true");
                }

                return;
            }

            if (http.User.NeedsApprovedDevice()
                && !AccessRules.AllowedWithoutApprovedDevice(http.Request.Path, http.Request.Method, http.GetEndpoint(), !deviceFirst && http.User.MustSetUpTwoFactor()))
            {
                if (http.Request.Path.StartsWithSegments("/api"))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = "auth.device_required", message = "From where you are, OpenBook needs a device an admin has approved. Sign in with an approved passkey." });
                }
                else
                {
                    http.Response.Redirect("/account/passkeys?device=required");
                }

                return;
            }

            if (http.User.HasClaim(ApiKeyAuthenticationHandler.ScopedClaim, "true"))
            {
                var scopes = http.User.FindAll(ApiKeyAuthenticationHandler.ScopeClaim).Select(c => c.Value).ToList();
                var write = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method));
                if (!http.Request.Path.StartsWithSegments("/api") || !ApiScopes.Allows(scopes, http.Request.Path.Value ?? "/", write)
                    || AccessRules.ClosedToLimitedKeys(http.Request.Path, http.Request.Method))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = "auth.scope", message = "This API key isn't allowed to do that. Its areas: " + string.Join(", ", scopes) + "." });
                    return;
                }
            }

            // Signing in leads to the home page; theirs is their own pay.
            if (AuthClaims.SeesOnlyOwnPay(http.User) && http.Request.Path.Value is "/" or "" && HttpMethods.IsGet(http.Request.Method))
            {
                http.Response.Redirect("/my-pay");
                return;
            }

            // The pages' own styles and scripts, by what the endpoint is, never by the address's ending.
            if (AuthClaims.SeesOnlyOwnPay(http.User) && http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor>() is not null)
            {
                await next(http);
                return;
            }

            if (!AccessRules.Allows(http.User, http.Request.Path, http.Request.Method, out var needed))
            {
                if (http.Request.Path.StartsWithSegments("/api") && http.User.HasClaim(c => c.Type == AuthClaims.OwnCustomers)
                    && !AccessRules.OpenToOwnCustomers(http.Request.Path))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = CustomerScopedReports.RefusedCode, message = CustomerScopedReports.RefusedMessage });
                }
                else if (http.Request.Path.StartsWithSegments("/api") && AuthClaims.HidesCost(http.User) && !AccessRules.OpenWithCostHidden(http.Request.Path))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = CostHiddenReports.RefusedCode, message = CostHiddenReports.RefusedMessage });
                }
                else if (http.Request.Path.StartsWithSegments("/api") && AuthClaims.HidesListPrice(http.User) && !AccessRules.OpenWithListPriceHidden(http.Request.Path))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = ListPriceHiddenReports.RefusedCode, message = ListPriceHiddenReports.RefusedMessage });
                }
                else if (http.Request.Path.StartsWithSegments("/api"))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    var area = AccessRules.AreaOf(http.Request.Path);
                    var message = http.User.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim)
                        ? needed == UserRole.Admin || area is null
                            ? $"This needs the {Describe(needed)} role, which a permission set doesn't give."
                            : $"This needs {Describe(needed)} access to {area}."
                        : $"This needs the {Describe(needed)} role or higher.";
                    await http.Response.WriteAsJsonAsync(new { code = "auth.forbidden", message });
                }
                else
                {
                    // Back to the page the link was on, when it was one of ours.
                    var back = Uri.TryCreate(http.Request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
                        && string.Equals(referer.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)
                        ? referer.PathAndQuery
                        : null;
                    http.Response.Redirect(AccessRules.DeniedUrl(http.User, http.Request.Path, needed, back));
                }

                return;
            }
        }

        await next(http);
    }

    /// <summary>
    /// An API write signed in with the browser's cookie, sent from a page that isn't OpenBook's own (the browser's
    /// <c>Sec-Fetch-Site</c> says so). The API has no antiforgery token, and SameSite=Lax still sends the cookie from
    /// another site under the same domain, so a form there could otherwise void an invoice. API keys are unaffected;
    /// a browser too old to send the header is let through, as before.
    /// </summary>
    public static bool IsCrossSiteApiWrite(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!http.Request.Path.StartsWithSegments("/api") || HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            || HttpMethods.IsOptions(http.Request.Method) || http.User.Identity?.AuthenticationType == ApiKeyAuthenticationHandler.SchemeName)
            return false;
        var site = http.Request.Headers["Sec-Fetch-Site"].ToString();
        return site.Length > 0 && !string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase) && !string.Equals(site, "none", StringComparison.OrdinalIgnoreCase);
    }

    public static string Describe(UserRole role) => role switch
    {
        UserRole.ViewOnly => "view-only",
        UserRole.Standard => "standard",
        UserRole.Accountant => "accountant",
        _ => "admin",
    };
}

/// <summary><c>Authorization: Bearer obk_…</c>: an API key, acting as its user with the user's role.</summary>
public sealed partial class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyService keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    /// <summary>On a principal signed in with a key limited to some areas; the areas are <see cref="ScopeClaim"/>s.</summary>
    public const string ScopedClaim = AuthClaims.Scoped;
    public const string ScopeClaim = AuthClaims.Scope;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var check = await keys.AuthenticateKeyAsync(header["Bearer ".Length..].Trim(), Context.Connection.RemoteIpAddress, Context.CameFromOutside(), Context.RequestAborted);
        if (check.WrongAddress)
        {
            // A good key from somewhere it isn't allowed: perhaps copied. Worth a line in the log, and a clear answer.
            LogWrongAddress(Logger, Context.Connection.RemoteIpAddress);
            Context.Items[WrongAddressItem] = true;
            return AuthenticateResult.Fail("This API key can't be used from this address.");
        }

        if (check.User is not { } signedIn)
            return AuthenticateResult.Fail("Invalid, expired or revoked API key.");

        var identity = new ClaimsIdentity(WebSecurity.Claims(signedIn.User), SchemeName);
        if (signedIn.Scopes is { } scopes)
            identity.AddClaims([new Claim(ScopedClaim, "true"), .. scopes.Select(s => new Claim(ScopeClaim, s))]);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    private const string WrongAddressItem = "openbook:key-wrong-address";

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        if (Context.Items.ContainsKey(WrongAddressItem))
            await Response.WriteAsJsonAsync(new { code = "auth.key_address", message = Context.CameFromOutside()
                ? "From the internet, an API key works only with a list of addresses on it, and from one of those."
                : "This API key can only be used from the addresses listed on it." });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An API key was refused from {Address}, outside the addresses listed on it")]
    private static partial void LogWrongAddress(ILogger logger, System.Net.IPAddress? address);
}
