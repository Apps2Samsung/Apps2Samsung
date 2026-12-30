using Apps2Samsung.Catalog;
using Apps2Samsung.Models;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Cli.Commands;

public static class InstalledCommand
{
    /// <param name="CatalogVariant">Which of the app's files the comparison is with, when it has several: the
    /// one this machine installed on this TV (<paramref name="VariantRemembered"/>), else the catalog's pick.</param>
    /// <param name="Removed">Set when the app is one the catalog stopped distributing (#1033): the
    /// catalog's name for it, why, a note and since when. Such a row has no catalog comparison and no update.</param>
    /// <param name="OwnAppId">Set when the app sits under the package id of another catalog file and can
    /// be moved to its own (#1276, `update <app> --move-to-own-id`): the application id it would get.</param>
    public sealed record Row(string Title, string AppId, string? Version, string InstallDate, bool Removable,
        string? CatalogApp, string? CatalogFile, string? CatalogVersion, string? State,
        string? CatalogVariant = null, bool VariantRemembered = false, RemovedInfo? Removed = null, string? OwnAppId = null);

    /// <param name="Reason">The catalog's reason id (unlicensed-content, takedown, ...).</param>
    /// <param name="Text">What the reason means, in English.</param>
    public sealed record RemovedInfo(string Name, string Reason, string Text, string? Note, string? Since);

    /// <summary>The `install` line that brings the row's catalog app to the TV: with --file when the app has several files (#975).</summary>
    public static List<string> InstallArgs(Row r, string ip)
    {
        var args = new List<string> { "install", r.CatalogApp ?? string.Empty, "--tv", ip };
        if (r.CatalogVariant is not null)
            args.AddRange(new[] { "--file", r.CatalogVariant });
        return args;
    }

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv ?? s.Options.Arguments.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(ip))
            return s.Out.Fail("usage: apps2samsung-cli installed --tv <ip> [--prune]", Output.Usage);

        var rows = await ReadAsync(s, ip, ct);
        var pruned = s.Options.Prune ? await PruneAsync(s, ip, rows) : null;
        var text = new List<string>();
        if (rows.Count == 0)
            text.Add("The TV lists no apps.");
        foreach (var r in rows)
        {
            var version = r.Version is null ? "" : $" v{r.Version}";
            var variant = r.CatalogVariant is null ? "" : $" {r.CatalogVariant}";
            var cat = r.Removed is { } gone
                ? $"  removed from the catalogue{(gone.Since is null ? "" : $" on {gone.Since}")}: {gone.Text}{(gone.Note is null ? "" : $" {gone.Note}")}"
                : r.CatalogApp is null ? "" : $"  catalog: {r.CatalogApp}{variant}{(r.CatalogVersion is null ? "" : $" v{r.CatalogVersion}")} ({r.State})";
            text.Add($"{r.Title}{version}  [{r.AppId}]{cat}");
        }
        return s.Out.Result(new { ok = true, tv = ip, count = rows.Count, apps = rows, pruned }, text,
            rich: Views.InstalledApps(rows, ip, s.Out.Width, s.Out.Unicode));
    }

    /// <summary>One record `installed --prune` dropped: the app it was about and the file that was written down for it.</summary>
    public sealed record Pruned(string AppId, string? CatalogApp, string PackageFile);

    // installed --prune (#1280): `uninstall` clears its own record, but an app removed on the TV
    // itself, or by another tool, leaves its record in settings.json for good. Only this TV's
    // records go, and only against a list the TV really gave.
    private static async Task<List<Pruned>> PruneAsync(CliServices s, string ip, List<Row> rows)
    {
        var dropped = new List<Pruned>();
        if (rows.Count == 0)
        {
            s.Out.Warn("the TV listed no apps, so nothing was pruned.");
            return dropped;
        }

        // The DUID finds the records of this TV that were written under an earlier address.
        string? duid = null;
        try { duid = await TizenDuidReader.ReadAsync(s.Sdb, ip, progress: s.Out.Progress); }
        catch (Exception ex) { s.Out.Warn($"could not read the TV's DUID, pruning by its address only: {ex.Message}"); }

        try
        {
            var before = s.Desktop.InstalledVariantsJson;
            var after = Apps2Samsung.Packaging.InstalledVariantStore.Prune(before, s.Desktop.PackageIdRenamesJson, ip, duid,
                rows.Select(r => r.AppId), out var removed);
            if (removed.Count > 0)
                s.Desktop.InstalledVariantsJson = after;
            dropped.AddRange(removed.Select(r => new Pruned(r.AppId, r.CatalogApp, r.PackageFile)));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            s.Out.Warn($"the installed variants could not be pruned: {ex.Message}");
            return dropped;
        }

        s.Out.Notice(dropped.Count == 0
            ? $"Nothing to prune: every app written down for {ip} is still on it."
            : $"Pruned {dropped.Count} record(s) of apps no longer on {ip}: {string.Join(", ", dropped.Select(d => d.CatalogApp ?? d.AppId))}.");
        return dropped;
    }

    /// <summary>A removed catalog entry as a row shows it, the reason in English (#1033).</summary>
    public static RemovedInfo Removal(CliServices s, CommunityCatalogRemoved r) =>
        new(r.Name.Trim(), r.Reason?.Trim() ?? string.Empty, s.Strings.GetString(RemovedApps.ReasonKey(r.Reason)),
            string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(), string.IsNullOrWhiteSpace(r.Since) ? null : r.Since.Trim());

    /// <summary>The apps on the TV with the catalog comparison, for the listing and for the menu.</summary>
    public static async Task<List<Row>> ReadAsync(CliServices s, string ip, CancellationToken ct)
    {
        s.Out.Progress($"Reading the apps on {ip}…");
        var result = await s.Sdb.AppsAsync(ip);
        var apps = TizenInstalledApps.ParseOrThrow(result);

        // The catalog comparison is best-effort: the list is still useful without network.
        IReadOnlyList<GitHubRelease> catalog = Array.Empty<GitHubRelease>();
        IReadOnlyList<CommunityCatalogRemoved> removed = Array.Empty<CommunityCatalogRemoved>();
        try
        {
            s.Out.Progress("Comparing with the catalog…");
            var loaded = await s.Catalog.LoadAsync(false, ct);
            catalog = loaded.Entries;
            removed = loaded.RemovedApps;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            s.Out.Warn($"catalog not available, versions not compared: {ex.Message}");
        }

        string? variants = null;
        try { variants = s.Desktop.InstalledVariantsJson; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            s.Out.Warn($"the installed variants could not be read, comparing with each app's default file: {ex.Message}");
        }

        // The list is written down by itself, as the desktop and mobile apps do when they read a TV
        // (#1069), with a copy as a file when its apps changed (#1177). Not without a catalog: every
        // app would look like one the catalog does not have.
        if (catalog.Count > 0)
        {
            try
            {
                var fresh = TvProfiles.Save(apps, catalog, removed, s.Config.PackageIdRenamesJson, variants, ip, null, null,
                    includeSettings: false, DateTimeOffset.UtcNow, tvName: SavedTvs.Get(ip)?.Profile.TvName);
                SavedTvs.Remember(ip, fresh.Profile, DateTimeOffset.UtcNow);
                // The copy is written off this thread; a command that ends here would cut it short.
                TvBackups.WaitForPending(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                s.Out.Warn($"the app list of {ip} could not be saved: {ex.Message}");
            }
        }

        // An app the catalog removed (#1033) gets no catalog comparison: no update is coming for it.
        var gone = apps.Select(a => RemovedApps.Find(a, removed, catalog, s.Config.PackageIdRenamesJson)).ToList();
        var matches = apps.Select((a, i) => catalog.Count == 0 || gone[i] is not null ? null : InstalledAppUpdates.Find(a, catalog, s.Config.PackageIdRenamesJson, variants, ip, betaVersions: s.Options.Beta)).ToList();
        // An app under another catalog file's id (the original under a fork's): TV-Store on the TV has
        // only the id to go by, so it is told what this client has written down.
        await Apps2Samsung.TvStore.TvStoreTold.SendAsync(ip, apps.Select((a, i) => Apps2Samsung.TvStore.TvStoreTold.For(a, matches[i])).ToList());
        // And the user is told too (#1276): it works where it is, and there is a way to its own id.
        for (var i = 0; i < apps.Count; i++)
            if (Apps2Samsung.Install.OwnIdMove.For(apps[i], matches[i], apps) is { } move)
                s.Out.Warn($"{move.Release.Name} is on this TV under the package id of another build ({Apps2Samsung.Install.OwnIdMove.PackageOf(move.OldAppId)}). " +
                    $"Updates land on that copy. To put it under its own id (erases its data on the TV): apps2samsung-cli update \"{move.Release.Name}\" --tv {ip} --move-to-own-id");
        // Apps that moved to their author's repository (#1018): the command that adds it, with the key the official catalog names.
        foreach (var hint in Apps2Samsung.Catalog.Repositories.MovedApps.Hints(matches, UserSources.Parse(s.Desktop.UserSourcesJson)))
            s.Out.Warn($"{string.Join(", ", hint.AppNames)} moved to its author's repository at {hint.Domain}. Keep getting updates with: " +
                $"apps2samsung-cli sources add {hint.To.Url} --fingerprint {hint.To.Fingerprint}");

        return apps.Select((a, i) =>
        {
            // The variant this TV got last time (#975) decides which file an app with several is compared with.
            var match = matches[i];
            return new Row(a.DisplayName, a.TizenId, string.IsNullOrWhiteSpace(a.Version) ? null : a.Version, a.InstallDate, a.IsRemovable,
                match?.Release.Name, match?.Asset.FileName, match?.CatalogVersion,
                match is null ? null : match.State switch
                {
                    CatalogVersionState.UpToDate => "up-to-date",
                    CatalogVersionState.UpdateAvailable => "update-available",
                    CatalogVersionState.Different => "different",
                    _ => "unknown",
                },
                match is { Release.Assets.Count: > 1 } ? match.Asset.VariantLabel : null,
                match?.VariantRemembered ?? false,
                gone[i] is { } r ? Removal(s, r) : null,
                Apps2Samsung.Install.OwnIdMove.For(a, match, apps)?.OwnAppId);
        }).ToList();
    }
}
