# Salespeople's access (L22, planned 2026-12-03)

The plan for a salesperson who visits their own customers, makes quotes and orders for them, and should see only those customers' prices, never cost or margin, and not give away more than a set discount without a manager. Not built yet. Each step is its own commit (or pull request) with its tests, the user guide chapter it changes (`08-users-and-backups.md`, `04-sales.md`, `03-items` as it applies) and its area notes; move each step's rules into `security-sales-access.md`, `sales.md` or `inventory.md` as it's built. Sizes follow `ROADMAP.md` (Token usage estimate): S 0.5–1 M tokens, M 2–4 M, L 5–10 M.

What exists: permission sets (`PermissionSet`, a level per area, `security.md`), `RecordAreas`, `AccessRules`, `ApiScopes`; customers' responsible person and `SalesRepId` on sales documents (a `Worker`, `sales.md`, Sales reps); price levels and price lists per customer (L12, L20 E8–E10); purchase approvals (`purchases.md`) as the pattern for holding a document.

The new idea, and the risk: until now access is per area. This adds access per **record** (which customers), so every list, picker, report, search, export, center, print, email, API answer and webhook-free path must apply the same filter. One query filter is the backbone (S2) so pages can't forget it.

## Order

| Step | What | Size | Needs |
|---|---|---|---|
| S1 | A user is a sales rep; customer scope on the permission set (**done** 2026-12-04, `security-sales-access.md`) | M | — |
| S2 | The customer filter everywhere (lists, pickers, documents, search, centers, API) (**done** 2026-12-04, `security-sales-access.md`) | L | S1 |
| S3 | Reports and exports under the filter (**done** 2026-12-04, `security-sales-access.md`) | M–L | S2 |
| S4 | Prices only from the customer: price lists and other customers' prices hidden (**done** 2026-12-04, `security-sales-access.md`) | M | S2 |
| S5 | Cost, margin and vendor prices hidden (**done** 2026-12-04, `security-sales-access.md`) | M | S1 |
| S6 | Discount limit and quote approval (**done** 2026-12-04, `security-sales-access.md`) | M–L | S4 |
| S7 | Territories (optional) and the guide (**done** 2026-12-04, `security-sales-access.md`) | S–M | S2 |

Total: about 20–35 M tokens. S5 can go alongside S2–S4 (different files).

## S1 Sales rep and customer scope (M) — done 2026-12-04

Built as planned except the link: workers already had `Username` (Projects → People → OpenBook user), which commissions and expense claims use, so no `Worker.UserId`. The rules are in `security-sales-access.md` (Customer scope). Not releasable on its own: until S2 the scope only decides who looks after new customers.

- ~~`Worker.UserId`~~: the existing `Worker.Username` links a sales rep to the person who signs in.
- `PermissionSet.CustomerScope`: `All` (today) or `Own` (customers whose responsible person, nearest up the customer tree, is the user's worker, plus customers in the territories they cover, S7). Migration in both projects; audit `permission_set` shows it.
- Only on permission sets, never the four roles, so nothing changes for anyone today. A set with `Own` and no linked worker sees no customers and its page says why.
- A new customer made by such a person gets them as responsible person, else they couldn't open what they just made.

## S2 The filter everywhere (L) — done 2026-12-04

Built as one EF query filter on customers and the sales records made out to them, applied per request and per interactive action; the rules are in `security-sales-access.md` (Customer filter). Differences from the plan: no separate `ICustomerScope` (`CustomerAccess` and the DbContext's `ICustomerFilter`); a sub-customer billed with its parent goes with the parent; the test walks the sales area's routes and links rather than being wired into `AccessRulesTests`, so a new sales route is in it by itself. Reports, the dashboard and exports followed in S3.

- `ICustomerScope` (scoped, from `ICurrentUser`): `All`, or the set of customer ids, worked out once per request or `Operations.RunAsync` turn. A circuit asks again each action (the scope can change when a manager reassigns a customer).
- Applied in the stores, not the pages: customers, sub-customers, estimates, sales orders, invoices, receipts, credit memos, payments, refunds, retainers, statements, the customer center, `SearchSelect` and `data-search` pickers, search (`SearchAreas`), record pages by id (outside scope = not found, as for a missing record, so ids can't be probed), attachments and notes on those records (`RecordAreas`), print and email, the customer portal links they send, `/api` (scoped keys inherit it).
- Documents with no customer (a cash sale with none chosen) stay visible to the area as today.
- Tests: one `CustomerScopeTests` that walks every page and API route under `sales` with a scoped user and two customers, and fails on any sight of the other customer's name, number or amount. Wired into `AccessRulesTests` so a new route can't skip it.

## S3 Reports and exports (M–L) — done 2026-12-04

Built as an allow-list rather than filtering every report: the customer reports run on the filtered records, and everything that adds up the whole business (statements, ledgers, the dashboard, the report builder, budgets, sales tax) is refused for a limited person, with the reason on the access page. Schedules are refused too, so no job ever runs a report for them. Rules in `security.md` (What covers the whole business).

- Sales reports (sales by customer/item/rep, open quotes and orders, A/R aging, statements, customer balance) run under the filter; the report builder's customer source too.
- Reports from other areas (P&L, balance sheet, bank) aren't in a sales set's areas anyway; the dashboard shows only scoped tiles.
- Export and the scheduled reports a scoped person sets up run as them.

## S4 Prices only from the customer (M) — done 2026-12-04

Built: price lists and price rules closed to a limited person (pages and API, but for quotes and last prices), the price list and discounts reports refused, and their customers' price lists locked (set by the office). The last two pieces followed on 2026-12-06: a set option hiding list prices (`PermissionSet.HideListPrice`, rather than `ShowListPrice`, so it reads like `HideCost` and defaults to off), and the customer's price beside each item in the line picker, for everyone. "Last price sold" already shows only their customers' history (S2). Rules in `security.md` (Prices).

- With `Own`, the price lists page, other customers' price lists and the "pricing source" link to them are out of reach; an item page shows its own list price only (or none, a set option `ShowListPrice`).
- On a quote or order, the line price is the customer's (price list, then level, then item price) as today; the picker shows that price, not the list price, beside each item.
- "Last price sold" shows only the scoped customer's history.

## S5 Cost and margin hidden (M) — done 2026-12-04

Built as planned for item cost, stock value and margins on pages, reports and the API, by closing what is about cost and leaving cost out elsewhere. Vendor prices and purchase history are hidden by leaving purchases out of the set (bills and orders are what was paid), not field by field; the invoice has no profit panel today. Rules in `security.md` (Hide cost).

- `PermissionSet.HideCost`: item cost, average and FIFO cost, margin and markup, vendor prices, purchase history, landed costs, inventory valuation, and gross profit columns on sales reports and the invoice's profit panel left out — at the store/DTO, so the API doesn't return them either.
- Any set, not only scoped ones (a warehouse clerk may need quantities without cost).

## S6 Discount limit and approval (M–L) — done 2026-12-04

Built as planned for quotes and sales orders; the rules are in `security-sales-access.md` (Discount limit). Decisions: the customer's price is `Prices.Quote` at the document's quantities, so price rules count as theirs; a line's discount and the document's combine (`1 − (1 − line) × (1 − document)`), and negative lines on income accounts count as document discount. No named approver: accountant level in sales (by `AccessRules`), with no limit of one's own, never the person who saved the prices. Invoices and sales receipts past the limit are refused rather than held (a held invoice would touch receivables, the books check and every report) and there's no `CanInvoice` option: invoices from an approved quote or order go through at its prices, and a refusal says to make a quote or order. Recurring invoice templates are checked on save. An approval stays when the document is saved again with word-for-word the same reasons. Credit memos aren't checked. The limit reaches services from the database (`CustomerAccess`), not a claim.

- `PermissionSet.MaxDiscountPercent` (null = no limit): the lowest a line may go below the customer's price, line by line and on the document's discount.
- Over the limit: the quote or order saves as **Waiting for approval** (as bills do); it can't be sent, printed for the customer, turned into an order or invoice, or offered in the portal until someone with accountant level in sales (or a named approver, not the person who made it) approves or sends it back with a note. The home to-do list shows what waits.
- Invoices made directly by a scoped person follow the same rule (held, not posted) — or the set can forbid invoices and leave them to the office (`CanInvoice`).
- Audit records who asked and who approved, with the prices.

## S7 Territories and the guide (S–M) — done 2026-12-04

Built as planned; the rules are in `security-sales-access.md` (Territories). Decisions: a customer is reached through its responsible person **or** its territory (each found by its own walk up the tree, from the customer it's billed to); who covers what is a table of its own (`TerritoryCovers`), saved from the person's form on Projects → People and audited on the person; territories, the customers in them and the cover all need accountant level (sales, or projects for the cover), stricter than the responsible person (standard), since they hand out whole groups of customers; someone limited to their own customers changes none of them (`territory.locked`), as with price lists in S4. A territory with customers in it can't be switched off, so no customer is left in a switched-off one. Not `Versioned` (a name and a switch). A merged customer's territory goes to the one kept when that has none of its own or up the tree. The plan's `## S7` heading appeared only once here; nothing to fix.

- Optional `Territory` (name; customers belong to one; a rep covers several) for teams sharing customers; scope = own customers plus territories.
- Reassigning: a customer's responsible person changed by a manager moves access at once (the scope is worked out per request).
- Guide: `08-users-and-backups.md` (Permission sets: customer scope, hide cost, discount limit), `04-sales.md` (approval of quotes), a worked example "Setting up a salesperson".

## Not planned

Hiding individual items or item groups per person, field-level rules beyond cost, scoping vendors or projects (the same filter could follow later), commission statements for reps to see.
