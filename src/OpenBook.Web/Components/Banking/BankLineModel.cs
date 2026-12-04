using OpenBook.Domain.Banking;

namespace OpenBook.Web.Components.Banking;

/// <summary>One category line of a bank spend or receive, as typed in <see cref="BankLinesEditor"/>.</summary>
public sealed class BankLineModel
{
    public Guid? AccountId { get; set; }
    public decimal? Amount { get; set; }
    public string? Memo { get; set; }
    public Guid? ClassId { get; set; }

    public static BankLineModel From(BankSplit split) => new() { AccountId = split.AccountId, Amount = split.Amount, Memo = split.Memo, ClassId = split.ClassId };
}

public static class BankLines
{
    /// <summary>Nothing typed or chosen: the line grid's blank line waiting at the end.</summary>
    public static bool IsBlank(BankLineModel line) =>
        line is { AccountId: null, ClassId: null } && (line.Amount ?? 0m) == 0m && string.IsNullOrWhiteSpace(line.Memo);

    /// <summary>Lines with a category or an amount: the ones saved (a line with only a memo or class isn't).</summary>
    public static IEnumerable<BankLineModel> Filled(IEnumerable<BankLineModel> lines) =>
        lines.Where(l => l.AccountId is not null || (l.Amount ?? 0m) != 0m);

    public static decimal Total(IEnumerable<BankLineModel> lines) => lines.Sum(l => l.Amount ?? 0m);

    /// <summary>A positive total, and every filled line has both a category and an amount.</summary>
    public static bool IsComplete(IEnumerable<BankLineModel> lines)
    {
        var filled = Filled(lines).ToList();
        return Total(lines) > 0m && filled.Count > 0 && filled.All(l => l.AccountId is not null && (l.Amount ?? 0m) != 0m);
    }

    /// <summary>The filled lines with a category, as splits (amounts not yet typed count as zero).</summary>
    public static List<BankSplit> Splits(IEnumerable<BankLineModel> lines) =>
        Filled(lines).Where(l => l.AccountId is not null).Select(l => new BankSplit(l.AccountId!.Value, l.Amount ?? 0m, l.Memo, l.ClassId)).ToList();
}
