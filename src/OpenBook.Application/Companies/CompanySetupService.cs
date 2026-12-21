using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

public sealed record SetUpCompanyCommand(
    string CompanyName,
    BusinessType BusinessType,
    string HomeCurrency,
    int FiscalYearStartMonth,
    string Username,
    string Password,
    string? LegalName = null,
    string? Email = null,
    string? Phone = null,
    string? Address = null,
    Edition Edition = Edition.General,
    ViewMode DefaultViewMode = ViewMode.Full,
    string? Region = null,
    Domain.Ledger.ReportBasis DefaultReportBasis = Domain.Ledger.ReportBasis.Accrual,
    string? TimeZoneId = null,
    bool KeepsStock = true,
    bool UsesPayroll = false,
    bool ChargesSalesTax = false);

/// <summary>First-run wizard: creates the company and its owner in one save.</summary>
public sealed class CompanySetupService(ICompanyStore store, Forms.IFormDesignStore designs, IPasswordHasher hasher, IClock clock)
{
    public async Task<bool> IsSetUpAsync(CancellationToken ct = default) => await store.GetCompanyAsync(ct) is not null;

    public async Task<User> SetUpAsync(SetUpCompanyCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (await IsSetUpAsync(ct))
            throw new DomainException("company.already_set_up", "This company file is already set up.");

        var now = clock.UtcNow;
        var company = Company.Create(
            command.CompanyName,
            command.BusinessType,
            new Currency(command.HomeCurrency?.Trim().ToUpperInvariant() ?? string.Empty),
            command.FiscalYearStartMonth,
            now,
            command.LegalName,
            command.Email,
            command.Phone,
            command.Address);
        company.SetEdition(command.Edition);
        company.SetUsesSettlements(command.Edition == Edition.Trucking);
        company.SetReservesStockForOrders(command.Edition == Edition.Wholesale);
        company.SetDefaultViewMode(command.DefaultViewMode);
        company.SetKeepsStock(command.KeepsStock);
        company.SetChargesSalesTax(command.ChargesSalesTax);
        // "I pay employees" at setup turns payroll on, as the payroll page's own button does.
        company.SetUsesPayroll(command.UsesPayroll);
        company.SetDefaultReportBasis(command.DefaultReportBasis);
        if (command.Region is { Length: > 0 } region)
            company.SetRegion(region);
        // Asked at setup since 2026-12-12: left to the server's, a company in a container ran on UTC and its "today"
        // turned over in the evening.
        company.SetTimeZone(command.TimeZoneId);

        User.ValidatePassword(command.Password);
        var owner = User.Create(command.Username, hasher.Hash(command.Password), now);

        store.Add(company);
        // Documents print with this until other designs are made; saved with the company.
        designs.Add(FormDesign.Create(new FormDesignDetails(Forms.FormDesignService.DefaultName), now, isDefault: true));
        store.Add(owner);
        store.Add(AuditRecord.Create(now, owner.Username, AuditAction.Created, "company", company.Id, null, JsonSerializer.Serialize(new
        {
            company.Name,
            company.LegalName,
            BusinessType = company.BusinessType.ToString(),
            HomeCurrency = company.HomeCurrency.Code,
            company.FiscalYearStartMonth,
            company.Email,
            company.Phone,
            company.Address,
            Edition = company.Edition.ToString(),
            DefaultViewMode = company.DefaultViewMode.ToString(),
            company.Region,
            company.TimeZoneId,
            company.KeepsStock,
            company.ChargesSalesTax,
            company.UsesPayroll,
        })));
        store.Add(AuditRecord.Create(now, owner.Username, AuditAction.Created, "user", owner.Id, null,
            JsonSerializer.Serialize(new { owner.Username })));
        await store.SaveChangesAsync(ct);
        // Only when one was chosen: without, the zone is already the server's, and setting it again would reset a zone
        // another company in the same process (the tests) is using.
        if (company.TimeZoneId is not null)
            CompanyTime.Use(company);
        return owner;
    }
}
