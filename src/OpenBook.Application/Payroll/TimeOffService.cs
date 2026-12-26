using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>An employee's place on a policy, with everything its balance is worked out from.</summary>
public sealed record TimeOffAccount(Employee Employee, EmployeeTimeOff Place, TimeOffPolicy Policy, IReadOnlyList<TimeOffEntry> Entries, IReadOnlyList<TimeOffPay> Pays)
{
    public TimeOffBalance Balance(DateOnly asOf) => TimeOffMath.Balance(Policy, Place, Employee.HireDate, Entries, Pays, asOf);
}

/// <summary>One employee on the Time off page: their balances today, and the days recorded that no paycheck has paid yet.</summary>
public sealed record TimeOffRow(Employee Employee, IReadOnlyList<(TimeOffPolicy Policy, TimeOffBalance Balance)> Balances, IReadOnlyList<TimeOffTaken> Waiting)
{
    public decimal WaitingHours(TimeOffKind kind) => Waiting.Where(t => t.Kind == kind).Sum(t => t.Hours);
}

/// <summary>
/// Time off (2026-12-26): sick leave and vacation policies, who is on which, corrections, and the days people were off,
/// which the next paycheck for their period pays. Nothing here posts: time off is wages when it's paid, and unused hours
/// aren't recorded as owed. Paychecks take and earn hours through <see cref="PayrollService"/>.
/// </summary>
public sealed class TimeOffService(IPayrollStore store, PayrollService payroll, IClock clock, ICurrentUser user)
{
    public const string PolicyEntity = "time_off_policy";

    /// <summary>The most weekdays one entry can record.</summary>
    public const int MaxDays = 60;

    private DateOnly Today => CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);

    public Task<IReadOnlyList<TimeOffPolicy>> ListPoliciesAsync(CancellationToken ct = default) => store.ListTimeOffPoliciesAsync(ct);

    /// <summary>Everyone active, and anyone who left with days still waiting to be paid.</summary>
    public async Task<IReadOnlyList<TimeOffRow>> OverviewAsync(CancellationToken ct = default)
    {
        var waiting = (await store.ListTimeOffWaitingAsync(null, ct)).ToLookup(t => t.EmployeeId);
        var employees = (await store.ListEmployeesAsync(ct)).Where(e => e.IsActive || waiting.Contains(e.Id)).OrderBy(e => e.SortName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var accounts = (await payroll.TimeOffAccountsAsync(employees, null, ct)).ToLookup(a => a.Employee.Id);
        return [.. employees.Select(e => new TimeOffRow(e, [.. accounts[e.Id].Select(a => (a.Policy, a.Balance(Today)))], [.. waiting[e.Id]]))];
    }

    /// <summary>One employee's places on policies, for their page.</summary>
    public async Task<IReadOnlyList<TimeOffAccount>> AccountsAsync(Guid employeeId, CancellationToken ct = default) =>
        await payroll.TimeOffAccountsAsync([await EmployeeAsync(employeeId, ct)], null, ct);

    /// <summary>The recorded days off no paycheck has paid yet.</summary>
    public Task<IReadOnlyList<TimeOffTaken>> WaitingAsync(Guid employeeId, CancellationToken ct = default) => store.ListTimeOffWaitingAsync(employeeId, ct);

    /// <summary>The hours recorded and waiting, dated through a day: what a new paycheck for a period ending then starts with.</summary>
    public async Task<TimeOffHours> RecordedAsync(Guid employeeId, DateOnly through, CancellationToken ct = default)
    {
        var mine = (await store.ListTimeOffWaitingAsync(employeeId, ct)).Where(t => t.Date <= through).ToList();
        return TimeOffHours.Of(kind => mine.Where(t => t.Kind == kind).Sum(t => t.Hours));
    }

    /// <summary>
    /// Adds a policy (<paramref name="id"/> null) or changes one's terms. Before the terms change, the new years already begun
    /// under the old ones are kept as they were, so past balances don't move; what paychecks earned never does.
    /// </summary>
    /// <param name="everyone">Put every active employee with no policy of its kind on it, from today with no hours.</param>
    public async Task<TimeOffPolicy> SavePolicyAsync(Guid? id, TimeOffPolicyCommand command, bool everyone = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await payroll.EnsureOnAsync(ct);
        var policies = await store.ListTimeOffPoliciesAsync(ct);
        if (policies.Any(p => p.Id != id && string.Equals(p.Name, command.Name?.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("time_off.name_taken", "Another policy has that name.");
        var places = await store.ListTimeOffPlacesAsync(null, ct);
        TimeOffPolicy policy;
        string? before = null;
        if (id is { } existing)
        {
            policy = policies.SingleOrDefault(p => p.Id == existing) ?? throw new EntityNotFoundException(PolicyEntity, existing);
            before = Snapshot(policy);
            if (!command.IsActive && places.Any(p => p.PolicyId == policy.Id))
                throw new DomainException("time_off.in_use", "Employees are on this policy. Move them to another one, or take them off it, before you retire it.");
            await KeepYearsAsync([.. places.Where(p => p.PolicyId == policy.Id)], ct);
            policy.Update(command);
        }
        else
        {
            policy = TimeOffPolicy.Create(command);
            store.Add(policy);
        }

        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, before is null ? AuditAction.Created : AuditAction.Updated, PolicyEntity, policy.Id, before, Snapshot(policy)));
        if (everyone)
        {
            foreach (var employee in (await store.ListEmployeesAsync(ct)).Where(e => e.IsActive && !places.Any(p => p.EmployeeId == e.Id && p.Kind == policy.Kind)))
                Place(employee, policy, null, Today, 0m);
        }

        await store.SaveChangesAsync(ct);
        return policy;
    }

    /// <summary>Puts an employee on a policy of a kind (or another one, their balance kept), or takes them off it with null.</summary>
    /// <param name="openingHours">Their balance on <paramref name="startsOn"/>, before that day's paycheck.</param>
    public async Task SetPlaceAsync(Guid employeeId, TimeOffKind kind, Guid? policyId, DateOnly startsOn, decimal openingHours, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var employee = await EmployeeAsync(employeeId, ct);
        var place = (await store.ListTimeOffPlacesAsync(employeeId, ct)).SingleOrDefault(p => p.Kind == kind);
        if (policyId is not { } wanted)
        {
            if (place is null)
                return;
            store.Remove(place);
            Audit(employee, new { TimeOff = kind.ToString(), Policy = await PolicyNameAsync(place.PolicyId, ct), place.StartsOn, place.OpeningHours }, new { TimeOff = kind.ToString(), Policy = (string?)null });
        }
        else
        {
            var policy = (await store.ListTimeOffPoliciesAsync(ct)).SingleOrDefault(p => p.Id == wanted) ?? throw new EntityNotFoundException(PolicyEntity, wanted);
            if (policy.Kind != kind)
                throw new DomainException("time_off.kind", "Choose a policy of the same kind.");
            if (!policy.IsActive)
                throw new DomainException("time_off.retired", $"{policy.Name} is retired. Choose another policy.");
            if (place is not null && place.PolicyId != policy.Id)
                await KeepYearsAsync([place], ct);
            Place(employee, policy, place, startsOn, openingHours);
        }

        await store.SaveChangesAsync(ct);
    }

    /// <summary>Adds hours to a balance, or takes them off, with why.</summary>
    public async Task CorrectAsync(Guid employeeId, TimeOffKind kind, DateOnly date, decimal hours, string? note, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var employee = await EmployeeAsync(employeeId, ct);
        var place = (await store.ListTimeOffPlacesAsync(employeeId, ct)).SingleOrDefault(p => p.Kind == kind)
            ?? throw new DomainException("time_off.no_policy", $"{employee.Name} isn't on a policy of that kind.");
        if (date < place.StartsOn || date > Today)
            throw new DomainException("time_off.correction_date", $"Date the correction from {place.StartsOn:d} to today.");
        var entry = TimeOffEntry.Correction(employeeId, kind, date, hours, note, clock.UtcNow, user.Actor);
        store.Add(entry);
        Audit(employee, null, new { TimeOff = kind.ToString(), Correction = entry.Hours, entry.Date, entry.Note });
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Records days off for one employee: each weekday from the first day to the last (or the one day, whatever it is).</summary>
    public async Task<IReadOnlyList<TimeOffTaken>> RecordAsync(Guid employeeId, TimeOffKind kind, DateOnly from, DateOnly to, decimal hoursEachDay, string? note, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var employee = await EmployeeAsync(employeeId, ct);
        if (to < from)
            throw new DomainException("time_off.days", "The last day off is before the first.");
        List<DateOnly> days = from == to ? [from] : Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Take(MaxDays + 1).ToList();
        if (days.Count is 0 or > MaxDays)
            throw new DomainException("time_off.days", days.Count == 0 ? "Those days are a weekend. Record a weekend day by itself." : $"Record up to {MaxDays} weekdays at a time.");
        var taken = await AddAsync([employee], kind, days, hoursEachDay, note, ct);
        await store.SaveChangesAsync(ct);
        return taken;
    }

    /// <summary>Records a holiday for everyone employed that day who doesn't have one on it already.</summary>
    /// <returns>How many people it was recorded for.</returns>
    public async Task<int> RecordHolidayAsync(DateOnly date, decimal hours, string? note, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var has = (await store.ListTimeOffWaitingAsync(null, ct)).Where(t => t.Kind == TimeOffKind.Holiday && t.Date == date).Select(t => t.EmployeeId).ToHashSet();
        var staff = (await store.ListEmployeesAsync(ct)).Where(e => e.EmployedDuring(date, date) && !has.Contains(e.Id)).ToList();
        if (staff.Count == 0)
            throw new DomainException("time_off.nobody", has.Count > 0 ? "Everyone has that holiday already." : "No one is employed on that day.");
        await AddAsync(staff, TimeOffKind.Holiday, [date], hours, note, ct);
        await store.SaveChangesAsync(ct);
        return staff.Count;
    }

    /// <summary>Removes a recorded day off that no paycheck has paid.</summary>
    public async Task<Guid> RemoveAsync(Guid takenId, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var taken = (await store.ListTimeOffWaitingAsync(null, ct)).SingleOrDefault(t => t.Id == takenId)
            ?? throw new DomainException("time_off.gone", "That day off was removed already, or a paycheck has paid it. To change a paid one, void its paycheck.");
        store.Remove(taken);
        Audit(await EmployeeAsync(taken.EmployeeId, ct), Describe(taken.Kind, [taken.Date], taken.Hours, taken.Note), null);
        await store.SaveChangesAsync(ct);
        return taken.EmployeeId;
    }

    private async Task<List<TimeOffTaken>> AddAsync(List<Employee> staff, TimeOffKind kind, List<DateOnly> days, decimal hours, string? note, CancellationToken ct)
    {
        var already = await store.ListTimeOffWaitingAsync(staff.Count == 1 ? staff[0].Id : null, ct);
        var added = new List<TimeOffTaken>();
        foreach (var employee in staff)
        {
            foreach (var day in days)
            {
                if (!employee.EmployedDuring(day, day))
                    throw new DomainException("time_off.not_employed", $"{employee.Name} wasn't employed on {day:d}, by the dates on their page.");
                if (already.Where(t => t.EmployeeId == employee.Id && t.Date == day).Sum(t => t.Hours) + hours > 24m)
                    throw new DomainException("time_off.hours", $"{employee.Name} would have more than 24 hours off on {day:d}.");
                var taken = TimeOffTaken.Create(employee.Id, kind, day, hours, note, clock.UtcNow, user.Actor);
                store.Add(taken);
                added.Add(taken);
            }

            Audit(employee, null, Describe(kind, days, hours, note));
        }

        return added;
    }

    private static object Describe(TimeOffKind kind, List<DateOnly> days, decimal hours, string? note) =>
        new { DaysOff = kind.ToString(), From = days[0], To = days[^1], HoursEachDay = hours, Note = note };

    private void Place(Employee employee, TimeOffPolicy policy, EmployeeTimeOff? place, DateOnly startsOn, decimal openingHours)
    {
        object? before = place is null ? null : new { TimeOff = place.Kind.ToString(), place.StartsOn, place.OpeningHours };
        if (place is null)
            store.Add(EmployeeTimeOff.Create(employee.Id, policy, startsOn, openingHours));
        else
            place.Update(policy, startsOn, openingHours);
        Audit(employee, before, new { TimeOff = policy.Kind.ToString(), Policy = policy.Name, StartsOn = startsOn, OpeningHours = openingHours });
    }

    /// <summary>Writes down the years already begun as the terms now have them, before the terms change.</summary>
    private async Task KeepYearsAsync(List<EmployeeTimeOff> places, CancellationToken ct)
    {
        var ids = places.Select(p => p.Id).ToHashSet();
        var staff = (await store.ListEmployeesAsync(ct)).Where(e => places.Any(p => p.EmployeeId == e.Id)).ToList();
        foreach (var account in (await payroll.TimeOffAccountsAsync(staff, null, ct)).Where(a => ids.Contains(a.Place.Id)))
        {
            foreach (var turn in account.Balance(Today).Turns)
                store.Add(TimeOffEntry.Turn(account.Employee.Id, account.Place.Kind, turn, clock.UtcNow, user.Actor));
        }
    }

    private async Task<string?> PolicyNameAsync(Guid id, CancellationToken ct) => (await store.ListTimeOffPoliciesAsync(ct)).FirstOrDefault(p => p.Id == id)?.Name;

    private async Task<Employee> EmployeeAsync(Guid id, CancellationToken ct) =>
        await store.GetEmployeeAsync(id, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, id);

    private void Audit(Employee employee, object? before, object? after) =>
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id,
            before is null ? null : JsonSerializer.Serialize(before), after is null ? null : JsonSerializer.Serialize(after)));

    internal static string Snapshot(TimeOffPolicy p) => JsonSerializer.Serialize(new
    {
        p.Name, Kind = p.Kind.ToString(), Earning = p.Earning.ToString(), p.HoursWorkedFor, p.HoursGiven, p.YearlyMax, p.CarryoverMax, p.BalanceMax, p.WaitingDays, p.IsActive,
    });
}
