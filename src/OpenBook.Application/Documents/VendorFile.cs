using System.Globalization;
using OpenBook.Application.Import;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Documents;

/// <summary>A vendor's file as rows, with the headings' row found.</summary>
/// <param name="HeaderRow">The row the headings are on, counted from 0; null when the file has none.</param>
/// <param name="Names">What to call each column: its heading, or "Column 3".</param>
/// <param name="Shape">What tells its layout from another's (<see cref="VendorFileLayout.Shape"/>); null without headings, which nothing can recognise.</param>
public sealed record VendorFileTable(IReadOnlyList<CsvRecord> Records, int? HeaderRow, IReadOnlyList<string> Names, string? Shape)
{
    /// <summary>The rows after the headings.</summary>
    public IEnumerable<CsvRecord> Body => Records.Skip(HeaderRow + 1 ?? 0);
}

/// <param name="LeftOut">Rows that aren't goods: totals, blank ones, and those with a quantity of zero.</param>
/// <param name="Notes">What people should know before trusting the lines.</param>
public sealed record VendorFileLines(IReadOnlyList<DocumentLineFields> Lines, int LeftOut, IReadOnlyList<string> Notes);

/// <summary>Reads a vendor's order, invoice, packing list or price list sent as CSV or Excel (L25 I3): one row per product.</summary>
public static class VendorFile
{
    /// <summary>How far down the headings may be: a vendor may put its name, the date and a title above them.</summary>
    public const int HeaderRows = 20;

    private static readonly string[] CodeHeadings =
        ["vendorsku", "suppliersku", "itemnumber", "itemno", "itemcode", "sku", "productcode", "productnumber", "productno", "partnumber", "partno", "stocknumber", "catalognumber", "catalogno", "stylenumber", "modelnumber", "model", "code", "item", "number", "productid", "itemid"];
    private static readonly string[] BarcodeHeadings = ["upc", "upccode", "upca", "ean", "ean13", "gtin", "gtin14", "barcode", "barcodenumber", "upcean", "eanupc", "upcgtin", "unitupc", "itemupc", "upcnumber", "caseupc"];
    private static readonly string[] DescriptionHeadings = ["description", "itemdescription", "productdescription", "productname", "itemname", "product", "name", "title", "details"];
    // What was shipped before what was ordered: a bill and a delivery are for what came.
    private static readonly string[] QuantityHeadings =
        ["qtyshipped", "quantityshipped", "shippedqty", "shippedquantity", "shipped", "shipqty", "qtyship", "invoicedqty", "qtyinvoiced", "quantity", "qty", "orderqty", "qtyordered", "quantityordered", "orderedqty", "ordered"];
    private static readonly string[] UnitHeadings = ["uom", "unitofmeasure", "um", "unit", "measure", "sellunit", "units"];
    private static readonly string[] CostHeadings = ["unitcost", "unitprice", "netprice", "netunitprice", "yourprice", "yourcost", "cost", "price", "priceeach", "wholesale", "wholesaleprice", "wholesalecost", "rate", "each"];
    private static readonly string[] AmountHeadings = ["amount", "extendedprice", "extprice", "extendedamount", "extended", "extension", "extcost", "ext", "linetotal", "lineamount", "netamount", "total", "totalprice", "totalcost"];
    private static readonly string[][] AllHeadings = [CodeHeadings, BarcodeHeadings, DescriptionHeadings, QuantityHeadings, UnitHeadings, CostHeadings, AmountHeadings];

    public static bool Is(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".csv" or ".xlsx" or ".xls";

    /// <exception cref="DomainException">The file can't be read: damaged, protected by a password, or an old .xls.</exception>
    public static IReadOnlyList<CsvRecord> Records(byte[] content) => Csv.Parse(ExcelFiles.TextOf(content));

    /// <summary>The file with its headings on the given row, or where they seem to be: of the first rows, the one with the most headings known here, else the widest.</summary>
    public static VendorFileTable Look(IReadOnlyList<CsvRecord> records, int? headerRow = null, bool hasHeader = true)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
            return new VendorFileTable(records, null, [], null);
        if (!hasHeader)
        {
            var width = Math.Min(records.Max(r => r.Fields.Count), VendorFileColumns.MaxColumns);
            return new VendorFileTable(records, null, [.. Enumerable.Range(0, width).Select(Column)], null);
        }

        var at = headerRow is { } row && row >= 0 && row < records.Count ? row : HeaderAt(records);
        // A row of goods may be wider than the headings: its last columns can be chosen too.
        var columns = Math.Min(records.Skip(at).Max(r => r.Fields.Count), VendorFileColumns.MaxColumns);
        var headings = records[at].Fields;
        return new VendorFileTable(records, at, [.. Enumerable.Range(0, columns).Select(i => i < headings.Count && headings[i].Length > 0 ? headings[i] : Column(i))], ShapeOf(headings));
    }

    private static string Column(int index) => string.Create(CultureInfo.InvariantCulture, $"Column {index + 1}");

    public static string? ShapeOf(IReadOnlyList<string> headings)
    {
        ArgumentNullException.ThrowIfNull(headings);
        var shape = string.Join('|', headings.Select(Csv.Normalize));
        return shape.All(c => c == '|') ? null : shape.Length <= VendorFileLayout.MaxShape ? shape : shape[..VendorFileLayout.MaxShape];
    }

    /// <summary>The columns by their headings, as far as they're known here.</summary>
    public static VendorFileColumns Guess(VendorFileTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.HeaderRow is not { } at)
            return new VendorFileColumns();
        var headings = table.Records[at].Fields.Take(VendorFileColumns.MaxColumns).Select(Csv.Normalize).ToList();
        var taken = new HashSet<int>();
        int? Find(string[] names)
        {
            foreach (var name in names)
            {
                var i = headings.FindIndex(h => h == name);
                while (i >= 0 && taken.Contains(i))
                    i = headings.FindIndex(i + 1, h => h == name);
                if (i >= 0 && taken.Add(i))
                    return i;
            }

            return null;
        }

        var barcode = Find(BarcodeHeadings);
        var code = Find(CodeHeadings);
        var description = Find(DescriptionHeadings);
        return new VendorFileColumns(code, barcode, description, Find(QuantityHeadings), Find(UnitHeadings), Find(CostHeadings), Find(AmountHeadings));
    }

    /// <summary>Whether the headings alone say enough to read this kind of document: what the goods are, and how many or what they cost.</summary>
    public static bool Enough(VendorFileColumns columns, DocumentKind kind)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var what = columns.Code is not null || columns.Barcode is not null || columns.Description is not null;
        var price = columns.Cost is not null || columns.Amount is not null;
        return what && kind switch
        {
            DocumentKind.PackingSlip => columns.Quantity is not null,
            DocumentKind.VendorInvoice => columns.Quantity is not null && price,
            _ => price,
        };
    }

    public static VendorFileLines Lines(VendorFileTable table, VendorFileColumns columns, DocumentKind kind)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        columns.Check(table.Names.Count);
        var lines = new List<DocumentLineFields>();
        var leftOut = 0;
        var unread = new List<int>();
        var shortened = false;
        var prices = DocumentKinds.HasPrices(kind);
        foreach (var row in table.Body)
        {
            string? Text(int? column) => column is { } c && c < row.Fields.Count && row.Fields[c].Trim() is { Length: > 0 } text ? text : null;
            var wrong = false;
            decimal? Number(int? column)
            {
                if (Text(column) is not { } text)
                    return null;
                if (TryNumber(text, out var number))
                    return number;
                wrong = true;
                return null;
            }

            var (code, barcode, description) = (Text(columns.Code), Text(columns.Barcode), Text(columns.Description));
            var quantity = Number(columns.Quantity);
            var cost = prices ? Number(columns.Cost) : null;
            var amount = prices ? Number(columns.Amount) : null;
            var figures = quantity is not null || cost is not null || amount is not null;
            // An order form lists every product, with 0 or nothing beside those not ordered; a file ends with its totals.
            if ((code ?? barcode ?? description) is not { } first || quantity == 0m || (!figures && !wrong)
                || (quantity is null && IsTotal(row.Fields.FirstOrDefault(f => f.Trim().Length > 0) ?? first)))
            {
                leftOut++;
                continue;
            }

            if (wrong || quantity < 0m || (columns.Quantity is not null && quantity is null))
                unread.Add(row.Line);
            if (barcode is { } printed)
            {
                barcode = Barcode(printed);
                shortened |= barcode is null;
            }

            if (amount is null && quantity is { } q && cost is { } c2)
                amount = Money(q, c2);
            lines.Add(new DocumentLineFields(description, code, quantity, cost, amount, Text(columns.Unit), barcode));
        }

        var notes = new List<string>();
        if (lines.Count > CapturedDocument.MaxLines)
        {
            // All or none: a bill for the first 200 of 350 lines would look right.
            notes.Add($"The file has {lines.Count} products, and a document holds at most {CapturedDocument.MaxLines}, so none were read. Split the file and upload the parts.");
            return new VendorFileLines([], leftOut, notes);
        }

        if (unread.Count > 0)
            notes.Add($"Check the figures from row{(unread.Count == 1 ? "" : "s")} {string.Join(", ", unread.Take(10))}{(unread.Count > 10 ? " and others" : "")} of the file: a number there is missing, below zero or can't be read.");
        if (shortened)
            notes.Add("Some barcodes were left out because the spreadsheet cut them short (like 1.23E+11). Set that column to text in the spreadsheet to keep them.");
        if (leftOut > 0)
            notes.Add($"{leftOut} row{(leftOut == 1 ? " was" : "s were")} left out: totals, rows without a product, or a quantity of zero.");
        if (lines.Count == 0 && leftOut == 0)
            notes.Add("The file has no rows under its headings.");
        return new VendorFileLines(lines, leftOut, notes);
    }

    /// <summary>A barcode as it was before a spreadsheet took it for a number: zeros put back in front when the check digit then fits. Null when digits are lost.</summary>
    public static string? Barcode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var code = text.Trim();
        if (code.EndsWith(".0", StringComparison.Ordinal))
            code = code[..^2];
        if (code.Contains("E+", StringComparison.OrdinalIgnoreCase) && double.TryParse(code, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return null;
        // Eight digits are a whole code of their own (EAN-8).
        return code.Length is >= 9 and <= 11 && code.All(char.IsAsciiDigit) && Barcodes.IsRetail(code.PadLeft(12, '0')) ? code.PadLeft(12, '0') : code;
    }

    /// <summary>
    /// A number as spreadsheets and vendors write it: "1,234.50", "$12.5", "1.234,50", "(3)". With one kind of separator, a comma
    /// before groups of three is for thousands, and a single dot is always the decimal.
    /// </summary>
    public static bool TryNumber(string text, out decimal number)
    {
        ArgumentNullException.ThrowIfNull(text);
        number = 0m;
        var value = new string([.. text.Where(c => !char.IsWhiteSpace(c) && c is not ('$' or '€' or '£' or '¥' or '\''))]);
        var negative = false;
        if (value.StartsWith('(') && value.EndsWith(')') && value.Length > 2)
            (negative, value) = (true, value[1..^1]);
        else if (value.StartsWith('-') || value.EndsWith('-'))
            (negative, value) = (true, value.Trim('-'));
        if (value.Length is 0 or > 40 || !value.Any(char.IsAsciiDigit))
            return false;
        var (dot, comma) = (value.LastIndexOf('.'), value.LastIndexOf(','));
        var decimalMark = dot >= 0 && comma >= 0 ? (dot > comma ? '.' : ',')
            : comma >= 0 ? (IsGrouped(value, ',') ? '.' : ',')
            : value.Count(c => c == '.') > 1 ? ',' : '.';
        var group = decimalMark == '.' ? ',' : '.';
        var plain = value.Replace(group.ToString(), "", StringComparison.Ordinal).Replace(decimalMark, '.');
        if (!decimal.TryParse(plain, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) || parsed > Domain.Common.Money.MaxAmount)
            return false;
        number = negative ? -parsed : parsed;
        return true;
    }

    private static bool IsGrouped(string value, char mark)
    {
        var parts = value.Split(mark);
        return parts[0].Length is >= 1 and <= 3 && parts.Skip(1).All(p => p.Length == 3);
    }

    private static decimal? Money(decimal quantity, decimal cost)
    {
        // Both are within Money.MaxAmount, whose square is past what a decimal holds.
        if (cost != 0m && Math.Abs(quantity) > Domain.Common.Money.MaxAmount / Math.Max(1m, Math.Abs(cost)))
            return null;
        return decimal.Round(quantity * cost, 2, MidpointRounding.AwayFromZero);
    }

    private static bool IsTotal(string text) =>
        Csv.Normalize(text) is var word && (word.StartsWith("total", StringComparison.Ordinal) || word.StartsWith("subtotal", StringComparison.Ordinal) || word.StartsWith("grandtotal", StringComparison.Ordinal));

    private static int HeaderAt(IReadOnlyList<CsvRecord> records)
    {
        var (best, most, widest) = (0, 0, 0);
        for (var i = 0; i < Math.Min(HeaderRows, records.Count); i++)
        {
            var names = records[i].Fields.Select(Csv.Normalize).ToHashSet();
            var known = AllHeadings.Count(h => h.Any(names.Contains));
            if (known > most)
                (best, most) = (i, known);
            if (records[i].Fields.Count > records[widest].Fields.Count)
                widest = i;
        }

        return most >= 2 ? best : widest;
    }
}
