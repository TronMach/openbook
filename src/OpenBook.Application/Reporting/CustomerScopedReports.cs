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
