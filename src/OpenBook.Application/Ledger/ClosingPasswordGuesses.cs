using System.Collections.Concurrent;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Ledger;

/// <summary>
/// Wrong closing date passwords per person, wherever the password is asked for: saving into a closed period
/// (<see cref="PostingEngine"/>) and the Close books page (<see cref="CloseBooksService"/>). Without a limit every
/// save or every try at reopening is a free guess at a password that may be six characters long. One count for
/// both, so ten wrong tries in a quarter of an hour stop the person at either.
/// </summary>
internal static class ClosingPasswordGuesses
{
    private const int Most = 10;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> Tries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Refuses a wrong password (<c>period.wrong_password</c>) and anyone past the limit (<c>period.too_many_tries</c>), right or wrong.</summary>
    public static void Check(IPasswordHasher hasher, string hash, string password, string actor, DateTimeOffset now)
    {
        if (Tries.TryGetValue(actor, out var tries) && tries.Count >= Most && now - tries.Since < Window)
            throw new DomainException("period.too_many_tries", "Too many wrong closing date passwords. Try again in a few minutes.");
        if (hasher.Verify(hash, password) == PasswordCheck.Failed)
        {
            Tries[actor] = tries.Count > 0 && now - tries.Since < Window ? (tries.Count + 1, tries.Since) : (1, now);
            throw new DomainException("period.wrong_password", "That closing date password is incorrect.");
        }

        Tries.TryRemove(actor, out _);
    }
}
