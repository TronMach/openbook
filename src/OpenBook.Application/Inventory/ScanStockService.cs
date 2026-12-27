using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Inventory;

/// <param name="PlaceId">The warehouse counted; the warehouse or bin goods leave. Null is the default warehouse, and for a move "not chosen yet".</param>
/// <param name="ToPlaceId">Where moved goods go, when it's known already.</param>
/// <param name="Category">Counting only the products in this category.</param>
public sealed record StartStockScanCommand(ScanPurpose Purpose, Guid? PlaceId = null, Guid? ToPlaceId = null, string? Category = null);

/// <param name="Several">Products to choose from when more than one has the code; nothing was added.</param>
/// <param name="Place">The place set, when the code was a place's label.</param>
public sealed record StockScanAnswer(IReadOnlyList<CodeMatch> Several, string? Place = null);

/// <param name="Seen">How many entries the session had when the person checked it: more since then has to be looked at first.</param>
/// <param name="AccountId">For a count or goods taken out: null for "Inventory Shrinkage".</param>
/// <param name="Reason">Why goods were taken out.</param>
/// <param name="SetToNone">For a count: products nobody scanned that are to be set to none, each with what the books held when the person chose it.</param>
public sealed record FinishStockScanCommand(DateOnly Date, int Seen, Guid? AccountId = null, string? Reason = null, IReadOnlyDictionary<Guid, decimal>? SetToNone = null);

/// <summary>One product of a session, in base units. What the books hold is only worked out for checking.</summary>
/// <param name="Books">For a count, what the warehouse held in the books when the product was last scanned; otherwise what's in the books at the place now.</param>
/// <param name="Moved">Counting: stock was recorded in or out since the product was first scanned.</param>
/// <param name="Adjusted">Counting: its quantity was adjusted since it was last scanned (another count, say), so this count would correct it twice.</param>
/// <param name="Bins">Counting: the places in the warehouse the books have it, when there's more than one.</param>
/// <param name="UnitValue">About what one is worth.</param>
public sealed record StockScanRow(Item Item, decimal Scanned, decimal Books, bool Moved, bool Adjusted, IReadOnlyList<string> Bins, decimal UnitValue)
{
    /// <summary>Counting: found (above zero) or missing.</summary>
    public decimal Difference => Scanned - Books;

    public decimal Value => decimal.Round(Difference * UnitValue, 2, MidpointRounding.AwayFromZero);
}

/// <summary>A product the books have in the counted warehouse that nobody scanned.</summary>
public sealed record UnscannedItem(Item Item, decimal Held, decimal Value);

/// <param name="From">The warehouse counted, or where goods leave; null until a move's is chosen.</param>
/// <param name="Unscanned">Only for checking a count.</param>
/// <param name="TrackedLeftOut">Products with lot or serial numbers in the counted area, which a scanned count leaves alone.</param>
public sealed record StockScanView(
    ScanSession Session, string? From, string? To, IReadOnlyList<StockScanRow> Rows, IReadOnlyList<UnknownCode> Unknown, int Entries, ScanEntry? Last,
    IReadOnlyList<UnscannedItem> Unscanned, int TrackedLeftOut)
{
    public StockScanRow? RowOf(Guid? itemId) => itemId is { } id ? Rows.FirstOrDefault(r => r.Item.Id == id) : null;
}

/// <summary>A session in a list.</summary>
public sealed record StockScanSummary(ScanSession Session, string? From, string? To, int Entries);

/// <summary>
/// Counting stock, moving it and taking out what's damaged or used, by scanning (L25 I4). Scans collect in a
/// <see cref="ScanSession"/> and change nothing; finishing one makes a single inventory adjustment or stock transfer
/// through the service a typed form uses, so nothing here writes stock or journal lines itself.
/// </summary>
public sealed class ScanStockService(
    IScanStore store, ScanSessions sessions, IInventoryStore inventory, ISalesStore sales, ItemService items, WarehouseService warehouses,
    InventoryAdjustmentService adjustments, StockTransferService transfers, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    /// <summary>Whether this service, not <see cref="ScanReceivingService"/>, looks after sessions of the purpose.</summary>
    public static bool Handles(ScanPurpose purpose) => purpose is ScanPurpose.Count or ScanPurpose.Move or ScanPurpose.TakeOut;

    /// <summary>What's being counted, moved or taken out, newest first.</summary>
    public async Task<IReadOnlyList<StockScanSummary>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<StockScanSummary>();
        var name = await warehouses.NamerAsync(ct);
        foreach (var session in (await store.ListActiveAsync(ct)).Where(s => Handles(s.Purpose)))
            list.Add(new StockScanSummary(session, From(session, name), To(session, name), await store.CountEntriesAsync(session.Id, ct)));
        return list;
    }

    /// <summary>
    /// Starts a session. A count of the same warehouse and category that's going on is joined instead: two counts of the
    /// same shelf would each correct the books.
    /// </summary>
    public async Task<ScanSession> StartAsync(StartStockScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Handles(command.Purpose))
            throw new DomainException("scan.purpose_required", "Choose what you're scanning for.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var from = command.PlaceId is { } fromId ? (await PlaceAsync(fromId, ct)).Place : (StockPlace?)null;
        ScanSession session;
        if (command.Purpose == ScanPurpose.Count)
        {
            if (from?.BinId is not null)
                throw new DomainException("scan.count_warehouse", "A count is of a whole warehouse. Choose the warehouse.");
            var category = string.IsNullOrWhiteSpace(command.Category) ? null : command.Category.Trim();
            if ((await store.ListActiveAsync(ct)).FirstOrDefault(s => s.Purpose == ScanPurpose.Count && s.WarehouseId == from?.WarehouseId
                    && string.Equals(s.Category, category, StringComparison.OrdinalIgnoreCase)) is { } going)
                return going;
            session = ScanSession.StartCounting(Guid.CreateVersion7(), from?.WarehouseId, category, user.Actor, clock.UtcNow);
        }
        else
        {
            session = ScanSession.StartTaking(Guid.CreateVersion7(), command.Purpose, command.Purpose == ScanPurpose.TakeOut ? from ?? StockPlace.Default : from, user.Actor, clock.UtcNow);
            if (command.ToPlaceId is { } toId)
                session.MoveTo((await PlaceAsync(toId, ct)).Place);
        }

        store.Add(session);
        store.Add(sessions.Audit(AuditAction.Created, session, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    /// <param name="lastId">The entry to answer about: the scan just made.</param>
    /// <param name="check">Works out what the books hold, for checking before finishing. Someone counting isn't shown it.</param>
    public async Task<StockScanView?> GetAsync(Guid id, Guid? lastId = null, bool check = false, CancellationToken ct = default) =>
        await store.GetAsync(id, ct) is { } session && Handles(session.Purpose) ? await ViewAsync(session, lastId, check, ct) : null;

    /// <summary>
    /// Adds a scan. A place's label says where goods leave or go instead. A code no product has is kept, for someone to
    /// settle; when several products have it, nothing is added and they're returned to choose from.
    /// </summary>
    public async Task<StockScanAnswer> AddAsync(Guid sessionId, AddScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Quantity <= 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity above zero.");
        // In turn with finishing the session, so nothing is added to one that's just been finished.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await sessions.AlreadyAddedAsync(sessionId, command.Id, ct))
            return new StockScanAnswer([]);
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        if (PlaceCodes.Is(command.Code))
        {
            var place = (await PlacesAsync(ct)).FirstOrDefault(p => string.Equals(p.Code, command.Code.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainException("scan.place_unknown", "That label is for a warehouse or bin that isn't in use here.");
            await ScanPlaceAsync(session, place, ct);
            await turn.CommitAsync(ct);
            return new StockScanAnswer([], place.Name);
        }

        if (session.Purpose == ScanPurpose.Move && !session.FromChosen)
            throw new DomainException("scan.from_first", "First scan the label of the bin or warehouse the goods leave, or choose it below.");
        var found = await sessions.FindAsync(command, ct);
        if (found.Count > 1)
            return new StockScanAnswer(found);
        if (found.Count == 1)
            EnsureTakes(session, found[0].Item);
        await sessions.AddAsync(sessionId, command, found.Count == 1 ? found[0] : null, ct);
        await turn.CommitAsync(ct);
        return new StockScanAnswer([]);
    }

    /// <summary>
    /// A count typed over what's been scanned of a product, in base units. <paramref name="was"/> is what the person saw: only
    /// the difference is added, so scans made meanwhile on another phone still count. In a count, the same number again says
    /// the product was looked at again now.
    /// </summary>
    public async Task ChangeCountAsync(Guid sessionId, Guid entryId, Guid itemId, decimal was, decimal now, CancellationToken ct = default)
    {
        if (now < 0m)
            throw new DomainException("scan.quantity_invalid", "Enter a quantity of zero or more.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await sessions.AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        if (now == was && session.Purpose != ScanPurpose.Count)
            return;
        var item = await items.GetAsync(itemId, ct) ?? throw new EntityNotFoundException("item", itemId);
        EnsureTakes(session, item);
        var scanned = (await ViewAsync(session, null, check: false, ct)).RowOf(itemId)?.Scanned ?? 0m;
        if (scanned + now - was < 0m)
            throw new DomainException("scan.below_zero", $"The count of {item.Name} has changed since. Look at it again, then correct it.");
        await sessions.AddAsync(now == was
            ? ScanEntry.Again(entryId, sessionId, ScanSessions.Typed, itemId, user.Actor, clock.UtcNow)
            : ScanEntry.Create(entryId, sessionId, ScanSessions.Typed, itemId, null, 1m, now - was, user.Actor, clock.UtcNow), ct);
        await turn.CommitAsync(ct);
    }

    public async Task RemoveUnknownAsync(Guid sessionId, Guid entryId, string code, CancellationToken ct = default)
    {
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if (await sessions.AlreadyAddedAsync(sessionId, entryId, ct))
            return;
        var session = await SessionAsync(sessionId, ct);
        session.EnsureScanning();
        await sessions.RemoveUnknownAsync(session, entryId, code, (await ViewAsync(session, null, check: false, ct)).Unknown, ct);
        await turn.CommitAsync(ct);
    }

    /// <summary>Chooses where goods leave and go without scanning a label; null leaves one as it is.</summary>
    public Task SetPlacesAsync(Guid id, Guid? fromId, Guid? toId, CancellationToken ct = default) => sessions.ChangeAsync(id, Handles, async session =>
    {
        var from = fromId is { } f ? (await PlaceAsync(f, ct)).Place : (StockPlace?)null;
        var to = toId is { } t ? (await PlaceAsync(t, ct)).Place : (StockPlace?)null;
        session.SetPlaces(from, to);
    }, ct);

    public Task DropAsync(Guid id, CancellationToken ct = default) => sessions.ChangeAsync(id, Handles, session =>
    {
        session.Drop(user.Actor, clock.UtcNow);
        return Task.CompletedTask;
    }, ct);

    /// <summary>
    /// Makes the one adjustment or transfer, all or nothing. The turn is begun before the session is read, so two people
    /// can't finish it twice. A count that matches the books makes nothing (<see cref="ScanSession.MadeId"/> stays null).
    /// </summary>
    public async Task<ScanSession> FinishAsync(Guid id, FinishStockScanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Date > Today)
            throw new DomainException("scan.date_future", "Enter today's date or an earlier one.");
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var session = await SessionAsync(id, ct);
        session.EnsureActive();
        var view = await ViewAsync(session, null, check: true, ct);
        if (view.Entries != command.Seen)
            throw Changed();
        if (view.Unknown.Count > 0)
            throw new DomainException("scan.unknown_left", $"No product has the barcode {view.Unknown[0].Code}. Put it on a product, or take it off the list.");
        var made = session.Purpose switch
        {
            ScanPurpose.Count => await CountAsync(session, view, command, ct),
            ScanPurpose.Move => await MoveAsync(session, view, command, ct),
            _ => await TakeOutAsync(session, view, command, ct),
        };

        var before = ScanSessions.Snapshot(session);
        session.FinishStock(made, user.Actor, clock.UtcNow);
        store.Add(sessions.Audit(AuditAction.Updated, session, before, view.Rows.Select(r => new { ItemId = r.Item.Id, r.Scanned })));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return session;
    }

    private async Task<Guid?> CountAsync(ScanSession session, StockScanView view, FinishStockScanCommand command, CancellationToken ct)
    {
        var none = command.SetToNone ?? new Dictionary<Guid, decimal>();
        if (view.Rows.Count == 0 && none.Count == 0)
            throw new DomainException("scan.empty", "Nothing has been counted yet.");
        if (view.Rows.FirstOrDefault(r => r.Adjusted) is { } twice)
            throw new DomainException("scan.adjusted_since", $"The quantity of {twice.Item.Name} was adjusted after it was scanned here, so this count would correct it twice. Go back, count it again and choose Set.");
        var changes = view.Rows.Select(r => (ItemId: r.Item.Id, Change: r.Difference)).ToList();
        var unscanned = view.Unscanned.ToDictionary(u => u.Item.Id);
        foreach (var (itemId, seen) in none)
        {
            if (!unscanned.TryGetValue(itemId, out var left) || left.Held != seen)
                throw Changed();
            changes.Add((itemId, -left.Held));
        }

        return (await adjustments.RecordCountAsync(command.Date, new StockPlace(session.WarehouseId, null), changes, command.AccountId, "Scanned count", ct))?.Id;
    }

    private async Task<Guid?> MoveAsync(ScanSession session, StockScanView view, FinishStockScanCommand command, CancellationToken ct)
    {
        if (!session.FromChosen || !session.ToChosen)
            throw new DomainException("scan.places_required", session.FromChosen ? "Scan the label of the place the goods go to, or choose it." : "Scan the label of the place the goods leave, or choose it.");
        if (view.Rows.Count == 0)
            throw new DomainException("scan.empty", "Nothing has been scanned yet.");
        return (await transfers.CreateAsync(new CreateStockTransferCommand(command.Date,
            [.. view.Rows.Select(r => new StockTransferLineDraft(r.Item.Id, r.Scanned, session.From, session.To))], "Scanned"), ct)).Id;
    }

    private async Task<Guid?> TakeOutAsync(ScanSession session, StockScanView view, FinishStockScanCommand command, CancellationToken ct)
    {
        if (view.Rows.Count == 0)
            throw new DomainException("scan.empty", "Nothing has been scanned yet.");
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw new DomainException("scan.reason_required", "Say why these are taken out of stock, such as damaged or used in the office.");
        return (await adjustments.CreateAsync(new CreateInventoryAdjustmentCommand(command.Date,
            [.. view.Rows.Select(r => new InventoryAdjustmentLineDraft(r.Item.Id, -r.Scanned, null, session.From))], command.AccountId, "Scanned", command.Reason.Trim()), ct)).Id;
    }

    // ---- What's been scanned ----

    private async Task<StockScanView> ViewAsync(ScanSession session, Guid? lastId, bool check, CancellationToken ct)
    {
        var entries = await store.ListEntriesAsync(session.Id, ct);
        var (counted, unknown) = await sessions.TallyAsync(entries, item => Refusal(session, item) is null, ct);
        var name = await warehouses.NamerAsync(ct);
        var scanned = counted.Where(c => c.Value.Quantity != 0m).ToDictionary(c => c.Key, c => c.Value);
        var last = lastId is null ? null : entries.FirstOrDefault(e => e.Id == lastId);
        var rows = new List<StockScanRow>();
        var unscanned = new List<UnscannedItem>();
        var tracked = 0;
        if (!check || !session.IsActive)
        {
            rows.AddRange((await sales.GetItemsAsync([.. scanned.Keys], ct)).Values.Select(i => new StockScanRow(i, scanned[i.Id].Quantity, 0m, false, false, [], 0m)));
        }
        else
        {
            var today = Today;
            var counting = session.Purpose == ScanPurpose.Count;
            var all = (await sales.ListItemsAsync(ct)).Where(i => i.IsInventory).ToList();
            var movements = (await inventory.ListMovementsAsync(null, ct)).Where(m => m.Date <= today).ToLookup(m => m.ItemId);
            foreach (var item in all)
            {
                var (quantity, cost) = (movements[item.Id].Sum(m => m.Quantity), movements[item.Id].Sum(m => m.Cost));
                var worth = quantity > 0m && cost > 0m ? cost / quantity : item.PurchaseCost;
                var here = movements[item.Id].Where(m => m.Place.WarehouseId == session.WarehouseId && (counting || m.Place.BinId == session.BinId)).ToList();
                var held = here.Sum(m => m.Quantity);
                if (scanned.TryGetValue(item.Id, out var tally))
                {
                    var bins = here.GroupBy(m => m.Place).Select(g => (g.Key, Left: g.Sum(m => m.Quantity))).Where(b => b.Left != 0m).ToList();
                    rows.Add(new StockScanRow(item, tally.Quantity,
                        // Selling goes on during a count: it's compared with what the books held when the product was last scanned.
                        counting ? here.Where(m => m.CreatedAt <= tally.Last).Sum(m => m.Quantity) : held,
                        counting && here.Exists(m => m.Quantity != 0m && m.CreatedAt > tally.First),
                        counting && here.Exists(m => m.Quantity != 0m && m.CreatedAt > tally.Last && m.SourceType == InventorySources.Adjustment),
                        counting && bins.Count > 1 ? [.. bins.Select(b => name(b.Key)).Order(StringComparer.CurrentCultureIgnoreCase)] : [], worth));
                }
                else if (counting && held != 0m && item.IsActive && InCategory(session, item))
                {
                    if (item.Tracking == ItemTracking.None)
                        unscanned.Add(new UnscannedItem(item, held, decimal.Round(held * worth, 2, MidpointRounding.AwayFromZero)));
                    else
                        tracked++;
                }
            }
        }

        // The last scanned on top while scanning; by name for checking.
        rows = check ? [.. rows.OrderBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase)] : [.. rows.OrderByDescending(r => scanned[r.Item.Id].Last)];
        return new StockScanView(session, From(session, name), To(session, name), rows, unknown, entries.Count, last,
            [.. unscanned.OrderBy(u => u.Item.Name, StringComparer.CurrentCultureIgnoreCase)], tracked);
    }

    // ---- Places ----

    /// <summary>Every warehouse and bin in use, by name.</summary>
    public async Task<IReadOnlyList<NamedPlace>> PlacesAsync(CancellationToken ct = default)
    {
        var bins = await warehouses.BinsAsync(ct: ct);
        return [.. (await warehouses.ListAsync(ct: ct)).SelectMany(w => bins.Where(b => b.WarehouseId == w.Id)
            .Select(b => new NamedPlace(b.Id, new StockPlace(w.Key, b.Id), $"{w.Name} · {b.Name}"))
            .Prepend(new NamedPlace(w.Id, new StockPlace(w.Key, null), w.Name)))];
    }

    private async Task<NamedPlace> PlaceAsync(Guid id, CancellationToken ct) =>
        (await PlacesAsync(ct)).FirstOrDefault(p => p.Id == id) ?? throw new DomainException("scan.place_unknown", "Choose a warehouse or bin that's in use.");

    private async Task ScanPlaceAsync(ScanSession session, NamedPlace place, CancellationToken ct)
    {
        if (session.Purpose == ScanPurpose.Count)
            throw new DomainException("scan.place_in_count", $"That's the label of {place.Name}. A count takes products: everything in the warehouse is counted together, whichever bin it's in.");
        var before = ScanSessions.Snapshot(session);
        // The place the goods leave comes first; once something is scanned from there, the next place is where it goes.
        var leaving = session.Purpose == ScanPurpose.TakeOut || !session.FromChosen || await store.CountEntriesAsync(session.Id, ct) == 0;
        session.SetPlaces(leaving ? place.Place : null, leaving ? null : place.Place);
        store.Add(sessions.Audit(AuditAction.Updated, session, before));
        await store.SaveChangesAsync(ct);
    }

    private static string? From(ScanSession session, Func<StockPlace, string> name) => session.FromChosen ? name(session.From) : null;

    private static string? To(ScanSession session, Func<StockPlace, string> name) => session.ToChosen ? name(session.To) : null;

    // ---- Small steps ----

    private DateOnly Today => CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);

    private static bool InCategory(ScanSession session, Item item) => session.Category is null || string.Equals(session.Category, item.Category, StringComparison.OrdinalIgnoreCase);

    private static void EnsureTakes(ScanSession session, Item item)
    {
        if (Refusal(session, item) is { } refusal)
            throw refusal;
    }

    private static DomainException? Refusal(ScanSession session, Item item) =>
        !item.IsInventory ? new DomainException("scan.not_stocked", $"OpenBook doesn't keep stock of {item.Name}.")
        : !item.IsActive ? new DomainException("inventory.item_inactive", $"{item.Name} is inactive.")
        : item.Tracking != ItemTracking.None ? new DomainException("scan.tracked", $"{item.Name} has lot or serial numbers, which a scan doesn't say yet. {(session.Purpose == ScanPurpose.Move ? "Move it with Transfer stock" : "Use Adjust quantities")}, lot by lot.")
        : !InCategory(session, item) ? new DomainException("scan.other_category", $"{item.Name} isn't in {session.Category}, which is all this count is for.")
        : null;

    private static DomainException Changed() => new("scan.changed", "Something has changed since you opened this page. Check it again, then finish.");

    private Task<ScanSession> SessionAsync(Guid id, CancellationToken ct) => sessions.RequiredAsync(id, Handles, ct);
}
