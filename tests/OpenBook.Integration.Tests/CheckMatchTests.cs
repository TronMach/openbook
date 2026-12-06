using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Application.Documents;
using OpenBook.Application.Lists;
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
/// L21 K2: a scanned check matched to its payer (the account confirmed before, the name, the address) and its amount to
/// the payer's open invoices, or a gift and pledge in the nonprofit edition; never past the customer filter.
/// </summary>
public sealed class CheckMatchTests : IAsyncLifetime
{
    private const string Routing = "021000021";
    private const string Account = "987654321012";

    // The test clock's today is 2026-01-31.
    private static readonly DateOnly Jan10 = new(2026, 1, 10);
    private static readonly DateOnly Jan25 = new(2026, 1, 25);

    private readonly LedgerDatabase _db = new();
    private Item _service = null!;
    private Customer _ana = null!;
    private Customer _ben = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        var income = await _db.CreateAccount("Service Revenue", AccountType.Income, "4000");
        _service = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Service", ItemType.Service, income.Id, 1m)));
        _ana = await NewCustomer(new CustomerDetails("Ana Lopez", BillingAddress: "1 Elm Street\nSpringfield, IL 62704"));
        _ben = await NewCustomer(new CustomerDetails("Ben Ortiz", BillingAddress: "9 Pine Road\nSalem, OR 97301", PaymentTermsDays: 30,
            EarlyPaymentDiscountPercent: 2m, EarlyPaymentDiscountDays: 10));
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Customer> NewCustomer(CustomerDetails details) => In<CustomerService, Customer>(s => s.CreateAsync(details));

    private Task<Invoice> NewInvoice(Customer customer, decimal amount, DateOnly? date = null) =>
        In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, date ?? Jan10, [new SalesLineDraft(_service.Id, "Work", 1m, amount)])));

    // Each scan its own check number: the same number, account and amount would be a copy (L21 K6).
    private static int _checkNumber = 1041;

    private static string Answer(string payer, decimal amount, string? memo = null, string? address = null, string account = Account) =>
        JsonSerializer.Serialize(new
        {
            payer,
            payer_address = address ?? "",
            check_number = (++_checkNumber).ToString(System.Globalization.CultureInfo.InvariantCulture),
            date = "2026-01-29",
            amount_figures = amount,
            amount_words = "",
            memo = memo ?? "",
            bank_name = "First Bank",
            routing_number = $"⑆{Routing}⑆",
            account_number = $"{account}⑈",
        });

    private async Task<CapturedDocument> ScanAsync(string payer, decimal amount, string? memo = null, string? address = null, string account = Account)
    {
        _db.Claude.CheckAnswer = Answer(payer, amount, memo, address, account);
        return await In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, "check.jpg", new MemoryStream(TestChecks.Photo()), true));
    }

    private Task<CheckSuggestion> SuggestAsync(CapturedDocument check) => In<CheckMatchService, CheckSuggestion>(async s => (await s.SuggestAsync(check.Id))!);

    private Task<CapturedDocument> ConfirmAsync(CapturedDocument check, Customer customer) =>
        In<DocumentCaptureService, CapturedDocument>(s => s.ConfirmPayerAsync(check.Id, customer.Id));

    private Task<List<CheckPayerLink>> LinksAsync() => _db.InDb(db => db.CheckPayerLinks.AsNoTracking().ToListAsync());

    [Fact]
    public async Task A_payer_confirmed_once_is_known_by_their_account_on_the_next_check()
    {
        // Neither the name nor the address is anyone's, so nobody is chosen.
        var first = await ScanAsync("A. L. Family Trust", 50m, address: "PO Box 12, Springfield IL 62704");
        Assert.Null(first.CustomerId);
        Assert.Equal(PayerRule.None, (await SuggestAsync(first)).Payer.Rule);

        // A person confirms Ana: the account is remembered, audited without the hash.
        var confirmed = await ConfirmAsync(first, _ana);
        Assert.Equal(_ana.Id, confirmed.CustomerId);
        var link = Assert.Single(await LinksAsync());
        Assert.Equal((_ana.Id, "1012", first.Id, first.PayerAccountHash), (link.CustomerId, link.AccountLast4, link.DocumentId, link.AccountHash));
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(r => r.EntityType == DocumentCaptureService.PayerLinkEntity).ToListAsync());
        var made = Assert.Single(audit);
        Assert.Equal((AuditAction.Created, link.Id), (made.Action, made.EntityId));
        Assert.Contains("\"1012\"", made.After, StringComparison.Ordinal);
        Assert.DoesNotContain(link.AccountHash, made.After, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, made.After, StringComparison.Ordinal);

        // Confirming again, or saving the check's fields with the same customer, adds nothing.
        await ConfirmAsync(first, _ana);
        var fields = new CheckReview("A. L. Family Trust", _ana.Id, "1042", null, 50m, null, null, null, null, Routing);
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(first.Id, new CheckReviewCommand(fields)));
        Assert.Single(await LinksAsync());

        // The next check from that account is Ana's, whatever name is printed on it, chosen as it's read.
        var next = await ScanAsync("Someone Else Entirely", 80m);
        Assert.Equal(_ana.Id, next.CustomerId);
        var suggestion = await SuggestAsync(next);
        Assert.Equal((PayerRule.SameAccount, _ana.Id, _ana.Id), (suggestion.Payer.Rule, suggestion.Payer.Chosen, suggestion.CustomerId));

        // Another account isn't.
        Assert.Null((await ScanAsync("Someone Else Entirely", 80m, account: "555544443333")).CustomerId);

        // Saving the fields with a customer is a confirmation too: the check from the other account becomes Ben's.
        var other = await ScanAsync("B. Ortiz", 20m, account: "111122223333");
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(other.Id, new CheckReviewCommand(fields with { CustomerId = _ben.Id, Payer = "B. Ortiz" })));
        Assert.Contains(await LinksAsync(), l => l.CustomerId == _ben.Id && l.AccountLast4 == "3333");
    }

    [Fact]
    public async Task The_name_or_else_the_address_finds_the_payer()
    {
        var byName = await ScanAsync("LOPEZ, ANA M", 10m);
        Assert.Equal(_ana.Id, byName.CustomerId);
        Assert.Equal(PayerRule.Name, (await SuggestAsync(byName)).Payer.Rule);

        var byAddress = await ScanAsync("The Ortiz Household", 10m, address: "9 Pine Rd, Salem OR 97301");
        Assert.Equal(_ben.Id, byAddress.CustomerId);
        Assert.Equal(PayerRule.Address, (await SuggestAsync(byAddress)).Payer.Rule);

        // An inactive customer isn't suggested.
        await In<CustomerService, Customer>(s => s.SetActiveAsync(_ben.Id, false));
        Assert.Null((await ScanAsync("The Ortiz Household", 10m, address: "9 Pine Rd, Salem OR 97301")).CustomerId);
        Assert.Equal("customer.inactive", (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(byName, _ben))).Code);
    }

    [Fact]
    public async Task Two_customers_who_fit_are_both_suggested_and_neither_is_chosen()
    {
        var east = await NewCustomer(new CustomerDetails("Acme East", CompanyName: "Acme Corporation", BillingAddress: "5 Main St\nDayton OH 45402"));
        var west = await NewCustomer(new CustomerDetails("Acme West", CompanyName: "Acme Corporation", BillingAddress: "9 Harbor Blvd\nOakland CA 94607"));

        var check = await ScanAsync("ACME CORPORATION", 300m);
        Assert.Null(check.CustomerId);
        var suggestion = await SuggestAsync(check);
        Assert.True(suggestion.Payer.Tied);
        Assert.Equal(new[] { east.Id, west.Id }, suggestion.Payer.Customers.Select(c => c.Id));
        Assert.Null(suggestion.CustomerId);
        Assert.Null(suggestion.Invoices);

        // The address on the check tells them apart.
        var told = await ScanAsync("ACME CORPORATION", 300m, address: "9 Harbor Boulevard, Oakland, CA 94607");
        Assert.Equal(west.Id, told.CustomerId);

        // A person chooses one of a tie; the account then points to them.
        await ConfirmAsync(check, east);
        Assert.Equal(east.Id, (await SuggestAsync(await ScanAsync("ACME CORPORATION", 1m))).CustomerId);
    }

    [Fact]
    public async Task The_amount_is_matched_to_the_payers_open_invoices()
    {
        var a = await NewInvoice(_ana, 100m);
        var b = await NewInvoice(_ana, 250m, new DateOnly(2026, 1, 12));
        var c = await NewInvoice(_ana, 40m, new DateOnly(2026, 1, 14));
        await NewInvoice(_ben, 140m);

        async Task<InvoiceMatch> Match(decimal amount, string? memo = null) => (await SuggestAsync(await ScanAsync("Ana Lopez", amount, memo))).Invoices!;

        var exact = await Match(250m);
        Assert.Equal((InvoiceRule.ExactAmount, b.Id), (exact.Rule, Assert.Single(exact.Applications).InvoiceId));

        var memo = await Match(40m + 30m, $"Invoice {c.Number}");
        Assert.Equal(InvoiceRule.MemoNumber, memo.Rule);
        Assert.Equal(new[] { (c.Id, 40m), (a.Id, 30m) }, memo.Applications.Select(x => (x.InvoiceId, x.Amount)));

        var addsUp = await Match(140m);
        Assert.Equal(InvoiceRule.AddsUp, addsUp.Rule);
        Assert.Equal(new[] { a.Id, c.Id }, addsUp.Applications.Select(x => x.InvoiceId));

        var oldest = await Match(500m);
        Assert.Equal(InvoiceRule.OldestFirst, oldest.Rule);
        Assert.Equal(new[] { a.Id, b.Id, c.Id }, oldest.Applications.Select(x => x.InvoiceId));
        Assert.Equal(110m, oldest.Credit);

        // A typed amount is matched again; a blank one matches nothing.
        var check = await ScanAsync("Ana Lopez", 1m);
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(check.Id,
            new CheckReviewCommand(new CheckReview("Ana Lopez", _ana.Id, "1042", null, 100m, null, null, null, null, Routing))));
        Assert.Equal(a.Id, Assert.Single((await SuggestAsync(check)).Invoices!.Applications).InvoiceId);
        await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(check.Id,
            new CheckReviewCommand(new CheckReview("Ana Lopez", _ana.Id, "1042", null, null, null, null, null, null, Routing))));
        Assert.Null((await SuggestAsync(check)).Invoices);
    }

    [Fact]
    public async Task An_early_payment_discount_that_makes_the_amount_exact_is_offered_for_today()
    {
        // Ben's terms take 2% off within 10 days: an invoice of the 25th can still take it on the 31st, one of the 10th can't.
        var late = await NewInvoice(_ben, 300m, Jan10);
        var recent = await NewInvoice(_ben, 500m, Jan25);
        var suggestion = await SuggestAsync(await ScanAsync("Ben Ortiz", 490m));
        Assert.Equal(new DateOnly(2026, 1, 31), suggestion.ReceivedOn);
        var applied = Assert.Single(suggestion.Invoices!.Applications);
        Assert.Equal((recent.Id, 490m, 10m), (applied.InvoiceId, applied.Amount, applied.Discount));

        // Both together, with the discount where it's still open.
        var both = (await SuggestAsync(await ScanAsync("Ben Ortiz", 790m))).Invoices!;
        Assert.Equal(InvoiceRule.AddsUp, both.Rule);
        Assert.Equal(new[] { (late.Id, 300m, 0m), (recent.Id, 490m, 10m) }, both.Applications.Select(x => (x.InvoiceId, x.Amount, x.Discount)));
    }

    [Fact]
    public async Task Someone_limited_to_their_own_customers_is_never_offered_anyone_else()
    {
        // Pat may reach Ben (responsible for him), not Ana.
        var set = await _db.InScope(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Sales pat", null,
            new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["documents"] = UserRole.Standard }, CustomerScope.Own));
        var pat = await _db.InScope(sp => sp.GetRequiredService<UserService>().CreateAsync("pat", "a long enough password", UserRole.ViewOnly));
        await _db.InScope(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(pat.Id, set.Id));
        var rep = await _db.InScope(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails("Pat Jones", Username: "pat")));
        await _db.InScope(sp => sp.GetRequiredService<ProjectService>().SetResponsibleAsync(_ben.Id, rep.Id));
        await NewInvoice(_ana, 75m);

        // A check from Ana scanned by the office, matched and confirmed, so her account is known.
        var fromAna = await ScanAsync("Ana Lopez", 75m, address: "1 Elm St, Springfield IL 62704");
        await ConfirmAsync(fromAna, _ana);
        Assert.Equal(_ana.Id, fromAna.CustomerId);
        Assert.Equal(InvoiceRule.ExactAmount, (await SuggestAsync(fromAna)).Invoices!.Rule);

        // Pat is offered nobody for it: not by the account, the name or the address, and no invoices.
        var seen = await AsPat(async sp => (await sp.GetRequiredService<CheckMatchService>().SuggestAsync(fromAna.Id))!);
        Assert.Equal(PayerRule.None, seen.Payer.Rule);
        Assert.Empty(seen.Payer.Customers);
        Assert.Null(seen.CustomerId);
        Assert.Null(seen.CustomerName);
        Assert.Null(seen.Invoices);
        // Nor on the list of checks, nor can Pat choose her.
        var listed = await AsPat(async sp =>
        {
            var docs = await sp.GetRequiredService<DocumentCaptureService>().ListAsync();
            return await sp.GetRequiredService<CheckMatchService>().SuggestAsync(docs);
        });
        Assert.All(listed.Values, s => Assert.NotEqual(_ana.Id, s.CustomerId));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => AsPat(sp => sp.GetRequiredService<DocumentCaptureService>().ConfirmPayerAsync(fromAna.Id, _ana.Id)));

        // A check Pat scans from Ana's account, with her name on it, is left unmatched; one from Ben is matched to Ben.
        _db.Claude.CheckAnswer = Answer("Ana Lopez", 75m);
        var scanned = await AsPat(sp => sp.GetRequiredService<DocumentCaptureService>().UploadAsync(DocumentKind.CustomerCheck, "check.jpg", new MemoryStream(TestChecks.Photo()), true));
        Assert.Null(scanned.CustomerId);
        _db.Claude.CheckAnswer = Answer("Ben Ortiz", 75m, account: "444455556666");
        var fromBen = await AsPat(sp => sp.GetRequiredService<DocumentCaptureService>().UploadAsync(DocumentKind.CustomerCheck, "check.jpg", new MemoryStream(TestChecks.Photo()), true));
        Assert.Equal(_ben.Id, fromBen.CustomerId);

        // Pat confirming Ben for Ana's account adds a link of Pat's own, and still never shows Ana.
        await AsPat(sp => sp.GetRequiredService<DocumentCaptureService>().ConfirmPayerAsync(scanned.Id, _ben.Id));
        Assert.Equal(2, (await LinksAsync()).Count(l => l.AccountHash == fromAna.PayerAccountHash));
        var again = await AsPat(async sp => (await sp.GetRequiredService<CheckMatchService>().SuggestAsync(fromAna.Id))!);
        Assert.Equal(new[] { _ben.Id }, again.Payer.Customers.Select(c => c.Id));
        // The office sees both for that account.
        Assert.True((await SuggestAsync(await ScanAsync("Whoever", 1m))).Payer.Tied);
    }

    /// <summary>As Pat, with the customer filter applied as a request or a circuit's action applies it.</summary>
    private async Task<T> AsPat<T>(Func<IServiceProvider, Task<T>> work)
    {
        TestUser.Acting.Value = "pat";
        try
        {
            return await _db.InScope(async sp =>
            {
                await sp.GetRequiredService<CustomerAccess>().ApplyAsync();
                return await work(sp);
            });
        }
        finally
        {
            TestUser.Acting.Value = null;
        }
    }

    [Fact]
    public async Task In_the_nonprofit_edition_a_donors_check_is_suggested_as_a_gift_with_the_pledge_it_pays()
    {
        await _db.InScope(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.Nonprofit);
            return await db.SaveChangesAsync();
        });
        await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        var small = await In<GiftService, Pledge>(s => s.PledgeAsync(new PledgeCommand(_ana.Id, Jan10, 300m)));
        var large = await In<GiftService, Pledge>(s => s.PledgeAsync(new PledgeCommand(_ana.Id, new DateOnly(2026, 1, 12), 1000m)));

        var gift = await SuggestAsync(await ScanAsync("Ana Lopez", 1000m));
        Assert.True(gift.Gift);
        Assert.Equal(large.Id, gift.Pledge?.Id);
        Assert.Equal(small.Id, (await SuggestAsync(await ScanAsync("Ana Lopez", 120m))).Pledge?.Id);
        // More than any pledge has left: a gift on its own.
        var unpledged = await SuggestAsync(await ScanAsync("Ana Lopez", 5000m));
        Assert.True(unpledged.Gift);
        Assert.Null(unpledged.Pledge);

        // A check that pays a donor's invoice exactly is a payment.
        var invoice = await NewInvoice(_ana, 75m);
        var payment = await SuggestAsync(await ScanAsync("Ana Lopez", 75m));
        Assert.False(payment.Gift);
        Assert.Equal(invoice.Id, Assert.Single(payment.Invoices!.Applications).InvoiceId);

        // Outside the nonprofit edition it's never a gift.
        await _db.InScope(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            (await db.Companies.SingleAsync()).SetEdition(Edition.General);
            return await db.SaveChangesAsync();
        });
        var plain = await SuggestAsync(await ScanAsync("Ana Lopez", 1000m));
        Assert.False(plain.Gift);
        Assert.Null(plain.Pledge);
    }

    [Fact]
    public async Task Merging_customers_moves_their_accounts_and_erasing_one_forgets_them()
    {
        var duplicate = await NewCustomer(new CustomerDetails("Ana M Lopez"));
        await ConfirmAsync(await ScanAsync("x", 1m), duplicate);
        await ConfirmAsync(await ScanAsync("x", 1m, account: "222233334444"), duplicate);
        await ConfirmAsync(await ScanAsync("x", 1m, account: "222233334444"), _ana);

        await In<MergeService, MergeResult>(s => s.MergeCustomersAsync(duplicate.Id, _ana.Id));
        var links = await LinksAsync();
        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Equal(_ana.Id, l.CustomerId));

        await In<CustomerService, Customer>(s => s.SetActiveAsync(_ana.Id, false));
        var erased = await In<ErasureService, ErasureResult>(s => s.EraseCustomerAsync(_ana.Id, "Ana Lopez"));
        Assert.Equal(2, erased.Erased.PayerAccounts);
        Assert.Empty(await LinksAsync());
    }
}
