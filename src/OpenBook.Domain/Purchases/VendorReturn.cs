using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Domain.Purchases;

/// <summary>What's asked to go on a vendor return: an item, how many (in <paramref name="Unit"/>, null for the base unit) and the cost of one.</summary>
public sealed record VendorReturnLineDraft(Guid ItemId, decimal Quantity, decimal Cost, string? Description = null, string? Unit = null, decimal? UnitFactor = null, bool DropShip = false);

/// <summary>A line of a vendor return: an item at the cost it's credited at.</summary>
public sealed class VendorReturnLine
{
    private VendorReturnLine() { }

    public int LineNumber { get; private set; }
    public Guid ItemId { get; private set; }
    public string? Description { get; private set; }

    /// <summary>In <see cref="UnitName"/>'s units when the line has one, as is <see cref="Cost"/>.</summary>
    public decimal Quantity { get; private set; }

    public decimal Cost { get; private set; }
    public decimal Amount { get; private set; }
    public string? UnitName { get; private set; }
    public decimal UnitFactor { get; private set; } = 1m;

    /// <summary>Goods the vendor shipped straight to a customer (L17 W4): they go back from the customer, not from stock.</summary>
    public bool DropShip { get; private set; }

    public decimal BaseQuantity => UnitFactor == 1m ? Quantity : Quantity * UnitFactor;

    internal static VendorReturnLine Create(int lineNumber, VendorReturnLineDraft draft, Item item)
    {
        if (!item.IsInventory)
            throw new DomainException("vendorreturn.item_type", $"Line {lineNumber}: {item.Name} isn't an inventory product, so there's no stock to send back.");
        if (item.IsAssembly && draft.DropShip)
            throw new DomainException("bill.drop_ship_item", $"{item.Name} is an assembly, built here, so it can't be drop shipped.");
        if (item.Tracking != Inventory.ItemTracking.None && !draft.DropShip)
            throw new DomainException("vendorcredit.tracked_item", $"{item.Name} is tracked by lot or serial number. Send it back with a quantity adjustment naming them, and credit the amount on a category line.");
        var quantity = SalesLine.ValidQuantity(draft.Quantity);
        if (quantity <= 0m)
            throw new DomainException("vendorreturn.quantity", $"Line {lineNumber}: the quantity must be more than zero.");
        var cost = SalesLine.ValidRate(draft.Cost);
        if (cost < 0m)
            throw new DomainException("vendorreturn.cost", $"Line {lineNumber}: the cost can't be below zero.");
        var (unit, factor) = draft.UnitFactor is { } given && !string.IsNullOrWhiteSpace(draft.Unit) ? (draft.Unit.Trim(), given) : item.UnitFor(draft.Unit);
        if (factor <= 0m)
            throw new DomainException("vendorreturn.unit", $"Line {lineNumber}: the unit's size must be more than zero.");
        if (factor != 1m && decimal.Round(quantity * factor, SalesLine.Precision) != quantity * factor)
            throw new DomainException("sales.unit_quantity_precision", $"Line {lineNumber}: {quantity:0.####} {unit} is more than four decimals of {item.Unit ?? "base units"}.");
        return new VendorReturnLine
        {
            LineNumber = lineNumber,
            ItemId = item.Id,
            Description = Text.Optional(draft.Description, 1000, "bill.description_too_long", "Description") ?? item.Name,
            Quantity = quantity,
            Cost = cost,
            Amount = decimal.Round(quantity * cost, 2, MidpointRounding.AwayFromZero),
            UnitName = factor == 1m ? null : unit,
            UnitFactor = factor == 1m ? 1m : factor,
            DropShip = draft.DropShip,
        };
    }
}

/// <summary>
/// Goods going back to a vendor (L17 W5): the vendor's return authorization number, why, the restocking fee they charge,
/// and the lines at cost. It posts nothing itself; each vendor credit made when goods are shipped back says which of its
/// lines (and how much of each) went (<see cref="VendorCredit.ReturnLines"/>).
/// </summary>
public sealed class VendorReturn
{
    public const string EntityType = "vendor_return";

    private readonly List<VendorReturnLine> _lines = [];

    private VendorReturn() => (Number, Reason) = (string.Empty, string.Empty);

    public Guid Id { get; private set; }
    public string Number { get; private set; }
    public Guid VendorId { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>The bill the goods were bought on; null when made on its own.</summary>
    public Guid? BillId { get; private set; }

    /// <summary>The vendor's return authorization number.</summary>
    public string? VendorReference { get; private set; }

    public string Reason { get; private set; }
    public string? Memo { get; private set; }

    /// <summary>What the vendor keeps back from the goods credited, as a percentage; 0 for none.</summary>
    public decimal RestockingFeePercent { get; private set; }

    /// <summary>Where the goods leave from; null for the default warehouse.</summary>
    public Guid? WarehouseId { get; private set; }

    public ReturnStatus Status { get; private set; }
    public decimal Total { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<VendorReturnLine> Lines => _lines;

    public static VendorReturn Create(Guid id, string number, DateTimeOffset createdAt) => new()
    {
        Id = id,
        Number = NormalizeNumber(number),
        Status = ReturnStatus.Open,
        CreatedAt = createdAt.ToUniversalTime(),
    };

    /// <summary>Replaces its contents; only while it's open and nothing has gone back (the service checks that).</summary>
    public void Update(
        Guid vendorId, DateOnly date, Guid? billId, IReadOnlyList<VendorReturnLineDraft> lines, IReadOnlyDictionary<Guid, Item> items,
        string? vendorReference, string reason, string? memo, decimal restockingFeePercent, Guid? warehouseId)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(items);
        if (Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {Number} is {Status.ToString().ToLowerInvariant()}.");
        if (lines.Count == 0)
            throw new DomainException("return.no_items", "Add at least one product being sent back.");
        if (restockingFeePercent < 0m || restockingFeePercent > ReturnAuthorization.MaxFeePercent || decimal.Round(restockingFeePercent, 2) != restockingFeePercent)
            throw new DomainException("return.fee_percent", $"Enter a restocking fee from 0 to {ReturnAuthorization.MaxFeePercent}%, with at most 2 decimals.");
        var built = lines.Select((d, i) => VendorReturnLine.Create(i + 1, d, items.GetValueOrDefault(d.ItemId) ?? throw new EntityNotFoundException("item", d.ItemId))).ToList();

        VendorId = vendorId;
        Date = date;
        BillId = billId == Guid.Empty ? null : billId;
        VendorReference = Text.Optional(vendorReference, 30, "vendorreturn.reference_too_long", "Vendor's RA number");
        Reason = Text.Optional(reason, 500, "return.reason_too_long", "Reason")
            ?? throw new DomainException("return.reason_required", "Say why the goods are going back.");
        Memo = Text.Optional(memo, 1000, "return.memo_too_long", "Message");
        RestockingFeePercent = restockingFeePercent;
        WarehouseId = warehouseId == Guid.Empty ? null : warehouseId;
        _lines.Clear();
        _lines.AddRange(built);
        Total = built.Sum(l => l.Amount);
    }

    public void Close()
    {
        if (Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {Number} is {Status.ToString().ToLowerInvariant()}.");
        Status = ReturnStatus.Closed;
    }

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
}
