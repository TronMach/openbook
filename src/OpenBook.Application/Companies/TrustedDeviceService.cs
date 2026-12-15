using System.Net;
using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>
/// Trusted devices (2026-11-29): where only a passkey an admin approved may be used (<see cref="SignInSettings.DeviceRule"/>),
/// checked on every request a browser session makes, and approving the passkeys that wait.
/// </summary>
public sealed class TrustedDeviceService(ICompanyStore store, IClock clock, ICurrentUser currentUser)
{
    private const string SettingsEntity = "sign_in_settings";
    private const string UserEntity = "user";

    /// <summary>
    /// Whether this session may only add a passkey: the rule asks for an approved device where the request comes from, and
    /// the session didn't sign in with one (or it has been removed, or isn't approved yet).
    /// </summary>
    /// <param name="fromOutside">It came in by the door for the internet, where an approved device is needed whatever the rule.</param>
    public async Task<bool> NeedsDeviceAsync(Guid sessionId, IPAddress? address, bool fromOutside, CancellationToken ct = default)
    {
        if (!fromOutside && (await store.GetSignInSettingsAsync(ct) is not { } settings || !settings.NeedsApprovedDevice(address)))
            return false;
        return !await OnApprovedDeviceAsync(sessionId, ct);
    }

    /// <summary>Whether a passkey this session adds now counts at once: no approved device is needed here, or the session is on one.</summary>
    public async Task<bool> ApprovesOwnPasskeysAsync(Guid sessionId, IPAddress? address, bool fromOutside, CancellationToken ct = default) =>
        !await NeedsDeviceAsync(sessionId, address, fromOutside, ct);

    /// <summary>
    /// Chooses where approved devices are needed. The admin saving it must not be shut out by it: from where they are, the
    /// session they're saving from must still count.
    /// </summary>
    /// <exception cref="DomainException">The rule or a network can't be read, or it would shut out the session saving it.</exception>
    public async Task<SignInSettings> SetRuleAsync(DeviceRule rule, string? trustedNetworks, Guid sessionId, IPAddress? address, CancellationToken ct = default)
    {
        // Checked on a copy, so a refusal leaves nothing changed in this scope for a later save to write.
        var proposed = SignInSettings.Create();
        proposed.RequireDevices(rule, trustedNetworks);
        if (proposed.NeedsApprovedDevice(address) && !await OnApprovedDeviceAsync(sessionId, ct))
            throw new DomainException("device.would_lock_out", address is not null && rule == DeviceRule.OutsideTrustedNetworks
                ? $"OpenBook sees you at {address}, outside the trusted networks, and you didn't sign in with an approved passkey: this would shut you out. Sign in with one first, or list the network you're on."
                : "You didn't sign in with an approved passkey, so this would shut you out. Add a passkey and sign in with it first.");

        var settings = await store.GetSignInSettingsAsync(ct);
        string? before = null;
        var created = settings is null;
        if (settings is null)
            settings = SignInSettings.Create();
        else
            before = SingleSignOnService.Snapshot(settings);
        settings.RequireDevices(rule, trustedNetworks);
        if (created)
            store.Add(settings);
        store.Add(AuditRecord.Create(clock.UtcNow, currentUser.Actor, created ? AuditAction.Created : AuditAction.Updated, SettingsEntity, settings.Id, before, SingleSignOnService.Snapshot(settings)));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>Turns the rule off: the console's way back in for a company whose admins have no approved device left.</summary>
    /// <returns>False when it was already off.</returns>
    public async Task<bool> AllowAnyDeviceAsync(string actor, CancellationToken ct = default)
    {
        if (await store.GetSignInSettingsAsync(ct) is not { DeviceRule: not DeviceRule.AnyDevice } settings)
            return false;
        var before = SingleSignOnService.Snapshot(settings);
        settings.RequireDevices(DeviceRule.AnyDevice, settings.TrustedNetworks);
        store.Add(AuditRecord.Create(clock.UtcNow, actor, AuditAction.Updated, SettingsEntity, settings.Id, before, SingleSignOnService.Snapshot(settings)));
        await store.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>An admin approves a passkey that waits; sessions signed in with it count from their next request.</summary>
    public async Task<UserPasskey> ApproveAsync(Guid userId, Guid passkeyId, CancellationToken ct = default)
    {
        var owner = await store.GetUserAsync(userId, ct) ?? throw new EntityNotFoundException(UserEntity, userId);
        var passkey = (await store.ListPasskeysAsync(userId, ct)).FirstOrDefault(p => p.Id == passkeyId) ?? throw new EntityNotFoundException("passkey", passkeyId);
        passkey.Approve(currentUser.Actor, clock.UtcNow);
        store.Add(AuditRecord.Create(clock.UtcNow, currentUser.Actor, AuditAction.Updated, UserEntity, owner.Id, null,
            JsonSerializer.Serialize(new { owner.Username, PasskeyApproved = passkey.Name, passkey.Site })));
        await store.SaveChangesAsync(ct);
        return passkey;
    }

    /// <summary>Every passkey waiting for an admin, with whose it is, oldest first.</summary>
    public async Task<IReadOnlyList<(User Owner, UserPasskey Passkey)>> WaitingAsync(CancellationToken ct = default) =>
        [.. (await DevicesAsync(ct)).Where(d => !d.Passkey.IsApproved)];

    /// <summary>How many passkeys wait for an admin (the home page's to-do list).</summary>
    public async Task<int> CountWaitingAsync(CancellationToken ct = default) =>
        (await store.ListAllPasskeysAsync(ct)).Count(p => !p.IsApproved);

    /// <summary>Every user's passkeys with whose they are: those waiting first, then by user and when they were added.</summary>
    public async Task<IReadOnlyList<(User Owner, UserPasskey Passkey)>> DevicesAsync(CancellationToken ct = default)
    {
        var users = (await store.ListUsersAsync(ct)).ToDictionary(u => u.Id);
        return [.. (await store.ListAllPasskeysAsync(ct))
            .Where(p => users.ContainsKey(p.UserId))
            .Select(p => (Owner: users[p.UserId], Passkey: p))
            .OrderBy(d => d.Passkey.IsApproved).ThenBy(d => d.Owner.Username, StringComparer.Ordinal).ThenBy(d => d.Passkey.CreatedAt)];
    }

    /// <summary>
    /// Whether, with these passkeys gone, an active admin with no end date would still have an approved one. Only matters
    /// while approved devices are needed everywhere: otherwise admins can still come in from the trusted networks.
    /// </summary>
    internal async Task<bool> LeavesAnAdminDeviceAsync(IReadOnlyCollection<Guid> removing, CancellationToken ct)
    {
        if (await store.GetSignInSettingsAsync(ct) is not { DeviceRule: DeviceRule.Everywhere })
            return true;
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        foreach (var admin in (await store.ListUsersAsync(ct)).Where(u => u is { IsActive: true, Role: UserRole.Admin, AccessEndsOn: null } && !u.AccessEnded(today)))
            if ((await store.ListPasskeysAsync(admin.Id, ct)).Any(p => p.IsApproved && !removing.Contains(p.Id)))
                return true;
        return false;
    }

    private async Task<bool> OnApprovedDeviceAsync(Guid sessionId, CancellationToken ct)
    {
        if (await store.GetSessionAsync(sessionId, ct) is not { PasskeyId: { } passkeyId } session)
            return false;
        return (await store.ListPasskeysAsync(session.UserId, ct)).Any(p => p.Id == passkeyId && p.IsApproved);
    }
}
