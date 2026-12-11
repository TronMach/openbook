# Ledger, chart of accounts and accountant tools — history

How the rules in `docs/dev/ledger.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Forecasting and accountant tools (L6, slice 4)

- The forecast's "Same weeks last year" column (`lastYear`) came on 2026-11-14 as C349.
- Audit requests, the PBC list, were gap C306.

## Books check and scale (2026-11-02)

- API lists without `skip`/`take` return everything "as before": paging was added later and kept the old answer for callers that don't ask.
- Performance pass (2026-11-08, report `artifacts/review/performance-2026-11-08.md`), eight items, done 2026-11-08 and 2026-11-09. The rules now in the main file under "Customer and vendor lists", "Anything on the home page", "Documents of a period", "Split queries", "Gifts", "Report history cache" and the `ProgressAsync` bullet came from it: items 1–3 the customer and vendor lists, A/P aging and home page totals; item 4 (2026-11-09) documents of a period; items 5–6 split queries; item 7 the report history cache; item 8 purchase order progress, the dashboard and batched lookups.
- Items 5–6: a busy purchase order's lines × deliveries came back as one joined row each before `.AsSplitQuery()`; global splitting was measured slower on invoice lists, hence splitting only where two collections grow.
- Gifts: loading every donation per gift recorded made batches and imports quadratic.
- Timings on the demo company (three years, 5,500 invoices; `make-demo`): home 0.66 → 0.14 s, all invoices 0.33 s / 2.4 MB → 0.05 s / 56 KB, dashboard 1.0 → 0.47 s, balance sheet 0.20 → 0.08 s, cash-basis balance sheet 0.92 → 0.49 s, A/R aging 0.67 → 0.07 s (on a past date 0.10 s), search 0.45 → 0.05 s, a statement 0.04 s.
