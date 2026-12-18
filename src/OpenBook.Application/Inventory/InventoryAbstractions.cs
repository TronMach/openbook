using OpenBook.Application.Accounts;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Inventory;

namespace OpenBook.Application.Inventory;

/// <summary>Stock movements and adjustments. Changes become visible only after <see cref="SaveChangesAsync"/>.</summary>
public interface IInventoryStore
{
    /// <summary>Untracked; every item when <paramref name="itemId"/> is null. Includes movements added but not yet saved.</summary>
    Task<IReadOnlyList<InventoryMovement>> ListMovementsAsync(Guid? itemId, CancellationToken ct);

    /// <summary>The quantities moved at a warehouse (null = the default), or one of its bins: they sum to what's there.</summary>
    Task<IReadOnlyList<decimal>> ListQuantitiesAtAsync(Guid? warehouseId, Guid? binId, CancellationToken ct);

    Task<IReadOnlyList<InventoryMovement>> ListMovementsForSourceAsync(string sourceType, Guid sourceId, CancellationToken ct);

    /// <summary>Movements dated in the range from documents of these source types (unsaved ones too), for reports of a period.</summary>
    Task<IReadOnlyList<InventoryMovement>> ListMovementsDatedAsync(DateOnly fromDate, DateOnly toDate, IReadOnlyCollection<string> sourceTypes, CancellationToken ct);

    /// <summary>Whether the item has ever moved stock.</summary>
    Task<bool> HasMovementsAsync(Guid itemId, CancellationToken ct);

    Task<IReadOnlyList<InventoryAdjustment>> ListAdjustmentsAsync(CancellationToken ct);

    /// <summary>Each movement's item, quantity and cost, unsaved ones included, for totals without reading whole movements.</summary>
    Task<IReadOnlyList<(Guid ItemId, decimal Quantity, decimal Cost)>> ListStockRowsAsync(DateOnly? asOf, CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<InventoryAdjustment?> GetAdjustmentAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<AssemblyBuild>> ListBuildsAsync(CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<AssemblyBuild?> GetBuildAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<LandedCost>> ListLandedCostsAsync(CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<LandedCost?> GetLandedCostAsync(Guid id, CancellationToken ct);

    void Add(InventoryMovement movement);
    void Add(InventoryAdjustment adjustment);
    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<Warehouse>> ListWarehousesAsync(CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<Bin>> ListBinsAsync(CancellationToken ct);

    Task<IReadOnlyList<StockTransfer>> ListTransfersAsync(CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<StockTransfer?> GetTransferAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked; every item's when <paramref name="itemId"/> is null.</summary>
    Task<IReadOnlyList<LotDetail>> ListLotDetailsAsync(Guid? itemId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<PendingBuild>> ListPendingBuildsAsync(CancellationToken ct);

    Task<PendingBuild?> GetPendingBuildAsync(Guid id, CancellationToken ct);

    void Add(PendingBuild pending);
    void Add(LotDetail detail);
    void Add(Warehouse warehouse);
    void Add(Bin bin);
    void Add(StockTransfer transfer);
    void Add(AssemblyBuild build);
    void Add(LandedCost landedCost);
    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>The default accounts inventory posts to, created (and saved) on first use like A/R and A/P.</summary>
public sealed class InventoryAccounts(AccountService accounts)
{
    public const string AssetName = "Inventory Asset";
    public const string CostName = "Cost of Goods Sold";
    public const string ShrinkageName = "Inventory Shrinkage";
    public const string LandedCostName = "Landed Cost Clearing";

    public Task<Account> GetOrCreateAssetAsync(CancellationToken ct = default) =>
        GetOrCreateAsync(AssetName, AccountType.OtherCurrentAsset, "The cost of inventory on hand.", ct);

    public Task<Account> GetOrCreateCostAsync(CancellationToken ct = default) =>
        GetOrCreateAsync(CostName, AccountType.CostOfGoodsSold, "The FIFO cost of inventory sold.", ct);

    public Task<Account> GetOrCreateShrinkageAsync(CancellationToken ct = default) =>
        GetOrCreateAsync(ShrinkageName, AccountType.CostOfGoodsSold, "Inventory lost, damaged or found in counts.", ct);

    public Task<Account> GetOrCreateOpeningEquityAsync(CancellationToken ct = default) =>
        GetOrCreateAsync(Ledger.OpeningBalanceService.EquityAccountName, AccountType.Equity,
            "Balances brought in when the books were started; move them to owner's equity once confirmed.", ct);

    public Task<Account> GetOrCreateLandedCostAsync(CancellationToken ct = default) =>
        GetOrCreateAsync(LandedCostName, AccountType.OtherCurrentAsset, "Freight, duty and other costs of bringing stock in, until they're spread over the stock.", ct);

    /// <summary>
    /// The first active account of the type with the name; else the first of the type for the asset and cost accounts; else
    /// a new one. Starting stock always goes to Opening Balance Equity, never to another equity account standing in for it
    /// (decided 2026-12-08: the adjustment form names it, and the usability pilot's starting stock had gone to Owner's Equity).
    /// </summary>
    private async Task<Account> GetOrCreateAsync(string name, AccountType type, string description, CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        var active = chart.Ordered(includeInactive: false).Select(x => x.Account).Where(a => a.Type == type).ToList();
        var existing = active.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (name is ShrinkageName or LandedCostName or Ledger.OpeningBalanceService.EquityAccountName ? null : active.FirstOrDefault(a => name != AssetName || a.Name.Contains("inventory", StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
            return existing;
        var free = chart.FindByFullName(name) is null ? name : $"{name} ({type.Describe()})";
        return await accounts.CreateAsync(new CreateAccountCommand(free, type, Description: description), ct);
    }
}
