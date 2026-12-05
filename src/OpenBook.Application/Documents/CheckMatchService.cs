using OpenBook.Application.Companies;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Documents;

/// <summary>
/// What OpenBook suggests for a scanned check (L21 K2): who sent it, and how its amount settles their open invoices, or
/// in the nonprofit edition a gift with the pledge it pays. Only a suggestion: recording it is a person's save (K3).
/// </summary>
/// <param name="Payer">The customers that fit, and the rule that found them; a tie is left for a person.</param>
/// <param name="CustomerId">Whose invoices the amount is matched to: the customer chosen on the check, else the one payer that fits.</param>
/// <param name="Invoices">How the amount settles that customer's open invoices; null without a customer or an amount.</param>
/// <param name="Gift">Record it as a gift (nonprofit edition), unless the amount pays the donor's invoices exactly.</param>
/// <param name="Pledge">The open pledge the gift pays, if one fits.</param>
/// <param name="ReceivedOn">The day the suggestion is for: today, the date the payment will be received, which early payment discounts depend on.</param>
public sealed record CheckSuggestion(PayerMatch Payer, Guid? CustomerId, InvoiceMatch? Invoices, bool Gift, PledgeOwed? Pledge, DateOnly ReceivedOn)
{
    /// <summary>The name of the customer the invoices are matched to.</summary>
    public string? CustomerName { get; init; }
}

/// <summary>
/// Matches scanned checks to customers and invoices (L21 K2) through the pure rules in <see cref="CheckMatching"/>. Every
/// customer, link, invoice and pledge it reads comes through the customer filter, so someone limited to their own
/// customers is never offered anyone else (<c>docs/dev/security.md</c>, Customer filter).
/// </summary>
public sealed class CheckMatchService(IDocumentStore store, ISalesStore sales, PaymentService payments, GiftService gifts, ICompanyStore companies, IClock clock)
{
    /// <summary>The suggestion for one check; null when the document isn't a check (or is out of reach).</summary>
    public async Task<CheckSuggestion?> SuggestAsync(Guid documentId, CancellationToken ct = default) =>
        await store.GetDocumentAsync(documentId, ct) is { Kind: DocumentKind.CustomerCheck } document
            ? (await SuggestAsync([document], ct))[document.Id]
            : null;

    /// <summary>Suggestions for several checks at once (the Scan checks list), reading the customers and each one's invoices once.</summary>
    public async Task<IReadOnlyDictionary<Guid, CheckSuggestion>> SuggestAsync(IReadOnlyList<CapturedDocument> documents, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, CheckSuggestion>();
        var checks = documents.Where(d => d.Kind == DocumentKind.CustomerCheck).ToList();
        if (checks.Count == 0)
            return result;
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        var all = await sales.ListCustomersAsync(ct);
        var names = all.ToDictionary(c => c.Id, c => c.DisplayName);
        var candidates = Candidates(all);
        var nonprofit = (await companies.GetCompanyAsync(ct))?.Edition == Edition.Nonprofit;
        var invoices = new Dictionary<Guid, IReadOnlyList<InvoiceOwed>>();
        var pledges = new Dictionary<Guid, IReadOnlyList<PledgeOwed>>();
        foreach (var document in checks)
        {
            var payer = await PayerAsync(document, candidates, ct);
            // The customer chosen on the check, when it's one this person reaches; else the one payer that fits.
            var customerId = document.CustomerId is { } chosen && names.ContainsKey(chosen) ? chosen : payer.Chosen;
            InvoiceMatch? match = null;
            PledgeOwed? pledge = null;
            var gift = false;
            if (customerId is { } id)
            {
                if (!invoices.TryGetValue(id, out var open))
                    invoices[id] = open = (await payments.OpenInvoicesAsync(id, ct)).Select(i => new InvoiceOwed(i.Id, i.Number, i.Balance, i.EarlyPaymentDiscountFor(today))).ToList();
                if (document.Total is { } amount and > 0m)
                    match = CheckMatching.Invoices(amount, document.Memo, open);
                gift = nonprofit && match?.Exact != true;
                if (gift && document.Total is { } given and > 0m)
                {
                    if (!pledges.TryGetValue(id, out var owed))
                        pledges[id] = owed = await OpenPledgesAsync(id, today, ct);
                    pledge = CheckMatching.Pledge(given, owed);
                }
            }

            result[document.Id] = new CheckSuggestion(payer, customerId, match, gift, pledge, today) { CustomerName = customerId is { } c ? names[c] : null };
        }

        return result;
    }

    /// <summary>The payer of a check among the active customers this person reaches (used when a check is read, too).</summary>
    internal static async Task<PayerMatch> PayerAsync(IDocumentStore store, ISalesStore sales, CapturedDocument document, CancellationToken ct) =>
        await PayerAsync(store, document, Candidates(await sales.ListCustomersAsync(ct)), ct);

    private Task<PayerMatch> PayerAsync(CapturedDocument document, IReadOnlyList<PayerCandidate> candidates, CancellationToken ct) =>
        PayerAsync(store, document, candidates, ct);

    private static async Task<PayerMatch> PayerAsync(IDocumentStore store, CapturedDocument document, IReadOnlyList<PayerCandidate> candidates, CancellationToken ct)
    {
        IReadOnlyCollection<Guid> linked = document.PayerAccountHash is { } hash
            ? (await store.ListPayerLinksAsync(hash, ct)).Select(l => l.CustomerId).ToHashSet()
            : [];
        return CheckMatching.Payer(document.Party, document.PayerAddress, linked, candidates);
    }

    private static List<PayerCandidate> Candidates(IEnumerable<Customer> customers) =>
        customers.Where(c => c.IsActive).Select(c => new PayerCandidate(c.Id, c.DisplayName, c.CompanyName, c.BillingAddress, c.ShippingAddress)).ToList();

    private async Task<IReadOnlyList<PledgeOwed>> OpenPledgesAsync(Guid donorId, DateOnly today, CancellationToken ct) =>
        (await gifts.ListPledgesAsync(donorId, ct))
            .Where(p => p.Balance > 0m)
            .Select(p => new PledgeOwed(p.Pledge.Id, p.Pledge.Number, p.Pledge.Date, p.Balance, Math.Max(0m, p.Pledge.DueBy(today) - p.Paid)))
            .ToList();
}
