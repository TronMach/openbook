using System.Net;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Domain.Tests;

public sealed class TrustedDeviceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 14, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.0/24")]
    [InlineData("192.168.1.20/24", "192.168.1.0/24")]
    [InlineData("10.0.0.5", "10.0.0.5/32")]
    [InlineData("172.16.9.9/12", "172.16.0.0/12")]
    [InlineData("fd00::1/8", "fd00::/8")]
    [InlineData("2001:db8::1", "2001:db8::1/128")]
    [InlineData("::ffff:192.168.1.7/24", "192.168.1.0/24")]
    [InlineData("100.64.0.0/10", "100.64.0.0/10")]
    public void A_network_is_stored_in_standard_form(string typed, string stored) =>
        Assert.Equal(stored, NetworkList.Normalize(typed));

    [Fact]
    public void Entries_may_be_on_lines_or_separated_and_repeats_go()
    {
        var text = NetworkList.Normalize("192.168.1.0/24\r\n10.0.0.5, 10.0.0.5;  fd00::/8\t192.168.1.9/24 ");
        Assert.Equal("192.168.1.0/24\n10.0.0.5/32\nfd00::/8", text);
        Assert.Equal(text, NetworkList.Normalize(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n , ")]
    public void No_text_is_no_networks(string? text)
    {
        Assert.Empty(NetworkList.Parse(text));
        Assert.Null(NetworkList.Normalize(text));
    }

    [Theory]
    [InlineData("office", "device.network_invalid")]
    [InlineData("192.168.1.0/33", "device.network_invalid")]
    [InlineData("fd00::/129", "device.network_invalid")]
    [InlineData("192.168.1.0/", "device.network_invalid")]
    [InlineData("192.168.1.0/-1", "device.network_invalid")]
    [InlineData("192.168.1.0/+8", "device.network_invalid")]
    [InlineData("192.168.1.0/24/8", "device.network_invalid")]
    [InlineData("192.168.1", "device.network_invalid")]
    [InlineData("010.0.0.1", "device.network_invalid")]
    [InlineData("0x0a.0.0.1/8", "device.network_invalid")]
    [InlineData("3232235777", "device.network_invalid")]
    [InlineData("fe80::1%3", "device.network_invalid")]
    [InlineData("0.0.0.0/0", "device.network_everything")]
    [InlineData("::/0", "device.network_everything")]
    [InlineData("127.0.0.1", "device.network_loopback")]
    [InlineData("127.0.0.0/8", "device.network_loopback")]
    [InlineData("::1", "device.network_loopback")]
    public void Entries_that_cant_be_trusted_are_refused(string text, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(() => NetworkList.Parse(text)).Code);

    [Fact]
    public void At_most_fifty_networks()
    {
        var fifty = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"10.0.{i}.0/24"));
        Assert.Equal(50, NetworkList.Parse(fifty).Count);
        Assert.True(NetworkList.Normalize(string.Join('\n', Enumerable.Range(1, 50).Select(i => $"2001:db8:{i:x4}:ffff:ffff:ffff:ffff:ffff"))) is { Length: <= NetworkList.MaxLength });
        Assert.Equal("device.networks_too_many", Assert.Throws<DomainException>(() => NetworkList.Parse(fifty + "\n10.1.0.0/16")).Code);
        Assert.Equal("device.networks_too_many", Assert.Throws<DomainException>(() => NetworkList.Parse(new string(' ', NetworkList.MaxLength * 2) + "10.0.0.1")).Code);
    }

    [Theory]
    [InlineData("192.168.1.77", true)]
    [InlineData("::ffff:192.168.1.77", true)]
    [InlineData("192.168.2.1", false)]
    [InlineData("fd12:3456::9", true)]
    [InlineData("2001:db8::9", false)]
    public void An_address_is_inside_a_listed_network_or_not(string address, bool inside) =>
        Assert.Equal(inside, NetworkList.Contains(NetworkList.Parse("192.168.1.0/24, fd00::/8"), IPAddress.Parse(address)));

    [Theory]
    [InlineData(DeviceRule.AnyDevice, "203.0.113.7", false)]
    [InlineData(DeviceRule.AnyDevice, null, false)]
    [InlineData(DeviceRule.Everywhere, "192.168.1.5", true)]
    [InlineData(DeviceRule.Everywhere, null, true)]
    [InlineData(DeviceRule.OutsideTrustedNetworks, "192.168.1.5", false)]
    [InlineData(DeviceRule.OutsideTrustedNetworks, "203.0.113.7", true)]
    [InlineData(DeviceRule.OutsideTrustedNetworks, "127.0.0.1", true)]
    [InlineData(DeviceRule.OutsideTrustedNetworks, "::1", true)]
    [InlineData(DeviceRule.OutsideTrustedNetworks, null, true)]
    public void The_rule_says_where_an_approved_device_is_needed(DeviceRule rule, string? address, bool needed)
    {
        var settings = SignInSettings.Create();
        settings.RequireDevices(rule, "192.168.1.0/24");
        Assert.Equal(needed, settings.NeedsApprovedDevice(address is null ? null : IPAddress.Parse(address)));
    }

    [Fact]
    public void Trusted_networks_need_a_list_and_any_list_is_kept_tidied()
    {
        var settings = SignInSettings.Create();
        Assert.Equal(DeviceRule.AnyDevice, settings.DeviceRule);
        Assert.Equal("device.networks_required", Assert.Throws<DomainException>(() => settings.RequireDevices(DeviceRule.OutsideTrustedNetworks, " ")).Code);
        Assert.Equal("device.rule_invalid", Assert.Throws<DomainException>(() => settings.RequireDevices((DeviceRule)7, null)).Code);
        Assert.Equal("device.network_invalid", Assert.Throws<DomainException>(() => settings.RequireDevices(DeviceRule.Everywhere, "office")).Code);
        Assert.Equal(DeviceRule.AnyDevice, settings.DeviceRule);

        settings.RequireDevices(DeviceRule.Everywhere, "10.0.0.9/8");
        Assert.Equal((DeviceRule.Everywhere, "10.0.0.0/8"), (settings.DeviceRule, settings.TrustedNetworks));
        settings.RequireDevices(DeviceRule.AnyDevice, null);
        Assert.Null(settings.TrustedNetworks);
    }

    [Fact]
    public void A_passkey_is_approved_once()
    {
        var made = UserPasskey.Create(Guid.NewGuid(), "id", [1], -7, 0, "Laptop", "books.example.com", Now);
        Assert.True(made.IsApproved);
        Assert.Null(made.ApprovedBy);

        var waiting = UserPasskey.Create(Guid.NewGuid(), "id2", [1], -7, 0, "Phone", "books.example.com", Now, approved: false);
        Assert.False(waiting.IsApproved);
        waiting.Approve("admin", Now.AddMinutes(5));
        Assert.Equal((Now.AddMinutes(5), "admin"), (waiting.ApprovedAt!.Value, waiting.ApprovedBy));
        Assert.Equal("passkey.approved_already", Assert.Throws<DomainException>(() => waiting.Approve("admin", Now)).Code);
    }

    [Fact]
    public void A_proxy_list_may_name_this_computer_but_a_list_that_lets_people_in_may_not()
    {
        Assert.Equal(["127.0.0.1/32", "::1/128", "172.18.0.0/16"], NetworkList.Parse("127.0.0.1, ::1; 172.18.0.0/16", allowLoopback: true).Select(n => n.ToString()));
        Assert.Equal("device.network_loopback", Assert.Throws<DomainException>(() => NetworkList.Parse("127.0.0.1")).Code);
        Assert.Equal("device.network_everything", Assert.Throws<DomainException>(() => NetworkList.Parse("0.0.0.0/0", allowLoopback: true)).Code);
    }

    [Fact]
    public void An_api_key_with_an_address_list_works_only_from_there_and_notes_where_it_was_used()
    {
        var (open, _) = ApiKey.Create(Guid.NewGuid(), "Anywhere", Now);
        Assert.Null(open.AllowedNetworks);
        Assert.True(open.AllowsAddress(null));
        Assert.True(open.AllowsAddress(IPAddress.Parse("203.0.113.7")));

        var (shop, _) = ApiKey.Create(Guid.NewGuid(), "Shop", Now, allowedNetworks: "198.51.100.9/24\n203.0.113.7");
        Assert.Equal("198.51.100.0/24\n203.0.113.7/32", shop.AllowedNetworks);
        Assert.True(shop.AllowsAddress(IPAddress.Parse("198.51.100.200")));
        Assert.True(shop.AllowsAddress(IPAddress.Parse("::ffff:203.0.113.7")));
        Assert.False(shop.AllowsAddress(IPAddress.Parse("192.0.2.1")));
        Assert.False(shop.AllowsAddress(null));
        Assert.Equal("device.network_loopback", Assert.Throws<DomainException>(() => ApiKey.Create(Guid.NewGuid(), "Here", Now, allowedNetworks: "127.0.0.1")).Code);

        Assert.True(shop.RecordUse(Now, "198.51.100.200"));
        Assert.False(shop.RecordUse(Now.AddSeconds(10), "198.51.100.200"));
        // A use from somewhere new is written down at once, not a minute later.
        Assert.True(shop.RecordUse(Now.AddSeconds(20), "203.0.113.7"));
        Assert.Equal("203.0.113.7", shop.LastUsedAddress);
    }

    [Fact]
    public void A_session_keeps_the_passkey_it_signed_in_with()
    {
        var passkey = Guid.NewGuid();
        Assert.Equal(passkey, UserSession.Start(Guid.NewGuid(), "stamp", "Edge on Windows", "203.0.113.7", Now, passkey).PasskeyId);
        Assert.Null(UserSession.Start(Guid.NewGuid(), "stamp", null, null, Now).PasskeyId);
    }
}
