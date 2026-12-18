# Sales channels: Shopify, Stripe, Amazon, eBay, Etsy and PayPal

If you sell through online shops and marketplaces, you don't enter each sale as an invoice. The channel collects the money, takes its fees, and pays out to your bank every few days. OpenBook records each **payout** in one entry, split into sales, shipping, tax, refunds and fees, so the deposit matches your bank and the profit and loss shows the real figures. Optionally it also takes the sold items out of stock.

In the e-commerce edition this comes first on the home page. Otherwise go to **Sales → Sales channels**.

## Adding a channel

**Add a channel**: choose the kind (Shopify, Stripe, Amazon, eBay, Etsy, PayPal, or **Other (CSV)** for anything else) and a name.

Each channel has **settings** for where things go. Leave them on the defaults unless your chart has its own accounts; the defaults are created when first needed:

| Part of a payout | Default account |
| --- | --- |
| The money that reaches you | A bank account, so the bank line can be matched to the payout. **Make deposit** doesn't list payouts |
| Sales | Online Sales (income) |
| Shipping charged | Shipping Income |
| Refunds | Refunds and Returns (income, reducing sales) |
| Fees | Merchant and Marketplace Fees (expense) |
| Sales tax | Sales Tax Payable |
| Adjustments | Marketplace Adjustments |

**The marketplace collects and pays sales tax on these orders** is on by default for Amazon, eBay and Etsy, which collect and pay sales tax themselves in most states. That tax passes through the tax account and nets to zero, and the **Sales tax by state (online orders)** report shows it separately.

**Account rules** on the channel's page send some lines elsewhere: say "Advertising" with the type **Fee** to your Advertising account, or "Reserve" to an asset account for money the marketplace holds back. A line whose description or reference contains the words (and of the chosen type, if any) goes to the account of the first rule that fits; the rest go to the accounts above. Payouts still waiting to post follow the rules when they post; posted ones keep their entries (void and post again to apply new rules). Tax lines always go to the tax account.

## Getting payouts in

### Importing a payout report

On the channel's page, **Import a payout report**. The page says where to download the report for each channel, and [Where to find your export](36-where-to-find-your-export.md) has the same steps with links to each site's own help:

- **Amazon**: Seller Central › Reports › Payments › All statements › the settlement's flat file (V2).
- **eBay**: Seller Hub › Payments › Reports › Transaction report (CSV).
- **Etsy**: Shop Manager › Finances › Monthly statements › the month's CSV.
- **PayPal**: History › download › Custom, CSV, completed payments. Withdrawals to your bank are left out.
- **Shopify**: Finance › Payouts › a payout › Export payout transactions (CSV), with the payout ID column.
- **Stripe**: Reports › Payout reconciliation › Itemized (CSV), or Balance › Payouts › Export.
- **Other (CSV)**: any file with a date, a type (sale, refund, fee, shipping, tax…) and an amount (or gross and fee) column; a payout ID column groups rows into payouts.

Payouts already imported are skipped. PayPal, Etsy and CSV files with no payout ID are compared line by line instead: a line with the same date, type, amount and reference as one you've imported is left out, and the import says how many, so overlapping files are safe.

### Live connection (Shopify and Stripe)

Shopify and Stripe channels can fetch payouts by themselves, every six hours or with **Fetch payouts now**. Under **Live connection** (accountant role):

- **Shopify**: in Shopify, Settings › Apps and sales channels › Develop apps › Create an app, give it the Admin API scopes `read_shopify_payments_payouts` and, to bring in orders too, `read_orders`. Install it and copy the **Admin API access token**. Enter it with your **store address**.
- **Stripe**: Developers › API keys › create a **restricted key** with read access to Balance and Payouts (a secret key works too).

The key is stored encrypted. If a fetch fails, the channel's page says why. **Disconnect** stops fetching.

If you also take invoice payments through Stripe ([Getting paid online](11-online-payments.md)), those charges are recognized when you post the payout and cleared against the payments recorded by then, so they aren't counted as sales twice. The payments leave **Make deposit** at that point, and can't be voided until the payout is. Don't deposit those invoice payments separately. If one of them went into a deposit anyway (for example after you voided the payout), posting is refused and names the payment: take it out of that deposit, then post again. If a charge shows as a sale because its payment wasn't recorded yet, record the payment before posting. A downloaded Stripe file may not carry the payment reference, so check its sales before posting.

## Posting a payout

New payouts are **waiting to post**. Open one to see its parts by account, its net payout, and each transaction in it. If the channel reported a net amount, the parts must add up to it before you can post.

**Post payout** records one entry: the net to your deposit account, and each part to its account. To undo, **Void the entry**; the payout goes back to waiting. **Dismiss** a payout that's a duplicate or doesn't belong; **Restore** brings it back. A live connection leaves a dismissed payout or order alone; importing a file with it brings it in again. A dismissed batch of orders can't be restored while those orders are in a batch brought in since; dismiss that one first.

When the money reaches your bank, match the bank line to the posted payout in the review list.

## Orders and stock

Payouts carry the money; they don't say which products were sold. If you track inventory, bring in **orders** too, so stock and cost of goods sold stay right. Revenue still comes from the payouts.

- **Import orders**: an orders report from the channel (Amazon All Orders, eBay, Etsy, Shopify exports, or a general CSV; [where to find each](36-where-to-find-your-export.md)). Cancelled orders are left out; orders already seen are skipped.
- **Shopify** live connections fetch orders with the payouts.

Each import makes an order batch. Before it can be posted, every **SKU** must be mapped to one of your items, or marked as not stocked: **Map SKUs to items** on the channel's page lists them. A SKU that equals an item's barcode or name is matched by itself. Choose an item (or **Not stocked**) on each row you want to change and click **Save the mapping** once. For many SKUs, **Download SKUs (CSV)**, fill in the **Item** column with each product's name or barcode (or `Not stocked`) and upload it under **Map SKUs in a spreadsheet**: rows left blank stay as they are, and a name that isn't one of your items stops the whole file, so nothing changes.

**Post stock** takes the items out of stock at cost (no revenue), from the warehouse the channel **ships from** (on its settings, once you have more than one warehouse: a marketplace's own warehouse, for stock you've sent there); returns go back there. When you ship some orders yourself and the marketplace ships others (Amazon's FBA, say), choose its warehouse under **Orders the marketplace ships**: lines the orders report marks as fulfilled by the marketplace (Amazon's **fulfillment-channel** column, or a **Fulfilled by** column saying Amazon, FBA or marketplace) leave that warehouse, and the rest leave the one it **ships from**. Tick **Not back in stock** on a line that came back damaged, or that the customer kept with a refund: it counts as returned but nothing goes into stock. **Put the stock back** reverses it. On the channel's page, **Post all waiting** posts every waiting batch at once, oldest first; one that can't be posted (an unmapped SKU, say) stays waiting and the message says why. Waiting batches and payouts are on the home page's to-do list, and **Close the books** warns about them, since their stock, sales and fees aren't in the books until they're posted.

### Returns

On a posted batch, enter the quantities that came back under **Returns** and **Put the returns in stock**. They go back at their latest sale cost. The refund itself arrives with the channel's payout.

Many returns at once: on the channel's page, under **Returns report**, choose the channel's returns report (Amazon's customer returns report, or any CSV with an order id, a quantity and a return date; the SKU, reason and condition are read when there) and **Import returns**. Each row comes back from the posted batch holding its order. A condition saying damaged, defective or unsellable keeps it out of stock, like **Not back in stock**, and so does a SKU mapped to no item. A row brought in before (same order, SKU and date) is skipped, so an overlapping report is safe; if any row can't be matched (an order not posted yet, more back than was sold), nothing is recorded and the message lists the rows.

**Search** finds a channel order by its order id and opens the day's batch it came in.

## Reports

- **Sales by channel**: what each channel's posted payouts came to: sales, shipping, refunds, fees and sales tax.
- **Profit by channel**: give each channel a **class** or **location** in its settings (when you use them). Its payouts, orders and returns carry it from then on, so **Profit and loss by class** (or by location) shows each channel's sales, fees and cost of goods sold side by side. Entries posted before keep what they had; reclassify them under **Classes and locations** if you need the past too.
- **Sales tax by state (online orders)**: sales, shipping and tax on channel orders by ship-to state, with what you collected apart from what marketplaces collected.
