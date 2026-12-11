using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Forms;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>What changed about how someone signs in, for the email that tells them.</summary>
public enum SecurityChange
{
    PasswordChanged,
    PasswordReset,
    TwoFactorOn,
    TwoFactorOff,
    RecoveryCodesReplaced,
    PasskeyAdded,
    PasskeysRemoved,
}

/// <summary>
/// Tells people by email when their password, two-factor sign-in or passkeys change (ASVS 2.2.3, 2.5.5), so someone
/// whose account was taken over hears of it. Sent after the change is saved, only to the person's own address and only
/// when email is set up. Best effort: a mail server that's down or slow never undoes or refuses the change, which the
/// audit log records anyway. The message holds no link, so it can't be imitated into a phishing mail that looks like it.
/// </summary>
public sealed class SecurityNotices(IServiceProvider services)
{
    /// <returns>Whether a message went out.</returns>
    public async Task<bool> SendAsync(User user, SecurityChange change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(user.Email))
            return false;
        try
        {
            // Resolved here, not injected: the email service reaches the signed-in user, which reaches sign-in.
            var email = services.GetRequiredService<EmailService>();
            if (!await email.CanSendAsync(ct))
                return false;
            var (subject, what) = Describe(change);
            await email.SendNoticeAsync([user.Email], subject, Body(user.Username, what), ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return false;
        }
    }

    public static (string Subject, string What) Describe(SecurityChange change) => change switch
    {
        SecurityChange.PasswordChanged => ("Your OpenBook password was changed", "Your password was changed."),
        SecurityChange.PasswordReset => ("Your OpenBook password was reset", "Your password was reset by an administrator or on the server, and your passkeys were removed. You've been signed out everywhere."),
        SecurityChange.TwoFactorOn => ("Two-factor sign-in is on for your OpenBook account", "Two-factor sign-in was turned on."),
        SecurityChange.TwoFactorOff => ("Two-factor sign-in is off for your OpenBook account", "Two-factor sign-in was turned off, so a password alone now signs you in."),
        SecurityChange.RecoveryCodesReplaced => ("New OpenBook recovery codes", "New two-factor recovery codes were made, and the old ones no longer work."),
        SecurityChange.PasskeyAdded => ("A passkey was added to your OpenBook account", "A passkey was added, so a device can now sign you in."),
        _ => ("A passkey was removed from your OpenBook account", "A passkey was removed, so that device no longer signs you in."),
    };

    private static string Body(string username, string what) =>
        $"""
        Hello {username},

        {what}

        If this was you, there's nothing to do.

        If it wasn't, ask your OpenBook administrator straight away to reset your password and two-factor sign-in, which signs you out everywhere. The audit log shows what changed and when.

        This message was sent by OpenBook because your sign-in changed. It has no link: open OpenBook the way you usually do.
        """;
}
