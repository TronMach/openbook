# Nonprofit — history

How the rules in `docs/dev/nonprofit.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Nonprofit (L11 nonprofit, slices 1–3)

- Slices: slice 1 restrictions, releases, functional areas and the statements; slice 2 gifts and pledges (`Domain/Nonprofit/Gifts.cs`, `GiftService`); slice 3 grants (`Domain/Nonprofit/Grants.cs`, `GrantService`).
- Gap ids of later additions: endowments C323; government awards (assistance listing, indirect rate, SEFA) C076; the giving page C091; gift history and carried-over pledges and grants C080; returned gifts C132; split gifts C315; monthly allocation runs (`AllocationRule.RunsMonthly`) C088; grant budget categories C320; grant report emails C322 (2026-11-14); pledge reminders C337 (2026-11-14); households and soft credits C622 (2026-11-15, decided by the owner).
- The giving page's second report of the same payment has been refused since 2026-11-24 (the gift and its checkout in one transaction, the checkout marked paid in the first save).
- Scanned checks from donors came with L21: K2 matching (2026-12-05), K3 **Record gift** (2026-12-05), K4 stacks.
- Replaced statements, kept here as they were written:
  - "Gift history import is still not done." (in the carried-over note, C080). Gift history import was built since: `GiftHistoryService.ImportCsvAsync`.
  - "No hosted donation page." (in the online gifts note). Replaced by the giving page `/give` (C091).
  - "No indirect rate, effort reporting or SEFA yet." (in the funding share note). Indirect rates and SEFA were built since (C076); effort reporting still isn't.
