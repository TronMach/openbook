using System.Text.Json;
using OpenBook.Application.Documents;
using OpenBook.Domain.Documents;

namespace OpenBook.Infrastructure.Documents;

/// <summary>
/// Reads a document with Claude through Anthropic's SDK: the file goes as a PDF, image or text block, and the answer comes
/// back as JSON in a fixed schema (structured output), mapped to <see cref="DocumentFields"/> (a check to
/// <see cref="CheckReading"/>, with its own schema). Only used once an admin
/// has switched it on with an API key.
/// </summary>
public sealed class ClaudeDocumentReader : IClaudeDocumentReader
{
    private const string Instructions = """
        You read business documents for a bookkeeping program and copy what they say into the given JSON schema.
        Copy values exactly as printed; never guess or calculate a value that isn't on the document. Use null for anything missing or unreadable.
        - party: the name of the business that sent or issued the document (not the one it's addressed to).
        - number: the document's own number (the invoice number, the customer's PO number, the packing slip number, or the quote number).
        - order_reference: on a vendor's invoice or packing slip, the buyer's purchase order number it refers to; otherwise null.
        - Dates as YYYY-MM-DD. due_date only when the document states one.
        - Amounts as plain numbers without currency symbols or thousands separators; credits and discounts negative.
        - lines: one entry per product or service line, in order, with its code (SKU, part or item number), description, quantity,
          unit price and line amount. Leave out subtotal, tax, shipping and total rows; put those in their own fields.
          On a packing slip, quantity is the quantity shipped.
        """;

    public bool CanRead(string fileName) => ClaudeRequest.CanRead(fileName);

    public async Task<DocumentFields> ReadAsync(string apiKey, string model, DocumentKind kind, string fileName, byte[] content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Parse(await ClaudeRequest.AskAsync(new ClaudeQuestion(apiKey, model, Instructions, $"This is a {DocumentKinds.Label(kind).ToLowerInvariant()}. Read it into the schema.",
            fileName, content, Schema(), 16000, TimeSpan.FromMinutes(3)), ct));
    }

    private const string CheckInstructions = """
        You read one scanned page of paper checks that customers or donors sent to a business, for its bookkeeping program, and copy what it says into the given JSON schema.
        Copy values exactly as printed or written; never guess or calculate a value that isn't on a check. For anything missing or unreadable, use an empty string for text and null for a number.
        - side: "front" when the page shows the front of one check or more (a flatbed scan may hold several, side by side or one under another);
          "back" when it shows only the back of a check or checks (an endorsement, a signature, "for deposit only", the bank's stamps) and no payer or amount;
          "blank" when the page is empty; "other" when it shows anything that isn't a check.
        - checks: one entry per check front on the page, top to bottom and then left to right; empty unless side is "front".
        For each check:
        - payer: the name of the person or business whose account the check is drawn on, as printed in the top left corner (not the payee on the "Pay to the order of" line).
        - payer_address: the payer's address printed under their name, with its lines separated by ", ".
        - check_number: the check's number, as printed in the top right corner.
        - date: the date written on the check, as YYYY-MM-DD.
        - amount_figures: the amount in figures from the box beside the payee, as a plain number without a currency symbol or thousands separators.
        - amount_words: the amount written out in words on the line below the payee, exactly as written, including any cents fraction such as "and 50/100".
          Read it on its own; don't make it agree with the figures.
        - memo: what is written on the memo or "for" line.
        - bank_name: the name of the bank the check is drawn on, as printed on its face.
        - routing_number and account_number: from the MICR line along the bottom edge. The routing number is the nine digits between the two transit symbols;
          the account number is the digits before the on-us symbol. Digits only, without the symbols, spaces or dashes; don't include the check number.
        - box: where the whole check is on the page, as whole numbers in thousandths of the page's width (left, width) and height (top, height),
          measured from the page's top left corner: a check filling the page is 0, 0, 1000, 1000.
        """;

    public async Task<CheckPageReading> ReadCheckPageAsync(string apiKey, string model, string fileName, byte[] content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        return CheckPageReading.Parse(await ClaudeRequest.AskAsync(new ClaudeQuestion(apiKey, model, CheckInstructions, "This is a scanned page of checks from customers. Read it into the schema.",
            fileName, content, CheckSchema(), 8000, TimeSpan.FromMinutes(2)), ct));
    }

    /// <summary>
    /// A page of checks' schema (L21 K1, K4): its side and its checks, each with every field required, text never null
    /// (empty when missing) and only the amount nullable, as for settlements, since Anthropic limits the nullable (union)
    /// fields a schema may have; the box is whole thousandths of the page.
    /// </summary>
    private static readonly string[] CheckPageRequired = ["side", "checks"];
    private static readonly string[] CheckSides = ["front", "back", "blank", "other"];

    public static Dictionary<string, JsonElement> CheckSchema()
    {
        static object Of(string type) => new { type };
        static object Nullable(string type) => new { type = new[] { type, "null" } };
        var box = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "left", "top", "width", "height" },
            properties = new { left = Of("integer"), top = Of("integer"), width = Of("integer"), height = Of("integer") },
        };
        var check = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "payer", "payer_address", "check_number", "date", "amount_figures", "amount_words", "memo", "bank_name", "routing_number", "account_number", "box" },
            properties = new
            {
                payer = Of("string"),
                payer_address = Of("string"),
                check_number = Of("string"),
                date = Of("string"),
                amount_figures = Nullable("number"),
                amount_words = Of("string"),
                memo = Of("string"),
                bank_name = Of("string"),
                routing_number = Of("string"),
                account_number = Of("string"),
                box,
            },
        };
        return ClaudeRequest.Schema(CheckPageRequired, new
        {
            side = new { type = "string", @enum = CheckSides },
            checks = new { type = "array", items = check },
        });
    }

    /// <summary>Maps Claude's JSON answer to the fields; anything malformed is a read failure.</summary>
    public static DocumentFields Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new DocumentReadException("the answer wasn't in the expected form");
            var lines = root.TryGetProperty("lines", out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.Object).Take(CapturedDocument.MaxLines)
                    .Select(l => new DocumentLineFields(Text(l, "description"), Text(l, "sku"), Number(l, "quantity"), Number(l, "unit_price"), Number(l, "amount")))
                    .ToList()
                : [];
            return new DocumentFields(
                Text(root, "party"), Text(root, "number"), Date(root, "date"), Date(root, "due_date"), Text(root, "order_reference"),
                Number(root, "subtotal"), Number(root, "tax"), Number(root, "shipping"), Number(root, "total"), lines);
        }
        catch (JsonException)
        {
            throw new DocumentReadException("the answer wasn't in the expected form");
        }
    }

    private static readonly string[] Required = ["party", "number", "date", "due_date", "order_reference", "subtotal", "tax", "shipping", "total", "lines"];

    public static Dictionary<string, JsonElement> Schema()
    {
        static object Nullable(string type) => new { type = new[] { type, "null" } };
        var line = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "sku", "description", "quantity", "unit_price", "amount" },
            properties = new { sku = Nullable("string"), description = Nullable("string"), quantity = Nullable("number"), unit_price = Nullable("number"), amount = Nullable("number") },
        };
        var properties = new
        {
            party = Nullable("string"),
            number = Nullable("string"),
            date = Nullable("string"),
            due_date = Nullable("string"),
            order_reference = Nullable("string"),
            subtotal = Nullable("number"),
            tax = Nullable("number"),
            shipping = Nullable("number"),
            total = Nullable("number"),
            lines = new { type = "array", items = line },
        };
        return ClaudeRequest.Schema(Required, properties);
    }

    private static string? Text(JsonElement e, string name) => ClaudeRequest.Text(e, name);

    private static decimal? Number(JsonElement e, string name) => ClaudeRequest.Number(e, name);

    private static DateOnly? Date(JsonElement e, string name) => ClaudeRequest.Date(e, name);
}
