using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;
using Apps2Samsung.Packaging;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// `update --tv <ip> --all` or `update <app>... --tv <ip>` (#1067): installs the catalog's newer version
/// of apps on the TV, one after the other, each exactly as `install` would (same variant, same source,
/// the values the desktop saved for a package that asks for some), and ends with one summary. --all takes
/// the apps whose catalog version is clearly higher; an app whose versions differ but cannot be ordered
/// is only updated when named.
/// </summary>
public static class UpdateCommand
{
    private sealed record Target(string Name, GitHubRelease Release, Asset Asset, string? From, string? Installed, string? To, bool Beta = false);

    /// <summary>Every name an installed app answers to on the command line: its own, its id, and the catalog's name for it.</summary>
    private static IEnumerable<string> Names(InstalledApp app, IReadOnlyList<GitHubRelease> entries, string? renames, string? variants, string ip)
    {
        yield return app.DisplayName;
        yield return app.TizenId;
        if (InstalledAppUpdates.Find(app, entries, renames, variants, ip) is { } match)
            yield return match.Release.Name;
    }

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv;
        var names = s.Options.Arguments.ToList();
        if (string.IsNullOrWhiteSpace(ip) || (!s.Options.All && names.Count == 0))
            return s.Out.Fail("usage: apps2samsung-cli update --tv <ip> --all   or   update <app>... --tv <ip>", Output.Usage);

        s.Out.Progress($"Reading the apps on {ip}…");
        var apps = TizenInstalledApps.ParseOrThrow(await s.Sdb.AppsAsync(ip));
        s.Out.Progress("Comparing with the catalog…");
        var catalog = await s.Catalog.LoadAsync(false, ct);
        var removed = catalog.RemovedApps;
        string? variants = null;
        try { variants = s.Desktop.InstalledVariantsJson; } catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }

        // A name that is no app on this TV is a mistake to say out loud (#1128), not "No update for":
        // that reads the same as an app that is simply up to date, and it exited 0.
        var absent = names.Where(n => !apps.Any(a => Names(a, catalog.Entries, s.Config.PackageIdRenamesJson, variants, ip)
            .Any(known => string.Equals(known, n, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (absent.Count > 0)
            return s.Out.Fail($"Not on {ip}: {string.Join(", ", absent)}. Nothing was updated. `apps2samsung-cli installed --tv {ip}` prints what is there.",
                details: new { notInstalled = absent });

        var targets = new List<Target>();
        var notFound = new List<string>();
        var leftToDesktop = new List<string>();
        foreach (var app in apps)
        {
            if (RemovedApps.Find(app, removed, catalog.Entries, s.Config.PackageIdRenamesJson) is not null)
                continue;
            // With --beta an app that runs its beta is compared with the beta, and updated to the next one (#1191).
            if (InstalledAppUpdates.Find(app, catalog.Entries, s.Config.PackageIdRenamesJson, variants, ip, betaVersions: s.Options.Beta) is not { } match)
                continue;
            var named = names.Any(n => string.Equals(n, match.Release.Name, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(n, app.DisplayName, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(n, app.TizenId, StringComparison.OrdinalIgnoreCase));
            var wanted = named ? match.HasUpdate : s.Options.All && match.State == CatalogVersionState.UpdateAvailable;
            if (!wanted)
                continue;
            // A Jellyfin the desktop app built with its settings (server, sign-in, plugins, #1113):
            // this tool has none of them, so its update would put the plain package in its place.
            var catalogId = PackageIdRenameStore.OriginalAppIdOf(s.Config.PackageIdRenamesJson, app.TizenId) ?? app.TizenId;
            if (InstalledVariantStore.Find(variants, ip, catalogId) is { Configured: true })
            {
                leftToDesktop.Add(match.Release.Name);
                continue;
            }
            // A Jellyfin build is compared on its jellyfin-web version; the TV says 0.1.0 for all of them.
            targets.Add(new Target(match.Release.Name, match.Release, match.Asset, SourcesCommand.FromValue(match.Release.Source),
                match.InstalledVersion ?? (string.IsNullOrWhiteSpace(app.Version) ? null : app.Version), match.CatalogVersion, match.OnBeta));
        }
        foreach (var n in names)
            if (!targets.Any(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase)) &&
                !leftToDesktop.Any(l => string.Equals(l, n, StringComparison.OrdinalIgnoreCase)))
                notFound.Add(n);
        var desktopLines = leftToDesktop
            .Select(n => $"{n}: installed by the desktop app with your Jellyfin settings (server, plugins); update it there to keep them.")
            .ToList();

        if (targets.Count == 0)
        {
            var nothing = new List<string>(desktopLines);
            if (notFound.Count > 0)
                nothing.Add($"Up to date, or not in the catalog: {string.Join(", ", notFound)}.");
            if (nothing.Count == 0)
                nothing.Add($"Every app on {ip} is up to date with the catalog.");
            return s.Out.Result(new { ok = true, tv = ip, updated = Array.Empty<object>(), notFound, leftToDesktop }, nothing);
        }

        var results = new List<object>();
        var lines = new List<string>();
        var failed = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            s.Out.Progress($"Updating {i + 1} of {targets.Count}: {t.Name} {t.Installed} → {t.To}");
            var args = InstallArgs(s, ip, t);
            int exit;
            JsonElement? answer = null;
            if (s.Out.AsJson)
            {
                // Each install answers with its own JSON document; this keeps them for the one summary.
                var captured = new StringWriter();
                using (Output.CaptureStdOut(captured))
                    exit = await Dispatch.RunLineAsync(args, ct, s.Sdb);
                try { answer = JsonDocument.Parse(captured.ToString()).RootElement.Clone(); } catch (JsonException) { }
            }
            else
            {
                exit = await Dispatch.RunLineAsync(args, ct, s.Sdb);
            }

            if (exit != Output.Ok)
                failed++;
            lines.Add($"{t.Name}: {(exit == Output.Ok ? $"updated to {t.To}" : "failed (see above)")}");
            results.Add(new { app = t.Name, from = t.Installed, to = t.To, ok = exit == Output.Ok, exit, install = answer });
        }

        lines.Insert(0, failed == 0 ? $"{targets.Count - failed} updated on {ip}." : $"{targets.Count - failed} updated, {failed} failed on {ip}.");
        lines.AddRange(desktopLines);
        if (notFound.Count > 0)
            lines.Add($"No update for: {string.Join(", ", notFound)}.");
        return s.Out.Result(new { ok = failed == 0, tv = ip, updated = results, notFound, leftToDesktop }, lines, failed == 0 ? Output.Ok : Output.Failed);
    }

    // The `install` line for one app, with the options of this run that matter to an install.
    private static List<string> InstallArgs(CliServices s, string ip, Target t)
    {
        var args = InstallLine(s, ip, t.Name, t.Asset, t.From);
        if (t.Beta)
            args.Add("--beta");
        return args;
    }

    /// <summary>
    /// The `install` line that puts <paramref name="asset"/> of the catalog app <paramref name="name"/>
    /// on the TV, carrying this run's install options: what `update` and `tv restore` (#1069) run per app.
    /// A package that asks for values gets --set from this line first, then <paramref name="values"/>
    /// (a TV profile's), then what the desktop saved (#791).
    /// </summary>
    internal static List<string> InstallLine(CliServices s, string ip, string name, Asset asset, string? from,
        IReadOnlyDictionary<string, string>? values = null)
    {
        var o = s.Options;
        var args = new List<string> { "install", name, "--tv", ip, "--file", asset.FileName };
        if (from is not null) args.AddRange(new[] { "--from", from });
        if (o.Json) args.Add("--json");
        if (o.Quiet) args.Add("--quiet");
        if (o.Plain) args.Add("--plain");
        if (o.DataDir is not null) args.AddRange(new[] { "--data-dir", o.DataDir });
        if (o.LocalIp is not null) args.AddRange(new[] { "--local-ip", o.LocalIp });
        if (o.Yes) args.Add("--yes");
        if (o.Partner) args.Add("--partner");
        if (o.SamsungCert) args.Add("--samsung-cert");
        if (o.TizenCert) { args.Add("--tizen-cert"); if (o.TizenLevel is not null) args.Add(o.TizenLevel); }
        if (o.AllowRemove) args.Add("--allow-remove");
        if (o.AllowRoot) args.Add("--allow-root");
        if (o.SkipDevModeCheck) args.Add("--skip-devmode-check");
        if (o.RemoveFirst) args.Add("--remove-first");
        if (o.Keep) args.Add("--keep");
        if (o.Adult) args.Add("--adult");

        foreach (var (key, value) in SettingValues(s, asset, values))
            args.AddRange(new[] { "--set", $"{key}={value}" });
        return args;
    }

    /// <summary>The value each field of a package that asks for some would get, in spec order; a field without one is left out.</summary>
    internal static List<(string Key, string Value)> SettingValues(CliServices s, Asset asset, IReadOnlyDictionary<string, string>? values = null)
    {
        var found = new List<(string, string)>();
        if (asset.UserSettings is not { Fields.Count: > 0 } spec)
            return found;
        var saved = UserSettingsStore.Get(s.Desktop.AppUserSettingsJson, asset.FileName)?.Values;
        foreach (var field in spec.Fields)
        {
            var value = s.Options.Settings.TryGetValue(field.Key, out var given) ? given
                : values is not null && values.TryGetValue(field.Key, out var carried) ? carried
                : saved is not null && saved.TryGetValue(field.Key, out var kept) ? kept : null;
            if (value is not null)
                found.Add((field.Key, value));
        }
        return found;
    }
}
