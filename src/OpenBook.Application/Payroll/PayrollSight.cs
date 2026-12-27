using OpenBook.Application.Companies;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>
/// Keeps what each person is paid out of every read of the books in a scope, for someone without payroll access
/// (<see cref="AuthClaims.SeesPayroll"/>). The journal leaves paychecks' entries out; ledger lines of the paychecks paid
/// on a day come as one line for each account ("Payroll, 4 paychecks"), so every balance and total stays exact; a bank
/// account's lines stay apart, since the statement has each check, without a name.
/// </summary>
/// <remarks>
/// The web host sets it for each request and each interactive action. Jobs and commands see everything, and so does code
/// that posts, voids or checks entries: it reads through <see cref="ILedgerStore.GetEntryAsync"/> or <see cref="See"/>.
/// </remarks>
public interface IPayrollSight
{
    bool HidesPay { get; }

    /// <summary>Hides pay for the rest of the scope.</summary>
    void Hide();

    /// <summary>Shows or hides pay until the result is disposed: for the books check, which needs every line, and for a report sent in someone's name.</summary>
    IDisposable See(bool pay);
}

/// <summary>Who may see pay, from the database rather than a sign-in: for what's sent in someone's name while they're away.</summary>
public sealed class PayrollReaders(ICompanyStore companies)
{
    public async Task<bool> SeesPayAsync(string username, CancellationToken ct = default)
    {
        if (await companies.FindUserAsync(User.NormalizeUsername(username), ct) is not { IsActive: true } user)
            return false;
        if (user.PermissionSetId is not { } setId)
            return user.Role >= UserRole.Accountant;
        return await companies.GetPermissionSetAsync(setId, ct) is { } set && set.LevelMap.TryGetValue("payroll", out var level) && level >= UserRole.Accountant;
    }
}

/// <summary>What stands in the books for paychecks when pay is hidden.</summary>
public static class HiddenPay
{
    public static bool Is(string source) => source == Paycheck.Source;

    public static string Memo(int paychecks) => paychecks == 1 ? "Payroll, 1 paycheck" : $"Payroll, {paychecks} paychecks";

    public static string BankMemo(string? checkNumber) => string.IsNullOrWhiteSpace(checkNumber) ? "Paycheck" : $"Paycheck, check {checkNumber}";
}
