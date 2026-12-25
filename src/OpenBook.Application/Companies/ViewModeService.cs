using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Companies;

/// <summary>What the screens need to know about the person's view: theirs, else the company's default.</summary>
/// <param name="Icons">Whether the menus show each area's picture beside its name (the default).</param>
/// <param name="Settlements">Whether the menus list carrier settlements (<see cref="Company.UsesSettlements"/>).</param>
/// <param name="Dispatch">Whether the menus list dispatch and owner-operator settlements (<see cref="Company.PaysOwnerOperators"/>).</param>
/// <param name="Payroll">Whether the menus list payroll (<see cref="Company.UsesPayroll"/>); only accountants and admins reach it.</param>
/// <param name="ShortcutsCard">Whether the home page shows the "Work faster with the keyboard" card (the default).</param>
/// <param name="Bar">The person's own top bar between Home and Settings; null while they follow the edition's.</param>
/// <param name="BarRows">How many rows of links the top bar may take on a wide screen (1 to 3).</param>
/// <param name="Stock">Whether the company keeps stock (<see cref="Company.KeepsStock"/>): the menus show Inventory only then.</param>
/// <param name="CompanyId">The company whose books these are; empty before setup.</param>
public sealed record ViewState(ViewMode Mode, Edition Edition, bool OwnChoice, MenuStyle Menu = MenuStyle.Bar, bool Icons = true, bool Settlements = false, bool Dispatch = false,
    bool ShortcutsCard = true, IReadOnlyList<BarEntry>? Bar = null, bool Payroll = false, int BarRows = TopBar.DefaultRows, bool Stock = true, Guid CompanyId = default);

/// <summary>A page on a person's own top bar: where it goes, and their own name for it (null: its usual name).</summary>
public sealed record BarEntry(string Path, string? Name);

/// <summary>Which view a person sees, and switching it. A preference only: nothing is audited and no rule depends on it.</summary>
public sealed class ViewModeService(ICompanyStore store, ICurrentUser user)
{
    public async Task<ViewState> CurrentAsync(CancellationToken ct = default)
    {
        var company = await store.GetCompanyAsync(ct);
        if (company is null)
            return new ViewState(ViewMode.Full, Edition.General, false);
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        return new ViewState(own?.Mode ?? company.DefaultViewMode, company.Edition, own?.Mode is not null, own?.Menu ?? MenuStyle.Bar,
            own?.HideIcons != true, company.UsesSettlements, company.PaysOwnerOperators, own?.HideShortcutsCard != true,
            own?.OwnBar == true ? [.. own.Pins.Select(p => new BarEntry(p.Path, p.Name))] : null, company.UsesPayroll,
            own?.BarRows ?? TopBar.DefaultRows, company.KeepsStock, company.Id);
    }

    /// <summary>Puts a page at the end of the person's top bar (the first change starts from <paramref name="usual"/>).</summary>
    public Task PinAsync(string path, string? name, IReadOnlyList<string> usual, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.Pin(path, name, usual), ct);

    /// <summary>Takes a page off the person's top bar.</summary>
    public Task UnpinAsync(string path, IReadOnlyList<string> usual, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.Unpin(path, usual), ct);

    /// <summary>Moves a page on the person's top bar one place earlier (−1) or later (+1).</summary>
    public Task MovePinAsync(string path, int by, IReadOnlyList<string> usual, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.Move(path, by, usual), ct);

    /// <summary>Names a page on the person's top bar (blank: its usual name).</summary>
    public Task RenamePinAsync(string path, string? name, IReadOnlyList<string> usual, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.Rename(path, name, usual), ct);

    /// <summary>How many rows of links the person's top bar may take (1 to 3).</summary>
    public Task SetBarRowsAsync(int rows, CancellationToken ct = default) => ChangeBarAsync(own => own.SetBarRows(rows), ct);

    /// <summary>The reports the person starred for the Reports front page, in the order starred.</summary>
    public async Task<IReadOnlyList<string>> StarredReportsAsync(CancellationToken ct = default) =>
        (await store.GetViewPreferenceAsync(user.Actor, ct))?.Starred ?? [];

    /// <summary>Stars a report for the person's Reports front page, or takes the star off.</summary>
    public Task StarReportAsync(string key, bool starred, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.Star(key, starred), ct);

    /// <summary>Puts the person's top bar back to the edition's usual one.</summary>
    public Task ResetBarAsync(CancellationToken ct = default) => ChangeBarAsync(own => own.ResetBar(), ct);

    /// <summary>Makes <paramref name="bar"/> the person's whole top bar between Home and Settings (an import).</summary>
    public Task ReplaceBarAsync(IReadOnlyList<BarEntry> bar, CancellationToken ct = default) =>
        ChangeBarAsync(own => own.ReplaceBar(bar.Select(e => (e.Path, e.Name))), ct);

    private async Task ChangeBarAsync(Action<ViewPreference> change, CancellationToken ct)
    {
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        if (own is null)
        {
            own = ViewPreference.Create(user.Actor);
            store.Add(own);
        }

        change(own);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Remembers the current person's view.</summary>
    public async Task SetAsync(ViewMode mode, CancellationToken ct = default)
    {
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        if (own is null)
            store.Add(ViewPreference.Create(user.Actor, mode));
        else
            own.Set(mode);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Remembers how the current person wants the full view's menu drawn.</summary>
    public async Task SetMenuAsync(MenuStyle menu, CancellationToken ct = default)
    {
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        if (own is null)
        {
            own = ViewPreference.Create(user.Actor);
            store.Add(own);
        }

        own.Set(menu);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Remembers whether the current person wants each area's picture beside its name in the menus.</summary>
    public async Task SetIconsAsync(bool show, CancellationToken ct = default)
    {
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        if (own is null)
        {
            own = ViewPreference.Create(user.Actor);
            store.Add(own);
        }

        own.ShowIcons(show);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Remembers whether the current person wants the keyboard card on the home page.</summary>
    public async Task SetShortcutsCardAsync(bool show, CancellationToken ct = default)
    {
        var own = await store.GetViewPreferenceAsync(user.Actor, ct);
        if (own is null)
        {
            own = ViewPreference.Create(user.Actor);
            store.Add(own);
        }

        own.ShowShortcutsCard(show);
        await store.SaveChangesAsync(ct);
    }
}

/// <summary>
/// What's waiting at each step of the simple view's home page. The "used" flags say whether the company has ever made
/// that kind of document, so a step nobody uses yet can say what it's for instead of showing zero.
/// </summary>
public sealed record WorkflowFigures(
    int OpenEstimates,
    bool EstimatesUsed,
    int OpenInvoices,
    int OverdueInvoices,
    decimal OwedToYou,
    bool InvoicesUsed,
    bool SalesReceiptsUsed,
    bool PaymentsUsed,
    int PaymentsToDeposit,
    decimal ToDeposit,
    bool DepositsUsed,
    int OpenOrders,
    int OrdersToReceive,
    bool OrdersUsed,
    int BillsToPay,
    int BillsDueSoon,
    decimal YouOwe,
    bool BillsUsed,
    int ActiveItems,
    int StockItems,
    int BillsOpen = 0,
    decimal AllYouOwe = 0m);

public sealed class HomeWorkflowService(ISalesStore sales, IPurchasesStore purchases, DepositService deposits)
{
    /// <summary>Bills due within this many days count as due soon.</summary>
    public const int DueSoonDays = 7;

    public async Task<WorkflowFigures> FiguresAsync(DateOnly today, CancellationToken ct = default)
    {
        // Counts and open documents only: this runs on every visit to the home page.
        var counts = await sales.CountDocumentsAsync(ct);
        var openInvoices = await sales.ListOpenInvoicesAsync(null, ct);
        var waiting = await deposits.UndepositedAsync(ct);
        var openOrders = await purchases.ListOpenPurchaseOrdersAsync(ct);
        var openBills = await purchases.ListOpenBillsAsync(null, ct);
        var anyBills = openBills.Count > 0 || await purchases.AnyBillsAsync(ct);
        var items = (await sales.ListItemsAsync(ct)).Where(i => i.IsActive).ToList();

        var payable = openBills.Where(b => b.CanBePaid).ToList();

        return new WorkflowFigures(
            counts.PendingEstimates,
            counts.Estimates > 0,
            openInvoices.Count,
            openInvoices.Count(i => i.IsOverdue(today)),
            openInvoices.Sum(i => i.Balance),
            counts.Invoices > 0,
            counts.Receipts > 0,
            counts.Payments > 0,
            waiting.Count,
            waiting.Sum(w => w.Amount),
            counts.Deposits > 0 || waiting.Count > 0,
            openOrders.Count,
            openOrders.Count(o => o.Lines.Any(l => l.ItemId is not null && o.Received.GetValueOrDefault(l.LineNumber) < l.Quantity)),
            openOrders.Count > 0 || await purchases.AnyPurchaseOrdersAsync(ct),
            payable.Count,
            payable.Count(b => b.DueDate <= today.AddDays(DueSoonDays)),
            payable.Sum(b => b.Balance),
            anyBills,
            items.Count,
            items.Count(i => i.IsInventory),
            openBills.Count,
            openBills.Sum(b => b.Balance));
    }
}
