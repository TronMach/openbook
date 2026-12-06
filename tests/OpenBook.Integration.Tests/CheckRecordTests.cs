using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Attachments;
using OpenBook.Application.Companies;
using OpenBook.Application.Documents;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L21 K3: a scanned check recorded as the payment (or in the nonprofit edition the gift) a person checked, in one save:
/// the payment waits in Undeposited Funds, the picture is attached to it, the check is done and its payer remembered.
/// Nothing is kept when the payment is refused.
/// </summary>
public sealed class CheckRecordTests : IAsyncLifetime
{
    private const string Routing = "021000021";
    private const string Account = "987654321012";
    private static byte[] Picture => TestChecks.Photo();

    /// <summary>The bytes of the last check uploaded.</summary>
    private byte[] _picture = [];

    // The test clock's today is 2026-01-31.
    private static readonly DateOnly Today = new(2026, 1, 31);
    private static readonly DateOnly Jan25 = new(2026, 1, 25);

    private readonly LedgerDatabase _db = new();
    private Account _undeposited = null!;
    private Item _service = null!;
    private Customer _ana = null!;
    private Customer _ben = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _undeposited = await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        var income = await _db.CreateAccount("Service Revenue", AccountType.Income, "4000");
        _service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Service", ItemType.Service, income.Id, 1m)));
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
        _ben = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ben Ortiz", PaymentTermsDays: 30,
            EarlyPaymentDiscountPercent: 2m, EarlyPaymentDiscountDays: 10)));
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Invoice> NewInvoice(Customer customer, decimal amount, DateOnly date) =>
        In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, date, [new SalesLineDraft(_service.Id, "Work", 1m, amount)])));

    private async Task<CapturedDocument> ScanAsync(string payer, decimal amount, string memo = "")
    {
        _db.Claude.CheckAnswer = JsonSerializer.Serialize(new
        {
            payer,
            payer_address = "",
            check_number = "1042",
            date = "2026-01-29",
            amount_figures = amount,
            amount_words = "",
            memo,
            bank_name = "First Bank",
            routing_number = $"⑆{Routing}⑆",
            account_number = $"{Account}⑈",
        });
        _picture = Picture;
        return await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, "check.jpg", new MemoryStream(_picture), true));
    }

    /// <summary>The payment the form fills in from the check and its suggestion: today, by check, into Undeposited Funds.</summary>
    private async Task<ReceivePaymentCommand> FormAsync(CapturedDocument check, Guid? customerId = null)
    {
        var suggestion = (await In<CheckMatchService, CheckSuggestion?>(s => s.SuggestAsync(check.Id)))!;
        var applications = suggestion.Invoices?.Applications.Select(a => new ApplyToInvoice(a.InvoiceId, a.Amount, a.Discount)).ToList() ?? [];
        return new ReceivePaymentCommand(customerId ?? suggestion.CustomerId!.Value, suggestion.ReceivedOn, _undeposited.Id, applications, check.Number,
            "Check dated 1/29/2026", check.Total, PaymentMethod.Check);
    }

    private Task<CustomerPayment> RecordAsync(CapturedDocument check, ReceivePaymentCommand command) =>
        In<DocumentConversionService, CustomerPayment>(s => s.RecordPaymentAsync(check.Id, command));

    private Task<CapturedDocument> ReloadAsync(CapturedDocument check) =>
        _db.InDb(db => db.CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id));

    [Fact]
    public async Task A_check_recorded_as_a_payment_waits_in_undeposited_funds_with_its_picture()
    {
        // Ben's invoice of the 25th has its 2% early payment discount until 4 February, so 98.00 pays it exactly.
        var invoice = await NewInvoice(_ben, 100m, Jan25);
        var check = await ScanAsync("Ben Ortiz", 98m);
        Assert.Equal(_ben.Id, check.CustomerId);

        var command = await FormAsync(check);
        Assert.Equal(Today, command.Date);
        var payment = await RecordAsync(check, command);

        Assert.Equal((_ben.Id, Today, 98m, _undeposited.Id, PaymentMethod.Check, "1042"), (payment.CustomerId, payment.Date, payment.Amount, payment.DepositAccountId, payment.Method, payment.Reference));
        var applied = Assert.Single(payment.Applications);
        Assert.Equal((invoice.Id, 98m, 2m), (applied.InvoiceId, applied.Amount, applied.Discount));
        Assert.Equal(0m, (await In<InvoiceService, Invoice?>(s => s.GetAsync(invoice.Id)))!.Balance);

        // The money waits in Undeposited Funds for the deposit.
        var entry = await _db.InDb(db => db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.Id == payment.JournalEntryId));
        Assert.Equal(98m, entry.Lines.Where(l => l.AccountId == _undeposited.Id).Sum(l => l.Amount));

        // The check is done, pointing at the payment, whose page finds it; the picture is attached to the payment.
        var done = await ReloadAsync(check);
        Assert.Equal((CapturedDocumentStatus.Done, "payment", payment.Id), (done.Status, done.ResultType, done.ResultId));
        Assert.Equal(check.Id, (await In<DocumentCaptureService, CapturedDocument?>(s => s.CheckForAsync("payment", payment.Id)))?.Id);
        var file = Assert.Single(await In<AttachmentService, IReadOnlyList<OpenBook.Domain.Attachments.Attachment>>(s => s.ListAsync("payment", payment.Id)));
        Assert.Equal(_picture, await In<AttachmentService, byte[]?>(s => s.GetContentAsync(file.Id)));

        // Ben's account is remembered for his next check; the check's audit says what it became.
        var link = Assert.Single(await _db.InDb(db => db.CheckPayerLinks.AsNoTracking().ToListAsync()));
        Assert.Equal((_ben.Id, check.Id), (link.CustomerId, link.DocumentId));
        var audit = (await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(r => r.EntityType == DocumentCaptureService.EntityType && r.EntityId == check.Id).ToListAsync()))
            .OrderBy(r => r.Id).Last();
        Assert.Contains("\"Done\"", audit.After, StringComparison.Ordinal);
        Assert.Contains(payment.Id.ToString(), audit.After, StringComparison.Ordinal);

        // The same check can't be recorded twice.
        var again = await Assert.ThrowsAsync<DomainException>(() => RecordAsync(check, command));
        Assert.Equal("document.done", again.Code);
        Assert.Equal(1, await _db.InDb(db => db.CustomerPayments.CountAsync()));
    }

    [Fact]
    public async Task Nothing_is_kept_when_the_payment_is_refused()
    {
        var invoice = await NewInvoice(_ana, 50m, Jan25);
        var check = await ScanAsync("Ana Lopez", 60m);
        var command = await FormAsync(check) with { Applications = [new ApplyToInvoice(invoice.Id, 60m)] };

        var refused = await Assert.ThrowsAsync<DomainException>(() => RecordAsync(check, command));
        Assert.Equal("payment.exceeds_balance", refused.Code);
        Assert.Equal(CapturedDocumentStatus.New, (await ReloadAsync(check)).Status);
        Assert.Equal(0, await _db.InDb(db => db.CustomerPayments.CountAsync()));
        Assert.Empty(await _db.InDb(db => db.CheckPayerLinks.AsNoTracking().ToListAsync()));
        Assert.Equal(0, await _db.InDb(db => db.Attachments.CountAsync(a => a.EntityType == "payment")));

        // Another kind of document isn't a check.
        var bill = await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.VendorInvoice, "bill.pdf", new MemoryStream([1, 2, 3]), false));
        Assert.Equal("document.wrong_kind", (await Assert.ThrowsAsync<DomainException>(() => RecordAsync(bill, command with { Applications = [] }))).Code);
    }

    [Fact]
    public async Task Paying_for_someone_else_makes_them_the_checks_payer()
    {
        // Read as Ana's, but Ben's invoice is what it pays: the person changes the customer on the form.
        await NewInvoice(_ben, 40m, Jan25);
        var check = await ScanAsync("Ana Lopez", 40m);
        Assert.Equal(_ana.Id, check.CustomerId);

        var payment = await RecordAsync(check, await FormAsync(check, _ben.Id) with { Applications = [] });
        Assert.Equal(_ben.Id, payment.CustomerId);
        var done = await ReloadAsync(check);
        Assert.Equal(_ben.Id, done.CustomerId);
        Assert.Equal(_ben.Id, Assert.Single(await _db.InDb(db => db.CheckPayerLinks.AsNoTracking().ToListAsync())).CustomerId);
        var audit = (await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(r => r.EntityType == DocumentCaptureService.EntityType && r.EntityId == check.Id).ToListAsync()))
            .OrderBy(r => r.Id).Last();
        Assert.Contains(_ana.Id.ToString(), audit.Before, StringComparison.Ordinal);
        Assert.Contains(_ben.Id.ToString(), audit.After, StringComparison.Ordinal);

        // The next check from that account is Ben's.
        Assert.Equal(_ben.Id, (await ScanAsync("Ana Lopez", 5m)).CustomerId);
    }

    [Fact]
    public async Task Someone_limited_to_their_own_customers_cant_record_a_scanned_check()
    {
        var set = await _db.InScope(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Sales pat", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["documents"] = UserRole.Standard }, CustomerScope.Own));
        var pat = await _db.InScope(sp => sp.GetRequiredService<UserService>().CreateAsync("pat", "a long enough password", UserRole.ViewOnly));
        await _db.InScope(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(pat.Id, set.Id));
        var rep = await _db.InScope(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails("Pat Jones", Username: "pat")));
        await _db.InScope(sp => sp.GetRequiredService<ProjectService>().SetResponsibleAsync(_ben.Id, rep.Id));
        var check = await ScanAsync("Ben Ortiz", 30m);
        var command = await FormAsync(check) with { Applications = [] };

        TestUser.Acting.Value = "pat";
        try
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => _db.InScope(async sp =>
            {
                await sp.GetRequiredService<CustomerAccess>().ApplyAsync();
                return await sp.GetRequiredService<DocumentConversionService>().RecordPaymentAsync(check.Id, command);
            }));
            Assert.Equal("document.check_own_customers", refused.Code);
        }
        finally
        {
            TestUser.Acting.Value = null;
        }

        Assert.Equal(CapturedDocumentStatus.New, (await ReloadAsync(check)).Status);
    }

    [Fact]
    public async Task A_donors_check_recorded_as_a_gift_pays_the_pledge_and_a_split_one_carries_the_picture_to_each_gift()
    {
        await _db.InScope(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.Nonprofit);
            return await db.SaveChangesAsync();
        });
        var pledge = await In<GiftService, Pledge>(s => s.PledgeAsync(new PledgeCommand(_ana.Id, Jan25, 300m)));
        var check = await ScanAsync("Ana Lopez", 120m);
        var suggestion = (await In<CheckMatchService, CheckSuggestion?>(s => s.SuggestAsync(check.Id)))!;
        Assert.Equal((true, pledge.Id), (suggestion.Gift, suggestion.Pledge?.Id));

        var gifts = await In<DocumentConversionService, IReadOnlyList<Donation>>(s => s.RecordGiftAsync(check.Id,
            new RecordGiftCommand(_ana.Id, suggestion.ReceivedOn, 120m, _undeposited.Id, PledgeId: pledge.Id, Reference: "1042", Method: PaymentMethod.Check), ct: default));
        var gift = Assert.Single(gifts);
        Assert.Equal((pledge.Id, _undeposited.Id, Today, PaymentMethod.Check), (gift.PledgeId, gift.DebitAccountId, gift.Date, gift.Method));
        var done = await ReloadAsync(check);
        Assert.Equal((CapturedDocumentStatus.Done, GiftService.DonationEntity, gift.Id), (done.Status, done.ResultType, done.ResultId));
        Assert.Single(await In<AttachmentService, IReadOnlyList<OpenBook.Domain.Attachments.Attachment>>(s => s.ListAsync(GiftService.DonationEntity, gift.Id)));

        // One check split between two purposes: two gifts, each with the picture; the check points at the first.
        var split = await ScanAsync("Ana Lopez", 500m);
        var parts = await In<DocumentConversionService, IReadOnlyList<Donation>>(s => s.RecordGiftAsync(split.Id,
            new RecordGiftCommand(_ana.Id, Today, 500m, _undeposited.Id, Reference: "1043", Method: PaymentMethod.Check), [new GiftPart(200m)]));
        Assert.Equal(2, parts.Count);
        foreach (var part in parts)
            Assert.Single(await In<AttachmentService, IReadOnlyList<OpenBook.Domain.Attachments.Attachment>>(s => s.ListAsync(GiftService.DonationEntity, part.Id)));
        Assert.Equal(parts[0].Id, (await ReloadAsync(split)).ResultId);
    }
}
