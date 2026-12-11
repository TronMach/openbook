using System.Net;
using System.Net.Sockets;

namespace OpenBook.Application.Companies;

/// <summary>
/// What counts as one address when tries are counted (<see cref="SignInThrottle"/>, the rate limits): an IPv4 address
/// as it is, and an IPv6 address by its /64 network. One household or server is usually given a whole /64, so counting
/// each IPv6 address apart would hand anyone 2^64 fresh addresses to guess from.
/// </summary>
public static class AddressBuckets
{
    public static string Of(string? address) =>
        address is not null && IPAddress.TryParse(address, out var ip) ? Of(ip) : address ?? string.Empty;

    public static string Of(IPAddress? address)
    {
        if (address is null)
            return string.Empty;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
