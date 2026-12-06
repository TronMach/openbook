# Printed forms, printing and email — history

How the rules in `docs/dev/forms-and-email.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Form designs

- The migration that added `FormDesign` turned the old company style columns into the "Standard" design.
- The migration that added columns backfilled existing designs (description/qty/rate/amount or description/amount with their headings; ship-to and terms into `Show`).
- Lots used to go into the line's description; since the `lots` column they don't, and the renderer appends them only when there's no lots column. `ColumnAlign` moved into Domain at the same time.

## Email (2026-11-03)

- `PurchaseOrderForms` and `GiftService` used to send their own email; they stopped when the `IEmailSource`s came, since the sources depend on them.
- Payment receipts were added on 2026-11-03. `EmailMessage` gained `Cc`, `Bcc`, `HtmlBody` and `InlineImages` with the composer.

## Snapshot tests (2026-11-12)

- The render lock (`MigraDocPdf.Render`) was added on 2026-11-28. MigraDoc's static font cache was why the snapshots sometimes failed in a full run (5 tests at once, other tests printing invoices and reports) and passed alone: 2026-11-14 `wide`, 2026-11-28 `service` (two right-aligned header lines moved, the text the same). Without the lock, 8 threads printing one preset differed in 253 of 400 renders.
