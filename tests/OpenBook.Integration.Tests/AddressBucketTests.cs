using OpenBook.Application.Companies;

namespace OpenBook.Integration.Tests;

/// <summary>Tries are counted per IPv4 address and per IPv6 /64, so a /64 can't guess from 2^64 fresh addresses.</summary>
public sealed class AddressBucketTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("::1", "::/64")]
    [InlineData("not an address", "not an address")]
    [InlineData(null, "")]
    public void An_address_counts_as_itself_or_its_ipv6_network(string? address, string bucket) =>
        Assert.Equal(bucket, AddressBuckets.Of(address));

    [Fact]
    public void Wrong_passwords_from_one_ipv6_network_shut_it_out_whatever_address_they_come_from()
    {
        var throttle = new SignInThrottle();
        var user = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < OpenBook.Domain.Companies.User.MaxFailedLogins; i++)
            throttle.RecordFailure(user, $"2001:db8:1:2::{i + 1:x}", now);

        Assert.NotNull(throttle.BlockedUntil(user, "2001:db8:1:2:ffff::9", now));
        Assert.Null(throttle.BlockedUntil(user, "2001:db8:1:3::1", now));
        Assert.Null(throttle.BlockedUntil(user, "203.0.113.7", now));
    }
}
