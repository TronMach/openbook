using OpenBook.Domain.Common;

namespace OpenBook.Domain.Sales;

/// <summary>
/// A sales territory (L22 S7), for teams sharing customers: a customer belongs to at most one (a sub-customer without its
/// own goes with its parent's, <see cref="CustomerTree.Territory"/>), and a person (a worker) covers any number
/// (<see cref="TerritoryCover"/>). Someone whose permission set reaches only their own customers also reaches the
/// customers of the territories their linked person covers. Deactivated, never deleted.
/// </summary>
public sealed class Territory
{
    public const int MaxNameLength = 100;

    private Territory() => Name = string.Empty;

    public Guid Id { get; private set; }

    /// <summary>Unique, ignoring case.</summary>
    public string Name { get; private set; }

    public bool IsActive { get; private set; }

    public static Territory Create(string name)
    {
        var territory = new Territory { Id = Guid.CreateVersion7(), IsActive = true };
        territory.Rename(name);
        return territory;
    }

    public void Rename(string name) => Name = NormalizeName(name);

    public static string NormalizeName(string? name) =>
        Text.Optional(name, MaxNameLength, "territory.name_too_long", "Name")
        ?? throw new DomainException("territory.name_required", "Enter the territory's name.");

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;
}

/// <summary>A person (a worker) covering a territory: one row per person and territory.</summary>
public sealed class TerritoryCover
{
    private TerritoryCover() { }

    public TerritoryCover(Guid workerId, Guid territoryId)
    {
        WorkerId = workerId;
        TerritoryId = territoryId;
    }

    public Guid WorkerId { get; private set; }

    public Guid TerritoryId { get; private set; }
}
