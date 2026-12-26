using OpenBook.Application.Companies;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Banking;

/// <summary>A numbered check written on the account, as it goes in the issue file.</summary>
public sealed record PositivePayCheck(CheckKind Kind, Guid Id, DateOnly Date, string Number, decimal Amount, string Payee, bool Void);

public sealed record PositivePayFile(string FileName, byte[] Content, int Count, decimal Total);

/// <summary>A numbered paycheck written on the account, for someone who may not see payroll to be told of (see <see cref="PositivePayService.PaychecksLeftOutAsync"/>).</summary>
public sealed record PaycheckLeftOut(Guid Id, DateOnly Date, string Number, decimal Amount, string Employee, bool Void);

/// <param name="BankAccountNumber">The account number at the bank; remembered for the next export.</param>
public sealed record PositivePayOptions(string? BankAccountNumber, PositivePayDateFormat DateFormat, bool IncludeHeader);

/// <summary>
/// Positive pay issue files: every numbered check written on a bank account in a date range (expenses, bill payments and
/// the rest, and paychecks when whoever makes the file may see payroll), voided ones marked void, as a CSV the bank's positive pay upload takes. The layout is remembered per
/// account, and so is how far exports have gone, so the next one can pick up the day after.
/// </summary>
public sealed class PositivePayService(
    IBankingStore bank,
    IPurchasesStore purchases,
    Sales.ISalesStore sales,
    AccountService accounts,
    Payroll.IPayrollStore payroll,
    IClock clock,
    ICurrentUser user)
{
    private const int MaxCheckNumberLength = 15;

    public async Task<PositivePaySettings> SettingsAsync(Guid accountId, CancellationToken ct = default)
    {
        EnsureBank((await accounts.GetChartAsync(ct)).Get(accountId));
        return await bank.GetPositivePaySettingsAsync(accountId, ct) ?? PositivePaySettings.For(accountId);
    }

    /// <summary>Checks dated in the range, oldest first, to send again. Only numeric references count as check numbers.</summary>
    /// <param name="withPaychecks">Paychecks too: only for someone who may see payroll, since the file has each name and amount.</param>
    public Task<IReadOnlyList<PositivePayCheck>> ListAsync(Guid accountId, DateOnly from, DateOnly to, bool withPaychecks = false, CancellationToken ct = default) =>
        to < from
            ? throw new DomainException("positive_pay.range_invalid", "The end date is before the start date.")
            : ChecksAsync(accountId, (date, _) => date >= from && date <= to, withPaychecks, ct);

    /// <summary>
    /// What the bank hasn't been told yet, whatever its date: new checks, and voids of ones it knows of. The first file for
    /// an account goes back <see cref="FirstFileDays"/> days, because older checks have long cleared; a range sends those.
    /// </summary>
    public async Task<IReadOnlyList<PositivePayCheck>> UnsentAsync(Guid accountId, bool withPaychecks = false, CancellationToken ct = default)
    {
        var sentBefore = (await bank.GetPositivePaySettingsAsync(accountId, ct))?.LastExportedAt is not null;
        var from = sentBefore ? DateOnly.MinValue : CompanyTime.Today.AddDays(-FirstFileDays);
        return await ChecksAsync(accountId, (date, needsSending) => needsSending && date >= from, withPaychecks, ct);
    }

    /// <summary>How far back the first file for an account looks.</summary>
    public const int FirstFileDays = 90;

    /// <summary>How far back paychecks are named when no dates are given.</summary>
    public const int PaycheckDays = 30;

    /// <summary>
    /// Paychecks paid by numbered check from the account that the bank hasn't been told of, oldest first. They're only in a
    /// file made by someone who may see payroll: what each person is paid stays with payroll. So the page tells anyone else
    /// their numbers. With no dates, those of the last <see cref="PaycheckDays"/> days and any dated ahead.
    /// </summary>
    public async Task<IReadOnlyList<PaycheckLeftOut>> PaychecksLeftOutAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var filter = new Payroll.PaycheckFilter(PaidFrom: from ?? (to is null ? CompanyTime.Today.AddDays(-PaycheckDays) : null), PaidTo: to);
        var paychecks = (await payroll.ReadPaychecksAsync(filter, ct)).Where(p => p.Number > 0 && p.BankAccountId == accountId && !p.IsHistory && IsCheckNumber(p.CheckNumber)
            && (from is not null || to is not null || p.NeedsSendingToBank(p.Status == Domain.Payroll.PaycheckStatus.Voided))).ToList();
        if (paychecks.Count == 0)
            return [];
        var names = (await payroll.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        return [.. paychecks.OrderBy(p => p.PayDate).ThenBy(p => p.CheckNumber!.Trim().Length).ThenBy(p => p.CheckNumber, StringComparer.Ordinal)
            .Select(p => new PaycheckLeftOut(p.Id, p.PayDate, p.CheckNumber!.Trim(), p.Net, names.GetValueOrDefault(p.EmployeeId) ?? "", p.Status == Domain.Payroll.PaycheckStatus.Voided))];
    }

    private async Task<IReadOnlyList<PositivePayCheck>> ChecksAsync(Guid accountId, Func<DateOnly, bool, bool> wanted, bool withPaychecks, CancellationToken ct)
    {
        EnsureBank((await accounts.GetChartAsync(ct)).Get(accountId));
        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
        // Spends from statement or feed lines are money that has already left, and their reference is the bank's own.
        var expenses = (await bank.ListAllTransactionsAsync(ct))
            .Where(t => t.AccountId == accountId && t.Kind == BankTransactionKind.Spend && t.ImportBatchId is null && IsCheckNumber(t.Reference)
                && wanted(t.Date, t.NeedsSendingToBank(t.Status == BankTransactionStatus.Voided)))
            .Select(t => new PositivePayCheck(CheckKind.Expense, t.Id, t.Date, t.Reference!.Trim(), t.Amount,
                t.Payee ?? (t.VendorId is { } v ? vendors.GetValueOrDefault(v) : null) ?? string.Empty, t.Status == BankTransactionStatus.Voided));
        var payments = (await purchases.ListPaymentsAsync(null, ct))
            .Where(p => p.PaymentAccountId == accountId && p.AchBatchId is null && p.ImportBatchId is null && IsCheckNumber(p.Reference)
                && wanted(p.Date, p.NeedsSendingToBank(p.Status == DocumentStatus.Voided)))
            .Select(p => new PositivePayCheck(CheckKind.BillPayment, p.Id, p.Date, p.Reference!.Trim(), p.NetPaid,
                vendors.GetValueOrDefault(p.VendorId) ?? string.Empty, p.Status == DocumentStatus.Voided));
        var deposits = (await purchases.ListVendorDepositsAsync(null, ct))
            .Where(d => d.PaidFromAccountId == accountId && IsCheckNumber(d.Reference) && wanted(d.Date, d.NeedsSendingToBank(d.Status == DocumentStatus.Voided)))
            .Select(d => new PositivePayCheck(CheckKind.VendorDeposit, d.Id, d.Date, d.Reference!.Trim(), d.Amount,
                vendors.GetValueOrDefault(d.VendorId) ?? string.Empty, d.Status == DocumentStatus.Voided));
        var customers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id, c => c.DisplayName);
        var refunds = (await sales.ListRefundsAsync(null, ct))
            .Where(r => r.PaymentAccountId == accountId && IsCheckNumber(r.Reference) && wanted(r.Date, r.NeedsSendingToBank(r.Status == DocumentStatus.Voided)))
            .Select(r => new PositivePayCheck(CheckKind.CustomerRefund, r.Id, r.Date, r.Reference!.Trim(), r.Amount,
                customers.GetValueOrDefault(r.CustomerId) ?? string.Empty, r.Status == DocumentStatus.Voided));
        var retainerRefunds = (await sales.ListRetainersAsync(null, ct))
            .SelectMany(r => r.Refunds.Select(f => (Retainer: r, Refund: f)))
            .Where(x => x.Refund.PaymentAccountId == accountId && IsCheckNumber(x.Refund.Reference)
                && wanted(x.Refund.Date, x.Refund.NeedsSendingToBank(x.Refund.IsVoided)))
            .Select(x => new PositivePayCheck(CheckKind.RetainerRefund, x.Refund.Id, x.Refund.Date, x.Refund.Reference!.Trim(), x.Refund.Amount,
                customers.GetValueOrDefault(x.Retainer.CustomerId) ?? string.Empty, x.Refund.IsVoided));
        IEnumerable<PositivePayCheck> paychecks = [];
        if (withPaychecks)
        {
            var staff = (await payroll.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
            paychecks = (await payroll.ReadPaychecksAsync(new Payroll.PaycheckFilter(), ct))
                .Where(p => p.Number > 0 && p.BankAccountId == accountId && !p.IsHistory && IsCheckNumber(p.CheckNumber)
                    && wanted(p.PayDate, p.NeedsSendingToBank(p.Status == Domain.Payroll.PaycheckStatus.Voided)))
                .Select(p => new PositivePayCheck(CheckKind.Paycheck, p.Id, p.PayDate, p.CheckNumber!.Trim(), p.Net, staff.GetValueOrDefault(p.EmployeeId) ?? string.Empty,
                    p.Status == Domain.Payroll.PaycheckStatus.Voided));
        }

        return expenses.Concat(payments).Concat(paychecks).Concat(deposits).Concat(refunds).Concat(retainerRefunds)
            .OrderBy(c => c.Date)
            .ThenBy(c => c.Number.Length)
            .ThenBy(c => c.Number, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Writes the issue file and records, check by check, what the bank now knows. With no dates it holds everything the
    /// bank hasn't had; with dates, those dates' checks, to send again.
    /// </summary>
    public async Task<PositivePayFile> ExportAsync(Guid accountId, DateOnly? from, DateOnly? to, PositivePayOptions options, bool withPaychecks = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var today = CompanyTime.Today;
        var ranged = from is not null || to is not null;
        var checks = ranged ? await ListAsync(accountId, from ?? DateOnly.MinValue, to ?? today, withPaychecks, ct) : await UnsentAsync(accountId, withPaychecks, ct);
        if (checks.Count == 0)
            throw new DomainException("positive_pay.no_checks", ranged ? "There are no numbered checks on this account in that range." : "The bank knows of every numbered check on this account.");

        var settings = await bank.GetPositivePaySettingsAsync(accountId, ct);
        if (settings is null)
        {
            settings = PositivePaySettings.For(accountId);
            bank.Add(settings);
        }

        settings.Update(options.BankAccountNumber, options.DateFormat, options.IncludeHeader);
        if (settings.BankAccountNumber is null)
            throw new DomainException("positive_pay.account_number_required", "Enter the account number at the bank; positive pay files need it on every line.");

        var csv = new StringBuilder();
        void Line(params string[] fields) => csv.Append(string.Join(',', fields.Select(ReportCsv.Quote))).Append("\r\n");
        if (settings.IncludeHeader)
            Line("Account Number", "Check Number", "Issue Date", "Amount", "Payee", "Void");
        foreach (var check in checks)
        {
            Line(settings.BankAccountNumber, check.Number, Format(check.Date, settings.DateFormat),
                check.Amount.ToString("0.00", CultureInfo.InvariantCulture), Ascii(check.Payee), check.Void ? "V" : "");
        }

        var now = clock.UtcNow;
        foreach (var check in checks)
        {
            switch (check.Kind)
            {
                case CheckKind.Expense:
                    (await bank.GetTransactionAsync(check.Id, ct))!.MarkSentToBank(now, check.Void);
                    break;
                case CheckKind.Paycheck:
                    (await payroll.GetPaycheckAsync(check.Id, ct))!.MarkSentToBank(now, check.Void);
                    break;
                case CheckKind.CustomerRefund:
                    (await sales.GetRefundAsync(check.Id, ct))!.MarkSentToBank(now, check.Void);
                    break;
                case CheckKind.VendorDeposit:
                    (await purchases.GetVendorDepositAsync(check.Id, ct))!.MarkSentToBank(now, check.Void);
                    break;
                case CheckKind.RetainerRefund:
                    (await sales.GetRetainerByRefundAsync(check.Id, ct))!.Refunds.Single(f => f.Id == check.Id).MarkSentToBank(now, check.Void);
                    break;
                default:
                    (await purchases.GetPaymentAsync(check.Id, ct))!.MarkSentToBank(now, check.Void);
                    break;
            }
        }

        settings.Exported(now, to ?? today);
        var total = checks.Where(c => !c.Void).Sum(c => c.Amount);
        bank.Add(AuditRecord.Create(now, user.Actor, AuditAction.Created, "positive_pay_export", accountId, null, JsonSerializer.Serialize(new
        {
            AccountId = accountId,
            From = from,
            To = to,
            Checks = checks.Count,
            Voids = checks.Count(c => c.Void),
            Total = total,
        })));
        await bank.SaveChangesAsync(ct);

        var name = (await accounts.GetChartAsync(ct)).Get(accountId).Name;
        var safe = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        var fileName = FormattableString.Invariant($"positive-pay-{(safe.Length == 0 ? "account" : safe)}-{(ranged ? $"{from ?? to:yyyyMMdd}-{to ?? today:yyyyMMdd}" : $"{today:yyyyMMdd}")}.csv");
        return new PositivePayFile(fileName, Encoding.ASCII.GetBytes(csv.ToString()), checks.Count, total);
    }

    public static string Format(DateOnly date, PositivePayDateFormat format) => format switch
    {
        PositivePayDateFormat.YearMonthDay => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        PositivePayDateFormat.MonthDayYearCompact => date.ToString("MMddyyyy", CultureInfo.InvariantCulture),
        _ => date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
    };

    public static bool IsCheckNumber(string? reference) =>
        reference?.Trim() is { Length: > 0 and <= MaxCheckNumberLength } r && r.All(char.IsAsciiDigit);

    private static void EnsureBank(Account account)
    {
        if (account.Type != AccountType.Bank)
            throw new DomainException("positive_pay.not_bank", "Positive pay is for checking accounts (Bank type).");
    }

    /// <summary>Bank upload formats are plain ASCII: accents are dropped and anything else becomes a space.</summary>
    private static string Ascii(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            plain.Append(c is >= ' ' and <= '~' ? c : ' ');
        }

        var result = plain.ToString().Trim();
        return result.Length > 80 ? result[..80] : result;
    }
}
