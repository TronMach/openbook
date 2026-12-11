using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Attachments;
using OpenBook.Application.Capture;
using OpenBook.Application.Companies;
using OpenBook.Application.Documents;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Capture;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L21 K7: checks photographed on the capture page, front and back, sent as one draft and read on the server like a
/// scanned check; the copy and same-file refusals and the account-number rule still apply.
/// </summary>
public sealed class CheckPhoneTests : IAsyncLifetime
{
    private const string Account = "98765432101";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly LedgerDatabase _db = new();
    private Guid _owner;
    private Guid _device;
    private Customer _ana = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _owner = (await In<UserService, IReadOnlyList<User>>(s => s.ListAsync())).Single(u => u.Username == LedgerDatabase.OwnerUsername).Id;
        _device = (await In<CaptureService, CaptureDevice>(s => s.RegisterDeviceAsync(_owner, "Phone"))).Id;
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static string Answer(string number = "1042", decimal amount = 125.50m) => JsonSerializer.Serialize(new
    {
        payer = "Ana Lopez",
        payer_address = "",
        check_number = number,
        date = "2026-01-29",
        amount_figures = amount,
        amount_words = "",
        memo = "",
        bank_name = "First Bank",
        routing_number = "⑆021000021⑆",
        account_number = $"{Account}⑈",
    });

    private static object Photo(string name, byte[] bytes) => new { fileName = name, base64 = Convert.ToBase64String(bytes) };

    private static IncomingDraft CheckDraft(byte[] front, byte[]? back = null, string frontName = "check.jpg") =>
        new(Guid.NewGuid(), CaptureKind.Check, DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(
            new { photo = Photo(frontName, front), back = back is null ? null : Photo("check-back.jpg", back) }, Web));

    private Task<IReadOnlyList<DraftOutcome>> Sync(params IncomingDraft[] drafts) => Sync(_owner, _device, null, drafts);

    private Task<IReadOnlyList<DraftOutcome>> Sync(Guid user, Guid device, Func<CaptureKind, bool>? mayEnter, params IncomingDraft[] drafts) =>
        In<CaptureService, IReadOnlyList<DraftOutcome>>(s => s.SyncAsync(user, device, drafts, mayEnter));

    private Task<CapturedDocument> DocumentAsync(Guid id) => _db.InDb(db => db.CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == id));

    [Fact]
    public async Task A_front_and_back_arrive_as_one_check_read_once_and_the_draft_keeps_no_photo()
    {
        _db.Claude.CheckAnswer = Answer();
        var draft = CheckDraft(TestChecks.Photo(), TestChecks.Photo());

        var outcome = Assert.Single(await Sync(draft));

        Assert.Equal((CaptureStatus.Entered, null, DocumentCaptureService.EntityType), (outcome.Status, outcome.Error, outcome.ResultType));
        var check = await DocumentAsync(outcome.ResultId!.Value);
        Assert.Equal((DocumentKind.CustomerCheck, CapturedDocumentStatus.New, true), (check.Kind, check.Status, check.HasBack));
        Assert.Equal(("1042", 125.50m, _ana.Id, "2101"), (check.Number, check.Total, check.CustomerId, check.PayerAccountLast4));
        var files = await In<AttachmentService, IReadOnlyList<Domain.Attachments.Attachment>>(s => s.ListAsync(DocumentCaptureService.EntityType, check.Id));
        Assert.Equal(["check-back.jpg", "check.jpg"], files.Select(f => f.FileName).Order());
        // Only the front is read: the phone said which side the back is.
        Assert.Equal("check.jpg", Assert.Single(_db.Claude.Calls).FileName);

        // The photos live on the check now; the draft keeps neither, and nothing holds the account number.
        var stored = await _db.InDb(db => db.CaptureDrafts.AsNoTracking().SingleAsync(d => d.Id == draft.Id));
        Assert.DoesNotContain("base64", stored.Payload, StringComparison.Ordinal);
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().Select(r => (r.Before ?? "") + (r.After ?? "")).ToListAsync());
        Assert.DoesNotContain(audit, a => a.Contains(Account, StringComparison.Ordinal));

        // Sent again after a dropped connection: the same check, not a second one.
        Assert.Equal(outcome.ResultId, Assert.Single(await Sync(draft)).ResultId);
        Assert.Equal(1, await _db.InDb(db => db.CapturedDocuments.CountAsync()));
    }

    [Fact]
    public async Task A_check_already_scanned_is_refused_or_set_aside_with_the_reason()
    {
        _db.Claude.CheckAnswer = Answer();
        var photo = TestChecks.Photo();
        var first = Assert.Single(await Sync(CheckDraft(photo)));

        // The same photo again (the same file): refused, waiting with the reason.
        var again = Assert.Single(await Sync(CheckDraft(photo)));
        Assert.Equal(CaptureStatus.NeedsAttention, again.Status);
        Assert.Contains("uploaded before", again.Error, StringComparison.Ordinal);

        // Another photo of the same check (number, account and amount): entered, but set aside, saying why.
        var copy = Assert.Single(await Sync(CheckDraft(TestChecks.Photo(), TestChecks.Photo())));
        Assert.Equal(CaptureStatus.Entered, copy.Status);
        Assert.StartsWith("Set aside on arrival:", copy.Error, StringComparison.Ordinal);
        var aside = await DocumentAsync(copy.ResultId!.Value);
        Assert.Equal((CapturedDocumentStatus.Dismissed, true), (aside.Status, aside.HasBack));
        Assert.NotEqual(first.ResultId, copy.ResultId);
        var noted = Assert.Single(await In<CaptureService, IReadOnlyList<(CaptureDraft Draft, CaptureDevice Device)>>(s => s.EnteredWithNotesAsync(_owner)));
        Assert.Equal(CaptureKind.Check, noted.Draft.Kind);
        Assert.DoesNotContain("base64", noted.Draft.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_front_and_back_that_are_one_photo_or_a_draft_without_a_front_wait_for_attention()
    {
        _db.Claude.CheckAnswer = Answer();
        var photo = TestChecks.Photo();
        var outcomes = await Sync(
            CheckDraft(photo, photo),
            new IncomingDraft(Guid.NewGuid(), CaptureKind.Check, DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new { back = Photo("b.jpg", TestChecks.Photo()) }, Web)));

        Assert.All(outcomes, o => Assert.Equal(CaptureStatus.NeedsAttention, o.Status));
        Assert.Contains("same photo", outcomes[0].Error, StringComparison.Ordinal);
        Assert.Contains("front", outcomes[1].Error, StringComparison.Ordinal);
        Assert.Equal(0, await _db.InDb(db => db.CapturedDocuments.CountAsync()));
    }

    [Fact]
    public async Task Checks_need_the_sales_area_and_reach_beyond_ones_own_customers()
    {
        _db.Claude.CheckAnswer = Answer();
        // Without sales (the area Scan checks is in), the check waits.
        var noSales = Assert.Single(await Sync(_owner, _device, kind => CaptureService.AreaOf(kind) != "sales", CheckDraft(TestChecks.Photo())));
        Assert.Equal(CaptureStatus.NeedsAttention, noSales.Status);
        Assert.Contains("sales", noSales.Error, StringComparison.Ordinal);

        // Someone limited to their own customers can't scan a check, on the phone as at the desk.
        var set = await _db.InScope(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Sales pat", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard }, CustomerScope.Own));
        var pat = await _db.InScope(sp => sp.GetRequiredService<UserService>().CreateAsync("pat", "a long enough password", UserRole.ViewOnly));
        await _db.InScope(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(pat.Id, set.Id));
        await _db.InScope(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails("Pat Jones", Username: "pat")));
        TestUser.Acting.Value = "pat";
        try
        {
            var device = (await In<CaptureService, CaptureDevice>(s => s.RegisterDeviceAsync(pat.Id, "Pat's phone"))).Id;
            var own = Assert.Single(await Sync(pat.Id, device, null, CheckDraft(TestChecks.Photo())));
            Assert.Equal(CaptureStatus.NeedsAttention, own.Status);
            Assert.Contains("own customers", own.Error, StringComparison.Ordinal);
        }
        finally
        {
            TestUser.Acting.Value = null;
        }

        Assert.Equal(0, await _db.InDb(db => db.CapturedDocuments.CountAsync()));
    }
}
