using System.Globalization;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>How a deduction or employer contribution is worked out on each paycheck.</summary>
public enum BenefitMethod
{
    /// <summary>The same amount every paycheck.</summary>
    Amount,

    /// <summary>A percent of the paycheck's pay (tips not counted).</summary>
    PercentOfPay,

    /// <summary>An employer match: a percent of what the employee defers, on deferrals up to a percent of their pay.</summary>
    MatchOfDeferral,
}

/// <summary>What an employee's deduction form sends.</summary>
/// <param name="Value">The amount, or the percent (of pay, or of the deferral for a match).</param>
/// <param name="MatchUpToPercent">For a match: only deferrals up to this percent of pay are matched.</param>
/// <param name="Description">What it's for: the plan or insurer, or for a garnishment the order and who it's paid to.</param>
/// <param name="HsaFamily">For an HSA: family coverage (a higher yearly limit) rather than self-only.</param>
public sealed record EmployeeBenefitCommand(
    PayLineKind Kind, BenefitMethod Method, decimal Value, decimal? MatchUpToPercent, string? Description, DateOnly? StartsOn, DateOnly? EndsOn, bool HsaFamily = false);

/// <summary>
/// One of an employee's deductions or employer contributions (L10 P6): a retirement deferral, cafeteria plan premiums
/// or HSA, another deduction after taxes, a garnishment, or what the employer puts in beside the pay. Each paycheck
/// takes the ones running on its pay date; an amount can be typed over on a draft. OpenBook warns when a year's
/// deferrals or HSA contributions pass the IRS limits, and when a garnishment is more than a quarter of what's left
/// after taxes, but applies no garnishment limits itself: the order says how much.
/// </summary>
public sealed class EmployeeBenefit
{
    public const int MaxDescriptionLength = 200;

    private EmployeeBenefit() { }

    public Guid Id { get; private set; }
    public Guid EmployeeId { get; private set; }
    public PayLineKind Kind { get; private set; }
    public BenefitMethod Method { get; private set; }
    public decimal Value { get; private set; }
    public decimal? MatchUpToPercent { get; private set; }
    public string? Description { get; private set; }
    public DateOnly? StartsOn { get; private set; }
    public DateOnly? EndsOn { get; private set; }
    public bool HsaFamily { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsEmployerContribution => PayLineKinds.IsEmployerContribution(Kind);

    public bool RunsOn(DateOnly payDate) => (StartsOn is not { } start || start <= payDate) && (EndsOn is not { } end || payDate <= end);

    /// <summary>"6% of pay", "$85.00 a paycheck", "50% of deferrals up to 6% of pay".</summary>
    public string Describe(IFormatProvider? format = null)
    {
        format ??= CultureInfo.CurrentCulture;
        return Method switch
        {
            BenefitMethod.PercentOfPay => string.Format(format, "{0:0.####}% of pay", Value),
            BenefitMethod.MatchOfDeferral => string.Format(format, "{0:0.####}% of deferrals up to {1:0.####}% of pay", Value, MatchUpToPercent),
            _ => string.Format(format, "{0:N2} a paycheck", Value),
        };
    }

    /// <summary>This paycheck's amount: <paramref name="pay"/> is its pay without tips, <paramref name="deferrals"/> its 401(k) and 403(b) deferrals (for a match).</summary>
    public decimal AmountFor(decimal pay, decimal deferrals) => Method switch
    {
        BenefitMethod.PercentOfPay => Round(pay * Value / 100m),
        BenefitMethod.MatchOfDeferral => Round(Math.Min(deferrals, pay * MatchUpToPercent!.Value / 100m) * Value / 100m),
        _ => Value,
    };

    public static EmployeeBenefit Create(Guid employeeId, EmployeeBenefitCommand command, DateTimeOffset now)
    {
        var benefit = new EmployeeBenefit { Id = Guid.CreateVersion7(), EmployeeId = employeeId };
        benefit.Update(command, now);
        return benefit;
    }

    public void Update(EmployeeBenefitCommand command, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Enum.IsDefined(command.Kind) || !PayLineKinds.IsBenefit(command.Kind))
            throw new DomainException("benefit.kind", "Choose a deduction or an employer contribution.");
        if (PayLineKinds.IsBenefit(Kind) && Kind != command.Kind)
            throw new DomainException("benefit.kind_changed", "A deduction's kind can't be changed. End it and add another.");
        if (!Enum.IsDefined(command.Method))
            throw new DomainException("benefit.method", "Choose how the amount is worked out.");
        var percentAllowed = PayLineKinds.IsElectiveDeferral(command.Kind) || command.Kind is PayLineKind.EmployerRetirement or PayLineKind.AfterTaxDeduction;
        if (command.Method == BenefitMethod.PercentOfPay && !percentAllowed)
            throw new DomainException("benefit.percent", $"{PayLineKinds.Label(command.Kind)} is a fixed amount a paycheck.");
        if (command.Method == BenefitMethod.MatchOfDeferral && command.Kind != PayLineKind.EmployerRetirement)
            throw new DomainException("benefit.match", "Only the employer's retirement contribution can be a match of the employee's deferrals.");
        decimal? upTo = null;
        switch (command.Method)
        {
            case BenefitMethod.Amount:
                if (command.Value <= 0m || command.Value > Money.MaxAmount || decimal.Round(command.Value, 2) != command.Value)
                    throw new DomainException("benefit.amount", "Enter the amount a paycheck, more than zero, in cents.");
                break;
            case BenefitMethod.PercentOfPay:
                Percent(command.Value, "benefit.percent_value", "Enter a percent of pay more than 0 and up to 100.");
                break;
            default:
                Percent(command.Value, "benefit.match_value", "Enter the percent of deferrals matched, more than 0 and up to 100.");
                upTo = command.MatchUpToPercent ?? throw new DomainException("benefit.match_up_to", "Enter the percent of pay up to which deferrals are matched.");
                Percent(upTo.Value, "benefit.match_up_to", "Enter the percent of pay up to which deferrals are matched, more than 0 and up to 100.");
                break;
        }

        var description = Text.Optional(command.Description, MaxDescriptionLength, "benefit.description_too_long", "Description");
        if (command.Kind == PayLineKind.Garnishment && description is null)
            throw new DomainException("benefit.order", "Describe the order: its number, and who the money goes to.");
        if (command.StartsOn is { } start && command.EndsOn is { } end && end < start)
            throw new DomainException("benefit.dates", "It ends before it starts.");
        (Kind, Method, Value, MatchUpToPercent, Description, StartsOn, EndsOn) =
            (command.Kind, command.Method, command.Value, upTo, description, command.StartsOn, command.EndsOn);
        HsaFamily = command.Kind is PayLineKind.HsaContribution or PayLineKind.EmployerHsa && command.HsaFamily;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Stops it from a day on (the day after its last paycheck), keeping it for the paychecks it was on.</summary>
    public void End(DateOnly lastDay, DateTimeOffset now)
    {
        if (StartsOn is { } start && lastDay < start)
            throw new DomainException("benefit.dates", "It ends before it starts.");
        EndsOn = lastDay;
        UpdatedAt = now.ToUniversalTime();
    }

    private static void Percent(decimal value, string code, string message)
    {
        if (value <= 0m || value > 100m || decimal.Round(value, 4) != value)
            throw new DomainException(code, message);
    }

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>A deduction or contribution with its amount on one paycheck, for the calculator.</summary>
/// <param name="Planned">The employee's usual amount, kept beside a typed one.</param>
public sealed record BenefitLine(PayLineKind Kind, decimal Amount, decimal Planned);
