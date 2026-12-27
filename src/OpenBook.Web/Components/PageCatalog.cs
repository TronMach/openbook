using OpenBook.Domain.Companies;
using Microsoft.Extensions.Localization;
using OpenBook.Web.Localization;
using OpenBook.Web.Security;

namespace OpenBook.Web.Components;

/// <summary>A page of OpenBook as the menus name it.</summary>
public sealed record PageLink(string Href, string Label);

/// <summary>An area's drop-down: its picture, its title and its pages (a null draws a divider between two).</summary>
public sealed record PageGroup(string Icon, string Title, IReadOnlyList<PageLink?> Links);

/// <summary>
/// The pages the menus offer, with their names, in one place: the full view's drop-downs (<c>FullMenu</c>) draw
/// from it, and a person's own top bar (<c>MainLayout</c>, the Customize the top bar page) names its pages and offers
/// them to pin from it. Every name is written out as an L[] lookup so <c>tools/extract-strings.py</c> finds it.
/// </summary>
public sealed class PageCatalog(IStringLocalizer<SharedResource> L)
{
    /// <summary>An area of the main menu by its name on the bar (an entry of <see cref="Editions.Menu"/>, or Settings).</summary>
    public string? AreaLabel(string href, Edition edition) => href switch
    {
        "/" => (string)L["Home"],
        "/accounts" => L["Accounting"],
        "/banking" => L["Banking"],
        "/sales" => L["Sales"],
        "/purchases" => L["Purchases"],
        "/inventory" => L["Inventory"],
        "/projects" => L["Projects"],
        "/time" => L["Time"],
        "/nonprofit" => L["Nonprofit"],
        "/settlements" => L["Settlements"],
        "/dispatch" => L["Dispatch"],
        "/payroll" => L["Payroll"],
        "/customers" => edition switch
        {
            Edition.Nonprofit => L["Donors"],
            Edition.ProfessionalServices => L["Clients"],
            _ => L["Customers"],
        },
        "/journal" => L["Journal"],
        "/reports" => L["Reports"],
        "/dashboard" => L["Dashboard"],
        "/settings" => L["Settings"],
        _ => null,
    };

    /// <summary>
    /// The drop-down for an entry of the edition's menu (<see cref="Editions.Menu"/>); null for Home, and for an
    /// entry that belongs to another entry's drop-down (Customers under Sales, Journal under Accounting…).
    /// </summary>
    public PageGroup? MenuGroup(string href, Edition edition) => href switch
    {
        "/customers" when Editions.Menu(edition).Contains("/sales") => null,
        "/customers" or "/sales" => Group(edition is Edition.Nonprofit or Edition.ProfessionalServices ? AreaIcons.People : AreaIcons.Invoice, edition switch
            {
                Edition.Nonprofit => L["Donors"],
                Edition.ProfessionalServices => L["Clients"],
                _ => L["Sales"],
            },
            ("/customers/center", edition switch
            {
                Edition.Nonprofit => L["Donors"],
                Edition.ProfessionalServices => L["Clients"],
                _ => L["Customers"],
            }),
            ("/items/center", L["Products and services"]),
            ("/sales", L["Sales overview"]),
            null,
            ("/sales/invoices/new", L["New invoice"]),
            ("/sales/payments/new", L["Receive a payment"]),
            ("/sales/payments/scan", L["Scan checks"]),
            ("/sales/receipts/new", L["New sales receipt"]),
            ("/sales/estimates/new", L["New estimate"]),
            ("/sales/credit-memos/new", L["New credit memo"]),
            null,
            ("/sales/orders", L["Sales orders"]),
            ("/sales/returns", L["Returns"]),
            ("/sales/approvals", L["Discount approvals"]),
            ("/sales/retainers", L["Retainers"]),
            ("/sales/recurring", L["Recurring invoices"]),
            ("/sales/billable", L["Billable expenses"]),
            ("/sales/collections", L["Collections"]),
            ("/sales/commissions", L["Sales commissions"]),
            ("/sales/territories", L["Sales territories"]),
            ("/sales/scheduled-emails", L["Scheduled emails"]),
            ("/sales/channels", L["Sales channels"]),
            ("/print", L["Print documents"]),
            null,
            ("/pricing", L["Pricing"]),
            ("/sales-tax", L["Sales tax"])),
        "/settlements" => Group(AreaIcons.Truck, L["Settlements"],
            ("/settlements", L["All settlements"]),
            ("/settlements/new", L["Enter a settlement"]),
            ("/settlements/new/statement", L["Read a statement"]),
            ("/settlements/carriers", L["Carriers and codes"]),
            null,
            ("/settlements/receipts/new", L["Enter a receipt"]),
            ("/settlements/receipts", L["Trucking receipts"]),
            null,
            ("/reports/operating-statement", L["Operating statement"]),
            ("/reports/settlement-loads", L["Loads"]),
            ("/reports/settlement-balances", L["Reserves and advances"]),
            ("/reports/truck-fixed-costs", L["Fixed costs by truck"])),
        "/dispatch" => Group(AreaIcons.Truck, L["Dispatch"],
            ("/dispatch/loads", L["Load board"]),
            ("/dispatch/loads/new", L["New load"]),
            ("/dispatch", L["Dispatch overview"]),
            ("/dispatch/settlements/new", L["Pay owner-operators"]),
            ("/dispatch/settlements", L["Owner settlements"]),
            ("/dispatch/owners", L["Owner-operators"]),
            ("/dispatch/trucks", L["Trucks"]),
            ("/reports/truck-fixed-costs", L["Fixed costs by truck"]),
            ("/dispatch/charges", L["Charges and advances"]),
            ("/dispatch/charges/import", L["Import fuel and tolls"]),
            ("/dispatch/interest", L["Interest on reserves"])),
        "/payroll" => Group(AreaIcons.People, L["Payroll"],
            ("/payroll", L["Payroll overview"]),
            ("/payroll/runs/new", L["Run payroll"]),
            ("/payroll/paychecks/new", L["New paycheck"]),
            ("/payroll/employees", L["Employees"]),
            ("/payroll/employees/new", L["New employee"]),
            null,
            ("/payroll/runs", L["Pay runs"]),
            ("/payroll/paychecks", L["Paychecks"]),
            ("/payroll/time-off", L["Time off"]),
            ("/payroll/direct-deposit", L["Direct deposit"]),
            null,
            ("/payroll/liabilities", L["Pay liabilities"]),
            ("/payroll/quarters", L["Quarterly returns"]),
            ("/payroll/reports", L["Payroll reports"]),
            ("/payroll/import", L["Bring in past pay"]),
            ("/payroll/compare", L["Compare past pay"]),
            ("/payroll/settings", L["Payroll settings"])),
        "/purchases" => Group(AreaIcons.Store, L["Purchases"],
            ("/vendors/center", L["Vendors"]),
            ("/purchases", L["Purchases overview"]),
            null,
            ("/purchases/bills/new", L["Enter a bill"]),
            ("/purchases/pay-bills", L["Pay your bills"]),
            ("/purchases/vendor-credits/new", L["New vendor credit"]),
            ("/banking/write-checks", L["Write a check or expense"]),
            null,
            ("/purchases/orders", L["Purchase orders and receiving"]),
            ("/purchases/returns", L["Vendor returns"]),
            ("/purchases/recurring", L["Recurring bills"]),
            ("/purchases/approvals", L["Bill approvals"]),
            ("/purchases/receipts", L["Receipts"]),
            ("/documents", L["Document inbox"]),
            ("/purchases/ach", L["ACH payments"])),
        "/banking" => Group(AreaIcons.Bank, L["Banking"],
            ("/banking", L["Accounts and registers"]),
            ("/accounts/new?type=Bank", L["Add a bank or card account"]),
            null,
            ("/banking/write-checks", L["Write a check or expense"]),
            ("/banking/deposits/new", L["Make a deposit"]),
            ("/banking/transfer", L["Transfer money"]),
            null,
            ("/banking/rules", L["Bank rules"]),
            ("/banking/connections", L["Bank connections"]),
            ("/banking/checks", L["Print your checks"]),
            ("/banking/positive-pay", L["Positive pay"]),
            ("/banking/petty-cash", L["Petty cash"])),
        "/inventory" => Group(AreaIcons.Box, L["Inventory"],
            ("/inventory", L["Stock levels"]),
            ("/inventory/scan", L["Scan"]),
            ("/inventory/receive", L["Receive by scanning"]),
            ("/inventory/picking", L["Pick by scanning"]),
            ("/inventory/scanning", L["Count and move by scanning"]),
            ("/items/center", L["Products and services"]),
            null,
            ("/inventory/adjustments/new", L["Adjust quantities"]),
            ("/inventory/transfers/new", L["Transfer stock"]),
            ("/inventory/builds/new", L["Build an assembly"]),
            ("/inventory/landed-costs/new", L["Add landed costs"]),
            null,
            ("/inventory/warehouses", L["Warehouses and bins"]),
            ("/inventory/labels", L["Print labels"])),
        "/time" when Editions.Menu(edition).Contains("/projects") => null,
        "/projects" or "/time" => Group(AreaIcons.Clipboard, L["Projects"],
            ("/projects", L["Projects"]),
            ("/time", L["Time"]),
            ("/time/week", L["Week timesheet"]),
            ("/mileage", L["Mileage"]),
            ("/time/claims", L["Expense claims"]),
            null,
            ("/time/people", L["People"]),
            ("/time/rates", L["Rate card"])),
        "/nonprofit" => Group(AreaIcons.Gift, L["Nonprofit"],
            ("/nonprofit", L["Donor restrictions"]),
            ("/nonprofit/gifts", L["Gifts"]),
            ("/nonprofit/gifts/new", L["Record a new gift"]),
            ("/nonprofit/pledges", L["Pledges"]),
            ("/nonprofit/recurring", L["Recurring gifts"]),
            ("/nonprofit/households", L["Households"]),
            ("/nonprofit/grants", L["Grants"]),
            ("/nonprofit/thanks", L["Thank donors"])),
        "/journal" when Editions.Menu(edition).Contains("/accounts") => null,
        "/accounts" or "/journal" => Group(AreaIcons.Ledger, L["Accounting"],
            ("/accounts", L["Your chart of accounts"]),
            ("/journal", L["Journal"]),
            ("/journal/new", L["New journal entry"]),
            ("/journal/recurring", L["Recurring entries"]),
            null,
            ("/segments", L["Classes, locations and tags"]),
            ("/assets", L["Fixed assets"]),
            ("/loans", L["Loans"]),
            null,
            ("/settings/close-books", L["Close the books"]),
            ("/accountant", L["Accountant tools"]),
            ("/audit", L["Audit log"])),
        "/dashboard" when Editions.Menu(edition).Contains("/reports") => null,
        "/reports" or "/dashboard" => Group(AreaIcons.Chart, L["Reports"],
            ("/reports", L["Every report"]),
            ("/dashboard", L["Figures at a glance"]),
            null,
            ("/reports/profit-and-loss", L["Profit and loss report"]),
            ("/reports/balance-sheet", L["Balance sheet report"]),
            ("/reports/ar-aging", L["Who owes you (A/R aging)"]),
            ("/reports/ap-aging", L["What you owe (A/P aging)"]),
            null,
            ("/reports/builder", L["Custom report"]),
            ("/reports/budgets", L["Budgets"]),
            ("/reports/schedules", L["Scheduled reports"]),
            ("/reports/cash-forecast", L["Cash forecast"]),
            ("/reports/january", L["January filing"])),
        _ => null,
    };

    /// <summary>
    /// The simple view's drop-down for an area of the edition's menu: the same area, title and order as the full view
    /// (<see cref="MenuGroup"/>), with only the everyday pages (first-look review, 2026-12-21). Null for Home and for an
    /// entry that belongs to another entry's drop-down.
    /// </summary>
    /// <param name="payroll">Whether payroll is on: while it's off, its drop-down offers to set it up.</param>
    /// <param name="stock">Whether the company keeps stock: without it, products and services are under Sales.</param>
    public PageGroup? SimpleGroup(string href, Edition edition, bool payroll, bool stock) => href switch
    {
        "/customers" when Editions.Menu(edition).Contains("/sales") => Group(AreaIcons.People, AreaLabel("/customers", edition)!,
            ("/customers/center", edition switch
            {
                Edition.Nonprofit => L["Donor Center"],
                Edition.ProfessionalServices => L["Client Center"],
                _ => L["Customer Center"],
            }),
            ("/customers/new", edition switch
            {
                Edition.Nonprofit => L["New donor"],
                Edition.ProfessionalServices => L["New client"],
                _ => L["New customer"],
            })),
        "/customers" or "/sales" => Group(edition is Edition.Nonprofit or Edition.ProfessionalServices ? AreaIcons.People : AreaIcons.Invoice, edition switch
            {
                Edition.Nonprofit => L["Donors"],
                Edition.ProfessionalServices => L["Clients"],
                _ => L["Sales"],
            },
            Editions.Menu(edition).Contains("/customers") ? null : ("/customers/center", edition switch
            {
                Edition.Nonprofit => L["Donors"],
                Edition.ProfessionalServices => L["Clients"],
                _ => L["Customers"],
            }),
            stock ? null : ("/items/center", L["Products and services"]),
            edition == Edition.Nonprofit ? ("/nonprofit/gifts/new", L["Record a new gift"]) : null,
            ("/sales/invoices/new", L["New invoice"]),
            ("/sales/payments/new", L["Receive a payment"]),
            ("/sales/receipts/new", L["New sales receipt"]),
            ("/sales/estimates/new", L["New estimate"]),
            edition == Edition.Wholesale ? ("/sales/orders/new", L["New sales order"]) : null,
            ("/sales/credit-memos/new", L["New credit memo"]),
            edition == Edition.ECommerce ? ("/sales/channels", L["Sales channels"]) : null,
            ("/sales", L["Sales overview"])),
        "/purchases" => Group(AreaIcons.Store, L["Purchases"],
            ("/vendors/center", L["Vendors"]),
            ("/purchases/bills/new", L["Enter a bill"]),
            ("/purchases/pay-bills", L["Pay your bills"]),
            ("/banking/write-checks", L["Write a check or expense"]),
            ("/purchases/vendor-credits/new", L["New vendor credit"]),
            stock ? ("/purchases/orders", L["Purchase orders and receiving"]) : null,
            ("/purchases", L["Purchases overview"])),
        "/inventory" => Group(AreaIcons.Box, L["Inventory"],
            ("/items/center", L["Products and services"]),
            ("/items/new", L["New product or service"]),
            ("/inventory", L["Stock levels"]),
            ("/inventory/scan", L["Scan"]),
            ("/inventory/receive", L["Receive by scanning"]),
            ("/inventory/picking", L["Pick by scanning"]),
            ("/inventory/scanning", L["Count and move by scanning"]),
            ("/inventory/adjustments/new", L["Adjust quantities"]),
            ("/inventory/builds/new", L["Build an assembly"]),
            ("/pricing", L["Pricing"])),
        "/banking" => Group(AreaIcons.Bank, L["Banking"],
            ("/banking", L["Accounts and registers"]),
            ("/banking/write-checks", L["Write a check or expense"]),
            ("/banking/deposits/new", L["Make a deposit"]),
            ("/banking/transfer", L["Transfer money"]),
            ("/banking/checks", L["Print your checks"]),
            ("/accounts/new?type=Bank", L["Add a bank or card account"])),
        "/payroll" when !payroll => Group(AreaIcons.People, L["Payroll"],
            ("/payroll", L["Set up payroll"])),
        "/payroll" => Group(AreaIcons.People, L["Payroll"],
            ("/payroll/runs/new", L["Run payroll"]),
            ("/payroll/employees", L["Employees"]),
            ("/payroll/paychecks", L["Paychecks"]),
            ("/payroll/time-off", L["Time off"]),
            ("/payroll/liabilities", L["Pay liabilities"]),
            ("/payroll/quarters", L["Quarterly returns"]),
            ("/payroll/reports", L["Payroll reports"]),
            ("/payroll", L["Payroll overview"])),
        "/time" when Editions.Menu(edition).Contains("/projects") => null,
        "/projects" or "/time" => Group(AreaIcons.Clipboard, L["Projects"],
            ("/time", L["Enter time"]),
            ("/mileage", L["Record mileage"]),
            ("/time/claims", L["Expense claims"]),
            ("/projects", L["Projects"])),
        "/nonprofit" => Group(AreaIcons.Gift, L["Nonprofit"],
            ("/nonprofit/gifts/new", L["Record a new gift"]),
            ("/nonprofit/gifts", L["Gifts"]),
            ("/nonprofit/pledges", L["Pledges"]),
            ("/nonprofit/thanks", L["Thank donors"]),
            ("/nonprofit", L["Donor restrictions"])),
        "/accounts" => Group(AreaIcons.Ledger, L["Accounting"],
            ("/accounts", L["Your chart of accounts"]),
            ("/journal/new", L["New journal entry"]),
            ("/journal", L["Journal"]),
            ("/assets", L["Fixed assets"]),
            ("/loans", L["Loans"]),
            ("/settings/close-books", L["Close the books"])),
        "/reports" => Group(AreaIcons.Chart, L["Reports"],
            ("/reports", L["Every report"]),
            ("/dashboard", L["Figures at a glance"]),
            ("/reports/profit-and-loss", L["Profit and loss report"]),
            ("/reports/balance-sheet", L["Balance sheet report"]),
            ("/reports/ar-aging", L["Who owes you (A/R aging)"]),
            ("/reports/ap-aging", L["What you owe (A/P aging)"]),
            ("/reports/sales-by-customer", L["Sales by customer"]),
            ("/reports/sales-by-item", L["Sales by product or service"]),
            stock ? ("/reports/inventory-stock", L["Inventory stock status"]) : null),
        _ => MenuGroup(href, edition),
    };

    /// <summary>The Settings drop-down at the end of the simple view's menu, where the full view has its Settings link.</summary>
    public PageGroup SettingsGroup() => Group(AreaIcons.Gear, L["Settings"],
        ("/settings", L["All settings"]),
        ("/settings/company", L["Company details"]),
        ("/settings/users", L["Users and invitations"]),
        ("/backup", L["Back up and restore"]));

    /// <summary>The centers: one page per kind of name with its documents beside it.</summary>
    public PageGroup Centers(Edition edition) => Group(AreaIcons.People, L["Centers"],
        ("/customers/center", edition switch
        {
            Edition.Nonprofit => L["Donor Center"],
            Edition.ProfessionalServices => L["Client Center"],
            _ => L["Customer Center"],
        }),
        ("/vendors/center", L["Vendor Center"]),
        ("/items/center", L["Item Center"]));

    /// <summary>
    /// What Home lists under Centers (2026-12-27), of those the person can open: the centers above, the menu's areas that
    /// have no center of that name and start from their own page (stock, banking, payroll…), then the communications
    /// center. Sales and purchases aren't repeated: the customers' and vendors' centers are the same work.
    /// </summary>
    public IReadOnlyList<PageLink> HomeCenters(System.Security.Claims.ClaimsPrincipal user, OpenBook.Application.Companies.ViewState view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return [.. Centers(view.Edition).Links.OfType<PageLink>()
            .Concat(Editions.Menu(view.Edition, view.Settlements, view.Dispatch, view.Payroll, view.Stock)
                .Where(href => href is not ("/" or "/customers" or "/sales" or "/purchases")).Select(href => new PageLink(href, AreaLabel(href, view.Edition)!)))
            .Append(new PageLink("/settings/communications", L["Communications center"]))
            .Where(page => user.CanReach(page.Href))];
    }

    /// <summary>Every group of pages for the edition: its menu's drop-downs, then the centers.</summary>
    public IReadOnlyList<PageGroup> Groups(Edition edition, bool settlements = false, bool dispatch = false, bool payroll = false) =>
        [.. Editions.Menu(edition, settlements, dispatch, payroll).Select(href => MenuGroup(href, edition)).OfType<PageGroup>(), Centers(edition)];

    /// <summary>
    /// A page's usual name: an area's name on the bar, else its name in the edition's drop-downs or the centers,
    /// else its name in any edition's drop-downs; null when the menus don't list it.
    /// </summary>
    public string? Label(string href, Edition edition)
    {
        var path = href.Split('?', '#')[0];
        if (AreaLabel(path, edition) is { } area)
            return area;
        if (_labels is null || _labelsFor != edition)
        {
            // Built once per request: the edition's names first, then any other edition's.
            _labelsFor = edition;
            _labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Enum.GetValues<Edition>().OrderBy(e => e == edition ? 0 : 1))
                foreach (var link in Groups(e, true, true, true).SelectMany(g => g.Links).OfType<PageLink>())
                    _labels.TryAdd(link.Href, link.Label);
        }

        return _labels.GetValueOrDefault(path);
    }

    private Dictionary<string, string>? _labels;
    private Edition _labelsFor;

    /// <summary>Paths that are never pinned: signing in and out, setup, the account pages, the portal and the plumbing.</summary>
    private static readonly string[] NotPinned =
        ["/login", "/logout", "/setup", "/invite", "/portal", "/pay", "/error", "/not-found", "/account", "/api", "/_blazor", "/access-denied", "/erase"];

    /// <summary>
    /// Whether the page at this path can go on a person's top bar from its Pin this page button: a page of the app
    /// whose path names no record (records are for later), and not one of the pages above or the fixed entries.
    /// </summary>
    public static bool CanPin(string? href)
    {
        var path = (href ?? string.Empty).Split('?', '#')[0];
        if (path.Length < 2 || path[0] != '/' || path[1] == '/' || path.Contains('\\'))
            return false;
        if (OpenBook.Domain.Companies.TopBar.Fixed.Contains(path.TrimEnd('/'), StringComparer.OrdinalIgnoreCase))
            return false;
        if (NotPinned.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)))
            return false;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return !segments.Any(s => Guid.TryParse(s, out _) || s.All(char.IsAsciiDigit) || s.Contains('.'));
    }

    /// <summary>A name for a page the menus don't list, from its path ("/reports/unbilled-work" is "Unbilled work").</summary>
    public static string Humanize(string href)
    {
        var path = href.Split('?', '#')[0].TrimEnd('/');
        var last = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Page";
        var words = Uri.UnescapeDataString(last).Replace('-', ' ').Replace('_', ' ').Trim();
        if (words.Length == 0)
            return "Page";
        var name = char.ToUpperInvariant(words[0]) + words[1..];
        return name.Length <= OpenBook.Domain.Companies.TopBar.MaxNameLength ? name : name[..OpenBook.Domain.Companies.TopBar.MaxNameLength];
    }

    private static PageGroup Group(string icon, string title, params (string Href, string Label)?[] links) =>
        new(icon, title, [.. links.Select(l => l is { } link ? new PageLink(link.Href, link.Label) : null)]);
}
