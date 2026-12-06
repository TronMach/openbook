using System.Security.Cryptography;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Domain.Tests;

/// <summary>Checks from customers (L21 K1): the amount in words, whether it agrees with the figures, and the payer's account.</summary>
public class CheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Theory]
    [InlineData("One thousand two hundred thirty-four and 56/100 dollars", "1234.56")]
    [InlineData("ONE HUNDRED TWENTY FIVE AND 50/100 DOLLARS", "125.50")]
    [InlineData("Two hundred and no/100", "200")]
    [InlineData("Seventy-five and xx/100 ****", "75")]
    [InlineData("Twelve hundred fifty and 00/100", "1250")]
    [InlineData("Forty dollars and fifteen cents", "40.15")]
    [InlineData("Three million four thousand and 1/100", "3004000.01")]
    [InlineData("One hundred and twenty only", "120")]
    [InlineData("Fourty and 05 / 100", "40.05")]
    [InlineData("Zero and 99/100", "0.99")]
    public void The_amount_in_words_is_read(string words, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), CheckAmountWords.Parse(words));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Pay to the order of")]
    [InlineData("dollars only")]
    [InlineData("One hundred banana")]
    [InlineData("Ten and 5/100 and 6/100")]
    [InlineData("hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred hundred")]
    [InlineData("One hundred trillion dollars")]
    [InlineData("Sixty and two hundred cents")]
    public void Words_that_are_no_amount_read_as_none(string? words) => Assert.Null(CheckAmountWords.Parse(words));

    [Fact]
    public void What_OpenBook_prints_on_its_own_checks_reads_back_the_same()
    {
        foreach (var amount in new[] { 0.01m, 1m, 19.99m, 100m, 101.10m, 999.99m, 1000m, 1001m, 12_345.67m, 100_000m, 1_000_000.5m, 7_654_321.09m, 99_999_999.99m })
            Assert.Equal(amount, CheckAmountWords.Parse(AmountInWords.ForCheck(amount)));
    }

    [Fact]
    public void Figures_and_words_must_agree_for_the_amount_to_be_kept()
    {
        Assert.Equal((125.50m, (string?)null), CheckAmounts.Agree(125.50m, "One hundred twenty-five and 50/100"));

        var (amount, note) = CheckAmounts.Agree(125.50m, "One hundred fifty-two and 50/100");
        Assert.Null(amount);
        Assert.Contains("125.50", note, StringComparison.Ordinal);
        Assert.Contains("152.50", note, StringComparison.Ordinal);

        // Only one of them, or words that can't be worked out: kept, with a note to check it.
        Assert.Equal(40m, CheckAmounts.Agree(40m, null).Amount);
        Assert.NotNull(CheckAmounts.Agree(40m, null).Note);
        Assert.Equal(40m, CheckAmounts.Agree(40m, "Forty smudge").Amount);
        Assert.NotNull(CheckAmounts.Agree(40m, "Forty smudge").Note);
        Assert.Equal(40m, CheckAmounts.Agree(null, "Forty and 00/100").Amount);
        Assert.Equal(((decimal?)null, (string?)null), CheckAmounts.Agree(null, null));
    }

    [Fact]
    public void The_payers_account_is_kept_only_as_its_last_four_digits_and_a_keyed_hash()
    {
        Assert.Equal("021000021", PayerAccounts.Routing("⑆021000021⑆"));
        Assert.Null(PayerAccounts.Routing("02100002"));
        Assert.Equal("123456789012", PayerAccounts.Account("1234-5678 9012⑈"));
        Assert.Null(PayerAccounts.Account("123"));
        Assert.Null(PayerAccounts.Account("123456789012345678"));
        Assert.Equal("9012", PayerAccounts.Last4("123456789012"));

        var hash = PayerAccounts.Hash(Key, "021000021", "123456789012");
        Assert.True(PayerAccounts.IsHash(hash));
        Assert.DoesNotContain("123456789012", hash, StringComparison.Ordinal);
        // The same account (however it was printed) hashes the same; another account, routing number or key doesn't.
        Assert.Equal(hash, PayerAccounts.Hash(Key, "021 000 021", "1234-5678-9012"));
        Assert.NotEqual(hash, PayerAccounts.Hash(Key, "021000021", "123456789013"));
        Assert.NotEqual(hash, PayerAccounts.Hash(Key, "011000015", "123456789012"));
        Assert.NotEqual(hash, PayerAccounts.Hash(RandomNumberGenerator.GetBytes(32), "021000021", "123456789012"));
        Assert.Throws<ArgumentException>(() => PayerAccounts.Hash(new byte[16], "021000021", "123456789012"));
        Assert.False(PayerAccounts.IsHash("ABC"));
    }

    [Fact]
    public void A_check_whose_amounts_disagree_leaves_the_amount_blank_and_says_so()
    {
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", Now, "owner");
        var hash = PayerAccounts.Hash(Key, "021000021", "123456789012");
        check.ReadCheck(DocumentReadMethods.Claude, null, new CheckFields("Ana Lopez", "1 Elm St, Springfield", "1042", new DateOnly(2026, 12, 1), 125.50m,
            "One hundred fifty-two and 50/100", "Invoice 1007", "First Bank", "021000021", "9012", hash));

        Assert.Null(check.Total);
        Assert.True(check.CheckAmountsDisagree());
        Assert.Contains("don't agree", check.ReadNote, StringComparison.Ordinal);
        Assert.Equal(("Ana Lopez", "1042", 125.50m, "021000021", "9012", hash), (check.Party, check.Number, check.AmountInFigures, check.RoutingNumber, check.PayerAccountLast4, check.PayerAccountHash));
        Assert.Empty(check.Lines);
        Assert.Null(check.Text);

        // A person types the amount.
        check.ReviewCheck(new CheckReview("Ana Lopez", null, "1042", new DateOnly(2026, 12, 1), 152.50m, null, check.AmountInWords, "Invoice 1007", "First Bank", "021000021"));
        Assert.Equal(152.50m, check.Total);
        Assert.Equal(hash, check.PayerAccountHash);
    }

    [Fact]
    public void A_check_whose_amounts_agree_keeps_the_amount_and_refuses_what_a_check_cant_be()
    {
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", Now, "owner");
        check.ReadCheck(DocumentReadMethods.Claude, null, new CheckFields("Ana Lopez", null, "1042", null, 40m, "Forty and 00/100", null, null,
            "not a routing number", "12", "not a hash"));
        Assert.Equal((40m, (string?)null, false), (check.Total, check.ReadNote, check.CheckAmountsDisagree()));
        Assert.Equal(((string?)null, (string?)null, (string?)null), (check.RoutingNumber, check.PayerAccountLast4, check.PayerAccountHash));

        var review = new CheckReview("Ana Lopez", null, "1042", null, 40m, null, null, null, null, null);
        Assert.Equal("check.amount_negative", Assert.Throws<DomainException>(() => check.ReviewCheck(review with { Amount = -1m })).Code);
        Assert.Equal("check.routing_invalid", Assert.Throws<DomainException>(() => check.ReviewCheck(review with { RoutingNumber = "1234" })).Code);
        Assert.Equal("document.amount_invalid", Assert.Throws<DomainException>(() => check.ReviewCheck(review with { Amount = 1.005m })).Code);
        Assert.Equal("document.party_kind", Assert.Throws<DomainException>(() =>
            check.Review(new DocumentReview(null, Guid.NewGuid(), null, null, null, null, null, null, null, null, null, null, []))).Code);

        // The document review keeps a check's own fields and takes no lines.
        check.ReviewCheck(review with { Memo = "Thanks" });
        check.Review(new DocumentReview("Ana L.", null, null, "1043", null, null, null, null, null, null, null, 41m, [new DocumentReviewLine("x", null, 1m, 1m, 1m, null)]));
        Assert.Equal(("Ana L.", "1043", 41m, "Thanks"), (check.Party, check.Number, check.Total, check.Memo));
        Assert.Empty(check.Lines);

        var invoice = CapturedDocument.Create(DocumentKind.VendorInvoice, "invoice.pdf", Now, "owner");
        Assert.Equal("document.wrong_kind", Assert.Throws<DomainException>(() => invoice.ReviewCheck(review)).Code);
        Assert.False(DocumentKinds.IsFromVendor(DocumentKind.CustomerCheck));
        Assert.False(DocumentKinds.HasLines(DocumentKind.CustomerCheck));
    }

    [Theory]
    [InlineData("021000021", true)]   // JPMorgan Chase, New York
    [InlineData("011000015", true)]   // the Federal Reserve Bank of Boston
    [InlineData("021000022", false)]  // one digit off
    [InlineData("000000000", false)]  // sums to zero, but isn't one
    [InlineData("02100002", false)]
    [InlineData("02100002a", false)]
    [InlineData(null, false)]
    public void The_routing_number_checksum_is_ABA_3_7_1(string? routing, bool ok) =>
        Assert.Equal(ok, PayerAccounts.RoutingChecksumOk(routing));

    [Theory]
    [InlineData("1001", "1001")]
    [InlineData("001001", "1001")]
    [InlineData(" No. 1001 ", "1001")]
    [InlineData("0000", "0")]
    [InlineData("abc", "ABC")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void Check_numbers_compare_by_their_digits_without_leading_zeros(string? number, string? key) =>
        Assert.Equal(key, PayerAccounts.NumberKey(number));

    [Fact]
    public void A_check_read_on_this_computer_never_takes_its_amount_and_says_what_it_looked_like()
    {
        foreach (var method in new[] { DocumentReadMethods.Ocr, DocumentReadMethods.Text })
        {
            var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", Now, "owner");
            check.ReadCheck(method, "Read on this computer.", new CheckFields("Ana Lopez", null, "1042", null, 40m, "Forty and 00/100", null, null, null, null, null));
            Assert.Equal(((decimal?)null, (decimal?)40m), (check.Total, check.AmountInFigures));
            Assert.Contains("looked like 40.00", check.ReadNote, StringComparison.Ordinal);
            Assert.EndsWith("Read on this computer.", check.ReadNote, StringComparison.Ordinal);
            Assert.True(CapturedDocument.AmountTypedAfter(check.ReadBy));
        }

        Assert.False(CapturedDocument.AmountTypedAfter(DocumentReadMethods.Claude));
        Assert.False(CapturedDocument.AmountTypedAfter(null));
    }

    [Fact]
    public void A_copy_is_set_aside_with_its_reason_first()
    {
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", Now, "owner");
        check.ReadCheck(DocumentReadMethods.Claude, "Check the date.", CheckFields.Empty);
        check.SetAsideAsCopy(Now, "Already scanned.");
        Assert.Equal((CapturedDocumentStatus.Dismissed, "Already scanned. Check the date."), (check.Status, check.ReadNote));
        Assert.Throws<DomainException>(() => check.SetAsideAsCopy(Now, "Again."));
        check.Restore();
        Assert.Equal(CapturedDocumentStatus.New, check.Status);
    }
}
