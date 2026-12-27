# Estimates, orders, credits and recurring invoices

[Customers and sales](04-sales.md) covers the basic cycle of invoice, payment and deposit. This chapter covers the documents around it: quoting before the sale, taking orders, money received up front, corrections after the sale, and invoices that repeat.

| You want to… | Use |
| --- | --- |
| Quote a price the customer hasn't agreed to yet | Estimate |
| Record an order to deliver and bill later, perhaps in parts | Sales order |
| Bill a job in stages | Progress invoicing (from an estimate or sales order) |
| Take money before the work starts | Retainer |
| Reduce what a customer owes (a return, a goodwill discount) | Credit memo |
| Give money back | Refund |
| Bill the same thing every month | Recurring invoice |
| Charge for costs you paid on a customer's behalf | Billable expenses |
| Pay salespeople a share of what they sell | Sales commissions |

## Estimates

An *estimate* (quote) posts nothing to the books. It's a document you send, and later turn into an invoice.

**Sales → New estimate** (`n` then `e`): choose the customer, set the **date** and optionally **valid until**, add lines exactly as on an invoice, and **Save estimate**. **PDF** and **Email** work as for invoices.

An estimate's status is **Pending** until you mark it **Accepted** or **Declined** with the buttons on its page. After its valid-until date it shows as **Expired**. You can **Edit** it freely until it's invoiced.

If a customer accepted or declined an estimate online and you then change its customer, lines or total, it goes back to **Pending**: they answered a different offer. Changing only the date or message keeps their answer.

An estimate or sales order a salesperson priced past their discount limit shows **Waiting for approval** and can't go to the customer or be invoiced until it's approved: see [Approving discounts](04-sales.md#approving-discounts).

### Turning it into an invoice

On the estimate's page, **Invoice** offers three choices:

- **Everything that's left**: one invoice for the whole estimate. The estimate shows as **Invoiced** (closed).
- **This percentage of every line**: progress billing, for example 30% now. Each invoice bills that share of every line's quantity. An invoice made from an estimate prints where the contract stands: the estimate's total, what was billed before it, and what's left after it.
- **The quantities entered above**: bill only some lines, or part of a line's quantity.

**Retainage**: when a contract holds back part of each progress bill until the job is done, enter the share under **Retainage held** (for example 10). The invoice then takes that share off as a "Retainage held" line, so the customer owes less now, and the money waits in a **Retainage Receivable** account (made the first time). The estimate's page shows how much is held; when the work is done, **Bill retainage** makes one invoice for all of it. The invoices' contract position counts work, not retainage, and says how much is held.

Choose the **invoice date** and **Create invoice**. The estimate keeps track of what's been invoiced, and closes when everything has been. Invoices keep the estimate's prices, so later price changes don't affect them. Tax is worked out again on each invoice.

Once part of an estimate is invoiced it can't be edited any more. Voiding one of its invoices puts those quantities back to be invoiced again.

## Sales orders

A *sales order* records what a customer has ordered, with their PO number, before you deliver and bill it. Like an estimate, it posts nothing. Stock isn't set aside for it unless the company holds stock for open sales orders (on in the wholesale edition; see [Inventory](14-inventory.md#holding-stock-for-sales-orders)).

**Sales → Sales orders → New sales order**: customer, **order number** (its own sequence), **date**, **expected** delivery date, the **customer PO number** and the lines. The customer's PO number is copied into the memo of every invoice from the order ("Your PO …").

Invoice it from its page in the same three ways as an estimate: everything left, a percentage, or chosen quantities, for example only what you've shipped this week. The order is **Open** until everything is invoiced, then **Closed**. If the customer cancels the rest, use **Cancel the rest of the order**. An order can be edited until its first invoice. When stock is held for orders, an open order's page lists anything there isn't enough free stock for, to fill the rest of it.

### Shipping orders and backorders

Each shipment from an order is an invoice: its stock leaves with it, and what isn't shipped stays on the order as a *backorder*. Stock in an order's warehouse goes to the oldest orders first (by order date), so an older order is filled before a newer one.

- An order line in cases (see [Units](14-inventory.md#units-buying-by-the-case-selling-by-the-each)) ships whole cases.
- **Sales → Sales orders** shows each open order's **Stock**: **Ready** (everything it still needs is in stock for it), **Part** (some is; the rest is backordered) or **Waiting** (none is).
- **Pick list** (on the list, or on an order's page) shows what to take off the shelves for the ticked orders, or for every order that can ship something: **By bin**, each warehouse and bin in name order with the item, lot, quantity and orders, and **By order**, each order's lines with what to pick now, what's backordered and where it comes from. Lots are picked oldest first, as the sale takes them. **Print** it for the warehouse, or select **Pick by scanning** to tick an order off [with a phone or scanner](14-inventory.md#picking-orders-by-scanning) and invoice what was picked.
- On the order's page, **Ship and invoice** has **What's in stock for it now (the rest stays on the order as a backorder)** beside the other choices, and an **In stock for it** column. Under **Shipment** you can add **Ship via** (the carrier and service), the **Tracking number** and **Shipping charged**, which goes on the invoice as a **Shipping** line. OpenBook uses your own service or non-inventory product named "Shipping" if you have one, else makes an untaxed one on a "Shipping and Delivery Income" account; tick **Taxable** on it if your state taxes shipping.
- An invoice's page shows **Ship via** and **Tracking**, and **Shipping details** lets you add or change them later (a parcel booked after the invoice, say). They print on the invoice and change nothing in the books.
- To put a packing slip in the box, print the shipment's invoice with a packing slip design (**Print with…**; see [Printed forms](27-printed-forms.md)).
- **Reports → Backorders** lists every order line stock doesn't cover yet, oldest order first, with what's in stock for it and how many days it has waited.

### Drop shipping

When a vendor ships goods straight to your customer, the goods never pass through your warehouse. Tick **Drop ship** under a line's description on the sales order (or on an invoice) for an inventory product; one order can mix lines from your shelves and drop-shipped lines.

- A drop-ship line takes no stock: it isn't held, backordered or put on a pick list, and invoicing it posts only the sale (the cost comes with the vendor's bill).
- On the order's page, **Drop ship** lists what's still to order from vendors. Choose the **Order date** (and a **Vendor for items without a preferred vendor**) and **Make purchase orders**: one purchase order per vendor, at the item's purchase cost, shipping to the customer's shipping address, with the order's number (and their PO number) in its message. The order's page lists them under **Drop-ship purchase orders**.
- The rest happens on the purchase order: see [Drop-ship purchase orders](15-purchase-orders.md#drop-ship-purchase-orders). Invoice the customer from the sales order as usual once the vendor has shipped.

## Retainers and deposits

A *retainer* is money a customer pays before you've invoiced anything. It isn't income yet: OpenBook holds it in a "Customer Deposits" liability account until you apply it to an invoice.

**Sales → Retainers → New** (**Receive a retainer**): customer, amount, date, and **deposit to** (a bank account, or Undeposited Funds to include it in a deposit later). **Receive retainer**.

An open invoice for that customer shows **Apply from a retainer** with each retainer they still hold and its balance: **Apply** pays the invoice from it (up to what the invoice owes) without leaving the invoice.

From the retainer's page you can:

- **Apply to an invoice**: pick one of the customer's open invoices and the amount. The invoice's balance goes down.
- **Refund what's left**, from a bank or card account.
- **Take back** an application or refund, or **Void this retainer** when nothing has been used.

**Reports → Retainer balances** lists what each customer has paid ahead and not yet used or refunded on a date; its total is what Customer Deposits holds for retainers. A customer's statement says how much they have paid ahead, since that money isn't in the balance it shows.

## Credit memos

A *credit memo* is the opposite of an invoice: it reduces the customer's balance and your income. Use it for returns, allowances, or correcting an invoice that's already been paid.

**Sales → Credit memo**: choose the customer, add lines like an invoice (the products returned, or a line for the allowance), and **Save credit memo**. Credit memos share the invoice number sequence.

The credit then sits on the customer's account. Use it by either:

- **applying** it: on an invoice choose **Apply credit**, or **Sales → Apply credit** under Tools to pick the customer's credits and invoices (**Apply oldest first** does it in one step). Applying credit posts nothing new; it just settles the invoice. Applied to the wrong invoice? **Remove** beside it under **Applied to** on the credit memo takes it back: the invoice owes that amount again and the credit is free to use. Vendor credits work the same way.
- **refunding** it (below).

Overpayments work the same way: when a customer pays more than the invoices you apply the payment to, the rest is credit you can apply or refund.

To correct a credit memo, use **Change** at the top of its page: the number, date, lines, tax, location, warehouse and message (the customer stays). Say **Why are you changing it?** and **Save changes**. OpenBook reverses its journal entry on its original date and posts the corrected one, so what's applied and refunded stays with it; each change is listed under **Changes**.

- The new total can't be less than what's already applied and refunded, and the date can't be later than the day it was first applied.
- If it was refunded in a closed period, changing its lines needs the closing date password (the cash basis report spreads the refund over them).
- Returned stock is taken out and put back as corrected, which isn't possible once some of it has been sold again.

Returned goods come back into stock at what they cost when sold. When they won't go back on the shelf (damaged, or the customer kept them), tick **Not back in stock** under the line: the customer is still credited, no stock comes back, and the goods' cost moves from cost of goods sold to **Inventory Shrinkage**. **Drop ship** marks goods the customer sends back to your vendor instead of to you.

## Returns

A *return authorization* (RA) is your agreement that a customer may send goods back: which goods, how many, why, and what they'll be credited. It posts nothing; the credit memo is made when the goods arrive. Returns are numbered RA-1001, RA-1002 and so on.

- **From an invoice**: on the invoice choose **Return goods**. Each product line shows how many were sold and how many can still come back (less what the invoice's other returns cover); enter how many are **Coming back**. They're credited at the invoice's prices, units and tax code, and the tax given back is what the invoice charged, even if the rate or the customer's exemption has changed since.
- **On its own**: **Sales → Returns → New return**, choose the customer and up to five items per save; leave **Price** blank to credit the customer's own price.
- Fill in the **Reason** (required), **Their reference** (their return or PO number), a **Restocking fee (%)** you keep back from the credit, and a **Message to the customer**. With more than one warehouse, **Back into warehouse** says where the goods go.
- **Print** the return for the customer to put in the box: it asks them to write the return number on the outside.

When the goods arrive, open the return (**Sales → Returns**) and fill in **Receive the goods**: for each line, how many go **Back in stock** and how many are **Written off** (damaged; their cost moves to Inventory Shrinkage), and the lot or serial numbers for tracked items. **Receive and make the credit memo** makes the credit memo at the return's prices, with a "Restocking fee" line taking off the percentage (on the item "Restocking fee", posted to "Restocking Fees" income; both are made the first time). Apply or refund the credit as usual.

- Part of a return can come back at a time: each receipt makes its own credit memo, and the return closes once everything has come back.
- **Close the rest of the return** when nothing more will come; one nothing came back on is cancelled instead.
- A return can be edited until goods come back on it. Voiding a credit memo made from it opens the return again. Changing such a credit memo may change its prices, date and wording, but not what came back: void it and receive the goods again.
- Drop-shipped goods go back to your vendor: their credit memo line is drop ship too, so nothing comes into stock. Record what the vendor takes back as a [vendor return](15-purchase-orders.md#vendor-returns).

## Refunds

To pay a credit back, open the credit memo or the payment and choose **Refund**. Enter the amount (up to what's left), **paid from** (a bank or card account), the date and a check number or reference, then **Record refund**.

## Recurring invoices

For invoices that repeat, such as a monthly retainer fee, a subscription or rent you charge, set up a template once: **Sales → Recurring invoices → New**.

- **Name** (for your own list), **customer**, and the lines.
- **Repeat every**: so many weeks, months, quarters or years.
- **First invoice date**, and optionally an **end date** or a number of **times**.
- **Create invoices automatically when due**: OpenBook creates each invoice on its date in the background. Leave it off to have due invoices wait for you on the Recurring page (**Create due invoices**), so you can check them first.
- **Email each invoice to the customer when it's created** (automatic templates).

Month-end dates stay at month end: a template that starts on 31 January bills on 28 or 29 February, then 31 March. Each invoice is taxed with the customer's tax code on its own date. Make a template inactive to stop it. **Make active** passes over the dates it missed; **Make active and catch up** makes them. Changing the schedule only affects what's still to come.

## Billable expenses

When you pay for something on a customer's behalf, such as materials for a job or a travel cost, you can pass it on to them.

1. Enter the bill or expense as usual. If all of it goes to one customer, choose them under **Bill these costs to a customer** on the form (with a markup, or blank for their usual one): every category line is marked billable when you save, and you can skip the next step.
2. Otherwise, on its page, the **Billable to customers and project costs** panel lists its lines. Choose the customer for a line, a markup percentage if you add one, and **Mark** it. With several lines, **Mark them all** bills every line not marked yet to one customer. A markup left blank takes the customer's **Usual markup on costs** (in the **Projects and time** card on their page; none unless set).
3. The cost waits on **Sales → Billable expenses**. When you next create an invoice for that customer, it's listed on the form; tick it to add it as a "Billable Expenses" line.

Voiding the invoice puts the costs back on the waiting list. A bill or expense whose cost has been invoiced can't be voided until that invoice is.

Billable time and mileage work the same way; see [Projects, time and mileage](18-projects-and-time.md#billing-time-mileage-and-expenses).

## Sales reps and commissions

A sales rep is a person on **People and rates** (see [Projects, time and mileage](18-projects-and-time.md)). Once anyone is there, invoices, sales receipts and credit memos have a **Sales rep** (under **More options** in the simple view). It starts as the customer's **Responsible** person; choose someone else, or **Nobody**, on the form or later with **Change**.

Set rates under **Settings → Sales commissions** (accountant): **Add a rate** with the person, the **Rate %**, and if you like an **Item category** with its own rate and a day it **Starts**. A document takes the rate in force on its own date, so a raise is another rate from a new date. The same page says when commission is earned: **When the invoice is paid** (each payment earns its share) or **When it's invoiced**.

Commission counts lines on income accounts, before sales tax and after discounts. Gift cards, deposits and retainage don't count, nor what's written off when commission is earned on payment. A returned payment or a credit memo takes its commission back from the sales rep it names.

**Reports → Sales commissions** shows each rep's documents in a period, the amount counted, the rate, the commission and the run it was paid in. People below the accountant role see only their own.

To pay, open **Sales → Sales commissions** (accountant, with access to purchases):

1. Choose **Earned through** and **Show**. Everything not in a run yet is listed by rep.
2. Leave the people to pay ticked, choose the **Bill date** and **Expense account** ("Commissions" is made the first time, and your choice is remembered), and **Make bills**.

Each rep gets one bill, to the vendor record linked to them on **People and rates**, paid like any bill. Each payment on an invoice is paid in one run only. If a sale is corrected, voided or given to someone else afterwards, the next run makes up the difference; someone left with less than nothing gets no bill, and it comes off what they earn next. Voiding a bill frees its lines for the next run.
