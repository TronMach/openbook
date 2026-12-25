using OpenBook.Domain.Ledger;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Sales;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Application.SalesTax;

/// <summary>One filing period of an agency: the tax charged in it and what's left of that to pay.</summary>
/// <param name="Tax">The tax charged for the period, whether paid or not: what its return reports.</param>
/// <param name="Unpaid">What's left of it after every payment, this period's own first and then whatever pays the oldest.</param>
/// <param name="Paid">A payment has been recorded for the period, in full or not.</param>
public sealed record TaxPeriod(TaxAgency Agency, DateOnly From, DateOnly To, decimal Tax, decimal Unpaid, bool Filed, bool Paid)
{
    public DateOnly DueOn => Agency.DueOn(To);
}

/// <summary>
/// Shares what's been paid to an agency out over its filing periods, so that a period nobody filed keeps its own tax
/// when the next one ends, instead of all of it being counted as the newest period's.
/// </summary>
public static class TaxPeriods
{
    /// <summary>
    /// The documents that charge tax or take it back: a debit from one of these lowers its period's tax. A debit from
    /// anything else (a journal entry, a check, a bill) is a payment.
    /// </summary>
    private static readonly HashSet<string> TaxDocuments = new(StringComparer.Ordinal)
    {
        Invoice.Source, SalesReceipt.Source, CreditMemo.Source, CustomerRefund.Source, BadDebtWriteOff.Source, CustomerPayment.Source,
        VendorCredit.Source, ChannelPayout.Source, ChannelOrderBatch.Source, ChannelReturn.Source,
    };

    /// <summary>The whole filing periods that ended before <paramref name="today"/>, a year back at most, oldest first.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> Completed(FilingFrequency frequency, DateOnly today)
    {
        var periods = new List<(DateOnly From, DateOnly To)>();
        var period = FilingPeriods.LastCompleted(frequency, today);
        var first = period.To.AddDays(1).AddYears(-1);
        while (period.From >= first)
        {
            periods.Insert(0, period);
            period = FilingPeriods.LastCompleted(frequency, period.From);
        }

        return periods;
    }

    /// <param name="broughtForward">The agency's balance (credit-positive) before the first period.</param>
    /// <param name="totals">The agency account's sums by day and source from the first period on (debit-positive).</param>
    /// <param name="payments">The agency's posted sales tax payments, from the first period on or for one of these periods.</param>
    public static IReadOnlyList<TaxPeriod> Share(
        TaxAgency agency, IReadOnlyList<(DateOnly From, DateOnly To)> periods, decimal broughtForward,
        IEnumerable<(DateOnly Date, string Source, decimal Amount)> totals, IReadOnlyCollection<SalesTaxPayment> payments, IReadOnlySet<DateOnly> filed)
    {
        ArgumentNullException.ThrowIfNull(agency);
        ArgumentNullException.ThrowIfNull(periods);
        ArgumentNullException.ThrowIfNull(totals);
        ArgumentNullException.ThrowIfNull(payments);
        ArgumentNullException.ThrowIfNull(filed);

        // One slot before the periods for what was owed already, and one after them for the period under way.
        var tax = new decimal[periods.Count + 2];
        int Slot(DateOnly date) => date < periods[0].From ? 0 : date > periods[^1].To ? periods.Count + 1 : 1 + periods.TakeWhile(p => p.To < date).Count();
        tax[0] = broughtForward;
        var pool = 0m;
        foreach (var (date, source, amount) in totals)
        {
            if (source == SalesTaxPayment.Source)
                continue; // They come from the payments themselves, which say what they're for.
            if (amount > 0m && !TaxDocuments.Contains(source))
                pool += amount;
            else
                tax[Slot(date)] -= amount;
        }

        var left = (decimal[])tax.Clone();
        var paid = new HashSet<int>();
        foreach (var payment in payments)
        {
            var amount = payment.LiabilitySettled;
            if (payment.PeriodEnd is { } end)
            {
                var slot = Slot(end);
                paid.Add(slot);
                var own = Math.Clamp(amount, 0m, Math.Max(0m, left[slot]));
                left[slot] -= own;
                amount -= own;
            }

            pool += amount;
        }

        // A period with more tax given back than charged is a credit towards the others.
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] < 0m)
                (pool, left[i]) = (pool - left[i], 0m);
        }

        for (var i = 0; i < left.Length && pool > 0m; i++)
        {
            var own = Math.Min(pool, left[i]);
            left[i] -= own;
            pool -= own;
        }

        return [.. periods.Select((p, i) => new TaxPeriod(agency, p.From, p.To, tax[i + 1], left[i + 1], filed.Contains(p.To), paid.Contains(i + 1)))];
    }
}
