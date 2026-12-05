using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Domain.Tests;

/// <summary>A stack of checks (L21 K4): a check's crop on its page, its place in its upload, its back, and what counts as the same part of a file.</summary>
public class CheckStackTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static CapturedDocument Check(string hash = "abc") =>
        Check(hash, null, null);

    private static CapturedDocument Check(string hash, int? page, int? position)
    {
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "checks.pdf", Now, "owner");
        check.SetFileHash(hash);
        check.PlaceInStack(Guid.NewGuid(), 1, page, position, null);
        return check;
    }

    [Fact]
    public void A_crop_inside_the_page_is_kept_as_it_is() =>
        Assert.Equal(new CheckCrop(40, 510, 920, 430), CheckCrop.Bounded(40, 510, 920, 430));

    [Theory]
    [InlineData(-50, 100, 600, 300, 0, 100, 550, 300)] // off the left edge: cut to the page
    [InlineData(500, 700, 900, 900, 500, 700, 500, 300)] // past the right and bottom edges
    [InlineData(10.4, 20.6, 300.5, 200.2, 10, 21, 301, 200)] // edges rounded to whole thousandths
    public void A_crop_is_kept_on_the_page(double l, double t, double w, double h, int left, int top, int width, int height) =>
        Assert.Equal(new CheckCrop(left, top, width, height), CheckCrop.Bounded((decimal)l, (decimal)t, (decimal)w, (decimal)h));

    [Theory]
    [InlineData(0, 0, 10, 500)] // too narrow to be a check
    [InlineData(0, 0, 500, 0)]
    [InlineData(0, 0, -300, 400)]
    [InlineData(-950, 0, 960, 400)] // almost all off the page
    [InlineData(2000, 2000, 500, 500)] // off the page altogether
    [InlineData(5_000_000, 0, 100, 100)]
    public void A_crop_that_cant_be_a_check_is_none(double l, double t, double w, double h) =>
        Assert.Null(CheckCrop.Bounded((decimal)l, (decimal)t, (decimal)w, (decimal)h));

    [Fact]
    public void A_crop_needs_all_four_numbers() =>
        Assert.Null(CheckCrop.Bounded(0, 0, 500, null));

    [Fact]
    public void Overlap_is_the_share_two_crops_have_in_common()
    {
        var top = new CheckCrop(0, 0, 1000, 500);
        Assert.Equal(1m, top.Overlap(top));
        Assert.Equal(0m, top.Overlap(new CheckCrop(0, 500, 1000, 500)));
        Assert.Equal(1m / 3m, top.Overlap(new CheckCrop(0, 250, 1000, 500)));
    }

    [Fact]
    public void A_check_is_placed_in_its_upload_with_its_crop()
    {
        var stack = Guid.NewGuid();
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "flatbed-page-2.pdf", Now, "owner");
        check.PlaceInStack(stack, 3, 2, 1, new CheckCrop(30, 40, 940, 450));
        Assert.Equal((stack, 3, 2, 1), (check.StackId, check.StackIndex, check.Page, check.Position));
        Assert.Equal(new CheckCrop(30, 40, 940, 450), check.Crop);

        // A crop past the page is cut to it, as a reading's is.
        check.PlaceInStack(stack, 3, 2, 1, new CheckCrop(900, 40, 940, 450));
        Assert.Equal(new CheckCrop(900, 40, 100, 450), check.Crop);
        check.PlaceInStack(stack, 3, null, null, null);
        Assert.Null(check.Crop);
    }

    [Fact]
    public void Only_a_check_has_a_place_in_a_stack()
    {
        var invoice = CapturedDocument.Create(DocumentKind.VendorInvoice, "bill.pdf", Now, "owner");
        Assert.Equal("document.wrong_kind", Assert.Throws<DomainException>(() => invoice.PlaceInStack(Guid.NewGuid(), 1, null, null, null)).Code);
        var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", Now, "owner");
        Assert.Equal("check.stack_place", Assert.Throws<DomainException>(() => check.PlaceInStack(Guid.NewGuid(), 0, null, null, null)).Code);
        Assert.Equal("check.stack_place", Assert.Throws<DomainException>(() => check.PlaceInStack(Guid.NewGuid(), 1, 0, null, null)).Code);
    }

    [Fact]
    public void The_same_part_is_the_same_file_page_and_place_on_it()
    {
        Assert.True(Check("abc").SamePartAs(Check("abc")));
        Assert.False(Check("abc").SamePartAs(Check("def")));
        // A stack's other checks share its file but aren't copies of it.
        Assert.False(Check("abc", 1, null).SamePartAs(Check("abc", 2, null)));
        Assert.False(Check("abc", 3, 1).SamePartAs(Check("abc", 3, 2)));
        Assert.True(Check("abc", 3, 2).SamePartAs(Check("abc", 3, 2)));
        // A file of one page is page 1, and a page of one check is check 1.
        Assert.True(Check("abc", null, null).SamePartAs(Check("abc", 1, 1)));
        var unhashed = CapturedDocument.Create(DocumentKind.CustomerCheck, "old.jpg", Now, "owner");
        Assert.False(unhashed.SamePartAs(unhashed));
    }

    [Fact]
    public void A_back_alone_is_set_aside_and_put_back_as_a_check_to_fill_in()
    {
        var back = Check();
        back.SetAsideAsBack(Now);
        Assert.Equal((CapturedDocumentStatus.Dismissed, true), (back.Status, back.BackOnly));
        back.Restore();
        Assert.Equal((CapturedDocumentStatus.New, false), (back.Status, back.BackOnly));
    }

    [Fact]
    public void A_recorded_check_keeps_what_it_was_recorded_for()
    {
        var check = Check();
        check.AddBack();
        check.Complete("payment", Guid.NewGuid(), Now, 99.50m);
        Assert.Equal((true, 99.50m), (check.HasBack, check.RecordedAmount));
        var invoice = CapturedDocument.Create(DocumentKind.VendorInvoice, "bill.pdf", Now, "owner");
        invoice.Complete("bill", Guid.NewGuid(), Now, 10m);
        Assert.Null(invoice.RecordedAmount);
    }
}
