using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenBook.Application;
using OpenBook.Application.Import;
using OpenBook.Application.Notes;
using OpenBook.Domain.Notes;

namespace OpenBook.Api;

public sealed record AddNoteRequest(string EntityType, Guid EntityId, string Text);

internal static class PortabilityApi
{
    public static void MapPortabilityApi(this RouteGroupBuilder api)
    {
        // Merging duplicates: everything of mergeId moves to keepId, which is kept (accountant role).
        api.MapPost("/merge/{kind}", async (string kind, MergeRequest r, Application.Lists.MergeService s, CancellationToken ct) => kind switch
        {
            "customers" => Results.Ok(await s.MergeCustomersAsync(r.MergeId, r.KeepId, ct)),
            "vendors" => Results.Ok(await s.MergeVendorsAsync(r.MergeId, r.KeepId, ct)),
            "items" => Results.Ok(await s.MergeItemsAsync(r.MergeId, r.KeepId, ct)),
            _ => Results.NotFound(),
        });

        // Erasing a person's details at their request (admins). confirm is the record's name; what's in the way comes back
        // as 400 erase.not_ready. The documents, the ledger and the audit log stay.
        var erase = api.MapGroup("/erase");
        erase.MapPost("/customers/{id:guid}", async (Guid id, EraseRequest r, Application.Lists.ErasureService s, CancellationToken ct) =>
            await s.EraseCustomerAsync(id, r.Confirm, ct));
        erase.MapPost("/vendors/{id:guid}", async (Guid id, EraseRequest r, Application.Lists.ErasureService s, CancellationToken ct) =>
            await s.EraseVendorAsync(id, r.Confirm, ct));

        // Bodies are the files themselves (text/csv, or the .iif text). With dryRun=true nothing is saved.
        var import = api.MapGroup("/import");
        import.MapPost("/journal-entries", async (HttpRequest request, bool? dryRun, JournalImportService s, CancellationToken ct) =>
        {
            var csv = await ReadAsync(request, ct);
            return dryRun == true ? await s.PreviewEntriesAsync(csv, ct) : await s.ImportEntriesAsync(csv, ct);
        }).Accepts<string>("text/csv");

        import.MapPost("/opening-balances", async (HttpRequest request, DateOnly? asOf, bool? dryRun, JournalImportService s, CancellationToken ct) =>
        {
            var csv = await ReadAsync(request, ct);
            if (dryRun == true)
                return Results.Ok(await s.PreviewBalancesAsync(csv, ct));
            if (asOf is not { } date)
                return Results.BadRequest(new { code = "import.as_of_required", message = "Say the date the balances are as of (asOf=yyyy-mm-dd)." });
            var entry = await s.ImportBalancesAsync(csv, date, ct);
            return Results.Ok(new { entry.Id, entry.Number });
        }).Accepts<string>("text/csv");

        import.MapPost("/iif", async (HttpRequest request, bool? dryRun, IifImportService s, CancellationToken ct) =>
        {
            var text = await ReadAsync(request, ct);
            return dryRun == true ? await s.PreviewAsync(text, ct) : await s.ImportAsync(text, ct);
        }).Accepts<string>("text/plain");

        // Unpaid invoices or bills, as a CSV body. accountId is the income account or category. inHistory: the imported history
        // has them already, so each comes out of it again on the same day.
        import.MapPost("/open-documents/{kind}", async (Application.Import.OpenDocumentKind kind, HttpRequest request, Guid accountId, bool? dryRun, bool? acceptUnexplained, bool? inHistory, Application.Import.OpenDocumentImportService s, CancellationToken ct) =>
        {
            var text = await ReadAsync(request, ct);
            return dryRun == true ? await s.PreviewAsync(kind, text, inHistory == true, ct) : await s.ImportAsync(kind, text, accountId, acceptUnexplained == true, inHistory == true, ct);
        }).Accepts<string>("text/csv");
        import.MapPost("/opening-stock", async (HttpRequest request, DateOnly? date, bool? alreadyInBooks, bool? dryRun, Application.Inventory.OpeningStockImportService s, CancellationToken ct) =>
        {
            var text = await ReadAsync(request, ct);
            return dryRun == true ? await s.PreviewAsync(text, ct) : await s.ImportAsync(text, date ?? CompanyTime.Today, alreadyInBooks == true, ct);
        }).Accepts<string>("text/csv");
        import.MapPost("/projects/{kind}", async (Application.Projects.ProjectImportKind kind, HttpRequest request, bool? dryRun, Application.Projects.ProjectImportService s, CancellationToken ct) =>
        {
            var text = await ReadAsync(request, ct);
            return dryRun == true ? await s.PreviewAsync(kind, text, ct) : await s.ImportAsync(kind, text, ct);
        }).Accepts<string>("text/csv");

        // Any supported program's export as the raw request body: source is a MigrationSource (QuickBooksIif, GnuCash, Xero...).
        // historyInAnotherFile: for a lists file with stock on hand, whether its history (carrying the stock's value) comes in another file.
        import.MapPost("/migrate/{source}", async (string source, HttpRequest request, bool? dryRun, bool? historyInAnotherFile, Application.Import.Migration.MigrationImportService s, CancellationToken ct) =>
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > Application.Import.Migration.MigrationImportService.MaxBytes)
                return Results.BadRequest(new { code = "import.too_large", message = "The file is larger than 20 MB." });
            var content = buffer.ToArray();
            return Results.Ok(dryRun == true ? await s.PreviewAsync(source, content, ct) : await s.ImportAsync(source, content, historyInAnotherFile, ct));
        }).Accepts<byte[]>("application/octet-stream");

        // A ZIP of every table as CSV, the attachments, and README.md documenting it all.
        api.MapGet("/export", async (IDataExporter exporter, CancellationToken ct) =>
        {
            var file = await exporter.ExportAsync(ct);
            var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Delete, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            return Results.File(stream, "application/zip", file.FileName);
        });

        // A note is read, added and removed with its record, as its files are read: the record's area, not only "data".
        var notes = api.MapGroup("/notes");
        notes.MapGet("/{entityType}/{entityId:guid}", async (string entityType, Guid entityId, System.Security.Claims.ClaimsPrincipal user, NoteService s, CancellationToken ct) =>
            !Application.Companies.AuthClaims.MayReadRecord(user, entityType) ? Results.Forbid() : Results.Ok(await s.ListAsync(entityType, entityId, ct)));
        notes.MapPost("/", async (AddNoteRequest r, System.Security.Claims.ClaimsPrincipal user, NoteService s, CancellationToken ct) =>
        {
            if (!Application.Companies.AuthClaims.MayReadRecord(user, r.EntityType))
                return Results.Forbid();
            Note note = await s.AddAsync(r.EntityType, r.EntityId, r.Text, ct);
            return Results.Created($"/api/notes/{note.EntityType}/{note.EntityId}", note);
        });
        notes.MapDelete("/{id:guid}", async (Guid id, System.Security.Claims.ClaimsPrincipal user, NoteService s, CancellationToken ct) =>
        {
            await s.RemoveAsync(id, type => Application.Companies.AuthClaims.MayReadRecord(user, type), ct);
            return Results.NoContent();
        });
    }

    private const int MaxBytes = 5 * 1024 * 1024;

    private static async Task<string> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBytes)
            throw new Domain.Common.DomainException("import.too_large", "Files can be at most 5 MB. Split it into smaller files.");
        return await OpenBook.Application.Import.TextFiles.ReadAsync(request.Body, ct);
    }
}

/// <param name="MergeId">The duplicate, made inactive.</param>
/// <param name="KeepId">The one everything moves to.</param>
public sealed record MergeRequest(Guid MergeId, Guid KeepId);

/// <param name="Confirm">The record's name, as its details show it.</param>
public sealed record EraseRequest(string? Confirm);
