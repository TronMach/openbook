using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Domain.Tests;

/// <summary>A person's own top bar (2026-12-13): the pages between Home and Settings, in their order.</summary>
public class TopBarTests
{
    private static readonly string[] Usual = ["/", "/sales", "/purchases", "/banking", "/reports", "/settings"];

    private static List<(string Path, string? Name)> Bar(ViewPreference view) => [.. view.Pins.Select(p => (p.Path, p.Name))];

    // First-look review (2026-12-21): starred reports, in the order starred, at most 20.
    [Fact]
    public void Reports_are_starred_in_order_unstarred_and_limited()
    {
        var view = ViewPreference.Create("owner");
        Assert.Empty(view.Starred);
        view.Star("trial-balance", true);
        view.Star("ar-aging", true);
        view.Star("trial-balance", true);
        Assert.Equal(["ar-aging", "trial-balance"], view.Starred);
        view.Star("ar-aging", false);
        Assert.Equal(["trial-balance"], view.Starred);
        view.Star("trial-balance", false);
        Assert.Null(view.StarredReports);
        Assert.Equal("reports.star_invalid", Assert.Throws<DomainException>(() => view.Star("Bad,Key", true)).Code);
        for (var i = 0; i < ViewPreference.MaxStarred; i++)
            view.Star($"report-{i}", true);
        Assert.Equal("reports.star_limit", Assert.Throws<DomainException>(() => view.Star("one-more", true)).Code);
        view.Star("report-0", true);
        Assert.Equal("report-0", view.Starred[^1]);
    }

    [Fact]
    public void The_bar_takes_one_to_three_rows_two_until_chosen_and_keeps_them_when_reset()
    {
        var view = ViewPreference.Create("owner");
        Assert.Equal(2, view.BarRows);
        view.SetBarRows(3);
        Assert.Equal(3, view.BarRows);
        view.Pin("/customers/center", null, Usual);
        view.ResetBar();
        Assert.Equal(3, view.BarRows);
        view.SetBarRows(1);
        Assert.Equal(1, view.BarRows);
        Assert.Equal("topbar.rows_invalid", Assert.Throws<DomainException>(() => view.SetBarRows(0)).Code);
        Assert.Equal("topbar.rows_invalid", Assert.Throws<DomainException>(() => view.SetBarRows(4)).Code);
        Assert.Equal(1, view.BarRows);
    }

    [Fact]
    public void The_first_change_starts_from_the_usual_bar_without_home_and_settings()
    {
        var view = ViewPreference.Create("owner");
        Assert.False(view.OwnBar);
        Assert.Empty(view.Pins);

        view.Pin("/customers/center", "Customer Center", Usual);
        Assert.True(view.OwnBar);
        Assert.Equal(["/sales", "/purchases", "/banking", "/reports", "/customers/center"], view.Pins.Select(p => p.Path));
        Assert.Equal("Customer Center", view.Pins[^1].Name);
        Assert.Equal([0, 1, 2, 3, 4], view.Pins.Select(p => p.Position));

        // Pinning it again changes nothing, whatever the case or a trailing slash.
        view.Pin("/Customers/Center/", "Another name", Usual);
        Assert.Equal(5, view.Pins.Count);
        Assert.Equal("Customer Center", view.Pins[^1].Name);
    }

    [Fact]
    public void Pages_move_one_place_at_a_time_and_the_ends_stay_put()
    {
        var view = ViewPreference.Create("owner");
        view.Pin("/items", null, Usual);
        view.Move("/items", -1, Usual);
        Assert.Equal(["/sales", "/purchases", "/banking", "/items", "/reports"], view.Pins.Select(p => p.Path));
        view.Move("/sales", -1, Usual);
        view.Move("/reports", 1, Usual);
        Assert.Equal(["/sales", "/purchases", "/banking", "/items", "/reports"], view.Pins.Select(p => p.Path));
        view.Move("/sales", 1, Usual);
        Assert.Equal(["/purchases", "/sales", "/banking", "/items", "/reports"], view.Pins.Select(p => p.Path));

        Assert.Equal("topbar.move_invalid", Assert.Throws<DomainException>(() => view.Move("/sales", 2, Usual)).Code);
        Assert.Equal("topbar.not_pinned", Assert.Throws<DomainException>(() => view.Move("/vendors", 1, Usual)).Code);
    }

    [Fact]
    public void Removing_renaming_and_going_back_to_the_usual_bar()
    {
        var view = ViewPreference.Create("owner");
        view.Unpin("/purchases", Usual);
        Assert.Equal(["/sales", "/banking", "/reports"], view.Pins.Select(p => p.Path));
        Assert.Equal([0, 1, 2], view.Pins.Select(p => p.Position));
        view.Unpin("/purchases", Usual);
        Assert.Equal(3, view.Pins.Count);

        view.Rename("/banking", "  Bank  ", Usual);
        Assert.Equal(("/banking", "Bank"), Bar(view)[1]);
        view.Rename("/banking", " ", Usual);
        Assert.Equal(("/banking", (string?)null), Bar(view)[1]);
        Assert.Equal("topbar.name_too_long", Assert.Throws<DomainException>(() => view.Rename("/banking", new string('x', TopBar.MaxNameLength + 1), Usual)).Code);
        Assert.Equal("topbar.not_pinned", Assert.Throws<DomainException>(() => view.Rename("/vendors", "Vendors", Usual)).Code);

        // Taking every page off keeps their own (empty) bar; going back follows the edition again.
        foreach (var path in view.Pins.Select(p => p.Path).ToList())
            view.Unpin(path, Usual);
        Assert.True(view.OwnBar);
        Assert.Empty(view.Pins);
        view.ResetBar();
        Assert.False(view.OwnBar);
        view.Pin("/items", null, Usual);
        Assert.Equal(["/sales", "/purchases", "/banking", "/reports", "/items"], view.Pins.Select(p => p.Path));
    }

    [Fact]
    public void The_bar_holds_twenty_pages()
    {
        var view = ViewPreference.Create("owner");
        for (var i = 0; view.Pins.Count < TopBar.MaxPins; i++)
            view.Pin($"/reports/report-{i}", null, Usual);
        Assert.Equal(TopBar.MaxPins, view.Pins.Count);
        Assert.Equal("topbar.full", Assert.Throws<DomainException>(() => view.Pin("/items", null, Usual)).Code);
        // One already there is still fine.
        view.Pin("/sales", null, Usual);
    }

    [Theory]
    [InlineData("/customers/center", "/customers/center")]
    [InlineData(" /items/ ", "/items")]
    [InlineData("/reports/aging?asOf=2026-01-31", "/reports/aging?asOf=2026-01-31")]
    [InlineData("/banking#register", "/banking")]
    public void Paths_are_kept_local_and_tidy(string path, string kept) => Assert.Equal(kept, TopBar.Normalize(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("customers")]
    [InlineData("https://example.com/")]
    [InlineData("//example.com/customers")]
    [InlineData("/\\example.com")]
    [InlineData("/customers center")]
    [InlineData("/customers\tcenter")]
    [InlineData("/a\\b")]
    public void Anything_but_a_page_of_openbook_is_refused(string? path) =>
        Assert.Equal("topbar.path_invalid", Assert.Throws<DomainException>(() => TopBar.Normalize(path)).Code);

    [Fact]
    public void Home_and_settings_always_stay_where_they_are()
    {
        Assert.Equal("topbar.path_fixed", Assert.Throws<DomainException>(() => TopBar.Normalize("/settings")).Code);
        Assert.Equal("topbar.path_fixed", Assert.Throws<DomainException>(() => TopBar.Normalize("/Settings/")).Code);
        Assert.Equal("topbar.path_invalid", Assert.Throws<DomainException>(() => TopBar.Normalize(new string('a', TopBar.MaxPathLength + 1).Insert(0, "/"))).Code);
        // Settings' own pages can go on the bar.
        Assert.Equal("/settings/email", TopBar.Normalize("/settings/email"));
    }

    [Fact]
    public void An_imported_bar_replaces_the_whole_bar_or_nothing()
    {
        var view = ViewPreference.Create("owner");
        view.Pin("/customers/center", "Mine", Usual);

        view.ReplaceBar([("/vendors/center", null), ("/reports/sales-by-state", "Nexus check"), ("/Vendors/Center/", "Twice")]);
        Assert.True(view.OwnBar);
        Assert.Equal([("/vendors/center", (string?)null), ("/reports/sales-by-state", "Nexus check")], Bar(view));
        Assert.Equal([0, 1], view.Pins.Select(p => p.Position));

        // A page that can't go on the bar, or too many, leaves it as it was.
        Assert.Equal("topbar.path_fixed", Assert.Throws<DomainException>(() => view.ReplaceBar([("/banking", null), ("/settings", null)])).Code);
        var tooMany = Enumerable.Range(0, TopBar.MaxPins + 1).Select(i => ($"/page-{i}", (string?)null)).ToList();
        Assert.Equal("topbar.full", Assert.Throws<DomainException>(() => view.ReplaceBar(tooMany)).Code);
        Assert.Equal(["/vendors/center", "/reports/sales-by-state"], view.Pins.Select(p => p.Path));

        // An empty file empties the bar (Home and Settings stay).
        view.ReplaceBar([]);
        Assert.True(view.OwnBar);
        Assert.Empty(view.Pins);
    }
}
