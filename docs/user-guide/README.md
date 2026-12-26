# OpenBook user guide

OpenBook is open-source accounting for small businesses and nonprofits: invoices, bills, banking, inventory, projects, reports and the rest of what a business needs to keep its books, in your browser, with your data in a file or database you control.

This guide is for the people who use OpenBook day to day. It explains what each part does and how to get common jobs done. It assumes you know what an invoice and a bill are, but not that you're an accountant; where an accounting idea matters, it's explained where it comes up.

## Start here

1. [Installing and starting OpenBook](01-getting-started.md): running it, setting up your company, signing in.
2. [Finding your way around](02-finding-your-way.md): the menu, editions, the simple view, search, keyboard shortcuts, dark mode, language.
3. [Your chart of accounts](03-chart-of-accounts.md): starter charts, account types, subaccounts, opening balances.

## Coming from QuickBooks

30. [Coming from QuickBooks](30-coming-from-quickbooks.md): where each QuickBooks screen and task is in OpenBook, what works differently, what isn't there, and the words that differ.

## The simple view

28. [The simple view](28-simple-view.md): a short menu bar by task and a home page that walks through each step, for a business one person runs; switching between it and the full view.

## Everyday work

4. [Customers and sales](04-sales.md): products and services, invoices, batch invoicing, receiving payments, deposits, sales receipts, merging duplicates.
5. [Vendors and purchases](05-purchases.md): bills, paying bills, expenses, vendor credits.
6. [Banking](06-banking.md): importing statements, reviewing transactions, bank rules, reconciling.
7. [Reports](07-reports.md): the main statements, accrual and cash basis, exporting and saving reports.

29) [Email](29-email.md): writing emails beside a live preview, formatting, test sends, the wording of each email, how emails look, customers' copies and links, what was sent, and sending documents by text message through Twilio.

## Running the books

8. [People, backups and safety](08-users-and-backups.md): users and roles, permission sets, invitations, two-factor sign-in, single sign-on, closing the books, backups and restore, the audit log, Desktop or Server.
35. [Several companies](35-companies.md): keeping more than one company on OpenBook Desktop or Server for Windows, switching between them, starting a new one and archiving one you no longer use.
37. [Payroll](37-payroll.md): turning payroll on, employees with their W-4 and G-4, paychecks calculated for federal and Georgia taxes with the math shown, approving and voiding, deductions, benefits and tips, pay runs and pay stubs, sick leave, vacation and holidays, direct deposit and its bank file, paying payroll taxes when they're due, the quarterly 941, G-7 and DOL-4, the year-end W-2s, W-2 file, 940 and G-1003, the 941 and 940 as IRS e-file data, new hire reports, starting partway through the year, and the tax tables.

## More on sales

9. [Estimates, orders, credits and recurring invoices](09-more-sales.md): estimates and progress invoicing, sales orders, retainers, credit memos, refunds, recurring invoices, billable expenses.
10. [Collections](10-collections.md): statements, payment reminders, late fees, writing off bad debt.
11. [Getting paid online and the customer portal](11-online-payments.md): Stripe payments and private portal links.
12. [Sales tax](12-sales-tax.md): agencies, rates and codes, exempt customers, the liability report, paying the tax.
13. [Pricing](13-pricing.md): price levels, quantity breaks, price rules and rounding.

## Stock, purchasing and paperwork

14. [Inventory](14-inventory.md): inventory items, adjustments, warehouses and bins, lots and serials, bundles and assemblies, landed costs, labels.
15. [Purchase orders, approvals and ACH payments](15-purchase-orders.md): ordering, receiving, billing from a PO, the 3-way match, bill approvals, ACH files.
16. [The document inbox and receipt capture](16-document-inbox.md): uploading receipts and documents, reading them on the server or with Claude, turning them into transactions.

## Tracking the business

17. [Classes, locations and tags](17-classes-locations-tags.md): extra ways to slice your reports, reclassifying afterwards.
18. [Projects, time and mileage](18-projects-and-time.md): projects, people and the rate card, timers and timesheets, mileage, billing work.

## Planning and special cases

19. [Fixed assets and loans](19-assets-and-loans.md): the asset register, depreciation (straight-line, declining balance, MACRS), disposals, loans and their payments.
20. [Budgets, the dashboard, custom reports and accountant tools](20-budgets-and-analysis.md): budgets, the dashboard, the custom transaction report, scheduled reports, the cash-flow forecast, the year-end package.
21. [Bank connections, checks, positive pay and petty cash](21-banking-tools.md): SimpleFIN connections, printing checks, positive pay files, petty cash boxes, recurring expenses.
22. [Sales channels](22-sales-channels.md): payouts from Shopify, Stripe, Amazon, eBay, Etsy and PayPal, orders and stock.
23. [Nonprofits](23-nonprofits.md): donor restrictions and releases, functional expenses, gifts and letters, pledges, grants.
33. [Trucking settlements](33-trucking-settlements.md): for owner-operators a carrier pays by settlement statement: weekly statements, reserves and advances, and costs per mile.
34. [Dispatch and owner-operators](34-dispatch-and-owner-operators.md): for carriers that pay owner-operators: owners, trucks, reserves, and the charges and advances their settlements take back.

## Moving in and extending

24. [Moving in from QuickBooks and other programs](24-moving-in.md): starting fresh or importing the history from QuickBooks (including company files, with the export helper), GnuCash, Xero, Wave or FreshBooks; transaction CSV imports.
36. [Where to find your export](36-where-to-find-your-export.md): which report to download from Shopify, Amazon, eBay, Etsy, PayPal, Stripe and Square to bring an online business's sales into OpenBook, with links to each site's own help, and marketplace sales tax.
25. [Custom fields, notes and attachments](25-custom-fields-notes-attachments.md): your own fields on records and documents, notes, files.
26. [Offline capture, the command line, the API and add-ins](26-offline-cli-api.md): the phone capture page, API keys, webhooks, the `openbook` command, add-ins.
27. [Printed forms: designs, fonts and printing](27-printed-forms.md): invoice and form designs with logos, layout and columns (custom fields included), ready-made designs, printing with another design, fonts, printing in batches and the print-later queue.

## Reference

31. [Glossary](31-glossary.md): accounting words and OpenBook's own, each with the chapter that covers it.
32. [For accountants and bookkeepers](32-for-accountants.md): why the books can be trusted (the audit chain and the books check), getting access, month-end and year-end, the reports accountants use, and what OpenBook doesn't do.

## A few things OpenBook always does

Knowing these makes the rest of the guide easier to follow:

- **Nothing posted is ever edited or deleted.** To correct a journal entry you *void* it, which records an opposite entry on the same date, and enter it again, or use **Change** on one typed in, which does both. The original stays on record, marked voided. Invoices, customer and bill payments, sales receipts, credit memos, bills, vendor credits, expenses, checks, deposits and transfers can be changed in place: OpenBook voids the old entry and posts the corrected one for you, keeping the document's number and payments.
- **Every change is recorded.** Who did what and when is kept in the audit log, which accountants can open from Settings or from the **History** link on most record pages.
- **Everything balances.** Every transaction, whatever screen it came from, ends up as a balanced journal entry. The database itself refuses anything that doesn't add up.
- **Lists are never emptied.** Customers, vendors, products and accounts you no longer use are made *inactive* rather than deleted, so old transactions keep their names.
