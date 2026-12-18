using OpenBook.Application.Ledger;
using OpenBook.Application.Channels;
using OpenBook.Application;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Common;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts for sales channels and their payouts.</summary>
public static class ChannelEndpoints
{
    public const long MaxReportBytes = 20L * 1024 * 1024;

    public static IEndpointRouteBuilder MapChannelEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/sales/channels", async (IFormCollection form, ChannelService channels, CancellationToken ct) =>
        {
            try
            {
                var channel = await channels.CreateAsync(Details(form), ct);
                return Results.Redirect($"/sales/channels/{channel.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/channels?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/channels/{id:guid}", async (Guid id, IFormCollection form, ChannelService channels, CancellationToken ct) =>
            await Back($"/sales/channels/{id}", async () =>
            {
                await channels.UpdateAsync(id, Details(form), ct);
                await channels.SetActiveAsync(id, form["active"] == "true", ct);
            })).RequireAuthorization();

        app.MapPost("/sales/channels/{id:guid}/rules", async (Guid id, IFormCollection form, ChannelService channels, CancellationToken ct) =>
        {
            var rules = new List<ChannelRuleDraft>();
            for (var i = 0; form.ContainsKey($"rtext:{i}"); i++)
            {
                var text = form[$"rtext:{i}"].ToString().Trim();
                var hasAccount = Guid.TryParse(form[$"racct:{i}"], out var account);
                if (text.Length == 0 && !hasAccount)
                    continue;
                if (!hasAccount)
                    return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString($"Rule {i + 1}: choose the account its lines go to.")}#rules");
                rules.Add(new ChannelRuleDraft(text, Enum.TryParse<ChannelLineType>(form[$"rtype:{i}"], out var type) ? type : null, account));
            }

            return await Back($"/sales/channels/{id}", () => channels.SetRulesAsync(id, rules, ct));
        }).RequireAuthorization();

        // Form-bound (the file), so the page's antiforgery token is checked automatically.
        app.MapPost("/sales/channels/{id:guid}/import", async (Guid id, IFormFile? file, ChannelService channels, CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("Choose the report file to import.")}");
            if (file.Length > MaxReportBytes)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("The file is larger than 20 MB. Download a shorter period.")}");
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            try
            {
                var result = await channels.ImportAsync(id, file.FileName, memory.ToArray(), save: true, ct);
                var query = $"imported={result.Saved.Count}&skipped={result.AlreadyImported.Count}";
                if (result.Warnings.Count > 0)
                    query += $"&note={Uri.EscapeDataString(string.Join(" ", result.Warnings))}";
                return Results.Redirect($"/sales/channels/{id}?{query}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxReportBytes * 2));

        app.MapPost("/sales/channels/connections/{id:guid}", async (Guid id, IFormCollection form, ChannelSyncService sync, CancellationToken ct) =>
            await Back($"/sales/channels/{id}", () => sync.ConnectAsync(id, form["shopDomain"].ToString(), form["credential"].ToString(), ct))).RequireAuthorization();

        app.MapPost("/sales/channels/connections/{id:guid}/disconnect", async (IFormCollection _, Guid id, ChannelSyncService sync, CancellationToken ct) =>
            await Back($"/sales/channels/{id}", () => sync.DisconnectAsync(id, ct))).RequireAuthorization();

        app.MapPost("/sales/channels/connections/{id:guid}/sync", async (IFormCollection _, Guid id, ChannelSyncService sync, CancellationToken ct) =>
        {
            try
            {
                var result = await sync.SyncAsync(id, ct);
                return Results.Redirect(result.Succeeded ? $"/sales/channels/{id}?imported={result.Imported}" : $"/sales/channels/{id}?error={Uri.EscapeDataString(result.Error!)}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Form-bound (the file), so the page's antiforgery token is checked automatically.
        app.MapPost("/sales/channels/{id:guid}/orders", async (Guid id, IFormFile? file, ChannelOrderService orders, CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("Choose the orders report to import.")}");
            if (file.Length > MaxReportBytes)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("The file is larger than 20 MB. Download a shorter period.")}");
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            try
            {
                var result = await orders.ImportAsync(id, memory.ToArray(), ct);
                var query = $"orders={result.Orders}&skipped={result.AlreadyImported}";
                if (result.Warnings.Count > 0)
                    query += $"&note={Uri.EscapeDataString(string.Join(" ", result.Warnings))}";
                return Results.Redirect($"/sales/channels/{id}?{query}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxReportBytes * 2));

        app.MapPost("/sales/channels/{id:guid}/returns/import", async (Guid id, IFormFile? file, ChannelOrderService orders, CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("Choose the returns report to import.")}#returns");
            if (file.Length > MaxReportBytes)
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString("The file is larger than 20 MB. Download a shorter period.")}#returns");
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            try
            {
                var result = await orders.ImportReturnsAsync(id, memory.ToArray(), dryRun: false, ct);
                if (!result.Imported && result.Problems.Any())
                {
                    var problems = result.Problems.Take(5).Select(p => $"Row {p.Row}: {p.Status}").ToList();
                    var more = result.Problems.Count() - problems.Count;
                    var message = $"Nothing was recorded. {string.Join(" ", problems)}{(more > 0 ? $" And {more} more." : "")}";
                    return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString(message)}#returns");
                }

                var query = $"returns={result.Recorded}&returnsSkipped={result.AlreadyRecorded}";
                if (result.Warnings.Count > 0)
                    query += $"&note={Uri.EscapeDataString(string.Join(" ", result.Warnings))}";
                return Results.Redirect($"/sales/channels/{id}?{query}#returns");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/channels/{id}?error={Uri.EscapeDataString(ex.Message)}#returns");
            }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxReportBytes * 2));

        app.MapPost("/sales/channels/{id:guid}/skus", async (Guid id, IFormCollection form, ChannelOrderService orders, CancellationToken ct) =>
        {
            var choice = form["itemId"].ToString();
            if (choice.Length == 0)
                return Results.Redirect($"/sales/channels/{id}/skus");
            return await Back($"/sales/channels/{id}/skus", () => orders.MapSkuAsync(id, form["sku"].ToString(), Guid.TryParse(choice, out var item) ? item : null, ct));
        }).RequireAuthorization();

        app.MapGet("/sales/channels/{id:guid}/skus.csv", async (Guid id, ChannelOrderService orders, CancellationToken ct) =>
            Results.File(System.Text.Encoding.UTF8.GetBytes(await orders.SkusCsvAsync(id, ct)), "text/csv", "skus.csv")).RequireAuthorization();

        // Binding the file (with the form) makes minimal APIs check the antiforgery token.
        app.MapPost("/sales/channels/{id:guid}/skus/import", async (Guid id, IFormFile? file, ChannelOrderService orders, CancellationToken ct) =>
        {
            var page = $"/sales/channels/{id}/skus";
            if (file is null || file.Length == 0)
                return Results.Redirect($"{page}?error={Uri.EscapeDataString("Choose a CSV file.")}");
            if (file.Length > MaxReportBytes)
                return Results.Redirect($"{page}?error={Uri.EscapeDataString("The file is larger than 20 MB.")}");
            try
            {
                using var reader = new StreamReader(file.OpenReadStream());
                var count = await orders.ImportSkusCsvAsync(id, await reader.ReadToEndAsync(ct), ct);
                return Results.Redirect($"{page}?changed={count}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // The whole grid in one form: sku:{i} and item:{i} per row ("none" = not stocked, blank = leave it).
        app.MapPost("/sales/channels/{id:guid}/skus/all", async (Guid id, IFormCollection form, ChannelOrderService orders, CancellationToken ct) =>
        {
            var page = $"/sales/channels/{id}/skus";
            var mappings = new List<(string, Guid?)>();
            for (var i = 0; form.ContainsKey($"sku:{i}"); i++)
            {
                var choice = form[$"item:{i}"].ToString();
                if (choice.Length == 0)
                    continue;
                mappings.Add((form[$"sku:{i}"].ToString(), Guid.TryParse(choice, out var item) ? item : null));
            }

            try
            {
                var count = await orders.MapSkusAsync(id, mappings, ct);
                return Results.Redirect($"{page}?changed={count}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Sales tax on posted payouts to the agencies of their states (C052).
        app.MapPost("/sales/channels/{id:guid}/payouts/move-tax", async (Guid id, IFormCollection form, ChannelService channels,
            OpenBook.Application.Ledger.ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            var page = $"/sales/channels/{id}";
            try
            {
                var date = DateOnly.TryParseExact(form["date"], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : CompanyTime.Today;
                var moved = await channels.MoveTaxToAgenciesAsync(id, date, ct);
                return Results.Redirect(moved == 0 ? $"{page}?error={Uri.EscapeDataString("No posted payout has tax to move: it's where the states' agencies would put it already.")}" : $"{page}?changed={moved}#move-tax");
            }
            catch (DomainException ex)
            {
                var password = OpenBook.Web.Security.ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}{password}#move-tax");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/channels/{id:guid}/orders/post-waiting", async (Guid id, IFormCollection _, ChannelOrderService orders, IServiceScopeFactory scopes, CancellationToken ct) =>
        {
            var waiting = (await orders.BatchesAsync(id, ct)).Where(b => b.Status == PayoutStatus.Pending).OrderBy(b => b.Date).Select(b => (b.Id, b.Date)).ToList();
            var (posted, refused) = (0, new List<string>());
            foreach (var (batchId, date) in waiting)
            {
                await using var scope = scopes.CreateAsyncScope();
                try
                {
                    // A scope of its own, which the request's customer filter doesn't reach: as posting one batch, so limit it.
                    await scope.ServiceProvider.GetRequiredService<OpenBook.Application.Sales.CustomerAccess>().ApplyAsync(ct);
                    await scope.ServiceProvider.GetRequiredService<ChannelOrderService>().PostAsync(batchId, ct);
                    posted++;
                }
                catch (DomainException ex)
                {
                    refused.Add($"{date:MMM d}: {ex.Message}");
                }
            }

            var done = $"Posted {posted} of {waiting.Count} waiting order batches." + (refused.Count > 0 ? $" Not posted: {string.Join("; ", refused.Take(5))}" : "");
            return Results.Redirect($"/sales/channels/{id}?done={Uri.EscapeDataString(done)}#orders");
        }).RequireAuthorization();

        app.MapPost("/sales/channels/orders/{id:guid}/post", async (IFormCollection _, Guid id, ChannelOrderService orders, CancellationToken ct) =>
            await Back($"/sales/channels/orders/{id}", () => orders.PostAsync(id, ct))).RequireAuthorization();

        app.MapPost("/sales/channels/orders/{id:guid}/void", async (Guid id, IFormCollection form, ChannelOrderService orders, CancellationToken ct) =>
            await Back($"/sales/channels/orders/{id}", () => orders.VoidAsync(id, form["reason"].ToString() is { Length: > 0 } r ? r : "Orders voided", ct)))
            .RequireAuthorization();

        // Fields: date, memo, qty:{orderLine}.
        app.MapPost("/sales/channels/orders/{id:guid}/returns", async (Guid id, IFormCollection form, ChannelOrderService orders, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            var lines = form.Keys.Where(k => k.StartsWith("qty:", StringComparison.Ordinal))
                .Select(k => (Line: int.TryParse(k[4..], out var n) ? n : 0,
                    Quantity: decimal.TryParse(form[k], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var q) ? q : 0m))
                .Where(l => l.Line > 0 && l.Quantity != 0m).ToList();
            var date = DateOnly.TryParseExact(form["date"], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d : CompanyTime.Today;
            var notRestocked = form.Keys.Where(k => k.StartsWith("nostock:", StringComparison.Ordinal) && form[k] == "true")
                .Select(k => int.TryParse(k[8..], out var n) ? n : 0).Where(n => n > 0).ToHashSet();
            return await Back($"/sales/channels/orders/{id}", () => orders.ReturnAsync(id, date, lines, form["memo"], notRestocked, ct));
        }).RequireAuthorization();

        app.MapPost("/sales/channels/returns/{id:guid}/void", async (Guid id, IFormCollection form, ChannelOrderService orders, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/sales/channels/returns/{id}", () => orders.VoidReturnAsync(id, form["reason"].ToString() is { Length: > 0 } r ? r : "Return voided", ct));
        }).RequireAuthorization();

        app.MapPost("/sales/channels/orders/{id:guid}/dismiss", async (Guid id, IFormCollection form, ChannelOrderService orders, CancellationToken ct) =>
            await Back($"/sales/channels/orders/{id}", () => orders.SetDismissedAsync(id, form["restore"] != "true", ct))).RequireAuthorization();

        app.MapPost("/sales/channels/payouts/{id:guid}/post", async (IFormCollection _, Guid id, ChannelService channels, CancellationToken ct) =>
            await Back($"/sales/channels/payouts/{id}", () => channels.PostAsync(id, ct))).RequireAuthorization();

        app.MapPost("/sales/channels/payouts/{id:guid}/void", async (Guid id, IFormCollection form, ChannelService channels, CancellationToken ct) =>
            await Back($"/sales/channels/payouts/{id}", () => channels.VoidAsync(id, form["reason"].ToString() is { Length: > 0 } r ? r : "Payout voided", ct)))
            .RequireAuthorization();

        app.MapPost("/sales/channels/payouts/{id:guid}/dismiss", async (Guid id, IFormCollection form, ChannelService channels, CancellationToken ct) =>
            await Back($"/sales/channels/payouts/{id}", () => channels.SetDismissedAsync(id, form["restore"] != "true", ct))).RequireAuthorization();

        return app;
    }

    private static ChannelDetails Details(IFormCollection form)
    {
        Guid Id(string name) => Guid.TryParse(form[name], out var id) ? id : Guid.Empty;
        return new ChannelDetails(
            form["name"].ToString(),
            Enum.TryParse<ChannelKind>(form["kind"], out var kind) ? kind : ChannelKind.Other,
            Id("depositAccountId"),
            Id("salesAccountId"),
            Id("shippingAccountId"),
            Id("refundsAccountId"),
            Id("feesAccountId"),
            Id("taxAccountId"),
            Id("adjustmentsAccountId"),
            Id("clearingAccountId") is var clearing && clearing != Guid.Empty ? clearing : null,
            form.ContainsKey("taxSet") ? form["marketplaceTax"] == "true" : null,
            Id("classId") is var cls && cls != Guid.Empty ? cls : null,
            Id("locationId") is var loc && loc != Guid.Empty ? loc : null,
            Id("warehouseId") is var wh && wh != Guid.Empty ? wh : null,
            Id("marketplaceWarehouseId") is var mw && mw != Guid.Empty ? mw : null);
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
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }
}
