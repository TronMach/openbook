# Pricing: price levels, rules and quantity breaks

Every product or service has a **price**, its *list price*. Pricing lets the price on a sale differ from it: some customers always pay less, larger quantities cost less per unit, and promotions run for a while. You set it all up once; OpenBook then works out each line's price as you fill in a sales form.

Set it up on **Sales → Products and services → Price levels and rules** (the second tab of the item list; **Sales → Pricing** opens the same page, and the simple view has **Inventory → Price Levels**). Quantity breaks are on each product's page, and so is the product's price on each level.

## The four tools

| Tool | For | Example |
| --- | --- | --- |
| Price level | A customer's usual pricing | Wholesale customers pay 20% less on everything |
| Quantity break | Volume pricing on one product | Widgets: 10% off from 50, 25% off from 200 |
| Price rule | Promotions and exceptions | 15% off all garden products in May |
| Rounding | Tidy prices after the changes | Round to the nearest .99 |

## Price levels

**Pricing → New price level**. Choose a type:

- **Fixed percentage on every item**: a **percent change**, such as `-10` for 10% off or `5` for 5% more.
- **Per item prices**: a price list for the items you price differently. Every other item keeps its own price.

### One product's price on each level

A product's own page has a **Prices by level** card: one row for each price level, with what its customers pay for this product. For a per item level, type the product's price there, or `10% off` or `2.50 off`, and select **Save prices by level**; leave it blank and the level charges the price before it (the product's own, or the base list's). A level that changes every item by a percent shows its price and can't be typed over. The level's name opens the level, and **Back to the item** there brings you back.

### Per item price lists

A per item list shows only its own items, under **Prices on this list**: the item, the list price, how this list changes it, the price on this list and the **Difference** from the list price, as an amount and a percent. Tick fields under **Show fields** to add columns for the items' custom fields, and type in **Find on this list** to find a line on a long list.

Each line's **Change** is one of:

- **Set price**: the item costs exactly this on the list.
- **Percent off**: this percentage off the item's price, such as `15`. It follows the item's price: raise the price and the list price rises too.
- **Amount off**: this much off each unit, such as `2.50`.
- **Keep price**: the price doesn't change; the line only gives the list's own values of product fields (below).

Product fields shown on sales documents (a **Pack size**, say) have a box on each line: type the value this list's customers get, such as `Case of 6`, or leave it blank for the product's own. Their sales lines start from it ([Custom fields](25-custom-fields-notes-attachments.md#fields-on-a-price-list)).

To add an item, pick it on the empty line at the bottom, choose the change and type the number; another empty line appears for the next. Press **×** on a line to take the item off the list, so it goes back to its own price. Nothing changes until you press **Save prices**.

**Add several** finds items by name, type, category or a custom field's value. Tick the ones you want, choose **Give them** (a set price, a percent off or an amount off) with the number, and press **Add ticked items**. Items already on the list are changed.

For long lists, **Import or export** a CSV file: export, edit in a spreadsheet, import. The file has *Item*, *List price*, *Price* and *Adjustment* columns, then a column for each product field the list can change. Leave *Adjustment* blank for a set price in *Price*, or write `10% off` or `2.50 off`; leave both blank for a line that only gives field values. Items not in the file keep their line. An import is all or nothing.

### Lists based on another list

A per item list can be **Based on** another list, such as "Wholesale plus a few specials for this customer": make a list for the customer, choose **Based on: Wholesale**, and list only the specials. Every other item takes its Wholesale price. The base can be a fixed percentage level too.

- A **set price** on the customer's list replaces the Wholesale price.
- A **percent off** or **amount off** comes off the Wholesale price; the line says so ("off the Wholesale price"). On a list based on nothing it comes off the list price.
- Product field values (a pack size) follow the same order: the customer's list, then Wholesale, then the product.

A list can build on a list that's itself based on another, but no further: at most three lists in a row. A list can't be based on itself or on a list built on it. **Show what it takes from Wholesale** adds the base's lines to the table, greyed, so you see the whole list.

Lines priced through a base say so: "Wholesale (via Smith Special)". A price rule for customers with the Wholesale level also reaches customers on lists based on it; the rule's page names those lists. While other active lists are based on a list, it can't be made inactive; OpenBook names them.

### Customers on a list

A customer has at most one level, chosen on their page (**Price level**) or on the level's page under **Customers on this list**: tick customers to take them off (back to list prices), choose customers in **Add customers** (hold Ctrl, or ⌘ on a Mac, for several) and press **Save customers**. A customer on another list moves to this one.

## Quantity breaks

On a product's page, **Quantity breaks** lists from which quantity a lower price applies: either a **percent off** or a **unit price**. The quantity counts the item across the whole document, so 30 on one line and 30 on another reaches a break at 50. A break never raises the price.

## Price rules

**Pricing → New price rule**:

- **Name**, and **priority**: rules apply one after another, the lowest number first.
- **Price change**: **Change by percent** (`-15` for 15% off), **Change by amount** (`-2` for 2.00 off each) or **Set the price** (the unit price).
- **Items**: which products it covers (none chosen = all).
- **Applies to**: **All customers**, **Chosen customers**, or **Customers with chosen price levels**.
- **Starts / Ends**: the document dates it applies to.
- **Min quantity / Max quantity**: the item's total on the document.
- **Rounding**: the company default, or this rule's own.
- **Exclusive: don't combine with other rules**.

Leave a limit blank for no limit. Make a rule inactive when the promotion is over; it stays on record.

## How a price is worked out

For each line with **automatic price**:

1. Start with the item's list price.
2. Apply the customer's **price level**.
3. Apply the item's **quantity break**, if it lowers the price.
4. Apply the matching **price rules**, lowest priority number first, each on the result of the last. If any **exclusive** rule matches, only the exclusive rules count, and whichever gives the lowest price wins.
5. Never go below zero.
6. **Round**, with the deciding rule's rounding or else the company's, only when something changed the price. List prices are never rounded.

The company rounding is set at the bottom of the Pricing page (accountant role): no rounding, nearest cent, 5 cents, 10 cents, dollar or .99.

## On sales forms

As you choose a customer, items and quantities, each line's rate updates. Next to it you see the list price, what changed it ("Wholesale (-10%) + Spring sale (-5%)"), and the last price you charged this customer for the item.

If you type a different rate, it's kept as you typed it and the line stops repricing. **Automatic price** on the line switches it back.

Each line keeps its list price and where its price came from, so invoices, estimates and receipts can show **You saved** on screen and on the PDF. Turning an estimate or sales order into an invoice keeps the prices it was given; it doesn't reprice.

## Reports

- **Price list**: every item's price for one customer or one price level, as of a date. Handy to send to a customer. **Show: Only prices that differ** leaves out the items at their list price. For a list based on another, **From** names the list each price comes from, and **Compare with: The list it's based on** adds the base's price and measures the change against it. Export it as PDF, Excel or CSV, or email it, from the report's page. For a customer it shows **Your item no.** and **Your description** where they have their own (see [Their item numbers](04-sales.md#their-item-numbers)). Each of an item's other units (a case of 12) has a row of its own at its price, and the **Case pack** and **Minimum order** columns show an item's pack and least order. These columns appear only when some item has them. A customer's page and a price level's page both have a **Price list** button.
- **Discounts given**: how much was taken off list prices, by pricing source or line by line.
