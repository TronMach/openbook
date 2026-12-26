using OpenBook.Domain.Common;

namespace OpenBook.Domain.Banking;

/// <summary>
/// Which column of a bank's CSV file holds what, counted from 0. Money is one signed column (<paramref name="Amount"/>, with
/// <paramref name="Direction"/> when another column says debit or credit), or two: <paramref name="MoneyOut"/> and <paramref name="MoneyIn"/>.
/// </summary>
/// <param name="HasHeader">The first line names the columns.</param>
public sealed record BankCsvColumns(
    bool HasHeader, int Date, int? Amount, int? MoneyOut, int? MoneyIn, int? Direction, int? Payee, int? Reference, int? Memo);

/// <summary>
/// How an account's statement files are laid out, as chosen on the import page: the next file of the same shape is read the
/// same way.
/// </summary>
public sealed class BankCsvLayout
{
    public const int MaxShape = 1000;

    /// <summary>More columns than any bank's file has.</summary>
    public const int MaxColumns = 100;

    private BankCsvLayout() => Shape = string.Empty;

    public Guid AccountId { get; private set; }

    /// <summary>What tells the file it was chosen for from another: its column names, or how many columns it has.</summary>
    public string Shape { get; private set; }

    public bool HasHeader { get; private set; }
    public int DateColumn { get; private set; }
    public int? AmountColumn { get; private set; }
    public int? MoneyOutColumn { get; private set; }
    public int? MoneyInColumn { get; private set; }
    public int? DirectionColumn { get; private set; }
    public int? PayeeColumn { get; private set; }
    public int? ReferenceColumn { get; private set; }
    public int? MemoColumn { get; private set; }

    /// <summary>In the amount column a positive amount is money out.</summary>
    public bool PositiveIsMoneyOut { get; private set; }

    /// <summary>How the dates are written, when it was chosen by hand: YearFirst, MonthFirst or DayFirst.</summary>
    public string? DateOrder { get; private set; }

    public BankCsvColumns Columns =>
        new(HasHeader, DateColumn, AmountColumn, MoneyOutColumn, MoneyInColumn, DirectionColumn, PayeeColumn, ReferenceColumn, MemoColumn);

    public static BankCsvLayout For(Guid accountId) => new() { AccountId = accountId };

    public void Update(string shape, BankCsvColumns columns, bool positiveIsMoneyOut, string? dateOrder)
    {
        ArgumentNullException.ThrowIfNull(shape);
        Check(columns);
        Shape = shape.Length <= MaxShape ? shape : shape[..MaxShape];
        (HasHeader, DateColumn, AmountColumn, MoneyOutColumn, MoneyInColumn, DirectionColumn, PayeeColumn, ReferenceColumn, MemoColumn) =
            (columns.HasHeader, columns.Date, columns.Amount, columns.MoneyOut, columns.MoneyIn, columns.Direction, columns.Payee, columns.Reference, columns.Memo);
        PositiveIsMoneyOut = positiveIsMoneyOut;
        DateOrder = dateOrder;
    }

    /// <summary>Refuses columns that can't say what a line's date and money are.</summary>
    public static void Check(BankCsvColumns columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        int?[] all = [columns.Date, columns.Amount, columns.MoneyOut, columns.MoneyIn, columns.Direction, columns.Payee, columns.Reference, columns.Memo];
        if (all.Any(c => c is < 0 or >= MaxColumns))
            throw new DomainException("import.column_unknown", "Choose columns the file has.");
        if (columns.Amount is null && (columns.MoneyOut is null || columns.MoneyIn is null))
            throw new DomainException("import.no_amount_column", "Choose the amount's column, or both the money out and the money in column.");
        if (columns.Amount is not null && (columns.MoneyOut is not null || columns.MoneyIn is not null))
            throw new DomainException("import.two_amounts", "Choose one amount column, or a money out and a money in column, not both.");
        var money = new[] { columns.Date, columns.Amount, columns.MoneyOut, columns.MoneyIn, columns.Direction }.Where(c => c is not null).ToList();
        if (money.Distinct().Count() != money.Count)
            throw new DomainException("import.column_twice", "The date, the amounts and the debit or credit column each need a column of their own.");
    }
}
