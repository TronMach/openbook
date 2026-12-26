using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>
/// One pay register brought in from an earlier payroll service: which paychecks came from it (they carry its id, so they
/// can be taken back together) and the choices made for its columns and names, which the next file starts from.
/// </summary>
public sealed class PayRegisterImport
{
    public const int MaxFileNameLength = 200;
    public const int MaxChoicesLength = 60_000;

    private PayRegisterImport()
    {
        (FileName, Choices, ImportedBy) = (string.Empty, string.Empty, string.Empty);
    }

    public Guid Id { get; private set; }
    public string FileName { get; private set; }

    /// <summary>What each column means and whose each name is, as JSON.</summary>
    public string Choices { get; private set; }

    public int Paychecks { get; private set; }
    public DateOnly FirstPayDate { get; private set; }
    public DateOnly LastPayDate { get; private set; }
    public DateTimeOffset ImportedAt { get; private set; }
    public string ImportedBy { get; private set; }

    /// <summary>When its paychecks were taken back; null while they stand.</summary>
    public DateTimeOffset? UndoneAt { get; private set; }

    public static PayRegisterImport Create(Guid id, string fileName, string choices, int paychecks, DateOnly first, DateOnly last, DateTimeOffset now, string actor)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (paychecks <= 0)
            throw new DomainException("payregister.nothing", "There's no paycheck in this file to bring in.");
        if (choices.Length > MaxChoicesLength)
            throw new DomainException("payregister.too_many_columns", "This file has too many columns and names to remember. Split it into smaller files.");
        return new PayRegisterImport
        {
            Id = id,
            FileName = TextCleaning.Cut(string.IsNullOrWhiteSpace(fileName) ? "Pay register" : fileName.Trim(), MaxFileNameLength),
            Choices = choices,
            Paychecks = paychecks,
            FirstPayDate = first,
            LastPayDate = last,
            ImportedAt = now.ToUniversalTime(),
            ImportedBy = actor,
        };
    }

    public void Undo(DateTimeOffset now)
    {
        if (UndoneAt is not null)
            throw new DomainException("payregister.undone", "This pay register was already taken back.");
        UndoneAt = now.ToUniversalTime();
    }
}
