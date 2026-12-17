namespace OpenBook.Domain.Companies;

/// <summary>
/// One signed-in browser. The sign-in cookie names its session, so a single session can be signed out from another
/// one. A session counts while it isn't ended, carries the user's current security stamp (changing the password or
/// "sign out all other sessions" leaves the others behind), was used within <see cref="IdleLimit"/> and began less than
/// <see cref="AbsoluteLimit"/> ago.
/// </summary>
public sealed class UserSession
{
    /// <summary>How long a session lasts unused; the cookie's sliding expiry is the same.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(8);

    /// <summary>
    /// How long a session lasts however much it's used (ASVS 3.3.2): a tab kept busy still signs in again after this.
    /// Renewing the cookie (a new stamp after a password change on this browser) keeps the session's start.
    /// </summary>
    public static readonly TimeSpan AbsoluteLimit = TimeSpan.FromHours(12);

    /// <summary>Last use is recorded at most this often, so ordinary requests don't write.</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private UserSession() => SecurityStamp = string.Empty;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string SecurityStamp { get; private set; }

    /// <summary>Browser and system, from the user agent ("Chrome on Windows"); null when it didn't say.</summary>
    public string? Device { get; private set; }

    public string? Address { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>The passkey the browser signed in with; null for a password, single sign-on or invitation (2026-11-29).</summary>
    public Guid? PasskeyId { get; private set; }

    /// <summary>
    /// It signed in with a password and a two-factor code (or a browser remembered after one), so the door for the
    /// internet can let it in where <see cref="SignInSettings.OutsideTwoFactor"/> allows (2026-12-17).
    /// </summary>
    public bool WithTwoFactor { get; private set; }

    /// <param name="passkeyId">The passkey it signed in with, if any.</param>
    /// <param name="withTwoFactor">It passed the two-factor step.</param>
    public static UserSession Start(Guid userId, string securityStamp, string? device, string? address, DateTimeOffset now, Guid? passkeyId = null,
        bool withTwoFactor = false) => new()
    {
        Id = Guid.CreateVersion7(),
        UserId = userId,
        SecurityStamp = securityStamp,
        Device = Trim(device, 200),
        Address = Trim(address, 45),
        CreatedAt = now.ToUniversalTime(),
        LastSeenAt = now.ToUniversalTime(),
        PasskeyId = passkeyId,
        WithTwoFactor = withTwoFactor,
    };

    public bool IsCurrent(User user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(user);
        return EndedAt is null && UserId == user.Id && SecurityStamp == user.SecurityStamp && now - LastSeenAt < IdleLimit && now - CreatedAt < AbsoluteLimit;
    }

    /// <returns>True when the last use was recorded (and needs saving).</returns>
    public bool Touch(DateTimeOffset now)
    {
        if (now - LastSeenAt < TouchInterval)
            return false;
        LastSeenAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>The browser keeps its session when its own cookie is re-issued with a new stamp.</summary>
    public void Renew(string securityStamp) => SecurityStamp = securityStamp;

    public void End(DateTimeOffset now) => EndedAt ??= now.ToUniversalTime();

    /// <summary>A session that signed in without a passkey added one on this device: it goes on as signed in with it.</summary>
    public void UsePasskey(Guid passkeyId) => PasskeyId ??= passkeyId;

    private static string? Trim(string? text, int max)
    {
        var t = text?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length > max ? t[..max] : t;
    }
}
