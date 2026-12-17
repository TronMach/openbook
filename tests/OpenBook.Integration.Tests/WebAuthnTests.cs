using System.Security.Cryptography;
using System.Text;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Registering a passkey from what the page posts (2026-12-17): the key is read from the passkey's own data, so a
/// password manager in the browser (Dashlane, found by JohnMark at a Cloudflare address) that answers the browser's
/// shortcuts in its own way, or not at all, is taken like Windows Hello. No database, no browser.
/// </summary>
public sealed class WebAuthnTests
{
    private const string Origin = "https://books.example.com";
    private const string Site = "books.example.com";
    private const string Challenge = "c2FtZS1jaGFsbGVuZ2U";
    private const byte Present = 0x01, Verified = 0x04, HasCredential = 0x40;

    [Fact]
    public void A_password_manager_without_the_shortcuts_registers_from_the_attestation_object()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credential = RandomNumberGenerator.GetBytes(16);
        var data = AuthenticatorData(credential, Ec2(key), Present | Verified | HasCredential);

        var (id, publicKey, algorithm, count) = WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(Attestation("none", data))), Challenge, Origin, Site);

        Assert.Equal(Encode(credential), id);
        Assert.Equal(key.ExportSubjectPublicKeyInfo(), publicKey);
        Assert.Equal(WebAuthn.Es256, algorithm);
        Assert.Equal(0, count);
        // And it signs in with what was kept.
        Assert.Equal(1, WebAuthn.Verify(Assertion(key, 1), publicKey, algorithm, Challenge, Origin, Site));
    }

    [Fact]
    public void The_key_in_the_passkeys_own_data_wins_over_the_browsers_copy()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = AuthenticatorData([1, 2, 3, 4], Ec2(key), Present | Verified | HasCredential);

        var made = new NewPasskey(ClientData("webauthn.create"), Encode(data), Encode(other.ExportSubjectPublicKeyInfo()), WebAuthn.Rs256, Encode(Attestation("none", data)));
        var (_, publicKey, algorithm, _) = WebAuthn.Register(made, Challenge, Origin, Site);

        Assert.Equal(key.ExportSubjectPublicKeyInfo(), publicKey);
        Assert.Equal(WebAuthn.Es256, algorithm);
    }

    [Fact]
    public void What_a_browser_posted_before_still_registers()
    {
        // The page as it was before 2026-12-17 (no attestation object), with the browser's own shortcuts.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = AuthenticatorData([9, 9], Ec2(key), Present | Verified | HasCredential);

        var (_, publicKey, algorithm, _) = WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), Encode(data), Encode(key.ExportSubjectPublicKeyInfo()), WebAuthn.Es256),
            Challenge, Origin, Site);

        Assert.Equal(key.ExportSubjectPublicKeyInfo(), publicKey);
        Assert.Equal(WebAuthn.Es256, algorithm);
    }

    [Fact]
    public void An_RSA_key_like_Windows_Hello_makes_on_a_security_chip_registers_and_signs_in()
    {
        using var key = RSA.Create(2048);
        var parameters = key.ExportParameters(false);
        var cose = Map((1, 3L), (3, (long)WebAuthn.Rs256), (-1, parameters.Modulus!), (-2, parameters.Exponent!));
        // A "packed" statement with a certificate chain, as some authenticators send whatever was asked: read past.
        var statement = Attestation("packed", AuthenticatorData([7], cose, Present | Verified | HasCredential), Map((3, (long)WebAuthn.Rs256)), withChain: true);

        var (_, publicKey, algorithm, _) = WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(statement)), Challenge, Origin, Site);

        Assert.Equal(key.ExportSubjectPublicKeyInfo(), publicKey);
        Assert.Equal(WebAuthn.Rs256, algorithm);
        var client = Encoding.UTF8.GetBytes(ClientData("webauthn.get", raw: true));
        var signed = AssertionData(5);
        var signature = key.SignData([.. signed, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Assert.Equal(5, WebAuthn.Verify(new PasskeyAnswer("x", Encode(client), Encode(signed), Encode(signature)), publicKey, algorithm, Challenge, Origin, Site));
    }

    [Fact]
    public void A_passkey_not_unlocked_is_refused_with_a_word_on_why()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = AuthenticatorData([1], Ec2(key), Present | HasCredential);

        var refused = Assert.Throws<PasskeyRefusedException>(() =>
            WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(Attestation("none", data))), Challenge, Origin, Site));

        Assert.Contains("password manager", refused.Message);
        Assert.Contains("0x41", refused.Reason);
    }

    [Fact]
    public void A_passkey_made_at_another_address_names_the_one_OpenBook_sees()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = AuthenticatorData([1], Ec2(key), Present | Verified | HasCredential);

        var refused = Assert.Throws<PasskeyRefusedException>(() =>
            WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(Attestation("none", data))), Challenge, "http://books.example.com", Site));

        Assert.Contains("(http://books.example.com)", refused.Message);
        Assert.Contains("made at https://books.example.com", refused.Reason);
    }

    [Theory]
    [InlineData("indefinite map", new byte[] { 0xbf, 0xff })]
    [InlineData("not a map", new byte[] { 0x80 })]
    [InlineData("no authData", new byte[] { 0xa1, 0x63, (byte)'f', (byte)'m', (byte)'t', 0x64, (byte)'n', (byte)'o', (byte)'n', (byte)'e' })]
    [InlineData("runs past the end", new byte[] { 0xa1, 0x68, (byte)'a', (byte)'u', (byte)'t', (byte)'h', (byte)'D', (byte)'a', (byte)'t', (byte)'a', 0x59, 0xff, 0xff })]
    [InlineData("deep nesting", new byte[] { 0xa1, 0x61, (byte)'a', 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x81, 0x00 })]
    public void A_damaged_attestation_object_is_refused(string what, byte[] attestation)
    {
        _ = what;
        var refused = Record.Exception(() => WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(attestation)), Challenge, Origin, Site));
        Assert.IsType<PasskeyRefusedException>(refused);
    }

    [Fact]
    public void A_key_of_a_kind_OpenBook_does_not_take_is_refused()
    {
        // Ed25519 (OKP, -8): not asked for, so not taken.
        var cose = Map((1, 1L), (3, -8L), (-1, 6L), (-2, new byte[32]));
        var data = AuthenticatorData([1], cose, Present | Verified | HasCredential);

        var refused = Assert.Throws<PasskeyRefusedException>(() =>
            WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(Attestation("none", data))), Challenge, Origin, Site));

        Assert.Contains("credential key", refused.Reason);
        Assert.IsAssignableFrom<DomainException>(refused);
    }

    [Fact]
    public void A_point_off_the_curve_is_refused_the_same_on_every_system()
    {
        // Checked by OpenBook itself (2026-12-17): Windows' and Linux's imports answer such a point differently.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = key.ExportParameters(false).Q;
        var y = point.Y!.ToArray();
        y[^1] ^= 1;
        var cose = Map((1, 2L), (3, (long)WebAuthn.Es256), (-1, 1L), (-2, point.X!), (-3, y));
        var data = AuthenticatorData([1], cose, Present | Verified | HasCredential);

        var refused = Assert.Throws<PasskeyRefusedException>(() =>
            WebAuthn.Register(new NewPasskey(ClientData("webauthn.create"), null, null, 0, Encode(Attestation("none", data))), Challenge, Origin, Site));

        Assert.Contains("off the P-256 curve", refused.Reason);
    }

    private static string ClientData(string type, bool raw = false)
    {
        var json = $$"""{"type":"{{type}}","challenge":"{{Challenge}}","origin":"{{Origin}}","crossOrigin":false}""";
        return raw ? json : Encode(Encoding.UTF8.GetBytes(json));
    }

    private static byte[] AuthenticatorData(byte[] credential, byte[] cose, int flags) =>
        [.. SHA256.HashData(Encoding.UTF8.GetBytes(Site)), (byte)flags, 0, 0, 0, 0, .. new byte[16], (byte)(credential.Length >> 8), (byte)credential.Length, .. credential, .. cose];

    private static byte[] AssertionData(uint count) =>
        [.. SHA256.HashData(Encoding.UTF8.GetBytes(Site)), Present | Verified, (byte)(count >> 24), (byte)(count >> 16), (byte)(count >> 8), (byte)count];

    private static PasskeyAnswer Assertion(ECDsa key, uint count)
    {
        var client = Encoding.UTF8.GetBytes(ClientData("webauthn.get", raw: true));
        var data = AssertionData(count);
        var signature = key.SignData([.. data, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new PasskeyAnswer("x", Encode(client), Encode(data), Encode(signature));
    }

    private static byte[] Ec2(ECDsa key)
    {
        var point = key.ExportParameters(false).Q;
        return Map((1, 2L), (3, (long)WebAuthn.Es256), (-1, 1L), (-2, point.X!), (-3, point.Y!));
    }

    private static byte[] Attestation(string format, byte[] authData, byte[]? statement = null, bool withChain = false)
    {
        // {"fmt": format, "attStmt": {...}, "authData": bytes}, keys as text.
        statement ??= [0xa0];
        if (withChain)
            statement = [(byte)(statement[0] + 2), .. statement[1..], .. Text("sig"), .. Bytes(new byte[70]), .. Text("x5c"), 0x82, .. Bytes(new byte[300]), .. Bytes(new byte[20])];
        return [0xa3, .. Text("fmt"), .. Text(format), .. Text("attStmt"), .. statement, .. Text("authData"), .. Bytes(authData)];
    }

    private static byte[] Map(params (long Label, object Value)[] fields)
    {
        var bytes = new List<byte> { (byte)(0xa0 + fields.Length) };
        foreach (var (label, value) in fields)
        {
            bytes.AddRange(Integer(label));
            bytes.AddRange(value is long number ? Integer(number) : Bytes((byte[])value));
        }

        return [.. bytes];
    }

    private static byte[] Integer(long value) => value >= 0 ? Head(0, (ulong)value) : Head(1, (ulong)(-1 - value));

    private static byte[] Bytes(byte[] value) => [.. Head(2, (ulong)value.Length), .. value];

    private static byte[] Text(string value) => [.. Head(3, (ulong)Encoding.UTF8.GetByteCount(value)), .. Encoding.UTF8.GetBytes(value)];

    private static byte[] Head(int major, ulong value) => value switch
    {
        < 24 => [(byte)(major << 5 | (int)value)],
        <= byte.MaxValue => [(byte)(major << 5 | 24), (byte)value],
        <= ushort.MaxValue => [(byte)(major << 5 | 25), (byte)(value >> 8), (byte)value],
        _ => [(byte)(major << 5 | 26), (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value],
    };

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
