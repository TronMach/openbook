using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>What the Record a payment form sends.</summary>
/// <param name="Outside">Made by a previous payroll service for paychecks from before OpenBook: counts on the returns, posts nothing.</param>
public sealed record RecordPayrollPayment(
    PayrollAgency Agency, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly Date, decimal Amount, Guid? BankAccountId, bool Outside = false,
    string? Reference = null, string? Memo = null);

/// <summary>A deposit owed, with what's been recorded against it.</summary>
public sealed record TaxDeposit(DepositDue Deposit, decimal Paid)
{
    public decimal Owed => Math.Max(0m, Deposit.Amount - Paid);
    public bool IsPaid => Owed < 0.01m;
    public bool IsLate(DateOnly today) => !IsPaid && Deposit.Due < today;
}

public sealed record AgencyLiabilities(PayrollAgency Agency, IReadOnlyList<TaxDeposit> Deposits, decimal Unapplied)
{
    public decimal Owed => Deposits.Sum(d => d.Owed);
}

public sealed record PayrollLiabilities(IReadOnlyList<AgencyLiabilities> Agencies, IReadOnlyList<PayrollPayment> Payments, IReadOnlyList<string> Warnings);

/// <summary>One quarter on the Quarterly returns list: its paychecks, due dates and what's been filed.</summary>
public sealed record QuarterStatus(int Year, int Quarter, int Paychecks, bool Ended, DateOnly Due941, DateOnly DueGeorgia, IReadOnlyList<PayrollFiling> Filings)
{
    public PayrollFiling? Filed(PayrollForm form) => Filings.FirstOrDefault(f => f.Form == form);

    /// <summary>
    /// No wages were paid, and its returns are owed all the same: the 941 is filed every quarter after the first one with
    /// wages, unless the business hires only for a season or stopped paying wages (Form 941 instructions).
    /// </summary>
    public bool OwesZeroReturns { get; init; }

    /// <summary>For a quarter with no wages, the states of the last quarter that had some: their reports are owed at zero too.</summary>
    public IReadOnlyList<string> ZeroStates { get; init; } = [];
}

/// <summary>A return that's ready to file: its quarter (or year, for quarter 0) has ended and it isn't marked filed.</summary>
public sealed record PayrollReturnDue(PayrollForm Form, int Year, int Quarter, DateOnly Due)
{
    /// <summary>The page the return is on.</summary>
    public string Page => Quarter == 0 ? $"/payroll/years/{Year}" : $"/payroll/quarters/{Year}/{Quarter}";
}

/// <summary>The business's name and address as the 941 wants them.</summary>
public sealed record PayrollEmployer(string Name, string? TradeName, string Ein, string Street, string City, string State, string Zip, string? Phone)
{
    public bool HasAddress => Street.Length > 0 && City.Length > 0 && State.Length == 2 && Zip.Length >= 5;
}

/// <summary>A quarter's three returns, worked out from its approved paychecks and recorded payments.</summary>
/// <param name="States">The quarter's reports for the states with no income tax it paid wages in (L10 P7).</param>
/// <param name="Washington">Washington's paid leave and WA Cares report, when wages were paid there.</param>
public sealed record QuarterReport(
    int Year, int Quarter, Form941 Federal, FormG7 Georgia, FormDol4 Unemployment, PayrollEmployer Employer, PayrollSettings Settings,
    IReadOnlyDictionary<Guid, Employee> Employees, IReadOnlyList<PayrollFiling> Filings, int Paychecks, DateOnly Due941, DateOnly DueGeorgia,
    bool CanFillPdf, IReadOnlyList<string> Warnings, IReadOnlyList<StateUnemploymentReport>? States = null, WashingtonPremiumsReport? Washington = null,
    IReadOnlyList<StateWithholdingReport>? Withholding = null)
{
    public PayrollFiling? Filed(PayrollForm form) => Filings.FirstOrDefault(f => f.Form == form);

    public bool Ended(DateOnly today) => PayrollCalendar.QuarterEnd(Year, Quarter) < today;

    /// <summary>What marking the form filed records as reported.</summary>
    public decimal Reported(PayrollForm form) => form switch
    {
        PayrollForm.Form941 => Federal.TotalTaxes,
        PayrollForm.GeorgiaG7 => Georgia.TotalWithheld,
        PayrollForm.GeorgiaDol4 => Unemployment.Total,
        PayrollForm.WashingtonPaidLeave => Washington is { } wa ? wa.PaidLeave + wa.Cares : 0m,
        _ => Withholding?.FirstOrDefault(r => r.State.QuarterForm == form)?.TotalWithheld ?? States?.FirstOrDefault(r => r.State.Form == form)?.Total ?? 0m,
    };
}

/// <summary>The 941 and Schedule B filled from the IRS's own fillable PDFs (Infrastructure, PDFsharp).</summary>
public interface IPayrollFormFiller
{
    /// <summary>Whether OpenBook has the IRS's Form 941 for that year (the form is printed "for 2026" and revised for a new year).</summary>
    bool Has941For(int year);

    /// <summary>Form 941 for the quarter, with Schedule B behind it for a semiweekly depositor.</summary>
    byte[] Fill941(Form941 figures, PayrollEmployer employer, Form941Part3? about = null);

    /// <summary>Whether OpenBook has the IRS's Form 940 for that year (printed "940 for 2026").</summary>
    bool Has940For(int year);

    /// <summary>Form 940 for the year, with the payment voucher filled when there's a balance due.</summary>
    byte[] Fill940(Form940 figures, PayrollEmployer employer);

    /// <summary>Whether OpenBook has the IRS's Form W-2 for that year.</summary>
    bool HasW2For(int year);

    /// <summary>
    /// The employees' copies of their W-2s (B, C and 2, each with its back): two employees to a sheet, as the IRS prints
    /// them, or one when <paramref name="copies"/> holds one.
    /// </summary>
    /// <param name="stateIds">Each state's withholding number for box 15, by its two letters.</param>
    byte[] FillW2(int year, IReadOnlyList<W2Copy> copies, PayrollEmployer employer, IReadOnlyDictionary<string, string?> stateIds);
}

/// <summary>One employee's W-2 as printed: the Social Security number shown (XXX-XX-1234 on the employee's copies), name and address.</summary>
/// <param name="TipOccupationCode">W-2 box 14b, shown once tips are reported.</param>
public sealed record W2Copy(W2Form W2, string SsnShown, string FirstName, string LastName, string Address, string? TipOccupationCode = null);

/// <summary>
/// Payroll's quarters (L10 P4a): what's owed to each agency and when (from the deposit schedules the business sets), the
/// payments recorded against it, and each quarter's Form 941 with Schedule B, Georgia G-7 and DOL-4, worked out from the
/// approved paychecks (typed, imported or calculated). OpenBook fills; the business files and pays, and notes here
/// that it did. A 941 marked filed from OpenBook closes its quarter's paychecks to changes.
/// </summary>
public sealed partial class PayrollQuarterService(
    IPayrollStore store, ICompanyStore companies, AccountService accounts, PostingEngine engine, ISecretProtector protector, IPayrollFormFiller forms,
    PayrollService payroll, IClock clock, ICurrentUser user)
{
    public const string PaymentEntity = "payroll_payment";
    public const string FilingEntity = "payroll_filing";

    /// <summary>How far ahead the home page lists deposits coming due.</summary>
    public const int DueSoonDays = 10;

    public static string AgencyLabel(PayrollAgency agency) => agency switch
    {
        PayrollAgency.Irs941 => "IRS: Form 941 taxes",
        PayrollAgency.Irs940 => "IRS: FUTA (Form 940)",
        PayrollAgency.GeorgiaRevenue => "Georgia Department of Revenue: withholding",
        PayrollAgency.GeorgiaLabor => "Georgia Department of Labor: unemployment",
        PayrollAgency.WashingtonPaidLeave => "Washington Employment Security: paid family and medical leave",
        PayrollAgency.WashingtonCares => "Washington Employment Security: WA Cares Fund",
        _ => PayrollStates.ForAgency(agency) is { } state ? $"{state.Agency}: unemployment"
            : PayrollStates.ForWithholdingAgency(agency) is { } income ? $"{income.Revenue}: withholding" : agency.ToString(),
    };

    public static string AgencyShort(PayrollAgency agency) => agency switch
    {
        PayrollAgency.Irs941 => "IRS (941)",
        PayrollAgency.Irs940 => "IRS (FUTA)",
        PayrollAgency.GeorgiaRevenue => "Georgia withholding",
        PayrollAgency.GeorgiaLabor => "Georgia unemployment",
        PayrollAgency.WashingtonPaidLeave => "Washington paid leave",
        PayrollAgency.WashingtonCares => "WA Cares",
        _ => PayrollStates.ForAgency(agency) is { } state ? $"{state.Name} unemployment"
            : PayrollStates.ForWithholdingAgency(agency) is { } income ? $"{income.Name} withholding" : agency.ToString(),
    };

    /// <summary>The agencies a business records payments to: the IRS and Georgia always, and each other state it has paid wages in (L10 P7, P9).</summary>
    public async Task<IReadOnlyList<PayrollAgency>> AgenciesAsync(CancellationToken ct = default)
    {
        var states = (await ApprovedAsync(ct)).Select(p => p.WorkState)
            .Concat((await store.ListEmployeesAsync(ct)).Where(e => e.IsActive).Select(e => e.WorkState)).ToHashSet();
        var list = new List<PayrollAgency> { PayrollAgency.Irs941, PayrollAgency.Irs940, PayrollAgency.GeorgiaRevenue, PayrollAgency.GeorgiaLabor };
        list.AddRange(PayrollStates.IncomeTax.Where(s => states.Contains(s.Code)).Select(s => s.Withholding));
        list.AddRange(PayrollStates.Unemployment.Where(s => states.Contains(s.Code)).Select(s => s.Unemployment));
        if (states.Contains(PayrollStates.Washington))
            list.AddRange([PayrollAgency.WashingtonPaidLeave, PayrollAgency.WashingtonCares]);
        return list;
    }

    // Settings.

    public async Task<PayrollSettings> SetFilingDetailsAsync(DepositSchedule federal, GeorgiaPayer georgia, string? georgiaWithholdingId, string? georgiaDolAccount,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = FilingSnapshot(settings);
        settings.SetFilingDetails(federal, georgia, georgiaWithholdingId, georgiaDolAccount);
        var after = FilingSnapshot(settings);
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.SettingsEntity, settings.Id, before, after));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    private static string FilingSnapshot(PayrollSettings s) => JsonSerializer.Serialize(new
    {
        FederalSchedule = s.FederalSchedule.ToString(),
        GeorgiaPayer = s.GeorgiaPayer.ToString(),
        s.GeorgiaWithholdingId,
        s.GeorgiaDolAccount,
    });

    /// <summary>The state in the company's address, or null when it can't be read.</summary>
    public async Task<string?> BasedInAsync(CancellationToken ct = default) => await companies.GetCompanyAsync(ct) is { } company ? Employer(company).State : null;

    // Liabilities and payments.

    /// <summary>Every deposit owed from approved paychecks (not those from before OpenBook), by agency, with the payments recorded against them.</summary>
    public async Task<PayrollLiabilities> LiabilitiesAsync(CancellationToken ct = default)
    {
        var settings = await store.GetSettingsAsync(ct) ?? PayrollSettings.Create();
        var checks = (await ChecksAsync(ct)).Where(c => !c.Check.IsHistory).Select(c => c.Check).ToList();
        var payments = await store.ListPaymentsAsync(ct);
        var federal = Deposits.Federal(checks.Select(c => new Liability(c.PayDate, c.Liability941)), settings.FederalSchedule);
        var plans = new[]
        {
            (PayrollAgency.Irs941, federal),
            (PayrollAgency.Irs940, Deposits.Futa(checks.Select(c => new Liability(c.PayDate, c.Futa)))),
            (PayrollAgency.GeorgiaRevenue, Deposits.Georgia(checks.Select(c => new Liability(c.PayDate, c.GeorgiaIncomeTax)), settings.GeorgiaPayer)),
            (PayrollAgency.GeorgiaLabor, Deposits.Unemployment(checks.Select(c => new Liability(c.PayDate, c.GeorgiaSuta + c.GeorgiaSutaAssessment)))),
        }.ToList();
        // The states with income tax other than Georgia (L10 P9): their withholding, on the company's payer type.
        var setups = await store.ListStateSetupsAsync(ct);
        var basedIn = await BasedInAsync(ct);
        foreach (var state in PayrollStates.IncomeTax.Where(s => checks.Any(c => c.WorkState == s.Code)))
        {
            var payer = PayrollStates.PayerFor(state, setups.FirstOrDefault(x => x.State == state.Code)?.WithholdingPayer, settings.FederalSchedule, basedIn);
            plans.Add((state.Withholding, Deposits.StateWithholding(state, checks.Where(c => c.WorkState == state.Code).Select(c => new Liability(c.PayDate, c.StateIncomeTax)), payer)));
        }

        // The other states (L10 P7, P9): each one's unemployment, and Washington's two premiums, with their quarterly reports.
        foreach (var state in PayrollStates.Unemployment.Where(s => checks.Any(c => c.WorkState == s.Code)))
        {
            var mine = checks.Where(c => c.WorkState == state.Code).ToList();
            plans.Add((state.Unemployment, Deposits.Quarterly(state.Unemployment, mine.Select(c => new Liability(c.PayDate, c.StateUnemploymentOwed)),
                (y, q) => PayrollStates.QuarterDue(state, y, q))));
            if (state.Code == PayrollStates.Washington)
            {
                plans.Add((PayrollAgency.WashingtonPaidLeave, Deposits.Quarterly(PayrollAgency.WashingtonPaidLeave,
                    mine.Select(c => new Liability(c.PayDate, c.PaidLeave + c.PaidLeaveEmployer)), PayrollStates.WashingtonPremiumsDue)));
                plans.Add((PayrollAgency.WashingtonCares, Deposits.Quarterly(PayrollAgency.WashingtonCares,
                    mine.Select(c => new Liability(c.PayDate, c.Cares)), PayrollStates.WashingtonPremiumsDue)));
            }
        }

        // An agency with a payment that stands and no paychecks left (its last one voided) still shows what was paid.
        plans.AddRange(payments.Where(p => p.Counts && !p.Outside).Select(p => p.Agency).Distinct().Where(a => plans.All(x => x.Item1 != a))
            .Order().Select(a => (a, new DepositPlan([], []))).ToList());

        var agencies = new List<AgencyLiabilities>();
        foreach (var (agency, plan) in plans)
        {
            var lines = plan.Deposits.Select(d => new TaxDeposit(d, 0m)).ToList();
            // Settles the unpaid deposits asked for with an amount, earliest due first, and gives what's left of it.
            decimal Settle(decimal amount, Func<DepositDue, bool> which)
            {
                for (var i = 0; i < lines.Count && amount > 0m; i++)
                {
                    if (lines[i].IsPaid || !which(lines[i].Deposit))
                        continue;
                    var take = Math.Min(amount, lines[i].Owed);
                    lines[i] = lines[i] with { Paid = lines[i].Paid + take };
                    amount -= take;
                }

                return amount;
            }

            // Each payment settles the deposits its period overlaps first. What's left of one (a paycheck it paid the taxes of
            // was voided since, or it was too much) counts toward the same return's other deposits: the quarter's, or the
            // year's for FUTA. Past that it's a credit: the return says whether an overpayment is applied or refunded.
            var left = payments.Where(p => p.Counts && !p.Outside && p.Agency == agency).OrderBy(p => p.Date).ThenBy(p => p.CreatedAt.UtcTicks)
                .Select(p => (Payment: p, Amount: Settle(p.Amount, d => p.PeriodStart <= d.PeriodEnd && p.PeriodEnd >= d.PeriodStart))).ToList();
            var unapplied = left.Sum(l => Settle(l.Amount, d => d.PeriodEnd.Year == l.Payment.PeriodEnd.Year
                && (agency == PayrollAgency.Irs940 || PayrollCalendar.QuarterOf(d.PeriodEnd) == PayrollCalendar.QuarterOf(l.Payment.PeriodEnd))));
            agencies.Add(new AgencyLiabilities(agency, lines, unapplied));
        }

        return new PayrollLiabilities(agencies, payments, federal.Warnings);
    }

    /// <summary>Unpaid deposits due by <paramref name="today"/> plus <see cref="DueSoonDays"/>, or already late, earliest first.</summary>
    public async Task<IReadOnlyList<TaxDeposit>> DepositsDueAsync(DateOnly today, CancellationToken ct = default)
    {
        if (!await IsOnAsync(ct))
            return [];
        return [.. (await LiabilitiesAsync(ct)).Agencies.SelectMany(a => a.Deposits)
            .Where(d => !d.IsPaid && d.Deposit.Due <= today.AddDays(DueSoonDays) && (!d.Deposit.Carried || d.Deposit.Due <= today.AddDays(DueSoonDays)))
            .OrderBy(d => d.Deposit.Due)];
    }

    public async Task<PayrollPayment> RecordPaymentAsync(RecordPayrollPayment command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await EnsureOnAsync(ct);
        PayrollPayment.Validate(command.Agency, command.PeriodStart, command.PeriodEnd, command.Amount);
        var id = Guid.CreateVersion7();
        Guid? entryId = null;
        Guid? bankId = null;
        if (!command.Outside)
        {
            // The accounts are made first: making one saves at once.
            var settings = await payroll.EnsureAccountsAsync(ct, georgia: command.Agency is PayrollAgency.GeorgiaRevenue or PayrollAgency.GeorgiaLabor);
            var chart = await accounts.GetChartAsync(ct);
            var bank = command.BankAccountId is { } b ? chart.Find(b) : null;
            if (bank is null || bank.Type != AccountType.Bank)
                throw new DomainException("payrollpayment.bank_required", "Choose the bank account the payment came out of.");
            if (!bank.IsActive)
                throw new DomainException("account.inactive", $"'{bank.Name}' is inactive.");
            bankId = bank.Id;
            var (incomeTax, fica) = (0m, 0m);
            if (command.Agency == PayrollAgency.Irs941)
            {
                var period = (await ChecksAsync(ct)).Select(c => c.Check)
                    .Where(c => !c.IsHistory && c.PayDate >= command.PeriodStart && c.PayDate <= command.PeriodEnd).ToList();
                incomeTax = period.Sum(c => c.FederalIncomeTax);
                fica = period.Sum(c => c.Liability941) - incomeTax;
            }

            var memo = JournalEntry.Fit($"{AgencyShort(command.Agency)} payroll tax payment for {command.PeriodStart:MMM d} to {command.PeriodEnd:MMM d, yyyy}");
            var entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
                PayrollPayment.Postings(command.Agency, settings, bank.Id, command.Amount, incomeTax, fica, memo, await StateAccountAsync(command.Agency, ct)),
                memo, PayrollPayment.Source, id), ct);
            entryId = entry.Id;
            var payment = Add();
            await store.SaveChangesAsync(ct);
            return payment;
        }

        var outside = Add();
        await store.SaveChangesAsync(ct);
        return outside;

        PayrollPayment Add()
        {
            var payment = PayrollPayment.Create(id, command.Agency, command.PeriodStart, command.PeriodEnd, command.Date, command.Amount, command.Outside, bankId, entryId,
                command.Reference, command.Memo, clock.UtcNow, user.Actor);
            store.Add(payment);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, PaymentEntity, id, null, Snapshot(payment)));
            return payment;
        }
    }

    /// <summary>The payable a state agency's payment debits (L10 P7): the one its paychecks' taxes were owed in.</summary>
    private async Task<Guid?> StateAccountAsync(PayrollAgency agency, CancellationToken ct)
    {
        var setups = await store.ListStateSetupsAsync(ct);
        return agency switch
        {
            PayrollAgency.WashingtonPaidLeave => setups.FirstOrDefault(s => s.State == PayrollStates.Washington)?.PaidLeaveAccountId,
            PayrollAgency.WashingtonCares => setups.FirstOrDefault(s => s.State == PayrollStates.Washington)?.CaresAccountId,
            _ => PayrollStates.ForAgency(agency) is { } state ? setups.FirstOrDefault(s => s.State == state.Code)?.UnemploymentAccountId
                : PayrollStates.ForWithholdingAgency(agency) is { } income ? setups.FirstOrDefault(s => s.State == income.Code)?.WithholdingAccountId : null,
        };
    }

    public async Task<PayrollPayment> VoidPaymentAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        var payment = await store.GetPaymentAsync(id, ct) ?? throw new EntityNotFoundException(PaymentEntity, id);
        var before = Snapshot(payment);
        payment.Void(reason);
        if (payment.JournalEntryId is { } entryId)
            await engine.StageVoidAsync(entryId, payment.VoidReason ?? "Payroll tax payment voided", fromDocument: true, ct);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PaymentEntity, id, before, Snapshot(payment)));
        await store.SaveChangesAsync(ct);
        return payment;
    }

    // Quarters.

    /// <summary>Every quarter from the first paycheck's (or filing's) to today's, newest first.</summary>
    public async Task<IReadOnlyList<QuarterStatus>> QuartersAsync(DateOnly today, CancellationToken ct = default) =>
        await QuartersAsync(today, [.. (await ApprovedAsync(ct)).Select(p => (p.PayDate, p.WorkState ?? PayrollStates.Georgia))], ct);

    /// <summary>The states whose reports a quarter without wages still owes: those of the last quarter that had some; none for a seasonal business or once wages stopped.</summary>
    private static IReadOnlyList<string> ZeroStates(IReadOnlyList<QuarterCheck> all, int paychecks, DateOnly start, PayrollSettings settings)
    {
        if (paychecks > 0 || settings.SeasonalEmployer || settings.WagesStoppedOn < start || all.Where(c => c.PayDate < start).Select(c => (DateOnly?)c.PayDate).Max() is not { } last)
            return [];
        var from = PayrollCalendar.QuarterStart(last.Year, PayrollCalendar.QuarterOf(last));
        return [.. all.Where(c => c.PayDate >= from && c.PayDate <= last).Select(c => c.WorkState ?? (c.InGeorgia ? PayrollStates.Georgia : "")).Distinct()];
    }

    private async Task<IReadOnlyList<QuarterStatus>> QuartersAsync(DateOnly today, IReadOnlyCollection<(DateOnly Day, string State)> paid, CancellationToken ct)
    {
        List<DateOnly> paydays = [.. paid.Select(p => p.Day)];
        var settings = await store.GetSettingsAsync(ct) ?? PayrollSettings.Create();
        var firstPaid = paydays.Count == 0 ? (DateOnly?)null : paydays.Min();
        IReadOnlyList<string> lastStates = [];
        var filings = await store.ListFilingsAsync(ct);
        var starts = paydays.Select(d => PayrollCalendar.QuarterStart(d.Year, PayrollCalendar.QuarterOf(d)))
            .Concat(filings.Where(f => f.Quarter != 0).Select(f => PayrollCalendar.QuarterStart(f.Year, f.Quarter))).ToList();
        if (starts.Count == 0)
            return [];
        var list = new List<QuarterStatus>();
        var last = PayrollCalendar.QuarterStart(today.Year, PayrollCalendar.QuarterOf(today));
        var latest = starts.Max() > last ? starts.Max() : last;
        for (var q = starts.Min(); q <= latest; q = q.AddMonths(3))
        {
            var (year, quarter) = (q.Year, PayrollCalendar.QuarterOf(q));
            var end = PayrollCalendar.QuarterEnd(year, quarter);
            var states = paid.Where(p => p.Day >= q && p.Day <= end).Select(p => p.State).Distinct().Order(StringComparer.Ordinal).ToList();
            if (states.Count > 0)
                lastStates = states;
            // Without wages: owed all the same, but for a seasonal business and once wages stopped for good.
            var zero = states.Count == 0 && firstPaid < q && !settings.SeasonalEmployer && !(settings.WagesStoppedOn < q);
            list.Add(new QuarterStatus(year, quarter, paydays.Count(d => d >= q && d <= end), end < today,
                PayrollCalendar.QuarterReturnDue(year, quarter, HolidayCalendar.DistrictOfColumbia), PayrollCalendar.QuarterReturnDue(year, quarter, HolidayCalendar.Georgia),
                [.. filings.Where(f => f.Year == year && f.Quarter == quarter).OrderBy(f => f.Form)]) { OwesZeroReturns = zero, ZeroStates = zero ? lastStates : [] });
        }

        list.Reverse();
        return list;
    }

    /// <summary>Returns whose quarter has ended and that aren't marked filed, earliest due first.</summary>
    public async Task<IReadOnlyList<PayrollReturnDue>> ReturnsDueAsync(DateOnly today, CancellationToken ct = default)
    {
        if (!await IsOnAsync(ct))
            return [];
        var checks = (await ChecksAsync(ct)).Select(c => c.Check).ToList();
        var due = new List<PayrollReturnDue>();
        foreach (var q in await QuartersAsync(today, [.. checks.Select(c => (c.PayDate, c.WorkState ?? (c.InGeorgia ? PayrollStates.Georgia : "")))], ct))
        {
            if (!q.Ended || q.Paychecks == 0 && !q.OwesZeroReturns)
                continue;
            var (start, end) = (PayrollCalendar.QuarterStart(q.Year, q.Quarter), PayrollCalendar.QuarterEnd(q.Year, q.Quarter));
            if (q.Filed(PayrollForm.Form941) is null)
                due.Add(new PayrollReturnDue(PayrollForm.Form941, q.Year, q.Quarter, q.Due941));
            if (checks.Any(c => c.InGeorgia && c.PayDate >= start && c.PayDate <= end) || q.ZeroStates.Contains(PayrollStates.Georgia))
            {
                if (q.Filed(PayrollForm.GeorgiaG7) is null)
                    due.Add(new PayrollReturnDue(PayrollForm.GeorgiaG7, q.Year, q.Quarter, q.DueGeorgia));
                if (q.Filed(PayrollForm.GeorgiaDol4) is null)
                    due.Add(new PayrollReturnDue(PayrollForm.GeorgiaDol4, q.Year, q.Quarter, q.DueGeorgia));
            }

            // Each state with income tax other than Georgia wages were paid in (L10 P9): its quarter's withholding return.
            foreach (var state in PayrollStates.IncomeTax.Where(s => s.Code != PayrollStates.Georgia && (q.ZeroStates.Contains(s.Code) || checks.Any(c => c.WorkState == s.Code && c.PayDate >= start && c.PayDate <= end))))
            {
                if (state.HasQuarterReturn(q.Quarter) && q.Filed(state.QuarterForm) is null)
                    due.Add(new PayrollReturnDue(state.QuarterForm, q.Year, q.Quarter, PayrollStates.WithholdingDue(state, StatePayer.Quarterly, start, end)));
            }

            // Each other state wages were paid in (L10 P7, P9): its unemployment report, and Washington's paid leave report.
            foreach (var state in PayrollStates.Unemployment.Where(s => q.ZeroStates.Contains(s.Code) || checks.Any(c => c.WorkState == s.Code && c.PayDate >= start && c.PayDate <= end)))
            {
                if (q.Filed(state.Form) is null)
                    due.Add(new PayrollReturnDue(state.Form, q.Year, q.Quarter, PayrollStates.QuarterDue(state, q.Year, q.Quarter)));
                if (state.Code == PayrollStates.Washington && q.Filed(PayrollForm.WashingtonPaidLeave) is null)
                    due.Add(new PayrollReturnDue(PayrollForm.WashingtonPaidLeave, q.Year, q.Quarter, PayrollStates.WashingtonPremiumsDue(q.Year, q.Quarter)));
            }
        }

        // The year's returns (P4b), once the year is over: W-2s and 940, and the G-1003 with Georgia wages.
        var filings = await store.ListFilingsAsync(ct);
        var futaExempt = (await store.GetSettingsAsync(ct))?.FutaExempt == true;
        foreach (var year in checks.Select(c => c.PayDate.Year).Distinct().Where(y => new DateOnly(y, 12, 31) < today))
        {
            bool Filed(PayrollForm form) => filings.Any(f => f.Year == year && f.Quarter == 0 && f.Form == form);
            if (!Filed(PayrollForm.FormW2))
                due.Add(new PayrollReturnDue(PayrollForm.FormW2, year, 0, YearForms.W2Due(year, HolidayCalendar.DistrictOfColumbia)));
            // A 501(c)(3) owes no federal unemployment tax and files no 940.
            if (!Filed(PayrollForm.Form940) && !futaExempt)
                due.Add(new PayrollReturnDue(PayrollForm.Form940, year, 0, YearForms.Form940Due(year)));
            if (checks.Any(c => c.PayDate.Year == year && (c.GeorgiaIncomeTax != 0m || c.GeorgiaIncomeWages != 0m)) && !Filed(PayrollForm.GeorgiaG1003))
                due.Add(new PayrollReturnDue(PayrollForm.GeorgiaG1003, year, 0, YearForms.W2Due(year, HolidayCalendar.Georgia)));
            foreach (var state in PayrollStates.IncomeTax.Where(s => checks.Any(c => c.PayDate.Year == year && c.WorkState == s.Code && (c.StateIncomeTax != 0m || c.StateIncomeWages != 0m))))
            {
                if (!Filed(state.AnnualForm))
                    due.Add(new PayrollReturnDue(state.AnnualForm, year, 0, PayrollStates.AnnualDue(state, year)));
            }
        }

        return [.. due.OrderBy(d => d.Due).ThenBy(d => d.Form)];
    }

    public async Task<QuarterReport> QuarterAsync(int year, int quarter, CancellationToken ct = default) =>
        await QuarterAsync(year, quarter, [.. (await ChecksAsync(ct)).Select(c => c.Check)], ct);

    /// <param name="all">Every approved paycheck's figures (<see cref="ChecksAsync"/>), read once by whoever needs several quarters.</param>
    internal async Task<QuarterReport> QuarterAsync(int year, int quarter, IReadOnlyList<QuarterCheck> all, CancellationToken ct)
    {
        var (start, end) = (PayrollCalendar.QuarterStart(year, quarter), PayrollCalendar.QuarterEnd(year, quarter));
        var settings = await store.GetSettingsAsync(ct) ?? PayrollSettings.Create();
        var company = await companies.GetRequiredCompanyAsync(ct);
        var checks = all.Where(c => c.PayDate >= start && c.PayDate <= end).ToList();
        var zeroStates = ZeroStates(all, checks.Count, start, settings);
        bool Reports(string code) => checks.Any(c => c.WorkState == code) || zeroStates.Contains(code);
        var payments = (await store.ListPaymentsAsync(ct)).Where(p => p.Counts && p.PeriodEnd >= start && p.PeriodEnd <= end).ToList();
        var filings = (await store.ListFilingsAsync(ct)).ToList();
        var deposits = payments.Where(p => p.Agency == PayrollAgency.Irs941).Sum(p => p.Amount);

        // The quarter before, for the $2,500 rule: what was filed, else what OpenBook works out.
        var prior = quarter == 1 ? (year - 1, 4) : (year, quarter - 1);
        decimal? priorTotal = filings.FirstOrDefault(f => f.Year == prior.Item1 && f.Quarter == prior.Item2 && f.Form == PayrollForm.Form941)?.AmountReported;
        if (priorTotal is null && all.Any(c => c.PayDate >= PayrollCalendar.QuarterStart(prior.Item1, prior.Item2) && c.PayDate <= PayrollCalendar.QuarterEnd(prior.Item1, prior.Item2)))
            priorTotal = Form941.Build(prior.Item1, prior.Item2, all, 0m, settings.FederalSchedule, null).TotalTaxes;

        // The builders get every paycheck: they pick the quarter's by pay date, but count workers by the pay period, which may be paid in the next quarter.
        // One from before OpenBook may sum up months, so it's no $100,000 day (Pay liabilities leaves them out too).
        var federal = Form941.Build(year, quarter, all, deposits, settings.FederalSchedule, priorTotal,
            Deposits.SemiweeklySince100000Day(all.Where(c => !c.IsHistory).Select(c => new Liability(c.PayDate, c.Liability941)), settings.FederalSchedule, start));
        var georgia = FormG7.Build(year, quarter, checks, [.. payments.Where(p => p.Agency == PayrollAgency.GeorgiaRevenue).Select(p => (p.PeriodEnd, p.Amount))],
            settings.GeorgiaPayer);
        var sutaLater = settings.SutaYear > year;
        var (usedSuta, sutaTotals) = sutaLater ? RateUsed(all, year, quarter, c => c.InGeorgia, c => (c.GeorgiaSutaWages, c.GeorgiaSuta)) : (null, false);
        var sutaPercent = usedSuta ?? settings.SutaPercentFor(year);
        var unemployment = FormDol4.Build(year, quarter, all, sutaPercent, PayrollTables.GeorgiaTableFor(year).AssessmentPercentOn(end, sutaPercent), sutaTotals);
        var employer = Employer(company);
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);

        var warnings = new List<string>();
        if (employer.Ein.Length != 9)
            warnings.Add("The company's EIN isn't set (Settings, Company details): the 941 needs it.");
        if (!employer.HasAddress)
            warnings.Add("OpenBook couldn't read a street, city, two-letter state and ZIP code from the company's address (Settings, Company details). Put the city, state and ZIP on the address's last line, like Atlanta, GA 30303.");
        if (checks.Any(c => c.InGeorgia) && string.IsNullOrWhiteSpace(settings.GeorgiaWithholdingId))
            warnings.Add("Add your Georgia withholding number in Payroll settings: it goes on the G-7.");
        if (checks.Any(c => c.InGeorgia) && settings.SutaWarning(year) is { } sutaWarning)
            warnings.Add(sutaWarning);
        if (sutaLater && unemployment.Taxable > 0m)
        {
            warnings.Add(sutaTotals
                ? $"The Georgia unemployment rate in Payroll settings is for {settings.SutaYear}, and this quarter's paychecks weren't all worked out at one rate, so the DOL-4 shows the contributions and assessment the paychecks took. Check them against your {year} rate notice before you file."
                : $"The Georgia unemployment rate in Payroll settings is for {settings.SutaYear}, so the DOL-4 keeps the {sutaPercent:0.####}% this quarter's paychecks were worked out at.");
        }

        if (unemployment.Rows.Count > 0 && Math.Abs(unemployment.Total - unemployment.OnPaychecks) >= 0.01m)
            warnings.Add($"The DOL-4 works out {unemployment.Total:N2} on the quarter's taxable wages; the paychecks took {unemployment.OnPaychecks:N2}. Rounding check by check makes a few cents; more means the rate changed during the quarter.");
        foreach (var row in unemployment.Rows.Where(r => employees.GetValueOrDefault(r.EmployeeId)?.ProtectedSsn is null))
            warnings.Add($"{employees.GetValueOrDefault(row.EmployeeId)?.Name ?? "An employee"} has no Social Security number on file: the DOL-4 wage file needs one for everyone.");

        // The states with income tax other than Georgia (L10 P9): the quarter's withholding by month, and what was paid.
        var setups = await store.ListStateSetupsAsync(ct);
        var withholding = new List<StateWithholdingReport>();
        foreach (var state in PayrollStates.IncomeTax.Where(s => s.Code != PayrollStates.Georgia && Reports(s.Code)))
        {
            var setup = setups.FirstOrDefault(x => x.State == state.Code);
            withholding.Add(StateWithholdingReport.Build(state, year, quarter, checks,
                [.. payments.Where(p => p.Agency == state.Withholding).Select(p => (p.PeriodEnd, p.Amount))], PayrollStates.PayerFor(state, setup?.WithholdingPayer, settings.FederalSchedule, employer.State)));
            if (string.IsNullOrWhiteSpace(setup?.WithholdingNumber))
                warnings.Add($"Add your {state.Name} withholding account number in Payroll settings: the {state.QuarterReturn} and the W-2s need it.");
        }

        // The other states (L10 P7, P9): each one's unemployment report from its paychecks, at the company's rate (or the new employer rate).
        var states = new List<StateUnemploymentReport>();
        foreach (var state in PayrollStates.Unemployment.Where(s => Reports(s.Code)))
        {
            var setup = setups.FirstOrDefault(x => x.State == state.Code);
            var (table, _) = PayrollTables.StateFor(state.Code, start);
            var rate = setup?.RatePercent ?? PayrollTables.NewEmployerPercent(state.Code, year);
            var assessmentPercent = setup?.AssessmentPercent ?? table?.AssessmentPercent ?? 0m;
            var paycheckTotals = false;
            // A rate already typed for a later year isn't this quarter's: the paychecks' own is (not where a rate year starts in July).
            var later = setup?.RateYear > year && !PayrollStates.RateYearStartsInJuly(state.Code);
            if (later)
            {
                var (usedRate, noRate) = RateUsed(all, year, quarter, c => c.WorkState == state.Code, c => (c.StateUnemploymentWages, c.StateUnemployment));
                var (usedAssessment, noAssessment) = RateUsed(all, year, quarter, c => c.WorkState == state.Code, c => (c.StateUnemploymentWages, c.StateUnemploymentAssessment));
                // No tax on the paychecks of a state whose new employers go by industry means the rate wasn't known then.
                rate = usedRate is 0m && PayrollTables.NewEmployerPercent(state.Code, year) is null ? null : usedRate ?? rate;
                assessmentPercent = usedAssessment ?? assessmentPercent;
                paycheckTotals = noRate || noAssessment;
            }

            var report = StateUnemploymentReport.Build(state, year, quarter, all, rate, assessmentPercent, table?.EmployeePercent ?? 0m, paycheckTotals);
            states.Add(report);
            // Paychecks approved before OpenBook counted cafeteria plan pay in this state's wages keep their figures.
            var leftOut = !state.CafeteriaPlanIsWages || table is null ? 0m : checks.Where(c => c.WorkState == state.Code).GroupBy(c => c.EmployeeId).Sum(g =>
                Math.Min(Math.Min(g.Sum(c => c.Gross - c.StateUnemploymentWages), g.Sum(c => c.CafeteriaPlan)), Math.Max(0m, table.WageBase
                    - all.Where(c => c.EmployeeId == g.Key && c.WorkState == state.Code && c.PayDate.Year == year && c.PayDate <= end).Sum(c => c.StateUnemploymentWages))));
            if (leftOut > 0m)
                warnings.Add($"Paychecks in this quarter left {leftOut:N2} of cafeteria plan deductions out of {state.Name}'s taxable wages, which {state.Name} counts as wages. Add it to the taxable wages on the report, with the tax on it; paychecks worked out now include it.");
            if (table is null)
                warnings.Add($"This version of OpenBook doesn't have {state.Name}'s unemployment wage base, so the {state.Name} report shows the wages without its tax.");
            if (rate is null)
                warnings.Add($"Type your {state.Name} unemployment rate in Payroll settings: the report's contributions need it.");
            else if (setup?.RatePercent is null)
                warnings.Add($"The {state.Name} report uses the new employer rate of {rate}%. Type your rate from {state.Name}'s notice in Payroll settings.");
            else if (later && paycheckTotals)
                warnings.Add($"Your {state.Name} unemployment rate in Payroll settings is for {setup.RateYear}, and this quarter's paychecks weren't all worked out at one rate, so the report shows what the paychecks took. Check it against your {year} rate notice before you file.");
            else if (later && report.Taxable > 0m)
                warnings.Add($"Your {state.Name} unemployment rate in Payroll settings is for {setup.RateYear}, so the report keeps the {rate:0.####}% this quarter's paychecks were worked out at.");
            else if (!later && setup.RateYear is { } rateYear && rateYear != year)
                warnings.Add($"Your {state.Name} unemployment rate in Payroll settings is for {rateYear}. If {state.Name} sent a new rate for {year}, the report uses it once typed.");
            if (report.Rows.Count > 0 && Math.Abs(report.Total - report.OnPaychecks) >= 0.01m)
                warnings.Add($"The {state.Name} report works out {report.Total:N2} on the quarter's taxable wages; the paychecks took {report.OnPaychecks:N2}. Rounding check by check makes a few cents; more means the rate changed during the quarter.");
        }

        var washington = checks.Any(c => c.WorkState == PayrollStates.Washington) ? WashingtonPremiumsReport.Build(year, quarter, checks) : null;

        return new QuarterReport(year, quarter, federal, georgia, unemployment, employer, settings, employees,
            [.. filings.Where(f => f.Year == year && f.Quarter == quarter).OrderBy(f => f.Form)], checks.Count,
            PayrollCalendar.QuarterReturnDue(year, quarter, HolidayCalendar.DistrictOfColumbia), PayrollCalendar.QuarterReturnDue(year, quarter, HolidayCalendar.Georgia),
            forms.Has941For(year), [.. federal.Warnings, .. warnings], states, washington, withholding);
    }

    /// <summary>Notes that a quarter's return was filed, with what it reported (worked out now, unless a previous payroll service filed it).</summary>
    public async Task<PayrollFiling> MarkFiledAsync(int year, int quarter, PayrollForm form, DateOnly filedOn, bool outside, string? reference, decimal? amountReported = null,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        if (PayrollFiling.IsAnnual(form))
            throw new DomainException("payrollfiling.quarter", "A yearly return is marked filed on its year's page.");
        if ((await store.ListFilingsAsync(ct)).Any(f => f.Year == year && f.Quarter == quarter && f.Form == form))
            throw new DomainException("payrollfiling.exists", $"{PayrollFiling.FormLabel(form)} for quarter {quarter} of {year} is already marked filed.");
        var reported = outside ? amountReported ?? 0m : (await QuarterAsync(year, quarter, ct)).Reported(form);
        if (!outside && PayrollCalendar.QuarterEnd(year, quarter) >= CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone))
            throw new DomainException("payrollfiling.not_ended", "The quarter hasn't ended yet. A quarter's return is filed once it's over.");
        var filing = PayrollFiling.Create(year, quarter, form, filedOn, outside, reported, reference, user.Actor, clock.UtcNow);
        store.Add(filing);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, FilingEntity, filing.Id, null, Snapshot(filing)));
        await store.SaveChangesAsync(ct);
        return filing;
    }

    /// <summary>Removes a filing note made by mistake; a removed 941 opens its quarter's paychecks again.</summary>
    public async Task RemoveFilingAsync(Guid id, CancellationToken ct = default)
    {
        var filing = await store.GetFilingAsync(id, ct) ?? throw new EntityNotFoundException(FilingEntity, id);
        store.Remove(filing);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Deleted, FilingEntity, filing.Id, Snapshot(filing), null));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The DOL-4 wage file for the Employer Portal's upload (layout DOL-4606): Social Security number, last name, first
    /// name, middle initial, the quarter's wages, and whether the employee was under 18. Every employee needs a number.
    /// </summary>
    public async Task<(string FileName, byte[] Content)> Dol4FileAsync(int year, int quarter, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var report = await QuarterAsync(year, quarter, ct);
        if (report.Unemployment.Rows.Count == 0)
            throw new DomainException("dol4.empty", "No Georgia wages were paid this quarter.");
        var quarterEnd = PayrollCalendar.QuarterEnd(year, quarter);
        var csv = new StringBuilder();
        foreach (var row in report.Unemployment.Rows.Select(r => (Row: r, Employee: report.Employees[r.EmployeeId])).OrderBy(r => r.Employee.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Employee.FirstName, StringComparer.OrdinalIgnoreCase))
        {
            var ssn = row.Employee.ProtectedSsn is { } stored ? protector.Unprotect(stored) : null;
            if (ssn is null || ssn.Length != 9)
                throw new DomainException("dol4.ssn_missing", $"{row.Employee.Name} has no Social Security number on file. Add it on the employee's page first.");
            var minor = row.Employee.BirthDate is { } born && born.AddYears(18) > quarterEnd ? "Y" : "N";
            csv.Append(ssn).Append(',').Append(Letters(row.Employee.LastName, 25)).Append(',').Append(Letters(row.Employee.FirstName, 20)).Append(",,")
                .Append(row.Row.Gross.ToString("0.00", CultureInfo.InvariantCulture)).Append(',').Append(minor).Append("\r\n");
        }

        // The file holds full Social Security numbers: the download is recorded.
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, FilingEntity, Guid.Empty, null,
            JsonSerializer.Serialize(new { File = "DOL-4 wage file", Year = year, Quarter = quarter, Employees = report.Unemployment.Rows.Count })));
        await store.SaveChangesAsync(ct);
        return ($"DOL-4 wages {year} Q{quarter}.csv", Encoding.ASCII.GetBytes(csv.ToString()));
    }

    /// <summary>Form 941 for the quarter, filled from the IRS's fillable PDF, with Schedule B for a semiweekly depositor.</summary>
    public async Task<(string FileName, byte[] Content)> Form941PdfAsync(int year, int quarter, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        if (!forms.Has941For(year))
            throw new DomainException("form941.no_form", $"This version of OpenBook doesn't have the IRS's Form 941 for {year} yet. Update OpenBook, or copy the figures from this page onto the form.");
        var report = await QuarterAsync(year, quarter, ct);
        // A quarter without wages has a return of zeros once there was a quarter with some.
        if (report.Paychecks == 0 && !(await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved, PaidTo: PayrollCalendar.QuarterEnd(year, quarter)), ct)).Any())
            throw new DomainException("form941.empty", "No paychecks were paid by the end of this quarter.");
        return ($"Form 941 {year} Q{quarter}.pdf", forms.Fill941(report.Federal, report.Employer, Part3(report)));
    }

    /// <summary>Part 3 of the quarter's 941: wages stopped for good in it (line 17), or the business hires for a season (line 18).</summary>
    internal static Form941Part3 Part3(QuarterReport report)
    {
        var (start, end) = (PayrollCalendar.QuarterStart(report.Year, report.Quarter), PayrollCalendar.QuarterEnd(report.Year, report.Quarter));
        return new Form941Part3(report.Settings.WagesStoppedOn is { } last && last >= start && last <= end ? last : null, report.Settings.SeasonalEmployer);
    }

    // New hires.

    /// <summary>
    /// Employees hired in the last 45 days (or the next 30) who aren't marked reported to their work state's new hire
    /// registry (Georgia and the nine states with no income tax), earliest due first.
    /// </summary>
    public async Task<IReadOnlyList<Employee>> NewHiresAsync(DateOnly today, CancellationToken ct = default)
    {
        if (!await IsOnAsync(ct))
            return [];
        return [.. (await store.ListEmployeesAsync(ct))
            .Where(e => PayrollStates.IsCalculated(e.WorkState) && e.NewHireReportedOn is null && e.HireDate >= today.AddDays(-45) && e.HireDate <= today.AddDays(30)
                && (e.EndDate is null || e.EndDate >= e.HireDate))
            .OrderBy(e => e.NewHireDue)];
    }

    public async Task<Employee> SetNewHireReportedAsync(Guid employeeId, DateOnly? on, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(employeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, employeeId);
        var before = employee.NewHireReportedOn;
        employee.SetNewHireReported(on);
        if (before != employee.NewHireReportedOn)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id,
                JsonSerializer.Serialize(new { NewHireReportedOn = before }), JsonSerializer.Serialize(new { employee.NewHireReportedOn })));
            await store.SaveChangesAsync(ct);
        }

        return employee;
    }

    // The quarter lock.

    /// <summary>
    /// Refuses a change to approved paychecks dated in a quarter whose 941 was marked filed from OpenBook: the return
    /// would no longer match. One a previous payroll service filed doesn't close it (its paychecks from before OpenBook are being typed in).
    /// </summary>
    internal static async Task EnsureQuarterOpenAsync(IPayrollStore store, DateOnly payDate, CancellationToken ct)
    {
        var (year, quarter) = (payDate.Year, PayrollCalendar.QuarterOf(payDate));
        if ((await store.ListFilingsAsync(ct)).Any(f => f.Year == year && f.Quarter == quarter && f.Form == PayrollForm.Form941 && !f.Outside))
            throw new DomainException("paycheck.quarter_filed",
                $"The 941 for quarter {quarter} of {year} is marked filed, so its paychecks can't change. Correct it on a later paycheck and file a 941-X (the guide explains), or remove the filing note if it was marked by mistake.");
    }

    // Helpers.

    /// <summary>The business's name, EIN and address for the 941: the legal name, with the company name as the trade name when they differ.</summary>
    public static PayrollEmployer Employer(Company company)
    {
        ArgumentNullException.ThrowIfNull(company);
        var legal = string.IsNullOrWhiteSpace(company.LegalName) ? company.Name : company.LegalName.Trim();
        var trade = string.Equals(legal, company.Name, StringComparison.OrdinalIgnoreCase) ? null : company.Name;
        var ein = new string((company.TaxId ?? "").Where(char.IsAsciiDigit).ToArray());
        var (street, city, state, zip) = ParseAddress(company.Address);
        return new PayrollEmployer(legal, trade, ein, street, city, state, zip, company.Phone);
    }

    /// <summary>A street from the address's first lines and the city, state and ZIP from its last ("Atlanta, GA 30303"); empty parts when it can't tell.</summary>
    public static (string Street, string City, string State, string Zip) ParseAddress(string? address)
    {
        var lines = (address ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (lines.Count == 0)
            return ("", "", "", "");
        var match = CityLine().Match(lines[^1]);
        if (match.Success && lines.Count > 1)
            return (string.Join(", ", lines.Take(lines.Count - 1)), match.Groups["city"].Value.Trim(), match.Groups["state"].Value.ToUpperInvariant(), match.Groups["zip"].Value);
        // One line: "123 Main St, Atlanta, GA 30303".
        var oneLine = OneLine().Match(lines[0]);
        if (lines.Count == 1 && oneLine.Success)
            return (oneLine.Groups["street"].Value.Trim(), oneLine.Groups["city"].Value.Trim(), oneLine.Groups["state"].Value.ToUpperInvariant(), oneLine.Groups["zip"].Value);
        return (string.Join(", ", lines), "", "", "");
    }

    [GeneratedRegex(@"^(?<city>[^,]+?),?\s+(?<state>[A-Za-z]{2})\.?\s+(?<zip>\d{5}(-\d{4})?)$")]
    private static partial Regex CityLine();

    [GeneratedRegex(@"^(?<street>.+),\s*(?<city>[^,]+?),?\s+(?<state>[A-Za-z]{2})\.?\s+(?<zip>\d{5}(-\d{4})?)$")]
    private static partial Regex OneLine();

    private static string Letters(string value, int max)
    {
        var letters = new string([.. value.Normalize(NormalizationForm.FormD).Where(c => char.IsAsciiLetter(c) || c == ' ')]).Trim();
        return letters.Length > max ? letters[..max] : letters;
    }

    /// <summary>
    /// The unemployment rate a quarter's paychecks were worked out at, for when the settings already hold a later year's:
    /// the one that gives each paycheck's tax, or, for a quarter with no taxable wages, the year's. When the quarter's
    /// paychecks have no one rate, the report shows what they took (<c>Totals</c>).
    /// </summary>
    private static (decimal? Rate, bool Totals) RateUsed(IReadOnlyList<QuarterCheck> all, int year, int quarter, Func<QuarterCheck, bool> mine,
        Func<QuarterCheck, (decimal Wages, decimal Tax)> of)
    {
        List<(decimal Wages, decimal Tax)> Taxed(Func<QuarterCheck, bool> when) => [.. all.Where(c => c.PayDate.Year == year && mine(c) && when(c)).Select(of).Where(x => x != (0m, 0m))];
        var checks = Taxed(c => PayrollCalendar.QuarterOf(c.PayDate) == quarter);
        if (checks.Count == 0)
            return (QuarterForms.RateUsed(Taxed(_ => true)), false);
        var rate = QuarterForms.RateUsed(checks);
        return (rate, rate is null);
    }

    private async Task<List<Paycheck>> ApprovedAsync(CancellationToken ct) => [.. await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved), ct)];

    /// <summary>Every approved paycheck as a form's figures, in pay order, with each one's Additional Medicare wages worked out across its year.</summary>
    internal async Task<IReadOnlyList<(Paycheck Paycheck, QuarterCheck Check)>> ChecksAsync(CancellationToken ct)
    {
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var approved = (await ApprovedAsync(ct)).OrderBy(p => p.PayDate).ThenBy(p => p.Number).ToList();
        var over = QuarterForms.AdditionalMedicareWages(approved.Select(p => (p.Id, p.EmployeeId, p.PayDate.Year, p.MedicareWages)),
            PayrollTables.Federal.OrderBy(t => t.Year).Last().AdditionalMedicareThreshold);
        bool InGeorgia(Paycheck p) => (p.WorkState ?? employees.GetValueOrDefault(p.EmployeeId)?.WorkState) == PayrollStates.Georgia
            || p.GeorgiaSutaWages > 0m || p.Amount(PayLineKind.GeorgiaIncomeTax) > 0m;
        // Georgia paychecks dated before OpenBook's first Georgia rates recorded no Georgia wages: Georgia taxes the federal wages all year.
        decimal GeorgiaWages(Paycheck p) => p.GeorgiaIncomeWages == 0m && (p.WorkState ?? (InGeorgia(p) ? PayrollStates.Georgia : null)) == PayrollStates.Georgia
            ? p.FederalIncomeWages : p.GeorgiaIncomeWages;
        return [.. approved.Select(p => (p, new QuarterCheck(p.EmployeeId, p.PayDate, p.PeriodStart, p.PeriodEnd, p.IsHistory, InGeorgia(p),
            p.Gross, p.FederalIncomeWages, p.Amount(PayLineKind.FederalIncomeTax), p.SocialSecurityWages, p.MedicareWages, over[p.Id],
            p.Amount(PayLineKind.SocialSecurity), p.Amount(PayLineKind.Medicare), p.Amount(PayLineKind.AdditionalMedicare),
            p.Amount(PayLineKind.EmployerSocialSecurity), p.Amount(PayLineKind.EmployerMedicare), p.Amount(PayLineKind.GeorgiaIncomeTax),
            p.GeorgiaSutaWages, p.Amount(PayLineKind.GeorgiaSuta), p.Amount(PayLineKind.GeorgiaSutaAssessment),
            p.FutaWages, p.Amount(PayLineKind.Futa), GeorgiaWages(p),
            p.SocialSecurityTips, p.Amount(PayLineKind.HealthPremium) + p.Amount(PayLineKind.HsaContribution), p.EmployerContributions,
            p.Lines.Where(l => PayLineKinds.IsBenefit(l.Kind)).GroupBy(l => l.Kind).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount)),
            p.Tips, p.QualifiedOvertime, p.UncollectedSocialSecurity, p.UncollectedMedicare,
            p.WorkState ?? (InGeorgia(p) ? PayrollStates.Georgia : employees.GetValueOrDefault(p.EmployeeId)?.WorkState),
            p.StateUnemploymentWages, p.Amount(PayLineKind.StateUnemployment), p.Amount(PayLineKind.StateUnemploymentAssessment),
            p.Amount(PayLineKind.StateUnemploymentEmployee), p.PaidLeaveWages, p.Amount(PayLineKind.WaPaidLeave), p.Amount(PayLineKind.WaPaidLeaveEmployer),
            p.Amount(PayLineKind.WaCares), PayrollService.HoursOn(p).Regular + PayrollService.HoursOn(p).Overtime + p.TimeOff.Total,
            p.StateIncomeWages, p.Amount(PayLineKind.StateIncomeTax))))];
    }

    private async Task<bool> IsOnAsync(CancellationToken ct) => (await companies.GetCompanyAsync(ct))?.UsesPayroll == true;

    /// <summary>Refuses with <c>payroll.off</c> while payroll is off: it changes nothing then, and makes no file or form (its pages still show the records).</summary>
    internal async Task EnsureOnAsync(CancellationToken ct)
    {
        if (!await IsOnAsync(ct))
            throw new DomainException("payroll.off", "Payroll is turned off. Turn it on from Payroll in the menu first.");
    }

    private static string Snapshot(PayrollPayment p) => JsonSerializer.Serialize(new
    {
        Agency = p.Agency.ToString(),
        p.PeriodStart,
        p.PeriodEnd,
        p.Date,
        p.Amount,
        p.Outside,
        p.BankAccountId,
        p.JournalEntryId,
        p.Reference,
        Status = p.Status.ToString(),
        p.VoidReason,
    });

    private static string Snapshot(PayrollFiling f) => JsonSerializer.Serialize(new
    {
        f.Year,
        f.Quarter,
        Form = f.Label,
        f.FiledOn,
        f.Outside,
        f.AmountReported,
        f.Reference,
    });
}
