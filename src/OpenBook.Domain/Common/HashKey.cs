namespace OpenBook.Domain.Common;

/// <summary>
/// A secret key for a keyed hash (HMAC), one per purpose, made at random the first time it's needed and stored protected
/// by the install's Data Protection keys (<c>ProtectedKey</c>, so <c>rekey-secrets</c> and the PostgreSQL move protect it
/// again). It never changes: a new key would stop earlier hashes matching.
/// </summary>
public sealed class HashKey
{
    /// <summary>The payer's account on checks from customers (<c>CapturedDocument.PayerAccountHash</c>).</summary>
    public const string CheckAccounts = "check-accounts";

    private HashKey()
    {
        Purpose = string.Empty;
        ProtectedKey = string.Empty;
    }

    public string Purpose { get; private set; }

    /// <summary>The key (32 random bytes, Base64), protected.</summary>
    public string ProtectedKey { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static HashKey Create(string purpose, string protectedKey, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedKey);
        return new HashKey { Purpose = purpose, ProtectedKey = protectedKey, CreatedAt = now.ToUniversalTime() };
    }
}
