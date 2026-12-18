using OpenBook.Domain.Channels;

namespace OpenBook.Web.Components.Channels;

public static class ChannelLabels
{
    public static string Kind(ChannelKind kind) => kind switch
    {
        ChannelKind.Ebay => "eBay",
        ChannelKind.PayPal => "PayPal",
        ChannelKind.Other => "Other (CSV)",
        _ => kind.ToString(),
    };

    /// <summary>Which report to download from the channel, shown beside the import box.</summary>
    public static string ReportHelp(ChannelKind kind) => kind switch
    {
        ChannelKind.Amazon => "Seller Central › Reports › Payments › All statements › download the settlement's flat file (V2).",
        ChannelKind.Ebay => "Seller Hub › Payments › Reports › Transaction report (CSV).",
        ChannelKind.Etsy => "Shop Manager › Finances › Monthly statements › download the month's CSV.",
        ChannelKind.PayPal => "History › download › Custom, CSV, completed payments. Withdrawals to your bank are left out.",
        ChannelKind.Shopify => "Finance › Payouts › a payout › Export payout transactions (CSV), with the payout ID column. Or connect the store below, and payouts come in by themselves.",
        ChannelKind.Stripe => "Balance › Payouts › Export, or Reports › Payout reconciliation (CSV) with the transfer column. Or connect the account below, and payouts come in by themselves.",
        _ => "Any CSV with a date, a type (sale, refund, fee, shipping, tax…) and an amount (or gross and fee) column; a payout id column groups rows into payouts.",
    };

    /// <summary>The user guide's page of each site's export steps, with links to the site's own help.</summary>
    public const string ExportGuide = "36-where-to-find-your-export";

    /// <summary>The heading on <see cref="ExportGuide"/> for this kind of channel (GitHub-style id).</summary>
    public static string ExportGuideSection(ChannelKind kind) => kind switch
    {
        ChannelKind.Amazon => "amazon",
        ChannelKind.Ebay => "ebay",
        ChannelKind.Etsy => "etsy",
        ChannelKind.PayPal => "paypal",
        ChannelKind.Shopify => "shopify",
        ChannelKind.Stripe => "stripe",
        _ => "other-sites",
    };

    public static string Status(PayoutStatus status) => status switch
    {
        PayoutStatus.Pending => "Waiting to post",
        PayoutStatus.Posted => "Posted",
        _ => "Dismissed",
    };
}
