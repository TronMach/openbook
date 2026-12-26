using OpenBook.Domain.Common;

namespace OpenBook.Domain.Inventory;

/// <summary>What a scanning session is for (L25): chosen before anything is scanned.</summary>
public enum ScanPurpose
{
    /// <summary>Goods arriving from a vendor.</summary>
    Receive,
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

    /// <summary>The packing slip in the document inbox it was started from; marked done when the session is finished.</summary>
    public Guid? DocumentId { get; private set; }

    public Guid VendorId { get; private set; }

    /// <summary>Where the goods go when there's no order to say so; null for the default warehouse.</summary>
    public Guid? WarehouseId { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }
    public string StartedBy { get; private set; }

    /// <summary>When it was finished or dropped, and by whom.</summary>
    public DateTimeOffset? EndedAt { get; private set; }
    public string? EndedBy { get; private set; }

    /// <summary>The order made for what wasn't on <see cref="PurchaseOrderId"/>, or for everything when there was none.</summary>
    public Guid? MadeOrderId { get; private set; }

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

    /// <summary>The packing slip that came with goods already being scanned.</summary>
    public void WithSlip(Guid documentId)
    {
        EnsureActive();
        DocumentId ??= documentId;
    }

    public void EnsureScanning()
    {
        EnsureActive();
        if (Status == ScanSessionStatus.Ready)
            throw new DomainException("scan.ready", "This delivery is marked ready to check. Choose Go on scanning to add to it.");
    }

    public void EnsureActive()
    {
        if (Status == ScanSessionStatus.Done)
            throw new DomainException("scan.done", "This delivery has already been finished.");
        if (Status == ScanSessionStatus.Dropped)
            throw new DomainException("scan.dropped", "This delivery's scanning was dropped.");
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

    public static ScanEntry Create(Guid id, Guid sessionId, string code, Guid? itemId, string? unit, decimal factor, decimal quantity, string by, DateTimeOffset now)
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
        };
    }
}
