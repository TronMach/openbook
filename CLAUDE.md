# OpenBook

Open-source QuickBooks alternative in .NET 10. Plan: `ROADMAP.md` (finished milestones: `docs/dev/roadmap-history.md`).

Licence: AGPL-3.0-or-later. Dependencies must be MIT, BSD, Apache-2.0 or similar permissive (bundled fonts OFL); never a proprietary or GPL-incompatible package. Exceptions: axe-core's MPL-2.0 in the tests only (`$TestsOnly` in `tools/check-licences.ps1`, which fails if `src/` uses it), and the website's build tools (`website/CLAUDE.md`).

This file loads every session, so it keeps only what every change needs. More rules load by themselves when you work in a folder that has its own `CLAUDE.md`: `src/OpenBook.Web` (pages, components, endpoints), `src/OpenBook.Infrastructure` and `.Postgres` (migrations), `tests`, `website`. Everything else is in the area notes (`docs/dev`, index below).

## Commands

- Build: `dotnet build`. Run: `dotnet run --project src/OpenBook.Web` (migrates `openbook.db`; API under `/api`). Dev preview: `.claude/launch.json` → `openbook-web` on port 5188, data in `src/OpenBook.Web/openbook.dev.db`.
- Tests always go through `powershell -File tools/run-tests.ps1 [-Postgres] [-Changed] [-Filter …] [-NoBuild] [-Resume]`, which caps processors and parallel tests (uncapped runs froze and once blue-screened the user's computer). Full suites take about 15 minutes (SQLite) and 13 (PostgreSQL, on its own test server, `tools/pgtest.ps1`). Everything about the suites, CI and the licence check: `docs/dev/testing.md`.
- Testing schedule (decided 2026-10-29): per milestone, build, run the tests for the area touched (`-Changed` or `-Filter`), check new pages in the browser, commit on its own. Run the full SQLite and PostgreSQL suites once per 2–3 milestones and always before pushing, both at once (one `dotnet build`, then two runs with `-NoBuild`).
- Never put the owner's real name in code, docs, commits, metadata or releases; use `TronMach`.
- CI runs on every pull request, and its four test jobs are required on master: commit through a pull request. It doesn't replace running both suites before pushing.
- New migrations: the `dotnet ef` commands and rules are in `src/OpenBook.Infrastructure/CLAUDE.md`; read it first.
- The app's own commands (`reset-password`, `restore-backup`, `move-to-postgres`, `make-demo`, `verify-audit`, encryption and rekeying), the CLI, Docker and the Windows packages: `docs/dev/commands.md`. Build packages into `artifacts/`, never a temp folder (the checkout is excluded from the user's antivirus, temp folders aren't).

## User guide

- `docs/user-guide/` (Markdown, 34 numbered chapters, one per area, indexed in its `README.md`; a new area gets a chapter and an index line). Written for bookkeepers, not developers: menu paths and on-screen labels exactly as the pages show them, roles where an action needs more than standard. When a change renames a label, moves a page or changes a rule a chapter describes, update the chapter in the same commit.

## Website

- `website/` (Astro and Starlight, published to GitHub Pages): its rules are in `website/CLAUDE.md`. Its guide section is copied from `docs/user-guide`; write chapters there only.

## Layout

Domain (no EF/ASP.NET) → Application (use cases, `ILedgerStore`) → Infrastructure (EF Core; SQLite migrations) → Infrastructure.Postgres (PostgreSQL migrations only) → Api (minimal API endpoints, class library) → Web (Blazor host, maps the API).

## Ledger rules (do not bypass)

- Everything that affects balances posts through `PostingEngine` as a `JournalEntry`. No other code writes `JournalLines`.
- Money is `decimal` (or `Money`) in code and integer minor units (`AmountMinor`) in the DB. Never `double`/`float` in Domain (`ArchitectureTests` enforces).
- Posted entries are immutable. Corrections = `VoidAsync`, which posts a same-date reversal. Never delete.
- Every change writes an `AuditRecord` in the same save. A background job then chains each record to the one before by a SHA-256 hash (`AuditChain`, append-only by trigger; only `AuditChainService` writes it), which the books check works out again.
- DB triggers enforce balance-on-seal, immutability and append-only audit (overview in `SqliteLedgerTriggers`). New entries are inserted unsealed and sealed in the same transaction by `OpenBookDbContext.SaveChangesAsync`.
- Migrations: never edit an applied one, never let EF rebuild the journal or audit tables, and keep SQL provider-neutral; the full rules are in `src/OpenBook.Infrastructure/CLAUDE.md`.
- Domain errors throw `DomainException` with a stable `code`; the API maps them to 400 (404 for `EntityNotFoundException`).

## Services

- "Today" is `CompanyTime.Today` (Application), never `DateTime.Today`: the company's `TimeZoneId` (IANA, Windows ids converted; null = the server's, which is UTC in containers), set in Settings. `CompanyTime` is static (one company per process), refreshed at startup, on a settings save and at the start of each hourly job run. Schedules (backups, report subscriptions, bank sync, "Send later") use `CompanyTime.Zone`. Timestamps shown on pages (audit, sessions, "Changed … by", emails sent) go through `InCompanyTime()`, never `ToLocalTime()`; services take "today" from their `IClock` with `CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone)`.
- Region (2026-11-06): `Company.Region` (null until chosen; chosen at `/setup` and in Settings, `Company.Regions` is the list `AppCulture` offers) decides how printed documents, emails and the jobs write dates, whoever opens them; screens keep each person's region. Text goes out in `CurrentCulture` down to the PDF renderer, so a service producing either holds `using var region = CompanyRegion.Use(company);` around the whole of the work (it follows awaits). A new thing that prints or sends text for someone outside needs that.
- Audit actor comes from `ICurrentUser`, which the host registers (`WebCurrentUser` covers both HTTP requests and interactive circuits).

## Rules for new work

The details live in the area notes below; these are the ones every area has to follow. Page and form rules are in `src/OpenBook.Web/CLAUDE.md`.

Access:

- Pages need sign-in by default (`Components/Pages/_Imports.razor`); mark public pages `[AllowAnonymous]`. The `/api` group answers 401 instead of redirecting (`security.md`).
- A new page or endpoint that changes the books or settings needs a rule in `AccessRules` and a case in `AccessRulesTests`; a new page prefix needs an area in `PageAreas`; a new API area's prefixes go in `ApiScopes.Areas` (`platform.md`, `security.md`).

Services and data:

- Check everything, stage (`PostingEngine.StageAsync` / `StageVoidAsync`), then change documents, and save once (`banking.md`, `sales.md`).
- A document with an automatic number is made inside a turn (`IUnitOfWork.BeginTurnAsync`), begun before anything is read and committed after the save (`sales.md`, `platform.md`).
- Nothing that changes the books may skip its audit record (the report history cache depends on it); new audit entity types go in `Links.ForAuditEntity`; ledger lines link to documents through `Web/Components/Links.cs`; keep audit snapshots free of secrets, since webhooks send them (`ledger.md`, `platform.md`, `sales.md`).
- A new accrual document type goes in `AccrualDocuments` with a derivation (`reports.md`); a new document source in the books check (`Documents`, `ReceivableSources`, `PayableSources`, `UndepositedSources`; `ledger.md`) and a label in `ReportCatalog.DocumentType` (`reports.md`). A new search kind needs a heading in `Search.razor` and an area in `SearchAreas` (`reports.md`).
- Secrets: protect with `ISecretProtector`, name the column `Protected…` (the PostgreSQL move re-protects those), add it to `DataExporter.Excluded`; an endpoint that returns a secret goes in the idempotency `SecretPaths` (`install-and-moving-in.md`, `platform.md`).
- Records two people may change at once go in `OpenBookDbContext.Versioned` (migration in both projects). An entity with two owned collections that both grow loads with `AsSplitQuery()` (`platform.md`, `ledger.md`).
- SQLite can't `ORDER BY` a `DateTimeOffset`: order in memory; store `DateTimeOffset`s in UTC for Npgsql (`sales.md`, `platform.md`).
- Outbound calls to addresses people type in go through `Net.PublicNetwork.Handler` (`platform.md`). A new background job takes a job lease and records its runs in `JobStatus`; a new anonymous path that takes tokens or passwords goes in the rate-limit lists (`platform.md`), and one for customers, donors or payment services also in `PublicPort`'s lists, or the public port won't answer it (`security.md`).
- A new reader of uploaded files or of a service's answers gets a target and a sample in `Fuzz/FuzzTests.cs` and `Fuzz/Seeds.cs`; values read from them stop at `Money.MaxAmount`, so their sums and products can't overflow.
- A new record type that takes files or notes goes in `AttachmentService.EntityTypes` / `NoteService.EntityTypes`, `EfAttachmentStore.ExistsAsync` and `RecordAreas.Of` (`purchases.md`, `install-and-moving-in.md`). A new item field needs a column in the items spreadsheet (`inventory.md`). A column referring to a customer, vendor or item without a foreign key needs a name the merger knows (`lists-and-fields.md`).

## Area notes (`docs/dev`)

Each area's rules, names and decisions. Read the file for the area before changing it: the large ones open with **Current rules at a glance**, so read that, then the section you need (Grep its heading). Update it (not this file) in the same commit; add a line here only for a new file or a rule every area must follow.
Rules go in the area file; how they came about (milestone narrative, measurements, replaced decisions) goes in `docs/dev/history/<same name>`, read only when you need why.

- `testing.md`: the test suites and how they run, the test PostgreSQL server, changed-only runs, checkpoints, CI, package licences, browser and accessibility tests, fuzzing, restore drills, form snapshots.
- `commands.md`: the app's own commands, the CLI, Docker, the Windows installer and the QuickBooks Desktop export helper.
- `roadmap-history.md`: status notes, plans and designs of finished milestones, and the token estimates by milestone.
- `ledger.md`: chart of accounts, closing and the closing password, journal entries and recurring templates, opening balances, audit log, segments (classes, locations, tags), cash forecast, adjusting entries, accountant package and partners, books check and the performance notes.
- `banking.md`: bank documents and their corrections, reconciliation, statement and OFX imports, bank feed review and rules, checks and positive pay, live connections, petty cash, recurring expenses.
- `sales.md`: customers, items, invoices, payments and returned payments, receipts, credit memos, refunds, deposits, estimates, terms, sub-customers, write-offs, late fees and reminders, sales orders and progress invoicing, retainers, billable expenses, advanced pricing, copying documents and batch invoices.
- `sales-online-payments.md`: online card payments (Stripe, Square, PayPal), payment links, saved cards and refunds through the provider, the customer portal, and receipt capture (`ReceiptService`).
- `sales-tax.md`: agencies, rates and codes, tax lines, dated rates, rates by address, nexus, the liability report and filings.
- `purchases.md`: vendors, bills, bill payments, vendor deposits and credits, 1099s, attachments, purchase orders, approvals, ACH, reordering, receipt capture and the document inbox.
- `purchases-checks.md`: scanned checks from customers, the capture side: the payer's account number, uploading, matching, stacks, recording, reading on this server, copies, the routing checksum, checks from a phone.
- `inventory.md`: FIFO and average costing, adjustments and counts, the items spreadsheet, bundles and assemblies, landed costs, warehouses and bins, transfers, lots and serials, labels and barcodes.
- `reports.md`: `ReportLedger` and cash basis, the statements, search, the report catalog and exports, comparisons, budgets, tax lines and the tax summary, the report builder, dashboard and scheduled reports.
- `forms-and-email.md`: form designs, columns and fonts, the renderer, printing and the print queue, email templates, the composer, links and history.
- `projects-and-assets.md`: projects, time, timers, the week grid and time sheets, mileage, billing runs, editions and the rate card, fixed assets and depreciation, loans.
- `channels.md`: sales channels, payout imports and live connections, orders, SKUs and returns.
- `settlements.md`: trucking: carriers, settlement statements and their codes, the trucking edition and setting; owner-operators, their charges, reserves and weekly settlements, and dispatch.
- `nonprofit.md`: restricted net assets and releases, functional expenses, gifts, pledges, recurring gifts, allocations, letters and statements, grants.
- `security.md`: sign-in throttling, cookies and sessions, two-factor, invitations, record areas, permission sets, single sign-on.
- `security-sales-access.md`: salespeople's access (L22): customer scope and the customer filter, what covers the whole business, hidden prices and cost, the discount limit and approvals, territories.
- `platform.md`: roles and access rules, API keys and OpenAPI, webhooks, concurrency and stale forms, encryption at rest, PostgreSQL, containers, logs and job status, CLI and PWA, add-ins and scoped keys, languages and regions, offline capture, rate limits, idempotency, job leases, limits.
- `install-and-moving-in.md`: company setup, backup and restore, imports (IIF, journal CSV, every migration reader), the data export, notes, registers, theme and shortcuts, scheduled backups, desktop and server installs, updates, moving to PostgreSQL, the QuickBooks Desktop export helper.
- `ui.md`: the simple view, centers, simpler forms and setup, access on pages, settings index, help, top bar and menus, home to-do list, phones, pickers, accessibility checks.
- `lists-and-fields.md`: custom fields and merging duplicates.
- `entry-and-pricing-plan.md`: the L20 plan (2026-11-30), built 2026-11-30 to 12-01: shortcuts page, line grids, custom fields on entry, item pop-up, saved drafts, paged lists, price lists..
- `check-scanning-plan.md`: the L21 plan (2026-12-03), built by 2026-12-06: reading checks from customers into payments and deposits..
- `sales-access-plan.md`: the L22 plan (2026-12-03), built by 2026-12-06: salespeople limited to their own customers, their prices, no cost, a discount limit with approval..
- `cloudflare-access-plan.md`: the L24 plan (2026-12-15; customers' links and staff access built, off until OpenBook is registered with Cloudflare; buying names not): internet access through the company's own Cloudflare account and web name.
- `barcode-inventory-plan.md`: the L25 plan (2026-12-25; I1, scan and look up, I2, receive by scanning, I3, vendor files, I4, count and move, and I5, pick and sell, built 2026-12-26; I6, lots, GS1 labels and no connection, 2026-12-27; rules in `inventory.md`, `purchases.md` and `platform.md`): scanning with phones and scanners to look up, receive, count, move and pick stock, and products from vendor files.
- `payroll.md`: payroll as built (L10 P1 + P2 first part, P3, P4a, P4b, P5, P6, P7, P8 first part, P9 North Carolina, South Carolina and Alabama, 2026-12-19 to 12-21; Illinois, Virginia, Arizona and time off 12-26): the switch, access, the calculator and its tables, paychecks, posting, the Social Security number, pay runs, quarters, year end (W-2s, the EFW2 file, 940, G-1003), direct deposit, deductions, benefits and tips, the states with no income tax, the states with income tax (North Carolina, South Carolina, Alabama, Illinois, Virginia, Arizona), time off, the 941 and 940 as IRS e-file data, past pay from another service's register and the comparison with it, what's still to do.
- `payroll-plan.md`: the L10 plan (2026-12-17), first part built 2026-12-19: employees, calculated federal and Georgia paychecks, pay runs, forms, direct deposit, the yearly tax tables and the verified test data.
- `test-speed-plan.md`: the plan for faster suites (2026-12-10): where the time goes (323 web tests, ~70% of it), which tests catch real bugs, and the steps T1–T11.
- `api-stability.md`: what API, webhook, CLI and add-in users can rely on, how breaking changes are announced, and the add-in API version (`PluginApi.Version`/`Oldest`; raise `Version` when the add-in contract grows). Update its change log with any such change.
