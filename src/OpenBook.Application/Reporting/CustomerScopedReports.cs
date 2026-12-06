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
        "open-sales-orders", "estimates-by-customer", "product-list",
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
    };

    /// <summary>Column headings that show cost, stock value or margin.</summary>
    public static readonly IReadOnlySet<string> Columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Cost", "Unit cost", "Average cost", "Purchase cost", "Value", "Asset value", "Stock value", "Profit", "Gross profit", "Margin", "Markup", "Landed cost",
    };

    public const string RefusedCode = "auth.hide_cost";

    public const string RefusedMessage = "Your permission set hides what items cost, and this is about cost, so it isn't open to you.";

    /// <summary>The table without its cost columns.</summary>
    public static ReportTable Strip(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var keep = table.Columns.Select((c, i) => (c, i)).Where(x => !Columns.Contains(x.c.Header)).Select(x => x.i).ToList();
        if (keep.Count == table.Columns.Count)
            return table;
        return table with
        {
            Columns = [.. keep.Select(i => table.Columns[i])],
            Rows = [.. table.Rows.Select(r => r with { Cells = [.. keep.Where(i => i < r.Cells.Count).Select(i => r.Cells[i])] })],
        };
    }
}
