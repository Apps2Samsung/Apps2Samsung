using System.Net;
using System.Net.Sockets;
using Apps2Samsung.Network;

namespace Apps2Samsung.Tests.Network;

// Settings > Diagnostics > Check connection: no network here, the lookup and the connection are stand-ins.
public class ConnectionCheckTests
{
    private static readonly IPAddress V4 = IPAddress.Parse("140.82.121.4");
    private static readonly IPAddress V6 = IPAddress.Parse("2606:50c0:8000::154");

    private static Task<IPAddress[]> Lookup(string host, CancellationToken ct) => Task.FromResult(host switch
    {
        "both.test" => new[] { V4, V6 },
        "v4only.test" => new[] { V4 },
        _ => throw new SocketException((int)SocketError.HostNotFound),
    });

    private static Func<string, IPAddress, CancellationToken, Task> Answers(bool v4, bool v6) => (_, address, _) =>
        (address.AddressFamily == AddressFamily.InterNetwork ? v4 : v6)
            ? Task.CompletedTask
            : Task.FromException(new SocketException((int)SocketError.NetworkUnreachable));

    private static Task<IReadOnlyList<HostReach>> Run(bool v4, bool v6, params string[] hosts) =>
        ConnectionCheck.RunAsync(hosts, TimeSpan.FromSeconds(2), Lookup, Answers(v4, v6));

    [Fact]
    public async Task EverythingAnswers_AHostWithoutIPv6SaysSo()
    {
        var results = await Run(true, true, "both.test", "v4only.test");

        Assert.Equal(ReachState.Reachable, results[0].IPv4.State);
        Assert.Equal(ReachState.Reachable, results[0].IPv6.State);
        Assert.Equal(V6.ToString(), results[0].IPv6.Address);
        Assert.Equal(ReachState.Reachable, results[1].IPv4.State);
        Assert.Equal(ReachState.NoAddress, results[1].IPv6.State);
        Assert.Equal(ConnectionCheck.Verdict.AllGood, ConnectionCheck.VerdictOf(results));
    }

    // The case this was built for: IPv4 is down, so only the host with an IPv6 address answers.
    [Fact]
    public async Task IPv4Down_IsNamed()
    {
        var results = await Run(false, true, "both.test", "v4only.test");

        Assert.Equal(ReachState.Failed, results[0].IPv4.State);
        Assert.Equal(ReachState.Reachable, results[0].IPv6.State);
        Assert.Equal(ReachState.Failed, results[1].IPv4.State);
        Assert.False(string.IsNullOrEmpty(results[1].IPv4.Error));
        Assert.Equal(ConnectionCheck.Verdict.IPv4Down, ConnectionCheck.VerdictOf(results));
    }

    [Fact]
    public async Task IPv6Down_IsHarmless_AndNothingIsNothing()
    {
        Assert.Equal(ConnectionCheck.Verdict.IPv6Down, ConnectionCheck.VerdictOf(await Run(true, false, "both.test", "v4only.test")));
        Assert.Equal(ConnectionCheck.Verdict.Nothing, ConnectionCheck.VerdictOf(await Run(false, false, "both.test", "v4only.test")));
    }

    [Fact]
    public async Task ANameThatCannotBeLookedUp_FailsBothFamilies_AndDoesNotThrow()
    {
        var results = await Run(true, true, "both.test", "gone.test");

        Assert.NotNull(results[1].DnsError);
        Assert.Equal(ReachState.Failed, results[1].IPv4.State);
        Assert.Equal(ReachState.Failed, results[1].IPv6.State);
        Assert.Equal(ConnectionCheck.Verdict.Mixed, ConnectionCheck.VerdictOf(results));
    }

    [Fact]
    public async Task AnAddressThatNeverAnswers_FailsAfterTheTimeout()
    {
        var results = await ConnectionCheck.RunAsync(new[] { "v4only.test" }, TimeSpan.FromMilliseconds(200), Lookup,
            (_, _, ct) => Task.Delay(Timeout.Infinite, ct));

        Assert.Equal(ReachState.Failed, results[0].IPv4.State);
        Assert.Contains("no answer within", results[0].IPv4.Error);
    }

    [Fact]
    public async Task TheReport_IsOneLinePerHost_ThenTheVerdict()
    {
        var results = await Run(false, true, "both.test", "v4only.test", "gone.test");

        var lines = ConnectionCheck.Report(results, key => key switch
        {
            "connectionLine" => "{0}: IPv4 {1}, IPv6 {2}",
            "connectionLineNoLookup" => "{0}: no lookup ({1})",
            "connectionFamilyOk" => "works ({0} ms)",
            "connectionFamilyNoAddress" => "has no address",
            "connectionFamilyFailed" => "no answer ({0})",
            _ => key,
        });

        Assert.Equal(4, lines.Count);
        Assert.StartsWith("both.test: IPv4 no answer (", lines[0]);
        Assert.Contains("IPv6 works (", lines[0]);
        Assert.EndsWith("IPv6 has no address", lines[1]);
        Assert.StartsWith("gone.test: no lookup (", lines[2]);
        Assert.Equal("connectionVerdictIPv4Down", lines[3]);
    }
}
