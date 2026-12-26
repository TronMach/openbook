using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Import.Migration;

/// <summary>Picks the reader for a source and holds what readers share: decoding, safe XML, CSV, dates.</summary>
public static class MigrationReaders
{
    public static string Describe(MigrationSource source) => source switch
    {
        MigrationSource.QuickBooksIif => "QuickBooks Desktop (IIF)",
        MigrationSource.QuickBooksQbxml => "QuickBooks Desktop (qbXML)",
        MigrationSource.QuickBooksOnline => "QuickBooks Online",
        MigrationSource.GnuCash => "GnuCash",
        MigrationSource.Xero => "Xero (CSV)",
        MigrationSource.Wave => "Wave (CSV)",
        _ => "FreshBooks (CSV)",
    };

    /// <param name="homeCurrency">The books' currency: transactions in another currency are refused.</param>
    public static MigrationData Read(MigrationSource source, byte[] content, string homeCurrency)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new DomainException("import.empty", "The file is empty.");
        if (content.Length > MigrationImportService.MaxBytes)
            throw new DomainException("import.too_large", "The file is larger than 20 MB. Export in smaller parts.");
        return Readable(() => source switch
        {
            MigrationSource.QuickBooksIif => IifImportService.Read(Decode(content, TextFiles.Windows1252)),
            MigrationSource.QuickBooksQbxml => QbxmlReader.Read(LoadXml(content)),
            MigrationSource.QuickBooksOnline => QuickBooksOnlineReports.Is(content) ? QuickBooksOnlineReports.Read(content) : QuickBooksOnlineReader.Read(Decode(content)),
            MigrationSource.GnuCash => GnuCashReader.Read(LoadXml(Decompress(content)), homeCurrency),
            MigrationSource.Xero => XeroReader.Read(Csv.Parse(Decode(content))),
            MigrationSource.Wave => WaveReader.Read(Csv.Parse(Decode(content))),
            MigrationSource.FreshBooks => FreshBooksReader.Read(Csv.Parse(Decode(content))),
            _ => throw new DomainException("import.source_unknown", "Unknown source."),
        });
    }

    /// <summary>A damaged download, or a file assembled by hand, is the file's fault: said so, rather than failing the page.</summary>
    private static T Readable<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or InvalidOperationException or FormatException
            or KeyNotFoundException or OverflowException or System.Text.Json.JsonException)
        {
            throw new DomainException("import.unreadable", $"The file can't be read, and may be damaged: {ex.Message}");
        }
    }

    /// <summary>An item's price: to 4 decimals as prices are kept, a dollar sign and commas allowed. Null when it can't be read.</summary>
    /// <summary>"Y", "Yes", "True" or "1"; anything else is no.</summary>
    internal static bool Yes(string? text) => text?.Trim().ToUpperInvariant() is "Y" or "YES" or "TRUE" or "1";

    /// <summary>Written as the exemption of a customer the old program didn't charge tax, when it gives no resale number.</summary>
    public const string NotTaxableNote = "Not taxable (from the old program)";

    /// <summary>
    /// A customer the old program didn't charge sales tax (C628): an exemption, with the resale number as its certificate
    /// (reason resale) when there is one, else <see cref="NotTaxableNote"/> (reason other). Taxable or unknown: as it was.
    /// </summary>
    internal static Domain.Sales.CustomerDetails WithTaxStatus(Domain.Sales.CustomerDetails details, bool? taxable, string? resaleNumber)
    {
        if (taxable != false)
            return details;
        var resale = string.IsNullOrWhiteSpace(resaleNumber) ? null : resaleNumber.Trim();
        return details with
        {
            ExemptionCertificate = resale is null ? NotTaxableNote : resale[..Math.Min(resale.Length, 50)],
            ExemptionReason = resale is null ? Domain.Sales.ExemptionReason.Other : Domain.Sales.ExemptionReason.Resale,
        };
    }

    /// <summary>The due days of terms such as "Net 30" or "Due on receipt"; the usual 30 when there are none or they can't be read.</summary>
    internal static int TermsDays(string? terms)
    {
        if (string.IsNullOrWhiteSpace(terms))
            return 30;
        try
        {
            return Sales.CustomerImportService.ParseTerms(terms).DueDays;
        }
        catch (Domain.Common.DomainException)
        {
            return 30;
        }
    }

    internal static decimal? Price(string? text) =>
        decimal.TryParse(text?.Trim().TrimStart('$').Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var price)
            ? decimal.Round(price, 4, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>Why an item with a negative price stays out.</summary>
    internal const string NegativePrice = "It has a negative price, which an item here can't have. Enter it as a discount line where it's used.";

    /// <summary>
    /// The company's details in an export, for setting up a company from it: QuickBooks Desktop qbXML (a CompanyQueryRs),
    /// QuickBooks Online JSON (CompanyInfo, and Preferences for the currency) and GnuCash (the book's business options and
    /// currency). IIF and the CSV exports don't carry them: null.
    /// </summary>
    public static SourceCompany? ReadCompany(MigrationSource source, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new DomainException("import.empty", "The file is empty.");
        if (content.Length > MigrationImportService.MaxBytes)
            throw new DomainException("import.too_large", "The file is larger than 20 MB. Export in smaller parts.");
        var company = Readable(() => source switch
        {
            MigrationSource.QuickBooksQbxml => QbxmlReader.Company(LoadXml(content)),
            MigrationSource.QuickBooksOnline => QuickBooksOnlineReports.Is(content) ? null : QuickBooksOnlineReader.Company(Decode(content)),
            MigrationSource.GnuCash => GnuCashReader.Company(LoadXml(Decompress(content))),
            _ => null,
        });
        return company is null || company.IsEmpty ? null : company;
    }

    internal static string Decode(byte[] content, Encoding? fallback = null) => TextFiles.Decode(content, fallback);

    /// <summary>GnuCash saves gzip-compressed XML by default; plain files pass through.</summary>
    internal static byte[] Decompress(byte[] content)
    {
        if (content.Length < 2 || content[0] != 0x1F || content[1] != 0x8B)
            return content;
        using var input = new GZipStream(new MemoryStream(content), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
            if (output.Length > MigrationImportService.MaxBytes * 5L)
                throw new DomainException("import.too_large", "The book is too large to import here.");
        }

        return output.ToArray();
    }

    /// <summary>No DTDs and no external resources, so a file can't make the server read anything else.</summary>
    internal static XDocument LoadXml(byte[] content)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(content), settings);
            return XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new DomainException("import.not_xml", $"The file isn't valid XML ({ex.Message}).");
        }
    }

    /// <summary>Child elements by local name, ignoring namespaces (GnuCash and qbXML both use prefixes freely).</summary>
    internal static IEnumerable<XElement> Children(this XElement element, string name) => element.Elements().Where(e => e.Name.LocalName == name);

    internal static XElement? Child(this XElement element, string name) => element.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    internal static string? Text(this XElement? element, string name) =>
        element?.Child(name)?.Value.Trim() is { Length: > 0 } v ? v : null;

    internal static IEnumerable<XElement> Named(this XDocument document, string name) => document.Descendants().Where(e => e.Name.LocalName == name);

    /// <summary>The line number an element starts on, for preview rows.</summary>
    internal static int LineOf(XElement element) => element is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 0;

    /// <summary>Dates in a column, in the order (day or month first) that reads all of them; ISO dates always work.</summary>
    internal static Func<string?, DateOnly?> DateReader(IEnumerable<string?> values, List<string> warnings, string what)
    {
        var all = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        var order = StatementValues.DetectDateOrder(all, CultureInfo.CurrentCulture, out var ambiguous);
        if (ambiguous)
            warnings.Add($"The {what} dates could be read day-first or month-first; they were read {(order == DateOrder.DayFirst ? "day" : "month")} first. Check a few in the preview.");
        return text => StatementValues.TryParseDate(text, order, out var date) ? date : null;
    }

    internal static decimal? Amount(string? text) => StatementValues.TryParseAmount(text, out var amount) ? amount : null;

    /// <summary>"Line 1\nCity, State Postal" from address parts, skipping blanks; null when there are none.</summary>
    internal static string? Address(params string?[] parts)
    {
        var lines = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }
}
