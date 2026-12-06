namespace OpenBook.Domain.Documents;

/// <summary>Which rule found the payer of a check (L21 K2), in the order they're tried.</summary>
public enum PayerRule
{
    /// <summary>Nobody fits.</summary>
    None,

    /// <summary>A person confirmed this account's checks as theirs before (<see cref="CheckPayerLink"/>).</summary>
    SameAccount,

    /// <summary>The payer printed on the check is the customer's name or company name.</summary>
    Name,

    /// <summary>The address printed on the check is the customer's billing or shipping address.</summary>
    Address,
}

/// <summary>Which rule spread a check's amount over the customer's open invoices (L21 K2), in the order they're tried.</summary>
public enum InvoiceRule
{
    /// <summary>No amount, or nothing open: it's all credit.</summary>
    None,

    /// <summary>One invoice comes to exactly the amount (with its early payment discount, if that's what makes it exact).</summary>
    ExactAmount,

    /// <summary>The memo line names the invoices it pays.</summary>
    MemoNumber,

    /// <summary>Several invoices add up to exactly the amount.</summary>
    AddsUp,

    /// <summary>Nothing fits exactly: the oldest first, with what's left as the customer's credit.</summary>
    OldestFirst,
}

/// <summary>A customer as the payer matching sees one.</summary>
public sealed record PayerCandidate(Guid Id, string Name, string? CompanyName, string? BillingAddress, string? ShippingAddress);

/// <summary>Who may have sent a check: the customers the first rule that found any fits, narrowed by the later rules when they leave some.</summary>
/// <param name="Rule">The rule that found them.</param>
/// <param name="Narrowed">Whether a later rule narrowed the first rule's customers (a shared name told apart by the address).</param>
public sealed record PayerMatch(PayerRule Rule, IReadOnlyList<PayerCandidate> Customers, bool Narrowed = false)
{
    public static readonly PayerMatch Nobody = new(PayerRule.None, []);

    /// <summary>The customer to choose: only when exactly one fits, never one of several.</summary>
    public Guid? Chosen => Customers.Count == 1 ? Customers[0].Id : null;

    /// <summary>Several customers fit equally: a person chooses.</summary>
    public bool Tied => Customers.Count > 1;
}

/// <summary>An open invoice as the amount matching sees one: in the order the payment page lists them (oldest due first).</summary>
/// <param name="Balance">What's still owed.</param>
/// <param name="Discount">The early payment discount still available on the day the payment is received (0 for none).</param>
public sealed record InvoiceOwed(Guid Id, string Number, decimal Balance, decimal Discount = 0m)
{
    /// <summary>What settles it in full: the balance less the discount.</summary>
    public decimal Due => Balance - Discount;
}

/// <summary>Part of a check applied to one invoice: money plus any early payment discount taken.</summary>
public sealed record InvoiceApplication(Guid InvoiceId, string Number, decimal Amount, decimal Discount);

/// <summary>How a check's amount settles open invoices, and what's left as credit.</summary>
/// <param name="SameAmount">How many open invoices came to the amount when <see cref="InvoiceRule.ExactAmount"/> chose the oldest of several.</param>
public sealed record InvoiceMatch(InvoiceRule Rule, IReadOnlyList<InvoiceApplication> Applications, decimal Credit, int SameAmount = 0)
{
    public decimal Applied => Applications.Sum(a => a.Amount);
    public decimal Discount => Applications.Sum(a => a.Discount);

    /// <summary>Whether the amount was matched exactly (no guess about which invoices it pays).</summary>
    public bool Exact => Rule is (InvoiceRule.ExactAmount or InvoiceRule.MemoNumber or InvoiceRule.AddsUp) && Credit == 0m;
}

/// <summary>An open pledge of a donor, with what's still owed on it and what the schedule expects by now.</summary>
public sealed record PledgeOwed(Guid Id, int Number, DateOnly Date, decimal Balance, decimal DueNow);

/// <summary>
/// Matching a check to the books (L21 K2): the payer to a customer (or donor), and the amount to open invoices or a
/// pledge. Pure: the caller passes only what the person may reach (the customer filter has already left out
/// everyone else's customers and invoices), so nothing here can suggest a customer outside it.
/// </summary>
public static class CheckMatching
{
    /// <summary>Invoices the adding-up search looks at (the oldest), and the most steps it takes before giving up.</summary>
    public const int SearchInvoices = 16;

    public const int SearchSteps = 20_000;

    /// <summary>
    /// The payer, trying in order: customers whose account was confirmed on an earlier check, the printed payer's name
    /// against each customer's name and company name, then the printed address. The first rule that finds anyone wins;
    /// when it finds several, the later rules narrow them down if they leave anyone (a shared company name told apart by
    /// the address), and a tie that remains is left for a person.
    /// </summary>
    /// <param name="linked">The customers the check's account was confirmed for before.</param>
    public static PayerMatch Payer(string? payer, string? address, IReadOnlyCollection<Guid> linked, IReadOnlyList<PayerCandidate> customers)
    {
        var byAccount = customers.Where(c => linked.Contains(c.Id)).ToList();
        var byName = Names(payer) is { Count: > 0 } names ? customers.Where(c => SameName(names, c)).ToList() : [];
        var street = AddressKey.Of(address);
        var byAddress = street is null ? [] : customers.Where(c => SameAddress(street, c)).ToList();

        var rules = new (PayerRule Rule, List<PayerCandidate> Found)[] { (PayerRule.SameAccount, byAccount), (PayerRule.Name, byName), (PayerRule.Address, byAddress) };
        for (var i = 0; i < rules.Length; i++)
        {
            var (rule, found) = rules[i];
            if (found.Count == 0)
                continue;
            var narrowed = false;
            foreach (var (_, later) in rules.Skip(i + 1))
            {
                if (found.Count < 2)
                    break;
                var both = found.Where(c => later.Any(l => l.Id == c.Id)).ToList();
                if (both.Count > 0 && both.Count < found.Count)
                    (found, narrowed) = (both, true);
            }

            return new PayerMatch(rule, found.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(), narrowed);
        }

        return PayerMatch.Nobody;
    }

    /// <summary>
    /// The amount over the open invoices (in the payment page's order, oldest due first), trying in order: one invoice of
    /// exactly the amount (the full balance, else the balance less its early payment discount; the oldest when several
    /// do, unless the memo names one of them); the invoices the memo line names; invoices that add up exactly (a capped
    /// search, older invoices first, the discounted amounts before the full ones); otherwise the oldest first, taking
    /// discounts as the payment page does, with what's left as credit.
    /// </summary>
    public static InvoiceMatch Invoices(decimal amount, string? memo, IReadOnlyList<InvoiceOwed> open)
    {
        if (amount <= 0m)
            return new InvoiceMatch(InvoiceRule.None, [], 0m);
        var invoices = open.Where(i => i.Balance > 0m).ToList();
        if (invoices.Count == 0)
            return new InvoiceMatch(InvoiceRule.None, [], amount);
        var named = InvoicesNamed(memo, invoices);

        foreach (var withDiscount in new[] { false, true })
        {
            var same = invoices.Where(i => withDiscount ? i.Discount > 0m && i.Due == amount : i.Balance == amount).ToList();
            if (same.Count == 0)
                continue;
            var pick = same.FirstOrDefault(i => named.Contains(i)) ?? same[0];
            return new InvoiceMatch(InvoiceRule.ExactAmount, [Settle(pick, withDiscount)], 0m, same.Count > 1 ? same.Count : 0);
        }

        if (named.Count > 0)
        {
            // The named invoices first, then the rest oldest first; what's left over is credit.
            var spread = Spread(amount, [.. named, .. invoices.Where(i => !named.Contains(i))]);
            return spread with { Rule = InvoiceRule.MemoNumber };
        }

        if (AddsUp(amount, invoices) is { } subset)
            return new InvoiceMatch(InvoiceRule.AddsUp, subset, 0m);

        return Spread(amount, invoices) with { Rule = InvoiceRule.OldestFirst };
    }

    /// <summary>
    /// The pledge a gift of this amount pays, if one fits: an open pledge whose balance is the amount, else one whose
    /// installments due by now come to it, else the oldest whose balance covers it. None when the gift is more than any
    /// pledge has left.
    /// </summary>
    public static PledgeOwed? Pledge(decimal amount, IReadOnlyList<PledgeOwed> open)
    {
        if (amount <= 0m)
            return null;
        var pledges = open.Where(p => p.Balance > 0m).OrderBy(p => p.Date).ThenBy(p => p.Number).ToList();
        return pledges.FirstOrDefault(p => p.Balance == amount)
            ?? pledges.FirstOrDefault(p => Math.Min(p.DueNow, p.Balance) == amount)
            ?? pledges.FirstOrDefault(p => p.Balance >= amount);
    }

    private static InvoiceApplication Settle(InvoiceOwed invoice, bool withDiscount) =>
        withDiscount ? new(invoice.Id, invoice.Number, invoice.Due, invoice.Discount) : new(invoice.Id, invoice.Number, invoice.Balance, 0m);

    /// <summary>As the payment page spreads a typed amount: each invoice settled in full (with its discount) while the money lasts, then part of the next.</summary>
    private static InvoiceMatch Spread(decimal amount, IReadOnlyList<InvoiceOwed> invoices)
    {
        var remaining = amount;
        var applications = new List<InvoiceApplication>();
        foreach (var invoice in invoices)
        {
            if (remaining <= 0m)
                break;
            if (invoice.Due > 0m && remaining >= invoice.Due)
            {
                applications.Add(Settle(invoice, invoice.Discount > 0m));
                remaining -= invoice.Due;
            }
            else
            {
                var part = Math.Min(remaining, invoice.Balance);
                applications.Add(new InvoiceApplication(invoice.Id, invoice.Number, part, 0m));
                remaining -= part;
            }
        }

        return new InvoiceMatch(InvoiceRule.OldestFirst, applications, remaining);
    }

    /// <summary>
    /// Two or more of the oldest invoices whose amounts add up to exactly the amount: first with each one's early payment
    /// discount taken where it has one, then at full balances. A depth-first search that tries to include each older
    /// invoice before leaving it out, so the first answer found leans to the oldest; capped by <see cref="SearchSteps"/>.
    /// </summary>
    private static List<InvoiceApplication>? AddsUp(decimal amount, List<InvoiceOwed> invoices)
    {
        var oldest = invoices.Take(SearchInvoices).ToList();
        foreach (var withDiscount in new[] { true, false })
        {
            if (withDiscount && oldest.All(i => i.Discount == 0m))
                continue;
            var values = oldest.Select(i => withDiscount ? i.Due : i.Balance).ToArray();
            // What the invoices from each position on can still add, to stop early.
            var rest = new decimal[values.Length + 1];
            for (var i = values.Length - 1; i >= 0; i--)
                rest[i] = rest[i + 1] + Math.Max(0m, values[i]);
            var chosen = new List<int>();
            var steps = 0;
            if (Search(0, amount))
                return chosen.Select(i => Settle(oldest[i], withDiscount && oldest[i].Discount > 0m)).ToList();

            bool Search(int at, decimal left)
            {
                if (left == 0m)
                    return chosen.Count >= 2;
                if (at == values.Length || left < 0m || rest[at] < left || ++steps > SearchSteps)
                    return false;
                if (values[at] > 0m)
                {
                    chosen.Add(at);
                    if (Search(at + 1, left - values[at]))
                        return true;
                    chosen.RemoveAt(chosen.Count - 1);
                }

                return Search(at + 1, left);
            }
        }

        return null;
    }

    /// <summary>
    /// The open invoices the memo names: each run of digits in the memo against each invoice number's own digits
    /// (leading zeros ignored, so "Inv #1043" and "INV-01043" name invoice 1043), in the order the memo names them.
    /// A number that's the same as several invoices' digits names them all.
    /// </summary>
    private static List<InvoiceOwed> InvoicesNamed(string? memo, List<InvoiceOwed> invoices)
    {
        if (string.IsNullOrWhiteSpace(memo))
            return [];
        var named = new List<InvoiceOwed>();
        foreach (var run in DigitRuns(memo))
        {
            foreach (var invoice in invoices.Where(i => !named.Contains(i) && DigitRuns(i.Number).LastOrDefault() == run))
                named.Add(invoice);
        }

        return named;
    }

    private static IEnumerable<string> DigitRuns(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var digit = i < text.Length && char.IsAsciiDigit(text[i]);
            if (digit && start < 0)
                start = i;
            else if (!digit && start >= 0)
            {
                var run = text[start..i].TrimStart('0');
                if (run.Length > 0)
                    yield return run;
                start = -1;
            }
        }
    }

    // Names.

    private static readonly HashSet<string> Suffixes = new(StringComparer.Ordinal)
    {
        "INC", "INCORPORATED", "LLC", "LLP", "LP", "LTD", "LIMITED", "CO", "CORP", "CORPORATION", "COMPANY", "PLC", "PC", "PLLC",
        "MR", "MRS", "MS", "MISS", "DR", "JR", "SR", "II", "III", "IV",
    };

    private static readonly string[] Joins = ["&", " AND ", " OR ", "\n", "/", ";"];

    /// <summary>
    /// The payer's name as keys: each person or business on the check (joint payers "John and Mary Smith" or "John Smith
    /// or Mary Smith" give one key each), as their words sorted, without punctuation, initials, titles or business
    /// endings, so "SMITH, JOHN A" is "John Smith" and "Acme Corp." is "Acme".
    /// </summary>
    internal static List<string> Names(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return [];
        var text = " " + name.ToUpperInvariant().Replace('\r', '\n') + " ";
        var parts = new List<string> { text };
        foreach (var join in Joins)
            parts = parts.SelectMany(p => p.Split(join)).ToList();
        var keys = parts.Select(Key).Where(k => k.Length > 0).ToList();
        // "John and Mary Smith": the first person takes the shared family name.
        var words = parts.Select(Words).ToList();
        if (words.Count == 2 && words[0].Count == 1 && words[1].Count >= 2)
            keys.Add(string.Join(' ', new[] { words[0][0], words[1][^1] }.Order(StringComparer.Ordinal)));
        // The whole name as printed counts too ("Smith & Sons").
        keys.Add(Key(text));
        return keys.Where(k => k.Length > 0).Distinct().ToList();
    }

    private static bool SameName(List<string> names, PayerCandidate customer) =>
        names.Contains(Key(customer.Name)) || (customer.CompanyName is { } company && names.Contains(Key(company)));

    private static string Key(string name) => string.Join(' ', Words(name).Order(StringComparer.Ordinal));

    private static List<string> Words(string name)
    {
        var words = new string(name.ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : c == '\'' ? '\0' : ' ').Where(c => c != '\0').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1 && !Suffixes.Contains(w))
            .ToList();
        return words;
    }

    // Addresses.

    private static bool SameAddress(AddressKey street, PayerCandidate customer) =>
        street.Matches(AddressKey.Of(customer.BillingAddress)) || street.Matches(AddressKey.Of(customer.ShippingAddress));

    /// <summary>
    /// An address as its street line (the first part with a house number, its words shortened the postal way) and its
    /// postal code when it has one. Two addresses match on the street line; when both have a postal code it must agree too.
    /// </summary>
    internal sealed record AddressKey(string Street, string? Postal)
    {
        private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
        {
            ["STREET"] = "ST", ["AVENUE"] = "AVE", ["AV"] = "AVE", ["ROAD"] = "RD", ["DRIVE"] = "DR", ["LANE"] = "LN", ["BOULEVARD"] = "BLVD",
            ["COURT"] = "CT", ["PLACE"] = "PL", ["PARKWAY"] = "PKWY", ["HIGHWAY"] = "HWY", ["CIRCLE"] = "CIR", ["TERRACE"] = "TER",
            ["SQUARE"] = "SQ", ["TRAIL"] = "TRL", ["WAY"] = "WAY", ["SUITE"] = "STE", ["APARTMENT"] = "APT", ["UNIT"] = "UNIT", ["FLOOR"] = "FL",
            ["NORTH"] = "N", ["SOUTH"] = "S", ["EAST"] = "E", ["WEST"] = "W", ["NORTHEAST"] = "NE", ["NORTHWEST"] = "NW",
            ["SOUTHEAST"] = "SE", ["SOUTHWEST"] = "SW", ["POST"] = "PO", ["OFFICE"] = "", ["BOX"] = "BOX",
        };

        /// <summary>Kinds of road, which end the street.</summary>
        private static readonly HashSet<string> Roads = new(StringComparer.Ordinal) { "ST", "AVE", "RD", "DR", "LN", "BLVD", "CT", "PL", "PKWY", "HWY", "CIR", "TER", "SQ", "TRL", "WAY" };

        public bool Matches(AddressKey? other) =>
            other is not null && other.Street == Street && (Postal is null || other.Postal is null || other.Postal == Postal);

        public static AddressKey? Of(string? address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return null;
            var parts = address.ToUpperInvariant().Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var street = parts.FirstOrDefault(p => p.Any(char.IsAsciiDigit) && p.Any(char.IsLetter));
            if (street is null)
                return null;
            var words = new string(street.Replace(".", "").Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => Short.TryGetValue(w, out var s) ? s : w.TrimEnd('.'))
                .Where(w => w.Length > 0)
                .ToList();
            if (words.Count < 2)
                return null;
            // The street ends at its kind of road ("St", "Ave"): an apartment or unit after it, or the town when the
            // address is written on one line, isn't part of it, so "77 Oak Ave Unit 4" and "77 Oak Avenue" are one street.
            var road = words.FindIndex(1, Roads.Contains);
            var rest = road > 0 ? words.Skip(road + 1).ToList() : [];
            if (road > 0)
                words = words.Take(road + 1).ToList();
            // The postal code: the last five-digit run (with or without its four more) after the street.
            var after = parts.SkipWhile(p => p != street).Skip(1).SelectMany(p => p.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries));
            var postal = rest.Concat(after).LastOrDefault(w => w.Length == 5 && w.All(char.IsAsciiDigit));
            return new AddressKey(string.Join(' ', words), postal);
        }
    }
}
