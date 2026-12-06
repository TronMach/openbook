using OpenBook.Application.Documents;
using OpenBook.Domain.Documents;
using OpenBook.Infrastructure.Documents;

namespace OpenBook.Integration.Tests;

/// <summary>L21 K6: what a check says when read on this server, without Claude. No database.</summary>
public sealed class CheckTextReadingTests
{
    [Fact]
    public void The_printed_parts_give_the_payer_number_date_figures_words_memo_and_bank()
    {
        var reading = CheckTextReading.Parse(CheckSafeguardTests.Printed, null);

        Assert.Equal(("JOHN Q PUBLIC", "123 Main Street, Springfield, IL 62704"), (reading.Payer, reading.PayerAddress));
        Assert.Equal(("1001", new DateOnly(2026, 12, 1), 150.00m), (reading.Number, reading.Date, reading.AmountInFigures));
        Assert.Equal("One hundred fifty anol OO/1L00 DOLLARS", reading.AmountInWords);
        Assert.Equal(("Invoice 1043", "First National Bank"), (reading.Memo, reading.BankName));
        // Nothing from the printed text is taken as the MICR line.
        Assert.Equal(((string?)null, (string?)null), (reading.RoutingNumber, reading.AccountNumber));
    }

    [Fact]
    public void Other_layouts_labels_and_dates_are_read_and_an_invoice_number_in_the_memo_isnt_the_check_number()
    {
        var reading = CheckTextReading.Parse("""
            ACME HOLDINGS LLC
            PO Box 12, Austin, TX 78701-1234
            Check No. 004521
            December 3, 2026
            PAY ****2,450.75
            Two thousand four hundred fifty and 75/100
            Memo: Invoice No. 1043
            Lone Star Credit Union
            """, null);

        Assert.Equal(("ACME HOLDINGS LLC", "PO Box 12, Austin, TX 78701-1234"), (reading.Payer, reading.PayerAddress));
        Assert.Equal(("004521", new DateOnly(2026, 12, 3), 2450.75m), (reading.Number, reading.Date, reading.AmountInFigures));
        Assert.Equal(("Invoice No. 1043", "Lone Star Credit Union"), (reading.Memo, reading.BankName));
        Assert.Equal("Two thousand four hundred fifty and 75/100", reading.AmountInWords);
    }

    [Theory]
    [InlineData("⑆021000021⑆ 987654321012⑈ 1001", "021000021", "987654321012", "1001")]
    [InlineData("A021000021A 987654321012C 001001", "021000021", "987654321012", "1001")]
    // Business checks put the check number in the auxiliary on-us field first, and dashes in the account.
    [InlineData("⑈004521⑈ ⑆011000015⑆ 12⑉345⑉6789⑈", "011000015", "123456789", "4521")]
    // The bank's amount field ends what's read.
    [InlineData("A021000021A 987654321012C 1001 B0000012550B", "021000021", "987654321012", "1001")]
    [InlineData("noise\nA021000021A 4444C", "021000021", "4444", null)]
    public void The_MICR_line_gives_routing_account_and_check_number(string text, string routing, string? account, string? number)
    {
        var micr = MicrLine.Parse(text);
        Assert.NotNull(micr);
        Assert.Equal((routing, account, number), (micr.Routing, micr.Account, micr.CheckNumber));
        Assert.DoesNotContain(account ?? "-", micr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("021000021 987654321012 1001")]   // no transit symbols: a number is no routing number
    [InlineData("A02100002A 987654321012C")]      // 8 digits
    public void No_routing_number_no_MICR_line(string text) => Assert.Null(MicrLine.Parse(text));

    [Fact]
    public void A_back_is_an_endorsement_without_a_MICR_line_or_payee_and_nothing_read_is_null()
    {
        Assert.Equal(CheckSide.Back, CheckTextReading.Page("ENDORSE HERE\nJohn Smith\nFor deposit only\nDO NOT WRITE, STAMP OR SIGN BELOW THIS LINE", null)!.Side);
        Assert.Equal(CheckSide.Front, CheckTextReading.Page(CheckSafeguardTests.Printed + "\nFor deposit only", null)!.Side);
        Assert.Equal(CheckSide.Front, CheckTextReading.Page(null, "A021000021A 4444C")!.Side);
        Assert.Null(CheckTextReading.Page("  \n ", null));
        Assert.Null(CheckTextReading.Page(null, "garbage"));
    }

    [Fact]
    public async Task On_this_server_a_PDF_with_its_own_text_is_read_and_a_photo_needs_Tesseract()
    {
        var reader = new CheckTextReader(null, Path.Combine(AppContext.BaseDirectory, "micr_e13b.traineddata"));
        Assert.False(reader.CanReadPictures);
        Assert.False(reader.ReadsMicr);

        var text = await reader.ReadAsync("check.pdf", FakeStatementPages.Pdf("JOHN Q PUBLIC 1001\nPAY TO THE ORDER OF Acme $ 150.00"), default);
        Assert.Equal(DocumentReadMethods.Text, text!.Method);
        Assert.Contains("JOHN Q PUBLIC", text.Printed, StringComparison.Ordinal);
        Assert.Null(text.Micr);

        Assert.Null(await reader.ReadAsync("check.jpg", TestChecks.Photo(), default));
        Assert.Null(await reader.ReadAsync("broken.pdf", [1, 2, 3], default));
    }
}
