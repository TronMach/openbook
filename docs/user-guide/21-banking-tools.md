# Bank connections, checks, positive pay and petty cash

More tools linked from the **Banking** page, beyond the everyday ones in [Banking](06-banking.md).

## Bank connections

Instead of downloading statement files, connect your bank accounts so new transactions arrive by themselves. OpenBook works with two services: [Plaid](https://plaid.com), through your company's own Plaid account (free for up to 10 bank logins on Plaid's Trial plan), and [SimpleFIN Bridge](https://beta-bridge.simplefin.org/), which links to thousands of US and Canadian banks for a small yearly fee.

**Banking → Bank connections** (accountant role):

1. Connect a bank with one of the two services:
    - **Plaid**: an admin first enters the company's Plaid keys under **Settings → Plaid**: the **Client ID** and **Secret** from the Plaid Dashboard (**Developers → Keys**), and the **Environment** they're for (**Sandbox** for Plaid's test banks, **Production** for your real ones). Then, under **Connect with Plaid**, select **Connect a bank**, choose your bank in Plaid's window and sign in to it there. OpenBook never sees your bank password; the connection is named after the bank.
    - **SimpleFIN**: at SimpleFIN Bridge, connect your banks, then create a **setup token**. In OpenBook, paste it under **Connect with SimpleFIN**, give the connection a name, and **Connect**. The token works once; OpenBook swaps it for a key it stores encrypted.
3. On the connection's page, each account at the bank is listed. Choose which of your accounts each one **goes to**, and the date to **fetch from**. **Save**.

OpenBook then fetches posted transactions every six hours (or **Sync now**) into each account's review list, where you add or match them as with an imported file. Pending transactions wait until they post. Overlaps are recognized, so nothing arrives twice. Lines from another source can't always be: when you connect an account whose review list already has lines (from files, or a connection before this one) and leave **Fetch from** blank, fetching starts the day after the latest of them, and a line with the date and amount of one you already have is marked **Possible duplicate** and left for you to review. Plaid sends a new bank's last month first and the rest of its history over the next day or two. If a sync fails, the connection's page says why. When a Plaid bank wants you to sign in to it again (after a password change, or every so often for some banks), the list of connections shows **Sign in again**: open the connection and select **Sign in to the bank again**, then sign in to the bank in Plaid's window. The connection, its accounts and what's been fetched stay as they are, and it syncs straight away. The same button, lower on the page, is there any time, for example to let Plaid see an account it doesn't yet. For SimpleFIN, sign in to the bank again in SimpleFIN Bridge. **Disconnect** stops it. For Plaid it also removes the bank from your Plaid account, so Plaid stops billing for it; if Plaid can't be reached, the page says so, and you remove the bank in the Plaid Dashboard yourself.

## Printing checks

Payments from bank accounts (bill payments, deposits to vendors, checks written as expenses, and refunds to customers, of credit or of a retainer) can be printed on standard **voucher check stock**: the check at the top and two stubs below, with the bank details, MICR line and signature line already printed on the stock.

**Banking → Print checks**: choose the **account** (or all), show checks **not printed yet** or all, tick the ones to print and **Print selected**. The PDF opens in a new tab. Payments with a check number start ticked. Payments sent by ACH aren't listed, nor are spends that came from your bank's lines, because that money has already left.

- Ticked checks with no number get one if you fill in **First check number** (the next one on the account is suggested): they're numbered in order from it and keep those numbers.
- Load the stock face up.
- Print at **100% ("actual size")**, not "fit to page".
- Reload the page afterwards to see them marked as printed.

A single check can also be printed from its payment, expense or refund page (a retainer's refunds have the button on the retainer). Refund check numbers count toward the next number suggested, like any other check. The amount is written out in words.

## Positive pay

Many banks protect business accounts from check fraud with *positive pay*: you send the bank a list of the checks you've issued, and it refuses any check not on the list.

**Banking → Positive pay**:

1. Choose the **account**. With the dates left blank, it lists everything the bank hasn't been told yet: new checks and voids of checks it already has, whatever their date. Enter **from** and **to** dates and **Show checks** to send those dates' checks again. Voided ones are marked V.
2. Under **Issue file**, fill in the **account number at the bank**, the **date format** your bank wants, and whether to **include a header row**. OpenBook remembers these for the account.
3. **Download CSV** and upload it to your bank.

The file has the account number, check number, issue date, amount, payee and void flag on each line; customer and retainer refunds by check are on it too. Spending that came from a statement or bank feed isn't listed, whatever its reference says: that money has already left. The first file for an account goes back 90 days, because older checks have long cleared; use the dates to send older ones.

**Paychecks aren't in the file.** When paychecks were paid by numbered check from the account in the last 30 days (or in the dates you chose), the page lists their check numbers above the file, with the date, amount and employee for people who can see payroll. Add those checks on your bank's positive pay page yourself, or the bank may refuse them. Paying by direct deposit avoids it.

## Petty cash

A cash box for small purchases, kept at a fixed *float* (say $200) and topped up when it runs low.

**Banking → Petty cash → New petty cash box**:

- **Account**: an existing bank account for the box, or **create a new account** with a name.
- **Float**: the amount the box should hold.
- **Custodian**: who looks after it (optional).
- **Fund it from** a bank account on a date, which records the transfer into the box; or **don't record a transfer** if it's already funded in your books.

The box's page sets out the routine as three steps, in the order to do them.

### Spending from the box

Step 1. Record each purchase as an ordinary expense from the petty cash account (**Record spending** on the box's page, which brings you back to the box once it's saved, or **Check / payment** on the Banking page), with the receipt attached. Do this before counting: anything spent and not recorded shows up as cash short.

### Counting

Step 2. On the box's page, **Count the cash**: the **date** and the **cash counted**, and optionally the **notes and coins** as value x count (`20x5; 1x3; 0.25x8`). **Record count**. If the count differs from the balance in the books, OpenBook records the difference to "Cash Over and Short", so the box matches what's really there.

After a count the page says what was recorded and what to do next: replenish the amount shown, or nothing when the box holds its float. If the difference was really spending that hadn't been recorded, **Open the difference** (or select its amount under **Over (short)** in the list of counts), void that transaction, record the spending and count again.

### Replenishing

Step 3. **Replenish** transfers the float less the balance from a bank account into the box, bringing it back to the float. The page shows how much that is today; take the same amount of cash from the bank and put it in the box. When the box already holds its float there is nothing to replenish, and the page says so in place of the form.

## Recurring expenses

For something paid on a schedule straight from a bank or card account, with no bill (a software subscription on the card, an insurance or loan autopay), set up **Banking → Recurring expenses → New recurring expense**:

- **Name**, the **Paid from** account (a bank or credit card account), the **vendor** (optional) and **payee**.
- **Repeat every** so many weeks, months, quarters or years, the **first payment date**, and optionally an **end date** or a number of **times**.
- The category lines, as on a bill, and a memo (the name when left blank). A location and tags can go on every expense it records.
- **Record expenses automatically when due**: OpenBook records each one in the hourly job. Otherwise they wait on the list until you select **Record due expenses**.

Each occurrence is an ordinary expense in the account's register, dated on its schedule; if one is refused (a closed period, an inactive account), the template stops there and says why. Changes to a template apply to future expenses only. For bills you pay later, use [recurring bills](05-purchases.md) instead.

