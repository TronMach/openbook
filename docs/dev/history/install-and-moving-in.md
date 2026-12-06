# Setup, backups, installs and moving in — history

How the rules in `docs/dev/install-and-moving-in.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Portability and UX (V1.9)

- Saved drafts (`DocumentDrafts`) came with L20 E6 and were left out of the data export from the start.

## Migration and scheduled backups (L8)

- Open documents: `ImportAsync` has refused an unexplained A/R or A/P balance (`opendocs.balance_unexplained`, unless `acceptUnexplained`) since 2026-11-14 (C050).
- Customer tax status from the migration readers (`MigrationReaders.WithTaxStatus`) came on 2026-11-14 as C628.
- `IifImportService` once held the IIF import itself; when the migration pipeline came it became a thin wrapper over `IifImportService.Read`.

## Desktop and Server (L13)

- `SqliteBackupService.ValidateAsync` was made static for the PostgreSQL move.

## Server for Windows (2026-11-24)

- Load (2026-11-24): measured then, two saves at the same moment could draw the same automatic invoice number and one was refused (`Invoice number … is already used`). Replaced on 2026-11-25 by numbers taken inside a turn (`sales.md`, Automatic numbers).

## QuickBooks Desktop export helper

- Fuzzing (2026-11-12) found that `QuickBooksOnlineReader.Collect` read `Name[0]` of a property with an empty name; the `IndexOutOfRangeException` wasn't one of the errors `MigrationReaders.Readable` turns into "the file can't be read", so it was an error page.
- Update hardening (the installer re-check, replay refusal and stale warning) came on 2026-11-12.
