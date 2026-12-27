using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <summary>What was scanned of one product, in base units.</summary>
/// <param name="Units">The units it was scanned in, with their sizes.</param>
/// <param name="First">When it was first scanned, and last scanned or typed.</param>
internal sealed record Tallied(decimal Quantity, HashSet<(string? Name, decimal Factor)> Units, DateTimeOffset First, DateTimeOffset Last);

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

    /// <summary>The products with the code, or the one chosen from several.</summary>
    internal async Task<IReadOnlyList<CodeMatch>> FindAsync(AddScanCommand command, CancellationToken ct)
    {
        if (command.ItemId is not { } itemId)
            return await items.FindCodeAsync(command.Code, ct);
        var chosen = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
        var (unit, factor) = chosen.UnitFor(command.Unit);
        return [new CodeMatch(chosen, unit, factor, command.Code)];
    }

    internal Task AddAsync(Guid sessionId, AddScanCommand command, CodeMatch? match, CancellationToken ct) =>
        AddAsync(ScanEntry.Create(command.Id, sessionId, command.Code, match?.Item.Id, match?.Unit, match?.Factor ?? 1m, command.Quantity, user.Actor, clock.UtcNow), ct);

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
        await AddAsync(ScanEntry.Create(entryId, session.Id, found.Code, null, null, 1m, -found.Quantity, user.Actor, clock.UtcNow), ct);
    }

    /// <summary>Base units by product. A code nothing had when it was scanned counts for the product that has it now, when <paramref name="takes"/> says it may.</summary>
    internal async Task<(Dictionary<Guid, Tallied> Counted, List<UnknownCode> Unknown)> TallyAsync(IReadOnlyList<ScanEntry> entries, Func<Item, bool> takes, CancellationToken ct)
    {
        var counted = new Dictionary<Guid, Tallied>();
        void Count(Guid itemId, string? unit, decimal factor, decimal quantity, DateTimeOffset first, DateTimeOffset last)
        {
            var so = counted.GetValueOrDefault(itemId) ?? new Tallied(0m, [], first, last);
            so.Units.Add((unit, factor));
            counted[itemId] = so with { Quantity = so.Quantity + quantity * factor, First = first < so.First ? first : so.First, Last = last > so.Last ? last : so.Last };
        }

        foreach (var entry in entries.Where(e => e.ItemId is not null))
            Count(entry.ItemId!.Value, entry.Unit, entry.Factor, entry.Quantity, entry.At, entry.At);
        var unknown = new List<UnknownCode>();
        foreach (var group in entries.Where(e => e.ItemId is null).GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase))
        {
            var quantity = group.Sum(e => e.Quantity);
            if (quantity == 0m)
                continue;
            var found = await items.FindCodeAsync(group.Key, ct);
            if (found is [var match] && takes(match.Item))
                Count(match.Item.Id, match.Unit, match.Factor, quantity, group.Min(e => e.At), group.Max(e => e.At));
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
