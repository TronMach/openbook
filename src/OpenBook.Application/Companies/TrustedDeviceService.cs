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
    public async Task<bool> NeedsDeviceAsync(Guid sessionId, IPAddress? address, CancellationToken ct = default)
    {
        if (await store.GetSignInSettingsAsync(ct) is not { } settings || !settings.NeedsApprovedDevice(address))
            return false;
        return !await OnApprovedDeviceAsync(sessionId, ct);
    }

    /// <summary>Whether a passkey this session adds now counts at once: no approved device is needed here, or the session is on one.</summary>
    public async Task<bool> ApprovesOwnPasskeysAsync(Guid sessionId, IPAddress? address, CancellationToken ct = default) =>
        !await NeedsDeviceAsync(sessionId, address, ct);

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
    public async Task<IReadOnlyList<(User Owner, UserPasskey Passkey)>> WaitingAsync(CancellationToken ct = default)
    {
        var waiting = new List<(User, UserPasskey)>();
        foreach (var user in await store.ListUsersAsync(ct))
            foreach (var passkey in await store.ListPasskeysAsync(user.Id, ct))
                if (!passkey.IsApproved)
                    waiting.Add((user, passkey));
        return [.. waiting.OrderBy(w => w.Item2.CreatedAt)];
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
