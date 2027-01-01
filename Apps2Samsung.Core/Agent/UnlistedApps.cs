using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using Apps2Samsung.Remote;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Agent
{
    /// <summary>What became of an app the TV was asked to remove, going by the platform's own list.</summary>
    public enum UnlistedRemovalOutcome
    {
        /// <summary>The platform no longer reports the app.</summary>
        Removed,
        /// <summary>The platform still reports it after every id was asked.</summary>
        Kept,
        /// <summary>The platform's list could not be read afterwards, so the TV's answer is all there is.</summary>
        Unverified,
    }

    /// <param name="Reply">The TV's answer to the last request, null when it gave none.</param>
    /// <param name="Asked">The ids the TV was asked to remove, in order.</param>
    /// <param name="PackageManagerReply">
    /// The answer to the package manager's own uninstall (<c>0 appuninstall</c>), null when that was
    /// not asked. <see cref="Reply"/> stays the app service's answer, which is what the reason is read from.
    /// </param>
    public sealed record UnlistedRemoval(
        UnlistedRemovalOutcome Outcome, string? Reply, IReadOnlyList<string> Asked, string? PackageManagerReply = null)
    {
        /// <summary>True when the package manager itself was asked after the app service had no record.</summary>
        public bool AskedPackageManager { get; init; }

        /// <summary>The answer to the request sent last: the package manager's when it was asked.</summary>
        public string? LastReply => AskedPackageManager ? PackageManagerReply : Reply;

        /// <summary>Why the TV kept the app, read off the code in its answer.</summary>
        public UnlistedKeptReason Why => Outcome != UnlistedRemovalOutcome.Kept ? UnlistedKeptReason.Unknown
            : Sdb.TizenInstallCodes.Parse(Reply) switch
            {
                { Verb: "uninstall", Service: Sdb.TizenInstallCodes.NotInstalled } => UnlistedKeptReason.NoRecord,
                { Verb: "uninstall", Service: Sdb.TizenInstallCodes.NotRemovable } => UnlistedKeptReason.NotRemovable,
                _ => UnlistedKeptReason.Unknown,
            };
    }

    /// <summary>Why an unlisted app is still there after the TV was asked to remove it.</summary>
    public enum UnlistedKeptReason
    {
        /// <summary>The answer names no code that is known.</summary>
        Unknown,
        /// <summary>
        /// <c>uninstall failed[132]</c>: the TV's app service has no record of the app at all, so its
        /// uninstall has nothing to act on; only the package manager has the app. A TV's firmware
        /// shows no call that hands such an app to the app service: the one way in is an install
        /// through it, which writes the record.
        /// </summary>
        NoRecord,
        /// <summary><c>uninstall failed[131]</c>: the TV does not allow the app to be removed.</summary>
        NotRemovable,
    }

    /// <summary>
    /// Apps the platform reports installed that the TV's own app list leaves out. The two lists come
    /// from different places: the app list (<c>vd_applist</c>, what Smart Hub and the Installed page
    /// show) is kept by the TV's app service, the platform's list (<c>getAppsInfo()</c>, read by the
    /// debug agent) by the package manager. An app in the second and not in the first can be opened
    /// by id and takes room, and no screen of the TV offers to remove it.
    /// </summary>
    /// <remarks>
    /// Seen on a 2018 set (Tizen 4.0) after native packages were installed and removed: they stayed
    /// launchable through the agent while the app list held four apps. How they got there is not
    /// known. The removal asks the TV the way every uninstall here does (<c>0 vd_appuninstall</c>)
    /// and then reads the platform's list again, since the app list cannot say anything about an app
    /// it never had.
    /// </remarks>
    public static class UnlistedApps
    {
        // Ids the TV's own software ships under. An app with one of these is never offered for removal.
        private static readonly string[] OwnPrefixes =
        {
            "org.tizen.", "com.samsung.", "com.sec.", "org.volt.", "com.samsungtv.", "samsung.",
        };

        // Packages of the TV's own software that carry no such prefix and live in the writable part
        // of the set, so nothing else here tells them from a sideloaded app. Read from the platform's
        // list of a 2018 set (UA43NU7100, Tizen 4.0, 2027-01-01), where all of them came up as
        // "not in the TV's list". Since the removal goes on to the package manager when the app
        // service has no record, offering one of these could take a part of the TV away.
        private static readonly HashSet<string> OwnPackages = new(StringComparer.OrdinalIgnoreCase)
        {
            "adplatform", "aQjWjLsPaO", "NRi6kdBYJ0", "30IKH0OX8U", "WykOS4t4F0", "content-grab-service",
            "ContentServiceManager", "ise-engine-default-tv", "JGHCDI7ctc", "ewbs-daemon", "hdmicec-service",
            "lib-ariafw-tv", "rcr-device", "comss", "ise-default-tv", "ug-ttxUG-efl", "ZODRT12q2l",
        };

        /// <summary>
        /// True for an app that belongs to the TV, or that cannot be told from one: an id in the
        /// platform's or Samsung's namespace, one of the known built-in ids or packages, files on the
        /// read-only part of the set, an app the platform marks as not shown, or one without an icon.
        /// </summary>
        /// <remarks>
        /// The last two are the shape of the TV's own services (on the 2018 set above: 17 of its 19
        /// own apps were hidden or had no icon; 15 hidden, 10 without an icon). A sideloaded app that a person would want gone has a
        /// screen and an icon; its hidden service goes with its package.
        /// </remarks>
        public static bool IsTvOwn(DebugAgentApp app)
        {
            ArgumentNullException.ThrowIfNull(app);
            if (HasOwnPrefix(app.Id) || HasOwnPrefix(app.PackageId))
                return true;
            if (OwnPackages.Contains(app.PackageId))
                return true;
            if (!app.Show || string.IsNullOrWhiteSpace(app.IconPath))
                return true;
            if (SamsungSystemApps.All.Any(s => string.Equals(s.AppId, app.Id, StringComparison.OrdinalIgnoreCase)))
                return true;
            return app.IconPath is { } icon && icon.StartsWith("/usr/", StringComparison.Ordinal);
        }

        /// <summary>
        /// The apps in <paramref name="platform"/> that <paramref name="listed"/> does not have and that
        /// are not the TV's own, in the order given.
        /// </summary>
        public static IReadOnlyList<DebugAgentApp> Find(IEnumerable<DebugAgentApp> platform, IEnumerable<InstalledApp> listed)
        {
            ArgumentNullException.ThrowIfNull(platform);
            ArgumentNullException.ThrowIfNull(listed);
            var known = listed.ToList();
            return platform.Where(app => !IsTvOwn(app) && !known.Any(l => Covers(l, app))).ToList();
        }

        /// <summary>
        /// Asks the TV to remove <paramref name="app"/>, by its app id and then by its package id, and
        /// reads the platform's list (<paramref name="platformApps"/>) after each for the outcome.
        /// </summary>
        /// <param name="settle">How long the package manager gets before each look; three looks per id.</param>
        public static async Task<UnlistedRemoval> RemoveAsync(
            ISdbEngine sdb,
            string tvIpAddress,
            DebugAgentApp app,
            Func<CancellationToken, Task<IReadOnlyList<DebugAgentApp>>> platformApps,
            CancellationToken ct = default,
            TimeSpan? settle = null)
        {
            ArgumentNullException.ThrowIfNull(sdb);
            ArgumentNullException.ThrowIfNull(app);
            ArgumentNullException.ThrowIfNull(platformApps);
            if (IsTvOwn(app))
                throw new InvalidOperationException($"{app.Id} belongs to the TV and is not removed from here.");

            var wait = settle ?? TimeSpan.FromSeconds(2);
            var asked = new List<string>();
            string? reply = null;

            // The app id is what every uninstall here sends and what these TVs are known to take; the
            // package id is what Samsung's own tools send, tried when the first left the app in place.
            foreach (var id in new[] { app.Id, app.PackageId }.Where(i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                asked.Add(id);
                var result = await sdb.UninstallAsync(tvIpAddress, id).ConfigureAwait(false);
                reply = ReplyOf(result);
                Trace.WriteLine($"[unlisted] {app.Id}: asked the TV to remove {id}; it answered: {reply ?? "(nothing)"}");

                for (var look = 0; look < 3; look++)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    IReadOnlyList<DebugAgentApp> now;
                    try
                    {
                        now = await platformApps(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Trace.WriteLine($"[unlisted] {app.Id}: the platform's list could not be read back: {ex.Message}");
                        return new UnlistedRemoval(UnlistedRemovalOutcome.Unverified, reply, asked);
                    }

                    if (!now.Any(a => string.Equals(a.Id, app.Id, StringComparison.Ordinal)))
                    {
                        Trace.WriteLine($"[unlisted] {app.Id}: gone from the platform's list after asking for {id}");
                        return new UnlistedRemoval(UnlistedRemovalOutcome.Removed, reply, asked);
                    }
                }
            }

            var kept = new UnlistedRemoval(UnlistedRemovalOutcome.Kept, reply, asked);
            Trace.WriteLine($"[unlisted] {app.Id}: still in the platform's list after asking for {string.Join(", ", asked)} (reading of the answer: {kept.Why})");

            // 132: the app service has no record, so its uninstall can never remove the app. The
            // package manager has it, and sdbd has a verb that asks the package manager directly.
            if (kept.Why != UnlistedKeptReason.NoRecord || !IsPlainId(app.PackageId))
                return kept;

            // Two ways to it, the second only when the first left the app there: sdbd's verb
            // (`0 appuninstall`, in the plugin of a 2018 and a 2020 image, not in a 2019 one) and
            // sdbd's own app command service (`appcmd:uninstall:`, in the sdbd of all three).
            var ways = new (string Name, Func<Task<ProcessResult>> Ask)[]
            {
                ($"{PackageManagerUninstall} {app.PackageId}", () => sdb.ShellAsync(tvIpAddress, $"{PackageManagerUninstall} {app.PackageId}")),
                ($"{AppCommandUninstall}{app.PackageId}", () => sdb.ServiceAsync(tvIpAddress, $"{AppCommandUninstall}{app.PackageId}")),
            };

            foreach (var way in ways)
            {
                ct.ThrowIfCancellationRequested();
                var direct = ReplyOf(await way.Ask().ConfigureAwait(false));
                Trace.WriteLine($"[unlisted] {app.Id}: asked the package manager itself ({way.Name}); it answered: {direct ?? "(nothing)"}");
                kept = kept with { PackageManagerReply = direct, AskedPackageManager = true };

                for (var look = 0; look < 3; look++)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    IReadOnlyList<DebugAgentApp> now;
                    try
                    {
                        now = await platformApps(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Trace.WriteLine($"[unlisted] {app.Id}: the platform's list could not be read back: {ex.Message}");
                        return kept with { Outcome = UnlistedRemovalOutcome.Unverified };
                    }

                    if (!now.Any(a => string.Equals(a.Id, app.Id, StringComparison.Ordinal)))
                    {
                        Trace.WriteLine($"[unlisted] {app.Id}: gone from the platform's list after the package manager was asked ({way.Name})");
                        return kept with { Outcome = UnlistedRemovalOutcome.Removed };
                    }
                }
            }

            Trace.WriteLine($"[unlisted] {app.Id}: still in the platform's list after the package manager was asked too");
            return kept;
        }

        /// <summary>
        /// sdbd's verb for the package manager's own uninstall, by package id. Read in the sdbd plugin
        /// of a 2018 set (3.4.1, <c>appuninstall</c> → <c>/usr/bin/pkgcmd -u -n %s</c>) and a 2020 one
        /// (3.8.0); the 2019 plugin read (3.7.1) does not have it. The TV's own policy gives the sdb
        /// shell the package manager's admin privilege (2018 image). Not seen working on a TV yet, so
        /// the platform's list decides, never the words of the answer.
        /// </summary>
        internal const string PackageManagerUninstall = "0 appuninstall";

        /// <summary>
        /// sdbd's own app command service for an uninstall, followed by the package id: it runs
        /// <c>pkgcmd -u -q -n</c>. Read in the sdbd (3.0.48) of a 2018, a 2019 and a 2020 image.
        /// </summary>
        public const string AppCommandUninstall = "appcmd:uninstall:";

        // The id ends up in a command line on the TV: letters, digits, dot, dash and underscore only,
        // and no dash in front, which the TV's tool would read as an option.
        private static bool IsPlainId(string? id) =>
            !string.IsNullOrEmpty(id) && char.IsAsciiLetterOrDigit(id[0]) &&
            id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

        /// <summary>
        /// What to tell the user when the TV kept the app ({0} = its name, {1} = the TV's answer).
        /// <paramref name="localize"/> is the head's string lookup.
        /// </summary>
        /// <summary>
        /// The catalog entry an app the TV's list leaves out came from, so a head can offer to install
        /// it again once it is removed: a fresh install is what puts an app back in the TV's own list.
        /// Null for an app the catalog does not know, and for one the catalog has taken out.
        /// </summary>
        public static Apps2Samsung.Catalog.CatalogMatch? CatalogEntry(
            DebugAgentApp app, IEnumerable<GitHubRelease>? catalog, IReadOnlyList<CommunityCatalogRemoved>? removed = null,
            string? packageIdRenamesJson = null, string? installedVariantsJson = null, string? tvIp = null, bool betaVersions = false)
        {
            if (app is null || string.IsNullOrWhiteSpace(app.Id) || catalog is null)
                return null;
            var entries = catalog as IReadOnlyCollection<GitHubRelease> ?? catalog.ToList();
            var installed = new InstalledApp(app.DisplayName, null, app.Id, app.Version ?? "", "", true);
            if (removed is { Count: > 0 } && Apps2Samsung.Catalog.RemovedApps.Find(installed, removed, entries, packageIdRenamesJson) is not null)
                return null;
            return Apps2Samsung.Catalog.InstalledAppUpdates.Find(installed, entries, packageIdRenamesJson, installedVariantsJson, tvIp, betaVersions: betaVersions);
        }

        /// <summary>
        /// True when installing the app again is the next step: it was removed, or the TV answered
        /// that its app service has no record of it (132). In the second case nothing was removed and
        /// an install is still the one thing that writes the record. Read in the 2018, 2019 and 2020
        /// firmware: the uninstall looks the app up with hidden records included, so "not installed"
        /// there means no record at all.
        /// </summary>
        public static bool ReinstallHelps(UnlistedRemoval result) =>
            result is not null && (result.Outcome == UnlistedRemovalOutcome.Removed
                || (result.Outcome == UnlistedRemovalOutcome.Kept && result.Why == UnlistedKeptReason.NoRecord));

        /// <summary>The question that offers the install: its title and body keys, by what the removal did.</summary>
        public static (string Title, string Body) ReinstallQuestionKeys(UnlistedRemoval result) =>
            result?.Outcome == UnlistedRemovalOutcome.Removed
                ? ("lblToolboxUnlistedReinstallTitle", "lblToolboxUnlistedReinstallBody")
                : ("lblToolboxUnlistedNoRecordReinstallTitle", "lblToolboxUnlistedNoRecordReinstallBody");

        public static string KeptMessage(string appName, UnlistedRemoval result, Func<string, string> localize)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(localize);
            var key = result.Why switch
            {
                UnlistedKeptReason.NoRecord => "lblToolboxUnlistedNoRecord",
                UnlistedKeptReason.NotRemovable => "lblToolboxUnlistedNotRemovable",
                _ => "lblToolboxUnlistedKept",
            };
            var text = string.Format(localize(key), appName, result.Reply ?? localize("lblToolboxUnlistedNoAnswer"));
            // The package manager was asked as well and the app is still there: say so, with its answer.
            return result.AskedPackageManager
                ? text + " " + string.Format(localize("lblToolboxUnlistedPackageManagerAsked"), result.PackageManagerReply ?? localize("lblToolboxUnlistedNoAnswer"))
                : text;
        }

        /// <summary>One line per unlisted app for the log: id, package, version, where its icon sits.</summary>
        public static void Log(string tvIpAddress, IReadOnlyList<DebugAgentApp> unlisted)
        {
            Trace.WriteLine($"[unlisted] {tvIpAddress}: {unlisted.Count} app(s) the platform reports that the TV's app list leaves out");
            foreach (var app in unlisted)
                Trace.WriteLine($"[unlisted]   {app.Id} (package {app.PackageId}, v{app.Version}, {(app.Show ? "shown" : "hidden")}) icon {app.IconPath ?? "(none)"}");
        }

        /// <summary>"14.2 MB, in /opt/usr/..." for a confirmation; empty when nothing is known.</summary>
        public static string Describe(DebugAgentAppDetails? details)
        {
            if (details is null)
                return string.Empty;
            var parts = new List<string>();
            if (details.TotalSize is > 0)
                parts.Add(InstalledApp.FormatSize(details.TotalSize.Value));
            if (!string.IsNullOrWhiteSpace(details.Place))
                parts.Add(details.Place!);
            return string.Join(", ", parts);
        }

        private static bool HasOwnPrefix(string id) =>
            OwnPrefixes.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        // The app list knows an app by its app id; a second app of the same package (a service) is
        // covered by the package being there.
        private static bool Covers(InstalledApp listed, DebugAgentApp app)
        {
            foreach (var id in new[] { listed.TizenId, listed.AppId })
            {
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                if (string.Equals(id, app.Id, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (app.PackageId.Length == 0)
                    continue;
                if (string.Equals(id, app.PackageId, StringComparison.OrdinalIgnoreCase) ||
                    id.StartsWith(app.PackageId + ".", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        // The TV's answer on one line, without the timing line every Samsung verb ends on.
        private static string? ReplyOf(ProcessResult result)
        {
            var text = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var reply = string.Join(", ", text.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith("spend time for ", StringComparison.OrdinalIgnoreCase)));
            return reply.Length == 0 ? null : reply;
        }
    }
}
