using Apps2Samsung.Agent;
using Apps2Samsung.Install;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>installer-probe --tv &lt;ip&gt;</c>: the app list of the TV's own installer (127.0.0.1:9013), read once
/// with every type and once per type bit through the Apps2Samsung Debug agent. It says which type the
/// installer gives each kind of app, which is what an install to a USB drive needs to know for a
/// .tpk. The toolbox's "Probe the TV's installer". Reads only: nothing is installed or changed.
/// </summary>
public static class InstallerProbeCommand
{
    public sealed record Row(int Type, int? Status, int Characters, IReadOnlyList<string> Apps, string AppTypes, string? Error);

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv ?? s.Options.Arguments.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(ip))
            return s.Out.Fail("usage: apps2samsung-cli installer-probe --tv <ip>   (`installer-probe --help` for the details)", Output.Usage);

        DebugAgentClient agent;
        try
        {
            agent = await LeftoversCommand.AttachAsync(s, ip, ct);
        }
        catch (DebugAgentInstallException ex)
        {
            return s.Out.Fail($"{s.Strings.GetString(ex.Key)} ({ex.Message})");
        }
        catch (LeftoversCommand.TvUnreachableException ex)
        {
            return s.Out.Fail(
                $"{ip} did not list its apps ({ex.Message}), so the debug agent can't be reached. On the TV, Developer Mode must be on and " +
                "Host PC IP must be this machine's current address (or 127.0.0.1 with TV-Store's relay turned on); restart the TV after changing either.");
        }

        await using (agent)
        {
            if (!agent.SupportsInstallerProbe)
            {
                return s.Out.Fail(
                    $"The debug agent on the TV is v{agent.AgentVersion}; reading the TV's installer needs v{DebugAgentClient.InstallerProbeSince} or later, " +
                    "and this build could not replace it. Run the command again; if the same answer comes back, remove the Apps2Samsung Debug agent on the TV and retry.");
            }

            DebugAgentPlatform? platform = null;
            try { platform = await agent.PlatformAsync(ct); }
            catch (Exception ex) when (ex is InvalidOperationException or DebugAgentUnresponsiveException) { }

            var rows = await InstallerProbe.RunAsync(agent,
                (done, total) => s.Out.Progress(string.Format(s.Strings.GetString("lblToolboxInstallerProbeProgress"), done + 1, total)), ct);
            var lines = InstallerProbe.Report(rows, platform).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            var reached = rows.Count > 0 && rows[0].Error is null;
            return s.Out.Result(
                new
                {
                    ok = reached,
                    tv = ip,
                    agentVersion = agent.AgentVersion,
                    model = platform?.Model,
                    tizen = platform?.Tizen,
                    reads = rows.Select(r => new Row(r.Type, r.Status, r.Body.Length, InstallerProbe.AppIds(r.Body), InstallerProbe.AppTypes(r.Body), r.Error)),
                },
                lines,
                reached ? Output.Ok : Output.Failed);
        }
    }
}
