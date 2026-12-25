using OpenBook.Domain.Common;

namespace OpenBook.Domain.Projects;

public enum ProjectStatus
{
    NotStarted,
    InProgress,
    Completed,
    Cancelled,
}

/// <param name="BudgetRevenue">What the project should bring in (contract value).</param>
/// <param name="BudgetCost">What it should cost: expenses, labor and mileage.</param>
/// <summary>How a project is billed.</summary>
public enum BillingArrangement
{
    /// <summary>By the hour, from the time recorded.</summary>
    TimeAndMaterials,

    /// <summary>A set fee: its time is effort to measure, not work waiting to be billed.</summary>
    FixedFee,

    /// <summary>By the hour, up to a limit.</summary>
    NotToExceed,
}

public sealed record ProjectDetails(
    ProjectStatus Status = ProjectStatus.InProgress,
    DateOnly? StartDate = null,
    DateOnly? EndDate = null,
    decimal? BudgetRevenue = null,
    decimal? BudgetCost = null,
    decimal? BudgetHours = null,
    string? Description = null,
    BillingArrangement Arrangement = BillingArrangement.TimeAndMaterials,
    decimal? Fee = null);

/// <summary>
/// A budget line for one role (as on People and rates) or one service (a phase of the work, as time is entered by
/// service): hours and cost (C310). Time counts against it by the person's role or the entry's service.
/// </summary>
public sealed record ProjectBudgetLineDraft(string? Role, Guid? ItemId, decimal? Hours, decimal? Cost);

public sealed class ProjectBudgetLine
{
    private ProjectBudgetLine()
    {
    }

    internal ProjectBudgetLine(int lineNumber, ProjectBudgetLineDraft draft)
    {
        LineNumber = lineNumber;
        Role = Text.Optional(draft.Role, Worker.MaxRoleLength, "project.budget_role_too_long", "Role");
        ItemId = draft.ItemId == Guid.Empty ? null : draft.ItemId;
        if ((Role is null) == (ItemId is null))
            throw new DomainException("project.budget_line_kind", $"Budget line {lineNumber}: choose a role or a service, not both.");
        if (draft.Hours is null && draft.Cost is null)
            throw new DomainException("project.budget_line_empty", $"Budget line {lineNumber}: enter its hours, its cost or both.");
        if (draft.Hours is { } h && (h < 0m || decimal.Round(h, 2) != h || h > 1_000_000m))
            throw new DomainException("project.budget_invalid", "Budgeted hours can't be negative and have at most 2 decimals.");
        if (draft.Cost is { } c && (c < 0m || decimal.Round(c, 2) != c || c > Money.MaxAmount))
            throw new DomainException("project.budget_invalid", "A budget can't be negative and is in cents.");
        (Hours, Cost) = (draft.Hours, draft.Cost);
    }

    public int LineNumber { get; private set; }

    /// <summary>The people's role it budgets; null for a service line.</summary>
    public string? Role { get; private set; }

    /// <summary>The service (phase) it budgets; null for a role line.</summary>
    public Guid? ItemId { get; private set; }

    public decimal? Hours { get; private set; }
    public decimal? Cost { get; private set; }
}

/// <summary>A part of a fixed fee, billed by its own invoice when the work reaches it.</summary>
public sealed class ProjectMilestone
{
    private ProjectMilestone()
    {
    }

    internal ProjectMilestone(int lineNumber, string? name, decimal amount, DateOnly? dueOn)
    {
        LineNumber = lineNumber;
        Name = Text.Optional(name, 200, "project.milestone_name_too_long", "Milestone") ?? throw new DomainException("project.milestone_name_required", "Name the milestone.");
        Amount = amount;
        DueOn = dueOn;
    }

    public int LineNumber { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }

    /// <summary>When the work should reach it; null when there's no date.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>The invoice that billed it; null until then (and again if that invoice is voided).</summary>
    public Guid? InvoiceId { get; private set; }

    public DateOnly? BilledOn { get; private set; }

    public void MarkBilled(Guid invoiceId, DateOnly on)
    {
        if (InvoiceId is not null)
            throw new DomainException("project.milestone_billed", "This milestone is billed already.");
        (InvoiceId, BilledOn) = (invoiceId, on);
    }

    /// <summary>Its invoice was voided: the milestone is waiting to be billed again.</summary>
    public void Unbill() => (InvoiceId, BilledOn) = (null, null);
}

/// <summary>
/// A job done for a customer, tracked for budget and profit. A project is a sub-customer (its own customer record,
/// usually billed with its parent), so its invoices, receipts and credit memos are the project's income without
/// anything new on those documents; this row adds the status, dates and budgets.
/// </summary>
public sealed class Project
{
    private Project() { }

    public Guid Id { get; private set; }

    /// <summary>The project's own customer record (one project per customer).</summary>
    public Guid CustomerId { get; private set; }

    public ProjectStatus Status { get; private set; }
    public DateOnly? StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public decimal? BudgetRevenue { get; private set; }
    public decimal? BudgetCost { get; private set; }
    public decimal? BudgetHours { get; private set; }
    public string? Description { get; private set; }
    public BillingArrangement Arrangement { get; private set; }

    /// <summary>The fixed fee, or the not-to-exceed amount.</summary>
    public decimal? Fee { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsOpen => Status is ProjectStatus.NotStarted or ProjectStatus.InProgress;

    public const int MaxMilestones = 50;
    public const int MaxBudgetLines = 50;

    private readonly List<ProjectBudgetLine> _budgetLines = [];

    /// <summary>The budget by role or by service (C310), beside the project's totals.</summary>
    public IReadOnlyList<ProjectBudgetLine> BudgetLines => _budgetLines;

    /// <summary>Replaces the budget lines; a role or service appears once.</summary>
    public void SetBudgetLines(IReadOnlyList<ProjectBudgetLineDraft> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count > MaxBudgetLines)
            throw new DomainException("project.too_many_budget_lines", $"A project can have up to {MaxBudgetLines} budget lines.");
        var built = lines.Select((l, i) => new ProjectBudgetLine(i + 1, l)).ToList();
        if (built.Where(l => l.Role is not null).GroupBy(l => l.Role!, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)
            || built.Where(l => l.ItemId is not null).GroupBy(l => l.ItemId).Any(g => g.Count() > 1))
            throw new DomainException("project.budget_line_duplicate", "Each role and each service can have one budget line.");
        _budgetLines.Clear();
        _budgetLines.AddRange(built);
    }

    private readonly List<ProjectMilestone> _milestones = [];

    /// <summary>A fixed fee billed in parts as the work reaches them (C083, 2026-11-14); together they're at most the fee.</summary>
    public IReadOnlyList<ProjectMilestone> Milestones => _milestones;

    public ProjectMilestone AddMilestone(string? name, decimal amount, DateOnly? dueOn)
    {
        if (Arrangement != BillingArrangement.FixedFee)
            throw new DomainException("project.milestones_fixed_fee", "Milestones are for a project billed at a fixed fee.");
        if (_milestones.Count >= MaxMilestones)
            throw new DomainException("project.too_many_milestones", $"A project can have up to {MaxMilestones} milestones.");
        if (amount <= 0m || decimal.Round(amount, 2) != amount)
            throw new DomainException("project.milestone_amount", "A milestone's amount must be above zero, to the cent.");
        if (_milestones.Sum(m => m.Amount) + amount > (Fee ?? 0m))
            throw new DomainException("project.milestones_over_fee", "The milestones would add up to more than the fee.");
        var milestone = new ProjectMilestone(_milestones.Select(m => m.LineNumber).DefaultIfEmpty(0).Max() + 1, name, amount, dueOn);
        _milestones.Add(milestone);
        return milestone;
    }

    public ProjectMilestone Milestone(int line) =>
        _milestones.FirstOrDefault(m => m.LineNumber == line) ?? throw new DomainException("project.milestone_unknown", "There's no such milestone.");

    /// <summary>A milestone not billed yet can go; a billed one stays with its invoice.</summary>
    public void RemoveMilestone(int line)
    {
        var milestone = Milestone(line);
        if (milestone.InvoiceId is not null)
            throw new DomainException("project.milestone_billed", "This milestone is billed: void its invoice first.");
        _milestones.Remove(milestone);
    }

    public static Project Create(Guid customerId, ProjectDetails details, DateTimeOffset createdAt)
    {
        var project = new Project { Id = Guid.CreateVersion7(), CustomerId = customerId, CreatedAt = createdAt.ToUniversalTime() };
        project.Update(details);
        return project;
    }

    public void Update(ProjectDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (!Enum.IsDefined(details.Status))
            throw new DomainException("project.status_invalid", "Choose a status.");
        if (details is { StartDate: { } start, EndDate: { } end } && end < start)
            throw new DomainException("project.dates_invalid", "The end date can't be before the start date.");
        Budget(details.BudgetRevenue, "Revenue budget");
        Budget(details.BudgetCost, "Cost budget");
        if (details.BudgetHours is { } hours && (hours < 0m || decimal.Round(hours, 2) != hours))
            throw new DomainException("project.budget_invalid", "Budgeted hours can't be negative and have at most 2 decimals.");
        if (!Enum.IsDefined(details.Arrangement))
            throw new DomainException("project.arrangement_invalid", "Choose how the project is billed.");
        Budget(details.Fee, "Fee");
        if (details.Arrangement != BillingArrangement.TimeAndMaterials && details.Fee is null or 0m)
            throw new DomainException("project.fee_required", "Enter the fee, or the amount not to exceed.");
        if (details.Arrangement != BillingArrangement.FixedFee && _milestones.Any(m => m.InvoiceId is null))
            throw new DomainException("project.milestones_fixed_fee", "Milestones are for a project billed at a fixed fee. Remove the ones not billed yet first.");
        if (details.Arrangement == BillingArrangement.FixedFee && _milestones.Sum(m => m.Amount) > details.Fee)
            throw new DomainException("project.milestones_over_fee", "The milestones add up to more than that fee. Remove some first.");
        Arrangement = details.Arrangement;
        Fee = details.Arrangement == BillingArrangement.TimeAndMaterials ? null : details.Fee;
        Status = details.Status;
        StartDate = details.StartDate;
        EndDate = details.EndDate;
        BudgetRevenue = details.BudgetRevenue;
        BudgetCost = details.BudgetCost;
        BudgetHours = details.BudgetHours;
        Description = Text.Optional(details.Description, 2000, "project.description_too_long", "Description");
    }

    private static void Budget(decimal? amount, string name)
    {
        if (amount is not { } a)
            return;
        Money.EnsureCents(a);
        if (a < 0m)
            throw new DomainException("project.budget_invalid", $"{name} can't be negative.");
    }
}

/// <param name="CostRate">What an hour of their time costs the business (wages and burden, or a contractor's rate).</param>
/// <param name="BillRate">Their default hourly rate to customers; null uses the service's price.</param>
/// <param name="Username">The OpenBook user who is this person, so their timer and time sheet know them.</param>
/// <param name="Role">Their role for billing ("Partner", "Associate"): rate card lines can be for a role.</param>
/// <param name="WeeklyHours">Hours they're available a week, for the utilization report; null leaves them out of it.</param>
public sealed record WorkerDetails(
    string Name, decimal CostRate = 0m, decimal? BillRate = null, string? Username = null, Guid? VendorId = null, string? Role = null, decimal? WeeklyHours = null,
    Guid? ClassId = null);

/// <summary>Someone whose time is tracked: an employee, an owner or a contractor (optionally linked to their vendor record).</summary>
public sealed class Worker
{
    private Worker() => Name = string.Empty;

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public decimal CostRate { get; private set; }
    public decimal? BillRate { get; private set; }
    public const int MaxRoleLength = 50;

    public string? Username { get; private set; }
    public Guid? VendorId { get; private set; }
    public string? Role { get; private set; }

    /// <summary>The class (department) their billed time's income goes to; null for none.</summary>
    public Guid? ClassId { get; private set; }
    public decimal? WeeklyHours { get; private set; }
    public bool IsActive { get; private set; }

    public static Worker Create(WorkerDetails details)
    {
        var worker = new Worker { Id = Guid.CreateVersion7(), IsActive = true };
        worker.Update(details);
        return worker;
    }

    public void Update(WorkerDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        Name = Text.Optional(details.Name, 100, "worker.name_too_long", "Name")
            ?? throw new DomainException("worker.name_required", "Enter the person's name.");
        TimeEntry.CheckRate(details.CostRate, "Cost rate");
        if (details.BillRate is { } bill)
            TimeEntry.CheckRate(bill, "Bill rate");
        CostRate = details.CostRate;
        BillRate = details.BillRate;
        ClassId = details.ClassId == Guid.Empty ? null : details.ClassId;
        if (details.WeeklyHours is { } weekly && (weekly <= 0m || weekly > 168m || decimal.Round(weekly, 2) != weekly))
            throw new DomainException("worker.weekly_hours_invalid", "Hours a week are above 0 and at most 168, with at most 2 decimals.");
        Username = Text.Optional(details.Username, 100, "worker.username_too_long", "User");
        VendorId = details.VendorId;
        Role = Text.Optional(details.Role, MaxRoleLength, "worker.role_too_long", "Role");
        WeeklyHours = details.WeeklyHours;
    }

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;
}

/// <param name="CustomerId">The customer or project the time is for; required when billable.</param>
/// <param name="ItemId">The service done; required when billable (it's the invoice line's item).</param>
/// <param name="BillRate">Per hour; null takes the worker's bill rate, else the service's price.</param>
public sealed record TimeEntryDetails(
    Guid WorkerId,
    DateOnly Date,
    decimal Hours,
    Guid? CustomerId = null,
    Guid? ItemId = null,
    bool Billable = false,
    decimal? BillRate = null,
    string? Notes = null);

/// <summary>
/// Hours someone worked, optionally for a customer or project and billable at an hourly rate. Time posts nothing:
/// billable time becomes invoice lines (the invoice posts the income), and its cost (hours × the worker's cost rate
/// when entered) counts toward project profitability. A running timer is an entry with <see cref="StartedAt"/> set
/// and no hours yet. Entries can be changed or deleted until they're invoiced.
/// </summary>
public sealed class TimeEntry
{
    public const decimal MaxHours = 24m;

    private TimeEntry() { }

    public Guid Id { get; private set; }
    public Guid WorkerId { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Hours { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? ItemId { get; private set; }
    public bool Billable { get; private set; }

    /// <summary>Per hour charged to the customer (0 when not billable).</summary>
    public decimal BillRate { get; private set; }

    /// <summary>Where the bill rate came from ("Acme · Partner", "Entered"); null when not billable.</summary>
    public string? RateSource { get; private set; }

    /// <summary>The worker's cost rate when the time was entered.</summary>
    public decimal CostRate { get; private set; }

    public string? Notes { get; private set; }

    /// <summary>When a running timer started; null once stopped (or for time entered by hand).</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    public Guid? InvoiceId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsRunning => StartedAt is not null;

    /// <summary>What it's billed at: its worked value, unless it's been written up or down.</summary>
    public decimal Amount => Billable ? BilledAmount ?? Worked : 0m;

    /// <summary>Hours at the rate, as worked.</summary>
    public decimal Worked => Billable ? decimal.Round(Hours * BillRate, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Set when it's billed at something other than its worked value.</summary>
    public decimal? BilledAmount { get; private set; }

    public string? WriteDownReason { get; private set; }
    public DateOnly? WrittenDownOn { get; private set; }
    public string? WrittenDownBy { get; private set; }

    /// <summary>Written down to nothing: it won't be billed.</summary>
    public bool WrittenOff => BilledAmount == 0m;

    /// <summary>The rate for an invoice line, so hours at it come to <see cref="Amount"/>.</summary>
    public decimal RateBilled => BilledAmount is { } billed && Hours > 0m ? decimal.Round(billed / Hours, 4, MidpointRounding.AwayFromZero) : BillRate;

    /// <summary>Bills it at another amount, up or down, with a reason. Zero writes it off.</summary>
    public void Adjust(decimal billed, string reason, DateOnly on, string by)
    {
        EnsureEditable();
        if (!Billable || IsRunning)
            throw new DomainException("time.not_billable", "Only stopped, billable time can be written up or down.");
        Money.EnsureCents(billed);
        if (billed < 0m)
            throw new DomainException("time.adjust_negative", "Time can't be billed below zero.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("time.adjust_reason", "Say why this time is written up or down.");
        BilledAmount = billed == Worked ? null : billed;
        WriteDownReason = BilledAmount is null ? null : TextCleaning.Cut(reason.Trim(), 200);
        WrittenDownOn = BilledAmount is null ? null : on;
        WrittenDownBy = BilledAmount is null ? null : by;
    }

    /// <summary>A new bill rate from the rate card, for time not invoiced yet.</summary>
    public void Rerate(decimal rate, string? source)
    {
        EnsureEditable();
        if (!Billable)
            throw new DomainException("time.not_billable", "Only billable time has a bill rate.");
        BillRate = rate;
        RateSource = source is { Length: > 100 } text ? text[..100] : source;
    }

    /// <summary>Back to its worked value.</summary>
    public void ClearAdjustment()
    {
        EnsureEditable();
        (BilledAmount, WriteDownReason, WrittenDownOn, WrittenDownBy) = (null, null, null, null);
    }

    public decimal Cost => decimal.Round(Hours * CostRate, 2, MidpointRounding.AwayFromZero);

    public static TimeEntry Create(TimeEntryDetails details, decimal billRate, decimal costRate, DateTimeOffset createdAt, string? rateSource = null)
    {
        var entry = new TimeEntry { Id = Guid.CreateVersion7(), CreatedAt = createdAt.ToUniversalTime() };
        entry.Set(details, billRate, costRate, running: false, rateSource);
        return entry;
    }

    /// <summary>A running timer: hours are filled in by <see cref="Stop"/>.</summary>
    public static TimeEntry Start(TimeEntryDetails details, decimal billRate, decimal costRate, DateTimeOffset startedAt, string? rateSource = null)
    {
        var entry = new TimeEntry { Id = Guid.CreateVersion7(), CreatedAt = startedAt.ToUniversalTime() };
        entry.Set(details with { Hours = 0m }, billRate, costRate, running: true, rateSource);
        entry.StartedAt = startedAt.ToUniversalTime();
        return entry;
    }

    /// <summary>Stops the timer: the hours are the minutes elapsed (at least one), to two decimals of an hour.</summary>
    public void Stop(DateTimeOffset now)
    {
        if (StartedAt is not { } started)
            throw new DomainException("time.not_running", "That timer isn't running.");
        var minutes = Math.Max(1m, Math.Round((decimal)(now - started).TotalMinutes, MidpointRounding.AwayFromZero));
        Hours = Math.Min(MaxHours, decimal.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero));
        StartedAt = null;
    }

    /// <summary>
    /// Rounds the hours up to a whole number of <paramref name="minutes"/> (to two decimals of an hour, at most a day).
    /// Hours are to a hundredth (ten minutes are 0.17), so up to 0.3 of a minute is that rounding, not more work.
    /// </summary>
    public void RoundUpTo(int minutes)
    {
        if (minutes <= 0 || Hours <= 0m)
            return;
        var steps = Math.Max(1m, decimal.Ceiling((Hours * 60m - 0.3m) / minutes));
        Hours = Math.Min(MaxHours, decimal.Round(steps * minutes / 60m, 2, MidpointRounding.AwayFromZero));
    }

    public void Update(TimeEntryDetails details, decimal billRate, decimal costRate, string? rateSource = null)
    {
        EnsureEditable();
        var before = (Hours, BillRate, Billable, CustomerId);
        Set(details, billRate, costRate, running: IsRunning, rateSource);

        // A write-down is of that work at that value: other work is billed as worked.
        if (before != (Hours, BillRate, Billable, CustomerId))
            ClearAdjustment();
    }

    public void EnsureEditable()
    {
        if (InvoiceId is not null)
            throw new DomainException("time.invoiced", "This time is on an invoice. Void the invoice first.");
    }

    public void MarkInvoiced(Guid invoiceId)
    {
        if (!Billable || IsRunning)
            throw new DomainException("time.not_billable", "Only stopped, billable time can be invoiced.");
        if (InvoiceId is not null)
            throw new DomainException("time.already_invoiced", "That time is already on an invoice.");
        InvoiceId = invoiceId;
    }

    public void ClearInvoice() => InvoiceId = null;

    /// <summary>The invoice a credit memo took this time off (<see cref="TakenBackMemoId"/>), and what it was billed there.</summary>
    public Guid? TakenBackInvoiceId { get; private set; }

    public Guid? TakenBackMemoId { get; private set; }
    public decimal? TakenBackAmount { get; private set; }

    /// <summary>Off its invoice by a credit memo: waiting to be billed again, until the memo is voided.</summary>
    public void TakeBack(Guid memoId)
    {
        (TakenBackInvoiceId, TakenBackMemoId, TakenBackAmount) = (InvoiceId, memoId, Amount);
        InvoiceId = null;
    }

    /// <summary>The credit memo was voided, so its invoice bills the time again (<paramref name="onInvoice"/> while that invoice stands).</summary>
    public void UndoTakeBack(bool onInvoice)
    {
        if (onInvoice && InvoiceId is null && TakenBackInvoiceId is { } invoice && Billable)
        {
            var billed = TakenBackAmount is { } amount && amount != Worked ? amount : (decimal?)null;
            if (billed is null)
                ClearAdjustment();
            else
                BilledAmount = billed;
            InvoiceId = invoice;
        }

        (TakenBackInvoiceId, TakenBackMemoId, TakenBackAmount) = (null, null, null);
    }

    internal static void CheckRate(decimal rate, string name)
    {
        if (rate < 0m || rate > 100_000m || decimal.Round(rate, 4) != rate)
            throw new DomainException("time.rate_invalid", $"{name} is an amount from 0 with at most 4 decimals.");
    }

    private void Set(TimeEntryDetails details, decimal billRate, decimal costRate, bool running, string? rateSource)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (!running && (details.Hours <= 0m || details.Hours > MaxHours || decimal.Round(details.Hours, 2) != details.Hours))
            throw new DomainException("time.hours_invalid", "Hours are above 0 and at most 24, with at most 2 decimals.");
        if (details.Billable && (details.CustomerId is null || details.ItemId is null))
            throw new DomainException("time.billable_needs_customer", "Billable time needs a customer and a service.");
        CheckRate(billRate, "Bill rate");
        CheckRate(costRate, "Cost rate");
        WorkerId = details.WorkerId;
        Date = details.Date;
        Hours = details.Hours;
        CustomerId = details.CustomerId;
        ItemId = details.ItemId;
        Billable = details.Billable;
        BillRate = details.Billable ? billRate : 0m;
        RateSource = details.Billable && rateSource is { Length: > 0 } source ? (source.Length > 100 ? source[..100] : source) : null;
        CostRate = costRate;
        Notes = Text.Optional(details.Notes, 1000, "time.notes_too_long", "Notes");
    }
}

/// <param name="BillRate">Per mile charged to the customer when billable.</param>
public sealed record MileageDetails(
    DateOnly Date,
    decimal Miles,
    string Purpose,
    Guid? WorkerId = null,
    string? Vehicle = null,
    string? FromPlace = null,
    string? ToPlace = null,
    Guid? CustomerId = null,
    bool Billable = false,
    decimal BillRate = 0m);

/// <summary>
/// A business trip by car, for the mileage log (deductible at the standard rate for its year) and, when billable,
/// for charging a customer per mile on an invoice. Posts nothing.
/// </summary>
public sealed class MileageTrip
{
    private MileageTrip() => Purpose = string.Empty;

    public Guid Id { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Miles { get; private set; }
    public string Purpose { get; private set; }
    public Guid? WorkerId { get; private set; }
    public string? Vehicle { get; private set; }
    public string? FromPlace { get; private set; }
    public string? ToPlace { get; private set; }
    public Guid? CustomerId { get; private set; }
    public bool Billable { get; private set; }
    public decimal BillRate { get; private set; }
    public Guid? InvoiceId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The miles at the rate, before any write-down.</summary>
    public decimal Worked => decimal.Round(Miles * BillRate, 2, MidpointRounding.AwayFromZero);

    public decimal Amount => Billable ? BilledAmount ?? Worked : 0m;

    /// <summary>What's billed when written up or down in a billing run (zero writes it off); null bills it as worked.</summary>
    public decimal? BilledAmount { get; private set; }

    public string? WriteDownReason { get; private set; }
    public DateOnly? WrittenDownOn { get; private set; }
    public string? WrittenDownBy { get; private set; }

    /// <summary>The rate per mile for an invoice line, so the miles at it come to <see cref="Amount"/>.</summary>
    public decimal RateBilled => BilledAmount is { } billed && Miles > 0m ? decimal.Round(billed / Miles, 4, MidpointRounding.AwayFromZero) : BillRate;

    /// <summary>
    /// Bills the trip at another amount, with a reason (a billing run's write-down). Zero writes it off: it's no longer
    /// billable, and the reason stays.
    /// </summary>
    public void Adjust(decimal billed, string reason, DateOnly on, string by)
    {
        if (InvoiceId is not null)
            throw new DomainException("mileage.invoiced", "This trip is on an invoice. Void the invoice first.");
        if (!Billable)
            throw new DomainException("mileage.not_billable", "Only billable mileage can be written up or down.");
        Money.EnsureCents(billed);
        if (billed < 0m)
            throw new DomainException("mileage.adjust_negative", "Mileage can't be billed below zero.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("mileage.adjust_reason", "Say why this trip is written up or down.");
        BilledAmount = billed == Worked ? null : billed;
        WriteDownReason = BilledAmount is null ? null : TextCleaning.Cut(reason.Trim(), 200);
        WrittenDownOn = BilledAmount is null ? null : on;
        WrittenDownBy = BilledAmount is null ? null : by;
        if (billed == 0m)
            Billable = false;
    }

    public static MileageTrip Create(MileageDetails details, DateTimeOffset createdAt)
    {
        var trip = new MileageTrip { Id = Guid.CreateVersion7(), CreatedAt = createdAt.ToUniversalTime() };
        trip.Update(details);
        return trip;
    }

    public void Update(MileageDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (InvoiceId is not null)
            throw new DomainException("mileage.invoiced", "This trip is on an invoice. Void the invoice first.");
        var before = (Miles, BillRate, Billable, CustomerId);
        if (details.Miles <= 0m || details.Miles > 10_000m || decimal.Round(details.Miles, 1) != details.Miles)
            throw new DomainException("mileage.miles_invalid", "Miles are above 0, with at most one decimal.");
        if (details.Billable && details.CustomerId is null)
            throw new DomainException("mileage.billable_needs_customer", "Billable mileage needs a customer.");
        TimeEntry.CheckRate(details.BillRate, "Rate per mile");
        Date = details.Date;
        Miles = details.Miles;
        Purpose = Text.Optional(details.Purpose, 500, "mileage.purpose_too_long", "Purpose")
            ?? throw new DomainException("mileage.purpose_required", "Enter the business purpose of the trip.");
        WorkerId = details.WorkerId;
        Vehicle = Text.Optional(details.Vehicle, 100, "mileage.vehicle_too_long", "Vehicle");
        FromPlace = Text.Optional(details.FromPlace, 200, "mileage.place_too_long", "From");
        ToPlace = Text.Optional(details.ToPlace, 200, "mileage.place_too_long", "To");
        CustomerId = details.CustomerId;
        Billable = details.Billable;
        BillRate = details.Billable ? details.BillRate : 0m;

        // A write-down is of that trip at that value, as for time: a new purpose or route keeps it.
        if (before != (Miles, BillRate, Billable, CustomerId))
            (BilledAmount, WriteDownReason, WrittenDownOn, WrittenDownBy) = (null, null, null, null);
    }

    /// <summary>The bill that paid the person back for the trip (to their vendor record); null until then.</summary>
    public Guid? ReimbursedBillId { get; private set; }

    public void MarkReimbursed(Guid billId) => ReimbursedBillId = billId;

    public void MarkInvoiced(Guid invoiceId)
    {
        if (!Billable)
            throw new DomainException("mileage.not_billable", "Only billable mileage can be invoiced.");
        if (InvoiceId is not null)
            throw new DomainException("mileage.already_invoiced", "That trip is already on an invoice.");
        InvoiceId = invoiceId;
    }

    public void ClearInvoice() => InvoiceId = null;
}

/// <summary>The standard mileage rate for business use of a car in a calendar year, per mile.</summary>
public sealed class MileageRate
{
    private MileageRate() { }

    public int Year { get; private set; }
    public decimal Rate { get; private set; }

    /// <summary>IRS business standard mileage rates; years not listed (or overridden) are entered by the user.</summary>
    public static readonly IReadOnlyDictionary<int, decimal> Standard = new Dictionary<int, decimal>
    {
        [2023] = 0.655m,
        [2024] = 0.67m,
        [2025] = 0.70m,
        [2026] = 0.725m,
    };

    /// <summary>
    /// Rates the IRS raised during a year, by the first day of the new one (<see cref="Standard"/> has the rate the year
    /// began with): 76 cents from July 1, 2026 (Announcement 2026-11). A company's own rate for the year stands for all of it.
    /// </summary>
    public static readonly IReadOnlyList<(DateOnly From, decimal Rate)> Raised = [(new DateOnly(2026, 7, 1), 0.76m)];

    /// <summary>The rate on the day: its year's, else the latest before it, since a new year's trips shouldn't cost nothing until its rate is announced.</summary>
    public static decimal For(IReadOnlyDictionary<int, decimal> rates, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var year = rates.Keys.Where(y => y <= date.Year).DefaultIfEmpty(0).Max();
        if (!rates.TryGetValue(year, out var rate))
            return 0m;
        return Standard.TryGetValue(year, out var standard) && rate == standard
            ? Raised.Where(r => r.From.Year == year && r.From <= date).Select(r => r.Rate).DefaultIfEmpty(rate).Last()
            : rate;
    }

    public static MileageRate Create(int year, decimal rate)
    {
        var r = new MileageRate { Year = year };
        r.Set(rate);
        return r;
    }

    public void Set(decimal rate)
    {
        if (Year is < 2000 or > 2100)
            throw new DomainException("mileage.year_invalid", "Enter a year from 2000 to 2100.");
        if (rate < 0m || rate > 10m || decimal.Round(rate, 4) != rate)
            throw new DomainException("mileage.rate_invalid", "The rate is an amount per mile from 0 to 10, with at most 4 decimals.");
        Rate = rate;
    }
}
