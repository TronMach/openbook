# Live inventory by barcode (L25, planned 2026-12-25)

The plan for keeping stock right by scanning: the vendor's paperwork (or the purchase order) says what should arrive, and a phone or a scanner confirms what did. The same scanning then counts shelves, moves stock and picks orders. I1 was built 2026-12-26, all but the trial on real phones, which needs the phones; the rules are in `inventory.md` (Scanning). Each step is its own commit (or pull request) with its tests, the user guide chapter it changes and its area notes; move each step's rules into its area's file (`inventory.md`, `purchases.md`, `sales.md`, `platform.md`) as it's built. Sizes follow `ROADMAP.md` (Token usage estimate): S 0.5–1 M tokens, M 2–4 M, L 5–10 M.

## What exists to build on

- **Codes:** `Item.Barcode` and `ItemUnit.Barcode` (≤ 50 plain characters, unique across items and units), `ItemService.FindByBarcodeAsync`, `GET /api/inventory/items/barcode/{code}`, barcodes as picker keywords (a keyboard-style scanner already picks an item), Code 128 label sheets (`LabelService`).
- **Paperwork:** the document inbox (`CapturedDocument`) reads vendor invoices, packing slips and quotes, matches lines by learned vendor code (`DocumentItemCode`), barcode, name or order line, and `DocumentConversionService` makes the bill, the delivery or the order.
- **Receiving:** `PurchaseOrderService.ReceiveAsync`, and with `PurchasingSettings.ReceiveIntoStock` the stock posted on arrival against "Received Not Billed", settled by the bill.
- **Stock:** `InventoryAdjustmentService.CountAsync`, `StockTransferService`, warehouses, bins and lots, pick lists (`StockReservations.PickListAsync`).
- **Phones:** the camera is allowed for OpenBook's own pages (`SecurityHeadersMiddleware.PermissionsPolicy`), the offline capture page, and an `https` address through Tailscale (L23) or Cloudflare (L24).
- **Access:** permission sets by area, with `HideCost`.

## What's missing

- Nothing reads a barcode with a camera, and receiving, counts and transfers have no scan-as-you-go screen.
- An item has one barcode of its own, though the same product can arrive with a different maker's code or a new one after a package change.
- `FindByBarcodeAsync` compares text exactly, so a 12-digit UPC-A and the same code read as a 13-digit EAN (a leading zero) are two codes. It also returns the item only, not which unit matched, and reads the whole item list for each lookup.
- Stock isn't live by default: `ReceiveIntoStock` is off, so stock goes up with the bill. When it's on, lot and serial items are refused because a delivery carries no numbers.
- `PurchaseOrder.Receive` refuses more than was ordered (`purchaseorder.over_received`), and nothing records goods that came without an order.
- The inbox accepts a CSV file but reads it as a document (Claude, or text on the server), with no choice of columns, and its upload form doesn't offer Excel. An unmatched line can't become a new product from the review page.

## Order

| Step | What | Size | Needs |
|---|---|---|---|
| I1 | Scan and look up: a trial on real phones, the code rules, the Scan page, adding codes and products | L | — |
| I2 | Receive by scanning, with or without a purchase order | M–L | I1 |
| I3 | Vendor files: new products from unmatched lines, CSV and Excel with remembered columns | M | — |
| I4 | Count and move by scanning | M–L | I2 (sessions) |
| I5 | Pick orders and sell by scanning | M | I2 (sessions) |
| I6 | Lots and expiry dates from GS1 codes, scanning without a connection | M–L | I2, I4 |

Total: about 20–35 M tokens. I1 and I2 come first: together they make stock live on arrival. A company whose products aren't in OpenBook yet gains more from I3, which needs neither and can be built first or alongside.

## Rules for every step

- **Scan into a session, post once.** A scan never posts. It adds to a session that a person checks and finishes, and finishing goes through the existing service, so there's one entry per delivery, count or transfer and one thing to void.
- **The purpose comes first.** Receive, Count, Move, Pick or Look up is chosen before scanning, and stays on screen in words, because the same beep can mean stock in or stock out.
- **No other way to change stock.** Scanning adds no writer of `InventoryMovement` or `JournalLines`.
- **A camera and a scanner are equal.** The code box always works: a Bluetooth or USB scanner types into it and presses Enter, and a person can type a code that won't read.
- **Decoding stays on the device.** No picture or code goes to an outside service. A camera picture is never uploaded or kept.
- **Costs stay out of the way.** The scanning pages show no cost or price, whoever opens them, except where a person allowed to see cost must give one.

## I1 Scan and look up (L)

**Built 2026-12-26.** What differs from the plan below:

- The trial is still to do, on the real page rather than a throwaway one. Until it passes, only a made-up camera in a test browser has read a code.
- The lookup runs in the database over the item tables (at most three spellings of a code), but not by an index: codes are compared ignoring case.
- A new product starts on the ordinary new item page with the code filled in, not a short form. The unknown line "on the session" comes with I2, which brings sessions.
- The document inbox, channel SKUs and opening stock match only a single one's code, so a case is never counted as one. Those files still say cases in their own ways (I3).


**Trial first (S), before the rest is built.** One throwaway page, tried on a real iPhone (Safari, and OpenBook added to the Home Screen) and a real Android phone (Chrome), through both `https` addresses:

- Decoder: [`zxing-wasm`](https://github.com/Sec-ant/zxing-wasm), reader only (about 936 KB; MIT, with zxing-cpp under Apache-2.0). It reads UPC-A, EAN-13, Code 128, QR and Data Matrix, and lists GS1 kinds. Use it on every phone rather than the browser's own `BarcodeDetector`, which is experimental and missing from some widely used browsers; one decoder means one behavior to test.
- Measure the time from pointing to a result, wrong reads, a small code, a curved one, poor light, our own Code 128 labels, and battery and heat over 15 minutes.
- **Go on only if** a normal retail code reads in about a second on both phones with no wrong reads in 100 scans. If not, the pages are still worth building for Bluetooth scanners, with the camera left out.

**Shipping the decoder.** Its script and `.wasm` are served by OpenBook, never from a content network (the package's default), so `locateFile` must be set before the first read. Keep the version, source and SHA-256 beside the files. `tools/check-licences.ps1` and `tools/make-sbom.ps1` need checking for this: the licence check reads NuGet packages only, so extend it to a listed set of browser files rather than leaving this one unseen.

**Code rules** (Domain, `Barcodes`, pure, with unit tests):

- `Barcodes.Key(code)`: 12, 13 or 14 digits with a right check digit are compared padded to 14 digits; anything else as today (trimmed, case ignored). A 14-digit case code whose first digit isn't 0 stays different from the single's, as it should. Eight-digit codes are left alone: EAN-8 and UPC-E can't be told apart from the digits. The camera knows which it read, and expands UPC-E before sending.
- An exact match wins, then a match by key. Codes already in the books may collide by key; nothing is refused for them, and the page asks which one. A new or changed code that collides is refused (`item.barcode_taken`).
- The pickers' keywords, `DocumentMatching.Item` and channel order SKUs use the same rule.
- `ItemService.FindCodeAsync(code)` → item, unit (null for the base unit) and how it matched, by an indexed query instead of the whole list. `FindByBarcodeAsync` and its endpoint stay, answering through it; the API gains the unit.
- **Other barcodes:** `Item.OtherBarcodes`, each with an optional unit name (at most 20), unique with all the others. Migration in both projects; an "Other barcodes" column in the items spreadsheet; kept by merging (the duplicate's codes move to the item kept); in the item's audit snapshot and the API.
- Picking an item by a unit's barcode sets that unit on sales and purchase lines, which `inventory.md` lists as not done.

**The Scan page** (`/inventory/scan`, in the Inventory menu, and offered first on a phone):

- Camera view with a light switch where the phone has one, the code box, and the last scan's result in large type. A sound and a vibration differ for found and not found, and the words say it too.
- Look up shows name, on hand by warehouse and bin, held for orders, on order, and the reorder point.
- The same code is ignored for about a second after a read, so holding the camera still doesn't add ten.
- **An unknown code** offers **It's a product we have** (choose it, and the unit) and **New product** (name, type, unit, vendor; the code filled in). Both need the right to change items; anyone else can put it on the session as an unknown line for someone to settle.
- Without `https` the camera can't start. The page says so plainly, links to the guide's two ways to get an address, and leaves the code box working.

## I2 Receive by scanning (M–L)

**Built 2026-12-26.** What differs from the plan below:

- An entry has no bin: orders are received into a warehouse, not a bin. Counting and moving (I4) add it.
- Single ones that aren't an exact part of the unit ordered (7 of a case of 12) aren't received as a share, which would put a rounded quantity in stock. They're treated like goods the order doesn't cover: kept on a new order in single ones, or left out.
- An unknown code is settled by putting it on a product with the Scan page; there's no choosing a product for one delivery only.
- The explanation about stock going up with the bill is on the check page every time, not only the first.
- A packing slip needs its purchase order chosen before it can be scanned.
- There's no API for sessions yet; it comes with I6, which needs it.

**Sessions.** `ScanSession` (purpose, status Open / Ready to check / Done / Dropped, warehouse, what it's for, who started it) and `ScanEntry` (the device's own id for it, code as read, item, unit and factor, quantity, bin, who, when). Entries are only added; a correction is a new entry with a negative quantity, so two phones never overwrite each other. The device's id is unique, so a resend adds nothing twice. Migration in both projects, `ScanSession` in `Versioned`, audit `scan_session` when it's started, finished or dropped (not for each beep), old dropped sessions cleared by the hourly job.

**With a purchase order or packing slip:**

1. Start from the order's page, from an inbox packing slip, or on the Scan page by choosing the vendor's open order.
2. The list shows expected, scanned and still to come, in the order's unit. A case code counts a case; a single's code on a line ordered by the case counts as its share. A quantity can be typed after one scan, for a box of 50.
3. **Finish** shows what's short, extra and not on the order, and says whether stock goes up now or with the bill.
4. Finishing calls `PurchaseOrderService.ReceiveAsync` (or `DocumentConversionService.ReceiveAsync` for a slip, marking it done) in one turn begun before the session is read, so two people can't finish it twice.

**More than ordered, or not on the order.** Over-receiving stays refused. The person finishing chooses for each: leave it out (it's going back), or keep it, which puts it on a new order for the same vendor, received in the same transaction.

**Without an order.** Choose the vendor and scan. Finishing makes the purchase order from the scan and receives it, both in one transaction, so the bill later matches an order as usual and no new kind of document is needed. Unit costs come from the last bill or the item's purchase cost, and the order is marked **Made from scanning, check the costs**.

- A line with no known cost can't be finished into stock until someone gives one: stock would enter at zero, and the bill would put the whole cost in "Purchase Price Variance" instead of on the goods.

**Making stock live.** Never switch `ReceiveIntoStock` on silently. The first time someone finishes a delivery with it off, the page explains the difference and links an accountant to the setting. Lot and serial items: say before scanning starts that these go into stock with the bill until I6.

**Who may.** Scanning needs Standard in inventory. Finishing needs Standard in purchases, since that's what it makes (the inbox's conversions follow the same rule). Someone with inventory only presses **Ready to check**, and a purchases person finishes; the home to-do list shows it. The inventory person sees the order's items and quantities, never its costs.

## I3 Vendor files (M)

**Built 2026-12-26.** Rules in `purchases.md`, "Vendor files". What differs from the plan below:

- Lines carry the printed **unit** and a **barcode** of their own. Before, a line's quantity always counted in the order's unit, so 24 EA on an order for cases would have been 24 cases.
- Headings OpenBook knows ("Item No", "UPC", "Qty Shipped") fill the lines at once, marked to check; the columns page still opens until someone has confirmed them for the vendor.
- A layout is used by itself only when exactly one vendor has those headings (or the upload came from that vendor's order).
- Making products asks how many are in a case, so stock can be counted in single ones, and puts a case's own barcode (14 digits starting 1 to 8) on the case.
- Selling prices without a markup are zero, since an item always has a price.

- **New products from unmatched lines.** The inbox review page gets **Make products…** for lines with no item: name from the description, purchase cost from the line, preferred vendor from the document, type, category and unit to choose, and the code as the barcode when its check digit is right (otherwise as the vendor's code, learned as today). Selling price is left blank, or a markup typed once for all of them. Shown as a list to check first, then made in one transaction. Needs the right to add items.
- **CSV and Excel with chosen columns.** A vendor's order, invoice or packing list uploaded as a file gets a column page: which column is the code, barcode, description, quantity, unit and cost. The choice is remembered per vendor (`VendorFileLayout`, by its headings) and used by itself next time. `ExcelFiles.ReadAsync` already turns a workbook into CSV.
- It lands as a normal `CapturedDocument` with its lines filled in, so review, matching, duplicate checks and conversions are unchanged. It never needs Claude.
- The reader is a new fuzz target with a seed; values stop at `Money.MaxAmount`.
- With I2: a file from the vendor becomes the expected list, and the scan confirms it.

## I4 Count and move (M–L)

**Built 2026-12-26.** Rules in `inventory.md`. What differs from the plan below:

- Someone counting isn't shown what the books hold until the check page, so nobody counts to match.
- A product whose quantity was adjusted after it was scanned has to be counted again before the count can finish; otherwise the two would each correct it.
- Entries still have no bin: a move or a list of damaged goods is from one place, kept on the session.
- Place codes are the end of the bin's or warehouse's id, not a column of their own.
- Lot and serial items are refused, in counts, moves and damaged goods alike, until I6.

**Count.**

- Choose a warehouse, optionally one category, and scan. Several phones can count into one session. A scan adds one, or type the quantity.
- **Selling goes on during a count.** `CountAsync` compares with the books on a date, so a sale made after a shelf was counted would show as stock found. A scanned count compares each item with what the books held at that item's last scan: on hand now, less the movements recorded since (`InventoryMovement.CreatedAt`). The review marks items that moved during the count, since goods already off the shelf but not yet invoiced look like a shortage.
- **Not scanned doesn't mean none.** Items never scanned are left alone and listed. Setting them to zero is a separate, confirmed choice for the area that was counted in full.
- Counting is by warehouse, as today. An item kept in several bins shows them, so a half-counted item is noticed. Counting one bin by itself is left for later.
- Finishing shows each difference in units (and in value to someone who may see cost), then makes the one adjustment `CountAsync` makes today.

**Move.** Scan the bin or warehouse left, the items, then the one they go to; finishing makes one `StockTransferService` transfer. Bins and warehouses get printed codes with a prefix of our own (`OBP:`), so a place is never mistaken for a product.

**Damaged or used.** The same scan with a reason makes one adjustment, needing the same right as an adjustment does now.

## I5 Pick and sell (M)

**Built 2026-12-26.** Rules in `inventory.md`. What differs from the plan below:

- One pick is of one order; a pick list of several orders has a button for each.
- Unlike deliveries and counts, a code no product has isn't kept on the list: it's refused, since the goods go back on the shelf.
- Lot and serial items can be picked (the page says which lot), but the invoice takes the oldest as before, until I6.
- **Scan** is on new invoices and receipts, and on new and changed estimates; not on corrections of posted documents, sales orders or credit memos.

- **Pick:** open a pick list on the phone, in its place order. Scanning ticks lines off and refuses the wrong product in words. Finishing opens the order's invoice form with the picked quantities filled in; a short pick stays on backorder as now.
- **Sell:** on an invoice, sales receipt or estimate, **Scan** adds a line, or one more of a line already there. Prices, tax and discounts come from the form's own rules.
- Limits on salespeople (own customers, hidden prices) hold as on the pages these open from; add cases for them.
- This isn't a point of sale: no drawer, tender or offline sales.

## I6 GS1 codes and no connection (M–L)

Built 2026-12-27; the rules are in `inventory.md` (Lots, serials and GS1 labels), `purchases.md` (Lots on deliveries) and `platform.md` (Offline scanning). Different from the plan: the page for scanning without a connection is one of its own, not the Scan page, which draws its answers on the server. Not tried on a real phone yet.

- **GS1:** a pure parser of application identifiers (01 product, 10 lot, 17 expiry, 21 serial, 30 and 37 count, 310n weight), fuzzed. One scan of a case then gives the product, lot and expiry.
- **Lots on deliveries:** `ReceiveLine` takes lot text, so `ReceiveIntoStock` no longer refuses lot and serial items, and counts can be made lot by lot. This changes a posting path: test voiding, partial bills and landed costs with it.
- **No connection:** the Scan page keeps a sealed list of codes, names and units, and queues entries, following the capture page's rules (`platform.md`, Offline capture). Because every entry already has its own id, only the queue is new. Finishing always needs a connection. Move this up if the warehouse's connection is poor: with Cloudflare even phones in the building go through the office's internet.

## Access and addresses

- New paths: `/inventory/scan` and `/api/inventory/scan…` (the `inventory` area). Finishing goes under what it makes. Each needs its rule in `AccessRules`, cases in `AccessRulesTests`, and for a session's lists a check that no cost is in the answer.
- The guide gives a "Warehouse" permission set to copy: Standard in inventory, nothing else, cost hidden.
- **Cloudflare:** staff access has to be on, not only customers' links. From there a phone needs an approved device or, where the admin has allowed it, two-factor (`security.md`, Outside port). **Tailscale:** the app on each phone. The pages are the same either way.

## Tests

- Domain: check digits, padding, collisions, unit factors, GS1 parsing.
- Integration, on both databases: the same entry sent twice, two phones on one session, two people finishing at once, a delivery short, over and without an order, a later bill at another cost, a sale during a count, someone without purchases or with cost hidden.
- Browser: the code box flows; the camera with Chromium's pretend camera playing a prepared video; the decoder against our own printed labels; accessibility on every new page.
- By hand before each release that touches scanning: a real iPhone and a real Android phone. The pretend camera doesn't show focus, light or permission problems.

## Decisions to confirm

These are the plan's defaults; say so if one is wrong.

1. Goods with no order make a purchase order from the scan, rather than going straight into stock as an adjustment.
2. Someone with inventory access only can scan a delivery but not finish it.
3. Kept extras go on a new order, rather than letting an order be over-received.
4. One decoder on every phone, rather than the browser's own where there is one.
5. The camera needs `https`; OpenBook doesn't make its own certificates for the office network.

## Not planned

Outside barcode lookup services (incomplete, and they'd learn what the company stocks), a store app for iPhone or Android, RFID, scales, shipping labels, EDI with vendors, a point of sale.
