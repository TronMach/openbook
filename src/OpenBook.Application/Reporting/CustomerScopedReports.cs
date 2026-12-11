namespace OpenBook.Application.Reporting;

/// <summary>
/// The reports someone limited to their own customers (L22, <c>CustomerScope.Own</c>) may run: those about customers
/// and what was sold to them, each built from the customer-filtered records (or, for sales by customer, leaving out
/// income it can't tie to one of theirs). Every other report covers the whole business (statements, ledgers, bank,
/// vendors, tax, the dashboard), so it's refused rather than shown in part.
/// </summary>
public static class CustomerScopedReports
{
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sales-by-customer", "sales-by-item", "sales-by-category", "sales-by-style", "sales-commissions",
        "open-invoices", "ar-aging", "customer-balances", "retainer-balances", "customer-contacts",
        "open-sales-orders", "estimates-by-customer", "product-list", "fill-rate",
    };

    public const string RefusedCode = "auth.own_customers";

    public const string RefusedMessage =
        "Your permission set reaches only your own customers, and this covers the whole business, so it isn't open to you.";
}

/// <summary>
/// Reports for someone whose permission set hides what items cost (L22 S5): those about item cost are refused, and every
/// other report leaves out its cost columns (<see cref="Strip"/>), on screen and in every export.
/// </summary>
public static class CostHiddenReports
{
    /// <summary>Reports that are about what items cost.</summary>
    public static readonly IReadOnlySet<string> RefusedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "inventory-valuation", "inventory-aging", "inventory-rollforward", "profit-by-product", "purchases-by-item", "received-not-billed",
        "margin-by-customer", "margin-by-rep", "stock-turnover",
    };

    /// <summary>Column headings that show cost, stock value or margin.</summary>
    public static readonly IReadOnlySet<string> Columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Cost", "Unit cost", "Average cost", "Purchase cost", "Value", "Asset value", "Stock value", "Profit", "Gross profit", "Margin", "Markup", "Landed cost",
    };

    public const string RefusedCode = "auth.hide_cost";

    public const string RefusedMessage = "Your permission set hides what items cost, and this is about cost, so it isn't open to you.";

    /// <summary>The table without its cost columns.</summary>
    public static ReportTable Strip(ReportTable table) => Without(table, Columns);

    /// <summary>The table without the columns headed as in <paramref name="headings"/>.</summary>
    internal static ReportTable Without(ReportTable table, IReadOnlySet<string> headings)
    {
        ArgumentNullException.ThrowIfNull(table);
        var keep = table.Columns.Select((c, i) => (c, i)).Where(x => !headings.Contains(x.c.Header)).Select(x => x.i).ToList();
        if (keep.Count == table.Columns.Count)
            return table;
        return table with
        {
            Columns = [.. keep.Select(i => table.Columns[i])],
            Rows = [.. table.Rows.Select(r => r with { Cells = [.. keep.Where(i => i < r.Cells.Count).Select(i => r.Cells[i])] })],
        };
    }
}

/// <summary>
/// Reports for someone whose permission set hides items' own (list) prices (L22 S4, <c>PermissionSet.HideListPrice</c>): the
/// price list is refused, and the product list loses its price column. Reports of what was sold show what customers paid.
/// </summary>
public static class ListPriceHiddenReports
{
    /// <summary>Reports that are about list prices.</summary>
    public static readonly IReadOnlySet<string> RefusedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "price-list" };

    /// <summary>Per report, the column headings that show an item's own price.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Columns = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["product-list"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Price" },
    };

    public const string RefusedCode = "auth.hide_list_price";

    public const string RefusedMessage = "Your permission set hides items' list prices, and this is about them, so it isn't open to you.";

    /// <summary>The report's table without its list price columns.</summary>
    public static ReportTable Strip(string key, ReportTable table) =>
        Columns.TryGetValue(key, out var headings) ? CostHiddenReports.Without(table, headings) : table;
}
