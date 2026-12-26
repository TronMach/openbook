using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Import;

/// <summary>
/// An uploaded Excel workbook (.xlsx) as CSV text, so the list imports read it with the reader they already have. Only
/// what a list needs: the first sheet that isn't hidden, each cell's stored value (a formula's last result; nothing is
/// worked out here), dates as yyyy-MM-dd. Read as a stream with limits on what the file may unpack to and on rows and
/// columns, since the file comes from outside; a file that isn't a workbook is refused with a
/// <see cref="DomainException"/>, whose message the page shows.
/// </summary>
public static class ExcelFiles
{
    /// <summary>What every part read may unpack to together: a small upload can claim to hold far more.</summary>
    public const long MaxUnpackedBytes = 24L * 1024 * 1024;

    /// <summary>The longest text a sheet may come to: one long shared text can be pointed at by every cell.</summary>
    public const int MaxTextLength = 8 * 1024 * 1024;

    public const int MaxRows = 100_000;
    public const int MaxColumns = 256;

    /// <summary>The most sheets read of one workbook.</summary>
    public const int MaxSheets = 50;

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>
    /// Whether the upload is a workbook rather than text, by the way every Excel file starts (a file's name proves
    /// nothing, and some programs call a CSV ".xls").
    /// </summary>
    public static bool Is(ReadOnlySpan<byte> content) => content.StartsWith(Zip) || content.StartsWith(OldFormat);

    private static ReadOnlySpan<byte> Zip => [(byte)'P', (byte)'K', 3, 4];

    /// <summary>How .xls files start, and .xlsx files saved with a password.</summary>
    private static ReadOnlySpan<byte> OldFormat => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>The uploaded list as CSV text: a workbook through <see cref="ToCsv"/>, anything else as the text it is.</summary>
    public static string TextOf(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Is(content) ? ToCsv(content) : TextFiles.Decode(content);
    }

    /// <summary>What a list import reads from an upload, in place of <see cref="TextFiles.ReadAsync"/>.</summary>
    public static async Task<string> ReadAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, ct);
        return TextOf(copy.ToArray());
    }

    public static string ToCsv(byte[] workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        if (workbook.AsSpan().StartsWith(OldFormat))
            throw OldFile();
        return Reading(workbook, (zip, budget) =>
        {
            var (sheets, date1904) = ShownSheets(zip, budget);
            var sheet = zip.GetEntry(sheets[0].Path) ?? throw Unreadable();
            var strings = SharedStrings(zip, budget);
            var dateStyles = DateStyles(zip, budget);
            return Sheet(sheet, budget, strings, dateStyles, date1904);
        });
    }

    private static T Reading<T>(byte[] workbook, Func<ZipArchive, Budget, T> read)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(workbook, writable: false), ZipArchiveMode.Read);
            return read(zip, new Budget());
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or NotSupportedException or IOException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            throw Unreadable();
        }
    }

    /// <summary>Whether it's a workbook, not some other zip file.</summary>
    public static bool IsWorkbook(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.AsSpan().StartsWith(OldFormat))
            return true;
        if (!content.AsSpan().StartsWith(Zip))
            return false;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            return zip.GetEntry("xl/workbook.xml") is not null;
        }
        catch (InvalidDataException)
        {
            throw Unreadable();
        }
    }

    /// <summary>Every sheet that isn't hidden as CSV text, in order, under the one limit on what the file may unpack to.</summary>
    public static IReadOnlyList<(string Name, string Csv)> Sheets(byte[] workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        if (workbook.AsSpan().StartsWith(OldFormat))
            throw OldFile();
        return Reading(workbook, (zip, budget) =>
        {
            var (shown, date1904) = ShownSheets(zip, budget);
            var strings = SharedStrings(zip, budget);
            var dateStyles = DateStyles(zip, budget);
            var sheets = new List<(string, string)>();
            var length = 0L;
            foreach (var (name, path) in shown)
            {
                var csv = Sheet(zip.GetEntry(path) ?? throw Unreadable(), budget, strings, dateStyles, date1904);
                if ((length += csv.Length) > MaxTextLength * 2L)
                    throw TooLarge();
                sheets.Add((name, csv));
            }

            return sheets;
        });
    }

    private static DomainException OldFile() =>
        new("excel.old_format", "That's an older Excel file (.xls) or one saved with a password. In Excel, choose Save As, pick Excel Workbook (.xlsx) or CSV without a password, then upload that.");

    private static DomainException Unreadable() =>
        new("excel.unreadable", "That file couldn't be read as an Excel workbook. Save it again as Excel Workbook (.xlsx) or CSV and upload that.");

    private static DomainException TooLarge() =>
        new("excel.too_large", $"That workbook is too large to import (the limit is {MaxRows.ToString("N0", CultureInfo.InvariantCulture)} rows, {MaxColumns} columns and about 8 MB of text). Split it, or save the sheet as CSV.");

    /// <summary>Counts what has been unpacked across the parts, and stops the read past the limit.</summary>
    private sealed class Budget
    {
        private long _used;

        public void Spend(int bytes)
        {
            _used += bytes;
            if (_used > MaxUnpackedBytes)
                throw TooLarge();
        }
    }

    private sealed class Counted(Stream inner, Budget budget) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            budget.Spend(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            budget.Spend(read);
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static XmlReader Open(ZipArchiveEntry entry, Budget budget) =>
        XmlReader.Create(new Counted(entry.Open(), budget), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CloseInput = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        });

    /// <summary>The sheets that aren't hidden, by name and path (the first of all when every one is), and whether dates count from 1904.</summary>
    private static (List<(string Name, string Path)> Sheets, bool Date1904) ShownSheets(ZipArchive zip, Budget budget)
    {
        var workbook = zip.GetEntry("xl/workbook.xml") ?? throw Unreadable();
        (string Name, string Id)? first = null;
        var shown = new List<(string Name, string Id)>();
        var date1904 = false;
        using (var xml = Open(workbook, budget))
        {
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != Main)
                    continue;
                if (xml.LocalName == "workbookPr")
                {
                    date1904 = xml.GetAttribute("date1904") is "1" or "true";
                }
                else if (xml.LocalName == "sheet" && xml.GetAttribute("id", OfficeRelationships) is { Length: > 0 } id)
                {
                    var sheet = (xml.GetAttribute("name") ?? "Sheet", id);
                    first ??= sheet;
                    if (xml.GetAttribute("state") is null or "visible" && shown.Count < MaxSheets)
                        shown.Add(sheet);
                }
            }
        }

        if (shown.Count == 0)
            shown.Add(first ?? throw Unreadable());
        var relationships = zip.GetEntry("xl/_rels/workbook.xml.rels") ?? throw Unreadable();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var xml = Open(relationships, budget))
        {
            while (xml.Read())
            {
                // Targets are relative to xl/ unless they start at the root; a part is only ever looked up by name in the file.
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship" && xml.GetAttribute("Id") is { } id
                    && xml.GetAttribute("TargetMode") != "External" && xml.GetAttribute("Target") is { Length: > 0 } target)
                    paths.TryAdd(id, target.StartsWith('/') ? target[1..] : "xl/" + target);
            }
        }

        return ([.. shown.Select(s => (s.Name, paths.GetValueOrDefault(s.Id) ?? throw Unreadable()))], date1904);
    }

    /// <summary>The workbook's shared texts, which cells refer to by position.</summary>
    private static List<string> SharedStrings(ZipArchive zip, Budget budget)
    {
        var strings = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } entry)
            return strings;
        using var xml = Open(entry, budget);
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.NamespaceURI == Main && xml.LocalName == "si")
                strings.Add(Text(xml));
        }

        return strings;
    }

    /// <summary>
    /// The text of a shared or inline string, standing on its element: its runs joined, without the phonetic guide
    /// (<c>rPh</c>) East Asian text may carry. Leaves the reader on the element's end.
    /// </summary>
    private static string Text(XmlReader xml)
    {
        if (xml.IsEmptyElement)
            return "";
        var text = new StringBuilder();
        var depth = xml.Depth;
        var phonetic = -1;
        var inText = false;
        while (xml.Read() && xml.Depth > depth)
        {
            switch (xml.NodeType)
            {
                case XmlNodeType.Element when phonetic < 0 && xml.LocalName == "rPh" && !xml.IsEmptyElement:
                    phonetic = xml.Depth;
                    break;
                case XmlNodeType.Element when phonetic < 0 && xml.LocalName == "t":
                    inText = !xml.IsEmptyElement;
                    break;
                case XmlNodeType.EndElement:
                    if (xml.Depth == phonetic)
                        phonetic = -1;
                    inText = false;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when inText:
                    text.Append(xml.Value);
                    break;
            }
        }

        return Unescape(text.ToString());
    }

    /// <summary>Excel writes characters XML can't hold as <c>_x000D_</c>; a line break written that way becomes one again, the rest are dropped.</summary>
    private static string Unescape(string value)
    {
        if (!value.Contains("_x", StringComparison.Ordinal))
            return value;
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '_' && i + 6 < value.Length && value[i + 1] == 'x' && value[i + 6] == '_'
                && int.TryParse(value.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                if (code is '\n' or '\t')
                    result.Append((char)code);
                i += 6;
            }
            else
            {
                result.Append(value[i]);
            }
        }

        return result.ToString();
    }

    /// <summary>For each cell style, whether it shows its number as a date or a time.</summary>
    private static List<bool> DateStyles(ZipArchive zip, Budget budget)
    {
        var styles = new List<bool>();
        if (zip.GetEntry("xl/styles.xml") is not { } entry)
            return styles;
        var custom = new Dictionary<int, bool>();
        using var xml = Open(entry, budget);
        var inCellStyles = false;
        while (xml.Read())
        {
            if (xml.NamespaceURI != Main)
                continue;
            if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "cellXfs")
            {
                inCellStyles = false;
            }
            else if (xml.NodeType == XmlNodeType.Element)
            {
                if (xml.LocalName == "numFmt" && int.TryParse(xml.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                    custom[id] = IsDateFormat(xml.GetAttribute("formatCode") ?? "");
                else if (xml.LocalName == "cellXfs")
                    inCellStyles = !xml.IsEmptyElement;
                else if (inCellStyles && xml.LocalName == "xf")
                {
                    _ = int.TryParse(xml.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out var format);
                    // The built-in date and time formats, then the workbook's own.
                    styles.Add(format is (>= 14 and <= 22) or (>= 27 and <= 36) or (>= 45 and <= 47) or (>= 50 and <= 58)
                        || custom.GetValueOrDefault(format));
                    if (styles.Count > 65_536)
                        throw Unreadable();
                }
            }
        }

        return styles;
    }

    /// <summary>A number format with a day, month, year, hour or second in it, outside its quoted text, colours and conditions.</summary>
    private static bool IsDateFormat(string code)
    {
        var quoted = false;
        var bracket = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '"')
                quoted = !quoted;
            else if (quoted)
                continue;
            else if (c is '\\' or '_' or '*')
                i++;
            else if (c == '[')
                bracket = true;
            else if (c == ']')
                bracket = false;
            else if (!bracket && char.ToLowerInvariant(c) is 'd' or 'm' or 'y' or 'h' or 's')
                return true;
        }

        return false;
    }

    private static string Sheet(ZipArchiveEntry sheet, Budget budget, List<string> strings, List<bool> dateStyles, bool date1904)
    {
        var csv = new StringBuilder();
        var cells = new List<string>();
        var written = 0;
        long length = 0;
        using var xml = Open(sheet, budget);
        var nextRow = 1;
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != Main || xml.LocalName != "row")
                continue;

            var number = int.TryParse(xml.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) && r >= nextRow ? r : nextRow;
            if (number > MaxRows)
                throw TooLarge();
            cells.Clear();
            if (!xml.IsEmptyElement)
            {
                var depth = xml.Depth;
                while (xml.Read() && xml.Depth > depth)
                {
                    if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != Main || xml.LocalName != "c" || xml.Depth != depth + 1)
                        continue;
                    var column = Column(xml.GetAttribute("r")) ?? cells.Count;
                    if (column >= MaxColumns)
                        throw TooLarge();
                    if (column < cells.Count)
                        continue;
                    while (cells.Count < column)
                        cells.Add("");
                    var cell = Cell(xml, strings, dateStyles, date1904);
                    // Counted before anything is written: quoting can at most double a value.
                    length += cell.Length * 2L + 3;
                    if (length > MaxTextLength)
                        throw TooLarge();
                    cells.Add(cell);
                }
            }

            while (cells.Count > 0 && cells[^1].Length == 0)
                cells.RemoveAt(cells.Count - 1);
            if (cells.Count == 0)
            {
                nextRow = number + 1;
                continue;
            }

            // Empty lines stand for the rows skipped, so a line number in a message is the row's number in Excel.
            csv.Append('\n', number - 1 - written);
            written = number - 1;
            for (var i = 0; i < cells.Count; i++)
            {
                if (i > 0)
                    csv.Append(',');
                Field(csv, cells[i]);
            }

            nextRow = number + 1;
        }

        return csv.ToString();
    }

    /// <summary>The column of a cell reference like "AB12", counted from 0; null when it has none to read.</summary>
    private static int? Column(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
            return null;
        var column = 0;
        var letters = 0;
        foreach (var c in reference)
        {
            if (c is >= 'A' and <= 'Z')
            {
                if (++letters > 3)
                    return null;
                column = column * 26 + (c - 'A' + 1);
            }
            else
            {
                break;
            }
        }

        return letters == 0 ? null : column - 1;
    }

    /// <summary>A cell's value as text, standing on its element; leaves the reader on the element's end.</summary>
    private static string Cell(XmlReader xml, List<string> strings, List<bool> dateStyles, bool date1904)
    {
        var type = xml.GetAttribute("t");
        var isDate = int.TryParse(xml.GetAttribute("s"), NumberStyles.None, CultureInfo.InvariantCulture, out var style)
            && style < dateStyles.Count && dateStyles[style];
        if (xml.IsEmptyElement)
            return "";

        // Pieces, since one value may come in very many.
        StringBuilder? pieces = null;
        string? inline = null;
        var depth = xml.Depth;
        var inValue = false;
        while (xml.Read() && xml.Depth > depth)
        {
            switch (xml.NodeType)
            {
                case XmlNodeType.Element when xml.Depth == depth + 1 && xml.LocalName == "v":
                    inValue = !xml.IsEmptyElement;
                    pieces ??= new StringBuilder();
                    break;
                case XmlNodeType.Element when xml.Depth == depth + 1 && xml.LocalName == "is":
                    inline = Text(xml);
                    break;
                case XmlNodeType.EndElement:
                    inValue = false;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when inValue:
                    pieces!.Append(xml.Value);
                    break;
            }
        }

        var value = pieces?.ToString();
        switch (type)
        {
            case "inlineStr":
                return inline ?? "";
            case "s":
                return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < strings.Count ? strings[index] : "";
            case "str":
                return Unescape(value ?? "");
            case "b":
                return value == "1" ? "TRUE" : "FALSE";
            case "e":
                return "";
            case "d":
                return value ?? "";
        }

        if (string.IsNullOrWhiteSpace(value)
            || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
        {
            return value?.Trim() ?? "";
        }

        if (isDate && Date(number, date1904) is { } date)
            return date;
        // Excel keeps 3.3 as 3.3000000000000003; a decimal drops what the binary number added.
        return Math.Abs(number) < 7.9e27 ? ((decimal)number).ToString(CultureInfo.InvariantCulture) : value.Trim();
    }

    /// <summary>An Excel day number as a date (and time, when it has one); null when it's outside what a date can be.</summary>
    private static string? Date(double serial, bool date1904)
    {
        if (date1904)
            serial += 1462;
        if (serial is < 0 or >= 2_958_466)
            return null;
        if (serial < 1)
            return TimeSpan.FromDays(serial).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        // Excel counts a 29 February 1900 that never was, so days before March that year are one later than they look.
        var when = new DateTime(1899, 12, 30).AddDays(serial < 61 ? serial + 1 : serial);
        when = new DateTime((when.Ticks + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        return when.TimeOfDay == TimeSpan.Zero
            ? when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static readonly SearchValues<char> NeedsQuotes = SearchValues.Create(",;\t\"\r\n");

    private static void Field(StringBuilder csv, string value)
    {
        if (value.Length > 0 && (value.AsSpan().IndexOfAny(NeedsQuotes) >= 0 || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])))
            csv.Append('"').Append(value.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        else
            csv.Append(value);
    }
}
