using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Documents;
using OpenBook.Application.Forms;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L21 K5: scanned checks recorded as payments (or gifts) wait in Undeposited Funds known by their checks, go into a
/// deposit like any payment, and print on its deposit slip with their numbers and payers.
/// </summary>
public sealed class CheckDepositTests : IAsyncLifetime
{
    private static readonly byte[] Picture = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    // The test clock's today is 2026-01-31.
    private static readonly DateOnly Today = new(2026, 1, 31);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _undeposited = null!;
    private Customer _ana = null!;
    private Customer _ben = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _undeposited = await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
        _ben = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ben Ortiz")));
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private async Task<CapturedDocument> ScanAsync(string payer, string number, decimal amount)
    {
        _db.Claude.CheckAnswer = JsonSerializer.Serialize(new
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
            account_number = $"{number}987654⑈",
        });
        return await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, $"check-{number}.jpg", new MemoryStream(Picture), true));
    }

    /// <summary>A check recorded as a payment on account (no invoices), with the reference the form would give it.</summary>
    private async Task<CustomerPayment> RecordAsync(Customer customer, string number, decimal amount, string? reference)
    {
        var check = await ScanAsync(customer.DisplayName, number, amount);
        return await In<DocumentConversionService, CustomerPayment>(s => s.RecordPaymentAsync(check.Id,
            new ReceivePaymentCommand(customer.Id, Today, _undeposited.Id, [], reference, null, amount, PaymentMethod.Check)));
    }

    [Fact]
    public async Task Scanned_checks_are_known_in_undeposited_funds_and_print_on_the_deposit_slip()
    {
        var first = await RecordAsync(_ana, "1042", 125m, "1042");
        // Someone cleared the reference on the form: the slip still has the number from the check.
        var second = await RecordAsync(_ben, "2077", 310.45m, null);
        var cash = await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(_ben.Id, Today, _undeposited.Id, [], null, null, 40m, PaymentMethod.Cash)));

        var waiting = await In<DepositService, IReadOnlyList<UndepositedItem>>(s => s.UndepositedAsync());
        Assert.Equal(3, waiting.Count);
        var scanned = await In<DocumentCaptureService, IReadOnlyDictionary<(DepositedKind Kind, Guid Id), CapturedDocument>>(s => s.ChecksInAsync(waiting));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), scanned.Keys.Select(k => k.Id).Order());
        Assert.DoesNotContain((DepositedKind.Payment, cash.Id), scanned.Keys);
        Assert.Equal("2077", scanned[(DepositedKind.Payment, second.Id)].Number);

        var deposit = await In<DepositService, BankDeposit>(s => s.DepositAsync(new MakeDepositCommand(_checking.Id, Today,
            [(DepositedKind.Payment, first.Id), (DepositedKind.Payment, second.Id), (DepositedKind.Payment, cash.Id)])));

        // The deposit's own items still know their checks, for its page.
        var contents = await _db.InScope(async sp => await sp.GetRequiredService<DepositService>().ContentsAsync((await sp.GetRequiredService<DepositService>().GetAsync(deposit.Id))!));
        Assert.Equal(2, (await In<DocumentCaptureService, IReadOnlyDictionary<(DepositedKind Kind, Guid Id), CapturedDocument>>(s => s.ChecksInAsync(contents))).Count);

        var slip = await In<DepositSlips, DepositSlipForm>(s => s.FormAsync(deposit.Id));
        Assert.Equal(
            [new DepositSlipLine(null, "Ben Ortiz", "Cash", 40m), new DepositSlipLine("1042", "Ana Lopez", "Check", 125m), new DepositSlipLine("2077", "Ben Ortiz", "Check", 310.45m)],
            slip.Lines.OrderBy(l => l.Amount).ToArray());
        Assert.Equal(new (string, decimal)[] { ("Cash", 40m), ("Checks (2)", 435.45m) }, slip.Totals);
        Assert.Equal((475.45m, "Checking (1000)", Today), (slip.Total, slip.BankAccount, slip.Date));

        var pdf = await In<DepositSlips, RenderedForm>(s => s.RenderAsync(deposit.Id));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Pdf, 0, 4));
        Assert.EndsWith("Deposit slip 2026-01-31.pdf", pdf.FileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_split_gifts_parts_are_all_known_by_the_one_check()
    {
        await _db.InScope(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.Nonprofit);
            return await db.SaveChangesAsync();
        });
        var check = await ScanAsync("Ana Lopez", "1043", 500m);
        var parts = await In<DocumentConversionService, IReadOnlyList<Donation>>(s => s.RecordGiftAsync(check.Id,
            new RecordGiftCommand(_ana.Id, Today, 500m, _undeposited.Id, Reference: "1043", Method: PaymentMethod.Check), [new GiftPart(200m)]));
        // Another gift from her that day, given by hand, isn't the check's.
        var other = await In<GiftService, Donation>(s => s.RecordAsync(new RecordGiftCommand(_ana.Id, Today, 25m, _undeposited.Id, Reference: "cash", Method: PaymentMethod.Cash)));

        var waiting = await In<DepositService, IReadOnlyList<UndepositedItem>>(s => s.UndepositedAsync());
        var scanned = await In<DocumentCaptureService, IReadOnlyDictionary<(DepositedKind Kind, Guid Id), CapturedDocument>>(s => s.ChecksInAsync(waiting));
        Assert.Equal(parts.Select(p => p.Id).Order(), scanned.Keys.Select(k => k.Id).Order());
        Assert.All(scanned.Values, c => Assert.Equal(check.Id, c.Id));
        Assert.DoesNotContain((DepositedKind.Gift, other.Id), scanned.Keys);
    }
}
