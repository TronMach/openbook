# Inventory — history

How the rules in `docs/dev/inventory.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Inventory (V1.6)

- Physical counts came on 2026-11-03.
- The items spreadsheet came on 2026-11-08.
- Batch change came on 2026-11-13. The item list it starts from became paged in L20 E7.
- Selling short: bills and PO receipts staging the stock plan's postings was new when shortfall filling came in.

## Inventory costing (L4, slice 2)

- Units, packs and variants came on 2026-11-15 (gap C329).
- Landed costs limited to chosen items (`CreateLandedCostCommand.ItemIds`) and spread by weight or volume came with gap C077.
