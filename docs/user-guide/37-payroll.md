# Payroll

Payroll keeps your employees in OpenBook and works out each paycheck: federal income tax, Social Security, Medicare, federal unemployment (FUTA), and Georgia income tax and unemployment. Each paycheck you approve is posted to your books. OpenBook calculates and records; **you** pay your employees, deposit the taxes and file the returns.

> **Payroll is a preview.** Check every calculated paycheck against your current payroll service, or against a pay register you trust, before you pay anyone from it. The quarterly and year-end forms (941, 940, G-7, DOL-4, W-2) and direct deposit come in later steps.

## What it does and doesn't do

- It calculates federal withholding by the IRS's own method (Publication 15-T, the worksheet for payroll software), Social Security and Medicare with their yearly limits, the Additional Medicare tax over $200,000, FUTA on the first $7,000, and Georgia's withholding and unemployment.
- It shows the math behind every amount, line by line, on each paycheck.
- It posts each approved paycheck: wages and your payroll taxes as expenses, each tax you owe as a liability, and the net pay out of the bank account you choose.
- It doesn't pay anyone, move money, deposit taxes or file anything. You pay your employees, deposit the taxes (EFTPS for the IRS, the Georgia Tax Center for Georgia) and file the 941, 940, G-7 and DOL-4 yourself.
- It calculates Georgia only. For an employee who works in another state, type that state's amounts on each paycheck.
- Not handled yet: deductions and benefits (401(k), health premiums, garnishments), tips, nonresident aliens, employees who live in one state and work in another, and corrections to a quarter you've already filed.

## Turning it on

Payroll is off until you turn it on. Open **Payroll** (accountant or admin): the page says what payroll does and doesn't do, with **Turn on payroll**. **Payroll** then appears in the menu after **Banking**.

Only accountants and admins see payroll, because it shows what each person is paid and their Social Security number. Standard and view-only users don't see it at all. In a permission set it's the **Payroll** area.

To turn it off again, use **Payroll → Payroll settings → Turn off payroll**. Employees and paychecks stay as they are.

## Employees

**Payroll → New employee** (or **Employees → New employee**):

- **Name, Social Security number, date of birth, hire date and home address.** The Social Security number is kept encrypted and shown only as its last four digits. It's needed for the W-2. To change it, type the new one; leave the box blank to keep the one on file.
- **Last day**: set it when someone leaves. They're left off new paychecks but keep their history.
- **Paid by**: the hour, or a salary. **Rate** is dollars an hour, or a salary's dollars a year. A salary is split evenly over the year's paychecks.
- **Paid**: weekly, every two weeks, twice a month or monthly. Georgia generally expects employees to be paid at least twice a month.
- **Usual hours a pay period** (hourly only) are filled in on each new paycheck, and on a pay run for someone not linked to Time.
- **Hours from Time**: link the employee to their person in **Time**, and a pay run takes their hours from their approved time sheets (see **Pay runs**).
- **Email**: where their pay stubs go when you email them.
- **Works in (state)**: two letters. Georgia (GA) is calculated.
- **Exempt from overtime**: most salaried managers and professionals are. Anyone who isn't gets half again their regular rate for hours over 40 in a workweek. For salaried staff who aren't exempt, OpenBook takes the salary to pay for 40 hours a week.

### Form W-4

Type the employee's federal Form W-4 as they filled it in:

- **Which form**: 2020 or later, or 2019 or earlier (the old form with allowances).
- **Filing status**: on an old W-4, "married" is married filing jointly, and "married, but withhold at the higher single rate" is single. An old W-4 has no head of household.
- **Step 2(c)** ticked, **Step 3** (dependents and other credits, a year), **Step 4(a)** other income, **Step 4(b)** deductions, and **Step 4(c)** extra withholding each paycheck. On an old W-4, the additional amount on line 6 goes in the Step 4(c) box, and its allowances in **Allowances**.
- **Claims exemption**: no federal income tax is withheld, but Social Security and Medicare still are. Exemption ends each February 15 unless the employee gives you a new W-4.

With no W-4 on file (untick **A W-4 is on file**), federal tax is withheld as single with no adjustments, as the IRS requires.

### Form G-4

Type the employee's Georgia Form G-4: the **filing status** (keeping married filing jointly with one income apart from both spouses working), **dependent allowances** (line 4), **additional allowances** (line 5), any extra withholding, and whether they claim exemption. Send the Department of Revenue a copy of a G-4 that claims more than 14 allowances or exemption.

With no G-4 on file, Georgia tax is withheld as single with no allowances.

## Paychecks

**Payroll → New paycheck**, then choose the employee. Fill in the **pay period**, the **pay date** (the day they're paid: it decides the tax year), and:

- **Regular hours** (hourly) or **Salary this paycheck** (salaried: the usual share is filled in; change it for a first or last paycheck);
- **Overtime hours**, for anyone not exempt from overtime;
- any **Bonus** or **Commission**.

**Work it out** makes a **draft**: nothing is posted yet. The paycheck's page shows the earnings, each tax taken out and the net pay, then your own payroll taxes (the employer's share of Social Security and Medicare, FUTA and Georgia unemployment), which don't come out of the paycheck.

### How the amounts are worked out

- **Federal income tax** follows the worksheet in IRS Publication 15-T for payroll software. The tables for each year come with OpenBook.
- **Bonuses and commissions** are supplemental wages. Once income tax has been withheld from the employee's regular pay this year, they're taxed at the IRS's flat 22% (37% on supplemental wages over $1 million in a year). Before that, they're added to the paycheck's regular pay.
- **Overtime** is half again the regular rate. On a weekly paycheck, a bonus or commission earned that week raises the regular rate, as the Fair Labor Standards Act requires. On a paycheck covering more than one week, OpenBook warns you to work out each week's overtime and type it in if it differs.
- **Social Security** (6.2%) stops at the year's wage base ($184,500 in 2026, $192,300 in 2027), and **Medicare** (1.45%) has no limit. The employer pays the same again. **Additional Medicare** (0.9%) is withheld on wages over $200,000 in the year, with no employer share.
- **FUTA** is 0.6% of each employee's first $7,000 in the year.
- **Georgia income tax** uses the Department of Revenue's percentage method: the year's pay less the standard deduction for the G-4's filing status and $5,000 for each allowance, at the year's rate (4.99% for 2026). Bonuses are taxed at the rate.
- **Georgia unemployment** is your rate on each employee's first $9,500 in the year, plus the 0.06% administrative assessment on its own line. Type your rate from the Department of Labor's yearly DOL-626 notice in **Payroll settings** (new employers start at 2.64%).

The limits count every other approved paycheck dated in the same year, including those from before OpenBook (below).

**Show the math** on the paycheck's page lists every line of each worksheet, so you can check any amount against the publication.

### Typing over an amount

Under **Change and work it out again**, type any tax over OpenBook's amount. The calculated amount is kept beside it, the paycheck says "Typed over …", and the list of paychecks marks it. A typed amount stays typed when the paycheck is worked out again; clear the box to go back to OpenBook's. Change the hours or pay there too.

### Approving

**Approve and post** asks for the bank account the pay comes out of and, if you wrote a check, its number. The paycheck gets the next paycheck number and posts one journal entry:

| Account | | What |
| --- | --- | --- |
| Salaries and Wages | debit | Gross pay |
| Payroll Taxes | debit | Your share of Social Security and Medicare, FUTA and Georgia unemployment |
| Federal Withholding Payable | credit | Federal income tax withheld |
| FICA Payable | credit | Social Security and Medicare, the employee's and yours |
| Federal Unemployment Payable | credit | FUTA |
| Georgia Withholding Payable | credit | Georgia income tax withheld |
| Georgia Unemployment Payable | credit | Georgia unemployment and the assessment |
| Your bank account | credit | Net pay |

OpenBook makes these accounts the first time you approve a paycheck, or uses yours if you already have accounts with these names (or "Wages", "Payroll Expenses", "Employer Payroll Taxes" for the expenses). You can rename them on the chart of accounts afterwards.

When you deposit a tax, record it from your bank to its payable account (**Banking → Write a check or expense**), so the payable account shows what's still owed.

**Discard draft** throws away a draft you don't want.

### Voiding

Void a paycheck only if it wasn't cashed and its quarter hasn't been filed: its entry is reversed on the same date. If its taxes were already deposited, they count toward your next deposit. A cashed paycheck that was wrong is put right on the employee's next paycheck instead.

## Pay runs

A pay run pays everyone on one pay schedule for one pay period at once. **Payroll → Run payroll**:

1. Choose the **pay schedule** (weekly, every two weeks, twice a month or monthly) if you have more than one. OpenBook fills in the next pay period after your last run of that schedule, paid on its last day; change the dates if you need to.
2. **Work out the paychecks.** Everyone paid on that schedule who worked in the period gets a draft paycheck:
   - **Salaried**: the period's share of the salary. Someone hired or leaving during the period gets the share for the weekdays (Monday to Friday) they were employed, out of the period's weekdays.
   - **Hourly, linked to Time**: the hours on their **approved** time sheets in the period. A week that's waiting for approval, was returned or wasn't handed in isn't counted, and the run lists it so you can approve it and **Work it out again**.
   - **Hourly, not linked to Time**: their usual hours.
   - Someone with a paycheck for that period already (made on its own or on another run) isn't added, and the run says so.
3. Check the review screen: each employee's hours, gross pay, taxes and net pay, and the run's totals. **Change** opens a paycheck to change its hours or add a bonus or commission; it comes back to the run when you **Work it out again**. **Take off** removes someone from this run.
4. **Approve all** with the bank account the pay comes out of. Every paycheck on the run gets its number and posts its entry, in one go.

**Discard run** throws the run away with its draft paychecks.

### Overtime

Overtime is the hours over 40 in each **workweek**, not in the pay period: 45 hours one week and 35 the next is 5 hours of overtime, even though the two weeks add up to 80. A workweek is seven days in a row starting on the same day each week. Choose the day in **Payroll settings → Workweek for overtime** (Monday until you change it; time sheets run Monday to Sunday).

When a workweek starts in one pay period and ends in the next (twice-a-month and monthly pay), the days paid on the earlier period count first: if someone worked 40 hours Monday to Friday on the first half of the month and 5 more on Saturday the 16th, those 5 are overtime on the second half.

Employees exempt from overtime get no overtime hours, whatever their time sheets say.

### Time sheets a pay run paid

Once a run is approved, the time sheets its hours came from are locked, like time that's been billed: they can't be returned, so their time can't change. To change them, void the paycheck first. If a time sheet is returned or approved after the run was worked out, **Approve all** stops and asks you to **Work it out again**, so nobody's paid for hours that changed.

Hours you change by hand on a paycheck replace the time sheets' hours, and those time sheets aren't locked by it.

## Checks and pay stubs

An approved pay run has **Print paychecks**: one check a page on standard voucher check stock (check on top), with the pay stub on both stubs. Paychecks without a check number are numbered from the **First check number**, which starts after the highest check number on the bank account (paychecks' numbers count too). Printing again keeps the numbers. A single paycheck has **Print check** on its own page.

A **pay stub** shows the paycheck's earnings (hours, rate and amount), each tax withheld, and the net pay, each beside the **year to date**: every approved paycheck of the employee paid that calendar year up to and including this one, those from before OpenBook too. Voided paychecks don't count.

- **Print pay stubs** on an approved run gives every employee's stub, one a page. A paycheck's own page has **Pay stub (PDF)**.
- **Email pay stubs** on an approved run emails each employee who has an email address their own stub, attached. Those without one are listed so you can print theirs. Nothing is emailed until you press it, and a stub emailed in the last hour isn't sent again. A paycheck's own page has **Email pay stub**, where you can change the message before it goes.
- The message's wording is **Settings → Email messages → Pay stub**. Pay stubs are only ever attached: never a link.

## Starting partway through the year

Most businesses start payroll in OpenBook partway through a year. The yearly limits (Social Security, FUTA, Georgia unemployment, the $200,000 Additional Medicare threshold) need what each employee was paid earlier in the year, so enter each paycheck from before OpenBook:

1. **New paycheck**, choose the employee, and fill in the period, pay date and pay as usual.
2. Open **A paycheck from before OpenBook**, tick **This paycheck was already paid before you started payroll in OpenBook**, and type each tax it withheld, as your old payroll service shows it. A tax you leave blank counts as none withheld.
3. **Work it out**, check it, then **Keep it**.

These paychecks count toward the year's totals and limits but post nothing, because those wages are already in your books. Starting at the beginning of a quarter keeps the quarterly forms simplest.

## The year so far

**Payroll** shows each employee's paychecks, gross pay, taxes withheld and net pay for the year, with totals, and any pay runs and drafts waiting to be approved. **Paychecks** lists every paycheck, and **Pay runs** every run.

## Tax tables

Each OpenBook version comes with the tax tables it knows: federal from IRS Publication 15-T for each year (2026 and 2027 in this version), and Georgia from the Department of Revenue's Employer's Tax Guide (2026). **Payroll settings** lists them with their sources.

- A paycheck dated in a year without federal tables can't be calculated: update OpenBook first. A paycheck from before OpenBook in such a year is kept with the amounts you type.
- When a year's Georgia tables aren't in your version yet, the previous year's are used and each paycheck says so. Check the Department of Revenue's guide, and type over the Georgia amount if it changed.
- A change Georgia makes back to the start of the year applies to paychecks from the day you update. Past paychecks are never worked out again.

New tables come in a December release each year, before the first paychecks of January.
