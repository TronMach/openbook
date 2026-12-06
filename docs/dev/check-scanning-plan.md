# Scanning checks (L21, planned 2026-12-03)

The plan for reading checks that customers (and donors) send: upload a scan or photo, OpenBook reads it, matches the payer and the invoices, and records a customer payment that waits for a deposit. Built in full (K1–K7, 2026-12-05 to 12-06); the rules live in the area files named below. Each step is its own commit (or pull request) with its tests, the user guide chapter it changes and its area notes; move each step's rules into its area's file (`purchases.md` for capture, `sales.md` for payments, `banking.md` for deposits) as it's built. Sizes follow `ROADMAP.md` (Token usage estimate): S 0.5–1 M tokens, M 2–4 M, L 5–10 M.

What exists to build on: the document inbox (`CapturedDocument`, `DocumentCaptureService`, `ClaudeDocumentReader` with a fixed JSON schema, Tesseract through `IReceiptTextExtractor` as the backup, file hashes and duplicate checks, several files per upload), customer payments with `PaymentMethod.Check` and a reference, Undeposited Funds and `DepositService`, returned payments, attachments on `payment` and `deposit`, offline capture on phones.

## Order

| Step | What | Size | Needs |
|---|---|---|---|
| K1 | A check as a kind of captured document, read with Claude (**done** 2026-12-05, `purchases.md` Document inbox) | M | — |
| K2 | Matching the payer and the invoices (**done** 2026-12-05, `purchases.md` Document inbox, `sales.md` Scanned checks) | M | K1 |
| K3 | Record as a customer payment (and a gift for nonprofits) (**done** 2026-12-05, `purchases.md` Document inbox, `sales.md` Scanned checks, `nonprofit.md`) | M | K2 |
| K4 | A stack of checks: many per upload, many per page, front and back (**done** 2026-12-05, `purchases.md` Document inbox, `sales.md` Scanned checks) | M–L | K1 |
| K5 | Deposit the scanned checks, with a deposit slip (**done** 2026-12-05, `banking.md` Depositing scanned checks) | S–M | K3 |
| K6 | Reading on this computer (backup), duplicates and safeguards (**done** 2026-12-05, `purchases.md` Document inbox, `sales.md` Scanned checks) | M | K1 |
| K7 | Phones: photograph checks from the capture page (**done** 2026-12-06, `purchases.md` Document inbox, `platform.md` Offline capture) | S | K3 |

Total: about 15–25 M tokens. K4 and K6 can go alongside K2–K3 (different files).

## K1 A check as a captured document (M)

Built as planned; the rules are in `purchases.md` (Document inbox) and `sales.md`. Decisions: the hash key is 32 random bytes kept protected by Data Protection (`HashKey`, `ProtectedKey`) rather than derived from the key ring, which rotates and is rekeyed, so hashes stay comparable for K2; when only one of figures and words is read (or the words can't be worked out) that amount is kept with a note, and only a real disagreement leaves it blank; checks are read with Claude only until K6, and keep no text. The check's page offers a typed account number (to correct a misread MICR line), hashed the same way. Left for later steps: the check's page is in the documents area, so someone with only sales can scan from **Scan checks** but not open the check (K3 records it from the sales side); the inbox and check pages show checks to anyone in the documents area, including someone limited to their own customers.

- `DocumentKind.CustomerCheck` (from a customer or donor; not `IsFromVendor`, no lines). What's read: payer name and address as printed, check number, date, amount in figures and in words, memo line, bank name, and the MICR line's routing number and account number.
- The amount in words is read too, and the two must agree; when they don't, the document says so and the amount stays blank for a person to type (the words win in law, but a misread is likelier).
- `ClaudeDocumentReader` gets a check schema (same pattern as the others; effort medium). Answers are parsed by a pure `CheckReading.Parse`, which is a new fuzz target (`Fuzz/FuzzTests.cs`, `Seeds.cs`); amounts stop at `Money.MaxAmount`.
- **The payer's account number is sensitive.** Keep the routing number and the last four of the account only (`PayerAccountLast4`), plus a keyed hash of routing + full account (`PayerAccountHash`, HMAC with a Data Protection-derived key) for recognizing the same account later. The full number is never stored, logged, audited or sent in webhooks. The image itself stays attached as it is (it's the record); the guide says so.
- Upload on `/documents` (kind "Check from a customer") and **Sales → Receive payment → Scan checks**. Guide: `16-document-inbox.md` and `04-sales.md`.

## K2 Matching (M)

Built as planned; the rules are in `purchases.md` (Document inbox: payer rules, `CheckPayerLink`, suggestions), `sales.md` (Scanned checks: invoice rules) and `nonprofit.md` (gifts and pledges). Decisions: one account may be linked to several customers (unique account + customer), and a link is made only by a person's save (choosing a suggested payer, or saving the check's fields with a customer), never by a reading's own guess; when a rule finds several customers the later rules narrow them only if they leave some, so a shared company name is told apart by the address, and a tie that remains is shown, not chosen; "oldest" is the payment page's order (oldest due first); of several invoices for the amount the memo's or else the oldest is suggested and the page says how many there were; early payment discounts are worked out for today, the date K3 receives the payment on; in the nonprofit edition a check is a gift unless it pays the donor's invoices exactly. Suggestions are worked out when the page is drawn (only the payer chosen on reading is stored), so they always follow what's open and what the viewer reaches. The links are deleted when a customer is erased and moved when merged. The check's page and Scan checks show them; **Record the gift** links to the gift form for the donor and pledge.

- Payer → customer, in order: the same account hash seen on an earlier check (`CheckPayerLink`, saved when a person confirms a match), the customer's name or company name, then the address. Shown as a suggestion; never chosen silently when two fit.
- Amount → open invoices: one invoice of that amount; an invoice number in the memo line; invoices that add up exactly (small search, oldest first, capped); otherwise oldest first, with what's left as customer credit. Early payment discounts that make it exact are offered, as on the payment page.
- Donors (nonprofit edition): payer → donor, and a gift instead of a payment, with the pledge it pays if one fits.

## K3 Record it (M)

Built as planned; the rules are in `purchases.md` (Document inbox: Recording checks), `sales.md` (Scanned checks) and `nonprofit.md`. Decisions: recording happens in `DocumentConversionService` in one turn, so a payment refused leaves the check untouched and the same check can't be recorded twice; someone limited to their own customers can't record a scanned check (as Scan checks is closed to them); a check's picture is visible from the sales area, so the sales desk sees it on the form without the documents area (K1's leftover: the check's own page still isn't); the payer link is made on every record (the record's customer confirms the payer), not only when the customer was changed; changing the customer on the form spreads the amount oldest first rather than matching again; the receive payment form's draft remembers the check and isn't offered over one; the API records a gift without a split; the payment and gift pages show the check, open on a returned payment. The discount limit (L22 S6) is about prices on sales documents, so it doesn't touch payments; the customer filter applies through `PaymentService` and `GiftService` as for any payment.

- **Record payment** opens the normal receive payment form filled in: customer, date received (today, not the check's date, with the check's date in the memo), amount, method Check, reference = check number, applications from K2, deposit to Undeposited Funds. The person checks and saves; the scan is attached to the payment and the captured document goes to Done (`ResultType` = payment).
- Nothing posts without that save. Access as for receiving payments (`AccessRules`, `AccessRulesTests`).
- A returned payment (`PaymentService.ReturnAsync`) shows the check image on its page.

## K4 A stack of checks (M–L)

Built as planned; the rules are in `purchases.md` (Document inbox: Stacks of checks) and `sales.md` (Scanned checks). Decisions: every check upload is a stack (one check alone too), with `StackId` and its place in it; a PDF's pages are split into one-page PDFs, each a check's file, while a flatbed page with several checks is attached whole to each of them and the crop only drawn (on a PDF page, over the picture it's made of when it has one); every check keeps the whole uploaded file's hash, and the duplicate check compares the same page and place, so a stack's checks aren't copies of each other; a back joins every check of the page before it (a flatbed of backs after a flatbed of fronts goes to all of them), a second back or one with nothing before it is kept but set aside (dismissed, `BackOnly`), so a front misread as a back is never lost; blank pages make nothing and the upload says which; without Claude each page is a check to type; pages are read four at a time before anything is saved; a PDF over 30 pages is refused; the check keeps what it was recorded for (`RecordedAmount`) so the review list can weigh read against recorded; the review list is in the sales area (Scan checks), the payment form and gift post return to it when the stack holds other checks; the API upload still answers with one document (the first). Left for later: the accessibility crawl (`Browser/EveryRecordKind`) still has no check document or stack page; the check-number duplicate rule is K6.

- Up to the existing 10 files per upload, and a multi-page PDF from a scanner's feeder: each page read on its own.
- Several checks on one flatbed page: Claude is asked for every check on the page with its position; each becomes its own captured document showing the crop (crop drawn on the page, the file stays whole).
- Front and back: a page read as a check back (endorsement only) joins the check before it; a back alone is noted, not recorded.
- A review list: **Next to check** through the stack, totals of what's read against what's recorded.

## K5 Deposit (S–M)

Built as planned; the rules are in `banking.md` (Depositing scanned checks). Decisions: "scanned today" is the check's upload date in the company's time zone, and **Every scanned check** sits beside it when older scanned checks are still waiting; a split gift's parts (which the check doesn't point at) count as the check's when they share the donor, date and reference of the part it does; the slip replaced the report-table slip (`ListReports.DepositSlipAsync`) for both the page and the API rather than adding a second one, printed in the default design (deposits have no customer to pick a design by), and lists every item, not only checks, with the scanned check's number when the payment's reference is blank; no bank account number is printed (OpenBook keeps only the chart's account number); the deposit page draws a check's picture only for someone who can open its payment or gift, since the picture is that record's attachment; no new pages or posts, so no new access rules. Left for later: the accessibility crawl still has no deposit with a scanned check.

- **Make deposit** already groups Undeposited Funds; add "the checks scanned today" as a quick pick, and a printable deposit slip (check number, payer, amount, total) through the form renderer. The deposit keeps the images through its payments.
- Not remote deposit capture: OpenBook doesn't send images to a bank (each bank's RDC is its own product and contract). The guide says to deposit with the bank as usual.

## K6 Backup reading, duplicates and safeguards (M)

Built as planned; the rules are in `purchases.md` (Document inbox: Reading checks on this server, Copies of a check, Routing checksum) and `sales.md` (Scanned checks). Decisions: the setting is `OpenBook:Ocr:MicrTrainedData`, the path of the `.traineddata` file (its folder is Tesseract's `--tessdata-dir`, its name the language), and MICR symbols are taken as the Unicode characters or the letters A–D, since models differ; a reading on this server never fills in the amount, even from a PDF's own text, and keeps what it saw in `AmountInFigures` for the page to show; a page is one check on this server (a cropped check isn't read here again); a back is told by its endorsement words; the same file is refused unless every check from it was dismissed (so a dismissed mistake can be uploaded again), and twice in one upload too; the same check found on upload is kept but set aside (dismissed, `SetAsideAsCopy`) rather than not made, so a misreading is never lost and the stack shows it; a copy is refused on recording when the first is recorded, or waiting and uploaded first, and not when the first's payment or gift was voided; no migration (copies are worked out when needed, the reason kept in the note). Left for later: the gift form shows no copy warning before saving (the save still refuses); the accessibility crawl still has no check pages.

- On this computer: Tesseract for the printed parts. The MICR line uses the E-13B font, which Tesseract reads badly without its own trained data; ship no model, read MICR only if `micr_e13b` traineddata is configured, otherwise leave routing and account blank. Handwritten amounts are often wrong: the page warns, and the amount must be typed (as trucking scans ask for the net paid).
- Duplicates: the same file (hash), or the same check number + account hash + amount already recorded or waiting, refuse with a link to the first. Catches a check scanned twice and a mobile-deposited check recorded again.
- Checks the routing number's checksum (ABA 3-7-1); a failure is a warning, not a refusal.

## K7 Phones (S)

Built as planned; the rules are in `purchases.md` (Document inbox: Checks from a phone) and `platform.md` (Offline capture). Decisions: front and back are an explicit pair rather than K4's back-joining, since the phone knows which photo is which (and without Claude or Tesseract a back would otherwise become a second check to type); only the front is read, the back attached unread to every check the front made; both photos go in one draft, kept under the 5.5 MB a photo may be by drawing larger JPEG/PNG/WebP pictures again at 2400 px on the device, so the server's 8 MB draft limit is unchanged; front and back that are one photo are refused (`check.same_photo`); a check set aside on arrival (a copy, or a front read as a back) is entered with the reason as the draft's note, and its photos leave the draft anyway, since they're on the check; access is the sales area (the capture endpoints' `MayEnter`) and not being limited to one's own customers (checked in the service, as recording is), so no new page, endpoint or access rule. The service worker's `VERSION` was raised for the new shell. Left for later: the accessibility crawl still has no check pages, and the capture page shows every tab whatever the person may enter (as before).

- The capture page (`/capture`, offline capture) gets "Check": photo of the front (and the back), queued offline like receipts, read when it reaches the server. Camera input with `capture="environment"`.

## Not planned

Sending images to a bank (remote deposit capture, Check 21 files), reading checks we wrote (bank statement images), signature checks, positive pay in reverse, TWAIN/scanner drivers (scanners save files or PDFs, which are uploaded).
