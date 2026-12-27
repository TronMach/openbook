using OpenBook.Domain.Common;

namespace OpenBook.Domain.Documents;

/// <summary>Which column of a vendor's CSV or Excel file holds what, counted from 0; null when the file has no such column.</summary>
/// <param name="Code">The vendor's own code for the product.</param>
/// <param name="Cost">What one of the unit costs.</param>
/// <param name="Amount">The line's total.</param>
public sealed record VendorFileColumns(
    int? Code = null, int? Barcode = null, int? Description = null, int? Quantity = null, int? Unit = null, int? Cost = null, int? Amount = null)
{
    public const int MaxColumns = 256;

    public IEnumerable<int> Chosen => new[] { Code, Barcode, Description, Quantity, Unit, Cost, Amount }.OfType<int>();

    /// <summary>Refuses columns that can't say what a line is, or that share a column.</summary>
    public void Check(int width = MaxColumns)
    {
        if (Chosen.Any(c => c < 0 || c >= width))
            throw new DomainException("vendor_file.column_unknown", "Choose columns the file has.");
        if (Code is null && Barcode is null && Description is null)
            throw new DomainException("vendor_file.product_column", "Choose the column with the vendor's code, the barcode or the description, so each line says what it is.");
        if (Chosen.Distinct().Count() != Chosen.Count())
            throw new DomainException("vendor_file.column_twice", "Each column can only be used once.");
    }
}

/// <summary>
/// How a vendor's files are laid out (L25 I3), as someone chose on the columns page: the next file with the same headings is
/// read the same way, and is that vendor's.
/// </summary>
public sealed class VendorFileLayout
{
    public const int MaxShape = 1000;

    private VendorFileLayout() => Shape = string.Empty;

    public Guid Id { get; private set; }
    public Guid VendorId { get; private set; }

    /// <summary>The file's headings, in order, in lower-case letters and digits.</summary>
    public string Shape { get; private set; }

    public int? CodeColumn { get; private set; }
    public int? BarcodeColumn { get; private set; }
    public int? DescriptionColumn { get; private set; }
    public int? QuantityColumn { get; private set; }
    public int? UnitColumn { get; private set; }
    public int? CostColumn { get; private set; }
    public int? AmountColumn { get; private set; }

    public VendorFileColumns Columns => new(CodeColumn, BarcodeColumn, DescriptionColumn, QuantityColumn, UnitColumn, CostColumn, AmountColumn);

    public static VendorFileLayout Create(Guid vendorId, string shape, VendorFileColumns columns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shape);
        var layout = new VendorFileLayout { Id = Guid.CreateVersion7(), VendorId = vendorId, Shape = shape.Length <= MaxShape ? shape : shape[..MaxShape] };
        layout.Update(columns);
        return layout;
    }

    public void Update(VendorFileColumns columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        columns.Check();
        (CodeColumn, BarcodeColumn, DescriptionColumn, QuantityColumn, UnitColumn, CostColumn, AmountColumn) =
            (columns.Code, columns.Barcode, columns.Description, columns.Quantity, columns.Unit, columns.Cost, columns.Amount);
    }
}
