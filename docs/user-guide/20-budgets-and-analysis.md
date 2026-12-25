# Budgets, the dashboard, custom reports and accountant tools

[Reports](07-reports.md) covers the standard reports. This chapter covers planning and analysis: budgets, the dashboard, building your own reports, sending reports by email on a schedule, the cash-flow forecast, and the tools your accountant uses at year end.

## Budgets

A *budget* sets monthly amounts for income and expense accounts over one fiscal year. It posts nothing to the books.

**Reports → Budgets → New budget** (accountant role):

- **Name**, and the **fiscal year starting in** a month.
- **Start from**: **Blank**, **Last year's actual amounts, month by month**, or **A copy of another budget**.
- Optionally **for a class** or **for a location**, to budget one department, store or program.

**Create budget** opens a grid of accounts by month. Type the amounts. To spread a yearly figure evenly, type it under **Spread a year** and save: it replaces that row's months. **Save budget**.

The **Budget vs. actual** report shows actual income and expenses beside the budget, with what's over or under. A budget can be deleted; your books aren't affected.

## The dashboard

**Dashboard** in the menu shows the business at a glance, as of a date:

- **Position**: cash in the bank, what customers owe (and how much is overdue), what you owe vendors (and how much is overdue).
- **Profit**: income and net income for the month and fiscal year to date, against the same period last year, and gross margin.
- **Ratios**: current ratio, quick ratio and days sales outstanding (how long customers take to pay).
- **Income and expenses by month** and **cash at month end**, charts for the last twelve months, each with a table view.
- **Biggest expenses, year to date**.

It uses your company's default report basis. **Show** lets each person choose which panels they see; others aren't affected. The same figures are available as the **Key performance indicators** report.

## Building your own report

**Reports → Build a custom report** (`/reports/builder`, the custom transaction report) lists ledger lines the way you want them, and ties to the financial statements on either basis.

- **Columns**: choose from date, number, type, name, account, memo, class, location, debit, credit, amount and running balance.
- **Group by** account, type, customer or vendor, month, class or location, with subtotals.
- **Filters**: an **account** (with its subaccounts), **accounts of class** (assets, income…), transaction **type**, **name contains**, **memo contains**, **amount from … to**, and a **custom field** value.
- **Title**, for when you save or print it.

Like every report, it can be exported, saved, and emailed on a schedule. It shows up to 5,000 lines; narrow the filters for more.

## Scheduled reports

Have a saved report emailed regularly, for example the profit and loss to the owners every month: **Reports → Email reports on a schedule** (accountant role).

1. Choose the **saved report** (save one first from its page with **Save report**).
2. **To**: up to 10 email addresses.
3. **How often**: **every day**, **every week on** a day, or **every month on day** 1–28, at an **hour** (in the company's time zone, set in **Settings**).
4. **Format**: PDF, Excel or CSV.
5. **Schedule**.

Reports go out in the background within the hour. If OpenBook was off at the time, a missed send goes once when it's back. **Send now** sends one straight away. Each send is recorded with its outcome. **Pause** stops a schedule without losing it (**Resume** starts it again), and **Change** edits who it goes to, how often, the hour and the format. After **Resume**, or a change to how often, the day or the hour, the next send is at the next time on the new schedule: nothing goes out at once for the times it was paused or for a day it had before.

## Cash-flow forecast

**Reports → Cash-flow forecast** looks ahead week by week: starting from today's bank balances, it adds open invoices on their due dates, subtracts open bills on theirs, and subtracts loan payments. Choose the start date (**from**) and how many **weeks** (up to 52), then **Run**. Tick **Expect last year's takings again** for a business that's paid at the till or online rather than by invoice: each week then also expects what came in the same week a year before from sales receipts, gifts of money and sales channel payouts, shown as **Same weeks last year**.

**Scenarios** test "what if": a scenario can assume **customers pay** some days late and **bills are paid** some days late, and add items of your own, once, weekly or monthly, such as a new hire's salary or an equipment purchase. Pick a scenario in the forecast to see its effect. Scenarios post nothing.

## Accountant tools

**Accountant tools** (`/accountant`, accountant role) gathers what your accountant needs at year end:

- **Check the books**: see [Checking the books](#checking-the-books) below.
- **Year-end package**: choose **from**, **to** and the **basis** (accrual or cash; the company's unless you choose) and **Download package**: a ZIP of the main reports as Excel files (statements, trial balance, general ledger, aging, 1099 and more) with the 1099 data and a README, plus the mileage log, sales tax liability, inventory valuation and channel sales when you have any. Send it to your accountant instead of exporting reports one by one.
- **1099 filing data**: a CSV for the **tax year** with each vendor over the threshold, their full tax ID, address, form and box, and amount, ready for a 1099 e-filing service. For the IRS's own portal, use **File for the IRS** on the 1099 summary instead ([Filing 1099s](05-purchases.md#filing-1099s)). It contains full tax IDs, so handle it carefully.
- **Audit requests**: the auditor's list of what to prepare, who has each item and when it's due; see [Audit requests](#audit-requests) below.
- **Adjusting entries**: journal entries your accountant marks as *adjusting* (the **Adjusting entry** box on the journal entry form or page). The **Trial balance worksheet** report shows unadjusted balances, the adjustments and adjusted balances side by side, and **Adjusting journal entries** lists them.

## Audit requests

**Accountant → Audit requests** (accountant role) keeps the list of schedules and documents an auditor or reviewer asks for, often called the PBC ("prepared by client") list, one list per **Year**. Each request has an **Item**, an **Owner** (who prepares it), a **Due** date, **Notes** and a **Status**: **Open**, **Received** or **Not needed**; the date it went to **Received** or **Not needed** shows beside it. Open requests past their due date are marked **Overdue**, and the line above the list counts them. Nothing on the list posts to the books.

- **Add a request** one at a time, or **Import the auditor's list** from a CSV with an **Item** (or **Request**) column and, if it has them, **Owner** (or **Assigned to**), **Due** and **Notes** (or **Comments**) columns. Items already on the year's list are skipped; a date that can't be read stops the whole file.
- **Start from another year's list** copies every item, open again, with its due date moved on by the years between.
- Change a row and **Save** it, or **Delete** it. **Download CSV** gives the list with each item's status, to send back to the auditor.

## Partners and their capital

For a partnership or an LLC with several members: **Accountant → Partners and their capital** (accountant role). Add each partner with their **share** of profit and loss and the equity account their capital is kept in (or let OpenBook make "(name) Capital"); each partner needs an account of their own. The shares of active partners must add up to 100%.

Once a year's books are done, **Allocate** that year: OpenBook takes the fiscal year's net income (accrual basis) out of "Retained Earnings" (a top-level equity account of that name, as in the starter charts) and credits each partner's capital account with their share, in one entry dated the year's last day; a loss is charged to them the same way. Each year is allocated once; **Void** the allocation to redo it after a late change. **Capital this year** shows each partner's capital at the start of the year, the profit allocated, what they put in less what they took out, and where it stands now. **Reports → Schedule K-1 worksheet** splits the year's ordinary business income (page 1 of the tax summary, meals at half) and each Schedule K line your accounts are mapped to among the active partners by their shares, one column per partner. It's a worksheet for the K-1s, not the K-1s themselves: guaranteed payments to one partner, special allocations and the capital account analysis are your accountant's to work out.

## Checking the books

**Accountant tools → Check the books** makes sure the figures OpenBook keeps beside the ledger still agree with it. It reads only and changes nothing, and it runs by itself once a day; **Check again** runs it now. Each check says **Agrees**, **Agrees, with a note** or **Problem**:

- **Every entry balances**: each journal entry's debits equal its credits.
- **Documents and their entries agree**: each posted invoice, payment, bill, expense and so on has its journal entry standing, and each voided one has it voided.
- **Invoices show what's been paid** and **Bills show what's been paid**: the amount paid on each equals the payments, credits, retainers and write-offs applied to it.
- **A/R aging matches the books** and **A/P aging matches the books**: the aging totals, for all dates, equal the accounts receivable and accounts payable accounts.
- **Undeposited funds match what's waiting**: holding accounts such as Undeposited Funds hold exactly the payments, receipts, retainers and gifts waiting for **Make deposit**.
- **Stock value matches the books**: the cost of everything in stock equals the inventory asset accounts.
- **Customer deposits match the retainers**: what customers paid ahead and haven't had applied or refunded equals the account retainers are kept in.
- **Received Not Billed matches the deliveries**: goods received into stock from purchase orders, less what the bills from those orders cleared, equals the Received Not Billed account.
- **Pledges receivable match the open pledges** (nonprofits): promised, less cancelled and paid.
- **Grants receivable and advances match the grants** (nonprofits): what funders owe for income recognized, less what they paid ahead and isn't earned yet.
- **Accumulated depreciation matches the asset register**: the depreciation posted for each asset still held. Depreciation from before OpenBook, entered as a journal entry, shows as a note.
- **Loan balances match the books**: what's left on each loan by its payments equals the loan accounts.
- **Reconciliations still add up**: each finished reconciliation starts where the last ended and its cleared transactions still reach the statement's balance.
- **No stock below zero unless allowed**.
- **The audit trail is unchanged**: every record in the audit log is still exactly as it was written. OpenBook links each record to the one before it by a *fingerprint* worked out from both, within a minute of the change being saved, and this check works every fingerprint out again. Changing or deleting a record afterwards, even by editing the company file directly, breaks the chain from there. The summary shows the latest position and fingerprint.

A **note** means the figures agree once entries made straight to an account are counted, such as a journal entry to accounts receivable (aging can't list those); the entries are listed so you can see them. A **problem** lists the records involved, each a link. When the daily check finds a problem, the home page's to-do list says so. From the command line, `openbook check` runs it (exit code 3 when there are problems).

Someone who can edit the company file could work every fingerprint out again after changing a record. Fingerprints kept outside OpenBook show that: the accountant's package (**Accountant tools**) writes the latest one into its README, and a backup holds the chain as it was. Whoever looks after the installation can check the company against either (`verify-audit`, in the admin guides): if a position's fingerprint has changed, the audit trail was rewritten after it was noted, or the company was restored from an older backup since.

