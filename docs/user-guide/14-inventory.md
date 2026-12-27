# Inventory

If you sell goods you keep in stock, make them **inventory** items. OpenBook then tracks how many you have, where, and what they cost, and records the cost of each sale as you make it. Everything here starts from **Inventory** in the menu.

## How inventory works in the books

- **Buying** stock on a bill adds it to an asset account ("Inventory Asset"): it's something you own, not an expense yet.
- **Selling** it moves its cost from the asset account to "Cost of Goods Sold", in the same moment as the sale. So the profit and loss shows each sale's income and its cost together, and the gross margin is right every month.
- **Cost** is worked out first in, first out (FIFO) by default: a sale uses up the oldest stock first, at what that stock cost. You can choose **weighted average** cost per item instead.
- Stock doesn't go below zero unless you allow it. On a new invoice or sales receipt, a line that asks for more than you have says so under its quantity ("Only 0 in stock", with **Add stock**, which opens **Adjust quantities** in a new tab) before you save. If you save anyway, OpenBook refuses and says what to do: enter the bill or an adjustment for the missing stock first, or allow selling more than is on hand (below).

## Inventory items

**New item** with type **Inventory**:

- **Price** and **income account**, as for any item.
- **Inventory asset account** and **cost of goods sold account**: leave them on *Default* to use "Inventory Asset" and "Cost of Goods Sold" (created when first needed).
- **Purchase cost**: the default unit cost for stock added by adjustments.
- **Reorder point**: at or below this quantity on hand the item shows **Low**. [Reordering stock](15-purchase-orders.md#reordering-stock) also counts what's on order and promised, so it can differ.
- **Reorder quantity** and **Preferred vendor**: what [reordering stock](15-purchase-orders.md#reordering-stock) suggests, and whom it orders from. Leave the quantity blank to order just enough to bring it back above the reorder point. A product that **Comes in packs of** (a carton of 24, say) is suggested in whole packs. The preferred vendor is also who a [drop-ship order](09-more-sales.md#drop-shipping) goes to.
- **Minimum order** and **Sold only in whole packs** (below).
- **Costing**: **FIFO (first in, first out)**, or **Weighted average**, which costs every sale at the average of what's on hand.
- **Lot or serial numbers**: none, lots, or serial numbers (below).
- **Barcode**: scanning it into any item picker chooses the item, and [the Scan page](#scanning-looking-a-product-up) looks it up.
- **Selling more than is on hand**: follow the company's setting, or always or never allow it for this item (below).

Once stock has moved, the type, asset account, costing and lot/serial setting are fixed, so the history stays consistent.

### Turning products into inventory products

A product you sold as **Non-inventory** (or a service) can become an inventory product while it has no stock history: change its **Type** to **Inventory product** on its page, or turn many at once from **Sales → Products and services** (tick them, choose **Change ticked items…**, and set **Type** to **Inventory product**; see [Changing many items at once](04-sales.md#changing-many-items-at-once)). They get the default "Inventory Asset" and "Cost of Goods Sold" accounts and FIFO costing; change those on each item's page if you need others.

A converted item starts with nothing on hand. When you change many at once, the review step asks for each one's **Starting quantity** and **Unit cost** (it starts at the item's purchase cost) and a **Starting stock date**. Saving records them as one inventory adjustment, "Batch change", against **Opening Balance Equity** (added for you if you don't have it yet); the list links to it. Leave a quantity blank to bring stock in later with a bill or **Adjust quantities**. Giving starting stock there needs access to inventory adjustments; without it, the page says so and the items are converted with nothing on hand.

Sales made before the change stay as they were: they recorded no cost of goods sold. From the change on, sales take their cost from stock.

## Units: buying by the case, selling by the each

An item's **Unit** (such as "each") is its *base unit*: stock, cost and quantity reports always count in it. Under **Units** on the item's page you can add other units it's bought or sold in, up to 10:

- **Unit**: its name, such as "case" or "box".
- **How many**: how many base units are in one, such as 12. It can be less than one, such as a "half" of 0.5.
- **Price** (optional): the price of one. Blank charges the item's price times how many are in it, so a case of 12 at 1.00 each is 12.00. A lower case price gives a case discount.
- **Barcode** (optional): scanning it into an item picker on a sales or purchase line finds the item and puts the line in that unit. No two items or units can share a barcode.

On invoices, sales receipts, estimates, sales orders and credit memos, and on purchase orders, bills and vendor credits, a line for such an item has a unit choice beside its quantity. The quantity and price (or cost) are then per that unit: "2 case at 11.00" is 22.00 and takes 24 each from stock. Picking a unit puts in its price; automatic prices (price levels, quantity breaks and price rules) move a unit's price by the same share as the item's, and quantity breaks count base units across the document's lines. Documents and printed forms show the unit beside the line, for example "Widget (case of 12 each)", with the unit's barcode in the SKU column.

A unit's size is kept on each line as it was entered, so changing it later only affects new documents. A purchase order in cases is received and billed in cases. Stock held and backordered for sales orders is counted in base units too, and an order in cases ships whole cases. Recurring invoices and the items spreadsheet don't carry units yet: lines made from them are in the base unit.

## Case packs and minimum orders

The pack an item **Comes in packs of** is also its *case pack*. Tick **Sold only in whole packs (the pack is its case pack)** when customers must buy whole cartons, and enter a **Minimum order** (in single units) when there's a least they may order at once.

On the new invoice, sales receipt, estimate and sales order forms, OpenBook adds up each item's lines (in single units, whatever unit each line is in) and warns under the lines, for example "Widget: 30 ordered, below the minimum order of 48, and not whole packs of 24 (next is 48)." It's only a warning: you can still save, for a sample or an exception you've agreed. Credit memos don't warn. The [price list](13-pricing.md#reports) shows each item's case pack and minimum.

## Selling more than is on hand

If you don't keep exact counts, tick **Allow selling more than is on hand** under **Stock** on **Settings → Company details**. Each item's **Selling more than is on hand** setting follows the company or makes an exception: **Always allowed** or **Never allowed**. Items with lot or serial numbers are never sold beyond what's on hand, because each unit sold needs its number. Neither are stock transfers and quantity adjustments.

When a sale (or an assembly build) needs more than you have:

- The sale goes through, and **on hand** goes below zero, for example −3.
- The missing units are costed at the item's **purchase cost** (or, without one, what its latest stock cost, else its average), so the sale still shows its cost of goods sold.
- The next stock that comes in (a bill, a return on a credit memo, a quantity adjustment or a build) fills the shortfall first. If the real cost differs from the estimate, the difference goes to cost of goods sold, and the line says "Sold before it was in stock". It goes on that document's date, or on the sale's date when the document is dated before the sale: then it's a separate journal entry, "Cost correction for stock sold before it was in stock", that follows the document if you change or void it. On cash basis these corrections count as posted, like the cost lines of sales.

If the stock is already in the books with a later date (a sale entered late, dated before the bill), the sale uses it, at what it cost: there's no estimate to correct. On hand can show below zero on a past date until that bill's date.

So on hand, the inventory value and the inventory asset account always agree, and cost of goods sold ends up at what the stock really cost.

A sale whose shortfall has since been filled can't be voided directly, because the stock that came in afterwards is tied to it. Void that bill, return or adjustment first, or enter a credit memo for the return instead. Voiding the bill reopens the shortfall.

## Holding stock for sales orders

A distributor taking orders ahead of delivery needs to know what's still free to sell. Tick **Hold stock for open sales orders** under **Stock** on **Settings → Company details** (the wholesale edition turns it on). Then what an open sales order still has to deliver (its lines less what's been invoiced) is *held* for it, in the order's warehouse:

- **Available** is on hand less what's held. The item's page says how much is held and how much is available, the **Inventory stock status** report shows both for every item, and **Purchases → Reorder stock** counts what's held.
- A new invoice, sales receipt or sales order that wants more than is available lists each such item before you save, for example "Widget: 12 wanted, 10 on hand, 6 held for other sales orders, so 4 free." An invoice made from an order can use that order's own held stock.
- An open order's page lists what there isn't enough free stock for, to fill the rest of the order.
- A bundle holds its parts. Services and non-inventory products aren't held.

It's a warning, not a lock: you can still save, and the sale takes the stock. Nothing is stored either: invoicing, cancelling or closing an order frees what it held at once. Turning the setting off changes nothing in the books.

## Getting stock in

- **On a bill**: add an *item line* with the item and quantity; the line's amount is the cost. See [Vendors and purchases](05-purchases.md#bills).
- **Received on a purchase order**, if your company receives goods into stock before the bill arrives (see [Purchase orders](15-purchase-orders.md)).
- **Starting stock**: when you begin, use **Adjust quantities** with the adjustment account "Opening Balance Equity" (it's offered, and added for you, if you don't have it yet; starting stock always goes there, even if you have another equity account such as Owner's Equity) and each item's unit cost.

## Counting and adjusting

**Inventory → Adjust quantities** after a stock count, breakage or theft:

1. Set the **date** and the **adjustment account** ("Inventory Shrinkage" by default).
2. For each item, the page shows what's **on hand**. Enter the **quantity change**: positive for more, negative for less.
3. For an increase, enter the **unit cost**. A decrease is taken at its FIFO or average cost.
4. **Save adjustment**.

The value of the change goes to the adjustment account. An adjustment can be voided, unless stock it added has since been sold.

To write stock down without losing units (it's gone out of date, or is worth less than it cost), leave **Quantity change** blank and enter the amount in **Write value down by**. The value comes off what's on hand on the date, spread over its purchases by their value, and goes to the adjustment account; the quantity stays. It can't be more than the stock's value then, or than what's left of that stock is worth now, and it goes on a line of its own. Voiding it puts the value back, until some of that stock has been sold, used, moved or adjusted since.

### Counting stock

For a full stock count, **Inventory → Count sheet** prints the **Physical inventory worksheet**: every inventory product with what the books hold in a warehouse and blank **Counted** and **Difference** columns to write in (lot and serial items list each lot).

Then **Inventory → Count stock**: choose the warehouse (when there's more than one), the **count date** and the **adjustment account**, and enter what was counted for each item; leave an item blank to skip it. **Record the count** makes one inventory adjustment for the differences between the counts and the books on that date: stock found comes in at the item's purchase cost, stock missing goes out at its cost. If everything matched, nothing is posted. Items with lot or serial numbers are counted on an ordinary adjustment, lot by lot.

To count with a phone or a barcode scanner instead, see [Counting and moving by scanning](#counting-and-moving-by-scanning).

## Items spreadsheet

To change many items at once, or keep a list outside OpenBook, use **Inventory → Items spreadsheet** (`/inventory/items/import`).

**Download items.csv** gives one row per product or service, inactive ones too. Each row has:

- **Item ID** and **Item** (the name), then **Type**, **Active**, **Description**, **Category** and **Barcode**.
- **Other barcodes**, separated by semicolons. One printed on a unit has the unit after an equals sign: `5012345678900; 15012345678907 = case`.
- Pricing: **Price**, **Purchase cost**, **Quantity breaks** (written like `10: 5%; 50: 8.00`, meaning 5% off from 10 units and 8.00 each from 50), and a **Price level:** column for each per-item price level.
- **Taxable**, the accounts (full name or number), **Cost method**, **Tracking**, **Preferred vendor**, the reorder settings, **Weight** and **Volume** per unit, and **Unit**, **Pack** and **Pack size** (a blank cell clears them; a blank **Pack** clears the size too), **Whole packs only** (Yes or No) and **Minimum order** (blank for none).
- **On hand** in the warehouse you choose.
- A column for each item custom field.

Change it in a spreadsheet, add rows for new items (leave their Item ID blank, and give an **Income account**), save it as CSV and choose the file under **Bring it back**. The page lists every row as new, changed (with each change), unchanged or an error before anything is saved. **Make … change(s)** saves them all, or nothing if any row has an error.

- Rows match items by Item ID, so a changed name renames the item. Without an ID they match by name.
- A column you delete changes nothing.
- A blank cell keeps the type, active, price, purchase cost, taxable, accounts, cost method and tracking, and clears everything else (description, category, barcode, other barcodes, vendor, reorder settings, quantity breaks, level prices, custom fields).
- A changed **On hand** becomes one inventory adjustment dated **Stock changes dated**, against **Inventory Shrinkage** or, for starting stock, **Opening Balance Equity**, by what the cell was changed by: 10 changed to 12 adds two. A blank On hand leaves stock alone. Items with lot or serial numbers are adjusted lot by lot instead.
- Price rules aren't in the file: they cover many items and live under **Pricing**.
- A column OpenBook doesn't have is listed under **Columns OpenBook doesn't have**: tick it to make an item custom field (text) of that name and fill it in from the file. Making custom fields needs the accountant role. One file can make at most 100.
- Preferred vendors that aren't in OpenBook are listed under **Preferred vendors not in OpenBook**; tick **Add these … vendor(s)** to add them by name, or add them under Vendors first.
- An account your chart doesn't have is listed under **Accounts your chart doesn't have**: choose the account that takes its place. Inventory Asset and Cost of Goods Sold are added on first use, so they need no choice.
- A new item's **On hand** below zero comes in as 0, since stock can't start below zero; the page lists those items.

### From QuickBooks Desktop

The items spreadsheet also takes QuickBooks Desktop's item list as it comes. In QuickBooks, open **Lists → Item List**, then **Excel → Export all items**, and save it as a CSV file or a workbook. Choose it under **Bring it back**; the page says **Read as a QuickBooks item list**.

- **Active Status** (Active or Not-active), **Sales Tax Code** (Tax or Non) as **Taxable**, **Account** as the income account, **COGS Account**, **Asset Account**, **Quantity On Hand**, **Cost**, **Price**, **Preferred Vendor** and **Reorder Pt (Min)** are read as their OpenBook fields.
- Inventory parts come in as inventory products, non-inventory parts as non-inventory products, and Other Charge items (delivery, fuel surcharges) as services.
- Sales tax items and groups, subtotals, discounts, payments and fixed assets are **Left out**: sales tax is set up under **Sales tax** (chapter 12).
- Your QuickBooks custom fields (such as **Pack Size**), **MPN** and **Purchase Description** are offered as new custom fields, all ticked to start with. **Tax Agency** and **Accumulated Depreciation** aren't brought in.
- QuickBooks lets stock go below zero; those items come in with 0 on hand and are listed. For the stock that does come in, choose **Opening Balance Equity (starting stock)** under **Count stock changes in**, as for any starting stock.
- A new company's chart usually calls QuickBooks' **Sales** account something else, such as **Product Sales**: choose it under **Accounts your chart doesn't have**.
- Importing the same list again later changes only what changed in QuickBooks.

## Selling

Inventory items go on invoices and sales receipts like any item. When you save, OpenBook takes the stock out and posts its cost. Credit memos for returned goods put stock back, at what it last sold for at cost.

Voiding a sale puts its stock back. Voiding a bill takes its stock out again, which is refused once any of that stock has been sold, so the costs never contradict each other.

## Warehouses and bins

Everyone starts with one warehouse, "Main". To keep stock in several places, add more on **Inventory → Warehouses** (name and address), and **bins** inside a warehouse if you want shelf locations.

Once you have two warehouses, invoices, receipts, credit memos and bills get a **Warehouse** field saying where the stock comes from or goes. Sales take from any bin in the warehouse; receipts arrive outside bins.

**Transfer** moves stock between warehouses and bins. It doesn't change its cost and posts nothing. The item's page shows stock by warehouse, bin and lot.

**Print place labels** on the Warehouses page prints a sheet with a barcode for every warehouse and bin in use. Stick them on the shelves to [move goods by scanning](#moving-goods). A label stays right when you rename the bin.

## Lots and serial numbers

For items tracked by **lot** (batches, with expiry dates) or **serial number** (one per unit):

- **Receiving** (deliveries, bills, adjustments, builds) must name them. Write lots as `A-1 x 3; B-2 x 2`, or one lot alone for the whole line; serials as `S1, S2, S3`.
- **Selling**: name the lots or serials on the line, or leave them blank to take the oldest. The ones actually used are kept on the line and printed on the invoice.
- A warehouse or bin with stock in it can't be made inactive: transfer the stock out first.
- **Expiry dates** for lots are set on the item's page. Automatic picks take the soonest-expiring lot first and skip expired ones. The Inventory page lists lots expiring soon.
- **Find a lot or serial number** on the Inventory page traces it: when it came in, where it went, and what's left.

## Bundles and assemblies

- A **bundle** (kit) is sold as one line with its own price, but takes its components out of stock: a gift basket of three products. List the components and quantities on the bundle's page.
- An **assembly** is something you make from components and then stock: a computer from parts. **Build assemblies** takes the components out at their cost and puts the assemblies in at the total.

On **Build assemblies**, choose the assembly, quantity, date and warehouse, then **Check stock**. It shows what each component needs and how many you could build. Then:

- **Build** them all;
- **Build** what you can now and leave the rest **pending**; or
- **Save all as pending**, to finish later.

Pending builds wait on the Inventory page until you finish or cancel them. They post nothing and hold no stock.

Tick **Build automatically when a sale is short** on an assembly to have a sale build what it's missing from components, as part of the sale.

## Landed costs

Freight, duty and customs charges are part of what stock cost you. **Inventory → Landed cost** adds them on:

1. Enter the **date**, the **amount** and where it **comes out of**: by default "Landed Cost Clearing", where you post the freight bill itself.
2. Choose the **bills** whose goods it belongs to.
3. If the cost belongs to only some of the products on them (duty on one line of a shipment, say), tick those under **Only these products**; with none ticked it goes on all of them.
4. **Spread by** the goods' **value**, **quantity**, **weight** or **volume** (the last two use each product's weight or volume per unit, from its page; every product on the bills needs one).
5. **Post landed cost**.

The part for stock on hand on the landed cost's date raises its cost; the part for stock already sold by then goes to cost of goods sold. A sale dated before a landed cost isn't charged any of it. If stock that was on hand then has since been sold, the cost stays with what's left of that delivery and goes to cost of goods sold as it sells.

## Scanning: looking a product up

**Inventory → Scan** tells you what a barcode is and what you have of it. There are three ways to give it a code:

- **Use the camera** (phones, tablets and computers with a camera): allow the camera when the browser asks, then hold the bars inside the frame. The page beeps and, on phones that can, buzzes: once when the product is found, twice when it isn't. **Light** turns the phone's light on where the phone allows it. **Stop the camera** when you're done; it also stops when you leave the page or lock the phone.
- **A barcode scanner** connected by USB or Bluetooth: scan while the **Barcode** box is selected.
- **Typing** the number under the bars, then **Look up**.

A code on a case can say more than the product: many food, medicine and supply cases carry a **GS1** barcode or square code with the lot, the expiry date and how many are inside. OpenBook reads those too, and shows the lot, when it expires and how much of it you have.

The answer shows the quantity on hand (by warehouse and bin when you use them), what's held for sales orders, what's on purchase orders and the reorder point. A case's barcode also says how many are in it. Costs and prices aren't shown.

**When no product has the barcode**, choose what it is (both need the *standard* role):

- **It's a product we have**: find the product, select **Continue**, say whether the barcode is printed on a single one or on one of its units, and select **Add the barcode**.
- **New product** opens a new product with the barcode filled in, and comes back to the Scan page once it's saved.

**The camera needs an https address.** Browsers only allow a camera on a secure page, so at an address like `http://192.168.1.20:5080` the page says so and offers the other two ways. [Reaching OpenBook from outside](08-users-and-backups.md#reaching-openbook-from-outside) gives it an https address, which works in the office too.

### Other barcodes

A product can have up to 20 more codes, such as another maker's or an old one still on the shelf. They're under **Other barcodes** on the product's page, each with what it's **printed on** (a single one, or one of its units). The Scan page adds them for you. Merging two items moves the barcodes to the one you keep.

The same retail code can be written with 12, 13 or 14 digits (scanners differ in the zeros they put in front). OpenBook treats those as one code. If two of your products already have the same code written differently, the Scan page asks which one you mean.

## Receiving by scanning

Scan a delivery as you unpack it instead of typing what came. Nothing is received while you scan: the list collects what you scanned until someone checks it and finishes it. Scanning needs the *standard* role in inventory, and finishing needs it in purchases.

**Start** in one of three ways:

- On the purchase order, under **Receive goods**, select **Receive by scanning**.
- On a packing slip in the [document inbox](16-document-inbox.md) that has its purchase order chosen, select **Receive by scanning**. The list then also shows what the slip says. A vendor's packing list sent as a [CSV or Excel file](16-document-inbox.md#a-vendors-csv-or-excel-file) works the same way.
- **Inventory → Receive by scanning**: choose the purchase order, or under **Without an order** the vendor (and the warehouse, if you have several), then **Start scanning**.

Starting an order someone is already scanning joins them, so two phones can work on one delivery without counting it twice.

**Scan** with the camera, a barcode scanner or by typing, as on [the Scan page](#scanning-looking-a-product-up). Each scan adds one, or one case when the barcode is on a case. For a full box, scan one, type the count beside the product and select **Set**. The list shows what's **To come** and what's **Scanned**, and says when something is more than ordered or not on the order. If the connection drops, the page keeps the scans that weren't saved: select **Try again** before you leave the page, or **Go on without a connection** ([below](#scanning-without-a-connection)).

**Products with lot or serial numbers** ask for the number: scan or type it, or choose one you've scanned before. When the case's own barcode holds the lot, nothing is asked, and its expiry date is filled in if the lot has none yet. Each lot's count is listed under the product, with **Set** to correct it; a serial number has **Take it off**. If the number can't be read, **Add it without a number**: it's then entered on the vendor's bill.

**A barcode no product has** goes on the list under **Barcodes no product has**, so you can go on scanning. Before the delivery can be finished, **Put it on a product** or **Take it off**.

**Finish** with **Check and finish**. If you can't open that, select **Ready to check**: the delivery appears under **To do** on the home page of people with access to purchases. **Go on scanning** opens it again. **Drop this delivery** throws the scans away.

The check page shows what's missing, which stays on the order as still to come. For anything the order doesn't cover, choose:

- **Keep it**: it goes on a new purchase order for the same vendor, received with this delivery.
- **Leave it out**: it's going back, or doesn't count.

This also comes up when single ones don't make an exact part of the unit ordered, such as 7 from a case of 12. OpenBook receives the whole cases on the order and asks what to do with the 7, rather than rounding them.

For products with lot or serial numbers, the check page lists the numbers scanned, to correct if one was misread. They have to be there for everything received; clear the box to enter them on the bill instead.

Enter the date the goods came and select **Receive these goods**. When there was no order, OpenBook makes one from the scan, so the vendor's bill has something to match. An order made this way says **Made from scanning, check the costs**: its costs come from the vendor's last bill, another vendor's, or the product's purchase cost, so compare them with the bill. When nothing says what a product costs, the page asks for it.

**When stock goes up.** Usually with the vendor's bill. To have goods in stock as soon as a delivery is finished, an accountant turns on receiving into stock in the approval settings ([Receiving goods](15-purchase-orders.md#receiving-goods)). Products with lot or serial numbers received without their numbers come in with the bill, where the numbers are entered.

**For someone who only works in the warehouse**, make a permission set with *standard* in inventory and nothing else, and tick **Hide what items cost** ([Users](08-users-and-backups.md)). They can scan deliveries and pick orders, and never see a cost or a price on those pages.

## Counting and moving by scanning

**Inventory → Count and move by scanning** counts stock, moves it, or takes out what's damaged or used, with the camera, a barcode scanner or typing. Choose what you're doing first, then scan. Nothing changes in stock until you select **Check and finish** and confirm. All of it needs the *standard* role in inventory.

As with deliveries, each scan adds one, or a whole case when the barcode is on a case; type a number beside the product and select **Set** to correct it. A barcode no product has goes on the list, to be put on a product or taken off before you finish. **Drop this list** throws the scans away. Lists not finished are at the top of the page, and anyone with access can go on with them.

Products with lot or serial numbers ask for the number, as on a delivery, and are counted, moved and taken out lot by lot. A count finds which lot is short, and lists lots nobody scanned.

### Counting

1. Under **Count**, choose the **Warehouse** if you have several, and under **Products** one category or **All of them**, then **Start counting**. Starting a count that's already going on joins it, so several phones can count together.
2. Scan what's on the shelves. The page doesn't say what the books hold, so nobody counts to match.
3. **Check and finish** shows each product's **Difference**, what was **Counted** and what's there **By the books**, and what the difference is worth to people who may see costs.
4. **Record this count** makes one inventory adjustment for the differences. If everything matched, nothing is posted.

**Selling can go on while you count.** Each count is compared with what the books held when that product was last scanned, so a sale entered afterwards doesn't matter. Products bought, sold or moved since they were first scanned are marked **Moved during the count**. Look at those again: goods already off the shelf but not invoiced yet look missing. If you recount one and find the same number, select **Set** anyway, which says it was counted now.

A product marked **Adjusted since it was scanned** has had its quantity corrected some other way in the meantime. Count it again before you finish, or it would be corrected twice.

**Products nobody scanned are left as they are**, and listed under **Not scanned**. Tick **None left** only for those you looked for and didn't find: that sets them to zero. A product whose count you set to 0 goes back to this list too, so a mistaken scan never empties a shelf.

A count covers the whole warehouse. When the books have a product in several bins, the check page names them, so you can see whether one was forgotten.

### Moving goods

You need at least two places: another warehouse, or a bin ([Warehouses and bins](#warehouses-and-bins)). Print the labels there first.

Select **Start moving**, then scan the label of the place the goods leave, the goods, and the label of the place they go to. Without labels, open **Choose the places without scanning**. The check page says when you scanned more than the books have there. **Move these goods** makes one transfer.

### Damaged or used

Under **Damaged or used**, choose where the goods are **Taken from** if you have several places, select **Start scanning** and scan them. On the check page enter a **Reason**, choose another **Adjustment account** if it isn't shrinkage (an office supplies expense, say), and select **Take these out of stock**. It makes one inventory adjustment.

## Picking orders by scanning

Scan an order's goods as you take them off the shelves. OpenBook ticks them off, refuses what isn't on the order, and fills in the invoice with what was picked. Nothing leaves stock until the invoice is made. Picking needs the *standard* role in inventory; the invoice needs it in sales.

Start in one of these places:

- **Inventory → Pick by scanning**: choose the **Sales order** (the oldest is first) and select **Start picking**.
- On the sales order, or beside it on the [pick list](09-more-sales.md#shipping-orders-and-backorders), select **Pick by scanning**.

Starting an order someone is already picking joins them, so two people can share it.

1. The products are listed in the order of their bins, each with where to take it and how many. The next to pick are on top.
2. **Scan** each one with the camera, a barcode scanner or by typing. Each scan ticks off one, or a whole case when the barcode is on a case. For many of the same, type the number and select **Set**.
3. A product that isn't on the order, one more than it needs, and a barcode no product has are refused with a message and a different sound, and aren't counted. Put them back.
4. **Invoice what's picked** opens the order at **Ship and invoice** with the picked quantities filled in. Check them, add the shipment details, and select **Create invoice**. What wasn't picked stays on the order as a backorder.

If you can't open the invoice, select **Ready to invoice**: the order appears under **To do** on the home page of people with access to sales. **Go on scanning** opens it again. **Drop this pick** throws the scans away.

- A bundle is picked by its parts. Only whole sets are invoiced, and only whole cases of a line ordered in cases; the page says what's left over.
- Services on the order go on the invoice with the first goods picked. Lines [shipped by the vendor](09-more-sales.md#drop-shipping) aren't picked or filled in.
- For products with lot or serial numbers, the page says which lot to take and asks which you took; the invoice then lists those. It says when the books don't have the lot in that warehouse, and when a lot picked has expired. Parts of a bundle aren't asked about: they take the oldest. An invoice line holds up to 1,000 characters of numbers; for more, invoice the order in parts.

To scan products straight onto an invoice, sales receipt or estimate, see [Scanning products onto a sale](04-sales.md#scanning-products-onto-a-sale).

## Scanning without a connection

Where the connection comes and goes, a phone can keep what you scan and send it later.

**Get the phone ready** once, while it has a connection: open **Inventory → Scan** and select **Scan without a connection**. It keeps the names and barcodes of your products, the names of warehouses and bins, and the lists being scanned, encrypted. It keeps no prices, costs or stock. It's kept up to date whenever you use OpenBook on that phone.

**When the connection is lost** while you're scanning, select **Go on without a connection**: the scans not saved yet come along. Opening a scanning page with no connection brings you to the same place. Then:

1. Under **List**, choose the delivery, count, move or order you were on.
2. Scan as usual. Each product is named, and one with lot or serial numbers asks for its number. A barcode the phone doesn't know is kept and looked up later. **Take it off** removes a scan not sent yet.
3. When the connection is back, the scans are added to the list by themselves, or select **Send now**. Each counts once, however often it's sent.

Scans that couldn't be added are listed under **Needs you** with the reason: a lot number to enter, one of several products to choose, or a product that isn't on the order.

Starting a list and finishing it need a connection. The page needs an https address, as the camera does. A phone that's lost or replaced is on the **Capture** page with the others, under a name starting with "Scanning on": **Remove access** clears what it holds ([Lost phones](26-offline-cli-api.md#lost-phones)).

## Barcode labels

**Inventory → Labels** prints sheets of Code 128 barcode labels (Letter, 3 × 10, 2⅝" × 1") for chosen items, as a PDF. A barcode too long to print with bars a scanner can read (about 25 letters, or more digits, since digits pack two to a symbol) is refused with the item's name: give it a shorter one.

## Reports

- **Inventory valuation**: quantity and value on hand as of a date, per item, or in detail by layer, bin and lot, with a line checking it against the asset accounts. Can be limited to one warehouse.
- **Physical inventory worksheet**: the count sheet (above).
- **Inventory stock status**: on hand, on purchase orders and on sales orders, what's available, and what to reorder, with a suggested quantity.
- **Inventory aging**: the value on hand split by how long ago it came in (up to 90 days, 91–180, 181–365, over a year) and the day each item last sold, the items unsold longest first: where money sits in dead or slow stock.
