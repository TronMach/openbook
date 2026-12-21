using OpenBook.Domain.Companies;

namespace OpenBook.Web.Components;

/// <summary>What an edition calls customers: donors (nonprofit), clients (professional services), customers otherwise.</summary>
public sealed record EditionTerms(string Customer, string Customers)
{
    /// <summary>"customer" in the middle of a sentence.</summary>
    public string LowerCustomer => Customer.ToLowerInvariant();

    public string LowerCustomers => Customers.ToLowerInvariant();

    public static EditionTerms Default { get; } = new("Customer", "Customers");
}

/// <summary>A shortcut on the home page: where it goes and what it says (English; translated where it's shown).</summary>
public sealed record EditionShortcut(string Href, string Label, string Hint);

/// <summary>
/// What each edition changes on screen. Only order and emphasis: a page left out of an edition's menu still works and
/// is linked from elsewhere (Settings lists every area), so switching editions never hides data.
/// </summary>
public static class Editions
{
    public static EditionTerms Terms(Edition edition) => edition switch
    {
        Edition.Nonprofit => new("Donor", "Donors"),
        Edition.ProfessionalServices => new("Client", "Clients"),
        _ => new("Customer", "Customers"),
    };

    /// <summary>The company's terms, for pages that name customers.</summary>
    public static async Task<EditionTerms> TermsAsync(OpenBook.Application.Companies.ICompanyStore companies) =>
        Terms((await companies.GetCompanyAsync(default))?.Edition ?? Edition.General);

    public static string Label(Edition edition) => edition switch
    {
        Edition.ProfessionalServices => "Professional services",
        Edition.ECommerce => "E-commerce",
        Edition.Nonprofit => "Nonprofit",
        Edition.Trucking => "Trucking",
        Edition.Wholesale => "Wholesale",
        _ => "General",
    };

    public static string Description(Edition edition) => edition switch
    {
        Edition.ProfessionalServices => "Consultants, agencies, accountants and other firms that bill for their time: projects, time and rates lead.",
        Edition.ECommerce => "Online shops and marketplace sellers: sales, stock and purchasing lead.",
        Edition.Nonprofit => "Charities and other nonprofits: gifts, donors, restrictions and the nonprofit statements lead.",
        Edition.Trucking => "Owner-operators paid by a carrier: settlements, loads and costs per mile lead.",
        Edition.Wholesale => "Distributors selling stock on account to other businesses: sales orders, stock and purchasing lead.",
        _ => "Every area in the menu, in the usual order.",
    };

    /// <summary>
    /// The main menu's areas, in order (paths; the layout knows each one's label). The simple view draws the same areas
    /// in the same order with a shorter drop-down each (first-look review, 2026-12-21: switching views adds or removes
    /// entries, never renames or moves an area). Payroll is always listed (its page offers to turn it on); Inventory
    /// only while the company keeps stock; Accounting (the chart of accounts, journal, assets and loans) comes last.
    /// </summary>
    /// <param name="settlements">Whether the company is paid by carrier settlements, which any edition's menu then has.</param>
    /// <param name="dispatch">Whether the company pays owner-operators and dispatches loads, which any edition's menu then has.</param>
    /// <param name="payroll">Whether payroll is turned on. Payroll is listed either way since 2026-12-21; kept for callers.</param>
    /// <param name="stock">Whether the company keeps stock (<see cref="Company.KeepsStock"/>); without it there's no Inventory area.</param>
    public static IReadOnlyList<string> Menu(Edition edition, bool settlements = false, bool dispatch = false, bool payroll = false, bool stock = true)
    {
        _ = payroll;
        var menu = Usual(edition);
        if (!stock)
            menu = [.. menu.Where(href => href != "/inventory")];
        if (settlements)
        {
            // First after Home in the trucking edition, where settlements are the sales; after Sales elsewhere.
            var after = edition == Edition.Trucking ? "/" : "/sales";
            menu = [.. menu.SelectMany(href => href == after ? [href, "/settlements"] : (IEnumerable<string>)[href])];
        }

        // A carrier's loads come before its sales: they're what's invoiced.
        return dispatch ? [.. menu.SelectMany(href => href == "/sales" ? ["/dispatch", href] : (IEnumerable<string>)[href])] : menu;
    }

    // Journal and Dashboard aren't areas of their own any more (2026-12-21): the journal is under Accounting, the
    // dashboard under Reports and on Home.
    private static IReadOnlyList<string> Usual(Edition edition) => edition switch
    {
        Edition.ProfessionalServices => ["/", "/projects", "/time", "/customers", "/sales", "/purchases", "/banking", "/payroll", "/reports", "/accounts"],
        Edition.ECommerce => ["/", "/sales", "/inventory", "/purchases", "/banking", "/payroll", "/reports", "/accounts"],
        Edition.Trucking => ["/", "/banking", "/purchases", "/sales", "/payroll", "/reports", "/accounts"],
        Edition.Wholesale => ["/", "/sales", "/inventory", "/purchases", "/banking", "/payroll", "/reports", "/accounts"],
        Edition.Nonprofit => ["/", "/nonprofit", "/customers", "/sales", "/purchases", "/banking", "/payroll", "/reports", "/accounts"],
        _ => ["/", "/sales", "/purchases", "/inventory", "/banking", "/payroll", "/projects", "/reports", "/accounts"],
    };

    /// <summary>Report groups listed before the rest on the reports page.</summary>
    public static IReadOnlyList<string> ReportGroupsFirst(Edition edition) => edition switch
    {
        Edition.ProfessionalServices => ["Projects and time", "Sales and customers"],
        Edition.ECommerce => ["Sales and customers", "Inventory", "Taxes"],
        Edition.Nonprofit => ["Nonprofit", "Financial statements"],
        Edition.Trucking => ["Trucking", "Financial statements"],
        Edition.Wholesale => ["Inventory", "Sales and customers", "Sales", "Expenses and vendors"],
        _ => [],
    };

    public static IReadOnlyList<EditionShortcut> Shortcuts(Edition edition) => edition switch
    {
        Edition.ProfessionalServices =>
        [
            new("/time", "Track time", "Start a timer or enter hours"),
            new("/reports/unbilled-work", "Unbilled work", "Time, mileage and expenses waiting to be invoiced"),
            new("/sales/invoices/new", "New invoice", "Bill a client, with their unbilled work ticked in"),
            new("/reports/utilization", "Utilization", "Billable hours against each person's available hours"),
            new("/time/rates", "Rate card", "Hourly rates by client, person, role or service"),
            new("/projects", "Projects", "Budgets, profitability and what's unbilled per project"),
        ],
        Edition.ECommerce =>
        [
            new("/sales/channels", "Sales channels", "Payouts from Shopify, Stripe, Amazon, Etsy, eBay and PayPal"),
            new("/sales", "Sales", "Invoices, sales receipts and payments"),
            new("/reports/inventory-stock", "Stock status", "What's on hand and what needs reordering"),
            new("/reports/sales-by-item", "Sales by item", "What sells, and for how much"),
            new("/reports/sales-tax", "Sales tax", "What you've charged and owe, by agency"),
        ],
        Edition.Nonprofit =>
        [
            new("/nonprofit", "Donor restrictions", "What each purpose holds, and releasing what's been spent"),
            new("/reports/statement-of-activities", "Statement of activities", "Revenue, support and expenses, without and with donor restrictions"),
            new("/reports/statement-of-financial-position", "Statement of financial position", "Assets, liabilities and net assets"),
            new("/reports/functional-expenses", "Functional expenses", "Expenses by program, management and general, and fundraising"),
            new("/nonprofit/gifts/new", "Record a gift", "Money or in kind, for a purpose or a pledge"),
            new("/nonprofit/thanks", "Thank donors", "Acknowledgment letters and year-end giving statements"),
            new("/reports/lapsed-donors", "Lapsed donors", "Who gave last year but not yet this year"),
            new("/nonprofit/grants", "Grants", "Awards, budgets, spending and what funders still owe"),
            new("/reports/form-990-expenses", "Form 990 Part IX", "Expenses by 990 line and function"),
        ],
        Edition.Trucking =>
        [
            new("/settlements", "Settlements", "Each week's statement from the carrier, and what's waiting to be posted"),
            new("/settlements/new", "Enter a settlement", "Type or paste a statement's lines"),
            new("/settlements/receipts/new", "Enter a receipt", "Fuel, scales and repairs you paid for yourself, with the gallons and the state"),
            new("/banking", "Banking", "Registers, deposits to match and reconciling"),
            new("/reports/operating-statement", "Operating statement", "What the truck earned and cost, per mile"),
            new("/reports/settlement-loads", "Loads", "Each load's miles, pay and own charges"),
        ],
        Edition.Wholesale =>
        [
            new("/sales/orders", "Sales orders", "Orders waiting to be invoiced, and what each still needs"),
            new("/sales/orders/new", "New sales order", "Take an order, warned when its stock is already held for others"),
            new("/reports/inventory-stock", "Stock status", "On hand, on sales orders, available and what to reorder"),
            new("/purchases/reorder", "Reorder stock", "Purchase orders for what's running low, by vendor"),
            new("/purchases/orders", "Purchase orders", "What's on order from vendors, and receiving it"),
            new("/reports/open-sales-orders", "Open sales orders", "Every order not fully invoiced, by customer"),
            new("/sales/returns", "Returns", "Goods customers are sending back, and the credit when they arrive"),
            new("/pricing", "Pricing", "Price levels, quantity breaks and price rules"),
        ],
        _ => [],
    };
}
