# Purchases and payables — history

How the rules in `docs/dev/purchases.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Purchases (M4)

- Possible duplicate bills came on 2026-11-03.

## Payables (V1.4)

- Backup withholding came on 2026-11-24.

## Purchasing controls (L3, slice 3)

- When approvals came, existing bills were backfilled `NotRequired`.
- Bills ahead of deliveries (`StockedRowsAsync`, `PurchaseOrder.SplitReceipt`) needed no schema of their own.
- Reordering came on 2026-11-03.

## Document inbox

- `ResultType`/`ResultId` were filled in by the slices after the inbox's first one (the conversions).
- Multi-file uploads came on 2026-11-03; typed receipts on 2026-11-27; bills by email on 2026-11-24; the `DocumentParser` fuzzing rule on 2026-11-12.
- Checks (L21): K1 (checks from customers), K2 (matching), K3 (recording), K4 (stacks), K6 (reading on this server) on 2026-12-05; K7 (checks from a phone) on 2026-12-06. In K1 checks were read with Claude only; K4 made reading a page at a time; K6 added reading on this server. Before K3 the check page's **Receive the payment** only linked to the payment form; K3 made it record the payment, and made `DocumentCaptureService.LinkPayerAsync` `internal static`. The plan and each step's decisions are in `docs/dev/check-scanning-plan.md`.
