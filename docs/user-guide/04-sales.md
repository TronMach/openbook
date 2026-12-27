# Customers and sales

This chapter covers the everyday sales cycle: you sell something, send an invoice, the customer pays, and you take the money to the bank. Estimates, sales orders, credit memos, refunds and recurring invoices are in [chapter 9](09-more-sales.md), and collections in [chapter 10](10-collections.md).

Everything here starts from **Sales** in the menu.

## Customers

**Sales → Customer** under **Create** (or **New** in the Customer Center, or press `n` then `c`).

- **Display name** is how the customer appears everywhere. It has to be unique.
- **Company, email, phone, billing and shipping address** print on invoices and statements. The email is where invoices are sent. Each invoice, estimate, credit memo and sales receipt keeps the billing and shipping address it was made with, so reprinting one, or the customer opening its link later, shows where it was sent even after they move; documents made before November 2026 show today's address.
- **Credit limit** and **On credit hold** (under **More options**): a new invoice, sales order or estimate for a customer owing that much or more, or on hold, shows a warning. Nothing is refused; it's a prompt to check before selling on credit. A sub-customer billed with its parent follows the parent's.
- **Payment terms** set the due date of their invoices: due on receipt, net 15, net 30 and so on. An **early payment discount** turns them into terms like "2% 10, Net 30": a customer who pays within 10 days may take 2% off.
- **Price level** gives this customer a pricing baseline (see [Pricing](13-pricing.md)).
- **Sub-customer of** puts a job, project or location under another customer, up to five levels. Tick **bill with parent** to have the parent billed and sent statements for it.
- **Tax code** and **exemption certificate** decide the sales tax on their invoices (see [Sales tax](12-sales-tax.md)). When the company has just one tax code, a new customer starts with it; choose **No sales tax** for one who doesn't pay it.
- **Sales territory** (its own card on the customer's page, once there are territories) puts the customer in a territory; see [Sales territories](#sales-territories).

The customer page opens on what they owe and their activity, with **New invoice** and **Receive payment** at the top and the rest under **New ▾** and **More ▾**. Their details are under **Edit details**, and the less used cards (the customer portal, saved card, files, email and texts, who looks after them, their item numbers, merging and erasing) are folded below; **Notes** stay in view. **More ▾** has a **Statement** you can print or email, and a **Price list** of what they pay for each item (see [Pricing](13-pricing.md#reports)).

### Their item numbers

Customers who buy from you on account often have their own number and wording for your products, and want them on your documents. Under **Their item numbers** on the customer's page, choose **Your item** and enter **Their item number**, **Their description** or both, then **Save item numbers** (three blank rows each time; save again for more). Clear both boxes of a row to remove it.

- A new line for the item on their invoices, sales receipts, estimates, sales orders and credit memos starts with their description instead of yours, and shows "Their item no." under it on the form.
- Printed documents show their number: in a **Your item no.** column when the design has one ([Printed forms](27-printed-forms.md)), otherwise after the description ("Widget · Your item no. AC-7").
- A sub-customer uses its own numbers, else those of the customer it's billed with.
- Their purchase orders read into the [document inbox](16-document-inbox.md) match these numbers to your items too. Balances on the customer and vendor lists take off unused credit, so they match the aging reports and statements.

**Sales → Customers** opens the **Customer Center**: the list and one customer side by side, with every transaction they have; see [The simple view](28-simple-view.md#customer-vendor-and-item-centers). Its **More ▾** has the plain list as a table with totals, and the spreadsheet import. **Products and services** opens the **Item Center**, which does the same for items.

A customer with unpaid invoices or a recurring invoice still running can't be made inactive; once those are settled or stopped, **Make inactive** removes them from the pickers.

To add many at once, use **Import customers from a spreadsheet** (under **More ▾** in the Customer Center, or **Import CSV** on the customer table) with a CSV file or an Excel workbook (.xlsx; its first sheet is read) of names, emails, phones and addresses. As with every import, you get a preview first and nothing is added until every row is good. Customers that already exist are skipped.

### Sales territories

Territories are optional, for a sales team sharing customers: a salesperson whose permission set reaches only their own customers also reaches every customer in the territories they cover ([Setting up a salesperson](08-users-and-backups.md#setting-up-a-salesperson)). **Sales → Sales territories** lists them with how many customers each has and who covers it; add one under **Add a territory**. On a territory's page:

- Rename it, or untick **Active** to switch it off. A territory with customers in it stays active until they're moved.
- **Covered by** names the people covering it. Choose them on **Projects → People**: edit the person and tick the territories under **Sales territories they cover**.
- **Customers in this territory**: tick customers to take them out, or choose more under **Add customers** (hold Ctrl, or ⌘ on a Mac, for several) and **Save customers**. A customer is in at most one territory, so one in another territory moves to this one.

A customer's own page has a **Sales territory** card for the same choice. A sub-customer without a territory of its own goes with its parent's (the card says **As above: North**), and one billed with its parent always goes with the parent's. Territories, the customers in them and who covers them need **Accountant** level in sales (or the accountant or admin role); who covers what is saved with the person, so it needs **Accountant** level in projects as well. A salesperson limited to their own customers sees their customers' territories but changes none. Each change moves access at once and is in the audit log: the territory's own **History**, the customer's, and the person's for what they cover.

### Merging duplicates

When the same customer was entered twice, open the one to get rid of and use **Merge into another customer…** at the bottom of its page: choose the customer to keep, tick the box to confirm, and **Merge**. Everything the duplicate had (invoices, payments, estimates, orders, credits, time, notes, files and custom field values) moves to the one kept, and the duplicate is made inactive with "(merged)" after its name. If the one kept has no sales territory (of its own or its parent's), it takes the duplicate's. Bank accounts remembered from their scanned checks move to the one kept too. Amounts and accounts already posted don't change, and the audit log records the merge. It needs the accountant role and can't be undone.

A customer with sub-customers can't be merged until they're moved; two customers that each have something only one may have (each a project, say) can't be merged either. Vendors merge the same way from the vendor's page (bills, payments, expenses, purchase orders, and items that name it as their preferred vendor), and services and non-inventory products from the item's page (two items of the same type; inventory products, bundles and assemblies keep their own stock histories and can't be merged).

### Erasing personal details

When someone asks for their data to be erased, an admin can do it once you're done with them. Make the customer (or donor) inactive, then use **Erase personal details…** at the bottom of their page. The page lists what is erased, what stays and why, and anything to settle first: unpaid invoices, credit, retainers or deposits not used yet, pending estimates, open sales orders, active recurring invoices or gifts, unpaid pledges, active grants, an open project, or active sub-customers. Type the name to confirm. It can't be undone.

- **Erased**: the name, company, email addresses, phone, mobile number and agreement to texts, addresses and notes; the notes, files and custom fields on the record; who emails and texts about them and their documents went to and what they said; their portal and document links; their place in a household (which is then named after a member still in it); and what they typed on the giving page. Lists and reports show a placeholder such as "Erased customer 4F2A91". Scheduled emails not sent yet are cancelled.
- **Kept**: documents with their amounts, numbers, memos, files and the addresses printed on them, posted journal entries, and the sales tax exemption certificate's number, because tax law makes you keep them; and the audit log, which can't be changed. Backups and exports made before still have the old details. Save a copy of an exemption certificate attached to the customer first: it's erased with the other files.

Vendors are erased the same way from the vendor's page, tax ID and bank account included. A vendor tracked for a 1099 can't be until that's switched off, since you have to keep those details for years. An erased record can't be changed, made active again or merged.

## Products and services

Every line on an invoice that charges something names a *product or service* (an *item*). The item sets the line's description, default price and the income account the sale goes to.

**Sales → Products and services → New item** (or `n` then `t`):

- **Name**, **Description on sales forms** and **Price** (up to 4 decimal places; line totals round to the cent).
- **Type**:
  - **Service**: work you do (consulting hours, a repair).
  - **Non-inventory product**: something you sell but don't count (a part bought for one job).
  - **Inventory product**: something you stock and count. OpenBook tracks quantity on hand and its cost, and posts the cost of what you sell. See [Inventory](14-inventory.md).
  - **Bundle (kit)** and **Assembly**: items made of other items, also in [Inventory](14-inventory.md#bundles-and-assemblies).
- **Income account**: where sales of the item are credited, for example "Consulting Income" or "Product Sales". A service or non-inventory item can use an *other current liability* account instead, for money taken now for something given later.

**Category** (optional) groups products and services into lines such as "Mugs" or "Consulting"; earlier categories are suggested as you type. **Reports → Sales by category** adds up sales by it. **Weight per unit** and **Volume per unit** (optional, in whatever units you use throughout) let a landed cost such as freight be spread by weight or volume. **Unit** (optional: each, kg, hour) says what one of it is. **Comes in packs of** and **Units to a pack** (a carton of 24, say) make reorder suggestions come in whole packs, and printed purchase orders say how many packs a quantity is.

**Variants**: for a product that comes in sizes or colours, open it and fill in **Variants** at the bottom of its page: each option's name (**Size**) and its values separated by commas (**S, M, L**), up to three options. **Make variants** adds a product for each combination you don't have yet, such as "T-shirt - M / Red", with the original's details, price and quantity breaks (not its barcode); each then has its own stock and can be changed on its own. The original's page lists its variants, and a variant's page links back. **Reports → Sales by style** adds each product's variants up under it. Bundles and assemblies don't take variants, and a product that has variants can't be merged into another.

**Gift cards**: add an other current liability account such as "Gift Cards Outstanding" and a service item "Gift card" on it (not taxable). Selling a card (on a sales receipt or invoice) credits that account: it's money you owe in goods, not income. When the card is spent, add the same item to that sale with a quantity of **-1** at the card's value: it comes off the total and off what you owe. A card can pay for all of it: the receipt or invoice then comes to 0.00, with nothing to deposit or collect. The account's register shows what's outstanding. Cards sold through a sales channel's payouts aren't split out yet. Type the card's number in the line's description each time ("Gift card 0001", "0001 redeemed"): **Reports → Gift card balances** then shows each card's sales, redemptions and what's left on it as of a date (tick **detail** to include used-up cards).
- **Barcode** (optional): scanning it into any item picker chooses the item. It can have [more than one](14-inventory.md#other-barcodes).
- **Taxable**: whether sales tax applies.

Items can be imported from a CSV file or an Excel workbook (.xlsx) too, and **Inventory → Items spreadsheet** takes either back with your changes.

### Finding and exporting items

The list shows 100 items at a time; **Search** looks through every item (name, barcode, description or category) and the page numbers below the list keep your search. The **Type** box above the list shows one type only (for example **Non-inventory product**); tick **Show inactive** to list inactive items too, then **Show**. **Export** downloads every product and service, inactive ones included, as a spreadsheet (CSV): the same file as **Inventory → Items spreadsheet**, which takes it back with your changes.

### Changing many items at once

1. On **Sales → Products and services**, tick the items to change. The box at the top of the list ticks every item on this page, so search or choose a **Type** first to tick, say, every non-inventory product and nothing else. When the list has more than one page, **Tick all … that match** beside the button takes every item the search and type match, on every page, straight to the next step. The bar above the list counts what's ticked.
2. Choose **Change ticked items…**.
3. Choose what to change on all of them; anything left on **Leave as it is** stays as each item has it:
   - **Type**: service, non-inventory product or inventory product.
   - **Income account**.
   - **Category**: put them all in one, or take them out of theirs.
   - **Price**: give them all the same price, or raise or lower every price by a percentage (10 raises it by 10%, -5 lowers it by 5%; new prices are rounded to the cent).
   - **Taxable** and **Active**.
4. **See what will change** lists every item with what changes. Nothing is saved yet.
5. **Change … item(s)** saves them all together, and the list says how many changed. Each change is in the audit log like an edit on the item's own page.

Items that can't take the change are listed with the reason and left as they are; the others are still changed. That happens to:

- bundles and assemblies, whose type changes on their own page, with their components;
- inventory products whose stock has already moved (bought, sold or adjusted): their type is fixed;
- an item that is a component of an assembly, which must stay an inventory product;
- an item whose sales go to an other current liability (a gift card, say), which can't become an inventory product.

If someone changes one of the items between **See what will change** and saving, nothing is saved: open the list again and start over.

Turning products into inventory products, with the stock you have now, is in [Inventory](14-inventory.md#turning-products-into-inventory-products). Changing items needs the standard role.

## Invoices

An *invoice* records a sale the customer will pay for later. It increases what they owe you (accounts receivable) and records the income. A new invoice, like every new sales document, is kept as a draft while you type until you save it; see [Unfinished documents](02-finding-your-way.md#unfinished-documents-drafts).

**Sales → New invoice** (or `n` then `i`):

1. Choose the **customer**. Their terms fill in the **due date**, and their tax code is selected. Someone new? Type the name and choose **+ Add "name"**: a small box takes the name, email and address and you carry on with the invoice. Products and services work the same way on a line (for something you keep in stock, add it under **Items**, which asks about stock and costs). Bills, expenses and purchase orders do this for vendors.
2. The **invoice number** is suggested (the next in sequence, keeping any letters before the digits and their zeros: after INV-0042 comes INV-0043); change it if you need to. If someone else saves an invoice with the suggested number while yours is open, yours is saved with the next one; a number you typed yourself is refused if it's already used. Invoices and credit memos share the sequence, so a number used by either is refused for the other. Set the **invoice date**.
3. Add lines. For each, choose a **product or service**, then the **quantity** and **rate**. The rate fills in from the item's price, or from the customer's price level or a price rule when they apply; type a different rate to override it. The product list shows each product's price for the chosen customer beside its name, so you can see what a line will start at before choosing it. A line with only a description and no item is a note. Product fields marked for invoices (a **Pack size**, say) show on the line as soon as you choose the product, filled in from it; change them for this line if this sale is different ([Custom fields](25-custom-fields-notes-attachments.md#filling-them-in)). A blank line always waits at the end: choosing a product on it adds the next one, and it's left out when you save. **Add discount** adds a discount line above it.

   By keyboard: type part of a product's name and press `Enter` to choose it and go on to the quantity; the arrow keys move between lines (`↑`/`↓`) and boxes (`←`/`→`, once you're at the edge of the text). `Ctrl` + `D` copies a line under itself, `Alt` + `↑`/`↓` moves it, `Ctrl` + `Delete` removes it, `Ctrl` + `E` changes its product (below), and `Ctrl` + `Enter` saves. Numbers are typed as you write them in your region (`12,5` or `12.5`); the arrow keys and the mouse wheel never change them. Bills, purchase orders and journal entries work the same way ([Finding your way](02-finding-your-way.md#keyboard-shortcuts)).
   To fix the product itself while you're on the invoice (a price that went up, a better description, its pack size), use the pencil **✎** beside the product, or `Ctrl` + `E` on the line. A panel opens over the invoice with the product's name, description, sales price, category, income account, tax setting, its custom fields and whether it's active; **Open the full item page** opens the rest in a new tab. **Save** changes the product for every document from now on: lines at the automatic price follow the new price, and with **Also update this line** ticked this line takes the new description, tax setting and fields too. If someone else changed the product since you opened the panel, nothing is saved: close it and open it again. The pencil is greyed out if your role can't change products. Sales receipts, estimates, sales orders and credit memos have it too.
4. Add **discount** lines if you need them: a percentage of the item lines above it, or a fixed amount.
5. Sales tax is calculated from the tax code and shown under the subtotal. Each product line's **Tax** box starts from the product's setting and can be changed for that line; the box in the column heading sets every line (see [Sales tax](12-sales-tax.md)).
6. Optionally write a **message to customer**, which prints on the invoice.
7. **Save invoice** (or `Ctrl` + `Enter`).

If the connection drops while you're typing (a laptop asleep, the server restarted), nothing is lost: what you've typed is kept as a draft on the server, and the new form offers it with **Continue it** or **Start fresh** (see [Unfinished documents](02-finding-your-way.md#unfinished-documents-drafts)).

If the customer has billable expenses, time or mileage waiting to be invoiced, they're listed on the form: tick the ones to add.

### Scanning products onto a sale

On a new invoice, sales receipt or estimate, open **Scan** above the lines and scan with the camera, a barcode scanner or by typing the number. Each scan adds a line, or one more to the line that's already there; a barcode on a case adds a case on a line of its own. Prices, tax and discounts work as when you choose the product yourself, so a customer's own prices apply once the customer is chosen. A barcode no product has adds nothing, and the page says so.

### Sending it

The invoice page has **PDF** (open or print it) and **Email**. Email opens the message beside a live preview of what the customer will see: change the wording, add copies, choose the design, send a test to yourself, then send it now or schedule it with **Send later**. See [Email](29-email.md). Before the first email, an administrator sets up **Settings → Email**: choose **Send with an SMTP server** and fill in your email provider's server details (the page lists them for Gmail and Microsoft 365; Gmail needs an *app password*), or **Save to a folder instead of sending** to try things out (nothing reaches the customer; each message is saved as an `.eml` file in the `mail` folder beside the company file, on OpenBook Desktop `Documents\OpenBook\mail`, and the page names the folder). **Send test** checks it works.

How the PDF looks (layout, logo, font, footer, and which customers or documents get which design) is set in **Settings → Invoice and form designs**; see [Printed forms](27-printed-forms.md).

### Fixing a mistake

**Change** at the top of an invoice opens it for correcting: the number, dates, lines, tax, location, warehouse and message. Say **Why are you changing it?** and **Save changes**. The invoice keeps its number and everything attached to it (payments, credits, emails, notes, files). Behind the scenes OpenBook reverses the invoice's journal entry on its original date and posts the corrected one, so reports read as if the invoice had always been right, and the journal still shows what it was. Each change is listed under **Changes** on the invoice, with who made it and why.

- The customer can't change: to bill someone else, void the invoice and enter a new one.
- If part of the invoice is paid, credited or written off, the new total can't be less than that.
- If part of the invoice is written off or paid from a retainer, its date can't move later than that write-off or retainer. Void the write-off or the retainer's application first.
- Lines billed from a sales order or estimate, and billable expenses, time and mileage, stay as they are (void the invoice to bill them again).
- Changing an invoice dated in a closed period needs the closing date password. So does changing which income an invoice paid in a closed period counts as, because cash-basis reports spread payments over the invoice's lines.

### Copying an invoice

**Copy** at the top of an invoice starts a new one with the same customer, lines, prices, tax, location and message, dated today with the next number. Change anything before saving. Billable expenses, time and mileage aren't copied (each is billed once), nor are lots of stock (they're picked again). Estimates, sales receipts and sales orders have **Copy** too.

To cancel an invoice instead, open **Void this invoice** at the bottom of its page (it's folded shut; **More ▾ → Void** opens it too) and give a reason. Voiding records an opposite entry on the same date, so your reports come out as if the invoice had never been entered, while the record of both stays. An invoice that has a payment or credit applied can't be voided until that payment is voided or the credit is removed (**Remove** beside the invoice on the credit memo's page; for credit left on a payment, change the payment). To reduce what a customer owes without changing the invoice, issue a **credit memo**.

## Batch invoicing

**Sales → Batch of invoices** makes the same invoice for several customers at once, such as a monthly fee or membership dues:

1. Choose the **invoice date**, an optional **message** and the lines. Leave a line's price on automatic to price it for each customer (their price level and any price rules); type a price to charge everyone the same.
2. Tick the **customers** (**Find** narrows the list; **Choose all shown** ticks them all).
3. **Preview** shows each customer's invoice: number, due date (from their terms), tax (from their tax code) and total.
4. **Make … invoices** makes them all. If any one can't be made (an inactive item, a closed period), none are, and the message says which customer.

Afterwards each invoice links to its page; **Print them** opens **Sales → Print**, where you can choose them by date.

## Receiving payments

When a customer pays an invoice, record it with **Receive payment**: on the invoice page, or **Sales → Receive payment** (`n` then `p`). From the invoice page the form opens with that invoice paid in full; change the amount if they paid part of it.

1. Choose the **customer**. Their open invoices are listed, and named under **Amount received**.
2. Enter the **amount received**. It's applied to the oldest invoices first, taking any early payment discount they qualify for, and the line under the amount says what it pays ("Pays invoice 1001 in full.") and any credit left over. Change the amounts against each invoice if the customer said otherwise, or use **Pay in full** on a row.
3. Set the **payment date**, the **reference / check no.** and, if you like, the **payment method** (cash, check, card, bank transfer or other).
4. Choose **Where does the money go?**:
   - **Hold it to deposit with other payments (Undeposited Funds)**, the default when your chart has it, if you'll take several payments to the bank together. They wait there until you make a deposit, below.
   - **Straight into** a bank account if the money went straight in, such as a bank transfer.
5. **Save payment**. When the money is held, the payment's page says how much is waiting to be deposited, with **Deposit now**.

A pile of checks in the mail? **Sales → Scan checks** (or **Scan checks** on the **Receive payment** page) reads a scan or photo of each one (several files at once, a scanner's PDF a page at a time, and several checks on one flatbed page each on their own): the payer, check number, date, amount (checked against the amount in words), memo and bank. The picture of the check is kept as the record of it; of the payer's account number only the last four digits are kept. OpenBook suggests who sent each check (by the account it came from, the name, then the address) and which open invoices it pays. **Record payment** beside a check opens this page filled in from it: today's date (the check's own date goes in the memo), the amount applied to the suggested invoices, the check number as the reference, **Check** as the method, into **Undeposited Funds**. Check it against the picture shown above the form and **Save payment**: the picture is attached to the payment and the check leaves the list. An upload of several checks opens its own list, with totals of what was read against what's recorded; **Next to check** opens each one's form in turn and saving comes back to the list. When you take them to the bank, **Checks scanned today** on **Make deposit** ticks them ([Making deposits](#making-deposits)). Without Claude a check is read on this computer: only the printed parts, and you type the amount. The same check scanned twice is set aside, and the form says so and refuses to save a copy of a check already recorded or waiting; a routing number that fails its check digit is flagged as probably misread. See [Checks from customers](16-document-inbox.md#checks-from-customers), [Reading checks on this computer](16-document-inbox.md#reading-checks-on-this-computer), [Copies of a check](16-document-inbox.md#copies-of-a-check) and [A stack of checks](16-document-inbox.md#a-stack-of-checks).

If the amount is more than the invoices you apply it to, the rest stays with the customer as a **credit**, which you can apply to a later invoice (**Apply credit** on the invoice) or refund.

To correct a payment, for example one applied to the wrong invoice, open it and use **Change**: the amount received, date, **Deposit to**, reference, memo and how much goes to each invoice (the customer stays). Say **Why are you changing it?** and **Save changes**. OpenBook reverses the payment's journal entry on its original date, posts the corrected one and settles the invoices again; each change is listed under **Changes** on the payment.

- Credit from the payment that you applied to an invoice later keeps its date.
- If part of the payment was refunded, at least that much has to stay unapplied.
- Once the payment is in a bank deposit, matched to a bank feed line or taken online, the amount and **Deposit to** account stay (and an online payment's reference too); how it's applied can still change.
- A payment reconciled at the bank can't be changed, as it can't be voided.

### When a payment comes back

A check that bounces, or a transfer the bank reverses, isn't voided: the payment happened, and so did its deposit. Open the payment and fill in **The payment came back**:

- **Came back on**: the date on the bank statement.
- **The bank's fee**, if it charged one, and the account it goes to (**Bank Service Charges** unless you choose another).
- **Why it came back**, for example "insufficient funds".

If the return is on your bank's feed, you can record it there instead: see [Reviewing imported transactions](06-banking.md#reviewing-imported-transactions).

**Record the returned payment** takes the money (and the fee) out of the bank it was deposited to on that date, takes back any early payment discount, and makes the invoices it paid owed again from that date. Agings and statements on earlier dates still show them paid; the statement lists the return as its own line. Any credit the payment left with the customer is gone. On the cash basis the income comes off on the day it came back. To charge the customer a fee for it, make an invoice.

The payment shows **Returned by the bank**, with the picture of the check open on its page if it was recorded from a scanned check, and can't then be changed, voided, refunded or applied; nor can its deposit be changed or voided. If it was recorded by mistake, **Take the return back** puts everything as it was, unless one of its invoices has been paid another way since. A payment still waiting in **Undeposited Funds** never reached the bank: void it instead.

## Making deposits

If you received payments into Undeposited Funds, record the trip to the bank: **Banking → Make deposit** (the button shows how many are waiting).

1. Choose the bank account in **Deposit to** and the **date**.
2. Tick the payments that went into this deposit, so the total matches the deposit slip or the line on your bank statement.
3. If less (or more) reached the bank than the payments add up to, use **Add a fee or other line** under **Fees, cash back and other money**: **Take off** a card processor's fee or cash kept back, to an expense such as merchant fees, or **Add** money from elsewhere. So a processor that pays out 970.00 for 1,000.00 of card payments makes one deposit of 970.00, matching the bank line.
4. **Save deposit**.

When the waiting payments were made different ways, **Tick only** buttons above the list tick just the cash, the checks or the card payments, since those usually reach the bank separately. Payments and gifts recorded from scanned checks are marked **Scanned** in the list, and **Checks scanned today** ticks just the ones whose checks were scanned today: the pile you're taking to the bank. When some scanned earlier are still waiting, **Every scanned check** ticks all of them.

On a deposit's page, **Deposit slip** opens a PDF to take to the bank, printed in your company's default form design: each item with its check number (or other reference), who it's from and how it was paid, then the cash total, the check total with how many checks, any fees or other money, and the deposit total. A check scanned into OpenBook gives its number even if the payment's reference was left blank. **Reports → Deposit detail** lists every deposit in a period with what went into it.

A deposit with scanned checks in it shows them under **Scanned checks** on its page: each check's picture, number, payer and amount, with a link to its payment (or gift). The picture is the one kept on the payment, so it shows to people who can open the payment; others see what was read. Take the paper checks to the bank (or deposit them with your bank's own app) as usual: OpenBook doesn't send pictures of checks to a bank.

This way your bank account in OpenBook shows one deposit for the whole amount, just as your bank statement does, which makes reconciling easy.

To correct a deposit (a payment left out, or one that didn't go in after all), open it and use **Change**: tick or untick payments, change the date, account or memo, say **Why is it changing?** and **Save change**. Payments you untick go back to waiting. The deposit keeps its page, files and notes, and each change is listed under **Changes**. A reconciled deposit can't be changed, and one matched to a line from your bank feed keeps its account and total.

## Sales receipts

A *sales receipt* is for a sale paid on the spot: a shop sale, a card payment taken at the counter. It records the sale and the money together, with no invoice to pay later.

**Sales → Sales receipt** (`n` then `r`): choose the customer (optional for walk-in sales), add lines like an invoice, choose **Where does the money go?** (held in Undeposited Funds, or straight into a bank account) and **Save sales receipt**.

To correct a sales receipt, use **Change** at the top of its page: the customer (or none), number, date, deposit account, reference, lines, tax, location, warehouse and memo. Say **Why are you changing it?** and **Save changes**. As with invoices, OpenBook reverses the receipt's journal entry on its original date and posts the corrected one, and lists each change under **Changes** on the receipt.

- Once the receipt is in a bank deposit, its total and **Deposit to** account can't change (the deposit moved that amount); other changes are fine. Void the deposit first to change them.
- A receipt whose money is reconciled at the bank can't be changed, as it can't be voided.
- Stock sold on the receipt is put back and taken again, so there must be enough on hand for the corrected quantities.

## Approving discounts

A salesperson's permission set can have a **discount limit** ([chapter 8](08-users-and-backups.md#permission-sets)): how far below the customer's own price they may sell without asking. A quote (estimate) or sales order they save past it shows **Waiting for approval** beside its status, on its page and in the lists, with the lines past the limit: "Line 1 (Widgets): 2 at 80.00 is 20% below Acme's price of 100.00". Until it's approved it can't be printed for the customer, emailed, texted, queued for printing, offered in the customer portal or invoiced, and a **View** link sent before shows "This link doesn't work any more".

**Sales → Discount approvals** lists everything waiting, oldest first, and the home page's to-do list counts it. It needs **Accountant** level in sales (or the accountant or admin role) and no discount limit of your own. Open the quote or order, or decide on the approvals page:

- **Approve** (a note is optional): it can go to the customer and be invoiced at those prices.
- **Send back** with a note saying what to change. The salesperson sees it on their home page (**Quotes and orders sent back to you**) and on the document, changes the prices and saves it again: within their limit it needs no approval; still past it, it waits again.

To set up a salesperson with a discount limit, their own customers and costs hidden, see [Setting up a salesperson](08-users-and-backups.md#setting-up-a-salesperson). Whoever saved the prices can't approve them. An approved quote saved again with the same prices stays approved; with a deeper cut it waits again. If the salesperson saves the quote or order again while you have it open, **Approve** and **Send back** do nothing and say it was changed after you opened it: open it again and look at the new prices. Saved by someone without a limit, a document needs no approval. The audit log (**History** on the document) shows who saved the prices, who approved or sent them back, the note, and every line's price.

An invoice or sales receipt a salesperson makes directly past their limit is refused instead (it would post at once), and so is a change to an invoice or receipt that cuts a price further.

## Where it shows up

- The **Sales** page lists recent invoices, payments, receipts and refunds; filter by kind with the links above the list. Each list shows 100 at a time, the newest first, with page numbers below; the **Search** box searches the whole list (number, customer, reference, memo or amount) before it's cut into pages. For one customer's history, use the **Customer Center**.
- **Reports → A/R aging** shows who owes what and how overdue it is.
- The customer's page and **statement** show their account at any date.
- The **profit and loss** report shows the income.
