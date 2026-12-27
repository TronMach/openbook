using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <summary>What was scanned of one lot, or one serial number, of a product, in base units.</summary>
/// <param name="Number">Null for what was scanned without one.</param>
/// <param name="ExpiresOn">The date on its labels, the soonest when they differ.</param>
public sealed record ScannedLot(string? Number, decimal Quantity, DateTimeOffset First, DateTimeOffset Last, DateOnly? ExpiresOn);

/// <summary>What was scanned of one product, in base units.</summary>
/// <param name="Units">The units it was scanned in, with their sizes.</param>
/// <param name="First">When it was first scanned, and last scanned or typed.</param>
internal sealed record Tallied(decimal Quantity, HashSet<(string? Name, decimal Factor)> Units, DateTimeOffset First, DateTimeOffset Last, List<(ScanEntry Entry, decimal Quantity)> Scans)
{
    /// <summary>Lot by lot (or serial by serial), in the order first scanned; nothing for a product tracked by neither.</summary>
    public IReadOnlyList<ScannedLot> Lots(ItemTracking tracking) => tracking == ItemTracking.None ? [] :
        [.. Scans.GroupBy(s => s.Entry.NumberFor(tracking) ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => new ScannedLot(g.Key.Length == 0 ? null : g.Key, g.Sum(s => s.Quantity), g.Min(s => s.Entry.At), g.Max(s => s.Entry.At), g.Min(s => s.Entry.ExpiresOn)))
            .OrderBy(l => l.First)];
}

/// <summary>A product goes by lot or serial number, and the code scanned doesn't say which: it has to be asked.</summary>
public sealed class ScanLotNeededException(CodeMatch match, string code)
    : DomainException("scan.lot_needed", match.Item.Tracking == ItemTracking.Serial
        ? $"{match.Item.Name} goes by serial number. Scan or type the number on this one."
        : $"{match.Item.Name} goes by lot. Scan or type the lot number on it.")
{
    public CodeMatch Match { get; } = match;

    /// <summary>The product's code, as it was read.</summary>
    public string Scanned { get; } = code;
}

/// <summary>What every kind of scanning session (L25) does alike: finding one, adding entries once, adding them up, and its audit records.</summary>
public sealed class ScanSessions(IScanStore store, ItemService items, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string EntityType = "scan_session";

    /// <summary>What a typed count is kept under, since no code was scanned for it.</summary>
    internal const string Typed = "typed";

    public Task<ScanSession?> GetAsync(Guid id, CancellationToken ct = default) => store.GetAsync(id, ct);

    /// <summary>The session, when it's for one of these purposes.</summary>
    internal async Task<ScanSession> RequiredAsync(Guid id, Func<ScanPurpose, bool> purpose, CancellationToken ct) =>
        await store.GetAsync(id, ct) is { } session && purpose(session.Purpose) ? session : throw new EntityNotFoundException(EntityType, id);

    internal async Task<bool> AlreadyAddedAsync(Guid sessionId, Guid entryId, CancellationToken ct) =>
        await store.GetEntryAsync(entryId, ct) is { } entry
        && (entry.SessionId == sessionId ? true : throw new DomainException("scan.id_used", "That scan belongs to another list."));

    /// <summary>What the code says, with the one product chosen when several have it.</summary>
    internal async Task<CodeReading> ReadAsync(AddScanCommand command, CancellationToken ct)
    {
        var reading = await items.ReadCodeAsync(command.Code, ct);
        if (command.ItemId is not { } itemId)
            return reading;
        var chosen = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
        var (unit, factor) = chosen.UnitFor(command.Unit);
        return reading with { Found = [new CodeMatch(chosen, unit, factor, reading.Code)] };
    }

    /// <summary>
    /// The entry a scan makes. A product that goes by lot or serial number needs its number, from the label or typed
    /// (<see cref="ScanLotNeededException"/>), unless <paramref name="lotOptional"/> and the person said they don't have it.
    /// </summary>
    /// <param name="match">Null when no product has the code: what the label says is kept for when one does.</param>
    internal async Task<ScanEntry> EntryAsync(ScanSession session, AddScanCommand command, CodeReading reading, CodeMatch? match, bool lotOptional, CancellationToken ct)
    {
        var label = reading.Label;
        if (label is { Product: null })
            throw new DomainException("scan.lot_alone", "That code holds a lot or serial number, not a product. Scan the product's barcode first; you're then asked for the number.");
        // When it was scanned, by the server's clock: a phone without a connection sends it later (never from before the list was started).
        var now = clock.UtcNow;
        var at = command.At is { } then ? then < session.StartedAt ? session.StartedAt : then > now ? now : then : now;
        if (match is null)
        {
            if (label?.Weight is not null)
                throw new DomainException("scan.weight_unknown", $"No product has the barcode {reading.Code} yet. Put it on a product, then scan this label again, so its weight counts.");
            // How many are inside is in single ones, and a scan nothing knew counts in the unit the code turns out to be on.
            if (label is { Count: not null, Contents: false })
                throw new DomainException("scan.weight_unknown", $"No product has the barcode {reading.Code} yet. Put it on a product, then scan this label again, so the count on it is right.");
            return ScanEntry.Create(command.Id, session.Id, reading.Code, null, null, 1m, command.Quantity * (label?.Count ?? 1m), user.Actor, at, label?.Lot, label?.Serial, label?.ExpiresOn);
        }

        var (unit, factor, each) = reading.Counts(match);
        var quantity = command.Quantity * each;
        var tracking = match.Item.Tracking;
        if (tracking == ItemTracking.None)
            return ScanEntry.Create(command.Id, session.Id, reading.Code, match.Item.Id, unit, factor, quantity, user.Actor, at);

        var number = await NumberAsync(command, match, ct) ?? label?.NumberFor(tracking);
        if (string.IsNullOrWhiteSpace(number))
            return lotOptional && command.WithoutLot
                ? ScanEntry.Create(command.Id, session.Id, reading.Code, match.Item.Id, unit, factor, quantity, user.Actor, at, expiresOn: label?.ExpiresOn)
                : throw new ScanLotNeededException(match, command.Code);
        number = LotText.One(number, tracking, match.Item.Name);
        // The product again, or the next one, scanned into the box that asks for this one's number.
        if (command.Lot is not null && await items.FindCodeAsync(number, ct) is [var other, ..] && (other.Item.Id == match.Item.Id || Barcodes.IsRetail(number)))
            throw new DomainException("scan.lot_is_product", $"{number} is the barcode of {other.Item.Name}, not a {(tracking == ItemTracking.Lot ? "lot" : "serial")} number. {match.Item.Name} wasn't added: scan it again.");
        if (tracking == ItemTracking.Serial)
        {
            if (quantity * factor != 1m)
                throw new DomainException("scan.serial_one", $"{match.Item.Name} goes by serial number, one for each. This code is for {quantity * factor:0.####} of them: scan each one's own.");
            if ((await store.ListEntriesAsync(session.Id, ct)).Where(e => e.ItemId == match.Item.Id && string.Equals(e.Serial, number, StringComparison.OrdinalIgnoreCase)).Sum(e => e.BaseQuantity) > 0m)
                throw new DomainException("scan.serial_twice", $"{match.Item.Name} {number} is on the list already.");
        }

        return ScanEntry.Create(command.Id, session.Id, reading.Code, match.Item.Id, unit, factor, quantity, user.Actor, at,
            tracking == ItemTracking.Lot ? number : null, tracking == ItemTracking.Serial ? number : null, label?.ExpiresOn);
    }

    /// <summary>The same lot or serial number; blank and null both say there's none.</summary>
    internal static bool SameNumber(string? a, string? b) => string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>A number typed or scanned when asked for it; it may be a label of its own ("(10)A-1").</summary>
    private async Task<string?> NumberAsync(AddScanCommand command, CodeMatch match, CancellationToken ct)
    {
        var typed = command.Lot;
        if (string.IsNullOrWhiteSpace(typed))
            return null;
        if (Gs1.Read(typed, CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone)) is not { } label)
            return typed;
        // The next carton's label: its lot isn't this product's.
        if (label.Product is { } product && (await items.FindCodeAsync(product, ct)).All(f => f.Item.Id != match.Item.Id))
            throw new DomainException("scan.lot_is_product", $"That's the label of another product, or its barcode ({product}) isn't on {match.Item.Name} yet. {match.Item.Name} wasn't added: scan it again.");
        return label.NumberFor(match.Item.Tracking) ?? throw new ScanLotNeededException(match, command.Code);
    }

    /// <summary>A correction to what was scanned of a product, of one lot or serial number when it goes by them. The same number again only says when.</summary>
    internal ScanEntry Correction(ScanSession session, Guid entryId, Item item, string? unit, decimal factor, decimal was, decimal now, string? number)
    {
        number = item.Tracking == ItemTracking.None || string.IsNullOrWhiteSpace(number) ? null : LotText.One(number, item.Tracking, item.Name);
        if (item.Tracking == ItemTracking.Serial && number is not null && now * factor is not (0m or 1m))
            throw new DomainException("scan.serial_one", $"{item.Name} goes by serial number: there's one of {number}, or none.");
        var (lot, serial) = item.Tracking == ItemTracking.Lot ? (number, (string?)null) : (null, number);
        return now == was ? ScanEntry.Again(entryId, session.Id, Typed, item.Id, user.Actor, clock.UtcNow, lot, serial)
            : ScanEntry.Create(entryId, session.Id, Typed, item.Id, unit, factor, now - was, user.Actor, clock.UtcNow, lot, serial);
    }

    internal async Task AddAsync(ScanEntry entry, CancellationToken ct)
    {
        if (await store.CountEntriesAsync(entry.SessionId, ct) >= ScanEntry.MaxEntries)
            throw new DomainException("scan.too_many", string.Create(CultureInfo.CurrentCulture, $"One list takes up to {ScanEntry.MaxEntries:#,0} scans. Finish this one and start another."));
        store.Add(entry);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Takes a code no product has off the session.</summary>
    internal async Task RemoveUnknownAsync(ScanSession session, Guid entryId, string code, IReadOnlyList<UnknownCode> unknown, CancellationToken ct)
    {
        var found = unknown.FirstOrDefault(u => string.Equals(u.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainException("scan.code_settled", "That code isn't on the list any more.");
        // Lot by lot: a product given the code later is counted by them.
        var id = entryId;
        foreach (var lot in (await store.ListEntriesAsync(session.Id, ct)).Where(e => e.ItemId is null && string.Equals(e.Code, found.Code, StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => (Lot: e.Lot?.ToUpperInvariant(), Serial: e.Serial?.ToUpperInvariant())).Where(g => g.Sum(e => e.Quantity) != 0m).ToList())
        {
            await AddAsync(ScanEntry.Create(id, session.Id, found.Code, null, null, 1m, -lot.Sum(e => e.Quantity), user.Actor, clock.UtcNow, lot.First().Lot, lot.First().Serial), ct);
            id = Guid.CreateVersion7();
        }
    }

    /// <summary>Base units by product. A code nothing had when it was scanned counts for the product that has it now, when <paramref name="takes"/> says it may.</summary>
    internal async Task<(Dictionary<Guid, Tallied> Counted, List<UnknownCode> Unknown)> TallyAsync(IReadOnlyList<ScanEntry> entries, Func<Item, bool> takes, CancellationToken ct)
    {
        var counted = new Dictionary<Guid, Tallied>();
        void Count(Guid itemId, string? unit, decimal factor, ScanEntry entry)
        {
            var so = counted.GetValueOrDefault(itemId) ?? new Tallied(0m, [], entry.At, entry.At, []);
            so.Units.Add((unit, factor));
            so.Scans.Add((entry, entry.Quantity * factor));
            counted[itemId] = so with { Quantity = so.Quantity + entry.Quantity * factor, First = entry.At < so.First ? entry.At : so.First, Last = entry.At > so.Last ? entry.At : so.Last };
        }

        foreach (var entry in entries.Where(e => e.ItemId is not null))
            Count(entry.ItemId!.Value, entry.Unit, entry.Factor, entry);
        var unknown = new List<UnknownCode>();
        foreach (var group in entries.Where(e => e.ItemId is null).GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase))
        {
            var quantity = group.Sum(e => e.Quantity);
            if (quantity == 0m)
                continue;
            var found = await items.FindCodeAsync(group.Key, ct);
            if (found is [var match] && takes(match.Item))
                foreach (var entry in group)
                    Count(match.Item.Id, match.Unit, match.Factor, entry);
            else
                unknown.Add(new UnknownCode(group.Key, quantity, found.Count > 1));
        }

        return (counted, unknown);
    }

    /// <summary>Changes a session and records it, in a turn.</summary>
    internal async Task ChangeAsync(Guid id, Func<ScanPurpose, bool> purpose, Func<ScanSession, Task> change, CancellationToken ct)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var session = await RequiredAsync(id, purpose, ct);
        var before = Snapshot(session);
        await change(session);
        store.Add(Audit(AuditAction.Updated, session, before));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
    }

    internal AuditRecord Audit(AuditAction action, ScanSession session, string? before, object? scanned = null) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, session.Id, before, Snapshot(session, scanned));

    internal static string Snapshot(ScanSession s, object? scanned = null) => JsonSerializer.Serialize(new
    {
        Purpose = s.Purpose.ToString(),
        Status = s.Status.ToString(),
        s.PurchaseOrderId,
        s.SalesOrderId,
        s.DocumentId,
        s.VendorId,
        s.WarehouseId,
        s.BinId,
        s.ToWarehouseId,
        s.ToBinId,
        s.Category,
        s.MadeOrderId,
        s.MadeId,
        Scanned = scanned,
    });
}
