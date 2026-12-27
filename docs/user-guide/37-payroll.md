# Payroll

Payroll keeps your employees in OpenBook and works out each paycheck: federal income tax, Social Security, Medicare, federal unemployment (FUTA), Georgia income tax and unemployment, North Carolina, South Carolina, Alabama, Illinois, Virginia and Arizona income tax and unemployment, and the unemployment tax of the nine states with no income tax on wages (with Washington's paid leave and WA Cares premiums). Each paycheck you approve is posted to your books. OpenBook calculates and records; **you** pay your employees, deposit the taxes and file the returns.

> **Payroll is a preview until you've compared it.** Bring in the last few paydays from your current payroll service, look at each paycheck beside OpenBook's own calculation, and pay people from OpenBook once you accept every difference: see [Moving from another payroll service](#moving-from-another-payroll-service). OpenBook fills the quarterly returns (941 with Schedule B, Georgia G-7 and DOL-4) and the year-end forms (W-2s, the W-2 file, 940 and Georgia G-1003), and makes the direct deposit file you upload to your bank.

## What it does and doesn't do

- It calculates federal withholding by the IRS's own method (Publication 15-T, the worksheet for payroll software), Social Security and Medicare with their yearly limits, the Additional Medicare tax over $200,000, FUTA on the first $7,000, and Georgia's withholding and unemployment.
- It shows the math behind every amount, line by line, on each paycheck.
- It posts each approved paycheck: wages and your payroll taxes as expenses, each tax you owe as a liability, and the net pay out of the bank account you choose.
- It shows what you owe each agency and when it's due, and fills the quarterly returns: Form 941 (the IRS's own form, filled in), Schedule B, and the Georgia G-7 and DOL-4 figures.
- At year end it fills the employees' W-2s and Form 940 on the IRS's own forms, writes the W-2 file for the Social Security Administration and the Georgia Tax Center, and the G-1003.
- For direct deposit it makes the payday's bank file (NACHA) for you to upload to your bank. It doesn't send the file or move the money itself.
- It doesn't pay anyone, move money, deposit taxes or file anything. You pay your employees, deposit the taxes (EFTPS for the IRS, the Georgia Tax Center and the Department of Labor's Employer Portal for Georgia) and file the 941, 940, G-7, DOL-4, W-2s and G-1003 yourself.
- It keeps sick leave and vacation balances, and pays the days off you record (see [Time off](#time-off)).
- It takes out deductions (401(k) and 403(b), Roth, cafeteria plan health premiums, HSA, garnishments and others), adds your own contributions, and handles cash and card tips, each taxed the way the IRS and Georgia treat it.
- It calculates Georgia, North Carolina (see [North Carolina](#north-carolina)), South Carolina (see [South Carolina](#south-carolina)), Alabama (see [Alabama](#alabama)), Illinois, Virginia and Arizona (see [Illinois](#illinois), [Virginia](#virginia) and [Arizona](#arizona)), and the nine states with no income tax on wages: Alaska, Florida, Nevada, New Hampshire, South Dakota, Tennessee, Texas, Washington and Wyoming (see [States with no income tax](#states-with-no-income-tax)). For an employee who works in another state, type that state's amounts on each paycheck.
- Not handled yet: dependent care and other cafeteria plan benefits besides health premiums and HSA, the legal limits on garnishments, nonresident aliens, employees who live in one state and work in another, and corrections to a quarter you've already filed.

## Turning it on

Payroll is off until you turn it on. Open **Payroll** (accountant or admin): the page says in three short points what payroll works out, what you still do yourself and which states it calculates, with **Turn on payroll**. **Payroll** is in the menu even while it's off (its menu offers **Set up payroll**), and setup's **I pay employees** turns it on for you.

Only accountants and admins see payroll, because it shows what each person is paid and their Social Security number. Standard and view-only users can't open any payroll page. In a permission set it's the **Payroll** area, which works at the **Accountant** level.

**What everyone else sees in the books:** each approved paycheck is an entry in your books, and people without payroll access don't see it. The journal leaves payroll's entries out and says so. Account registers, the general ledger and the other reports have one line for each pay day and account, such as **Payroll, 4 paychecks**, so every balance and total is right for everybody. A bank account's register and its reconciliation keep each paycheck apart, because the bank statement does: the check number and the amount, without a name. A report sent on a schedule shows what the person who set it up may see.

Three things to know:

- With one paycheck on a pay day, its line is that person's pay, without the name. With one employee, wages on the profit and loss are that person's pay.
- Whoever reconciles the bank account sees each net amount. To keep those apart too, pay people from a bank account of its own, or by direct deposit, which the bank shows as one amount.
- A backup and the full data export hold everything. Only admins can make them.

To turn it off again, use **Payroll → Payroll settings → Turn off payroll**. Employees and paychecks stay as they are, and their pages still open. The forms and files (941, 940, W-2s, DOL-4, G-1003, the bank's direct deposit files and the e-file data) stop until you turn payroll on again.

## Employees

**Payroll → New employee** (or **Employees → New employee**). A new employee is entered in three short steps, **The person**, **Their pay** and **Tax forms**, with **Next** and **Back** between them and **Save** on the last; **Next** says first if a box on that step still needs filling in. Opening an employee you already have shows everything on one page.

- **Name, Social Security number, date of birth, hire date and home address.** The Social Security number is kept encrypted and shown only as its last four digits. It's needed for the W-2. To change it, type the new one; leave the box blank to keep the one on file.
- **Last day**: set it when someone leaves. They're left off new paychecks but keep their history.
- **Paid by**: the hour, or a salary. **Rate** is dollars an hour, or a salary's dollars a year. A salary is split evenly over the year's paychecks.
- **Paid**: weekly, every two weeks, twice a month or monthly. Georgia generally expects employees to be paid at least twice a month.
- **Usual hours a pay period** (hourly only) are filled in on each new paycheck, and on a pay run for someone not linked to Time.
- **Hours from Time**: link the employee to their person in **Time**, and a pay run takes their hours from their approved time sheets (see **Pay runs**).
- **Email**: where their pay stubs go when you email them.
- **Works in (state)**: pick the state from the list. The states OpenBook calculates come first (Georgia, North Carolina, South Carolina, Alabama, Illinois, Virginia, Arizona and the states with no income tax: Alaska, Florida, Nevada, New Hampshire, South Dakota, Tennessee, Texas, Washington and Wyoming); for the others you type the state's amounts on each paycheck. Only the chosen state's form shows below it (Georgia's G-4, the state withholding certificate's boxes, or Washington's WA Cares box).
- **Job title**: Washington's and Alaska's quarterly wage reports ask for it.
- **WA Cares exemption approved** (Washington only): tick it when the employee gives you the Employment Security Department's letter approving their WA Cares exemption, and keep the letter. No WA Cares premium is withheld from them.
- **No overtime for hours over 8 in a day** (Alaska and Nevada only): see [Overtime](#overtime).
- **Exempt from overtime**: most salaried managers and professionals are. Anyone who isn't gets half again their regular rate for hours over 40 in a workweek. For salaried staff who aren't exempt, OpenBook takes the salary to pay for 40 hours a week.

### Changes of pay

For a raise, use **Changes of pay** on the employee's page: type the **New rate starts on** day and the new rate, then **Change the pay**. Paychecks for pay periods ending on or after that day use the new rate; earlier periods keep the old one, even when you make their paychecks later. A change that starts inside a pay period isn't split: the paycheck uses the new rate for the whole period and says so, so type the amounts if part of it should be at the old rate. **Take back the latest change** removes the most recent one. Changing **Rate** in the form above corrects the rate itself, for every paycheck from now on. Switching between hourly and salary clears the changes of pay.

### Form W-4

Type the employee's federal Form W-4 as they filled it in:

- **Which form**: 2020 or later, or 2019 or earlier (the old form with allowances).
- **Filing status**: on an old W-4, "married" is married filing jointly, and "married, but withhold at the higher single rate" is single. An old W-4 has no head of household.
- **Step 2(c)** ticked, **Step 3** (dependents and other credits, a year), **Step 4(a)** other income, **Step 4(b)** deductions, and **Step 4(c)** extra withholding each paycheck. On an old W-4, the additional amount on line 6 goes in the Step 4(c) box, and its allowances in **Allowances**.
- **Claims exemption**: no federal income tax is withheld, but Social Security and Medicare still are. Exemption ends each February 15 unless the employee gives you a new W-4. OpenBook goes by the day you received the W-4: on paychecks from the February 16 after that year, tax is withheld as single with no adjustments, and the paycheck says so. When someone gives you next year's W-4 early, type January 1 of that year as its date.

With no W-4 on file (untick **A W-4 is on file**), federal tax is withheld as single with no adjustments, as the IRS requires.

### Form G-4

Type the employee's Georgia Form G-4: the **filing status** (keeping married filing jointly with one income apart from both spouses working), **dependent allowances** (line 4), **additional allowances** (line 5), any extra withholding, and whether they claim exemption. Send the Department of Revenue a copy of a G-4 that claims more than 14 allowances or exemption.

With no G-4 on file, Georgia tax is withheld as single with no allowances.

## North Carolina

For an employee who works in North Carolina, OpenBook withholds North Carolina income tax and works out North Carolina unemployment, in place of Georgia's.

### Form NC-4

Type the employee's North Carolina Form NC-4 in **State withholding certificate** on the employee's page: the **filing status** (single or married filing separately, married filing jointly or surviving spouse, or head of household), the **allowances** (line 1), any extra withholding each paycheck (line 2), and whether they claim exemption. Tick **The state certificate is on file**. With no NC-4 on file, North Carolina tax is withheld as single with no allowances. North Carolina asks for a copy of an NC-4 that claims more than 10 allowances or exemption; each paycheck reminds you.

### How the withholding is worked out

OpenBook uses the annualized method in the Department of Revenue's Form NC-30: the paycheck's wages times the paychecks in a year, less the standard deduction ($12,750, or $19,125 for head of household) and $2,500 for each allowance, times the withholding rate, divided back by the paychecks in a year and rounded to the whole dollar, plus any extra the NC-4 asks for. The rate is North Carolina's income tax rate plus 0.1%: 4.09% for 2026 and 3.59% for 2027. A bonus or commission is added to the paycheck's regular pay; on its own paycheck, once tax has been withheld from the employee's regular pay this year, it's taxed at that rate alone. The wages are the same as for federal income tax, so 401(k), 403(b) and cafeteria plan deductions lower them. **Show the math** on each paycheck lists the lines.

### Unemployment

North Carolina's unemployment is worked out like the [states with no income tax](#states-with-no-income-tax): on each employee's wages up to the year's wage base ($34,200 in 2026, $35,600 in 2027), at the rate on the Division of Employment Security's rate notice, which you type in **Payroll settings → Other states**. Until you do, the beginning employer rate of 1% is used. When the state adds its 20% surtax, it's part of the rate on your notice.

### Settings, payments and returns

In **Payroll settings → Other states → North Carolina**, choose how often your North Carolina withholding is paid, as the Department of Revenue told you (quarterly under $250 a month on average, monthly from $250, semiweekly from $2,000), and type your nine-digit withholding account number and your unemployment account number.

- **Accounts**: North Carolina income tax withheld goes to **North Carolina Withholding Payable**, and its unemployment to **North Carolina Unemployment Payable**, each made the first time a paycheck needs it.
- **Paying**: on **Pay liabilities**, a monthly payer's withholding is due by the 15th of the next month (December's by January 31), a semiweekly payer's by the next Wednesday for paydays from Wednesday to Friday and by the next Friday for Saturday to Tuesday, and a quarterly payer's by the last day of the month after the quarter. Unemployment is due with its quarterly report, the last day of the month after the quarter. Dates on a weekend move to the next weekday.
- **The quarter**: the quarter's page shows the withholding and what was paid for each month (and each payday for a semiweekly payer), for the NC-5 or NC-5Q, and the unemployment report's figures. A monthly payer files an NC-5 with each month's payment: mark the quarter filed after the third.
- **The year**: the year's page shows each employee's North Carolina wages and tax (W-2 boxes 15 to 17, with your withholding account number), the NC-3's figures (the year's withholding by month, the W-2s' total and what you've paid), and **North Carolina W-2 file (W2REPORT.txt)**: the W-2 file in the layout the Department of Revenue's eNC3 takes, with only the employees who have North Carolina wages. File the NC-3 and upload the file in eNC3 by January 31; both have to be filed electronically. The file holds full Social Security numbers, and each download is recorded in the audit log.
- **New hires**: report each new or rehired North Carolina employee to the North Carolina New Hire Directory within 20 days.

## South Carolina

For an employee who works in South Carolina, OpenBook withholds South Carolina income tax and works out South Carolina unemployment, in place of Georgia's.

### Form SC W-4

Type the employee's Form SC W-4 in **State withholding certificate** on the employee's page: the **allowances** (line 5), any extra withholding each paycheck (line 6), and whether they claim exemption (line 7). The filing status box is for North Carolina only; South Carolina's withholding doesn't depend on it. With no SC W-4 on file, South Carolina tax is withheld with no allowances. An exemption lasts until December 31: ask for a new SC W-4 each year.

### How the withholding is worked out

OpenBook uses the formula in the Department of Revenue's Form WH-1603F: the paycheck's wages times the paychecks in a year, less an amount for each allowance ($5,000 in 2026, $2,250 in 2027) and, for an employee who claims at least one allowance, a standard deduction of 10% of those yearly wages up to $7,500 in 2026 or $3,750 in 2027. The tax on what's left is worked out on the year's brackets (2026: nothing on the first $3,640, 3% to $18,230 and 6% above; 2027: 1.99% to $19,000 and 5.21% above), divided back by the paychecks in a year, plus any extra the SC W-4 asks for. A bonus or commission is added to the paycheck's regular pay. The wages are the same as for federal income tax. **Show the math** on each paycheck lists the lines.

### Unemployment

South Carolina's unemployment is worked out on each employee's first $14,000 of wages a year, at the rate on the Department of Employment and Workforce's rate notice, which you type in **Payroll settings → Other states**. Until you do, the new employer rate of 1% is used. The 0.06% Departmental Administrative Contingency Assessment is worked out on the same wages and shown on its own line.

### Settings, payments and returns

In **Payroll settings → Other states → South Carolina**, type your withholding file number and your unemployment account number. For a business based in South Carolina, its withholding is paid when your federal deposits are due, so it follows the federal deposit schedule in **Payroll settings** and there's nothing to choose. When the address in **Company details** is in another state, choose how it's paid: by the 15th of the next month, or with the quarter's return when it's under $500 a quarter.

- **Accounts**: South Carolina income tax withheld goes to **South Carolina Withholding Payable**, and its unemployment and assessment to **South Carolina Unemployment Payable**.
- **Paying**: on **Pay liabilities**, the withholding is due on the same days as your federal deposits (by the 15th of the next month for a monthly depositor, the Wednesday or Friday after payday for a semiweekly one, with the return for a quarterly one); a business based in another state pays by the 15th of the next month or with the return. Unemployment is due with its quarterly wage report, the last day of the month after the quarter, or the next business day.
- **The quarter**: the quarter's page shows the withholding and what was paid each month for the WH-1605, filed in MyDORWAY for the first three quarters. The fourth quarter has no WH-1605: the WH-1606 takes its place. The unemployment wage report is filed in the Department of Employment and Workforce's SUITS; it also asks for each employee's hours and occupation code, which OpenBook doesn't keep.
- **The year**: the year's page shows each employee's South Carolina wages and tax on the W-2s, the WH-1606's figures, and **South Carolina W-2 file (W2Report_YY.txt)** for MyDORWAY, with only the employees who have South Carolina wages. File the WH-1606 and the W-2s by January 31. The file holds full Social Security numbers, and each download is recorded in the audit log.
- **New hires**: report each new or rehired South Carolina employee to the South Carolina New Hire Reporting Program within 20 days.

## Alabama

For an employee who works in Alabama, OpenBook withholds Alabama income tax and works out Alabama unemployment, in place of Georgia's. Alabama's city and county occupational taxes aren't worked out.

### Form A-4

Type the employee's Form A-4 in **State withholding certificate** on the employee's page: the **filing status** (0 for no personal exemption, S single, MS married filing separately, M married filing jointly, H head of family), the number of **dependents** (line 4, in the allowances box), any extra withholding each paycheck (line 5), and whether they claim exemption. Alabama doesn't accept a federal W-4 in its place: with no A-4 on file, Alabama tax is withheld at zero exemptions.

### How the withholding is worked out

OpenBook uses the formula in the Department of Revenue's Withholding Tax Tables and Instructions: the paycheck's wages times the paychecks in a year, less

- the standard deduction for the filing status, which gets smaller as the yearly wages grow ($3,000 for 0 and S, $4,250 for MS, $8,500 for M and $5,200 for H, down to $2,500, or $5,000 for M);
- the paycheck's own federal income tax, times the paychecks in a year;
- the personal exemption ($1,500 for S and MS, $3,000 for M and H, none for 0);
- $1,000 for each dependent ($500 with yearly wages over $50,000, $300 over $100,000).

What's left is taxed at 2% on the first $500, 4% on the next $2,500 and 5% above (for M: the first $1,000, the next $5,000 and above $6,000), divided back by the paychecks in a year, plus any extra the A-4 asks for. A bonus or commission is added to the paycheck's regular pay; on its own paycheck, once tax has been withheld from the employee's regular pay this year, it's taxed at a flat 5%. **Show the math** on each paycheck lists the lines.

### Unemployment

Alabama's unemployment is worked out on each employee's first $8,000 of wages a year (cafeteria plan premiums and HSA included), at the rate on the Department of Workforce's notice, which you type in **Payroll settings → Other states**. Until you do, the new account rate of 2.7% is used; it includes the 0.06% Employment Security Enhancement Assessment.

### Settings, payments and returns

In **Payroll settings → Other states → Alabama**, choose how your Alabama withholding is paid (monthly when more than $1,000 is withheld in the first or second month of a quarter, otherwise quarterly), and type your withholding account number (R and nine digits, or the older number of up to six digits) and your unemployment account number.

- **Accounts**: Alabama income tax withheld goes to **Alabama Withholding Payable**, and its unemployment to **Alabama Unemployment Payable**.
- **Paying**: on **Pay liabilities**, a monthly payer's withholding for the first two months of a quarter is due by the 15th of the next month with Form A-6; the third month's, and a quarterly payer's, with the A-1 by the last day of the month after the quarter. Payments of $750 or more are made electronically in My Alabama Taxes. Unemployment is due with its Contribution and Wage Report, filed in the Department of Workforce's eGov by the last day of the month after the quarter.
- **The quarter**: the quarter's page shows the withholding and what was paid each month for the A-1, filed every quarter, even with nothing withheld.
- **The year**: the year's page shows each employee's Alabama wages and tax on the W-2s, the A-3's figures, and **Alabama W-2 file (W2Report.txt)** in the Department's Form 10 layout, with only the employees who have Alabama wages. Upload it with the A-3 in My Alabama Taxes by January 31. The file holds full Social Security numbers, and each download is recorded in the audit log.
- **New hires**: report each new or rehired Alabama employee to the Alabama New-Hire Program within 7 days.

## Illinois

For an employee who works in Illinois, OpenBook withholds Illinois income tax and works out Illinois unemployment, in place of Georgia's.

- **Form IL-W-4**: in **State withholding certificate** on the employee's page, type the **allowances** from line 1, the **allowances for age or blindness** from line 2, any extra withholding from line 3, and whether they claim exemption. With no IL-W-4 on file, tax is withheld with no allowances.
- **How it's worked out**: 4.95% of the paycheck's wages, less a share of the year's allowances: $2,925 in 2026 and $3,025 in 2027 for each on line 1, and $1,000 for each on line 2 (Booklet IL-700-T's formula). The wages are the same as for federal income tax.
- **Unemployment**: on each employee's first $14,250 in 2026 and $14,592 in 2027, at the rate on the Department of Employment Security's notice, which you type in **Payroll settings → Other states**. Until you do, the new employer rate is used (3.35% in 2026, 3.75% in 2027).
- **Paying**: choose **Monthly** or **Semiweekly** in **Payroll settings → Other states**, as the Department of Revenue told you: semiweekly once you withheld more than $12,000 in the July to June before. A month's withholding is due by the 15th of the next month in MyTax Illinois.
- **The quarter and the year**: the quarter's page has the IL-941's figures, filed in MyTax Illinois by the last day of the month after the quarter. Illinois has no yearly return: the four IL-941s and the **Illinois W-2 file**, on the year's page, settle the year by January 31.
- **New hires**: report each one to the Illinois New Hire Directory within 20 days.

## Virginia

For an employee who works in Virginia, OpenBook withholds Virginia income tax and works out Virginia unemployment, in place of Georgia's.

- **Form VA-4**: in **State withholding certificate** on the employee's page, type the **personal and dependent exemptions** (line 1(a), in the allowances box), the **exemptions for age or blindness** (line 1(b)), any extra withholding, and whether they claim exemption. With no VA-4 on file, tax is withheld with no exemptions.
- **How it's worked out**: Virginia Tax's formula: the paycheck's wages times the paychecks in a year, less a standard deduction ($8,750 in 2026, $9,200 in 2027), $930 for each personal or dependent exemption and $800 for each for age or blindness. The tax on what's left is 2% to $3,000, 3% to $5,000, 5% to $17,000 and 5.75% above, divided back by the paychecks in a year. A bonus or commission on its own paycheck, once tax was withheld from regular pay this year, is taxed at 5.75%. Virginia's printed tables go by the top of each row, so they can differ from this by some cents.
- **Unemployment**: on each employee's first $8,000 a year, at the rate on the Virginia Employment Commission's notice, which you type in **Payroll settings → Other states**. Until you do, the new employer rate of 2.5% and the year's add-ons are used.
- **Paying**: choose **Quarterly** (under $100 a month on average), **Monthly** (to $1,000) or **Semiweekly** in **Payroll settings → Other states**. A month's withholding is due by the 25th of the next month with Form VA-5; a semiweekly payer pays with Form VA-15 and files the VA-16 for the quarter.
- **The year**: the VA-6's figures and the **Virginia W-2 file** are on the year's page, both due by January 31.
- **New hires**: report each one to the Virginia New Hire Reporting Center within 20 days.

## Arizona

For an employee who works in Arizona, OpenBook withholds Arizona income tax and works out Arizona unemployment, in place of Georgia's.

- **Form A-4**: Arizona has no allowances. The employee chooses a percent of their pay, from 0.5% to 3.5%: pick it in **Percent of pay chosen (Arizona A-4)** on the employee's page. Until they give you a form, 2.0% is withheld. Someone who chooses zero because they expect to owe no Arizona tax is marked **Claims exemption from state withholding**, and gives you a new form by February 15 each year.
- **How it's worked out**: that percent of the paycheck's wages (the same as for federal income tax), plus any extra the form asks for.
- **Unemployment**: on each employee's first $8,000 a year, at the rate on the Department of Economic Security's notice, which you type in **Payroll settings → Other states**. Until you do, the new employer rate of 2.0% is used.
- **Paying**: quarterly when your last four quarters averaged $1,500 or less withheld. Over that, Arizona's is due when your federal deposits are: choose the same schedule in **Payroll settings → Other states**. You pay and file in AZTaxes.gov.
- **The quarter and the year**: the quarter's page has the A1-QRT's figures, and the year's page the A1-R's and the **Arizona W-2 file**.
- **Sick time**: Arizona asks for paid sick time, shown on each pay stub. See [Time off](#time-off).
- **New hires**: report each one to the Arizona New Hire Reporting Center within 20 days.

## States with no income tax

In Alaska, Florida, Nevada, New Hampshire, South Dakota, Tennessee, Texas, Washington and Wyoming there's no state income tax to withhold, and the employee needs no state form like Georgia's G-4. Each state still has its own unemployment tax, which OpenBook works out on each paycheck:

- **The wage base**: each state taxes each employee's wages only up to a yearly amount (2026: Alaska $54,200, Florida $7,000, Nevada $43,700, South Dakota $15,000, Tennessee $7,000, Texas $9,000, Washington $78,200, Wyoming $33,800). Wages count as for Social Security: tips in, cafeteria plan premiums and HSA out, except that Nevada and Washington (and Alabama) count what an employee puts into a cafeteria plan as wages. Only paychecks worked out for the same state count toward its base.
- **Your rate**: each state sends you a rate notice. Type the rate in **Payroll settings → Other states**, with the year it's for. Typing a new year's rate leaves last year's reports at the rate their paychecks used (Tennessee's and New Hampshire's rate years start July 1, so there check each report's rate against your notice). Until you type one, the state's new employer rate is used where it has one for everyone (Alaska 1.0%, Florida 2.7%, Nevada 2.95%, South Dakota 1.2%, Tennessee 2.7%, Texas 2.7%), and each paycheck says so. Washington and Wyoming give a new employer its industry's rate, so their unemployment isn't worked out until you type yours.
- **Assessments**: Nevada adds its Career Enhancement Program (0.05%, none at the 5.4% rate) and South Dakota its investment fee (0.55% for a new employer), each worked out on the same wages and shown on its own line. Type your own in the assessment box, or 0 when you don't owe one. For Texas and Washington, put the whole rate from your notice (with its training assessment or funds) in the rate.
- **Alaska's employee share**: Alaska employees pay 0.5% of the same wages, withheld from their pay.
- **New Hampshire**: this version doesn't have New Hampshire's wage base yet, so its unemployment isn't worked out. Type it on each paycheck.

### Washington's paid leave and WA Cares

Washington employees also pay two premiums, on wages without tips:

- **Paid Family and Medical Leave**: 1.13% of wages in 2026 (1.2% in 2027), up to the Social Security wage base. The employee pays 71.43% of it in 2026 (70.7% in 2027). With 50 or more employees in Washington, you pay the rest: tick **50 or more employees in Washington** in **Payroll settings**. With fewer, only the employee's share is withheld.
- **WA Cares Fund**: 0.58% of every wage, no cap, withheld from the employee unless they have an approved exemption.

Both go on one quarterly report to the Employment Security Department, paid separately.

### Accounts and reports

Each state's taxes are owed in their own account, made the first time a paycheck needs it: **Texas Unemployment Payable** (with Alaska's employee share in Alaska's), and in Washington **Washington Paid Leave Payable** and **WA Cares Payable**. On **Pay liabilities** each state's unemployment, and Washington's two premiums, are due with the quarter's report: the last day of the month after the quarter, moved past a weekend where the state's rules say so. Record the payment there as for any other.

The quarter's page shows each state's report: each employee's gross wages, the part over the wage base, the taxable rest, their hours (Washington asks for them; salaried hours aren't kept), the covered workers in the pay period that includes the 12th of each month, and the tax at your rate on the quarter's taxable wages with any assessment and employee share. Washington's paid leave and WA Cares report shows each employee's wages without tips, hours and premiums. File them on the state's own site (OpenBook doesn't write their upload files yet) and mark them filed as for any return. The year's Form 940 shows the state on line 1a, or line 1b when you paid unemployment in more than one state.

## Paychecks

**Payroll → New paycheck**, then choose the employee. Fill in the **pay period**, the **pay date** (the day they're paid: it decides the tax year), and:

- **Regular hours** (hourly) or **Salary this paycheck** (salaried: the usual share is filled in; change it for a first or last paycheck). Left as it was filled in, the salary is the one in force on the pay period's last day, whatever dates you choose;
- **Overtime hours**, for anyone not exempt from overtime;
- any **Bonus** or **Commission**;
- **Sick leave**, **Vacation** and **Holiday hours**, filled in from what you recorded (see [Time off](#time-off));
- **Cash tips reported** (tips the employee kept and reported to you) and **Card tips** (tips customers added to card payments, which you pay out on the paycheck).

**Pay that isn't hours times the rate**, under the hours, takes the **Regular pay** or **Overtime pay** itself: for a raise in the middle of the period, two rates in one week, or overtime you worked out with a bonus in it. The hours still print on the pay stub, and the paycheck shows what the hours alone would have come to.

**Work it out** makes a **draft**: nothing is posted yet. The paycheck's page shows the earnings, each tax taken out and the net pay, then your own payroll taxes (the employer's share of Social Security and Medicare, FUTA and Georgia unemployment), which don't come out of the paycheck.

### How the amounts are worked out

- **Federal income tax** follows the worksheet in IRS Publication 15-T for payroll software. The tables for each year come with OpenBook.
- **Bonuses and commissions** are supplemental wages. Once income tax has been withheld from the employee's regular pay this year, they're taxed at the IRS's flat 22% (37% on supplemental wages over $1 million in a year). Before that, they're added to the paycheck's regular pay. A bonus on its own paycheck is taxed at the flat rate alone: the extra withholding on the W-4 and the G-4 stays on the regular paychecks. The usual deductions of a fixed amount are still taken, and the paycheck says so: type 0 for any the period's regular paycheck already takes.
- **Overtime** is half again the regular rate. On a weekly paycheck, a bonus or commission earned that week raises the regular rate, as the Fair Labor Standards Act requires. On a paycheck covering more than one week, OpenBook warns you to work out each week's overtime and type it in if it differs.
- **Social Security** (6.2%) stops at the year's wage base ($184,500 in 2026, $192,300 in 2027), and **Medicare** (1.45%) has no limit. The employer pays the same again. **Additional Medicare** (0.9%) is withheld on wages over $200,000 in the year, with no employer share.
- **FUTA** is 0.6% of each employee's first $7,000 in the year.
- **Georgia income tax** uses the Department of Revenue's percentage method: the year's pay less the standard deduction for the G-4's filing status and $5,000 for each allowance, at the year's rate (4.99% for 2026). Bonuses are taxed at the rate.
- **Georgia unemployment** is your rate on each employee's first $9,500 in the year, plus, on pay through December 31, 2026, the 0.06% administrative assessment on its own line (employers at the lowest or highest rate, 0.04% or 8.1%, don't owe it). Under current law the assessment ends with 2026, and the rate new employers start at goes from 2.64% to 2.7%. Type your rate from the Department of Labor's yearly DOL-626 notice in **Payroll settings**, with the year it's for. A rate you typed is never changed: until you type the new year's, each paycheck and the quarter's page say which year's rate was used. Once you type the new year's, last year's DOL-4 keeps the rate its paychecks were worked out at.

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
| Employee Benefits | debit | Your own contributions (retirement, HSA, health premiums) |
| Tips Owed to Employees | debit | Card tips paid out on the paycheck |
| Retirement Plan Payable, Health Insurance Payable, HSA Contributions Payable, Garnishments Payable, Other Payroll Deductions Payable | credit | Deductions taken from pay and your contributions, owed to the plan, insurer, trustee or whoever the order names |
| Your bank account | credit | Net pay (to **Net Pay Clearing** when it's paid by direct deposit, until its bank file is made) |

OpenBook makes these accounts the first time you approve a paycheck, or uses yours if you already have accounts with these names (or "Wages", "Payroll Expenses", "Employer Payroll Taxes" for the expenses). The benefit and tips accounts are made only when a paycheck first needs them. Salaries and Wages gets the gross pay less tips: cash tips were never paid by you, and card tips are paid from Tips Owed to Employees, where your sales put them. You can rename them on the chart of accounts afterwards, and put away Georgia's two if nobody works there. If you make one of the others inactive, only that one is looked for or made again.

When you deposit a tax, record it on **Payroll → Pay liabilities** (see [Paying payroll taxes](#paying-payroll-taxes)), so the payable accounts show what's still owed and the 941 counts the deposit.

A draft keeps the amounts it was worked out with. If they would be different now (another of the employee's paychecks was approved since and used up a yearly limit, or their W-4, deductions, rate or your settings changed), **Approve and post** stops and asks you to **Work it out again**, which keeps what you typed. Check it, then approve. A paycheck for a period that starts after the employee's last day is refused too. When the employee already has a paycheck for the same period, the draft's page says so: approve it only if it's pay on top of that, such as a correction.

**Discard draft** throws away a draft you don't want.

### Voiding

Void a paycheck only if it wasn't cashed and its quarter hasn't been filed: its entry is reversed on the same date. If its taxes were already deposited, they count toward the quarter's next deposit (for FUTA, the year's): **Pay liabilities** shows it as partly paid. A cashed paycheck that was wrong is put right on the employee's next paycheck instead.

A voided paycheck has **Make the replacement**: a new paycheck with the same pay period, pay date, hours and extra pay filled in, to correct and work out. Amounts that were typed over a tax aren't copied. Once there's another paycheck for the same period, the voided one links to it instead.

Once a quarter's 941 is marked filed, OpenBook won't void or approve a paycheck dated in that quarter, because the return would no longer match. Correct it on a later paycheck and file a Form 941-X for the quarter (see the IRS's instructions for Form 941-X). If the 941 was marked filed by mistake, **Remove the filing note** on the quarter's page opens it again.

Voiding a paycheck that had used up a yearly limit (Social Security, FUTA or a state's unemployment) can leave the later ones with too little of that tax. The employee's paychecks and the year's page then say which tax and how much. Their next paycheck in the same year takes it by itself; if there won't be one, void their latest paycheck and make its replacement.

## Deductions, benefits and tips

Open an employee and choose **Change deductions and tips** (in **Deductions and tips**). Under **Add a deduction or contribution**, choose the **Kind**, how it's **Worked out as** (the same amount each paycheck, a percent of pay, or for your retirement contribution a match of the employee's deferrals), the amount or percent, **What it's for**, and the **First pay date** and **Last pay date** it runs between (blank runs until you end it). An employee can have up to 20. Each paycheck takes those running on its pay date; a paycheck already worked out keeps its amounts until you work it out again.

How each kind is taxed:

| Kind | Federal income tax | Social Security and Medicare | FUTA | Georgia income tax | Georgia unemployment |
| --- | --- | --- | --- | --- | --- |
| 401(k), 403(b) | before | after | after | before | after |
| Health premiums (pre-tax), HSA (pre-tax) | before | before | before | before | before |
| Roth 401(k), Roth 403(b), Other deduction, Garnishment | after | after | after | after | after |
| Your contributions (retirement, HSA, health premiums) | not wages | not wages | not wages | not wages | not wages |

"Before" means it comes off the pay before that tax is worked out. Health premiums and HSA count as pre-tax only when they're paid through your section 125 cafeteria plan; for any other premium, use **Other deduction**. Alabama, Nevada and Washington count them as wages for the state's unemployment.

- **Limits**: OpenBook warns on the paycheck when the year's 401(k) and 403(b) deferrals pass the IRS limit ($24,500 for 2026, $25,500 for 2027, more for employees 50 and over by the birth date on their page) or HSA contributions, the employee's and yours together, pass the limit for self-only or family coverage. It doesn't stop or change the amount: the plan decides.
- **Garnishments**: type the order's amount and, in **What it's for**, the order's number and who the money goes to. OpenBook doesn't work out the legal limits; it warns when a garnishment is more than a quarter of the pay left after taxes, or leaves less than 30 times the federal minimum wage for each week ($217.50).
- **One paycheck only**: under **Change and work it out again** on a paycheck, type over a deduction or contribution for that paycheck. The usual amount stays on the employee's page.

### Tips

Type the tips on each paycheck: **Cash tips reported** and **Card tips**. Both are wages for every tax. Cash tips aren't paid again, so the net pay leaves them out, and the pay stub shows them as **Cash tips already received**.

When the pay on a paycheck can't cover the taxes on the tips, OpenBook withholds in the IRS's order (Publication 15): the taxes on the wages first, then Social Security and Medicare on the tips, then income tax on the tips, as far as the pay goes. Income tax it can't withhold isn't withheld. Social Security and Medicare it can't withhold are uncollected: the employee owes them, the paycheck says so, and they're reported on the W-2 (box 12 codes A and B) and taken off the 941 (line 9). Your own share is still due in full. If the employee gives you the money, type the taxes in full on the paycheck instead.

From 2026 the W-2 shows all tips the employee reported (box 12 code TP) and the employee's **Tipped occupation code** (box 14b), three digits from the IRS's list of tipped occupations (000 when their work isn't on it). Fill it in on the employee's **Deductions and tips** page.

### Overtime on the W-2

The overtime premium (the half in time and a half) goes on the W-2 in box 12 code TT, for the federal deduction for qualified overtime. Georgia doesn't take it or tips out of its own wages for withholding, so box 16 still includes them.

### Health coverage on W-2s

Box 12 code DD, the cost of health coverage, is optional for an employer that filed fewer than 250 W-2s the year before. To show it, tick **Show the cost of health coverage (box 12 DD)** in **Payroll settings**: it's the employee's cafeteria plan premiums and your share, and it isn't taxed.

## Pay runs

A pay run pays everyone on one pay schedule for one pay period at once. **Payroll → Run payroll**:

1. Choose the **pay schedule** (weekly, every two weeks, twice a month or monthly) if you have more than one. OpenBook fills in the next pay period after your last run of that schedule (or after the last payday you brought in from another service), paid as many days after the period as that one was. Change the dates if you need to. If the pay date is a weekend or a bank holiday, or falls in the next year, the page says so.
2. **Work out the paychecks.** Everyone paid on that schedule who worked in the period gets a draft paycheck:
   - **Salaried**: the period's share of the salary. Someone hired or leaving during the period gets the share for the weekdays (Monday to Friday) they were employed, out of the period's weekdays.
   - **Hourly, linked to Time**: the hours on their **approved** time sheets in the period. A week that's waiting for approval, was returned or wasn't handed in isn't counted, and the run lists it so you can approve it and **Work it out again**.
   - **Hourly, not linked to Time**: their usual hours.
   - Hours approved late: if a week's time sheet is approved after its pay period was paid, its hours go on the next run, with the overtime they add to their own week. The run names the days. It looks back about two months.
   - Days off you recorded through the period's end are on the paycheck too. Someone paid their usual hours gets those hours less the time off.
   - Someone with a paycheck for that period already (made on its own or on another run) isn't added, and the run says so.
   - Someone whose paycheck can't be worked out, because their taxes and deductions come to more than their pay, or whose class is inactive, is left off too, and the run says why. The others aren't held up.
3. Check the review screen: each employee's hours, gross pay, taxes and net pay, and the run's totals. **Change** opens a paycheck to change its hours or add a bonus or commission; it comes back to the run when you **Work it out again**. **Take off** removes someone from this run. A paycheck marked **See notes** or **Amounts typed** has its notes, and what was typed over, under **Notes on these paychecks** below the list.
4. **Approve all** with the bank account the pay comes out of. Every paycheck on the run gets its number and posts its entry, in one go.

**Approve all** looks at everyone again first. If someone on the run has left, was paid for the period another way (a bonus on its own doesn't count), or would get other amounts now because of a paycheck approved or a change made since, it stops, names each of them, and posts nothing. **Work it out again** puts it right: it takes in the changes, keeps the hours and amounts you typed, and takes off anyone who shouldn't be on the run, with a note. A salary nobody typed follows the employee's page, so a raise or a last day you entered since is taken in. A salary you typed stays, and the run says what the page would now give. If you do owe someone more for a period they've been paid for, make them a paycheck of their own with **New paycheck**.

**A payday the banks are closed on.** Direct deposits then arrive on the banking day before, and the run says which day that is. For a payday of January 1 the money arrives in the old year, while OpenBook counts the pay in the new one, by its pay date. Pay an employee can already use in December may belong to that year's W-2 and taxes, so ask your accountant, or discard the run and start it again with another pay date.

**Discard this pay run**, a link set apart below the run's buttons, throws the run away with its draft paychecks, after asking you to confirm.

### Overtime

Overtime is the hours over 40 in each **workweek**, not in the pay period: 45 hours one week and 35 the next is 5 hours of overtime, even though the two weeks add up to 80. A workweek is seven days in a row starting on the same day each week. Choose the day in **Payroll settings → Workweek for overtime** (Monday until you change it; time sheets run Monday to Sunday).

When a workweek starts in one pay period and ends in the next (twice-a-month and monthly pay), the days paid on the earlier period count first: if someone worked 40 hours Monday to Friday on the first half of the month and 5 more on Saturday the 16th, those 5 are overtime on the second half.

**Alaska and Nevada** also count overtime by the day: over 8 hours in a day in Alaska, and in Nevada for anyone paid less than $18.00 an hour (one and a half times its $12.00 minimum wage). OpenBook works it out from the time sheets, and an hour that's overtime for the day isn't counted again for the week. Tick **No overtime for hours over 8 in a day** on the employee's page when it doesn't apply: an agreed four-day week, a union contract, or an Alaska business with three or fewer employees.

Employees exempt from overtime get no overtime hours, whatever their time sheets say.

### Time sheets a pay run paid

Once a run is approved, the time sheets its hours came from are locked, like time that's been billed: they can't be returned, so their time can't change. To change them, void the paycheck first. If a time sheet is returned or approved after the run was worked out, **Approve all** stops and asks you to **Work it out again**, so nobody's paid for hours that changed.

Hours you change by hand on a paycheck replace the time sheets' hours, and those time sheets aren't locked by it.

## Time off

**Payroll → Time off** keeps sick leave, vacation and holidays: the days people were off, their balances, and the policies that say how hours are earned.

### Recording a day off

Under **Record time off**, choose the employee, **Sick leave**, **Vacation** or **Holiday**, the first and last day off and the hours each day. Weekends between the two days are left out. **A holiday for everyone** records one day for everyone employed on it.

What you record waits under **Recorded, not paid yet** until a paycheck for that period pays it: a pay run puts it on by itself, and a new paycheck has the hours filled in. A day recorded after its period was paid goes on the next paycheck, and the run says so. **Remove** takes back a day that hasn't been paid. To change one that was, void its paycheck: the day waits again.

- **Hourly**: the hours are paid at the employee's rate, on their own line. They aren't hours worked, so they don't count toward overtime.
- **Salaried**: time off is a part of the salary, not added to it. The paycheck and the pay stub show how much of the salary was for time off, at 40 hours a week.

Time off is wages for every tax. OpenBook doesn't post unused hours as money you owe.

### Policies and balances

Under **Policies**, a policy has a name, is for sick leave or vacation, and says how hours are earned: **One hour for every so many hours worked**, **The same hours every paycheck**, **All at once each January 1**, or **Not by itself**, when you type the balance. You can set the most earned in a year, the most kept into a new year, the highest balance, and the days after hiring before it can be used.

For paid sick leave, **Start from a state's sick leave law** fills the policy in with the least that Alaska, Arizona, Illinois, Nevada or Washington asks for. Cities and counties can ask for more, and some states less of small employers: the line above the form says which.

Tick **Put every active employee without one of this kind on it** as you add a policy, or open an employee's **Policies and history** to choose their policy, the day it starts and the hours they had that day. An employee has one policy of each kind at most.

- Hours are earned when a paycheck is approved, on its regular and overtime hours. Someone exempt from overtime is taken to work 40 hours a week, less their time off.
- A paycheck that takes more hours than the balance, or takes them before they can be used, says so. It doesn't stop you.
- **Correct the balance** on the employee's page adds or takes off hours, with why.
- When you change a policy, the new terms count from the next paycheck you approve. Hours already earned, and years already begun, stay as they were.
- Years run from January to December.

Each pay stub shows what the paycheck earned and used, what was used this year and what's left.

## Checks and pay stubs

An approved pay run has **Print paychecks**: one check a page on standard voucher check stock (check on top), with the pay stub on both stubs. Paychecks without a check number are numbered from the **First check number**, which starts after the highest check number on the bank account (paychecks' numbers count too). Printing again keeps the numbers. A single paycheck has **Print check** on its own page.

A **pay stub** shows the paycheck's earnings (hours, rate and amount), each tax withheld, and the net pay, each beside the **year to date**, and the sick leave and vacation earned, used and left. The year to date counts every approved paycheck of the employee paid that calendar year up to and including this one, those from before OpenBook too. Voided paychecks don't count.

- **Print pay stubs** on an approved run gives every employee's stub, one a page. A paycheck's own page has **Pay stub (PDF)**.
- **Email pay stubs** on an approved run emails each employee who has an email address their own stub, attached. Those without one are listed so you can print theirs. Nothing is emailed until you press it, and a stub emailed in the last hour isn't sent again. A paycheck's own page has **Email pay stub**, where you can change the message before it goes.
- The message's wording is **Settings → Email messages → Pay stub**. Pay stubs are only ever attached: never a link. They go to the employee alone: the address in **Settings → Email → Send a copy to** gets no copy of pay stubs and W-2s. **Send a test** sends one to your own email address, so your user needs one.

## Employees seeing their own pay

Employees can sign in and see their own pay stubs, time off and W-2s, and nothing else in OpenBook. It's off until an administrator turns it on.

1. **Payroll settings → Employees see their own pay**: select **Let employees see their own pay** (administrators only).
2. Open the employee and select **Invite them to see their pay** under **Their own sign-in**. The invitation form opens with their name and email filled in. They get a link, and choose their own username and password.
3. They sign in at the same address as everyone else and land on **My pay**.

**My pay** lists their pay stubs, each from its payday on (not before, even when the pay run is approved early), their sick leave and vacation, and their W-2s. A paycheck you void leaves the list. Pay from before OpenBook has no stub, so it isn't listed.

**W-2s** show once you say so: when the year is over and you've checked them, select **Show them on My pay** under **Employees' copies** on the year's page. **Hide them on My pay** takes them back. Showing a W-2 here doesn't replace the paper one: someone who hasn't agreed to an electronic W-2 still gets theirs on paper.

- **Someone who already uses OpenBook** (an office manager on payroll, say) keeps their role: open them on **Settings → Users and invitations**, choose **The employee they are**, and save. **My pay** is then in their own menu, top right. Tick **Only that** instead to take their role away.
- **Giving someone more** than their own pay: on their user page, **Give them a role instead**. Any role opens the company's books to them, and **view-only** reads everything, so OpenBook asks you to confirm.
- **The wrong person linked, or a new sign-in for someone**: on the old sign-in's page choose **None**. It then sees nothing, and the employee can be invited again.
- **Where it works**: wherever the employee can reach your OpenBook. At the office that's the office network. From outside they need the same way in as anyone else, and an approved device if you've asked for that (see [Reaching OpenBook from outside](08-users-and-backups.md#reaching-openbook-from-outside)). The address made for customers doesn't open it.
- **When someone leaves**, their sign-in keeps working, so they can get their last W-2. Give it an end on their user page (**Access ends on**), or make them inactive.
- Turning it off closes **My pay** for everyone at once; their sign-ins stay, with nothing to open.

## Direct deposit

OpenBook makes the file of a payday's net pay that you upload to your bank. It doesn't send the file or move the money: your bank does, once you upload it. Before the first payday, ask your bank for **ACH origination** (some call it ACH payments or business direct deposit). The bank checks your business and has you sign an agreement, then gives you its details for the file: the routing number it receives files on, your **company ID** and the **immediate origin** it assigned (often "1" and your EIN). Enter them under **Purchases → ACH payments**, for the bank account the pay comes out of (the same details serve bill payments by ACH).

### An employee's accounts

On the employee's page, **Direct deposit → Set up direct deposit**. Each employee can have up to three accounts:

- **Routing number** (nine digits, checked), **account number** and **checking** or **savings**. The account number is kept encrypted and shown only as its last four digits. To change it, type the new one; leave it blank to keep the one on file.
- **Gets**: a **fixed amount**, a **percent of the net pay**, or **the rest**. The pay goes to the accounts in order: each fixed amount or percent (to the cent), as far as the pay goes, and the rest to the last. Exactly one account takes the rest, and it's always last.
- **Send a prenote first** (ticked for a new account): a zero-dollar test entry that lets the employee's bank check the account before any pay goes to it. Until three banking days after the prenote's effective date, the employee is paid by check.

Get the employee's account details in writing (a voided check, or their bank's direct deposit form) with their signed agreement to be paid this way, and keep it.

A paycheck goes by direct deposit when the employee's accounts are all ready by the payday. Otherwise it's paid by check, and the paycheck and the pay run say why (an account waiting for its prenote, or one the bank returned). On a draft, **Pay by check this time** pays one paycheck by check anyway.

### Approving and the bank file

A paycheck paid by direct deposit posts like any other, except that the net pay goes to **Net Pay Clearing** (an account OpenBook makes the first time) instead of out of the bank: the money hasn't left yet. It has no check to print. Its pay stub shows the accounts it went to, by their last four digits.

**Payroll → Direct deposit** lists the approved direct deposits not yet in a file, by payday:

1. Check the paychecks and the **effective date**: the day the money reaches the employees, the payday or (when payday is a weekend or bank holiday) the banking day before.
2. **Make the bank file.** OpenBook writes the file (one batch named PAYROLL) and posts one entry on the effective date: Net Pay Clearing to the bank account, for the file's total. That's the single line your bank statement shows, and the one the bank feed matches.
3. **Download** the file and upload it on your bank's ACH page. Most banks want it **two banking days** before the effective date (the page shows the date to upload by; check your bank's cutoff time). Delete the downloaded file from your computer afterwards: it holds the employees' account numbers. Each download is in the audit log.

If the bank never got a file, or refused it, **Withdraw** it: its entry is reversed and its paychecks wait for a new file. Once its money has come through the bank (matched to a bank line or reconciled), it can't be withdrawn. A paycheck in a file can't be voided; withdraw the file first if the bank never got it, or put the paycheck right on the employee's next one.

**Prenotes to send** on the same page makes a file of the prenotes waiting, from the bank account you choose. Upload it like a pay file.

### When the bank sends something back

- **A return** (a code from R01 to R85, such as R03, no account): the money comes back to your bank. On the employee's direct deposit page, **A deposit came back** records it on the account, so no more pay goes there until the account is changed. A paycheck already approved and waiting for its bank file isn't sent there either: correct the account, and the deposit goes to the corrected one (after its prenote, if you send one), or void the paycheck and pay it by check. Record the money that came back as a deposit to **Net Pay Clearing**, then pay the employee by check written from Net Pay Clearing.
- **A notice of change** (a C code, such as C01, incorrect account number): the deposit went through, but the bank gives a corrected number. Change the account to match before the next payday.

## Moving from another payroll service

Bring in what your old service paid, and see whether OpenBook would have withheld the same. Nothing is posted, and you can stop after looking.

### Bringing in past pay

1. **Add your employees first**, each with their W-4 and state form as the old service has them.
2. In the old service, export the **pay register** (some call it the payroll journal or payroll summary) for this year's paydays, as CSV or Excel. It needs each tax and deduction under its own name, not one total for taxes. OpenBook reads three layouts: a row for each paycheck; a row for each line of a paycheck; and a summary with the employees across the top.
3. **Payroll → Bring in past pay**, and choose the file.
4. **What each column holds**: OpenBook goes by the headings. Correct any it got wrong, and set **Not used** on totals and anything you don't need. Every service names its columns its own way, so look through the list the first time. Your choices are kept for the next file.
5. **Who each name is**: names that match an employee are filled in. Choose the others, or **Leave out**.
6. **Dates the file doesn't have**: type them if the file has no pay date or pay period. For one line of totals for a whole quarter, type the quarter's first and last day and its last payday.
7. **The paychecks** shows each one as it will come in, beside OpenBook's own calculation. One whose parts don't add up to the file's gross or net pay needs a column put right first; tick **Bring in paychecks whose parts don't add up** if you want it as it is.
8. **Bring in**. Each becomes a paycheck from before OpenBook: it counts toward the year's totals, limits, W-2s and quarterly returns, and posts nothing, because those wages are already in your books.

A paycheck that's here already is passed over, so a file that overlaps the last one is fine. **Brought in before**, at the bottom of the page, lists each file, with **Take back** to void everything that came from it (until one of its quarters is marked filed).

Social Security numbers in the file aren't read or kept.

### Comparing with OpenBook

**Payroll → Compare past pay** works out the taxes on each past paycheck again, from the same pay and deductions, and lists what differs by more than 2 cents, with the likeliest reason: a W-4 or state form that isn't the same, a deduction taken before tax in one place and after it in the other, a bonus taxed at the flat rate, an unemployment rate that isn't yours, or a wage limit that an earlier paycheck had used up. A line that covers more than one payday, like a quarter's total, isn't compared.

Employer taxes are compared only when the file has them.

For a **parallel run**, keep paying from the old service for a payday or two, bring in its register each time, and compare. Once every difference has a reason you accept, choose **I've compared them**. Payroll then stops saying it's a preview. **Call it a preview again** takes that back.

## Starting partway through the year

Most businesses start payroll in OpenBook partway through a year. The yearly limits (Social Security, FUTA, Georgia unemployment, the $200,000 Additional Medicare threshold) need what each employee was paid earlier in the year. [Bring in past pay](#bringing-in-past-pay) from a file does it in one go. For a few paychecks, you can type each one instead:

1. **New paycheck**, choose the employee, and fill in the period, pay date and pay as usual.
2. Open **A paycheck from before OpenBook**, tick **This paycheck was already paid before you started payroll in OpenBook**, and type each tax it withheld, as your old payroll service shows it. A tax you leave blank counts as none withheld.
3. **Work it out**, check it, then **Keep it**.

These paychecks count toward the year's totals and limits but post nothing, because those wages are already in your books. Starting at the beginning of a quarter keeps the quarterly forms simplest.

- Quarters your old service filed: on **Payroll → Quarterly returns**, open each one and mark its returns filed with **Filed by a previous payroll service, not from OpenBook** ticked. OpenBook then doesn't list them as returns to file, and the 941's $2,500 rule uses what they reported if you type it.
- Switching in the middle of a quarter: that quarter's 941 counts the paychecks from before OpenBook too. Record the deposits your old service made for them on **Pay liabilities**, with **Paid by a previous payroll service** ticked: they post nothing and count on the 941's line 13.
- Georgia paychecks dated before May 11, 2026: OpenBook has no Georgia rate for those dates, so type the Georgia tax withheld. Their wages still count in box 16 of the W-2 and on the G-1003.

## Paying payroll taxes

**Payroll → Pay liabilities** shows what approved paychecks owe each agency and when it's due:

- **IRS: Form 941 taxes**: federal income tax withheld and both shares of Social Security and Medicare, due by the deposit schedule in **Payroll settings**:
  - **Monthly**: a month's paydays by the 15th of the next month. Every new employer starts here.
  - **Semiweekly**: paydays on Wednesday, Thursday or Friday by the next Wednesday; Saturday to Tuesday by the next Friday. When a deposit period crosses the end of a quarter it's two deposits, due the same day.
  - **With the 941**: when the quarter's taxes (or the last quarter's) are under $2,500, they can be paid with the return. OpenBook warns when a quarter goes over.
  - **$100,000 in a day**: due the next business day, whatever your schedule. A monthly depositor who reaches it becomes semiweekly for the rest of that year and the next; OpenBook says so, and you change the setting for next year.
- **IRS: FUTA**: a quarter's FUTA is due by the end of the next month once the year's unpaid FUTA is over $500; otherwise it's carried on, and whatever's left is due by January 31 (with Form 940 if it's $500 or less).
- **Georgia withholding**: monthly, semiweekly or quarterly, as the Department of Revenue told you (**Georgia withholding paid** in **Payroll settings**).
- **Georgia unemployment**: each quarter's, with its DOL-4, by the end of the next month.
- **North Carolina withholding**: monthly, semiweekly or quarterly, as the Department of Revenue told you (see [North Carolina](#north-carolina)).
- **South Carolina withholding**: paid with your federal deposits when your business is based there, otherwise monthly or quarterly (see [South Carolina](#south-carolina)).
- **Alabama withholding**: monthly or quarterly, as the Department of Revenue told you (see [Alabama](#alabama)).
- **Illinois, Virginia and Arizona withholding**: as each state told you (see [Illinois](#illinois), [Virginia](#virginia) and [Arizona](#arizona)).
- **Another state's unemployment**: with its quarterly report (and in Washington, paid leave and WA Cares; see [States with no income tax](#states-with-no-income-tax)).

Due dates that fall on a weekend or a legal holiday move to the next business day. For the IRS that's the District of Columbia's holidays, as Publication 15 says; for Georgia, OpenBook moves dates only past holidays Georgia surely keeps, so a Georgia date may be a day earlier than Georgia allows, never later.

The IRS sets your deposit schedule each year from the 941 taxes of the July to June before (the "lookback period"); check it each fall in **Payroll settings**. When it changes on January 1, wait to change the setting until you've filed the fourth quarter's 941, because a change applies to last year's return and deposits too; make January's deposits on the new schedule meanwhile.

When you've paid, choose **Record payment** beside the deposit, or fill in **Record a payment**: who it went to, the paydays it covers (in one quarter; FUTA carried over several quarters can be paid for all of them at once, within a year), the day you paid, the amount, the bank account and the EFTPS or Georgia confirmation number. OpenBook posts it from the bank to the payable accounts (a 941 deposit is split between Federal Withholding Payable and FICA Payable as the paydays' taxes were). A payment that went wrong is voided from the **Payments** list, which reverses its entry.

When more was paid than its paydays owe (a paycheck was voided after its taxes were deposited, or the payment was too large), the rest counts toward the same quarter's other deposits, or the same year's for FUTA. What's still left is shown under the agency. It isn't carried into the next quarter: on the 941's line 15 you choose whether an overpayment is applied to the next return or refunded.

What's due in the next 10 days also shows on the home page's to-do list and on **Payroll**, under **Coming due**. What's late is listed first on **Payroll**, under **Late**, with the day it was due.

## Quarterly returns

**Payroll → Quarterly returns** lists each quarter with its paychecks and where each return stands. Open a quarter to see its three returns worked out from its approved paychecks, those from before OpenBook included.

### Form 941

The page shows the 941 line by line: employees paid for the pay period that includes the 12th of the quarter's last month (line 1, counted by the pay period even when it's paid in the next quarter), wages, federal income tax, Social Security and Medicare wages and tax (lines 5a to 5e), Social Security tips (line 5b), the adjustment for fractions of cents (line 7), uncollected Social Security and Medicare on tips (line 9), the total (line 12), your recorded deposits (line 13) and any balance due or overpayment. Line 7 is usually a few cents: the return works the taxes out on the quarter's wages, the paychecks check by check. Lines OpenBook doesn't keep data for (tips under section 3121(q) notices, third-party sick pay, group-term life insurance, the research credit) are left blank.

Line 16 shows the tax liability the way your deposit schedule needs it: nothing under $2,500 (this quarter, or the quarter before when this one is under $100,000), each month's for a monthly depositor, each payday's on Schedule B for a semiweekly one or after a $100,000 day this year or last. Each adds up to line 12; a few cents of rounding go on the last payday.

**Form 941 (PDF)** opens the IRS's own fillable Form 941 for the year, filled in, with Schedule B behind it when you're semiweekly and the payment voucher (Form 941-V) filled when there's a balance due. Before you file it:

1. Check every figure against your records.
2. Answer Part 4 (a third-party designee), and on line 15 choose whether an overpayment is applied to the next return or refunded.
3. Sign and date page 2, and file it by mail or through a filing service. OpenBook doesn't file it.

The form needs the company's EIN and address (**Settings → Company details**): put the city, state and ZIP code on the address's last line, like `Atlanta, GA 30303`. The 941 is printed for one year ("Form 941 for 2026"), so each new year's form comes with an OpenBook update. Until then the page shows the figures to copy onto the form from irs.gov.

**A quarter with no wages** still needs its 941, with zeros, once you've paid wages in an earlier quarter, and so do its state reports. OpenBook lists them as due and fills the 941. Two answers in **Payroll settings → Your kind of business** change that:

- **We only hire for part of the year**: quarters without wages aren't listed, and line 18 is ticked on the ones you file.
- **Last day wages were paid**: when you've stopped paying employees for good. That quarter's 941 has line 17 ticked with the date, and nothing is listed after it. The IRS also wants a statement attached with the name and address of whoever keeps the payroll records.

### Georgia G-7

The G-7 section shows Georgia income tax withheld and paid for each month of the quarter, and for a semiweekly payer each payday's withholding. Type these into the G-7 in the Georgia Tax Center. A G-7 is filed every quarter, even when nothing was withheld. Your Georgia withholding number goes in **Payroll settings**.

### Georgia DOL-4

The DOL-4 section shows each employee's gross wages for the quarter (tips included, cafeteria plan premiums and HSA left out), the part over the year's $9,500 wage base and the taxable rest, the number of covered workers in the pay period that includes the 12th of each month, and the contributions at your rate plus, through 2026, the 0.06% administrative assessment.

**DOL-4 wage file (CSV)** downloads the employee lines in the layout the Department of Labor's Employer Portal takes for uploads: Social Security number, last name, first name, middle initial, wages, and whether the employee was under 18 at the quarter's end. Every employee needs a Social Security number on file. The file holds full Social Security numbers: keep it safe and delete it once it's uploaded. OpenBook records each download in the audit log. You file the DOL-4 itself in the Employer Portal.

### Marking a return filed

Once a quarter has ended and you've filed a return, fill in **Filed on** and the confirmation number and choose **Mark as filed**. It then stops showing as a return to file, and a 941 marked filed closes the quarter's paychecks (see [Voiding](#voiding)). **Remove the filing note** undoes a note made by mistake.

## Year end

**Payroll → Quarterly returns** also lists each year with paychecks under **Year end**. Open a year to see its W-2s, W-3, Form 940 and Georgia G-1003, worked out from the year's approved paychecks, those from before OpenBook included. They're all due January 31 after the year, or the next business day (February 1, 2027 for 2026). The page also warns when the W-3 doesn't match the year's four 941s, or a 941's paychecks changed after it was marked filed.

### W-2s and W-3

The page lists each employee's W-2: wages (box 1), federal income tax (2), Social Security wages and tax (3 and 4), Medicare wages and tax (5 and 6, Additional Medicare included), Social Security tips (7), box 12's codes (A and B uncollected tax on tips, D 401(k), E 403(b), W HSA, AA Roth 401(k), BB Roth 403(b), DD health coverage when you chose to show it, TP tips, TT overtime premium), **Retirement plan** in box 13 for anyone with 401(k) or 403(b) deferrals or your retirement contribution, the tipped occupation code (14b) and the state wages and tax (16 and 17: Georgia's, and North Carolina's, South Carolina's or Alabama's for an employee who worked there; the W-2 has room for two states), with the W-3's totals below. Box 12 has room for four codes; an employee with more gets a second W-2 with the rest. Boxes OpenBook doesn't keep data for yet (dependent care, box 14a) are left empty. The W-3's totals go to the Social Security Administration inside the W-2 file, so there's no W-3 to mail.

### Employees' copies

**Employees' W-2 copies (PDF)** fills the IRS's own Form W-2 for the year: Copies B, C and 2 with the instructions on their backs, two employees to a sheet, ready to print and cut in half. **W-2 (PDF)** beside an employee prints just theirs. The Social Security number shows only its last four digits, as the IRS allows on employees' copies. Copy A, the one for the Social Security Administration, isn't printed: the IRS's download of it can't be filed, so it goes in the W-2 file instead.

Employees get their W-2 on paper unless they agreed to get it electronically. The IRS asks for that agreement to be given electronically (by email, say), in a way that shows they can open the form, and for them to be told they can ask for paper instead. When an employee agrees, note the day on their page under **Electronic W-2**. Once the year is over, **Email W-2s to those who agreed** emails each of them their copies as a PDF to the address on their page; everyone else is listed as getting theirs on paper.

### The W-2 file

**W-2 file (EFW2)** downloads one file in the Social Security Administration's EFW2 layout for the year, with Georgia's state records in it. To file it:

1. Register early. Since November 7, 2026 the SSA has a new way into Business Services Online, and an employer that used it before has to register again (unless it was in the SSA's January 2026 trial and got a code by mail). The code comes by post and can take up to 20 days, so start at least two weeks before the forms are due, better in December: see the SSA's [Employer W-2 filing page](https://www.ssa.gov/employer/returnfilers.html).
2. Sign in to the SSA's Business Services Online and check the file in AccuWage Online first.
3. Upload it in Business Services Online (Report Wages to Social Security).
4. In the Georgia Tax Center, upload the G-1003 file (below) and then the same W-2 file with **W2 (EFW-2 Format)**.

The file needs the company's EIN and address, each employee's Social Security number and address (city, state and ZIP on the last line), and under **The file's details** your Business Services Online user ID, the kind of employer (most businesses are "None of these"), and a contact the SSA and Georgia can write to about the file. Georgia's records need your Georgia withholding number in **Payroll settings**, as seven digits and two letters. An employee with tips needs a tipped occupation code. The page lists whatever is missing. The file holds full Social Security numbers: keep it safe and delete it once it's uploaded. OpenBook records each download in the audit log.

When you file 10 or more information returns in a year (W-2s and 1099s together), the IRS requires them to be filed electronically; the W-2 file does that. With fewer, you can also key them into Business Services Online by hand from this page.

### Form 940

The 940 section shows the year's FUTA return line by line: the state (line 1a), total payments to employees (3), payments that weren't FUTA wages for employees under the $7,000 wage base (4), payments over the wage base (5), taxable FUTA wages (7), the tax at 0.6% (8 and 12), your recorded FUTA deposits (13) and any balance due or overpayment, and the tax by quarter (Part 5) when it's over $500. **Form 940 (PDF)** opens the IRS's own fillable form filled in, with the payment voucher when there's a balance due. Payments that weren't FUTA wages include cafeteria plan premiums and HSA (line 4a) and your retirement contributions (4c). Before you file it, tick on line 4 why any payments were exempt, fill in lines 9 and 10 if they apply to you (they don't for a Georgia employer that paid its DOL-4s on time), answer Parts 6 and 7, and sign it. OpenBook doesn't file it.

A 501(c)(3) organization owes no FUTA and files no 940: tick **A 501(c)(3) organization: no federal unemployment tax** in **Payroll settings → Your kind of business**. New paychecks then take none; ones already approved keep theirs. Other nonprofits owe it.

### IRS e-file data

OpenBook can't send a 941 or 940 to the IRS yet, so file the PDF forms as above. Most businesses can skip the rest of this section: on the return's page it's folded away under **E-filing Form 941** (or 940).

The IRS takes an e-filed 941 or 940 only from software it has approved, sent by an authorized transmitter. What OpenBook does already is make each return's data in the IRS's e-file format, so it can be checked and is ready when OpenBook is approved:

- Under **E-filing Form 941** on a quarter's page, **Form 941 as IRS e-file data** (and on a year's page the same for the 940) opens to list what would stop the IRS taking the return or is still missing, and **Download the e-file data (XML)** saves the file. When there's an overpayment, choose whether to apply it to the next return or get a refund first. Each download is noted in the audit log.
- **Payroll settings → IRS e-file** holds what the return's heading needs: your business's **Name control** (the first four characters the IRS keeps with your EIN; it's on the IRS's letter giving you the EIN, CP 575, and OpenBook suggests one from your legal name), the **IRS software ID** (the IRS gives one each year to a registered e-file software developer; leave it blank until there is one), and **Who signs**, their **Title** and **Daytime phone**.
- An e-filed return here is signed on paper with Form 8453-EMP, which is scanned and sent with it; the IRS's 10-digit online signature PIN isn't offered yet.
- **For a registered e-file provider**: with the software ID and your **EFIN** in **Payroll settings → IRS e-file**, the page also makes **the package to send**: choose the signed Form 8453-EMP as a PDF, and **Package for a transmitter (ZIP)** saves the return, its cover sheet and the signed form the way the IRS takes them. With your **ETIN** too, **File for the IRS's Internet Filing Application** saves the file its web page takes. Making a package sends nothing: you upload it, and the IRS answers there.
- The IRS gives its e-file schemas only to registered software developers. Someone who has them can unzip the package into the folder the page names (`IRS schemas` in OpenBook's data folder), and the page then checks the file against them and lists any differences.

### Georgia G-1003

The G-1003 section shows the number of W-2s with Georgia wages, the Georgia wages and the Georgia tax withheld. **G-1003 upload file (CSV)** downloads the one line the Georgia Tax Center's **G1003 CSV File Upload-Jan** takes. Upload it, then the W-2 file. An upload can't be mixed with another way of filing.

### Marking the year's returns filed

Once the year is over and you've filed, mark the W-2s, Form 940 and G-1003 filed on the year's page, as for a quarter's returns. They then stop showing as returns to file on the home page and **Payroll**.

## New hires

Georgia asks employers to report each new or rehired employee to the Georgia New Hire Reporting Program within 10 days of the hire date; the states with no income tax within 20 days, each to its own registry. An employee hired in the last weeks shows on the home page's to-do list and on **Payroll** until you mark them reported: on the employee's page, **New hire report** (named for their state) says where to report and what to send, and **Mark as reported** records the day. When someone comes back, change their hire date on their page (and clear the last day): if they were reported more than 60 days before the new hire date, they're listed again to report.

## The year so far

**Payroll** shows each employee's paychecks, gross pay, taxes withheld and net pay for the year, with totals, and any pay runs and drafts waiting to be approved. **Paychecks** lists every paycheck, and **Pay runs** every run.

## Payroll reports

**Payroll → Payroll reports** shows three reports for the dates you choose (this year so far to begin with), each with **Download CSV**:

- **Payroll register**: each approved paycheck, by pay date, with the employee, gross pay, federal income tax, Social Security, Medicare, state income tax, other employee taxes, deductions, net pay and your own payroll taxes, with totals. Cash tips the employees already received, and your contributions to their plans, have columns of their own when there are any.
- **Summary by employee**: the same figures added up for each employee, with how many paychecks they had.
- **Summary by item**: each kind of pay line (earnings, taxes withheld, deductions, your payroll taxes and contributions) added up, down to the net pay.

They count approved paychecks, including those from before OpenBook; drafts and voided paychecks are left out. What's owed to each agency is on **Pay liabilities**, and the returns' figures are on the quarter's and year's pages. Like the rest of payroll, the reports need Accountant.

## Tax tables

Each OpenBook version comes with the tax tables it knows: federal from IRS Publication 15-T for each year (2026 and 2027 in this version), Georgia from the Department of Revenue's Employer's Tax Guide (2026), and the states with no income tax from each state agency (2026, and 2027 where the state had published it). **Payroll settings** lists them with their sources.

- A paycheck dated in a year without federal tables can't be calculated: update OpenBook first. A paycheck from before OpenBook in such a year is kept with the amounts you type.
- When a year's Georgia tables aren't in your version yet, the previous year's are used and each paycheck says so. Check the Department of Revenue's guide, and type over the Georgia amount if it changed.
- A change Georgia makes back to the start of the year applies to paychecks from the day you update. Past paychecks are never worked out again.
- When a state's unemployment wage base for a new year isn't in your version yet, the last year's is used and each paycheck says so.

New tables come in a December release each year, before the first paychecks of January.
