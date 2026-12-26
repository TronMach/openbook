using System.Globalization;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

public enum PaycheckStatus
{
    /// <summary>Worked out but not posted: can be changed, recalculated or discarded.</summary>
    Draft,

    /// <summary>Posted to the books (or, from before OpenBook, kept for the year's totals only).</summary>
    Approved,

    /// <summary>Reversed on its own date, or a draft discarded.</summary>
    Voided,
}

/// <summary>One line of a paycheck. <see cref="Calculated"/> is what OpenBook worked out, kept beside a typed <see cref="Amount"/> that overrides it.</summary>
public sealed class PaycheckLine
{
    private PaycheckLine() { }

    internal PaycheckLine(PayLineKind kind, decimal amount, decimal? calculated, decimal? hours, decimal? rate)
    {
        (Id, Kind, Amount, Calculated, Hours, Rate) = (Guid.CreateVersion7(), kind, amount, calculated, hours, rate);
    }

    /// <summary>A draft's lines are replaced whole each time it's worked out, so each has its own id.</summary>
    public Guid Id { get; private set; }

    public PayLineKind Kind { get; private set; }
    public decimal Amount { get; private set; }
    public decimal? Calculated { get; private set; }
    public decimal? Hours { get; private set; }
    public decimal? Rate { get; private set; }

    /// <summary>Typed over a calculated amount.</summary>
    public bool Overridden => Calculated is { } calculated && calculated != Amount;
}

/// <summary>
/// One employee's pay for one period (L10 P1/P2). A draft holds its earnings and the taxes worked out from them (any
/// of which can be typed over, the calculated figure kept beside it); approving posts one journal entry through the
/// posting engine and gives it the next number. A paycheck from before OpenBook (<see cref="IsHistory"/>) carries the
/// year's figures for the wage bases and the later forms but posts nothing, since those wages are already in the books.
/// Voided, never deleted: a posted one by a same-date reversal.
/// </summary>
public sealed class Paycheck
{
    public const string Source = "payroll.paycheck";
    public const int MaxMemoLength = 200;

    private readonly List<PaycheckLine> _lines = [];

    private Paycheck()
    {
        CreatedBy = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>0 until approved.</summary>
    public int Number { get; private set; }

    public Guid EmployeeId { get; private set; }
    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }
    public DateOnly PayDate { get; private set; }
    public PaycheckStatus Status { get; private set; }
    public bool IsHistory { get; private set; }
    public IReadOnlyList<PaycheckLine> Lines => _lines;

    public decimal FederalIncomeWages { get; private set; }
    public decimal SocialSecurityWages { get; private set; }
    public decimal MedicareWages { get; private set; }
    public decimal FutaWages { get; private set; }
    public decimal GeorgiaIncomeWages { get; private set; }
    public decimal GeorgiaSutaWages { get; private set; }

    /// <summary>The state the employee worked in when it was worked out (two letters); null on paychecks from before L10 P7, which were Georgia's.</summary>
    public string? WorkState { get; private set; }

    /// <summary>Unemployment wages in a state with no income tax, up to its wage base (L10 P7).</summary>
    public decimal StateUnemploymentWages { get; private set; }

    /// <summary>Washington paid leave wages (without tips), up to the cap.</summary>
    public decimal PaidLeaveWages { get; private set; }

    /// <summary>Wages for a state with income tax other than Georgia, the paycheck's work state (L10 P9): W-2 box 16.</summary>
    public decimal StateIncomeWages { get; private set; }

    /// <summary>Notes the state the paycheck is worked out for (the employee's work state now).</summary>
    public void ForState(string state)
    {
        EnsureDraft();
        WorkState = state is { Length: 2 } ? state : throw new DomainException("paycheck.state", "The work state is two letters.");
    }

    /// <summary>The part of <see cref="SocialSecurityWages"/> that is tips: W-2 box 7 and Form 941 line 5b, not box 3 or line 5a.</summary>
    public decimal SocialSecurityTips { get; private set; }

    /// <summary>
    /// The overtime premium the FLSA requires, the "half" of time and a half (on a weekly check, of the regular rate with
    /// the week's bonus and commission): W-2 box 12 TT from 2026. The whole overtime pay stays in the wages.
    /// </summary>
    public decimal QualifiedOvertime { get; private set; }

    /// <summary>Social Security on tips the pay couldn't cover: the employee owes it (W-2 box 12 A; Form 941 line 9).</summary>
    public decimal UncollectedSocialSecurity { get; private set; }

    /// <summary>Medicare on tips the pay couldn't cover (W-2 box 12 B; Form 941 line 9).</summary>
    public decimal UncollectedMedicare { get; private set; }

    /// <summary>The worksheet lines behind the amounts, as JSON, for "Show the math"; null when typed.</summary>
    public string? Steps { get; private set; }

    /// <summary>The tables used, or null when typed.</summary>
    public string? TablesUsed { get; private set; }

    /// <summary>What the calculation warned about, one a line.</summary>
    public string? Warnings { get; private set; }

    /// <summary>The pay run it was worked out on; null for a paycheck made on its own.</summary>
    public Guid? PayRunId { get; private set; }

    /// <summary>Its hours came from approved time sheets (<see cref="TimeSheetIds"/>), which stay locked while it's approved.</summary>
    public bool FromTimeSheets { get; private set; }

    /// <summary>The time sheets its hours came from, comma-separated; null when none.</summary>
    public string? TimeSheetIds { get; private set; }

    /// <summary>Days of earlier pay periods its hours include, because their time was approved after those periods were paid; comma-separated, null when none.</summary>
    public string? LateDays { get; private set; }

    /// <summary>The earlier days whose hours it pays (<see cref="LateDays"/>).</summary>
    public IReadOnlyList<DateOnly> Late =>
        LateDays is { } days ? [.. days.Split(',').Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture))] : [];

    /// <summary>The recorded time off it pays (<see cref="TimeOffTaken"/>), comma-separated; null when none, or when the hours were only typed.</summary>
    public string? TimeOffIds { get; private set; }

    public IReadOnlyList<Guid> TimeOffTaken =>
        TimeOffIds is { } ids ? [.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)] : [];

    /// <summary>Sick leave it earned, worked out when it was approved.</summary>
    public decimal SickEarnedHours { get; private set; }

    /// <summary>Vacation it earned, worked out when it was approved.</summary>
    public decimal VacationEarnedHours { get; private set; }

    /// <summary>The hours of time off on it.</summary>
    public TimeOffHours TimeOff => TimeOffHours.Of(kind => _lines.Where(l => l.Kind == PayLineKinds.For(kind)).Sum(l => l.Hours ?? 0m));

    /// <summary>The hours of sick leave or vacation it earned.</summary>
    public decimal Earned(TimeOffKind kind) => kind switch { TimeOffKind.Sick => SickEarnedHours, TimeOffKind.Vacation => VacationEarnedHours, _ => 0m };

    /// <summary>On a draft: which recorded days off it pays.</summary>
    public void PaysTimeOff(IReadOnlyCollection<Guid> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        EnsureDraft();
        TimeOffIds = taken.Count > 0 ? string.Join(',', taken.Order()) : null;
    }

    /// <summary>As it's approved: the hours its work earned.</summary>
    public void EarnsTimeOff(decimal sick, decimal vacation)
    {
        EnsureDraft();
        if (sick < 0m || vacation < 0m)
            throw new DomainException("time_off.earned", "A paycheck can't earn less than no hours.");
        (SickEarnedHours, VacationEarnedHours) = (sick, vacation);
    }

    /// <summary>The pay register it was brought in from (from before OpenBook only); null when typed or worked out.</summary>
    public Guid? PayRegisterImportId { get; private set; }

    /// <summary>When a positive pay file first told the bank of its check, and later of its void.</summary>
    public DateTimeOffset? PositivePaySentAt { get; private set; }

    public DateTimeOffset? PositivePayVoidSentAt { get; private set; }

    /// <summary>Records that a positive pay file carried this paycheck's check, or its void.</summary>
    public void MarkSentToBank(DateTimeOffset at, bool asVoid)
    {
        PositivePaySentAt ??= at.ToUniversalTime();
        if (asVoid)
            PositivePayVoidSentAt ??= at.ToUniversalTime();
    }

    /// <summary>Whether the next positive pay file should carry it: new, or void now and the bank doesn't know.</summary>
    public bool NeedsSendingToBank(bool isVoid) => isVoid ? PositivePaySentAt is not null && PositivePayVoidSentAt is null : PositivePaySentAt is null;

    /// <summary>When its check was last printed.</summary>
    public DateTimeOffset? PrintedAt { get; private set; }

    public Guid? BankAccountId { get; private set; }

    /// <summary>How the net pay leaves: decided on approval, by direct deposit when the employee's accounts are ready for the pay date.</summary>
    public PaidBy PaidBy { get; private set; }

    /// <summary>On a draft: pay this one by check even though the employee has direct deposit.</summary>
    public bool CheckThisTime { get; private set; }

    /// <summary>The direct deposits, as JSON (<see cref="Deposits"/>); null when paid by check.</summary>
    public string? DepositList { get; private set; }

    /// <summary>The bank file its direct deposit went in; null until then, and again if that file is withdrawn.</summary>
    public Guid? AchBatchId { get; private set; }

    /// <summary>Where the net pay went by direct deposit, as split when approved.</summary>
    public IReadOnlyList<PaycheckDeposit> Deposits => DirectDeposits.Parse(DepositList);

    public bool ByDirectDeposit => PaidBy == PaidBy.DirectDeposit;

    public string? CheckNumber { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public string? Memo { get; private set; }
    public string? VoidReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public string? ApprovedBy { get; private set; }

    public decimal Gross => _lines.Where(l => PayLineKinds.IsEarning(l.Kind)).Sum(l => l.Amount);

    public decimal EmployeeTaxes => _lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount);

    /// <summary>Deductions other than taxes: retirement, premiums, HSA, garnishments and the rest.</summary>
    public decimal Deductions => _lines.Where(l => PayLineKinds.IsDeduction(l.Kind)).Sum(l => l.Amount);

    public decimal EmployerTaxes => _lines.Where(l => PayLineKinds.IsEmployerTax(l.Kind)).Sum(l => l.Amount);

    /// <summary>What the employer pays into the employee's plans beside the pay: not wages.</summary>
    public decimal EmployerContributions => _lines.Where(l => PayLineKinds.IsEmployerContribution(l.Kind)).Sum(l => l.Amount);

    /// <summary>Reported cash tips: in the gross for the taxes, but the employee already has them.</summary>
    public decimal CashTips => Amount(PayLineKind.CashTips);

    /// <summary>All reported tips, cash and card: W-2 box 12 TP from 2026.</summary>
    public decimal Tips => _lines.Where(l => PayLineKinds.IsTip(l.Kind)).Sum(l => l.Amount);

    public decimal Net => Gross - CashTips - EmployeeTaxes - Deductions;

    public decimal Amount(PayLineKind kind) => _lines.Where(l => l.Kind == kind).Sum(l => l.Amount);

    /// <summary>Counted in the year's totals: approved, posted or from before OpenBook.</summary>
    public bool Counts => Status == PaycheckStatus.Approved;

    public bool AnyOverridden => _lines.Any(l => l.Overridden);

    public static Paycheck Create(Guid employeeId, DateOnly periodStart, DateOnly periodEnd, DateOnly payDate, bool isHistory, string? memo, DateTimeOffset now, string actor,
        Guid? payRunId = null, Guid? payRegisterImportId = null)
    {
        if (employeeId == Guid.Empty)
            throw new DomainException("paycheck.employee_required", "Choose the employee.");
        var paycheck = new Paycheck
        {
            Id = Guid.CreateVersion7(),
            EmployeeId = employeeId,
            IsHistory = isHistory,
            PayRunId = isHistory ? null : payRunId,
            PayRegisterImportId = isHistory ? payRegisterImportId : null,
            Status = PaycheckStatus.Draft,
            CreatedAt = now.ToUniversalTime(),
            CreatedBy = actor,
        };
        paycheck.SetPeriod(periodStart, periodEnd, payDate, memo);
        return paycheck;
    }

    public void SetPeriod(DateOnly periodStart, DateOnly periodEnd, DateOnly payDate, string? memo)
    {
        EnsureDraft();
        if (periodEnd < periodStart)
            throw new DomainException("paycheck.period", "The pay period ends before it starts.");
        // A paycheck from before OpenBook may sum up several (a quarter's or the year's pay so far), within one year.
        if (IsHistory ? periodStart.Year != periodEnd.Year : periodEnd.DayNumber - periodStart.DayNumber > 31)
            throw new DomainException("paycheck.period_long", IsHistory ? "A paycheck from before OpenBook covers part of one year." : "A pay period is a month at most.");
        if (payDate < periodStart)
            throw new DomainException("paycheck.pay_date", "The pay date is before the pay period starts.");
        (PeriodStart, PeriodEnd, PayDate) = (periodStart, periodEnd, payDate);
        Memo = Text.Optional(memo, MaxMemoLength, "paycheck.memo_too_long", "Memo");
    }

    /// <summary>
    /// Earnings and the calculated taxes. A tax in <paramref name="typed"/> keeps the typed amount, the calculated one
    /// beside it; a tax the calculation left out but that was typed is kept as typed.
    /// </summary>
    /// <remarks>
    /// A deduction typed over the employee's usual amount comes in already in <paramref name="result"/> (it changes the
    /// taxable wages), with the usual amount in <see cref="PayResult.Planned"/>, which is kept as the calculated one.
    /// Regular pay, a salary or overtime typed over comes in <paramref name="earnings"/>, with what the hours and rate come
    /// to in <paramref name="usual"/>.
    /// </remarks>
    public void Calculated(IReadOnlyList<(PayLineKind Kind, decimal Amount, decimal? Hours, decimal? Rate)> earnings, PayResult result,
        IReadOnlyDictionary<PayLineKind, decimal> typed, string steps, decimal qualifiedOvertime = 0m,
        IReadOnlyDictionary<PayLineKind, decimal>? usual = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(typed);
        EnsureDraft();
        var lines = new List<PaycheckLine>();
        foreach (var e in earnings.Where(e => e.Amount != 0m))
            lines.Add(new PaycheckLine(e.Kind, Cents(e.Amount, PayLineKinds.Label(e.Kind)), usual is not null && usual.TryGetValue(e.Kind, out var share) ? share : null, e.Hours, e.Rate));
        foreach (var kind in Enum.GetValues<PayLineKind>().Where(k => !PayLineKinds.IsEarning(k)))
        {
            var calculated = result.Planned is { } planned && planned.TryGetValue(kind, out var plan) ? plan : result.Amount(kind);
            var amount = PayLineKinds.IsBenefit(kind) ? result.Amount(kind)
                : typed.TryGetValue(kind, out var t) ? Cents(t, PayLineKinds.Label(kind)) : calculated;
            if (amount != 0m || calculated != 0m)
                lines.Add(new PaycheckLine(kind, Cents(amount, PayLineKinds.Label(kind)), calculated, null, null));
        }

        SetLines(lines);
        SetTaxable(result.Taxable);
        QualifiedOvertime = Cents(qualifiedOvertime, "Qualified overtime");
        // Typed taxes replace what was worked out, the uncollected part with them.
        (UncollectedSocialSecurity, UncollectedMedicare) = (typed.ContainsKey(PayLineKind.SocialSecurity) ? 0m : result.UncollectedSocialSecurity,
            typed.ContainsKey(PayLineKind.Medicare) ? 0m : result.UncollectedMedicare);
        (Steps, TablesUsed) = (steps, result.TablesUsed);
        Warnings = result.Warnings.Count == 0 ? null : string.Join('\n', result.Warnings);
    }

    /// <summary>
    /// Whether another working out of the same paycheck comes to the same money: every line, every wage a tax was on, and
    /// the state. Not the worksheet, the tables' names or the warnings.
    /// </summary>
    public bool SameFiguresAs(Paycheck other)
    {
        ArgumentNullException.ThrowIfNull(other);
        static Dictionary<PayLineKind, decimal> Amounts(Paycheck p) => p._lines.GroupBy(l => l.Kind).Select(g => (g.Key, Amount: g.Sum(l => l.Amount)))
            .Where(l => l.Amount != 0m).ToDictionary(l => l.Key, l => l.Amount);
        static TaxableWages Wages(Paycheck p) => new(p.FederalIncomeWages, p.SocialSecurityWages, p.MedicareWages, p.FutaWages, p.GeorgiaIncomeWages, p.GeorgiaSutaWages,
            p.SocialSecurityTips, p.StateUnemploymentWages, p.PaidLeaveWages, p.StateIncomeWages);
        // Paychecks from before L10 P7 name no state: they were Georgia's.
        static string State(Paycheck p) => p.WorkState ?? "GA";
        var (mine, theirs) = (Amounts(this), Amounts(other));
        return State(this) == State(other) && Wages(this) == Wages(other) && mine.Count == theirs.Count
            && mine.All(l => theirs.TryGetValue(l.Key, out var amount) && amount == l.Value);
    }

    /// <summary>Every line typed (a paycheck from before OpenBook, or one OpenBook can't calculate), with the wages each tax was on.</summary>
    public void Typed(IReadOnlyList<(PayLineKind Kind, decimal Amount, decimal? Hours, decimal? Rate)> lines, TaxableWages taxable, decimal qualifiedOvertime = 0m)
    {
        ArgumentNullException.ThrowIfNull(taxable);
        EnsureDraft();
        SetLines([.. lines.Where(l => l.Amount != 0m).Select(l => new PaycheckLine(l.Kind, Cents(l.Amount, PayLineKinds.Label(l.Kind)), null, l.Hours, l.Rate))]);
        SetTaxable(taxable);
        QualifiedOvertime = Cents(qualifiedOvertime, "Qualified overtime");
        (UncollectedSocialSecurity, UncollectedMedicare) = (0m, 0m);
        (Steps, TablesUsed, Warnings) = (null, null, null);
    }

    /// <summary>Where the hours came from: approved time sheets (locked once it's approved), or typed.</summary>
    /// <param name="late">Days before the pay period among them, approved too late for their own.</param>
    public void HoursFrom(IReadOnlyCollection<Guid>? timeSheets, IReadOnlyCollection<DateOnly>? late = null)
    {
        EnsureDraft();
        FromTimeSheets = timeSheets is not null;
        TimeSheetIds = timeSheets is { Count: > 0 } ? string.Join(',', timeSheets.Order()) : null;
        LateDays = timeSheets is not null && late is { Count: > 0 } ? string.Join(',', late.Order().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))) : null;
    }

    /// <summary>The time sheets its hours came from.</summary>
    public IReadOnlyList<Guid> TimeSheets =>
        TimeSheetIds is { } ids ? [.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)] : [];

    /// <summary>The check was printed, with this number when it had none.</summary>
    public void Printed(string? number, DateTimeOffset now)
    {
        if (Status != PaycheckStatus.Approved || IsHistory)
            throw new DomainException("paycheck.not_printable", "Only an approved paycheck that was posted can be printed as a check.");
        if (ByDirectDeposit)
            throw new DomainException("paycheck.direct_deposit", "This paycheck is paid by direct deposit, so there's no check to print.");
        if (CheckNumber is null && number is not null)
            CheckNumber = Text.Optional(number, 20, "paycheck.check_number_too_long", "Check number");
        PrintedAt = now.ToUniversalTime();
    }

    /// <summary>On a draft: pay it by check this time, or by direct deposit again when the employee has it.</summary>
    public void PayByCheckThisTime(bool check)
    {
        EnsureDraft();
        CheckThisTime = check;
    }

    /// <summary>Its direct deposit went in a bank file.</summary>
    public void InBankFile(Guid batchId)
    {
        if (!ByDirectDeposit || Status != PaycheckStatus.Approved)
            throw new DomainException("paycheck.not_direct_deposit", "Only an approved paycheck paid by direct deposit goes in a bank file.");
        if (AchBatchId is not null)
            throw new DomainException("paycheck.in_bank_file", "This paycheck is already in a bank file.");
        AchBatchId = batchId;
    }

    /// <summary>An account the bank sent a deposit back from was corrected before this paycheck's went in a file: its deposit names the account as it is now.</summary>
    public void DepositAccountCorrected(EmployeeBankAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (AchBatchId is not null)
            throw new DomainException("paycheck.in_bank_file", "This paycheck is already in a bank file.");
        DepositList = DirectDeposits.Serialize([.. Deposits.Select(d => d.AccountId == account.Id ? d with { Last4 = account.AccountLast4, Kind = account.Kind } : d)]);
    }

    /// <summary>Its bank file was withdrawn: it can go in another.</summary>
    public void BankFileWithdrawn() => AchBatchId = null;

    /// <summary>Approved and posted: the entry the posting engine staged, and how the net pay leaves (<paramref name="deposits"/> when by direct deposit).</summary>
    public void Approve(int number, Guid? journalEntryId, Guid? bankAccountId, string? checkNumber, DateTimeOffset now, string actor,
        IReadOnlyList<PaycheckDeposit>? deposits = null)
    {
        EnsureDraft();
        if (Gross <= 0m)
            throw new DomainException("paycheck.nothing", "This paycheck has no pay on it.");
        if (!IsHistory && (journalEntryId is null || bankAccountId is null))
            throw new DomainException("paycheck.bank_required", "Choose the bank account the pay comes out of.");
        Number = number > 0 ? number : throw new DomainException("paycheck.number", "A paycheck number is more than zero.");
        (JournalEntryId, BankAccountId) = (journalEntryId, bankAccountId);
        if (deposits is { Count: > 0 })
        {
            if (IsHistory || deposits.Sum(d => d.Amount) != Net || checkNumber is not null)
                throw new DomainException("paycheck.deposits", "A direct deposit pays the whole net pay of a posted paycheck, with no check.");
            (PaidBy, DepositList) = (PaidBy.DirectDeposit, DirectDeposits.Serialize(deposits));
        }
        else
            (PaidBy, DepositList) = (PaidBy.Check, null);

        CheckNumber = Text.Optional(checkNumber, 20, "paycheck.check_number_too_long", "Check number");
        (Status, ApprovedAt, ApprovedBy) = (PaycheckStatus.Approved, now.ToUniversalTime(), actor);
    }

    public void Void(string reason)
    {
        if (Status == PaycheckStatus.Voided)
            throw new DomainException("paycheck.voided", "This paycheck is already voided.");
        if (AchBatchId is not null)
            throw new DomainException("paycheck.in_bank_file",
                "This paycheck's direct deposit is in a bank file. If the bank never got the file, withdraw the file first; if it did, the pay has gone to the employee and is put right on a later paycheck.");
        Status = PaycheckStatus.Voided;
        VoidReason = Text.Optional(reason, 200, "paycheck.void_reason_too_long", "Reason") ?? (JournalEntryId is null ? "Discarded" : "Voided");
    }

    private void SetTaxable(TaxableWages t)
    {
        foreach (var value in new[] { t.FederalIncome, t.SocialSecurity, t.Medicare, t.Futa, t.GeorgiaIncome, t.GeorgiaSuta, t.SocialSecurityTips, t.StateUnemployment, t.PaidLeave, t.StateIncome })
            Cents(value, "Taxable wages");
        if (t.SocialSecurityTips > t.SocialSecurity)
            throw new DomainException("paycheck.tips_wages", "Social Security tips can't be more than the Social Security wages.");
        (FederalIncomeWages, SocialSecurityWages, MedicareWages, FutaWages, GeorgiaIncomeWages, GeorgiaSutaWages, SocialSecurityTips) =
            (t.FederalIncome, t.SocialSecurity, t.Medicare, t.Futa, t.GeorgiaIncome, t.GeorgiaSuta, t.SocialSecurityTips);
        (StateUnemploymentWages, PaidLeaveWages, StateIncomeWages) = (t.StateUnemployment, t.PaidLeave, t.StateIncome);
    }

    /// <summary>Puts the new lines in place of the old ones; refused when they take more than the pay, with the old ones left as they were.</summary>
    private void SetLines(List<PaycheckLine> lines)
    {
        var gross = lines.Where(l => PayLineKinds.IsEarning(l.Kind)).Sum(l => l.Amount);
        var cashTips = lines.Where(l => l.Kind == PayLineKind.CashTips).Sum(l => l.Amount);
        var taken = lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind) || PayLineKinds.IsDeduction(l.Kind)).Sum(l => l.Amount);
        if (gross - cashTips - taken < 0m)
        {
            throw new DomainException("paycheck.net_negative", cashTips > 0m
                ? $"Taxes and deductions of {taken:N2} are more than the pay of {gross - cashTips:N2} (the cash tips are already the employee's). Lower a typed tax or a deduction."
                : $"Taxes and deductions of {taken:N2} are more than the gross pay of {gross:N2}.");
        }

        _lines.Clear();
        _lines.AddRange(lines);
    }

    private void EnsureDraft()
    {
        if (Status != PaycheckStatus.Draft)
            throw new DomainException("paycheck.not_draft", "Only a draft paycheck can be changed. Void it and make a new one.");
    }

    private static decimal Cents(decimal amount, string what) =>
        amount >= 0m && amount <= Money.MaxAmount && decimal.Round(amount, 2) == amount
            ? amount
            : throw new DomainException("paycheck.amount", $"{what}: enter zero or more, in cents.");
}

/// <summary>
/// Payroll's settings (one row): the company's Georgia unemployment rate and the accounts paychecks post to, made the
/// first time they're needed. The switch that turns payroll on is <c>Company.UsesPayroll</c>.
/// </summary>
public sealed class PayrollSettings
{
    /// <summary>A new Georgia employer's rate through 2026 (2.64%), until the company types its own from the DOL-626 notice; see <see cref="SutaPercentFor"/> for later years.</summary>
    public const decimal NewEmployerSutaPercent = 2.64m;

    private PayrollSettings() { }

    public Guid Id { get; private set; }

    /// <summary>Employees with a sign-in can see their own pay stubs and time off (<c>/my-pay</c>). Off until an admin turns it on.</summary>
    public bool OwnPayOn { get; private set; }

    /// <summary>The latest year whose W-2s employees see there; null for none. Set once they're checked, since a W-2 can change until then.</summary>
    public int? W2sShownThrough { get; private set; }

    public void SetOwnPay(bool on) => OwnPayOn = on;

    public void ShowW2s(int? through) => W2sShownThrough = through;

    /// <summary>The company's Georgia unemployment rate, in percent, from its yearly DOL-626 notice.</summary>
    public decimal SutaPercent { get; private set; }

    /// <summary>The year <see cref="SutaPercent"/> was set for, so January can remind someone to update it.</summary>
    public int? SutaYear { get; private set; }

    /// <summary>Nobody has typed a Georgia rate: a new employer's is used, which the law changes from 2027. A typed one is never changed.</summary>
    private bool UsesNewEmployerSuta => SutaYear is null && SutaPercent == NewEmployerSutaPercent;

    /// <summary>The Georgia unemployment rate for wages paid in <paramref name="year"/>: the company's own, or that year's new employer rate until it types one.</summary>
    public decimal SutaPercentFor(int year) => UsesNewEmployerSuta ? PayrollTables.GeorgiaTableFor(year).NewEmployerPercentIn(year) : SutaPercent;

    /// <summary>
    /// What to say when no rate for <paramref name="year"/> has been typed yet: the rate is an earlier year's, or (once the
    /// administrative assessment has ended) has no year. Null when there's nothing to say.
    /// </summary>
    public string? SutaWarning(int year)
    {
        var table = PayrollTables.GeorgiaTableFor(year);
        var ended = table.AssessmentEndedBefore(year);
        if (SutaYear >= year || SutaYear is null && !ended)
            return null;
        var rate = SutaPercentFor(year).ToString("0.####", CultureInfo.CurrentCulture);
        var text = UsesNewEmployerSuta ? $"No Georgia unemployment rate for {year} is typed in Payroll settings, so a new employer's {rate}% is used."
            : SutaYear is { } typed ? $"The Georgia unemployment rate in Payroll settings, {rate}%, is for {typed}, not {year}."
            : $"Payroll settings doesn't say which year your Georgia unemployment rate of {rate}% is for.";
        text += $" Type the rate from your {year} DOL-626 notice there.";
        if (ended)
        {
            text += $" Under current law the {table.SutaAssessmentPercent}% administrative assessment ended {table.SutaAssessmentThrough:MMMM d, yyyy}, so it's no longer added; check the {year} rate notice from the Georgia Department of Labor.";
            if (!UsesNewEmployerSuta && SutaPercent == table.SutaNewEmployerPercent)
                text += $" If yours is the new employer rate, it's {table.NewEmployerPercentIn(year)}% now.";
        }

        return text;
    }

    public Guid? WagesAccountId { get; private set; }
    public Guid? EmployerTaxesAccountId { get; private set; }
    public Guid? FederalWithholdingAccountId { get; private set; }
    public Guid? FicaAccountId { get; private set; }
    public Guid? FutaAccountId { get; private set; }
    public Guid? GeorgiaWithholdingAccountId { get; private set; }
    public Guid? GeorgiaSutaAccountId { get; private set; }

    /// <summary>The day the FLSA workweek starts on, for overtime over 40 hours a week. Monday until set, like time sheets.</summary>
    public DayOfWeek WorkweekStart { get; private set; } = DayOfWeek.Monday;

    /// <summary>The federal deposit schedule for Form 941 taxes, from the July-to-June lookback (Pub 15 section 11). Monthly for a new employer.</summary>
    public DepositSchedule FederalSchedule { get; private set; } = DepositSchedule.Monthly;

    /// <summary>Georgia's withholding payer type, as the Department of Revenue assigned it.</summary>
    public GeorgiaPayer GeorgiaPayer { get; private set; } = GeorgiaPayer.Monthly;

    /// <summary>The Georgia withholding number on the G-7 (the Department of Revenue's).</summary>
    public string? GeorgiaWithholdingId { get; private set; }

    /// <summary>The Georgia Department of Labor employer account number on the DOL-4.</summary>
    public string? GeorgiaDolAccount { get; private set; }

    /// <summary>The W-2 file's contact: who the Social Security Administration and Georgia write to about it.</summary>
    public string? W2ContactName { get; private set; }

    public string? W2ContactPhone { get; private set; }
    public string? W2ContactEmail { get; private set; }

    /// <summary>The eight-character user ID of the person who uploads the file in SSA's Business Services Online (the file's RA record).</summary>
    public string? BsoUserId { get; private set; }

    /// <summary>
    /// The W-2 file's kind of employer (EFW2 RE record): N none of these (most businesses), T a 501(c) nonprofit that isn't
    /// a government, S a state or local government, Y a state or local 501(c), F federal.
    /// </summary>
    public char KindOfEmployer { get; private set; } = 'N';

    public const string KindsOfEmployer = "NTSYF";

    /// <summary>
    /// A section 501(c)(3) organization owes no federal unemployment tax and files no Form 940 (Form 940 instructions,
    /// "Who must file"). Other nonprofits owe it, so this isn't taken from <see cref="KindOfEmployer"/>.
    /// </summary>
    public bool FutaExempt { get; private set; }

    /// <summary>Form 941 line 18: hires only for part of the year, so quarters without wages need no return.</summary>
    public bool SeasonalEmployer { get; private set; }

    /// <summary>Form 941 line 17: the last day wages were paid, once the business has stopped paying them; no return is due for later quarters.</summary>
    public DateOnly? WagesStoppedOn { get; private set; }

    public void SetEmployerFacts(bool futaExempt, bool seasonal, DateOnly? wagesStoppedOn) =>
        (FutaExempt, SeasonalEmployer, WagesStoppedOn) = (futaExempt, seasonal, wagesStoppedOn);

    /// <summary>When someone looked at the comparison with the old payroll service and accepted it; until then payroll says it's a preview.</summary>
    public DateOnly? ComparedOn { get; private set; }

    public string? ComparedBy { get; private set; }

    public void SetCompared(DateOnly? on, string? by) => (ComparedOn, ComparedBy) = (on, on is null ? null : Text.Optional(by, 100, "payroll.compared_by", "Name"));

    public static PayrollSettings Create() => new() { Id = Guid.CreateVersion7(), SutaPercent = NewEmployerSutaPercent, WorkweekStart = DayOfWeek.Monday };

    public void SetWorkweek(DayOfWeek start) =>
        WorkweekStart = Enum.IsDefined(start) ? start : throw new DomainException("payroll.workweek", "Choose the day the workweek starts on.");

    public void SetFilingDetails(DepositSchedule federal, GeorgiaPayer georgia, string? georgiaWithholdingId, string? georgiaDolAccount)
    {
        FederalSchedule = Enum.IsDefined(federal) ? federal : throw new DomainException("payroll.deposit_schedule", "Choose the federal deposit schedule.");
        GeorgiaPayer = Enum.IsDefined(georgia) ? georgia : throw new DomainException("payroll.georgia_payer", "Choose how often Georgia withholding is paid.");
        GeorgiaWithholdingId = Text.Optional(georgiaWithholdingId, 20, "payroll.georgia_id_too_long", "Georgia withholding number");
        GeorgiaDolAccount = Text.Optional(georgiaDolAccount, 20, "payroll.georgia_dol_too_long", "Georgia DOL account number");
    }

    public void SetW2Details(string? contactName, string? contactPhone, string? contactEmail, string? bsoUserId, char kindOfEmployer)
    {
        W2ContactName = Text.Optional(contactName, 27, "payroll.w2_contact_too_long", "Contact name");
        var phone = new string([.. (contactPhone ?? "").Where(char.IsAsciiDigit)]);
        W2ContactPhone = phone.Length == 0 ? null : phone.Length is >= 10 and <= 15 ? phone
            : throw new DomainException("payroll.w2_phone", "Enter the contact's phone number with its area code.");
        var email = Text.Optional(contactEmail, 40, "payroll.w2_email_too_long", "Contact email");
        W2ContactEmail = email is null || (email.Contains('@', StringComparison.Ordinal) && !email.Contains(' ', StringComparison.Ordinal)) ? email
            : throw new DomainException("payroll.w2_email", "Enter the contact's email address.");
        var user = Text.Optional(bsoUserId, 8, "payroll.bso_user_too_long", "BSO user ID")?.ToUpperInvariant();
        BsoUserId = user is null || (user.Length == 8 && user.All(char.IsAsciiLetterOrDigit)) ? user
            : throw new DomainException("payroll.bso_user", "A Business Services Online user ID is eight letters and numbers.");
        KindOfEmployer = KindsOfEmployer.Contains(char.ToUpperInvariant(kindOfEmployer), StringComparison.Ordinal) ? char.ToUpperInvariant(kindOfEmployer)
            : throw new DomainException("payroll.kind_of_employer", "Choose the kind of employer.");
    }

    /// <summary>The business's name control as the IRS keeps it with the EIN (the EIN letter, CP 575), for IRS e-file (L10 P8).</summary>
    public string? EfileNameControl { get; private set; }

    /// <summary>The IRS software ID for the tax year, given to a registered e-file software developer once its tests pass.</summary>
    public string? EfileSoftwareId { get; private set; }

    /// <summary>Who signs the e-filed returns' Form 8453-EMP, their title and daytime phone (941 and 940 Part 5).</summary>
    public string? EfileSignerName { get; private set; }

    public string? EfileSignerTitle { get; private set; }
    public string? EfileSignerPhone { get; private set; }

    /// <summary>The six-digit number the IRS gives an authorized e-file provider; each submission's number starts with it.</summary>
    public string? EfileEfin { get; private set; }

    /// <summary>The five-digit number of the one who sends returns to the IRS (a transmitter); needed only for the file its web page takes.</summary>
    public string? EfileEtin { get; private set; }

    /// <summary>How many submission packages were made: the last seven digits of the newest one's number.</summary>
    public int EfileSubmissions { get; private set; }

    public void SetTransmitter(string? efin, string? etin)
    {
        var provider = Text.Optional(efin, 6, "payroll.efin", "EFIN");
        EfileEfin = provider is null || MefPackage.IsEfin(provider) ? provider : throw new DomainException("payroll.efin", "An EFIN is six digits, from the IRS's e-file application.");
        var transmitter = Text.Optional(etin, 5, "payroll.etin", "ETIN");
        EfileEtin = transmitter is null || MefPackage.IsEtin(transmitter) ? transmitter : throw new DomainException("payroll.etin", "An ETIN is five digits, from the IRS's e-file application.");
    }

    /// <summary>The next package's count; never used twice, so no two submissions share a number.</summary>
    public int NextSubmission() => ++EfileSubmissions;

    public void SetEfileDetails(string? nameControl, string? softwareId, string? signerName, string? signerTitle, string? signerPhone)
    {
        var control = Text.Optional(nameControl, 4, "payroll.name_control_too_long", "Name control")?.ToUpperInvariant();
        EfileNameControl = control is null || Mef94x.IsNameControl(control) ? control
            : throw new DomainException("payroll.name_control", "A name control is one to four letters, numbers, ampersands or hyphens, as on the IRS's EIN letter.");
        var software = Text.Optional(softwareId, 8, "payroll.software_id_too_long", "Software ID");
        EfileSoftwareId = software is null || Mef94x.IsSoftwareId(software) ? software
            : throw new DomainException("payroll.software_id", "An IRS software ID is eight digits.");
        EfileSignerName = Text.Optional(signerName, 35, "payroll.signer_too_long", "Signer's name");
        EfileSignerTitle = Text.Optional(signerTitle, 35, "payroll.signer_title_too_long", "Signer's title");
        var phone = new string([.. (signerPhone ?? "").Where(char.IsAsciiDigit)]);
        EfileSignerPhone = phone.Length == 0 ? null : phone.Length == 10 ? phone
            : throw new DomainException("payroll.signer_phone", "Enter the signer's 10-digit daytime phone number with its area code.");
    }

    public void SetSuta(decimal percent, int? year)
    {
        SutaPercent = percent is >= 0m and <= 15m && decimal.Round(percent, 4) == percent
            ? percent : throw new DomainException("payroll.suta_rate", "Georgia's unemployment rate is a percent between 0 and 15, with up to four decimals.");
        SutaYear = year is null or (>= 2000 and <= 2100) ? year : throw new DomainException("payroll.suta_year", "Enter the year the rate is for.");
    }

    /// <summary>Net pay approved for direct deposit and not yet sent to the bank in a file (an other current liability).</summary>
    public Guid? NetPayClearingAccountId { get; private set; }

    public void SetNetPayClearing(Guid account) => NetPayClearingAccountId = account;

    public void SetAccounts(Guid wages, Guid employerTaxes, Guid federal, Guid fica, Guid futa, Guid georgia, Guid georgiaSuta) =>
        (WagesAccountId, EmployerTaxesAccountId, FederalWithholdingAccountId, FicaAccountId, FutaAccountId, GeorgiaWithholdingAccountId, GeorgiaSutaAccountId) =
            (wages, employerTaxes, federal, fica, futa, georgia, georgiaSuta);

    /// <summary>The accounts deductions, employer contributions and card tips post to, each made the first time a paycheck needs it (L10 P6).</summary>
    public Guid? BenefitsExpenseAccountId { get; private set; }

    public Guid? RetirementPayableAccountId { get; private set; }
    public Guid? HealthPayableAccountId { get; private set; }
    public Guid? HsaPayableAccountId { get; private set; }
    public Guid? GarnishmentsPayableAccountId { get; private set; }
    public Guid? OtherDeductionsPayableAccountId { get; private set; }

    /// <summary>Card tips taken from customers and owed to the staff until paid on a paycheck (an other current liability).</summary>
    public Guid? TipsOwedAccountId { get; private set; }

    /// <summary>Show the cost of health coverage on W-2s (box 12 DD): optional for an employer that filed fewer than 250 W-2s the year before.</summary>
    public bool ReportHealthCoverage { get; private set; }

    public void SetReportHealthCoverage(bool report) => ReportHealthCoverage = report;

    public Guid? AccountFor(BenefitAccount which) => which switch
    {
        BenefitAccount.BenefitsExpense => BenefitsExpenseAccountId,
        BenefitAccount.RetirementPayable => RetirementPayableAccountId,
        BenefitAccount.HealthPayable => HealthPayableAccountId,
        BenefitAccount.HsaPayable => HsaPayableAccountId,
        BenefitAccount.GarnishmentsPayable => GarnishmentsPayableAccountId,
        BenefitAccount.OtherDeductionsPayable => OtherDeductionsPayableAccountId,
        BenefitAccount.TipsOwed => TipsOwedAccountId,
        _ => throw new ArgumentOutOfRangeException(nameof(which)),
    };

    public void SetAccount(BenefitAccount which, Guid id)
    {
        switch (which)
        {
            case BenefitAccount.BenefitsExpense: BenefitsExpenseAccountId = id; break;
            case BenefitAccount.RetirementPayable: RetirementPayableAccountId = id; break;
            case BenefitAccount.HealthPayable: HealthPayableAccountId = id; break;
            case BenefitAccount.HsaPayable: HsaPayableAccountId = id; break;
            case BenefitAccount.GarnishmentsPayable: GarnishmentsPayableAccountId = id; break;
            case BenefitAccount.OtherDeductionsPayable: OtherDeductionsPayableAccountId = id; break;
            case BenefitAccount.TipsOwed: TipsOwedAccountId = id; break;
            default: throw new ArgumentOutOfRangeException(nameof(which));
        }
    }

    public bool HasAccounts => WagesAccountId is not null && EmployerTaxesAccountId is not null && FederalWithholdingAccountId is not null && FicaAccountId is not null
        && FutaAccountId is not null && GeorgiaWithholdingAccountId is not null && GeorgiaSutaAccountId is not null;
}

/// <summary>The accounts payroll's deductions, employer contributions and card tips post to (L10 P6).</summary>
public enum BenefitAccount
{
    BenefitsExpense,
    RetirementPayable,
    HealthPayable,
    HsaPayable,
    GarnishmentsPayable,
    OtherDeductionsPayable,
    TipsOwed,
}

public static class BenefitAccounts
{
    /// <summary>Where a deduction or employer contribution is owed (the employer's share is also an expense), or card tips are taken from.</summary>
    public static BenefitAccount PayableFor(PayLineKind kind) => kind switch
    {
        PayLineKind.Retirement401k or PayLineKind.Retirement403b or PayLineKind.Roth401k or PayLineKind.Roth403b or PayLineKind.EmployerRetirement => BenefitAccount.RetirementPayable,
        PayLineKind.HealthPremium or PayLineKind.EmployerHealth => BenefitAccount.HealthPayable,
        PayLineKind.HsaContribution or PayLineKind.EmployerHsa => BenefitAccount.HsaPayable,
        PayLineKind.Garnishment => BenefitAccount.GarnishmentsPayable,
        PayLineKind.AfterTaxDeduction => BenefitAccount.OtherDeductionsPayable,
        PayLineKind.ChargedTips => BenefitAccount.TipsOwed,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a deduction, employer contribution or card tips."),
    };
}

