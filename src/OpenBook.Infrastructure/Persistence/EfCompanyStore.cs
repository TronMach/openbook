using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Companies;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfCompanyStore(OpenBookDbContext db) : ICompanyStore
{
    public async Task CountFailedLoginAsync(User user, CancellationToken ct)
    {
        await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1), ct);
        await db.Entry(user).ReloadAsync(ct);
    }

    public async Task<bool> ClaimSignInCodeAsync(User user, CancellationToken ct)
    {
        var entry = db.Entry(user);
        var step = entry.Property(u => u.LastTwoFactorStep).OriginalValue;
        var codes = entry.Property(u => u.RecoveryCodeHashes).OriginalValue;
        var (newStep, newCodes) = (user.LastTwoFactorStep, user.RecoveryCodeHashes);
        return await db.Users.Where(u => u.Id == user.Id && u.LastTwoFactorStep == step && u.RecoveryCodeHashes == codes)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastTwoFactorStep, newStep).SetProperty(u => u.RecoveryCodeHashes, newCodes), ct) == 1;
    }

    private Company? _company;

    // A page asks for the company 3 to 12 times. Once loaded it's tracked, and reading it again would give the same object
    // with the same values anyway, so it's read once per scope (a request, or one operation of an interactive page).
    public async Task<Company?> GetCompanyAsync(CancellationToken ct) =>
        _company is not null && db.Entry(_company).State != EntityState.Detached ? _company : _company = await db.Companies.SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<User>> ListUsersAsync(CancellationToken ct) =>
        await db.Users.OrderBy(u => u.Username).ToListAsync(ct);

    public Task<User?> GetUserAsync(Guid id, CancellationToken ct) => db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> FindUserAsync(string normalizedUsername, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.Username == normalizedUsername, ct);

    public Task<User?> FindUserByExternalLoginAsync(string login, CancellationToken ct) => db.Users.SingleOrDefaultAsync(u => u.ExternalLogin == login, ct);

    public Task<User?> FindUserByEmailAsync(string email, CancellationToken ct) => db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);

    public async Task<IReadOnlyList<UserInvite>> ListInvitesAsync(CancellationToken ct) => await db.UserInvites.ToListAsync(ct);

    public Task<UserInvite?> GetInviteAsync(Guid id, CancellationToken ct) => db.UserInvites.SingleOrDefaultAsync(i => i.Id == id, ct);

    public Task<UserInvite?> FindInviteAsync(string tokenHash, CancellationToken ct) => db.UserInvites.SingleOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

    public void Add(UserInvite invite) => db.UserInvites.Add(invite);

    public async Task<IReadOnlyList<PermissionSet>> ListPermissionSetsAsync(CancellationToken ct) => await db.PermissionSets.OrderBy(s => s.Name).ToListAsync(ct);

    public Task<PermissionSet?> GetPermissionSetAsync(Guid id, CancellationToken ct) => db.PermissionSets.SingleOrDefaultAsync(s => s.Id == id, ct);

    public void Add(PermissionSet permissionSet) => db.PermissionSets.Add(permissionSet);

    public void Add(ViewPreference preference) => db.ViewPreferences.Add(preference);

    public Task<ViewPreference?> GetViewPreferenceAsync(string username, CancellationToken ct) =>
        db.ViewPreferences.SingleOrDefaultAsync(p => p.Username == username, ct);

    public Task<EmailSettings?> GetEmailSettingsAsync(CancellationToken ct) => db.EmailConfigurations.SingleOrDefaultAsync(ct);

    public void Add(Company company) => db.Companies.Add(company);

    public void Add(EmailSettings settings) => db.EmailConfigurations.Add(settings);

    public Task<BackupSchedule?> GetBackupScheduleAsync(CancellationToken ct) => db.BackupSchedules.SingleOrDefaultAsync(ct);

    public void Add(BackupSchedule schedule) => db.BackupSchedules.Add(schedule);

    public void Add(User user) => db.Users.Add(user);

    public void Add(ApiKey key) => db.ApiKeys.Add(key);

    public async Task<IReadOnlyList<ApiKey>> ListApiKeysAsync(Guid? userId, CancellationToken ct) =>
        (await db.ApiKeys.Where(k => userId == null || k.UserId == userId).ToListAsync(ct)).OrderByDescending(k => k.CreatedAt).ToList();

    public Task<ApiKey?> FindApiKeyAsync(string tokenHash, CancellationToken ct) => db.ApiKeys.SingleOrDefaultAsync(k => k.TokenHash == tokenHash, ct);

    public Task<UserSession?> GetSessionAsync(Guid id, CancellationToken ct) => db.UserSessions.SingleOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<UserSession>> ListOpenSessionsAsync(Guid userId, CancellationToken ct) =>
        await db.UserSessions.Where(s => s.UserId == userId && s.EndedAt == null).ToListAsync(ct);

    // In memory: SQLite can't compare or order DateTimeOffsets. Only sessions ended on purpose have a time, so it's few.
    public async Task<DateTimeOffset?> LastSessionEndAsync(Guid userId, CancellationToken ct) =>
        (await db.UserSessions.AsNoTracking().Where(s => s.UserId == userId && s.EndedAt != null).Select(s => s.EndedAt).ToListAsync(ct)).Max();

    public async Task<IReadOnlyList<string?>> ListSessionDevicesAsync(Guid userId, CancellationToken ct) =>
        await db.UserSessions.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Device).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<UserPasskey>> ListPasskeysAsync(Guid userId, CancellationToken ct) =>
        await db.UserPasskeys.Where(p => p.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<UserPasskey>> ListAllPasskeysAsync(CancellationToken ct) =>
        await db.UserPasskeys.AsNoTracking().ToListAsync(ct);

    public Task<UserPasskey?> FindPasskeyAsync(string credentialId, CancellationToken ct) => db.UserPasskeys.SingleOrDefaultAsync(p => p.CredentialId == credentialId, ct);

    public void Add(UserPasskey passkey) => db.UserPasskeys.Add(passkey);

    public void Remove(UserPasskey passkey) => db.UserPasskeys.Remove(passkey);

    public void Add(UserSession session) => db.UserSessions.Add(session);

    public Task<SignInSettings?> GetSignInSettingsAsync(CancellationToken ct) => db.SignInSettings.SingleOrDefaultAsync(ct);

    public void Add(SignInSettings settings) => db.SignInSettings.Add(settings);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
