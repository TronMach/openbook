using System.Globalization;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <summary>A code a phone without a connection can name, with the unit it's on (null: a single one) and how many that is.</summary>
public sealed record OfflineCode(string Code, string? Unit, decimal Factor);

/// <summary>A product as such a phone knows it. No prices, costs or quantities.</summary>
/// <param name="Tracking">None, Lot or Serial: whether a scan needs its number.</param>
public sealed record OfflineProduct(Guid Id, string Name, string? Unit, string Tracking, IReadOnlyList<OfflineCode> Codes);

/// <summary>A warehouse's or bin's label.</summary>
public sealed record OfflinePlace(string Code, string Name);

/// <summary>A list being scanned, which scans made without a connection can go on.</summary>
/// <param name="About">The vendor, order and so on, as its page says it.</param>
public sealed record OfflineScanSession(Guid Id, string Purpose, string About, DateTimeOffset StartedAt);

public sealed record OfflineScanLists(string? Me, IReadOnlyList<OfflineScanSession> Sessions, IReadOnlyList<OfflineProduct> Products, IReadOnlyList<OfflinePlace> Places);

/// <summary>A scan made without a connection.</summary>
/// <param name="Id">Made on the phone: the same one sent twice counts once.</param>
/// <param name="At">When, by the phone's clock.</param>
/// <param name="ItemId">The product chosen, when several have the code.</param>
public sealed record OfflineScan(Guid Id, Guid SessionId, string Code, DateTimeOffset At, decimal? Quantity = null, Guid? ItemId = null, string? Unit = null, string? Lot = null, bool WithoutLot = false);

/// <summary>A product to choose from, when several have the code.</summary>
public sealed record OfflineChoice(Guid ItemId, string? Unit, string Name);

/// <summary>What became of one.</summary>
/// <param name="Status">Added; Lot (its lot or serial number is needed); Choose (which product it is); or Refused.</param>
/// <param name="Code">Why it was refused, as the API's error codes.</param>
public sealed record OfflineScanOutcome(Guid Id, string Status, string? Code = null, string? Message = null, IReadOnlyList<OfflineChoice>? Choices = null);

/// <summary>
/// Scanning without a connection (L25 I6): what a phone keeps to name what it scans, and taking in what it scanned once
/// it's back. Each scan goes through the service its list belongs to, by the same rules as one made online. Lists are
/// started and finished with a connection.
/// </summary>
public sealed class ScanOfflineService(
    ScanSessions sessions, ScanReceivingService receiving, ScanStockService stock, ScanPickService picks, ItemService items, IUnitOfWork unitOfWork, IClock clock)
{
    /// <summary>The most scans in one request; a phone sends the rest in the next.</summary>
    public const int MaxScans = 200;

    public async Task<OfflineScanLists> ListsAsync(CancellationToken ct = default)
    {
        var going = new List<OfflineScanSession>();
        void Add(ScanSession session, string about)
        {
            if (session.Status == ScanSessionStatus.Open)
                going.Add(new OfflineScanSession(session.Id, session.Purpose.ToString(), about, session.StartedAt));
        }

        foreach (var one in await receiving.ListAsync(ct))
            Add(one.Session, one.OrderNumber is { } number ? $"{one.VendorName} · {number}" : one.VendorName);
        foreach (var one in await stock.ListAsync(ct))
            Add(one.Session, string.Join(" · ", new[] { one.From, one.To, one.Session.Category }.OfType<string>()));
        foreach (var one in await picks.ListAsync(ct))
            Add(one.Session, $"{one.Order.Number} · {one.CustomerName}");
        var products = (await items.ListAsync(includeInactive: false, ct))
            .Select(i => new OfflineProduct(i.Id, i.Name, i.Unit, i.Tracking.ToString(), [.. i.Codes.Select(c => new OfflineCode(c.Code, c.Unit, i.UnitFor(c.Unit).Factor))]))
            .Where(p => p.Codes.Count > 0).ToList();
        return new OfflineScanLists(null, going, products, [.. (await stock.PlacesAsync(ct)).Select(p => new OfflinePlace(p.Code, p.Name))]);
    }

    /// <summary>Adds scans in the order they were made. One that's refused doesn't hold up the others.</summary>
    /// <param name="deviceNow">What the phone's clock said as it sent them: its scans are put right by the difference with ours.</param>
    public async Task<IReadOnlyList<OfflineScanOutcome>> AddAsync(IReadOnlyList<OfflineScan> scans, DateTimeOffset deviceNow, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scans);
        if (scans.Count > MaxScans)
            throw new DomainException("scan.too_many_sent", string.Create(CultureInfo.CurrentCulture, $"Send up to {MaxScans} scans at a time."));
        var received = clock.UtcNow;
        var outcomes = new List<OfflineScanOutcome>(scans.Count);
        foreach (var scan in scans)
        {
            // Not "then + (ours - theirs)", which a wild clock could take past what a date can hold.
            var ago = deviceNow - scan.At;
            var at = ago <= TimeSpan.Zero || ago > received - DateTimeOffset.UnixEpoch ? received : received - ago;
            try
            {
                outcomes.Add(await AddAsync(scan, at, ct));
            }
            catch (ScanLotNeededException ex)
            {
                outcomes.Add(new OfflineScanOutcome(scan.Id, "Lot", ex.Code, ex.Message));
            }
            catch (DomainException ex) when (ex is not ConcurrencyConflictException)
            {
                outcomes.Add(new OfflineScanOutcome(scan.Id, "Refused", ex.Code, ex.Message));
                unitOfWork.DiscardPending();
            }
        }

        return outcomes;
    }

    private async Task<OfflineScanOutcome> AddAsync(OfflineScan scan, DateTimeOffset at, CancellationToken ct)
    {
        if (scan.Id == Guid.Empty)
            throw new DomainException("scan.id_required", "Give each scan an id of its own.");
        var command = new AddScanCommand(scan.Id, scan.Code ?? "", scan.Quantity ?? 1m, scan.ItemId, scan.Unit, scan.Lot, scan.WithoutLot, at);
        var session = await sessions.GetAsync(scan.SessionId, ct) ?? throw new EntityNotFoundException(ScanSessions.EntityType, scan.SessionId);
        IReadOnlyList<CodeMatch> several;
        if (ScanStockService.Handles(session.Purpose))
        {
            // Places have no entry to know a second sending by: the place it is already is no change.
            if (session.IsActive && PlaceCodes.Is(scan.Code) && (await stock.PlacesAsync(ct)).FirstOrDefault(p => string.Equals(p.Code, scan.Code!.Trim(), StringComparison.OrdinalIgnoreCase)) is { } place
                && (session.FromChosen && session.From == place.Place || session.ToChosen && session.To == place.Place))
                return new OfflineScanOutcome(scan.Id, "Added");
            several = (await stock.AddAsync(session.Id, command, ct)).Several;
        }
        else
        {
            several = session.Purpose == ScanPurpose.Pick ? await picks.AddAsync(session.Id, command, ct) : await receiving.AddAsync(session.Id, command, ct);
        }

        return several.Count == 0 ? new OfflineScanOutcome(scan.Id, "Added")
            : new OfflineScanOutcome(scan.Id, "Choose", "scan.several", $"More than one product has the barcode {scan.Code}.",
                [.. several.Select(m => new OfflineChoice(m.Item.Id, m.Unit, m.Item.Name))]);
    }
}
