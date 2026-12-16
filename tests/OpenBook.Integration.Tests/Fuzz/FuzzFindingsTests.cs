using System.Text;
using OpenBook.Application.Banking;
using OpenBook.Application.Channels;
using OpenBook.Application.Import;
using OpenBook.Application.Import.Migration;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Integration.Tests.Fuzz;

/// <summary>What the fuzzer found (2026-11-12), each kept as a plain test of the input that broke it. No database.</summary>
public sealed class FuzzFindingsTests
{
    private static void ReadsOrRefuses(Action read)
    {
        var error = Record.Exception(read);
        Assert.True(error is null or DomainException, $"{error?.GetType().Name}: {error?.Message}");
    }

    [Fact]
    public void A_bank_feed_time_beyond_any_date_is_unreadable_not_a_crash()
    {
        // FromUnixTimeSeconds threw ArgumentOutOfRangeException, failing the whole sync.
        const string json = """
            {"errors": [], "accounts": [{"org": {"name": "Bank"}, "id": "A1", "name": "Checking", "currency": "USD", "balance": "10.00",
              "balance-date": 177236644294967296,
              "transactions": [{"id": "T1", "posted": 253402300799, "amount": "-5.00", "description": "Coffee"}]}]}
            """;
        ReadsOrRefuses(() => SimpleFin.Parse(json, TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland")));
    }

    [Fact]
    public void A_huge_quantity_or_price_in_an_orders_report_is_unreadable()
    {
        // price × quantity overflowed decimal.
        const string orders =
            "amazon-order-id\tpurchase-date\torder-status\tproduct-name\tsku\tquantity\titem-price\titem-tax\tshipping-price\tship-state\n" +
            "113-1\t2026-03-02T10:00:00+00:00\tShipped\tBlue mug\tMUG-1\t99999999999999999999\t80.00\t6.80\t5.00\tWA\n" +
            "113-2\t2026-03-02T10:00:00+00:00\tShipped\tRed mug\tMUG-2\t2\t\t\t\tWA\n";
        ReadsOrRefuses(() => ChannelOrderReports.Read(ChannelKind.Amazon, orders));
        var etsy = "Sale Date,Item Name,Quantity,Price,Discount Amount,Order Shipping,Order Sales Tax,Ship State,Order ID,SKU\n" +
            "03/02/26,Blue mug,1,40.00,0,6.00,3.20,NY,900,MUG-1\n" +
            "03/02/26,Red mug,2,79228162514264337593543950335,4294967296,6.00,3.20,NY,900,MUG-2\n";
        ReadsOrRefuses(() => ChannelOrderReports.Read(ChannelKind.Etsy, etsy));
    }

    [Fact]
    public void Payout_reports_with_absurd_amounts_are_refused_or_read_not_crashed()
    {
        // Sums of the report's lines overflowed decimal.
        var etsy = "Date,Type,Title,Info,Currency,Amount,Fees & Taxes,Net,Tax Details\n" +
            string.Concat(Enumerable.Repeat("\"March 2, 2026\",Sale,Payment,Order #1,USD,$79228162514264337593543950335.00,--,$79228162514264337593543950335.00,--\n", 3));
        ReadsOrRefuses(() => ChannelReports.Read(ChannelKind.Etsy, etsy));
        var general = "Transaction Date,Type,Order,Payout Status,Payout Date,Payout ID,Amount,Fee,Net\n" +
            "2026-03-02,charge,#1,paid,2026-03-04,778,99999999999999999999999999.00,1.00,99999999999999999999999998.00\n" +
            "2026-03-02,charge,#2,paid,2026-03-04,778,99999999999999999999999999.00,1.00,99999999999999999999999998.00\n";
        ReadsOrRefuses(() => ChannelReports.Read(ChannelKind.Shopify, general, "payouts.csv"));
    }

    [Theory]
    [InlineData("99,999,999,999,999.99", true)]
    [InlineData("100,000,000,000,000.00", false)]
    [InlineData("-99999999999999999999999.00", false)]
    public void Statement_amounts_stop_at_what_the_books_can_hold(string text, bool readable)
    {
        Assert.Equal(readable, StatementValues.TryParseAmount(text, out var amount));
        Assert.True(Math.Abs(amount) <= Money.MaxAmount);
    }

    [Fact]
    public void A_quickbooks_online_property_with_no_name_is_passed_over()
    {
        // property.Name[0] on "" threw IndexOutOfRangeException, which the readers' safety net doesn't turn into a message.
        const string json = """[{"": [{"a": 1}], "QueryResponse": {"Customer": [{"DisplayName": "Bo's Bakery"}]}}]""";
        var data = MigrationReaders.Read(MigrationSource.QuickBooksOnline, Encoding.UTF8.GetBytes(json), "USD");
        Assert.Equal("Bo's Bakery", Assert.Single(data.Customers).Details.DisplayName);
    }

    [Fact]
    public void Numbers_no_document_holds_are_read_as_words()
    {
        // quantity × price, or amount ÷ a tiny price, overflowed decimal.
        const string text = """
            INVOICE INV-1
            Widget  0.0000000000000000000000000001  99999999999999999999999999.00  5.00
            Gadget  99999999999999999999  99999999999999999999.00  1.00
            Copy paper  10  4.25  42.50
            Total due 42.50
            """;
        var fields = DocumentParser.Parse(text, DocumentKind.VendorInvoice, []);
        Assert.Contains(fields.Lines, l => l is { Quantity: 10m, UnitPrice: 4.25m, Amount: 42.50m });
    }

    [Fact]
    public void A_settlement_paid_in_the_calendars_last_month_still_reads_its_month_and_day_dates()
    {
        // Found 2026-12-13 at 1,500 cases: "31 days after the pay date" threw ArgumentOutOfRangeException past the calendar's end.
        var paid = new DateOnly(9999, 12, 20);
        Assert.Equal(new DateOnly(9999, 7, 13), OpenBook.Application.Settlements.SettlementReader.ParseDate("0713", DateOrder.MonthFirst, paid));
        Assert.Equal(new DateOnly(9999, 12, 31), OpenBook.Application.Settlements.SettlementReader.ParseDate("1231", DateOrder.MonthFirst, paid));
        // An ordinary pay date keeps its rule: more than a month ahead means last year.
        Assert.Equal(new DateOnly(2025, 11, 2), OpenBook.Application.Settlements.SettlementReader.ParseDate("1102", DateOrder.MonthFirst, new DateOnly(2026, 7, 17)));
    }

    [Fact]
    public void A_check_number_too_long_to_be_one_is_left_out_of_the_bottom_line()
    {
        // Found 2026-12-13 at 1,500 cases: the field before the routing number holds up to 15 digits, and a 12-digit misread came out as the check number.
        var misread = OpenBook.Application.Documents.MicrLine.Parse("⑈002026-02-301042⑈ ⑆021000021⑆ 987654321012⑈");
        Assert.NotNull(misread);
        Assert.Equal("021000021", misread.Routing);
        Assert.Equal("987654321012", misread.Account);
        Assert.Null(misread.CheckNumber);
        // A business check's own number is still read from that field.
        Assert.Equal("1042", OpenBook.Application.Documents.MicrLine.Parse("⑈001042⑈ ⑆021000021⑆ 987654321012⑈")?.CheckNumber);
    }

    [Fact]
    public void What_cloudflared_writes_is_read_quickly_and_a_damaged_sign_in_file_is_refused()
    {
        // Found 2026-12-16 at 300 cases: a 4 MB line without spaces took seconds, a name being looked for before each place
        // in it; only the end of what it says is read now.
        var long_ = new string('J', 4_000_000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(OpenBook.Web.Hosting.Outside.Cloudflared.ParseRoute(long_ + " is already configured to route to your tunnel").Name);
        Assert.InRange(OpenBook.Web.Hosting.Outside.Cloudflared.LastWords(long_).Length, 1, 301);
        Assert.Null(OpenBook.Web.Hosting.Outside.Cloudflared.LoginPage(long_));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        // Found 2026-12-16 at 5,000 cases: a token block that isn't UTF-8 threw InvalidOperationException.
        var notText = "-----BEGIN ARGO TUNNEL TOKEN-----\n" + Convert.ToBase64String([(byte)'{', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)':', (byte)'1', (byte)'}']) + "\n-----END ARGO TUNNEL TOKEN-----";
        Assert.Null(OpenBook.Web.Hosting.Outside.Cloudflared.ParseSignIn(notText, "cert.pem"));
    }
}
