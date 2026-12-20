# Payroll (L10)

The plan, its facts and decisions are in `payroll-plan.md`; this file holds the rules of what's built. Built 2026-12-19: the first part of P1 + P2.

## Current rules at a glance

- **Off until turned on** (`Company.UsesPayroll`, decision 6): `/payroll` shows what payroll does and doesn't do, with **Turn on payroll**; **Payroll settings** turns it off. `PayrollService` refuses every change while it's off (`payroll.off`), except voiding. On, **Payroll** sits in `Editions.Menu` after Banking (before Reports without Banking), through `ViewState.Payroll`.
- **Access** (decision 5): `/payroll` and `/api/payroll` need Accountant for reading and writing (`AccessRules`); the page area and API scope are `payroll` (`PageAreas`, `ApiScopes.Areas`); audit entity types `employee`, `paycheck`, `payroll_settings` go to the `payroll` record area. There's no payroll API yet: the scope exists so permission sets can grant the area. Not done: hiding the payroll accounts' registers and the payroll lines in ledger reports from non-accountants (the plan's "payroll accounts' registers need Accountant").
- **Calculator** (`Domain/Payroll/PayCalculator.cs`): pure, in Domain (not Application as the plan said) so `Domain.Tests` reach it. Worksheet 1A of Pub 15-T for both W-4 versions; no W-4 is single with no adjustments; exempt withholds nothing (except 37% over $1 million supplemental); supplemental (bonus, commission) at 22% once federal tax was withheld from regular pay this year (this check's regular pay or earlier checks; last year can't be seen), otherwise added to regular wages; Social Security to the wage base, Medicare, Additional Medicare over $200,000 YTD, FUTA to $7,000, Georgia percentage method (standard deduction by G-4 status, $5,000 per dependent and additional allowance, rate; supplemental at the rate), Georgia SUTA to $9,500 at the company's rate plus the 0.06% assessment as its own line. Each tax rounded to the cent. `Worksheet1AExact` is the unrounded amount the IRS wage-bracket tables round to the dollar.
- **No G-4**: single, no allowances (the guide allows the W-4 when it says enough; a 2020+ W-4 can't tell married one income from both working, so single is used).
- **Tables** (`Domain/Payroll/Tables/*.json`, embedded): `federal-YYYY.json` (schedules as [column A, column C, percent] rows, the Worksheet 1A line 1g amounts, the allowance, wage bases and rates) and `georgia-YYYY.json` (entries by effective date). Each names its source, URL and the date it was checked. 2026 and 2027 federal, 2026 Georgia from May 11, 2026 (4.99%, HB 463). Federal: no table for the pay date's year refuses (`payroll.no_federal_table`); Georgia: the latest year at or before the pay date, with a warning when it's an earlier year; before the first entry, Georgia isn't calculated and says so.
- **Earnings** (`PayrollService.Earnings`): hourly is hours × rate (4 decimals); salary is the year's rate ÷ periods (typed over for a first or last check); overtime is 1.5 × the straight-time rate (a nonexempt salary ÷ 2,080 hours), plus on a weekly check half the week's bonus and commission spread over all hours (FLSA regular rate); on longer periods that's a warning. Overtime on an overtime-exempt employee is refused.
- **Paycheck** (`Domain/Payroll/Paycheck.cs`): Draft → Approved → Voided. A draft's lines are replaced whole each time it's worked out (each `PaycheckLine` has its own id for that). Typed taxes are kept as `Amount` with `Calculated` beside it (`Overridden`); they stay typed when worked out again. Earnings can't be typed over (`paycheck.typed_earning`). Taxable wages are stored per tax on every paycheck for the later forms.
- **Year to date** for the caps: every other approved paycheck of the employee dated in the same calendar year (drafts don't count), whatever their order.
- **From before OpenBook** (`IsHistory`): worked out like any draft for the taxable wages and the employer's amounts, with every employee tax typed (blank is 0); approving gives it a number and posts nothing. In a year without federal tables it's kept typed, every wage taken as taxable.
- **Approve** (`ApproveAsync`): payroll's accounts are found or made first (`AccountNames`: Salaries and Wages / Payroll Taxes expenses, or an existing "Wages", "Payroll Expense(s)", "Employer Payroll Taxes", "Payroll Taxes and Benefits"; five Other Current Liability payables), outside the turn since making an account saves; then, in a turn, the next number and one entry through `PostingEngine.StageAsync` (source `payroll.paycheck`): Dr wages (gross), Dr payroll taxes (employer total), Cr each payable, Cr the bank (net). The employee's class goes on the expense lines.
- **Void**: a draft is discarded; an approved one is voided and its entry reversed on the same date (`StageVoidAsync`). Nothing yet stops voiding in a filed quarter (no filings are recorded yet); the guide says when not to.
- **Social Security number**: `Employee.ProtectedSsn` through `ISecretProtector` (re-protected by the PostgreSQL move and rekeying by its `Protected` prefix), `SsnLast4` shown; excluded from the data export; never in audit snapshots (they say only whether one is on file). Validated as nine digits not in the SSA's never-issued ranges.
- **Books check**: paychecks are in `OtherDocumentsAsync` (entry standing when approved, voided when voided). `ReportCatalog.DocumentType` "Paycheck"; `Links` sends the source and the audit entity types to the payroll pages.
- **Versioned**: `Employee` and `Paycheck` are in `OpenBookDbContext.Versioned`. The pages don't check the version yet (no `IRecordVersions` on the employee page).

## Pages

`/payroll` (overview: turn on, preview notice, drafts, the year by employee), `/payroll/employees`, `/payroll/employees/new` and `/{id}` (details, pay, W-4, G-4, their paychecks), `/payroll/paychecks`, `/payroll/paychecks/new` (choose the employee, then the period and earnings; "A paycheck from before OpenBook"), `/payroll/paychecks/{id}` (lines, warnings, Show the math, approve, change and type over, discard, void), `/payroll/settings` (SUTA rate and year, accounts, tables, turn off). Posts in `Endpoints/PayrollEndpoints.cs`. Guide chapter `37-payroll.md`; help topic `/payroll`; Settings entry under People and security. Not in the simple view's menu (`SimpleNav`). `EveryRecordKind` turns payroll on with an employee, an approved paycheck and a draft, so the accessibility crawl reaches the pages.

## Still to do in P1 + P2 (from the plan)

- Pay schedules as records and rate history with effective dates (now: one frequency and one current rate on the employee).
- Payroll items mapped to accounts by the user, and the payroll chart template (now: fixed line kinds and found-or-made accounts).
- The pay liabilities page (what's owed by agency and period, recording payments against a period).
- Pay register import from Gusto, ADP, Paychex or QuickBooks, the parallel run, and quarter totals per employee for a mid-year start (now: history paychecks one at a time).
- Payroll reports (register, summary by employee and item, liabilities by agency).
- The Tax tables page (tables typed or imported, checked against wage-bracket rows), `tools/payroll-tables.ps1` and the release tool's December check.
- Check printing for paychecks (now: a check number can be recorded).
- The supplemental rule's "or last year" and Georgia 2027 once DOR publishes it.
- The verified test data at full size: every row of every Pub 15-T and Georgia table (now: the rows read on 2026-12-19 and in the plan), and the Peachtree Test Bakery year.

## Tests

`Domain.Tests/PayCalculatorTests.cs`: table continuity, Pub 15-T 2026 and 2027 weekly wage-bracket rows (band middle, rounded to the dollar), Georgia Tables A and B rows (band top, to the cent), hand-worked Worksheet 1A cases, both W-4 versions, exempt, every cap crossed mid-check, supplemental at 22%, aggregate and over $1 million, missing tables, and a year of checks keeping every cap. `Integration.Tests/PayrollTests.cs`: the switch, employees and the SSN, drafts, typed amounts, approving (balanced entry, accounts made, number), year-to-date caps across paychecks, history paychecks, voiding, the books check, access rules.

## The December routine

Until the tool exists: read the new Pub 15-T (section 1's Annual Percentage Method tables and Worksheet 1A's line 1g and allowance amounts) and the SSA's wage base; add `federal-YYYY.json`; add weekly rows from section 2 to `PayCalculatorTests`; when Georgia publishes its guide, add `georgia-YYYY.json` (or a new entry for a mid-year change) and rows of Table A. Have a second person or session read each file against the PDF line by line.
