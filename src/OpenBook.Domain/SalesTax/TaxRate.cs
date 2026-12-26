using OpenBook.Domain.Common;

namespace OpenBook.Domain.SalesTax;

/// <summary>
/// One tax charged by one agency, such as a state rate or a city rate. Changing the percentage affects new
/// documents only: each tax line keeps the percentage it was charged at.
/// </summary>
/// <summary>A rate's percentage from a date on (a state raising its rate on January 1, say).</summary>
public sealed class TaxRateChange
{
    private TaxRateChange()
    {
    }

    internal TaxRateChange(DateOnly effectiveFrom, decimal percent)
    {
        EffectiveFrom = effectiveFrom;
        Percent = percent;
    }

    public DateOnly EffectiveFrom { get; private set; }
    public decimal Percent { get; private set; }
}

public sealed class TaxRate
{
    public const int Precision = 4;
    public const int MaxChanges = 50;

    private readonly List<TaxRateChange> _changes = [];

    private TaxRate() => Name = string.Empty;

    /// <summary>Dated changes, earliest first. <see cref="Percent"/> is the rate before the first of them.</summary>
    public IReadOnlyList<TaxRateChange> Changes => [.. _changes.OrderBy(c => c.EffectiveFrom)];

    /// <summary>The percentage charged on a document dated <paramref name="date"/>: the latest change by then, else <see cref="Percent"/>.</summary>
    public decimal PercentOn(DateOnly date) =>
        _changes.Where(c => c.EffectiveFrom <= date).OrderByDescending(c => c.EffectiveFrom).Select(c => (decimal?)c.Percent).FirstOrDefault() ?? Percent;

    /// <summary>Adds (or replaces) the percentage from a date on.</summary>
    public void SetChange(DateOnly effectiveFrom, decimal percent)
    {
        var valid = ValidPercent(percent);
        _changes.RemoveAll(c => c.EffectiveFrom == effectiveFrom);
        if (_changes.Count >= MaxChanges)
            throw new DomainException("tax.rate_too_many_changes", $"A rate keeps at most {MaxChanges} dated changes.");
        _changes.Add(new TaxRateChange(effectiveFrom, valid));
    }

    public void RemoveChange(DateOnly effectiveFrom)
    {
        if (_changes.RemoveAll(c => c.EffectiveFrom == effectiveFrom) == 0)
            throw new DomainException("tax.rate_change_missing", "There's no change on that date.");
    }

    public Guid Id { get; private set; }

    /// <summary>Unique, ignoring case.</summary>
    public string Name { get; private set; }

    public Guid AgencyId { get; private set; }

    /// <summary>The rate as a percentage, e.g. 6.25; up to 4 decimal places.</summary>
    public decimal Percent { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>The jurisdiction in a state's rate files it was made from ("GA:C:121", <see cref="TaxArea.Key"/>); null for one typed by hand.</summary>
    public string? AreaKey { get; private set; }

    /// <summary>Notes the jurisdiction it's for, so the state's next files can change it.</summary>
    public void ForArea(string key) => AreaKey = key;

    public static TaxRate Create(TaxRateDetails details)
    {
        var rate = new TaxRate { Id = Guid.CreateVersion7(), IsActive = true };
        rate.Update(details);
        return rate;
    }

    public void Update(TaxRateDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        Name = Text.Optional(details.Name, 100, "tax.rate_name_too_long", "Rate name")
            ?? throw new DomainException("tax.rate_name_required", "A tax rate needs a name.");
        AgencyId = details.AgencyId == Guid.Empty
            ? throw new DomainException("tax.rate_agency_required", "Choose the agency this rate is paid to.")
            : details.AgencyId;
        Percent = ValidPercent(details.Percent);
    }

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;

    public static decimal ValidPercent(decimal percent)
    {
        if (percent is < 0m or > 100m)
            throw new DomainException("tax.rate_percent_invalid", "A tax rate is a percentage from 0 to 100.");
        if (decimal.Round(percent, Precision) != percent)
            throw new DomainException("tax.rate_precision", $"Tax rates can have at most {Precision} decimal places.");
        return percent;
    }
}

public sealed record TaxRateDetails(string Name, Guid AgencyId, decimal Percent);
