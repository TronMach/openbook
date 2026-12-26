using OpenBook.Application.Accounts;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Banking;

/// <summary>A customer's payment that a bank line could be the return of.</summary>
public sealed record FeedReturn(Guid PaymentId, string Customer, string? Reference, DateOnly Date, decimal Amount);

/// <summary>
/// A bank line that is a customer's payment coming back (a bounced check): it records the return and is matched to it in one
/// go. The bank's own fee for it is another line, added like any other. Bank accounts only.
/// </summary>
public sealed class FeedReturnService(
    IBankingStore bank, AccountService accounts, ISalesStore sales, PaymentService payments, BankFeedService feed, IUnitOfWork unitOfWork)
{
    /// <summary>The access area recording one changes: the feed is no way round it for someone with banking alone.</summary>
    public const string Area = "sales";

    /// <summary>At most this many payments per line, the latest first.</summary>
    public const int MostPerLine = 5;

    /// <summary>For each pending line that reads like money taken back, the payments of its amount that went into this account.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<FeedReturn>>> CandidatesAsync(Guid accountId, IReadOnlyCollection<BankFeedItem> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var lines = items.Where(i => i.Status == BankFeedStatus.Pending && FeedText.IsReturn(i)).ToList();
        var result = new Dictionary<Guid, IReadOnlyList<FeedReturn>>();
        if (lines.Count == 0 || (await accounts.GetChartAsync(ct)).Find(accountId)?.Type != AccountType.Bank)
            return result;

        var amounts = lines.Select(i => -i.Amount).ToHashSet();
        var received = (await sales.ListPostedPaymentsAsync(lines.Min(i => i.Date).AddDays(-BankFeedService.LatestClearingDays), lines.Max(i => i.Date), ct))
            .Where(p => p.ReturnedOn is null && amounts.Contains(p.Amount)).ToList();
        var banks = new Dictionary<Guid, Guid?>();
        foreach (var payment in received)
            banks[payment.Id] = await BankOfAsync(payment, ct);
        received = received.Where(p => banks[p.Id] == accountId).ToList();
        if (received.Count == 0)
            return result;
        var customers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id, c => c.DisplayName);
        foreach (var line in lines)
        {
            // A customer this person can't see (a salesperson's filter) isn't named, nor offered.
            var found = received.Where(p => p.Amount == -line.Amount && p.Date <= line.Date && p.Date >= line.Date.AddDays(-BankFeedService.LatestClearingDays) && customers.ContainsKey(p.CustomerId))
                .OrderByDescending(p => p.Date).Take(MostPerLine)
                .Select(p => new FeedReturn(p.Id, customers[p.CustomerId], p.Reference, p.Date, p.Amount)).ToList();
            if (found.Count > 0)
                result[line.Id] = found;
        }

        return result;
    }

    /// <summary>
    /// Records that the payment came back on the line's date, without a fee, and matches the line to it: in one transaction,
    /// so a refusal leaves neither.
    /// </summary>
    /// <returns>The return's journal entry.</returns>
    public async Task<Guid> ApplyAsync(Guid itemId, Guid paymentId, CancellationToken ct = default)
    {
        var item = await bank.GetFeedItemAsync(itemId, ct) ?? throw new EntityNotFoundException("bank_feed_item", itemId);
        if (item.Status != BankFeedStatus.Pending)
            throw new DomainException("feed.not_pending", "This bank line has already been dealt with.");
        if (item.IsMoneyIn)
            throw new DomainException("feed.return_direction", "Money coming into the bank can't be a payment that came back.");
        var payment = await sales.GetPaymentAsync(paymentId, ct) ?? throw new EntityNotFoundException("payment", paymentId);
        if (payment.Amount != -item.Amount)
            throw new DomainException("feed.return_amount", $"That payment was {payment.Amount:N2}, not {-item.Amount:N2}.");
        if (await BankOfAsync(payment, ct) != item.AccountId)
            throw new DomainException("feed.return_account", "That payment didn't go into this bank account, so it can't come back out of it.");

        await using var transaction = await unitOfWork.BeginAsync(ct);
        var returned = await payments.ReturnAsync(paymentId, item.Date, 0m, null, "Taken back by the bank (from the bank feed)", ct);
        await feed.MatchAsync(item.Id, returned.ReturnEntryId!.Value, ct);
        await transaction.CommitAsync(ct);
        return returned.ReturnEntryId.Value;
    }

    /// <summary>The account the money ended up in: its deposit's, or its own; null while it's undeposited.</summary>
    private async Task<Guid?> BankOfAsync(CustomerPayment payment, CancellationToken ct) =>
        payment.DepositId is { } deposit ? (await sales.GetDepositAsync(deposit, ct))?.BankAccountId : payment.DepositAccountId;
}
