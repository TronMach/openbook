using ClosedXML.Excel;
using OpenBook.Application.Import;
using OpenBook.Domain.Common;
using OpenBook.Integration.Tests.Fuzz;

namespace OpenBook.Integration.Tests;

/// <summary>Excel workbooks read as the CSV text the list imports take (<see cref="ExcelFiles"/>).</summary>
public class ExcelFilesTests
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void The_first_sheet_that_isnt_hidden_is_read_with_texts_numbers_and_dates()
    {
        var records = Csv.Parse(ExcelFiles.TextOf(Seeds.Workbook()));

        Assert.Equal(3, records.Count);
        Assert.Equal(["Customer", "Email", "Terms", "Since", "Limit", "Notes"], records[0].Fields);
        // Runs joined without the phonetic guide; a date; a number without what the binary form added; a formula's
        // stored text with its line break and quotes.
        Assert.Equal(["Acme Tools, Inc.", "ap@acme.example", "Net 30", "2026-01-01", "3300", "Line one\nsaid \"hi\""], records[1].Fields);
        // The skipped row keeps this one on line 4 (the note's line break moved it one down); an error cell is empty.
        Assert.Equal(["Globex", "", "", "2023-03-15 12:00:00", "TRUE"], records[2].Fields);
        Assert.Equal(5, records[2].Line);
    }

    [Fact]
    public void A_workbook_written_by_a_spreadsheet_library_reads_the_same_as_its_csv()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Vendors");
        sheet.Cell("A1").Value = "Vendor";
        sheet.Cell("B1").Value = "Phone";
        sheet.Cell("C1").Value = "Balance";
        sheet.Cell("D1").Value = "As of";
        sheet.Cell("A2").Value = "Café Ünïcode; \"The Best\"";
        sheet.Cell("B2").Value = "  555 0100";
        sheet.Cell("C2").Value = 1234.56m;
        sheet.Cell("D2").Value = new DateTime(2026, 12, 13);
        sheet.Cell("A3").Value = "Second, Ltd.";
        sheet.Cell("C3").Value = 0.1 + 0.2;
        using var file = new MemoryStream();
        workbook.SaveAs(file);

        var records = Csv.Parse(ExcelFiles.TextOf(file.ToArray()));

        Assert.Equal(["Vendor", "Phone", "Balance", "As of"], records[0].Fields);
        Assert.Equal(["Café Ünïcode; \"The Best\"", "  555 0100", "1234.56", "2026-12-13"], records[1].Fields);
        Assert.Equal(["Second, Ltd.", "", "0.3"], records[2].Fields);
    }

    [Fact]
    public void Text_files_pass_through_and_other_files_are_refused_with_a_message()
    {
        Assert.Equal("Name,Email\nAcme,a@b.example\n", ExcelFiles.TextOf("Name,Email\nAcme,a@b.example\n"u8.ToArray()));

        // An .xls file, or a workbook saved with a password.
        var old = Assert.Throws<DomainException>(() => ExcelFiles.TextOf([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]));
        Assert.Equal("excel.old_format", old.Code);

        // A zip that isn't a workbook, and a workbook cut short.
        Assert.Equal("excel.unreadable", Assert.Throws<DomainException>(() => ExcelFiles.TextOf([(byte)'P', (byte)'K', 3, 4, 0, 0, 0, 0])).Code);
        var whole = Seeds.Workbook();
        Assert.Equal("excel.unreadable", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(whole[..(whole.Length / 2)])).Code);
        // A document type declaration, which could pull in other files or grow without end, is never read.
        var declared = Seeds.Workbook(sheet: $"<!DOCTYPE x [<!ENTITY a \"aaaa\">]><worksheet xmlns=\"{Main}\"><sheetData><row><c t=\"inlineStr\"><is><t>&a;</t></is></c></row></sheetData></worksheet>");
        Assert.Equal("excel.unreadable", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(declared)).Code);
    }

    [Fact]
    public void A_cell_in_very_many_pieces_is_read_without_delay()
    {
        // Joined one by one, each a copy of all before it, these took half a minute of the processor.
        var pieces = string.Concat(Enumerable.Repeat("<![CDATA[a]]>", 300_000));
        var before = Environment.CpuUsage.TotalTime;

        var text = ExcelFiles.TextOf(Seeds.Workbook(sheet: $"<worksheet xmlns=\"{Main}\"><sheetData><row><c t=\"str\"><v>{pieces}</v></c></row></sheetData></worksheet>"));

        Assert.Equal(300_000, text.Length);
        Assert.True((Environment.CpuUsage.TotalTime - before).TotalSeconds < 10);
    }

    [Fact]
    public void A_small_file_cant_unpack_into_a_huge_one()
    {
        // Every cell pointing at one long shared text: a few kilobytes packed, gigabytes if it were written out.
        var longText = new string('x', 200_000);
        var cells = string.Concat(Enumerable.Range(0, 200).Select(_ => "<c t=\"s\"><v>0</v></c>"));
        var rows = string.Concat(Enumerable.Range(0, 2_000).Select(_ => $"<row>{cells}</row>"));
        var pointing = Seeds.Workbook(
            sheet: $"<worksheet xmlns=\"{Main}\"><sheetData>{rows}</sheetData></worksheet>",
            sharedStrings: $"<sst xmlns=\"{Main}\"><si><t>{longText}</t></si></sst>");
        Assert.True(pointing.Length < 100_000);
        Assert.Equal("excel.too_large", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(pointing)).Code);

        // A part that unpacks past the limit is stopped while it's read, not after.
        var filler = new string(' ', 1024 * 1024);
        var padded = Seeds.Workbook(sheet: $"<worksheet xmlns=\"{Main}\"><sheetData>{string.Concat(Enumerable.Repeat(filler, 30))}</sheetData></worksheet>");
        Assert.True(padded.Length < 200_000);
        Assert.Equal("excel.too_large", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(padded)).Code);

        // Rows and columns beyond what a list has.
        var far = Seeds.Workbook(sheet: $"<worksheet xmlns=\"{Main}\"><sheetData><row r=\"1048576\"><c r=\"A1048576\"><v>1</v></c></row></sheetData></worksheet>");
        Assert.Equal("excel.too_large", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(far)).Code);
        var wide = Seeds.Workbook(sheet: $"<worksheet xmlns=\"{Main}\"><sheetData><row r=\"1\"><c r=\"XFD1\"><v>1</v></c></row></sheetData></worksheet>");
        Assert.Equal("excel.too_large", Assert.Throws<DomainException>(() => ExcelFiles.TextOf(wide)).Code);
    }
}
