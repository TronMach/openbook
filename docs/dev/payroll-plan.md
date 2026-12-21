# Payroll for OpenBook (L10 revived, planned 2026-12-17)

A plan, not code. L10 has been "on hold indefinitely" since 2026-10-25 (`ROADMAP.md`); the user asked on 2026-12-17 to research and plan it again, and made the choices the same day (see **Decisions** at the end). Built so far: P1 + P2 (first part), P3, P4a, P4b, P5, P6, P7, P8's first part and P9's first three states (North Carolina, South Carolina, Alabama); see `payroll.md`. Each step is its own pull request with its tests, the user guide chapter it changes and its area notes; move each step's rules into `docs/dev/payroll.md` as it's built.

Sizes follow `ROADMAP.md`: S 0.5–1 M tokens, M 2–4 M, L 5–10 M.

## What payroll is, in one paragraph

Each payday the business works out each employee's gross pay (salary, or hours times rate plus overtime), takes off the employee's taxes (federal income tax, Social Security, Medicare, Georgia income tax) and any deductions, pays the rest (check or direct deposit), and adds the employer's own taxes (its half of Social Security and Medicare, federal unemployment FUTA, Georgia unemployment SUTA). The withheld and employer taxes are owed to the IRS and Georgia: they're deposited on a schedule and reported each quarter (941, G-7, Georgia DOL-4) and each year (940, W-2/W-3, G-1003). In the books: wages and employer taxes are expenses, the taxes are liabilities until paid, the net pay leaves the bank.

## What OpenBook already has to build on

| Need | What exists | Where |
|---|---|---|
| People | `Worker` (name, cost and bill rates, weekly hours, linked user and vendor, class) | `Domain/Projects/Projects.cs` |
| Hours | Time entries, the week grid, time sheets handed in and approved (`TimeSheet`, Submitted → Approved), the time lock | `Domain/Projects/TimeSheets.cs`, `projects-and-assets.md` |
| Paying by check | `CheckService`, voucher-layout check printing (`CheckForm`, `AmountInWords`), check numbers, positive pay | `banking.md` Checks |
| Direct deposit | `Ach.Build` already writes NACHA files with a **PPD** batch (built for owner-operators), `AchSettings` per bank account, account numbers kept protected and shown as the last four | `Domain/Purchases/Ach.cs` |
| Tax ID | `Company.TaxId` (EIN), used on 1099s | `Domain/Companies/Company.cs` |
| Year-end forms pattern | 1099s: totals from one list, a filing CSV, recipients' copies as PDFs and email, a note of what was filed, "OpenBook doesn't file with the IRS" | `purchases.md` |
| Withholding paid over | Backup withholding: held back on payment, credited to a payable account, report read from the account, a books check | `purchases.md` |
| Rates that change by date | `TaxRate.Changes` (sales tax), `BackupWithholding.Rates`, the IRS mileage rate by year | `sales-tax.md`, `projects-and-assets.md` |
| Weekly runs | Owner-operator settlements (L16 B2): a run, approval, bills, void rules, PPD statements | `settlements.md` |
| Chart of accounts | The corporation template mentions payroll expenses; the migration reader knows "Payroll Expense" and "Due For Payroll"; Schedule C tax lines include "Payroll taxes" | `ChartTemplates.cs`, `CsvReaders.cs`, `TaxLines.cs` |
| Journal import | General journal CSV import: today the only way payroll totals get in | `install-and-moving-in.md` |
| Secrets | `ISecretProtector`, `Protected…` columns, `DataExporter.Excluded`, masked display | `platform.md` |

Nothing computes payroll tax today. The feature-gaps report (`openbook-audit/feature-gaps-and-navigation.md`, gap 12) lists payroll as the one large gap against QuickBooks that US users would feel.

## The facts the plan rests on (checked 2026-12-17)

Federal:
- **Income tax withholding** follows IRS Publication 15-T. The **2027 edition is already out** (published December 2026; the 2026 edition came out December 12, 2025). For software, the method is Worksheet 1A with the annual percentage tables: three filing statuses, each with a "standard" and a "Step 2 checkbox" schedule, plus the older (2019-and-earlier) W-4s through allowances ($4,300 each in 2027). Steps 3, 4(a), 4(b), 4(c) of the W-4 adjust it. The IRS publishes PDF, HTML and EPUB only: **no machine-readable tables and no official test cases**, so tables are typed in and checked each year. [Pub 15-T](https://www.irs.gov/publications/p15t)
- **Social Security** 6.2% + 6.2% up to the wage base: **$184,500 in 2026, $192,300 in 2027**. **Medicare** 1.45% + 1.45%, no cap. **Additional Medicare** 0.9% withheld on an employee's wages over $200,000 in the year, no employer match. [SSA](https://www.ssa.gov/OACT/cola/cbb.html), [IRS](https://www.irs.gov/businesses/small-businesses-self-employed/questions-and-answers-for-the-additional-medicare-tax)
- **FUTA** 6.0% on the first $7,000 per employee, less up to 5.4% credit, so 0.6%. Georgia is not a credit-reduction state (2025 or 2026; California is). [Topic 759](https://www.irs.gov/taxtopics/tc759), [credit reduction](https://www.irs.gov/businesses/small-businesses-self-employed/futa-credit-reduction)
- **Supplemental wages** (bonuses) may be withheld at a flat 22%. New for 2025–2028 (P.L. 119-21): qualified tips and overtime are deducted on the employee's return, but the employer reports them on the W-2 (box 12 codes **TP** and **TT**, new for 2026). [Pub 15](https://www.irs.gov/publications/p15)
- **Deposits** go electronically (EFTPS, Direct Pay or the business tax account). Monthly depositor if the July–June lookback was $50,000 or less (due the 15th of the next month), otherwise semiweekly; $100,000 in one day is due the next business day; under $2,500 a quarter may be paid with the 941. [Notice 931](https://www.irs.gov/pub/irs-pdf/n931.pdf)
- **Form 941** quarterly (April 30, July 31, October 31, January 31). **940** yearly (January 31). **944** only if the IRS says so.
- **W-2/W-3** to employees and the SSA by January 31 (February 1, 2027 for 2026). **E-filing is required at 10 or more information returns in total** (W-2s plus 1099s). Below that, paper is allowed. The SSA's **Business Services Online** takes W-2s keyed in or as an **EFW2** file (fixed-width 512-byte records; the spec changes every year), checked first by the free **AccuWage Online**. No developer approval is needed to make an EFW2 file. [W-2 instructions](https://www.irs.gov/instructions/iw2w3), [EFW2 2026](https://www.ssa.gov/employer/efw/26efw2.pdf), [AccuWage](https://www.ssa.gov/employer/accuwage/index.html)
- **E-filing the 941 directly** (IRS Modernized e-File) needs an IRS-approved software developer and transmitter: e-Services registration, an e-file application, test transmissions every year, a software ID, the XML schema, and a signature PIN process. That's not something an open-source project can sensibly carry. [MeF FAQ](https://www.irs.gov/e-file-providers/modernized-e-file-mef-for-employment-taxes-frequently-asked-questions)
- **Records**: FLSA payroll records 3 years, time cards 2 years (29 CFR 516); IRS employment tax records 4 years.

Georgia:
- **Income tax** is a flat rate: **4.99% for 2026** (HB 463, signed May 11, 2026, made it retroactive to January 1; employers kept 5.19% until then). The law steps it down 0.125 points a year to 3.99%; **the 2027 figure isn't on an official page yet**, and the 2027 Employer's Tax Guide isn't posted. The 2026 guide: standard deduction $30,000 married filing jointly, $15,000 otherwise; $5,000 per dependent; both tables and a percentage method, which can differ slightly. HB 463 also excludes overtime and tips through 2028 (how withholding treats that needs checking in the guide). [DOR guide](https://dor.georgia.gov/employers-tax-guide)
- **Form G-4** (filing status, allowances, dependents, extra withholding, exempt). With no G-4, use the federal W-4 if it has enough, else Single with zero allowances. More than 14 allowances or exempt: send a copy to the DOR.
- **Returns**: **G-7** quarterly (filed even when nothing was withheld), payments with **GA-V**, monthly if over $200 a month; **G-1003** with W-2s by January 31. The Georgia Tax Center takes an EFW2 upload, so the SSA file can be reused. Electronic filing and payment are required once withholding passes $500 a quarter.
- **New hire reporting** within 10 days (name, address, SSN, date of birth; employer details) to the state registry. A W-4 copy is accepted.
- **Unemployment (SUTA)**: wage base **$9,500**; new employers 2.64% + 0.06% assessment through 2026 (2.7% total from 2027 is reported, not confirmed); every employer gets its own rate each year on the DOL-626 notice, so **the rate is the user's input**, not a table. Quarterly **DOL-4** wage and tax report, filed online in the Employer Portal.
- **No local income taxes** in Georgia.

Other states, for scale: 16 states have about 5,000 local income tax jurisdictions (Pennsylvania, Ohio, Maryland, New York, Indiana, Michigan, Kentucky and others); a dozen have employee-paid disability or paid-leave premiums (California, New Jersey, New York, Washington, Massachusetts, Colorado, Maryland from 2027, and more). Each state is its own formula, certificate, returns and SUTA. So: Georgia first, then the states with no income tax on wages (decided).

## How other tools do it

- **QuickBooks Desktop**: tax tables arrive through "Get Payroll Updates" and need a paid payroll subscription; when a Desktop version is retired, its payroll stops calculating. Enhanced calculates and you file and pay; Assisted files and pays for you with a penalty guarantee, which has long exclusions (your own wrong data, classification, late notices).
- **Patriot**: $17 a month calculates, you file; $37 a month they file.
- **Gusto**: files and pays everything, all states.
- **Odoo** (open core): payroll is Enterprise only; its US localization computes federal and 8 states, produces **CSV files for W-2, 941 and 940**, and doesn't e-file. Its docs tell you to check the rules yourself.
- **ERPNext / Frappe HR**: no real US payroll. Users report it can't see year-to-date pay, so it breaks the Social Security and FUTA caps; a community app adds federal and FICA but not the caps.
- **GnuCash**: only shows how to record payroll you worked out elsewhere.
- **Open-source calculators**: e.g. `python-taxes` covered 2023–2025 tables and stopped. Volunteer tables go stale; this is the risk to plan around.

The pattern every tool without a paid filing service uses: **calculate, show your work, you deposit and file**, with tables shipped as dated data.

## The hard parts, plainly

1. **Tables change every year, and sometimes mid-year.** The IRS publishes the next Pub 15-T in December; Georgia's guide came out late and was changed in June 2026 by a retroactive rate cut. OpenBook has to ship a table update every December, before the first January payday, for as long as payroll exists. That's the "yearly maintenance indefinitely" the October decision worried about. It's real but small: one evening a year for federal + Georgia, if the tests are good (estimate 1–2 M tokens a year).
2. **Wrong numbers are the business's problem, not OpenBook's.** Under-withholding is owed by the employer, plus penalties (2–15% for late deposits). Withheld taxes that aren't paid over carry the **trust fund recovery penalty**, which the IRS can charge personally to whoever was responsible. The AGPL's no-warranty clause covers the project legally, but a user who trusted a wrong number still pays. So OpenBook must make wrong numbers hard to miss, never move money itself, and never file.
3. **Sensitive data.** Social Security numbers, pay rates and bank accounts. Pay is private between staff, so payroll needs its own permission, not just "accountant".
4. **Every deduction has its own tax rules.** A 401(k) deferral lowers income tax but not Social Security; a cafeteria-plan deduction lowers both; garnishments have legal limits and priorities. Each one added is a row in a taxability table and a test.
5. **Corrections.** A wrong paycheck can't just be edited: it's voided (if not cashed) or corrected on the next one, and once a quarter is filed the fix is a 941-X. The ledger rules already forbid editing posted entries, which fits.

## How OpenBook gets and updates the tables (proposed)

- **Tables are data files in the repository**, one per jurisdiction and year, e.g. `src/OpenBook.Application/Payroll/Tables/2027/federal.json` and `georgia.json`, embedded in the build. Each file carries: the effective-from date (several per year allowed, for mid-year changes like Georgia's May 2026 cut), the source publication and revision date, the URL, every figure (brackets, Step 2 schedules, the allowance amount, wage bases, rates), and a hash checked at startup.
- **They ship with each release.** A December release each year is part of the plan ("tables release"); the release tool refuses to publish in December if next year's federal file is missing.
- **No federal table, no calculation.** A pay date in a year with no federal table is refused with a plain message ("This version has tax tables through 2027. Update OpenBook to pay dates in 2028."), and the home to-do list warns from December 1. The user can still enter amounts by hand (P1), so payroll never stops.
- **A late Georgia table doesn't block January.** Georgia's guide has come out late before, so when the new year's Georgia file is missing, the last one is used with a warning on the review screen and the stub, until an update brings the new one.
- **A change that's back-dated** (like Georgia's May 2026 cut back to January 1) applies to checks from the day the update is installed; past checks are never recalculated. Any catch-up is the employee's return to settle.
- **The app shows "tables checked on"** with the date and source, in Settings and on "Show the math". If a December is ever missed, manual entry still works; that's the fallback if the project has no one to update the tables.
- **What the user sets, not the table**: the SUTA rate (from their DOL-626), their deposit schedule, extra amounts. Shown with the year they apply to and a January reminder to update.
- **Typing tables is checked two ways**: by a second person or session reading the file against the PDF line by line (the PR template asks for it), and by tests (below).
- **You can also add or type tables yourself** (decided: both ways). **Payroll → Tax tables** lists every table OpenBook has, where each came from ("came with OpenBook 0.40", "imported from a file", "typed by Pat on Jan 3") and its effective dates. A table can be imported from a file in the same format (for example one published with a newer OpenBook before you update), or typed into a form for the year: brackets, rates, wage bases, allowance amounts.
- **A table you add is checked before it's used.** OpenBook checks the shape (brackets in order, rates between 0 and 100%, no gaps), then asks for a few rows from the official wage-bracket table for that year and pay period (Pub 15-T Section 2, or the Georgia guide's Table A), and shows whether its own formula gives the same amounts. A table that disagrees can't be saved as checked; one saved unchecked says so on the run screen and every stub until a check passes.
- **A table OpenBook ships always wins over a typed one for the same dates** only if you say so: when an update brings a table for dates you already covered, the Tax tables page shows the differences and asks which to use from now on.
- **Later, maybe**: signed table packs downloadable from the project's site without a full release.

## How wrong numbers get caught

- **Golden tests** per table year: about 40 hand-worked paychecks across filing statuses, the Step 2 box, old and new W-4s, every pay frequency, wages near each bracket edge, and the caps crossed mid-check (Social Security, Additional Medicare at $200,000, FUTA $7,000, Georgia SUTA $9,500). Each case writes out Worksheet 1A's lines, so a failure points at the line.
- **Official tables as test answers (the verified test data, see below).** Golden cases worked out by the same person who typed the table share that person's mistakes, so every table year is also checked against amounts the IRS and Georgia DOR computed themselves: every row of Pub 15-T's wage-bracket tables, and every row of the Georgia guide's Tables A–F. These match the formulas exactly once you know how each was built, which was checked by hand on 2026-12-17 (below).
- **Property tests**: net = gross − employee taxes − deductions; taxes never negative; caps never exceeded across a year of paychecks; year-to-date sums equal the sum of paychecks.
- **The review screen before every run**: each employee's net, taxes and gross beside the last run's, with anything that moved more than 10% (or crossed a cap) highlighted, and "Show the math" opening the worksheet lines for that check.
- **Reconciliation in the books check**: the payroll liability accounts equal what's withheld less what's been paid; each quarter's 941 figures equal the paychecks in it; the four quarters equal the W-2 totals; Social Security wages × 12.4% equals the tax within the rounding the 941 allows (line 7, fractions of cents); and for semiweekly depositors, **Schedule B's total equals line 12** (a mismatch is the commonest IRS notice).
- **AccuWage** checks the W-2 file before upload (the user runs it in BSO; the guide says how).
- **A parallel run** for people moving from Gusto, ADP or QuickBooks: import their last few pay registers and show, check by check, where OpenBook's numbers differ. This is the best confidence builder and doubles as the import step.

## Verified test data (found 2026-12-17)

The user asked for payroll examples that someone else has already verified, so the tests check against answers we didn't make up. No government agency publishes a complete sample company's payroll. What they do publish, and what has been checked, is below. Together they cover every figure in a paycheck; the full-year and form checks are then built from them.

**1. IRS wage-bracket tables: thousands of answers computed by the IRS.** Pub 15-T (2027) Section 2 gives federal withholding for each $10 band of weekly wages (and biweekly, semimonthly, monthly, daily) for each filing status, standard and Step 2 checkbox, for wages up to about $100,000 a year; Section 3 does the same for 2019-and-earlier W-4s by number of allowances. **Checked by hand:** each amount equals the percentage method applied to the **middle of the band**, rounded to the whole dollar. Weekly 2027 examples, single, standard: $325 (band $320–330) → $16,900 a year − $8,600 = $8,300 → 10% over $8,000 = $30 → $0.58 a week → **$1**, as the table says. $1,005 (band $1,000–1,010) → $52,260 − $8,600 = $43,660 → $1,280 + 12% over $20,800 = $4,023.20 → $77.37 → **$77**, as the table says. Married filing jointly, standard, $1,005 → $52,260 − $12,900 = $39,360 → 10% over $20,300 = $1,906 → $36.65 → **$37**, as the table says. Also matched: $335 → $2, $995 → $76, $1,105 → $89. So the test is: for every row of every Section 2 and Section 3 table, OpenBook's calculation at the band's middle, rounded to the dollar, must equal the IRS amount. That's several thousand IRS-verified answers a year, and it catches a mistyped bracket at once. (Above about $100,000 a year the tables stop; the top brackets are covered by the worked Worksheet 1A cases below, typed by a second person.)
- Source: [Publication 15-T (2027)](https://www.irs.gov/pub/irs-prior/p15t--2027.pdf); the 2026 edition is [p15t--2026.pdf](https://www.irs.gov/pub/irs-prior/p15t--2026.pdf).

**2. Georgia's tables: hundreds of answers computed by the Georgia DOR, to the cent.** The Employer's Tax Guide's Tables A–F give Georgia withholding per wage band and number of allowances, for each filing status and pay period. **Checked by hand:** each amount is the guide's formula applied to the **top of the band**, rounded to the cent: (weekly wages × 52 − standard deduction − $5,000 per allowance) × 4.99% ÷ 52. Table A, single, weekly, 2026 (4.99%): $510 with 0 allowances → ($26,520 − $15,000) × 4.99% ÷ 52 = **$11.05**; 1 allowance → **$6.26**; 2 → **$1.46**; $525 → **$11.80**; $584 → **$14.75**; $653 → **$18.19**. All as the table says. The same test as the IRS one: every row, every allowance column, to the cent.
- Source: [Georgia 2026 Employer's Tax Guide, updated June 2026](https://dor.georgia.gov/document/document/2026-employers-tax-guide-updated-june-2026/download); the federal payroll office's [Georgia bulletin](https://help.nfc.usda.gov/bulletins/2026/1784643404.htm) gives the same formula step by step (standard deduction $15,000 single, head of household and married both working, $30,000 married one working; $5,000 per dependent or additional allowance; 4.99%).

**3. Worked examples in the IRS publications**, typed as tests word for word: the nonresident-alien example in Pub 15-T (for the refusal message, since OpenBook won't support it in v1), the deposit-schedule examples in Pub 15 section 11 (monthly, semiweekly, a deposit period that spans two quarters, the $100,000 next-day rule) for the deposit calendar, and the examples in the Form 941, Schedule B and Form 940 instructions (fractions of cents, FUTA credit) for the forms. To collect when building P4a and P4b.

**4. SSA AccuWage Online** for the W-2 file: the SSA's own free checker, inside Business Services Online. A test-company EFW2 file is run through it once per year's file format, and its result is kept with the tests. [AccuWage](https://www.ssa.gov/employer/accuwage/index.html)

**5. A test company built from those answers.** "Peachtree Test Bakery" (made up): eight Georgia employees chosen to hit every case (weekly and biweekly; salaried and hourly with overtime; single, married both ways, head of household; a pre-2019 W-4; the Step 2 box; one earning over $200,000 to cross Social Security and Additional Medicare; a mid-year hire; a bonus; a termination). A full year of paychecks, each check's federal and Georgia figures traced to a row in the official tables (or to a second person's Worksheet 1A), then the quarter's 941, G-7 and DOL-4 figures and the W-2s added up from those checks and run through AccuWage. Kept in the repository as the end-to-end test.

**6. Optional: a real provider's register.** If a real business's pay register from Gusto, ADP or QuickBooks turns up later (names removed), it goes into the parallel-run tests too. It isn't required: the official tables already give verified answers.

Not usable: the IRS's old **Income Tax Withholding Assistant** spreadsheet is marked obsolete by the IRS ([archived release](https://www.irs.gov/newsroom/new-downloadable-assistant-helps-small-businesses-withhold-the-right-amount-of-income-tax)). Payroll textbooks have full practice sets with answer keys but are copyrighted. Online paycheck calculators aren't verified by anyone official.

## Phases (smallest useful first)

| Step | What | Size | Needs |
|---|---|---|---|
| P1 + P2 | One step (decided): employees and paychecks, typed, imported or **calculated** for federal + Georgia; taxable wages per check; starting mid-year; posting, liabilities, paying them; the tables, the tests, the December routine and the parallel run | L + L | — |
| P3 | Pay runs from salaries and approved time sheets; review screen; pay stubs | M–L | P2 |
| P4a | Quarterly: 941 + Schedule B, G-7, DOL-4 figures, FUTA deposits, the deposit calendar | L | P1 |
| P4b | Year-end: W-2/W-3 copies, EFW2 file, G-1003, 940 (needed by January 2028) | L | P4a |
| P5 | Direct deposit: employees' accounts, splits, prenotes, PPD file | M | P3 |
| P6 | Deductions and benefits: 401(k), cafeteria plan, HSA, post-tax and garnishment (fixed amounts), tips and overtime for W-2 codes TP/TT | M–L | P3 |
| P7 | States with no income tax on wages: Alaska, Florida, Nevada, New Hampshire, South Dakota, Tennessee, Texas, Washington, Wyoming (decided) | M–L | P4a |
| P8 | Filing electronically: aim for IRS e-file of 941 and 940 later (decided); needs IRS approval first | L, plus yearly | P4b |
| P9+ | Other states with income tax, one per step | M each | P4b |

Total for P1–P7: about 50–85 M tokens, P8 apart (the October estimate for full payroll was 80–150 M; this is smaller because it's one state, no e-filing, no money moving, and reuses checks, ACH and time sheets). Plus 1–2 M a year for tables.

### Not supported in the first version (refused, with a plain message)

Small businesses run into these first, so each is refused or routed rather than handled silently wrong:
- **Owners who aren't employees**: sole proprietors and partners can't be on payroll (owner's draws stay as they are). S-corporation owners with more than 2% can be paid, but their health premiums (W-2 box 1, not Social Security wages) are entered by hand with a guide note.
- **Family employees** (a parent's child under 18, a spouse), whose Social Security and FUTA exemptions depend on the business type: flagged, entered by hand.
- **Nonresident aliens** (a special withholding add-on), **third-party sick pay**, **group-term life over $50,000**, **tip credits and tip calculation**, **garnishment limits**, employees who **live or work outside Georgia**.
- **Overpayments already cashed**, prior-year corrections, W-2c and 941-X: the guide explains the steps; OpenBook doesn't automate them in v1.

### P1 Employees and paychecks (first half of the first step)

P1 and P2 go out together as one step (decided 2026-12-17), so the first release already calculates. They're written separately here because P1's part (records, posting, liabilities) is built and tested first inside that step. Typing and importing amounts still matter: for businesses that use a payroll service, for history, and for anything OpenBook doesn't calculate.

- **Employees**: name, address, SSN (protected, last four shown), date of birth, hire and end dates, work state (Georgia only in P2), pay type (hourly, salary), **exempt or nonexempt from overtime** (salaried nonexempt staff exist), rate history with effective dates, pay schedule, optional link to a `Worker` (for time) and default class. W-4 and G-4 fields are stored in P1 (so P2 has them), with the date received.
- **Pay schedules**: weekly, every two weeks, twice a month, monthly (monthly warns that Georgia generally expects pay at least twice a month; to confirm in the Georgia code when building).
- **Taxable wages on every check, from the start.** Each paycheck stores, per tax, the wages subject to it (federal income, Social Security, Medicare, FUTA, Georgia income, Georgia SUTA), not only the line amounts. The 941, W-2 boxes, and the caps all need these, so checks typed in P1 or imported feed P2, P4a and P4b without being redone. The taxability flags on payroll items live in P1's schema even if their screens come later.
- **Starting mid-year.** Every first user will start partway through a year. A payroll start date; **history paychecks** (or quarter totals per employee) that carry year-to-date and quarter figures but **post nothing**, since those wages are usually already in the books; a recommendation to switch at the start of a quarter; and quarters already filed by another provider marked as such so OpenBook's 941 starts after them.
- **Payroll items**: earnings (regular, overtime, salary, bonus, commission, tips, reimbursement), employee taxes, deductions, employer taxes, each mapped to an account. A payroll chart template adds the accounts: Wages, Employer Payroll Taxes, Federal Withholding Payable, FICA Payable, Federal Unemployment Payable, Georgia Withholding Payable, Georgia Unemployment Payable, Net Pay Clearing.
- **A paycheck**: one employee, a pay period and date, lines by item with amounts typed in (or copied from their last check), net worked out. Saved as a draft; **Approve** posts one `JournalEntry` through `PostingEngine` (debit wages and employer tax expense; credit each payable; credit the bank, or Net Pay Clearing for direct deposit). Numbered in a turn like other documents. Printed as a check with a pay stub (the voucher layout's stub is the pay stub), or marked paid outside.
- **Void**: only for a check that wasn't cashed, in a quarter not yet filed: `VoidAsync` reverses it on the same date. If the taxes were already deposited, the void leaves a credit on the liabilities page for the next deposit. A cashed check or a filed quarter is fixed on the next check, with the guide's steps for 941-X and W-2c.
- **Pay liabilities**: a page listing what's owed by agency and period (IRS 941, IRS 940, Georgia DOR, Georgia DOL), from the payable accounts; recording a payment posts it (debit payable, credit bank) and remembers which period it was for. EFTPS and GTC are where the user actually pays; OpenBook records it.
- **Import**: a pay register CSV from Gusto, ADP, Paychex or QuickBooks with a saved column mapping (the roadmap's old "payroll journal import" idea), making paychecks per employee rather than one total entry. This also seeds year-to-date for someone starting mid-year.
- **Reports**: payroll register, payroll summary by employee and item, liabilities by agency, employee year-to-date.
- **Access** (decided): accountants and admins see and run payroll, like the rest of the books; standard and view-only users don't see pay at all (the Payroll area, payroll accounts' registers and the payroll reports need Accountant). A new **Payroll** area in `PageAreas` and `ApiScopes`. The SSN never appears in audit snapshots or webhooks.
- Not in P1 itself: the tax calculation (that's P2, in the same step), direct deposit, forms.

### P2 Calculated paychecks, federal and Georgia (second half of the first step)

- **The calculator** is pure code (no database), in Application: `PayCalculator.Calculate(employee setup, this check's earnings, year-to-date, table)` returns every line plus the worksheet steps that produced it. Rounding: each tax to the cent, as Pub 15-T's worksheet does.
- **Federal**: Worksheet 1A for 2020-or-later W-4s and for older ones (or the optional bridge that turns an old W-4 into a new one); no W-4 on file means Single with no adjustments; exempt, with a reminder that exempt status ends each February 15 unless a new W-4 comes in; supplemental wages at 22% only when income tax was withheld from regular wages this year or last (otherwise the aggregate method), and 37% is required over $1 million; Social Security with the wage base; Medicare; Additional Medicare over $200,000; FUTA with the $7,000 base.
- **Georgia**: the percentage method from the guide, G-4 (keeping married-one-working apart from married-both-working, and dependent allowances apart from additional ones), or the federal W-4 fallback, exempt; Georgia's own rule for supplemental wages (to read in the guide); SUTA with the employer's rate and the $9,500 base, with the 0.06% administrative assessment kept as its own item because the DOL-4 shows it on its own line. An employee in a state OpenBook doesn't calculate yet is refused calculation for that state's tax (amounts can still be typed, as in P1); federal is still calculated.
- **Overtime** uses the FLSA **regular rate**: base pay plus nondiscretionary bonuses and commissions for the week, so a production bonus raises that week's overtime rate. Blended rates (two jobs at two rates) average them.
- **The December routine** belongs here, not later: which publications to read, where, the test steps, and a `tools/payroll-tables.ps1` that compares a new year's file with last year's and prints what changed for review. The first December comes whatever else is done.
- **The parallel run** belongs here too: import the last few pay registers from Gusto, ADP, Paychex or QuickBooks and show, check by check, where OpenBook's numbers differ. It's the only check against real payroll before someone trusts it.
- **For the first year, calculation is labeled a preview** (decision 7): the run screen asks for a parallel run or a provider's register to compare before the first live payroll.
- **Tables**: 2027 federal from the published Pub 15-T; Georgia 2027 once DOR publishes it (2026 tables can be built and tested now, as the first golden set). Until Georgia's 2027 guide is out, the 2026 table is used with the warning described above, or the user types the new rate on the Tax tables page.
- **Every typed amount can be overridden** on a draft paycheck, with the calculated figure kept beside it and the override shown on the review screen and in the register, so a user who knows better isn't stuck, and nobody overrides by accident.
- **Tests**: every row of the official IRS and Georgia tables (Verified test data, 1 and 2), the golden Worksheet 1A cases, the properties listed above, and the test company's year (5). The test data files sit beside the tables.
- Payroll is **off until turned on** under Settings; turning it on shows one screen saying what it does and doesn't (calculates; you deposit, file and check), with the guide chapter linked.

### P3 Pay runs (M–L)

- **Run payroll**: pick a schedule; OpenBook lists its employees with salary for the period or hours from **approved time sheets** (regular and overtime over 40 in the workweek, by the FLSA workweek the company sets), plus any one-off earnings typed in; calculates all; the review screen; **Approve all** posts every paycheck in one save; print checks in one go (existing check printing).
- **Pay stubs**: PDF per employee with this check and year to date, emailed (an `EmailKind`) or printed. Later: employees see their own stubs when they have a user.
- Time sheets that fed a run are locked like billed time.

### P4a Quarterly forms and due dates (L)

Built 2026-12-20 (rules in `payroll.md`, **Quarters (P4a)**; build plan and the sources checked in the project's `openbook-audit/payroll-step3-plan.md`). The pay liabilities page from P1 was built with it, since line 13 and the calendar need payments.

OpenBook fills, the user files. No e-filing. Needs P1's taxable wages, not P2's calculation, so it also works for typed or imported checks.

- **941** (with **Schedule B** for semiweekly depositors, the liability by pay date): the figures line by line on a page, and the form filled as a PDF from the IRS's fillable form, for the user to check, sign and file. A "mark as filed" note per quarter, like 1099 filings.
- **Georgia G-7** figures per quarter or month, and **DOL-4** figures (each employee's quarter wages, taxable wages, tax, the assessment) as a page and the CSV the Employer Portal takes if it takes one (to check when building).
- **Deposit calendar**: from the deposit schedule the user sets (monthly or semiweekly, and Georgia's), the home to-do list shows what's due and when, with the amount owed for that period. Due dates move past weekends and legal holidays. A monthly depositor who reaches $100,000 in a day is warned that it's due the next business day and that they're semiweekly for the rest of that year and the next. **FUTA** is deposited each quarter once the year's unpaid FUTA passes $500.
- **New hires**: a new employee's to-do "report to Georgia's new hire registry within 10 days", with what to send.

### P4b Year-end forms (L)

Built 2026-12-20 (rules in `payroll.md`, **Year end (P4b)**).

- **940** figures and the filled PDF.
- **W-2 and W-3**: employee copies as PDF with the SSN shortened to the last four, emailed only to employees who agreed to electronic copies (the consent is recorded), printed otherwise. Copy A for the SSA can't be printed on plain paper, so it goes as the **EFW2 file** for SSA Business Services Online (checked first in AccuWage), reused for the Georgia Tax Center's W-2/**G-1003** upload. Under 10 forms, the guide also shows keying them into BSO.
- Tips reported on 2026-and-later W-2s carry an occupation code (box 14b), so tipped employees need one on their record.

### P5 Direct deposit (M)

Built 2026-12-20 (rules in `payroll.md`, **Direct deposit (P5)**).

- Employees' bank accounts (protected, last four shown), up to three with a split (fixed amount, percent, the rest).
- A prenote file option for new accounts.
- The pay run makes a NACHA file with a **PPD** batch (`Ach.Build` already does this), net pay credited to Net Pay Clearing and cleared when the file's money leaves (bank feed match). The user uploads it to their bank, which needs an ACH origination agreement with the bank.
- Banks want the file one or two banking days before payday, so the run screen shows the latest day to upload. Returned entries and change notices from the bank are recorded by hand on the employee (the guide explains them).

### P6 Deductions, benefits, tips and overtime (M–L)

Built 2026-12-20 (rules in `payroll.md`, **Deductions, benefits and tips (P6)**).

- A taxability table per deduction kind (federal income, Social Security/Medicare, FUTA, Georgia, SUTA): traditional 401(k)/403(b), Roth 401(k), cafeteria plan (section 125) health premiums, HSA, post-tax deductions, garnishments as a fixed amount with the order's note (no automatic legal limits yet), employer contributions.
- Annual limits warned (401(k) deferral limit), not enforced silently.
- Tips (cash and charged) and overtime premium tracked for the W-2's new codes TP and TT and Georgia's exclusions.

### P7 States with no income tax on wages (M–L)

Built 2026-12-20 (rules in `payroll.md`, **States with no income tax (P7)**). Washington's paid leave and WA Cares are in; New Hampshire waits for its wage base (its agency's site couldn't be read).

No state withholding to calculate, but each still has its own unemployment tax (its own wage base each year and the employer's own rate), new hire reporting, and a quarterly wage report in its own format. So each state gets a small data file (SUTA wage base by year, report due dates, new-hire deadline and where) and its quarterly wage report figures, like Georgia's DOL-4.
- **Washington is the exception**: no income tax, but employees pay premiums for Paid Family and Medical Leave and WA Cares (long-term care), and employers file them quarterly. Those are calculated as rates on a table like the others; to verify against Washington's own published examples when building.
- New Hampshire, Tennessee and the rest: SUTA and new hire only.
- An employee who lives in one state and works in another (Georgia and Florida, say) stays refused in v1.

### P8 Filing electronically (later, L plus a yearly cost)

Decided: fill and print forms first (P4a, P4b), and aim to e-file later. What it takes:
- **W-2s**: already electronic from P4b (the EFW2 upload to the SSA and the Georgia Tax Center). No approval needed.
- **941 and 940 through IRS Modernized e-File**: someone has to register with IRS e-Services as the software developer (and a transmitter, or use one), file the IRS e-file application at least 45 days before a due date, pass test transmissions every year from the IRS's test package (Pub 5078), get a software ID, write the XML to the IRS's 94x schema (Pub 4164), and support a signature method (the IRS's online signature PIN, which takes up to 45 days to issue to each business). For an open-source project that person would be the project's owner, as its responsible official, and the yearly test transmissions are a fixed December/January chore on top of the tables.
- **Georgia**: G-7 returns and payments through the Georgia Tax Center; whether it takes a file upload from software for G-7 is to check when this step comes up.
- A cheaper middle road to look at then: export the 941 figures in the layout a filing service accepts.
- **Built 2026-12-20 (first part)**: the 941, Schedule B and 940 as e-file data, from the IRS's public stylesheets and Publication 4164, with a check against the schema package when it's in a folder; signed with Form 8453-EMP. Not sent: see `payroll.md`, **IRS e-file data (P8)**. Checked on irs.gov that day: the 94x schemas come only to a registered software developer through e-Services; a developer-only application has no suitability check, other roles need fingerprints and one; the IRS may take up to 45 days to approve an application; a new software ID and the ATS tests each tax year.

### P9+ Other states with income tax

One state per step, Georgia's pattern repeated. Local taxes and paid-leave premiums much later, if ever.

Order chosen 2026-12-21: Georgia's neighbours with income tax first, North Carolina, South Carolina and Alabama (built 2026-12-21; rules in `payroll.md`, **States with income tax (P9)**) (Alabama's city occupational taxes stay typed). After those, the user's choice.

## Data model sketch

```
Employee            Id, Name, Address, ProtectedSsn, SsnLast4, BirthDate, HireDate, EndDate,
                    WorkState, PayType, OvertimeExempt, PayScheduleId, WorkerId?, ClassId?,
                    ElectronicW2Consent (date), TipOccupationCode?, IsActive
EmployeeRate        EmployeeId, EffectiveFrom, Rate (hourly or per period), Kind
FederalW4           EmployeeId, ReceivedOn, Version (2020+ / pre-2020), FilingStatus, Step2Box,
                    Step3Credits, Step4aOtherIncome, Step4bDeductions, Step4cExtra, Allowances, Exempt
GeorgiaG4           EmployeeId, ReceivedOn, FilingStatus (incl. married one/both working),
                    DependentAllowances, AdditionalAllowances, Extra, Exempt
EmployeeBankAccount EmployeeId, Routing, ProtectedAccount, Last4, Kind, SplitKind, SplitValue, PrenoteSentOn
PaySchedule         Id, Name, Frequency, NextPeriodEnd, NextPayDate
PayrollItem         Id, Name, Kind (earning/employee tax/deduction/employer tax/employer contribution),
                    Taxability flags, ExpenseAccountId?, LiabilityAccountId?, Agency?
PayRun              Id, PayScheduleId, PeriodStart, PeriodEnd, PayDate, Status (Draft/Approved), ApprovedBy
Paycheck            Id, Number, EmployeeId, PayRunId?, PeriodStart, PeriodEnd, PayDate, Status,
                    Gross, Net, PaidBy (check/direct deposit/outside), CheckNumber, JournalEntryId?,
                    IsHistory (carries figures, posts nothing), TableVersion,
                    TaxableWages (federal income, SS, Medicare, FUTA, GA income, GA SUTA),
                    Lines[] (ItemId, Hours?, Rate?, Amount, Calculated, Overridden),
                    Steps (the worksheet lines, JSON, for "Show the math")
PayrollLiabilityPayment  Id, Agency, PeriodStart, PeriodEnd, Date, Amount, AccountId, JournalEntryId
PayrollFiling       Year, Quarter?, Form (941/940/G7/DOL4/W2), FiledOn, FiledBy, Note
PayrollSettings     PayrollStartDate, FederalDepositSchedule, GeorgiaFilingFrequency, SutaRate by year, GeorgiaWithholdingId,
                    GeorgiaDolAccount, Workweek start, Accounts
```

Also: `PayrollTable` (Jurisdiction, EffectiveFrom, EffectiveTo, Source (shipped/imported/typed), AddedBy, Content JSON, CheckedAt, CheckResult) for tables added by users; shipped tables stay embedded files.

Rules from `CLAUDE.md` that apply: post only through `PostingEngine`; void, never delete; an audit record in the same save (with no SSN or bank number in it); numbered paychecks inside a turn; `Protected…` columns in `DataExporter.Excluded`; `CompanyTime` for "today" and pay dates; `Paycheck` and `Employee` in `Versioned`; new document source in the books check, `AccrualDocuments`, `ReportCatalog.DocumentType`, `Links.ForAuditEntity`; access rules and tests; the import reader as a fuzz target; a new user guide chapter (`docs/user-guide/35-payroll.md`) and `docs/dev/payroll.md`.

## Review

Read by a second reviewer on 2026-12-17 as an outside check. Its changes are in: taxable wages and mid-year starts moved into P1, an independent check in place of our own hand-worked cases (the reviewer suggested the IRS's withholding spreadsheet, but the IRS has marked it obsolete, so the official wage-bracket tables are used instead, which turned out to match the formula exactly at the middle of each band), the December routine and parallel run moved into P2, late Georgia tables allowed with a warning, the "not supported" list, P4 split into quarterly and year-end, and the deposit, supplemental, overtime, W-4/G-4, void and W-2 details. Its Georgia points (supplemental method, pay frequency, HB 463's overtime and tip treatment) are to be checked in the 2027 guide when building.

## Decisions (the user, 2026-12-17)

1. **B** — the first step is records and the federal + Georgia calculation together (P1 + P2), not records first.
2. **A and B** — OpenBook fills forms and makes the W-2 file, the business files them for now; aim for IRS e-filing later (P8).
3. **B** — Georgia, plus the states with no income tax on wages (P7).
4. **A and B** — tables ship with releases (a December release every year), and users can also import or type tables, checked against the official tables before use.
5. **B** — accountants and admins see payroll; standard and view-only users don't.
6. **A** — both Desktop and Server, off until turned on in Settings.
7. **A** — the first year of calculated paychecks is labeled a preview until compared with a parallel run.
8. Find already-verified test payrolls: done, see **Verified test data**. The official IRS and Georgia tables are the verified answers; a made-up test company is built from them; a real provider's register is welcome but not needed.

## Still open (smaller, decide when building)

- Washington's paid-leave and WA Cares premiums: included in P7 (2026-12-20).
- P8: whether the project's owner wants to be the project's IRS-registered software developer when e-filing comes up.
- Georgia's 2027 rate and guide: wait for DOR (expected early 2027), using 2026 with a warning until then.
