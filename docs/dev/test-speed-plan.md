# Faster test suites (planned 2026-12-10)

The plan for cutting how long the suites take, locally and on CI, without losing the tests that catch real bugs.

The slow part isn't the number of tests. It's 323 web tests — 14% of all tests — that take about 70% of the run time, because each one starts the whole app, migrates a new database and sets up a company before testing anything. The tests that have caught real bugs are mostly the cheap ones. So the plan keeps all of those and goes after the web-test setup, and after work that CI runs more than once.

Measurements come from a Linux CI run and a local PostgreSQL full run, both 2026-12-08, about 2,340 test results each. Run times are from those result files; the savings are estimates until each step is measured. Sizes follow `ROADMAP.md`: S 0.5–1 M tokens, M 2–4 M.

## Where the time goes

- The 323 web tests take about 3,100–3,300 test-seconds per suite. The other 2,016 tests take about 1,400–1,600 together.
- Setup is the cost, not what the test checks. Each `TrustedProxyTests` test makes one request after setup and still takes 50–100 s on CI.
- `ReleaseSampleTests` grows by one case per release: about 3 min on SQLite, 4.5 min on PostgreSQL.
- `AccessibilityTests` takes about 8 min on its own, and runs in both Windows suites.
- On CI, after the memory-leak fix in PR 67, the slowest job is Linux at 38 min (61 min before it). The Windows parts take 19–33 min. Linux re-runs the whole SQLite suite that Windows already runs.

## Where the bugs are

The first audit's 476 findings that name a code location sit mostly in services and money logic: sales 29, data storage and triggers 27, reporting 20, imports 20, banking 18, security 17, and nonprofit, channels and inventory 15 each. Those areas are covered by the fast service-level tests, which take under 0.5 s each.

## What has actually failed

From about 1,900 local result files: 440 failures across 77 classes.

- Real catches from cheap checks: the translation catalog check in `LocalizationTests` (failed on 9 separate days), `MigrationTests`, and the report checks.
- Real catches from the expensive sweeps too: `PageSmokeTests` (9 days in total) and `AccessibilityTests` (5 days, which look like new pages being caught).
- Repeats that were timing problems rather than bugs: `FuzzTests` (7 days, fixed by PR 66), `PageSmokeTests.A_page_that_does_not_exist_answers_at_once_every_time` (5 days), `FormFlowTests`, `WindowsServerTests`, `CustomerScopeTests`.

Of the last 200 CI runs, 14 failed. None of the test failures checked was a real bug: the fuzz timing problem, browser flows, a hang, and NuGet build errors.

## Order

| Step | What | Size | Needs |
|---|---|---|---|
| T1 | Merge PR 67 (web test apps staying in memory) | — | — |
| T2 | Web tests copy the once-migrated database instead of migrating their own — **done 2026-12-10** | M | — |
| T3 | Read-only web test classes share one app per class | S–M | T2 |
| T4 | Cut the Linux job to the tests where the operating system matters | S | — |
| T5 | Skip on PostgreSQL the tests that don't touch the database | S | — |
| T6 | One or two CI checkpoint batches instead of three | S | T4, T5 |
| T7 | `ReleaseSampleTests`: oldest and newest two in ordinary runs, all in the release workflow | S | — |
| T8 | Replace the timing check in `A_page_that_does_not_exist_answers_at_once_every_time` | S | — |
| T9 | `TrustedProxyTests` as a settings test, with no app | S | — |
| T10 | `ListPagingTests`' two web tests: fewer rows, or merged into one | S | — |
| T11 | `CustomerScopeTests`' slow pair on one shared, already-seeded app | S | T3 |

## Stage 0 — faster without dropping any test

The biggest gain, and nothing is lost.

**T1.** Merge PR 67. It alone took the Linux job from 61 to 38 min. Owned elsewhere: as of 2026-12-10 the cloud session carries that branch, with a second memory-leak fix on it, so this plan doesn't touch it.

**T2 (done 2026-12-10).** Web tests get a copy of the database `LedgerDatabase` already migrates once per run instead of migrating a new one each: `WebTestDatabase` copies the company-less template (the SQLite backup API into the test's file, `CREATE DATABASE … TEMPLATE` on PostgreSQL), and the app's startup migration then finds nothing to do. `SetupWebTests` passes `migrateForReal: true` so one web test still opens an empty database and lets the app migrate it, as a first run does; `MigrationTests` makes its own databases and is untouched. Tests go on setting their company up through `/setup`.

Measured on `TrustedProxyTests` + `ListPagingTests` (6 tests, one batch, nothing else running): SQLite **57 s → 49 s**, PostgreSQL **52 s → 44 s**, about 1.3 s a test either way, so roughly 7 test-minutes across the 323 web tests in a suite.

**The copy has to be put into WAL.** A SQLite file the app migrates itself ends up in WAL; an in-memory database cannot be, so the backup API leaves the copy in rollback-journal mode, where a writer locks the whole file instead of working beside the readers. Everything else comes across identically (checked: page size, page count, free list, encoding, `user_version`, `integrity_check`, and the same file size to the byte) — journal mode is the only thing that doesn't. With 8 connections writing at once on the real schema: WAL 1.2 s, rollback journal 3.2 s. In a running app that showed up as `SQLITE_BUSY` and the save refusing with "OpenBook is busy with a long job": `DocumentNumberTests.Many_invoices_posted_at_once…` and `BankFeedFlowTests.The_drop_down_menu_opens_and_goes_places` failed **every time**, alone as well as in a full run, and both passed again once the copy was put into WAL. Anything else that hands a test a copied SQLite file needs that line.

It is **not** the largest single gain, as this plan expected. Migrating was about a quarter of a web test's setup; the rest is building the host and setting the company up over HTTP in `SetUpAsync`, which every web test still does for itself. That makes T3 (one app per read-only class) the bigger prize, and a template that already holds a company worth thinking about — though tests post `/setup` themselves today, so that would change what they assert, not just what they wait for.

**T3 (started 2026-12-10, `PageSmokeTests` done).** Where a class's tests only read, share one app per class instead of one per test. `EmptyCompanyApp` is that fixture: one host, one empty company and one signed-in browser, taken by `PageSmokeTests` through `IClassFixture`. Every test in that class either reads, or posts a form or API request the app refuses (an id that doesn't exist, an empty body, a handler that isn't there), so none leaves anything behind for the next; xUnit runs a class's tests one at a time, so the client is never used from two threads.

Measured on the merged master, one batch, nothing else running: **`PageSmokeTests` 143.2 → 15.9 test-seconds**, and the ten tests' wall time with `WholesaleReportsTests` alongside went 2 m 23 s → 49 s. Nine times less, and far more than T2 gave, which fits where the time actually goes: the host and `/setup`, not migrating.

Still to do inside T3: `OpenPageAccessTests` (164 s) and `RecordPageAccessTests` (93 s) are the next candidates, but neither can take `EmptyCompanyApp` as it stands — both seed their own records (users, a vendor, a customer, accounts, a petty cash box) in setup, so each needs its own fixture, and each test has to be read first to be sure it doesn't change what the others rely on. `CustomerScopeTests` is T11 and waits on the same thing.

## Stage 1 — stop running the same work twice in CI

**T4.** Cut the Linux job to the tests where the operating system matters: Domain, PDF and fonts, backup and file paths, CLI, culture and time zone, migrations, fuzzing, release samples. Windows already runs everything on SQLite. Expect roughly 38 → 10–12 min.

**T5.** Skip on PostgreSQL the tests that don't touch the database or don't depend on it: `AccessibilityTests` (it checks page markup, about 8 min), `FuzzTests`, `FormSnapshotTests`, and the update, installer and CLI tests unless one actually uses PostgreSQL.

**T6.** Use one or two checkpoint batches on CI instead of three. Each batch sets the template databases up again, about a minute each.

## Stage 1 as built (2026-12-17)

Before, on master: a run took 31–34 minutes, with the Windows SQLite parts at 23–30 minutes, the PostgreSQL parts 25–34, the Linux job 22–29 and the builds inside each Windows part 6.5–10 minutes. The longest batch was always the one holding `AccessibilityTests` and the other browser classes (12–14 minutes).

T4 and T5 were not done as written, because both drop tests from a run. Instead, nothing dropped:

- **Linux in two parts at once** (in place of T4): the same tests, split by class time.
- **Browser classes in one batch**: every class in the `Browser` collection starts both `BrowserApp` and `DemoBrowserApp` (the year of history), so spread over batches they built it two or three times.
- **`AccessibilityTests` three pages at a time** (in place of skipping it on PostgreSQL in T5).
- **T6**: two batches a part, and the SQLite parts run 3 tests at once instead of 2.
- **Analyzers off in the test jobs**: a clean build of the solution took 350 s with them and 248 s without (Linux, 2026-12-17). The Release job keeps them.
- **Class times in the logs**, so `tools/test-times.json` can be refreshed from each run.

After, the first run on PR 102: **27.4 minutes**, every job green. Linux parts 14 minutes each (was 22–29), PostgreSQL parts 18 (25–34), SQLite parts 18–19, Docker 4, Release build 6. The builds inside the Windows parts took 5.5–7 minutes (6.5–10). The one part left behind was SQLite part 2 at 26.7: its browser batch took 12.5 minutes, because the browser classes run one at a time (about 10 minutes of them, `AccessibilityTests` 7.3 of it) while the batch's other classes ran beside them. Defender turned out to be off on the runners already (`C:\` and `D:\` excluded), so that step went.

Second round: `tools/test-times.json` refreshed from that run's SQLite parts (13 classes it didn't list had been landing in the catch-all batch), and the browser group counted three times its seconds (`Get-TestWeight`). That over-corrected: the browser parts finished in 16–20 minutes and the others in 21–25, PostgreSQL part 2 last (its classes, `ApiAccessTests`, `InstallationTests`, `OutsidePortTests`, run far slower on PostgreSQL than their SQLite times said). A batch of other classes measured at about its test-seconds / 2.2.

Third round: the browser group counts twice, and PostgreSQL gets its own times (`tools/test-times.postgres.json`, from that run's PostgreSQL parts).

Result, the third run (2026-12-17, no job waiting for a runner): **22.5 minutes**, green at the first try. SQLite parts 19.5–22 minutes, PostgreSQL 17–22, Linux 12–16, Docker 5, Release build 6. The second run had passed too, after one re-run of `FormFlowTests`' invoice-number test (the known flaky one; it passed on the re-run). What's left on this plan: T3's other fixtures and T7–T11, each a minute or two; refresh both times files from the class times a run prints when the parts drift apart.

## Stage 2 — cuts and merges

**T7.** `ReleaseSampleTests`: in ordinary runs keep the oldest release and the newest two; run all of them in the release workflow. Saves 2–3 min per suite now, and more with each release.

**T8.** Replace or remove the timing check in `PageSmokeTests.A_page_that_does_not_exist_answers_at_once_every_time`. It is the repeat timing failure.

**T9.** Rewrite the two `TrustedProxyTests` web tests as a test of the forwarded-address settings, with no app.

**T10.** `ListPagingTests`' two web tests take 2–3 min to check paging that its fast test already works out: use fewer rows, or merge them into one test.

**T11.** Keep the slow security tests in `CustomerScopeTests` (2 tests, 3+ min), but run them on one shared, already-seeded app.

## Keep as they are

Every service-level test (sales, ledger and triggers, reporting, imports, banking, nonprofit, channels, inventory), `BooksCheckTests`, `AccessRulesTests`, `FuzzFindingsTests`, the `SecondAudit*` and `MediumFindings` regression tests, `PageSmokeTests` (its sweeps found the 2026-11-03 bugs), and `AccessibilityTests` once, on SQLite.

## Expected result (from the plan; see Stage 1 as built for what happened)

CI from about 38 min to roughly 20–25 min; local full runs about a third faster, mostly from T2.

## Caveats

- The coverage map records whole files only, and is from 2026-11-24. Almost no source file is reached by just one slow class, so it can't decide what to cut.
- The failure scan can't always tell a real catch from a timing failure. Failures are sorted by which test failed and how often, not by cause.
