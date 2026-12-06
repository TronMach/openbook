using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Attachments;
using OpenBook.Application.Documents;
using OpenBook.Application.Sales;
using OpenBook.Application.Webhooks;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>Checks from customers as captured documents (L21 K1): read with Claude, the amounts checked, the payer's account kept safe.</summary>
public sealed class CheckCaptureTests : IAsyncLifetime
{
    private const string Routing = "021000021";
    private const string Account = "987654321012";

    private readonly LedgerDatabase _db = new();
    private Customer _ana = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _ana = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ana Lopez")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    private static string Answer(string? account = Account, decimal? figures = 125.50m, string words = "One hundred twenty-five and 50/100", string number = "1042", string routing = Routing) =>
        JsonSerializer.Serialize(new
        {
            payer = "Ana Lopez",
            payer_address = "1 Elm St, Springfield IL 62704",
            check_number = number,
            date = "2026-12-01",
            amount_figures = figures,
            amount_words = words,
            memo = "Invoice 1007",
            bank_name = "First Bank",
            routing_number = routing.Length == 0 ? "" : $"⑆{routing}⑆",
            account_number = account is null ? "" : $"{account}⑈",
        });

    private async Task SwitchClaudeOnAsync() =>
        await In<DocumentCaptureService, DocumentReadingSettings>(s => s.SaveSettingsAsync(new DocumentReadingSettingsCommand(true, null, "sk-ant-test")));

    // A photo whose bytes don't hold the account number, so finding the number anywhere means OpenBook wrote it.
    private Task<CapturedDocument> UploadAsync(string fileName = "check.jpg", bool? useClaude = null) =>
        In<DocumentCaptureService, CapturedDocument>(s => s.UploadAsync(DocumentKind.CustomerCheck, fileName, new MemoryStream(TestChecks.Photo()), useClaude));

    [Fact]
    public async Task Claude_reads_a_check_and_only_the_last_four_digits_and_a_keyed_hash_of_the_account_are_kept()
    {
        await SwitchClaudeOnAsync();
        await In<WebhookService, CreatedWebhook>(s => s.CreateAsync("https://example.com/hook", "*", "All"));
        _db.Claude.CheckAnswer = Answer();

        var check = await UploadAsync();

        Assert.Equal((DocumentKind.CustomerCheck, DocumentReadMethods.Claude), (_db.Claude.Calls.Single().Kind, check.ReadBy));
        Assert.Equal(("Ana Lopez", _ana.Id, "1042", new DateOnly(2026, 12, 1), 125.50m), (check.Party, check.CustomerId, check.Number, check.Date, check.Total));
        Assert.Equal(("1 Elm St, Springfield IL 62704", "Invoice 1007", "First Bank"), (check.PayerAddress, check.Memo, check.BankName));
        Assert.Equal((125.50m, "One hundred twenty-five and 50/100"), (check.AmountInFigures, check.AmountInWords));
        Assert.Equal((Routing, "1012"), (check.RoutingNumber, check.PayerAccountLast4));
        Assert.True(PayerAccounts.IsHash(check.PayerAccountHash));
        Assert.Null(check.ReadNote);
        Assert.Null(check.Text);
        Assert.Empty(check.Lines);
        // The picture is kept as it is: it's the record of the check.
        var files = await In<AttachmentService, IReadOnlyList<OpenBook.Domain.Attachments.Attachment>>(s => s.ListAsync(DocumentCaptureService.EntityType, check.Id));
        Assert.Equal("check.jpg", Assert.Single(files).FileName);

        // The key was made once, protected, and its making audited without the key.
        var (purpose, key) = await _db.InScope(async sp =>
        {
            var row = await sp.GetRequiredService<OpenBookDbContext>().HashKeys.SingleAsync();
            return (row.Purpose, row.ProtectedKey);
        });
        Assert.Equal(HashKey.CheckAccounts, purpose);
        Assert.StartsWith("protected:", key, StringComparison.Ordinal);
        var audit = await AuditAsync();
        var made = Assert.Single(audit, r => r.EntityType == DocumentCaptureService.HashKeyEntity);
        Assert.DoesNotContain(key["protected:".Length..], made.After ?? "", StringComparison.Ordinal);

        // The full number is nowhere: not in any table, any audit record or any webhook sent.
        Assert.True(await In<WebhookDispatcher, int>(s => s.RunOnceAsync()) > 0);
        Assert.Contains(_db.Webhooks.Sent, w => w.Body.Contains("\"1012\"", StringComparison.Ordinal));
        Assert.All(_db.Webhooks.Sent, w => Assert.DoesNotContain(Account, w.Body, StringComparison.Ordinal));
        Assert.All(audit, r => Assert.DoesNotContain(Account, (r.Before ?? "") + (r.After ?? ""), StringComparison.Ordinal));
        Assert.All(audit, r => Assert.DoesNotContain(check.PayerAccountHash!, (r.Before ?? "") + (r.After ?? ""), StringComparison.Ordinal));
        Assert.Empty(await PlacesHoldingAsync(Account));
        Assert.Single(await PlacesHoldingAsync(check.PayerAccountHash!));

        // Nor in what the API answers with, nor in the reading as printed.
        Assert.DoesNotContain(check.PayerAccountHash!, JsonSerializer.Serialize(check), StringComparison.Ordinal);
        Assert.DoesNotContain(Account, CheckReading.Parse(Answer()).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Account, new CheckReviewCommand(new CheckReview(null, null, "1", null, null, null, null, null, null, Routing), Account).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_account_hashes_the_same_on_another_check_and_another_account_doesnt()
    {
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer();
        var first = await UploadAsync();
        _db.Claude.CheckAnswer = Answer(number: "1043");
        var second = await UploadAsync("check 2.jpg");
        _db.Claude.CheckAnswer = Answer(account: "987654321013", number: "88");
        var other = await UploadAsync("check 3.jpg");

        Assert.Equal(first.PayerAccountHash, second.PayerAccountHash);
        Assert.NotEqual(first.PayerAccountHash, other.PayerAccountHash);
        Assert.Equal("1013", other.PayerAccountLast4);
        Assert.Equal(1, await _db.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().HashKeys.CountAsync()));

        // Without an account number there's no hash; with no routing number, only the last four digits.
        _db.Claude.CheckAnswer = Answer(account: null, number: "89");
        var none = await UploadAsync("check 4.jpg");
        Assert.Equal(((string?)null, (string?)null), (none.PayerAccountLast4, none.PayerAccountHash));
        _db.Claude.CheckAnswer = Answer(number: "90", routing: "");
        var noRouting = await UploadAsync("check 5.jpg");
        Assert.Equal(("1012", (string?)null), (noRouting.PayerAccountLast4, noRouting.PayerAccountHash));

        // An account typed to correct the one read hashes as a check reading it would.
        var corrected = await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(other.Id,
            new CheckReviewCommand(new CheckReview("Ana Lopez", _ana.Id, "88", null, 125.50m, null, null, null, null, Routing), Account)));
        Assert.Equal((first.PayerAccountHash, "1012"), (corrected.PayerAccountHash, corrected.PayerAccountLast4));
        Assert.Empty(await PlacesHoldingAsync(Account));

        var review = new CheckReview("Ana Lopez", _ana.Id, "88", null, 125.50m, null, null, null, null, null);
        Assert.Equal("check.account_needs_routing", await Refused(() => In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(other.Id, new CheckReviewCommand(review, Account)))));
        Assert.Equal("check.account_invalid", await Refused(() => In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(other.Id, new CheckReviewCommand(review with { RoutingNumber = Routing }, "12")))));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(other.Id, new CheckReviewCommand(review with { CustomerId = Guid.NewGuid() }))));
    }

    [Fact]
    public async Task When_the_amount_in_words_disagrees_with_the_figures_the_amount_is_left_to_type()
    {
        await SwitchClaudeOnAsync();
        _db.Claude.CheckAnswer = Answer(words: "One hundred fifty-two and 50/100");

        var check = await UploadAsync();

        Assert.Null(check.Total);
        Assert.True(check.CheckAmountsDisagree());
        Assert.Contains("don't agree", check.ReadNote, StringComparison.Ordinal);

        var typed = await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(check.Id,
            new CheckReviewCommand(new CheckReview(check.Party, _ana.Id, check.Number, check.Date, 152.50m, check.PayerAddress, check.AmountInWords, check.Memo, check.BankName, check.RoutingNumber))));
        Assert.Equal(152.50m, typed.Total);
        // The account read stays when none is typed.
        Assert.Equal((check.PayerAccountLast4, check.PayerAccountHash), (typed.PayerAccountLast4, typed.PayerAccountHash));

        // Read again: the reading replaces what was typed.
        _db.Claude.CheckAnswer = Answer();
        var again = await In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(check.Id, useClaude: true));
        Assert.Equal((125.50m, (string?)null), (again.Total, again.ReadNote));
    }

    [Fact]
    public async Task Without_Claude_a_check_is_kept_to_fill_in_by_hand()
    {
        var check = await UploadAsync();

        Assert.Empty(_db.Claude.Calls);
        Assert.Null(check.ReadBy);
        Assert.Contains("Claude", check.ReadNote, StringComparison.Ordinal);
        Assert.Equal(((string?)null, (decimal?)null), (check.Party, check.Total));
        // Read on this computer instead (L21 K6), which here has no OCR program: still nothing.
        var again = await In<DocumentCaptureService, CapturedDocument>(s => s.ReadAgainAsync(check.Id, useClaude: false));
        Assert.Null(again.ReadBy);
        Assert.Contains("No OCR program", again.ReadNote, StringComparison.Ordinal);

        // Unticked for this upload, or Claude failing: the same.
        await SwitchClaudeOnAsync();
        var unticked = await UploadAsync("check 2.jpg", useClaude: false);
        Assert.Contains("on this computer", unticked.ReadNote, StringComparison.Ordinal);
        _db.Claude.Failure = "Anthropic couldn't be reached";
        var failed = await UploadAsync("check 3.jpg");
        Assert.Contains("Anthropic couldn't be reached", failed.ReadNote, StringComparison.Ordinal);

        // Typed by hand, the payer from the customers.
        var typed = await In<DocumentCaptureService, CapturedDocument>(s => s.ReviewCheckAsync(check.Id,
            new CheckReviewCommand(new CheckReview("Ana Lopez", _ana.Id, "1042", new DateOnly(2026, 12, 1), 40m, null, "Forty and 00/100", null, null, Routing), Account)));
        Assert.Equal((_ana.Id, 40m, Routing, "1012"), (typed.CustomerId, typed.Total, typed.RoutingNumber, typed.PayerAccountLast4));
        Assert.Empty(await PlacesHoldingAsync(Account));

        // A check is no vendor's document, and becomes none of a vendor document's records.
        var vendor = await In<OpenBook.Application.Purchases.VendorService, OpenBook.Domain.Purchases.Vendor>(s => s.CreateAsync(new OpenBook.Domain.Purchases.VendorDetails("Paper Co")));
        Assert.Equal("document.party_kind", await Refused(() => In<DocumentCaptureService, CapturedDocument>(s => s.ReviewAsync(check.Id,
            new DocumentReview(null, vendor.Id, null, null, null, null, null, null, null, null, null, null, [])))));
        Assert.Equal("document.wrong_kind", await Refused(() => In<DocumentConversionService, OpenBook.Domain.Sales.SalesOrder>(s => s.MakeSalesOrderAsync(check.Id))));
    }

    private Task<List<AuditRecord>> AuditAsync() =>
        _db.InScope(async sp => await sp.GetRequiredService<OpenBookDbContext>().AuditRecords.AsNoTracking().ToListAsync());

    /// <summary>Every table and column whose text holds <paramref name="value"/>, read with plain SQL on either provider.</summary>
    private Task<List<string>> PlacesHoldingAsync(string value) => _db.InScope(async sp =>
    {
        var db = sp.GetRequiredService<OpenBookDbContext>();
        var found = new List<string>();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            foreach (var table in db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM \"{table}\"";
                await using DbDataReader reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        if (reader.IsDBNull(i))
                            continue;
                        var cell = reader.GetValue(i);
                        var text = cell is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture);
                        if (text?.Contains(value, StringComparison.Ordinal) == true)
                            found.Add($"{table}.{reader.GetName(i)}");
                    }
                }
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        return found;
    });
}
