using Microsoft.Extensions.Localization;
using OpenBook.Application.Search;

namespace OpenBook.Web.Components.GoToAnything;

/// <summary>
/// Where a search result opens and what its kind is called: the Search page and the Go to anything box both use them,
/// so the two can't send a hit to different pages.
/// </summary>
public static class SearchLinks
{
    public static string Href(SearchHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        return hit.Kind switch
        {
            SearchKind.Customer => $"/customers/{hit.Id}",
            SearchKind.Vendor => $"/vendors/{hit.Id}",
            SearchKind.Item => $"/items/{hit.Id}",
            SearchKind.Account => $"/accounts/{hit.Id}",
            SearchKind.Invoice => $"/sales/invoices/{hit.Id}",
            SearchKind.Bill => $"/purchases/bills/{hit.Id}",
            SearchKind.SalesReceipt => $"/sales/receipts/{hit.Id}",
            SearchKind.CustomerPayment => $"/sales/payments/{hit.Id}",
            SearchKind.BillPayment => $"/purchases/payments/{hit.Id}",
            SearchKind.BankTransaction => $"/banking/transactions/{hit.Id}",
            SearchKind.Gift => $"/nonprofit/gifts/{hit.Id}",
            SearchKind.Pledge => $"/nonprofit/pledges/{hit.Id}",
            SearchKind.Grant => $"/nonprofit/grants/{hit.Id}",
            SearchKind.Estimate => $"/sales/estimates/{hit.Id}",
            SearchKind.SalesOrder => $"/sales/orders/{hit.Id}",
            SearchKind.CreditMemo => $"/sales/credit-memos/{hit.Id}",
            SearchKind.Deposit => $"/banking/deposits/{hit.Id}",
            SearchKind.PurchaseOrder => $"/purchases/orders/{hit.Id}",
            SearchKind.VendorCredit => $"/purchases/vendor-credits/{hit.Id}",
            SearchKind.ChannelOrder => $"/sales/channels/orders/{hit.Id}",
            SearchKind.Settlement => $"/settlements/{hit.Id}",
            _ => $"/journal/{hit.Id}",
        };
    }

    /// <summary>A kind of result as a heading ("Invoices"). Each name is written out so the string catalog finds it.</summary>
    public static string Heading(SearchKind kind, IStringLocalizer L)
    {
        ArgumentNullException.ThrowIfNull(L);
        return kind switch
        {
            SearchKind.Customer => L["Customers"],
            SearchKind.Vendor => L["Vendors"],
            SearchKind.Item => L["Products and services"],
            SearchKind.Account => L["Accounts"],
            SearchKind.Invoice => L["Invoices"],
            SearchKind.Bill => L["Bills"],
            // Not through L: the catalog has "Sales Receipts" and "Purchase Orders" (menu names), and resource names ignore case.
            SearchKind.SalesReceipt => "Sales receipts",
            SearchKind.CustomerPayment => L["Customer payments"],
            SearchKind.BillPayment => L["Bill payments"],
            SearchKind.BankTransaction => L["Bank transactions"],
            SearchKind.Gift => L["Gifts"],
            SearchKind.Pledge => L["Pledges"],
            SearchKind.Grant => L["Grants"],
            SearchKind.Estimate => L["Estimates"],
            SearchKind.SalesOrder => L["Sales orders"],
            SearchKind.CreditMemo => L["Credit memos"],
            SearchKind.Deposit => L["Deposits"],
            SearchKind.PurchaseOrder => "Purchase orders",
            SearchKind.VendorCredit => L["Vendor credits"],
            SearchKind.ChannelOrder => L["Channel orders"],
            SearchKind.Settlement => L["Settlements"],
            _ => L["Journal entries"],
        };
    }
}
