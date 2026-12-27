using System.Text.Json;
using System.Xml.Linq;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>What checking a return against the IRS's 94x schema found: whether the schema was there, which file, and its errors.</summary>
/// <param name="Found">The schema package holds the return's <c>Return941.xsd</c> or <c>Return940.xsd</c>.</param>
/// <param name="Schema">The schema file checked against, from the package folder.</param>
public sealed record IrsSchemaCheck(bool Found, string? Schema, IReadOnlyList<string> Errors)
{
    public bool Passed => Found && Errors.Count == 0;

    public static IrsSchemaCheck Missing { get; } = new(false, null, []);
}

/// <summary>
/// The IRS's 94x schema package (L10 P8), which the IRS gives only to registered e-file software developers. Whoever runs
/// OpenBook unzips it into <see cref="Folder"/>; OpenBook never downloads it.
/// </summary>
public interface IIrsSchemas
{
    /// <summary>Where OpenBook looks for the package, to show on the page.</summary>
    string Folder { get; }

    /// <summary>Checks a return document against <c>Return{returnType}.xsd</c> (941 or 940) when the package holds it.</summary>
    IrsSchemaCheck Check(XDocument document, string returnType);
}

/// <summary>A return's IRS e-file data as the page shows it before download: what holds it up and what the schema check found.</summary>
public sealed record EfileReport(string Form, int Year, int Quarter, IReadOnlyList<Mef94xProblem> Problems, IrsSchemaCheck Schema, string SchemaFolder,
    decimal Overpayment, bool HasPaychecks)
{
    public bool CanDownload => HasPaychecks && !Problems.Any(p => p.Stops);

    /// <summary>The company has an IRS software ID, so it's a registered e-file developer: only then does the page open with the technical details.</summary>
    public bool HasSoftwareId { get; init; }

    /// <summary>With a software ID and an EFIN, the package to send can be made; with an ETIN also the file the IRS's web page takes.</summary>
    public bool CanPackage { get; init; }

    public bool CanTransmit { get; init; }
}

/// <summary>
/// Forms 941 and 940 as IRS Modernized e-File return data (L10 P8): the details the return header needs (name control,
/// software ID, who signs), the problems that hold a file up, the check against the IRS's schema when it's here, and the
/// file itself. Sending it to the IRS isn't built: that needs a registered developer's software ID and a transmitter.
/// </summary>
public sealed class PayrollEfileService(
    IPayrollStore store, ICompanyStore companies, PayrollQuarterService quarters, PayrollYearService years, IIrsSchemas schemas, IClock clock, ICurrentUser user)
{
    public async Task<PayrollSettings> SetEfileDetailsAsync(string? nameControl, string? softwareId, string? signerName, string? signerTitle, string? signerPhone,
        string? efin = null, string? etin = null, CancellationToken ct = default)
    {
        if ((await companies.GetCompanyAsync(ct))?.UsesPayroll != true)
            throw new DomainException("payroll.off", "Payroll is turned off. Turn it on from Payroll in the menu first.");
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = Snapshot(settings);
        settings.SetEfileDetails(nameControl, softwareId, signerName, signerTitle, signerPhone);
        settings.SetTransmitter(efin, etin);
        var after = Snapshot(settings);
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.SettingsEntity, settings.Id, before, after));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>The name control OpenBook suggests from the company's legal name, until one is typed.</summary>
    public async Task<string?> SuggestedNameControlAsync(CancellationToken ct = default) =>
        Mef94x.SuggestNameControl(PayrollQuarterService.Employer(await companies.GetRequiredCompanyAsync(ct)).Name);

    public async Task<EfileReport> Check941Async(int year, int quarter, CancellationToken ct = default) => Check941(await quarters.QuarterAsync(year, quarter, ct));

    /// <summary>The check for a quarter whose report the page has already.</summary>
    public EfileReport Check941(QuarterReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var (filer, signer) = (Filer(report.Employer, report.Settings), Signer(report.Settings));
        var problems = Problems941(report, filer, signer);
        var check = report.Paychecks > 0 && !problems.Any(p => p.Stops)
            ? schemas.Check(Mef94x.Return941(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now), "941") : IrsSchemaCheck.Missing;
        return new EfileReport("941", report.Year, report.Quarter, problems, check, schemas.Folder, report.Federal.Overpayment, report.Paychecks > 0)
            {
                HasSoftwareId = report.Settings.EfileSoftwareId is not null,
                CanPackage = report.Settings is { EfileSoftwareId: not null, EfileEfin: not null },
                CanTransmit = report.Settings is { EfileSoftwareId: not null, EfileEfin: not null, EfileEtin: not null },
            };
    }

    public async Task<EfileReport> Check940Async(int year, CancellationToken ct = default) => Check940(await years.YearAsync(year, ct));

    /// <summary>The check for a year whose report the page has already.</summary>
    public EfileReport Check940(YearReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var (filer, signer) = (Filer(report.Employer, report.Settings), Signer(report.Settings));
        var problems = Mef94x.Problems940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Today);
        var check = report.Paychecks > 0 && !problems.Any(p => p.Stops)
            ? schemas.Check(Mef94x.Return940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now), "940") : IrsSchemaCheck.Missing;
        return new EfileReport("940", report.Year, 0, problems, check, schemas.Folder, report.Federal.Overpayment, report.Paychecks > 0)
            {
                HasSoftwareId = report.Settings.EfileSoftwareId is not null,
                CanPackage = report.Settings is { EfileSoftwareId: not null, EfileEfin: not null },
                CanTransmit = report.Settings is { EfileSoftwareId: not null, EfileEfin: not null, EfileEtin: not null },
            };
    }

    /// <summary>The quarter's 941 (with Schedule B for a semiweekly depositor) as e-file data; the download is recorded.</summary>
    /// <param name="refund">Line 15b: send an overpayment back rather than apply it to the next return.</param>
    public async Task<(string FileName, byte[] Content)> File941Async(int year, int quarter, bool refund, CancellationToken ct = default)
    {
        await quarters.EnsureOnAsync(ct);
        var (report, filer, signer) = await Quarter(year, quarter, ct);
        if (report.Paychecks == 0)
            throw new DomainException("efile.empty", "No paychecks were paid this quarter.");
        Refuse(Problems941(report, filer, signer));
        var file = Mef94x.Bytes(Mef94x.Return941(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now, refund));
        await RecordAsync("941 e-file data", year, quarter, ct);
        return ($"Form 941 {year} Q{quarter} e-file.xml", file);
    }

    /// <summary>The year's 940 as e-file data; the download is recorded.</summary>
    public async Task<(string FileName, byte[] Content)> File940Async(int year, bool refund, CancellationToken ct = default)
    {
        await quarters.EnsureOnAsync(ct);
        var (report, filer, signer) = await Year(year, ct);
        if (report.Paychecks == 0)
            throw new DomainException("efile.empty", "No paychecks were paid this year.");
        Refuse(Mef94x.Problems940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Today));
        var file = Mef94x.Bytes(Mef94x.Return940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now, refund));
        await RecordAsync("940 e-file data", year, 0, ct);
        return ($"Form 940 {year} e-file.xml", file);
    }

    /// <summary>
    /// The quarter's 941 packed the way the IRS takes it, with its signed Form 8453-EMP: the submission's zip, or with
    /// <paramref name="transmission"/> the file its Internet Filing Application takes. Making it sends nothing.
    /// </summary>
    public async Task<(string FileName, byte[] Content)> Package941Async(int year, int quarter, bool refund, byte[] signedForm, bool transmission, CancellationToken ct = default)
    {
        var (report, filer, signer) = await Quarter(year, quarter, ct);
        if (report.Paychecks == 0)
            throw new DomainException("efile.empty", "No paychecks were paid this quarter.");
        Refuse(Problems941(report, filer, signer));
        var from = new DateOnly(year, quarter * 3 - 2, 1);
        return await PackAsync("941", year, quarter, from, from.AddMonths(3).AddDays(-1), filer,
            Mef94x.Return941(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now, refund), signedForm, transmission, ct);
    }

    /// <summary>The year's 940, packed the same way.</summary>
    public async Task<(string FileName, byte[] Content)> Package940Async(int year, bool refund, byte[] signedForm, bool transmission, CancellationToken ct = default)
    {
        var (report, filer, signer) = await Year(year, ct);
        if (report.Paychecks == 0)
            throw new DomainException("efile.empty", "No paychecks were paid this year.");
        Refuse(Mef94x.Problems940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Today));
        return await PackAsync("940", year, 0, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), filer,
            Mef94x.Return940(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Now, refund), signedForm, transmission, ct);
    }

    private async Task<(string FileName, byte[] Content)> PackAsync(string form, int year, int quarter, DateOnly from, DateOnly to, Mef94xFiler filer, XDocument data,
        byte[] signedForm, bool transmission, CancellationToken ct)
    {
        if (to >= Today)
            throw new DomainException("efile.not_ended", "A return is sent once its period is over.");
        var settings = await store.GetSettingsAsync(ct);
        if (settings is not { EfileSoftwareId: not null, EfileEfin: { } efin })
            throw new DomainException("efile.not_registered", "The package needs the IRS software ID and EFIN of a registered e-file provider, in Payroll settings.");
        if (transmission && settings.EfileEtin is null)
            throw new DomainException("efile.etin", "The file to upload needs the transmitter's number (ETIN), in Payroll settings.");
        if (filer.NameControl is null || settings.EfileSignerName is null || settings.EfileSignerTitle is null || settings.EfileSignerPhone is null)
            throw new DomainException("efile.details", "The package needs the name control and who signs, in Payroll settings.");
        var signed = MefPackage.WithSignature(data);
        // With the IRS's schemas here, a return they refuse isn't packed: the IRS would send it back.
        if (schemas.Check(signed, form) is { Found: true, Errors.Count: > 0 } check)
            throw new DomainException("efile.schema", $"The return doesn't match the IRS's schema: {check.Errors[0]}");
        var id = MefPackage.SubmissionId(efin, Today, settings.NextSubmission());
        var package = MefPackage.Submission(MefPackage.Manifest(id, efin, form, year, from, to, filer.Ein), signed, signedForm);
        var (name, content) = transmission
            ? ($"{id}.mime", MefPackage.Transmission(settings.EfileEtin!, id[^7..], Now, [(id, package)]))
            : ($"{id}.zip", package);
        await RecordAsync($"{form} e-file package {id}", year, quarter, ct);
        return (name, content);
    }

    /// <summary>The return's problems, and lines 17 and 18 (a last return, a seasonal employer), which the data doesn't carry: that return goes on paper.</summary>
    private IReadOnlyList<Mef94xProblem> Problems941(QuarterReport report, Mef94xFiler filer, Mef94xSigner signer)
    {
        var problems = Mef94x.Problems941(report.Federal, filer, signer, report.Settings.EfileSoftwareId, Today);
        return PayrollQuarterService.Part3(report) is { WagesStoppedOn: null, Seasonal: false } ? problems
            : [.. problems, new Mef94xProblem("Payroll settings says wages stopped or that you hire for a season (lines 17 and 18), which this data doesn't carry. File this 941 on paper: the PDF has both.", true)];
    }

    private DateOnly Today => CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);

    /// <summary>Now in the company's time zone, with its offset (the return's timestamp).</summary>
    private DateTimeOffset Now => TimeZoneInfo.ConvertTime(clock.UtcNow, CompanyTime.Zone);

    private async Task<(QuarterReport Report, Mef94xFiler Filer, Mef94xSigner Signer)> Quarter(int year, int quarter, CancellationToken ct)
    {
        var report = await quarters.QuarterAsync(year, quarter, ct);
        return (report, Filer(report.Employer, report.Settings), Signer(report.Settings));
    }

    private async Task<(YearReport Report, Mef94xFiler Filer, Mef94xSigner Signer)> Year(int year, CancellationToken ct)
    {
        var report = await years.YearAsync(year, ct);
        return (report, Filer(report.Employer, report.Settings), Signer(report.Settings));
    }

    private static Mef94xFiler Filer(PayrollEmployer employer, PayrollSettings settings) =>
        new(employer.Ein, employer.Name, employer.TradeName, settings.EfileNameControl, employer.Street, employer.City, employer.State, employer.Zip);

    private Mef94xSigner Signer(PayrollSettings settings) => new(settings.EfileSignerName, settings.EfileSignerTitle, settings.EfileSignerPhone, Today);

    private static void Refuse(IReadOnlyList<Mef94xProblem> problems)
    {
        var stops = problems.Where(p => p.Stops).Select(p => p.Text).ToList();
        if (stops.Count > 0)
            throw new DomainException("efile.problems", string.Join(" ", stops));
    }

    private async Task RecordAsync(string file, int year, int quarter, CancellationToken ct)
    {
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, PayrollQuarterService.FilingEntity, Guid.Empty, null,
            JsonSerializer.Serialize(new { File = file, Year = year, Quarter = quarter })));
        await store.SaveChangesAsync(ct);
    }

    private static string Snapshot(PayrollSettings s) => JsonSerializer.Serialize(new
    {
        s.EfileNameControl,
        s.EfileSoftwareId,
        s.EfileSignerName,
        s.EfileSignerTitle,
        s.EfileSignerPhone,
        s.EfileEfin,
        s.EfileEtin,
    });
}
