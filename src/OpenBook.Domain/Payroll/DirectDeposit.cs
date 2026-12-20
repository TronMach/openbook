using System.Globalization;
using System.Text.Json;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;

namespace OpenBook.Domain.Payroll;

/// <summary>How much of the net pay goes to one of an employee's accounts.</summary>
public enum DepositSplit
{
    /// <summary>A fixed amount (or what's left, when the pay is less).</summary>
    Amount,

    /// <summary>A percent of the net pay.</summary>
    Percent,

    /// <summary>What's left after the others: the last account.</summary>
    Rest,
}

/// <summary>Whether a paycheck's net pay goes out as a check or by direct deposit.</summary>
public enum PaidBy
{
    Check,
    DirectDeposit,
}

/// <summary>What an employee's account form sends; a blank account number keeps the one on file.</summary>
/// <param name="Prenote">Send a zero-dollar prenote first, and pay into the account only after it.</param>
public sealed record EmployeeBankAccountCommand(string RoutingNumber, string? AccountNumber, BankAccountKind Kind, DepositSplit Split, decimal? SplitValue,
    bool Prenote);

/// <summary>
/// One of an employee's direct deposit accounts (L10 P5), up to three. The account number is kept encrypted by the
/// server's secret protector and shown as its last four; routing numbers are public. With a prenote wanted, no pay goes
/// to the account until a prenote has been in a file <see cref="DirectDeposits.PrenoteWaitDays"/> banking days earlier.
/// A return from the bank stops the account (<see cref="StoppedOn"/>) until it's changed.
/// </summary>
public sealed class EmployeeBankAccount
{
    private EmployeeBankAccount()
    {
        RoutingNumber = string.Empty;
        ProtectedAccountNumber = string.Empty;
        AccountLast4 = string.Empty;
    }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public int Position { get; private set; }
    public string RoutingNumber { get; private set; }
    public string ProtectedAccountNumber { get; private set; }
    public string AccountLast4 { get; private set; }
    public BankAccountKind Kind { get; private set; }
    public DepositSplit Split { get; private set; }

    /// <summary>The amount or the percent; null for the rest.</summary>
    public decimal? SplitValue { get; private set; }

    public bool PrenoteWanted { get; private set; }

    /// <summary>The prenote file it went in, and that file's effective date; null until sent (or when withdrawn).</summary>
    public Guid? PrenoteBatchId { get; private set; }

    public DateOnly? PrenoteDate { get; private set; }

    /// <summary>When a return from the bank stopped it, and the bank's reason (R01 insufficient funds, R03 no account…).</summary>
    public DateOnly? StoppedOn { get; private set; }

    public string? StopReason { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public string Masked => $"•••• {AccountLast4}";

    /// <summary>"Checking •••• 1234, the rest", for the employee page and the stub.</summary>
    public string Describe(IFormatProvider? format = null) => Split switch
    {
        DepositSplit.Amount => $"{Kind} {Masked}, {SplitValue!.Value.ToString("N2", format ?? CultureInfo.CurrentCulture)}",
        DepositSplit.Percent => $"{Kind} {Masked}, {SplitValue!.Value.ToString("0.##", format ?? CultureInfo.CurrentCulture)}%",
        _ => $"{Kind} {Masked}, the rest",
    };

    /// <summary>Waiting for its prenote to be sent, or for the days after it.</summary>
    public bool AwaitsPrenote => PrenoteWanted && PrenoteDate is null;

    /// <summary>The first effective date pay can go to it: null while it waits for a prenote or is stopped.</summary>
    public DateOnly? ReadyOn => StoppedOn is not null || AwaitsPrenote ? null
        : PrenoteWanted ? PayrollCalendar.AddBusinessDays(PrenoteDate!.Value, DirectDeposits.PrenoteWaitDays, HolidayCalendar.FederalReserve)
        : DateOnly.MinValue;

    public bool IsReadyFor(DateOnly effectiveDate) => ReadyOn is { } ready && ready <= effectiveDate;

    public static EmployeeBankAccount Create(Guid employeeId, int position, EmployeeBankAccountCommand command, string accountNumber, string protectedAccountNumber,
        DateTimeOffset now)
    {
        var account = new EmployeeBankAccount { Id = Guid.CreateVersion7(), EmployeeId = employeeId };
        account.MoveTo(position);
        account.Update(command, accountNumber, protectedAccountNumber, now);
        return account;
    }

    /// <summary>
    /// Changes it; <paramref name="accountNumber"/> is the plain number when it's typed (checked here), with what's stored
    /// for it, and null keeps the one on file. A new routing or account number starts over: the stop is cleared and, with a prenote wanted, a new
    /// prenote is due. Changing only the split keeps both.
    /// </summary>
    public void Update(EmployeeBankAccountCommand command, string? accountNumber, string? protectedAccountNumber, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(command);
        var routing = Ach.Routing(command.RoutingNumber);
        if (!Enum.IsDefined(command.Kind))
            throw new DomainException("ach.account_kind_invalid", "Choose checking or savings.");
        var changed = routing != RoutingNumber || command.Kind != Kind;
        if (accountNumber is not null)
        {
            var number = Ach.AccountNumber(accountNumber);
            // Typed again is taken as new: the stored number is encrypted, so it can't be compared.
            changed = true;
            ProtectedAccountNumber = protectedAccountNumber ?? throw new ArgumentNullException(nameof(protectedAccountNumber));
            AccountLast4 = number.Length <= 4 ? number : number[^4..];
        }
        else if (ProtectedAccountNumber.Length == 0)
            throw new DomainException("ach.account_invalid", "Enter the account number.");

        (SplitValue, Split) = (DirectDeposits.CheckSplit(command.Split, command.SplitValue), command.Split);
        (RoutingNumber, Kind) = (routing, command.Kind);
        if (changed || command.Prenote != PrenoteWanted)
        {
            (PrenoteBatchId, PrenoteDate) = (null, null);
            (StoppedOn, StopReason) = changed ? (null, null) : (StoppedOn, StopReason);
        }

        PrenoteWanted = command.Prenote;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Its place in the order the split takes the accounts in, 1 to 3.</summary>
    public void MoveTo(int position) =>
        Position = position is >= 1 and <= DirectDeposits.MaxAccounts ? position
            : throw new DomainException("deposit.position", $"An employee can have up to {DirectDeposits.MaxAccounts} accounts.");

    public void PrenoteSent(Guid batchId, DateOnly effectiveDate)
    {
        if (!AwaitsPrenote)
            throw new DomainException("deposit.prenote_not_due", "This account isn't waiting for a prenote.");
        (PrenoteBatchId, PrenoteDate) = (batchId, effectiveDate);
    }

    /// <summary>Its prenote file was withdrawn: the prenote is due again.</summary>
    public void PrenoteWithdrawn() => (PrenoteBatchId, PrenoteDate) = (null, null);

    /// <summary>The bank returned an entry to it: no more pay goes there until the account is changed.</summary>
    public void Stop(DateOnly date, string? reason) =>
        (StoppedOn, StopReason) = (date, Text.Optional(reason, 100, "deposit.reason_too_long", "Reason")
            ?? throw new DomainException("deposit.reason_required", "Enter the bank's reason (its return code, R01 to R85, and what it says)."));
}

/// <summary>One part of a paycheck's net pay, to one of the employee's accounts, as it was when approved.</summary>
public sealed record PaycheckDeposit(Guid AccountId, string Last4, BankAccountKind Kind, decimal Amount);

/// <summary>Direct deposit's rules: how net pay splits over an employee's accounts, prenotes, and the banking days a file needs.</summary>
public static class DirectDeposits
{
    public const int MaxAccounts = 3;

    /// <summary>Banking days after a prenote's effective date before pay goes to the account (the long-standing Nacha wait).</summary>
    public const int PrenoteWaitDays = 3;

    /// <summary>Banking days before the effective date that banks usually want the file by.</summary>
    public const int UploadDaysBefore = 2;

    /// <summary>The batch description employees' statements show.</summary>
    public const string EntryDescription = "PAYROLL";

    internal static decimal? CheckSplit(DepositSplit split, decimal? value) => split switch
    {
        DepositSplit.Amount => value is > 0m and <= Money.MaxAmount && decimal.Round(value.Value, 2) == value
            ? value : throw new DomainException("deposit.amount", "Enter the amount to deposit, in cents."),
        DepositSplit.Percent => value is > 0m and <= 100m && decimal.Round(value.Value, 2) == value
            ? value : throw new DomainException("deposit.percent", "Enter the percent to deposit, above 0 and up to 100."),
        DepositSplit.Rest => null,
        _ => throw new DomainException("deposit.split", "Choose how much goes to the account."),
    };

    /// <summary>
    /// What's wrong with a set of accounts, or null: at most three, in different places, exactly one taking the rest and
    /// that one last, and no account repeated.
    /// </summary>
    public static string? Problem(IReadOnlyList<EmployeeBankAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (accounts.Count == 0)
            return null;
        if (accounts.Count > MaxAccounts)
            return $"An employee can have up to {MaxAccounts} accounts.";
        if (accounts.Select(a => a.Position).Distinct().Count() != accounts.Count)
            return "Two accounts are in the same place in the order.";
        var ordered = accounts.OrderBy(a => a.Position).ToList();
        if (ordered.Count(a => a.Split == DepositSplit.Rest) != 1 || ordered[^1].Split != DepositSplit.Rest)
            return "The last account takes the rest of the pay, and only that one.";
        if (ordered.Where(a => a.Split == DepositSplit.Percent).Sum(a => a.SplitValue) >= 100m)
            return "The percents add up to 100 or more, leaving nothing for the last account.";
        return null;
    }

    /// <summary>
    /// The net pay over the accounts in their order: a fixed amount or a percent of the net (to the cent) each, as far as
    /// the pay goes, and the rest to the last. Accounts that get nothing are left out.
    /// </summary>
    public static IReadOnlyList<PaycheckDeposit> Split(decimal net, IReadOnlyList<EmployeeBankAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (Problem(accounts) is { } problem)
            throw new DomainException("deposit.accounts", problem);
        if (net < 0m || decimal.Round(net, 2) != net)
            throw new DomainException("deposit.net", "Net pay is zero or more, in cents.");
        var left = net;
        var parts = new List<PaycheckDeposit>();
        foreach (var a in accounts.OrderBy(a => a.Position))
        {
            var wanted = a.Split switch
            {
                DepositSplit.Amount => a.SplitValue!.Value,
                DepositSplit.Percent => decimal.Round(net * a.SplitValue!.Value / 100m, 2, MidpointRounding.AwayFromZero),
                _ => left,
            };
            var amount = Math.Min(wanted, left);
            left -= amount;
            if (amount > 0m)
                parts.Add(new PaycheckDeposit(a.Id, a.AccountLast4, a.Kind, amount));
        }

        return parts;
    }

    /// <summary>The effective date for a payday: the payday itself, or the banking day before when it's a weekend or holiday.</summary>
    public static DateOnly EffectiveDateFor(DateOnly payDate) => PayrollCalendar.OnOrBefore(payDate, HolidayCalendar.FederalReserve);

    /// <summary>The last day to upload a file to the bank for an effective date: <see cref="UploadDaysBefore"/> banking days before it.</summary>
    public static DateOnly UploadBy(DateOnly effectiveDate) => PayrollCalendar.SubtractBusinessDays(effectiveDate, UploadDaysBefore, HolidayCalendar.FederalReserve);

    public static bool IsBankingDay(DateOnly day) => PayrollCalendar.IsBusinessDay(day, HolidayCalendar.FederalReserve);

    internal static string Serialize(IReadOnlyList<PaycheckDeposit> deposits) => JsonSerializer.Serialize(deposits);

    internal static IReadOnlyList<PaycheckDeposit> Parse(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<PaycheckDeposit>>(json) ?? [];
}
