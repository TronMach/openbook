using OpenBook.Domain.Common;

namespace OpenBook.Domain.Sales;

public enum ReturnStatus
{
    /// <summary>Waiting for goods; some may have come back already.</summary>
    Open,

    /// <summary>Everything came back, or the rest won't.</summary>
    Closed,

    /// <summary>Called off before anything came back.</summary>
    Cancelled,
}

/// <summary>How much of one line of a return authorization (or vendor return) a credit memo (or vendor credit) took back.</summary>
public sealed record ReturnSourceLine(int LineNumber, decimal Quantity);

/// <summary>
/// A customer's return authorization (L17 W5): what they may send back, why, and at what credit. It posts nothing itself;
/// each credit memo made when goods arrive says which of its lines (and how much of each) came back
/// (<see cref="CreditMemo.ReturnLines"/>). Lines are item lines priced as they'll be credited.
/// </summary>
public sealed class ReturnAuthorization
{
    public const string EntityType = "return_authorization";
    public const decimal MaxFeePercent = 99.99m;

    private readonly List<SalesLine> _lines = [];

    private ReturnAuthorization() => (Number, Reason) = (string.Empty, string.Empty);

    public Guid Id { get; private set; }
    public string Number { get; private set; }
    public Guid CustomerId { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>The invoice the goods were sold on; null when made on its own.</summary>
    public Guid? InvoiceId { get; private set; }

    /// <summary>The customer's own return or purchase order number.</summary>
    public string? CustomerReference { get; private set; }

    public string Reason { get; private set; }

    /// <summary>Printed for the customer.</summary>
    public string? Memo { get; private set; }

    /// <summary>Kept back from the goods credited, as a percentage; 0 for none.</summary>
    public decimal RestockingFeePercent { get; private set; }

    /// <summary>The tax code the credit is taxed under; null for none.</summary>
    public Guid? TaxCodeId { get; private set; }

    public Guid? LocationId { get; private set; }

    /// <summary>Where returned goods go back into stock; null for the default warehouse.</summary>
    public Guid? WarehouseId { get; private set; }

    public ReturnStatus Status { get; private set; }
    public decimal Total { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<SalesLine> Lines => _lines;

    public static ReturnAuthorization Create(Guid id, string number, DateTimeOffset createdAt) => new()
    {
        Id = id,
        Number = NormalizeNumber(number),
        Status = ReturnStatus.Open,
        CreatedAt = createdAt.ToUniversalTime(),
    };

    /// <summary>Replaces its contents; only while it's open and nothing has come back (the service checks that).</summary>
    public void Update(
        Guid customerId, DateOnly date, Guid? invoiceId, IReadOnlyList<SalesLine> lines, string? customerReference, string reason, string? memo,
        decimal restockingFeePercent, Guid? taxCodeId, Guid? locationId, Guid? warehouseId)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {Number} is {Status.ToString().ToLowerInvariant()}.");
        if (lines.Any(l => l.Kind is not (SalesLineKind.Item or SalesLineKind.Note)))
            throw new DomainException("return.line_kind", "A return has product and service lines (and notes) only.");
        if (!lines.Any(l => l.Kind == SalesLineKind.Item && l.ItemId is not null))
            throw new DomainException("return.no_items", "Add at least one product or service being returned.");
        if (lines.Any(l => l.ItemId is not null && l.Quantity <= 0m))
            throw new DomainException("return.quantity", "Each line's quantity must be more than zero.");
        if (lines.Any(l => l.WriteOff))
            throw new DomainException("return.write_off_line", "Whether goods go back into stock is chosen when they come back.");
        if (restockingFeePercent < 0m || restockingFeePercent > MaxFeePercent || decimal.Round(restockingFeePercent, 2) != restockingFeePercent)
            throw new DomainException("return.fee_percent", $"Enter a restocking fee from 0 to {MaxFeePercent}%, with at most 2 decimals.");
        var total = lines.Sum(l => l.Amount);
        if (total < 0m)
            throw new DomainException("sales.total_not_positive", "The total can't be below zero.");

        CustomerId = customerId;
        Date = date;
        InvoiceId = invoiceId == Guid.Empty ? null : invoiceId;
        CustomerReference = Text.Optional(customerReference, 30, "return.reference_too_long", "Their reference");
        Reason = Text.Optional(reason, 500, "return.reason_too_long", "Reason")
            ?? throw new DomainException("return.reason_required", "Say why the goods are coming back.");
        Memo = Text.Optional(memo, 1000, "return.memo_too_long", "Message");
        RestockingFeePercent = restockingFeePercent;
        TaxCodeId = taxCodeId == Guid.Empty ? null : taxCodeId;
        LocationId = locationId == Guid.Empty ? null : locationId;
        WarehouseId = warehouseId == Guid.Empty ? null : warehouseId;
        _lines.Clear();
        _lines.AddRange(lines);
        Total = total;
    }

    /// <summary>Everything came back, or the rest won't.</summary>
    public void Close()
    {
        if (Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {Number} is {Status.ToString().ToLowerInvariant()}.");
        Status = ReturnStatus.Closed;
    }

    /// <summary>Open again after a credit memo made from it was voided.</summary>
    public void Reopen()
    {
        if (Status == ReturnStatus.Closed)
            Status = ReturnStatus.Open;
    }

    public void Cancel()
    {
        if (Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {Number} is {Status.ToString().ToLowerInvariant()}.");
        Status = ReturnStatus.Cancelled;
    }

    public static string NormalizeNumber(string? number) =>
        Text.Optional(number, 20, "return.number_too_long", "Return number")
        ?? throw new DomainException("return.number_required", "A return needs a number.");

    /// <summary>What's come back of each line so far, from the posted documents made from it.</summary>
    public static IReadOnlyDictionary<int, decimal> Returned(IEnumerable<IReadOnlyList<ReturnSourceLine>> documents) =>
        documents.SelectMany(d => d).GroupBy(l => l.LineNumber).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

    /// <summary>The restocking fee on goods credited: the percentage of <paramref name="goods"/>, rounded to the cent.</summary>
    public static decimal Fee(decimal goods, decimal percent) =>
        percent <= 0m || goods <= 0m ? 0m : decimal.Round(goods * percent / 100m, 2, MidpointRounding.AwayFromZero);
}
