using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>A quote or sales order waiting for approval of its prices, or sent back (L22 S6).</summary>
/// <param name="Kind"><see cref="EstimateKind"/> or <see cref="SalesOrderKind"/>, the audit entity types.</param>
public sealed record PriceApprovalItem(string Kind, Guid Id, string Number, Guid CustomerId, DateOnly Date, decimal Total, PriceApproval Approval,
    string? Reason, string? AskedBy, string? DecidedBy, string? Note)
{
    public const string EstimateKind = EstimateService.EntityType;
    public const string SalesOrderKind = SalesOrderService.EntityType;

    public static PriceApprovalItem Of(Estimate e) =>
        new(EstimateKind, e.Id, e.Number, e.CustomerId, e.Date, e.Total, e.Approval, e.ApprovalReason, e.ApprovalAskedBy, e.ApprovalDecidedBy, e.ApprovalNote);

    public static PriceApprovalItem Of(SalesOrder o) =>
        new(SalesOrderKind, o.Id, o.Number, o.CustomerId, o.Date, o.Total, o.Approval, o.ApprovalReason, o.ApprovalAskedBy, o.ApprovalDecidedBy, o.ApprovalNote);
}

/// <summary>
/// Approving the prices of quotes and sales orders saved past their maker's discount limit (L22 S6), or sending them back
/// with a note. The pages and API that call it need accountant level in sales (<c>AccessRules</c>); the person who saved
/// the prices can't decide on them, nor can anyone with a discount limit of their own.
/// </summary>
public sealed class PriceApprovalService(ISalesStore store, DiscountLimits limits, IClock clock, ICurrentUser user, IRecordVersions versions)
{
    /// <summary>Waiting first, then sent back; oldest first within each.</summary>
    public async Task<IReadOnlyList<PriceApprovalItem>> ListAsync(CancellationToken ct = default) =>
        [.. (await store.ListEstimatesAwaitingApprovalAsync(ct)).Select(PriceApprovalItem.Of)
            .Concat((await store.ListSalesOrdersAwaitingApprovalAsync(ct)).Select(PriceApprovalItem.Of))
            .OrderBy(i => i.Approval == PriceApproval.Pending ? 0 : 1).ThenBy(i => i.Date).ThenBy(i => i.Number, StringComparer.Ordinal)];

    /// <summary>Quotes and orders the current person saved that were sent back to them.</summary>
    public async Task<IReadOnlyList<PriceApprovalItem>> SentBackToMeAsync(CancellationToken ct = default) =>
        [.. (await ListAsync(ct)).Where(i => i.Approval == PriceApproval.SentBack && string.Equals(i.AskedBy, user.Actor, StringComparison.OrdinalIgnoreCase))];

    public Task<Estimate> ApproveEstimateAsync(Guid id, string? note, CancellationToken ct = default) => ApproveEstimateAsync(id, note, null, ct);

    /// <param name="openedVersion">The version the approver's page or call was made from: refused when it changed since.</param>
    public Task<Estimate> ApproveEstimateAsync(Guid id, string? note, int? openedVersion, CancellationToken ct = default) =>
        DecideEstimateAsync(id, openedVersion, (e, by, at) => e.ApprovePrices(by, at, note), ct);

    public Task<Estimate> SendBackEstimateAsync(Guid id, string? note, CancellationToken ct = default) => SendBackEstimateAsync(id, note, null, ct);

    /// <param name="openedVersion">The version the approver's page or call was made from: refused when it changed since.</param>
    public Task<Estimate> SendBackEstimateAsync(Guid id, string? note, int? openedVersion, CancellationToken ct = default) =>
        DecideEstimateAsync(id, openedVersion, (e, by, at) => e.SendBackPrices(by, at, note), ct);

    public Task<SalesOrder> ApproveSalesOrderAsync(Guid id, string? note, CancellationToken ct = default) => ApproveSalesOrderAsync(id, note, null, ct);

    /// <param name="openedVersion">The version the approver's page or call was made from: refused when it changed since.</param>
    public Task<SalesOrder> ApproveSalesOrderAsync(Guid id, string? note, int? openedVersion, CancellationToken ct = default) =>
        DecideSalesOrderAsync(id, openedVersion, (o, by, at) => o.ApprovePrices(by, at, note), ct);

    public Task<SalesOrder> SendBackSalesOrderAsync(Guid id, string? note, CancellationToken ct = default) => SendBackSalesOrderAsync(id, note, null, ct);

    /// <param name="openedVersion">The version the approver's page or call was made from: refused when it changed since.</param>
    public Task<SalesOrder> SendBackSalesOrderAsync(Guid id, string? note, int? openedVersion, CancellationToken ct = default) =>
        DecideSalesOrderAsync(id, openedVersion, (o, by, at) => o.SendBackPrices(by, at, note), ct);

    private async Task<Estimate> DecideEstimateAsync(Guid id, int? openedVersion, Action<Estimate, string, DateTimeOffset> decide, CancellationToken ct)
    {
        await EnsureUnchangedAsync<Estimate>(id, openedVersion, ct);
        var estimate = await store.GetEstimateAsync(id, ct) ?? throw new EntityNotFoundException(EstimateService.EntityType, id);
        await EnsureUnlimitedAsync(ct);
        var before = EstimateService.Snapshot(estimate);
        decide(estimate, user.Actor, clock.UtcNow);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EstimateService.EntityType, estimate.Id, before, EstimateService.Snapshot(estimate)));
        await store.SaveChangesAsync(ct);
        return estimate;
    }

    private async Task<SalesOrder> DecideSalesOrderAsync(Guid id, int? openedVersion, Action<SalesOrder, string, DateTimeOffset> decide, CancellationToken ct)
    {
        await EnsureUnchangedAsync<SalesOrder>(id, openedVersion, ct);
        var order = await store.GetSalesOrderAsync(id, ct) ?? throw new EntityNotFoundException(SalesOrderService.EntityType, id);
        await EnsureUnlimitedAsync(ct);
        var before = SalesOrderService.Snapshot(order);
        decide(order, user.Actor, clock.UtcNow);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SalesOrderService.EntityType, order.Id, before, SalesOrderService.Snapshot(order)));
        await store.SaveChangesAsync(ct);
        return order;
    }

    /// <summary>
    /// The decision is on the prices the approver read: a deeper cut (or any other change) saved while their page was open
    /// isn't approved with them. Read before the record, as stale-form checks are.
    /// </summary>
    private async Task EnsureUnchangedAsync<T>(Guid id, int? openedVersion, CancellationToken ct) where T : class
    {
        if (openedVersion is { } opened && await versions.GetAsync<T>(id, ct) is { } now && now != opened)
            throw new DomainException("approval.changed",
                "It was changed after you opened it, so nothing was approved or sent back. Look at its prices again, then decide.");
    }

    private async Task EnsureUnlimitedAsync(CancellationToken ct)
    {
        if (await limits.LimitAsync(ct) is not null)
            throw new DomainException("approval.limited", "You have a discount limit yourself, so you can't approve discounts or send them back.");
    }
}
