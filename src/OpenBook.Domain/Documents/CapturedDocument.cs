using OpenBook.Domain.Common;

namespace OpenBook.Domain.Documents;

/// <summary>What a captured paper document is, which decides who it's from and what it can become.</summary>
public enum DocumentKind
{
    /// <summary>A vendor's invoice: becomes a bill (from the matching purchase order when there is one).</summary>
    VendorInvoice,

    /// <summary>A customer's purchase order: becomes a sales order.</summary>
    CustomerOrder,

    /// <summary>A vendor's packing slip: records goods received on the purchase order it names.</summary>
    PackingSlip,

    /// <summary>A vendor's quote or order confirmation: becomes a purchase order.</summary>
    VendorQuote,

    /// <summary>A check from a customer or donor (L21): becomes a customer payment. Read into the check fields, with no lines.</summary>
    CustomerCheck,
}

public enum CapturedDocumentStatus
{
    /// <summary>Waiting to be checked and turned into a record, or dismissed.</summary>
    New,

    /// <summary>Turned into a record (<see cref="CapturedDocument.ResultType"/>, <see cref="CapturedDocument.ResultId"/>).</summary>
    Done,

    Dismissed,
}

/// <summary>How a document's fields were read.</summary>
public static class DocumentReadMethods
{
    /// <summary>The text inside a PDF or text file, read exactly.</summary>
    public const string Text = "text";

    /// <summary>A scan or photo read by the local OCR engine.</summary>
    public const string Ocr = "ocr";

    /// <summary>Sent to Claude (Anthropic's API) to read.</summary>
    public const string Claude = "claude";

    /// <summary>A vendor's CSV or Excel file (L25 I3), by the columns someone chose for that vendor's files.</summary>
    public const string Columns = "columns";

    /// <summary>The same, by columns worked out from the headings, which nobody has checked yet.</summary>
    public const string Headings = "headings";
}

public static class DocumentKinds
{
    public static bool IsFromVendor(DocumentKind kind) => kind is not (DocumentKind.CustomerOrder or DocumentKind.CustomerCheck);

    /// <summary>Whether the document is read into lines (a check has none: its fields are the check's own).</summary>
    public static bool HasLines(DocumentKind kind) => kind != DocumentKind.CustomerCheck;

    public static string Label(DocumentKind kind) => kind switch
    {
        DocumentKind.VendorInvoice => "Vendor invoice",
        DocumentKind.CustomerOrder => "Customer purchase order",
        DocumentKind.PackingSlip => "Packing slip",
        DocumentKind.CustomerCheck => "Check from a customer",
        _ => "Vendor quote",
    };

    /// <summary>What the document's own number is called.</summary>
    public static string NumberLabel(DocumentKind kind) => kind switch
    {
        DocumentKind.VendorInvoice => "Invoice number",
        DocumentKind.CustomerOrder => "Their PO number",
        DocumentKind.PackingSlip => "Slip number",
        DocumentKind.CustomerCheck => "Check number",
        _ => "Quote number",
    };

    /// <summary>Whether the document's prices matter (a packing slip only counts goods).</summary>
    public static bool HasPrices(DocumentKind kind) => kind != DocumentKind.PackingSlip;
}

/// <summary>One line as read from a document; every field may be missing.</summary>
public sealed record DocumentLineFields(string? Description, string? Sku, decimal? Quantity, decimal? UnitPrice, decimal? Amount, string? Unit = null, string? Barcode = null);

/// <summary>
/// What was read from a document: who it's from (<see cref="Party"/>, the name as printed), its own number, dates, the
/// order it refers to (our PO number on a vendor's invoice or packing slip), totals and lines.
/// </summary>
public sealed record DocumentFields(
    string? Party,
    string? Number,
    DateOnly? Date,
    DateOnly? DueDate,
    string? OrderReference,
    decimal? Subtotal,
    decimal? Tax,
    decimal? Shipping,
    decimal? Total,
    IReadOnlyList<DocumentLineFields> Lines)
{
    public static readonly DocumentFields Empty = new(null, null, null, null, null, null, null, null, null, []);
}

/// <summary>A line of a captured document, with the item it was matched to.</summary>
public sealed class CapturedDocumentLine
{
    private CapturedDocumentLine() { }

    internal CapturedDocumentLine(int lineNumber, string? description, string? sku, decimal? quantity, decimal? unitPrice, decimal? amount, Guid? itemId, string? unit, string? barcode)
    {
        LineNumber = lineNumber;
        Description = description;
        Sku = sku;
        Quantity = quantity;
        UnitPrice = unitPrice;
        Amount = amount;
        ItemId = itemId;
        Unit = unit;
        Barcode = barcode;
    }

    public int LineNumber { get; private set; }
    public string? Description { get; private set; }

    /// <summary>The sender's code for the product (SKU, part number, item number).</summary>
    public string? Sku { get; private set; }

    public decimal? Quantity { get; private set; }
    public decimal? UnitPrice { get; private set; }
    public decimal? Amount { get; private set; }
    public Guid? ItemId { get; private set; }

    /// <summary>What the quantity counts, as the sender writes it ("CS"); null when it doesn't say. See <see cref="DocumentUnits"/>.</summary>
    public string? Unit { get; private set; }

    /// <summary>The product's barcode, when the file has one beside the sender's own code.</summary>
    public string? Barcode { get; private set; }

    internal void MatchTo(Guid itemId) => ItemId = itemId;
}

/// <summary>
/// A paper or PDF document (vendor invoice, customer purchase order, packing slip, vendor quote) captured to turn into a
/// record. The file is an attachment on it; the fields are what was read from it, corrected by whoever checks it.
/// </summary>
public sealed class CapturedDocument
{
    public const int MaxTextLength = 20000;
    public const int MaxLines = 200;

    private readonly List<CapturedDocumentLine> _lines = [];

    private CapturedDocument() => FileName = string.Empty;

    public Guid Id { get; private set; }
    public DocumentKind Kind { get; private set; }
    public string FileName { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string? CreatedBy { get; private set; }
    public CapturedDocumentStatus Status { get; private set; }

    /// <summary>The text read locally; null when nothing could be read or Claude read the file.</summary>
    public string? Text { get; private set; }

    /// <summary>How the fields were read (<see cref="DocumentReadMethods"/>); null when nothing could be read.</summary>
    public string? ReadBy { get; private set; }

    /// <summary>Why reading fell short (no OCR engine, Claude refused or failed); shown on the review page.</summary>
    public string? ReadNote { get; private set; }

    /// <summary>The sender's name as printed.</summary>
    public string? Party { get; private set; }

    public Guid? VendorId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public string? Number { get; private set; }
    public DateOnly? Date { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public string? OrderReference { get; private set; }

    /// <summary>Our purchase order the document belongs to (vendor documents).</summary>
    public Guid? PurchaseOrderId { get; private set; }

    public decimal? Subtotal { get; private set; }
    public decimal? Tax { get; private set; }
    public decimal? Shipping { get; private set; }
    public decimal? Total { get; private set; }

    public IReadOnlyList<CapturedDocumentLine> Lines => _lines;

    /// <summary>The kind of record it became (an audit entity type: bill, sales_order, purchase_order, purchase_order_receipt).</summary>
    public string? ResultType { get; private set; }

    public Guid? ResultId { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }

    /// <summary>SHA-256 of the file (lower-case hex), to notice the same file uploaded twice; null for files from before it was kept.</summary>
    public string? FileHash { get; private set; }

    public void SetFileHash(string? hash) => FileHash = hash;

    public const int MaxReceivedFrom = 400;

    /// <summary>Who emailed it and the email's subject ("ana@paper.example: Invoice 1042"), as the email says; null when it was uploaded.</summary>
    public string? ReceivedFrom { get; private set; }

    public void SetReceivedFrom(string? from) => ReceivedFrom = Common.Text.Optional(from, MaxReceivedFrom, "document.received_from_too_long", "Sender");

    // A check from a customer (L21 K1). The payer's name is Party, the check number Number, its date Date and the amount to
    // record Total (blank while the amount in words and in figures disagree). The payer's full account number is never kept.

    public const int MaxPayerAddress = 500;
    public const int MaxAmountInWords = 300;
    public const int MaxMemo = 200;
    public const int MaxBankName = 200;

    /// <summary>The payer's address as printed on the check.</summary>
    public string? PayerAddress { get; private set; }

    /// <summary>The amount in figures as read, kept to show beside the words when they disagree.</summary>
    public decimal? AmountInFigures { get; private set; }

    /// <summary>The amount in words as read ("One hundred twenty-five and 50/100").</summary>
    public string? AmountInWords { get; private set; }

    /// <summary>The check's memo line.</summary>
    public string? Memo { get; private set; }

    /// <summary>The bank the check is drawn on, as printed.</summary>
    public string? BankName { get; private set; }

    /// <summary>The ABA routing number from the MICR line (9 digits).</summary>
    public string? RoutingNumber { get; private set; }

    /// <summary>The last four digits of the payer's account number; the rest is never stored.</summary>
    public string? PayerAccountLast4 { get; private set; }

    /// <summary>
    /// A keyed hash (HMAC-SHA256, lower-case hex) of the routing number and the full account number, to recognise the same
    /// account on a later check without keeping the number (<see cref="PayerAccounts.Hash"/>). Left out of the API's answers
    /// and the data export: it's for matching on the server only.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PayerAccountHash { get; private set; }

    // A stack of checks (L21 K4): one upload of several files, pages and checks, each check its own document.

    /// <summary>The upload a check came in with, shared by every check of it; null for other documents.</summary>
    public Guid? StackId { get; private set; }

    /// <summary>The check's place in its upload, 1 first: files in the order chosen, pages in order, checks on a page top to bottom.</summary>
    public int? StackIndex { get; private set; }

    /// <summary>The page of the uploaded file the check is on (1 first) when the file has several; <see cref="FileName"/> is then that page alone.</summary>
    public int? Page { get; private set; }

    /// <summary>Which of the checks on its page this is (1 first) when the page holds several, with its <see cref="Crop"/>.</summary>
    public int? Position { get; private set; }

    public int? CropLeft { get; private set; }
    public int? CropTop { get; private set; }
    public int? CropWidth { get; private set; }
    public int? CropHeight { get; private set; }

    /// <summary>Whether the back of the check (its endorsement) was scanned and attached after its front.</summary>
    public bool HasBack { get; private set; }

    /// <summary>
    /// The page was read as the back of a check with no front before it in its upload: kept, but set aside (dismissed) so
    /// it's never recorded unless a person puts it back.
    /// </summary>
    public bool BackOnly { get; private set; }

    /// <summary>What the check was recorded for (the payment, or the gifts it was split into), set when it's done; it may differ from the amount read.</summary>
    public decimal? RecordedAmount { get; private set; }

    /// <summary>Where on its page the check is, when the page holds several; null when it's the whole page.</summary>
    public CheckCrop? Crop => CropLeft is { } l && CropTop is { } t && CropWidth is { } w && CropHeight is { } h ? new CheckCrop(l, t, w, h) : null;

    /// <summary>Places a check in the upload it came with (L21 K4).</summary>
    public void PlaceInStack(Guid stackId, int index, int? page, int? position, CheckCrop? crop)
    {
        EnsureCheck();
        if (index < 1 || page is < 1 || position is < 1)
            throw new DomainException("check.stack_place", "A check's place in its upload counts from 1.");
        StackId = stackId;
        StackIndex = index;
        Page = page;
        Position = position;
        (CropLeft, CropTop, CropWidth, CropHeight) = crop is null
            ? ((int?)null, (int?)null, (int?)null, (int?)null)
            : CheckCrop.Bounded(crop.Left, crop.Top, crop.Width, crop.Height) is { } c ? (c.Left, c.Top, c.Width, c.Height) : (null, null, null, null);
    }

    /// <summary>Notes that the check's back was scanned and attached to it.</summary>
    public void AddBack()
    {
        EnsureCheck();
        HasBack = true;
    }

    /// <summary>Sets aside a page read as the back of a check with no front before it (L21 K4): dismissed, so it isn't recorded.</summary>
    public void SetAsideAsBack(DateTimeOffset now)
    {
        EnsureCheck();
        EnsureNew();
        BackOnly = true;
        Status = CapturedDocumentStatus.Dismissed;
        DoneAt = now.ToUniversalTime();
    }

    /// <summary>Sets aside a check that is a copy of one scanned before (L21 K6): dismissed, with the reason first in its note.</summary>
    public void SetAsideAsCopy(DateTimeOffset now, string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        EnsureCheck();
        EnsureNew();
        var combined = ReadNote is null ? note : $"{note} {ReadNote}";
        ReadNote = combined.Length > 1000 ? combined[..1000] : combined;
        Status = CapturedDocumentStatus.Dismissed;
        DoneAt = now.ToUniversalTime();
    }

    /// <summary>Whether the document is the same part of the same file as another: the same page and the same check on it.</summary>
    public bool SamePartAs(CapturedDocument other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return FileHash is not null && FileHash == other.FileHash && (Page ?? 1) == (other.Page ?? 1) && (Position ?? 1) == (other.Position ?? 1);
    }

    /// <summary>
    /// Whether a check read this way leaves its amount to be typed (L21 K6): a reading on this server (OCR, or the text of
    /// a file) never fills in the amount to record, since handwritten amounts are often misread.
    /// </summary>
    public static bool AmountTypedAfter(string? readBy) => readBy is DocumentReadMethods.Ocr or DocumentReadMethods.Text;

    /// <summary>Whether the amount in words was read and works out to another amount than the figures.</summary>
    public bool CheckAmountsDisagree() =>
        Kind == DocumentKind.CustomerCheck && AmountInFigures is { } figures && CheckAmountWords.Parse(AmountInWords) is { } words && words != figures;

    public static CapturedDocument Create(DocumentKind kind, string fileName, DateTimeOffset now, string? createdBy)
    {
        if (!Enum.IsDefined(kind))
            throw new DomainException("document.kind_invalid", "Choose what kind of document it is.");
        return new CapturedDocument
        {
            Id = Guid.CreateVersion7(),
            Kind = kind,
            FileName = Common.Text.Optional(fileName, 255, "document.name_too_long", "File name") ?? "document",
            CreatedAt = now.ToUniversalTime(),
            CreatedBy = createdBy,
            Status = CapturedDocumentStatus.New,
        };
    }

    /// <summary>Records a reading of the file, replacing what was read before (and any corrections).</summary>
    public void Read(string? text, string? readBy, string? note, DocumentFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        EnsureNew();
        Text = string.IsNullOrWhiteSpace(text) ? null : Common.TextCleaning.Cut(text, MaxTextLength);
        ReadBy = readBy;
        ReadNote = note is null ? null : note.Length > 1000 ? note[..1000] : note;
        Apply(new DocumentReview(fields.Party, null, null, fields.Number, fields.Date, fields.DueDate, fields.OrderReference, null,
            fields.Subtotal, fields.Tax, fields.Shipping, fields.Total,
            fields.Lines.Select(l => new DocumentReviewLine(l.Description, l.Sku, l.Quantity, l.UnitPrice, l.Amount, null, l.Unit, l.Barcode)).ToList()), lenient: true);
    }

    /// <summary>
    /// Records a reading of a check, replacing what was read before (and any corrections). The amount to record is the
    /// figures when the words agree with them (<see cref="CheckAmounts.Agree"/>); when they don't it stays blank, and the
    /// note says so.
    /// </summary>
    public void ReadCheck(string? readBy, string? note, CheckFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        EnsureNew();
        EnsureCheck();
        var figures = fields.AmountInFigures is { } f && f >= 0m && f < 100_000_000m ? decimal.Round(f, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
        var words = Field(fields.AmountInWords, MaxAmountInWords, "check.words_too_long", "Amount in words", lenient: true);
        var (amount, amountNote) = CheckAmounts.Agree(figures, words);
        if (AmountTypedAfter(readBy))
        {
            // Read on this server (L21 K6): handwriting is often misread, so the amount is typed by a person, never taken from the scan.
            amount = null;
            amountNote = figures is { } read
                ? $"The amount looked like {read:0.00}, but handwriting is often misread, so it isn't taken: type the amount from the check."
                : "The amount isn't read on this computer: type the amount from the check.";
        }

        Text = null;
        ReadBy = readBy;
        var combined = string.Join(" ", new[] { amountNote, note }.Where(n => n is not null));
        ReadNote = combined.Length == 0 ? null : combined.Length > 1000 ? combined[..1000] : combined;
        AmountInFigures = figures;
        AmountInWords = words;
        PayerAccountLast4 = fields.AccountLast4 is { Length: 4 } last4 && last4.All(char.IsAsciiDigit) ? last4 : null;
        PayerAccountHash = PayerAccounts.IsHash(fields.AccountHash) ? fields.AccountHash : null;
        ApplyCheck(new CheckReview(fields.Payer, null, fields.Number, fields.Date, amount, fields.PayerAddress, words, fields.Memo, fields.BankName,
            PayerAccounts.Routing(fields.RoutingNumber)), lenient: true);
    }

    /// <summary>Sets a check's fields as checked by a person (or matched by the service after reading).</summary>
    /// <param name="account">A payer account typed in place of the one read: its last four digits and hash; null keeps the one read.</param>
    public void ReviewCheck(CheckReview review, (string Last4, string Hash)? account = null)
    {
        ArgumentNullException.ThrowIfNull(review);
        EnsureNew();
        EnsureCheck();
        if (review.Amount is < 0m)
            throw new DomainException("check.amount_negative", "A check's amount can't be negative.");
        if (review.RoutingNumber is { } routing && PayerAccounts.Routing(routing) is null)
            throw new DomainException("check.routing_invalid", "A routing number has 9 digits.");
        ApplyCheck(review, lenient: false);
        if (account is { } a)
        {
            PayerAccountLast4 = a.Last4;
            PayerAccountHash = a.Hash;
        }
    }

    private void ApplyCheck(CheckReview review, bool lenient)
    {
        Apply(new DocumentReview(review.Payer, null, review.CustomerId, review.Number, review.Date, null, null, null, null, null, null, review.Amount, []), lenient);
        PayerAddress = Field(review.PayerAddress, MaxPayerAddress, "check.address_too_long", "Payer's address", lenient);
        AmountInWords = Field(review.AmountInWords, MaxAmountInWords, "check.words_too_long", "Amount in words", lenient);
        Memo = Field(review.Memo, MaxMemo, "check.memo_too_long", "Memo", lenient);
        BankName = Field(review.BankName, MaxBankName, "check.bank_too_long", "Bank", lenient);
        RoutingNumber = PayerAccounts.Routing(review.RoutingNumber);
    }

    private void EnsureCheck()
    {
        if (Kind != DocumentKind.CustomerCheck)
            throw new DomainException("document.wrong_kind", "This document isn't a check.");
    }

    /// <summary>Sets the fields as checked by a person (or matched by the service after reading).</summary>
    public void Review(DocumentReview review)
    {
        EnsureNew();
        if (Kind == DocumentKind.CustomerCheck)
        {
            // A check's own fields go through ReviewCheck; what a document review carries is kept to what a check has.
            if (review.VendorId is not null || review.PurchaseOrderId is not null)
                throw new DomainException("document.party_kind", "This document comes from a customer.");
            ReviewCheck(new CheckReview(review.Party, review.CustomerId, review.Number, review.Date, review.Total, PayerAddress, AmountInWords, Memo, BankName, RoutingNumber));
            return;
        }

        Apply(review, lenient: false);
    }

    /// <param name="recordedAmount">For a check: what it was recorded for.</param>
    public void Complete(string resultType, Guid resultId, DateTimeOffset now, decimal? recordedAmount = null)
    {
        EnsureNew();
        if (Kind == DocumentKind.CustomerCheck)
            RecordedAmount = recordedAmount;
        Status = CapturedDocumentStatus.Done;
        ResultType = resultType;
        ResultId = resultId;
        DoneAt = now.ToUniversalTime();
    }

    /// <summary>Puts items on lines by line number, leaving everything else as it is (products made from the lines, L25 I3).</summary>
    public void MatchLines(IReadOnlyDictionary<int, Guid> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        EnsureNew();
        foreach (var line in _lines)
            if (items.TryGetValue(line.LineNumber, out var itemId))
                line.MatchTo(itemId);
    }

    public void Dismiss(DateTimeOffset now)
    {
        EnsureNew();
        Status = CapturedDocumentStatus.Dismissed;
        DoneAt = now.ToUniversalTime();
    }

    /// <summary>Puts a dismissed document back in the inbox.</summary>
    public void Restore()
    {
        if (Status != CapturedDocumentStatus.Dismissed)
            throw new DomainException("document.not_dismissed", "Only a dismissed document can be put back.");
        Status = CapturedDocumentStatus.New;
        DoneAt = null;
        // Put back by a person, a page read as a check's back is a check to fill in after all.
        BackOnly = false;
    }

    /// <param name="lenient">For readings: text too long is cut and odd numbers dropped instead of refused, since nobody typed them.</param>
    private void Apply(DocumentReview review, bool lenient)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (DocumentKinds.IsFromVendor(Kind) && review.CustomerId is not null)
            throw new DomainException("document.party_kind", "This document comes from a vendor.");
        if (!DocumentKinds.IsFromVendor(Kind) && (review.VendorId is not null || review.PurchaseOrderId is not null))
            throw new DomainException("document.party_kind", "This document comes from a customer.");
        // Blank rows don't count (the form sends spares), and what a reading finds past the limit is left out rather than losing the file.
        static bool Blank(DocumentReviewLine l) => string.IsNullOrWhiteSpace(l.Description) && string.IsNullOrWhiteSpace(l.Sku) && l.Quantity is null && l.UnitPrice is null && l.Amount is null && l.ItemId is null
            && string.IsNullOrWhiteSpace(l.Barcode);
        var filled = DocumentKinds.HasLines(Kind) ? review.Lines.Where(l => !Blank(l)).ToList() : [];
        if (filled.Count > MaxLines && !lenient)
            throw new DomainException("document.too_many_lines", $"A document can have at most {MaxLines} lines.");

        Party = Field(review.Party, 200, "document.party_too_long", "Name", lenient);
        VendorId = review.VendorId;
        CustomerId = review.CustomerId;
        Number = Field(review.Number, 50, "document.number_too_long", "Number", lenient);
        Date = review.Date;
        DueDate = review.DueDate;
        OrderReference = Field(review.OrderReference, 50, "document.reference_too_long", "Order reference", lenient);
        PurchaseOrderId = review.PurchaseOrderId;
        Subtotal = Amount(review.Subtotal, lenient);
        Tax = Amount(review.Tax, lenient);
        Shipping = Amount(review.Shipping, lenient);
        Total = Amount(review.Total, lenient);

        _lines.Clear();
        foreach (var line in filled.Take(MaxLines))
        {
            var description = Field(line.Description, 500, "document.description_too_long", "Description", lenient);
            var sku = Field(line.Sku, 50, "document.sku_too_long", "Code", lenient);
            var quantity = Quantity(line.Quantity, lenient);
            var price = Rate(line.UnitPrice, lenient);
            var amount = Amount(line.Amount, lenient);
            var unit = Field(line.Unit, Sales.Item.MaxUnitLength, "document.unit_too_long", "Unit", lenient);
            var barcode = Field(line.Barcode, 50, "document.barcode_too_long", "Barcode", lenient);
            if (description is null && sku is null && quantity is null && price is null && amount is null && line.ItemId is null && barcode is null)
                continue;
            _lines.Add(new CapturedDocumentLine(_lines.Count + 1, description, sku, quantity, price, amount, line.ItemId, unit, barcode));
        }
    }

    private static string? Field(string? value, int max, string code, string name, bool lenient)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (lenient && trimmed is not null && trimmed.Length > max)
            trimmed = trimmed[..max].Trim();
        return Common.Text.Optional(trimmed, max, code, name);
    }

    private static decimal? Amount(decimal? value, bool lenient)
    {
        if (value is not { } v)
            return null;
        if (decimal.Round(v, 2) != v || Math.Abs(v) >= 100_000_000m)
        {
            if (lenient)
                return Math.Abs(v) >= 100_000_000m ? null : decimal.Round(v, 2, MidpointRounding.AwayFromZero);
            throw new DomainException("document.amount_invalid", "Amounts are in cents, below 100 million.");
        }

        return v;
    }

    private static decimal? Quantity(decimal? value, bool lenient)
    {
        if (value is not { } v)
            return null;
        if (decimal.Round(v, 4) != v || v < 0m || v >= 100_000_000m)
        {
            if (lenient)
                return v < 0m || v >= 100_000_000m ? null : decimal.Round(v, 4, MidpointRounding.AwayFromZero);
            throw new DomainException("document.quantity_invalid", "Quantities are positive, with at most 4 decimals.");
        }

        return v;
    }

    private static decimal? Rate(decimal? value, bool lenient)
    {
        if (value is not { } v)
            return null;
        if (decimal.Round(v, 4) != v || Math.Abs(v) >= 100_000_000m)
        {
            if (lenient)
                return Math.Abs(v) >= 100_000_000m ? null : decimal.Round(v, 4, MidpointRounding.AwayFromZero);
            throw new DomainException("document.price_invalid", "Unit prices have at most 4 decimals.");
        }

        return v;
    }

    private void EnsureNew()
    {
        if (Status != CapturedDocumentStatus.New)
            throw new DomainException("document.done", "This document has already been dealt with.");
    }
}

public sealed record DocumentReviewLine(string? Description, string? Sku, decimal? Quantity, decimal? UnitPrice, decimal? Amount, Guid? ItemId, string? Unit = null, string? Barcode = null);

/// <summary>A document's fields as checked: the sender chosen from the vendors or customers, the purchase order, and lines with items.</summary>
public sealed record DocumentReview(
    string? Party,
    Guid? VendorId,
    Guid? CustomerId,
    string? Number,
    DateOnly? Date,
    DateOnly? DueDate,
    string? OrderReference,
    Guid? PurchaseOrderId,
    decimal? Subtotal,
    decimal? Tax,
    decimal? Shipping,
    decimal? Total,
    IReadOnlyList<DocumentReviewLine> Lines);

/// <summary>
/// A vendor's or customer's own code for one of our items (their SKU or part number), learned when someone picks the item
/// for a coded line, so the next document from them matches it.
/// </summary>
public sealed class DocumentItemCode
{
    private DocumentItemCode() => Code = string.Empty;

    public Guid Id { get; private set; }

    /// <summary>The vendor or customer whose code it is.</summary>
    public Guid PartyId { get; private set; }

    /// <summary>Upper case, as <see cref="Normalize"/> gives it.</summary>
    public string Code { get; private set; }

    public Guid ItemId { get; private set; }

    public static DocumentItemCode Create(Guid partyId, string code, Guid itemId) =>
        new() { Id = Guid.CreateVersion7(), PartyId = partyId, Code = Normalize(code), ItemId = itemId };

    public void Point(Guid itemId) => ItemId = itemId;

    public static string Normalize(string code) => code.Trim().ToUpperInvariant();
}
