# Projects, time, fixed assets and loans — history

How the rules in `docs/dev/projects-and-assets.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Projects and time (L5, slice 1)

- Sales territories a person covers came with L22 S7.
- Expense claims came on 2026-11-14 (gap C345).
- `BillableExpense.IsBillable`: when the column was added, existing rows were backfilled true.
- Time grouping and the billable filter on `time-by-customer` (`ReportInputs.TimeGrouping`) came with gap C325.
- Budget lines came on 2026-11-14 (gap C310).
- Milestones came on 2026-11-14 (gap C083).

## Editions and professional services (L11, slice 1)

- `Company.Edition`: when it was added, existing companies were backfilled `General`.
- Billing a client for its projects (`SalesLine.Group`, `CustomerTree.Billed`) was slice 2 of L11.
