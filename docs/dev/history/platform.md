# Server, API and platform — history

How the rules in `docs/dev/platform.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Multi-user and server (V1.8)

- Turns (`IUnitOfWork.BeginTurnAsync`) came on 2026-11-25. The everyday postings took one from 2026-11-27 (`PostingEngine.TurnAsync`): before, in one run with 40 people saving every 9 seconds, 3 of 136 payments were refused (`DocumentNumberTests.Payments_bills_bank_entries_…` failed on both providers without them).
- Stale-form checks on settings pages, and rekeying (`SqliteEncryption.RekeyAsync`, `SecretRekey`), came on 2026-11-14; alerts and telemetry (`AdminAlerts`, `Telemetry`) on 2026-11-14; the support file (`SupportFile.Write`) on 2026-11-18.
- The whole integration suite passed on PostgreSQL 17 when the provider was added.
- The Docker image and compose stack were verified with Docker Desktop (Linux containers).

## Add-ins and scoped API keys (L9, slice 2)

- The add-in API version (`PluginApi.Version`) came on 2026-11-12. API parity was gap C297, closed on 2026-11-07.

## Languages and regions (L9, slice 3)

- Pages converted to `@L["…"]` when the notes were written: navigation, sign-in, home, dashboard, language page, password and sessions, settings, search, access denied, not found, the three recurring template lists and editors, new invoice and invoice detail. Others are converted as they're touched.

## Hardening (2026-11-02)

- `PageSmokeTests` came on 2026-11-03.
