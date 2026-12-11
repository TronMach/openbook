using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Projects;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>Draft bills and the billing run, write-downs and realization, and fixed-fee and capped projects.</summary>
public sealed class FirmBillingTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);
    private static readonly DateOnly Mar31 = new(2026, 3, 31);

    private readonly LedgerDatabase _db = new();
    private Customer _acme = null!;
    private Worker _dana = null!;
    private Item _advice = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        var income = await _db.CreateAccount("Fees", AccountType.Income, "4000");
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _dana = await In<WorkerService, Worker>(s => s.CreateAsync(new WorkerDetails("Dana", 50m, 100m)));
        _advice = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Advice", ItemType.Service, income.Id, 100m, Taxable: false)));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<TimeEntry> Work(decimal hours, Customer? client = null, DateOnly? on = null) =>
        In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(_dana.Id, on ?? Mar1, hours, (client ?? _acme).Id, _advice.Id, true)));

    [Fact]
    public async Task A_budget_by_role_and_service_counts_the_time_against_each_line()
    {
        var project = await In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(new ProjectDetails(), "Rebrand", _acme.Id)));
        var designer = await In<WorkerService, Worker>(s => s.CreateAsync(new WorkerDetails("Sam", 40m, 90m, Role: "Designer")));
        await In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(_dana.Id, Mar1, 5m, project.CustomerId, _advice.Id, true)));
        await In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(designer.Id, Mar1, 4m, project.CustomerId, _advice.Id, true)));

        await In<ProjectBudgetService, Project>(s => s.SetAsync(project.Id,
            [new ProjectBudgetLineDraft("designer", null, 4m, 200m), new ProjectBudgetLineDraft(null, _advice.Id, 20m, null)]));
        var lines = await In<ProjectBudgetService, IReadOnlyList<BudgetLineStatus>>(s => s.StatusAsync(project.Id));
        Assert.Equal(("Role: designer", 4m, 160m, true), (lines[0].Label, lines[0].Hours, lines[0].Cost, lines[0].Warn));
        Assert.Equal(("Service: Advice", 9m, 410m, false), (lines[1].Label, lines[1].Hours, lines[1].Cost, lines[1].Warn));
        Assert.Equal(11m, lines[1].HoursLeft);

        Assert.Equal("project.budget_line_duplicate", (await Assert.ThrowsAsync<DomainException>(() => In<ProjectBudgetService, Project>(s => s.SetAsync(project.Id,
            [new ProjectBudgetLineDraft("Designer", null, 1m, null), new ProjectBudgetLineDraft("DESIGNER", null, 2m, null)])))).Code);
        Assert.Equal("project.budget_line_kind", (await Assert.ThrowsAsync<DomainException>(() => In<ProjectBudgetService, Project>(s => s.SetAsync(project.Id,
            [new ProjectBudgetLineDraft("Designer", _advice.Id, 1m, null)])))).Code);
        await In<ProjectBudgetService, Project>(s => s.SetAsync(project.Id, []));
        Assert.Empty(await In<ProjectBudgetService, IReadOnlyList<BudgetLineStatus>>(s => s.StatusAsync(project.Id)));
    }

    [Fact]
    public async Task A_fixed_fee_is_billed_milestone_by_milestone()
    {
        var project = await In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(
            new ProjectDetails(Arrangement: BillingArrangement.FixedFee, Fee: 3000m), "Website", _acme.Id)));
        await In<ProjectMilestoneService, Project>(s => s.AddAsync(project.Id, "Design approved", 1000m, Mar1));
        await In<ProjectMilestoneService, Project>(s => s.AddAsync(project.Id, "Launch", 1500m, Mar31));
        Assert.Equal("project.milestones_over_fee", (await Assert.ThrowsAsync<DomainException>(() =>
            In<ProjectMilestoneService, Project>(s => s.AddAsync(project.Id, "Extras", 600m, null)))).Code);

        var design = (await In<ProjectMilestoneService, IReadOnlyList<MilestoneStatus>>(s => s.ListAsync(project.Id)))[0].Milestone;
        var invoice = await In<ProjectMilestoneService, Invoice>(s => s.BillAsync(project.Id, design.LineNumber, _advice.Id, Mar1));
        Assert.Equal((project.CustomerId, 1000m), (invoice.CustomerId, invoice.Total));
        Assert.Equal("Design approved", invoice.Lines.Single(l => l.Kind == SalesLineKind.Item).Description);
        Assert.Equal("project.milestone_billed", (await Assert.ThrowsAsync<DomainException>(() =>
            In<ProjectMilestoneService, Invoice>(s => s.BillAsync(project.Id, design.LineNumber, _advice.Id, Mar1)))).Code);
        Assert.Equal("project.milestone_billed", (await Assert.ThrowsAsync<DomainException>(() =>
            In<ProjectMilestoneService, Project>(s => s.RemoveAsync(project.Id, design.LineNumber)))).Code);

        // Its invoice voided, the milestone waits to be billed again.
        await In<InvoiceService, Invoice>(s => s.VoidAsync(invoice.Id, "Wrong client contact"));
        Assert.False((await In<ProjectMilestoneService, IReadOnlyList<MilestoneStatus>>(s => s.ListAsync(project.Id)))[0].Billed);
        var again = await In<ProjectMilestoneService, Invoice>(s => s.BillAsync(project.Id, design.LineNumber, _advice.Id, Mar31));
        Assert.True((await In<ProjectMilestoneService, IReadOnlyList<MilestoneStatus>>(s => s.ListAsync(project.Id)))[0].Billed);
        Assert.NotEqual(invoice.Id, again.Id);

        // Milestones are for fixed fees only.
        var hourly = await In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(new ProjectDetails(), "Support", _acme.Id)));
        Assert.Equal("project.milestones_fixed_fee", (await Assert.ThrowsAsync<DomainException>(() =>
            In<ProjectMilestoneService, Project>(s => s.AddAsync(hourly.Id, "Phase 1", 100m, null)))).Code);
    }

    private async Task<PreBill> Draft() => Assert.Single(await In<PreBillService, IReadOnlyList<PreBill>>(s => s.MakeDraftsAsync([_acme.Id], Mar31)));

    private Task<IReadOnlyList<BillingRow>> Worksheet() => In<PreBillService, IReadOnlyList<BillingRow>>(s => s.WorksheetAsync(Mar31));

    [Fact]
    public async Task A_draft_gathers_the_work_and_takes_it_off_the_worksheet()
    {
        await Work(2m);
        await Work(1m, on: new DateOnly(2026, 4, 2));
        var row = Assert.Single(await Worksheet());
        Assert.Equal((2m, 200m), (row.Hours, row.Total));

        var draft = await Draft();
        Assert.Equal(200m, draft.Billed);
        Assert.Empty(await Worksheet());

        await _db.InScope(sp => sp.GetRequiredService<PreBillService>().DiscardAsync(draft.Id));
        Assert.Single(await Worksheet());
    }

    [Fact]
    public async Task Posting_a_draft_makes_the_invoice_at_the_amounts_chosen_and_records_the_write_down()
    {
        await Work(2m);
        await Work(3m);
        var draft = await Draft();
        await In<PreBillService, PreBill>(s => s.SaveAsync(draft.Id, "March work", [new PreBillLineChange(2, 250m, "Learning time")]));

        var invoice = await In<PreBillService, Invoice?>(s => s.PostAsync(draft.Id, Mar31));

        Assert.Equal(450m, invoice!.Total);
        Assert.Equal("March work", invoice.Memo);
        var entries = await In<TimeService, IReadOnlyList<TimeEntry>>(s => s.ListAsync(new TimeFilter(), default));
        var down = entries.Single(t => t.Hours == 3m);
        Assert.Equal((250m, "Learning time", (DateOnly?)Mar31), (down.Amount, down.WriteDownReason, down.WrittenDownOn));
        Assert.Equal(300m, down.Worked);
        Assert.Equal(invoice.Id, down.InvoiceId);
    }

    [Fact]
    public async Task A_reason_is_needed_for_another_amount()
    {
        await Work(1m);
        var draft = await Draft();
        var refused = await Assert.ThrowsAsync<DomainException>(() => In<PreBillService, PreBill>(s => s.SaveAsync(draft.Id, null, [new PreBillLineChange(1, 50m, null)])));
        Assert.Equal("prebill.reason_required", refused.Code);
    }

    [Fact]
    public async Task Mileage_can_be_written_down_or_off_in_a_billing_run()
    {
        await Work(1m);
        var down = await In<MileageService, MileageTrip>(s => s.CreateAsync(new MileageDetails(Mar1, 100m, "Site visit", CustomerId: _acme.Id, Billable: true, BillRate: 0.7m)));
        var off = await In<MileageService, MileageTrip>(s => s.CreateAsync(new MileageDetails(Mar1, 10m, "Wrong turn", CustomerId: _acme.Id, Billable: true, BillRate: 0.7m)));
        var draft = await Draft();
        int Line(Guid source) => draft.Lines.Single(l => l.SourceId == source).LineNumber;
        await In<PreBillService, PreBill>(s => s.SaveAsync(draft.Id, null,
            [new PreBillLineChange(Line(down.Id), 50m, "Agreed flat charge"), new PreBillLineChange(Line(off.Id), 0m, "Our detour")]));

        var invoice = await In<PreBillService, Invoice?>(s => s.PostAsync(draft.Id, Mar31));
        Assert.Equal(150m, invoice!.Total);
        var trips = await In<MileageService, IReadOnlyList<MileageTrip>>(s => s.ListAsync(null, null, _acme.Id));
        var written = trips.Single(t => t.Id == down.Id);
        Assert.Equal((50m, "Agreed flat charge", invoice.Id), (written.BilledAmount!.Value, written.WriteDownReason!, written.InvoiceId!.Value));
        var gone = trips.Single(t => t.Id == off.Id);
        Assert.Equal((false, 0m, (Guid?)null), (gone.Billable, gone.BilledAmount!.Value, gone.InvoiceId));
        Assert.Empty(await Worksheet());

        // Its invoice voided, a new purpose keeps the agreed charge; new miles bill it as driven again.
        await In<InvoiceService, Invoice>(s => s.VoidAsync(invoice.Id, "Wrong client contact"));
        var renamed = await In<MileageService, MileageTrip>(s => s.UpdateAsync(down.Id, new MileageDetails(Mar1, 100m, "Site visit, phase 1", CustomerId: _acme.Id, Billable: true, BillRate: 0.7m)));
        Assert.Equal((50m, "Agreed flat charge"), (renamed.Amount, renamed.WriteDownReason!));
        var longer = await In<MileageService, MileageTrip>(s => s.UpdateAsync(down.Id, new MileageDetails(Mar1, 120m, "Site visit, phase 1", CustomerId: _acme.Id, Billable: true, BillRate: 0.7m)));
        Assert.Equal((84m, (string?)null), (longer.Amount, longer.WriteDownReason));
    }

    [Fact]
    public async Task Time_billed_at_nothing_is_written_off_with_no_invoice()
    {
        await Work(2m);
        var draft = await Draft();
        await In<PreBillService, PreBill>(s => s.SaveAsync(draft.Id, null, [new PreBillLineChange(1, 0m, "Our mistake")]));

        Assert.Null(await In<PreBillService, Invoice?>(s => s.PostAsync(draft.Id, Mar31)));

        Assert.Empty(await Worksheet());
        Assert.Empty(await In<TimeService, IReadOnlyList<TimeEntry>>(s => s.OpenAsync(_acme.Id)));
        var table = await In<ReportCatalog, ReportTable>(s => s.RunAsync("time-write-downs", ReportParameters.Parse("preset=Custom&from=2026-03-01&to=2026-03-31")));
        Assert.Equal(2, table.Rows.Count);
    }

    [Fact]
    public async Task Realization_sets_billed_against_worked()
    {
        await Work(4m);
        var draft = await Draft();
        await In<PreBillService, PreBill>(s => s.SaveAsync(draft.Id, null, [new PreBillLineChange(1, 300m, "Fixed quote")]));
        await In<PreBillService, Invoice?>(s => s.PostAsync(draft.Id, Mar31));

        var table = await In<ReportCatalog, ReportTable>(s => s.RunAsync("realization", ReportParameters.Parse("preset=Custom&from=2026-03-01&to=2026-03-31")));
        var total = table.Rows[^1];
        Assert.Equal(400m, total.Cells[2].Value as decimal?);
        Assert.Equal(300m, total.Cells[3].Value as decimal?);
        Assert.Equal(75m, total.Cells[5].Value as decimal?);
    }

    [Fact]
    public async Task Fixed_fee_time_isnt_waiting_to_be_billed()
    {
        var project = await In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(new ProjectDetails(Arrangement: BillingArrangement.FixedFee, Fee: 5000m), "Audit", _acme.Id)));
        var job = (await _db.InScope(sp => sp.GetRequiredService<ISalesStore>().ListCustomersAsync(default))).Single(c => c.Id == project.CustomerId);
        var time = await Work(3m, job);

        Assert.Empty(await Worksheet());
        Assert.Empty(await In<TimeService, IReadOnlyList<TimeEntry>>(s => s.OpenAsync(job.Id)));
        var unbilled = await In<ReportCatalog, ReportTable>(s => s.RunAsync("unbilled-work", ReportParameters.Parse("asOf=2026-03-31")));
        Assert.DoesNotContain(unbilled.Rows, r => (r.Cells[0].Value as string)?.Contains("Audit", StringComparison.Ordinal) == true);

        // Nor can it be put on an invoice by the hour, which would bill the work on top of the fee.
        var refused = await Assert.ThrowsAsync<DomainException>(() => In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar31, [], TimeEntryIds: [time.Id]))));
        Assert.Equal("time.fixed_fee", refused.Code);
    }

    [Fact]
    public async Task A_capped_project_warns_on_the_worksheet()
    {
        var project = await In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(new ProjectDetails(Arrangement: BillingArrangement.NotToExceed, Fee: 150m), "Review", _acme.Id)));
        var job = (await _db.InScope(sp => sp.GetRequiredService<ISalesStore>().ListCustomersAsync(default))).Single(c => c.Id == project.CustomerId);
        await Work(2m, job);

        var row = Assert.Single(await Worksheet());
        Assert.Contains("50.00 over", row.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fee_is_needed_for_those_arrangements()
    {
        var refused = await Assert.ThrowsAsync<DomainException>(() => In<ProjectService, Project>(s => s.CreateAsync(new CreateProjectCommand(new ProjectDetails(Arrangement: BillingArrangement.FixedFee), "Audit", _acme.Id))));
        Assert.Equal("project.fee_required", refused.Code);
    }
}
