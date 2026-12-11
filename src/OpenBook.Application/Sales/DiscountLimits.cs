using System.Globalization;
using OpenBook.Application.Accounts;
using OpenBook.Application.Pricing;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>
/// The discount limit of the person saving a document (<see cref="Domain.Companies.PermissionSet.MaxDiscountPercent"/>,
/// L22 S6): how far each item line may go below the customer's own price (<see cref="PricingContext.Quote"/>: price list,
/// then level and rules, then the item's price), counting the document's discounts too. A line's discount and the
/// document's combine (10% off a line and 10% off the document is 19% off). The discount lines and negative lines on
/// income accounts are the document's discount, as a share of its item lines. Lines that pass on costs, time or mileage,
/// and items with no price, aren't discounts. People without a limit, and jobs, are never checked.
/// </summary>
public sealed class DiscountLimits(CustomerAccess access, PricingService pricing, ISalesStore store, AccountService accounts)
{
    public Task<decimal?> LimitAsync(CancellationToken ct = default) => access.MaxDiscountPercentAsync(ct);

    /// <summary>Why the lines go past the person's limit, one per line; empty when they don't, or the person has no limit.</summary>
    /// <param name="customer">Null for a sale to no one in particular, priced against the items' own prices.</param>
    /// <param name="before">The lines of the document being changed: lines left at the price they had, and a discount no larger than it was, aren't asked about again.</param>
    public async Task<IReadOnlyList<string>> ReasonsAsync(Customer? customer, DateOnly date, IReadOnlyList<SalesLine> lines, IReadOnlyList<SalesLine>? before = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return await LimitAsync(ct) is { } limit ? await ReasonsAsync(limit, customer, date, lines, before, ct) : [];
    }

    /// <summary>Refuses lines past the person's limit: for invoices and sales receipts, which aren't held for approval.</summary>
    public async Task EnsureWithinAsync(string document, Customer? customer, DateOnly date, IReadOnlyList<SalesLine> lines, IReadOnlyList<SalesLine>? before = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (await LimitAsync(ct) is not { } limit)
            return;
        var reasons = await ReasonsAsync(limit, customer, date, lines, before, ct);
        if (reasons.Count > 0)
            throw new DomainException("sales.discount_over_limit",
                $"This {document} goes past your discount limit of {Percent(limit)}: {string.Join("; ", reasons.Select(r => char.ToLowerInvariant(r[0]) + r[1..]))}. " +
                "Make a quote or sales order instead, which can be approved, or ask someone who can approve discounts to enter it.");
    }

    private async Task<IReadOnlyList<string>> ReasonsAsync(decimal limit, Customer? customer, DateOnly date, IReadOnlyList<SalesLine> lines, IReadOnlyList<SalesLine>? before,
        CancellationToken ct)
    {
        var all = before is null ? lines : [.. lines, .. before];
        var items = await store.GetItemsAsync(all.Select(l => l.ItemId).OfType<Guid>().Distinct().ToList(), ct);
        var chart = await accounts.GetChartAsync(ct);
        bool Counts(SalesLine l) => l.Kind == SalesLineKind.Item && l.ItemId is { } id && items.TryGetValue(id, out var item) && !item.IsRetainage
            && l.PriceSource is not (SalesLine.BillableExpensePrice or SalesLine.BillableTimePrice or SalesLine.BillableMileagePrice);

        // A negative line on an income account takes money off the sale; one on a liability spends a gift card or deposit.
        decimal DocumentDiscount(IReadOnlyList<SalesLine> of)
        {
            var gross = of.Where(l => Counts(l) && l.Amount > 0m).Sum(l => l.Amount);
            var off = -of.Where(l => l.Kind is SalesLineKind.DiscountAmount or SalesLineKind.DiscountPercent).Sum(l => l.Amount)
                - of.Where(l => Counts(l) && l.Amount < 0m && l.IncomeAccountId is { } a && chart.Find(a)?.Type is AccountType.Income or AccountType.OtherIncome).Sum(l => l.Amount);
            return gross > 0m && off > 0m ? Math.Min(off / gross, 1m) : 0m;
        }

        var reasons = new List<string>();
        var discount = DocumentDiscount(lines);
        var discountPercent = Round(discount * 100m);
        if (discountPercent > limit && (before is null || discount > DocumentDiscount(before)))
            reasons.Add($"The discount lines take {Percent(discountPercent)} off");

        var kept = before?.Where(Counts).Select(l => (l.ItemId, l.Rate)).ToHashSet();
        var context = await pricing.ContextAsync(customer, ct);
        // In the item's own unit, as SalesLineBuilder prices them: a line's rate is per its unit (a case of 12, say).
        var quantities = PricingContext.Quantities(lines.Where(l => l.Kind == SalesLineKind.Item).Select(l => (l.ItemId, l.BaseQuantity)));
        foreach (var line in lines.Where(l => Counts(l) && l.Quantity > 0m && l.Rate >= 0m).OrderBy(l => l.LineNumber))
        {
            if (kept?.Contains((line.ItemId, line.Rate)) == true)
                continue;
            var item = items[line.ItemId!.Value];
            var price = context.Quote(item, date, quantities[item.Id]).InUnit(item, line.UnitName).Price;
            if (price <= 0m || line.Rate >= price)
                continue;
            var own = 1m - line.Rate / price;
            var combined = Round((1m - (1m - own) * (1m - discount)) * 100m);
            if (combined <= limit)
                continue;
            // The quantity is part of the text, so an approval (kept only for the same text) doesn't outlive a change of quantity.
            var quantity = line.Quantity.ToString("#,##0.####", CultureInfo.CurrentCulture) + (line.UnitName is { } unit ? " " + unit : "");
            var text = $"Line {line.LineNumber} ({TextCleaning.Cut(line.Description ?? items[line.ItemId.Value].Name, 60)}): {quantity} at {Money(line.Rate)} is {Percent(Round(own * 100m))} below {(customer is null ? "the" : $"{customer.DisplayName}'s")} price of {Money(price)}";
            reasons.Add(discount > 0m ? $"{text}, {Percent(combined)} with the discount lines" : text);
        }

        return reasons;
    }

    private static decimal Round(decimal percent) => decimal.Round(percent, 2, MidpointRounding.AwayFromZero);

    public static string Percent(decimal percent) => percent.ToString("0.##", CultureInfo.CurrentCulture) + "%";

    private static string Money(decimal amount) => amount.ToString("#,##0.00##", CultureInfo.CurrentCulture);
}
