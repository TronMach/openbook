using OpenBook.Domain.Documents;

namespace OpenBook.Domain.Tests;

/// <summary>L21 K2: matching a check's payer to a customer, and its amount to open invoices or a pledge.</summary>
public sealed class CheckMatchingTests
{
    private static readonly PayerCandidate Ana = new(Guid.NewGuid(), "Ana Lopez", null, "1 Elm Street\nSpringfield, IL 62704", null);
    private static readonly PayerCandidate Acme = new(Guid.NewGuid(), "Acme", "Acme Corporation", "500 Industrial Parkway\nDayton, OH 45402", null);
    private static readonly PayerCandidate AcmeWest = new(Guid.NewGuid(), "Acme West", "Acme Corporation", "9 Harbor Blvd\nOakland CA 94607", null);
    private static readonly PayerCandidate Smith = new(Guid.NewGuid(), "Smith, John", null, null, "77 Oak Avenue, Unit 4\nSalem OR 97301");
    private static readonly PayerCandidate[] Everyone = [Ana, Acme, AcmeWest, Smith];

    private static PayerMatch Payer(string? payer, string? address = null, params Guid[] linked) => CheckMatching.Payer(payer, address, linked, Everyone);

    [Fact]
    public void An_account_confirmed_before_wins_over_the_name_and_the_address()
    {
        var match = Payer("Ana Lopez", "1 Elm St, Springfield IL 62704", Smith.Id);
        Assert.Equal((PayerRule.SameAccount, Smith.Id), (match.Rule, match.Chosen));
    }

    [Theory]
    [InlineData("Ana Lopez")]
    [InlineData("ANA M. LOPEZ")]
    [InlineData("Lopez, Ana")]
    [InlineData("Mrs. Ana Lopez")]
    public void The_name_on_the_check_finds_the_customer_whatever_the_order_initials_or_title(string printed)
    {
        var match = Payer(printed);
        Assert.Equal((PayerRule.Name, Ana.Id), (match.Rule, match.Chosen));
    }

    [Theory]
    [InlineData("John Smith")]
    [InlineData("JOHN A SMITH OR MARY SMITH")]
    [InlineData("John and Mary Smith")]
    [InlineData("Mary Smith & John Smith")]
    public void A_joint_check_finds_either_payer(string printed) => Assert.Equal(Smith.Id, Payer(printed).Chosen);

    [Fact]
    public void A_company_name_counts_and_business_endings_are_ignored()
    {
        var match = CheckMatching.Payer("ACME CORP.", null, [], [Ana, Acme with { Name = "Acme Supplies" }]);
        Assert.Equal((PayerRule.Name, Acme.Id), (match.Rule, match.Chosen));
    }

    [Fact]
    public void Two_customers_with_the_name_are_a_tie_and_neither_is_chosen()
    {
        var match = Payer("ACME CORPORATION");
        Assert.Equal(PayerRule.Name, match.Rule);
        Assert.True(match.Tied);
        Assert.Null(match.Chosen);
        Assert.Equal(new[] { Acme.Id, AcmeWest.Id }, match.Customers.Select(c => c.Id));
    }

    [Fact]
    public void The_address_tells_customers_of_the_same_name_apart()
    {
        var match = Payer("Acme Corporation", "9 Harbor Boulevard, Oakland, CA 94607");
        Assert.Equal((PayerRule.Name, AcmeWest.Id, true), (match.Rule, match.Chosen, match.Narrowed));
    }

    [Fact]
    public void An_account_confirmed_for_two_customers_is_a_tie_unless_the_name_tells_them_apart()
    {
        Assert.True(Payer("Someone Else", null, Ana.Id, Smith.Id).Tied);
        var told = Payer("Ana Lopez", null, Ana.Id, Smith.Id);
        Assert.Equal((PayerRule.SameAccount, Ana.Id), (told.Rule, told.Chosen));
    }

    [Theory]
    [InlineData("1 Elm St, Springfield IL 62704")]
    [InlineData("1 ELM STREET\nSPRINGFIELD IL 62704-1234")]
    [InlineData("1 Elm St.")]
    [InlineData("1 Elm St Springfield IL 62704")]
    public void The_address_finds_the_customer_when_the_name_doesnt(string address)
    {
        var match = Payer("A. Lopez Trust", address);
        Assert.Equal((PayerRule.Address, Ana.Id), (match.Rule, match.Chosen));
    }

    [Fact]
    public void The_shipping_address_counts_and_a_different_postal_code_doesnt_match()
    {
        Assert.Equal(Smith.Id, Payer(null, "77 Oak Ave Unit 4, Salem OR 97301").Chosen);
        Assert.Equal(PayerRule.None, Payer(null, "1 Elm St, Springfield IL 62999").Rule);
        Assert.Equal(PayerRule.None, Payer(null, "2 Elm St, Springfield IL 62704").Rule);
    }

    [Fact]
    public void Nobody_fits_without_a_payer_an_address_or_a_link()
    {
        Assert.Equal(PayerMatch.Nobody, Payer(null));
        Assert.Equal(PayerRule.None, Payer("Zed Unknown", "PO Box 9, Nowhere").Rule);
        // Only the customers passed in are ever suggested: someone out of reach isn't in the list at all.
        Assert.Equal(PayerRule.None, CheckMatching.Payer("Ana Lopez", null, [Ana.Id], [Acme]).Rule);
    }

    // Invoices.

    private static readonly InvoiceOwed I1001 = new(Guid.NewGuid(), "1001", 100m);
    private static readonly InvoiceOwed I1002 = new(Guid.NewGuid(), "1002", 250m);
    private static readonly InvoiceOwed I1003 = new(Guid.NewGuid(), "1003", 40m);
    private static readonly InvoiceOwed I1004 = new(Guid.NewGuid(), "INV-1004", 250m);

    private static InvoiceMatch Invoices(decimal amount, string? memo = null, params InvoiceOwed[] open) =>
        CheckMatching.Invoices(amount, memo, open.Length == 0 ? [I1001, I1002, I1003] : open);

    [Fact]
    public void One_invoice_of_exactly_the_amount_is_paid_in_full()
    {
        var match = Invoices(250m);
        Assert.Equal(InvoiceRule.ExactAmount, match.Rule);
        Assert.Equal(new InvoiceApplication(I1002.Id, "1002", 250m, 0m), Assert.Single(match.Applications));
        Assert.Equal((0m, true, 0), (match.Credit, match.Exact, match.SameAmount));
    }

    [Fact]
    public void Of_several_invoices_of_the_amount_the_memo_picks_one_else_the_oldest_is_suggested()
    {
        var oldest = Invoices(250m, null, I1001, I1002, I1004);
        Assert.Equal((I1002.Id, 2), (Assert.Single(oldest.Applications).InvoiceId, oldest.SameAmount));
        var named = Invoices(250m, "inv 1004", I1001, I1002, I1004);
        Assert.Equal(I1004.Id, Assert.Single(named.Applications).InvoiceId);
    }

    [Fact]
    public void An_early_payment_discount_that_makes_it_exact_is_taken()
    {
        var discounted = new InvoiceOwed(Guid.NewGuid(), "1005", 500m, 10m);
        var match = Invoices(490m, null, I1001, discounted);
        Assert.Equal(InvoiceRule.ExactAmount, match.Rule);
        Assert.Equal(new InvoiceApplication(discounted.Id, "1005", 490m, 10m), Assert.Single(match.Applications));
        // Paying the full balance takes no discount.
        Assert.Equal(0m, Assert.Single(Invoices(500m, null, I1001, discounted).Applications).Discount);
    }

    [Fact]
    public void The_memo_names_the_invoices_it_pays_and_what_is_left_goes_oldest_first()
    {
        var match = Invoices(300m, "Inv #1003 and 1002");
        Assert.Equal(InvoiceRule.MemoNumber, match.Rule);
        Assert.Equal(new[] { (I1003.Id, 40m), (I1002.Id, 250m), (I1001.Id, 10m) }, match.Applications.Select(a => (a.InvoiceId, a.Amount)));
        Assert.Equal(0m, match.Credit);
        Assert.True(match.Exact);

        // Leading zeros and prefixes don't matter; more than the named invoices owe goes on to the rest, then credit.
        var over = Invoices(700m, "INV-01004", I1001, I1004);
        Assert.Equal(new[] { (I1004.Id, 250m), (I1001.Id, 100m) }, over.Applications.Select(a => (a.InvoiceId, a.Amount)));
        Assert.Equal((350m, false), (over.Credit, over.Exact));
    }

    [Fact]
    public void Invoices_that_add_up_exactly_are_found_leaning_to_the_oldest()
    {
        var match = Invoices(140m);
        Assert.Equal(InvoiceRule.AddsUp, match.Rule);
        Assert.Equal(new[] { I1001.Id, I1003.Id }, match.Applications.Select(a => a.InvoiceId));
        Assert.True(match.Exact);

        // Two answers add up (100 + 250 and 250 + 100): the one with the older invoice wins.
        var both = Invoices(350m, null, I1001, I1002, I1004);
        Assert.Equal(new[] { I1001.Id, I1002.Id }, both.Applications.Select(a => a.InvoiceId));
    }

    [Fact]
    public void Adding_up_takes_early_payment_discounts_where_that_makes_it_exact()
    {
        var a = new InvoiceOwed(Guid.NewGuid(), "2001", 100m, 2m);
        var b = new InvoiceOwed(Guid.NewGuid(), "2002", 200m, 4m);
        var match = Invoices(294m, null, a, b);
        Assert.Equal(InvoiceRule.AddsUp, match.Rule);
        Assert.Equal(new[] { (98m, 2m), (196m, 4m) }, match.Applications.Select(x => (x.Amount, x.Discount)));
        // The full balances add up too.
        Assert.Equal(new[] { (100m, 0m), (200m, 0m) }, Invoices(300m, null, a, b).Applications.Select(x => (x.Amount, x.Discount)));
    }

    [Fact]
    public void Otherwise_the_oldest_first_with_the_rest_as_credit()
    {
        var match = Invoices(120m);
        Assert.Equal(InvoiceRule.OldestFirst, match.Rule);
        Assert.Equal(new[] { (I1001.Id, 100m), (I1002.Id, 20m) }, match.Applications.Select(a => (a.InvoiceId, a.Amount)));
        Assert.Equal((0m, false), (match.Credit, match.Exact));

        var more = Invoices(1000m);
        Assert.Equal(3, more.Applications.Count);
        Assert.Equal(610m, more.Credit);
    }

    [Fact]
    public void Nothing_open_makes_it_all_credit_and_no_amount_matches_nothing()
    {
        var none = CheckMatching.Invoices(75m, "1001", []);
        Assert.Equal((InvoiceRule.None, 0, 75m), (none.Rule, none.Applications.Count, none.Credit));
        Assert.Equal(InvoiceRule.None, Invoices(0m).Rule);
        Assert.Empty(Invoices(0m).Applications);
    }

    [Fact]
    public void The_adding_up_search_is_capped()
    {
        // Thirty invoices of 1.00 and one total that only the 30th could make exact: past the search's cap, so oldest first.
        var many = Enumerable.Range(1, 30).Select(n => new InvoiceOwed(Guid.NewGuid(), $"{3000 + n}", n == 30 ? 1000m : 3m)).ToList();
        var match = CheckMatching.Invoices(1003m, null, many);
        Assert.Equal(InvoiceRule.OldestFirst, match.Rule);
        // Within the cap it's found.
        Assert.Equal(InvoiceRule.AddsUp, CheckMatching.Invoices(9m, null, many).Rule);
    }

    // Pledges.

    private static readonly DateOnly Jan = new(2026, 1, 1);

    [Fact]
    public void A_gift_pays_the_pledge_it_fits()
    {
        var old = new PledgeOwed(Guid.NewGuid(), 1, Jan, 1000m, 250m);
        var exact = new PledgeOwed(Guid.NewGuid(), 2, Jan.AddDays(5), 300m, 0m);
        Assert.Equal(exact, CheckMatching.Pledge(300m, [old, exact]));
        // What's due by now.
        Assert.Equal(old, CheckMatching.Pledge(250m, [exact, old]));
        // Else the oldest whose balance covers it.
        Assert.Equal(old, CheckMatching.Pledge(100m, [exact, old]));
        Assert.Equal(old, CheckMatching.Pledge(500m, [exact, old]));
        // More than any pledge has left: none.
        Assert.Null(CheckMatching.Pledge(5000m, [exact, old]));
        Assert.Null(CheckMatching.Pledge(100m, []));
    }
}
