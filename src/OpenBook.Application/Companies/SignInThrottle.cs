using System.Collections.Concurrent;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>
/// Wrong passwords counted per person and address, in memory: after <see cref="User.MaxFailedLogins"/> from one address that
/// address is shut out of that person's account for <see cref="User.LockoutDuration"/>, while they can still sign in from
/// anywhere else. So nobody can keep someone locked out just by knowing their username. What one address can add to
/// the count on the user itself is small, which leaves <see cref="User.MaxFailedLoginsEverywhere"/> for guessing from many.
/// IPv6 addresses count by their /64 network (<see cref="AddressBuckets"/>).
/// </summary>
public sealed class SignInThrottle
{
    private const int MaxTracked = 10_000;

    private readonly ConcurrentDictionary<(Guid User, string Address), (int Failures, DateTimeOffset? Until)> _tries = new();

    // Wrong passwords by the door for the internet (OpenBook:OutsidePort), from all addresses together.
    private readonly ConcurrentDictionary<Guid, (int Failures, DateTimeOffset? Until)> _outside = new();

    /// <summary>Until when this person's password isn't taken from the internet, after too many wrong ones there.</summary>
    public DateTimeOffset? OutsideBlockedUntil(Guid userId, DateTimeOffset now) =>
        _outside.TryGetValue(userId, out var tries) && tries.Until is { } until && until > now ? until : null;

    /// <summary>Counts one; gives the time it's shut until when this one reached the limit.</summary>
    public DateTimeOffset? RecordOutsideFailure(Guid userId, DateTimeOffset now) =>
        _outside.AddOrUpdate(userId, _ => (1, null), (_, tries) =>
            (tries.Until is null ? tries.Failures : 0) + 1 is var count && count >= User.MaxFailedLoginsEverywhere ? (0, now + User.LockoutDuration) : (count, null)).Until;

    public void ClearOutside(Guid userId) => _outside.TryRemove(userId, out _);

    public DateTimeOffset? BlockedUntil(Guid userId, string? address, DateTimeOffset now) =>
        _tries.TryGetValue((userId, AddressBuckets.Of(address)), out var tries) && tries.Until is { } until && until > now ? until : null;

    public void RecordFailure(Guid userId, string? address, DateTimeOffset now)
    {
        if (_tries.Count >= MaxTracked)
            Prune(now);
        _tries.AddOrUpdate((userId, AddressBuckets.Of(address)),
            _ => (1, null),
            (_, tries) => tries.Until is not null
                ? tries.Until > now ? tries : (1, null)
                : tries.Failures + 1 >= User.MaxFailedLogins ? (0, now + User.LockoutDuration) : (tries.Failures + 1, null));
    }

    public void Clear(Guid userId, string? address) => _tries.TryRemove((userId, AddressBuckets.Of(address)), out _);

    /// <summary>A new password starts clean, from everywhere.</summary>
    public void Clear(Guid userId)
    {
        _outside.TryRemove(userId, out _);
        foreach (var key in _tries.Keys.Where(k => k.User == userId).ToList())
            _tries.TryRemove(key, out _);
    }

    /// <summary>A flood of made-up addresses can't grow this for ever: what's run out goes, and failing that everything.</summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (var (key, tries) in _tries)
        {
            if (tries.Until is null || tries.Until <= now)
                _tries.TryRemove(key, out _);
        }

        if (_tries.Count >= MaxTracked)
            _tries.Clear();
    }
}
