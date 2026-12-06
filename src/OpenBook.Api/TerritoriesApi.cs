using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;

namespace OpenBook.Api;

/// <param name="Customers">Customers in it by their own choice, among those the caller reaches; sub-customers without one of their own also go with it.</param>
/// <param name="WorkerIds">The people (workers) covering it.</param>
public sealed record TerritoryResponse(Guid Id, string Name, bool IsActive, int Customers, IReadOnlyList<Guid> WorkerIds)
{
    public static TerritoryResponse From(TerritoryOverview t) =>
        new(t.Territory.Id, t.Territory.Name, t.Territory.IsActive, t.Customers, t.People.Select(w => w.Id).ToList());
}

/// <param name="IsActive">Null keeps it as it is; a new territory is active.</param>
public sealed record TerritoryRequest(string Name, bool? IsActive = null);

/// <summary>Customers to put in a territory (from wherever they were) and to take out of it (to none).</summary>
public sealed record TerritoryCustomersRequest(IReadOnlyList<Guid>? Add, IReadOnlyList<Guid>? Remove);

/// <param name="TerritoryId">Null for none (a sub-customer then goes with its parent's).</param>
public sealed record CustomerTerritoryRequest(Guid? TerritoryId);

/// <param name="TerritoryId">The customer's own territory; null for none.</param>
/// <param name="EffectiveTerritoryId">The one it goes with: its own, else the nearest up the tree.</param>
public sealed record CustomerTerritoryResponse(Guid CustomerId, Guid? TerritoryId, Guid? EffectiveTerritoryId);

/// <summary>Every territory the person covers: what's left out is taken away.</summary>
public sealed record WorkerTerritoriesRequest(IReadOnlyList<Guid>? TerritoryIds);

/// <summary>
/// Sales territories (L22 S7): <c>/api/sales/territories</c> (accountant in sales to change, as <c>AccessRules</c> says),
/// a customer's territory and the territories a person covers (<c>/api/projects/workers/{id}/territories</c>,
/// accountant in projects). Someone limited to their own customers can read them but never hand them out (<c>territory.locked</c>).
/// </summary>
public static class TerritoriesApi
{
    public static void MapTerritoriesApi(this RouteGroupBuilder api)
    {
        var territories = api.MapGroup("/sales/territories");
        territories.MapGet("", async (bool? includeInactive, TerritoryService s, CancellationToken ct) =>
            (await s.OverviewAsync(includeInactive ?? false, ct)).Select(TerritoryResponse.From));
        territories.MapGet("/{id:guid}", async (Guid id, TerritoryService s, CancellationToken ct) =>
            await OneAsync(s, id, ct) is { } t ? Results.Ok(t) : Results.NotFound());
        territories.MapPost("", async (TerritoryRequest r, TerritoryService s, CancellationToken ct) =>
        {
            var territory = await s.CreateAsync(r.Name, ct);
            if (r.IsActive == false)
                await s.UpdateAsync(territory.Id, territory.Name, false, ct);
            return Results.Created($"/api/sales/territories/{territory.Id}", await OneAsync(s, territory.Id, ct));
        });
        territories.MapPut("/{id:guid}", async (Guid id, TerritoryRequest r, TerritoryService s, CancellationToken ct) =>
        {
            var current = await s.GetAsync(id, ct) ?? throw new EntityNotFoundException(TerritoryService.EntityType, id);
            await s.UpdateAsync(id, r.Name, r.IsActive ?? current.IsActive, ct);
            return await OneAsync(s, id, ct);
        });
        territories.MapPost("/{id:guid}/customers", async (Guid id, TerritoryCustomersRequest r, TerritoryService s, CancellationToken ct) =>
            new { Changed = await s.SetCustomersAsync(id, r.Add ?? [], r.Remove ?? [], ct) });
        territories.MapGet("/customers/{customerId:guid}", async (Guid customerId, TerritoryService s, CustomerService customers, CancellationToken ct) =>
        {
            if (await customers.GetAsync(customerId, ct) is null)
                return Results.NotFound();
            var (own, effective) = await s.TerritoryOfAsync(customerId, ct);
            return Results.Ok(new CustomerTerritoryResponse(customerId, own, effective));
        });
        territories.MapPut("/customers/{customerId:guid}", async (Guid customerId, CustomerTerritoryRequest r, TerritoryService s, CancellationToken ct) =>
        {
            await s.SetCustomerTerritoryAsync(customerId, r.TerritoryId, ct);
            var (own, effective) = await s.TerritoryOfAsync(customerId, ct);
            return new CustomerTerritoryResponse(customerId, own, effective);
        });

        api.MapGet("/projects/workers/{id:guid}/territories", async (Guid id, TerritoryService s, OpenBook.Application.Projects.WorkerService workers, CancellationToken ct) =>
            await workers.GetAsync(id, ct) is null ? Results.NotFound() : Results.Ok(new { TerritoryIds = (await s.CoveredByAsync(id, ct)).ToList() }));
        api.MapPut("/projects/workers/{id:guid}/territories", async (Guid id, WorkerTerritoriesRequest r, TerritoryService s, CancellationToken ct) =>
            new { TerritoryIds = (await s.SetCoveredAsync(id, r.TerritoryIds ?? [], ct)).ToList() });
    }

    private static async Task<TerritoryResponse?> OneAsync(TerritoryService s, Guid id, CancellationToken ct) =>
        (await s.OverviewAsync(includeInactive: true, ct)).FirstOrDefault(t => t.Territory.Id == id) is { } t ? TerritoryResponse.From(t) : null;
}
