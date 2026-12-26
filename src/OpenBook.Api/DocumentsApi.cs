using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenBook.Application.Documents;
using OpenBook.Domain.Documents;

namespace OpenBook.Api;

public sealed record DocumentReadingSettingsResponse(bool UseClaude, string Model, bool HasApiKey, bool IsReady)
{
    public static DocumentReadingSettingsResponse From(DocumentReadingSettings s) => new(s.UseClaude, s.Model, s.ProtectedApiKey is not null, s.IsReady);
}

public sealed record ReadDocumentRequest(bool UseClaude);

/// <summary>An item made from a document's line.</summary>
public sealed record MadeProductResponse(Guid Id, string Name);

/// <param name="Rows">The file's first rows after its headings.</param>
/// <param name="Remembered">The columns were chosen for an earlier file with the same headings.</param>
public sealed record VendorFileResponse(
    IReadOnlyList<string> Names, int? HeaderRow, IReadOnlyList<IReadOnlyList<string>> Rows, OpenBook.Domain.Documents.VendorFileColumns Columns, Guid? VendorId, bool Remembered)
{
    public static VendorFileResponse From(VendorFileView v) =>
        new(v.Table.Names, v.Table.HeaderRow, [.. v.Table.Body.Take(10).Select(r => r.Fields)], v.Columns, v.VendorId, v.Remembered);
}

public sealed record ReceiveDocumentRequest(DateOnly? Date = null);

/// <summary>The document inbox: upload (raw body), check, read again, dismiss; the Claude setting (admin).</summary>
public sealed record BillsMailboxResponse(
    bool Enabled, OpenBook.Domain.Companies.SmtpSignIn SignIn, string? Host, int Port, string? Username, bool HasPassword, string Folder, string? AllowedSenders, bool UseClaude,
    DateTimeOffset? LastCheckedAt, DateTimeOffset? LastReceivedAt, string? LastError)
{
    public static BillsMailboxResponse From(BillsMailbox m, BillsMailboxProgress p) => new(
        m.Enabled, m.SignIn, m.Host, m.Port, m.Username, m.ProtectedPassword is not null, m.Folder, m.AllowedSenders, m.UseClaude, p.LastCheckedAt, p.LastReceivedAt, p.LastError);
}

public static class DocumentsApi
{
    public static RouteGroupBuilder MapDocumentsApi(this RouteGroupBuilder api)
    {
        var documents = api.MapGroup("/documents");
        documents.MapGet("", async (DocumentCaptureService s, CancellationToken ct) => await s.ListAsync(ct));
        documents.MapGet("/{id:guid}", async (Guid id, DocumentCaptureService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } d ? Results.Ok(d) : Results.NotFound());
        // The file is the raw body: ?kind=VendorInvoice&fileName=invoice.pdf[&claude=false][&purchaseOrderId=…].
        documents.MapPost("", async (HttpRequest request, DocumentKind kind, string fileName, bool? claude, Guid? purchaseOrderId, DocumentCaptureService s, CancellationToken ct) =>
        {
            var document = await s.UploadAsync(kind, fileName, request.Body, claude, purchaseOrderId, ct: ct);
            return Results.Created($"/api/documents/{document.Id}", document);
        });
        // Earlier uploads of the same file, and bills that may already stand for it.
        documents.MapGet("/{id:guid}/duplicates", async (Guid id, DocumentCaptureService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } d ? Results.Ok(await s.DuplicatesAsync(d, ct)) : Results.NotFound());
        documents.MapPut("/{id:guid}", async (Guid id, DocumentReview r, DocumentCaptureService s, CancellationToken ct) => await s.ReviewAsync(id, r, ct));
        // A vendor's CSV or Excel file (L25 I3): its columns and first rows, with those remembered or worked out; then read by the ones chosen.
        documents.MapGet("/{id:guid}/columns", async (Guid id, DocumentCaptureService s, CancellationToken ct, int? headerRow = null, bool hasHeader = true) =>
            VendorFileResponse.From(await s.ColumnsAsync(id, headerRow, hasHeader, ct)));
        documents.MapPost("/{id:guid}/columns", async (Guid id, ReadColumnsCommand r, DocumentCaptureService s, CancellationToken ct) => await s.ReadColumnsAsync(id, r, ct));
        // Products to make from lines no product matches (L25 I3), and making them.
        documents.MapGet("/{id:guid}/new-products", async (Guid id, DocumentProductService s, CancellationToken ct) => await s.ProposeAsync(id, ct));
        documents.MapPost("/{id:guid}/products", async (Guid id, MakeProductsCommand r, DocumentProductService s, CancellationToken ct) =>
            (await s.MakeAsync(id, r, ct)).Select(i => new MadeProductResponse(i.Id, i.Name)).ToList());
        // A check's own fields (L21 K1), with the payer's account number when it's typed to correct the one read (only its last four digits and a keyed hash are kept).
        documents.MapPut("/{id:guid}/check", async (Guid id, CheckReviewCommand r, DocumentCaptureService s, CancellationToken ct) => await s.ReviewCheckAsync(id, r, ct));
        // Who sent a check and what it pays (L21 K2): suggestions only, among the customers the caller reaches.
        documents.MapGet("/{id:guid}/check/suggestion", async (Guid id, CheckMatchService s, CancellationToken ct) =>
            await s.SuggestAsync(id, ct) is { } suggestion ? Results.Ok(CheckSuggestionResponse.From(suggestion)) : Results.NotFound());
        // Confirms the check's customer; its account, when read, is remembered as theirs for the next check.
        documents.MapPut("/{id:guid}/check/payer", async (Guid id, ConfirmPayerRequest r, DocumentCaptureService s, CancellationToken ct) => await s.ConfirmPayerAsync(id, r.CustomerId, ct));
        // Records a check (L21 K3) as the payment, or in the nonprofit edition the gift, the caller sends, as POST
        // /api/sales/payments or /api/nonprofit/gifts would: the scan is attached to it and the check marked done.
        documents.MapPost("/{id:guid}/payment", async (Guid id, OpenBook.Application.Sales.ReceivePaymentCommand r, DocumentConversionService s, CancellationToken ct) =>
        {
            var payment = await s.RecordPaymentAsync(id, r, ct);
            return Results.Created($"/api/sales/payments/{payment.Id}", new { PaymentId = payment.Id });
        });
        documents.MapPost("/{id:guid}/gift", async (Guid id, OpenBook.Application.Nonprofit.RecordGiftCommand r, DocumentConversionService s, CancellationToken ct) =>
        {
            var gift = (await s.RecordGiftAsync(id, r, ct: ct))[0];
            return Results.Created($"/api/nonprofit/gifts/{gift.Id}", new { GiftId = gift.Id });
        });
        documents.MapPost("/{id:guid}/read", async (Guid id, ReadDocumentRequest r, DocumentCaptureService s, CancellationToken ct) => await s.ReadAgainAsync(id, r.UseClaude, ct));
        documents.MapPost("/{id:guid}/dismiss", async (Guid id, DocumentCaptureService s, CancellationToken ct) => await s.DismissAsync(id, ct));
        documents.MapPost("/{id:guid}/restore", async (Guid id, DocumentCaptureService s, CancellationToken ct) => await s.RestoreAsync(id, ct));
        documents.MapPost("/{id:guid}/bill", async (Guid id, DocumentAccounts r, DocumentConversionService s, CancellationToken ct) =>
        {
            var bill = await s.MakeBillAsync(id, r, ct);
            return Results.Created($"/api/purchases/bills/{bill.Id}", new { BillId = bill.Id });
        });
        documents.MapPost("/{id:guid}/sales-order", async (Guid id, DocumentConversionService s, CancellationToken ct) =>
        {
            var order = await s.MakeSalesOrderAsync(id, ct);
            return Results.Created($"/api/sales/orders/{order.Id}", new { SalesOrderId = order.Id });
        });
        documents.MapPost("/{id:guid}/receive", async (Guid id, ReceiveDocumentRequest r, DocumentConversionService s, CancellationToken ct) =>
            new { PurchaseOrderId = (await s.ReceiveAsync(id, r.Date, ct)).Id });
        documents.MapPost("/{id:guid}/purchase-order", async (Guid id, DocumentAccounts r, DocumentConversionService s, CancellationToken ct) =>
        {
            var order = await s.MakePurchaseOrderAsync(id, r, ct);
            return Results.Created($"/api/purchases/orders/{order.Id}", new { PurchaseOrderId = order.Id });
        });

        api.MapGet("/settings/document-reading", async (DocumentCaptureService s, CancellationToken ct) =>
            DocumentReadingSettingsResponse.From(await s.GetSettingsAsync(ct)));
        api.MapPut("/settings/document-reading", async (DocumentReadingSettingsCommand r, DocumentCaptureService s, CancellationToken ct) =>
            DocumentReadingSettingsResponse.From(await s.SaveSettingsAsync(r, ct)));

        api.MapGet("/settings/bills-mailbox", async (BillsMailboxService s, CancellationToken ct) =>
            BillsMailboxResponse.From(await s.GetAsync(ct), await s.ProgressAsync(ct)));
        api.MapPut("/settings/bills-mailbox", async (BillsMailboxCommand r, BillsMailboxService s, CancellationToken ct) =>
            BillsMailboxResponse.From(await s.SaveAsync(r, ct), await s.ProgressAsync(ct)));
        api.MapPost("/settings/bills-mailbox/check", async (BillsMailboxService s, CancellationToken ct) => await s.CheckAsync(ct));
        return api;
    }
}

public sealed record ConfirmPayerRequest(Guid CustomerId);

/// <summary>A suggested payer: the customer's id and name.</summary>
public sealed record SuggestedPayerResponse(Guid Id, string Name);

/// <summary>Part of the check's amount suggested for an invoice.</summary>
public sealed record SuggestedApplicationResponse(Guid InvoiceId, string Number, decimal Amount, decimal Discount);

/// <summary>
/// What OpenBook suggests for a scanned check (L21 K2). <c>payerRule</c>: none, sameAccount, name or address;
/// <c>invoiceRule</c>: none, exactAmount, memoNumber, addsUp or oldestFirst; <c>gift</c> in the nonprofit edition.
/// </summary>
public sealed record CheckSuggestionResponse(
    string PayerRule, IReadOnlyList<SuggestedPayerResponse> Payers, bool Tied, Guid? CustomerId, string? CustomerName, string? InvoiceRule,
    IReadOnlyList<SuggestedApplicationResponse> Applications, decimal Credit, bool Gift, Guid? PledgeId, int? PledgeNumber, DateOnly ReceivedOn)
{
    public static CheckSuggestionResponse From(CheckSuggestion s) => new(
        Camel(s.Payer.Rule.ToString()), [.. s.Payer.Customers.Select(c => new SuggestedPayerResponse(c.Id, c.Name))], s.Payer.Tied, s.CustomerId, s.CustomerName,
        s.Invoices is { } i ? Camel(i.Rule.ToString()) : null,
        s.Invoices is { } m ? [.. m.Applications.Select(a => new SuggestedApplicationResponse(a.InvoiceId, a.Number, a.Amount, a.Discount))] : [],
        s.Invoices?.Credit ?? 0m, s.Gift, s.Pledge?.Id, s.Pledge?.Number, s.ReceivedOn);

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
