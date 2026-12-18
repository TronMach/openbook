using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;

namespace OpenBook.Web.Security;

/// <summary>
/// The challenges passkeys answer: a random value, wrapped so the page can carry it and only this server can have made
/// it, good for 15 minutes and for one answer.
/// </summary>
public sealed class PasskeyChallenges(IDataProtectionProvider protection)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly ITimeLimitedDataProtector _protector = protection.CreateProtector("OpenBook.Passkey").ToTimeLimitedDataProtector();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new(StringComparer.Ordinal);

    /// <param name="userId">Whose passkey is being added; null for signing in.</param>
    public (string Challenge, string Token) Make(Guid? userId)
    {
        var challenge = WebAuthn.Challenge();
        return (challenge, _protector.Protect($"{userId}|{challenge}", Lifetime));
    }

    /// <summary>The challenge inside, once; null when it's lapsed, used, for someone else, or not ours.</summary>
    public string? Take(string? token, Guid? userId)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4000)
            return null;
        try
        {
            if (_protector.Unprotect(token).Split('|') is not [var who, var challenge] || who != userId.ToString())
                return null;
            var now = DateTimeOffset.UtcNow;
            foreach (var (old, at) in _used)
                if (now - at > Lifetime)
                    _used.TryRemove(old, out _);
            return _used.TryAdd(challenge, now) ? challenge : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Adding, removing and signing in with passkeys: ordinary form posts, filled in by passkeys.js.</summary>
public static partial class PasskeyEndpoints
{
    /// <summary>The address the browser must be at, and the site a passkey is for (its host).</summary>
    public static (string Origin, string Site) Here(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ($"{request.Scheme}://{request.Host}", request.Host.Host);
    }

    public static IEndpointRouteBuilder MapPasskeyEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: token, credentialId, clientData, authenticatorData, signature, returnUrl.
        app.MapPost("/login/passkey", async (IFormCollection form, HttpContext http, PasskeyService passkeys, PasskeyChallenges challenges, ILoggerFactory logs, CancellationToken ct) =>
        {
            var (origin, site) = Here(http.Request);
            var back = WebSecurity.SafeReturnUrl(form["returnUrl"]);
            var result = challenges.Take(form["token"], null) is { } challenge
                ? await passkeys.SignInAsync(new PasskeyAnswer(form["credentialId"], form["clientData"], form["authenticatorData"], form["signature"]), challenge, origin, site, ct)
                : new SignInResult(SignInStatus.InvalidCode);
            var log = logs.CreateLogger("OpenBook.SignIn");
            if (result.Status == SignInStatus.Succeeded)
            {
                LogAccepted(log, result.User!.Username, http.Connection.RemoteIpAddress);
                return Results.LocalRedirect(await WebSecurity.CompleteSignInAsync(http, result, back));
            }

            LogRefused(log, http.Connection.RemoteIpAddress, result.Status, result.Refusal ?? "-");
            var why = result.Status switch { SignInStatus.InvalidCode => "lapsed", SignInStatus.SsoRequired => "sso", SignInStatus.LockedOut => "locked", _ => "refused" };
            return Results.LocalRedirect($"/login?passkey={why}&returnUrl={Uri.EscapeDataString(back)}");
        }).AllowAnonymous();

        // Fields: token, password, name, clientData, attestationObject, authenticatorData, publicKey, algorithm.
        app.MapPost("/account/passkeys/add", async (IFormCollection form, HttpContext http, PasskeyService passkeys, TrustedDeviceService devices, PasskeyChallenges challenges,
            Diagnostics.AdminAlerts alerts, OpenBook.Application.IClock clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            var (origin, site) = Here(http.Request);
            var user = http.User.GetUserId();
            try
            {
                var challenge = challenges.Take(form["token"], user) ?? throw new DomainException("passkey.lapsed", "That took too long. Try again.");
                _ = int.TryParse(form["algorithm"], System.Globalization.CultureInfo.InvariantCulture, out var algorithm);
                // Where an approved device is needed and this session isn't on one, an admin approves the new passkey first.
                var session = http.User.GetSessionId();
                var approved = session is { } id && await devices.ApprovesOwnPasskeysAsync(id, http.Connection.RemoteIpAddress, http.CameFromOutside(), ct);
                // A passkey for the outside port's web name, made on the ordinary port: the name is only the Host header,
                // which a script chooses, so it waits for an admin as one added at the outside port does.
                if (approved && !http.CameFromOutside() && OutsidePort.IsWebName(http, site))
                    approved = false;
                var made = new NewPasskey(form["clientData"], form["authenticatorData"], form["publicKey"], algorithm, form["attestationObject"]);
                var added = await passkeys.AddAsync(user, form["password"].ToString(), form["name"], made, challenge, origin, site, approved, session, ct);
                if (!approved)
                    alerts.Raise($"device:{added.Id}", "OpenBook: a device waits for your approval", WaitingAlert(http, added), clock.UtcNow);
                return Results.LocalRedirect(approved ? "/account/passkeys?done=added" : "/account/passkeys?done=waiting");
            }
            catch (PasskeyRefusedException ex)
            {
                // Which check, for whoever looks into it: the page only says it wasn't accepted.
                LogNotAdded(logs.CreateLogger("OpenBook.SignIn"), http.User.Identity?.Name, http.Connection.RemoteIpAddress, ex.Reason, UserAgents.Describe(http.Request.Headers.UserAgent) ?? "not known");
                return Results.LocalRedirect($"/account/passkeys?error={Uri.EscapeDataString(ex.Message)}");
            }
            catch (DomainException ex)
            {
                return Results.LocalRedirect($"/account/passkeys?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // An admin approves or removes someone's device (Settings > Sign-in > Trusted devices).
        app.MapPost("/settings/sign-in/devices/{userId:guid}/{id:guid}/approve", async (Guid userId, Guid id, IFormCollection _, TrustedDeviceService devices, CancellationToken ct) =>
        {
            try
            {
                await devices.ApproveAsync(userId, id, ct);
                return Results.LocalRedirect("/settings/sign-in?devices=approved#devices");
            }
            catch (DomainException ex)
            {
                return Results.LocalRedirect($"/settings/sign-in?devicesError={Uri.EscapeDataString(ex.Message)}#devices");
            }
        }).RequireAuthorization();

        app.MapPost("/settings/sign-in/devices/{userId:guid}/{id:guid}/remove", async (Guid userId, Guid id, IFormCollection _, HttpContext http, PasskeyService passkeys, CancellationToken ct) =>
        {
            try
            {
                await passkeys.RemoveAsync(userId, id, http.User.GetSessionId(), ct);
                return Results.LocalRedirect("/settings/sign-in?devices=removed#devices");
            }
            catch (DomainException ex)
            {
                return Results.LocalRedirect($"/settings/sign-in?devicesError={Uri.EscapeDataString(ex.Message)}#devices");
            }
        }).RequireAuthorization();

        app.MapPost("/account/passkeys/{id:guid}/remove", async (Guid id, IFormCollection _, HttpContext http, PasskeyService passkeys, CancellationToken ct) =>
        {
            try
            {
                await passkeys.RemoveAsync(http.User.GetUserId(), id, http.User.GetSessionId(), ct);
                return Results.LocalRedirect("/account/passkeys?done=removed");
            }
            catch (DomainException ex)
            {
                return Results.LocalRedirect($"/account/passkeys?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();
        return app;
    }

    // What the admins are told: enough to recognise the device (or not), nothing that signs anyone in.
    private static string WaitingAlert(HttpContext http, Domain.Companies.UserPasskey passkey) => $"""
        {http.User.Identity?.Name} added a passkey, "{passkey.Name}", that waits for an admin to approve it.

        It works at: {passkey.Site}
        Browser: {UserAgents.Describe(http.Request.Headers.UserAgent) ?? "not known"}
        Address: {http.Connection.RemoteIpAddress?.ToString() ?? "not known"}

        Approve it in OpenBook under Settings > Sign-in > Trusted devices only if you know it's theirs. If it isn't, remove it there and reset their password: someone else knows it.
        """;

    [LoggerMessage(Level = LogLevel.Information, Message = "Passkey accepted for {Username} from {Address}")]
    private static partial void LogAccepted(ILogger logger, string username, System.Net.IPAddress? address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Passkey refused from {Address}: {Outcome} ({Reason})")]
    private static partial void LogRefused(ILogger logger, System.Net.IPAddress? address, SignInStatus outcome, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Passkey not added for {Username} from {Address}: {Reason} ({Browser})")]
    private static partial void LogNotAdded(ILogger logger, string? username, System.Net.IPAddress? address, string reason, string browser);
}
