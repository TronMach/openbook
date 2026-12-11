using System.Globalization;
using System.Security.Claims;
using OpenBook.Application.Companies;
using OpenBook.Application.Ledger;
using OpenBook.Application.Projects;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Projects;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts from the project, time, people and mileage pages (antiforgery-checked, form-bound).</summary>
public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/projects", async (IFormCollection form, ProjectService projects, CancellationToken ct) =>
        {
            try
            {
                var project = await projects.CreateAsync(new CreateProjectCommand(Details(form), Text(form["name"]), Id(form["parentId"]), Id(form["customerId"])), ct);
                return Results.Redirect($"/projects/{project.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/projects?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/projects/{id:guid}", async (Guid id, IFormCollection form, ProjectService projects, CancellationToken ct) =>
            await Back($"/projects/{id}", async () => await projects.UpdateAsync(id, Details(form), ct))).RequireAuthorization();

        // Milestones of a fixed fee (C083). Fields: name, amount, dueOn; to bill: itemId, date.
        app.MapPost("/projects/{id:guid}/milestones", async (Guid id, IFormCollection form, ProjectMilestoneService milestones, CancellationToken ct) =>
            await Back($"/projects/{id}#milestones", async () =>
                await milestones.AddAsync(id, Text(form["name"]), Number(form["amount"]) ?? 0m, Date(form["dueOn"]), ct))).RequireAuthorization();
        // The budget by role or service (C310): rows role:i, item:i, hours:i, cost:i; a row with nothing chosen is left out.
        app.MapPost("/projects/{id:guid}/budget-lines", async (Guid id, IFormCollection form, ProjectBudgetService budgets, CancellationToken ct) =>
            await Back($"/projects/{id}#budget-lines", async () =>
            {
                var lines = new List<ProjectBudgetLineDraft>();
                for (var i = 0; i < Project.MaxBudgetLines + 10 && form.ContainsKey($"hours:{i}"); i++)
                {
                    var role = Text(form[$"role:{i}"]);
                    var item = Id(form[$"item:{i}"]);
                    var hours = Number(form[$"hours:{i}"]);
                    var cost = Number(form[$"cost:{i}"]);
                    if (role is null && item is null && hours is null && cost is null)
                        continue;
                    lines.Add(new ProjectBudgetLineDraft(role, item, hours, cost));
                }

                await budgets.SetAsync(id, lines, ct);
            })).RequireAuthorization();
        app.MapPost("/projects/{id:guid}/milestones/{line:int}/remove", async (Guid id, int line, IFormCollection _, ProjectMilestoneService milestones, CancellationToken ct) =>
            await Back($"/projects/{id}#milestones", async () => await milestones.RemoveAsync(id, line, ct))).RequireAuthorization();
        app.MapPost("/projects/{id:guid}/milestones/{line:int}/bill", async (Guid id, int line, IFormCollection form, ProjectMilestoneService milestones, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (NoInvoices(user, $"/projects/{id}") is { } refused)
                return refused;
            try
            {
                var invoice = await milestones.BillAsync(id, line, Id(form["itemId"]) ?? throw new DomainException("project.milestone_item", "Choose the product or service to bill it with."),
                    Date(form["date"]) ?? OpenBook.Application.CompanyTime.Today, ct);
                return Results.Redirect($"/sales/invoices/{invoice.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/projects/{id}?error={Uri.EscapeDataString(ex.Message)}#milestones");
            }
        }).RequireAuthorization();

        // Fields: workerId, week (any day of it), and per row r: c:r, i:r, b:r and h:r:d (d = 0 for Monday … 6). A posted
        // empty cell means zero; a disabled (locked) cell isn't posted, so it's left alone.
        app.MapPost("/customers/{id:guid}/responsible", async (Guid id, IFormCollection form, ProjectService projects, CancellationToken ct) =>
        {
            var back = AccessRules.LocalPath(form["back"]) ?? $"/customers/{id}";
            try
            {
                if (form.ContainsKey("workerId"))
                    await projects.SetResponsibleAsync(id, Guid.TryParse(form["workerId"], out var w) ? w : null, ct);
                if (Enum.TryParse<OpenBook.Domain.Sales.TimeBillingFormat>(form["timeFormat"], out var format))
                    await projects.SetTimeBillingFormatAsync(id, format, ct);
                if (form.ContainsKey("markup"))
                    await projects.SetDefaultMarkupAsync(id, FormNumbers.Number(form["markup"]) ?? 0m, ct);
                return Results.Redirect($"{back}#responsible");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}{(back.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(ex.Message)}#responsible");
            }
        }).RequireAuthorization();

        app.MapPost("/time/week", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            var workerId = Guid.TryParse(form["workerId"], out var w) ? w : Guid.Empty;
            var day = DateOnly.TryParseExact(form["week"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : CompanyTime.Today;
            var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
            var back = $"/time/week?worker={workerId}&week={monday:yyyy-MM-dd}";
            var rowIndexes = form.Keys.Where(k => k.StartsWith("h:", StringComparison.Ordinal)).Select(k => k.Split(':')[1]).Distinct();
            var rows = new List<WeekRow>();
            foreach (var r in rowIndexes)
            {
                var hours = new List<decimal?>();
                var isNew = form[$"new:{r}"] == "true"; // emptying a cell of a saved row clears it; a new row's blanks say nothing
                for (var i = 0; i < 7; i++)
                {
                    var key = $"h:{r}:{i}";
                    if (!form.ContainsKey(key))
                        hours.Add(null);
                    else if (form[key].ToString().Trim() is { Length: 0 })
                        hours.Add(isNew ? null : 0m);
                    else if (decimal.TryParse(form[key], NumberStyles.Number, CultureInfo.InvariantCulture, out var h))
                        hours.Add(h);
                    else
                        return Results.Redirect($"{back}&error={Uri.EscapeDataString($"'{form[key]}' isn't a number of hours.")}");
                }

                rows.Add(new WeekRow(Guid.TryParse(form[$"c:{r}"], out var c) ? c : null, Guid.TryParse(form[$"i:{r}"], out var item) ? item : null,
                    form[$"b:{r}"] == "true", hours, Notes: form[$"n:{r}"]));
            }

            try
            {
                var changed = await time.SaveWeekAsync(workerId, monday, rows, ct);
                return Results.Redirect($"{back}&saved={changed}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            var back = Id(form["customerId"]) is { } c ? $"/time?customer={c}" : "/time";
            return await Back(back, async () =>
            {
                if (form["mode"] == "start")
                    await time.StartAsync(TimeDetails(form, requireHours: false), ct);
                else
                    await time.CreateAsync(TimeDetails(form, requireHours: true), ct);
            });
        }).RequireAuthorization();

        app.MapPost("/time/{id:guid}", async (Guid id, IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            try
            {
                var existing = await time.GetAsync(id, ct) ?? throw new EntityNotFoundException(TimeService.EntityType, id);
                await time.UpdateAsync(id, TimeDetails(form, requireHours: !existing.IsRunning), ct);
                return Results.Redirect("/time");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/{id}/edit?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Takes a write-down off: the time is billed as worked again.
        app.MapPost("/time/{id:guid}/put-back", async (IFormCollection _, Guid id, TimeService time, CancellationToken ct) =>
            await Back($"/time/{id}/edit", async () => await time.ClearWriteDownAsync(id, ct))).RequireAuthorization();

        app.MapPost("/time/{id:guid}/stop", async (IFormCollection _, Guid id, TimeService time, CancellationToken ct) =>
            await Back("/time", async () => await time.StopAsync(id, ct))).RequireAuthorization();

        app.MapPost("/time/{id:guid}/delete", async (IFormCollection _, Guid id, TimeService time, CancellationToken ct) =>
            await Back("/time", () => time.DeleteAsync(id, ct))).RequireAuthorization();

        // Territories (L22 S7): territoryId per ticked box, only when the form showed them (territoriesShown).
        app.MapPost("/time/people", async (IFormCollection form, WorkerService workers, OpenBook.Application.Sales.TerritoryService territories, CancellationToken ct) =>
            await Back("/time/people", async () =>
            {
                var worker = await workers.CreateAsync(WorkerDetails(form), ct);
                if (form.ContainsKey("territoriesShown"))
                    await territories.SetCoveredAsync(worker.Id, TerritoryEndpoints.Ids(form["territoryId"]), ct);
            })).RequireAuthorization();

        app.MapPost("/time/people/{id:guid}", async (Guid id, IFormCollection form, WorkerService workers, OpenBook.Application.Sales.TerritoryService territories, CancellationToken ct) =>
        {
            try
            {
                await workers.UpdateAsync(id, WorkerDetails(form), ct);
                await workers.SetActiveAsync(id, form["active"] == "true", ct);
                if (form.ContainsKey("territoriesShown"))
                    await territories.SetCoveredAsync(id, TerritoryEndpoints.Ids(form["territoryId"]), ct);
                return Results.Redirect("/time/people");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/people?edit={id}&error={Uri.EscapeDataString(ex.Message)}#edit");
            }
        }).RequireAuthorization();

        app.MapPost("/mileage", async (IFormCollection form, MileageService mileage, CancellationToken ct) =>
            await Back("/mileage", async () => await mileage.CreateAsync(new MileageDetails(
                Date(form["date"]) ?? Today(),
                Number(form["miles"]) ?? throw new DomainException("mileage.miles_invalid", "Enter the miles driven."),
                form["purpose"].ToString(),
                Id(form["workerId"]),
                Text(form["vehicle"]),
                Text(form["fromPlace"]),
                Text(form["toPlace"]),
                Id(form["customerId"]),
                form["billable"] == "true",
                Number(form["billRate"]) ?? 0m), ct))).RequireAuthorization();

        app.MapPost("/mileage/{id:guid}/delete", async (IFormCollection _, Guid id, MileageService mileage, CancellationToken ct) =>
            await Back("/mileage", () => mileage.DeleteAsync(id, ct))).RequireAuthorization();

        app.MapPost("/time/rates", async (IFormCollection form, BillingRateService rates, CancellationToken ct) =>
            await Back("/time/rates", async () => await rates.CreateAsync(RateDetails(form), ct))).RequireAuthorization();

        app.MapPost("/time/rates/{id:guid}", async (Guid id, IFormCollection form, BillingRateService rates, CancellationToken ct) =>
            await Back("/time/rates", async () => await rates.UpdateAsync(id, RateDetails(form), ct))).RequireAuthorization();

        app.MapPost("/sales/invoices/{id:guid}/take-back-time", async (Guid id, IFormCollection form, BilledTimeService billed, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var ids = form["entry"].Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
                var memo = await billed.TakeBackAsync(new TakeBackTimeCommand(id, ids, Date(form["date"]) ?? CompanyTime.Today, form["reason"].ToString(), form["writeOff"] == "true"), ct);
                return Results.Redirect($"/sales/credit-memos/{memo.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/invoices/{id}?timeError={Uri.EscapeDataString(ex.Message)}#take-back-time");
            }
        }).RequireAuthorization();

        app.MapPost("/mileage/pay-back", async (IFormCollection form, MileageReimbursementService reimbursements, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var through = Date(form["through"]) ?? CompanyTime.Today;
                var bill = await reimbursements.PayBackAsync(Guid.TryParse(form["workerId"], out var w) ? w : Guid.Empty, through, CompanyTime.Today, ct);
                return Results.Redirect($"/purchases/bills/{bill.Id}");
            }
            catch (DomainException ex)
            {
                var password = OpenBook.Web.Security.ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/mileage?error={Uri.EscapeDataString(ex.Message)}{password}#pay-back");
            }
        }).RequireAuthorization();

        app.MapPost("/time/defaults", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            try
            {
                await time.SetDefaultsAsync(form["billable"] == "true", int.TryParse(form["increment"], out var m) ? m : 0, ct);
                return Results.Redirect("/time#lock");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/week/submit", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            var workerId = Guid.TryParse(form["workerId"], out var w) ? w : Guid.Empty;
            var day = Date(form["week"]) ?? CompanyTime.Today;
            var back = $"/time/week?worker={workerId}&week={TimeSheet.MondayOf(day):yyyy-MM-dd}";
            try
            {
                await time.SubmitWeekAsync(workerId, day, ct);
                return Results.Redirect(back + "#submit");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/review/{id:guid}/approve", async (Guid id, IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            try
            {
                await time.ApproveSheetAsync(id, form["note"].ToString(), ct);
                return Results.Redirect("/time/review?done=" + Uri.EscapeDataString("Approved."));
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/review?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/review/{id:guid}/return", async (Guid id, IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            try
            {
                await time.ReturnSheetAsync(id, form["note"].ToString(), ct);
                return Results.Redirect("/time/review?done=" + Uri.EscapeDataString("Returned; the week can be changed again."));
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/review?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/lock", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            await time.SetLockAsync(Date(form["through"]), ct);
            return Results.Redirect("/time#lock");
        }).RequireAuthorization();

        app.MapPost("/time/rates/raise", async (IFormCollection form, BillingRateService rates, CancellationToken ct) =>
        {
            try
            {
                var count = await rates.RaiseAsync(Number(form["percent"]) ?? throw new DomainException("rate.raise_invalid", "Enter the percent to raise rates by."),
                    Date(form["from"]) ?? throw new DomainException("rate.raise_date", "Enter the date the new rates start."), form["whole"] == "true", ct);
                return Results.Redirect($"/time/rates?note={Uri.EscapeDataString($"{count} new rate line(s) added.")}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/rates?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/rates/reprice", async (IFormCollection form, TimeService time, CancellationToken ct) =>
        {
            try
            {
                var count = await time.RerateUnbilledAsync(Date(form["from"]) ?? throw new DomainException("time.reprice_date", "Enter the first date to reprice."), Date(form["to"]), ct: ct);
                return Results.Redirect($"/time/rates?note={Uri.EscapeDataString($"{count} time entr{(count == 1 ? "y" : "ies")} repriced.")}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/rates?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/rates/{id:guid}/delete", async (IFormCollection _, Guid id, BillingRateService rates, CancellationToken ct) =>
            await Back("/time/rates", () => rates.DeleteAsync(id, ct))).RequireAuthorization();

        app.MapPost("/mileage/rates", async (IFormCollection form, MileageService mileage, CancellationToken ct) =>
            await Back("/mileage", () => mileage.SetRateAsync(
                int.TryParse(form["year"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ? year : 0,
                Number(form["rate"]) ?? throw new DomainException("mileage.rate_invalid", "Enter the rate per mile."), ct))).RequireAuthorization();

        // The billing run.
        app.MapPost("/time/billing/drafts", async (IFormCollection form, PreBillService billing, CancellationToken ct) =>
        {
            var through = Date(form["through"]) ?? Today();
            List<Guid> clients = [.. form["client"].Select(c => Guid.TryParse(c, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
            try
            {
                var drafts = await billing.MakeDraftsAsync(clients, through, ct);
                return Results.Redirect($"/time/billing?through={through:yyyy-MM-dd}&note={Uri.EscapeDataString($"{drafts.Count} draft(s) made.")}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/billing?through={through:yyyy-MM-dd}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/billing/post", async (IFormCollection form, PreBillService billing, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (NoInvoices(user, "/time/billing") is { } refused)
                return refused;
            List<Guid> drafts = [.. form["draft"].Select(c => Guid.TryParse(c, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
            var run = await billing.PostManyAsync(drafts, Date(form["date"]) ?? Today(), form["send"] == "true", ct);
            var note = $"{run.Posted} posted, {run.Emailed} emailed.{(run.Problems.Count == 0 ? "" : " " + string.Join(" ", run.Problems))}";
            return Results.Redirect($"/time/billing?note={Uri.EscapeDataString(note)}");
        }).RequireAuthorization();

        app.MapPost("/time/billing/{id:guid}", async (Guid id, IFormCollection form, PreBillService billing, CancellationToken ct) =>
        {
            try
            {
                await SaveDraftAsync(billing, id, form, ct);
                return Results.Redirect($"/time/billing/{id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/billing/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/billing/{id:guid}/post", async (Guid id, IFormCollection form, PreBillService billing, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (NoInvoices(user, $"/time/billing/{id}") is { } refused)
                return refused;
            try
            {
                await SaveDraftAsync(billing, id, form, ct);
                var invoice = await billing.PostAsync(id, Today(), ct);
                return Results.Redirect(invoice is null ? "/time/billing" : $"/sales/invoices/{invoice.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/time/billing/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/time/billing/{id:guid}/discard", async (Guid id, IFormCollection form, PreBillService billing, CancellationToken ct) =>
        {
            await billing.DiscardAsync(id, ct);
            return Results.Redirect("/time/billing");
        }).RequireAuthorization();

        return app;
    }

    /// <summary>An invoice is a sales record whichever page makes it, so this needs the sales area too; null when the user has it.</summary>
    private static IResult? NoInvoices(ClaimsPrincipal user, string back) =>
        AuthClaims.MayWrite(user, "sales") ? null : Results.Redirect(AccessRules.DeniedUrl(user, "/sales/invoices", UserRole.Standard, back));

    private static async Task SaveDraftAsync(PreBillService billing, Guid id, IFormCollection form, CancellationToken ct)
    {
        var removed = form["remove"].Select(r => int.TryParse(r, out var line) ? line : 0).ToHashSet();
        var changes = new List<PreBillLineChange>(removed.Where(l => l > 0).Select(l => new PreBillLineChange(l, 0m, null, Remove: true)));
        foreach (var key in form.Keys.Where(k => k.StartsWith("billed:", StringComparison.Ordinal)))
        {
            if (int.TryParse(key["billed:".Length..], out var line) && !removed.Contains(line) && Number(form[key]) is { } billed)
                changes.Add(new PreBillLineChange(line, billed, form[$"reason:{line}"].ToString()));
        }

        await billing.SaveAsync(id, form["memo"].ToString(), changes, ct);
    }

    private static ProjectDetails Details(IFormCollection form) => new(
        Enum.TryParse<ProjectStatus>(form["status"], out var status) ? status : ProjectStatus.InProgress,
        Date(form["startDate"]),
        Date(form["endDate"]),
        Number(form["budgetRevenue"]),
        Number(form["budgetCost"]),
        Number(form["budgetHours"]),
        Text(form["description"]),
        Enum.TryParse<BillingArrangement>(form["arrangement"], out var arrangement) ? arrangement : BillingArrangement.TimeAndMaterials,
        Number(form["fee"]));

    private static TimeEntryDetails TimeDetails(IFormCollection form, bool requireHours) => new(
        Id(form["workerId"]) ?? throw new DomainException("time.worker_required", "Choose who did the work."),
        Date(form["date"]) ?? Today(),
        requireHours ? Number(form["hours"]) ?? throw new DomainException("time.hours_invalid", "Enter the hours worked.") : 0m,
        Id(form["customerId"]),
        Id(form["itemId"]),
        form["billable"] == "true",
        Number(form["rate"]),
        Text(form["notes"]));

    private static WorkerDetails WorkerDetails(IFormCollection form) => new(
        form["name"].ToString(),
        Number(form["costRate"]) ?? 0m,
        Number(form["billRate"]),
        Text(form["username"]),
        Id(form["vendorId"]),
        Text(form["role"]),
        Number(form["weeklyHours"]),
        Id(form["classId"]));

    /// <summary>The "for" field is one choice: worker:{id}, role:{name}, item:{id}, or blank for the client alone.</summary>
    private static BillingRateDetails RateDetails(IFormCollection form)
    {
        var target = form["for"].ToString();
        var (kind, value) = target.IndexOf(':', StringComparison.Ordinal) is var i and > 0 ? (target[..i], target[(i + 1)..]) : ("", "");
        return new BillingRateDetails(
            Number(form["rate"]) ?? throw new DomainException("rate.rate_required", "Enter the hourly rate."),
            Id(form["customerId"]),
            kind == "worker" ? Id(value) : null,
            kind == "role" ? Text(value) : null,
            kind == "item" ? Id(value) : null,
            Date(form["startsOn"]));
    }

    private static async Task<IResult> Back(string page, Func<Task> change)
    {
        try
        {
            await change();
            return Results.Redirect(page);
        }
        catch (DomainException ex)
        {
            // The error goes before a "#section", or the browser takes it as part of the fragment.
            var hash = page.IndexOf('#', StringComparison.Ordinal);
            var (path, fragment) = hash < 0 ? (page, "") : (page[..hash], page[hash..]);
            var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            return Results.Redirect($"{path}{separator}error={Uri.EscapeDataString(ex.Message)}{fragment}");
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>A plain number (hours, miles, rates): digits with an optional decimal point, commas as thousands separators.</summary>
    private static decimal? Number(string? value) => FormNumbers.Number(value);

    private static DateOnly Today() => CompanyTime.Today;
}
