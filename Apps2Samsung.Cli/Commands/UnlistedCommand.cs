using Apps2Samsung.Agent;
using Apps2Samsung.Install;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>unlisted --tv &lt;ip&gt; [--remove &lt;appId&gt; --yes]</c>: the apps the platform reports installed that
/// the TV's own app list leaves out, read through the Apps2Samsung Debug agent, and the removal of
/// one of them. The toolbox's "Not in the TV's list" and its Uninstall. An app like this opens by
/// id and takes room, and no screen of the TV offers to remove it.
/// </summary>
public static class UnlistedCommand
{
    public sealed record Row(string AppId, string Name, string PackageId, string Version, bool Hidden, string? IconPath, long? TotalSize, string? Place);

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv ?? s.Options.Arguments.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(ip))
            return s.Out.Fail("usage: apps2samsung-cli unlisted --tv <ip> [--remove <appId> --yes]   (`unlisted --help` for the details)", Output.Usage);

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
            var platform = await agent.ListAppsAsync(ct);
            var listed = TizenInstalledApps.ParseOrThrow(await s.Sdb.AppsAsync(ip));
            var unlisted = UnlistedApps.Find(platform, listed);
            UnlistedApps.Log(ip, unlisted);

            var remove = s.Options.RemoveApp;
            if (remove is null)
                return await ListAsync(s, agent, ip, platform.Count, unlisted, ct);

            var app = unlisted.FirstOrDefault(a => string.Equals(a.Id, remove, StringComparison.OrdinalIgnoreCase));
            if (app is null)
                return s.Out.Fail(
                    $"{remove} is not one of the apps the TV's list leaves out. `apps2samsung-cli unlisted --tv {ip}` prints them; " +
                    $"an app the TV does list is removed with `apps2samsung-cli uninstall <appId> --tv {ip}`.");

            var about = UnlistedApps.Describe(await DetailsAsync(agent, app.Id, ct));
            if (!s.Options.Yes)
            {
                var question = string.Format(s.Strings.GetString("statusConfirmUninstallUnlisted"), app.DisplayName, app.Id, ip)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (about.Length > 0)
                    question.Add(about);
                question.Add("Nothing was removed: add --yes to ask the TV to remove it.");
                return s.Out.Result(new { ok = false, tv = ip, appId = app.Id, removed = false }, question, Output.Stopped);
            }

            s.Out.Progress(string.Format(s.Strings.GetString("statusRemoving"), app.DisplayName));
            var result = await UnlistedApps.RemoveAsync(s.Sdb, ip, app, token => agent.ListAppsAsync(token), ct);
            var answer = result.LastReply ?? s.Strings.GetString("lblToolboxUnlistedNoAnswer");
            var text = result.Outcome switch
            {
                UnlistedRemovalOutcome.Removed => string.Format(s.Strings.GetString("lblToolboxUnlistedRemoved"), app.DisplayName),
                UnlistedRemovalOutcome.Kept => UnlistedApps.KeptMessage(app.DisplayName, result, s.Strings.GetString),
                _ => string.Format(s.Strings.GetString("lblToolboxUnlistedUnverified"), app.DisplayName, answer),
            };
            var removed = result.Outcome == UnlistedRemovalOutcome.Removed;
            // Removed, or the TV has no record of it (132), and known to the catalog: the line that
            // installs it again, which is what puts it back in the TV's own list. Nothing is installed
            // from here.
            var reinstall = UnlistedApps.ReinstallHelps(result) ? await ReinstallLineAsync(s, ip, app, ct) : null;
            var lines = new List<string> { text };
            if (reinstall is not null)
                lines.Add(string.Format(s.Strings.GetString("lblToolboxUnlistedReinstallCli"), reinstall.Value.Name, reinstall.Value.Line));
            return s.Out.Result(
                new { ok = removed, tv = ip, appId = app.Id, removed, outcome = result.Outcome.ToString(), asked = result.Asked, answer = result.Reply, packageManagerAnswer = result.PackageManagerReply, reinstall = reinstall?.Line },
                lines,
                removed ? Output.Ok : Output.Failed);
        }
    }

    /// <summary>
    /// The install line for a removed app the catalog knows; null when it does not, or when the
    /// catalog cannot be read now (the removal already worked, so that is no failure).
    /// </summary>
    private static async Task<(string Name, string Line)?> ReinstallLineAsync(CliServices s, string ip, DebugAgentApp app, CancellationToken ct)
    {
        try
        {
            var catalog = await s.Catalog.LoadAsync(false, ct);
            string? variants = null;
            try { variants = s.Desktop.InstalledVariantsJson; } catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
            var match = UnlistedApps.CatalogEntry(app, catalog.Entries, catalog.RemovedApps, s.Config.PackageIdRenamesJson, variants, ip, s.Options.Beta);
            return match is null ? null : (match.Release.Name, ReinstallLine(match.Release.Name, ip));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.WriteLine($"[unlisted] catalog not read for the reinstall line: {ex.Message}");
            return null;
        }
    }

    internal static string ReinstallLine(string name, string ip) =>
        $"apps2samsung-cli install \"{name}\" --tv {ip}";

    private static async Task<int> ListAsync(
        CliServices s, DebugAgentClient agent, string ip, int platformCount, IReadOnlyList<DebugAgentApp> unlisted, CancellationToken ct)
    {
        var rows = new List<Row>();
        foreach (var app in unlisted)
        {
            var details = await DetailsAsync(agent, app.Id, ct);
            rows.Add(new Row(app.Id, app.DisplayName, app.PackageId, app.Version, !app.Show, app.IconPath, details?.TotalSize, details?.Place ?? app.IconPath));
        }

        var lines = new List<string>
        {
            $"The platform reports {platformCount} apps on {ip}. {rows.Count} of them are not in the TV's own app list (the TV's own software left out):",
        };
        foreach (var row in rows)
        {
            var size = row.TotalSize is > 0 ? ", " + Apps2Samsung.Models.InstalledApp.FormatSize(row.TotalSize.Value) : string.Empty;
            lines.Add($"  {row.AppId}   {row.Name} v{row.Version}{size}{(row.Place is null ? string.Empty : ", " + row.Place)}");
        }
        if (rows.Count > 0)
            lines.Add($"Remove one with `apps2samsung-cli unlisted --tv {ip} --remove <appId> --yes`.");

        return s.Out.Result(new { ok = true, tv = ip, agentVersion = agent.AgentVersion, platformApps = platformCount, unlisted = rows }, lines);
    }

    // The size and place are an extra: an agent that predates them, or a platform that refuses, leaves the row without.
    private static async Task<DebugAgentAppDetails?> DetailsAsync(DebugAgentClient agent, string appId, CancellationToken ct)
    {
        try { return await agent.AppDetailsAsync(appId, ct); }
        catch (Exception ex) when (ex is InvalidOperationException or DebugAgentUnresponsiveException) { return null; }
    }
}
