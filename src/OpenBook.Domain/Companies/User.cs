using OpenBook.Domain.Common;

namespace OpenBook.Domain.Companies;

/// <summary>What a user may do. Each role includes everything the ones before it can.</summary>
public enum UserRole
{
    /// <summary>Reads everything: lists, documents, reports and exports. Changes nothing (except their own password, API keys and saved reports).</summary>
    ViewOnly,

    /// <summary>Day-to-day work: customers, vendors, items, sales, purchases, banking, inventory and sales tax.</summary>
    Standard,

    /// <summary>Also the books themselves: chart of accounts, journal entries, closing date, company settings, budgets, tax lines and the audit log.</summary>
    Accountant,

    /// <summary>Also users, backup and restore, email settings and webhooks.</summary>
    Admin,
}

/// <summary>
/// A person who can sign in, with a <see cref="UserRole"/>. Users are deactivated, never deleted, so the audit
/// log's actors stay meaningful. Password hashing happens outside the domain; this class only stores the hash.
/// </summary>
public sealed class User
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;
    public const int MaxFailedLogins = 5;

    /// <summary>Wrong passwords from all addresses together before anyone is shut out. One address stops at <see cref="MaxFailedLogins"/>.</summary>
    public const int MaxFailedLoginsEverywhere = 100;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    private User()
    {
        Username = string.Empty;
        PasswordHash = string.Empty;
        SecurityStamp = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>Lower-case; usernames are case-insensitive.</summary>
    public string Username { get; private set; }

    public string PasswordHash { get; private set; }

    /// <summary>Changes whenever credentials change, which invalidates existing sign-in cookies.</summary>
    public string SecurityStamp { get; private set; }

    public int FailedLoginCount { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }

    public UserRole Role { get; private set; }

    /// <summary>Inactive users can't sign in, and their API keys stop working.</summary>
    public bool IsActive { get; private set; }

    /// <summary>The authenticator app's secret, encrypted by the host (never shown again after setup); null without two-factor sign-in.</summary>
    public string? ProtectedTwoFactorSecret { get; private set; }

    /// <summary>When two-factor sign-in was turned on; browsers remembered before then don't count.</summary>
    public DateTimeOffset? TwoFactorEnabledAt { get; private set; }

    /// <summary>The last time step a code was accepted for, so a code can't be used twice.</summary>
    public long? LastTwoFactorStep { get; private set; }

    /// <summary>Comma-separated hashes of the recovery codes not used yet.</summary>
    public string? RecoveryCodeHashes { get; private set; }

    public bool HasTwoFactor => TwoFactorEnabledAt is not null;

    /// <summary>Lower-case; optional, unique among users. Filled from an invitation, editable by admins.</summary>
    public string? Email { get; private set; }

    /// <summary>From this day on the user can't sign in, and the hourly job makes them inactive; null for no end.</summary>
    public DateOnly? AccessEndsOn { get; private set; }

    public void SetEmail(string? email) => Email = UserInvite.NormalizeEmail(email);

    public void SetAccessEnd(DateOnly? endsOn, DateOnly today) => AccessEndsOn = UserInvite.CheckAccessEnd(endsOn, today);

    public bool AccessEnded(DateOnly today) => AccessEndsOn is { } end && today >= end;

    /// <summary>The single sign-on account this user is ("issuer|subject"), remembered at their first sign-in through it.</summary>
    public string? ExternalLogin { get; private set; }

    public const int MaxExternalLoginLength = 400;

    public void LinkExternalLogin(string? login) =>
        ExternalLogin = login is { Length: > MaxExternalLoginLength } ? throw new DomainException("sso.subject_too_long", "The provider's account id is too long.") : login;

    public int RecoveryCodesLeft => RecoveryCodeHashes is { Length: > 0 } hashes ? hashes.Split(',').Length : 0;

    public static User Create(string username, string passwordHash, DateTimeOffset createdAt, UserRole role = UserRole.Admin) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Username = NormalizeUsername(username),
            PasswordHash = passwordHash,
            SecurityStamp = NewStamp(),
            CreatedAt = createdAt.ToUniversalTime(),
            Role = ValidRole(role),
            IsActive = true,
        };

    /// <summary>A permission set given in place of a built-in role; <see cref="Role"/> is then the set's highest level.</summary>
    public Guid? PermissionSetId { get; private set; }

    /// <summary>Ends the user's sessions, so they sign in again with the new role. Takes away a permission set.</summary>
    public void ChangeRole(UserRole role)
    {
        if (ValidRole(role) == Role && PermissionSetId is null && !OwnPayOnly)
            return;
        Role = role;
        PermissionSetId = null;
        OwnPayOnly = false;
        SecurityStamp = NewStamp();
    }

    /// <summary>Gives the user a permission set instead of a built-in role; ends their sessions.</summary>
    public void AssignPermissionSet(PermissionSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (!set.IsActive)
            throw new DomainException("permission_set.inactive", $"The permission set '{set.Name}' is switched off.");
        PermissionSetId = set.Id;
        Role = set.Highest;
        OwnPayOnly = false;
        SecurityStamp = NewStamp();
    }

    /// <summary>The payroll employee this person is, so they can see their own pay (<c>/my-pay</c>); null for nobody's.</summary>
    public Guid? EmployeeId { get; private set; }

    /// <summary>
    /// They can open nothing but their own pay and their own account pages: no company data at all. <see cref="Role"/> is then
    /// view-only underneath, so whatever reads a role from this row looks here first (<c>AuthenticatedAsync</c>, <c>CustomerAccess</c>).
    /// </summary>
    public bool OwnPayOnly { get; private set; }

    /// <summary>
    /// Says which employee they are (null: none). With <paramref name="only"/> they lose any role or permission set and see
    /// nothing but their own pay. Ends their sessions, so what they can open applies at once.
    /// </summary>
    public void LinkEmployee(Guid? employeeId, bool only)
    {
        if (employeeId == Guid.Empty)
            employeeId = null;
        // Someone already limited can be nobody's: they see nothing at all, and the employee can be given another sign-in.
        if (only && employeeId is null && !OwnPayOnly)
            throw new DomainException("user.own_pay_employee", "Choose which employee they are, to let them see only their own pay.");
        if (employeeId == EmployeeId && only == OwnPayOnly)
            return;
        // Leaving "only their own pay" without a new role leaves view-only behind, which reads everything: ask for the role instead.
        if (OwnPayOnly && !only)
            throw new DomainException("user.own_pay_role", "They see only their own pay now. Give them a role on the Users page first, if they should see more, or make them inactive.");
        EmployeeId = employeeId;
        if (only)
        {
            OwnPayOnly = true;
            Role = UserRole.ViewOnly;
            PermissionSetId = null;
        }

        SecurityStamp = NewStamp();
    }

    /// <summary>After the user's set changed: the role follows its highest level, and sessions end so new cookies carry the change.</summary>
    public void PermissionSetChanged(PermissionSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        Role = set.Highest;
        SecurityStamp = NewStamp();
    }

    public void Deactivate()
    {
        IsActive = false;
        SecurityStamp = NewStamp();
    }

    public void Reactivate() => IsActive = true;

    /// <summary>Ends every session (each carries the old stamp); the caller signs the current one in again.</summary>
    public void EndSessions() => SecurityStamp = NewStamp();

    public bool Can(UserRole needed) => IsActive && Role >= needed;

    private static UserRole ValidRole(UserRole role) =>
        Enum.IsDefined(role) ? role : throw new DomainException("user.role_invalid", $"Unknown role {role}.");

    public static string NormalizeUsername(string username)
    {
        var normalized = username?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized.Length is < 3 or > 64 || !normalized.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@'))
            throw new DomainException(
                "user.username_invalid",
                "Usernames are 3–64 characters: letters, digits, '.', '_', '-' or '@'.");
        return normalized;
    }

    /// <summary>Length and a list of common passwords, per NIST SP 800-63B; no composition rules.</summary>
    public static void ValidatePassword(string password)
    {
        if (password is null || password.Length < MinPasswordLength)
            throw new DomainException("user.password_too_short", $"Passwords need at least {MinPasswordLength} characters.");
        if (password.Length > MaxPasswordLength)
            throw new DomainException("user.password_too_long", $"Passwords can be at most {MaxPasswordLength} characters.");
        if (CommonPasswords.Contains(password))
            throw new DomainException("user.password_common", "That password is one of the most common ones, which are tried first. Choose another: a few unrelated words make a good one.");
    }

    public bool IsLockedOut(DateTimeOffset now) => LockedUntil is { } until && until > now;

    public void RecordFailedLogin(DateTimeOffset now, int limit = MaxFailedLogins)
    {
        FailedLoginCount++;
        LockIfOverLimit(now, limit);
    }

    /// <summary>After the count was raised in the database, where guesses made at once can't overwrite each other's.</summary>
    public void LockIfOverLimit(DateTimeOffset now, int limit)
    {
        if (FailedLoginCount >= limit)
        {
            LockedUntil = now.ToUniversalTime() + LockoutDuration;
            FailedLoginCount = 0;
        }
    }

    public void RecordSuccessfulLogin(DateTimeOffset now)
    {
        FailedLoginCount = 0;
        LockedUntil = null;
        LastLoginAt = now.ToUniversalTime();
    }

    public void ChangePassword(string newPasswordHash)
    {
        PasswordHash = newPasswordHash;
        SecurityStamp = NewStamp();
    }

    /// <summary>Recovery by someone with access to the machine: new password, sessions ended, lockout cleared.</summary>
    public void ResetPassword(string newPasswordHash)
    {
        ChangePassword(newPasswordHash);
        FailedLoginCount = 0;
        LockedUntil = null;
    }

    /// <param name="firstStep">The step of the code that confirmed the setup, so it can't be used to sign in.</param>
    public void EnableTwoFactor(string protectedSecret, long firstStep, IEnumerable<string> recoveryCodeHashes, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(protectedSecret))
            throw new ArgumentException("The secret is required.", nameof(protectedSecret));
        ProtectedTwoFactorSecret = protectedSecret;
        TwoFactorEnabledAt = now.ToUniversalTime();
        LastTwoFactorStep = firstStep;
        ReplaceRecoveryCodes(recoveryCodeHashes);
    }

    /// <summary>Turns two-factor sign-in off; browsers remembered for it are forgotten (they name the old start).</summary>
    public void DisableTwoFactor()
    {
        ProtectedTwoFactorSecret = null;
        TwoFactorEnabledAt = null;
        LastTwoFactorStep = null;
        RecoveryCodeHashes = null;
    }

    public void ReplaceRecoveryCodes(IEnumerable<string> hashes) => RecoveryCodeHashes = string.Join(',', hashes);

    /// <summary>False when the step was used already (or an earlier one was used after it).</summary>
    public bool AcceptTwoFactorStep(long step)
    {
        if (LastTwoFactorStep is { } last && step <= last)
            return false;
        LastTwoFactorStep = step;
        return true;
    }

    /// <summary>Crosses a recovery code off; false if it isn't one of the unused ones.</summary>
    public bool UseRecoveryCode(string hash)
    {
        var hashes = (RecoveryCodeHashes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!hashes.Remove(hash))
            return false;
        RecoveryCodeHashes = string.Join(',', hashes);
        return true;
    }

    /// <summary>Re-hash with stronger parameters after a successful sign-in; sessions stay valid.</summary>
    public void UpgradePasswordHash(string newPasswordHash) => PasswordHash = newPasswordHash;

    private static string NewStamp() => Guid.NewGuid().ToString("N");
}
