using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Pricing;

namespace OpenBook.Domain.Companies;

/// <summary>
/// Which kind of business the books are set up for. An edition only changes defaults and what's shown first (menu
/// order, home page shortcuts, which reports lead); every feature works in every edition and no data depends on it.
/// </summary>
public enum Edition
{
    General,
    ProfessionalServices,
    ECommerce,
    Nonprofit,
    Trucking,
    Wholesale,
}

public enum BusinessType
{
    SoleProprietorship,
    SingleMemberLlc,
    MultiMemberLlc,
    Partnership,
    SCorporation,
    CCorporation,
    Nonprofit,
    Other,
}

/// <summary>The one company whose books live in this database. Created by the setup wizard.</summary>
/// <summary>The look of printed and emailed sales forms.</summary>
public enum FormTemplate
{
    Classic,
    Modern,
    Compact,

    /// <summary>A thick accent bar, a large title, filled heading and total rows.</summary>
    Bold,

    /// <summary>Hairlines and white space; the accent only on the total.</summary>
    Minimal,

    /// <summary>Boxes around the facts and parties, and a full grid on the lines.</summary>
    Boxed,

    /// <summary>A centered heading between double rules.</summary>
    Elegant,
}

public sealed class Company
{
    private Company() => Name = string.Empty;

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public string? LegalName { get; private set; }
    public BusinessType BusinessType { get; private set; }

    /// <summary>Fixed at setup: every posted amount is in this currency.</summary>
    public Currency HomeCurrency { get; private set; }

    /// <summary>First month of the fiscal year, 1 = January. Only affects reporting periods.</summary>
    public int FiscalYearStartMonth { get; private set; }

    /// <summary>Show and sort by account numbers. Numbers are stored either way.</summary>
    public bool UseAccountNumbers { get; private set; }

    /// <summary>The basis reports open with; each report can still switch.</summary>
    public ReportBasis DefaultReportBasis { get; private set; }

    /// <summary>The books are closed on and before this date: nothing dated then can be posted or voided without the closing password.</summary>
    public DateOnly? ClosingDate { get; private set; }

    /// <summary>Hash of the password that allows changes on or before <see cref="ClosingDate"/>; null means none can be made.</summary>
    public string? ClosingPasswordHash { get; private set; }

    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? Address { get; private set; }

    /// <summary>The employer ID (EIN), written 12-3456789: the payer's number on 1099s.</summary>
    public string? TaxId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>How prices changed by levels, quantity breaks and rules are rounded, unless the deciding rule says otherwise.</summary>
    public PriceRounding PriceRounding { get; private set; } = PriceRounding.Cent;

    public void SetPriceRounding(PriceRounding rounding) =>
        PriceRounding = Enum.IsDefined(rounding) ? rounding : throw new DomainException("company.rounding_invalid", "Unknown price rounding.");

    /// <summary>Show a class on each line of sales, purchases, banking and journal forms.</summary>
    public bool TrackClasses { get; private set; }

    /// <summary>Show a location on each transaction; <see cref="LocationLabel"/> is what it's called.</summary>
    public bool TrackLocations { get; private set; }

    /// <summary>"Location", "Department", "Division", "Store", "Property"... Screens and reports use it.</summary>
    public string LocationLabel { get; private set; } = DefaultLocationLabel;

    public const string DefaultLocationLabel = "Location";

    public void SetSegmentTracking(bool classes, bool locations, string? locationLabel)
    {
        TrackClasses = classes;
        TrackLocations = locations;
        LocationLabel = Text.Optional(locationLabel, 30, "company.location_label_too_long", "Location label") ?? DefaultLocationLabel;
    }

    public const string DefaultAccentColor = "#1f6f5c";

    public static Company Create(
        string name,
        BusinessType businessType,
        Currency homeCurrency,
        int fiscalYearStartMonth,
        DateTimeOffset createdAt,
        string? legalName = null,
        string? email = null,
        string? phone = null,
        string? address = null)
    {
        if (homeCurrency.Code is null)
            throw new DomainException("company.currency_required", "The company needs a home currency.");

        var company = new Company
        {
            Id = Guid.CreateVersion7(),
            HomeCurrency = homeCurrency,
            UseAccountNumbers = true,
            DefaultReportBasis = ReportBasis.Accrual,
            CreatedAt = createdAt.ToUniversalTime(),
        };
        company.UpdateDetails(name, businessType, legalName, email, phone, address);
        company.SetFiscalYearStartMonth(fiscalYearStartMonth);
        return company;
    }

    public void UpdateDetails(string name, BusinessType businessType, string? legalName, string? email, string? phone, string? address)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("company.name_required", "The company needs a name.");
        if (!Enum.IsDefined(businessType))
            throw new DomainException("company.business_type_invalid", $"Unknown business type {businessType}.");

        Name = name.Trim();
        BusinessType = businessType;
        LegalName = Normalize(legalName);
        Email = Normalize(email);
        Phone = Normalize(phone);
        Address = Normalize(address);
    }

    /// <summary>Blank clears it; otherwise nine digits, however they're punctuated.</summary>
    public void SetTaxId(string? taxId)
    {
        var digits = new string((taxId ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length == 0)
        {
            TaxId = null;
            return;
        }

        if (digits.Length != 9)
            throw new DomainException("company.tax_id_invalid", "An employer ID has nine digits, like 12-3456789.");
        TaxId = $"{digits[..2]}-{digits[2..]}";
    }

    public void SetFiscalYearStartMonth(int month)
    {
        if (month is < 1 or > 12)
            throw new DomainException("company.fiscal_month_invalid", "The fiscal year must start in a month from 1 to 12.");
        FiscalYearStartMonth = month;
    }

    public void SetAccountNumbering(bool enabled) => UseAccountNumbers = enabled;

    /// <param name="passwordHash">Null keeps the current password; use <see cref="ClearClosingPassword"/> to remove it.</param>
    public void SetClosingDate(DateOnly? closingDate, string? passwordHash)
    {
        ClosingDate = closingDate;
        if (passwordHash is not null)
            ClosingPasswordHash = passwordHash;
        if (closingDate is null)
            ClosingPasswordHash = null;
    }

    public void ClearClosingPassword() => ClosingPasswordHash = null;

    public bool IsClosed(DateOnly date) => ClosingDate is { } closing && date <= closing;

    public Edition Edition { get; private set; }

    public void SetEdition(Edition edition) =>
        Edition = Enum.IsDefined(edition) ? edition : throw new DomainException("company.edition_invalid", $"Unknown edition {edition}.");

    /// <summary>
    /// Whether a trucking carrier pays the company by settlement statement: settlements are in the menus, whatever the
    /// edition. Only what's shown: the pages work either way.
    /// </summary>
    public bool UsesSettlements { get; private set; }

    public void SetUsesSettlements(bool uses) => UsesSettlements = uses;

    /// <summary>
    /// Whether the company is a carrier that pays owner-operators by settlement and dispatches loads: Dispatch is in the
    /// menus, whatever the edition. Only what's shown: the pages work either way.
    /// </summary>
    public bool PaysOwnerOperators { get; private set; }

    public void SetPaysOwnerOperators(bool pays) => PaysOwnerOperators = pays;

    /// <summary>
    /// Whether payroll is turned on (L10): the Payroll area is in the menus for accountants and admins, and paychecks can
    /// be made. Off until someone turns it on, on Desktop and Server alike.
    /// </summary>
    public bool UsesPayroll { get; private set; }

    public void SetUsesPayroll(bool uses) => UsesPayroll = uses;

    /// <summary>
    /// Whether the company keeps products in stock (asked at setup since 2026-12-21; on for companies made before):
    /// the Inventory area, the stock steps on Home and the stock reports are shown only while it's on. Only what's shown:
    /// stock items and their pages work either way.
    /// </summary>
    public bool KeepsStock { get; private set; } = true;

    public void SetKeepsStock(bool keeps) => KeepsStock = keeps;

    /// <summary>
    /// Whether the company says it charges sales tax (asked at setup since 2026-12-21; off for companies made before):
    /// until a rate exists, Getting started asks for one and new invoices say no tax is charged yet. Only what's shown:
    /// sales tax works the same either way.
    /// </summary>
    public bool ChargesSalesTax { get; private set; }

    public void SetChargesSalesTax(bool charges) => ChargesSalesTax = charges;

    /// <summary>
    /// Whether sales may take more stock than is on hand, for items that follow the company (<see cref="Sales.Item.SellShort"/>):
    /// for businesses that don't keep exact counts. Off by default.
    /// </summary>
    public bool AllowSellingShort { get; private set; }

    public void SetAllowSellingShort(bool allow) => AllowSellingShort = allow;

    /// <summary>
    /// Whether stock still to deliver on open sales orders is held for them: what's available is on hand less those
    /// orders, and sales and orders that would use held stock say so (a warning: nothing is refused). Off by default; the
    /// wholesale edition turns it on.
    /// </summary>
    public bool ReservesStockForOrders { get; private set; }

    public void SetReservesStockForOrders(bool reserves) => ReservesStockForOrders = reserves;

    /// <summary>Time dated on or before this can't be added, changed or deleted (billing it still works); null = nothing locked.</summary>
    public DateOnly? TimeLockedThrough { get; private set; }

    public void SetTimeLock(DateOnly? through) => TimeLockedThrough = through;

    /// <summary>New time starts ticked billable on the forms.</summary>
    public bool TimeBillableByDefault { get; private set; }

    /// <summary>Time from timers and typed entries is rounded up to this many minutes (0 = not rounded).</summary>
    public int TimeIncrementMinutes { get; private set; }

    public static readonly IReadOnlyList<int> TimeIncrements = [0, 1, 5, 6, 10, 15, 30, 60];

    public void SetTimeDefaults(bool billableByDefault, int incrementMinutes)
    {
        if (!TimeIncrements.Contains(incrementMinutes))
            throw new DomainException("time.increment", "Round time to 1, 5, 6, 10, 15, 30 or 60 minutes, or not at all.");
        TimeBillableByDefault = billableByDefault;
        TimeIncrementMinutes = incrementMinutes;
    }

    /// <summary>The view people get until they choose their own (<see cref="ViewPreference"/>).</summary>
    public ViewMode DefaultViewMode { get; private set; }

    public void SetDefaultViewMode(ViewMode mode) =>
        DefaultViewMode = Enum.IsDefined(mode) ? mode : throw new DomainException("view.invalid", $"Unknown view {mode}.");

    /// <summary>
    /// The company's time zone (IANA id, e.g. "America/New_York"), which decides what "today" is for defaults, due
    /// dates and the scheduled jobs; null = the server's own. A server in a container usually runs on UTC.
    /// </summary>
    public string? TimeZoneId { get; private set; }

    /// <summary>The regions on offer: all write numbers "1,234.56", which is how amount fields are read.</summary>
    public static readonly IReadOnlyList<string> Regions = ["en-US", "en-GB", "en-CA", "en-AU", "en-NZ", "en-IE"];

    /// <summary>How dates look on printed documents and emails, whoever opens them, and in what the jobs send. Null until chosen: each person's own, and the server's for jobs.</summary>
    public string? Region { get; private set; }

    public void SetRegion(string region) =>
        Region = Regions.Contains(region) ? region : throw new DomainException("company.region_invalid", $"Unknown region '{region}'.");

    /// <summary>Null or blank for the server's time zone. Windows ids are stored as their IANA equivalent, so the file moves between systems.</summary>
    public void SetTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            TimeZoneId = null;
            return;
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId.Trim(), out var zone))
            throw new DomainException("company.time_zone_invalid", $"'{timeZoneId}' isn't a time zone this server knows.");
        TimeZoneId = zone.HasIanaId ? zone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana
            : zone.Id;
    }

    /// <summary>The company's time zone, or the server's when none is set (or this server doesn't know it).</summary>
    public TimeZoneInfo TimeZone =>
        TimeZoneId is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Local;

    public void SetDefaultReportBasis(ReportBasis basis) =>
        DefaultReportBasis = Enum.IsDefined(basis)
            ? basis
            : throw new DomainException("company.basis_invalid", $"Unknown report basis {basis}.");

    /// <summary>First day of the fiscal year that contains <paramref name="date"/>.</summary>
    public DateOnly FiscalYearStart(DateOnly date)
    {
        var start = new DateOnly(date.Year, FiscalYearStartMonth, 1);
        return start <= date ? start : start.AddYears(-1);
    }

    /// <summary>Last day of the fiscal year that contains <paramref name="date"/>.</summary>
    public DateOnly FiscalYearEnd(DateOnly date) => FiscalYearStart(date).AddYears(1).AddDays(-1);

    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
