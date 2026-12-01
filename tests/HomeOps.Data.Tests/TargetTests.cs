using System.Net;
using HomeOps.Data.Monitoring;

namespace HomeOps.Data.Tests;

/// <summary>Cibles de sondes et politique réseau (REQ-S04, REQ-SEC04, REC06).</summary>
public sealed class TargetTests
{
    private static readonly TargetPolicy Policy = new(
        [IPNetwork.Parse("192.168.1.0/24"), IPNetwork.Parse("fd00:1::/64")], ["lan", "invalid"], [(80, 80), (443, 443), (8000, 8100)]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(ProbeType.Http, "https://192.168.1.10/health", null, "192.168.1.10", 443)]
    [InlineData(ProbeType.Http, "http://[fd00:1::5]:8080/", null, "fd00:1::5", 8080)]
    [InlineData(ProbeType.Tcp, "nas.lan", 445, "nas.lan", 445)]
    [InlineData(ProbeType.Tls, "192.168.1.2", 443, "192.168.1.2", 443)]
    public void Valid_targets_give_the_host_and_port_to_reach(ProbeType type, string target, int? port, string host, int expectedPort) =>
        Assert.Equal(new TargetAddress(host, expectedPort), ProbeTargets.Parse(type, target, port).Address);

    [Theory]
    [InlineData(ProbeType.Http, "https://admin:secret@192.168.1.10/", null, "TARGET_CREDENTIALS")]
    [InlineData(ProbeType.Http, "https://192.168.1.10/#ancre", null, "TARGET_INVALID")]
    [InlineData(ProbeType.Http, "ftp://192.168.1.10/", null, "TARGET_INVALID")]
    [InlineData(ProbeType.Tcp, "http://nas.lan", 445, "TARGET_INVALID")]
    [InlineData(ProbeType.Tcp, "nas.lan", 70000, "PORT_INVALID")]
    public void Invalid_targets_are_refused_explicitly(ProbeType type, string target, int? port, string code) =>
        Assert.Equal(code, ProbeTargets.Parse(type, target, port).Error?.Code);

    [Theory]
    [InlineData("192.168.1.10", 443, null)]
    [InlineData("192.168.2.10", 443, "ADDRESS_NOT_ALLOWED")]
    [InlineData("192.168.1.10", 22, "PORT_NOT_ALLOWED")]
    [InlineData("fd00:2::1", 443, "ADDRESS_NOT_ALLOWED")]
    [InlineData("::ffff:192.168.1.10", 443, null)]
    [InlineData("example.com", 443, "HOST_NOT_ALLOWED")]
    [InlineData("introuvable.invalid", 443, "DNS_NOT_FOUND")]
    public async Task The_policy_allows_only_configured_networks_domains_and_ports(string host, int port, string? code)
    {
        var (addresses, error) = await Policy.CheckAsync(new TargetAddress(host, port), Ct);

        Assert.Equal(code, error?.Code);
        Assert.Equal(code is null, addresses.Length > 0);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("224.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Reserved_ranges_stay_refused_even_when_everything_is_allowed(string address)
    {
        var permissive = new TargetPolicy([IPNetwork.Parse("0.0.0.0/0"), IPNetwork.Parse("::/0")], [], [(1, 65535)]);

        Assert.False(permissive.IsAllowed(IPAddress.Parse(address)));
    }

    [Fact]
    public void Denied_networks_win_over_allowed_ones()
    {
        var policy = new TargetPolicy([IPNetwork.Parse("172.16.0.0/12")], [], [(443, 443)], [IPNetwork.Parse("172.30.88.0/24")]);

        Assert.True(policy.IsAllowed(IPAddress.Parse("172.30.90.10")));
        Assert.False(policy.IsAllowed(IPAddress.Parse("172.30.88.5")));
    }

    [Fact]
    public async Task Nothing_is_allowed_by_default()
    {
        var empty = new TargetPolicy([], [], []);

        Assert.Equal("PORT_NOT_ALLOWED", (await empty.CheckAsync(new TargetAddress("192.168.1.10", 443), Ct)).Error?.Code);
        Assert.False(empty.IsAllowed(IPAddress.Parse("192.168.1.10")));
    }
}
