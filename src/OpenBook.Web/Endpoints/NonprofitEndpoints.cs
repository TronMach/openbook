using System.Globalization;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Application.Nonprofit;
using OpenBook.Application.Segments;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Segments;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts from the nonprofit pages and a class's functional area (antiforgery-checked, form-bound).</summary>
public static class NonprofitEndpoints
{
    public static IEndpointRouteBuilder MapNonprofitEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: date, classId ("" = no class), amount, memo, ClosingPassword.
        app.MapPost("/nonprofit/releases", async (IFormCollection form, NonprofitService nonprofit, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            var date = Date(form["date"]) ?? CompanyTime.Today;
            try
            {
                var release = await nonprofit.ReleaseAsync(new ReleaseCommand(
                    date,
                    Guid.TryParse(form["classId"], out var c) ? c : null,
                    Number(form["amount"]) ?? throw new DomainException("release.amount", "Enter an amount above zero to release."),
                    form["memo"]), ct);
                return Results.Redirect($"/nonprofit/releases/{release.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/nonprofit?asOf={date:yyyy-MM-dd}&error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/releases/{id:guid}/void", async (Guid id, IFormCollection form, NonprofitService nonprofit, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var reason = form["reason"].ToString().Trim() is { Length: > 0 } r ? r : throw new DomainException("void.reason_required", "Say why.");
                await nonprofit.VoidAsync(id, reason, ct);
                return Results.Redirect($"/nonprofit/releases/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/nonprofit/releases/{id}?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/functional-classes", async (IFormCollection form, NonprofitService nonprofit, CancellationToken ct) =>
        {
            var changed = await nonprofit.SetUpFunctionalClassesAsync(ct);
            return Results.Redirect($"/nonprofit?classes={changed}");
        }).RequireAuthorization();

        // Gifts. Fields: donorId, date, amount, kind, debitAccountId, incomeAccountId, pledgeId, classId, reference, memo,
        // description, goodsValue, goodsDescription, ClosingPassword.
        app.MapPost("/nonprofit/gifts/{id:guid}/edit", async (Guid id, IFormCollection form, GiftService gifts, OpenBook.Application.IRecordVersions versions,
            ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                await versions.EnsureUnchangedAsync<Donation>(id, int.TryParse(form["version"], out var v) ? v : null, ct);
                await gifts.ChangeAsync(id, new ChangeGiftCommand(
                    Id(form["donorId"]) ?? throw new DomainException("donation.donor_required", "Choose the donor."),
                    Date(form["date"]) ?? CompanyTime.Today,
                    Number(form["amount"]) ?? throw new DomainException("donation.amount", "Enter an amount above zero."),
                    Id(form["debitAccountId"]) ?? Guid.Empty,
                    form["reason"].ToString(),
                    Id(form["incomeAccountId"]),
                    Id(form["classId"]),
                    form["reference"],
                    form["memo"],
                    form["description"],
                    Number(form["goodsValue"]) ?? 0m,
                    form["goodsDescription"],
                    Id(form["exchangeAccountId"])), ct);
                return Results.Redirect($"/nonprofit/gifts/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/nonprofit/gifts/{id}/edit?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        // checkId: a scanned check recorded as this gift (L21 K3): its picture is attached and it leaves the inbox, in the same save.
        app.MapPost("/nonprofit/gifts", async (IFormCollection form, GiftService gifts, OpenBook.Application.Documents.DocumentConversionService conversions,
            OpenBook.Application.Documents.DocumentCaptureService documents, HttpContext http, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            var checkId = Id(form["checkId"]);
            closing.Password = Password(form);
            try
            {
                // Parts of the check for other purposes (C315): split:amount:i with split:income:i and split:class:i.
                var parts = new List<GiftPart>();
                for (var i = 0; i < GiftService.MaxParts + 1 && form.ContainsKey($"split:amount:{i}"); i++)
                {
                    if (string.IsNullOrWhiteSpace(form[$"split:amount:{i}"]))
                        continue;
                    parts.Add(new GiftPart(Number(form[$"split:amount:{i}"]) ?? throw new DomainException("donation.split_amount", "Each part is an amount above zero, in cents."),
                        Id(form[$"split:income:{i}"]), Id(form[$"split:class:{i}"])));
                }

                var command = new RecordGiftCommand(
                    Id(form["donorId"]) ?? throw new DomainException("donation.donor_required", "Choose the donor."),
                    Date(form["date"]) ?? CompanyTime.Today,
                    Number(form["amount"]) ?? throw new DomainException("donation.amount", "Enter an amount above zero."),
                    Id(form["debitAccountId"]) ?? Guid.Empty,
                    Enum.TryParse<GiftKind>(form["kind"], out var kind) ? kind : GiftKind.Cash,
                    Id(form["incomeAccountId"]),
                    Id(form["pledgeId"]),
                    Id(form["classId"]),
                    form["reference"],
                    form["memo"],
                    form["description"],
                    Number(form["goodsValue"]) ?? 0m,
                    form["goodsDescription"],
                    Enum.TryParse<OpenBook.Domain.Sales.PaymentMethod>(form["method"], out var method) ? method : null,
                    form["campaign"],
                    Id(form["exchangeAccountId"]));
                var recorded = checkId is { } check
                    ? await conversions.RecordGiftAsync(check, command, parts, ct)
                    : await gifts.RecordSplitAsync(command, parts, ct);
                // A check of a stack (L21 K4) goes back to its upload's list for the next one, when there's more to it.
                if (checkId is { } recordedCheck && await StackOfAsync(documents, recordedCheck, ct) is { } stack
                    && AccessRules.Allows(http.User, $"/sales/payments/scan/{stack}", HttpMethods.Get, out _))
                    return Results.Redirect($"/sales/payments/scan/{stack}?done=gift&record={recorded[0].Id}");
                return Results.Redirect(recorded.Count == 1 ? $"/nonprofit/gifts/{recorded[0].Id}" : $"/nonprofit/gifts/{recorded[0].Id}?split={recorded.Count}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                var fromCheck = checkId is { } c ? $"&check={c}" : "";
                return Results.Redirect($"/nonprofit/gifts/new?donor={form["donorId"]}&pledge={form["pledgeId"]}&kind={form["kind"]}{fromCheck}&error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/gifts/{id:guid}/campaign", async (Guid id, IFormCollection form, GiftService gifts, CancellationToken ct) =>
        {
            try
            {
                await gifts.SetCampaignAsync(id, form["campaign"], ct);
                return Results.Redirect($"/nonprofit/gifts/{id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/gifts/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Soft credits (C622). Fields: donorId, amount (blank: all of the gift), note.
        app.MapPost("/nonprofit/gifts/{id:guid}/soft-credits", async (Guid id, IFormCollection form, SoftCreditService credits, CancellationToken ct) =>
        {
            try
            {
                await credits.AddAsync(id, Id(form["donorId"]) ?? throw new DomainException("soft_credit.donor_required", "Choose who to credit."),
                    string.IsNullOrWhiteSpace(form["amount"]) ? null : Number(form["amount"]) ?? throw new DomainException("soft_credit.amount", "Credit an amount above zero, up to the gift, in cents."),
                    form["note"], ct);
                return Results.Redirect($"/nonprofit/gifts/{id}#soft-credits");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/gifts/{id}?error={Uri.EscapeDataString(ex.Message)}#soft-credits");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/gifts/{id:guid}/soft-credits/{creditId:guid}/remove", async (Guid id, Guid creditId, IFormCollection _, SoftCreditService credits, CancellationToken ct) =>
        {
            await credits.RemoveAsync(creditId, ct);
            return Results.Redirect($"/nonprofit/gifts/{id}#soft-credits");
        }).RequireAuthorization();

        // Households (C622). Fields: donorId, name, salutation.
        app.MapPost("/nonprofit/households", async (IFormCollection form, HouseholdService households, CancellationToken ct) =>
        {
            try
            {
                var household = await households.CreateAsync(Id(form["donorId"]) ?? throw new DomainException("household.donor_required", "Choose the donor."),
                    form["name"], form["salutation"], ct);
                return Results.Redirect($"/nonprofit/households/{household.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/households?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/households/{id:guid}", (Guid id, IFormCollection form, HouseholdService households, CancellationToken ct) =>
            Household(id, () => households.RenameAsync(id, form["name"], form["salutation"], ct))).RequireAuthorization();

        app.MapPost("/nonprofit/households/{id:guid}/members", (Guid id, IFormCollection form, HouseholdService households, CancellationToken ct) =>
            Household(id, () => households.AddMemberAsync(id, Id(form["donorId"]) ?? throw new DomainException("household.donor_required", "Choose the donor to add."), ct))).RequireAuthorization();

        app.MapPost("/nonprofit/households/{id:guid}/members/{donorId:guid}/remove", (Guid id, Guid donorId, IFormCollection _, HouseholdService households, CancellationToken ct) =>
            Household(id, () => households.RemoveMemberAsync(id, donorId, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/households/{id:guid}/members/{donorId:guid}/primary", (Guid id, Guid donorId, IFormCollection _, HouseholdService households, CancellationToken ct) =>
            Household(id, () => households.MakePrimaryAsync(id, donorId, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/households/{id:guid}/remove", async (Guid id, IFormCollection _, HouseholdService households, CancellationToken ct) =>
        {
            await households.RemoveAsync(id, ct);
            return Results.Redirect("/nonprofit/households?removed=true");
        }).RequireAuthorization();

        app.MapGet("/nonprofit/statements/{year:int}/households/{householdId:guid}", (int year, Guid householdId, GiftService gifts, CancellationToken ct) =>
            Pdf("/nonprofit/thanks", async () => (await gifts.HouseholdStatementAsync(householdId, year, ct)).Pdf)).RequireAuthorization();

        // Gifts from before the move (C080): imported as history, never posted.
        app.MapPost("/nonprofit/gifts/history/import", async (IFormFile? file, IFormCollection form, GiftHistoryService history, CancellationToken ct) =>
        {
            const string page = "/nonprofit/gifts/history";
            if (file is null || file.Length == 0)
                return Results.Redirect($"{page}?error={Uri.EscapeDataString("Choose a CSV file.")}");
            if (file.Length > ChannelEndpoints.MaxReportBytes)
                return Results.Redirect($"{page}?error={Uri.EscapeDataString("The file is larger than 20 MB.")}");
            try
            {
                await using var content = file.OpenReadStream();
                var imported = await history.ImportAsync(await OpenBook.Application.Import.TextFiles.ReadAsync(content, ct), ct);
                return Results.Redirect($"{page}?added={imported.Added}&skipped={imported.Skipped}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/gifts/history/{id:guid}/remove", async (Guid id, IFormCollection form, GiftHistoryService history, CancellationToken ct) =>
        {
            var back = AccessRules.LocalPath(form["back"]) ?? "/nonprofit/gifts/history";
            await history.RemoveAsync(id, ct);
            return Results.Redirect(back);
        }).RequireAuthorization();

        app.MapPost("/nonprofit/gifts/{id:guid}/void", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/gifts/{id}", () => gifts.VoidAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        // A gift that came back from the bank (C132), and taking that back.
        app.MapPost("/nonprofit/gifts/{id:guid}/return", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/gifts/{id}", () => gifts.ReturnAsync(id, Date(form["date"]) ?? CompanyTime.Today, Number(form["fee"]) ?? 0m,
                Id(form["feeAccountId"]), form["reason"].ToString(), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/gifts/{id:guid}/return/undo", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/gifts/{id}", () => gifts.UndoReturnAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        app.MapGet("/nonprofit/pledges/{id:guid}/statement", (Guid id, GiftService gifts, CancellationToken ct) =>
            Pdf($"/nonprofit/pledges/{id}", async () => (await gifts.PledgeStatementAsync(id, CompanyTime.Today, ct)).Pdf)).RequireAuthorization();

        app.MapGet("/nonprofit/gifts/{id:guid}/letter", (Guid id, GiftService gifts, CancellationToken ct) =>
            Pdf($"/nonprofit/gifts/{id}", async () => (await gifts.AcknowledgmentAsync(id, ct)).Pdf)).RequireAuthorization();

        // Fields: id (one per ticked gift), back.
        app.MapPost("/nonprofit/thanks/mark", async (IFormCollection form, GiftService gifts, CancellationToken ct) =>
        {
            var back = form["back"].ToString() is { } b && b.StartsWith("/nonprofit/", StringComparison.Ordinal) ? b : "/nonprofit/thanks";
            var ids = form["id"].Select(Id).OfType<Guid>().ToList();
            var marked = await gifts.MarkAcknowledgedAsync(ids, ct);
            return Results.Redirect(back == "/nonprofit/thanks" ? $"{back}?done={Uri.EscapeDataString($"{marked} gift(s) marked as thanked.")}" : back);
        }).RequireAuthorization();

        // The ticked gifts' letters: one PDF to print, or each emailed (an emailed letter marks its gift thanked).
        app.MapPost("/nonprofit/thanks/letters", (IFormCollection form, GiftService gifts, CancellationToken ct) =>
            Pdf("/nonprofit/thanks", async () => (await gifts.AcknowledgmentsAsync([.. form["id"].Select(Id).OfType<Guid>()], ct)).Pdf)).RequireAuthorization();

        app.MapPost("/nonprofit/thanks/email", async (IFormCollection form, EmailService email, CancellationToken ct) =>
        {
            try
            {
                var ids = form["id"].Select(Id).OfType<Guid>().Distinct().ToList();
                if (ids.Count == 0)
                    throw new DomainException("donation.none_chosen", "Tick at least one gift.");
                var run = await email.SendEachAsync([.. ids.Select(id => new EmailSource(OpenBook.Domain.Email.EmailKind.GiftAcknowledgment, id))], ct);
                var notSent = run.NoEmail.Select(n => $"{n}: no email address").Concat(run.Failed.Select(f => $"{f.Name}: {f.Reason}")).ToList();
                var done = $"{run.Sent.Count} letter(s) emailed." + (notSent.Count > 0 ? $" Not sent: {string.Join("; ", notSent)}." : "");
                return Results.Redirect($"/nonprofit/thanks?done={Uri.EscapeDataString(done)}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/thanks?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapGet("/nonprofit/statements/{year:int}", (int year, GiftService gifts, CancellationToken ct) =>
            Pdf("/nonprofit/thanks", async () => (await gifts.YearStatementsAsync(year, ct)).Pdf)).RequireAuthorization();

        app.MapGet("/nonprofit/statements/{year:int}/{donorId:guid}", (int year, Guid donorId, GiftService gifts, CancellationToken ct) =>
            Pdf("/nonprofit/thanks", async () => (await gifts.YearStatementAsync(donorId, year, ct)).Pdf)).RequireAuthorization();

        app.MapPost("/nonprofit/statements/{year:int}/email", async (int year, IFormCollection form, GiftService gifts, EmailService email, CancellationToken ct) =>
        {
            try
            {
                var donors = await gifts.DonorsInYearAsync(year, ct);
                var run = await email.SendEachAsync([.. donors.Select(d => new EmailSource(OpenBook.Domain.Email.EmailKind.GivingStatement, d, Year: year))], ct);
                var notSent = run.NoEmail.Select(n => $"{n}: no email address").Concat(run.Failed.Select(f => $"{f.Name}: {f.Reason}")).ToList();
                var done = $"{run.Sent.Count} statement(s) sent." + (notSent.Count > 0 ? $" Not sent: {string.Join("; ", notSent)}." : "")
                    + (run.AlreadySent is { Count: > 0 } had ? $" {had.Count} already had theirs in the last hour." : "");
                return Results.Redirect($"/nonprofit/thanks?year={year}&done={Uri.EscapeDataString(done)}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/thanks?year={year}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Pledges. Fields: donorId, date, amount, dueDate, incomeAccountId, classId, memo, ClosingPassword.
        app.MapPost("/nonprofit/pledges", async (IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var pledge = await gifts.PledgeAsync(new PledgeCommand(
                    Id(form["donorId"]) ?? throw new DomainException("donation.donor_required", "Choose the donor."),
                    Date(form["date"]) ?? CompanyTime.Today,
                    Number(form["amount"]) ?? throw new DomainException("pledge.amount", "Enter an amount above zero."),
                    Id(form["incomeAccountId"]),
                    Id(form["classId"]),
                    Date(form["dueDate"]),
                    form["memo"],
                    form["alreadyOnBooks"] == "true"), ct);
                return Results.Redirect($"/nonprofit/pledges/{pledge.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/nonprofit/pledges/new?donor={form["donorId"]}&error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/pledges/{id:guid}/void", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/pledges/{id}", () => gifts.VoidPledgeAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/pledges/{id:guid}/cancel", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/pledges/{id}", () => gifts.CancelRestAsync(id, Date(form["date"]) ?? CompanyTime.Today, ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/pledges/{id:guid}/installments", async (Guid id, IFormCollection form, GiftService gifts, CancellationToken ct) =>
            await Back($"/nonprofit/pledges/{id}", async () =>
            {
                if (form["clear"] == "true")
                    return await gifts.SetInstallmentsAsync(id, [], ct);

                var pledge = await gifts.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(GiftService.PledgeEntity, id);
                var count = (int)(Number(form["count"]) ?? 0m);
                var months = (int)(Number(form["months"]) ?? 1m);
                var first = Date(form["first"]) ?? throw new DomainException("pledge.installment_first", "Choose the date the first installment is due.");
                return await gifts.SetInstallmentsAsync(id, Pledge.Spread(pledge.Pledge.Amount, first, count, months), ct);
            })).RequireAuthorization();

        app.MapPost("/nonprofit/pledges/{id:guid}/uncancel", async (Guid id, IFormCollection form, GiftService gifts, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/pledges/{id}", () => gifts.UndoCancelAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/settings", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, GiftService gifts, CancellationToken ct) =>
        {
            try
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<OpenBook.Domain.Nonprofit.GiftSettings>(versions, form, ct);
                await gifts.SaveSettingsAsync(new GiftSettingsCommand(form["ein"], form["signerName"], form["signerTitle"], form["intro"],
                    form.ContainsKey("onlineGivingSet") ? form["onlineGiving"] == "true" : null), ct);
                return Results.Redirect("/nonprofit/settings?saved=true");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/nonprofit/settings?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Grants. Fields: name, funderId, reference, amount, awardedOn, startsOn, endsOn, classId, incomeAccountId, conditional, terms.
        app.MapPost("/nonprofit/grants", async (IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var today = CompanyTime.Today;
                var grant = await grants.CreateAsync(new GrantCommand(
                    form["name"].ToString(),
                    Id(form["funderId"]) ?? throw new DomainException("grant.funder_required", "Choose the funder."),
                    Number(form["amount"]) ?? throw new DomainException("grant.amount", "Enter the amount awarded."),
                    Date(form["awardedOn"]) ?? today,
                    Date(form["startsOn"]) ?? today,
                    Date(form["endsOn"]) ?? today,
                    Id(form["classId"]),
                    Id(form["incomeAccountId"]),
                    form["conditional"] == "true",
                    form["reference"],
                    form["terms"],
                    Id(form["parentClassId"]),
                    form["alreadyOnBooks"] == "true"), ct);
                return Results.Redirect($"/nonprofit/grants/{grant.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/nonprofit/grants/new?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/receive", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.ReceiveAsync(id, Date(form["date"]) ?? CompanyTime.Today,
                Number(form["amount"]) ?? 0m, Id(form["bankAccountId"]) ?? Guid.Empty, int.TryParse(form["requestLine"], out var request) ? request : null, ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/requests", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.RequestAsync(id, Date(form["date"]) ?? CompanyTime.Today,
                Date(form["from"]) ?? CompanyTime.Today, Date(form["to"]) ?? CompanyTime.Today, FormNumbers.Amount(form["amount"]), ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/requests/{line:int}/void", async (Guid id, int line, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.VoidRequestAsync(id, line, ct))).RequireAuthorization();

        app.MapGet("/nonprofit/grants/{id:guid}/requests/{line:int}/letter", async (Guid id, int line, GrantService grants, CancellationToken ct) =>
        {
            var letter = await grants.RequestLetterAsync(id, line, ct);
            return Results.File(letter.Pdf, "application/pdf", letter.FileName);
        }).RequireAuthorization();

        // Shared cost allocations.
        app.MapPost("/nonprofit/allocations/rules", async (IFormCollection form, AllocationService allocations, CancellationToken ct) =>
            await Back("/nonprofit/allocations", () =>
            {
                var shares = Enumerable.Range(0, 8).Select(i => new AllocationShareDraft(Id(form[$"class:{i}"]) ?? Guid.Empty, Number(form[$"percent:{i}"]) ?? 0m)).ToList();
                return allocations.SaveAsync(Id(form["id"]),
                    new AllocationRuleDetails(form["name"].ToString(), Id(form["accountId"]) ?? Guid.Empty, Id(form["poolClassId"]), shares, form["monthly"] == "true"), ct);
            })).RequireAuthorization();

        app.MapPost("/nonprofit/allocations/rules/{id:guid}/active", async (Guid id, IFormCollection form, AllocationService allocations, CancellationToken ct) =>
            await Back("/nonprofit/allocations", () => allocations.SetActiveAsync(id, form["active"] == "true", ct))).RequireAuthorization();

        app.MapPost("/nonprofit/allocations/run", async (IFormCollection form, AllocationService allocations, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["closingPassword"];
            return await Back("/nonprofit/allocations", () => allocations.RunAsync(Date(form["from"]) ?? CompanyTime.Today, Date(form["to"]) ?? CompanyTime.Today, null, ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/allocations/runs/{id:guid}/void", async (Guid id, IFormCollection form, AllocationService allocations, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["closingPassword"];
            return await Back("/nonprofit/allocations", () => allocations.VoidAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/recognize", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.RecognizeAsync(id, Date(form["through"]) ?? CompanyTime.Today, ct));
        }).RequireAuthorization();

        // Fields: account:{i}, amount:{i}.
        app.MapPost("/nonprofit/grants/{id:guid}/budget", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () =>
            {
                var lines = form.Keys.Where(k => k.StartsWith("account:", StringComparison.Ordinal))
                    .Select(k => (Account: Id(form[k]), Amount: Number(form["amount:" + k["account:".Length..]]) ?? 0m,
                        Category: form["category:" + k["account:".Length..]].ToString() is { Length: > 0 } c ? c : null))
                    .Where(l => l.Account is not null && (l.Amount != 0m || l.Category is not null))
                    .Select(l => new GrantBudgetDraft(l.Account!.Value, l.Amount, l.Category)).ToList();
                return grants.SetBudgetAsync(id, lines, ct);
            })).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/receipts/{line:int}/void", async (Guid id, int line, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.VoidReceiptAsync(id, line, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/reports", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.AddReportDueAsync(id,
                Date(form["dueOn"]) ?? throw new DomainException("grant.report_date_required", "Enter the date it's due."), form["title"], ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/reports/{line:int}/sent", async (Guid id, int line, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.MarkReportSentAsync(id, line, form["undo"] == "true" ? null : Date(form["sentOn"]) ?? CompanyTime.Today, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/reports/{line:int}/remove", async (Guid id, int line, IFormCollection _, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.RemoveReportDueAsync(id, line, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/edit", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.UpdateAsync(id, new GrantDetailsCommand(form["name"].ToString(), form["reference"],
                Date(form["startsOn"]) ?? throw new DomainException("grant.dates_required", "Enter when the grant period starts."),
                Date(form["endsOn"]) ?? throw new DomainException("grant.dates_required", "Enter when the grant period ends."), form["terms"]), ct))).RequireAuthorization();

        // Federal award details and the indirect rate (C076).
        app.MapPost("/nonprofit/grants/{id:guid}/federal", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.SetFederalAsync(id, form["assistanceListing"], form["agency"], form["passThrough"],
                Number(form["indirectRate"]) ?? 0m, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/share", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.SetFundingShareAsync(id, Number(form["percent"]) ?? 0m, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/amend", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.AmendAsync(id, Date(form["date"]) ?? CompanyTime.Today, Number(form["amount"]) ?? 0m, form["reason"], ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/reduce", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.ReduceAsync(id, Date(form["date"]) ?? CompanyTime.Today, Number(form["amount"]) ?? 0m, form["reason"], ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/return-advance", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.ReturnAdvanceAsync(id, Date(form["date"]) ?? CompanyTime.Today, Number(form["amount"]) ?? 0m,
                Id(form["bankAccountId"]) ?? Guid.Empty, form["reason"], ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/adjustments/{line:int}/void", async (Guid id, int line, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.VoidAdjustmentAsync(id, line, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/recognitions/{line:int}/void", async (Guid id, int line, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.VoidRecognitionAsync(id, line, Reason(form), ct));
        }).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/close", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.CloseAsync(id, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/reopen", async (Guid id, IFormCollection form, GrantService grants, CancellationToken ct) =>
            await Back($"/nonprofit/grants/{id}", () => grants.ReopenAsync(id, ct))).RequireAuthorization();

        app.MapPost("/nonprofit/grants/{id:guid}/void", async (Guid id, IFormCollection form, GrantService grants, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/nonprofit/grants/{id}", () => grants.VoidAsync(id, Reason(form), ct));
        }).RequireAuthorization();

        // Recurring gifts. Fields: donorId, amount, depositAccountId, frequency, interval, startDate, endDate, maxOccurrences,
        // pledgeId, incomeAccountId, classId, memo, autoCreate.
        app.MapPost("/nonprofit/recurring", async (IFormCollection form, RecurringGiftService recurring, CancellationToken ct) =>
            await Back("/nonprofit/recurring", () => recurring.CreateAsync(RecurringDetails(form), ct))).RequireAuthorization();

        app.MapPost("/nonprofit/recurring/{id:guid}", async (Guid id, IFormCollection form, RecurringGiftService recurring, CancellationToken ct) =>
            await Back("/nonprofit/recurring", () => recurring.UpdateAsync(id, RecurringDetails(form), ct))).RequireAuthorization();

        app.MapPost("/nonprofit/recurring/{id:guid}/active", async (Guid id, IFormCollection form, RecurringGiftService recurring, CancellationToken ct) =>
            await Back("/nonprofit/recurring", () => recurring.SetActiveAsync(id, form["active"] == "true", ct))).RequireAuthorization();

        app.MapPost("/nonprofit/recurring/record", async (IFormCollection form, RecurringGiftService recurring, CancellationToken ct) =>
        {
            var results = await recurring.CreateDueAsync(CompanyTime.Today, automaticOnly: false, ct: ct);
            var created = results.Sum(r => r.Created.Count);
            var errors = results.Where(r => r.Error is not null).Select(r => r.Error!).ToList();
            var done = $"{created} gift(s) recorded." + (errors.Count > 0 ? $" Stopped: {string.Join("; ", errors)}" : "");
            return Results.Redirect($"/nonprofit/recurring?done={Uri.EscapeDataString(done)}");
        }).RequireAuthorization();

        // On a class's page; "" clears the area (the parent's applies).
        app.MapPost("/segments/{id:guid}/functional-area", async (Guid id, IFormCollection form, SegmentService segments, CancellationToken ct) =>
        {
            try
            {
                await segments.SetFunctionalAreaAsync(id, Enum.TryParse<FunctionalArea>(form["area"], out var area) ? area : null, ct);
                return Results.Redirect($"/segments/{id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/segments/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        return app;
    }

    /// <summary>A PDF, or back to the page with why not (a link kept in a tab or typed: a year with no gifts, a voided gift).</summary>
    private static async Task<IResult> Pdf(string page, Func<Task<byte[]>> make)
    {
        try
        {
            return Results.File(await make(), "application/pdf");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    private static async Task<IResult> Back<T>(string page, Func<Task<T>> change)
    {
        try
        {
            await change();
            return Results.Redirect(page);
        }
        catch (DomainException ex)
        {
            var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}{password}");
        }
    }

    private static RecurringGiftDetails RecurringDetails(IFormCollection form) => new(
        Id(form["donorId"]) ?? throw new DomainException("donation.donor_required", "Choose the donor."),
        Number(form["amount"]) ?? 0m,
        Id(form["depositAccountId"]) ?? throw new DomainException("donation.account_required", "Choose the bank account it goes into."),
        Enum.TryParse<OpenBook.Domain.Ledger.RecurrenceFrequency>(form["frequency"], out var frequency) ? frequency : OpenBook.Domain.Ledger.RecurrenceFrequency.Monthly,
        Date(form["startDate"]) ?? CompanyTime.Today,
        int.TryParse(form["interval"], out var interval) ? interval : 1,
        Date(form["endDate"]),
        int.TryParse(form["maxOccurrences"], out var max) ? max : null,
        form["autoCreate"] == "true",
        Id(form["incomeAccountId"]),
        Id(form["classId"]),
        Id(form["pledgeId"]),
        form["memo"]);

    private static string Reason(IFormCollection form) =>
        form["reason"].ToString().Trim() is { Length: > 0 } reason ? reason : throw new DomainException("void.reason_required", "Say why.");

    private static async Task<IResult> Household(Guid id, Func<Task<OpenBook.Domain.Nonprofit.Household>> change)
    {
        try
        {
            await change();
            return Results.Redirect($"/nonprofit/households/{id}");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"/nonprofit/households/{id}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    /// <summary>The upload a scanned check came with, when it holds other checks too (L21 K4).</summary>
    internal static async Task<Guid?> StackOfAsync(OpenBook.Application.Documents.DocumentCaptureService documents, Guid checkId, CancellationToken ct) =>
        await documents.GetAsync(checkId, ct) is { StackId: { } stack } && (await documents.ListStackAsync(stack, ct)).Count > 1 ? stack : null;

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static string? Password(IFormCollection form) => form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static decimal? Number(string? value) => FormNumbers.Number(value);
}
