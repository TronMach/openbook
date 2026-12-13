using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using OpenBook.Application.Companies;

namespace OpenBook.Web.Security;

/// <summary>
/// OpenBook Desktop's "Keep me signed in on this computer" (first-day walkthrough, 2026-12-12): the session cookie
/// ends with the browser, so a ticked box leaves this cookie for <see cref="KeepFor"/> (encrypted and time-limited by Data
/// Protection), naming the user, their security stamp and when two-factor was turned on. The sign-in page then starts a
/// new session from it through <see cref="AuthService.SignInKeptAsync"/>, so each session keeps its own limits. A password
/// change, "sign out all other sessions", two-factor turned off or on, and signing out forget it. Desktop only: a server
/// is reached from other computers, where a box like this is how a shared or public machine stays signed in.
/// </summary>
public sealed class KeptSignIn(IDataProtectionProvider provider)
{
    public const string Cookie = "OpenBook.Kept";
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("OpenBook.KeptSignIn.v1").ToTimeLimitedDataProtector();

    public void Keep(HttpContext http, AuthenticatedUser user, DateTimeOffset? twoFactorSince) =>
        http.Response.Cookies.Append(Cookie,
            _protector.Protect(string.Join('\n', user.Id, user.SecurityStamp,
                twoFactorSince is { } since ? since.UtcTicks.ToString(CultureInfo.InvariantCulture) : "-"), KeepFor),
            Options(http, DateTimeOffset.UtcNow + KeepFor));

    public void Forget(HttpContext http)
    {
        if (http.Request.Cookies.ContainsKey(Cookie))
            http.Response.Cookies.Delete(Cookie, Options(http, null));
    }

    /// <summary>What the cookie names, when it's there and still readable.</summary>
    public (Guid UserId, string SecurityStamp, DateTimeOffset? TwoFactorSince)? Read(HttpContext http)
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

        if (text.Split('\n') is not [var id, var stamp, var ticks] || !Guid.TryParse(id, out var userId))
            return null;
        if (ticks == "-")
            return (userId, stamp, null);
        return long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t)
            ? (userId, stamp, new DateTimeOffset(t, TimeSpan.Zero))
            : null;
    }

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
