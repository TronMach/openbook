using System.Globalization;
using System.Net;
using System.Net.Sockets;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Companies;

/// <summary>Where people may sign in from without a device an admin has approved (a passkey: <see cref="UserPasskey.IsApproved"/>).</summary>
public enum DeviceRule
{
    /// <summary>Any device, as before trusted devices existed.</summary>
    AnyDevice,

    /// <summary>From the trusted networks any device; from everywhere else only an approved one.</summary>
    OutsideTrustedNetworks,

    /// <summary>Only approved devices, wherever the request comes from.</summary>
    Everywhere,
}

/// <summary>Whether a request has to come from an approved device.</summary>
public static class DeviceRules
{
    /// <summary>
    /// True when a request from <paramref name="address"/> needs an approved device. An unknown address counts as outside:
    /// the rule fails closed. Loopback addresses can't be trusted networks (<see cref="NetworkList.Parse"/>), so requests
    /// a proxy on the same computer passes on without the client's address count as outside too.
    /// </summary>
    public static bool NeedsApprovedDevice(DeviceRule rule, IReadOnlyList<IPNetwork> trusted, IPAddress? address) => rule switch
    {
        DeviceRule.AnyDevice => false,
        DeviceRule.OutsideTrustedNetworks => address is null || !NetworkList.Contains(trusted, address),
        _ => true,
    };
}

/// <summary>
/// A list of networks people type in ("192.168.1.0/24", "10.0.0.5", "fd00::/8"), one or more to a line or separated by
/// commas, semicolons or spaces. A bare address is that address alone; bits past the prefix are dropped
/// ("192.168.1.20/24" is 192.168.1.0/24). It's stored as it's shown back: one network to a line, in standard form.
/// </summary>
public static class NetworkList
{
    public const int MaxNetworks = 50;

    /// <summary>The stored text's longest: 50 IPv6 networks in standard form fit.</summary>
    public const int MaxLength = 2500;

    private static readonly char[] Separators = ['\r', '\n', ',', ';', ' ', '\t'];

    /// <summary>The networks in <paramref name="text"/>, without repeats; empty for no text.</summary>
    /// <param name="allowLoopback">
    /// For a list of proxies, where the one on the same computer is the usual case. Never for a list that lets people in:
    /// everything such a proxy passes on comes from loopback.
    /// </param>
    /// <exception cref="DomainException">An entry isn't an address or network, trusts every address, is loopback, or there are too many.</exception>
    public static IReadOnlyList<IPNetwork> Parse(string? text, bool allowLoopback = false)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        if (text.Length > MaxLength * 2)
            throw TooMany();
        var networks = new List<IPNetwork>();
        foreach (var entry in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var network = ParseOne(entry, allowLoopback);
            if (!networks.Contains(network))
                networks.Add(network);
            if (networks.Count > MaxNetworks)
                throw TooMany();
        }

        return networks;
    }

    /// <summary>The list in its stored form, or null when it's empty.</summary>
    public static string? Normalize(string? text)
    {
        var networks = Parse(text);
        return networks.Count == 0 ? null : string.Join('\n', networks.Select(n => n.ToString()));
    }

    /// <summary>Whether <paramref name="address"/> is in one of the networks; an IPv4 address written as IPv6 counts as IPv4.</summary>
    public static bool Contains(IReadOnlyList<IPNetwork> networks, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(networks);
        ArgumentNullException.ThrowIfNull(address);
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        foreach (var network in networks)
            if (network.Contains(plain))
                return true;
        return false;
    }

    private static IPNetwork ParseOne(string entry, bool allowLoopback)
    {
        var slash = entry.IndexOf('/', StringComparison.Ordinal);
        var addressText = slash < 0 ? entry : entry[..slash];
        // A zone ("fe80::1%eth0") names a network card on this computer, not a network.
        if (addressText.Contains('%', StringComparison.Ordinal) || !IPAddress.TryParse(addressText, out var address)
            || address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
            throw Invalid(entry);
        // .NET also reads the old short and octal forms ("192.168.1" is 192.168.0.1, "010.0.0.1" is 8.0.0.1): only the
        // four plain numbers mean what people expect.
        if (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != addressText)
            throw Invalid(entry);
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (slash >= 0)
        {
            var prefixText = entry[(slash + 1)..];
            if (prefixText.Length is 0 or > 3 || !prefixText.All(char.IsAsciiDigit)
                || !int.TryParse(prefixText, NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > bits)
                throw Invalid(entry);
        }

        if (prefix == 0)
            throw new DomainException("device.network_everything", $"{entry} would trust every address on the internet.");
        if (!allowLoopback && IPAddress.IsLoopback(address))
            throw new DomainException("device.network_loopback",
                $"{entry} is this computer's own address. Everything a proxy on the server passes on comes from it, so it can't be a trusted network.");
        return new IPNetwork(Masked(address, prefix), prefix);
    }

    private static IPAddress Masked(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }

        return new IPAddress(bytes);
    }

    private static DomainException Invalid(string entry) =>
        new("device.network_invalid", $"\"{(entry.Length > 60 ? entry[..60] + "…" : entry)}\" isn't an address or a network such as 192.168.1.0/24.");

    private static DomainException TooMany() =>
        new("device.networks_too_many", $"List at most {MaxNetworks} trusted networks.");
}
