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
| V1.2 | Banking pro | OFX/QFX/QBO import, bank feed review queue (match/categorize/exclude), bank rules, duplicate detection, undo reconciliation, check printing | L |
| V1.3 | A/R complete | Estimates → invoice, credit memos & refunds, payment terms, recurring invoices, PDF invoice templates, SMTP email, customer statements, undeposited funds, discounts, A/R aging | L |
| V1.4 | A/P complete | Vendor credits, recurring bills, attachments on any transaction, 1099 flagging, A/P aging | M |
| V1.5 | Sales tax | Rates, codes, combined groups, taxable items/customers, exemption certificates, liability report, tax payments | M–L |
| V1.6 | Inventory | Inventory / non-inventory / service items, FIFO cost layers, valuation report, quantity adjustments, reorder points | L |
| V1.7 | Reports, budgets, tax | Cash flow statement, comparative reports, drill-down, export PDF/CSV/XLSX, saved reports, sales/expense/open-items/1099 reports, budgets + budget vs. actual, tax-line mapping + tax summary | L |
| V1.8 | Multi-user & server | PostgreSQL provider, roles (admin/standard/view-only/accountant), encryption at rest (SQLCipher for SQLite), Docker image, full REST API, webhooks | L |
| V1.9 | Portability & UX | Transaction + opening-balance CSV import, full documented data export, QuickBooks IIF import, keyboard quick-entry, register view, notes on any record, dark mode | M |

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
| L8 | Migration | QBO API / QBXML, GnuCash, Xero/Wave/FreshBooks, scheduled cloud backups |
| L9 | Platform | Plugin system, PWA, offline capture (drafts that sync), CLI, localization. Plan and offline design below the table notes |
| L10 | Payroll — **on hold indefinitely (decided 2026-10-25)** | Not planned; don’t start without a new decision. If revived: recommend the **"payroll journal import"** option first (import totals from Gusto/ADP). Full payroll needs yearly tax-table maintenance indefinitely |
| L11 | Industry editions | Professional services, then e-commerce, then nonprofit (decided 2026-10-29), and trucking (decided 2026-11-25: L15, L16); the others not planned. Plan below the table notes |
| L12 | Advanced pricing | Price levels per customer (fixed percentage or per-item prices) as the baseline; price rules for promotions and exceptions (items, customers or levels, quantity range, date range, percent/amount/set price, priority, exclusive); quantity breaks per item; rounding; a defined order of application; list price and pricing source kept on every line; last price sold; price list and discounts-given reports. Researched from QuickBooks Enterprise Advanced Pricing, fixing its gaps (undocumented precedence, quantity breaks ignoring split lines) |
| L13 | Desktop and Server editions | One codebase, two installs. **Desktop**: self-contained Windows/macOS installer, SQLite in the user's Documents, listens on localhost only, scheduled folder backups on by default, no database or port settings shown. **Server**: the Docker image and compose stack with PostgreSQL, admin docs for HTTPS behind a reverse proxy, Data Protection keys and pg_dump backups. **Upgrade path**: a command that copies a SQLite company file into PostgreSQL (ledger protections kept, balance and audit checked afterwards) so a business can move from Desktop to Server. Screens adapt to the edition (e.g. pg_dump guidance instead of SQLite backup buttons) |
| L14 | Simple view | A QuickBooks Desktop-like way to use the same books for one-person businesses: a workflow home page, customer/vendor/item centers, a task menu bar, forms with accounting choices tucked away, plain error messages. A per-user setting; nothing removed or refused. Plan below the table notes (in Phase 2's notes, after L13) |

### Trucking (L15 and L16, decided 2026-11-25)

A real owner-operator's settlement statement was compared with OpenBook: its money posts to the cent, but nothing held the statement, its codes or its miles.

- **L15, the owner-operator** (a carrier pays us): A1 carriers, codes, settlements, posting, the trucking edition and an on/off setting for any other edition; A2 CSV import; A3 review against last week and the statement's balances; A4 operating statement (period, year to date, all dates, each per mile), loads, codes and reserves reports; A5 reading PDFs with Claude, chosen pages only; A6 local OCR as a backup, with warnings and checks; A7 load check and the guide.
- **L16, the carrier** (we pay owner-operators), after L15: B1 owners, trucks, open charges, advances, reserves; B2 the weekly run (bills, zero net, void rules, 1099 on gross, backup withholding, approval); B3 recurring deductions and interest; B4 loads and a simple load board; B5 invoicing loads, detention, pay rules; B6 fuel and toll imports; B7 statement PDF and email, PPD. The 1099 treatment was checked against IRS sources on 2026-11-26 (`docs/dev/settlements.md`, The 1099).
- Not planned: payroll, IFTA returns, ELD or GPS links, EDI, factoring.

**L15, A1 to A7 (2026-11-25): complete.** L16 started 2026-11-26 (the user asked for it before PR 26 was merged): B1 to B7 done; the 1099 treatment was checked against IRS sources on 2026-11-26: hauling pay usually needs no 1099, and the guide says so. Details in `docs/dev/settlements.md`.

### Entry, lists and pricing (L20, planned 2026-11-30)

Asked for by a user who enters many invoices by keyboard, keeps a large catalogue and gives a few customers their own prices (L17–L19 are the wholesale edition). Plan and sizes in `docs/dev/entry-and-pricing-plan.md`: E1 keyboard shortcuts page; E2 line tax shown and flipped per line; E3 line grids with a blank line always ready and arrow keys; E4 item custom fields on entry; E5 editing an item from the document; E6 saved drafts (own, admins all); E7 lists 100 at a time with search; E8 price lists showing only what differs; E9 custom fields changed on a price list; E10 price lists based on another list. Not built yet.

### Scanning checks (L21, planned 2026-12-03)

Read checks from customers and donors: upload scans or photos, OpenBook reads the payer, amount (figures and words), date, check number, memo and MICR line, matches the customer and invoices, and fills in a customer payment to check and save, into Undeposited Funds. Plan and sizes in `docs/dev/check-scanning-plan.md`: K1 checks as captured documents read with Claude (only the last four of the payer's account kept); K2 matching payer and invoices; K3 recording the payment or gift; K4 stacks, several per page, front and back; K5 deposit with a deposit slip; K6 local reading, duplicates, safeguards; K7 phones. No remote deposit to banks. Built, K1 to K7, 2026-12-05 to 12-06; the rules are in the area files the plan names.

### Salespeople's access (L22, planned 2026-12-03)

A salesperson sees only their own customers (or territories), only those customers' prices, never cost or margin, and needs a manager's approval past a discount limit. Plan and sizes in `docs/dev/sales-access-plan.md`: S1 users linked to sales reps, customer scope on permission sets; S2 the customer filter in every store, page, picker, search and API answer; S3 reports and exports; S4 prices only from the customer; S5 cost and margin hidden; S6 discount limit and quote approval; S7 territories and the guide. First access by record rather than area. Not built yet.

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
| 1099 e-filing through IRIS (from L6) | The IRS's CSV templates are only downloadable inside the IRIS portal and must match exactly, and the A2A XML interface needs a transmitter control code. OpenBook exports the filing data to copy into the template. |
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
