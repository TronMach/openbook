using System.Text;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Infrastructure.Forms;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's IRS e-file data (L10 P8): the details the return header needs, the 941 and 940 files made from approved
/// paychecks with their downloads in the audit log, what stops a file, and the check against an IRS schema package in a
/// folder (a made-up stand-in here, since the IRS gives its own only to registered developers), whose schemas can't reach
/// files outside it.
/// </summary>
public sealed class PayrollEfileTests : IAsyncLifetime
{
    private static readonly XNamespace Irs = Mef94x.Namespace;
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        await Company("12-3456789");
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<int> Company(string? ein) => _db.InDb(async db =>
    {
        var company = await db.Companies.SingleAsync();
        company.UpdateDetails("Peachtree Test Bakery", company.BusinessType, "Peachtree Test Bakery LLC", null, "404-555-0100", "12 Peach St\nAtlanta, GA 30303");
        company.SetTaxId(ein);
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Efile<T>(Func<PayrollEfileService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollEfileService>()));

    private async Task PayAQuarter()
    {
        var employee = await Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails("Dana", "Baker", "1 Oak St\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Hourly, 25m, PayFrequency.Weekly,
                DefaultHours: 40m, BirthDate: new DateOnly(1990, 1, 1)),
            "123-45-6789",
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)));
        foreach (var day in new[] { new DateOnly(2026, 1, 9), new DateOnly(2026, 2, 13), new DateOnly(2026, 3, 13) })
        {
            var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, day.AddDays(-6), day, day, 40m)));
            await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        }
    }

    [Fact]
    public async Task The_941_file_carries_the_quarter_the_business_and_who_signs()
    {
        await PayAQuarter();
        Assert.Equal("PEAC", await Efile(e => e.SuggestedNameControlAsync()));
        await Efile(e => e.SetEfileDetailsAsync("peac", null, "Dana Baker", "Owner", "(404) 555-0100"));

        var check = await Efile(e => e.Check941Async(2026, 1));
        Assert.True(check.CanDownload);
        Assert.False(check.Schema.Found);
        Assert.Contains(check.Problems, p => p.Text.Contains("software ID", StringComparison.Ordinal));
        Assert.DoesNotContain(check.Problems, p => p.Text.Contains("name control", StringComparison.Ordinal));

        var (name, content) = await Efile(e => e.File941Async(2026, 1, false));
        Assert.Equal("Form 941 2026 Q1 e-file.xml", name);
        var file = XDocument.Parse(Encoding.UTF8.GetString(content));
        var header = file.Root!.Element(Irs + "ReturnHeader")!;
        Assert.Equal("2026-03-31", header.Element(Irs + "QuarterEndingDt")!.Value);
        var filer = header.Element(Irs + "Filer")!;
        Assert.Equal("123456789", filer.Element(Irs + "EIN")!.Value);
        Assert.Equal("Peachtree Test Bakery LLC", filer.Element(Irs + "BusinessName")!.Element(Irs + "BusinessNameLine1Txt")!.Value);
        Assert.Equal("PEAC", filer.Element(Irs + "BusinessNameControlTxt")!.Value);
        Assert.Equal("Peachtree Test Bakery", filer.Element(Irs + "TradeName")!.Element(Irs + "BusinessNameLine1Txt")!.Value);
        Assert.Equal("30303", filer.Element(Irs + "USAddress")!.Element(Irs + "ZIPCd")!.Value);
        Assert.Equal("Dana Baker", header.Element(Irs + "SignatureDocumentGrp")!.Element(Irs + "PersonNm")!.Value);
        Assert.Equal("4045550100", header.Element(Irs + "SignatureDocumentGrp")!.Element(Irs + "DaytimePhoneNum")!.Value);
        Assert.Equal("3000.00", file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS941")!.Element(Irs + "WagesAmt")!.Value);
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Exported && a.EntityType == PayrollQuarterService.FilingEntity
            && a.After!.Contains("941 e-file data"))));
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Updated && a.EntityType == PayrollService.SettingsEntity
            && a.After!.Contains("PEAC"))));
    }

    [Fact]
    public async Task The_package_holds_the_return_its_manifest_and_the_signed_form()
    {
        await PayAQuarter();
        _db.Clock.UtcNow = new DateTimeOffset(2026, 4, 20, 15, 0, 0, TimeSpan.Zero);
        var pdf = "%PDF-1.7 signed"u8.ToArray();
        await Efile(e => e.SetEfileDetailsAsync("peac", "26000001", "Dana Baker", "Owner", "(404) 555-0100"));
        Assert.False((await Efile(e => e.Check941Async(2026, 1))).CanPackage);
        Assert.Equal("efile.not_registered", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.Package941Async(2026, 1, false, pdf, false)))).Code);
        await Efile(e => e.SetEfileDetailsAsync("peac", "26000001", "Dana Baker", "Owner", "(404) 555-0100", "001234"));
        var check = await Efile(e => e.Check941Async(2026, 1));
        Assert.Equal((true, false), (check.CanPackage, check.CanTransmit));
        Assert.Equal("efile.signature_not_pdf", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.Package941Async(2026, 1, false, "hello"u8.ToArray(), false)))).Code);
        Assert.Equal("efile.etin", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.Package941Async(2026, 1, false, pdf, true)))).Code);
        Assert.Equal("efile.not_ended", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.Package940Async(2026, false, pdf, false)))).Code);

        // EFIN, the year and day of the year it's made, and a count that's never used twice.
        var (name, content) = await Efile(e => e.Package941Async(2026, 1, false, pdf, false));
        Assert.Matches("^0012342026110[0-9]{7}[.]zip$", name);
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(content)))
        {
            Assert.Equal(["manifest/manifest.xml", "xml/submission.xml", "attachment/8453SignatureDoc.pdf"], zip.Entries.Select(e => e.FullName));
            var manifest = XDocument.Load(zip.Entries[0].Open()).Root!;
            Assert.Equal([name[..20], "001234", "IRS", "941", "2026", "2026-01-01", "2026-03-31", "123456789"], manifest.Elements().Select(e => e.Value));
            var data = XDocument.Load(zip.Entries[1].Open()).Root!.Element(Irs + "ReturnData")!;
            Assert.Equal(data.Elements().Count().ToString(System.Globalization.CultureInfo.InvariantCulture), data.Attribute("documentCnt")!.Value);
            Assert.Equal("8453SignatureDoc.pdf", data.Element(Irs + "BinaryAttachment")!.Element(Irs + "AttachmentLocationTxt")!.Value);
        }

        await Efile(e => e.SetEfileDetailsAsync("peac", "26000001", "Dana Baker", "Owner", "(404) 555-0100", "001234", "00111"));
        var (again, mime) = await Efile(e => e.Package941Async(2026, 1, false, pdf, true));
        Assert.EndsWith(".mime", again, StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(again[..20], name[..20]) > 0);
        var text = Encoding.Latin1.GetString(mime);
        Assert.StartsWith("MIME-Version: 1.0\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"<SubmissionId>{again[..20]}</SubmissionId>", text, StringComparison.Ordinal);
        Assert.Contains("<ETIN>00111</ETIN>", text, StringComparison.Ordinal);
        Assert.Contains($"{again[..20]}.zip", text, StringComparison.Ordinal);
        var made = $"941 e-file package {name[..20]}";
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Exported && a.After!.Contains(made))));
    }

    [Fact]
    public async Task The_940_file_has_the_year()
    {
        await PayAQuarter();
        var check = await Efile(e => e.Check940Async(2026));
        Assert.True(check.HasPaychecks);
        var (name, content) = await Efile(e => e.File940Async(2026, false));
        Assert.Equal("Form 940 2026 e-file.xml", name);
        var file = XDocument.Parse(Encoding.UTF8.GetString(content));
        Assert.Equal("2026", file.Root!.Element(Irs + "ReturnHeader")!.Element(Irs + "TaxYr")!.Value);
        Assert.Equal("GA", file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS940")!.Element(Irs + "FUTAStateCd")!.Value);
        Assert.Equal("3000.00", file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS940")!.Element(Irs + "WagesAmt")!.Value);
    }

    [Fact]
    public async Task No_EIN_or_no_paychecks_stops_the_file_and_bad_details_are_refused()
    {
        var empty = await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.File941Async(2026, 1, false)));
        Assert.Equal("efile.empty", empty.Code);

        await PayAQuarter();
        await Company(null);
        Assert.False((await Efile(e => e.Check941Async(2026, 1))).CanDownload);
        var noEin = await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.File941Async(2026, 1, false)));
        Assert.Equal("efile.problems", noEin.Code);

        Assert.Equal("payroll.name_control", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.SetEfileDetailsAsync("PE.C", null, null, null, null)))).Code);
        Assert.Equal("payroll.software_id", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.SetEfileDetailsAsync(null, "1234", null, null, null)))).Code);
        Assert.Equal("payroll.signer_phone", (await Assert.ThrowsAsync<DomainException>(() => Efile(e => e.SetEfileDetailsAsync(null, null, null, null, "555-0100")))).Code);
    }

    [Fact]
    public void A_schema_package_in_the_folder_checks_the_file_and_stays_inside_it()
    {
        var root = Directory.CreateTempSubdirectory("openbook-irs-schemas-").FullName;
        try
        {
            var common = Directory.CreateDirectory(Path.Combine(root, "2026Q1-Q4v4.0", "Common")).FullName;
            var forms = Directory.CreateDirectory(Path.Combine(root, "2026Q1-Q4v4.0", "941")).FullName;
            File.WriteAllText(Path.Combine(common, "Parts.xsd"), """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.irs.gov/efile" xmlns="http://www.irs.gov/efile" elementFormDefault="qualified">
                  <xs:complexType name="AnyType"><xs:sequence><xs:any processContents="skip" minOccurs="0" maxOccurs="unbounded"/></xs:sequence><xs:anyAttribute processContents="skip"/></xs:complexType>
                </xs:schema>
                """);
            File.WriteAllText(Path.Combine(forms, "Return941.xsd"), """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.irs.gov/efile" xmlns="http://www.irs.gov/efile" elementFormDefault="qualified">
                  <xs:include schemaLocation="../Common/Parts.xsd"/>
                  <xs:element name="Return">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="ReturnHeader" type="AnyType"/>
                        <xs:element name="ReturnData">
                          <xs:complexType>
                            <xs:sequence>
                              <xs:element name="IRS941" type="AnyType"/>
                              <xs:element name="IRS941ScheduleB" type="AnyType" minOccurs="0"/>
                            </xs:sequence>
                            <xs:attribute name="documentCnt" type="xs:positiveInteger" use="required"/>
                          </xs:complexType>
                        </xs:element>
                      </xs:sequence>
                      <xs:attribute name="returnVersion" type="xs:string" use="required" fixed="2026Q1-Q4v4.0"/>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
                """);
            var form = Form941.Build(2026, 1, [new QuarterCheck(Guid.CreateVersion7(), new DateOnly(2026, 3, 13), new DateOnly(2026, 3, 7), new DateOnly(2026, 3, 13), false, true,
                1_000m, 1_000m, 100m, 1_000m, 1_000m, 0m, 62m, 14.50m, 0m, 62m, 14.50m, 0m, 0m, 0m, 0m)], 253m, DepositSchedule.Monthly, null);
            var file = Mef94x.Return941(form, new Mef94xFiler("123456789", "Peach Co", null, "PEAC", "1 Main St", "Atlanta", "GA", "30303"),
                new Mef94xSigner("Dana Baker", "Owner", "4045550100", new DateOnly(2026, 4, 2)), null, new DateTimeOffset(2026, 4, 2, 9, 0, 0, TimeSpan.FromHours(-4)));
            var schemas = new IrsSchemaFolder(root);

            var passed = schemas.Check(file, "941");
            Assert.True(passed.Passed, string.Join(" ", passed.Errors));
            Assert.Equal(Path.Combine("2026Q1-Q4v4.0", "941", "Return941.xsd"), passed.Schema);
            Assert.False(schemas.Check(file, "940").Found);

            var wrong = new XDocument(file);
            wrong.Root!.SetAttributeValue("returnVersion", "2025Q1-Q4v4.0");
            wrong.Root!.Element(Irs + "ReturnData")!.Add(new XElement(Irs + "IRS941ScheduleX"));
            var failed = schemas.Check(wrong, "941");
            Assert.True(failed.Found);
            Assert.Equal(2, failed.Errors.Count);

            // A schema that reaches outside the package's folder is refused, not followed.
            var outside = Path.Combine(Path.GetDirectoryName(root)!, $"outside-{Guid.NewGuid():N}.xsd");
            File.WriteAllText(outside, File.ReadAllText(Path.Combine(common, "Parts.xsd")));
            try
            {
                var other = Directory.CreateTempSubdirectory("openbook-irs-schemas-").FullName;
                File.WriteAllText(Path.Combine(other, "Return941.xsd"),
                    File.ReadAllText(Path.Combine(forms, "Return941.xsd")).Replace("../Common/Parts.xsd", "../" + Path.GetFileName(outside), StringComparison.Ordinal));
                var refused = new IrsSchemaFolder(other).Check(file, "941");
                Assert.True(refused.Found);
                Assert.NotEmpty(refused.Errors);
                Assert.False(refused.Passed);
                Directory.Delete(other, true);
            }
            finally
            {
                File.Delete(outside);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
