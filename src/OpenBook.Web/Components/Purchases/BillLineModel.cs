using OpenBook.Domain.Accounts;
using OpenBook.Domain.Purchases;
using OpenBook.Web.Components.Lines;

namespace OpenBook.Web.Components.Purchases;

/// <summary>A category line as typed in <see cref="BillLinesEditor"/>: bills, vendor credits and recurring bills. Bills can also take inventory item lines.</summary>
public sealed class BillLineModel : ILineFieldValues
{
    public Guid? AccountId { get; set; }
    public string? Description { get; set; }
    public decimal? Amount { get; set; }

    /// <summary>An inventory item received; the line then posts to the item's asset account.</summary>
    public Guid? ItemId { get; set; }

    public decimal? Quantity { get; set; }

    public Guid? ClassId { get; set; }

    /// <summary>The item's unit the quantity is in ("case"); null for its base unit (L17 W3).</summary>
    public string? Unit { get; set; }

    /// <summary>A purchase order's own unit size for a line from it; null takes the item's.</summary>
    public decimal? UnitFactor { get; set; }

    /// <summary>Lot or serial numbers received, for lot- and serial-tracked items.</summary>
    public string? Lots { get; set; }

    private bool IsFilled => AccountId is not null || ItemId is not null || (Amount ?? 0m) != 0m;

    /// <summary>When correcting a saved bill: the number of the line this one continues (null for a new line).</summary>
    public int? OriginalLine { get; set; }

    /// <inheritdoc />
    public Dictionary<Guid, string>? Fields { get; set; }

    /// <summary>Nothing typed or chosen: the line grid's blank line waiting at the end.</summary>
    public static bool IsBlank(BillLineModel line) =>
        line is { AccountId: null, ItemId: null, Quantity: null, ClassId: null } && (line.Amount ?? 0m) == 0m
        && string.IsNullOrWhiteSpace(line.Description) && string.IsNullOrWhiteSpace(line.Lots);

    /// <summary>Whether the line goes into <see cref="Drafts"/> (blank lines are left out).</summary>
    public static bool IsFilledLine(BillLineModel line) => line?.IsFilled ?? false;

    public static decimal Total(IEnumerable<BillLineModel> lines) => lines.Sum(l => l.Amount ?? 0m);

    /// <summary>Every filled line has a category and an amount, and the total is above zero.</summary>
    public static bool IsComplete(IReadOnlyCollection<BillLineModel> lines) =>
        Total(lines) > 0m && lines.Where(l => l.IsFilled).All(l => l.ItemId is not null
            ? (l.Quantity ?? 0m) > 0m && (l.Amount ?? -1m) >= 0m
            : l.AccountId is not null && (l.Amount ?? 0m) != 0m);

    /// <summary>Item lines go with an empty account: the bill service posts them to the item's asset account.</summary>
    public static List<BillLineDraft> Drafts(IEnumerable<BillLineModel> lines) =>
        lines.Where(l => l.IsFilled)
            .Select(l => l.ItemId is { } item
                ? new BillLineDraft(Guid.Empty, l.Amount ?? 0m, l.Description, item, l.Quantity, l.ClassId, l.Lots, l.Unit, l.Unit is null ? null : l.UnitFactor, Fields: l.Fields)
                : new BillLineDraft(l.AccountId!.Value, l.Amount!.Value, l.Description, ClassId: l.ClassId))
            .ToList();

    /// <summary>A saved bill's or vendor credit's lines for a new one ("Copy"), without stock lots (received again).</summary>
    public static List<BillLineModel> CopiesOf(IEnumerable<BillLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var copies = lines.OrderBy(l => l.LineNumber).Select(l => From(l.ToDraft() with { Lots = null })).ToList();
        return copies.Count == 0 ? [new()] : copies;
    }

    public static BillLineModel From(BillLineDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new BillLineModel
        {
            AccountId = draft.AccountId, Amount = draft.Amount, Description = draft.Description, ItemId = draft.ItemId, Quantity = draft.Quantity,
            ClassId = draft.ClassId, Lots = draft.Lots, Unit = draft.Unit, UnitFactor = draft.UnitFactor, Fields = draft.Fields is null ? null : new(draft.Fields),
        };
    }

    /// <summary>Accounts a bill line can use, expenses first: anything but receivables and payables.</summary>
    public static List<Account> Categories(ChartOfAccounts chart)
    {
        ArgumentNullException.ThrowIfNull(chart);
        return chart.Ordered(includeInactive: false).Select(x => x.Account)
            .Where(a => a.Type is not (AccountType.AccountsPayable or AccountType.AccountsReceivable))
            .OrderBy(a => a.Type.ClassOf() != AccountClass.Expense)
            .ToList();
    }
}
