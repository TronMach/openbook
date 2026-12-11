# Tests (loaded when working in this folder)

How the suites run, the test PostgreSQL server, checkpoints, CI and each kind of test (browser, accessibility, fuzzing, restore drills, form snapshots) are in `docs/dev/testing.md`: read it before changing shared fixtures, the browser tests or the test tools. The rules that come up most:

- Domain.Tests are pure unit tests; Integration.Tests copy a migrated template database per test (`LedgerDatabase`). `[SqliteFact]`, `[PostgresFact]` and `[BrowserFact]` pick where a test runs; web-hosted tests take their database from `WebTestDatabase`, so they run on PostgreSQL too, and a page fix counts only once both providers pass (only PostgreSQL really waits).
- Run a class with `powershell -File tools/run-tests.ps1 -Filter …` or the changed classes with `-Changed`, never plain uncapped `dotnet test` over the whole suite (it froze the user's computer).
- A new class goes in `tools/test-times.json` at the next refresh, or it lands in the catch-all batch.
- Browser tests fail on any script or console error and any failed request; interactive steps retry until the server shows them (`FillUntilAsync`, `ClickUntilAsync`). A new kind of record page needs a record in `EveryRecordKind` for `AccessibilityTests`.
- A new reader of uploaded files or service answers gets a target in `Fuzz/FuzzTests.cs` and a sample in `Fuzz/Seeds.cs`; what fuzzing finds is kept as a plain test in `FuzzFindingsTests`.
- A meant change to a printed form: `OPENBOOK_UPDATE_SNAPSHOTS=1`, then look at the PDFs in `artifacts/form-snapshots` and the diff before committing.
- A new starting point for `MigrationTests` is one more `InlineData`; never fill EF's own `__EF…` tables.
