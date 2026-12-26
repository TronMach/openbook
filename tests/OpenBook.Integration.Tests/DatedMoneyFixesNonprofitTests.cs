using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Application.Segments;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Sales;
using OpenBook.Domain.Segments;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A restricted purpose never stands below zero on any day: a gift can't move past or be taken back from under a release
/// that counted on it, a release dated back can't use money released since, and one release counts once.
/// </summary>
public sealed class DatedMoneyFixesNonprofitTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private ChartOfAccounts _chart = null!;
    private Guid _scholarships;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        await In<ChartTemplates, ChartImportResult>(t => t.ApplyAsync("nonprofit"));
        await In<NonprofitService, int>(s => s.SetUpFunctionalClassesAsync());
        var classes = await In<SegmentService, IReadOnlyList<SegmentChoice>>(s => s.ListAsync(SegmentKind.Class));
        var programs = classes.Single(c => c.FullName == "Programs").Segment.Id;
        _scholarships = (await In<SegmentService, Segment>(s => s.CreateAsync(SegmentKind.Class, "Scholarships", programs))).Id;
        _chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Guid Account(string fullName) => _chart.FindByFullName(fullName)!.Id;

    /// <summary>1,000 given on Jan 10 and released on Mar 1, and another 1,000 given on Jun 1; it's now July.</summary>
    private async Task<Donation> GivenReleasedAndGivenAgain()
    {
        var donor = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ada")));
        Task<Donation> Give(DateOnly on) => In<GiftService, Donation>(s => s.RecordAsync(new RecordGiftCommand(donor.Id, on, 1000m, Account("Checking"),
            IncomeAccountId: Account("Contributions:Restricted"), ClassId: _scholarships)));
        var first = await Give(new DateOnly(2026, 1, 10));
        await In<NonprofitService, RestrictionRelease>(s => s.ReleaseAsync(new ReleaseCommand(new DateOnly(2026, 3, 1), _scholarships, 1000m)));
        await Give(new DateOnly(2026, 6, 1));
        _db.Clock.UtcNow = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        return first;
    }

    private async Task<decimal> HeldOn(DateOnly date) =>
        (await In<NonprofitService, IReadOnlyList<RestrictedPurpose>>(s => s.PurposesAsync(date))).Single(p => p.ClassId == _scholarships).Balance;

    [Fact]
    public async Task A_release_dated_back_cant_use_money_released_since_though_a_later_gift_covers_it_today()
    {
        await GivenReleasedAndGivenAgain();

        var refused = await Assert.ThrowsAsync<DomainException>(() => In<NonprofitService, RestrictionRelease>(s => s.ReleaseAsync(new ReleaseCommand(new DateOnly(2026, 2, 1), _scholarships, 1000m))));
        Assert.Equal("release.more_than_restricted", refused.Code);
        Assert.Contains("2026-03-01", refused.Message, StringComparison.Ordinal);

        // From the day the second gift came, it can be released.
        await In<NonprofitService, RestrictionRelease>(s => s.ReleaseAsync(new ReleaseCommand(new DateOnly(2026, 6, 1), _scholarships, 1000m)));
        Assert.Equal((0m, 0m, 0m), (await HeldOn(new DateOnly(2026, 4, 1)), await HeldOn(new DateOnly(2026, 6, 1)), await HeldOn(new DateOnly(2026, 7, 1))));
    }

    [Fact]
    public async Task A_released_gift_cant_be_voided_though_a_later_gift_covers_it_today()
    {
        var first = await GivenReleasedAndGivenAgain();

        var refused = await Assert.ThrowsAsync<DomainException>(() => In<GiftService, Donation>(s => s.VoidAsync(first.Id, "Entered twice")));
        Assert.Equal("gift.released", refused.Code);
        Assert.Equal(0m, await HeldOn(new DateOnly(2026, 4, 1)));
    }

    [Fact]
    public async Task Two_people_releasing_the_same_money_at_once_release_it_once()
    {
        var donor = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ada")));
        await In<GiftService, Donation>(s => s.RecordAsync(new RecordGiftCommand(donor.Id, new DateOnly(2026, 1, 10), 1000m, Account("Checking"),
            IncomeAccountId: Account("Contributions:Restricted"), ClassId: _scholarships)));
        var release = new ReleaseCommand(new DateOnly(2026, 3, 1), _scholarships, 1000m);
        Task<RestrictionRelease>? other = null;
        await _db.InScope(sp =>
        {
            var ledger = ActivatorUtilities.CreateInstance<ReportLedger>(sp, AtTheSameTime.After(sp.GetRequiredService<ILedgerStore>(),
                nameof(ILedgerStore.GetLinesAsync), () => In<NonprofitService, RestrictionRelease>(s => s.ReleaseAsync(release)), out other));
            return ActivatorUtilities.CreateInstance<NonprofitService>(sp, ledger).ReleaseAsync(release);
        });

        Assert.Equal("release.more_than_restricted", (await Assert.ThrowsAsync<DomainException>(() => other!)).Code);
        Assert.Equal(0m, await HeldOn(new DateOnly(2026, 3, 31)));
    }

    [Fact]
    public async Task A_released_gift_cant_move_past_its_release()
    {
        var donor = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Ada")));
        var checking = Account("Checking");
        var restricted = Account("Contributions:Restricted");
        var gift = await In<GiftService, Donation>(s => s.RecordAsync(new RecordGiftCommand(donor.Id, new DateOnly(2026, 1, 10), 1000m, checking,
            IncomeAccountId: restricted, ClassId: _scholarships)));
        await In<NonprofitService, RestrictionRelease>(s => s.ReleaseAsync(new ReleaseCommand(new DateOnly(2026, 3, 1), _scholarships, 1000m)));

        var refused = await Assert.ThrowsAsync<DomainException>(() => In<GiftService, Donation>(s => s.ChangeAsync(gift.Id,
            new ChangeGiftCommand(donor.Id, new DateOnly(2026, 6, 1), 1000m, checking, "Redate", IncomeAccountId: restricted, ClassId: _scholarships))));
        Assert.Equal("gift.released", refused.Code);

        // Moving it later but still before the release is fine.
        await In<GiftService, Donation>(s => s.ChangeAsync(gift.Id,
            new ChangeGiftCommand(donor.Id, new DateOnly(2026, 2, 1), 1000m, checking, "Redate", IncomeAccountId: restricted, ClassId: _scholarships)));
        var purposes = await In<NonprofitService, IReadOnlyList<RestrictedPurpose>>(s => s.PurposesAsync(new DateOnly(2026, 3, 31)));
        Assert.Equal(0m, purposes.Single(p => p.ClassId == _scholarships).Balance);
    }
}
