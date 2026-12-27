using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Application.Payroll;

/// <summary>How a draft paycheck will be paid when approved, and why when it's a check for someone with direct deposit.</summary>
public sealed record PayPlan(PaidBy PaidBy, IReadOnlyList<PaycheckDeposit> Deposits, string? Why);

/// <summary>An approved paycheck paid by direct deposit that isn't in a bank file yet.</summary>
public sealed record DepositToSend(Paycheck Paycheck, string EmployeeName, DateOnly EffectiveDate, DateOnly UploadBy);

/// <summary>An account waiting for its prenote.</summary>
public sealed record PrenoteToSend(EmployeeBankAccount Account, string EmployeeName);

/// <summary>A payroll bank file, with how many paychecks or accounts it holds.</summary>
public sealed record DepositFile(AchBatch Batch, string AccountName, int Paychecks);

/// <summary>
/// Direct deposit (L10 P5): employees' bank accounts (up to three, the net pay split by amount, percent and the rest),
/// zero-dollar prenotes, and the NACHA file of a payday's net pay (one PPD batch, "PAYROLL") that the business uploads
/// to its bank, which needs an ACH origination agreement with it. OpenBook moves no money: it makes the file. A paycheck
/// paid this way credits its net pay to Net Pay Clearing; making the file moves the file's total from there to the bank
/// on its effective date, the one bank line it then matches. Account numbers are encrypted and shown as their last four;
/// the file is kept encrypted, and each download is in the audit log.
/// </summary>
public sealed class DirectDepositService(
    IPayrollStore store, Purchases.IPurchasesStore purchases, PayrollService payroll, AccountService accounts, PostingEngine engine, ILedgerStore ledger,
    Banking.IBankingStore bank, ISecretProtector protector, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string FileEntity = "payroll_deposit_file";
    public const string Source = "payroll.deposit";

    // Accounts.

    public async Task<IReadOnlyList<EmployeeBankAccount>> AccountsAsync(Guid employeeId, CancellationToken ct = default) =>
        [.. (await store.ListBankAccountsAsync(employeeId, ct)).OrderBy(a => a.Position)];

    /// <summary>
    /// Adds an account (<paramref name="accountId"/> null) or changes one. The account taking the rest stays last; others
    /// keep their order, a new one going just before it. A changed routing or account number waits while a paycheck's
    /// deposit to it isn't in a bank file yet, except on an account the bank sent a deposit back from: no file can pay
    /// that one until it's corrected, and the waiting deposits then go to it as it is now.
    /// </summary>
    public async Task<EmployeeBankAccount> SaveAccountAsync(Guid employeeId, Guid? accountId, EmployeeBankAccountCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await payroll.EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(employeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, employeeId);
        var theirs = (await store.ListBankAccountsAsync(employee.Id, ct)).OrderBy(a => a.Position).ToList();
        var before = Snapshot(theirs);
        var typed = string.IsNullOrWhiteSpace(command.AccountNumber) ? null : Ach.AccountNumber(command.AccountNumber);
        EmployeeBankAccount account;
        if (accountId is { } id)
        {
            account = theirs.SingleOrDefault(a => a.Id == id) ?? throw new EntityNotFoundException("employee_bank_account", id);
            var waiting = typed is not null || command.RoutingNumber.Trim() != account.RoutingNumber || command.Kind != account.Kind ? await UnsentAsync(account.Id, ct) : [];
            if (waiting.Count > 0 && account.StoppedOn is null)
                throw new DomainException("deposit.unsent", "A paycheck's deposit to this account isn't in a bank file yet. Make the file first, or void that paycheck, then change the account.");
            account.Update(command, typed, typed is null ? null : protector.Protect(typed), clock.UtcNow);
            foreach (var p in waiting)
            {
                var was = PayrollService.Snapshot(p, employee.Name);
                p.DepositAccountCorrected(account);
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, p.Id, was, PayrollService.Snapshot(p, employee.Name)));
            }
        }
        else
        {
            if (theirs.Count >= DirectDeposits.MaxAccounts)
                throw new DomainException("deposit.position", $"An employee can have up to {DirectDeposits.MaxAccounts} accounts.");
            if (typed is null)
                throw new DomainException("ach.account_invalid", "Enter the account number.");
            account = EmployeeBankAccount.Create(employee.Id, theirs.Count + 1, command, typed, protector.Protect(typed), clock.UtcNow);
            store.Add(account);
            theirs.Add(account);
        }

        Reorder(theirs);
        if (DirectDeposits.Problem(theirs) is { } problem)
            throw new DomainException("deposit.accounts", problem);
        // The employee's history shows the change, never an account number.
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id, before, Snapshot(theirs)));
        await store.SaveChangesAsync(ct);
        return account;
    }

    public async Task<EmployeeBankAccount?> GetAccountAsync(Guid accountId, CancellationToken ct = default) => await store.GetBankAccountAsync(accountId, ct);

    /// <summary>Removes an account. The one taking the rest can go only last; another then has to take the rest first.</summary>
    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var account = await store.GetBankAccountAsync(accountId, ct) ?? throw new EntityNotFoundException("employee_bank_account", accountId);
        if ((await UnsentAsync(account.Id, ct)).Count > 0)
            throw new DomainException("deposit.unsent", "A paycheck's deposit to this account isn't in a bank file yet. Make the file first, or void that paycheck.");
        var theirs = (await store.ListBankAccountsAsync(account.EmployeeId, ct)).OrderBy(a => a.Position).ToList();
        var before = Snapshot(theirs);
        theirs.Remove(account);
        if (account.Split == DepositSplit.Rest && theirs.Count > 0)
            throw new DomainException("deposit.rest_needed", "This account takes the rest of the pay. Change another account to take the rest first, or remove the others.");
        store.Remove(account);
        for (var i = 0; i < theirs.Count; i++)
            theirs[i].MoveTo(i + 1);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, account.EmployeeId, before, Snapshot(theirs)));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Records a return from the bank on the account, which stops pay going there until the account is changed.</summary>
    public async Task<EmployeeBankAccount> StopAccountAsync(Guid accountId, DateOnly date, string? reason, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var account = await store.GetBankAccountAsync(accountId, ct) ?? throw new EntityNotFoundException("employee_bank_account", accountId);
        var theirs = (await store.ListBankAccountsAsync(account.EmployeeId, ct)).OrderBy(a => a.Position).ToList();
        var before = Snapshot(theirs);
        account.Stop(date, reason);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, account.EmployeeId, before, Snapshot(theirs)));
        await store.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>The order the split takes them in: as they were, the one taking the rest last.</summary>
    private static void Reorder(List<EmployeeBankAccount> theirs)
    {
        var ordered = theirs.OrderBy(a => a.Split == DepositSplit.Rest ? 1 : 0).ThenBy(a => a.Position).ToList();
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].MoveTo(i + 1);
        theirs.Clear();
        theirs.AddRange(ordered);
    }

    /// <summary>Tracked: the approved paychecks with a deposit to the account that isn't in a bank file yet.</summary>
    private async Task<List<Paycheck>> UnsentAsync(Guid accountId, CancellationToken ct) =>
        [.. (await store.ListPaychecksAsync(null, ct)).Where(p => p.Status == PaycheckStatus.Approved && p.ByDirectDeposit && p.AchBatchId is null
            && p.Deposits.Any(d => d.AccountId == accountId))];

    // Paying.

    /// <summary>
    /// How a draft will be paid: by direct deposit when the employee has accounts that are all ready by the payday's
    /// effective date and it isn't marked for a check this time; otherwise by check, saying why when they have accounts.
    /// </summary>
    public static PayPlan Plan(Paycheck paycheck, Employee employee, IReadOnlyList<EmployeeBankAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(accounts);
        var theirs = accounts.Where(a => a.EmployeeId == employee.Id).OrderBy(a => a.Position).ToList();
        PayPlan Check(string? why) => new(PaidBy.Check, [], why);
        if (paycheck.IsHistory || theirs.Count == 0)
            return Check(null);
        if (paycheck.CheckThisTime)
            return Check("Paid by check this time, as chosen on the paycheck.");
        if (DirectDeposits.Problem(theirs) is { } problem)
            return Check($"By check: {employee.Name}'s direct deposit accounts need fixing. {problem}");
        var effective = DirectDeposits.EffectiveDateFor(paycheck.PayDate);
        if (theirs.FirstOrDefault(a => !a.IsReadyFor(effective)) is { } waiting)
        {
            return Check(waiting.StoppedOn is { } stopped
                ? $"By check: the bank returned a deposit to {employee.Name}'s account {waiting.Masked} on {stopped.ToString("d", CultureInfo.CurrentCulture)}. Change the account to use it again."
                : waiting.AwaitsPrenote ? $"By check: {employee.Name}'s account {waiting.Masked} waits for its prenote to be sent."
                : $"By check: {employee.Name}'s account {waiting.Masked} can take pay from {waiting.ReadyOn!.Value.ToString("d", CultureInfo.CurrentCulture)}, after its prenote.");
        }

        return paycheck.Net <= 0m ? Check(null) : new PayPlan(PaidBy.DirectDeposit, DirectDeposits.Split(paycheck.Net, theirs), null);
    }

    /// <summary>The plan for a draft, read now.</summary>
    public async Task<PayPlan> PlanAsync(Paycheck paycheck, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, paycheck.EmployeeId);
        return Plan(paycheck, employee, await store.ListBankAccountsAsync(employee.Id, ct));
    }

    /// <summary>Pays a draft by check this time, or by direct deposit again.</summary>
    public async Task<Paycheck> SetCheckThisTimeAsync(Guid paycheckId, bool check, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var paycheck = await store.GetPaycheckAsync(paycheckId, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, paycheckId);
        var name = (await store.GetEmployeeAsync(paycheck.EmployeeId, ct))?.Name ?? "";
        var before = PayrollService.Snapshot(paycheck, name);
        paycheck.PayByCheckThisTime(check);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, paycheck.Id, before, PayrollService.Snapshot(paycheck, name)));
        await store.SaveChangesAsync(ct);
        return paycheck;
    }

    /// <summary>Approved paychecks paid by direct deposit and not in a bank file yet, by pay date.</summary>
    public async Task<IReadOnlyList<DepositToSend>> ToSendAsync(CancellationToken ct = default)
    {
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        return [.. (await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved, NoBankFile: true), ct))
            .OrderBy(p => p.PayDate).ThenBy(p => p.Number)
            .Select(p =>
            {
                var effective = DirectDeposits.EffectiveDateFor(p.PayDate);
                return new DepositToSend(p, names.GetValueOrDefault(p.EmployeeId) ?? "?", effective, DirectDeposits.UploadBy(effective));
            })];
    }

    public async Task<IReadOnlyList<PrenoteToSend>> PrenotesToSendAsync(CancellationToken ct = default)
    {
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        return [.. (await store.ListBankAccountsAsync(null, ct)).Where(a => a.AwaitsPrenote && a.StoppedOn is null)
            .Select(a => new PrenoteToSend(a, employees.TryGetValue(a.EmployeeId, out var e) ? e.Name : "?"))
            .OrderBy(p => p.EmployeeName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Account.Position)];
    }

    /// <summary>
    /// Makes the bank file for the chosen paychecks (each with the employee's deposits as split when approved) from the
    /// bank account they were approved on, and moves its total from Net Pay Clearing to the bank on the effective date.
    /// Every account is looked at again: one the bank has sent a deposit back from since, or whose prenote isn't through
    /// by the effective date, is refused by name.
    /// </summary>
    public async Task<AchBatch> CreatePayFileAsync(Guid bankAccountId, DateOnly effectiveDate, IReadOnlyCollection<Guid> paycheckIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paycheckIds);
        await payroll.EnsureOnAsync(ct);
        var (account, settings) = await AchSetupAsync(bankAccountId, effectiveDate, ct);
        if (paycheckIds.Count == 0)
            throw new DomainException("ach.no_entries", "Choose at least one paycheck.");
        var payrollSettings = await store.GetSettingsAsync(ct);
        var clearing = payrollSettings?.NetPayClearingAccountId
            ?? throw new DomainException("deposit.no_clearing", "No paycheck has been approved for direct deposit yet.");
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var accountsById = (await store.ListBankAccountsAsync(null, ct)).ToDictionary(a => a.Id);

        await using var transaction = await unitOfWork.BeginAsync(ct);
        var chosen = new List<Paycheck>();
        foreach (var id in paycheckIds.Distinct())
        {
            var p = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, id);
            if (p.Status != PaycheckStatus.Approved || !p.ByDirectDeposit || p.AchBatchId is not null)
                throw new DomainException("deposit.not_eligible", $"Paycheck {p.Number} can't go in a bank file: it isn't an approved direct deposit, or it's in a file already.");
            if (p.BankAccountId != account.Id)
                throw new DomainException("deposit.other_bank", $"Paycheck {p.Number} was approved to come out of another bank account. Make its file from that account.");
            chosen.Add(p);
        }

        var entries = new List<AchEntry>();
        foreach (var p in chosen.OrderBy(p => p.Number))
        {
            var employee = employees[p.EmployeeId];
            foreach (var d in p.Deposits)
            {
                var to = accountsById.GetValueOrDefault(d.AccountId)
                    ?? throw new DomainException("deposit.account_gone", $"An account {employee.Name}'s paycheck {p.Number} pays into was removed. Void the paycheck and pay it again.");
                if (!to.IsReadyFor(effectiveDate))
                {
                    throw new DomainException("deposit.account_not_ready", to.StoppedOn is { } stopped
                        ? $"The bank sent a deposit to {employee.Name}'s account {to.Masked} back on {stopped.ToString("d", CultureInfo.CurrentCulture)}, so paycheck {p.Number} can't be paid into it. Correct the account on the employee's page, or void the paycheck and pay it by check. To send the others now, leave this one out."
                        : to.AwaitsPrenote ? $"{employee.Name}'s account {to.Masked} waits for its prenote to be sent, so paycheck {p.Number} can't be paid into it yet. To send the others now, leave this one out."
                        : $"{employee.Name}'s account {to.Masked} can take pay from {to.ReadyOn!.Value.ToString("d", CultureInfo.CurrentCulture)}, after its prenote, so paycheck {p.Number} can't be paid into it sooner. Choose a later effective date, or leave this one out.");
                }

                var number = protector.Unprotect(to.ProtectedAccountNumber)
                    ?? throw new DomainException("ach.account_unreadable", $"{employee.Name}'s account {to.Masked} can't be read on this computer. Enter it again.");
                entries.Add(new AchEntry(to.RoutingNumber, number, to.Kind, d.Amount, p.Number.ToString(CultureInfo.InvariantCulture), employee.Name, Personal: true));
            }
        }

        var batchId = Guid.CreateVersion7();
        var total = entries.Sum(e => e.Amount);
        var memo = JournalEntry.Fit($"Direct deposit file for {effectiveDate:MMM d, yyyy}: {chosen.Count} paycheck{(chosen.Count == 1 ? "" : "s")}");
        var entry = await engine.StageAsync(new PostJournalEntryCommand(effectiveDate,
            [JournalLineDraft.Dr(clearing, total, "Net pay sent by direct deposit"), JournalLineDraft.Cr(account.Id, total, "Direct deposit file")],
            memo, Source, batchId), ct);
        var batch = await BuildAsync(settings, account.Id, effectiveDate, entries, AchPurpose.Payroll, batchId, entry.Id, ct);
        var now = clock.UtcNow;
        foreach (var p in chosen)
        {
            var name = employees[p.EmployeeId].Name;
            var was = PayrollService.Snapshot(p, name);
            p.InBankFile(batch.Id);
            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, p.Id, was, PayrollService.Snapshot(p, name)));
        }

        store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Created, FileEntity, batch.Id, null, FileSnapshot(batch, chosen.Select(p => p.Number))));
        await store.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return batch;
    }

    /// <summary>A file of zero-dollar prenotes for the chosen accounts; each can take pay three banking days after its effective date.</summary>
    public async Task<AchBatch> CreatePrenoteFileAsync(Guid bankAccountId, DateOnly effectiveDate, IReadOnlyCollection<Guid> accountIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        await payroll.EnsureOnAsync(ct);
        var (account, settings) = await AchSetupAsync(bankAccountId, effectiveDate, ct);
        if (accountIds.Count == 0)
            throw new DomainException("ach.no_entries", "Choose at least one account.");
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var chosen = new List<EmployeeBankAccount>();
        foreach (var id in accountIds.Distinct())
        {
            var a = await store.GetBankAccountAsync(id, ct) ?? throw new EntityNotFoundException("employee_bank_account", id);
            if (!a.AwaitsPrenote || a.StoppedOn is not null)
                throw new DomainException("deposit.prenote_not_due", $"{employees[a.EmployeeId].Name}'s account {a.Masked} isn't waiting for a prenote.");
            chosen.Add(a);
        }

        var entries = chosen.Select(a => new AchEntry(a.RoutingNumber,
            protector.Unprotect(a.ProtectedAccountNumber) ?? throw new DomainException("ach.account_unreadable", $"{employees[a.EmployeeId].Name}'s account {a.Masked} can't be read on this computer. Enter it again."),
            a.Kind, 0m, "PRENOTE", employees[a.EmployeeId].Name, Personal: true, Prenote: true)).ToList();
        var batch = await BuildAsync(settings, account.Id, effectiveDate, entries, AchPurpose.Prenote, Guid.CreateVersion7(), null, ct);
        var now = clock.UtcNow;
        foreach (var group in chosen.GroupBy(a => a.EmployeeId))
        {
            var theirs = (await store.ListBankAccountsAsync(group.Key, ct)).OrderBy(a => a.Position).ToList();
            var before = Snapshot(theirs);
            foreach (var a in group)
                a.PrenoteSent(batch.Id, effectiveDate);
            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, group.Key, before, Snapshot(theirs)));
        }

        store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Created, FileEntity, batch.Id, null, FileSnapshot(batch, [])));
        await store.SaveChangesAsync(ct);
        return batch;
    }

    /// <summary>
    /// Withdraws a file the bank never got (or refused): a pay file's entry is voided and its paychecks can go in another;
    /// a prenote file's accounts wait for a prenote again. Refused once a pay file's money has come through the bank.
    /// </summary>
    public async Task<AchBatch> WithdrawFileAsync(Guid batchId, string? reason, CancellationToken ct = default)
    {
        var batch = await store.GetBankFileForChangeAsync(batchId, ct) ?? throw new EntityNotFoundException(FileEntity, batchId);
        if (batch.JournalEntryId is { } entryId
            && ((await bank.ListFeedItemsAsync(batch.AccountId, ct)).Any(i => i.MatchedEntryIds.Contains(entryId)) || await ledger.IsInReconciliationAsync(entryId, ct)))
            throw new DomainException("ach.payment_cleared", "This file's money has come through the bank (matched to a bank line or reconciled), so the bank had the file. Leave it as it is.");
        var now = clock.UtcNow;
        await using var transaction = await unitOfWork.BeginAsync(ct);
        batch.Withdraw(now, reason);
        if (batch.JournalEntryId is { } voided)
            await engine.StageVoidAsync(voided, batch.WithdrawReason ?? "Direct deposit file withdrawn", fromDocument: true, ct);
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        foreach (var p in (await store.ListPaychecksAsync(null, ct)).Where(p => p.AchBatchId == batch.Id))
        {
            var was = PayrollService.Snapshot(p, names.GetValueOrDefault(p.EmployeeId) ?? "");
            p.BankFileWithdrawn();
            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, p.Id, was, PayrollService.Snapshot(p, names.GetValueOrDefault(p.EmployeeId) ?? "")));
        }

        foreach (var a in (await store.ListBankAccountsAsync(null, ct)).Where(a => a.PrenoteBatchId == batch.Id))
            a.PrenoteWithdrawn();
        store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, FileEntity, batch.Id, null,
            JsonSerializer.Serialize(new { batch.WithdrawnAt, batch.WithdrawReason })));
        await store.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return batch;
    }

    /// <summary>Payroll's bank files, newest first.</summary>
    public async Task<IReadOnlyList<DepositFile>> FilesAsync(CancellationToken ct = default)
    {
        var chart = await accounts.GetChartAsync(ct);
        var paychecks = (await store.ListPaychecksAsync(null, ct)).Where(p => p.AchBatchId is not null).GroupBy(p => p.AchBatchId!.Value).ToDictionary(g => g.Key, g => g.Count());
        return [.. (await store.ListBankFilesAsync(ct)).Select(b => new DepositFile(b, chart.Find(b.AccountId)?.Name ?? "?", paychecks.GetValueOrDefault(b.Id)))];
    }

    /// <summary>The file itself, to upload to the bank; each download is in the audit log, since it holds account numbers.</summary>
    public async Task<(string Name, string Text)> DownloadAsync(Guid batchId, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var batch = await store.GetBankFileForChangeAsync(batchId, ct) ?? throw new EntityNotFoundException(FileEntity, batchId);
        if (batch.WithdrawnAt is not null)
            throw new DomainException("ach.withdrawn", "This file was withdrawn, so it isn't to be sent. Make a new file.");
        var text = batch.ProtectedContent is { } stored
            ? protector.Unprotect(stored) ?? throw new DomainException("ach.file_unreadable", "This file can't be read on this computer, because the keys it was encrypted with aren't here. Make it again.")
            : batch.UnprotectedContent;
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, FileEntity, batch.Id, null, null));
        await store.SaveChangesAsync(ct);
        var kind = batch.Purpose == AchPurpose.Prenote ? "prenote" : "payroll";
        return (FormattableString.Invariant($"{kind}-{batch.EffectiveDate:yyyyMMdd}-{batch.CreatedAt.ToUniversalTime():yyyyMMdd}-{batch.FileIdModifier}.txt"), text);
    }

    /// <summary>The bank account with its ACH details, and an effective date a bank takes: today or later, on a banking day.</summary>
    private async Task<(Account Account, AchSettings Settings)> AchSetupAsync(Guid bankAccountId, DateOnly effectiveDate, CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        var account = chart.Find(bankAccountId);
        if (account is null || account.Type != AccountType.Bank)
            throw new DomainException("paycheck.bank_required", "Choose the bank account the pay comes out of.");
        var settings = await purchases.GetAchSettingsAsync(account.Id, ct)
            ?? throw new DomainException("ach.not_set_up", $"Enter the bank's ACH details for {account.Name} first (Purchases, ACH payments).");
        if (effectiveDate < CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone))
            throw new DomainException("ach.date_past", "The effective date can't be in the past.");
        if (!DirectDeposits.IsBankingDay(effectiveDate))
            throw new DomainException("ach.date_not_banking", "Banks don't settle on weekends or Federal Reserve holidays. Choose a banking day.");
        return (account, settings);
    }

    private async Task<AchBatch> BuildAsync(AchSettings settings, Guid accountId, DateOnly effectiveDate, List<AchEntry> entries, AchPurpose purpose, Guid id, Guid? entryId,
        CancellationToken ct)
    {
        var now = clock.UtcNow;
        var today = CompanyTime.TodayAt(now, CompanyTime.Zone);
        // The bank tells a day's files apart by origin and modifier: bill files and payroll files count together.
        var sentToday = 0;
        foreach (var sharing in await purchases.ListAccountsSharingOriginAsync(settings, ct))
            sentToday += (await purchases.ListAchBatchesAsync(sharing, ct)).Count(b => CompanyTime.TodayAt(b.CreatedAt, CompanyTime.Zone) == today);
        var modifier = sentToday < 26 ? (char)('A' + sentToday) : sentToday < 36 ? (char)('0' + sentToday - 26)
            : throw new DomainException("ach.too_many_files", "A bank account can send at most 36 ACH files a day.");
        var content = Ach.Build(settings, entries, effectiveDate, now.InCompanyTime().DateTime, modifier, DirectDeposits.EntryDescription);
        var batch = AchBatch.Create(accountId, effectiveDate, modifier, entries.Count, entries.Sum(e => e.Amount), protector.Protect(content), now, purpose, id, entryId);
        purchases.Add(batch);
        return batch;
    }

    /// <summary>The accounts as the audit log keeps them: never an account number.</summary>
    private static string Snapshot(IEnumerable<EmployeeBankAccount> accounts) => JsonSerializer.Serialize(new
    {
        DirectDeposit = accounts.OrderBy(a => a.Position).Select(a => new
        {
            a.Position,
            a.RoutingNumber,
            Account = a.Masked,
            Kind = a.Kind.ToString(),
            Split = a.Split.ToString(),
            a.SplitValue,
            a.PrenoteWanted,
            a.PrenoteDate,
            a.StoppedOn,
            a.StopReason,
        }).ToList(),
    });

    private static string FileSnapshot(AchBatch batch, IEnumerable<int> paychecks) => JsonSerializer.Serialize(new
    {
        batch.AccountId,
        Purpose = batch.Purpose.ToString(),
        batch.EffectiveDate,
        batch.EntryCount,
        batch.Total,
        Paychecks = paychecks.ToList(),
    });
}
