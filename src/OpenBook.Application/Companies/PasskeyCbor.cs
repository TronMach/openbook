using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OpenBook.Application.Companies;

/// <summary>
/// Just enough CBOR (RFC 8949) for a passkey's own data: the attestation object's <c>authData</c>, and the COSE key in
/// it (RFC 9053), turned into the SubjectPublicKeyInfo OpenBook keeps. Definite lengths only (CTAP2's canonical form),
/// nested at most 8 deep, never past the end of the bytes. Anything else is refused.
/// </summary>
internal static class PasskeyCbor
{
    private const int MaxDepth = 8;

    /// <summary>The <c>authData</c> byte string of an attestation object.</summary>
    public static byte[] AuthenticatorData(byte[] attestationObject)
    {
        var at = 0;
        var (major, count) = Head(attestationObject, ref at);
        if (major != 5)
            throw new FormatException("the attestation object isn't a map");
        byte[]? found = null;
        for (var i = 0UL; i < count; i++)
        {
            var key = Item(attestationObject, ref at, 0);
            if (key is string name && name == "authData")
            {
                if (Item(attestationObject, ref at, 0) is not byte[] data || found is not null)
                    throw new FormatException("authData isn't one byte string");
                found = data;
            }
            else
                Item(attestationObject, ref at, 0);
        }

        return found ?? throw new FormatException("the attestation object has no authData");
    }

    /// <summary>The credential's key, read from the COSE key at <paramref name="at"/>: its SubjectPublicKeyInfo and COSE algorithm.</summary>
    public static (byte[] Spki, int Algorithm) PublicKey(byte[] data, int at)
    {
        var (major, count) = Head(data, ref at);
        if (major != 5)
            throw new FormatException("the credential's key isn't a map");
        var fields = new Dictionary<long, object?>();
        for (var i = 0UL; i < count; i++)
        {
            if (Item(data, ref at, 0) is not long label || !fields.TryAdd(label, Item(data, ref at, 0)))
                throw new FormatException("the credential's key has an odd or repeated label");
        }

        if (!fields.TryGetValue(1, out var kty) || !fields.TryGetValue(3, out var alg) || alg is not long algorithm)
            throw new FormatException("the credential's key has no type or algorithm");
        switch (kty, algorithm)
        {
            case (2L, WebAuthn.Es256):
                if (!fields.TryGetValue(-1, out var crv) || crv is not 1L
                    || !fields.TryGetValue(-2, out var x) || x is not byte[] { Length: 32 } xs
                    || !fields.TryGetValue(-3, out var y) || y is not byte[] { Length: 32 } ys)
                    throw new FormatException("the credential's key isn't a P-256 point");
                using (var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = xs, Y = ys } }))
                    return (ec.ExportSubjectPublicKeyInfo(), WebAuthn.Es256);
            case (3L, WebAuthn.Rs256):
                if (!fields.TryGetValue(-1, out var n) || n is not byte[] { Length: > 0 } modulus
                    || !fields.TryGetValue(-2, out var e) || e is not byte[] { Length: > 0 and <= 8 } exponent)
                    throw new FormatException("the credential's key isn't an RSA key");
                using (var rsa = RSA.Create())
                {
                    rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = exponent });
                    return (rsa.ExportSubjectPublicKeyInfo(), WebAuthn.Rs256);
                }
            default:
                throw new FormatException($"the credential's key is of a kind OpenBook doesn't take (type {kty}, algorithm {algorithm})");
        }
    }

    // One item: a long for an integer, a byte[] or a string for those, null for anything else read past.
    private static object? Item(byte[] data, ref int at, int depth)
    {
        if (depth > MaxDepth)
            throw new FormatException("nested too deep");
        var (major, value) = Head(data, ref at);
        switch (major)
        {
            case 0:
                return value <= long.MaxValue ? (long)value : null;
            case 1:
                return value <= long.MaxValue ? -1 - (long)value : null;
            case 2:
            case 3:
                var bytes = Take(data, ref at, value);
                return major == 2 ? bytes : Encoding.UTF8.GetString(bytes);
            case 4:
                for (var i = 0UL; i < value; i++)
                    Item(data, ref at, depth + 1);
                return null;
            case 5:
                for (var i = 0UL; i < value; i++)
                {
                    Item(data, ref at, depth + 1);
                    Item(data, ref at, depth + 1);
                }

                return null;
            case 6:
                return Item(data, ref at, depth + 1);
            default:
                // Simple values and floats: their bytes are already read by Head.
                return null;
        }
    }

    private static byte[] Take(byte[] data, ref int at, ulong length)
    {
        if (length > (ulong)(data.Length - at))
            throw new FormatException("runs past the end");
        var bytes = data.AsSpan(at, (int)length).ToArray();
        at += (int)length;
        return bytes;
    }

    // The major type and its argument. For floats (7 with 25–27) the argument is the value's bits, read and ignored.
    private static (int Major, ulong Value) Head(byte[] data, ref int at)
    {
        if (at >= data.Length)
            throw new FormatException("runs past the end");
        var first = data[at++];
        var major = first >> 5;
        var info = first & 0x1f;
        ulong value;
        switch (info)
        {
            case < 24:
                value = (ulong)info;
                break;
            case 24:
                value = Take(data, ref at, 1)[0];
                break;
            case 25:
                value = BinaryPrimitives.ReadUInt16BigEndian(Take(data, ref at, 2));
                break;
            case 26:
                value = BinaryPrimitives.ReadUInt32BigEndian(Take(data, ref at, 4));
                break;
            case 27:
                value = BinaryPrimitives.ReadUInt64BigEndian(Take(data, ref at, 8));
                break;
            default:
                throw new FormatException("an indefinite length or a reserved value");
        }

        // A count of items can't be more than the bytes left, each taking at least one.
        if (major is 4 or 5 && value > (ulong)(data.Length - at))
            throw new FormatException("more items than bytes");
        return (major, value);
    }
}
