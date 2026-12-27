using System.Text.Json;
using OpenBook.Application.Attachments;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Documents;

/// <summary>Earlier uploads of the same file, and bills that may already stand for a vendor's invoice.</summary>
/// <param name="NumberedBill">The vendor's bill with the document's number, already entered.</param>
/// <param name="SimilarBills">The vendor's bills for the same total within two weeks of the document's date.</param>
/// <param name="SameCheck">For a scanned check: the same check (number, account and amount) scanned before, waiting or recorded (L21 K6).</param>
public sealed record DocumentDuplicates(
    IReadOnlyList<CapturedDocument> SameFile, IReadOnlyList<Domain.Purchases.ReceiptCapture> SameFileReceipts, Domain.Purchases.Bill? NumberedBill,
    IReadOnlyList<Domain.Purchases.Bill> SimilarBills, IReadOnlyList<CapturedDocument>? SameCheck = null)
{
    public IReadOnlyList<CapturedDocument> SameCheck { get; } = SameCheck ?? [];

    public bool Any => SameFile.Count > 0 || SameFileReceipts.Count > 0 || NumberedBill is not null || SimilarBills.Count > 0 || this.SameCheck.Count > 0;
}

public interface IDocumentStore
{
    /// <summary>Tracked.</summary>
    Task<CapturedDocument?> GetDocumentAsync(Guid id, CancellationToken ct);

    /// <summary>The scanned check a record was made from (L21 K3: a payment or a gift), if it was; read only.</summary>
    Task<CapturedDocument?> GetCheckForAsync(string resultType, Guid resultId, CancellationToken ct);

    /// <summary>The scanned checks these records were made from (L21 K5: a deposit's payments and gifts); read only.</summary>
    Task<IReadOnlyList<CapturedDocument>> ListChecksForAsync(IReadOnlyCollection<Guid> resultIds, CancellationToken ct);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<CapturedDocument>> ListDocumentsAsync(CancellationToken ct);

    Task<int> CountNewDocumentsAsync(CancellationToken ct);

    /// <summary>Documents whose file has this SHA-256, oldest first.</summary>
    Task<IReadOnlyList<CapturedDocument>> ListDocumentsByFileHashAsync(string hash, CancellationToken ct);

    /// <summary>The checks of one upload (L21 K4), in its order; read only.</summary>
    Task<IReadOnlyList<CapturedDocument>> ListStackAsync(Guid stackId, CancellationToken ct);

    /// <summary>The scanned checks drawn on one payer account (by its keyed hash, L21 K6), oldest first; read only.</summary>
    Task<IReadOnlyList<CapturedDocument>> ListChecksByAccountAsync(string accountHash, CancellationToken ct);

    /// <summary>Tracked; null until the settings are first saved.</summary>
    Task<DocumentReadingSettings?> GetReadingSettingsAsync(CancellationToken ct);

    /// <summary>Tracked; null until first saved.</summary>
    Task<BillsMailbox?> GetBillsMailboxAsync(CancellationToken ct);

    /// <summary>Tracked; null until first checked.</summary>
    Task<BillsMailboxProgress?> GetBillsMailboxProgressAsync(CancellationToken ct);

    void Add(BillsMailbox mailbox);
    void Add(BillsMailboxProgress progress);

    /// <summary>Tracked; the codes learned for one vendor or customer.</summary>
    Task<IReadOnlyList<DocumentItemCode>> ListItemCodesAsync(Guid partyId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<DocumentItemCode?> GetItemCodeAsync(Guid id, CancellationToken ct);

    void Remove(DocumentItemCode code);

    /// <summary>Tracked; how every vendor's files are laid out (L25 I3).</summary>
    Task<IReadOnlyList<VendorFileLayout>> ListFileLayoutsAsync(CancellationToken ct);

    void Add(VendorFileLayout layout);

    void Add(CapturedDocument document);
    void Add(DocumentItemCode code);
    void Add(DocumentReadingSettings settings);
    void Add(AuditRecord record);
    Task SaveChangesAsync(CancellationToken ct);

    /// <summary>The protected key for a keyed hash, or null until it's made.</summary>
    Task<string?> GetHashKeyAsync(string purpose, CancellationToken ct);

    /// <summary>Saves a new hash key with its audit record (nothing else may be waiting to save); false when another save made one first.</summary>
    Task<bool> TryAddHashKeyAsync(HashKey key, AuditRecord audit, CancellationToken ct);

    /// <summary>Tracked; the customers a payer's account was confirmed for (L21 K2), as far as the customer filter reaches.</summary>
    Task<IReadOnlyList<CheckPayerLink>> ListPayerLinksAsync(string accountHash, CancellationToken ct);

    void Add(CheckPayerLink link);
}

/// <summary>Reads a document with Claude (Anthropic's API). Implemented in Infrastructure.</summary>
public interface IClaudeDocumentReader
{
    /// <summary>Whether Claude takes this kind of file (PDFs, common image types, text).</summary>
    bool CanRead(string fileName);

    /// <exception cref="DocumentReadException">Claude couldn't be reached, refused, or gave nothing usable.</exception>
    Task<DocumentFields> ReadAsync(string apiKey, string model, DocumentKind kind, string fileName, byte[] content, CancellationToken ct);

    /// <summary>
    /// Reads one scanned page of checks from customers (L21 K1, K4): whether it's a front, a back, blank or something else,
    /// and for each check on it the payer, number, date, amount in figures and words, memo, bank, MICR line and position.
    /// </summary>
    /// <exception cref="DocumentReadException">Claude couldn't be reached, refused, or gave nothing usable.</exception>
    Task<CheckPageReading> ReadCheckPageAsync(string apiKey, string model, string fileName, byte[] content, CancellationToken ct);
}

/// <summary>The pages of a scanned file of checks (L21 K4), on this server. Implemented in Infrastructure.</summary>
public interface ICheckPages
{
    /// <summary>
    /// Each page of the file on its own: a PDF of several pages as one-page PDFs, in order; any other file (or a PDF of one
    /// page, or one that can't be taken apart) as it is.
    /// </summary>
    /// <exception cref="Domain.Common.DomainException">The PDF has more than <paramref name="maxPages"/> pages.</exception>
    IReadOnlyList<byte[]> Split(string fileName, byte[] content, int maxPages);

    /// <summary>The picture a scanned one-page PDF is made of (its biggest image, as a JPEG or PNG), to draw a check's crop on; null when it has none that can be shown.</summary>
    (byte[] Content, string ContentType)? Picture(byte[] pdf);
}

public sealed class DocumentReadException(string message) : Exception(message);

/// <summary>A check's fields as checked by a person, with a payer account number typed in place of the one read.</summary>
/// <param name="AccountNumber">The payer's full account number, typed to replace the one read; null keeps it. Only its last four digits and a keyed hash are stored.</param>
public sealed record CheckReviewCommand(CheckReview Review, string? AccountNumber = null)
{
    // A record would print the account number into a log or an exception.
    public override string ToString() => $"Check review {Review.Number}";
}

/// <param name="ApiKey">A new key; null or blank keeps the saved one.</param>
public sealed record DocumentReadingSettingsCommand(bool UseClaude, string? Model = null, string? ApiKey = null, bool ClearApiKey = false);

/// <summary>What one upload of checks made (L21 K4).</summary>
/// <param name="Checks">The checks to record, in the upload's order.</param>
/// <param name="SetAside">Pages read as a check's back with no front before it: kept, dismissed.</param>
/// <param name="Notes">What else people should know: blank pages left out, backs set aside.</param>
/// <param name="Refused">Files refused, each "name: why".</param>
/// <param name="Copies">Files and checks refused as copies of one scanned before (L21 K6), each with the first: a file uploaded before isn't kept; a check already scanned is kept but set aside (dismissed).</param>
public sealed record CheckStackUpload(
    Guid StackId, IReadOnlyList<CapturedDocument> Checks, IReadOnlyList<CapturedDocument> SetAside, IReadOnlyList<string> Notes, IReadOnlyList<string> Refused,
    IReadOnlyList<CheckCopy>? Copies = null)
{
    public IReadOnlyList<CheckCopy> Copies { get; } = Copies ?? [];
}

/// <summary>A file or check of an upload refused as a copy (L21 K6).</summary>
/// <param name="Where">The file, or the file and page.</param>
/// <param name="SetAside">The check kept and set aside, when it's a check rather than a whole file.</param>
/// <param name="First">The first copy, to link to.</param>
public sealed record CheckCopy(string Where, CapturedDocument? SetAside, CapturedDocument First);

/// <summary>
/// The document inbox: upload a vendor invoice, customer purchase order, packing slip or quote (PDF, scan or photo), have it
/// read (on the server, or by Claude when an admin has switched that on), matched to the sender, our purchase order and
/// items, checked by a person, and then turned into a record or dismissed.
/// </summary>
/// <summary>What a text extractor leaves in the text for the reader to notice.</summary>
public static class DocumentTextNotes
{
    public const string PagesLeftOut = "[OpenBook read only the first pages:";

    /// <summary>In place of the text of a PDF that unpacks to too much: nothing was read from it.</summary>
    public const string TooLarge = "[OpenBook didn't read this PDF: it unpacks to far more than a bill or receipt holds. Open it only if you know who sent it, and type it in from there, or print the pages you need to a new PDF and upload that.]";
}

/// <summary>A vendor's or customer's product code learned from their documents.</summary>
public sealed record LearnedItemCode(Guid Id, string Code, Guid ItemId, string ItemName);

/// <summary>A vendor's file with the columns to start from, for the columns page (L25 I3).</summary>
/// <param name="VendorId">Whose file it is, as far as that's known.</param>
/// <param name="Remembered">The columns were chosen for an earlier file with the same headings, not worked out from them.</param>
public sealed record VendorFileView(CapturedDocument Document, VendorFileTable Table, VendorFileColumns Columns, Guid? VendorId, bool Remembered);

/// <param name="VendorId">Whose file it is; the columns are remembered for them.</param>
/// <param name="HeaderRow">The row the headings are on, counted from 0; null finds it.</param>
/// <param name="HasHeader">False when the first row is a product already; nothing is remembered then.</param>
public sealed record ReadColumnsCommand(VendorFileColumns Columns, Guid? VendorId = null, int? HeaderRow = null, bool HasHeader = true);

public sealed class DocumentCaptureService(
    IDocumentStore store,
    IPurchasesStore purchases,
    ISalesStore sales,
    ICompanyStore companies,
    AttachmentService attachments,
    IReceiptTextExtractor extractor,
    IClaudeDocumentReader claude,
    ICheckPages checkPages,
    ICheckTextReader checkText,
    CheckCopies copies,
    ISecretProtector secrets,
    IClock clock,
    ICurrentUser user)
{
    public const string EntityType = "captured_document";
    public const string SettingsEntity = "document_reading_settings";

    /// <summary>Audit entity type for a hash key made (<see cref="HashKey"/>): who and when, never the key.</summary>
    public const string HashKeyEntity = "hash_key";

    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".tif", ".tiff", ".bmp" };

    public Task<CapturedDocument?> GetAsync(Guid id, CancellationToken ct = default) => store.GetDocumentAsync(id, ct);

    public Task<IReadOnlyList<CapturedDocument>> ListAsync(CancellationToken ct = default) => store.ListDocumentsAsync(ct);

    /// <summary>The checks of one upload (L21 K4), in its order.</summary>
    public Task<IReadOnlyList<CapturedDocument>> ListStackAsync(Guid stackId, CancellationToken ct = default) => store.ListStackAsync(stackId, ct);

    /// <summary>The scanned check a payment or gift was recorded from (L21 K3), if it was.</summary>
    public Task<CapturedDocument?> CheckForAsync(string resultType, Guid resultId, CancellationToken ct = default) => store.GetCheckForAsync(resultType, resultId, ct);

    /// <summary>
    /// Which of these waiting or deposited items came from a scanned check (L21 K5), with the check: payments and gifts
    /// recorded from one. A split gift's other parts aren't linked to the check, so a gift with the same donor, date and
    /// reference as one that is counts as the same check.
    /// </summary>
    public async Task<IReadOnlyDictionary<(DepositedKind Kind, Guid Id), CapturedDocument>> ChecksInAsync(IReadOnlyCollection<UndepositedItem> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var found = new Dictionary<(DepositedKind, Guid), CapturedDocument>();
        var records = items.Where(i => i.Kind is DepositedKind.Payment or DepositedKind.Gift).ToList();
        if (records.Count == 0)
            return found;
        var checks = await store.ListChecksForAsync([.. records.Select(i => i.Id)], ct);
        foreach (var item in records)
            if (checks.FirstOrDefault(c => c.ResultId == item.Id && c.ResultType == ResultTypeOf(item.Kind)) is { } check)
                found[(item.Kind, item.Id)] = check;
        foreach (var part in records.Where(i => i.Kind == DepositedKind.Gift && !found.ContainsKey((i.Kind, i.Id)) && i.Reference is not null))
            if (records.FirstOrDefault(i => i.Kind == DepositedKind.Gift && found.ContainsKey((i.Kind, i.Id))
                && i.CustomerId == part.CustomerId && i.Date == part.Date && i.Reference == part.Reference) is { } first)
                found[(part.Kind, part.Id)] = found[(first.Kind, first.Id)];
        return found;
    }

    /// <summary>What a recorded check's <see cref="CapturedDocument.ResultType"/> says for a deposited kind.</summary>
    public static string? ResultTypeOf(DepositedKind kind) => kind switch
    {
        DepositedKind.Payment => PaymentService.EntityType,
        DepositedKind.Gift => Nonprofit.GiftService.DonationEntity,
        _ => null,
    };

    public Task<int> NewCountAsync(CancellationToken ct = default) => store.CountNewDocumentsAsync(ct);

    public bool CanReadImages => extractor.CanReadImages;

    /// <summary>Whether scans and photos of checks can be read on this server (L21 K6: Tesseract is set up).</summary>
    public bool CanReadChecksHere => checkText.CanReadPictures;

    /// <summary>Whether the MICR line is read on this server (trained data for E-13B is configured); otherwise the routing and account numbers stay blank.</summary>
    public bool ReadsMicrHere => checkText.ReadsMicr;

    public async Task<DocumentReadingSettings> GetSettingsAsync(CancellationToken ct = default) =>
        await store.GetReadingSettingsAsync(ct) ?? DocumentReadingSettings.Create();

    public async Task<DocumentReadingSettings> SaveSettingsAsync(DocumentReadingSettingsCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var company = await companies.GetRequiredCompanyAsync(ct);
        var settings = await store.GetReadingSettingsAsync(ct);
        if (settings is null)
        {
            settings = DocumentReadingSettings.Create();
            store.Add(settings);
        }

        var before = SettingsSnapshot(settings);
        var key = command.ClearApiKey ? "" : string.IsNullOrWhiteSpace(command.ApiKey) ? null : secrets.Protect(command.ApiKey.Trim());
        settings.Update(command.UseClaude, command.Model, key);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, company.Id, before, SettingsSnapshot(settings)));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>
    /// Saves the file on a new document, then reads and matches it. A file that can't be read is still kept, with the
    /// reason in <see cref="CapturedDocument.ReadNote"/>.
    /// </summary>
    /// <param name="useClaude">Null: Claude reads it when switched on. False keeps this file on the server.</param>
    /// <param name="purchaseOrderId">Our purchase order it belongs to, when it's uploaded from the order: used when reading doesn't find one.</param>
    /// <param name="receivedFrom">Who emailed it (bills by email).</param>
    public async Task<CapturedDocument> UploadAsync(
        DocumentKind kind, string fileName, Stream content, bool? useClaude = null, Guid? purchaseOrderId = null, string? receivedFrom = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (kind == DocumentKind.CustomerCheck)
        {
            // A file of checks may hold several (L21 K4): the first is the answer, and the others are in its upload.
            var upload = await UploadChecksAsync([(fileName, content)], useClaude, throwRefusals: true, ct);
            // A copy of a check scanned before is answered set aside (L21 K6), with the reason in its note.
            return upload.Checks.Count > 0 ? upload.Checks[0] : upload.SetAside.Count > 0 ? upload.SetAside[0]
                : upload.Copies.FirstOrDefault(c => c.SetAside is not null)?.SetAside ?? throw new DomainException("check.nothing_found", "No check was found in the file: its pages are blank.");
        }

        using var buffer = await BufferAsync(fileName, content, ct);

        var document = CapturedDocument.Create(kind, fileName, clock.UtcNow, user.Actor);
        document.SetFileHash(Sha256(buffer));
        document.SetReceivedFrom(receivedFrom);
        store.Add(document);
        store.Add(Audit(AuditAction.Created, document, null));
        await store.SaveChangesAsync(ct);
        buffer.Position = 0;
        await attachments.AddAsync(EntityType, document.Id, fileName, buffer, ct);

        // The reading is audited too, so the history (and webhooks) show what was read, not only the empty document.
        var unread = Snapshot(document);
        await ReadAsync(document, useClaude ?? true, ct, purchaseOrderId);
        store.Add(Audit(AuditAction.Updated, document, unread));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>The file read into memory (up to just past the largest attachment), its name, type and size checked before anything is saved.</summary>
    private async Task<MemoryStream> BufferAsync(string fileName, Stream content, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0 && buffer.Length <= Domain.Attachments.Attachment.MaxBytes)
            buffer.Write(chunk, 0, read);
        try
        {
            Domain.Attachments.Attachment.Create(EntityType, Guid.Empty, fileName, buffer.Length, clock.UtcNow, user.Actor);
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }

        return buffer;
    }

    private static string Sha256(MemoryStream buffer) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));

    /// <summary>Pages one file of checks may have (a scanner's feeder); a longer PDF is refused, to be split.</summary>
    public const int MaxStackPages = 30;

    /// <summary>Pages read with Claude at once.</summary>
    private const int ReadingsAtOnce = 4;

    /// <summary>One page of an upload of checks, on its own.</summary>
    /// <param name="Page">Its page number when the file has several.</param>
    private sealed record StackPage(string FileName, string Name, string Hash, int? Page, byte[] Content)
    {
        public string Where => Page is { } n ? $"{FileName}, page {n}" : FileName;
    }

    /// <summary>
    /// Uploads a stack of checks (L21 K4): every file in the order given, every page of a PDF on its own (a scanner's
    /// feeder), and every check on a page (a flatbed scan) as its own document, each read and matched like one check.
    /// A page read as a check's back is attached to the checks of the page before it, or set aside (dismissed) when there's
    /// none; a blank page is left out. Each document keeps the whole uploaded file's hash and its place in it, so the same
    /// file uploaded again shows each check as a duplicate of the same check before.
    /// </summary>
    /// <param name="useClaude">Null: Claude reads them when switched on. False keeps them on the server (and nothing is read).</param>
    public Task<CheckStackUpload> UploadChecksAsync(IReadOnlyList<(string FileName, Stream Content)> files, bool? useClaude = null, CancellationToken ct = default) =>
        UploadChecksAsync(files, useClaude, throwRefusals: false, ct);

    /// <summary>
    /// A check photographed on a phone (L21 K7): the front uploaded and read as an upload of checks is, and the back, when
    /// there is one, attached to what the front made without being read, since the phone says which side is which. Refused
    /// as an upload of checks is (the same file as before, nothing found on it), and when front and back are one photo.
    /// A front read as a back is set aside as K4 sets one aside, with the back photo kept beside it.
    /// </summary>
    public async Task<CheckStackUpload> UploadCheckPhotosAsync(string frontName, byte[] front, string? backName, byte[]? back, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(front);
        StackPage? backPage = null;
        if (back is { Length: > 0 })
        {
            var name = string.IsNullOrWhiteSpace(backName) ? "check-back.jpg" : backName;
            using var buffer = await BufferAsync(name, new MemoryStream(back), ct);
            var hash = Sha256(buffer);
            if (hash == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(front)))
                throw new DomainException("check.same_photo", "The front and the back are the same photo. Take the back again, or leave it out.");
            backPage = new StackPage(name, name, hash, null, buffer.ToArray());
        }

        var upload = await UploadChecksAsync([(frontName, new MemoryStream(front))], null, throwRefusals: true, ct);
        var made = upload.Checks.Concat(upload.SetAside).Concat(upload.Copies.Select(c => c.SetAside).OfType<CapturedDocument>()).ToList();
        if (made.Count == 0)
            throw new DomainException("check.nothing_found", "No check was found in the photo: it's blank.");
        if (backPage is not null)
        {
            foreach (var check in made.Where(c => !c.HasBack))
                await AddBackAsync(check, backPage, ct);
        }

        return upload;
    }

    private async Task<CheckStackUpload> UploadChecksAsync(IReadOnlyList<(string FileName, Stream Content)> files, bool? useClaude, bool throwRefusals, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var stackId = Guid.CreateVersion7();
        var refused = new List<string>();
        var notes = new List<string>();
        var copied = new List<CheckCopy>();
        var hashes = new HashSet<string>(StringComparer.Ordinal);

        // Each file checked, hashed and taken apart into its pages.
        var pages = new List<StackPage>();
        foreach (var (fileName, content) in files)
        {
            try
            {
                using var buffer = await BufferAsync(fileName, content, ct);
                var hash = Sha256(buffer);
                if (!hashes.Add(hash))
                {
                    if (throwRefusals)
                        throw new DomainException("check.duplicate_file", "The same file is in the upload twice.");
                    refused.Add($"{fileName}: the same file is in this upload already, so it was left out.");
                    continue;
                }

                // The same file scanned before is refused (L21 K6), unless every check made from it was dismissed.
                if ((await store.ListDocumentsByFileHashAsync(hash, ct)).FirstOrDefault(d => d.Kind == DocumentKind.CustomerCheck && d.Status != CapturedDocumentStatus.Dismissed) is { } first)
                {
                    var why = $"This file was uploaded before, on {first.CreatedAt.InCompanyTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)}, so it wasn't uploaded again.";
                    if (throwRefusals)
                        throw new DomainException("check.duplicate_file", $"{why} The first check from it is document {first.Id}.");
                    refused.Add($"{fileName}: {why}");
                    copied.Add(new CheckCopy(fileName, null, first));
                    continue;
                }

                var split = checkPages.Split(fileName, buffer.ToArray(), MaxStackPages);
                for (var i = 0; i < split.Count; i++)
                    pages.Add(split.Count == 1 ? new StackPage(fileName, fileName, hash, null, split[i]) : new StackPage(fileName, PageName(fileName, i + 1), hash, i + 1, split[i]));
            }
            catch (DomainException ex) when (!throwRefusals)
            {
                refused.Add($"{fileName}: {ex.Message}");
            }
        }

        // Every page read on its own, a few at once; nothing is saved meanwhile.
        var readings = await ReadPagesAsync(pages, useClaude ?? true, ct);

        var checks = new List<CapturedDocument>();
        var setAside = new List<CapturedDocument>();
        var index = 0;
        var blank = new List<string>();
        // The checks of the last page that wasn't blank, which a back that follows belongs to.
        List<CapturedDocument> before = [];
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var (reading, method, note) = readings[i];
            switch (reading?.Side)
            {
                case null:
                    // Not read: a check to type, a page at a time.
                    before = [await MakeCheckAsync(stackId, ++index, page, null, null, CheckReading.Empty, null, note, ct)];
                    checks.AddRange(before);
                    break;
                case CheckSide.Blank:
                    blank.Add(page.Where);
                    break;
                case CheckSide.Back when before.Count > 0:
                    foreach (var front in before)
                        await AddBackAsync(front, page, ct);
                    before = [];
                    break;
                case CheckSide.Back:
                    var back = await MakeCheckAsync(stackId, ++index, page, null, null, CheckReading.Empty, method,
                        "This page was read as the back of a check, with no front before it in the upload, so it was set aside rather than recorded. If it is a check's front, put it back and fill it in.", ct);
                    var unread = Snapshot(back);
                    back.SetAsideAsBack(clock.UtcNow);
                    store.Add(Audit(AuditAction.Updated, back, unread));
                    await store.SaveChangesAsync(ct);
                    setAside.Add(back);
                    notes.Add($"{page.Where}: the back of a check with no front before it, set aside.");
                    before = [];
                    break;
                case CheckSide.Other:
                    checks.Add(await MakeCheckAsync(stackId, ++index, page, null, null, CheckReading.Empty, method,
                        "Claude found no check on this page. Fill in the fields if it is one, or dismiss it.", ct));
                    before = [];
                    break;
                default:
                    // Several checks on one page each show where they are on it; the page stays whole.
                    var found = reading!.Checks;
                    var several = found.Count > 1;
                    before = [];
                    for (var j = 0; j < found.Count; j++)
                    {
                        var check = found[j];
                        var made = await MakeCheckAsync(stackId, ++index, page, several ? j + 1 : null, several ? check.Crop : null, check.Reading, method, note, ct);
                        before.Add(made);
                        // The same check scanned before, here or in an earlier upload (L21 K6): kept, but set aside so it isn't recorded twice.
                        if (await copies.OfAsync(made, ct: ct) is [var first, ..])
                        {
                            await SetAsideAsCopyAsync(made, first, ct);
                            copied.Add(new CheckCopy(several ? $"{page.Where}, check {j + 1}" : page.Where, made, first));
                            notes.Add($"{(several ? $"{page.Where}, check {j + 1}" : page.Where)}: {CheckCopies.Why(first)} It was set aside.");
                        }
                        else
                        {
                            checks.Add(made);
                        }
                    }

                    break;
            }
        }

        if (blank.Count > 0)
            notes.Insert(0, blank.Count == 1 ? $"A blank page was left out ({blank[0]})." : $"{blank.Count} blank pages were left out ({string.Join("; ", blank)}).");
        return new CheckStackUpload(stackId, checks, setAside, notes, refused, copied);
    }

    /// <summary>A page of a file on its own: "checks.pdf" page 3 is "checks-page-3.pdf" (a long name cut to leave room).</summary>
    private static string PageName(string fileName, int page)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return $"{(stem.Length > 200 ? stem[..200] : stem)}-page-{page}{Path.GetExtension(fileName)}";
    }

    /// <summary>Each page as Claude reads it (null when it isn't read, with the reason), up to <see cref="ReadingsAtOnce"/> at a time.</summary>
    private async Task<(CheckPageReading? Reading, string? Method, string? Note)[]> ReadPagesAsync(IReadOnlyList<StackPage> pages, bool useClaude, CancellationToken ct)
    {
        var results = new (CheckPageReading?, string?, string?)[pages.Count];
        var settings = await GetSettingsAsync(ct);
        string? key = null, off = null;
        if (!settings.IsReady)
            off = "Reading checks with Claude isn't switched on.";
        else if (useClaude && (key = secrets.Unprotect(settings.ProtectedApiKey!)) is null)
            off = "The Anthropic API key can't be read on this server; enter it again in Settings.";

        // Claude when it's on and wanted; otherwise, or when it fails, on this computer (L21 K6).
        using var gate = new SemaphoreSlim(ReadingsAtOnce);
        await Task.WhenAll(pages.Select(async (page, i) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var (reading, method, note) = key is null ? (null, null, off) : await ReadPageAsync(key, settings.Model, page.Name, page.Content, ct);
                results[i] = reading is null ? await ReadHereAsync(page.Name, page.Content, note, ct) : (reading, method, note);
            }
            finally
            {
                gate.Release();
            }
        }));
        return results;
    }

    private async Task<(CheckPageReading?, string?, string?)> ReadPageAsync(string key, string model, string name, byte[] content, CancellationToken ct)
    {
        if (!claude.CanRead(name))
            return (null, null, "Claude doesn't read this kind of file (upload a PDF or a photo).");
        try
        {
            return (await claude.ReadCheckPageAsync(key, model, name, content, ct), DocumentReadMethods.Claude, null);
        }
        catch (DocumentReadException ex)
        {
            return (null, null, $"Claude couldn't read it ({ex.Message}).");
        }
    }

    /// <summary>
    /// A page of a check read on this computer (L21 K6): its printed parts through Tesseract (or a PDF's own text), the MICR
    /// line only when trained data for it is set up. One check a page (only Claude tells several apart). The amount is
    /// never taken from it (<see cref="CapturedDocument.AmountTypedAfter"/>).
    /// </summary>
    /// <param name="why">Why it wasn't read with Claude, if it was meant to be.</param>
    private async Task<(CheckPageReading?, string?, string?)> ReadHereAsync(string name, byte[] content, string? why, CancellationToken ct)
    {
        static string Join(params string?[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));
        var text = await checkText.ReadAsync(name, content, ct);
        var page = text is null ? null : CheckTextReading.Page(text.Printed, text.Micr);
        if (page is null)
            return (null, null, Join(why, checkText.CanReadPictures
                ? "Nothing could be read from it on this computer."
                : "No OCR program is set up to read scans and photos on this computer.", "Fill in the fields from the check."));
        var micr = page.Side != CheckSide.Front ? null
            : !checkText.ReadsMicr ? "The routing and account numbers aren't read on this computer (no trained data for the MICR font is set up): type them from the bottom of the check to have the payer's account remembered."
            : page.Checks[0].Reading.RoutingNumber is null ? "The numbers along the bottom of the check couldn't be read: type them from the check." : null;
        return (page, text!.Method, Join(why, micr));
    }

    /// <summary>One check of a stack: saved with its page attached and its place in the upload, then its reading stored and matched.</summary>
    private async Task<CapturedDocument> MakeCheckAsync(
        Guid stackId, int index, StackPage page, int? position, CheckCrop? crop, CheckReading reading, string? method, string? note, CancellationToken ct)
    {
        var document = CapturedDocument.Create(DocumentKind.CustomerCheck, page.Name, clock.UtcNow, user.Actor);
        document.SetFileHash(page.Hash);
        document.PlaceInStack(stackId, index, page.Page, position, crop);
        store.Add(document);
        store.Add(Audit(AuditAction.Created, document, null));
        await store.SaveChangesAsync(ct);
        await attachments.AddAsync(EntityType, document.Id, page.Name, new MemoryStream(page.Content), ct);

        // The reading is audited too, so the history (and webhooks) show what was read, not only the empty document.
        var unread = Snapshot(document);
        await StoreCheckReadingAsync(document, reading, method, note, ct);
        store.Add(Audit(AuditAction.Updated, document, unread));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>The page of a check's back, attached to the check after its front.</summary>
    private async Task AddBackAsync(CapturedDocument check, StackPage page, CancellationToken ct)
    {
        var before = Snapshot(check);
        await attachments.AddAsync(EntityType, check.Id, page.Name, new MemoryStream(page.Content), ct);
        check.AddBack();
        store.Add(Audit(AuditAction.Updated, check, before));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>A check that is a copy of one scanned before, set aside (dismissed) with a note saying which (L21 K6).</summary>
    private async Task SetAsideAsCopyAsync(CapturedDocument check, CapturedDocument first, CancellationToken ct)
    {
        var before = Snapshot(check);
        check.SetAsideAsCopy(clock.UtcNow, $"{CheckCopies.Why(first)} It was set aside when uploaded; put it back only if it's another check.");
        store.Add(Audit(AuditAction.Updated, check, before));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// What may make a document a duplicate: the same file uploaded before (to the inbox or as a receipt), and, for a
    /// vendor's invoice, a bill already entered with its number or for its total close to its date.
    /// </summary>
    public async Task<DocumentDuplicates> DuplicatesAsync(CapturedDocument document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        IReadOnlyList<CapturedDocument> files = [];
        IReadOnlyList<ReceiptCapture> receipts = [];
        if (document.FileHash is { } hash)
        {
            // The same part of the same file: a stack's other checks share its file but aren't copies of it (L21 K4).
            files = (await store.ListDocumentsByFileHashAsync(hash, ct)).Where(d => d.Id != document.Id && d.SamePartAs(document)).ToList();
            receipts = await purchases.ListReceiptsByFileHashAsync(hash, ct);
        }

        Bill? numbered = null;
        IReadOnlyList<Bill> similar = [];
        if (document.Kind == DocumentKind.VendorInvoice && document.VendorId is { } vendorId && document.Status == CapturedDocumentStatus.New)
        {
            var bills = (await purchases.ListBillsAsync(vendorId, ct)).Where(b => b.Status == Domain.Common.DocumentStatus.Posted).ToList();
            if (document.Number is { } number)
                numbered = bills.FirstOrDefault(b => string.Equals(b.Reference?.Trim(), number.Trim(), StringComparison.OrdinalIgnoreCase));
            if (document.Total is { } total && document.Date is { } date)
                similar = bills.Where(b => b.Id != numbered?.Id && b.Total == total && Math.Abs(b.Date.DayNumber - date.DayNumber) <= Purchases.BillService.DuplicateDays).ToList();
        }

        // The same check scanned before (number, account and amount, L21 K6), waiting or recorded.
        var sameCheck = document.Kind == DocumentKind.CustomerCheck ? await copies.OfAsync(document, ct: ct) : [];
        return new DocumentDuplicates(files, receipts, numbered, similar, sameCheck);
    }

    /// <summary>
    /// The next document waiting to be checked after this one, or null: for a check of a stack (L21 K4), the next of its
    /// upload still to record (going round to the start); otherwise, or when the stack is done, the oldest waiting.
    /// </summary>
    public async Task<CapturedDocument?> NextWaitingAsync(Guid after, CancellationToken ct = default)
    {
        var waiting = (await store.ListDocumentsAsync(ct)).Where(d => d.Status == CapturedDocumentStatus.New && d.Id != after).ToList();
        if (await store.GetDocumentAsync(after, ct) is { StackId: { } stack, StackIndex: var at }
            && waiting.Where(d => d.StackId == stack).OrderBy(d => d.StackIndex <= at ? 1 : 0).ThenBy(d => d.StackIndex).FirstOrDefault() is { } next)
            return next;
        return waiting.OrderBy(d => d.CreatedAt).FirstOrDefault();
    }

    /// <summary>Reads the file again (by Claude or on the server), replacing the fields and any corrections.</summary>
    public async Task<CapturedDocument> ReadAgainAsync(Guid id, bool useClaude, CancellationToken ct = default)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (document.Status != CapturedDocumentStatus.New)
            throw new DomainException("document.done", "This document has already been dealt with.");
        if (useClaude && !(await GetSettingsAsync(ct)).IsReady)
            throw new DomainException("document_reading.claude_off", "Reading with Claude isn't switched on.");
        // On this computer a page is read as one check (L21 K6): only Claude tells apart several on a page.
        if (!useClaude && document.Kind == DocumentKind.CustomerCheck && document.Crop is not null)
            throw new DomainException("check.page_has_several", "This check shares its page with other checks, which only Claude tells apart. Fill in its fields from the check.");
        var before = Snapshot(document);
        await ReadAsync(document, useClaude, ct, byColumns: !useClaude || !claude.CanRead(document.FileName));
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>Saves the fields as checked: the sender, our purchase order and the item on each line must exist and fit.</summary>
    public async Task<CapturedDocument> ReviewAsync(Guid id, DocumentReview review, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (review.VendorId is { } vendorId && await purchases.GetVendorAsync(vendorId, ct) is null)
            throw new EntityNotFoundException("vendor", vendorId);
        if (review.CustomerId is { } customerId && await sales.GetCustomerAsync(customerId, ct) is null)
            throw new EntityNotFoundException("customer", customerId);
        if (review.PurchaseOrderId is { } orderId)
        {
            var order = await purchases.GetPurchaseOrderAsync(orderId, ct) ?? throw new EntityNotFoundException("purchase_order", orderId);
            if (review.VendorId is { } v && order.VendorId != v)
                throw new DomainException("document.order_vendor", $"Purchase order {order.Number} is to another vendor.");
        }

        var items = (await sales.ListItemsAsync(ct)).Select(i => i.Id).ToHashSet();
        if (review.Lines.FirstOrDefault(l => l.ItemId is { } itemId && !items.Contains(itemId)) is { ItemId: { } missing })
            throw new EntityNotFoundException("item", missing);

        var before = Snapshot(document);
        document.Review(review);
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>
    /// Saves a check's fields as checked: the customer must exist, and an account number typed in place of the one read
    /// is kept only as its last four digits and keyed hash (it needs the routing number beside it).
    /// </summary>
    public async Task<CapturedDocument> ReviewCheckAsync(Guid id, CheckReviewCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var review = command.Review ?? throw new DomainException("check.review_missing", "Send the check's fields.");
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (document.Kind != DocumentKind.CustomerCheck)
            throw new DomainException("document.wrong_kind", "This document isn't a check.");
        if (review.CustomerId is { } customerId && await sales.GetCustomerAsync(customerId, ct) is null)
            throw new EntityNotFoundException("customer", customerId);
        (string Last4, string Hash)? account = null;
        if (!string.IsNullOrWhiteSpace(command.AccountNumber))
        {
            var digits = PayerAccounts.Account(command.AccountNumber)
                ?? throw new DomainException("check.account_invalid", $"An account number has {PayerAccounts.MinAccountDigits} to {PayerAccounts.MaxAccountDigits} digits.");
            var routing = PayerAccounts.Routing(review.RoutingNumber)
                ?? throw new DomainException("check.account_needs_routing", "Enter the routing number with the account number.");
            if (document.Status != CapturedDocumentStatus.New)
                throw new DomainException("document.done", "This document has already been dealt with.");
            account = (PayerAccounts.Last4(digits), await HashAccountAsync(routing, digits, ct));
        }

        var before = Snapshot(document);
        document.ReviewCheck(review, account);
        await LinkPayerAsync(document, ct);
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>
    /// A person confirms who sent a check (L21 K2: one of the suggested customers, or any they reach): it becomes the
    /// check's customer, and the payer's account, when it was read, is remembered as theirs for the next check.
    /// </summary>
    public async Task<CapturedDocument> ConfirmPayerAsync(Guid id, Guid customerId, CancellationToken ct = default)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (document.Kind != DocumentKind.CustomerCheck)
            throw new DomainException("document.wrong_kind", "This document isn't a check.");
        var customer = await sales.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException("customer", customerId);
        if (!customer.IsActive)
            throw new DomainException("customer.inactive", "This customer is inactive.");
        var before = Snapshot(document);
        document.ReviewCheck(new CheckReview(document.Party, customer.Id, document.Number, document.Date, document.Total, document.PayerAddress, document.AmountInWords,
            document.Memo, document.BankName, document.RoutingNumber));
        await LinkPayerAsync(document, ct);
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <summary>Audit entity type for a payer's account confirmed as a customer's (<see cref="CheckPayerLink"/>): the customer and the last four digits, never the hash.</summary>
    public const string PayerLinkEntity = "check_payer_link";

    /// <summary>
    /// Remembers the check's account as its customer's (<see cref="CheckPayerLink"/>), when the account was read and
    /// they aren't linked yet. Called from a person's save only, so a reading's own guess never teaches anything.
    /// </summary>
    private Task LinkPayerAsync(CapturedDocument document, CancellationToken ct) => LinkPayerAsync(store, document, clock, user, ct);

    /// <summary>The same, for recording a check as a payment or gift (L21 K3), whose customer confirms the payer.</summary>
    internal static async Task LinkPayerAsync(IDocumentStore store, CapturedDocument document, IClock clock, ICurrentUser user, CancellationToken ct)
    {
        if (document.PayerAccountHash is not { } hash || document.CustomerId is not { } customerId)
            return;
        if ((await store.ListPayerLinksAsync(hash, ct)).Any(l => l.CustomerId == customerId))
            return;
        var link = CheckPayerLink.Create(hash, document.PayerAccountLast4, customerId, document.Id, clock.UtcNow, user.Actor);
        store.Add(link);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, PayerLinkEntity, link.Id, null,
            JsonSerializer.Serialize(new { link.CustomerId, link.AccountLast4, link.DocumentId })));
    }

    /// <summary>
    /// The keyed hash of a payer's routing and account numbers (<see cref="PayerAccounts.Hash"/>), under this install's
    /// key for it: 32 random bytes made the first time, stored protected by Data Protection (<see cref="HashKey"/>).
    /// Saves the key when it's new, so nothing else may be waiting to save.
    /// </summary>
    private async Task<string> HashAccountAsync(string routing, string account, CancellationToken ct)
    {
        var stored = await store.GetHashKeyAsync(HashKey.CheckAccounts, ct);
        if (stored is null)
        {
            var company = await companies.GetRequiredCompanyAsync(ct);
            var made = HashKey.Create(HashKey.CheckAccounts, secrets.Protect(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))), clock.UtcNow);
            var audit = AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, HashKeyEntity, company.Id, null, JsonSerializer.Serialize(new { made.Purpose }));
            stored = await store.TryAddHashKeyAsync(made, audit, ct) ? made.ProtectedKey : await store.GetHashKeyAsync(HashKey.CheckAccounts, ct);
        }

        var key = stored is null ? null : secrets.Unprotect(stored);
        if (key is null)
            throw new DomainException("check.key_unreadable", "The key that recognises payers' accounts can't be read on this server, so the account wasn't kept. Restore this install's keys.");
        return PayerAccounts.Hash(Convert.FromBase64String(key), routing, account);
    }

    /// <summary>
    /// Remembers the item on each coded line as that party's code for it. Called when a document is made into a bill, order
    /// or receipt, from the lines it used, so a review's guesses and lines thrown away teach nothing.
    /// </summary>
    internal static async Task LearnCodesAsync(IDocumentStore store, Guid partyId, IEnumerable<CapturedDocumentLine> lines, CancellationToken ct)
    {
        var codes = (await store.ListItemCodesAsync(partyId, ct)).ToDictionary(c => c.Code, StringComparer.Ordinal);
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Sku) && l.ItemId is not null))
        {
            var code = DocumentItemCode.Normalize(line.Sku!);
            if (codes.TryGetValue(code, out var known))
                known.Point(line.ItemId!.Value);
            else
                store.Add(codes[code] = DocumentItemCode.Create(partyId, code, line.ItemId!.Value));
        }
    }

    /// <summary>The product codes learned for a vendor or customer, by code, with the item each points at.</summary>
    public async Task<IReadOnlyList<LearnedItemCode>> ItemCodesAsync(Guid partyId, CancellationToken ct = default)
    {
        var codes = await store.ListItemCodesAsync(partyId, ct);
        var items = await sales.GetItemsAsync([.. codes.Select(c => c.ItemId).Distinct()], ct);
        return [.. codes.OrderBy(c => c.Code, StringComparer.Ordinal)
            .Select(c => new LearnedItemCode(c.Id, c.Code, c.ItemId, items.GetValueOrDefault(c.ItemId)?.Name ?? "(item not found)"))];
    }

    /// <summary>Forgets a learned code, audited on the vendor or customer it belongs to.</summary>
    public async Task ForgetItemCodeAsync(Guid codeId, CancellationToken ct = default)
    {
        var code = await store.GetItemCodeAsync(codeId, ct) ?? throw new EntityNotFoundException("document_item_code", codeId);
        var party = await purchases.GetVendorAsync(code.PartyId, ct) is not null ? "vendor" : "customer";
        store.Remove(code);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, party, code.PartyId,
            JsonSerializer.Serialize(new { ProductCode = code.Code, code.ItemId }), JsonSerializer.Serialize(new { ProductCode = code.Code, ItemId = (Guid?)null })));
        await store.SaveChangesAsync(ct);
    }

    public async Task<CapturedDocument> DismissAsync(Guid id, CancellationToken ct = default)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var before = Snapshot(document);
        document.Dismiss(clock.UtcNow);
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    public async Task<CapturedDocument> RestoreAsync(Guid id, CancellationToken ct = default)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var before = Snapshot(document);
        document.Restore();
        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    /// <param name="byColumns">Read a vendor's CSV or Excel file by its columns; false when someone asked for Claude to read it.</param>
    /// <param name="orderHint">The purchase order to fall back on when reading finds none (the one it was uploaded from, or the one chosen before).</param>
    private async Task ReadAsync(CapturedDocument document, bool useClaude, CancellationToken ct, Guid? orderHint = null, bool byColumns = true)
    {
        if (document.Kind == DocumentKind.CustomerCheck)
        {
            await ReadCheckAsync(document, useClaude, ct);
            return;
        }

        orderHint ??= document.PurchaseOrderId;
        var files = await attachments.ListAsync(EntityType, document.Id, ct);
        var file = files.Count > 0 ? files[0] : null;
        var bytes = file is null ? [] : await attachments.GetContentAsync(file.Id, ct) ?? [];
        var company = await companies.GetRequiredCompanyAsync(ct);
        var vendors = (await purchases.ListVendorsAsync(ct)).Where(v => v.IsActive).ToList();
        var customers = (await sales.ListCustomersAsync(ct)).Where(c => c.IsActive).ToList();
        var fromVendor = DocumentKinds.IsFromVendor(document.Kind);
        var names = fromVendor ? vendors.Select(v => v.DisplayName) : customers.Select(c => c.DisplayName);

        if (byColumns && fromVendor && VendorFile.Is(document.FileName) && await ReadTableAsync(document, bytes, orderHint, ct) is { } table)
        {
            document.Read(null, table.Method, table.Note, table.Fields);
            await MatchAsync(document, table.Above, table.VendorId, orderHint, vendors, customers, ct);
            return;
        }

        string? text = null, method = null, note = null;
        var fields = DocumentFields.Empty;
        var settings = await GetSettingsAsync(ct);
        if (useClaude && settings.IsReady && claude.CanRead(document.FileName))
        {
            var key = secrets.Unprotect(settings.ProtectedApiKey!);
            if (key is null)
            {
                note = "The Anthropic API key can't be read on this server; enter it again in Settings. Read on the server instead.";
            }
            else
            {
                try
                {
                    fields = await claude.ReadAsync(key, settings.Model, document.Kind, document.FileName, bytes, ct);
                    method = DocumentReadMethods.Claude;
                }
                catch (DocumentReadException ex)
                {
                    note = $"Claude couldn't read it ({ex.Message}). Read on the server instead.";
                }
            }
        }

        if (method is null)
        {
            text = await extractor.ExtractAsync(document.FileName, bytes, ct);
            if (text == DocumentTextNotes.TooLarge)
            {
                (text, note) = (null, DocumentTextNotes.TooLarge.Trim('[', ']'));
            }
            else if (text is null)
            {
                var image = Images.Contains(Path.GetExtension(document.FileName));
                note ??= image && !extractor.CanReadImages
                    ? "This is a photo or scan and no OCR engine is set up on the server, so nothing was read. Fill in the fields, or have an admin switch on reading with Claude."
                    : "No text could be read from this file (a scanned PDF has none). Fill in the fields, or read it with Claude.";
            }
            else
            {
                method = Images.Contains(Path.GetExtension(document.FileName)) ? DocumentReadMethods.Ocr : DocumentReadMethods.Text;
                fields = DocumentParser.Parse(text, document.Kind, names, company.Name);
                if (text.Contains(DocumentTextNotes.PagesLeftOut, StringComparison.Ordinal))
                    note ??= "This file is long, so only its first pages were read. Check the lines and the total against it.";
                else if (fields.Total is null && DocumentKinds.HasPrices(document.Kind))
                    note ??= "No total was found, so the lines couldn't be checked against one.";
            }
        }

        document.Read(text, method, note, fields);
        await MatchAsync(document, text, null, orderHint, vendors, customers, ct);
    }

    /// <summary>Whether it's a vendor's CSV or Excel file waiting for someone to say, or check, what its columns are (L25 I3).</summary>
    public static bool NeedsColumns(CapturedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return HasColumns(document) && document.ReadBy != DocumentReadMethods.Columns;
    }

    /// <summary>Whether the document's columns can be chosen: a vendor's CSV or Excel file still to deal with.</summary>
    public static bool HasColumns(CapturedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Status == CapturedDocumentStatus.New && DocumentKinds.IsFromVendor(document.Kind) && VendorFile.Is(document.FileName);
    }

    /// <summary>A vendor's file with the columns to start from: those remembered for its headings, else worked out from them.</summary>
    /// <param name="headerRow">The row the headings are on, counted from 0; null finds it.</param>
    /// <param name="hasHeader">False when the first row is a product already.</param>
    public async Task<VendorFileView> ColumnsAsync(Guid id, int? headerRow = null, bool hasHeader = true, CancellationToken ct = default)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        EnsureColumns(document);
        var records = VendorFile.Records(await FileAsync(document, ct));
        if (headerRow is null && hasHeader && FindLayout(records, await store.ListFileLayoutsAsync(ct), document.VendorId) is { } known)
            return new VendorFileView(document, VendorFile.Look(records, known.Row), known.Layout.Columns, document.VendorId ?? known.Layout.VendorId, Remembered: true);
        var table = VendorFile.Look(records, headerRow, hasHeader);
        return new VendorFileView(document, table, VendorFile.Guess(table), document.VendorId, Remembered: false);
    }

    /// <summary>
    /// Reads a vendor's file by the columns a person chose, in place of the lines it had; the number, dates, totals and order
    /// stay as they were. With a vendor and headings the choice is remembered for their next file with the same headings.
    /// </summary>
    public async Task<CapturedDocument> ReadColumnsAsync(Guid id, ReadColumnsCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var columns = command.Columns ?? throw new DomainException("vendor_file.product_column", "Choose the columns.");
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        EnsureColumns(document);
        if (command.VendorId is { } vendorId && await purchases.GetVendorAsync(vendorId, ct) is null)
            throw new EntityNotFoundException("vendor", vendorId);
        var records = VendorFile.Records(await FileAsync(document, ct));
        var table = VendorFile.Look(records, command.HeaderRow, command.HasHeader);
        var read = VendorFile.Lines(table, columns, document.Kind);

        var before = Snapshot(document);
        var order = document.PurchaseOrderId;
        document.Read(null, DocumentReadMethods.Columns, string.Join(" ", read.Notes) is { Length: > 0 } notes ? notes : null, new DocumentFields(
            document.Party, document.Number, document.Date, document.DueDate, document.OrderReference, document.Subtotal, document.Tax, document.Shipping, document.Total, read.Lines));
        await MatchAsync(document, null, command.VendorId, order, null, null, ct);
        if (command.VendorId is { } vendor && table.Shape is { } shape)
        {
            // Two vendors merged may leave two for the same headings: both take the new choice.
            var known = (await store.ListFileLayoutsAsync(ct)).Where(l => l.VendorId == vendor && l.Shape == shape).ToList();
            var was = known.Count > 0 ? known[0].Columns : null;
            foreach (var layout in known)
                layout.Update(columns);
            if (known.Count == 0)
                store.Add(VendorFileLayout.Create(vendor, shape, columns));
            if (was != columns)
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "vendor", vendor,
                    JsonSerializer.Serialize(new { FileColumns = was }), JsonSerializer.Serialize(new { FileColumns = columns, Headings = shape })));
        }

        store.Add(Audit(AuditAction.Updated, document, before));
        await store.SaveChangesAsync(ct);
        return document;
    }

    private static void EnsureColumns(CapturedDocument document)
    {
        if (document.Status != CapturedDocumentStatus.New)
            throw new DomainException("document.done", "This document has already been dealt with.");
        if (!HasColumns(document))
            throw new DomainException("vendor_file.not_a_table", "Columns are chosen for a vendor's CSV or Excel file.");
    }

    private async Task<byte[]> FileAsync(CapturedDocument document, CancellationToken ct)
    {
        var files = await attachments.ListAsync(EntityType, document.Id, ct);
        return files.Count == 0 ? [] : await attachments.GetContentAsync(files[0].Id, ct) ?? [];
    }

    /// <summary>
    /// The layout remembered for the file's headings, and the row they're on. The vendor's own when they're known; else only when
    /// one vendor's files look like this, since headings such as "Item, Qty, Price" say nothing about who sent it.
    /// </summary>
    private static (VendorFileLayout Layout, int Row)? FindLayout(IReadOnlyList<Import.CsvRecord> records, IReadOnlyList<VendorFileLayout> layouts, Guid? vendorId)
    {
        for (var i = 0; i < Math.Min(VendorFile.HeaderRows, records.Count) && layouts.Count > 0; i++)
        {
            if (VendorFile.ShapeOf(records[i].Fields) is not { } shape)
                continue;
            var same = layouts.Where(l => l.Shape == shape && (vendorId is null || l.VendorId == vendorId)).OrderByDescending(l => l.Id).ToList();
            if (same.Count > 0 && same.Select(l => l.VendorId).Distinct().Count() == 1)
                return (same[0], i);
        }

        return null;
    }

    /// <summary>
    /// A vendor's CSV or Excel file read by its columns (L25 I3), on this server: those remembered for its headings, else those the
    /// headings name. Null when neither says enough of a CSV file, which is then read as text or by Claude as before.
    /// </summary>
    private async Task<(DocumentFields Fields, string? Method, string? Note, Guid? VendorId, string? Above)?> ReadTableAsync(
        CapturedDocument document, byte[] bytes, Guid? orderHint, CancellationToken ct)
    {
        var workbook = !Path.GetExtension(document.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase);
        try
        {
            var records = VendorFile.Records(bytes);
            var vendorId = orderHint is { } orderId ? (await purchases.GetPurchaseOrderAsync(orderId, ct))?.VendorId : null;
            var known = FindLayout(records, await store.ListFileLayoutsAsync(ct), vendorId);
            var table = VendorFile.Look(records, known?.Row);
            var columns = known?.Layout.Columns ?? VendorFile.Guess(table);
            if (known is null && !VendorFile.Enough(columns, document.Kind))
                return workbook ? (DocumentFields.Empty, null, "OpenBook can't tell what this file's columns are. Choose them to read it.", null, null) : null;
            var read = VendorFile.Lines(table, columns, document.Kind);
            var notes = known is null ? read.Notes.Prepend("The columns were worked out from the file's headings: check them.") : read.Notes;
            var above = string.Join('\n', records.Take(table.HeaderRow ?? 0).SelectMany(r => r.Fields));
            return (DocumentFields.Empty with { Lines = read.Lines }, known is null ? DocumentReadMethods.Headings : DocumentReadMethods.Columns,
                string.Join(" ", notes) is { Length: > 0 } note ? note : null, vendorId ?? known?.Layout.VendorId, above);
        }
        catch (DomainException ex)
        {
            return workbook ? (DocumentFields.Empty, null, ex.Message, null, null) : null;
        }
    }

    /// <summary>Matches the sender, our purchase order and the items to what was read, and keeps that as the starting point to check.</summary>
    /// <param name="vendorId">The vendor when it's known already; otherwise found by name.</param>
    private async Task MatchAsync(CapturedDocument document, string? text, Guid? vendorId, Guid? orderHint, List<Vendor>? vendors, List<Customer>? customers, CancellationToken ct)
    {
        var fromVendor = DocumentKinds.IsFromVendor(document.Kind);
        vendors ??= (await purchases.ListVendorsAsync(ct)).Where(v => v.IsActive).ToList();
        customers ??= (await sales.ListCustomersAsync(ct)).Where(c => c.IsActive).ToList();
        var text2 = string.Join('\n', new[] { document.Party, text }.Where(t => t is not null));
        if (fromVendor)
            vendorId ??= DocumentMatching.Party(document.Party, text2, vendors.Select(v => (v.Id, v.DisplayName)));
        Guid? customerId = fromVendor ? null : DocumentMatching.Party(document.Party, text2, customers.Select(c => (c.Id, c.DisplayName)));
        PurchaseOrder? order = null;
        if (fromVendor && document.Kind != DocumentKind.VendorQuote)
        {
            var orders = await purchases.ListPurchaseOrdersAsync(null, ct);
            order = DocumentMatching.PurchaseOrder(document.OrderReference, vendorId, orders)
                ?? orders.FirstOrDefault(o => o.Id == orderHint && (vendorId is null || o.VendorId == vendorId));
        }
        vendorId ??= order?.VendorId;
        var items = (await sales.ListItemsAsync(ct)).Where(i => i.IsActive).ToList();
        var codes = (vendorId ?? customerId) is { } partyId
            ? (await store.ListItemCodesAsync(partyId, ct)).Where(c => items.Any(i => i.Id == c.ItemId)).ToDictionary(c => c.Code, c => c.ItemId, StringComparer.Ordinal)
            : [];
        // A customer's own item numbers (L17 W4) match their purchase orders too, after what was learned from them.
        if (customerId is { } customer)
            foreach (var their in await sales.ListCustomerItemsAsync(customer, ct))
                if (their.Number is { } number && items.Any(i => i.Id == their.ItemId))
                    codes.TryAdd(DocumentItemCode.Normalize(number), their.ItemId);

        // A file's columns say which code is the barcode and what the quantity counts, so a case's code can be taken for a case (L25 I3).
        var byColumns = document.ReadBy is DocumentReadMethods.Columns or DocumentReadMethods.Headings;
        var barcodes = byColumns ? items.SelectMany(i => i.Codes.Select(c => (Item: i, c.Unit, Key: Barcodes.Key(c.Code)))).ToLookup(c => c.Key, StringComparer.Ordinal) : null;
        (Guid ItemId, string? Unit)? ByBarcode(string? code) =>
            code is not null && barcodes?[Barcodes.Key(code)].ToList() is [var only] ? (only.Item.Id, only.Unit) : null;

        document.Review(new DocumentReview(
            document.Party, vendorId, customerId, document.Number, document.Date, document.DueDate, document.OrderReference, order?.Id,
            document.Subtotal, document.Tax, document.Shipping, document.Total,
            document.Lines.Select(l =>
            {
                var scanned = ByBarcode(l.Barcode) ?? ByBarcode(l.Sku);
                var learned = l.Sku is { } sku && codes.TryGetValue(DocumentItemCode.Normalize(sku), out var known) ? known : (Guid?)null;
                var itemId = ByBarcode(l.Barcode)?.ItemId ?? learned ?? scanned?.ItemId ?? DocumentMatching.Item(l.Sku, l.Description, items, order);
                return new DocumentReviewLine(l.Description, l.Sku, l.Quantity, l.UnitPrice, l.Amount, itemId,
                    l.Unit ?? (scanned is { } s && s.ItemId == itemId ? s.Unit : null), l.Barcode);
            }).ToList()));
    }

    /// <summary>
    /// Reads a check again, with Claude or on this computer (L21 K6): its page is read, and of the checks on it the one most
    /// over this check's crop is taken (L21 K4), or the first. A cropped check read on this computer keeps nothing, since
    /// that reading takes the whole page as one check.
    /// </summary>
    private async Task ReadCheckAsync(CapturedDocument document, bool useClaude, CancellationToken ct)
    {
        var files = await attachments.ListAsync(EntityType, document.Id, ct);
        var file = files.Count > 0 ? files[0] : null;
        var bytes = file is null ? [] : await attachments.GetContentAsync(file.Id, ct) ?? [];
        var (page, method, note) = (await ReadPagesAsync([new StackPage(document.FileName, document.FileName, "", null, bytes)], useClaude, ct))[0];
        if (page is not null && method != DocumentReadMethods.Claude && document.Crop is not null)
            (page, method, note) = (null, null, "This check shares its page with other checks, which only Claude tells apart. Fill in its fields from the check.");
        var reading = page?.Pick(document.Crop);
        if (page is not null && reading is null)
            note = page.Side == CheckSide.Back
                ? "This page was read as the back of a check. Fill in the fields from the check's front."
                : "Claude found no check on this page. Fill in the fields if it is one, or dismiss it.";
        await StoreCheckReadingAsync(document, reading ?? CheckReading.Empty, method, note, ct);
    }

    /// <summary>
    /// Stores a check's reading: the full account number is turned into its last four digits and keyed hash here and goes
    /// no further. The text isn't kept, since it would hold the MICR line. Then the payer is matched.
    /// </summary>
    private async Task StoreCheckReadingAsync(CapturedDocument document, CheckReading reading, string? method, string? note, CancellationToken ct)
    {
        string? last4 = null, hash = null;
        if (PayerAccounts.Account(reading.AccountNumber) is { } account)
        {
            last4 = PayerAccounts.Last4(account);
            if (PayerAccounts.Routing(reading.RoutingNumber) is { } routing)
                hash = await HashAccountAsync(routing, account, ct);
        }

        document.ReadCheck(method, note, new CheckFields(reading.Payer, reading.PayerAddress, reading.Number, reading.Date, reading.AmountInFigures, reading.AmountInWords,
            reading.Memo, reading.BankName, reading.RoutingNumber, last4, hash));

        // The payer (L21 K2): the account confirmed before, the name, then the address; chosen only when exactly one
        // customer fits (among those whoever uploads it reaches), never one of several.
        var payer = await CheckMatchService.PayerAsync(store, sales, document, ct);
        document.ReviewCheck(new CheckReview(document.Party, payer.Chosen, document.Number, document.Date, document.Total, document.PayerAddress, document.AmountInWords,
            document.Memo, document.BankName, document.RoutingNumber));
    }

    private AuditRecord Audit(AuditAction action, CapturedDocument d, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, d.Id, before, Snapshot(d));

    private static string Snapshot(CapturedDocument d) => JsonSerializer.Serialize(new
    {
        Kind = d.Kind.ToString(),
        d.FileName,
        Status = d.Status.ToString(),
        d.ReadBy,
        d.Party,
        d.VendorId,
        d.CustomerId,
        d.Number,
        d.Date,
        d.DueDate,
        d.OrderReference,
        d.PurchaseOrderId,
        d.Subtotal,
        d.Tax,
        d.Shipping,
        d.Total,
        Lines = d.Lines.Count,
        // A check's fields; the payer's account only as its last four digits (never the number, nor its hash).
        d.PayerAddress,
        d.AmountInFigures,
        d.AmountInWords,
        d.Memo,
        d.BankName,
        d.RoutingNumber,
        d.PayerAccountLast4,
        // Its place in a stack (L21 K4).
        d.StackId,
        d.StackIndex,
        d.Page,
        d.Position,
        d.HasBack,
        d.BackOnly,
        d.ResultType,
        d.ResultId,
    });

    private static string SettingsSnapshot(DocumentReadingSettings s) => JsonSerializer.Serialize(new { s.UseClaude, s.Model, HasApiKey = s.ProtectedApiKey is not null });
}

/// <summary>Matches what was read to the books: the sender by name, our purchase order by number, items by code or name.</summary>
public static class DocumentMatching
{
    /// <summary>The party whose name is the one read, else the longest name (3+ letters) found in the text.</summary>
    public static Guid? Party(string? name, string? text, IEnumerable<(Guid Id, string Name)> parties)
    {
        var list = parties.ToList();
        if (name is not null && list.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { Id: var exact } && exact != Guid.Empty)
            return exact;
        if (text is null)
            return null;
        var found = list.Where(p => p.Name.Length >= 3 && text.Contains(p.Name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Name.Length).ToList();
        return found.Count > 0 ? found[0].Id : null;
    }

    /// <summary>The purchase order (not cancelled; the vendor's when known) whose number is the reference, ignoring prefixes like "PO-".</summary>
    public static PurchaseOrder? PurchaseOrder(string? reference, Guid? vendorId, IEnumerable<PurchaseOrder> orders)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        var key = Key(reference);
        var digits = Digits(reference);
        return orders
            .Where(o => o.Status != PurchaseOrderStatus.Cancelled && (vendorId is null || o.VendorId == vendorId))
            .Where(o => Key(o.Number) == key || (digits.Length > 0 && Digits(o.Number) == digits))
            .OrderBy(o => o.Status == PurchaseOrderStatus.Open ? 0 : 1)
            .FirstOrDefault();
    }

    /// <summary>
    /// An item for a line: its code is the item's barcode or name; else its description is an item's name, or the
    /// description of a line of the purchase order; else the longest item name (4+ letters) inside the description.
    /// </summary>
    public static Guid? Item(string? sku, string? description, IReadOnlyList<Item> items, PurchaseOrder? order = null)
    {
        if (sku is not null && items.FirstOrDefault(i => i.HasBaseCode(sku) || string.Equals(i.Name, sku, StringComparison.OrdinalIgnoreCase)) is { } byCode)
            return byCode.Id;
        if (description is null)
            return null;
        if (items.FirstOrDefault(i => string.Equals(i.Name, description, StringComparison.OrdinalIgnoreCase)) is { } byName)
            return byName.Id;
        if (order?.Lines.FirstOrDefault(l => l.ItemId is not null && string.Equals(l.Description, description, StringComparison.OrdinalIgnoreCase)) is { ItemId: { } fromOrder })
            return fromOrder;
        return items.Where(i => i.Name.Length >= 4 && ContainsWords(description, i.Name)).OrderByDescending(i => i.Name.Length).Select(i => (Guid?)i.Id).FirstOrDefault();
    }

    private static bool ContainsWords(string text, string words)
    {
        var at = text.IndexOf(words, StringComparison.OrdinalIgnoreCase);
        return at >= 0 && (at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + words.Length == text.Length || !char.IsLetterOrDigit(text[at + words.Length]));
    }

    private static string Key(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string Digits(string value) => new string(value.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
}
