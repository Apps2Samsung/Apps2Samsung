using Apps2Samsung.Design;
using Apps2Samsung.Models;
using Apps2Samsung.Sdb;
using Apps2Samsung.Services;
using Apps2Samsung.Interfaces;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// A found TV as the CLI reports it, shared by <c>scan</c> and <c>tv</c>. The verdict is the apps'
/// TV card's (Core <see cref="TvCardStates"/>, the Developer Mode guide's Diagnose): a Host PC IP that
/// points elsewhere is "not ready" even with the debug port open. <paramref name="Route"/> says how
/// an install reaches the TV: "direct" (sdbd, port 26101) or "relay" (TV-Store's relay on the TV,
/// Host PC IP 127.0.0.1); <paramref name="RelayDown"/> when that relay does not answer.
/// </summary>
public sealed record TvState(
    string Ip,
    string? Name,
    string? Model,
    bool DeveloperMode,
    string? DeveloperIp,
    bool DebugPortOpen,
    bool Ready,
    string? NotReadyReason,
    string? Mac,
    string Route = "direct",
    bool RelayDown = false,
    string? Problem = null)
{
    /// <summary>This machine's address toward this TV: what to type as Host PC IP on it.</summary>
    public string? LocalIp { get; init; }

    public static TvState From(NetworkDevice d, string? localIp, IReadOnlyCollection<string>? localIps = null)
    {
        var ips = localIps ?? (localIp is null ? Array.Empty<string>() : new[] { localIp });
        var card = TvCardStates.ForDevice(d, ips, localIp, key => key);
        var problem = card.Problem;
        var ready = problem == DevModeProblem.None;
        var me = localIp is null ? "" : $" ({localIp})";
        string? reason = problem switch
        {
            DevModeProblem.None => null,
            DevModeProblem.DeveloperModeOff =>
                "Developer Mode is off. On the TV: Apps, type 1 2 3 4 5 on the remote, turn Developer mode on, enter this machine's IP"
                + me + ", then restart the TV.",
            DevModeProblem.IpMismatch =>
                $"Developer Mode points at {d.DeveloperIP}, not at this machine{me}. Change the Host PC IP on the TV, then restart it.",
            DevModeProblem.IpReversed =>
                $"Developer Mode points at {d.DeveloperIP}: that is this machine's IP{me} typed back to front. Correct the Host PC IP on the TV, then restart it.",
            DevModeProblem.RelayDown =>
                $"Host PC IP is 127.0.0.1, so installs go through TV-Store's relay on the TV (port {SdbEndpoint.RelayPort(d.IpAddress)}), and it does not answer. "
                + "On the TV, open TV-Store, go to Settings and turn on \"Connect from Apps2Samsung\" (TV-Store 0.3.14 or newer)."
                + (string.IsNullOrWhiteSpace(d.RelayError) ? "" : $" TV-Store says: {d.RelayError}"),
            _ => "Developer Mode looks right but the TV's install service is not running yet. Restart the TV (hold the power button until it shuts down, or unplug it for a minute).",
        };
        return new TvState(d.IpAddress, d.DeviceName, d.ModelName,
            string.Equals(d.DeveloperMode, "1", StringComparison.Ordinal), d.DeveloperIP,
            d.DebugPortOpen, ready, reason, d.MacAddress,
            card.ViaRelay ? "relay" : "direct", card.RelayDown,
            ready ? null : problem.ToString()) { LocalIp = localIp };
    }

    public string Line()
    {
        var who = string.Join(" ", new[] { Model, Name }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var status = Ready ? "ready" : "not ready";
        var route = Route == "relay" ? (RelayDown ? " (via TV-Store relay, relay off)" : " (via TV-Store relay)") : "";
        var dev = DeveloperMode
            ? $"developer mode on, host {DeveloperIp ?? "?"}{route}"
            : "developer mode off";
        return $"{Ip,-15} {status,-9} {dev}{(who.Length > 0 ? $"  [{who}]" : "")}";
    }
}

internal static class LocalIp
{
    /// <summary>
    /// The explicit CLI address, otherwise the card picked in the desktop's Settings if present, or the address toward the TV.
    /// </summary>
    public static string? Of(CliServices s, string? tvIp, IReadOnlyCollection<string>? localIps = null)
    {
        return Of(s.Network, s.Options.LocalIp, s.PickedCardIp, s.Desktop.UserCustomIp, tvIp, localIps);
    }

    internal static string? Of(INetworkService network, string? typed, string? saved, string? customTvIp,
        string? tvIp, IReadOnlyCollection<string>? localIps = null)
    {
        typed = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
        if (typed is not null)
            return typed;
        var candidates = (localIps ?? All(network, typed, customTvIp)).ToList();
        try
        {
            candidates.AddRange(network.GetRelevantLocalIPs(virtualScan: true)
                .Select(ip => ip.ToString()).Where(ip => ip != customTvIp));
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or SocketException) { }
        return LocalAddress.ForTv(tvIp, saved, candidates, network.GetLocalIpOnSubnetOf);
    }

    /// <summary>Local addresses and the explicit CLI override, excluding the extra TV scan address.</summary>
    public static IReadOnlyCollection<string> All(CliServices s) =>
        All(s.Network, s.Options.LocalIp, s.Desktop.UserCustomIp);

    internal static IReadOnlyCollection<string> All(INetworkService network, string? typed, string? customTvIp)
    {
        var addresses = new List<string>();
        try
        {
            addresses.AddRange(network.GetRelevantLocalIPs().Select(ip => ip.ToString())
                .Where(ip => ip != customTvIp));
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or SocketException) { }
        typed = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
        if (typed is not null && !addresses.Contains(typed))
            addresses.Add(typed);
        return addresses;
    }
}
