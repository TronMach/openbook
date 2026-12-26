using System.Globalization;
using OpenBook.Application.Documents;
using OpenBook.Application.Import;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>The document inbox's form posts: upload, check the fields, read again, dismiss or put back, and the Claude setting.</summary>
public static class DocumentEndpoints
{
    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: file (one or several), kind, claude ("true" to let Claude read it when switched on), purchaseOrderId (optional:
        // uploaded from that order). One file opens its page; several go back to the inbox, saying what was read and what was refused.
        // The form is bound (not read by hand) so the antiforgery check runs.
        app.MapPost("/documents/upload", async (IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
        {
            if (!Enum.TryParse<DocumentKind>(form["kind"], out var kind) || !Enum.IsDefined(kind))
                return Results.Redirect($"/documents?error={Uri.EscapeDataString("Choose what kind of document it is.")}");
            return await UploadAsync(form, documents, kind, "/documents", ct);
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes));

        // Sales → Scan checks (L21 K1): checks from customers, in the sales area, so whoever receives payments can scan them.
        // Fields: file (one or several), claude. Several go back to the page.
        app.MapPost("/sales/payments/scan", async (IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
            await UploadAsync(form, documents, DocumentKind.CustomerCheck, "/sales/payments/scan", ct))
            .RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes));

        // A check's fields: party, partyId, number, date, total, payerAddress, amountInWords, memo, bankName, routingNumber, accountNumber
        // (the payer's full account number, typed to correct the one read: only its last four digits and a keyed hash are kept).
        app.MapPost("/documents/{id:guid}/check", async (Guid id, IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                await documents.ReviewCheckAsync(id, new CheckReviewCommand(new CheckReview(
                    Text(form["party"]), Id(form["partyId"]), Text(form["number"]), Date(form["date"]), Amount(form["total"], "Amount"), Text(form["payerAddress"]),
                    Text(form["amountInWords"]), Text(form["memo"]), Text(form["bankName"]), Text(form["routingNumber"])), Text(form["accountNumber"])), ct);
                return "done=saved";
            })).RequireAuthorization();

        // Field: customerId, one of the suggested payers (L21 K2): it becomes the check's customer and its account is remembered as theirs.
        app.MapPost("/documents/{id:guid}/check/payer", async (Guid id, IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                await documents.ConfirmPayerAsync(id, Id(form["customerId"]) ?? throw new DomainException("check.customer_required", "Choose the customer."), ct);
                return "done=payer";
            })).RequireAuthorization();

        // Fields: party, partyId, number, date, dueDate, orderReference, purchaseOrderId, subtotal, tax, shipping, total, rows,
        // and per row i: desc:i, sku:i, qty:i, price:i, amount:i, item:i.
        app.MapPost("/documents/{id:guid}/review", async (Guid id, IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                var document = await documents.GetAsync(id, ct) ?? throw new EntityNotFoundException(DocumentCaptureService.EntityType, id);
                var fromVendor = DocumentKinds.IsFromVendor(document.Kind);
                var party = Id(form["partyId"]);
                var rows = int.TryParse(form["rows"], NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? Math.Min(r, CapturedDocument.MaxLines + 20) : 0;
                var lines = Enumerable.Range(0, rows).Select(i => new DocumentReviewLine(
                    Text(form[$"desc:{i}"]), Text(form[$"sku:{i}"]), Number(form[$"qty:{i}"], "Quantity"), Number(form[$"price:{i}"], "Unit price"),
                    Amount(form[$"amount:{i}"], "Amount"), Id(form[$"item:{i}"]), Text(form[$"unit:{i}"]), Text(form[$"barcode:{i}"]))).ToList();
                await documents.ReviewAsync(id, new DocumentReview(
                    Text(form["party"]), fromVendor ? party : null, fromVendor ? null : party, Text(form["number"]), Date(form["date"]), Date(form["dueDate"]),
                    Text(form["orderReference"]), fromVendor ? Id(form["purchaseOrderId"]) : null,
                    Amount(form["subtotal"], "Subtotal"), Amount(form["tax"], "Tax"), Amount(form["shipping"], "Shipping"), Amount(form["total"], "Total"), lines), ct);
                return "done=saved";
            })).RequireAuthorization();

        // A vendor's CSV or Excel file (L25 I3). Fields: vendorId, headerRow (blank: the file has no headings), and a column number or
        // blank in code, barcode, description, quantity, unit, cost, amount.
        app.MapPost("/documents/{id:guid}/columns", async (Guid id, IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
        {
            int? Column(string name) => int.TryParse(form[name], NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : null;
            var header = Column("headerRow");
            try
            {
                await documents.ReadColumnsAsync(id, new ReadColumnsCommand(new VendorFileColumns(Column("code"), Column("barcode"), Column("description"),
                    Column("quantity"), Column("unit"), Column("cost"), Column("amount")), Id(form["vendorId"]), header, header is not null), ct);
                return Results.Redirect($"/documents/{id}?done=columns");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/documents/{id}/columns?error={Uri.EscapeDataString(ex.Message)}&headings={(header is { } h ? (h + 1).ToString(CultureInfo.InvariantCulture) : "0")}");
            }
        }).RequireAuthorization();

        // Products from lines without one (L25 I3). Fields: type, incomeAccountId, category, unit, taxable, markup, and per product, by its
        // line number n: make (repeated: n), name:n, barcode:n, cost:n, per:n.
        app.MapPost("/documents/{id:guid}/products", async (Guid id, IFormCollection form, DocumentProductService products, CancellationToken ct) =>
        {
            try
            {
                var chosen = form["make"].Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var line) ? line : 0).Where(n => n > 0)
                    .Select(n => new MakeProduct(n, Text(form[$"name:{n}"]) ?? "", Text(form[$"barcode:{n}"]), Number(form[$"cost:{n}"], "Cost"), Number(form[$"per:{n}"], "How many in one"))).ToList();
                var made = await products.MakeAsync(id, new MakeProductsCommand(chosen,
                    form["type"] == "NonInventory" ? OpenBook.Domain.Sales.ItemType.NonInventory : OpenBook.Domain.Sales.ItemType.Inventory,
                    Id(form["incomeAccountId"]), Text(form["category"]), Text(form["unit"]), form["taxable"] == "true", Number(form["markup"], "Markup")), ct);
                return Results.Redirect($"/documents/{id}?done=products&made={made.Count}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/documents/{id}/new-products?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Field: with = claude | server.
        app.MapPost("/documents/{id:guid}/read", async (Guid id, IFormCollection form, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                await documents.ReadAgainAsync(id, form["with"] == "claude", ct);
                return "done=read";
            })).RequireAuthorization();

        app.MapPost("/documents/item-codes/{id:guid}/forget", async (IFormCollection form, Guid id, DocumentCaptureService documents, CancellationToken ct) =>
        {
            var back = AccessRules.LocalPath(form["back"].ToString()) ?? "/documents";
            try
            {
                await documents.ForgetItemCodeAsync(id, ct);
                return Results.Redirect(back + "#product-codes");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/documents/{id:guid}/dismiss", async (IFormCollection _, Guid id, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                await documents.DismissAsync(id, ct);
                return "done=dismissed";
            })).RequireAuthorization();

        app.MapPost("/documents/{id:guid}/restore", async (IFormCollection _, Guid id, DocumentCaptureService documents, CancellationToken ct) =>
            await Back($"/documents/{id}", async () =>
            {
                await documents.RestoreAsync(id, ct);
                return "done=restored";
            })).RequireAuthorization();

        // Fields: defaultAccountId, taxAccountId, shippingAccountId, account:{line number}, ClosingPassword.
        app.MapPost("/documents/{id:guid}/bill", async (Guid id, IFormCollection form, DocumentConversionService conversions, ClosedPeriodOverride closing, CancellationToken ct) =>
            await Make(id, form, closing, async () => $"/purchases/bills/{(await conversions.MakeBillAsync(id, Accounts(form), ct)).Id}")).RequireAuthorization();

        app.MapPost("/documents/{id:guid}/sales-order", async (Guid id, IFormCollection form, DocumentConversionService conversions, ClosedPeriodOverride closing, CancellationToken ct) =>
            await Make(id, form, closing, async () => $"/sales/orders/{(await conversions.MakeSalesOrderAsync(id, ct)).Id}")).RequireAuthorization();

        // Fields: date, ClosingPassword.
        app.MapPost("/documents/{id:guid}/receive", async (Guid id, IFormCollection form, DocumentConversionService conversions, ClosedPeriodOverride closing, CancellationToken ct) =>
            await Make(id, form, closing, async () => $"/purchases/orders/{(await conversions.ReceiveAsync(id, Date(form["date"]), ct)).Id}")).RequireAuthorization();

        app.MapPost("/documents/{id:guid}/purchase-order", async (Guid id, IFormCollection form, DocumentConversionService conversions, ClosedPeriodOverride closing, CancellationToken ct) =>
            await Make(id, form, closing, async () => $"/purchases/orders/{(await conversions.MakePurchaseOrderAsync(id, Accounts(form), ct)).Id}")).RequireAuthorization();

        // Fields: useClaude, model, apiKey, clearApiKey.
        app.MapPost("/settings/document-reading", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, DocumentCaptureService documents, CancellationToken ct) =>
            await Back("/settings/document-reading", async () =>
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<OpenBook.Domain.Documents.DocumentReadingSettings>(versions, form, ct);
                await documents.SaveSettingsAsync(new DocumentReadingSettingsCommand(
                    form["useClaude"] == "true", Text(form["model"]), form["apiKey"], form["clearApiKey"] == "true"), ct);
                return "done=saved";
            })).RequireAuthorization();

        // Fields: enabled, signIn, host, port, username, password, clearPassword, folder, senders, useClaude.
        app.MapPost("/settings/bills-mailbox", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, BillsMailboxService mailbox, CancellationToken ct) =>
            await Back("/settings/bills-mailbox", async () =>
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<OpenBook.Domain.Documents.BillsMailbox>(versions, form, ct);
                await mailbox.SaveAsync(new BillsMailboxCommand(form["enabled"] == "true",
                    Enum.TryParse<OpenBook.Domain.Companies.SmtpSignIn>(form["signIn"], out var signIn) ? signIn : OpenBook.Domain.Companies.SmtpSignIn.Password,
                    form["host"], int.TryParse(form["port"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) ? port : 993,
                    form["username"], form["password"], form["clearPassword"] == "true", form["folder"], form["senders"], form["useClaude"] == "true"), ct);
                return "done=saved";
            })).RequireAuthorization();

        app.MapPost("/settings/bills-mailbox/check", async (IFormCollection _, BillsMailboxService mailbox, CancellationToken ct) =>
            await Back("/settings/bills-mailbox", async () =>
            {
                var check = await mailbox.CheckAsync(ct);
                return check.Started ? "done=started" : $"done=checked&documents={check.Documents}&messages={check.Messages}&refused={check.NotAllowed}";
            })).RequireAuthorization();

        return app;
    }

    /// <summary>Files one upload may carry; each is read in turn.</summary>
    public const int MaxFiles = 10;

    /// <summary>Room for <see cref="MaxFiles"/> files of the largest size an attachment may be.</summary>
    public const long MaxUploadBytes = MaxFiles * (Domain.Attachments.Attachment.MaxBytes + (64 * 1024));

    /// <summary>
    /// Uploads each file as a document of this kind: one file opens its page; several go back to <paramref name="page"/>,
    /// saying what was read and what was refused.
    /// </summary>
    private static async Task<IResult> UploadAsync(IFormCollection form, DocumentCaptureService documents, DocumentKind kind, string page, CancellationToken ct)
    {
        var files = form.Files.GetFiles("file").Where(f => f.Length > 0).ToList();
        if (files.Count == 0)
            return Results.Redirect($"{page}?error={Uri.EscapeDataString("Choose a file.")}");
        if (files.Count > MaxFiles)
            return Results.Redirect($"{page}?error={Uri.EscapeDataString($"Upload at most {MaxFiles} files at once.")}");
        if (kind == DocumentKind.CustomerCheck)
            return await UploadChecksAsync(files, form["claude"] == "true", documents, page, ct);
        var order = Id(form["purchaseOrderId"]);
        var made = new List<Guid>();
        var refused = new List<string>();
        foreach (var file in files)
        {
            try
            {
                await using var stream = file.OpenReadStream();
                made.Add((await documents.UploadAsync(kind, file.FileName, stream, form["claude"] == "true", order, ct: ct)).Id);
            }
            catch (DomainException ex)
            {
                refused.Add($"{file.FileName}: {ex.Message}");
            }
        }

        if (made.Count == 1 && refused.Count == 0)
            return Results.Redirect(await documents.GetAsync(made[0], ct) is { } one && DocumentCaptureService.NeedsColumns(one) ? $"/documents/{one.Id}/columns" : $"/documents/{made[0]}");
        var query = $"uploaded={made.Count}";
        if (refused.Count > 0)
            query += $"&error={Uri.EscapeDataString(string.Join(" ", refused))}";
        return Results.Redirect($"{page}?{query}");
    }

    /// <summary>
    /// A stack of checks (L21 K4): every file, page and check on a page its own check. One check alone opens its page;
    /// more go to the upload's review list from Scan checks, or back to the inbox, with what was left out or refused.
    /// </summary>
    private static async Task<IResult> UploadChecksAsync(List<IFormFile> files, bool claude, DocumentCaptureService documents, string page, CancellationToken ct)
    {
        var streams = files.Select(f => (f.FileName, f.OpenReadStream())).ToList();
        CheckStackUpload upload;
        try
        {
            upload = await documents.UploadChecksAsync([.. streams.Select(s => (s.FileName, (Stream)s.Item2))], claude, ct);
        }
        finally
        {
            foreach (var (_, stream) in streams)
                await stream.DisposeAsync();
        }

        if (upload.Checks.Count == 1 && upload.SetAside.Count == 0 && upload.Notes.Count == 0 && upload.Refused.Count == 0 && upload.Copies.Count == 0)
            return Results.Redirect($"/documents/{upload.Checks[0].Id}");
        var query = $"uploaded={upload.Checks.Count}";
        if (upload.Notes.Count > 0)
            query += $"&notice={Uri.EscapeDataString(string.Join(" ", upload.Notes))}";
        if (upload.Refused.Count > 0)
            query += $"&error={Uri.EscapeDataString(string.Join(" ", upload.Refused))}";
        // Files and checks refused as copies (L21 K6): the page links each to the first.
        foreach (var first in upload.Copies.Select(c => c.First.Id).Distinct())
            query += $"&copy={first}";
        var made = upload.Checks.Count + upload.SetAside.Count;
        return Results.Redirect(made > 0 && page == "/sales/payments/scan" ? $"/sales/payments/scan/{upload.StackId}?{query}" : $"{page}?{query}");
    }

    private static async Task<IResult> Back(string page, Func<Task<string>> change)
    {
        try
        {
            return Results.Redirect($"{page}?{await change()}");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    private static async Task<IResult> Make(Guid id, IFormCollection form, ClosedPeriodOverride closing, Func<Task<string>> make)
    {
        closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
        try
        {
            return Results.Redirect(await make());
        }
        catch (DomainException ex)
        {
            var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
            return Results.Redirect($"/documents/{id}?error={Uri.EscapeDataString(ex.Message)}{password}#make");
        }
    }

    private static DocumentAccounts Accounts(IFormCollection form) => new(
        Id(form["defaultAccountId"]),
        form.Keys.Where(k => k.StartsWith("account:", StringComparison.Ordinal))
            .Select(k => (Line: int.TryParse(k["account:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0, Account: Id(form[k])))
            .Where(x => x.Line > 0 && x.Account is not null)
            .ToDictionary(x => x.Line, x => x.Account!.Value),
        Id(form["taxAccountId"]),
        Id(form["shippingAccountId"]));

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static decimal? Amount(string? value, string name) =>
        Text(value) is not { } text ? null
        : StatementValues.TryParseAmount(text, out var amount) ? amount
        : throw new DomainException("document.amount_invalid", $"{name} isn't an amount: \"{text}\".");

    private static decimal? Number(string? value, string name) =>
        Text(value) is not { } text ? null
        : decimal.TryParse(text.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number
        : throw new DomainException("document.number_invalid", $"{name} isn't a number: \"{text}\".");
}
