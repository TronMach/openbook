using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Attachments;
using OpenBook.Application.Documents;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Documents;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A stack of checks (L21 K4): several files in one upload, a scanner's feeder PDF read a page at a time, several checks on
/// a flatbed page each its own with its crop, backs joining their fronts, and the review list's totals.
/// </summary>
public sealed class CheckStackTests : IAsyncLifetime
{
    private static byte[] Photo => TestChecks.Photo();

    private readonly LedgerDatabase _db = new();
    private Customer _ana = null!;
    private Customer _ben = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
        _ben = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ben Ortiz")));
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    /// <summary>A PDF of blank pages, as a scanner's feeder gives (what each page holds is the fake reader's answer for it).</summary>
    private static byte[] Pdf(int pages)
    {
        using var document = new PdfSharp.Pdf.PdfDocument();
        for (var i = 0; i < pages; i++)
            document.AddPage();
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static string Check(string payer, string number, decimal amount, int[]? box = null) => JsonSerializer.Serialize(new
    {
        payer,
        payer_address = "",
        check_number = number,
        date = "2026-01-29",
        amount_figures = amount,
        amount_words = "",
        memo = "",
        bank_name = "First Bank",
        routing_number = "⑆021000021⑆",
        account_number = $"98765{number}⑈",
        box = box is null ? null : new { left = box[0], top = box[1], width = box[2], height = box[3] },
    });

    private static string Page(string side, params string[] checks) => $$"""{"side":"{{side}}","checks":[{{string.Join(",", checks)}}]}""";

    private Task<CheckStackUpload> UploadAsync(bool? claude, params (string Name, byte[] Content)[] files) =>
        In<DocumentCaptureService, CheckStackUpload>(s => s.UploadChecksAsync([.. files.Select(f => (f.Name, (Stream)new MemoryStream(f.Content)))], claude));

    private Task<IReadOnlyList<OpenBook.Domain.Attachments.Attachment>> FilesOf(CapturedDocument document) =>
        In<AttachmentService, IReadOnlyList<OpenBook.Domain.Attachments.Attachment>>(s => s.ListAsync(DocumentCaptureService.EntityType, document.Id));

    // A flatbed page of three checks, given out of order: Ben's at the bottom, then Ana's two side by side at the top.
    private void ThreeOnAPage(string name = "flatbed.jpg") =>
        _db.Claude.CheckPages[name] = Page("front",
            Check("Ben Ortiz", "2001", 250m, [50, 560, 900, 400]),
            Check("Ana Lopez", "1002", 40m, [520, 40, 450, 420]),
            Check("Ana Lopez", "1001", 100m, [30, 50, 460, 410]));

    [Fact]
    public async Task A_feeder_pdf_is_read_a_page_at_a_time_and_a_back_joins_the_check_before_it()
    {
        _db.Claude.CheckPages["feeder-page-1.pdf"] = Page("front", Check("Ana Lopez", "1001", 100m));
        _db.Claude.CheckPages["feeder-page-2.pdf"] = Page("back");
        _db.Claude.CheckPages["feeder-page-3.pdf"] = Page("blank");
        _db.Claude.CheckPages["feeder-page-4.pdf"] = Page("front", Check("Ben Ortiz", "2001", 250m));

        var upload = await UploadAsync(true, ("feeder.pdf", Pdf(4)));

        Assert.Equal(["feeder-page-1.pdf", "feeder-page-2.pdf", "feeder-page-3.pdf", "feeder-page-4.pdf"], _db.Claude.Calls.Select(c => c.FileName).Order());
        Assert.Equal(2, upload.Checks.Count);
        Assert.Empty(upload.SetAside);
        Assert.Empty(upload.Refused);
        Assert.Equal("A blank page was left out (feeder.pdf, page 3).", Assert.Single(upload.Notes));
        var (ana, ben) = (upload.Checks[0], upload.Checks[1]);
        Assert.Equal(("feeder-page-1.pdf", 1, 1, (int?)null, _ana.Id, 100m, true), (ana.FileName, ana.StackIndex, ana.Page, ana.Position, ana.CustomerId, ana.Total, ana.HasBack));
        Assert.Equal(("feeder-page-4.pdf", 2, 4, _ben.Id, 250m, false), (ben.FileName, ben.StackIndex, ben.Page, ben.CustomerId, ben.Total, ben.HasBack));
        Assert.Equal(upload.StackId, ana.StackId);
        Assert.Equal(upload.StackId, ben.StackId);
        // Each keeps the whole file's hash; its own page is attached, and the back after the front.
        Assert.Equal(ana.FileHash, ben.FileHash);
        Assert.Equal(["feeder-page-1.pdf", "feeder-page-2.pdf"], (await FilesOf(ana)).Select(f => f.FileName));
        Assert.Equal(["feeder-page-4.pdf"], (await FilesOf(ben)).Select(f => f.FileName));
        var page = await In<AttachmentService, byte[]?>(async s => await s.GetContentAsync((await FilesOf(ben))[0].Id));
        using (var pdf = UglyToad.PdfPig.PdfDocument.Open(page!))
            Assert.Equal(1, pdf.NumberOfPages);
    }

    [Fact]
    public async Task Several_checks_on_a_flatbed_page_are_each_their_own_with_their_crop_on_the_whole_page()
    {
        ThreeOnAPage();

        var photo = Photo;
        var upload = await UploadAsync(true, ("flatbed.jpg", photo));

        Assert.Single(_db.Claude.Calls);
        Assert.Equal(["1001", "1002", "2001"], upload.Checks.Select(c => c.Number));
        Assert.Equal([1, 2, 3], upload.Checks.Select(c => c.Position ?? 0));
        Assert.Equal([1, 2, 3], upload.Checks.Select(c => c.StackIndex ?? 0));
        Assert.All(upload.Checks, c => Assert.Null(c.Page));
        Assert.Equal([new CheckCrop(30, 50, 460, 410), new CheckCrop(520, 40, 450, 420), new CheckCrop(50, 560, 900, 400)], upload.Checks.Select(c => c.Crop));
        Assert.Equal([_ana.Id, _ana.Id, _ben.Id], upload.Checks.Select(c => c.CustomerId));
        // The file stays whole: each check shows the page it was on, crop drawn.
        foreach (var check in upload.Checks)
        {
            var file = Assert.Single(await FilesOf(check));
            Assert.Equal(photo, await In<AttachmentService, byte[]?>(s => s.GetContentAsync(file.Id)));
        }
    }

    [Fact]
    public async Task A_back_with_no_front_before_it_is_set_aside_and_never_recorded()
    {
        _db.Claude.CheckPages["back.jpg"] = Page("back");
        _db.Claude.CheckPages["front.jpg"] = Page("front", Check("Ana Lopez", "1001", 100m));
        _db.Claude.CheckPages["back2.jpg"] = Page("back");
        _db.Claude.CheckPages["back3.jpg"] = Page("back");

        var upload = await UploadAsync(true, ("back.jpg", Photo), ("front.jpg", Photo), ("back2.jpg", Photo), ("back3.jpg", [.. Photo, 9]));

        var front = Assert.Single(upload.Checks);
        Assert.Equal((2, true), (front.StackIndex, front.HasBack));
        // The first back has nothing before it, and the last one's front already has its back.
        Assert.Equal(["back.jpg", "back3.jpg"], upload.SetAside.Select(d => d.FileName));
        Assert.All(upload.SetAside, d => Assert.Equal((CapturedDocumentStatus.Dismissed, true), (d.Status, d.BackOnly)));
        Assert.Contains("set aside", upload.SetAside[0].ReadNote, StringComparison.Ordinal);
        Assert.Equal(2, upload.Notes.Count);
        Assert.Contains("back.jpg: the back of a check with no front before it", upload.Notes[0], StringComparison.Ordinal);

        // Put back by a person, it's a check to fill in.
        var restored = await In<DocumentCaptureService, CapturedDocument>(s => s.RestoreAsync(upload.SetAside[0].Id));
        Assert.Equal((CapturedDocumentStatus.New, false), (restored.Status, restored.BackOnly));
    }

    [Fact]
    public async Task The_same_stack_uploaded_again_is_refused_until_its_checks_are_dismissed_and_then_shows_each_earlier_one()
    {
        ThreeOnAPage();
        var photo = Photo;
        var first = await UploadAsync(true, ("flatbed.jpg", photo));
        // A stack's own checks share its file but aren't copies of each other.
        foreach (var check in first.Checks)
            Assert.False((await In<DocumentCaptureService, DocumentDuplicates>(s => s.DuplicatesAsync(check))).Any);

        // The same file again (L21 K6): refused, nothing made, the first check named; the API refuses it outright.
        var again = await UploadAsync(true, ("flatbed.jpg", photo));
        Assert.Empty(again.Checks);
        Assert.Equal(first.Checks[0].Id, Assert.Single(again.Copies).First.Id);
        Assert.Contains("uploaded before", Assert.Single(again.Refused), StringComparison.Ordinal);
        Assert.Equal("check.duplicate_file", (await Assert.ThrowsAsync<DomainException>(() => In<DocumentCaptureService, CapturedDocument>(s =>
            s.UploadAsync(DocumentKind.CustomerCheck, "flatbed.jpg", new MemoryStream(photo), true)))).Code);

        // Once every check made from it is dismissed it may come again, each check showing its earlier self.
        foreach (var check in first.Checks)
            await In<DocumentCaptureService, CapturedDocument>(s => s.DismissAsync(check.Id));
        var third = await UploadAsync(true, ("flatbed.jpg", photo));
        Assert.Equal(3, third.Checks.Count);
        for (var i = 0; i < 3; i++)
        {
            var duplicates = await In<DocumentCaptureService, DocumentDuplicates>(s => s.DuplicatesAsync(third.Checks[i]));
            Assert.Equal(first.Checks[i].Id, Assert.Single(duplicates.SameFile).Id);
        }
    }

    [Fact]
    public async Task Files_keep_their_order_and_one_refused_doesnt_stop_the_others()
    {
        _db.Claude.CheckPages["a.jpg"] = Page("front", Check("Ana Lopez", "1001", 100m));
        _db.Claude.CheckPages["b.jpg"] = Page("front", Check("Ben Ortiz", "2001", 250m));

        var upload = await UploadAsync(true, ("a.jpg", Photo), ("run.exe", [1, 2, 3]), ("b.jpg", [.. Photo, 4]));

        Assert.Equal(["a.jpg", "b.jpg"], upload.Checks.Select(c => c.FileName));
        Assert.Equal([1, 2], upload.Checks.Select(c => c.StackIndex ?? 0));
        Assert.StartsWith("run.exe: ", Assert.Single(upload.Refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_Claude_each_page_is_a_check_to_type()
    {
        var upload = await UploadAsync(false, ("feeder.pdf", Pdf(3)));

        Assert.Empty(_db.Claude.Calls);
        Assert.Equal([1, 2, 3], upload.Checks.Select(c => c.Page ?? 0));
        Assert.All(upload.Checks, c => Assert.Null(c.ReadBy));
        // Read on this computer instead (L21 K6), which has nothing to read them with here.
        Assert.All(upload.Checks, c => Assert.Contains("Fill in the fields from the check", c.ReadNote, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pdf_of_too_many_pages_is_refused_to_be_split()
    {
        var upload = await UploadAsync(true, ("big.pdf", Pdf(DocumentCaptureService.MaxStackPages + 1)));
        Assert.Empty(upload.Checks);
        Assert.Contains("at most 30 pages", Assert.Single(upload.Refused), StringComparison.Ordinal);

        var code = (await Assert.ThrowsAsync<DomainException>(() => In<DocumentCaptureService, CapturedDocument>(s =>
            s.UploadAsync(DocumentKind.CustomerCheck, "big.pdf", new MemoryStream(Pdf(DocumentCaptureService.MaxStackPages + 1)), true)))).Code;
        Assert.Equal("check.too_many_pages", code);
        Assert.Equal(0, await _db.InDb(db => db.CapturedDocuments.CountAsync()));
    }

    [Fact]
    public async Task One_file_from_the_api_answers_with_its_first_check_and_a_blank_one_is_refused()
    {
        ThreeOnAPage("three.jpg");
        var first = await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, "three.jpg", new MemoryStream(Photo), true));
        Assert.Equal(("1001", 1), (first.Number, first.Position));
        Assert.Equal(3, await _db.InDb(db => db.CapturedDocuments.CountAsync(d => d.StackId == first.StackId)));

        _db.Claude.CheckPages["blank.jpg"] = Page("blank");
        var code = (await Assert.ThrowsAsync<DomainException>(() => In<DocumentCaptureService, CapturedDocument>(s =>
            s.UploadAsync(DocumentKind.CustomerCheck, "blank.jpg", new MemoryStream([.. Photo, 5]), true)))).Code;
        Assert.Equal("check.nothing_found", code);
    }

    [Fact]
    public async Task Reading_a_flatbed_check_again_takes_the_check_under_its_crop()
    {
        ThreeOnAPage();
        var upload = await UploadAsync(true, ("flatbed.jpg", Photo));
        _db.Claude.CheckPages["flatbed.jpg"] = Page("front",
            Check("Ana Lopez", "1001", 100m, [28, 52, 462, 405]),
            Check("Ana Lopez", "1002", 45m, [515, 45, 455, 415]),
            Check("Ben Ortiz", "2001", 250m, [55, 555, 895, 405]));

        var read = await In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(upload.Checks[1].Id, true));

        Assert.Equal(("1002", 45m, 2), (read.Number, read.Total, read.Position));
    }

    [Fact]
    public async Task The_review_list_weighs_what_was_read_against_what_was_recorded()
    {
        var undeposited = await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        _db.Claude.CheckPages["two.jpg"] = Page("front", Check("Ana Lopez", "1001", 100m, [0, 0, 1000, 480]), Check("Ben Ortiz", "2001", 250m, [0, 500, 1000, 480]));
        var upload = await UploadAsync(true, ("two.jpg", Photo));
        var (ana, ben) = (upload.Checks[0], upload.Checks[1]);

        var stack = (await In<CheckStackService, CheckStackReview?>(s => s.GetAsync(upload.StackId)))!;
        Assert.Equal((350m, 0m, 350m, ana.Id), (stack.ReadTotal, stack.RecordedTotal, stack.WaitingTotal, stack.Next?.Id));
        Assert.Equal(ben.Id, stack.NextAfter(ana.Id)?.Id);
        Assert.Equal(ana.Id, stack.NextAfter(ben.Id)?.Id);

        // Ana's check is recorded for less than it was read as (the person typed 90.00 on the form).
        await In<DocumentConversionService, CustomerPayment>(s => s.RecordPaymentAsync(ana.Id,
            new ReceivePaymentCommand(_ana.Id, new DateOnly(2026, 1, 31), undeposited.Id, [], "1001", null, 90m, PaymentMethod.Check)));

        stack = (await In<CheckStackService, CheckStackReview?>(s => s.GetAsync(upload.StackId)))!;
        Assert.Equal((350m, 90m, 100m, 250m), (stack.ReadTotal, stack.RecordedTotal, stack.RecordedReadTotal, stack.WaitingTotal));
        Assert.Equal((1, 1), (stack.Recorded.Count(), stack.Waiting.Count()));
        Assert.Equal(ben.Id, stack.Next?.Id);
        Assert.Null(stack.NextAfter(ben.Id));
        // The check's page steps to the next of its upload.
        Assert.Null(await In<DocumentCaptureService, CapturedDocument?>(s => s.NextWaitingAsync(ben.Id)));

        var recent = Assert.Single(await In<CheckStackService, IReadOnlyList<CheckStackSummary>>(s => s.RecentAsync()));
        Assert.Equal((upload.StackId, 2, 1), (recent.Id, recent.Checks, recent.Waiting));
    }

    [Fact]
    public void A_page_answer_is_parsed_in_reading_order_with_its_positions_bounded()
    {
        var page = CheckPageReading.Parse(Page("front",
            Check("C", "3", 3m),
            Check("B", "2", 2m, [600, 30, 900, 400]),
            Check("A", "1", 1m, [-40, 20, 500, 400])));
        Assert.Equal(CheckSide.Front, page.Side);
        Assert.Equal(["1", "2", "3"], page.Checks.Select(c => c.Reading.Number));
        Assert.Equal([new CheckCrop(0, 20, 460, 400), new CheckCrop(600, 30, 400, 400), null], page.Checks.Select(c => c.Crop));
        // The account number stays in the reading for the service to hash, and never in its text.
        Assert.Equal("987651", page.Checks[0].Reading.AccountNumber);
        Assert.DoesNotContain("987651", page.ToString(), StringComparison.Ordinal);

        Assert.Empty(CheckPageReading.Parse(Page("back", Check("A", "1", 1m))).Checks);
        Assert.Equal(CheckSide.Back, CheckPageReading.Parse(Page("back")).Side);
        Assert.Equal(CheckSide.Blank, CheckPageReading.Parse(Page("BLANK")).Side);
        Assert.Equal(CheckSide.Other, CheckPageReading.Parse(Page("front")).Side);
        Assert.Equal(CheckSide.Other, CheckPageReading.Parse(Page("sideways", Check("A", "1", 1m))).Side);
        Assert.Equal(CheckPageReading.MaxChecks, CheckPageReading.Parse(Page("front", [.. Enumerable.Range(0, 20).Select(i => Check("A", $"{i}", 1m))])).Checks.Count);
        Assert.Throws<DocumentReadException>(() => CheckPageReading.Parse("[1,2]"));
        Assert.Throws<DocumentReadException>(() => CheckPageReading.Parse("{\"side\":"));
    }

    [Fact]
    public void A_feeder_pdf_is_taken_apart_and_a_scanned_page_gives_its_picture()
    {
        var pages = new CheckPages();
        var split = pages.Split("feeder.pdf", Pdf(3), 30);
        Assert.Equal(3, split.Count);
        Assert.All(split, p => { using var pdf = UglyToad.PdfPig.PdfDocument.Open(p); Assert.Equal(1, pdf.NumberOfPages); });
        var photo = Photo;
        Assert.Same(photo, Assert.Single(pages.Split("check.jpg", photo, 30)));
        Assert.Single(pages.Split("broken.pdf", [1, 2, 3], 30));

        Assert.Null(pages.Picture(Pdf(1)));
        var picture = pages.Picture(ScannedPage());
        Assert.NotNull(picture);
        Assert.Equal("image/png", picture.Value.ContentType);
    }

    /// <summary>A one-page PDF made of a picture, as a scanner saves a page.</summary>
    private static byte[] ScannedPage()
    {
        // A 4 × 4 gray PNG.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAAAAACMmsGiAAAAFUlEQVR4nGN44PDAgcHhgcMDBjgLAFoUCQGHYwPcAAAAAElFTkSuQmCC");
        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        using (var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page))
        using (var image = PdfSharp.Drawing.XImage.FromStream(new MemoryStream(png)))
            graphics.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }
}
