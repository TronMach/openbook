namespace OpenBook.Application.Reporting;

using SplitLine = (Guid AccountId, Guid? ClassId, decimal Amount);

/// <summary>
/// How cash basis splits what settles a document over its lines. Each settlement takes the difference between the
/// proportional shares of all settled up to and including it and of all settled before it, in date order, so rounding
/// doesn't build up and the last settlement lands every line on its own figure. Credit applied to the document brings no
/// money, so it settles nothing: from its date on, the payments are for what it left (<see cref="Less"/>), and what was
/// paid before moves between the accounts on that date. A date's figures never depend on what comes after it. The split
/// is worked out from all of a document's settlements, whatever the report's range, so any range gives the same answer
/// for each one.
/// </summary>
internal sealed class SettlementPlan
{
    private readonly Dictionary<(Guid Document, Guid Source), IReadOnlyList<SplitLine>> _parts = [];

    /// <summary>One settlement of a document: <paramref name="Source"/> is the payment, application or refund.</summary>
    internal readonly record struct Turn(Guid Source, DateOnly Date, decimal Amount);

    /// <summary>Credit applied to a document: what it took off each of the credit's accounts.</summary>
    internal readonly record struct Credit(Guid Source, DateOnly Date, IReadOnlyList<SplitLine> Lines);

    /// <summary>
    /// What <paramref name="source"/> settled of each account and class of <paramref name="document"/>. For credit applied
    /// to it, how what was already paid moves between them, adding up to nothing.
    /// </summary>
    public IReadOnlyList<SplitLine> Of(Guid document, Guid source) =>
        _parts.GetValueOrDefault((document, source)) ?? [];

    public void Add(Guid document, IReadOnlyList<SplitLine> lines, IEnumerable<Turn> turns, IEnumerable<Credit>? credits = null)
    {
        if (lines.Count == 0 || lines.Sum(l => l.Amount) == 0m)
            return;

        // On one day: credit first, then money in, then money taken back.
        var ordered = turns.GroupBy(t => t.Source).Select(g => (Turn: new Turn(g.Key, g.Min(t => t.Date), g.Sum(t => t.Amount)), Credit: (IReadOnlyList<SplitLine>?)null))
            .Concat((credits ?? []).Select(c => (Turn: new Turn(c.Source, c.Date, 0m), Credit: (IReadOnlyList<SplitLine>?)c.Lines)))
            .OrderBy(e => e.Turn.Date).ThenBy(e => e.Credit is null).ThenBy(e => e.Turn.Amount < 0m).ThenBy(e => e.Turn.Source).ToList();

        var taken = new List<SplitLine>();
        IReadOnlyList<SplitLine> before = [], left = lines;
        var settled = 0m;
        foreach (var (turn, credit) in ordered)
        {
            settled += turn.Amount;
            if (credit is not null)
            {
                taken.AddRange(credit);
                left = Less(lines, taken);
            }

            var now = Split(settled, lines, left, taken);
            _parts[(document, turn.Source)] = Less(now, before);
            before = now;
        }
    }

    /// <summary>What <paramref name="settled"/> comes to by account, of a document that credits took <paramref name="taken"/> off.</summary>
    private static List<SplitLine> Split(decimal settled, IReadOnlyList<SplitLine> lines, IReadOnlyList<SplitLine> left, List<SplitLine> taken)
    {
        if (settled == 0m)
            return [];
        var total = left.Sum(l => l.Amount);
        if (taken.Count > 0 && settled > total)
        {
            // More was paid than the credits left: a payment that came back later, once what it paid was credited instead.
            // Until then it had paid for part of what they took off too.
            return [.. left, .. Proportionally(settled - total, taken)];
        }

        return Proportionally(settled, total == 0m ? lines : left);
    }

    /// <summary>In proportion to the lines, in cents, the last one taking what rounding leaves.</summary>
    private static List<SplitLine> Proportionally(decimal amount, IReadOnlyList<SplitLine> lines)
    {
        var total = lines.Sum(l => l.Amount);
        var parts = new List<SplitLine>(lines.Count);
        var allocated = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var share = i == lines.Count - 1 ? amount - allocated : decimal.Round(amount * lines[i].Amount / total, 2, MidpointRounding.AwayFromZero);
            allocated += share;
            parts.Add((lines[i].AccountId, lines[i].ClassId, share));
        }

        return parts;
    }

    /// <summary>
    /// How much of a document's lines, and of what credits took off them, <paramref name="settled"/> is for: the split of
    /// <see cref="Add"/> as two shares, for figures worked out from the documents themselves (the sales tax report).
    /// </summary>
    /// <param name="settled">Paid on the document so far, less what came back.</param>
    /// <param name="total">The document's total.</param>
    /// <param name="taken">Credit applied to it so far.</param>
    public static (decimal Document, decimal Taken) Shares(decimal settled, decimal total, decimal taken)
    {
        var left = total - taken;
        if (settled == 0m || total == 0m)
            return (0m, 0m);
        if (taken != 0m && settled > left)
            return (1m, 1m - (settled - left) / taken);
        return left == 0m ? (settled / total, 0m) : (settled / left, settled / left);
    }

    /// <summary>
    /// A document's lines less what credits took off them, by account and class: they settle what the credit left, or an
    /// untaxed credit would move income into tax.
    /// </summary>
    private static List<SplitLine> Less(IReadOnlyList<SplitLine> lines, IReadOnlyList<SplitLine> taken) =>
        [.. lines.Concat(taken.Select(t => (t.AccountId, t.ClassId, Amount: -t.Amount)))
            .GroupBy(l => (l.AccountId, l.ClassId))
            .Select(g => (g.Key.AccountId, g.Key.ClassId, Amount: g.Sum(l => l.Amount)))
            .Where(l => l.Amount != 0m)];
}
