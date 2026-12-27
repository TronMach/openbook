# OpenBook — Roadmap (.NET 10)

Source: `accounting-app-feature-list.pdf` (QuickBooks alternative feature checklist).
Feature counts from the PDF: **35 MVP**, **73 V1**, **~110 LATER**.

## Stack decisions

| Concern | Choice | Why |
|---|---|---|
| Runtime | .NET 10 (LTS) | Target from the PDF |
| UI | **Blazor Web App** (Interactive Server), run locally via Kestrel | One UI serves both the MVP "local web UI" and the V1 "self-hosted / Docker" mode. Avalonia would need a second UI later. |
| API | ASP.NET Core Minimal APIs | V1 requires "everything the UI can do" over REST; UI and API call the same application layer from day one |
| Data | EF Core 10 — SQLite (MVP), PostgreSQL (V1) | Keep provider-neutral from the start: no SQLite-only SQL, migrations per provider |
| Money | `decimal` everywhere + a `Money` value object | Exact math; ban `double`/`float` in Domain via an analyzer |
| PDFs | PDFsharp-MigraDoc 6.2.4 (MIT, pinned: 6.5+ is AGPL) | Invoices, statements, checks, reports |
| Spreadsheets | ClosedXML | XLSX export |
| Testing | xUnit + Verify (snapshot reports) + property tests (FsCheck/CsCheck) for ledger invariants | |

### Solution layout

```
src/
  OpenBook.Domain          // entities, Money, posting rules, invariants (no EF, no ASP.NET)
  OpenBook.Application     // use cases / commands / queries, validation
  OpenBook.Infrastructure  // EF Core, migrations (Sqlite + Postgres), file storage, SMTP, PDF
  OpenBook.Api             // Minimal API endpoints
  OpenBook.Web             // Blazor UI
tests/
  OpenBook.Domain.Tests
  OpenBook.Application.Tests
  OpenBook.Integration.Tests   // runs against SQLite and Postgres (Testcontainers)
```

### Design rules to lock in at the start (expensive to retrofit)

1. **Every business document posts through one ledger engine.** Invoices, bills, payments, deposits, inventory moves → `JournalEntry` with lines. The engine rejects anything that doesn't balance, and the DB enforces it too (check + trigger / deferred constraint).
2. **Accrual is stored, cash basis is derived** at report time from payment application data.
3. **Void, never delete posted data**, and write an append-only audit record for every change. The PDF lists these as V1 but they're pulled into M0 below; adding them after 50 screens exist means touching all 50.
4. **Closed periods are enforced in the engine**, not the UI.
5. **Provider-neutral persistence** so the Postgres switch in V1 is a config change plus a migration set, not a rewrite.

---

## Phase 1 — MVP (first usable release)

| # | Milestone | Contents | Size |
|---|---|---|---|
| M0 | Foundation | Solution scaffold, `Money`, ledger posting engine + balancing invariant (domain + DB), EF Core/SQLite, schema migrations, void/audit skeleton, local single-user auth, setup wizard (company, fiscal year, business type), backup & restore | L |
| M1 | Ledger core | Chart of accounts (all types, hierarchy, optional numbering), manual multi-line journal entries, fiscal year settings, cash/accrual toggle, CSV import for CoA | M |
| M2 | Banking | Bank & credit card accounts, checks/deposits/transfers, CSV transaction import, statement-based reconciliation + reconciliation report | M–L |
| M3 | Sales / A/R | Customers, products & services, invoices, receive payments (partial, multi-invoice), sales receipts, CSV import for customers & items | L |
| M4 | Purchases / A/P | Vendors, expenses, bills, pay bills (partial, multi-bill), CSV import for vendors | M |
| M5 | Reports + polish | P&L, Balance Sheet, Trial Balance, GL detail, transaction list/journal report, date range filters, global search | M |

Status notes for M0–M5 (all complete 2026-10-22): `docs/dev/roadmap-history.md`.

**Exit criteria:** a sole proprietor can set up a company, run a year of invoicing, bills and banking, reconcile, and get a correct P&L and balance sheet, all on one SQLite file they can back up.

## Phase 2 — V1 (what most small businesses expect)

| # | Milestone | Contents | Size |
|---|---|---|---|
| V1.1 | Ledger hardening | Full immutable audit log UI, period close with password override, year-end close (retained earnings), recurring & reversing JEs, opening balances wizard, CoA templates (sole prop, LLC, S-corp, nonprofit) | M–L |
| V1.2 | Banking pro | OFX/QFX/QBO import, bank feed review queue (match/categorize/exclude), bank rules, duplicate detection, undo reconciliation, check printing. **Bank feed with fewer clicks, 2026-12-26** | L |
| V1.3 | A/R complete | Estimates → invoice, credit memos & refunds, payment terms, recurring invoices, PDF invoice templates, SMTP email, customer statements, undeposited funds, discounts, A/R aging | L |
| V1.4 | A/P complete | Vendor credits, recurring bills, attachments on any transaction, 1099 flagging, A/P aging | M |
| V1.5 | Sales tax | Rates, codes, combined groups, taxable items/customers, exemption certificates, liability report, tax payments. **Rates by address from the states' own free files, 2026-12-26** | M–L |
| V1.6 | Inventory | Inventory / non-inventory / service items, FIFO cost layers, valuation report, quantity adjustments, reorder points | L |
| V1.7 | Reports, budgets, tax | Cash flow statement, comparative reports, drill-down, export PDF/CSV/XLSX, saved reports, sales/expense/open-items/1099 reports, budgets + budget vs. actual, tax-line mapping + tax summary | L |
| V1.8 | Multi-user & server | PostgreSQL provider, roles (admin/standard/view-only/accountant), encryption at rest (SQLCipher for SQLite), Docker image, full REST API, webhooks | L |
| V1.9 | Portability & UX | Transaction + opening-balance CSV import, full documented data export, QuickBooks IIF import, keyboard quick-entry, register view, notes on any record, dark mode. **Easier to point at and to say (bigger targets, numbers to say, a bar in place of the browser's question box), 2026-12-26** | M |

V1.1–V1.9 are complete (2026-10-24), as are L1, L3–L9, L11–L14. Their status notes, plans and designs (plugins, offline capture, editing posted documents, security, desktop and server, simple view) are in `docs/dev/roadmap-history.md`; the rules that still hold are in the area notes.

## Phase 3 — LATER (pick by audience)

| # | Module | Notes |
|---|---|---|
| L1 | Segments | Classes, departments, tags, locations; budgets by segment |
| L2 | Multi-currency & multi-entity — **on hold indefinitely (decided 2026-10-25)** | Not planned; don’t start without a new decision. Journal entries record a currency (always the home currency), but documents, lines and reports assume one currency, so reviving it touches most modules. Scope if revived: FX rates, realized/unrealized gain/loss, consolidation, intercompany. **Decide early whether you'll ever want this**: if yes, put a currency column on every amount in M0 even if it's always the home currency |
| L3 | A/R & A/P advanced | Late fees, reminders, Stripe/Square/PayPal links, customer portal, progress invoicing, sales orders, retainers, bad debt, sub-customers, POs with 3-way match, approvals, NACHA, billable expenses, receipt OCR |
| L4 | Banking & inventory advanced | Plaid/SimpleFIN/GoCardless feeds, positive pay, petty cash; weighted average, kits, assemblies, warehouses/bins, lot/serial, barcodes, landed cost |
| L5 | Projects & assets | Time tracking, timer, billable time, project budgets & profitability, mileage; fixed asset register, depreciation (SL, DB, MACRS), disposal, loan amortization |
| L6 | Reporting advanced | Custom report builder, scheduled emails, dashboards, KPIs, cash-flow forecasting, scenarios; 1099 e-file, accountant package & adjusting mode |
| L7 | Security | Granular permissions, OIDC/SSO, 2FA, accountant invite |
| L8 | Migration | QBO API / QBXML, GnuCash, Xero/Wave/FreshBooks, scheduled cloud backups. **QuickBooks Online's own Excel exports, and unpaid invoices and bills as documents, 2026-12-26** |
| L9 | Platform | Plugin system, PWA, offline capture (drafts that sync), CLI, localization. Plan and offline design below the table notes |
| L10 | Payroll — **planned 2026-12-17**, **P1 + P2 first part built 2026-12-19**, **P3, P4a, P4b and P5 2026-12-20** (on hold from 2026-10-25 until then) | Employees, calculated paychecks for federal and Georgia taxes, pay runs, quarterly and year-end forms, direct deposit, deductions, then the states with no income tax. OpenBook calculates and fills the forms; the business deposits and files. **Past pay brought in from another service's pay register and compared, sick leave and vacation, and Illinois, Virginia and Arizona, 2026-12-26. Employees see their own pay stubs, time off and W-2s, 2026-12-26.** Plan below the table notes |
| L11 | Industry editions | Professional services, then e-commerce, then nonprofit (decided 2026-10-29), and trucking (decided 2026-11-25: L15, L16), then wholesale and retail (decided 2026-11-29: L17, L18); the others not planned. Plan below the table notes |
| L12 | Advanced pricing | Price levels per customer (fixed percentage or per-item prices) as the baseline; price rules for promotions and exceptions (items, customers or levels, quantity range, date range, percent/amount/set price, priority, exclusive); quantity breaks per item; rounding; a defined order of application; list price and pricing source kept on every line; last price sold; price list and discounts-given reports. Researched from QuickBooks Enterprise Advanced Pricing, fixing its gaps (undocumented precedence, quantity breaks ignoring split lines) |
| L13 | Desktop and Server editions | One codebase, two installs. **Desktop**: self-contained Windows/macOS installer, SQLite in the user's Documents, listens on localhost only, scheduled folder backups on by default, no database or port settings shown. **Server**: the Docker image and compose stack with PostgreSQL, admin docs for HTTPS behind a reverse proxy, Data Protection keys and pg_dump backups. **Upgrade path**: a command that copies a SQLite company file into PostgreSQL (ledger protections kept, balance and audit checked afterwards) so a business can move from Desktop to Server. Screens adapt to the edition (e.g. pg_dump guidance instead of SQLite backup buttons) |
| L14 | Simple view | A QuickBooks Desktop-like way to use the same books for one-person businesses: a workflow home page, customer/vendor/item centers, a task menu bar, forms with accounting choices tucked away, plain error messages. A per-user setting; nothing removed or refused. Plan below the table notes (in Phase 2's notes, after L13) |

### Trucking (L15 and L16, decided 2026-11-25)

A real owner-operator's settlement statement was compared with OpenBook: its money posts to the cent, but nothing held the statement, its codes or its miles.

- **L15, the owner-operator** (a carrier pays us): A1 carriers, codes, settlements, posting, the trucking edition and an on/off setting for any other edition; A2 CSV import; A3 review against last week and the statement's balances; A4 operating statement (period, year to date, all dates, each per mile), loads, codes and reserves reports; A5 reading PDFs with Claude, chosen pages only; A6 local OCR as a backup, with warnings and checks; A7 load check and the guide.
- **L16, the carrier** (we pay owner-operators), after L15: B1 owners, trucks, open charges, advances, reserves; B2 the weekly run (bills, zero net, void rules, 1099 on gross, backup withholding, approval); B3 recurring deductions and interest; B4 loads and a simple load board; B5 invoicing loads, detention, pay rules; B6 fuel and toll imports; B7 statement PDF and email, PPD. The 1099 treatment was checked against IRS sources on 2026-11-26 (`docs/dev/settlements.md`, The 1099).
- Not planned: payroll for drivers inside the trucking edition (company payroll is L10), IFTA returns, ELD or GPS links, EDI, factoring.

**L15, A1 to A7 (2026-11-25): complete.** L16 started 2026-11-26 (the user asked for it before PR 26 was merged): B1 to B7 done; the 1099 treatment was checked against IRS sources on 2026-11-26: hauling pay usually needs no 1099, and the guide says so. Details in `docs/dev/settlements.md`.

### Entry, lists and pricing (L20, planned 2026-11-30)

Asked for by a user who enters many invoices by keyboard, keeps a large catalogue and gives a few customers their own prices (L17–L19 are the wholesale edition). Plan and sizes in `docs/dev/entry-and-pricing-plan.md`: E1 keyboard shortcuts page; E2 line tax shown and flipped per line; E3 line grids with a blank line always ready and arrow keys; E4 item custom fields on entry; E5 editing an item from the document; E6 saved drafts (own, admins all); E7 lists 100 at a time with search; E8 price lists showing only what differs; E9 custom fields changed on a price list; E10 price lists based on another list. Built, E1 to E10, 2026-11-30 to 12-01; the rules are in the area files the plan names.

### Scanning checks (L21, planned 2026-12-03)

Read checks from customers and donors: upload scans or photos, OpenBook reads the payer, amount (figures and words), date, check number, memo and MICR line, matches the customer and invoices, and fills in a customer payment to check and save, into Undeposited Funds. Plan and sizes in `docs/dev/check-scanning-plan.md`: K1 checks as captured documents read with Claude (only the last four of the payer's account kept); K2 matching payer and invoices; K3 recording the payment or gift; K4 stacks, several per page, front and back; K5 deposit with a deposit slip; K6 local reading, duplicates, safeguards; K7 phones. No remote deposit to banks. Built, K1 to K7, 2026-12-05 to 12-06; the rules are in the area files the plan names.

### Salespeople's access (L22, planned 2026-12-03)

A salesperson sees only their own customers (or territories), only those customers' prices, never cost or margin, and needs a manager's approval past a discount limit. Plan and sizes in `docs/dev/sales-access-plan.md`: S1 users linked to sales reps, customer scope on permission sets; S2 the customer filter in every store, page, picker, search and API answer; S3 reports and exports; S4 prices only from the customer; S5 cost and margin hidden; S6 discount limit and quote approval; S7 territories and the guide. First access by record rather than area. Built, S1 to S7, by 2026-12-06; the rules are in `docs/dev/security-sales-access.md`.

### Reaching Server for Windows from outside (L23, planned 2026-12-13)

Someone with no experience can let their own people reach OpenBook Server for Windows from home, and customers open their links, without editing settings files or typing commands. R1 safe defaults for new installs (the public port and loopback as the trusted proxy in `settings.json`); R2 the installer asks whether anyone works away from the office; R3 an elevated helper, **OpenBook Server - Reach from outside**, that walks through Tailscale (account, app, name, HTTPS) and connects OpenBook with `tailscale serve` for staff and Funnel on the public port for customers, through `outside-*` commands of `OpenBook.Web.exe`; R4 **Settings → System → Reach from outside**, step by step: customers' link address, passkeys and approved devices, the check (which understands Tailscale addresses), and what each person installs; R5 the guides. Tailscale only on the guided path; Cloudflare, WireGuard and proxies stay in `docs/admin/remote-access.md`. Details in `docs/dev/install-and-moving-in.md` (Reaching Server for Windows from outside).

### With only a browser, through Cloudflare (L24, planned 2026-12-15)

Customers open their links, and the company's own people open OpenBook, on OpenBook Server for Windows at addresses of the company's own, with only a browser, through the company's own Cloudflare account; the project runs no relay. Plan, sizes and the trial's results in `docs/dev/cloudflare-access-plan.md`. C0–C3 (trial, connector, sign-in, tunnel and address) and C5 (staff access, by a port where an approved device is always needed) are built and wait for OpenBook's public registration with Cloudflare; C4, buying a name from OpenBook, isn't decided.

### Payroll (L10, planned 2026-12-17)

Employees and paychecks for a small business: OpenBook works out federal and Georgia withholding, Social Security, Medicare and unemployment taxes from tables it ships (a December release every year), posts each paycheck and its liabilities, and fills the 941, 940, W-2 and Georgia forms; the business deposits and files them. Plan, sizes, the facts it rests on and the verified test data in `docs/dev/payroll-plan.md`: P1 + P2 employees and calculated paychecks together, with the tables, the tests and a first year labeled a preview until compared with a parallel run; P3 pay runs and stubs; P4a quarterly forms and deposits; P4b year-end forms and the W-2 file; P5 direct deposit; P6 deductions, benefits, tips and overtime; P7 the states with no income tax on wages; P8 IRS e-filing later; P9+ other states. Off until turned on in Settings, on both Desktop and Server; accountants and admins only. Built 2026-12-19 (first part of P1 + P2): employees with W-4 and G-4, paychecks calculated, typed or from before OpenBook, the 2026 and 2027 federal and 2026 Georgia tables with tests against the official tables, posting and voiding; still to do in P1 + P2 are listed in `docs/dev/payroll.md`. Built 2026-12-20 (P3): pay runs by schedule from salaries (shared by weekdays for a part period) and approved time sheets (overtime by the FLSA workweek), Approve all in one save, the time sheets it paid locked, checks with the pay stub, and pay stubs with the year to date, printed or emailed on request. Built 2026-12-20 (P4a): deposit due dates from the deposit schedules (DC legal holidays, the $100,000 rule, FUTA's $500), Pay liabilities with payments posted against them, each quarter's 941 (the IRS's fillable form filled in, with Schedule B), Georgia G-7 figures and DOL-4 with its wage file, filing notes that close a filed quarter, and new hire reports. Built 2026-12-20 (P4b): each year's W-2s and W-3, the employees' W-2 copies (the IRS's Form W-2 filled in, two to a sheet, emailed only to those who agreed), the W-2 file (EFW2 for 2026 with Georgia's RS records), Form 940 filled in, and the G-1003 upload line. Built 2026-12-20 (P5): employees' direct deposit accounts (up to three, by amount, percent and the rest), prenotes, net pay held in Net Pay Clearing until the payday's NACHA file (PPD, PAYROLL) is made for the user to upload, with the date to upload by, withdrawing a file, and returns recorded by hand. Built 2026-12-21 (P9, first state): North Carolina's withholding (NC-4, Form NC-30's method, 2026 and 2027 rates), its unemployment, deposits by payer type, the quarter's and year's figures (NC-5, NC-3) and its eNC3 W-2 file. Built 2026-12-21 (P9, second state): South Carolina's withholding (SC W-4, Form WH-1603F's brackets for 2026 and 2027), its unemployment with the contingency assessment, deposits on the federal schedule, WH-1605 and WH-1606 figures and its W-2 file. Built 2026-12-21 (P9, third state): Alabama's withholding (A-4, the Department of Revenue's formula with its federal tax deduction), its unemployment, A-6 and A-1 deposits, A-3 figures and its Form 10 W-2 file. Built 2026-12-26: Illinois (IL-W-4, IL-941), Virginia (VA-4, VA-5 or VA-16, VA-6) and Arizona (the A-4's percent of pay, A1-QRT, A1-R), and time off: policies, balances, days off paid by the next pay run, and balances on pay stubs.

### Live inventory by barcode (L25, planned 2026-12-25; I1 to I5 built 2026-12-26, the trial on real phones still to do)

Stock kept right by scanning with a phone's camera or a scanner: the vendor's paperwork or the purchase order says what should arrive, the scan confirms what did, and nothing posts until a person finishes. Plan, sizes and decisions in `docs/dev/barcode-inventory-plan.md`: I1 a trial on real phones, code rules (UPC and EAN forms, several codes per item) and the Scan page; I2 receiving, with or without an order; I3 products from vendor invoices and files; I4 counting and moving; I5 picking and selling; I6 lots from GS1 codes and scanning without a connection. About 20–35 M tokens. Built, I1 to I6, 2026-12-26 to 12-27, all but the trial on real phones; the rules are in the area files the plan names.

### Wholesale and retail editions (L17 and L18, decided 2026-11-29)

Both follow the L11 rule: an edition only changes the starter chart, the menu's lead areas, a few words and the reports listed first. Every new feature below is a company setting or a page that works in every edition (as L15's settlements can be turned on in any edition), and the edition leads with it.

**L17 Wholesale**, for a distributor that buys in bulk, holds stock in one or more warehouses and sells on account to other businesses. Already there: sales orders, purchase orders with the 3-way match, price levels, quantity breaks and price rules, credit limits and credit holds, warehouses and bins, lots and serials, landed costs, reorder points and reorder stock. Slices:
- **W1 the edition and reservations.** Starter chart (Inventory, Cost of Goods Sold, Freight In, Freight Out, Sales Discounts, Sales Returns), menu leading with sales orders, purchasing and inventory, reports first (sales by item and by customer, stock status, open orders). A setting for open sales orders to hold their stock: available is on hand less what's held, and a sale or another order that would use held stock says so before it's saved (a warning, as in QuickBooks Enterprise; decided 2026-11-29: nothing is refused).
- **W2 fulfilment.** Pick lists per warehouse in bin order, packing slips, partial shipments from an order, each shipment invoiced (or the order invoiced once complete), backorders (what wasn't shipped stays open on the order and is offered when stock arrives; a backorder report), shipping charges and tracking numbers on the shipment.
- **W3 units of measure.** An item's base unit plus units it's bought or sold in (case of 12, pallet of 40 cases), each with its own price and barcode; stock and cost kept in the base unit. Touches costing, the items spreadsheet and every line form, so it's the largest slice.
- **W4 customer terms.** Customer item numbers and descriptions printed on their documents, case packs and minimum order quantities, price lists per customer or level as PDF or spreadsheet, drop shipping (a purchase order shipped by the vendor straight to the customer; the bill and the invoice post without the stock passing through a warehouse).
  Decided 2026-11-30, before building:
  - *Customer item numbers* are their own records (customer, item, their number, their description), set on the customer's page; not the inbox's learned codes, which only match documents, though a customer's numbers match their purchase orders in the inbox too. A line for the item on that customer's documents starts with their description (the form fills it when the item is picked, the server when a line comes without one), and printed documents carry their number in a "Your item no." column, or after the description when the design has none (as lot numbers do). A sub-customer uses its own numbers, else those of the customer it's billed with.
  - *Case packs* are the item's pack (C329's pack and pack size, the carton it comes in), not a second figure: an item can be marked "sold only in whole packs". *Minimum order* is a quantity in base units on the item. Both warn, as held stock does (W1), on the new invoice, sales receipt, estimate and sales order forms, counting the item's lines together in base units; nothing is refused, and credit memos don't warn.
  - *Price lists* are the existing price list report (a customer or price level, as PDF, Excel or CSV, emailed from the report): it gains the customer's item numbers and descriptions, a row per unit (W3) at its price, the pack and the minimum; customer and price level pages link to it.
  - *Drop shipping* is chosen per sales line ("Drop ship", inventory products only), since one order can mix lines from the warehouse and from vendors. Such a line takes no stock, so its invoice posts only income. From a sales order, "Order drop-ship lines" makes one purchase order per vendor (the item's preferred vendor, or one chosen) shipping to the customer's shipping address and linked to the order; any purchase order can also be marked as shipping to a customer. Receiving a drop-ship order records the vendor's shipment and never puts stock in, and its bill's item lines post to the item's cost of goods sold account with no stock layer; a vendor credit for them credits it back. So cost of goods sold is recognized with the vendor's bill, as QuickBooks does for drop-shipped goods, rather than through a clearing account matched to the invoice. Drop-ship lines are never held, backordered or picked, and drop-ship orders don't count as stock on order for reordering.
- **W5 returns.** Return authorizations with a number, reason and restocking fee; returned goods into stock or written off; the credit memo made from the authorization; returns to vendors the same way.
  Decided 2026-11-30, before building:
  - A *return authorization* is to credit memos what a sales order is to invoices: it posts nothing, has its own number (RA-1001, RA-1002 …), the customer, a reason, their reference, a restocking fee as a percentage, and lines priced as they'll be credited. Made from an invoice ("Return goods" on it), its lines start as the invoice's item lines at their prices and units, and it can't return more of an item than the invoice sold (counting the invoice's other authorizations that aren't cancelled); made on its own, lines are priced at the customer's price.
  - *Receiving* the goods makes the credit memo in the same save: for each line, how many go back into stock and how many are written off (damaged). There's no separate receipt posting first, so stock and the credit never disagree; a partial receipt makes a credit memo for what came, and the authorization closes once everything has come back, or is closed by hand for the rest. Voiding such a credit memo opens the authorization again; changing it may change prices, dates and wording but not what came back (void it and receive again).
  - *Written off* is a credit memo line ticked "Not back in stock" (also on plain credit memos): the customer is credited, no stock comes back, and the goods' cost moves from cost of goods sold to Inventory Shrinkage, the account stock counts already use, so the item's margin isn't charged for goods it no longer sold.
  - The *restocking fee* is a line on the credit memo for the item "Restocking fee" (a service on "Restocking Fees" income, made on first use, untaxed unless its box is ticked): the percentage of the goods credited on that credit memo. Credited lines post to the items' income accounts, as every credit memo does (not "Sales Returns and Allowances"; that account stays for allowances entered by hand).
  - Drop-shipped lines (W4) return to the vendor, not to you: their credit memo line is drop ship too, so nothing comes into stock.
  - *Vendor returns* mirror it: a vendor return (VR-1001 …) for a vendor, made from a bill or on its own, with the vendor's RA number, a reason, a restocking fee the vendor charges and lines at cost. *Shipping* goods back makes the vendor credit in the same save: stock leaves at its cost as vendor credits already do, and the fee is a negative line on "Restocking Fees Paid" (cost of goods sold). Drop-ship lines credit cost of goods sold, as W4's vendor credits do. Lot and serial items aren't sent back this way, as for vendor credits.
  - Each prints from its page for the customer's or the vendor's box. Not emailed from OpenBook in W5.
- **W6 reports.** Gross margin by item, customer and sales rep; stock turnover and days on hand; fill rate and backorder age; open sales and purchase orders.
  Decided 2026-12-06, before building:
  - *Margin by item* is the existing **Profit by product** report. It gains the cost of drop-shipped lines (W4), which never pass through stock: what the vendor billed for that item on the drop-ship purchase orders of the line's sales order (whenever it's billed), else the average of the item's drop-ship bill lines up to the period's end, else its purchase cost. So a drop-shipped sale and its cost are paired in the report even when the bill lands in another period of the profit and loss.
  - *Margin by customer* and *by sales rep* are new: each invoice, sales receipt and credit memo in the period with its sales before tax (after whole-document discounts) and its cost (the stock that left or came back for it, plus drop-shipped lines as above), by the customer billed or the document's sales rep. Channel orders have neither, so they stay in Profit by product and Sales by channel. Goods returned and written off (W5) keep the cost of their sale, so a damaged return shows as lost margin on the item and customer.
  - *Stock turnover* is new: per inventory item over a period, the cost of what was sold (less what came back), the average stock value (the day before the period, each month's end within it and its last day), turnover (cost of sales ÷ average value) and days on hand (days in the period ÷ turnover), with units sold and on hand.
  - *Fill rate* is new: sales orders dated in the period (not cancelled), by customer: units ordered, units on each order's first shipment, units shipped so far, unit fill rate (first shipments ÷ ordered) and order fill rate (orders shipped complete the first time). Drop-shipped lines count with the rest. *Backorder age* is the existing Backorders report's days waiting.
  - *Open sales and purchase orders* are the existing reports; they already count W2's shipments and W3's units, so nothing changes.
  - Margins and turnover are about cost, so a permission set that hides cost (L22 S5) refuses them, as it does Profit by product; someone limited to their own customers (L22 S3) gets the fill rate (built from their own orders), not the cost reports.
- **W6 (2026-12-06): complete.** Profit by product counts drop-shipped lines at what the vendor billed; new reports Margin by customer, Margin by sales rep, Stock turnover (with days on hand) and Fill rate; backorder age and open orders were already reported. Details in `docs/dev/reports.md`. L17 is complete.
- **W1 (2026-11-29): complete.** Edition `Wholesale` with its menu, shortcuts, reports first and five starter accounts; `Company.ReservesStockForOrders` (Settings → Stock, on in the edition) with stock held for open orders worked out by `StockReservations` (shared with reordering) and warnings on the invoice, sales receipt and sales order forms, an open order's page and the item page. Details in `docs/dev/inventory.md` and `docs/dev/projects-and-assets.md`.
- **W2 (2026-11-29): complete.** Each shipment is an invoice from the order (decided: invoicing an order only once complete isn't built, since shipping before invoicing would need goods-shipped-not-billed accruals). Stock goes to the oldest orders first (`StockReservations.ShippingAsync`): a Stock column (Ready, Part, Waiting) on the order list, "What's in stock for it now" when invoicing an order, the rest left as a backorder, and a Backorders report; a printable pick list by bin and by order; ship via, tracking number and a shipping charge (a Shipping line) on the shipment's invoice, editable later and printed. Packing slips are the existing packing slip design. Details in `docs/dev/inventory.md` and `docs/dev/sales.md`.
- **W3 (2026-11-30): complete.** Units per item (size, own price, barcode) on every sales document, purchase orders, bills and vendor credits; stock, cost, reports, holds and shipping count base units; automatic prices move a unit's price by the item's share. Not done: units on recurring templates and the items spreadsheet. Details in `docs/dev/inventory.md`.
- **W4 (2026-11-30): complete.** Customers' item numbers and descriptions (`CustomerItem`, a card on the customer's page) start their lines and print on their documents (a "Your item no." column, or after the description); case packs are the item's pack, with "Sold only in whole packs" and a minimum order warning on the new invoice, sales receipt, estimate and sales order forms; the price list gains their numbers, a row per unit, case pack and minimum; drop shipping per sales line, with purchase orders made per vendor from the order, shipping to the customer, receiving nothing into stock and billing to cost of goods sold. Details in `docs/dev/inventory.md`.
- **W5 (2026-11-30): complete.** Return authorizations (RA-1001 …) from an invoice or on their own, with a reason, their reference and a restocking fee; receiving the goods makes the credit memo, each line back in stock or written off (cost to Inventory Shrinkage; "Not back in stock" also on plain credit memos), less the fee on its own line; vendor returns (VR-1001 …) from a bill or on their own, shipping them makes the vendor credit less the vendor's fee. Drop-shipped goods go back through both without touching stock. Details in `docs/dev/inventory.md`.
- Not planned: EDI (each trading partner's own specification and network fees), shipping-label printing and carrier rate shopping, warehouse handheld scanners beyond today's barcode pickers, manufacturing beyond assemblies.

**L18 Retail**, for a shop with its own till. OpenBook doesn't ring up sales (decided 2026-11-29): the POS does, and OpenBook takes its day's figures, as the e-commerce edition takes channel payouts (`channels.md`). Slices:
- **R1 the edition and the day's sales.** A daily sales summary per store and register: sales by department or category, discounts, returns, sales tax collected, and tenders (cash, each card type, gift cards, store credit, checks); posts one entry, refused unless what was sold (after discounts and returns, with tax) equals the tenders plus or minus the drawer's over/short. Card tenders go to a clearing account that the processor's deposits clear, cash to the drawer's account until it's banked. Starter chart (sales by department, card clearing, cash drawers, gift cards outstanding, over/short), menu leading with daily sales and inventory.
- **R2 POS imports.** Daily summary and item sales reports from Square, Shopify POS, Clover and Lightspeed, and any CSV with a column map; never imported twice. Live connections later behind the same interface: Square is already connected for payment links, and Shopify POS sales may come through the existing Shopify connection.
- **R3 stock.** Item sales from the POS reduce stock, matched by SKU or barcode as channel orders are (unknown SKUs wait for review); shops that don't track items post by department only. Counts and shrink already exist.
- **R4 cash.** Drawer counts at close (by note and coin, or a total), over/short posted with the day, the change fund kept like petty cash, cash taken to the bank as a deposit from the drawer account.
- **R5 gift cards and store credit.** Cards sold and spent at the POS kept in the liability account per card number where the POS reports them; outstanding cards and store credit reports. Unclaimed-property rules differ by state, so OpenBook reports old balances and posts nothing on its own.
- **R6 reports.** Sales by department, store (location), register, day and hour; tender summary; over/short by register and person; margin by department; sales per square foot or per hour open from figures the shop enters.
- Not planned: an OpenBook register or card readers, loyalty programmes, layaway beyond retainers, the retail inventory method.

### Several companies in one install (L19, decided 2026-11-29)

Separate companies side by side, like opening different QuickBooks files: each has its own books, users, settings, backups and audit chain, and nothing crosses between them. Combined reports, intercompany entries and a second currency aren't part of it (L2 stays on hold).

- **Status (2026-12-17): first part built, for OpenBook Desktop and Server for Windows.** Decided 2026-12-17 in place of the design below: one company is open at a time, as with QuickBooks files, and one process serves them in turn. Opening another (Settings > Companies, or the Desktop tray icon) backs up the open company, closes it and opens the other at the same address; the browser that asked is signed in there when that company has the same user and password. On Server for Windows only admins switch, and everyone moves with them. A closed company's jobs catch up when it opens. Each new company is its own folder under `Companies` beside the first, which stays where it was, so nothing moves for an existing install; companies are archived, never deleted; commands take `--company`. Details in `docs/dev/install-and-moving-in.md` ("Several companies"). Not yet: Docker and PostgreSQL installs (one company each, as before), and reaching several companies from the internet.

- **One company per database stays.** Each company is its own SQLite file or PostgreSQL database, so the ledger triggers, backup and restore, `move-to-postgres`, the books check, encryption at rest and the audit chain work per company as now. A small company list in the install's data folder names each one (id, name, where its data is, created, archived) and is the only thing shared.
- **What assumes one company today**, and has to change: `CompanyTime` and `CompanyRegion` are static per process (`CompanyTime` is read in about 400 places); the DbContext gets one connection string at startup (`Infrastructure/DependencyInjection.cs`); the 14 background services (backups, recurring posting, bank and channel sync, scheduled email, webhooks, audit chain linking and the rest) each run for one company, and job leases and job status live in its database; caches such as the report history; Data Protection key folders; addresses that leave OpenBook (customer portal and payment links, Stripe, Plaid and Twilio callbacks, invitations), which must name the company; the CLI, API keys and add-ins; the Desktop install's single file in Documents.
- **Choosing the company (to decide in the design).** In the address (`/c/{company}/…`) or by a cookie. The address is safer: two tabs can hold two companies, and every link that leaves OpenBook names its company. An install with one company keeps today's addresses, so nothing changes for it.
- **Sign-in (to decide in the design).** Users stay per company, as each company's file already holds them, so a backup or a move carries its users; a person in several companies signs in to each. One sign-in across companies can follow if it's wanted. Creating, renaming and archiving (never deleting) companies needs an install-level administrator, a new idea: on Desktop the person at the computer, on Server one named in the server's settings.
- **Existing installs.** Their company becomes the first on the list with its addresses unchanged; no data moves. `/api` keeps answering for that company, and a company-named API path is added (an `api-stability.md` change notice).
- **Tests.** Two companies in one host never see each other's data, checked across every page kind and API area (in the manner of `AccessibilityTests`' sweep), and each background job runs for each company with that company's time zone.
- Not planned: combined or consolidated reports, intercompany entries, several companies in one database, a second currency.

### Second audit and what it led to (2026-11-24)

A review of everything written since the November 3–4 audit (about 42,000 lines): 121 findings in six areas (sales and payments, purchases and banking, nonprofit, inventory and imports, projects and reports, platform and security), all fixed or answered, each with its tests (`SecondAudit*Tests`). Built alongside, from the gaps found: Microsoft's sign-in for sending email, bills by email, passkeys, refunds from inside OpenBook, saved cards and automatic payment (Stripe only: Square and PayPal need more than their checkout pages), use tax, backup withholding (not Form 945), sales rep commissions (no margin-based commission), and erasing a person's details (documents, the audit log and earlier backups keep what the law or their own design makes them keep). CI gained Linux tests and the Docker image.

### Backlog (from L4)

| Item | Why it waits |
|---|---|
| Plaid and GoCardless bank feeds | **Plaid built 2026-11-19** (a second provider behind the bank connection interface, with the company's own Plaid keys under Settings → Plaid). GoCardless Bank Account Data stopped taking new sign-ups in July 2025 and covers only European and UK banks, so it isn't planned. |
| Fixed-width positive pay | Each bank uses its own layout. Today's positive pay file is CSV. |
| Sending documents by text message | **Built 2026-11-21**: invoices, estimates, credit memos and sales receipts texted with a "View" link (and a pay link) through the company's own Twilio account (Settings → Text messages), only to customers recorded as having agreed; a STOP reply switches the customer off. Checked against a stand-in for Twilio, not a live account. Not done: other providers, saved text wording, texting many at once, delivery status from Twilio's callbacks. |
| Partial and pending builds (decided and built 2026-10-26) | A build that's short can be saved as **pending** (posts nothing, touches no stock; a pending list shows what's short) and finished later with "Build now", posting on that date. When short, the build page also offers to **build what you can** now and leave the rest pending. Components are **not** reserved. |
| Kits with their own stock (decided and built 2026-10-26) | Bundles stay stockless; pre-packed kits are **assemblies**, and the item page says so. New per-assembly option **auto-build on sale**: a sale short of finished units builds the shortfall from components in the same save. Bundles don't get their own stock. |
| Desktop for Mac (from L13) | **Not planned soon (decided 2026-12-12).** OpenBook Desktop is packaged for Windows only: the installer, the tray app and the updater are Windows programs, and the macOS installer L13 named wasn't built. A Mac version needs its own tray app and package, Apple signing and notarization, and its own update file. Until then a Mac can run the server edition in Docker. Don't start without a new decision. |
| 1099 e-filing through IRIS (from L6) | **File built 2026-12-25**: OpenBook fills the portal's own CSV template (1099-NEC and 1099-MISC) for people to upload, prints the IRS's Copy B for vendors, and **Reports → January filing** shows the count, the due dates and what's missing. Not tried on the real portal, which needs a Transmitter Control Code. Not done: sending the forms from OpenBook (the A2A XML interface needs a code of its own and software testing with the IRS), corrected forms, state copies, and 1099-INT. |
| Square and PayPal payment links (from L3) | **Built 2026-11-19**: both behind the payment gateway interface, chosen under Settings → Online card payments (one provider at a time). PayPal's approval is taken by OpenBook, never for an amount no longer owed; PayPal was checked end to end in its sandbox (2026-11-19), and Square in its sandbox on 2026-11-26: a payment recorded, an outdated link cancelled at Square, and a refund made from OpenBook. |

---

## Token usage estimate (building with Claude Code)

### How to read these numbers

In an agentic coding session, every tool call re-sends the conversation so far. Most tokens processed are therefore **cached input re-reads** (typically 85–95%), which are billed and rate-limited far more cheaply than fresh input or output. Figures below are:

- **Total**: all tokens processed (cache reads + fresh input + output)
- **Output**: tokens Claude writes (code, tests, explanations)

Per-feature assumptions, including tests, a build/test loop and normal debugging:

| Size | Example | Total | Output |
|---|---|---|---|
| S | CRUD list/screen, simple report | 0.5–1 M | ~10 k |
| M | Workflow with posting rules (invoice, pay bills) | 2–4 M | ~30 k |
| L | Reconciliation, FIFO, sales tax engine, Postgres + Docker | 5–10 M | ~80 k |

Estimates by milestone, and how they compared with what was used: `docs/dev/roadmap-history.md`.
