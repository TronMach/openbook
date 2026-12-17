using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>A passkey as the browser made it: what the page posts, each part URL-safe Base64.</summary>
/// <param name="AuthenticatorData">From the browser's <c>getAuthenticatorData()</c>, when it has one.</param>
/// <param name="PublicKey">SubjectPublicKeyInfo, from the browser's <c>getPublicKey()</c>, when it has one.</param>
/// <param name="Algorithm">From the browser's <c>getPublicKeyAlgorithm()</c>; 0 when it has none.</param>
/// <param name="AttestationObject">The response's <c>attestationObject</c>, which every browser and password manager gives.</param>
public sealed record NewPasskey(string? ClientData, string? AuthenticatorData, string? PublicKey, int Algorithm, string? AttestationObject = null);

/// <summary>
/// A passkey's answer refused. The message is for the person; <see cref="Reason"/> says which check refused it, for the
/// log, and holds nothing secret (an address, the flags, what couldn't be read).
/// </summary>
public sealed class PasskeyRefusedException(string reason, string? message = null)
    : DomainException("passkey.refused", message ?? "The passkey's answer couldn't be accepted. Try again.")
{
    public string Reason { get; } = reason;
}

/// <summary>A passkey's answer to a sign-in challenge.</summary>
public sealed record PasskeyAnswer(string? CredentialId, string? ClientData, string? AuthenticatorData, string? Signature);

/// <summary>
/// WebAuthn's checks, as far as passkeys without attestation need them: the answer is to this challenge, from a page at
/// this address, with the person there and checked (fingerprint, face or PIN), and signed with the key kept.
/// The key kept is the one in the passkey's own data (the attestation object's COSE key, <see cref="PasskeyCbor"/>), not
/// the browser's <c>getPublicKey()</c>, which password managers in the browser fill in their own way or not at all; that
/// copy is used only for a key of a kind the COSE reader doesn't know.
/// </summary>
public static class WebAuthn
{
    public const int Es256 = -7;
    public const int Rs256 = -257;

    private const byte Present = 0x01;
    private const byte Verified = 0x04;
    private const byte HasCredential = 0x40;

    public static string Challenge() => Encode(RandomNumberGenerator.GetBytes(32));

    /// <summary>The credential's id, public key, its algorithm and use count from a registration; refused when anything doesn't fit.</summary>
    public static (string CredentialId, byte[] PublicKey, int Algorithm, long SignCount) Register(NewPasskey made, string challenge, string origin, string site)
    {
        ArgumentNullException.ThrowIfNull(made);
        CheckClientData(Decode(made.ClientData, "clientData"), "webauthn.create", challenge, origin);
        var data = AuthenticatorData(made);
        var count = CheckAuthenticator(data, site);
        // flags 1, count 4, then: aaguid 16, id length 2, id, key.
        if ((data[32] & HasCredential) == 0 || data.Length < 55)
            throw Refused("no credential in the authenticator data");
        var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(53, 2));
        if (length is 0 or > 1023 || data.Length < 55 + length)
            throw Refused($"credential id length {length}");
        var (key, algorithm) = CredentialKey(made, data, 55 + length);
        using var _ = Key(key, algorithm);
        return (Encode(data.AsSpan(55, length).ToArray()), key, algorithm, count);
    }

    // The attestation object's, which the authenticator itself made; the browser's getAuthenticatorData() copy otherwise.
    private static byte[] AuthenticatorData(NewPasskey made)
    {
        if (!string.IsNullOrEmpty(made.AttestationObject))
        {
            try
            {
                return PasskeyCbor.AuthenticatorData(Decode(made.AttestationObject, "attestationObject"));
            }
            catch (FormatException ex) when (string.IsNullOrEmpty(made.AuthenticatorData))
            {
                throw Refused($"attestationObject: {ex.Message}");
            }
            catch (FormatException)
            {
                // The browser's copy, below.
            }
        }

        return Decode(made.AuthenticatorData, "authenticatorData");
    }

    // The COSE key after the credential id; the browser's getPublicKey() only for a key the reader doesn't know.
    private static (byte[] Key, int Algorithm) CredentialKey(NewPasskey made, byte[] data, int at)
    {
        try
        {
            return PasskeyCbor.PublicKey(data, at);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            if (string.IsNullOrEmpty(made.PublicKey))
                throw Refused($"credential key: {ex.Message}");
            return (Decode(made.PublicKey, "publicKey"), made.Algorithm);
        }
    }

    /// <returns>The use count the device gave.</returns>
    public static long Verify(PasskeyAnswer answer, byte[] publicKey, int algorithm, string challenge, string origin, string site)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var client = Decode(answer.ClientData, "clientData");
        CheckClientData(client, "webauthn.get", challenge, origin);
        var data = Decode(answer.AuthenticatorData, "authenticatorData");
        var count = CheckAuthenticator(data, site);
        var signed = data.Concat(SHA256.HashData(client)).ToArray();
        using var key = Key(publicKey, algorithm);
        var signature = Decode(answer.Signature, "signature");
        var good = key switch
        {
            ECDsa ec => ec.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
            RSA rsa => rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            _ => false,
        };
        return good ? count : throw Refused("signature doesn't match the key kept");
    }

    private static AsymmetricAlgorithm Key(byte[] spki, int algorithm)
    {
        AsymmetricAlgorithm? key = null;
        try
        {
            switch (algorithm)
            {
                case Es256:
                    var ec = ECDsa.Create();
                    key = ec;
                    ec.ImportSubjectPublicKeyInfo(spki, out var read);
                    if (read != spki.Length || ec.KeySize != 256)
                        throw Refused("public key isn't a P-256 key");
                    return ec;
                case Rs256:
                    var rsa = RSA.Create();
                    key = rsa;
                    rsa.ImportSubjectPublicKeyInfo(spki, out read);
                    if (read != spki.Length || rsa.KeySize is < 2048 or > 8192)
                        throw Refused($"RSA key of {rsa.KeySize} bits");
                    return rsa;
                default:
                    throw Refused($"algorithm {algorithm}");
            }
        }
        catch (CryptographicException)
        {
            key?.Dispose();
            throw Refused("public key can't be read");
        }
        catch (DomainException)
        {
            key?.Dispose();
            throw;
        }
    }

    private static void CheckClientData(byte[] json, string type, string challenge, string origin)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Field(root, "type") != type)
                throw Refused($"clientData type isn't {type}");
            if (Field(root, "origin") is var at && at != origin)
                throw Refused($"made at {Shown(at)}, expected {origin}",
                    $"The passkey was made at another address than the one OpenBook sees here ({origin}). Open OpenBook at that address and try again.");
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Field(root, "challenge") ?? ""), Encoding.UTF8.GetBytes(challenge)))
                throw Refused("challenge doesn't match");
            if (root.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind == JsonValueKind.True)
                throw Refused("crossOrigin is true");
        }
        catch (JsonException)
        {
            throw Refused("clientData isn't JSON");
        }
    }

    private static long CheckAuthenticator(byte[] data, string site)
    {
        if (data.Length < 37)
            throw Refused($"authenticator data of {data.Length} bytes");
        if (!CryptographicOperations.FixedTimeEquals(data.AsSpan(0, 32), SHA256.HashData(Encoding.UTF8.GetBytes(site))))
            throw Refused($"made for another site than {site}");
        // A password manager that doesn't check it's the person (its own password, PIN or fingerprint) doesn't set
        // "verified": OpenBook counts a passkey as two factors, so that's refused with a word on why.
        if ((data[32] & (Present | Verified)) != (Present | Verified))
            throw Refused($"flags 0x{data[32]:x2}: not present and verified",
                "The passkey wasn't unlocked with a PIN, fingerprint, face or your password manager's own password, and OpenBook needs one of those. Try again, and unlock it when asked.");
        return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(33, 4));
    }

    private static string? Field(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.Text() : null;

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // An origin as the browser gave it, short and on one line, for the log.
    private static string Shown(string? text) =>
        text is null ? "(none)" : new string(text.Take(100).Select(c => char.IsControl(c) ? '?' : c).ToArray());

    private static byte[] Decode(string? text, string part)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 100_000)
            throw Refused($"{part} is {(string.IsNullOrEmpty(text) ? "missing" : "too long")}");
        try
        {
            var base64 = text.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
        }
        catch (FormatException)
        {
            throw Refused($"{part} isn't Base64");
        }
    }

    private static PasskeyRefusedException Refused(string reason, string? message = null) => new(reason, message);
}

/// <summary>Passkeys: adding them to one's own user, signing in with one, and removing them.</summary>
public sealed class PasskeyService(ICompanyStore store, AuthService auth, TrustedDeviceService devices, IClock clock, ICurrentUser user, SecurityNotices? notices = null)
{
    private const string EntityType = "user";

    public Task<IReadOnlyList<UserPasskey>> ListAsync(Guid userId, CancellationToken ct = default) => store.ListPasskeysAsync(userId, ct);

    /// <summary>Adds a passkey to the user, who gives their password again: someone at an unlocked screen mustn't be able to.</summary>
    /// <param name="approved">It counts as an approved device at once (<see cref="TrustedDeviceService.ApprovesOwnPasskeysAsync"/>); otherwise it waits for an admin.</param>
    /// <param name="sessionId">The session adding it: one that signed in without a passkey goes on as signed in with this one, on this device.</param>
    public async Task<UserPasskey> AddAsync(Guid userId, string password, string? name, NewPasskey made, string challenge, string origin, string site,
        bool approved = true, Guid? sessionId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(made);
        var owner = await store.GetUserAsync(userId, ct) ?? throw new EntityNotFoundException(EntityType, userId);
        if (!await auth.VerifyPasswordAsync(userId, password, ct))
            throw new DomainException("passkey.password", "That isn't your password.");
        var existing = await store.ListPasskeysAsync(userId, ct);
        if (existing.Count >= UserPasskey.MaxPerUser)
            throw new DomainException("passkey.too_many", $"You have {UserPasskey.MaxPerUser} passkeys. Remove one first.");
        var (id, key, algorithm, count) = WebAuthn.Register(made, challenge, origin, site);
        if (await store.FindPasskeyAsync(id, ct) is not null)
            throw new DomainException("passkey.known", "That passkey is here already.");
        var passkey = UserPasskey.Create(userId, id, key, algorithm, count, name, site, clock.UtcNow, approved);
        store.Add(passkey);
        if (sessionId is { } current && await store.GetSessionAsync(current, ct) is { PasskeyId: null, EndedAt: null } session && session.UserId == userId)
            session.UsePasskey(passkey.Id);
        // The audit record is what tells admins (and webhooks) a device waits for them.
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EntityType, owner.Id, null, approved
            ? JsonSerializer.Serialize(new { owner.Username, PasskeyAdded = passkey.Name })
            : JsonSerializer.Serialize(new { owner.Username, PasskeyAdded = passkey.Name, WaitsForApproval = true, passkey.Site })));
        await store.SaveChangesAsync(ct);
        if (notices is not null)
            await notices.SendAsync(owner, SecurityChange.PasskeyAdded, ct);
        return passkey;
    }

    /// <summary>Removes one of the user's own passkeys.</summary>
    /// <param name="keepSession">The session removing it, which isn't signed out (it no longer counts as on that device).</param>
    public async Task RemoveAsync(Guid userId, Guid passkeyId, Guid? keepSession = null, CancellationToken ct = default)
    {
        var owner = await store.GetUserAsync(userId, ct) ?? throw new EntityNotFoundException(EntityType, userId);
        var passkey = (await store.ListPasskeysAsync(userId, ct)).FirstOrDefault(p => p.Id == passkeyId) ?? throw new EntityNotFoundException("passkey", passkeyId);
        await RemoveAsync(owner, [passkey], user.Actor, keepSession, ct);
    }

    /// <summary>Removes all of a user's passkeys (an admin turning off how they sign in, or the console). Saves.</summary>
    public async Task<int> RemoveAllAsync(Guid userId, string? actor = null, CancellationToken ct = default)
    {
        var owner = await store.GetUserAsync(userId, ct) ?? throw new EntityNotFoundException(EntityType, userId);
        var all = await store.ListPasskeysAsync(userId, ct);
        if (all.Count > 0)
            await RemoveAsync(owner, all, actor ?? user.Actor, null, ct);
        return all.Count;
    }

    /// <exception cref="DomainException">Approved devices are needed everywhere and no admin would have one left.</exception>
    private async Task RemoveAsync(User owner, IReadOnlyList<UserPasskey> passkeys, string actor, Guid? keepSession, CancellationToken ct)
    {
        var ids = passkeys.Select(p => p.Id).ToHashSet();
        if (!await devices.LeavesAnAdminDeviceAsync(ids, ct))
            throw new DomainException("passkey.last_admin_device",
                "Approved devices are needed everywhere, and this is the last approved passkey an admin has: nobody could sign in to change that. Approve another admin device first.");
        foreach (var passkey in passkeys)
            store.Remove(passkey);
        // Other browsers signed in with them are signed out now, not only once approved devices are next asked for.
        var now = clock.UtcNow;
        foreach (var session in await store.ListOpenSessionsAsync(owner.Id, ct))
            if (session.PasskeyId is { } used && ids.Contains(used) && session.Id != keepSession)
                session.End(now);
        store.Add(AuditRecord.Create(clock.UtcNow, actor, AuditAction.Updated, EntityType, owner.Id, JsonSerializer.Serialize(new { owner.Username, Passkeys = passkeys.Select(p => p.Name) }),
            JsonSerializer.Serialize(new { owner.Username, PasskeysRemoved = passkeys.Count })));
        await store.SaveChangesAsync(ct);
        if (notices is not null)
            await notices.SendAsync(owner, SecurityChange.PasskeysRemoved, ct);
    }

    /// <summary>
    /// Signs in with a passkey. The device and what unlocks it are two factors, so no code is asked for. The other rules
    /// hold: an inactive user, ended access, a lockout, and single sign-on being required for everyone but admins.
    /// </summary>
    public async Task<SignInResult> SignInAsync(PasskeyAnswer answer, string challenge, string origin, string site, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (string.IsNullOrEmpty(answer.CredentialId) || answer.CredentialId.Length > UserPasskey.MaxCredentialIdLength
            || await store.FindPasskeyAsync(answer.CredentialId, ct) is not { } passkey || passkey.Site != site)
            return new SignInResult(SignInStatus.InvalidCredentials);
        long count;
        try
        {
            count = WebAuthn.Verify(answer, passkey.PublicKey, passkey.Algorithm, challenge, origin, site);
        }
        catch (PasskeyRefusedException ex)
        {
            return new SignInResult(SignInStatus.InvalidCredentials, Refusal: ex.Reason);
        }
        catch (DomainException)
        {
            return new SignInResult(SignInStatus.InvalidCredentials);
        }

        var owner = await store.GetUserAsync(passkey.UserId, ct);
        var now = clock.UtcNow;
        // A device that counts and has gone backwards has been copied.
        if (owner is not { IsActive: true } || owner.AccessEnded(CompanyTime.TodayAt(now, CompanyTime.Zone)) || (count > 0 || passkey.SignCount > 0) && count <= passkey.SignCount)
            return new SignInResult(SignInStatus.InvalidCredentials);
        if (owner.IsLockedOut(now))
            return new SignInResult(SignInStatus.LockedOut, LockedUntil: owner.LockedUntil);
        if (await store.GetSignInSettingsAsync(ct) is { SsoOnly: true, IsSsoReady: true } && owner.Role != UserRole.Admin)
            return new SignInResult(SignInStatus.SsoRequired);
        passkey.Used(count, now);
        owner.RecordSuccessfulLogin(now);
        await store.SaveChangesAsync(ct);
        return new SignInResult(SignInStatus.Succeeded, await store.AuthenticatedAsync(owner, ct), PasskeyId: passkey.Id);
    }
}
