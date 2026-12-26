using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;

namespace OpenBook.Domain.Payroll;

/// <summary>
/// Payroll taxes paid to an agency for a deposit period: the business pays through EFTPS, the Georgia Tax Center or the
/// DOL's Employer Portal, and records it here. It debits the agency's payable accounts and credits the bank. One made
/// <see cref="Outside"/> OpenBook (a previous payroll service's deposit for paychecks from before OpenBook) posts nothing
/// and only counts on the returns. Voided, never edited.
/// </summary>
public sealed class PayrollPayment
{
    public const string Source = "payroll.payment";
    public const int MaxReferenceLength = 60;

    private PayrollPayment()
    {
        CreatedBy = string.Empty;
    }

    public Guid Id { get; private set; }
    public PayrollAgency Agency { get; private set; }

    /// <summary>The first and last day of the deposit period it pays for: in one quarter, or for FUTA one year.</summary>
    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }

    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public bool Outside { get; private set; }
    public Guid? BankAccountId { get; private set; }
    public Guid? JournalEntryId { get; private set; }

    /// <summary>The EFTPS or Georgia confirmation number.</summary>
    public string? Reference { get; private set; }
    public string? Memo { get; private set; }
    public DocumentStatus Status { get; private set; }
    public string? VoidReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; }

    public bool Counts => Status == DocumentStatus.Posted;

    public static PayrollPayment Create(
        Guid id, PayrollAgency agency, DateOnly periodStart, DateOnly periodEnd, DateOnly date, decimal amount, bool outside, Guid? bankAccountId,
        Guid? journalEntryId, string? reference, string? memo, DateTimeOffset now, string actor)
    {
        if (!Enum.IsDefined(agency))
            throw new DomainException("payrollpayment.agency", "Choose who the payment went to.");
        Validate(agency, periodStart, periodEnd, amount);
        if (!outside && (bankAccountId is null || journalEntryId is null))
            throw new DomainException("payrollpayment.bank_required", "Choose the bank account the payment came out of.");
        return new PayrollPayment
        {
            Id = id,
            Agency = agency,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            Date = date,
            Amount = amount,
            Outside = outside,
            BankAccountId = outside ? null : bankAccountId,
            JournalEntryId = outside ? null : journalEntryId,
            Reference = Text.Optional(reference, MaxReferenceLength, "payrollpayment.reference_too_long", "Confirmation number"),
            Memo = Text.Optional(memo, 500, "payrollpayment.memo_too_long", "Memo"),
            Status = DocumentStatus.Posted,
            CreatedAt = now.ToUniversalTime(),
            CreatedBy = Text.Optional(actor, 100, "payrollpayment.by_too_long", "By") ?? "unknown",
        };
    }

    /// <remarks>FUTA of $500 or less is carried from quarter to quarter, so one payment can be for several quarters of a year. Every other tax is paid by quarter.</remarks>
    public static void Validate(PayrollAgency agency, DateOnly periodStart, DateOnly periodEnd, decimal amount)
    {
        if (periodEnd < periodStart)
            throw new DomainException("payrollpayment.period", "The period's last day is before its first.");
        if (agency == PayrollAgency.Irs940)
        {
            if (periodStart.Year != periodEnd.Year)
                throw new DomainException("payrollpayment.period_years", "A FUTA payment is for paydays in one year. Record one for each year.");
        }
        else if (PayrollCalendar.QuarterOf(periodStart) != PayrollCalendar.QuarterOf(periodEnd) || periodStart.Year != periodEnd.Year)
            throw new DomainException("payrollpayment.period_quarters", "A payment is for paydays in one quarter. Record one for each quarter.");
        if (amount <= 0m || amount > Money.MaxAmount || decimal.Round(amount, 2) != amount)
            throw new DomainException("payrollpayment.amount", "Enter the amount paid, more than zero, in cents.");
    }

    /// <summary>
    /// Debits the agency's payables and credits the bank. A 941 deposit pays income tax withheld and Social Security and
    /// Medicare, kept in two accounts: it's split as the period's taxes were (all to federal withholding when nothing is owed yet).
    /// </summary>
    /// <param name="stateAccountId">For a state's agency (L10 P7): the payable its taxes are owed in.</param>
    public static IReadOnlyList<JournalLineDraft> Postings(PayrollAgency agency, PayrollSettings settings, Guid bankAccountId, decimal amount,
        decimal periodIncomeTax, decimal periodFica, string memo, Guid? stateAccountId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var lines = new List<JournalLineDraft>();
        switch (agency)
        {
            case PayrollAgency.Irs941:
                var owed = periodIncomeTax + periodFica;
                var fica = owed <= 0m ? 0m : decimal.Round(amount * periodFica / owed, 2, MidpointRounding.AwayFromZero);
                if (amount - fica != 0m)
                    lines.Add(JournalLineDraft.Dr(settings.FederalWithholdingAccountId!.Value, amount - fica, memo));
                if (fica != 0m)
                    lines.Add(JournalLineDraft.Dr(settings.FicaAccountId!.Value, fica, memo));
                break;
            case PayrollAgency.Irs940:
                lines.Add(JournalLineDraft.Dr(settings.FutaAccountId!.Value, amount, memo));
                break;
            case PayrollAgency.GeorgiaRevenue:
                lines.Add(JournalLineDraft.Dr(settings.GeorgiaWithholdingAccountId!.Value, amount, memo));
                break;
            case PayrollAgency.GeorgiaLabor:
                lines.Add(JournalLineDraft.Dr(settings.GeorgiaSutaAccountId!.Value, amount, memo));
                break;
            default:
                lines.Add(JournalLineDraft.Dr(stateAccountId ?? throw new DomainException("payrollpayment.no_account",
                    "No paycheck has owed this tax yet, so there's no account to pay it from. Record it once a paycheck has."), amount, memo));
                break;
        }

        lines.Add(JournalLineDraft.Cr(bankAccountId, amount, memo));
        return lines;
    }

    public void Void(string? reason)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("payrollpayment.voided", "This payment is already voided.");
        Status = DocumentStatus.Voided;
        VoidReason = Text.Optional(reason, 200, "payrollpayment.void_reason_too_long", "Reason") ?? "Voided";
    }
}

/// <summary>
/// The returns OpenBook fills: the business files each one itself. The first three are quarterly; the rest are for the
/// year (<see cref="PayrollFiling.IsAnnual"/>), noted with quarter 0.
/// </summary>
public enum PayrollForm
{
    Form941,
    GeorgiaG7,
    GeorgiaDol4,

    /// <summary>The yearly FUTA return.</summary>
    Form940,

    /// <summary>The W-2s (and the W-3's totals) sent to the Social Security Administration.</summary>
    FormW2,

    /// <summary>Georgia's yearly withholding reconciliation, sent with the W-2s.</summary>
    GeorgiaG1003,

    // A state with no income tax's quarterly unemployment report (L10 P7). Stored by name (at most 20 letters).
    UnemploymentAK,
    UnemploymentFL,
    UnemploymentNV,
    UnemploymentNH,
    UnemploymentSD,
    UnemploymentTN,
    UnemploymentTX,
    UnemploymentWA,
    UnemploymentWY,

    /// <summary>Washington's quarterly Paid Family and Medical Leave report, which carries WA Cares too.</summary>
    WashingtonPaidLeave,

    // A state with income tax other than Georgia (L10 P9): its unemployment report, its quarter's withholding returns and its
    // yearly reconciliation. Stored by name (at most 20 letters).
    UnemploymentNC,
    WithholdingNC,
    AnnualNC,
    UnemploymentSC,
    WithholdingSC,
    AnnualSC,
    UnemploymentAL,
    WithholdingAL,
    AnnualAL,
    UnemploymentIL,
    WithholdingIL,
    AnnualIL,
    UnemploymentVA,
    WithholdingVA,
    AnnualVA,
    UnemploymentAZ,
    WithholdingAZ,
    AnnualAZ,
}

/// <summary>
/// A note that a quarter's return was filed: when, the confirmation number, and what it reported. Filed
/// <see cref="Outside"/> OpenBook marks a quarter a previous payroll service filed, so OpenBook doesn't offer it. A 941
/// filed from OpenBook closes the quarter's paychecks to changes (void and new ones), since they'd no longer match the
/// return; removing the note (entered by mistake) opens them again.
/// </summary>
public sealed class PayrollFiling
{
    private PayrollFiling()
    {
        FiledBy = string.Empty;
    }

    public Guid Id { get; private set; }
    public int Year { get; private set; }
    /// <summary>1 to 4; 0 for a yearly return.</summary>
    public int Quarter { get; private set; }
    public PayrollForm Form { get; private set; }
    public DateOnly FiledOn { get; private set; }
    public bool Outside { get; private set; }

    /// <summary>The tax the return reported (941 line 12, the G-7's withholding, the DOL-4's total due, 940 line 12, the W-3's wages, the G-1003's withholding).</summary>
    public decimal AmountReported { get; private set; }

    public string? Reference { get; private set; }
    public string FiledBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public string Label => FormLabel(Form);

    public static string FormLabel(PayrollForm form) => form switch
    {
        PayrollForm.Form941 => "Form 941",
        PayrollForm.GeorgiaG7 => "Georgia G-7",
        PayrollForm.GeorgiaDol4 => "Georgia DOL-4",
        PayrollForm.Form940 => "Form 940",
        PayrollForm.FormW2 => "W-2s",
        PayrollForm.GeorgiaG1003 => "Georgia G-1003",
        PayrollForm.WashingtonPaidLeave => "Washington paid leave and WA Cares report",
        _ => PayrollStates.ForForm(form) is { } state ? $"{state.Name} unemployment report"
            : PayrollStates.ForWithholdingForm(form) is { } income ? $"{income.Name} withholding returns ({income.QuarterReturn})"
            : PayrollStates.ForAnnualForm(form) is { } annual ? $"{annual.Name} {annual.AnnualReturn}"
            : form.ToString(),
    };

    /// <summary>A yearly return, noted with quarter 0.</summary>
    public static bool IsAnnual(PayrollForm form) => form is PayrollForm.Form940 or PayrollForm.FormW2 or PayrollForm.GeorgiaG1003
        || PayrollStates.ForAnnualForm(form) is not null;

    public static PayrollFiling Create(int year, int quarter, PayrollForm form, DateOnly filedOn, bool outside, decimal amountReported, string? reference,
        string actor, DateTimeOffset now)
    {
        if (!Enum.IsDefined(form))
            throw new DomainException("payrollfiling.form", "Choose the form that was filed.");
        if (year is < 2000 or > 2100)
            throw new DomainException("payrollfiling.year", "Enter the year the return is for.");
        if (IsAnnual(form) ? quarter != 0 : quarter is < 1 or > 4)
            throw new DomainException("payrollfiling.quarter", IsAnnual(form) ? "A yearly return isn't for a quarter." : "Choose the quarter the return is for.");
        if (filedOn < (IsAnnual(form) ? new DateOnly(year, 1, 1) : PayrollCalendar.QuarterStart(year, quarter)))
            throw new DomainException("payrollfiling.before_quarter", IsAnnual(form) ? "A return can't be filed before its year starts." : "A return can't be filed before its quarter starts.");
        Money.EnsureCents(amountReported);
        if (amountReported < 0m)
            throw new DomainException("payrollfiling.amount", "The amount reported can't be below zero.");
        return new PayrollFiling
        {
            Id = Guid.CreateVersion7(),
            Year = year,
            Quarter = quarter,
            Form = form,
            FiledOn = filedOn,
            Outside = outside,
            AmountReported = amountReported,
            Reference = Text.Optional(reference, 100, "payrollfiling.reference_too_long", "Confirmation number"),
            FiledBy = Text.Optional(actor, 100, "payrollfiling.by_too_long", "Filed by") ?? "unknown",
            CreatedAt = now.ToUniversalTime(),
        };
    }
}
