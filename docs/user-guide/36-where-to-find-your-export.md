# Where to find your export: Shopify, Amazon, eBay, Etsy, PayPal, Stripe and Square

If you sell online, the shop or marketplace already has a record of every sale, refund and fee, and of each payment it sent to your bank. To start keeping those books in OpenBook, you download that record from the site and import it. This page says which report to download from each site, with a link to the site's own help page for it.

You sign in to each site yourself to download the report. OpenBook doesn't sign in to these sites for you; only Shopify and Stripe can be connected so payouts come in by themselves ([Sales channels](22-sales-channels.md#live-connection-shopify-and-stripe)).

## Before you start

Add a channel for each site under **Sales → Sales channels** ([Sales channels](22-sales-channels.md#adding-a-channel)). Each site gives you up to two reports, and each is imported on the channel's page:

- **The payout report** (sites also call it a settlement, a statement, a transfer or a deposit): every sale, refund and fee, grouped by the payment that reached your bank. This is the one that puts your sales and fees in the books. Import it under **Import a payout report**.
- **The orders report**: which products were sold. You need it only if you track inventory, so the stock and its cost come out. Import it under **Orders**.

Start from the date you start keeping the books in OpenBook ([Moving in](24-moving-in.md)). Importing a report twice is safe: payouts already in are skipped.

Sites move their menus now and then. If a step below doesn't match what you see, the site's help page linked under it has the current one.

## Sales tax on marketplaces

On **Amazon**, **eBay** and **Etsy**, the marketplace usually collects the sales tax from the buyer and pays it to the state itself (state laws call it a *marketplace facilitator*). That tax isn't yours to pay, so check before you count those sales toward your own sales tax return. In OpenBook, the channel setting **The marketplace collects and pays sales tax on these orders** is on by default for these three, and the **Sales tax by state (online orders)** report shows the tax the marketplace paid apart from what you collected yourself. Rules differ by state, so ask your accountant if you're unsure.

- eBay: [Taxes and import charges](https://www.ebay.com/help/selling/fees-credits-invoices/taxes-import-charges?id=4121)
- Etsy: [How US State Sales Tax and Fees Applies to Etsy Orders](https://help.etsy.com/hc/en-us/articles/360000343968-How-US-State-Sales-Tax-and-Fees-Applies-to-Etsy-Orders)

Shopify, PayPal, Stripe and Square aren't marketplaces: they don't pay sales tax for you, so tax you charged through them is yours to file ([Sales tax](12-sales-tax.md)).

## Shopify

- **Payouts**: in Shopify, **Finance › Payouts**, open a payout, then **Export payout transactions** (CSV). Shopify emails the file. Keep the **Payout ID** column. See Shopify's [Viewing and exporting Shopify Payments payout details](https://help.shopify.com/en/manual/payments/shopify-payments/payouts/view-details).
- **Orders**: **Orders › Export**, choose the orders or dates, then **Export orders** (CSV). See [Exporting orders](https://help.shopify.com/en/manual/fulfillment/managing-orders/exporting-orders).
- Or skip the downloads: connect the store under **Live connection** on the channel's page, and payouts and orders come in every six hours.

## Amazon

- **Payouts**: in Seller Central, **Reports › Payments › All statements**, choose the dates, then **Download** beside a statement and choose **Flat File V2**. Amazon stopped offering its older XML and flat file statements on November 11, 2026, so V2 is the one to use. Amazon's step-by-step help is inside Seller Central: sign in and search Help for "Download a statement report". Amazon describes the report's columns in [Settlement Reports](https://developer-docs.amazon.com/sp-api/docs/report-type-values-settlement).
- **Orders**: **Reports › Fulfillment** (or **Order Reports**), the **All Orders** report (tab-separated).

## eBay

- **Payouts**: in Seller Hub, **Payments › Reports**, choose **Transaction report** and the dates, then **Create report**. eBay emails you when the CSV is ready. See [Reconciling your eBay sales transactions](https://www.ebay.com/help/selling/fees-credits-invoices/reconciling-ebay-sales-transactions?id=4847).
- **Orders**: in Seller Hub, **Reports › Downloads › Download report**, with **Orders** as the source, up to 90 days at a time. Order reports leave out returns and refunds; those come with the payouts. See [Seller Hub Reports](https://www.ebay.com/help/selling/selling-tools/seller-hub-reports?id=4096).

## Etsy

- **Payouts**: in Shop Manager, **Finances › Monthly statements › View all monthly statements**, choose the month, and download the CSV. Etsy emails a link to it. See [How to Calculate Your Etsy Payments Deposit Amount](https://help.etsy.com/hc/en-us/articles/360016389113-How-to-Calculate-Your-Etsy-Payments-Deposit-Amount).
- **Orders**: **Shop Manager › Settings › Options › Download Data**, under **Orders** choose the **Order Items** CSV and the month (leave the month blank for the whole year). See [How to Download a Spreadsheet of Your Sold Transactions](https://help.etsy.com/hc/en-us/articles/360000343328-How-to-Download-a-Spreadsheet-of-Your-Sold-Transactions).

## PayPal

- **Payouts**: in PayPal, **History**, the download button, then **Custom**: choose completed payments and a CSV file, up to 12 months at a time. Large downloads can take a while, and PayPal emails you when it's ready. Transfers to your bank in the file are left out when you import it. See [How do I view and download statements and reports?](https://www.paypal.com/us/cshelp/article/how-do-i-view-and-download-statements-and-reports-help145).
- PayPal has no orders report; it doesn't know which products you sold.

## Stripe

- **Payouts**: in the Stripe Dashboard, **Reports › Payout reconciliation**, choose the dates (when the payout reached your Stripe balance, not your bank), then **Download** the **Itemized** CSV. See [Payout reconciliation report](https://docs.stripe.com/reports/payout-reconciliation). The **Payouts** page's **Export** is another way: [Exporting Payout Reports](https://support.stripe.com/questions/exporting-payout-reports).
- Or connect the account under **Live connection** on the channel's page, and payouts come in every six hours.
- If you also take invoice payments through Stripe, read [Sales channels](22-sales-channels.md#live-connection-shopify-and-stripe) first, so those payments aren't counted twice.

## Square

Square isn't one of the channel kinds yet, so add an **Other (CSV)** channel for it.

- **Payouts** (Square calls them transfers): in the Square Dashboard, **Banking › View all transfers**, choose the dates, then **Export** (CSV). See [Match transfers to sales](https://squareup.com/help/us/en/article/3813-match-deposits-to-sales).
- **Transactions**: **Orders & payments › Transactions**, choose the dates, then **Export** (CSV). See [View and search transactions](https://squareup.com/help/us/en/article/5145-transaction-search).
- Both exports come from the Square Dashboard on the web, not from the point-of-sale app.

An **Other (CSV)** channel reads a date column, an amount (or gross and fee) column, and if the file has them, a type and a payout ID column. If the import says the report needs a column it can't find, open the file in a spreadsheet, rename that column's heading (for example **Date**, **Gross**, **Fee** or **Payout ID**) and import it again.

## Other sites

For any other shop or marketplace, look in its help pages for a payout, settlement or transactions report you can download as CSV, and add an **Other (CSV)** channel for it, as for Square above. If a site has no such report, record each payout when it reaches your bank, from the bank feed ([Banking](06-banking.md)).
