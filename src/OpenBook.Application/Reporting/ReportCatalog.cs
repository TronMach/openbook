using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Pricing;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Ledger;

namespace OpenBook.Application.Reporting;

/// <summary>The settings a report's filter offers, which are also the query string parameters it reads.</summary>
[Flags]
public enum ReportInputs
{
    None = 0,

    /// <summary>preset, from, to.</summary>
    Period = 1,

    /// <summary>asOf.</summary>
    AsOf = 2,

    /// <summary>basis.</summary>
    Basis = 4,

    /// <summary>compare: a <see cref="Comparison"/>.</summary>
    Compare = 8,

    /// <summary>accountId.</summary>
    Account = 16,

    /// <summary>year (calendar).</summary>
    Year = 32,

    /// <summary>threshold (1099).</summary>
    Threshold = 64,

    /// <summary>budgetId, fromMonth, toMonth.</summary>
    Budget = 128,

    /// <summary>detail: true for one row per document.</summary>
    Detail = 256,

    /// <summary>customerId or levelId: whose prices; differ: only items whose price isn't the list price; compare=base: against a based list's base.</summary>
    PriceFor = 512,

    /// <summary>classId, locationId, tagId: only those lines ("none" for lines without a class or location).</summary>
    Segments = 1024,

    /// <summary>warehouseId: only stock in that warehouse (blank for all).</summary>
    Warehouse = 2048,

    /// <summary>grantId: which grant.</summary>
    Grant = 4096,

    /// <summary>responsibleId: only clients and projects that person is responsible for (blank for all).</summary>
    Responsible = 8192,

    /// <summary>workerId: only that person's time (blank for everyone).</summary>
    Person = 16384,

    /// <summary>groupBy (customer, person, service or week) and billable (blank, "true" or "false") for time (C325).</summary>
    TimeGrouping = 32768,
}

public sealed record ReportDefinition(
    string Key,
    string Title,
    string Description,
    string Group,
    ReportInputs Inputs,
    DatePreset DefaultPreset = DatePreset.ThisFiscalYearToDate,
    IReadOnlyList<Comparison>? Comparisons = null)
{
    public string Path => $"/reports/{Key}";
}

/// <summary>A report's settings read from a query string, with the same defaults as its page.</summary>
public sealed class ReportParameters
{
    private readonly Dictionary<string, string> _values;

    public ReportParameters(IEnumerable<KeyValuePair<string, string?>> values) =>
        _values = values.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Value!.Trim(), StringComparer.OrdinalIgnoreCase);

    public static ReportParameters Parse(string? query) => new(
        (query ?? string.Empty).TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            var key = Uri.UnescapeDataString((at < 0 ? pair : pair[..at]).Replace('+', ' '));
            var value = at < 0 ? string.Empty : Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' '));
            return new KeyValuePair<string, string?>(key, value);
        }));

    public string? Get(string name) => _values.GetValueOrDefault(name);

    /// <summary>A date, held inside what reports can step back and forward from (9999-12-31 can mean "everything").</summary>
    public DateOnly? GetDate(string name) =>
        DateOnly.TryParseExact(Get(name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateRanges.Within(d) : null;

    public Guid? GetId(string name) => System.Guid.TryParse(Get(name), out var g) ? g : null;

    public int? GetNumber(string name) => int.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    /// <summary>A year a report can work with; anything else is refused.</summary>
    public int? GetYear(string name) => GetNumber(name) is { } year
        ? year is >= DateRanges.FirstYear and <= DateRanges.LastYear ? year : throw new DomainException("report.year_range", $"Choose a year from {DateRanges.FirstYear} to {DateRanges.LastYear}.")
        : null;

    public decimal? GetAmount(string name) => decimal.TryParse(Get(name), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    public bool GetFlag(string name) => bool.TryParse(Get(name), out var b) && b;

    public T? GetEnum<T>(string name) where T : struct, Enum => System.Enum.TryParse<T>(Get(name), ignoreCase: true, out var v) && System.Enum.IsDefined(v) ? v : null;

    public (DatePreset Preset, DateRange Range) Period(Company company, DatePreset defaultPreset, DateOnly today)
    {
        var preset = GetEnum<DatePreset>("preset") ?? defaultPreset;
        return (preset, DateRanges.For(preset, today, company.FiscalYearStartMonth, GetDate("from"), GetDate("to")));
    }

    public ReportBasis Basis(Company company) => GetEnum<ReportBasis>("basis") ?? company.DefaultReportBasis;

    /// <summary>classId, locationId and tagId; "none" for a class or location means lines without one.</summary>
    public SegmentFilter Segments()
    {
        Guid? Segment(string name) => string.Equals(Get(name), "none", StringComparison.OrdinalIgnoreCase) ? Guid.Empty : GetId(name);
        return new SegmentFilter(Segment("classId"), Segment("locationId"), GetId("tagId"));
    }
}

/// <summary>
/// Every report that can be shown as a table, exported and saved, by key. Report pages and the export
/// endpoint both run reports through here, so a download always matches the screen.
/// </summary>
public sealed class ReportCatalog(IServiceProvider services, ICompanyStore companies, Plugins.PluginRegistry plugins)
{
    private static readonly Comparison[] PeriodComparisons =
        [Comparison.None, Comparison.PreviousPeriod, Comparison.PreviousYear, Comparison.Months, Comparison.Quarters];

    /// <summary>The reports OpenBook itself has; add-ins add more (<see cref="All"/>).</summary>
    public static readonly IReadOnlyList<ReportDefinition> BuiltIn =
    [
        new("profit-and-loss", "Profit and loss", "Income and expenses over a period and the net income they leave. Compare periods, months or quarters.",
            "Financial statements", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Compare | ReportInputs.Segments, Comparisons: PeriodComparisons),
        new("profit-and-loss-by-class", "Profit and loss by class", "Income and expenses with a column for each class, lines without one, and the total.",
            "Financial statements", ReportInputs.Period | ReportInputs.Basis),
        new("profit-and-loss-by-location", "Profit and loss by location", "Income and expenses with a column for each location (or department), and the total.",
            "Financial statements", ReportInputs.Period | ReportInputs.Basis),
        new("balance-sheet", "Balance sheet", "What the business owns and owes on a date, and the owner's equity. Compare with a month or year earlier.",
            "Financial statements", ReportInputs.AsOf | ReportInputs.Basis | ReportInputs.Compare,
            Comparisons: [Comparison.None, Comparison.PreviousPeriod, Comparison.PreviousYear]),
        new("cash-flow", "Statement of cash flows", "Where cash came from and went: operating, investing and financing activities.",
            "Financial statements", ReportInputs.Period | ReportInputs.Basis),
        new("builder", "Custom transaction report", "Build your own: choose the columns, filter by account, type, name, memo or amount, and group the lines.",
            "Custom", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Segments, DatePreset.ThisMonth),
        new("kpis", "Key performance indicators", "Cash, receivables, payables, margins, ratios and net income by month, as of a date.",
            "Financial statements", ReportInputs.AsOf),
        new("cash-forecast", "Cash-flow forecast", "Cash in the bank week by week: open invoices and bills on their due dates, loan payments and a scenario.",
            "Financial statements", ReportInputs.None),
        new("trial-balance-worksheet", "Trial balance worksheet", "Balances before adjusting entries, the adjustments, and after: the accountant's worksheet.",
            "Accountant", ReportInputs.AsOf | ReportInputs.Basis),
        new("adjusting-entries", "Adjusting journal entries", "The journal entries marked as adjusting entries, with their lines.",
            "Accountant", ReportInputs.Period, DatePreset.ThisFiscalYearToDate),
        new("account-list", "Account list", "Every account with its number, type, description, tax line and balance. Detail adds inactive accounts.",
            "Accountant", ReportInputs.AsOf | ReportInputs.Detail),
        new("trial-balance", "Trial balance", "Every account's debit or credit balance on a date. Debits always equal credits.",
            "Accountant", ReportInputs.AsOf | ReportInputs.Basis),
        new("general-ledger", "General ledger", "Every transaction in each account, with opening and running balances.",
            "Accountant", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Account | ReportInputs.Segments, DatePreset.ThisMonth),
        new("journal", "Journal", "Each journal entry in a period with all its debits and credits.",
            "Accountant", ReportInputs.Period, DatePreset.ThisMonth),
        new("sales-by-customer", "Sales by customer", "Income from each customer over a period. Ties to the profit and loss.",
            "Sales and customers", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Segments),
        new("price-list", "Price list", "Each product and service's list price and what a customer or price level pays, with quantity breaks.",
            "Sales and customers", ReportInputs.AsOf | ReportInputs.PriceFor),
        new("discounts-given", "Discounts given", "What price levels, quantity breaks, rules and manual prices took off list prices, by what set the price.",
            "Sales and customers", ReportInputs.Period | ReportInputs.Detail),
        new("sales-by-item", "Sales by product or service", "Quantity sold, amount and average price of each product and service.",
            "Sales and customers", ReportInputs.Period),
        new("sales-by-category", "Sales by category", "Sales of products and services added up by their category.",
            "Sales and customers", ReportInputs.Period),
        new("sales-by-style", "Sales by style", "Sales of products added up with their variants (sizes, colours).",
            "Sales and customers", ReportInputs.Period),
        new("sales-commissions", "Sales commissions", "What each sales rep earned in a period: the documents, the amount counted, the rate and the commission.",
            "Sales and customers", ReportInputs.Period | ReportInputs.Person, DatePreset.ThisMonth),
        new("gift-card-balances", "Gift card balances", "Each gift card's sales, redemptions and what's left on it.",
            "Sales and customers", ReportInputs.AsOf | ReportInputs.Detail),
        new("open-invoices", "Open invoices", "Every unpaid invoice on a date, by customer, with what's still owed.",
            "Sales and customers", ReportInputs.AsOf),
        new("customer-balances", "Customer balance summary", "What each customer owes on a date, and how much of it is past due.",
            "Sales and customers", ReportInputs.AsOf | ReportInputs.Responsible),
        new("retainer-balances", "Retainer balances", "Retainers each customer has paid ahead and not yet used or refunded, on a date.",
            "Sales and customers", ReportInputs.AsOf),
        new("customer-contacts", "Customer contact list", "Each customer's company, email, phone, addresses, terms and balance. Detail adds inactive customers.",
            "Sales and customers", ReportInputs.Detail),
        new("open-sales-orders", "Open sales orders", "Sales orders not fully invoiced, by customer, with what's still to invoice.",
            "Sales and customers", ReportInputs.None),
        new("backorders", "Backorders", "Sales order lines stock doesn't cover yet, oldest order first, with what's in stock for each and how long it has waited.",
            "Sales and customers", ReportInputs.None),
        new("estimates-by-customer", "Estimates by customer", "Estimates dated in a period, by customer, with their status: pending, accepted, declined or invoiced.",
            "Sales and customers", ReportInputs.Period),
        new("deposit-detail", "Deposit detail", "Each bank deposit with the payments and receipts in it, the way the bank shows one total.",
            "Sales and customers", ReportInputs.Period, DatePreset.ThisMonth),
        new("product-list", "Product and service list", "Every product and service with its type, prices, accounts, preferred vendor and stock. Detail adds inactive items.",
            "Sales and customers", ReportInputs.Detail),
        new("ar-aging", "Who owes you (A/R aging)", "What each customer owes, by how long past due. Summary or invoice by invoice.",
            "Sales and customers", ReportInputs.AsOf | ReportInputs.Detail),
        new("expenses-by-vendor", "Expenses by vendor", "What you spent with each vendor over a period. Ties to the profit and loss.",
            "Expenses and vendors", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Segments),
        new("unpaid-bills", "Unpaid bills", "Every unpaid bill on a date, by vendor, with what's still owed.",
            "Expenses and vendors", ReportInputs.AsOf),
        new("vendor-balances", "Vendor balance summary", "What you owe each vendor on a date, and how much of it is past due.",
            "Expenses and vendors", ReportInputs.AsOf),
        new("vendor-contacts", "Vendor contact list", "Each vendor's company, email, phone, address, your account number and terms. Detail adds inactive vendors.",
            "Expenses and vendors", ReportInputs.Detail),
        new("received-not-billed", "Received not billed", "Goods received on purchase orders and not billed yet, by vendor and order, beside the Received Not Billed account.",
            "Expenses and vendors", ReportInputs.AsOf),
        new("open-purchase-orders", "Open purchase orders", "Purchase orders not fully billed, by vendor, with units still to receive and what's still to bill.",
            "Expenses and vendors", ReportInputs.None),
        new("purchases-by-item", "Purchases by product", "Inventory bought in a period: quantity, amount and average cost per item. Detail lists each bill.",
            "Inventory", ReportInputs.Period | ReportInputs.Detail),
        new("ap-aging", "What you owe (A/P aging)", "What you owe each vendor, by how long past due. Summary or bill by bill.",
            "Expenses and vendors", ReportInputs.AsOf | ReportInputs.Detail),
        new("inventory-valuation", "Inventory valuation", "Quantity on hand and FIFO cost of each inventory item on a date. Summary or layer by layer.",
            "Inventory", ReportInputs.AsOf | ReportInputs.Detail | ReportInputs.Warehouse),
        new("inventory-aging", "Inventory aging", "Stock on hand by how long ago it came in, and when each item last sold: dead and slow stock first.",
            "Inventory", ReportInputs.AsOf),
        new("inventory-stock", "Inventory stock status", "What's on hand against each item's reorder point, with what to reorder first.",
            "Inventory", ReportInputs.Warehouse),
        new("physical-inventory-worksheet", "Physical inventory worksheet", "A count sheet: each item's quantity on hand in a warehouse, with blank columns for what's counted.",
            "Inventory", ReportInputs.Warehouse),
        new("1099", "1099 summary", "What you paid each 1099 vendor in a year, and who needs a form.",
            "Taxes", ReportInputs.Year | ReportInputs.Threshold),
        new("1099-detail", "1099 detail", "Each payment behind the 1099 summary, by vendor.",
            "Taxes", ReportInputs.Year),
        new("backup-withholding", "Backup withholding", "Federal tax held back from vendors in a year and paid over to the IRS, by month, for Form 945.",
            "Taxes", ReportInputs.Year),
        new("sales-tax", "Sales tax liability", "Taxable, non-taxable and exempt sales and the tax charged, by agency and rate, with use tax and what you owe.",
            "Taxes", ReportInputs.Period | ReportInputs.Basis, DatePreset.LastQuarter),
        new("estimated-tax", "Estimated tax worksheet", "The year's four estimated tax periods: net profit in each, a set-aside at a percentage, and what was paid.",
            "Taxes", ReportInputs.Year),
        new("sales-by-state", "Sales by state", "All sales by the state they went to, against the economic nexus thresholds you keep, with whether a tax agency is set up there.",
            "Taxes", ReportInputs.Period, DatePreset.ThisFiscalYearToDate),
        new("tax-summary", "Tax summary", "Income and expenses totalled by the lines of your income tax return.",
            "Taxes", ReportInputs.Period | ReportInputs.Basis, DatePreset.LastFiscalYear),
        new("tax-balance-sheet", "Tax balance sheet (Schedule L or Form 990 Part X)", "The return's balance sheet from the books at the start and end of the tax year, by its lines.",
            "Taxes", ReportInputs.Period, DatePreset.LastFiscalYear),
        new("k1-worksheet", "Schedule K-1 worksheet", "Each partner's or shareholder's share of the year's ordinary income and Schedule K items, by their profit share.",
            "Taxes", ReportInputs.Period, DatePreset.LastFiscalYear),
        new("project-profitability", "Project profitability", "Each project's income, costs (expenses, labor, mileage) and profit, with its cost budget and what's not billed yet.",
            "Projects and time", ReportInputs.Period | ReportInputs.Responsible),
        new("time-by-customer", "Time by customer", "Hours worked for each customer and project, by whom, and whether they're billed.",
            "Projects and time", ReportInputs.Period | ReportInputs.Person | ReportInputs.Responsible | ReportInputs.TimeGrouping, DatePreset.ThisMonth),
        new("mileage-log", "Mileage log", "Business trips in a year with miles driven and their value at the standard mileage rate.",
            "Projects and time", ReportInputs.Year),
        new("channel-sales", "Sales by channel", "What each online channel's posted payouts came to: sales, shipping, refunds, fees and sales tax.",
            "Sales and customers", ReportInputs.Period, DatePreset.ThisMonth),
        new("channel-sales-tax", "Sales tax by state (online orders)", "Sales, shipping and tax charged on channel orders by ship-to state: what you collected apart from what marketplaces collected.",
            "Taxes", ReportInputs.Period, DatePreset.LastQuarter),
        new("unbilled-work", "Unbilled work", "Billable time, mileage and expenses not invoiced yet, by client and project, with the oldest work waiting.",
            "Projects and time", ReportInputs.AsOf | ReportInputs.Detail | ReportInputs.Responsible),
        new("unbilled-aging", "Unbilled work by age", "Billable work not invoiced yet, per client, by how long ago it was done: 0-30, 31-60, 61-90 and over 90 days.",
            "Projects and time", ReportInputs.AsOf | ReportInputs.Responsible),
        new("utilization", "Utilization", "Each person's billable and other hours, against the hours they're available, with what the billable time is worth.",
            "Projects and time", ReportInputs.Period, DatePreset.LastMonth),
        new("fixed-assets", "Fixed asset register", "Each fixed asset's cost, accumulated depreciation and book value on a date.",
            "Fixed assets and loans", ReportInputs.AsOf),
        new("depreciation-schedule", "Depreciation schedule", "Each asset's scheduled depreciation for a year, by quarter.",
            "Fixed assets and loans", ReportInputs.Year),
        new("loans", "Loans", "Every loan's rate, payment, next payment, interest paid and balance.",
            "Fixed assets and loans", ReportInputs.AsOf),
        new("statement-of-activities", "Statement of activities", "Revenue, support and expenses over a period, without and with donor restrictions, and the net assets they leave.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Compare | ReportInputs.Segments, Comparisons: [Comparison.None, Comparison.PreviousPeriod, Comparison.PreviousYear]),
        new("statement-of-financial-position", "Statement of financial position", "Assets, liabilities and net assets (without and with donor restrictions) on a date.",
            "Nonprofit", ReportInputs.AsOf | ReportInputs.Basis | ReportInputs.Compare, Comparisons: [Comparison.None, Comparison.PreviousPeriod, Comparison.PreviousYear]),
        new("functional-expenses", "Statement of functional expenses", "Expenses by kind and by function: each program, management and general, and fundraising.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Compare, Comparisons: [Comparison.None, Comparison.PreviousPeriod, Comparison.PreviousYear]),
        new("restricted-net-assets", "Restricted net assets by purpose", "What each purpose holds with donor restrictions, what's been spent on it and what's ready to release.",
            "Nonprofit", ReportInputs.AsOf),
        new("giving-by-donor", "Giving by donor", "Each donor's gifts in a period: how many, the total, the largest and the latest.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Detail),
        new("giving-by-household", "Giving by household", "Gifts in a period with a household's members added up together, and soft credits apart.",
            "Nonprofit", ReportInputs.Period),
        new("soft-credits", "Soft credits", "Who was credited with gifts others paid for in a period: the gift, how much and why.",
            "Nonprofit", ReportInputs.Period),
        new("giving-by-campaign", "Giving by campaign", "Gifts in a period by the campaign or appeal they answered: gifts, donors, total and average.",
            "Nonprofit", ReportInputs.Period),
        new("lapsed-donors", "Lapsed donors", "Donors who gave last fiscal year (or earlier) but not yet this one, with their latest gift and lifetime giving.",
            "Nonprofit", ReportInputs.Year),
        new("net-asset-rollforward", "Net asset roll-forward", "Net assets without and with donor restrictions from the start of a period to its end: activities and releases.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Basis),
        new("endowment-rollforward", "Endowment roll-forward", "The endowment funds' net assets from the start of a period to its end: contributions, investment return, spending and other changes, without and with donor restrictions.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Basis),
        new("in-kind-gifts", "In-kind gifts", "Goods and services given in a period, with what they were and their recorded value.",
            "Nonprofit", ReportInputs.Period),
        new("schedule-b-contributors", "Schedule B contributors", "Donors whose gifts in the year came to $5,000 or more, for Form 990 Schedule B.",
            "Nonprofit", ReportInputs.Year),
        new("open-pledges", "Open pledges", "Pledges not fully paid on a date: promised, paid and still to come.",
            "Nonprofit", ReportInputs.AsOf),
        new("grants", "Grants", "Every grant: awarded, earned as income, paid by the funder, spent and what's left to spend.",
            "Nonprofit", ReportInputs.AsOf),
        new("form-990-expenses", "Form 990 Part IX expenses", "Expenses by Form 990 line, split into program services, management and general, and fundraising.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Basis, DatePreset.LastFiscalYear),
        new("realization", "Realization", "What billed time came to against what it was worth when worked, by client.",
            "Projects and time", ReportInputs.Period),
        new("time-write-downs", "Time written up or down", "Each write-up, write-down and write-off, with its reason.",
            "Projects and time", ReportInputs.Period),
        new("budget-by-class", "Budget by program", "Each class with a budget side by side: year to date against budget, then the total, the year's budget and what's left. For board reports.",
            "Budgets", ReportInputs.AsOf | ReportInputs.Basis),
        new("grant-budget-vs-actual", "Grant budget vs. actual", "One grant, or every grant of the period, for funders and the board: budget, this period, to date and what's left, by budget line.",
            "Nonprofit", ReportInputs.Period | ReportInputs.Grant),
        new("sefa", "Schedule of expenditures of federal awards", "Each federal award's expenditures in the period by federal agency, with its Assistance Listing number and pass-through entity: the starting point for the single audit's SEFA.",
            "Nonprofit", ReportInputs.Period, DatePreset.LastFiscalYear),
        new("inventory-rollforward", "Inventory roll-forward", "Stock at the start, what came in and went out, and stock at the end: the figures for cost of goods sold on a tax return.",
            "Inventory", ReportInputs.Period, DatePreset.LastFiscalYear),
        new("profit-by-product", "Profit by product", "Sales, cost and margin of each product and service, channel orders and drop-shipped lines included.",
            "Sales", ReportInputs.Period),
        new("margin-by-customer", "Margin by customer", "Sales, cost and gross margin of what each customer bought, drop-shipped lines included.",
            "Sales", ReportInputs.Period),
        new("margin-by-rep", "Margin by sales rep", "Sales, cost and gross margin of each sales rep's invoices, receipts and credit memos.",
            "Sales", ReportInputs.Period),
        new("fill-rate", "Fill rate", "How completely sales orders shipped the first time, by customer: units on the first shipment and orders shipped complete.",
            "Sales", ReportInputs.Period),
        new("stock-turnover", "Stock turnover", "Each product's cost of sales over its average stock value, and how many days its stock lasts at that rate.",
            "Inventory", ReportInputs.Period),
        new("operating-statement", "Operating statement", "Income and expenses for a period, the year to date and all dates, each per mile: what a truck earned and cost.",
            "Trucking", ReportInputs.Period | ReportInputs.Basis | ReportInputs.Segments),
        new("settlement-loads", "Loads", "Each load's miles, pay and own charges from carrier settlements, per mile.",
            "Trucking", ReportInputs.Period),
        new("settlement-codes", "Settlement codes", "What each code on carrier settlements came to in a period, and the account it went to.",
            "Trucking", ReportInputs.Period, DatePreset.ThisFiscalYearToDate),
        new("settlement-balances", "Reserves and advances", "The carrier's reserves and advances: what went in and out, and what the statement says.",
            "Trucking", ReportInputs.Period),
        new("truck-fixed-costs", "Fixed costs by truck", "What each truck costs a week, a month and a mile before it hauls a load: recurring expenses and bills, loans, depreciation and regular settlement deductions.",
            "Trucking", ReportInputs.AsOf),
        new("budget-vs-actual", "Budget vs. actual", "Actual income and expenses beside a budget, with what's over or under.",
            "Budgets", ReportInputs.Budget | ReportInputs.Basis),
    ];

    public static ReportDefinition? FindBuiltIn(string? key) => BuiltIn.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every report: the built-in ones, then the add-ins'.</summary>
    public IReadOnlyList<ReportDefinition> All => [.. BuiltIn, .. plugins.Reports.Select(r => r.Definition)];

    public ReportDefinition? Find(string? key) => FindBuiltIn(key) ?? plugins.Report(key)?.Definition;

    public async Task<ReportTable> RunAsync(string key, ReportParameters p, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(p);
        var definition = Find(key) ?? throw new DomainException("report.unknown", "Unknown report.");
        if (services.GetService<Sales.ICustomerFilter>() is { CustomersLimited: true } && !CustomerScopedReports.Keys.Contains(definition.Key))
            throw new DomainException(CustomerScopedReports.RefusedCode, CustomerScopedReports.RefusedMessage);
        var access = services.GetService<CustomerAccess>();
        var hideCost = access is not null && await access.HideCostAsync(ct);
        if (hideCost && CostHiddenReports.RefusedKeys.Contains(definition.Key))
            throw new DomainException(CostHiddenReports.RefusedCode, CostHiddenReports.RefusedMessage);
        var hideListPrice = access is not null && await access.HideListPriceAsync(ct);
        if (hideListPrice && ListPriceHiddenReports.RefusedKeys.Contains(definition.Key))
            throw new DomainException(ListPriceHiddenReports.RefusedCode, ListPriceHiddenReports.RefusedMessage);
        var table = await RunDefinitionAsync(definition, p, ct);
        if (hideCost)
            table = CostHiddenReports.Strip(table);
        return hideListPrice ? ListPriceHiddenReports.Strip(definition.Key, table) : table;
    }

    private async Task<ReportTable> RunDefinitionAsync(ReportDefinition definition, ReportParameters p, CancellationToken ct)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var today = CompanyTime.Today;
        var (_, range) = p.Period(company, definition.DefaultPreset, today);
        var from = range.From ?? DateRanges.Beginning;
        var asOf = p.GetDate("asOf") ?? today;
        var basis = p.Basis(company);
        var segments = definition.Inputs.HasFlag(ReportInputs.Segments) ? p.Segments() : null;
        T Get<T>() where T : notnull => services.GetRequiredService<T>();

        return definition.Key switch
        {
            "profit-and-loss" => await Get<StatementReports>().ProfitAndLossAsync(from, range.To, basis, Compare(p, definition), segments, ct),
            "profit-and-loss-by-class" => await Get<StatementReports>().ProfitAndLossBySegmentAsync(from, range.To, Domain.Segments.SegmentKind.Class, basis, ct),
            "profit-and-loss-by-location" => await Get<StatementReports>().ProfitAndLossBySegmentAsync(from, range.To, Domain.Segments.SegmentKind.Location, basis, ct),
            "balance-sheet" => await Get<StatementReports>().BalanceSheetAsync(asOf, basis, Compare(p, definition), ct),
            "cash-flow" => await Get<StatementReports>().CashFlowTableAsync(from, range.To, basis, ct),
            "trial-balance" => TrialBalance(company, await Get<TrialBalanceQuery>().RunAsync(asOf, basis, ct)),
            "general-ledger" => GeneralLedger(company, range, await Get<FinancialReports>().GeneralLedgerAsync(range.From, range.To, basis, p.GetId("accountId"), segments, ct)),
            "journal" => await JournalAsync(company, range, ct),
            "sales-by-customer" => await Get<ActivityReports>().SalesByCustomerAsync(from, range.To, basis, segments, ct),
            "sales-by-item" => await Get<ActivityReports>().SalesByItemAsync(from, range.To, ct),
            "sales-by-category" => await Get<ActivityReports>().SalesByCategoryAsync(from, range.To, ct),
            "sales-by-style" => await Get<ActivityReports>().SalesByStyleAsync(from, range.To, ct),
            "sales-commissions" => await Get<CommissionService>().ReportAsync(from, range.To, p.GetId("workerId"), ct),
            "gift-card-balances" => await Get<ActivityReports>().GiftCardBalancesAsync(p.GetDate("asOf") ?? today, p.GetFlag("detail"), ct),
            "price-list" => await Get<PricingReports>().PriceListAsync(p.GetId("customerId"), p.GetId("levelId"), asOf, p.GetFlag("differ"), p.Get("compare") == "base", ct),
            "discounts-given" => await Get<PricingReports>().DiscountsGivenAsync(from, range.To, p.GetFlag("detail"), ct),
            "open-invoices" => await Get<ActivityReports>().OpenInvoicesAsync(asOf, ct),
            "customer-balances" => await Get<ListReports>().CustomerBalancesAsync(asOf, p.GetId("responsibleId"), ct),
            "retainer-balances" => await Get<ListReports>().RetainerBalancesAsync(asOf, ct),
            "customer-contacts" => await Get<ListReports>().CustomerContactsAsync(p.GetFlag("detail"), ct),
            "open-sales-orders" => await Get<ListReports>().OpenSalesOrdersAsync(ct),
            "backorders" => await Get<ListReports>().BackordersAsync(ct),
            "estimates-by-customer" => await Get<ListReports>().EstimatesByCustomerAsync(from, range.To, ct),
            "deposit-detail" => await Get<ListReports>().DepositDetailAsync(from, range.To, ct),
            "product-list" => await Get<ListReports>().ItemListAsync(p.GetFlag("detail"), ct),
            "vendor-balances" => await Get<ListReports>().VendorBalancesAsync(asOf, ct),
            "vendor-contacts" => await Get<ListReports>().VendorContactsAsync(p.GetFlag("detail"), ct),
            "open-purchase-orders" => await Get<ListReports>().OpenPurchaseOrdersAsync(ct),
            "received-not-billed" => await Get<ListReports>().ReceivedNotBilledAsync(asOf, ct),
            "purchases-by-item" => await Get<ListReports>().PurchasesByItemAsync(from, range.To, p.GetFlag("detail"), ct),
            "account-list" => await Get<ListReports>().AccountListAsync(asOf, p.GetFlag("detail"), ct),
            "ar-aging" => ReceivablesAging(company, await Get<ReceivablesService>().AgingAsync(asOf, ct), p.GetFlag("detail")),
            "expenses-by-vendor" => await Get<ActivityReports>().ExpensesByVendorAsync(from, range.To, basis, segments, ct),
            "unpaid-bills" => await Get<ActivityReports>().UnpaidBillsAsync(asOf, ct),
            "ap-aging" => PayablesAging(company, await Get<PayablesService>().AgingAsync(asOf, ct), p.GetFlag("detail")),
            "inventory-valuation" => await Get<InventoryReports>().ValuationAsync(asOf, p.GetFlag("detail"), p.GetId("warehouseId"), ct),
            "inventory-stock" => await Get<InventoryReports>().StockStatusAsync(p.GetId("warehouseId"), ct),
            "inventory-aging" => await Get<InventoryReports>().AgingAsync(asOf, ct),
            "physical-inventory-worksheet" => await Get<InventoryReports>().CountSheetAsync(p.GetId("warehouseId"), ct),
            "1099" => Summary1099(company, await Get<PayablesService>().Report1099Async(p.GetYear("year") ?? today.Year - 1, p.GetAmount("threshold"), ct)),
            "1099-detail" => await Get<ActivityReports>().Detail1099Async(p.GetYear("year") ?? today.Year - 1, ct),
            "backup-withholding" => await Get<BackupWithholdingService>().TableAsync(p.GetYear("year") ?? today.Year, ct),
            "sales-tax" => SalesTax(company, await Get<SalesTaxReports>().LiabilityAsync(from, range.To, basis, ct)),
            "sales-by-state" => StatesTable(company, await Get<NexusService>().SalesByStateAsync(from, range.To, ct)),
            "estimated-tax" => await Get<StatementReports>().EstimatedTaxAsync(p.GetYear("year") ?? today.Year,
                p.Get("percent") is { } pct && decimal.TryParse(pct, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var percent) && percent is > 0m and <= 60m ? percent : 25m, ct),
            "tax-summary" => await Get<StatementReports>().TaxSummaryTableAsync(from, range.To, basis, ct),
            "k1-worksheet" => await Get<K1Worksheet>().TableAsync(range.From ?? range.To.AddDays(1).AddYears(-1), range.To, ct),
            "tax-balance-sheet" => await Get<TaxBalanceSheet>().TableAsync(range.From ?? range.To.AddDays(1).AddYears(-1), range.To, ct),
            "budget-vs-actual" => await BudgetVsActualAsync(p, basis, ct),
            "builder" => await Get<ReportBuilder>().RunAsync(from, range.To, basis, segments, BuilderOptions.Parse(p), ct),
            "kpis" => await Get<KpiService>().TableAsync(asOf, ct),
            "cash-forecast" => await Get<ForecastService>().TableAsync(p.GetDate("asOf") ?? today, p.GetNumber("weeks") ?? 13, p.GetId("scenarioId"), p.GetFlag("lastYear"), ct),
            "trial-balance-worksheet" => await Get<AdjustingEntryService>().WorksheetTableAsync(asOf, basis, ct),
            "adjusting-entries" => await Get<AdjustingEntryService>().EntriesTableAsync(range.From, range.To, ct),
            "fixed-assets" => await Get<Assets.AssetReports>().RegisterAsync(asOf, ct),
            "depreciation-schedule" => await Get<Assets.AssetReports>().ScheduleAsync(p.GetYear("year") ?? today.Year, ct),
            "loans" => await Get<Assets.AssetReports>().LoansAsync(asOf, ct),
            "project-profitability" => await Get<Projects.ProjectReports>().ProfitabilityTableAsync(range.From, range.To, p.GetId("responsibleId"), ct),
            "time-by-customer" => await Get<Projects.ProjectReports>().TimeDetailAsync(range.From, range.To, p.GetId("workerId"), p.GetId("responsibleId"),
                Projects.ProjectReports.TimeGroupFrom(p.Get("groupBy")), bool.TryParse(p.Get("billable"), out var billable) ? billable : null, ct),
            "unbilled-aging" => await Get<Projects.ProjectReports>().UnbilledAgingAsync(asOf, p.GetId("responsibleId"), ct),
            "mileage-log" => await Get<Projects.ProjectReports>().MileageLogAsync(p.GetYear("year") ?? today.Year, ct),
            "operating-statement" => await Get<Settlements.SettlementReports>().OperatingStatementAsync(from, range.To, basis, segments, ct),
            "settlement-loads" => await Get<Settlements.SettlementReports>().LoadsAsync(from, range.To, ct),
            "settlement-codes" => await Get<Settlements.SettlementReports>().CodesAsync(from, range.To, ct),
            "settlement-balances" => await Get<Settlements.SettlementReports>().BalancesAsync(from, range.To, ct),
            "truck-fixed-costs" => await Get<Settlements.FixedCostService>().TableAsync(asOf, ct),
            "channel-sales" => await Get<Channels.ChannelSalesReport>().TableAsync(from, range.To, ct),
            "statement-of-activities" => await Get<Nonprofit.NonprofitReports>().ActivitiesAsync(from, range.To, basis, Compare(p, definition), segments, ct),
            "statement-of-financial-position" => await Get<Nonprofit.NonprofitReports>().FinancialPositionAsync(asOf, basis, Compare(p, definition), ct),
            "functional-expenses" => await Get<Nonprofit.NonprofitReports>().FunctionalExpensesAsync(from, range.To, basis, Compare(p, definition), ct),
            "grant-budget-vs-actual" => await Get<Nonprofit.NonprofitReports>().GrantBudgetAsync(p.GetId("grantId"), from, range.To, p.Get("grantId") == "all", ct),
            "budget-by-class" => await Get<StatementReports>().BudgetByClassAsync(asOf, basis, ct),
            "realization" => await Get<Projects.ProjectReports>().RealizationAsync(from, range.To, ct),
            "time-write-downs" => await Get<Projects.ProjectReports>().WriteDownsAsync(from, range.To, ct),
            "inventory-rollforward" => await Get<InventoryReports>().RollForwardAsync(from, range.To, ct),
            "profit-by-product" => await Get<ActivityReports>().ProfitByProductAsync(from, range.To, ct),
            "margin-by-customer" => await Get<WholesaleReports>().MarginByCustomerAsync(from, range.To, ct),
            "margin-by-rep" => await Get<WholesaleReports>().MarginByRepAsync(from, range.To, ct),
            "fill-rate" => await Get<WholesaleReports>().FillRateAsync(from, range.To, ct),
            "stock-turnover" => await Get<WholesaleReports>().StockTurnoverAsync(from, range.To, ct),
            "restricted-net-assets" => await Get<Nonprofit.NonprofitReports>().RestrictedNetAssetsAsync(asOf, ct),
            "giving-by-donor" => await Get<Nonprofit.GiftReports>().GivingByDonorAsync(from, range.To, p.GetFlag("detail"), ct),
            "lapsed-donors" => await Get<Nonprofit.GiftReports>().LapsedDonorsAsync(p.GetYear("year"), ct),
            "giving-by-campaign" => await Get<Nonprofit.GiftReports>().GivingByCampaignAsync(from, range.To, ct),
            "giving-by-household" => await Get<Nonprofit.GiftReports>().GivingByHouseholdAsync(from, range.To, ct),
            "soft-credits" => await Get<Nonprofit.GiftReports>().SoftCreditsAsync(from, range.To, ct),
            "open-pledges" => await Get<Nonprofit.GiftReports>().PledgesAsync(asOf, ct),
            "net-asset-rollforward" => await Get<Nonprofit.NonprofitReports>().NetAssetRollForwardAsync(from, range.To, basis, ct),
            "endowment-rollforward" => await Get<Nonprofit.NonprofitReports>().EndowmentRollForwardAsync(from, range.To, basis, ct),
            "in-kind-gifts" => await Get<Nonprofit.GiftReports>().InKindGiftsAsync(from, range.To, ct),
            "schedule-b-contributors" => await Get<Nonprofit.GiftReports>().ScheduleBAsync(p.GetYear("year") ?? today.Year - 1, ct),
            "grants" => await Get<Nonprofit.NonprofitReports>().GrantsAsync(asOf, ct),
            "sefa" => await Get<Nonprofit.NonprofitReports>().SefaAsync(range.From ?? range.To.AddDays(1).AddYears(-1), range.To, ct),
            "form-990-expenses" => await Get<Nonprofit.NonprofitReports>().Form990ExpensesAsync(from, range.To, basis, ct),
            "channel-sales-tax" => await Get<Channels.ChannelOrderService>().TaxByStateAsync(from, range.To, ct),
            "unbilled-work" => await Get<Projects.ProjectReports>().UnbilledWorkAsync(asOf, p.GetFlag("detail"), p.GetId("responsibleId"), ct),
            "utilization" => await Get<Projects.ProjectReports>().UtilizationAsync(from, range.To, ct),
            _ => plugins.Report(definition.Key) is { } plugin
                ? await plugin.Run(services, p, ct)
                : throw new DomainException("report.unknown", "Unknown report."),
        };
    }

    private static Comparison Compare(ReportParameters p, ReportDefinition definition)
    {
        var comparison = p.GetEnum<Comparison>("compare") ?? Comparison.None;
        return definition.Comparisons?.Contains(comparison) == true ? comparison : Comparison.None;
    }

    private async Task<ReportTable> BudgetVsActualAsync(ReportParameters p, ReportBasis basis, CancellationToken ct)
    {
        var budgetId = p.GetId("budgetId");
        if (budgetId is null)
        {
            // Default to the budget for the current fiscal year, else the latest one.
            var budgets = await services.GetRequiredService<BudgetService>().ListAsync(ct);
            var today = CompanyTime.Today;
            budgetId = (budgets.FirstOrDefault(b => b.FiscalYearStart <= today && today <= b.FiscalYearEnd) ?? (budgets.Count > 0 ? budgets[0] : null))?.Id
                ?? throw new DomainException("budget.none", "There are no budgets yet. Create one under Reports › Budgets.");
        }

        return await services.GetRequiredService<StatementReports>().BudgetVsActualAsync(
            budgetId.Value, p.GetNumber("fromMonth") ?? 1, p.GetNumber("toMonth") ?? Domain.Reporting.Budget.Periods, basis, ct);
    }

    private static string AsOf(DateOnly date) => $"As of {date:MMM d, yyyy}";

    private static string Period(DateRange range) => range.From is { } f ? Comparisons.Describe(f, range.To) : $"All dates to {range.To:MMM d, yyyy}";

    private static ReportTable TrialBalance(Company company, TrialBalance tb) => new(
        "Trial balance",
        [company.Name, $"{AsOf(tb.AsOf)} · {StatementReports.Describe(tb.Basis)}"],
        [new("Account"), new("Debit", ColumnFormat.Money), new("Credit", ColumnFormat.Money)],
        [
            .. tb.Lines.Select(l => new ReportTableRow(
            [
                l.AccountId == Guid.Empty ? new ReportCell(l.FullName) : new ReportCell(l.Number is { } n && company.UseAccountNumbers ? $"{n} {l.FullName}" : l.FullName,
                    new ReportLink("account", l.AccountId) { From = l.Type.IsBalanceSheet() ? null : tb.FiscalStart, To = tb.AsOf }),
                new ReportCell(l.Debit.Amount == 0m ? null : l.Debit.Amount),
                new ReportCell(l.Credit.Amount == 0m ? null : l.Credit.Amount),
            ])),
            new ReportTableRow(["Total", tb.TotalDebits.Amount, tb.TotalCredits.Amount], 0, ReportRowStyle.Total),
        ],
        tb.Basis);

    private static ReportTable GeneralLedger(Company company, DateRange range, GeneralLedger gl)
    {
        var rows = new List<ReportTableRow>();
        foreach (var account in gl.Accounts)
        {
            rows.Add(new ReportTableRow(
                [new ReportCell(account.FullName, new ReportLink("account", account.Account.Id) { From = range.From, To = range.To }), .. Enumerable.Repeat(ReportCell.Empty, 6)],
                0, ReportRowStyle.Section));
            if (range.From is { } from)
                rows.Add(new ReportTableRow(["Opening balance", new ReportCell(from), null, null, null, null, account.OpeningBalance], 1));
            rows.AddRange(account.Lines.Select(l => new ReportTableRow(
            [
                new ReportCell(l.Line.EntryMemo ?? l.Line.LineMemo ?? "", new ReportLink("entry", l.Line.JournalEntryId) { Source = l.Line.Source, SourceId = l.Line.SourceId }),
                new ReportCell(l.Line.Date),
                new ReportCell((int)l.Line.EntryNumber),
                new ReportCell(DocumentType(l.Line.Source)),
                new ReportCell(l.Debit == 0m ? null : l.Debit),
                new ReportCell(l.Credit == 0m ? null : l.Credit),
                l.Balance,
            ], 1)));
            rows.Add(new ReportTableRow([$"Total for {account.FullName}", null, null, null, account.TotalDebits, account.TotalCredits, account.ClosingBalance], 0, ReportRowStyle.Subtotal));
        }

        return new ReportTable(
            "General ledger",
            [company.Name, $"{Period(range)} · {StatementReports.Describe(gl.Basis)}"],
            [new("Account and description"), new("Date", ColumnFormat.Date), new("No.", ColumnFormat.Number), new("Type"), new("Debit", ColumnFormat.Money), new("Credit", ColumnFormat.Money), new("Balance", ColumnFormat.Money)],
            rows,
            gl.Basis,
            "Balances are in each account's normal direction: debits for assets and expenses, credits for the rest.");
    }

    private async Task<ReportTable> JournalAsync(Company company, DateRange range, CancellationToken ct)
    {
        var chart = await services.GetRequiredService<Accounts.AccountService>().GetChartAsync(ct);
        var entries = await services.GetRequiredService<PostingEngine>().ListAllAsync(new JournalEntryFilter(range.From, range.To), ct);
        var rows = new List<ReportTableRow>();
        foreach (var entry in entries.OrderBy(e => e.Date).ThenBy(e => e.Number))
        {
            var first = true;
            foreach (var line in entry.Lines.OrderBy(l => l.LineNumber))
            {
                rows.Add(new ReportTableRow(
                [
                    new ReportCell(chart.Find(line.AccountId) is { } a ? chart.FullName(a.Id) : "", new ReportLink("account", line.AccountId) { From = range.From, To = range.To }),
                    new ReportCell(first ? entry.Date : null),
                    new ReportCell(first ? (int)entry.Number : null, first ? new ReportLink("entry", entry.Id) { Source = entry.Source, SourceId = entry.SourceId } : null),
                    first ? DocumentType(entry.Source) + (entry.Status == JournalEntryStatus.Voided ? " (voided)" : "") : null,
                    first ? entry.Memo : line.Memo,
                    new ReportCell(line.Debit == 0m ? null : line.Debit),
                    new ReportCell(line.Credit == 0m ? null : line.Credit),
                ], 0, first ? ReportRowStyle.Normal : ReportRowStyle.Normal));
                first = false;
            }
        }

        rows.Add(new ReportTableRow(["Total", null, null, null, null, entries.Sum(e => e.TotalDebits.Amount), entries.Sum(e => e.TotalCredits.Amount)], 0, ReportRowStyle.Total));
        return new ReportTable(
            "Journal",
            [company.Name, $"{Period(range)} · every entry as posted"],
            [new("Account"), new("Date", ColumnFormat.Date), new("No.", ColumnFormat.Number), new("Type"), new("Memo"), new("Debit", ColumnFormat.Money), new("Credit", ColumnFormat.Money)],
            rows);
    }

    private static readonly ReportColumn[] AgingColumns =
    [
        new("Current", ColumnFormat.Money), new("1–30", ColumnFormat.Money), new("31–60", ColumnFormat.Money),
        new("61–90", ColumnFormat.Money), new("Over 90", ColumnFormat.Money), new("Total", ColumnFormat.Money),
    ];

    private static ReportCell[] Buckets(AgingBuckets b) =>
        [.. new[] { b.Current, b.Days1To30, b.Days31To60, b.Days61To90, b.Over90 }.Select(x => new ReportCell(x == 0m ? null : x)), b.Total];

    private static ReportTable ReceivablesAging(Company company, AgingReport aging, bool detail)
    {
        var rows = new List<ReportTableRow>();
        foreach (var c in aging.Customers)
        {
            var name = new ReportCell(c.Customer.DisplayName, new ReportLink("customer", c.Customer.Id));
            if (!detail)
            {
                rows.Add(new ReportTableRow([name, .. Buckets(c.Buckets)]));
                continue;
            }

            rows.Add(new ReportTableRow([name, .. Enumerable.Repeat(ReportCell.Empty, 8)], 0, ReportRowStyle.Section));
            rows.AddRange(c.Invoices.Select(o => new ReportTableRow(
                [new ReportCell($"Invoice {o.Invoice.Number}", new ReportLink("invoice", o.Invoice.Id)), new ReportCell(o.Invoice.DueDate), new ReportCell(o.DaysPastDue > 0 ? o.DaysPastDue : null),
                 .. Buckets(AgingBuckets.Zero.Add(o.DaysPastDue, o.Balance))], 1)));
            rows.AddRange(c.Credits.Select(cr => new ReportTableRow(
                [new ReportCell(cr.Label, new ReportLink(cr.Kind == CreditKind.CreditMemo ? "credit_memo" : "payment", cr.Id)), new ReportCell(cr.Date), ReportCell.Empty,
                 .. Buckets(AgingBuckets.Zero with { Current = -cr.Amount })], 1)));
            rows.Add(new ReportTableRow([$"Total {c.Customer.DisplayName}", ReportCell.Empty, ReportCell.Empty, .. Buckets(c.Buckets)], 0, ReportRowStyle.Subtotal));
        }

        rows.Add(new ReportTableRow(["Total", .. detail ? new[] { ReportCell.Empty, ReportCell.Empty } : [], .. Buckets(aging.Totals)], 0, ReportRowStyle.Total));
        return new ReportTable(
            $"Accounts receivable aging {(detail ? "detail" : "summary")}",
            [company.Name, $"{AsOf(aging.AsOf)} · days past each invoice's due date"],
            [new("Customer"), .. detail ? new ReportColumn[] { new("Due", ColumnFormat.Date), new("Days past due", ColumnFormat.Number) } : [], .. AgingColumns],
            rows);
    }

    private static ReportTable PayablesAging(Company company, PayablesAgingReport aging, bool detail)
    {
        var rows = new List<ReportTableRow>();
        foreach (var v in aging.Vendors)
        {
            var name = new ReportCell(v.Vendor.DisplayName, new ReportLink("vendor", v.Vendor.Id));
            if (!detail)
            {
                rows.Add(new ReportTableRow([name, .. Buckets(v.Buckets)]));
                continue;
            }

            rows.Add(new ReportTableRow([name, .. Enumerable.Repeat(ReportCell.Empty, 8)], 0, ReportRowStyle.Section));
            rows.AddRange(v.Bills.Select(o => new ReportTableRow(
                [new ReportCell(o.Bill.Reference is { } r ? $"Bill {r}" : "Bill", new ReportLink("bill", o.Bill.Id)), new ReportCell(o.Bill.DueDate), new ReportCell(o.DaysPastDue > 0 ? o.DaysPastDue : null),
                 .. Buckets(AgingBuckets.Zero.Add(o.DaysPastDue, o.Balance))], 1)));
            rows.AddRange(v.Credits.Select(cr => new ReportTableRow(
                [new ReportCell(cr.Credit.Reference is { } r ? $"Vendor credit {r}" : "Vendor credit", new ReportLink("vendor_credit", cr.Credit.Id)), new ReportCell(cr.Credit.Date), ReportCell.Empty,
                 .. Buckets(AgingBuckets.Zero with { Current = -cr.Amount })], 1)));
            rows.Add(new ReportTableRow([$"Total {v.Vendor.DisplayName}", ReportCell.Empty, ReportCell.Empty, .. Buckets(v.Buckets)], 0, ReportRowStyle.Subtotal));
        }

        rows.Add(new ReportTableRow(["Total", .. detail ? new[] { ReportCell.Empty, ReportCell.Empty } : [], .. Buckets(aging.Totals)], 0, ReportRowStyle.Total));
        return new ReportTable(
            $"Accounts payable aging {(detail ? "detail" : "summary")}",
            [company.Name, $"{AsOf(aging.AsOf)} · days past each bill's due date"],
            [new("Vendor"), .. detail ? new ReportColumn[] { new("Due", ColumnFormat.Date), new("Days past due", ColumnFormat.Number) } : [], .. AgingColumns],
            rows);
    }

    private static ReportCell Withheld(Report1099 report) => report.Vendors.Sum(v => v.Withheld) is var total and not 0m ? new ReportCell(total) : ReportCell.Empty;

    private static ReportTable Summary1099(Company company, Report1099 report) => new(
        $"1099 summary for {report.Year}",
        [company.Name, $"Vendors tracked for 1099s · threshold {report.Threshold:N2}{(report.AttorneyThreshold is { } attorneys ? $", {attorneys:N2} for attorneys' gross proceeds" : "")}"],
        [new("Vendor"), new("Tax ID"), new("Form and box"), new("Paid by cash, check or bank", ColumnFormat.Money), new("Paid by card (1099-K)", ColumnFormat.Money), new("Refunds received", ColumnFormat.Money), new("File a 1099?"), new("Not reportable (accounts marked)", ColumnFormat.Money), new("Federal tax withheld (box 4)", ColumnFormat.Money)],
        [
            .. report.Vendors.Select(v => new ReportTableRow(
            [
                new ReportCell(v.Vendor.DisplayName, new ReportLink("vendor", v.Vendor.Id)),
                v.Vendor.MaskedTaxId ?? "Missing",
                AccountantPackageService.BoxLabel(v.Vendor.Form1099Box),
                v.Total,
                new ReportCell(v.CardPayments == 0m ? null : v.CardPayments),
                new ReportCell(v.Refunds == 0m ? null : v.Refunds),
                v.MeetsThreshold ? v.Vendor.TaxId is null ? "Yes, tax ID needed" : "Yes" : "Below threshold",
                new ReportCell(v.NotReportable == 0m ? null : v.NotReportable),
                new ReportCell(v.Withheld == 0m ? null : v.Withheld),
            ])),
            new ReportTableRow(["Total reportable", null, null, report.Vendors.Where(v => v.MeetsThreshold).Sum(v => v.Total), null, null, null, null, Withheld(report)], 0, ReportRowStyle.Total),
        ],
        Note: "Counts bill payments, deposits paid to vendors (by the day they were paid, so not again as they're used on bills) and expenses dated in the year. Card payments are left out (Form 1099-K), and so is what's paid for accounts marked not reportable on 1099s (materials, merchandise). "
            + (report.RefundsNetted ? "Refunds are taken off, as chosen in the purchasing settings." : "Refunds are shown but not taken off; the purchasing settings can change that."));

    private static ReportTable StatesTable(Company company, SalesByState report) => new(
        "Sales by state",
        [company.Name, Comparisons.Describe(report.From, report.To)],
        [new("State"), new("Sales", ColumnFormat.Money), new("Transactions", ColumnFormat.Number), new("Threshold", ColumnFormat.Money),
            new("Transactions threshold", ColumnFormat.Number), new("Status")],
        [
            .. report.States.Select(s => new ReportTableRow(
            [
                s.Region, s.Sales, (decimal)s.Transactions,
                new ReportCell(s.Threshold?.SalesAmount), new ReportCell(s.Threshold?.Transactions is { } count ? (decimal)count : null),
                s.Threshold is null ? (s.HasAgency ? "Agency set up" : "")
                    : s.OverThreshold ? (s.HasAgency ? "Over the threshold; agency set up" : "Over the threshold: check whether to register")
                    : $"{(s.Threshold.SalesAmount == 0m ? 0m : decimal.Round(s.Sales / s.Threshold.SalesAmount * 100m, 0)):0}% of the threshold",
            ])),
            new ReportTableRow(["No state in the address", report.Unknown, null, null, null, null]),
            new ReportTableRow(["Total", report.States.Sum(s => s.Sales) + report.Unknown, (decimal)report.States.Sum(s => s.Transactions), null, null, null], 0, ReportRowStyle.Total),
        ],
        Note: "Posted sales before tax: invoices and receipts less credit memos by the customer's shipping (else billing) address, and sales channels by the state shipped to. Thresholds are the ones kept under Sales tax → Nexus thresholds; states count different things, so check with the state or an adviser.");

    private static ReportTable SalesTax(Company company, TaxLiabilityReport report)
    {
        var rows = new List<ReportTableRow>();
        foreach (var agency in report.Agencies)
        {
            rows.Add(new ReportTableRow([new ReportCell(agency.Agency.Name, new ReportLink("tax_agency", agency.Agency.Id)), .. Enumerable.Repeat(ReportCell.Empty, 6)], 0, ReportRowStyle.Section));
            rows.AddRange(agency.Rates.Select(r => r.IsUseTax
                ? new ReportTableRow([$"{r.RateName} (on purchases)", null, null, null, r.Taxable, null, r.Tax], 1)
                : new ReportTableRow([r.RateName, r.TotalSales, r.NonTaxable, r.Exempt, r.Taxable, r.TaxRateId == Guid.Empty ? ReportCell.Empty : new ReportCell(r.Percent), r.Tax], 1)));
            rows.Add(new ReportTableRow([agency.Rates.Any(r => r.IsUseTax) ? "Tax charged and use tax" : "Tax charged", null, null, null, null, null, agency.Tax], 0, ReportRowStyle.Subtotal));
            rows.Add(new ReportTableRow(["Owed at the start of the period", null, null, null, null, null, agency.OwedAtStart], 1));
            rows.Add(new ReportTableRow(["Paid in the period (incl. adjustments)", null, null, null, null, null, -agency.Paid], 1));
            rows.Add(new ReportTableRow(
                [$"Owed at {report.To:MMM d, yyyy}", null, null, null, null, null,
                 new ReportCell(agency.OwedAtEnd, new ReportLink("account", agency.Agency.LiabilityAccountId) { From = report.From, To = report.To })],
                0, ReportRowStyle.Total));
        }

        if (report.UntaxedSales != 0m)
            rows.Add(Row.Of("Sales with no tax code", report.UntaxedSales));
        return new ReportTable(
            "Sales tax liability",
            [company.Name, $"{Comparisons.Describe(report.From, report.To)} · Accrual basis"],
            [new("Agency and rate"), new("Total sales", ColumnFormat.Money), new("Non-taxable", ColumnFormat.Money), new("Exempt", ColumnFormat.Money),
             new("Taxable", ColumnFormat.Money), new("Rate", ColumnFormat.Percent), new("Tax", ColumnFormat.Money)],
            rows,
            ReportBasis.Accrual,
            "From invoices, sales receipts and credit memos (subtracted) dated in the period. Use tax is from bills, expenses and vendor credits (subtracted), on their date whatever the basis. Check the figures against your return before filing.");
    }

    /// <summary>"Invoice", "Bill payment", ... or "Journal entry".</summary>
    public static string DocumentType(string source) => source switch
    {
        Domain.Sales.Invoice.Source => "Invoice",
        Domain.Sales.CustomerPayment.Source => "Payment",
        Domain.Sales.SalesReceipt.Source => "Sales receipt",
        Domain.Sales.CreditMemo.Source => "Credit memo",
        Domain.Sales.CustomerRefund.Source => "Refund",
        Domain.Sales.BankDeposit.Source => "Deposit",
        Domain.Purchases.Bill.Source => "Bill",
        Domain.Purchases.BillPayment.Source => "Bill payment",
        Domain.Purchases.VendorCredit.Source => "Vendor credit",
        Domain.Purchases.VendorRefund.Source => "Vendor refund",
        Domain.Purchases.VendorDeposit.Source => "Vendor deposit",
        Domain.Purchases.VendorDeposit.RefundSource => "Vendor deposit refund",
        Domain.SalesTax.SalesTaxPayment.Source => "Sales tax payment",
        Domain.Inventory.InventoryAdjustment.Source or Domain.Inventory.InventoryAdjustment.AlreadyHeldSource => "Inventory adjustment",
        Domain.Banking.BankTransaction.SpendSource => "Expense",
        Domain.Banking.BankTransaction.ReceiveSource => "Deposit",
        Domain.Banking.BankTransaction.TransferSource => "Transfer",
        Domain.Sales.BadDebtWriteOff.Source => "Bad debt write-off",
        Domain.Sales.Retainer.Source => "Retainer",
        Domain.Sales.Retainer.ApplicationSource => "Retainer applied",
        Domain.Sales.Retainer.RefundSource => "Retainer refund",
        Domain.Inventory.AssemblyBuild.Source => "Assembly build",
        Domain.Inventory.LandedCost.Source => "Landed cost",
        Inventory.InventoryService.ShortfallSource => "Cost correction",
        Domain.Assets.DepreciationRun.Source => "Depreciation",
        Domain.Nonprofit.RestrictionRelease.Source => "Release from restriction",
        Domain.Nonprofit.AllocationRun.Source => "Cost allocation",
        Domain.Nonprofit.Donation.Source => "Gift",
        Domain.Nonprofit.Donation.ReturnSource => "Gift returned",
        Domain.Nonprofit.Pledge.Source => "Pledge",
        Domain.Nonprofit.Pledge.CancelSource => "Pledge cancelled",
        Domain.Nonprofit.Grant.AwardSource => "Grant award",
        Domain.Nonprofit.Grant.ReceiptSource => "Grant payment",
        Domain.Nonprofit.Grant.RecognitionSource => "Grant income earned",
        Domain.Nonprofit.Grant.AdjustmentSource => "Grant adjustment",
        Domain.Channels.ChannelPayout.Source => "Channel payout",
        Domain.Channels.ChannelPayout.TaxMoveSource => "Channel payout tax move",
        Domain.Channels.ChannelOrderBatch.Source => "Channel orders",
        Domain.Channels.ChannelReturn.Source => "Channel return",
        Domain.Settlements.Settlement.Source => "Settlement",
        Domain.Settlements.OwnerCharge.Source => "Owner charge",
        Domain.Settlements.OwnerSettlement.Source => "Owner settlement",
        Domain.Settlements.ReserveInterestRun.Source => "Reserve interest",
        Domain.Payroll.Paycheck.Source => "Paycheck",
        Domain.Payroll.PayrollPayment.Source => "Payroll tax payment",
        Payroll.DirectDepositService.Source => "Direct deposit file",
        Domain.Assets.FixedAsset.DisposalSource => "Asset disposal",
        Domain.Assets.Loan.Source => "Loan",
        Domain.Assets.Loan.PaymentSource => "Loan payment",
        Purchases.PurchaseOrderService.ReceiptSource => "Goods received",
        _ => "Journal entry",
    };
}
