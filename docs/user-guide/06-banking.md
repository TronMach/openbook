# Banking

The **Banking** page lists your bank and credit card accounts with their balances and what's waiting for review. From here you record money in and out, bring in your bank's statements, and reconcile.

To add an account, select **Add a bank or card account** at the top of **Banking**: it opens a new account with the type *Bank* already chosen (pick *Credit card* for a card). Setup makes Checking, Savings and a credit card for you; rename them or add your own. **Positive pay (check list for your bank)** is under **Tools**.

## Recording transactions by hand

Money spent or received and new deposits are kept as drafts while you type until you save them; see [Unfinished documents](02-finding-your-way.md#unfinished-documents-drafts).

Each account on the Banking page has:

- **Check / payment** (on a card: **Card charge**): money going out. See [Expenses](05-purchases.md#expenses). A check number already used on the account (by a check, bill payment or refund) is pointed out and the button turns into **Save anyway**, since a repeated number is usually a slip.
- **Deposit** (on a card: **Card credit**): money coming in that isn't a customer payment, for example an owner's contribution, a loan, interest or a refund. Choose who it's from and the category (account) for each line.

On both, a blank line always waits at the end: choosing a category on it adds the next one, and it's left out when you save. The line keys work as on an invoice: `Enter` in the category box chooses and goes on to the amount, the arrows move between lines and boxes, `Ctrl` + `D` copies a line, `Alt` + `↑`/`↓` moves it and `Ctrl` + `Delete` removes it ([Keyboard shortcuts](02-finding-your-way.md#keyboard-shortcuts)).

**Transfer** (at the top of the Banking page, once you have two or more accounts) moves money between your own bank accounts, or pays a credit card from a bank account. It isn't income or an expense.

For customer payments, use **Receive payment** and **Make deposit** ([Customers and sales](04-sales.md)), not Deposit, so the invoice is marked paid.

### Correcting a transaction

To correct a check, payment, card charge, deposit or card credit, open it (from the register) and use **Change**: the vendor, payee, date, check number or reference, location, memo and category lines. Say **Why are you changing it?** and **Save changes**. OpenBook reverses its journal entry on its original date and posts the corrected one, and lists each change under **Changes** on the transaction. The account stays the same: to move it to another account, void it and record it again.

- A reconciled transaction can't be changed, as it can't be voided (see [Reconciling](#reconciling)).
- A transaction added from the bank feed, or matched to a feed line, keeps the bank's amount; categories and the rest can change.
- A check that's been printed, or sent to the bank in a positive pay file, keeps its amount, payee and check number.
- Lines marked billable to a customer stay as they are, in their place; remove the mark first to change one.
- A **transfer** has its own Change page: the from and to accounts, amount, date and memo. If a bank feed line stands for it, the amount and accounts stay.
- The over/short of a petty cash count can't be changed: void the count's transaction and count again.

**Copy** on a check, expense or deposit from the bank starts a new one in the same account with the same payee, vendor, lines and memo, dated today (a check gets the next check number). It's handy for regular payments that aren't worth a recurring template.

## Importing your bank statement

Download transactions from your bank's website and import them, instead of typing each one.

1. On the Banking page, select **Import** on the account.
2. Choose the **statement file**. OpenBook reads:
   - **OFX, QFX or QBO** files (often called "Quicken", "Money" or "QuickBooks Web Connect" downloads). These are the most reliable.
   - **CSV** files, with a date, a description and either one amount column or separate money-out and money-in columns. Lines some banks put above the column headings (the account name, a balance, the dates covered) are skipped. A file without headings (Wells Fargo's) is read by what its columns hold, and the page says so. Amounts without a sign take it from a column that says debit or credit, or from "DR" or "CR" after the amount.
3. **Check how the file was read.** For CSV files OpenBook shows which columns it used, how it read the dates and which sign it took as money out. If every date in the file would make sense both month-first and day-first, it says so; check a few dates against your statement. Amounts it can't read with certainty are flagged rather than guessed.

   If a column was taken for the wrong thing, select **Choose the columns yourself**: say which is the date, the amount (or money out and money in), the one that says debit or credit, the description, the check number and the memo, then **Read the file this way**. The choice opens by itself for a file OpenBook can't make out. What you choose, the way the dates are written and what a positive amount means are remembered for this account, so the next file of the same kind is read the same way; **Let OpenBook work it out instead** goes back.
4. Untick any lines you don't want, then **Send to review**.

Nothing is posted yet. Lines you've imported before are skipped, so overlapping downloads are safe.

### Connecting directly

Instead of downloading files, an accountant can connect accounts through SimpleFIN on **Banking → Bank connections**. OpenBook then fetches new transactions every few hours and puts them in the review list.

## Reviewing imported transactions

Select **Review** (or **… to review**) on the account. Each pending line can be:

- **Matched** to a transaction already in OpenBook with the same amount, dated up to 25 days before the bank's line (a mailed check takes a while to clear) or up to 7 days after it: a check you wrote through Pay bills, a deposit you made from Undeposited Funds. When there are possible matches, a list shows them (pick the right one if there are several); select **Match**. Nothing new is posted, and the two are linked. A check is found by its number too, up to six months after you wrote it. When one entry has several lines on the account (a returned payment and the bank's fee for it), each can match a line of its own.
- **Paid to an open invoice or bill**: when money in matches what an open invoice still owes, or money out what an open bill owes, the invoice or bill is offered. **Receive payment and match** (or **Pay bill and match**) records the payment into this account on the line's date, with its reference, and matches the line to it in one step. So a customer's transfer doesn't have to be received, deposited and matched separately, and isn't added as income a second time. Receiving needs standard access to customers and sales, paying a bill to vendors and purchases; without it the line says so and waits.
- **Added** as a new transaction: choose a **category** (and optionally a vendor or payee), then **Add**. Money going out that you'll pass on to a client can be billed straight away: choose them under **Bill to customer…** and the expense is marked billable to them at their default markup as it's added (it waits under **Sales → Billable expenses** for their next invoice). Lines a bank rule recognized arrive with their category filled in and a "Rule" badge. Lines with a category, and nothing recorded or owed that they match, can all be added at once with the button above the list; one that pays an open bill or invoice is left for you, so it isn't counted twice.
- **A payment that came back**: when a line reads like a returned deposit ("RETURNED ITEM", "NSF", "CHARGEBACK") and a customer's payment of that amount went into this account, the payment is offered. **This payment came back** records its return on the line's date, makes the invoices it paid owed again, and matches the line. The bank's fee is usually a line of its own: add it to your bank fees. This needs standard access to customers and sales.
- **Excluded**, for duplicates or lines that never happened in this account. Not for personal spending: see below.

### The sure ones, all at once

**Match the … sure ones**, above the list, matches every line marked **Sure match** in one go. A match is sure when the check number and the amount are the same, or when one entry in the books has the amount, within 3 days of the bank's date, and no other line, open invoice or open bill has it. Everything else is left for you to look at, and a line matched this way can be put back from the **Matched** tab.

A line no rule recognizes, from someone you've added a line for before on this account, arrives with the category (and vendor, class and location) you gave it last time, and a **Same as last time** badge. Check it, change it if it's something else this time, and **Add**. If you find yourself agreeing every time, make it a rule.

### Personal spending from a business account

When you pay for something personal from the business account (or deposit personal money into it), the money still left (or reached) the account, so the line belongs in the books, or the account won't reconcile. **Add** it to an equity account instead of an expense: **Owner's Draw** (in a corporation, a shareholder loan or distribution account) for money taken out, **Owner's Contribution** for money put in. If your chart doesn't have them, add equity accounts with those names under **Accounts**. A bank rule can do it for lines that come up often, such as a personal card payment. They're not expenses, so they don't reduce your profit or your taxes.

A line a rule can't add, for example because its date is in a closed period, waits here for review instead of stopping the import. A file holding more than one account is refused: download each account's statement separately. Done lines move to the Added, Matched and Excluded tabs. **Undo** puts a line back for review; for an added line this voids the transaction it created. Voiding a transaction a line was added as or matched to puts the line back for review too.

## Bank rules

Most lines repeat: the same utility company every month, the same software subscription. A *bank rule* fills them in for you. **Banking → Bank rules → New rule**:

- **When a line** has this text in its payee or memo, is money in or out, optionally on one account and within an amount range,
- **Then** give it this category, and optionally a payee and vendor (vendors only on money-out rules).
- **Order**: lower numbers are tried first; the first matching rule wins.
- **Add matching lines to the books automatically (no review)**: tick this only for rules you trust completely. Matching lines are then posted as they're imported, unless the books already have something for the same amount around that time, or an open invoice or bill owes just that amount: those wait for you to match, pay or add them. Otherwise the rule just pre-fills the line on the review list.

Once a rule is saved, its page has **Split the amount** for a line that always splits the same way, such as a phone bill that's partly personal: each row is an account (and a class, if you track them) with its percentage, adding up to 100. The rule then adds or pre-fills its lines with those splits, the cents spread so they add up to the line.

## Reconciling

Reconciling checks your books against the bank's statement, line by line, so you know they agree. Do it every month when the statement arrives.

1. On the Banking page, select **Reconcile** on the account. (An investment or other asset account reconciles the same way, from **Reconcile to a statement** on its register.)
2. Enter the **statement ending date** and the **statement ending balance** (for a card, the amount owed), then **Start reconciling**. The beginning balance is where your last reconciliation ended.
3. Tick each transaction that appears on the statement. Lines the bank feed already added or matched, dated by the statement, start out ticked: the bank has said those cleared. The **difference** at the top goes down as you go, and stays in view as you scroll. A click anywhere in the tick box's cell ticks it. Your ticks are saved as you make them, so you can stop and come back.
4. When the difference is zero, select **Finish reconciliation**.

If the difference won't reach zero:

- Look for a transaction on the statement that isn't in OpenBook (bank fees and interest are common): add it, and it appears in the list.
- Look for one entered twice, or with the amount mistyped.
- Check the ending balance you typed.

You can throw away an unfinished reconciliation with **Cancel reconciliation**, then **Discard**, or **Update statement** if you typed the date or balance wrong. Each finished reconciliation has a **reconciliation report** to print or keep.

Once a transaction is reconciled it can't be voided, because that would change a balance you've agreed with the bank. If you have to correct one, open the account's latest reconciliation report and select **Undo reconciliation**: it reopens with its ticks kept, you untick the transaction, correct it, and finish again.

## More banking tools

These are linked from the Banking page and covered in [Bank connections, checks, positive pay and petty cash](21-banking-tools.md):

- **Print checks** for bill payments and check expenses.
- **Positive pay** files for banks that check your issued checks.
- **Petty cash**: a cash box with a float, counted and topped up.
