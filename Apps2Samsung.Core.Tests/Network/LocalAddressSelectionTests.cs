using System.Net;
using System.Net.NetworkInformation;
using Apps2Samsung.Models;
using Apps2Samsung.Services;

namespace Apps2Samsung.Core.Tests.Network;

public sealed class LocalAddressSelectionTests
{
    private static readonly string[] Candidates = { "10.0.0.5", "192.168.43.1" };
    private static readonly LocalNetwork[] Networks =
    {
        new(IPAddress.Parse("192.168.43.1"), LocalNetwork.DefaultMask, "swlan0"),
    };

    [Fact]
    public void ExistingChoiceWinsOverSubnetAndRoute() =>
        Assert.Equal("10.0.0.5", LocalAddress.ForTv("192.168.43.10", "10.0.0.5", Candidates,
            ip => LocalNetwork.LocalIpFor(Networks, ip), _ => "172.16.0.2"));

    [Fact]
    public void MissingChoiceIsSkippedAndHotspotSubnetWinsOverCellularRoute() =>
        Assert.Equal("192.168.43.1", LocalAddress.ForTv("192.168.43.10", "10.0.0.99", Candidates,
            ip => LocalNetwork.LocalIpFor(Networks, ip), _ => "100.64.0.2"));

    [Fact]
    public void RouteWinsEvenWhenItIsNotInCandidates() =>
        Assert.Equal("192.168.1.20", LocalAddress.ForTv("192.168.2.10", null, Candidates,
            _ => null, _ => "192.168.1.20"));

    [Fact]
    public void FirstUsableCandidateIsTheFallback() =>
        Assert.Equal("10.0.0.5", LocalAddress.ForTv(null, null,
            new[] { "127.0.0.1", "0.0.0.0", "10.0.0.5", "192.168.43.1" }, _ => null, _ => null));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    public void InvalidSubnetAndRouteFallBackToCandidate(string invalid) =>
        Assert.Equal("10.0.0.5", LocalAddress.ForTv(null, invalid, Candidates, _ => invalid, _ => invalid));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    public void InvalidAddressesNeverWin(string invalid) =>
        Assert.Null(LocalAddress.ForTv(null, invalid, new[] { invalid }, _ => invalid, _ => invalid));

    [Fact]
    public void RouteLookupNetworkFailureFallsBackToCandidate() =>
        Assert.Equal("10.0.0.5", LocalAddress.ForTv(null, null, Candidates, _ => null,
            _ => throw new NetworkInformationException()));

    [Fact]
    public void UnexpectedRouteLookupFailureIsNotSwallowed() =>
        Assert.Throws<ArgumentException>(() => LocalAddress.ForTv(null, null, Candidates, _ => null,
            _ => throw new ArgumentException()));
}
