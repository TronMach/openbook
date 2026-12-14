using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Application.Drafts;
using OpenBook.Application.Lists;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Drafts;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using Xunit;

namespace OpenBook.Integration.Tests;

/// <summary>Saved drafts (L20 E6), on whichever provider the run uses.</summary>
public sealed class DraftTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private static readonly string Admin = LedgerDatabase.OwnerUsername;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        await _db.InScope(sp => sp.GetRequiredService<UserService>().CreateAsync("pat", "a long enough password", UserRole.Standard));
        await _db.InScope(sp => sp.GetRequiredService<UserService>().CreateAsync("sam", "a long enough password", UserRole.Standard));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> As<T>(string username, Func<DraftService, Task<T>> work) =>
        _db.InScope(sp => work(ActivatorUtilities.CreateInstance<DraftService>(sp, new SignedIn(username))));

    private Task<int> As(string username, Func<DraftService, Task> work) => As(username, async s => { await work(s); return 0; });

    private static KeepDraftCommand Keep(Guid id, Guid holder, Guid? party = null, string data = """{"CustomerId":null,"Lines":[]}""") =>
        new(id, holder, "invoice-new", "/sales/invoices/new", data, party, 120m, 2);

    private static async Task<DomainException> Refused(Func<Task> work) => await Assert.ThrowsAnyAsync<DomainException>(work);

    [Fact]
    public async Task Each_person_sees_their_own_drafts_and_admins_see_and_give_away_everyones()
    {
        var id = Guid.NewGuid();
        Assert.Equal(KeepOutcome.Kept, (await As("pat", s => s.KeepAsync(Keep(id, Guid.NewGuid())))).Outcome);

        var mine = Assert.Single(await As("pat", s => s.ListAsync(seesAll: false)));
        Assert.Equal(("pat", 120m, 2), (mine.Owner, mine.Total, mine.LineCount));
        Assert.Empty(await As("sam", s => s.ListAsync(seesAll: false)));
        Assert.Null(await As("sam", s => s.GetAsync(id, seesAll: false)));
        Assert.Equal("draft.not_found", (await Refused(() => As("sam", s => s.DiscardAsync(id, seesAll: false)))).Code);
        Assert.Equal((1, 0), await As("pat", s => s.CountAsync(seesAll: false)));
        Assert.Equal((0, 1), await As(Admin, s => s.CountAsync(seesAll: true)));

        // Admins see everyone's and may give one to someone else; nobody else may.
        Assert.Single(await As(Admin, s => s.ListAsync(seesAll: true)));
        Assert.Equal("draft.give_not_allowed", (await Refused(() => As("pat", s => s.GiveAsync(id, "sam", seesAll: false)))).Code);
        Assert.Equal("draft.person_unknown", (await Refused(() => As(Admin, s => s.GiveAsync(id, "nobody", seesAll: true)))).Code);
        await As(Admin, s => s.GiveAsync(id, "SAM", seesAll: true));
        Assert.Empty(await As("pat", s => s.ListAsync(seesAll: false)));
        var given = Assert.Single(await As("sam", s => s.ListAsync(seesAll: false)));
        Assert.Equal(("sam", "pat"), (given.Owner, given.StartedBy));

        // Giving and discarding are in the audit log, without what was typed.
        var audits = await _db.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords.Where(a => a.EntityType == DraftService.Entity).ToListAsync());
        var audit = Assert.Single(audits);
        Assert.Contains("\"To\":\"sam\"", audit.After, StringComparison.Ordinal);
        Assert.DoesNotContain("Lines", audit.After, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_page_has_a_draft_at_a_time_and_the_one_taken_over_keeps_typing_as_a_new_draft()
    {
        var id = Guid.NewGuid();
        var patsPage = Guid.NewGuid();
        await As("pat", s => s.KeepAsync(Keep(id, patsPage)));

        // An admin opening it while Pat's page has it is told so, and may take it over.
        var adminsPage = Guid.NewGuid();
        var asked = await As(Admin, s => s.HoldAsync(id, adminsPage, seesAll: true, takeOver: false));
        Assert.False(asked.Held);
        Assert.Equal("pat", asked.HeldBy);
        Assert.True((await As(Admin, s => s.HoldAsync(id, adminsPage, seesAll: true, takeOver: true))).Held);
        Assert.Equal(KeepOutcome.Kept, (await As(Admin, s => s.KeepAsync(Keep(id, adminsPage) with { Data = """{"CustomerId":null,"Lines":[1]}""" }))).Outcome);

        // Pat's page finds it taken and goes on as a new draft of Pat's own.
        var taken = await As("pat", s => s.KeepAsync(Keep(id, patsPage)));
        Assert.Equal((KeepOutcome.TakenOver, Admin), (taken.Outcome, taken.By));
        Assert.Equal(KeepOutcome.Kept, (await As("pat", s => s.KeepAsync(Keep(Guid.NewGuid(), patsPage)))).Outcome);
        Assert.Equal(2, (await As("pat", s => s.ListAsync(seesAll: false))).Count);
        Assert.Contains("[1]", (await As("pat", s => s.GetAsync(id, seesAll: false)))!.Data, StringComparison.Ordinal);

        // A page that has gone quiet (or released it) no longer holds it.
        await As(Admin, s => s.ReleaseAsync(id, adminsPage));
        Assert.True((await As("pat", s => s.HoldAsync(id, patsPage, seesAll: false, takeOver: false))).Held);
        // The same person's other page is taken over without asking (often a page left behind).
        Assert.True((await As("pat", s => s.HoldAsync(id, Guid.NewGuid(), seesAll: false, takeOver: false))).Held);
        _db.Clock.UtcNow += DocumentDraft.HeldFor + TimeSpan.FromSeconds(1);
        Assert.True((await As(Admin, s => s.HoldAsync(id, Guid.NewGuid(), seesAll: true, takeOver: false))).Held);
    }

    [Fact]
    public async Task Saving_the_document_ends_the_draft_and_says_what_it_became()
    {
        var id = Guid.NewGuid();
        var page = Guid.NewGuid();
        await As("pat", s => s.KeepAsync(Keep(id, page)));
        await As("pat", s => s.BecomeAsync(id, "invoice 1043"));

        Assert.Empty(await As("pat", s => s.ListAsync(seesAll: false)));
        Assert.Equal((0, 0), await As(Admin, s => s.CountAsync(seesAll: true)));
        var late = await As("pat", s => s.KeepAsync(Keep(id, page)));
        Assert.Equal((KeepOutcome.Ended, "invoice 1043"), (late.Outcome, late.Became));
        Assert.Equal("{}", (await As("pat", s => s.GetAsync(id, seesAll: false)))!.Data);

        // The note goes after 7 days.
        _db.Clock.UtcNow += DocumentDraft.KeptAfterwards + TimeSpan.FromHours(1);
        Assert.Equal(1, await As("pat", s => s.RemoveEndedAsync()));
        Assert.Null(await As("pat", s => s.GetAsync(id, seesAll: false)));
    }

    [Fact]
    public async Task Discarded_drafts_come_back_within_7_days()
    {
        var id = Guid.NewGuid();
        await As("pat", s => s.KeepAsync(Keep(id, Guid.NewGuid())));
        await As(Admin, s => s.DiscardAsync(id, seesAll: true));
        Assert.Empty(await As("pat", s => s.ListAsync(seesAll: false)));
        Assert.Equal(Admin, Assert.Single(await As("pat", s => s.ListDiscardedAsync(seesAll: false))).DiscardedBy);

        await As("pat", s => s.BringBackAsync(id, seesAll: false));
        Assert.Single(await As("pat", s => s.ListAsync(seesAll: false)));

        await As("pat", s => s.DiscardAsync(id, seesAll: false));
        _db.Clock.UtcNow += DocumentDraft.KeptAfterwards + TimeSpan.FromHours(1);
        Assert.Empty(await As("pat", s => s.ListDiscardedAsync(seesAll: false)));
        Assert.Equal("draft.gone", (await Refused(() => As("pat", s => s.BringBackAsync(id, seesAll: false)))).Code);
    }

    [Fact]
    public async Task Admins_clear_discarded_drafts_for_good_and_the_newest_come_first()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var sams = Guid.NewGuid();
        await As("pat", s => s.KeepAsync(Keep(first, Guid.NewGuid())));
        await As("pat", s => s.KeepAsync(Keep(second, Guid.NewGuid())));
        await As("sam", s => s.KeepAsync(Keep(sams, Guid.NewGuid())));
        await As("pat", s => s.DiscardAsync(first, seesAll: false));
        _db.Clock.UtcNow += TimeSpan.FromMinutes(5);
        await As("pat", s => s.DiscardAsync(second, seesAll: false));
        _db.Clock.UtcNow += TimeSpan.FromMinutes(5);
        await As("sam", s => s.DiscardAsync(sams, seesAll: false));
        Assert.Equal([second, first], (await As("pat", s => s.ListDiscardedAsync(seesAll: false))).Select(d => d.Id));

        // Only admins may, and an admin's own list clears only their own.
        Assert.Equal("draft.clear_not_allowed", (await Refused(() => As("pat", s => s.ClearDiscardedAsync(seesAll: false, everyone: false)))).Code);
        Assert.Equal(0, await As(Admin, s => s.ClearDiscardedAsync(seesAll: true, everyone: false)));
        Assert.Equal(3, (await As(Admin, s => s.ListDiscardedAsync(seesAll: true))).Count);

        Assert.Equal(3, await As(Admin, s => s.ClearDiscardedAsync(seesAll: true, everyone: true)));
        Assert.Empty(await As(Admin, s => s.ListDiscardedAsync(seesAll: true)));
        Assert.Equal("draft.not_found", (await Refused(() => As("pat", s => s.BringBackAsync(first, seesAll: false)))).Code);
        var cleared = await _db.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords
            .Where(a => a.EntityType == DraftService.Entity && a.Action == OpenBook.Domain.Auditing.AuditAction.Deleted).ToListAsync());
        Assert.Equal(3, cleared.Count);
        Assert.All(cleared, a => Assert.Equal(Admin, a.Actor));
    }

    [Fact]
    public async Task Only_real_forms_with_something_typed_are_kept()
    {
        Assert.Equal("draft.data_invalid", (await Refused(() => As("pat", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid()) with { Data = "" })))).Code);
        Assert.Equal("draft.href_invalid", (await Refused(() => As("pat", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid()) with { Href = "//evil.example/x" })))).Code);
        Assert.Equal("draft.href_invalid", (await Refused(() => As("pat", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid()) with { Href = "https://evil.example/" })))).Code);
    }

    [Fact]
    public async Task Erasing_a_customer_deletes_the_drafts_naming_them()
    {
        var pat = await _db.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Pat Customer")));
        var other = await _db.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Someone Else")));
        await As("pat", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid(), pat.Id)));
        await As("sam", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid(), data: $$"""{"Lines":[{"BillableCustomerId":"{{pat.Id}}"}]}""")));
        await As("sam", s => s.KeepAsync(Keep(Guid.NewGuid(), Guid.NewGuid(), other.Id)));

        await _db.InScope(sp => sp.GetRequiredService<CustomerService>().SetActiveAsync(pat.Id, false));
        var result = await _db.InScope(sp => sp.GetRequiredService<ErasureService>().EraseCustomerAsync(pat.Id, pat.DisplayName));

        Assert.Equal(2, result.Erased.Drafts);
        var left = Assert.Single(await As(Admin, s => s.ListAsync(seesAll: true)));
        Assert.Equal(other.Id, left.PartyId);
    }

    private sealed class SignedIn(string username) : ICurrentUser
    {
        public string Actor => username;
    }
}
