using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Documents;

/// <summary>A product a vendor's document has and OpenBook doesn't, as its lines describe it (L25 I3).</summary>
/// <param name="Line">Its first line on the document, which stands for it.</param>
/// <param name="Lines">Every line it's on.</param>
/// <param name="Code">The vendor's own code, remembered as theirs when the document is entered.</param>
/// <param name="Unit">What the document counts it in, in full ("case"); null for single ones.</param>
/// <param name="Cost">What one of <paramref name="Unit"/> costs; null when the document doesn't say.</param>
public sealed record NewProduct(int Line, IReadOnlyList<int> Lines, string Name, string? Description, string? Code, string? Barcode, string? Unit, decimal? Cost);

/// <summary>One product to make.</summary>
/// <param name="Line">See <see cref="NewProduct.Line"/>.</param>
/// <param name="Cost">What one of the document's unit costs.</param>
/// <param name="PerUnit">How many single ones are in the document's unit; null keeps the product in that unit, as bought.</param>
public sealed record MakeProduct(int Line, string Name, string? Barcode = null, decimal? Cost = null, decimal? PerUnit = null);

/// <param name="Type">A product in stock, or one that isn't counted.</param>
/// <param name="IncomeAccountId">Where their sales go; null takes the first income account.</param>
/// <param name="Unit">What a single one is called, for products counted in single ones.</param>
/// <param name="MarkupPercent">Sets each price to its cost plus this much; null leaves prices at zero.</param>
public sealed record MakeProductsCommand(
    IReadOnlyList<MakeProduct> Products, ItemType Type = ItemType.Inventory, Guid? IncomeAccountId = null, string? Category = null, string? Unit = null,
    bool Taxable = true, decimal? MarkupPercent = null);

/// <summary>Makes products from the lines of a vendor's document that no product matches, all or none, and puts them on those lines (L25 I3).</summary>
public sealed class DocumentProductService(
    IDocumentStore store, ItemService items, AccountService accounts, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const decimal MaxMarkup = 10_000m;
    private const int MaxName = 100;

    /// <summary>The products to offer, one for each code (or description) however many lines it's on.</summary>
    public async Task<IReadOnlyList<NewProduct>> ProposeAsync(Guid id, CancellationToken ct = default)
    {
        var document = await OpenAsync(id, ct);
        var taken = (await items.ListAsync(includeInactive: true, ct)).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var products = new List<NewProduct>();
        foreach (var group in document.Lines.Where(l => l.ItemId is null && What(l) is not null).GroupBy(l => What(l)!))
        {
            var line = group.First();
            var code = line.Sku?.Trim();
            var barcode = line.Barcode ?? (code is not null && Barcodes.IsRetail(code) ? code : null);
            var name = Cut(line.Description ?? code ?? barcode!, MaxName);
            // The same words for two products ("Mug", in two colours): the code tells them apart.
            if (taken.Contains(name) && (code ?? barcode) is { } tell && !name.Contains(tell, StringComparison.OrdinalIgnoreCase))
                name = $"{Cut(name, MaxName - tell.Length - 3)} ({tell})";
            taken.Add(name);
            var cost = line.UnitPrice ?? (line.Amount is { } amount && line.Quantity is > 0m and var q ? decimal.Round(amount / q, 4, MidpointRounding.AwayFromZero) : null);
            products.Add(new NewProduct(line.LineNumber, [.. group.Select(l => l.LineNumber)], name, line.Description, code, barcode,
                DocumentUnits.IsEach(line.Unit) ? null : DocumentUnits.NameOf(line.Unit!), cost is >= 0m ? cost : null));
        }

        return products;
    }

    public async Task<IReadOnlyList<Item>> MakeAsync(Guid id, MakeProductsCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Products is not { Count: > 0 } chosen)
            throw new DomainException("document_products.none", "Tick at least one product to make.");
        if (command.Type is not (ItemType.Inventory or ItemType.NonInventory))
            throw new DomainException("document_products.type", "Choose a product in stock, or one that isn't counted in stock.");
        if (command.MarkupPercent is < 0m or > MaxMarkup)
            throw new DomainException("document_products.markup", $"A markup is from 0 to {MaxMarkup:0} percent.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var document = await OpenAsync(id, ct);
        var before = JsonSerializer.Serialize(Matched(document));
        var offered = (await ProposeAsync(id, ct)).ToDictionary(p => p.Line);
        if (chosen.Select(p => p.Line).Distinct().Count() != chosen.Count || chosen.Any(p => !offered.ContainsKey(p.Line)))
            throw new DomainException("document_products.changed", "The document has changed since this page was opened. Open it again.");

        var income = command.IncomeAccountId ?? ((await items.IncomeAccountsAsync(ct)) is [var first, ..] ? first.Id
            : (await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income), ct)).Id);
        // The stock and cost accounts are the usual ones, made now if the chart hasn't got them, before the chart is read.
        var shared = await items.WithInventoryAccountsAsync(new ItemDetails("New", command.Type, income, Taxable: command.Taxable, Category: Blank(command.Category), PreferredVendorId: document.VendorId), ct);
        var known = await items.ReadKnownAsync(ct);
        var made = new List<Item>();
        var matched = new Dictionary<int, Guid>();
        foreach (var product in chosen)
        {
            var offer = offered[product.Line];
            var item = await items.StageAsync(Details(shared, command, product, offer), known, ct);
            made.Add(item);
            foreach (var line in offer.Lines)
                matched[line] = item.Id;
        }

        // The items first: the document's lines point at them.
        await items.SaveStagedAsync(ct);
        document.MatchLines(matched);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, DocumentCaptureService.EntityType, document.Id, before, JsonSerializer.Serialize(Matched(document))));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return made;
    }

    private static ItemDetails Details(ItemDetails shared, MakeProductsCommand command, MakeProduct product, NewProduct offer)
    {
        if (string.IsNullOrWhiteSpace(product.Name))
            throw new DomainException("document_products.name", $"Enter a name for the product on line {product.Line}.");
        if (product.Cost is < 0m)
            throw new DomainException("document_products.cost", $"{product.Name}: a cost can't be below zero.");
        if (product.PerUnit is <= 0m)
            throw new DomainException("document_products.per_unit", $"{product.Name}: enter how many are in one {offer.Unit}, or leave it blank.");
        var each = product.PerUnit is { } n && n != 1m && offer.Unit is not null ? n : (decimal?)null;
        var cost = decimal.Round((product.Cost ?? 0m) / (each ?? 1m), 4, MidpointRounding.AwayFromZero);
        var barcode = Blank(product.Barcode);
        var onCase = each is not null && barcode is not null && IsCaseCode(barcode);
        return shared with
        {
            Name = product.Name.Trim(),
            Description = offer.Description,
            PurchaseCost = cost,
            Rate = command.MarkupPercent is { } markup ? decimal.Round(cost * (1m + (markup / 100m)), 2, MidpointRounding.AwayFromZero) : 0m,
            Barcode = onCase ? null : barcode,
            // Bought by the case and nobody said how many are in one: the case is what's counted.
            Unit = offer.Unit is not null && each is null ? offer.Unit : Blank(command.Unit),
            Units = each is { } size ? [new ItemUnit(offer.Unit!, size, null, onCase ? barcode : null)] : null,
        };
    }

    /// <summary>
    /// Whether a code is printed on a case rather than on what's in it: 14 digits that don't start with 0, which GS1 keeps for
    /// packs of a product (9 is for goods sold by weight).
    /// </summary>
    public static bool IsCaseCode(string barcode)
    {
        ArgumentNullException.ThrowIfNull(barcode);
        return barcode.Length == 14 && Barcodes.IsRetail(barcode) && barcode[0] is >= '1' and <= '8';
    }

    private async Task<CapturedDocument> OpenAsync(Guid id, CancellationToken ct)
    {
        var document = await store.GetDocumentAsync(id, ct) ?? throw new EntityNotFoundException(DocumentCaptureService.EntityType, id);
        if (document.Status != CapturedDocumentStatus.New)
            throw new DomainException("document.done", "This document has already been dealt with.");
        if (!DocumentKinds.IsFromVendor(document.Kind))
            throw new DomainException("document_products.kind", "Products are made from a vendor's documents.");
        return document;
    }

    /// <summary>What tells one product of the document from another: its barcode, else the vendor's code, else its words.</summary>
    private static string? What(CapturedDocumentLine line) =>
        Blank(line.Barcode) is { } barcode ? "b" + Barcodes.Key(barcode)
        : Blank(line.Sku) is { } code ? "c" + DocumentItemCode.Normalize(code)
        : Blank(line.Description) is { } words ? "d" + words.ToUpperInvariant() : null;

    private static object Matched(CapturedDocument document) => new { document.FileName, Items = document.Lines.Where(l => l.ItemId is not null).Select(l => new { l.LineNumber, l.ItemId }) };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Cut(string text, int length) => text.Trim() is var t && t.Length <= length ? t : TextCleaning.Cut(t, length).Trim();
}
