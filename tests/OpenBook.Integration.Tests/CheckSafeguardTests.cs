using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Documents;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L21 K6: checks read on this computer when Claude isn't there (printed parts only, the MICR line only with its trained
/// data, the amount always typed), the same file or the same check refused as a copy, and the routing number's checksum.
/// </summary>
public sealed class CheckSafeguardTests : IAsyncLifetime
{
    private const string Routing = "021000021";
    private const string Account = "987654321012";

    /// <summary>What Tesseract read off a drawn check, handwriting and all (12/01 was once read as 22/01).</summary>
    public const string Printed = """
        JOHN Q PUBLIC 1001
        123 Main Street
        Springfield, IL 62704
        Date 12/01/2026
        PAY TO THE ORDER OF Acme Supplies $ 150.00
        One hundred fifty anol OO/1L00 DOLLARS
        First National Bank
        MEMO Invoice 1043
        """;

    private readonly LedgerDatabase _db = new();
    private Account _undeposited = null!;
    private Customer _ana = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _undeposited = await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    private async Task SwitchClaudeOnAsync() =>
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));

    private static string Answer(string number = "1042", decimal amount = 125.50m, string account = Account) =>
        JsonSerializer.Serialize(new
        {
            payer = "Ana Lopez",
            payer_address = "1 Elm St, Springfield IL 62704",
            check_number = number,
            date = "2026-01-29",
            amount_figures = amount,
            amount_words = "",
            memo = "",
            bank_name = "First Bank",
            routing_number = $"⑆{Routing}⑆",
            account_number = $"{account}⑈",
        });

    private Task<CapturedDocument> UploadAsync(bool? useClaude = null, string name = "check.jpg") =>
        In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, name, new MemoryStream(TestChecks.Photo()), useClaude));

    private Task<CheckStackUpload> UploadStackAsync(params byte[][] files) =>
        In<DocumentCaptureService, CheckStackUpload>(s => s.UploadChecksAsync([.. files.Select((f, i) => ($"check-{i + 1}.jpg", (Stream)new MemoryStream(f)))], true));

    private Task<CapturedDocument> ReloadAsync(CapturedDocument check) =>
        _db.InDb(db => db.CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id));

    private Task<CustomerPayment> RecordAsync(CapturedDocument check, decimal amount) =>
        In<DocumentConversionService, CustomerPayment>(s => s.RecordPaymentAsync(check.Id,
            new ReceivePaymentCommand(_ana.Id, new DateOnly(2026, 1, 31), _undeposited.Id, [], check.Number, null, amount, PaymentMethod.Check)));

    [Fact]
    public async Task Without_Claude_the_printed_parts_are_read_on_this_computer_and_the_amount_is_left_to_type()
    {
        _db.CheckText.Printed = Printed;

        var check = await UploadAsync();

        Assert.Equal(DocumentReadMethods.Ocr, check.ReadBy);
        Assert.Equal(("JOHN Q PUBLIC", "123 Main Street, Springfield, IL 62704", "1001", new DateOnly(2026, 12, 1)), (check.Party, check.PayerAddress, check.Number, check.Date));
        Assert.Equal(("Invoice 1043", "First National Bank"), (check.Memo, check.BankName));
        // The handwritten amount is shown as read, never taken: a person types it.
        Assert.Equal(150.00m, check.AmountInFigures);
        Assert.Null(check.Total);
        Assert.Contains("type the amount", check.ReadNote, StringComparison.Ordinal);
        // Without trained data for the MICR font, the numbers along the bottom stay blank, and the note says why.
        Assert.Equal(((string?)null, (string?)null, (string?)null), (check.RoutingNumber, check.PayerAccountLast4, check.PayerAccountHash));
        Assert.Contains("MICR", check.ReadNote, StringComparison.Ordinal);
        Assert.Contains("Reading checks with Claude isn't switched on.", check.ReadNote, StringComparison.Ordinal);
        Assert.Null(check.Text);

        // Typed in, the amount is the person's.
        var typed = await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(check.Id, new CheckReviewCommand(new CheckReview(
            check.Party, _ana.Id, check.Number, check.Date, 150m, check.PayerAddress, check.AmountInWords, check.Memo, check.BankName, null))));
        Assert.Equal(150m, typed.Total);
    }

    [Fact]
    public async Task With_E13B_trained_data_the_MICR_line_gives_the_routing_number_and_only_the_last_four_of_the_account()
    {
        _db.CheckText.Printed = Printed;
        _db.CheckText.Micr = $"some noise\nC000123C A{Routing}A {Account}C\n";

        var check = await UploadAsync();

        Assert.Equal((Routing, "1012", "123"), (check.RoutingNumber, check.PayerAccountLast4, check.Number));
        Assert.True(PayerAccounts.IsHash(check.PayerAccountHash));
        Assert.DoesNotContain("MICR", check.ReadNote ?? "", StringComparison.Ordinal);
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().ToListAsync());
        Assert.All(audit, r => Assert.DoesNotContain(Account, (r.Before ?? "") + (r.After ?? ""), StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_Claude_fails_or_is_unticked_the_check_is_read_on_this_computer_and_can_be_read_again_there()
    {
        await SwitchClaudeOnAsync();
        _db.CheckText.Printed = Printed;
        _db.Claude.Failure = "Anthropic couldn't be reached";

        var failed = await UploadAsync();
        Assert.Equal(DocumentReadMethods.Ocr, failed.ReadBy);
        Assert.Contains("Anthropic couldn't be reached", failed.ReadNote, StringComparison.Ordinal);
        Assert.Contains("type the amount", failed.ReadNote, StringComparison.Ordinal);

        _db.Claude.Failure = null;
        var unticked = await UploadAsync(useClaude: false);
        Assert.Equal(DocumentReadMethods.Ocr, unticked.ReadBy);
        Assert.DoesNotContain("Claude", unticked.ReadNote, StringComparison.Ordinal);

        // Read with Claude, then again on this computer: the amount goes back to being typed.
        _db.Claude.CheckAnswer = Answer();
        var read = await In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(unticked.Id, useClaude: true));
        Assert.Equal((DocumentReadMethods.Claude, (decimal?)125.50m), (read.ReadBy, read.Total));
        var again = await In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(unticked.Id, useClaude: false));
        Assert.Equal((DocumentReadMethods.Ocr, (decimal?)null), (again.ReadBy, again.Total));
    }

    [Fact]
    public async Task Nothing_read_on_this_computer_leaves_a_check_to_type_and_a_page_of_several_checks_isnt_read_here()
    {
        var check = await UploadAsync();
        Assert.Null(check.ReadBy);
        Assert.Contains("No OCR program", check.ReadNote, StringComparison.Ordinal);

        // A flatbed page of several checks is told apart only by Claude.
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer();
        static string Boxed(string answer, int top) => answer[..^1] + ",\"box\":{\"left\":20,\"top\":" + top.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"width\":900,\"height\":400}}";
        _db.Claude.CheckPages["flatbed.jpg"] = $$"""{"side":"front","checks":[{{Boxed(Answer("1"), 20)}},{{Boxed(Answer("2", 10m), 520)}}]}""";
        var stack = await In<DocumentCaptureService, CheckStackUpload>(s => s.UploadChecksAsync([("flatbed.jpg", (Stream)new MemoryStream(TestChecks.Photo()))], true));
        Assert.Equal(2, stack.Checks.Count);
        Assert.All(stack.Checks, c => Assert.NotNull(c.Crop));
        Assert.Equal("check.page_has_several", await Refused(() => In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(stack.Checks[0].Id, useClaude: false))));
    }

    [Fact]
    public async Task The_same_check_scanned_again_is_set_aside_and_a_copy_cant_be_recorded()
    {
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer();
        var first = await UploadAsync();

        // Scanned again (another file of the same check): kept, set aside, the first named.
        var again = await UploadStackAsync(TestChecks.Photo());
        Assert.Empty(again.Checks);
        var copy = Assert.Single(again.Copies);
        Assert.Equal(first.Id, copy.First.Id);
        Assert.Equal(CapturedDocumentStatus.Dismissed, copy.SetAside!.Status);
        Assert.Contains("waiting to be recorded", copy.SetAside.ReadNote, StringComparison.Ordinal);
        Assert.Equal(first.Id, Assert.Single((await In<DocumentCaptureService, DocumentDuplicates>(s => s.DuplicatesAsync(copy.SetAside))).SameCheck).Id);

        // Twice in one stack: the second page is the copy of the first.
        _db.Claude.CheckAnswer = Answer("2001", 40m);
        var twice = await UploadStackAsync(TestChecks.Photo(), TestChecks.Photo());
        Assert.Equal("2001", Assert.Single(twice.Checks).Number);
        Assert.Equal(twice.Checks[0].Id, Assert.Single(twice.Copies).First.Id);

        // Put back by a person, the copy still can't be recorded while the first waits; the first can.
        await In<DocumentCaptureService, CapturedDocument>(s => s.RestoreAsync(copy.SetAside.Id));
        Assert.Equal("check.duplicate", await Refused(() => RecordAsync(copy.SetAside, 125.50m)));
        var payment = await RecordAsync(first, 125.50m);

        // Recorded, it stops the copy too (whatever order they were uploaded in), and a third scan is set aside as recorded.
        Assert.Equal("check.duplicate", await Refused(() => RecordAsync(copy.SetAside, 125.50m)));
        _db.Claude.CheckAnswer = Answer();
        var third = Assert.Single((await UploadStackAsync(TestChecks.Photo())).Copies);
        Assert.Contains("already recorded", third.SetAside!.ReadNote, StringComparison.Ordinal);

        // Another amount, number or account is another check.
        _db.Claude.CheckAnswer = Answer(amount: 99m);
        Assert.Single((await UploadStackAsync(TestChecks.Photo())).Checks);
        _db.Claude.CheckAnswer = Answer(number: "1043");
        Assert.Single((await UploadStackAsync(TestChecks.Photo())).Checks);
        _db.Claude.CheckAnswer = Answer(account: "987654321013");
        Assert.Single((await UploadStackAsync(TestChecks.Photo())).Checks);

        // Once the payment is voided, the check may be recorded again (from the copy put back).
        await In<PaymentService, CustomerPayment>(s => s.VoidAsync(payment.Id, "Wrong customer"));
        await RecordAsync(copy.SetAside, 125.50m);
        Assert.Equal(CapturedDocumentStatus.Done, (await ReloadAsync(copy.SetAside)).Status);
    }

    [Fact]
    public async Task A_check_read_on_this_computer_is_caught_as_a_copy_once_its_amount_is_typed()
    {
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer("1001", 150m);
        var scanned = await UploadAsync();
        await RecordAsync(scanned, 150m);

        // The same check photographed again and read here: no amount, so it isn't caught on upload…
        _db.CheckText.Printed = Printed;
        _db.CheckText.Micr = $"A{Routing}A {Account}C 1001";
        var here = await UploadAsync(useClaude: false);
        Assert.Equal(CapturedDocumentStatus.New, here.Status);
        // …but recording it for the amount typed is refused, and the page lists the first once it's typed.
        Assert.Equal("check.duplicate", await Refused(() => RecordAsync(here, 150m)));
        var typed = await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(here.Id, new CheckReviewCommand(new CheckReview(
            here.Party, _ana.Id, here.Number, here.Date, 150m, null, null, null, null, here.RoutingNumber))));
        Assert.Equal(scanned.Id, Assert.Single((await In<DocumentCaptureService, DocumentDuplicates>(s => s.DuplicatesAsync(typed))).SameCheck).Id);
    }

    [Fact]
    public async Task The_same_file_twice_in_one_upload_is_left_out()
    {
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer();
        var photo = TestChecks.Photo();

        var upload = await UploadStackAsync(photo, photo);

        Assert.Single(upload.Checks);
        Assert.Contains("in this upload already", Assert.Single(upload.Refused), StringComparison.Ordinal);
    }
}
