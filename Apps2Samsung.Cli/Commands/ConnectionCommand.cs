using Apps2Samsung.Network;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>connection</c>: whether the addresses this app depends on (apps2samsung.com and GitHub's)
/// answer from this device, over IPv4 and over IPv6 (<see cref="ConnectionCheck"/>). The same check
/// as Settings &gt; Backup and diagnostics &gt; Check connection in the apps.
/// </summary>
public static class ConnectionCommand
{
    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        if (s.Options.Arguments.FirstOrDefault() is { } extra)
            return s.Out.Fail($"unknown connection argument '{extra}'\n{Help.For("connection")}", Output.Usage);

        var results = await ConnectionCheck.RunAsync(ct: ct);
        var verdict = ConnectionCheck.VerdictOf(results);

        var lines = results.Select(ConnectionCheck.Describe).ToList();
        lines.Add(verdict switch
        {
            ConnectionCheck.Verdict.AllGood => "Everything answers.",
            ConnectionCheck.Verdict.IPv4Down => "Nothing answers over IPv4 from this device. GitHub itself has no IPv6 address, so the catalog and installs fail until IPv4 works again: check the router, the provider or a VPN.",
            ConnectionCheck.Verdict.IPv6Down => "IPv4 works; the IPv6 addresses do not answer. That is harmless here: everything is reachable over IPv4.",
            ConnectionCheck.Verdict.Nothing => "Nothing answers: this device is offline, or a firewall or filter blocks these addresses.",
            _ => "Some addresses do not answer; the lines above say which.",
        });

        object Family(FamilyReach f) => new
        {
            state = f.State switch { ReachState.Reachable => "reachable", ReachState.NoAddress => "no-address", _ => "failed" },
            address = f.Address,
            ms = f.Milliseconds,
            error = f.Error,
        };
        var ok = verdict is ConnectionCheck.Verdict.AllGood or ConnectionCheck.Verdict.IPv6Down;
        return s.Out.Result(
            new
            {
                ok,
                verdict = verdict switch
                {
                    ConnectionCheck.Verdict.AllGood => "all-good",
                    ConnectionCheck.Verdict.IPv4Down => "ipv4-down",
                    ConnectionCheck.Verdict.IPv6Down => "ipv6-down",
                    ConnectionCheck.Verdict.Nothing => "nothing",
                    _ => "mixed",
                },
                hosts = results.Select(r => new { host = r.Host, dnsError = r.DnsError, ipv4 = Family(r.IPv4), ipv6 = Family(r.IPv6) }),
            },
            lines);
    }
}
