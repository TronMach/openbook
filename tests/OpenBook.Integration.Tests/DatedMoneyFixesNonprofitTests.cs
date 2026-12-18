using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Sales;
using OpenBook.Application.Segments;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Sales;
using OpenBook.Domain.Segments;

namespace OpenBook.Integration.Tests;

/// <summary>A restricted gift can't move past a release that counted on it (2026-12-18 audit, B1-5).</summary>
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
