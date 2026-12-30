using Apps2Samsung.Catalog;
using Apps2Samsung.Install;
using Apps2Samsung.Models;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// `update <app> --tv <ip> --move-to-own-id` (#1276, Core <see cref="OwnIdMove"/>): an app that sits on
/// the TV under the package id made for another catalog file is installed again under its own id,
/// and the old copy is removed once the TV lists the new one. The app's data on the TV goes with
/// the old copy, so without --yes this only says what it would do.
/// </summary>
public static class OwnIdMoveCommand
{
    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv;
        var names = s.Options.Arguments.ToList();
        if (string.IsNullOrWhiteSpace(ip) || names.Count != 1)
            return s.Out.Fail("usage: apps2samsung-cli update <app> --tv <ip> --move-to-own-id [--yes]", Output.Usage);
        var name = names[0];

        s.Out.Progress($"Reading the apps on {ip}…");
        var apps = TizenInstalledApps.ParseOrThrow(await s.Sdb.AppsAsync(ip));
        s.Out.Progress("Comparing with the catalog…");
        var catalog = await s.Catalog.LoadAsync(false, ct);
        string? variants = null;
        try { variants = s.Desktop.InstalledVariantsJson; } catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }

        InstalledApp? app = null;
        OwnIdMove.Plan? plan = null;
        var known = false;
        foreach (var candidate in apps)
        {
            var match = InstalledAppUpdates.Find(candidate, catalog.Entries, s.Config.PackageIdRenamesJson, variants, ip, betaVersions: s.Options.Beta);
            if (!string.Equals(name, candidate.DisplayName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, candidate.TizenId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, match?.Release.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            known = true;
            if (OwnIdMove.For(candidate, match, apps) is { } found)
            {
                app = candidate;
                plan = found;
                break;
            }
        }
        if (!known)
            return s.Out.Fail($"Not on {ip}: {name}. Nothing was moved. `apps2samsung-cli installed --tv {ip}` prints what is there.");
        if (app is null || plan is null)
            return s.Out.Result(new { ok = true, tv = ip, app = name, moved = false },
                new[] { $"{name} on {ip} is under its own package id, or that id is in use by another app there. Nothing was moved." });

        var oldPackage = OwnIdMove.PackageOf(plan.OldAppId);
        var ownPackage = OwnIdMove.PackageOf(plan.OwnAppId);
        if (!s.Options.Yes)
            return s.Out.Result(new { ok = false, tv = ip, app = plan.Release.Name, moved = false, from = plan.OldAppId, to = plan.OwnAppId },
                new[]
                {
                    $"{plan.Release.Name} is on {ip} under the package id of another build ({oldPackage}). It works there, and its updates land on that copy.",
                    $"Moving installs it again under its own package id ({ownPackage}) and then removes the old copy. The TV keeps an app's data with its package id, so it starts empty: you sign in and set it up again on the TV.",
                    "Nothing was moved: add --yes to move it.",
                }, Output.Stopped);

        // Back to its own id is `install --own-id`, which forgets the remembered rename; a failed
        // install puts that back, so the copy on the TV is still known for what it is.
        var renamesBefore = s.Config.PackageIdRenamesJson;
        var args = UpdateCommand.InstallLine(s, ip, plan.Release.Name, plan.Asset, SourcesCommand.FromValue(plan.Release.Source));
        args.Add("--own-id");
        if (s.Options.Beta) args.Add("--beta");
        int exit;
        if (s.Out.AsJson)
        {
            // The install answers with its own JSON document; this command ends with one of its own.
            using (Output.CaptureStdOut(new StringWriter()))
                exit = await Dispatch.RunLineAsync(args, ct, s.Sdb);
        }
        else
        {
            exit = await Dispatch.RunLineAsync(args, ct, s.Sdb);
        }

        IReadOnlyList<InstalledApp>? now = null;
        try { now = TizenInstalledApps.ParseOrThrow(await s.Sdb.AppsAsync(ip)); }
        catch (Exception ex) { s.Out.Warn($"The TV's app list could not be read after the install: {ex.Message}"); }

        if (exit != Output.Ok || !OwnIdMove.Landed(plan, now))
        {
            s.Config.PackageIdRenamesJson = renamesBefore;
            return s.Out.Fail(now is null && exit == Output.Ok
                ? string.Format(s.Strings.GetString("statusOwnIdMoveUnchecked"), plan.Release.Name)
                : string.Format(s.Strings.GetString("statusOwnIdMoveNotInstalled"), plan.Release.Name),
                details: new { tv = ip, app = plan.Release.Name, moved = false, from = plan.OldAppId, to = plan.OwnAppId });
        }

        s.Out.Progress($"Removing the old copy {plan.OldAppId} from {ip}…");
        var verdict = await AppUninstall.RunAsync(s.Sdb, ip, plan.OldAppId);
        var kept = verdict.Outcome == UninstallOutcome.Kept;
        return s.Out.Result(
            new { ok = !kept, tv = ip, app = plan.Release.Name, moved = true, from = plan.OldAppId, to = plan.OwnAppId, oldCopyRemoved = !kept },
            new[]
            {
                kept
                    ? string.Format(s.Strings.GetString("statusOwnIdMoveOldKept"), plan.Release.Name, plan.OldAppId)
                    : string.Format(s.Strings.GetString("statusOwnIdMoved"), plan.Release.Name),
            },
            kept ? Output.Failed : Output.Ok);
    }
}
