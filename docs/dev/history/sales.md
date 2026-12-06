# Sales and receivables — history

How the rules in `docs/dev/sales.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Sales (M3)

- Gift card balances report (`gift-card-balances`): 2026-11-14, C318. Receipts and invoices that come to exactly zero (`BuiltSalesLines.PaidInFull`, `SalesAccounts.RedeemsPrepaidAsync`): 2026-11-24.
- Automatic numbers taken inside a turn: 2026-11-25. Measured on SQLite with 20 people saving at once without pause: 135 of 300 invoices were refused before, none after.
- Returned payments (bounced checks): 2026-11-07.

## Receivables (V1.3)

- Payment methods: 2026-11-03. The deposit slip's cash/check/other totals moved to the form renderer in L21 K5.
- Scanned checks: K1–K6 built 2026-12-05. In K1 alone a check recorded nothing: the check's page linked to **Receive payment** for the matched customer. K3 replaced that with recording from the check (`PaymentNew` with `?check=`).

## Sales flow (L3, slice 2)

- Retainage on invoices from an estimate: 2026-11-14, C338. The retainage item marked by `Item.IsRetainage` rather than known by its name: 2026-11-24.

## Getting paid online (L3, slice 4)

- The whole section moved to `docs/dev/sales-online-payments.md` on 2026-12-06 (its history: `docs/dev/history/sales-online-payments.md`).

## Advanced pricing (L12)

- Price lists that show only what differs (L20 E8) and lists based on another (L20 E10): 2026-12-01.

## Everyday depth (2026-11-02)

- Changing an item from a document (L20 E5): 2026-11-30.
