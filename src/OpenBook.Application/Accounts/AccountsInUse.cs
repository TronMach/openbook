using OpenBook.Application.Companies;
using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;

namespace OpenBook.Application.Accounts;

/// <summary>
/// Accounts documents still need: open invoices and bills can't be paid or changed with their receivable or payable
/// account inactive, an active tax agency's sales would fail, online payments deposit into theirs, and a payroll payable
/// with taxes or pay still in it has to take the payment.
/// </summary>
internal sealed class AccountsInUse(ISalesStore sales, IPurchasesStore purchases, ISalesTaxStore tax, IPayrollStore payroll, ICompanyStore companies, ILedgerStore ledger) : IAccountInUse
{
    public async Task<string?> WhyNeededAsync(Account account, CancellationToken ct)
    {
        if (account.Type == AccountType.AccountsReceivable && (await sales.ListOpenInvoicesAsync(null, ct)).Any(i => i.ReceivableAccountId == account.Id))
            return "open invoices are in it.";
        if (account.Type == AccountType.AccountsPayable && (await purchases.ListOpenBillsAsync(null, ct)).Any(b => b.PayableAccountId == account.Id))
            return "open bills are in it.";
        if ((await tax.ListAgenciesAsync(ct)).FirstOrDefault(a => a.IsActive && a.LiabilityAccountId == account.Id) is { } agency)
            return $"it holds the sales tax owed to {agency.Name}.";
        if ((await purchases.GetPurchasingSettingsAsync(ct))?.BackupWithholdingAccountId == account.Id && (await purchases.ListVendorsAsync(ct)).Any(v => v.BackupWithholdingFrom is not null))
            return "backup withholding held back from vendors goes to it.";
        if (await sales.GetOnlinePaymentSettingsAsync(ct) is { Enabled: true } online && online.DepositAccountId == account.Id)
            return "online payments are deposited into it.";
        if (account.Type == AccountType.OtherCurrentLiability && (await companies.GetCompanyAsync(ct))?.UsesPayroll == true && await IsPayrollPayableAsync(account.Id, ct)
            && (await ledger.GetAccrualBalancesAsync([account.Id], DateOnly.MaxValue, ct)).GetValueOrDefault(account.Id) != 0m)
            return "it still holds payroll taxes or pay you owe. Record what's been paid first (Payroll, Pay liabilities).";
        return null;
    }

    private async Task<bool> IsPayrollPayableAsync(Guid id, CancellationToken ct)
    {
        if (await payroll.GetSettingsAsync(ct) is { } s && new[]
            {
                s.FederalWithholdingAccountId, s.FicaAccountId, s.FutaAccountId, s.GeorgiaWithholdingAccountId, s.GeorgiaSutaAccountId, s.NetPayClearingAccountId, s.RetirementPayableAccountId,
                s.HealthPayableAccountId, s.HsaPayableAccountId, s.GarnishmentsPayableAccountId, s.OtherDeductionsPayableAccountId, s.TipsOwedAccountId,
            }.Contains(id))
            return true;
        return (await payroll.ListStateSetupsAsync(ct)).Any(x => x.UnemploymentAccountId == id || x.PaidLeaveAccountId == id || x.CaresAccountId == id || x.WithholdingAccountId == id);
    }
}
