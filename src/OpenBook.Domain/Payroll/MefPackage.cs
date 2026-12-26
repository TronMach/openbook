using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>
/// The package a return is sent to the IRS's Modernized e-File system in (Publication 4164 section 2.8, and the MeF
/// Submission Composition Guide, both read 2026-12-26): the return's data, a manifest that says whose it is, and the signed
/// Form 8453-EMP, zipped under the submission's number; and the file its Internet Filing Application takes, one or more of
/// those behind a SOAP envelope. OpenBook makes the files; it doesn't send them. The manifest's schema comes only to a
/// registered software developer, so its elements follow the guide's example (figure 2-21).
/// </summary>
public static class MefPackage
{
    public const string SignatureFileName = "8453SignatureDoc.pdf";
    public const string SignatureDescription = "8453 Signature Document";

    /// <summary>The largest signed form taken; a scanned page or two is far smaller.</summary>
    public const int MaxSignatureBytes = 10 * 1024 * 1024;

    private static readonly XNamespace Ns = "http://www.irs.gov/efile";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    public static bool IsEfin(string? value) => value is { Length: 6 } && value.All(char.IsAsciiDigit);

    /// <summary>The transmitter's number, five digits.</summary>
    public static bool IsEtin(string? value) => value is { Length: 5 } && value.All(char.IsAsciiDigit);

    /// <summary>
    /// The submission's number, 20 characters: the EFIN, the year and day of the year it's sent, and seven that no other
    /// submission of that EFIN has that day (here the company's own count).
    /// </summary>
    public static string SubmissionId(string efin, DateOnly sentOn, int sequence) =>
        IsEfin(efin) && sequence is > 0 and < 10_000_000
            ? string.Create(CultureInfo.InvariantCulture, $"{efin}{sentOn.Year:0000}{sentOn.DayOfYear:000}{sequence:0000000}")
            : throw new DomainException("efile.submission_id", "A submission number needs a six-digit EFIN and a count from 1 to 9,999,999.");

    /// <summary>The manifest beside the return: whose return, of which form, for which period.</summary>
    /// <param name="form">"941" or "940", the IRS's submission type.</param>
    public static XDocument Manifest(string submissionId, string efin, string form, int taxYear, DateOnly periodFrom, DateOnly periodTo, string ein) =>
        new(new XDeclaration("1.0", "UTF-8", null),
            new XElement(Ns + "IRSSubmissionManifest",
                new XElement(Ns + "SubmissionId", submissionId),
                new XElement(Ns + "EFIN", efin),
                new XElement(Ns + "GovernmentCode", "IRS"),
                new XElement(Ns + "SubmissionType", form),
                new XElement(Ns + "TaxYear", taxYear.ToString(CultureInfo.InvariantCulture)),
                new XElement(Ns + "TaxPeriodBeginDate", Day(periodFrom)),
                new XElement(Ns + "TaxPeriodEndDate", Day(periodTo)),
                new XElement(Ns + "EIN", ein)));

    /// <summary>Adds to a return the document that describes its signed Form 8453-EMP, which goes in the package as a PDF.</summary>
    public static XDocument WithSignature(XDocument filled)
    {
        ArgumentNullException.ThrowIfNull(filled);
        var document = new XDocument(filled);
        var data = document.Root?.Element(Ns + "ReturnData") ?? throw new ArgumentException("Not a return.", nameof(filled));
        data.Add(new XElement(Ns + "BinaryAttachment", new XAttribute("documentId", "SignatureDoc8453"),
            new XElement(Ns + "DocumentType", "PDF"),
            new XElement(Ns + "Desc", SignatureDescription),
            new XElement(Ns + "AttachmentLocationTxt", SignatureFileName)));
        data.SetAttributeValue("documentCnt", data.Elements().Count().ToString(CultureInfo.InvariantCulture));
        return document;
    }

    /// <summary>One submission's zip, named for its number: the manifest, the return and the signed form.</summary>
    public static byte[] Submission(XDocument manifest, XDocument signedReturn, byte[] signaturePdf)
    {
        ArgumentNullException.ThrowIfNull(signaturePdf);
        if (signaturePdf.Length > MaxSignatureBytes)
            throw new DomainException("efile.signature_too_big", "The signed form can be up to 10 MB.");
        if (!signaturePdf.AsSpan().StartsWith("%PDF-"u8))
            throw new DomainException("efile.signature_not_pdf", "The signed Form 8453-EMP has to be a PDF. Scan it as one.");
        return Zip(CompressionLevel.Optimal, ("manifest/manifest.xml", Mef94x.Bytes(manifest)), ("xml/submission.xml", Mef94x.Bytes(signedReturn)),
            ($"attachment/{SignatureFileName}", signaturePdf));
    }

    /// <summary>
    /// The file the IRS's Internet Filing Application takes: a MIME document with the SOAP envelope that lists the
    /// submissions, then an uncompressed zip of their zips.
    /// </summary>
    public static byte[] Transmission(string etin, string transmissionId, DateTimeOffset now, IReadOnlyList<(string SubmissionId, byte[] Zip)> submissions)
    {
        ArgumentNullException.ThrowIfNull(submissions);
        if (!IsEtin(etin))
            throw new DomainException("efile.etin", "The transmitter's number (ETIN) is five digits.");
        if (submissions.Count is 0 or > 100)
            throw new DomainException("efile.submission_count", "A transmission holds 1 to 100 returns.");
        var at = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        var envelope = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement(Soap + "Envelope", new XAttribute("xmlns", Ns.NamespaceName), new XAttribute(XNamespace.Xmlns + "SOAP", Soap.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi.NamespaceName), new XAttribute(XNamespace.Xmlns + "efile", Ns.NamespaceName),
                new XElement(Soap + "Header",
                    new XElement(Ns + "TransmissionHeader",
                        new XElement(Ns + "TransmissionId", transmissionId),
                        new XElement(Ns + "Timestamp", at),
                        new XElement(Ns + "Transmitter", new XElement(Ns + "ETIN", etin)))),
                new XElement(Soap + "Body",
                    new XElement(Ns + "TransmissionManifest",
                        new XElement(Ns + "SubmissionDataList",
                            new XElement(Ns + "Count", submissions.Count.ToString(CultureInfo.InvariantCulture)),
                            submissions.Select(s => new XElement(Ns + "SubmissionData",
                                new XElement(Ns + "SubmissionId", s.SubmissionId),
                                new XElement(Ns + "ElectronicPostmark", at))))))));
        var boundary = $"MIMEBoundary{transmissionId}";
        using var file = new MemoryStream();
        void Text(params string[] lines) => file.Write(Encoding.ASCII.GetBytes(string.Concat(lines.Select(l => l + "\r\n"))));
        Text("MIME-Version: 1.0", $"Content-Type: multipart/related; boundary=\"{boundary}\"; type=\"text/xml\"", "Content-Description: Transmission file.", "X-eFileRoutingCode: MEF", "",
            $"--{boundary}", "Content-Type: text/xml; charset=UTF-8", "Content-Transfer-Encoding: 8bit", "Content-Location: Envelope94x", "");
        file.Write(Mef94x.Bytes(envelope));
        Text("", $"--{boundary}", "Content-Type: application/octet-stream", "Content-Transfer-Encoding: Binary", "Content-Location: SubmissionZip", "");
        file.Write(Zip(CompressionLevel.NoCompression, [.. submissions.Select(s => ($"{s.SubmissionId}.zip", s.Zip))]));
        Text("", $"--{boundary}--");
        return file.ToArray();
    }

    private static byte[] Zip(CompressionLevel level, params (string Name, byte[] Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var entry = zip.CreateEntry(name, level).Open();
                entry.Write(content);
            }
        }

        return memory.ToArray();
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
