using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>Paid by the hour, or a salary spread evenly over the year's paychecks.</summary>
public enum PayType
{
    Hourly,
    Salary,
}

/// <summary>What the employee page edits. The Social Security number is set apart (<see cref="Employee.SetSsn"/>), since it's protected.</summary>
/// <param name="Rate">Dollars an hour for hourly pay; dollars a year for a salary.</param>
/// <param name="DefaultHours">The usual regular hours a pay period, filled in on a new paycheck (hourly only).</param>
/// <param name="WorkState">Two letters. Georgia's taxes and the nine states with no income tax are calculated; elsewhere state amounts are typed.</param>
/// <param name="WorkerId">The person in Time whose approved time sheets give the hours on a pay run; null when hours are typed.</param>
/// <param name="Email">Where pay stubs are emailed; null when they're printed.</param>
/// <param name="JobTitle">The job title or occupation code some states' wage reports ask for (Washington, Alaska).</param>
/// <param name="CaresExempt">Washington: the employee gave ESD's letter approving a WA Cares exemption, so nothing is withheld for it.</param>
public sealed record EmployeeDetails(
    string FirstName, string LastName, string? Address, DateOnly HireDate, DateOnly? EndDate, PayType PayType, decimal Rate, PayFrequency Frequency,
    bool OvertimeExempt = false, decimal? DefaultHours = null, string WorkState = "GA", DateOnly? BirthDate = null, Guid? ClassId = null, string? Memo = null,
    Guid? WorkerId = null, string? Email = null, string? JobTitle = null, bool CaresExempt = false);

/// <summary>Form W-4 as the employee filled it in, and when it came in.</summary>
public sealed record W4Details(
    DateOnly? ReceivedOn, W4Version Version, FederalFilingStatus Status, bool Step2, decimal Step3Credits, decimal Step4aOtherIncome, decimal Step4bDeductions,
    decimal ExtraPerPeriod, int Allowances, bool Exempt);

/// <summary>Georgia Form G-4 as the employee filled it in, and when it came in.</summary>
public sealed record G4Details(
    DateOnly? ReceivedOn, GeorgiaFilingStatus Status, int DependentAllowances, int AdditionalAllowances, decimal ExtraPerPeriod, bool Exempt);

/// <summary>The certificate a state with income tax other than Georgia asks for (North Carolina's NC-4), and when it came in (L10 P9).</summary>
public sealed record StateW4Details(DateOnly? ReceivedOn, StateFilingStatus Status, int Allowances, decimal ExtraPerPeriod, bool Exempt);

/// <summary>
/// Someone the company pays through payroll (L10 P1): pay, schedule, and their W-4 and G-4. The Social Security number is
/// kept protected (<see cref="ProtectedSsn"/>) and shown as its last four; it never goes into the audit log. Ended, never
/// deleted, since paychecks and the year's forms keep pointing at it.
/// </summary>
public sealed class Employee
{
    public const int MaxNameLength = 60;

    private Employee()
    {
        FirstName = string.Empty;
        LastName = string.Empty;
        WorkState = "GA";
    }

    public Guid Id { get; private set; }
    public string FirstName { get; private set; }
    public string LastName { get; private set; }
    public string? Address { get; private set; }

    /// <summary>The number, encrypted with the server's secret protector; null until entered.</summary>
    public string? ProtectedSsn { get; private set; }

    public string? SsnLast4 { get; private set; }
    public DateOnly? BirthDate { get; private set; }
    public DateOnly HireDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public string WorkState { get; private set; }
    public PayType PayType { get; private set; }
    public decimal Rate { get; private set; }
    public PayFrequency Frequency { get; private set; }

    /// <summary>Exempt from overtime under the FLSA (most salaried managers); salaried staff can be nonexempt too.</summary>
    public bool OvertimeExempt { get; private set; }

    public decimal? DefaultHours { get; private set; }
    public Guid? ClassId { get; private set; }

    /// <summary>The person in Time whose approved time sheets give this employee's hours on a pay run.</summary>
    public Guid? WorkerId { get; private set; }

    /// <summary>Where pay stubs go by email.</summary>
    public string? Email { get; private set; }

    /// <summary>The job title or occupation code on some states' wage reports (Washington, Alaska).</summary>
    public string? JobTitle { get; private set; }

    /// <summary>Washington: ESD approved a WA Cares exemption (the employer keeps the letter), so no WA Cares premium is withheld.</summary>
    public bool CaresExempt { get; private set; }
    public string? Memo { get; private set; }

    public bool HasW4 { get; private set; }
    public DateOnly? W4ReceivedOn { get; private set; }
    public W4Version W4Version { get; private set; }
    public FederalFilingStatus FederalStatus { get; private set; }
    public bool W4Step2 { get; private set; }
    public decimal W4Step3Credits { get; private set; }
    public decimal W4Step4aOtherIncome { get; private set; }
    public decimal W4Step4bDeductions { get; private set; }
    public decimal W4ExtraPerPeriod { get; private set; }
    public int W4Allowances { get; private set; }
    public bool FederalExempt { get; private set; }

    public bool HasG4 { get; private set; }
    public DateOnly? G4ReceivedOn { get; private set; }
    public GeorgiaFilingStatus GeorgiaStatus { get; private set; }
    public int GeorgiaDependentAllowances { get; private set; }
    public int GeorgiaAdditionalAllowances { get; private set; }
    public decimal GeorgiaExtraPerPeriod { get; private set; }
    public bool GeorgiaExempt { get; private set; }

    /// <summary>A state certificate (NC-4) is on file, for a work state with income tax other than Georgia (L10 P9).</summary>
    public bool HasStateW4 { get; private set; }

    public DateOnly? StateW4ReceivedOn { get; private set; }
    public StateFilingStatus StateW4Status { get; private set; }
    public int StateW4Allowances { get; private set; }
    public decimal StateW4ExtraPerPeriod { get; private set; }
    public bool StateW4Exempt { get; private set; }

    /// <summary>When the hire was reported to the work state's new hire registry (Georgia within 10 days of the hire date, the others 20); null until then.</summary>
    public DateOnly? NewHireReportedOn { get; private set; }

    /// <summary>
    /// When the employee agreed to get their W-2 electronically (IRS Pub 15-A: consent given electronically, in a way that
    /// shows they can open the form); null until then, and their W-2 is given on paper.
    /// </summary>
    public DateOnly? ElectronicW2ConsentOn { get; private set; }

    public string Name => $"{FirstName} {LastName}";

    /// <summary>"Last, First", for lists.</summary>
    public string SortName => $"{LastName}, {FirstName}";

    public bool IsActive => EndDate is null;

    public bool WorksInGeorgia => WorkState == "GA";

    /// <summary>The last day to report this hire to the work state's new hire registry: 10 days after the hire date in Georgia, 20 in the others.</summary>
    public DateOnly NewHireDue => HireDate.AddDays(NewHireDays);

    /// <summary>Days the work state gives to report a new hire.</summary>
    public int NewHireDays => PayrollStates.NewHireDays(WorkState);

    /// <summary>
    /// The work state's unemployment is worked out through a state setup: one of the nine with no income tax on wages
    /// (L10 P7) or a state with income tax other than Georgia (L10 P9).
    /// </summary>
    public bool WorksInNoIncomeTaxState => PayrollStates.Find(WorkState) is not null;

    /// <summary>Notes the day the hire was reported to the new hire registry, or clears it.</summary>
    public void SetNewHireReported(DateOnly? on)
    {
        if (on is { } day && day < HireDate.AddDays(-60))
            throw new DomainException("employee.new_hire_date", "The day reported is long before the hire date.");
        NewHireReportedOn = on;
    }

    /// <summary>Notes the day the employee agreed to an electronic W-2, or clears it when they take the consent back.</summary>
    public void SetElectronicW2Consent(DateOnly? on) => ElectronicW2ConsentOn = on;

    /// <summary>
    /// The Treasury tipped occupation code (three digits, from the IRS list at IRS.gov/TippedOccupations) for W-2 box 14b,
    /// required once the employee reports tips (box 12 TP); "000" for work that isn't on the list. Null until set.
    /// </summary>
    public string? TipOccupationCode { get; private set; }

    public void SetTipOccupation(string? code)
    {
        var value = Text.Optional(code, 3, "employee.tip_occupation", "Tipped occupation code");
        TipOccupationCode = value is null || (value.Length == 3 && value.All(char.IsAsciiDigit)) ? value
            : throw new DomainException("employee.tip_occupation", "A tipped occupation code is three digits, from the IRS list (000 for work that isn't on it).");
    }

    /// <summary>The employee's age on December 31 of a year (for the catch-up limits); null without a birth date.</summary>
    public int? AgeAtEndOf(int year) => BirthDate is { } born ? year - born.Year : null;

    public static Employee Create(EmployeeDetails details)
    {
        var employee = new Employee { Id = Guid.CreateVersion7() };
        employee.Update(details);
        return employee;
    }

    public void Update(EmployeeDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        FirstName = Text.Optional(details.FirstName, MaxNameLength, "employee.name_too_long", "First name")
            ?? throw new DomainException("employee.first_name_required", "Enter the employee's first name.");
        LastName = Text.Optional(details.LastName, MaxNameLength, "employee.name_too_long", "Last name")
            ?? throw new DomainException("employee.last_name_required", "Enter the employee's last name.");
        Address = Text.Optional(details.Address, 300, "employee.address_too_long", "Address");
        Memo = Text.Optional(details.Memo, 500, "employee.memo_too_long", "Note");
        if (details.EndDate is { } end && end < details.HireDate)
            throw new DomainException("employee.dates", "The last day is before the hire date.");
        if (details.BirthDate is { } born && born >= details.HireDate)
            throw new DomainException("employee.birth_date", "The date of birth is on or after the hire date.");
        PayType = Enum.IsDefined(details.PayType) ? details.PayType : throw new DomainException("employee.pay_type", "Choose hourly or salary.");
        Frequency = Enum.IsDefined(details.Frequency) ? details.Frequency : throw new DomainException("employee.frequency", "Choose how often the employee is paid.");
        Rate = details.Rate > 0m && details.Rate <= Money.MaxAmount && decimal.Round(details.Rate, PayType == PayType.Hourly ? 4 : 2) == details.Rate
            ? details.Rate
            : throw new DomainException("employee.rate", PayType == PayType.Hourly ? "Enter the hourly rate, more than zero." : "Enter the yearly salary, more than zero, in cents.");
        DefaultHours = PayType == PayType.Salary || details.DefaultHours is null or 0m ? null
            : details.DefaultHours is > 0m and <= 400m && decimal.Round(details.DefaultHours.Value, 2) == details.DefaultHours ? details.DefaultHours
            : throw new DomainException("employee.default_hours", "Usual hours are between 0 and 400 a pay period.");
        var state = (details.WorkState ?? "").Trim().ToUpperInvariant();
        WorkState = state.Length == 2 && state.All(char.IsAsciiLetterUpper) ? state : throw new DomainException("employee.work_state", "Enter the state the employee works in as two letters, such as GA.");
        Email = global::OpenBook.Domain.Email.EmailAddresses.Normalize(details.Email, "Email", 1);
        WorkerId = details.WorkerId == Guid.Empty ? null : details.WorkerId;
        JobTitle = Text.Optional(details.JobTitle, 60, "employee.job_title_too_long", "Job title");
        CaresExempt = WorkState == PayrollStates.Washington && details.CaresExempt;
        (HireDate, EndDate, BirthDate, OvertimeExempt, ClassId) = (details.HireDate, details.EndDate, details.BirthDate, details.OvertimeExempt, details.ClassId);
    }

    /// <summary>Stores the number protected; null or blank clears it. <paramref name="protect"/> is the server's secret protector.</summary>
    public void SetSsn(string? ssn, Func<string, string> protect)
    {
        ArgumentNullException.ThrowIfNull(protect);
        var digits = new string((ssn ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0)
        {
            (ProtectedSsn, SsnLast4) = (null, null);
            return;
        }

        if (digits.Length != 9 || digits[..3] is "000" or "666" || digits[0] == '9' || digits[3..5] == "00" || digits[5..] == "0000")
            throw new DomainException("employee.ssn", "A Social Security number has nine digits, like 123-45-6789, and isn't one the SSA never issues.");
        (ProtectedSsn, SsnLast4) = (protect(digits), digits[5..]);
    }

    public void SetW4(W4Details? w4)
    {
        if (w4 is null)
        {
            HasW4 = false;
            W4ReceivedOn = null;
            return;
        }

        static decimal Yearly(decimal value, string what) =>
            value >= 0m && value <= Money.MaxAmount && decimal.Round(value, 2) == value ? value : throw new DomainException("employee.w4_amount", $"{what}: enter zero or more, in cents.");
        W4Version = Enum.IsDefined(w4.Version) ? w4.Version : throw new DomainException("employee.w4_version", "Choose which Form W-4.");
        FederalStatus = Enum.IsDefined(w4.Status) ? w4.Status : throw new DomainException("employee.w4_status", "Choose the W-4's filing status.");
        if (W4Version == W4Version.Before2020 && FederalStatus == FederalFilingStatus.HeadOfHousehold)
            throw new DomainException("employee.w4_status", "A 2019-or-earlier W-4 has single or married, not head of household.");
        W4Step3Credits = Yearly(w4.Step3Credits, "Step 3");
        W4Step4aOtherIncome = Yearly(w4.Step4aOtherIncome, "Step 4(a)");
        W4Step4bDeductions = Yearly(w4.Step4bDeductions, "Step 4(b)");
        W4ExtraPerPeriod = Yearly(w4.ExtraPerPeriod, "Extra withholding");
        W4Allowances = w4.Allowances is >= 0 and <= 99 ? w4.Allowances : throw new DomainException("employee.w4_allowances", "Allowances are between 0 and 99.");
        (HasW4, W4ReceivedOn, W4Step2, FederalExempt) = (true, w4.ReceivedOn, w4.Step2, w4.Exempt);
    }

    public void SetG4(G4Details? g4)
    {
        if (g4 is null)
        {
            HasG4 = false;
            G4ReceivedOn = null;
            return;
        }

        GeorgiaStatus = Enum.IsDefined(g4.Status) ? g4.Status : throw new DomainException("employee.g4_status", "Choose the G-4's filing status.");
        GeorgiaDependentAllowances = g4.DependentAllowances is >= 0 and <= 99 ? g4.DependentAllowances : throw new DomainException("employee.g4_allowances", "Allowances are between 0 and 99.");
        GeorgiaAdditionalAllowances = g4.AdditionalAllowances is >= 0 and <= 99 ? g4.AdditionalAllowances : throw new DomainException("employee.g4_allowances", "Allowances are between 0 and 99.");
        GeorgiaExtraPerPeriod = g4.ExtraPerPeriod >= 0m && g4.ExtraPerPeriod <= Money.MaxAmount && decimal.Round(g4.ExtraPerPeriod, 2) == g4.ExtraPerPeriod
            ? g4.ExtraPerPeriod : throw new DomainException("employee.g4_amount", "Extra Georgia withholding: enter zero or more, in cents.");
        (HasG4, G4ReceivedOn, GeorgiaExempt) = (true, g4.ReceivedOn, g4.Exempt);
    }

    /// <summary>Sets or clears the state certificate (NC-4) for a work state with income tax other than Georgia.</summary>
    public void SetStateW4(StateW4Details? certificate)
    {
        if (certificate is null)
        {
            HasStateW4 = false;
            StateW4ReceivedOn = null;
            return;
        }

        StateW4Status = Enum.IsDefined(certificate.Status) ? certificate.Status : throw new DomainException("employee.state_w4_status", "Choose the certificate's filing status.");
        StateW4Allowances = certificate.Allowances is >= 0 and <= 99 ? certificate.Allowances : throw new DomainException("employee.state_w4_allowances", "Allowances are between 0 and 99.");
        StateW4ExtraPerPeriod = certificate.ExtraPerPeriod >= 0m && certificate.ExtraPerPeriod <= Money.MaxAmount && decimal.Round(certificate.ExtraPerPeriod, 2) == certificate.ExtraPerPeriod
            ? certificate.ExtraPerPeriod : throw new DomainException("employee.state_w4_amount", "Extra state withholding: enter zero or more, in cents.");
        (HasStateW4, StateW4ReceivedOn, StateW4Exempt) = (true, certificate.ReceivedOn, certificate.Exempt);
    }

    /// <summary>The work state's income tax certificate as the calculator reads it, when it's a state with income tax other than Georgia (L10 P9); null elsewhere.</summary>
    public StateIncomeSetup? StateIncome => PayrollStates.FindIncomeTax(WorkState) is null ? null
        : HasStateW4 ? new StateIncomeSetup(WorkState, true, StateW4Status, StateW4Allowances, StateW4ExtraPerPeriod, StateW4Exempt)
        : new StateIncomeSetup(WorkState, false);

    /// <summary>The W-4 as the calculator reads it.</summary>
    public FederalSetup Federal => HasW4
        ? new FederalSetup(W4Version, FederalStatus, W4Step2, W4Step3Credits, W4Step4aOtherIncome, W4Step4bDeductions, W4ExtraPerPeriod, W4Allowances, FederalExempt)
        : FederalSetup.None;

    /// <summary>The G-4 as the calculator reads it; null for someone who doesn't work in Georgia.</summary>
    public GeorgiaSetup? Georgia => !WorksInGeorgia ? null
        : HasG4 ? new GeorgiaSetup(true, GeorgiaStatus, GeorgiaDependentAllowances, GeorgiaAdditionalAllowances, GeorgiaExtraPerPeriod, GeorgiaExempt)
        : GeorgiaSetup.None;

    /// <summary>The work state's setup for the calculator when it's one of the nine with no income tax; null elsewhere.</summary>
    public StateSetup? StateFor(StatePayrollSetup? setup) => !WorksInNoIncomeTaxState ? null
        : new StateSetup(WorkState, setup?.RatePercent, setup?.AssessmentPercent, setup?.LargeEmployer == true, CaresExempt);

    /// <summary>A salary's share for one paycheck, to the cent.</summary>
    public decimal SalaryPerPeriod => PayType == PayType.Salary ? decimal.Round(Rate / (int)Frequency, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Employed on at least one day of the period.</summary>
    public bool EmployedDuring(DateOnly start, DateOnly end) => HireDate <= end && (EndDate is not { } last || last >= start);

    /// <summary>
    /// A salary's pay for a period: the usual share when employed the whole period, otherwise that share for the weekdays
    /// (Monday to Friday) employed out of the period's weekdays, to the cent; 0 when not employed in it.
    /// </summary>
    public decimal SalaryFor(DateOnly start, DateOnly end)
    {
        if (PayType != PayType.Salary || !EmployedDuring(start, end))
            return 0m;
        var from = HireDate > start ? HireDate : start;
        var to = EndDate is { } last && last < end ? last : end;
        if (from == start && to == end)
            return SalaryPerPeriod;
        var all = Weekdays(start, end);
        return all == 0 ? 0m : decimal.Round(SalaryPerPeriod * Weekdays(from, to) / all, 2, MidpointRounding.AwayFromZero);
    }

    private static int Weekdays(DateOnly from, DateOnly to)
    {
        var days = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                days++;
        }

        return days;
    }

    /// <summary>
    /// The straight-time hourly rate overtime is worked from: the hourly rate, or a nonexempt salary over 2,080 hours a
    /// year (the salary is taken to pay for 40 hours a week).
    /// </summary>
    public decimal HourlyRate => PayType == PayType.Hourly ? Rate : Rate / 2080m;
}
