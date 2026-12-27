using OpenBook.Domain.Common;

namespace OpenBook.Domain.Inventory;

/// <summary>What a scanning session is for (L25): chosen before anything is scanned.</summary>
public enum ScanPurpose
{
    /// <summary>Goods arriving from a vendor.</summary>
    Receive,

    /// <summary>Counting what's in a warehouse (L25 I4).</summary>
    Count,

    /// <summary>Moving goods from one bin or warehouse to another.</summary>
    Move,

    /// <summary>Goods damaged, used or thrown away.</summary>
    TakeOut,

    /// <summary>Picking a sales order's goods off the shelves (L25 I5).</summary>
    Pick,
}

public enum ScanSessionStatus
{
    /// <summary>Being scanned.</summary>
    Open,

    /// <summary>Scanned, and waiting for someone who may finish it.</summary>
    Ready,

    /// <summary>Finished: what was scanned is in the books or on an order.</summary>
    Done,

    /// <summary>Given up; nothing came of it.</summary>
    Dropped,
}

/// <summary>
/// A session of scanning (L25 I2): what's scanned is collected here and changes nothing until a person finishes it,
/// through the same service a typed form uses. What was scanned is in <see cref="ScanEntry"/>, on their own so several
/// phones can add to one session at once.
/// </summary>
public sealed class ScanSession
{
    /// <summary>How long a dropped session is kept.</summary>
    public static readonly TimeSpan DroppedKept = TimeSpan.FromDays(30);

    private ScanSession() => StartedBy = string.Empty;

    public Guid Id { get; private set; }
    public ScanPurpose Purpose { get; private set; }
    public ScanSessionStatus Status { get; private set; }

    /// <summary>The purchase order the goods were ordered on; null when they came without one.</summary>
    public Guid? PurchaseOrderId { get; private set; }

    /// <summary>The sales order being picked.</summary>
    public Guid? SalesOrderId { get; private set; }

    /// <summary>The packing slip in the document inbox it was started from; marked done when the session is finished.</summary>
    public Guid? DocumentId { get; private set; }

    /// <summary>Whose goods are arriving; null for the other purposes.</summary>
    public Guid? VendorId { get; private set; }

    /// <summary>Where arriving goods go when there's no order to say so, the warehouse counted or picked in, or where goods leave; null for the default warehouse.</summary>
    public Guid? WarehouseId { get; private set; }

    /// <summary>The bin goods leave; null when they aren't in one.</summary>
    public Guid? BinId { get; private set; }

    /// <summary>Whether it's known where goods leave: a null <see cref="WarehouseId"/> is the default warehouse, not "unknown".</summary>
    public bool FromChosen { get; private set; }

    /// <summary>Where moved goods go, once <see cref="ToChosen"/>.</summary>
    public Guid? ToWarehouseId { get; private set; }
    public Guid? ToBinId { get; private set; }
    public bool ToChosen { get; private set; }

    /// <summary>The one category being counted; null for everything.</summary>
    public string? Category { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }
    public string StartedBy { get; private set; }

    /// <summary>When it was finished or dropped, and by whom.</summary>
    public DateTimeOffset? EndedAt { get; private set; }
    public string? EndedBy { get; private set; }

    /// <summary>The order made for what wasn't on <see cref="PurchaseOrderId"/>, or for everything when there was none.</summary>
    public Guid? MadeOrderId { get; private set; }

    /// <summary>The adjustment, transfer or (for a picked order) invoice it was finished into; null for a count that matched the books.</summary>
    public Guid? MadeId { get; private set; }

    public StockPlace From => new(WarehouseId, BinId);
    public StockPlace To => new(ToWarehouseId, ToBinId);

    public bool IsActive => Status is ScanSessionStatus.Open or ScanSessionStatus.Ready;

    public static ScanSession StartReceiving(Guid id, Guid vendorId, Guid? purchaseOrderId, Guid? documentId, Guid? warehouseId, string by, DateTimeOffset now) => new()
    {
        Id = id,
        Purpose = ScanPurpose.Receive,
        Status = ScanSessionStatus.Open,
        VendorId = vendorId,
        PurchaseOrderId = purchaseOrderId,
        DocumentId = documentId,
        WarehouseId = warehouseId == Guid.Empty ? null : warehouseId,
        StartedBy = by,
        StartedAt = now.ToUniversalTime(),
    };

    public static ScanSession StartCounting(Guid id, Guid? warehouseId, string? category, string by, DateTimeOffset now) => new()
    {
        Id = id,
        Purpose = ScanPurpose.Count,
        WarehouseId = warehouseId,
        FromChosen = true,
        Category = Text.Optional(category, 100, "scan.category_too_long", "Category"),
        StartedBy = by,
        StartedAt = now.ToUniversalTime(),
    };

    /// <summary>Moving goods or taking them out; <paramref name="from"/> is null until it's known where they leave.</summary>
    public static ScanSession StartTaking(Guid id, ScanPurpose purpose, StockPlace? from, string by, DateTimeOffset now) => new()
    {
        Id = id,
        Purpose = purpose,
        WarehouseId = from?.WarehouseId,
        BinId = from?.BinId,
        FromChosen = from is not null,
        StartedBy = by,
        StartedAt = now.ToUniversalTime(),
    };

    public static ScanSession StartPicking(Guid id, Guid salesOrderId, Guid? warehouseId, string by, DateTimeOffset now) => new()
    {
        Id = id,
        Purpose = ScanPurpose.Pick,
        SalesOrderId = salesOrderId,
        WarehouseId = warehouseId,
        FromChosen = true,
        StartedBy = by,
        StartedAt = now.ToUniversalTime(),
    };

    public void MoveTo(StockPlace place) => SetPlaces(null, place);

    /// <summary>Where goods leave and go; null leaves one as it is.</summary>
    public void SetPlaces(StockPlace? from, StockPlace? to)
    {
        EnsureActive();
        if (Purpose is ScanPurpose.Receive or ScanPurpose.Count or ScanPurpose.Pick || (to is not null && Purpose != ScanPurpose.Move))
            throw new DomainException("scan.no_place", "Places are only chosen for goods that are moved or taken out.");
        var (leaves, goes) = (from ?? (FromChosen ? From : (StockPlace?)null), to ?? (ToChosen ? To : (StockPlace?)null));
        if (leaves is { } a && goes is { } b && a == b)
            throw new DomainException("transfer.same_place", "The goods are already there. Choose a different warehouse or bin.");
        if (from is { } f)
            (WarehouseId, BinId, FromChosen) = (f.WarehouseId, f.BinId, true);
        if (to is { } t)
            (ToWarehouseId, ToBinId, ToChosen) = (t.WarehouseId, t.BinId, true);
    }

    /// <summary>The packing slip that came with goods already being scanned.</summary>
    public void WithSlip(Guid documentId)
    {
        EnsureActive();
        DocumentId ??= documentId;
    }

    private string Noun => Purpose switch { ScanPurpose.Receive => "delivery", ScanPurpose.Count => "count", ScanPurpose.Move => "move", ScanPurpose.Pick => "pick", _ => "list" };

    public void EnsureScanning()
    {
        EnsureActive();
        if (Status == ScanSessionStatus.Ready)
            throw new DomainException("scan.ready", $"This {Noun} is marked ready{(Purpose == ScanPurpose.Pick ? "" : " to check")}. Choose Go on scanning to add to it.");
    }

    public void EnsureActive()
    {
        if (Status == ScanSessionStatus.Done)
            throw new DomainException("scan.done", $"This {Noun} has already been finished.");
        if (Status == ScanSessionStatus.Dropped)
            throw new DomainException("scan.dropped", $"This {Noun} was dropped.");
    }

    public void MarkReady()
    {
        EnsureScanning();
        Status = ScanSessionStatus.Ready;
    }

    public void GoOn()
    {
        EnsureActive();
        Status = ScanSessionStatus.Open;
    }

    public void Finish(Guid? madeOrderId, string by, DateTimeOffset now)
    {
        EnsureActive();
        MadeOrderId = madeOrderId;
        End(ScanSessionStatus.Done, by, now);
    }

    public void FinishStock(Guid? madeId, string by, DateTimeOffset now)
    {
        EnsureActive();
        MadeId = madeId;
        End(ScanSessionStatus.Done, by, now);
    }

    public void Drop(string by, DateTimeOffset now)
    {
        EnsureActive();
        End(ScanSessionStatus.Dropped, by, now);
    }

    private void End(ScanSessionStatus status, string by, DateTimeOffset now) => (Status, EndedBy, EndedAt) = (status, by, now.ToUniversalTime());
}

/// <summary>
/// One scan, or a typed correction to what was scanned. Only ever added: a correction is another entry with the
/// difference, so two phones never write over each other.
/// </summary>
public sealed class ScanEntry
{
    /// <summary>The most one entry may count, in the unit scanned.</summary>
    public const decimal MaxQuantity = 1_000_000m;

    /// <summary>The most entries in one session.</summary>
    public const int MaxEntries = 5000;

    private ScanEntry() => Code = By = string.Empty;

    /// <summary>Made by the device that scanned, so sending a scan again adds nothing.</summary>
    public Guid Id { get; private set; }

    public Guid SessionId { get; private set; }

    /// <summary>The code as it was read.</summary>
    public string Code { get; private set; }

    /// <summary>Null when no product had the code; it counts for the product that has it by the time someone looks.</summary>
    public Guid? ItemId { get; private set; }

    /// <summary>The unit the code is on, and its size when scanned; null and 1 for a single one.</summary>
    public string? Unit { get; private set; }

    public decimal Factor { get; private set; } = 1m;

    /// <summary>How many of <see cref="Unit"/>; below zero on a correction.</summary>
    public decimal Quantity { get; private set; }

    public string By { get; private set; }
    public DateTimeOffset At { get; private set; }

    public decimal BaseQuantity => Quantity * Factor;

    /// <summary>The lot and serial number on the label or typed for it, as they were when nobody knew yet which of the two the product goes by.</summary>
    public string? Lot { get; private set; }
    public string? Serial { get; private set; }

    /// <summary>The expiry date on the label.</summary>
    public DateOnly? ExpiresOn { get; private set; }

    /// <summary>Which of a product's goods it counts, for one tracked this way.</summary>
    public string? NumberFor(ItemTracking tracking) => tracking switch { ItemTracking.Lot => Lot, ItemTracking.Serial => Serial, _ => null };

    /// <summary>A count looked at again and found the same: it says nothing new but when.</summary>
    public static ScanEntry Again(Guid id, Guid sessionId, string code, Guid itemId, string by, DateTimeOffset now, string? lot = null, string? serial = null)
    {
        var entry = Create(id, sessionId, code, itemId, null, 1m, 1m, by, now, lot, serial);
        entry.Quantity = 0m;
        return entry;
    }

    public static ScanEntry Create(
        Guid id, Guid sessionId, string code, Guid? itemId, string? unit, decimal factor, decimal quantity, string by, DateTimeOffset now,
        string? lot = null, string? serial = null, DateOnly? expiresOn = null)
    {
        if (id == Guid.Empty)
            throw new DomainException("scan.id_required", "Give the scan an id of its own.");
        var read = Text.Optional(code, 50, "scan.code_too_long", "Barcode") ?? throw new DomainException("scan.code_required", "Scan or type a barcode.");
        if (quantity == 0m || Math.Abs(quantity) > MaxQuantity || decimal.Round(quantity, 4) != quantity || decimal.Round(quantity * factor, 4) != quantity * factor)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity up to 1,000,000 with up to 4 decimals.");
        return new ScanEntry
        {
            Id = id,
            SessionId = sessionId,
            Code = read,
            ItemId = itemId,
            Unit = unit,
            Factor = factor,
            Quantity = quantity,
            By = by,
            At = now.ToUniversalTime(),
            Lot = Text.Optional(lot, LotText.MaxLotLength, "lot.too_long", "Lot number"),
            Serial = Text.Optional(serial, LotText.MaxLotLength, "lot.too_long", "Serial number"),
            ExpiresOn = expiresOn,
        };
    }
}
