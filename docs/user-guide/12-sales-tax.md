# Sales tax

OpenBook works out sales tax on invoices, sales receipts, estimates and credit memos, keeps track of what you owe each tax agency, and records the payments when you file. Set it up on **Sales → Sales tax**.

**Starting out:** until you have an agency, the page's main button is **Add your tax agency**: type who you pay (for example "Georgia Department of Revenue"), the rate and how often you file, and select **Start charging sales tax**. OpenBook makes the agency, the rate and its tax code in one go. If you said **I charge sales tax** at setup, **Set your sales tax rate** is the first step under **Getting started** on the home page, and new invoices and sales receipts say "No sales tax is being charged yet" with a link here until a rate exists. **Nexus thresholds (when to register in a state)** is beside it.

## How it fits together

- An **agency** is who you pay: a state's department of revenue, a city, a county. Each agency gets its own liability account (under "Sales Tax Payable"), so you always know what you owe it.
- A **rate** is one percentage paid to one agency, for example "Texas state 6.25%".
- A **tax code** is what you put on a sale. It charges one or more rates together, for example "Austin" = state 6.25% + city 1% + transit 1%. Each rate makes a code of its own when you create it; add a code to combine rates.
- Each **customer** has a default tax code (where you deliver to them decides the rate), and may be **exempt**.
- Each **product or service** is taxable or not.

## Setting up

1. **Add an agency**: its **name**, how often **you file** (monthly, quarterly, twice a year or annually; this sets the period OpenBook suggests you report) your **permit or account number** with it, and how many days after a period ends its return is due (**Returns due**, 20 unless you change it).
2. **Add its rates**: **name**, **rate (%)** (up to four decimals) and **paid to** (the agency). When a rate changes on a set date (a state raising its rate on January 1), open the rate and add it under **Rate changes**: **From** the date and the new **Rate (%)**. Documents dated from then charge the new rate and earlier ones the old, even when entered later, so a back-dated invoice or credit memo gets the rate of its date. The tax shown while you fill in a form uses today's rate; the saved document uses its date's. Leave **Also make a tax code that charges just this rate** ticked unless you'll only use it combined with others.
3. If you charge several rates together, **add a tax code**, give it a name, and tick its rates. They print in the order they're listed there.
4. On each **customer**, choose their **tax code**. New invoices, receipts and estimates for them start with it.
5. On each **product or service**, tick **Taxable** if sales tax applies to it.

When a rate changes, edit its percentage. The new rate applies to documents from then on; existing ones keep the rate they were charged, even when you change them later: the tax is worked out again on the lines you change, at the rates and exemption the document had. Choosing a different tax code on the document uses that code as it stands now.

## Finding the rate at an address

A customer's rate depends on where you deliver: the state, the county, and often the city and a transit or school district. In the 20 states that publish free rate files (Arkansas, Georgia, Iowa, Kansas, Michigan, Minnesota, Nebraska, Nevada, North Carolina, North Dakota, Ohio, Oklahoma, South Dakota, Tennessee, Utah, Vermont, Washington, West Virginia, Wisconsin and Wyoming), OpenBook finds it for you. Open **Sales → Sales tax → Rates by address**.

1. Under **Bring in a state's files**, follow the link to the states' download page and download two files for your state: the newest **rate file** (its name has an R after the state, like GAR2027Q1) and the newest **boundary file** (a B, like GAB2027Q1).
2. Choose both, zipped or not, and select **Bring them in**. The lookups then happen on your own computer; no customer's address is sent anywhere.
3. Make sure you have an agency for the state, with its **State** filled in (GA, for example). OpenBook only makes tax codes for a state where you have one, because you collect its tax only once you're registered there.
4. **Customers in these states** lists each active customer with an address there: the code and rate they're charged now, and the rate at their address. Those that differ start ticked. Select **Give the ticked customers their tax code**. OpenBook makes the rates and the code it needs, such as "Atlanta, GA", and uses the same one for the next customer there.

**Look up an address** shows what applies at one ZIP code, jurisdiction by jurisdiction. **Make its tax code** adds the code without giving it to a customer, for a one-time sale.

Good to know:

- **Type the last four digits of the ZIP code when you have them** (30303-1234). One ZIP code can cross a county or city line. When it does, the page says so and shows the lowest and highest rate, and leaves that customer unticked until the address has the four digits.
- The customer's shipping address counts, else the billing one. It has to end in the state and ZIP code, like Atlanta, GA 30303.
- The files have codes, not names, so a rate is called "GA county 121" until you rename it. Renaming it is fine: OpenBook remembers which jurisdiction it's for.
- **Each quarter**, the home page's to-do list says when your files are from an earlier one. Bring in the new ones the same way. A rate that changed gets the new percent from its date under **Rate changes**, and the page lists what changed. Invoices already made keep theirs.
- The general rate is used. A lower rate on groceries, and rows that go by street address instead of ZIP code, aren't.
- In a state without these files, type its rates as above.

## On sales

When you choose a customer, their tax code is selected in the form's **Sales tax** field (it only appears once you have tax codes). Change it for one sale if you need to, for example delivery to a different place, or choose **No sales tax**. An exempt customer's form says so; if their certificate has expired, it warns you and tax is charged. Each product line has a **Tax** box that starts from the product's setting; untick or tick it to change that line only (the product stays as it is). A line that differs from its product says so under the box (*item: not taxable*). The box in the **Tax** heading ticks or unticks every line at once. The column is there even before a tax code is chosen: the boxes are kept and count once one is. On invoices, sales receipts and credit memos, when the tax should be a different amount than OpenBook works out (it has to match a customer's or a marketplace's figure, say), type it in **Tax amount** under the tax lines; it's shared between the code's rates the same way. Leave it blank to have it worked out. A typed amount stays when you change the document later as long as the taxable amount stays the same; change the lines and it's worked out again unless you type it again.

OpenBook adds the tax under the subtotal: taxable lines, less their share of any discounts, times the code's combined rate, rounded once, then split among the rates. Invoices and PDFs show one tax row per rate.

### Exempt customers

On the customer's page, enter their **exemption certificate number**, the **reason**, the date it's **valid from** (if it doesn't cover earlier sales) and the **expiry date**. While it's valid, their sales are taxed at zero and reported as exempt. A certificate that covers only some states: type their two-letter codes in **For states** (for example `TX, OK`). Only the rates of agencies with those states are left at zero, so set the **State** on each agency (cities and counties too); the other states' tax is charged as usual, and the printed form shows both. Attach the certificate itself to the customer under **Attachments**. The Sales tax page lists every exempt customer.

A project or other sub-customer billed with its parent is covered by the parent's certificate.

## What you owe

The **Sales tax** page lists each agency with **Owed today** and the **period to file**. Once a period ends, the home page's to-do list shows **Sales tax returns to file** for each agency with tax owed for it, with the next due date (marked urgent once it's past), until the payment for that period is recorded, or the return is recorded as filed. A return you missed stays on the list when the next period ends, for up to a year, with its own amount.

To keep a record of what you filed, use **Mark filed** beside the agency once you've filed its return: the date you filed, the tax the return reported and the agency's confirmation number. The period then shows "filed", the return leaves the to-do list, and it's listed under **Returns filed** (posting nothing; **Remove** takes a record entered by mistake away). **Tax reported** starts as the tax charged in that period, so change it if your return said something else. Pay the tax as usual with **Pay**.

**Earlier returns not filed yet** appears above the agencies when a period before the last one still has tax to pay and no return noted as filed. Each has its own **Pay** and **Mark filed**. A payment counts for the period it was made for; one entered another way, such as a journal entry, counts for the oldest period first.

**Reports → Sales tax liability** shows, for a period, each agency and rate: total sales, non-taxable, exempt and taxable amounts, and the tax. Use it to fill in your return. Credit memos are subtracted. **Selling into other states**: **Sales tax → Nexus thresholds** keeps each state's economic nexus threshold (the sales a year, and a number of transactions where the state has one) as you get them from the state or your adviser. **Reports → Sales by state** sets all your sales against them: invoices and receipts less credit memos, by the customer's shipping address (else billing), and sales channels by the state shipped to. A state past its threshold over the last twelve months with no tax agency set up for it shows on the home page's to-do list. OpenBook doesn't know the states' rules.

If your state lets you report on the **cash basis** (tax when you're paid), choose **Cash** for the basis: each invoice counts in proportion to what was paid on it in the period (a payment the bank took back comes off in the period it came back, and a credit memo applied to the invoice changes what's paid from the day it's applied, not a period before), sales receipts count on their date, credit memos count as they're refunded, and what's owed is what you've collected less what you've paid.

## Use tax on things you buy

When you buy something to use yourself and the seller charges no sales tax (an out-of-state website, say), most states want the tax from you instead: use tax. On a bill, an expense or a vendor credit, tick **We owe use tax on this** and choose the tax code under **Use tax at**. The one you used last comes first. OpenBook works the tax out on the expense and fixed asset lines at the code's rates on the document's date. Type another amount under **Use tax** if your state's figure differs.

- The tax is added to those lines' accounts, in proportion, and owed to the code's agencies. What you owe the vendor, the check and the vendor's 1099 don't change.
- Don't tick it for stock you bought to resell. Item lines received into stock are never taxed, and a bill with nothing else on it is refused.
- On a vendor credit the tick is **Take back use tax we recorded on this**, for something returned.
- It shows as **Use tax** under each agency on the **Sales tax liability** report, on the date you bought it, whether or not the bill is paid and whichever basis you choose. Paying the agency pays it along with the tax you collected.
- Voiding or changing the document takes it along. Recurring bills and expenses, lines added from the bank feed and bills from purchase orders don't offer it: for those, change the bill or expense afterwards (not a bill from an order) and tick it there.

## Paying the tax

When you file, record the payment: **Pay** on the agency's row (or **Sales tax → Pay sales tax**). While a return is waiting, the **Sales** page shows **Pay sales tax** beside its title. The amount starts at what's left to pay for the period, and a period with a payment recorded says **paid** on the Sales tax page.

1. Choose the **agency** and **for the period ending**. The amount starts as what was owed on that date.
2. Set the **payment date**, **paid from** (bank account) and **amount paid**.
3. Add adjustment lines if the return had them:
   - **Discount or credit**, such as a timely-filing discount the state lets you keep, to an income account.
   - **Penalty or interest**, to an expense account.
4. Add a **check number or confirmation** and **Record payment**.

The payment clears that much of the agency's liability. To correct one, void it from its page; the tax is owed again. Payments already reconciled at the bank can't be voided.

## Sales through channels

Tax that Amazon, Shopify and other sales channels report comes in with their payouts. To have it owed to the right agency, enter the state on the agency's page as the channel writes it (**State**, such as `TX`). When a payout posts, tax on lines shipped to that state goes to that agency's account: it shows as owed on **Sales tax** and in the liability report as **Online sales**, and paying the agency clears it. Tax a marketplace collected and paid itself nets to nothing there. A tax line in the payout that gives no state but names its order takes the state from the channel's imported orders. Payouts posted before a state's agency was set up keep their tax in the channel's tax account: on the channel's page, **Move sales tax on posted payouts to the states' agencies** moves it with one entry per payout on the date you choose (the bank isn't touched, and voiding a payout takes its move back).

Tax with no state in the report, or for a state with no agency, stays in the channel's own sales tax account. **Sales tax by state (online orders)** shows the figures by state to file from.

## Turning things off

Rates, codes and agencies are made inactive, never deleted. A rate still used by an active code, or an agency with active rates, can't be made inactive until those are, and a code can't be while active customers use it: give them another code first. Changing a document that was charged under an inactive code keeps its tax.
