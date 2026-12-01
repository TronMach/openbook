# Entry, lists and pricing (L20, planned 2026-11-30)

The plan for a batch of changes asked for by a user who enters many invoices by keyboard, keeps a large catalogue and gives a few customers their own prices. Built so far: E1–E5 (2026-11-30), E7–E10 (2026-12-01). E6 is left. Rules of built steps live in their area's notes. Each step is its own commit (or pull request) with its tests, the user guide chapter it changes and its area notes. Sizes follow `ROADMAP.md` (Token usage estimate): S 0.5–1 M tokens, M 2–4 M, L 5–10 M.

L17–L19 are the wholesale edition (on its own branch), so this is L20.

## Order

| Step | What | Size | Needs |
|---|---|---|---|
| E1 | Keyboard shortcuts page and home card (**done** 2026-11-30, `ui.md`) | S | — |
| E2 | Line tax always shown, flip per line (**done** 2026-11-30, `sales-tax.md`) | S | — |
| E3 | Line grids: a blank line always ready, arrow keys, line shortcuts (**done** 2026-11-30, `ui.md`) | M | — |
| E4 | Item custom fields on document entry (**done** 2026-11-30, `lists-and-fields.md`) | M | E3 |
| E5 | Edit an item in a pop-up from the document (**done** 2026-11-30, `ui.md`, `sales.md`) | M | E3 |
| E6 | Saved drafts on the server | L | — |
| E7 | Lists 100 at a time, with search (**done** 2026-12-01, `ui.md`) | M–L | — |
| E8 | Price lists that show only what differs (**done** 2026-12-01, `sales.md`) | M–L | E3 |
| E9 | Custom fields changed on a price list (**done** 2026-12-01, `lists-and-fields.md`) | M | E4, E8 |
| E10 | Price lists based on another list (**done** 2026-12-01, `sales.md`) | M | E8 |

Total: about 30–50 M tokens. E1, E2, E6 and E7 don't depend on anything and can go in any order or alongside each other (different files).

## E1 Keyboard shortcuts page (S) — done 2026-11-30

Built as planned; the rules are in `ui.md` (Keyboard shortcuts page). The top bar's Help became a small menu (the guide for this page, the whole guide, keyboard shortcuts).

- `/shortcuts`, linked from the top bar's Help, the `?` dialog ("See all shortcuts") and the home card. Groups: anywhere (`/`, `?`, `g` then `?`, `Ctrl + Enter`), go to (`g` + letter), new (`n` + letter), pickers (arrows, `Enter`, `Esc`), line grids (E3's keys, added as they're built), registers (`Alt + Q`), email composer (`Ctrl + B/I/K`, not listed anywhere today).
- One list feeds the page and the `?` dialog (the dialog reads it from the page's data or a shared JSON rather than its own array in `shortcuts.js`). A test checks every key `shortcuts.js`, `searchselect.js`, `email.js` and the line grid handle is on the list.
- ⌘ instead of Ctrl on a Mac (from `navigator.platform`/`userAgentData`); a print style for a one-page sheet.
- Home: a "Work faster with the keyboard" card with five keys and a link; each person can hide it (a per-person preference like the menu pictures' hide setting).
- Guide: `02-finding-your-way.md`, Keyboard shortcuts. `HelpTopics` for `/shortcuts`; `AccessibilityTests` picks the page up.

## E2 Line tax (S) — done 2026-11-30

Built as planned; the rules are in `sales-tax.md`. The column shows when the company has any active tax code (a company that charges no tax sees no column).

Today `SalesLinesEditor` shows the Tax tick box only once a tax code is chosen, so people think there isn't one. `SalesLineModel.Taxable` already overrides the item's default per line, and saves.

- The Tax column always shows on item lines; with no tax code the choice is kept and counts once one is picked.
- A line flipped from its item's default says so ("item: not taxable").
- A tick box in the column heading sets every line.
- Applies to every form using `SalesLinesEditor` (invoices, receipts, estimates, credit memos, sales orders, recurring and batch invoices).

## E3 Line grids (M) — done 2026-11-30

Built as planned; the rules are in `ui.md` (Line grids). Decided while building: in a picker, `Alt + Down` opens the list (as planned) rather than moving the line, so a line is moved down from any other box; `Ctrl + E` waits for E5. Not changed: bank spends and receives and carrier settlements keep "Add line" (FormFlowTests' settlement test still clicks it); they can become grids later with `LineGrid`, `LineActions` and `DecimalBox`.

`SalesLinesEditor`, `BillLinesEditor`, `JournalLinesEditor` (and purchase order lines, if they don't use one of these).

- **Always a blank line.** Picking an item (or account) on the last line adds an empty line under it; "Add line" goes (Add discount stays). The blank line has no remove button and isn't saved (`SalesLineModel.IsBlank`, `Drafts`). Drafts, copies, edits of saved documents and `?item=` all end with one. `FormFlowTests` clicks "Add line" today: change it.
- **Numbers don't change by themselves.** Quantity, rate, amount, debit and credit become text boxes with `inputmode="decimal"`, so arrows and the scroll wheel never change them. Check parsing in other regions (a comma decimal) against how `type="number"` read them.
- **Arrow keys** (a script on `table.entry`, like `searchselect.js`): Up and Down move to the same column one row up or down; Left and Right move to the next box only when the caret is at the start or end of the text; Enter in the product picker chooses and jumps to quantity. With a picker's list closed, Up and Down move rows; typing or `Alt + Down` opens the list (`searchselect.js` opens it on Down today).
- **Line keys:** `Ctrl + Delete` removes the line, `Alt + Up/Down` moves it, `Ctrl + D` duplicates it, `Ctrl + E` edits its item (E5).
- A browser test drives a whole invoice by keyboard to a saved record; `AccessibilityTests` still pass.

## E4 Item custom fields on entry (M) — done 2026-11-30

Built as planned; the rules are in `lists-and-fields.md` (Custom fields, On entry and Saving). Also: new lines on a corrected invoice, receipt, credit memo or bill now get their item's values (they got none before); recurring invoices show no fields (templates don't keep line values; the invoices they make are stamped from the items).

Item fields marked for a document (`CustomFieldDocuments`, e.g. the Pack size preset) are copied onto its lines when it's saved (`CustomFieldStamper`) and show on the saved page and PDF, but not while it's entered.

- Load the active item fields for the document kind and their values for the items on the page (one query, like `ListColumnsAsync`). A field with `Placement = Column` gets a column; the rest a small line under the description, as printed.
- Picking an item shows its values at once.
- Each value can be changed for this line. The create command carries typed line values; the stamper uses them over the item's. Order: the line → the customer's price list (E9) → the item.
- Drafts keep typed values. Guide: `04-sales.md` (and purchases for bills and orders).

## E5 Edit an item from the document (M) — done 2026-11-30

Built as planned for the sales forms (`SalesLinesEditor`); the rules are in `ui.md` (Line grids) and `sales.md`. Not done: bills and purchase orders have no pencil (their lines show purchase cost, not the sales fields this panel changes); a later step can give them a purchase version of the panel.

- A pencil button by each line's item (`Ctrl + E`) opens a panel over the form, built like `QuickAdd` (no `<dialog>`, nothing on the form touched).
- Fields: name, description, sales price, taxable, income account, category, the item's custom fields, active; "Open the full item page" in a new tab for the rest.
- Saves through `Operations.RunAsync` with the item's version (`IRecordVersions`): someone else's change refuses it. Greyed out for people who can't change items (`CanPost`).
- After saving: the page's item list updates; automatic-price lines reprice; "Also update this line" copies a changed description, taxable setting and fields onto the line.

## E6 Saved drafts (L)

**Paused 2026-12-01 before starting** (usage window), on branch `claude/l20-lists-and-drafts-9d8442` after E7 (d525eaf3). Nothing of E6 is built. Next, in order: (1) `DocumentDraft` entity and `DocumentDrafts` table, migrations in both providers (check for `ef_temp_`), left out of the data export (like `CaptureDrafts`, but the whole table) and the books check, removed by `EfRecordEraser` for an erased customer or vendor; (2) a `DraftService` (save, keep on leaving, list own / all for admins, give to, discard and the 7-day "Recently discarded", open and take over, mark "became invoice 1043", delete on the real save) with its `AccessRules` cases; (3) `FormDraft<T>` (16 forms, `grep -rln "<FormDraft" Components`) keeps its API (`Key`, `Snapshot`, `OnRestore`, `ClearAsync`) but stores through `Operations.RunAsync` instead of sessionStorage (`obDrafts.*`), plus "Save as draft" and a summary (party, total, lines) per form; (4) finding them: top bar count, "Unfinished" tabs on Sales and Purchases (`Pager` from E7), the home to-do list, the offer on a new form; (5) tests on both providers (own only, admin all, give to, takeover, draft → document, erasure), guide sections, then the full SQLite and PostgreSQL suites together.

`FormDraft<T>` keeps typing in the tab's sessionStorage only: lost with the tab and invisible. Drafts move to the server, for every form that uses `FormDraft` (invoices, receipts, estimates, credit memos, sales orders, bills, vendor credits, purchase orders, journal entries, payments, bank spends and receives, deposits).

- **Storage:** a `DocumentDrafts` table (both providers): id, form key, owner, the form's JSON, summary (customer or vendor name, total, line count), kept automatically or saved, created, changed, changed by, discarded at, a version. Not books: no journal entry, no number (taken on the real save), not in reports, the books check or the data export. Erasing a customer or vendor deletes drafts naming them (`EfRecordEraser`).
- **Saving:** a "Save as draft" button; leaving the page keeps it automatically (marked so). A draft with no customer and no lines isn't kept. The real save deletes it.
- **Who sees what (decided 2026-11-30):** each person sees and continues only their own drafts; admins see everyone's, with a "Started by" column and filter, and can continue, discard or give a draft to someone else. Access goes through `AccessRules` (the form's own rule to open a draft; admin for others'), never `User.Can` in components.
- **One person at a time:** a draft open elsewhere says so ("Sam has this open since 10:42") with Open anyway; the person taken over keeps their later typing as a new draft. A draft saved as a document shows "This draft became invoice 1043" to anyone still on it.
- **Finding it:** top bar "Drafts (2)" (admins: "1 yours · 3 others"); an "Unfinished" tab on Sales and Purchases with Continue and Discard; the home to-do list (own drafts only); a new form offers the person's latest draft of that kind.
- **Discarding** asks first, naming the owner when it's someone else's. Discarded drafts stay 7 days under "Recently discarded" (own; admins all). Drafts older than 30 days are flagged, never removed without asking.
- **Continuing** restores as `FormDraft` does now, dropping what's gone (a paid invoice, a deleted item) and repricing.
- Tests: both providers; access (own only, admin all, give to); takeover; draft → document removes it; erasure.
- Guide: a section in `02-finding-your-way.md` and a line in each form's chapter.

## E7 Lists 100 at a time (M–L) — done 2026-12-01

Built as planned; the rules are in `ui.md` (Lists 100 at a time). Decided while building: the journal shows 100 a page too (it showed 50); registers page from the newest lines back; the Centers open on the page of names holding the chosen one (`names=`); search on the database-paged Sales and Purchases tabs reads every document of the tab's kind and searches it in memory (fast enough at tens of thousands; a database search can come later); the time week grid is left whole (it saves every row). "Tick all N that match" takes at most the batch change's 5,000.


- A shared `Pager` component: 100 rows, "1–100 of 2,340", Previous / Next and page numbers, `page=` in the address with every other filter kept. A search box (`q=`) on each list searches all of it before paging.
- **Records first:** Products and services (`/items`, no search today), the Item, Customer and Vendor Centers' left lists (search, but everything until you type), the Inventory stock table, Customers, Vendors.
- **Then documents with no limit:** sales orders, purchase orders, checks, purchase receipts, retainers, recurring invoices and bills, mileage, time sheet, expense claims, the document inbox, truck receipts, pledges, households, the load board, fixed assets.
- **Lists using "Show more"** (the Sales and Purchases tabs) move to the same pager; the journal and audit log's Newer / Older too.
- **Left whole:** pages that save every row at once (Pay bills, Apply credits, Batch invoices, Inventory count, Opening stock, Billing worksheet), which get search and filters instead; the chart of accounts; reports; pickers (already 50 matches).
- `/items` batch change: "Tick every item shown" ticks the page; a link offers "Tick all 2,340 that match", posting the filter instead of ids.
- Cut to 100 before drawing; pages that are still slow load one page from the database later (`docs/dev/ledger.md`, performance notes).

## E8 Price lists that show only what differs (M–L) — done 2026-12-01

Built as planned; the rules are in `sales.md` (Advanced pricing). Decided while building: the lines grid is an interactive island on the otherwise static level page; a percent or amount off is taken from the price before the list (the item's own until E10 adds bases); the items spreadsheet's level columns take the same text as the CSV ("12.50", "10% off", "2.50 off"); "Add several" shows at most 200 matches; field columns shown by default are those marked "show in list" or placed as a column.

Per item price levels (`PriceLevelKind.PerItem`) already store only the items given a price, but `/pricing/levels/{id}` lists the whole catalogue with a box each.

- The level page lists only its items: item, chosen custom field columns, list price, this list's price, difference (amount and percent); removing a line puts the item back to its own price.
- Adding: the E3 entry grid (pick an item, type a price, next line ready), and "Add several" (search or filter by type, category or a custom field; tick; give them all a set price or a percent or amount off).
- **Each line's adjustment** (a migration, both providers): a set price, or a percent or amount off the list price. A percent follows the item's price when it changes.
- "Customers on this list": add or remove several customers at once; the field on the customer page stays.
- Price-list report: "Only prices that differ". The invoice's price note already names the level.
- CSV import and export gain the adjustment column. `Prices.Quote` and its tests cover each adjustment.

## E9 Custom fields changed on a price list (M) — done 2026-12-01

Built as planned; the rules are in `lists-and-fields.md` (Custom fields, On price lists). Decided while building: a line that only changes fields is a fourth kind, "Keep price"; the fields a list can change are active item fields marked for any sales document; values are kept as JSON on the line rather than as custom field value rows (they belong to the level and are audited with it); the items spreadsheet now changes only the level lines it changes, so it never drops a line's fields.

- Each price list line can hold values for the item's fields marked for sales documents ("Case of 6" where the item says "Case of 12"), checked by `CustomField.Normalize`. A line may change only fields, with no price change.
- Storage: values per list line (a migration, both providers), audited on the level.
- `CustomFieldStamper` and E4's entry grid take the customer's list value before the item's. Order: the line → the customer's list (and its base, E10) → the item.
- The price-list report and the list's CSV show and take them.
- Fields are labels: a different pack size doesn't change quantities or stock. Selling by the case with stock kept in units is a separate change (the wholesale edition's units, if it has them).

## E10 Price lists based on another list (M) — done 2026-12-01

Built as planned; the rules are in `sales.md` (Advanced pricing). Decided while building: only per item lists can have a base (a fixed percent level can be one); percent and amount lines always come off the price before the list (the base's, else the list price), with no per-line choice; a set price drops the base's steps from the price note; the price-list report's From column names the list a price comes from, and "Compare with: The list it's based on" adds the base's price.

- A list may be **based on** another (a migration: `PriceLevel.BasedOnId`, both providers), including a percent-off-everything level. Per item: the customer's list → its base (and the base's base) → the item's own price; then quantity breaks and rules, as now. Field values (E9) follow the same order.
- A percent line on a based list says what it's off: "the list price" or "the Wholesale price".
- Refused: a list based on itself or a loop; chains longer than three; switching off a base that active lists use (the message names them).
- Rules aimed at a level also reach lists based on it; the rule page says which.
- Shown: "Based on Wholesale" on the list page with a switch to show what it inherits; the price note says "Wholesale (via Smith Special)"; the price-list report gets a "From" column and compares with either the list price or the base.
- `PricingContext` loads the chain; `Prices.Quote` stays the one place prices are worked out. Tests: special item, inherited item, percent off list and off base, fields passed down, loops, switching off a base in use.

## Decisions taken (2026-11-30)

- Line tax: every item line can be flipped at will; it starts from the item's setting and changes only that line.
- Custom fields on a price list are changed there, not only shown.
- Price lists may build on another list.
- Drafts: own drafts only, admins see all.

## Assumed, to confirm when built

- Left and Right move between boxes only at the edge of the text; "Add line" goes (built this way in E3).
- 100 rows a page; "Show more" lists move to the pager.
- Drafts flagged after 30 days; discarded ones kept 7 days.
- Chains of at most three lists (built so).
