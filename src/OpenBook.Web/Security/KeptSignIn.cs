using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using OpenBook.Application.Companies;

namespace OpenBook.Web.Security;

/// <summary>What <see cref="KeptSignIn"/>'s cookie names.</summary>
/// <param name="IssuedAt">When this cookie was written.</param>
/// <param name="Since">When the password was typed; carried on through each renewal.</param>
public sealed record KeptTicket(Guid UserId, string SecurityStamp, DateTimeOffset? TwoFactorSince, DateTimeOffset IssuedAt, DateTimeOffset Since);

/// <summary>
/// OpenBook Desktop's "Keep me signed in on this computer" (first-day walkthrough, 2026-12-12): the session cookie
/// ends with the browser, so a ticked box leaves this cookie for <see cref="KeepFor"/> (encrypted and time-limited by Data
/// Protection), naming the user, their security stamp, when two-factor was turned on, when the cookie was written and
/// when the password was typed. The sign-in page then starts a new session from it through
/// <see cref="AuthService.SignInKeptAsync"/>, so each session keeps its own limits. A password change, "sign out all
/// other sessions", two-factor turned off or on, and signing out end it: the last not only by deleting this browser's
/// cookie but for every copy of it (the two times are what <c>SignInKeptAsync</c> checks). Desktop only: a server
/// is reached from other computers, where a box like this is how a shared or public machine stays signed in.
/// </summary>
public sealed class KeptSignIn(IDataProtectionProvider provider)
{
    public const string Cookie = "OpenBook.Kept";
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    // v2 (0.24.1) added the two times; a v1 cookie doesn't read, so its browser types the password once more.
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("OpenBook.KeptSignIn.v2").ToTimeLimitedDataProtector();

    /// <param name="now">The app's clock: sessions end by it, and the two are compared.</param>
    /// <param name="since">When the password was typed; null when that is now.</param>
    public void Keep(HttpContext http, AuthenticatedUser user, DateTimeOffset? twoFactorSince, DateTimeOffset now, DateTimeOffset? since = null) =>
        http.Response.Cookies.Append(Cookie,
            _protector.Protect(string.Join('\n', user.Id, user.SecurityStamp,
                twoFactorSince is { } twoFactor ? Ticks(twoFactor) : "-", Ticks(now), Ticks(since ?? now)), KeepFor),
            Options(http, DateTimeOffset.UtcNow + KeepFor));

    public void Forget(HttpContext http)
    {
        if (http.Request.Cookies.ContainsKey(Cookie))
            http.Response.Cookies.Delete(Cookie, Options(http, null));
    }

    /// <summary>What the cookie names, when it's there and still readable.</summary>
    public KeptTicket? Read(HttpContext http)
    {
        var value = http.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(value))
            return null;
        string text;
        try
        {
            text = _protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }

        if (text.Split('\n') is not [var id, var stamp, var twoFactor, var issued, var since] || !Guid.TryParse(id, out var userId)
            || Time(issued) is not { } issuedAt || Time(since) is not { } typedAt)
        {
            return null;
        }

        if (twoFactor == "-")
            return new KeptTicket(userId, stamp, null, issuedAt, typedAt);
        return Time(twoFactor) is { } twoFactorSince ? new KeptTicket(userId, stamp, twoFactorSince, issuedAt, typedAt) : null;
    }

    private static string Ticks(DateTimeOffset time) => time.UtcTicks.ToString(CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(string ticks) =>
        long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t <= DateTimeOffset.MaxValue.UtcTicks
            ? new DateTimeOffset(t, TimeSpan.Zero)
            : null;

    private static CookieOptions Options(HttpContext http, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        Expires = expires,
        IsEssential = true,
    };
}
