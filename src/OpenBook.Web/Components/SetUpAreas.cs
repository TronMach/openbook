namespace OpenBook.Web.Components;

/// <summary>
/// Which settings each area page offers under Set up, and the way back: a link from there carries
/// <c>?setupFrom=/sales</c>, and <see cref="SetUpReturnMiddleware"/> keeps "Back to Sales" on the setting's pages
/// (after a save too) until the person leaves them. Only the pages listed here are ever led back to.
/// </summary>
public static class SetUpAreas
{
    /// <summary>The query value a Set up link carries: the area page it was on.</summary>
    public const string Query = "setupFrom";

    /// <summary>The area pages with a Set up group.</summary>
    public static IReadOnlyList<string> Pages { get; } = ["/sales", "/purchases", "/items", "/inventory", "/banking", "/accounts"];

    private static readonly Dictionary<string, string[]> BySetting = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/pricing"] = ["/sales"],
        ["/sales-tax"] = ["/sales", "/items"],
        ["/settings/forms"] = ["/sales", "/purchases"],
        ["/settings/email"] = ["/sales"],
        ["/settings/email-templates"] = ["/sales"],
        ["/settings/texts"] = ["/sales"],
        ["/settings/online-payments"] = ["/sales"],
        ["/sales/collections/settings"] = ["/sales"],
        ["/sales/commissions/settings"] = ["/sales"],
        ["/settings/custom-fields"] = ["/sales", "/purchases", "/items"],
        ["/purchases/approvals/settings"] = ["/purchases"],
        ["/purchases/ach"] = ["/purchases"],
        ["/settings/document-reading"] = ["/purchases"],
        ["/settings/bills-mailbox"] = ["/purchases"],
        ["/inventory/warehouses"] = ["/items", "/inventory"],
        ["/settings/company"] = ["/items", "/inventory", "/accounts"],
        ["/banking/rules"] = ["/banking"],
        ["/banking/connections"] = ["/banking"],
        ["/settings/plaid"] = ["/banking"],
        ["/settings/close-books"] = ["/accounts"],
        ["/segments"] = ["/accounts"],
        ["/reports/tax-lines"] = ["/accounts"],
        ["/journal/opening-balances"] = ["/accounts"],
        ["/journal/recurring"] = ["/accounts"],
    };

    /// <summary>Every setting filed under an area; each has to be in <see cref="SettingsCatalog"/> (a test checks).</summary>
    public static IReadOnlyCollection<string> Settings => BySetting.Keys;

    public static IReadOnlyList<string> Of(string setting) => BySetting.GetValueOrDefault(setting) ?? [];

    /// <summary>The area page a typed value names, or null: nothing else is ever a way back.</summary>
    public static string? Find(string? typed) => Pages.FirstOrDefault(p => string.Equals(p, typed, StringComparison.Ordinal));

    /// <summary>The setting's own page or one beneath it (<c>/sales-tax/codes/new</c> under <c>/sales-tax</c>).</summary>
    public static bool Under(string path, string setting) =>
        path.Equals(setting, StringComparison.OrdinalIgnoreCase) || path.StartsWith(setting + "/", StringComparison.OrdinalIgnoreCase);
}
