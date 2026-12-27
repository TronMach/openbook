# The document inbox and receipt capture

Paper and PDFs arrive all day: vendors' invoices, customers' purchase orders, packing slips, quotes, checks from customers, till receipts. Instead of typing them in, upload the file. OpenBook reads it, fills in what it can, and lets you check it before anything is posted.

## Two places to upload

| Upload to | For | Becomes |
| --- | --- | --- |
| **Purchases → Receipts** | Till receipts and card slips for things already paid | An expense |
| **Document inbox** (from Sales or Purchases) | Vendor invoices, customer purchase orders, packing slips, vendor quotes | A bill, a sales order, a received delivery, a purchase order |
| **Sales → Scan checks**, or the document inbox | Checks from customers and donors | A customer payment (or a gift, for nonprofits) |

## How files are read

By default everything is read **on your own server**; nothing leaves it.

- **CSV and Excel files** from a vendor are read by their columns: see [A vendor's CSV or Excel file](#a-vendors-csv-or-excel-file).
- **PDFs** with text in them (most PDFs made by accounting software) and **text files** are read directly.
- **Photos and scans** need an OCR program, Tesseract, installed on the server and configured by whoever runs it. Without it, photos are kept but not read, and you fill in the details yourself.

For the document inbox, an administrator can also switch on **reading with Claude** on **Settings → Document reading**: tick **Let documents be read by Claude**, enter an Anthropic API key (stored encrypted), and keep the suggested model unless you have a reason not to. Claude reads photos, scans and unusual layouts much better than the server's own reader. Once this is on, files are sent to Anthropic unless the uploader unticks **Read it with Claude** for that upload, and uploads through the API unless they say `claude=false`. If Claude can't read a file, OpenBook falls back to reading it on the server and says why.

However a file is read, check the result against the document before you post it.

## Receipts

**Purchases → Receipts → Upload receipts**: choose a photo or PDF, or several at once (up to 10). OpenBook keeps the file and tries to read the vendor (vendors you already have are recognized by name), the date, the total and the tax.

Open the receipt to **Record as an expense**: check the **vendor** or **payee**, choose **paid from** (the card or bank account), the **category**, **date** and **amount**, then **Record expense**. The receipt file is attached to the expense. The text that was read is shown below the form so you can compare.

**Type in a receipt** is for a paper receipt you'd rather not photograph: fill in the same fields (and a photo if you like) and **Record expense** records it straight away. It's listed with the others as **Typed in**. If a refused form comes back, choose the photo again.

When trucking settlements are turned on, a receipt's page also offers **Record it as a trucking receipt**, which keeps the gallons, the state and the truck as well; see [Trucking settlements](33-trucking-settlements.md).

**Dismiss** a receipt that isn't an expense or was entered already, for example because it also arrived through a bank import. If the same file was uploaded before, the receipt's page says so, with a link to the earlier one.

## The document inbox

Upload a file, or several of the same kind at once (up to 10), and say **what it is**: vendor invoice, customer purchase order, packing slip or vendor quote. **Upload and read**. One file opens straight away; several are listed in the inbox to check one by one, with **Next to check** on each page.

On a purchase order's page, **upload the vendor's invoice** and **upload the packing slip** open the inbox for that order: what's read is matched to the order unless the document names another one.

Open it from the inbox to see the file beside what was read:

- **Vendor** or **customer**: matched by name. If the document names someone not on your list, it says so; choose the right one.
- The **number** (invoice number, their PO number, slip number), **dates**, **subtotal**, **tax**, **shipping** and **total**.
- **Our purchase order**: on vendor documents, the PO number they quote is matched to yours, ignoring prefixes ("PO-1004" finds 1004).
- **Lines**, each with code, description, quantity, unit (on vendor documents), unit price and amount, and the **item** it was matched to: by barcode, name, the PO's line, or a code you taught it before.

Correct anything wrong and **Save**. If the lines don't add up to the total, OpenBook warns you to look for a missed or misread line. When the document is made into a bill, order or receipt, OpenBook remembers the item on each coded line as that vendor's or customer's product code, so next time it matches by itself (lines you removed, and documents you dismiss, teach it nothing). The vendor's or customer's page lists what it has learned under **Their product codes**; **Forget** one that points at the wrong item.

Before you enter it, the page warns when the document may already be in the books: the same file uploaded before (to the inbox or as a receipt), a bill from the vendor with the same invoice number, or one for the same total within two weeks of its date. Dismiss it if it's a copy.

Documents waiting to be checked and receipts waiting to be recorded are listed on the home page's to-do list.

**Read again** (with Claude or on the server) replaces the fields, including your corrections. **Dismiss** removes a document from the inbox; **Put it back in the inbox** restores it.

### A vendor's CSV or Excel file

Many vendors send orders, invoices, packing lists or price lists as a spreadsheet. Upload the file to the inbox like any other document (.csv or .xlsx; save an old .xls as .xlsx first). OpenBook reads it on your own server, one line per product, up to 200 products in a file. Split a longer one and upload the parts.

The first time, OpenBook asks you to **Choose the columns**:

1. Check that **The headings are** on the right row. If not, choose the row and **Show with these headings**. Choose **Nowhere: the first row is a product** for a file without headings.
2. Choose the **Vendor**.
3. Say which column is the **Vendor's code**, **Barcode**, **Description**, **Quantity**, **Unit (each, case)**, **Cost of one** and **Line total**. Leave what the file doesn't have as **Not in the file**. Packing slips don't ask for costs.
4. **Read the file**. This replaces the document's lines; the number, dates and totals you typed stay.

With a vendor chosen, OpenBook remembers the columns. Their next file with the same headings is read by itself and is put on that vendor. If two vendors' files have the same headings, it can't tell whose the file is and asks again. **Change the columns** on the document's page corrects a choice.

Totals, rows without a product and rows with a quantity of zero are left out, and the page says how many. It also says which rows have a figure it couldn't read. If a spreadsheet cut a barcode short (it shows as 1.23E+11), the barcode is left out: set that column to text in the spreadsheet and save it again.

**Units.** When the file says **CS**, **case**, **BX** and so on, the line keeps that unit, and OpenBook works out how many single ones it is from the product's own [other units](14-inventory.md). If the product has no such unit, the line says so and can't be entered until you add the unit on the product or clear it on the line. A case is never counted as a single one.

### Making products from the lines

When a vendor's document has lines for products you don't have in OpenBook, its page shows **Lines without a product**. Choose the product on the line if you have it under another name. For new ones, **Make products…** lists them to check:

- **For all of them**: the **Type**, **Category**, where **Sales go to**, what **A single one is called**, whether to charge sales tax, and a **Markup on cost (%)** that sets each selling price. Without a markup, prices are left at zero to enter later.
- For each: untick it if you don't want it, and check the **Name**, **Barcode** and **Cost**.
- **How many in one** case, for a line bought by the case. Fill it in to count stock in single ones: OpenBook works out the cost of one and adds the case as a unit. Leave it blank to count the product by the case.

**Make these products** makes them all together, or none if one is refused (a name or barcode that's already used, say). They're put on their lines, with the document's vendor as their preferred vendor. You need access to the Sales area, where products are kept.

## Checks from customers

Upload a scan or photo of each check a customer or donor sent you under **Sales → Scan checks** (also on the **Receive payment** page), or in the document inbox as **Check from a customer**. Away from your desk, photograph it on a phone instead: see [From a phone](#from-a-phone). Checks are read best with Claude, which an administrator switches on first. Without it, or when you untick **Read them with Claude**, or when Claude can't read one, the check is read on this computer instead: see [Reading checks on this computer](#reading-checks-on-this-computer). A pile of checks can go in one upload: see [A stack of checks](#a-stack-of-checks).

OpenBook reads the **payer** as printed in the corner and their **address**, the **check number**, the **date**, the **amount** in figures and in words, the **memo** line, the **bank** and the numbers along the bottom (the routing number and the payer's account number). OpenBook then works out who sent it and what it pays (see [Who sent it and what it pays](#who-sent-it-and-what-it-pays)).

- The **amount in words** is checked against the **amount in figures**. If they don't agree, the page says so and the amount is left blank: type it from the check. If only one of them could be read, it's kept with a note to check it.
- Only the **routing number** and the **last four digits of the payer's account number** are kept. The whole account number is never stored, shown, or sent anywhere: OpenBook keeps a scrambled fingerprint of it, which it can only use to recognise the same account on a later check. If the account was misread, type the whole number under **Payer's account number** and **Save**; again only the last four digits are kept.
- The **picture of the check stays attached as the record of it**, as it was uploaded, account number and all. Anyone who can open the document inbox can see it, so keep that in mind when deciding who can.
- The **routing number** is checked against its last digit, which every real routing number's other digits decide. When it doesn't fit, the page says it was probably misread: compare it with the bottom of the check. It's only a warning; you can still save and record the check.

### Reading checks on this computer

When Claude doesn't read a check, OpenBook reads it on this computer, sending nothing anywhere. It reads less, and less surely:

- **Only the printed parts** are read: the payer and address, the check number, the date, the memo line, the bank and, when the check is printed rather than handwritten, the amount. A scan or photo needs an OCR program (Tesseract) set up by whoever runs OpenBook; without one nothing is read and you type the check's details.
- **The amount is never taken from it.** Handwriting is often misread, so the page asks you to **type the amount** from the check (it says what it seemed to be, to help). The **Receive payment** form asks for it too.
- **The numbers along the bottom** are printed in a special magnetic-ink font that needs its own trained data, which OpenBook doesn't come with. Unless whoever runs OpenBook has added it, the routing and account numbers are left blank: type them from the check if you want OpenBook to recognise the payer's account next time (only the last four digits are kept, as above).
- **One check a page.** Only Claude tells apart several checks on one flatbed page; such a page read on this computer is taken as one check, so scan them one to a page or read them with Claude.

**Read again on this computer** on the check's page reads it this way again (it replaces the details, including anything you corrected).

### Copies of a check

OpenBook refuses to take the same check twice:

- **The same file** uploaded again is refused, with a link to the check it made the first time (unless every check from it was dismissed). The same file twice in one upload is left out the second time.
- **The same check** scanned again (a second scan, a photo from a phone, another page of the same pile): when its check number, the account it's drawn on and its amount are the same as a check already waiting or recorded, the new one is kept but **set aside** (dismissed), with a link to the first. A check read on this computer has no amount until you type it, so it's caught then: the check's page lists the first, and recording it is refused.
- A copy put back in the inbox still can't be recorded while the first is waiting or recorded: record the first, or dismiss it. If the first one's payment (or gift) was voided, the check can be recorded again.

### Who sent it and what it pays

The **Suggested** card on the check's page, and the **Suggested** column of **Sales → Scan checks**, say who OpenBook thinks sent the check and what it pays. Nothing is recorded until you save the payment.

**Who sent it.** OpenBook tries, in this order:

1. **The account it came from.** Once you've confirmed who sent a check from an account, the next check from the same account is theirs, whatever name is printed on it.
2. **The name** printed on the check, against each customer's name and company name. Capitals, punctuation, middle initials, titles such as "Mrs." and endings such as "Inc." don't matter, and either name on a joint check ("John and Mary Smith", "John Smith or Mary Smith") counts.
3. **The address** printed on the check, against each customer's billing and shipping address ("St" and "Street" are the same; the ZIP code must agree when both have one).

When exactly one active customer fits, they're chosen for the check. When several do (two customers with the same company name, say), OpenBook lists them all and chooses none: the address is used to tell them apart if it can, and otherwise you **Choose** the right one. Choosing a customer, or saving the check's details with a customer, remembers the account as theirs (the card says which one, by its last four digits), so their next check is recognised by it. One account can be remembered for several customers, such as a parent paying for two children; then their checks list both.

**What it pays.** Once the customer and the amount are known, OpenBook matches the amount to their open invoices, in this order:

1. **One invoice for exactly that amount.** If an early payment discount still open today makes it exact, the discount is taken. If several invoices are for that amount, the one the memo names is suggested, otherwise the oldest, and the card says how many there were.
2. **The invoice number in the memo** ("Inv #1043"): the invoices named there are paid first, then the rest, oldest first.
3. **Invoices that add up to exactly the amount**, looking at the oldest invoices first, with early payment discounts where that makes it exact.
4. **Otherwise the oldest invoices first**, as **Receive payment** spreads an amount, with anything left over as a credit for the customer.

Someone who sees only their own customers is only ever offered their own customers and invoices.

For nonprofits, see [Checks from donors](23-nonprofits.md#checks-from-donors).

### A stack of checks

Choose up to 10 files at once. Each can be a photo, a scan of one check, a PDF from a scanner's feeder or a flatbed scan holding several checks:

- **A PDF of several pages** (up to 30) is read a page at a time, and each page is its own check. A longer PDF is refused: split it and upload the parts.
- **A page holding several checks** (laid side by side or one under another on a flatbed scanner) gives a check for each, top to bottom and then left to right. Each check's page shows the whole page with that check outlined and the rest dimmed; the file is kept as it was scanned.
- **The back of a check** (the endorsement, with no payer or amount) is attached to the check before it, so scan each check's front and then its back if you keep backs. Its page then shows **The back** under the check. A back with no front before it isn't treated as a check: it's set aside (dismissed) and the upload says so. If it was really a check's front, open it, **Put it back in the inbox** and fill it in.
- **Blank pages**, such as the empty backs a two-sided scanner makes, are left out, and the upload says which.

Uploading from **Sales → Scan checks** then opens the upload's own list: every check in the order it came, who it's from, the amount read and whether it's recorded. Totals at the top show how many checks were read and for how much, how many are recorded and for how much, and what's still to record; when a check was recorded for another amount than it was read as, the list says so. **Next to check** opens the next check's **Receive payment** form (or gift form) filled in; once it's saved you're back on the list for the next one. On a check's own page, **Next to check** goes to the next check of the same upload, and **The upload** opens the list. **Recent uploads** on **Sales → Scan checks** lists the latest uploads of several checks.

Uploading the same file again is refused (see [Copies of a check](#copies-of-a-check)); once every check from it is dismissed it can come again, and its checks then show as possible copies of the same check before (the same page and place on it), not of the others in the file. When reading with Claude isn't switched on, each page of a PDF is read on this computer as one check.

### From a phone

On the capture page (**Time → Capture on a phone**, see [chapter 26](26-offline-cli-api.md#capturing-work-on-a-phone-even-offline)), choose **Check**, then take a photo of the **Front of the check** and, once it's endorsed, of the **Back of the check** if you keep backs, and **Save**. It works without a connection too: the photos wait on the phone and are sent when it's back online.

- The two photos arrive as **one check**, read like a scan: the front is read, and the back is kept beside it as **The back**, since the phone says which side is which. It then waits under **Sales → Scan checks** to be recorded like any scanned check.
- Fill the picture with the check, flat on a dark surface and sharp, so the numbers along the bottom can be read. Photos larger than a check needs are made smaller on the phone so the two go together; one check per pair of photos.
- The same rules apply as for a scan: the same photo sent twice is refused, and a check already scanned (at the desk, say) is set aside as a copy. Either way OpenBook's **Capture** page says why: a refused one waits under **Needs attention**, and a set-aside one is listed under **Entered, with a note**, with a link to the check. Only the last four digits of the payer's account number are kept, as for a scan; the photos stay on the check as its record, and leave the phone once they've arrived.
- Photographing checks needs what scanning them needs (receiving payments, and not seeing only your own customers); otherwise the photo waits on OpenBook's **Capture** page with the reason.

### Recording it

**Record payment** on the check's page (or beside the check on **Sales → Scan checks**) opens **Receive payment** already filled in from the check, with the picture of the check above the form:

- the **customer** suggested (or the one you chose for the check);
- **Payment date**: today, the day the check reached you. The date written on the check goes in the **Memo**, with the check's own memo line;
- **Amount received**: the check's amount, applied to the invoices suggested, with any early payment discount;
- **Reference / check no.**: the check number, and **Check** as the method;
- **Deposit to**: **Undeposited Funds**, where it waits for the deposit.

Check it against the picture and change anything you need to: choose another customer and the amount is spread over their oldest invoices instead. Nothing is recorded until you **Save payment**. Saving attaches the picture of the check to the payment, marks the check done (its page then links to the payment), and remembers the account the check came from as the customer's. Save any changes to the check's own details on its page first: the form is filled in from what's saved there. If the connection drops, the saved draft of the payment remembers which check it records.

Anyone who can receive payments can record checks from **Sales → Scan checks** and see their pictures there, even without the document inbox; someone who sees only their own customers can't record scanned checks, as checks come from anyone who pays.

The payment's page shows **The scanned check**: what was read and the picture. If the bank returns the check (**The payment came back**), it's shown open at the top, ready to compare with the bank's notice.

Take the checks to the bank as usual: OpenBook doesn't send pictures of checks to a bank. When you do, **Banking → Make deposit** has **Checks scanned today** to tick just them, and the deposit's page and slip list each check with its number and payer; see [Making deposits](04-sales.md#making-deposits).

**Read again with Claude** replaces the fields with a new reading, including your corrections.

## Bills by email

Vendors can send their invoices straight to OpenBook, or you can forward them. Give OpenBook a mailbox of its own, such as bills@your-company; then an administrator fills in **Settings → Bills by email**: the IMAP server, user name and password (for Gmail an app password; for Microsoft 365 or Outlook.com choose **Microsoft's sign-in** and follow the steps on the page), and ticks **Read bills from this mailbox**. A message too damaged to read is passed over and stays in the mailbox; until the next check, the page says so.

Every 10 minutes the PDFs, scans and photos in new messages go into the document inbox as vendor invoices, read and matched like an upload, marked with who emailed them. Nothing is posted: each waits for someone to check it. Mail already in the mailbox when it's connected is left alone, the same file twice is taken once, small pictures (logos in signatures) are left out, and OpenBook only reads the mailbox, so messages stay where they are. **Check now** looks straight away.

Under **Only from**, list the addresses or domains whose mail is read; blank takes attachments from anyone. Who an email says it's from can be made up, and false invoices by email are common, so check every document as carefully as one that came by post. When reading with Claude is switched on, **Let Claude read what arrives** decides whether emailed files are sent to it.

## Turning a document into a transaction

The bottom of the page offers the next step for its kind:

- **Vendor invoice → Enter the bill.** With a matched PO, lines for the PO's items bill the order (with the usual 3-way match, see [Purchase orders](15-purchase-orders.md)); other lines are added as extras. Without a PO, inventory items go in as item lines and the rest as category lines; choose a **category** per line or a **default category**. Tax and shipping go to the accounts you choose in **Sales tax to** and **Shipping to**. The bill is refused if the lines, tax and shipping don't add up to the total.
- **Customer purchase order → Make the sales order**, with the customer's PO number and their prices (or your automatic prices where they didn't give one).
- **Packing slip → Receive the goods** on the matched purchase order, on the date you choose.
- **Vendor quote → Make the purchase order.**

The file is attached to the new record, and the document is marked done with a link to it.
