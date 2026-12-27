using System.Globalization;
using System.IO.Compression;
using System.Text;
using OpenBook.Application.Documents;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure.Documents;
using OpenBook.Infrastructure.Payments;

namespace OpenBook.Integration.Tests;

/// <summary>
/// PDFs of a few kilobytes that unpack to, or draw, far more than any bill: refused before the memory is taken, with a
/// message that says so, while ordinary ones read as before.
/// </summary>
public sealed class UploadedPdfTests
{
    private const string Hello = "BT /F1 12 Tf 10 700 Td (Invoice 1042) Tj ET";

    /// <summary>A one-page PDF drawing <paramref name="content"/>, with the piece /X and the picture /I to draw from it.</summary>
    private static byte[] Pdf(string content, string? piece = null, (string Settings, byte[] Data)? picture = null, (string Settings, byte[] Data)? extra = null)
    {
        static byte[] Packed(string text) => Zip(Encoding.Latin1.GetBytes(text));
        var objects = new List<(string Dictionary, byte[]? Stream)>
        {
            ("/Type/Catalog/Pages 2 0 R", null),
            ("/Type/Pages/Kids[3 0 R]/Count 1", null),
            ("/Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>/XObject<</X 6 0 R/I 7 0 R>>>>", null),
            ("/Filter/FlateDecode", Packed(content)),
            ("/Type/Font/Subtype/Type1/BaseFont/Helvetica", null),
            ("/Type/XObject/Subtype/Form/BBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>/XObject<</X 6 0 R>>>>/Filter/FlateDecode", Packed(piece ?? "")),
            ("/Type/XObject/Subtype/Image" + (picture?.Settings ?? "/Width 1/Height 1/BitsPerComponent 8/ColorSpace/DeviceGray"), picture?.Data ?? [0]),
        };
        if (extra is { } more)
            objects.Add((more.Settings, more.Data));
        using var file = new MemoryStream();
        void Write(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.5\n");
        var places = new List<long>();
        foreach (var (dictionary, stream) in objects)
        {
            places.Add(file.Position);
            Write(string.Create(CultureInfo.InvariantCulture, $"{places.Count} 0 obj\n<<{dictionary}"));
            if (stream is not null)
            {
                Write(string.Create(CultureInfo.InvariantCulture, $"/Length {stream.Length}>>\nstream\n"));
                file.Write(stream);
                Write("\nendstream\nendobj\n");
            }
            else
            {
                Write(">>\nendobj\n");
            }
        }

        var table = file.Position;
        Write(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {places.Count + 1}\n0000000000 65535 f \n"));
        foreach (var place in places)
            Write(string.Create(CultureInfo.InvariantCulture, $"{place:0000000000} 00000 n \n"));
        Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<</Size {places.Count + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF"));
        return file.ToArray();
    }

    private static byte[] Zip(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            zip.Write(data);
        return packed.ToArray();
    }

    private static string Times(string text, int times) => new StringBuilder(text.Length * times).Insert(0, text, times).ToString();

    private static Task<string?> Read(byte[] pdf) => new ReceiptTextExtractor(null).ExtractAsync("bill.pdf", pdf, default);

    public static TheoryData<string> Bombs => ["steps", "long text", "text in hex", "a piece drawn often", "a piece drawing itself"];

    [Theory]
    [MemberData(nameof(Bombs))]
    public async Task A_small_pdf_that_unpacks_to_a_great_deal_is_refused_before_it_takes_the_memory(string kind)
    {
        var pdf = kind switch
        {
            "steps" => Pdf(Times("0 0 m\n", 6_000_000)),
            "long text" => Pdf("BT /F1 12 Tf (" + new string('a', 5_000_000) + ") Tj ET"),
            "text in hex" => Pdf("BT /F1 12 Tf <" + Times("61", 1_000_000) + "> Tj ET"),
            "a piece drawn often" => Pdf(Times("/X Do\n", 100_000), piece: "BT /F1 12 Tf (" + new string('a', 1000) + ") Tj ET"),
            _ => Pdf("/X Do", piece: Hello + " /X Do /X Do"),
        };
        Assert.True(pdf.Length < 100_000, $"{pdf.Length:N0} bytes");

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(DocumentTextNotes.TooLarge, await Read(pdf));
        var statement = Assert.Throws<PdfTooLargeException>(() => new StatementPages(null).Inspect("statement.pdf", pdf));
        Assert.Equal("pdf.too_large", statement.Code);
        Assert.Null(new CheckPages().Picture(pdf));
        Assert.Null(await new CheckTextReader(null, null).ReadAsync("check.pdf", pdf, default));
        var taken = (GC.GetAllocatedBytesForCurrentThread() - before) / 1024 / 1024;
        Assert.True(taken < 200, $"{pdf.Length:N0} bytes took {taken:N0} MB");
    }

    [Fact]
    public async Task Ordinary_pdfs_read_as_before()
    {
        Assert.Contains("Invoice 1042", await Read(Pdf(Hello)), StringComparison.Ordinal);
        // The usual way a letterhead is drawn: a piece of its own, here on every one of a hundred places.
        Assert.Contains("Invoice 1042", await Read(Pdf(Times("1 0 0 1 0 -5 cm /X Do\n", 100), piece: Hello)), StringComparison.Ordinal);
        // A dense page, and a drawing of a few megabytes.
        Assert.Contains("aaa", await Read(Pdf("BT /F1 1 Tf 0 700 Td " + Times("(aaa aaa aaa) Tj 0 -1 Td ", 5_000) + "ET")), StringComparison.Ordinal);
        Assert.Contains("Invoice 1042", await Read(Pdf(Times("0 0 m 10 10 l S\n", 200_000) + Hello)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_scanned_page_is_drawn_and_a_picture_larger_than_its_page_is_left()
    {
        const string settings = "/Width 1000/Height 1000/BitsPerComponent 8/ColorSpace/DeviceRGB/Filter/FlateDecode";
        const string draw = "q 612 0 0 792 0 0 cm /I Do Q";
        Assert.Equal("image/png", new CheckPages().Picture(Pdf(draw, picture: (settings, Zip(new byte[3_000_000]))))?.ContentType);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(new CheckPages().Picture(Pdf(draw, picture: (settings, Zip(new byte[200_000_000])))));
        // A fax picture as large as it says it is, from a few bytes.
        Assert.Null(new CheckPages().Picture(Pdf(draw, picture: ("/Width 1000/Height 1000/BitsPerComponent 1/ImageMask true/Filter/CCITTFaxDecode/DecodeParms<</K -1/Columns 100000/Rows 2000000>>", new byte[60]))));
        var taken = (GC.GetAllocatedBytesForCurrentThread() - before) / 1024 / 1024;
        Assert.True(taken < 250, $"{taken:N0} MB");
    }

    [Fact]
    public void A_file_whose_own_tables_unpack_to_too_much_is_refused_before_its_pages_are_taken_apart()
    {
        var bomb = Pdf(Hello, extra: ("/Type/ObjStm/N 1/First 4/Filter/FlateDecode", Zip(new byte[100_000_000])));
        Assert.Throws<PdfTooLargeException>(() => new CheckPages().Split("checks.pdf", bomb, 30));
        Assert.Throws<PdfTooLargeException>(() => new StatementPages(null).Extract("statement.pdf", bomb, [1]));
        var spelled = Pdf(Hello, extra: ("/Type/Obj#53tm/N 1/First 4/Filter/FlateDecode", Zip(new byte[100_000_000])));
        Assert.Throws<PdfTooLargeException>(() => new CheckPages().Split("checks.pdf", spelled, 30));
        Assert.IsAssignableFrom<DomainException>(new PdfTooLargeException());

        var fine = Pdf(Hello);
        Assert.Same(fine, Assert.Single(new CheckPages().Split("checks.pdf", fine, 30)));
        Assert.NotEmpty(new StatementPages(null).Extract("statement.pdf", fine, [1]));
    }
}
