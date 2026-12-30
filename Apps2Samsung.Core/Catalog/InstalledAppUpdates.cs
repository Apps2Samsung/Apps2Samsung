using System;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>How the catalog's copy of an installed app compares to the one on the TV.</summary>
    public enum CatalogVersionState
    {
        /// <summary>
        /// The catalog carries no version for this file (a bundle built before versions were recorded),
        /// or the version on the TV is not known (<see cref="CatalogMatch.InstalledVersionUnknown"/>).
        /// </summary>
        Unknown,
        /// <summary>Same version on the TV and in the catalog, or the TV is ahead of the catalog.</summary>
        UpToDate,
        /// <summary>The catalog's version is higher than the one on the TV.</summary>
        UpdateAvailable,
        /// <summary>The two differ but neither reads as a dotted version, so "newer" cannot be told.</summary>
        Different,
    }

    /// <summary>An installed app's entry in the catalog: the listed app, the exact file, and how their versions compare.</summary>
    /// <param name="VariantRemembered">The file is the variant this TV got last time (#975,
    /// <see cref="Apps2Samsung.Packaging.InstalledVariantStore"/>), not the app's default or a guess.</param>
    /// <param name="InstalledVersion">The version on the TV when it is not the one the TV reports: a
    /// Jellyfin build's jellyfin-web version, as this head wrote it down at install (#1113).</param>
    /// <param name="InstalledVersionUnknown">The catalog has such a version for the file but nothing
    /// says which one the TV got (installed by another device, or before it was recorded): the state
    /// is <see cref="CatalogVersionState.Unknown"/> and one more install settles it.</param>
    /// <param name="OnBeta">The TV runs the file's beta line (#1191), and "Show beta versions" is on:
    /// the comparison is with the beta, and an update installs the beta.</param>
    /// <param name="UnderAnotherFilesId">The app sits on the TV under the package id derived for another
    /// catalog file (the original under a fork's id), and this head's install record says which file
    /// it is. TV-Store reads the id alone, so it is told (<c>TvStoreTold</c>).</param>
    public sealed record CatalogMatch(GitHubRelease Release, Asset Asset, CatalogVersionState State, bool VariantRemembered = false,
        string? InstalledVersion = null, bool InstalledVersionUnknown = false, bool OnBeta = false, bool UnderAnotherFilesId = false)
    {
        public bool HasUpdate => State is CatalogVersionState.UpdateAvailable or CatalogVersionState.Different;
        /// <summary>The version the comparison is with: a Jellyfin build's jellyfin-web version, the beta's on the beta line, else the manifest's.</summary>
        public string? CatalogVersion => !string.IsNullOrWhiteSpace(Asset.WebVersion) ? Asset.WebVersion
            : OnBeta && Asset.Beta is { } beta ? beta.PackageVersion
            : Asset.PackageVersion;
        /// <summary>
        /// The matched file's variant label when its app folds several files (#1252), else null. A
        /// group can hold forks by different people under one name, so a line about the catalog's
        /// version says which of them it is about.
        /// </summary>
        public string? VariantName => Release.HasVariants && !string.IsNullOrWhiteSpace(Asset.Variant) ? Asset.Variant.Trim() : null;
    }

    /// <summary>
    /// Matches the apps a TV reports installed to the catalog, by the application id each file's
    /// manifest declares (recorded in the community catalog when the bundle is assembled, #820).
    /// The TV's app list reports the same manifest's version, so the comparison is between two
    /// readings of one field, never against a GitHub tag.
    /// </summary>
    public static class InstalledAppUpdates
    {
        /// <summary>
        /// The catalog entry <paramref name="app"/> came from, or null when no listed file declares its id.
        /// Several files can declare the same id: the forks of one app (seven Moonlight builds), or one
        /// app built per Tizen version. The TV cannot say which of them it has, so the comparison only
        /// claims what holds for every candidate: the installed version appearing among them means up
        /// to date; every candidate being newer means an update (the highest is named); anything else
        /// is left undecided rather than guessed, with the entry still matched for the Update button.
        /// </summary>
        /// <param name="packageIdRenamesJson">The heads' rename store (#839): an app installed under
        /// another id is matched by the id its package was built with, which is what the catalog records.</param>
        /// <param name="installedVariantsJson">The heads' installed-variant store (#975): which of the
        /// candidates this TV got last time. With a record, the comparison is against that one file,
        /// so an app with several variants at one version reads as up to date or as an update of the
        /// variant that is on the TV, never of the app's default file.</param>
        /// <param name="tvIp">The TV the apps were read from, the store's key; <paramref name="tvDuid"/> when known.</param>
        /// <param name="betaVersions">"Show beta versions" (#1191): a TV that runs a file's beta is then
        /// compared with the beta, so it is offered the next beta and never the older stable version.
        /// Off, or for a TV on the stable version, nothing changes.</param>
        public static CatalogMatch? Find(InstalledApp app, IEnumerable<GitHubRelease> catalog, string? packageIdRenamesJson = null,
            string? installedVariantsJson = null, string? tvIp = null, string? tvDuid = null, bool betaVersions = false)
        {
            var match = FindByManifest(app, catalog, packageIdRenamesJson, installedVariantsJson, tvIp, tvDuid);
            if (match is null)
                return null;
            if (string.IsNullOrWhiteSpace(match.Asset.WebVersion))
            {
                return betaVersions && BetaVersions.OnBeta(match.Asset, app.Version)
                    ? match with { State = Compare(app.Version, match.Asset.Beta!.PackageVersion), OnBeta = true }
                    : match;
            }

            // A Jellyfin build (#1113): the TV reports 0.1.0 whatever jellyfin-web is inside, so the
            // manifest comparison above always reads "same version". The web version decides, and
            // only this head's own record of the install says which one the TV has. Without it (or
            // with the record pointing at a file the catalog no longer lists) nothing is claimed.
            var catalogId = Apps2Samsung.Packaging.PackageIdRenameStore.OriginalAppIdOf(packageIdRenamesJson, app.TizenId) ?? app.TizenId;
            var installed = match.VariantRemembered
                ? Apps2Samsung.Packaging.InstalledVariantStore.Find(installedVariantsJson, tvIp, catalogId, tvDuid)?.WebVersion
                : null;
            return string.IsNullOrWhiteSpace(installed)
                ? match with { State = CatalogVersionState.Unknown, InstalledVersionUnknown = true }
                : match with { State = Compare(installed, match.Asset.WebVersion), InstalledVersion = installed };
        }

        private static CatalogMatch? FindByManifest(InstalledApp app, IEnumerable<GitHubRelease> catalog, string? packageIdRenamesJson,
            string? installedVariantsJson, string? tvIp, string? tvDuid)
        {
            if (app is null || string.IsNullOrWhiteSpace(app.TizenId))
                return null;

            var catalogId = Apps2Samsung.Packaging.PackageIdRenameStore.OriginalAppIdOf(packageIdRenamesJson, app.TizenId) ?? app.TizenId;

            var candidates = new List<(GitHubRelease Release, Asset Asset)>();
            foreach (var release in catalog)
            {
                foreach (var asset in release.Assets)
                {
                    if (!string.IsNullOrWhiteSpace(asset.AppId) &&
                        string.Equals(asset.AppId, catalogId, StringComparison.OrdinalIgnoreCase))
                        candidates.Add((release, asset));
                }
            }
            // Installed under an id derived from a catalog entry (#1028): that entry, whether this
            // client renamed it (the record above maps it back) or TV-Store did (no record here). The
            // forks that share the original id are then told apart: tacplayer's derived id is not the
            // Jellyfin client's.
            var derived = DerivedMatches(app.TizenId, catalog);
            var misplaced = derived.Count > 0 && RecordedAsAnotherFile(app, catalogId, derived, candidates, packageIdRenamesJson, installedVariantsJson, tvIp, tvDuid);
            if (derived.Count > 0 && !misplaced)
                candidates = derived;
            if (candidates.Count == 0)
                return null;

            // Updates come only from the source the app was installed from (#1018): never the newest
            // across sources. Without a record of it (installed before sources were recorded, or by
            // another tool) a signed repository never claims the app; the official catalog and the
            // user's unverified sources compare as they always did.
            var record = Apps2Samsung.Packaging.InstalledVariantStore.Find(installedVariantsJson, tvIp, catalogId, tvDuid);
            // An app the official catalog says moved to a repository (moved_to) follows it there once
            // the user added that repository: from the official catalog (or no record), its updates
            // come from the repository the catalog named, and from nowhere else.
            var movedTo = candidates
                .Where(c => c.Release.Source.Kind == CatalogSourceKind.Official && c.Asset.MovedTo is not null)
                .Select(c => c.Asset.MovedTo!.Url.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var moved = candidates
                .Where(c => c.Release.Source.Kind == CatalogSourceKind.Repository && c.Release.Source.Url is { } url && movedTo.Contains(url))
                .ToList();
            var fromOfficial = record?.Source is null or { Length: 0 } or "official";
            candidates = fromOfficial && moved.Count > 0
                ? moved
                : record?.Source is { Length: > 0 } source
                ? candidates.Where(c => string.Equals(c.Release.Source.Key, source, StringComparison.Ordinal)).ToList()
                : candidates.Where(c => c.Release.Source.Kind != CatalogSourceKind.Repository).ToList();
            if (candidates.Count == 0)
                return null;

            // With "Show all versions" on, an app lists several releases and every one of them
            // declares the same id. Only its newest release says anything about updates; the
            // older ones would read as "a candidate that is not newer" and block the verdict.
            // An app is its name and its repository: two catalog apps can carry one name (TizenTube
            // itself and the community group "TizenTube" of its forks, #1252), and the older of the
            // two is not an old release of the other.
            var newestPerApp = candidates
                .GroupBy(c => AppKey(c.Release), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Max(c => PublishedAt(c.Release)), StringComparer.OrdinalIgnoreCase);
            candidates = candidates
                .Where(c => PublishedAt(c.Release) == newestPerApp[AppKey(c.Release)])
                .ToList();

            // The variant this TV got last time (#975): that file is the one to compare with and to
            // update to. Only among the candidates, so a variant the catalog dropped falls through.
            if (record is { } remembered)
            {
                // Two catalog apps can carry one name and one file name: TizenTube itself and the
                // group "TizenTube" of its forks both ship a TizenTubeCobalt.wgt. The record tells them
                // apart by its label: a file of an app with variants was written down with one, a
                // file of an app without them was not. Only when no candidate agrees on that (a
                // catalog that gained or lost its labels since) does the first one by name count.
                var labelled = !string.IsNullOrWhiteSpace(remembered.Variant);
                var same = candidates
                    .Where(c => string.IsNullOrWhiteSpace(remembered.CatalogApp) ||
                                string.Equals(c.Release.Name, remembered.CatalogApp, StringComparison.OrdinalIgnoreCase))
                    .Where(c => Apps2Samsung.Packaging.InstalledVariantStore.IsSameVariant(remembered, c.Asset.FileName, c.Asset.Variant))
                    .OrderByDescending(c => c.Release.HasVariants == labelled)
                    .FirstOrDefault();
                if (same.Asset is not null)
                    return new CatalogMatch(same.Release, same.Asset, Compare(app.Version, same.Asset.PackageVersion), VariantRemembered: true, UnderAnotherFilesId: misplaced);
            }

            candidates = OfOneApp(app.Version, candidates);

            if (candidates.Count == 1)
                return new CatalogMatch(candidates[0].Release, candidates[0].Asset, Compare(app.Version, candidates[0].Asset.PackageVersion));

            var states = candidates.Select(c => (c, State: Compare(app.Version, c.Asset.PackageVersion))).ToList();
            var installed = states.FirstOrDefault(x => x.State == CatalogVersionState.UpToDate &&
                string.Equals(Normalize(app.Version), Normalize(x.c.Asset.PackageVersion), StringComparison.OrdinalIgnoreCase));
            if (installed.c.Asset is not null)
                return new CatalogMatch(installed.c.Release, installed.c.Asset, CatalogVersionState.UpToDate);

            if (states.All(x => x.State == CatalogVersionState.UpdateAvailable))
            {
                var newest = states
                    .OrderByDescending(x => TryParse(Normalize(x.c.Asset.PackageVersion), out var v) ? v : new Version(0, 0))
                    .First();
                return new CatalogMatch(newest.c.Release, newest.c.Asset, CatalogVersionState.UpdateAvailable);
            }

            return new CatalogMatch(candidates[0].Release, candidates[0].Asset, CatalogVersionState.Unknown);
        }

        /// <summary>
        /// With nothing written down, several catalog apps can still claim one installed id: TizenTube
        /// itself and the community group of its forks. Which of them the TV has is read the way
        /// TV-Store reads it, so both name the same app (#1276):
        /// the apps with a file at the very version on the TV; else the apps that are not behind the
        /// TV (a copy newer than everything an app offers is not that app's); else all of them. Among
        /// those, an app listed under its own provider goes before one from the community catalog: a
        /// TV behind both TizenTube and its forks has the original until something says otherwise,
        /// and is offered the original's update, not the fork's higher version.
        /// Apps of one kind stay together, compared as they always were.
        /// </summary>
        private static List<(GitHubRelease Release, Asset Asset)> OfOneApp(string? installedVersion, List<(GitHubRelease Release, Asset Asset)> candidates)
        {
            var apps = candidates.GroupBy(c => AppKey(c.Release), StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
            if (apps.Count < 2)
                return candidates;

            var have = Normalize(installedVersion);
            var exact = apps.Where(a => a.Any(c => have.Length > 0 &&
                string.Equals(have, Normalize(c.Asset.PackageVersion), StringComparison.OrdinalIgnoreCase))).ToList();
            var notBehind = apps.Where(a => a.Any(c =>
                TryParse(have, out var tv) && TryParse(Normalize(c.Asset.PackageVersion), out var offered) && offered >= tv)).ToList();
            var pool = exact.Count > 0 ? exact : notBehind.Count > 0 ? notBehind : apps;

            var ownProvider = pool.Where(a => a.All(c => string.IsNullOrWhiteSpace(c.Asset.CatalogRepo))).ToList();
            return (ownProvider.Count > 0 ? ownProvider : pool).SelectMany(a => a).ToList();
        }

        /// <summary>
        /// An app that sits under the id derived for one catalog file but is another file of the same
        /// package id (a tester's TV, 2026-12: the original TizenTube under the id of a fork's file).
        /// Before a rename record kept its catalog file, every install of a package id on a TV went
        /// under the remembered id, whatever file it was. So with such a record, the install written
        /// down after the rename says what is under that id. When that names a file of the candidates
        /// by application id and none of the derived ones, the derived id says the wrong thing.
        /// Not once the record was left out for another file (<c>DeclinedAtUtc</c>): an install after
        /// that went under another id, and the one written down is no longer about this copy.
        /// </summary>
        private static bool RecordedAsAnotherFile(InstalledApp app, string catalogId,
            List<(GitHubRelease Release, Asset Asset)> derived, List<(GitHubRelease Release, Asset Asset)> byId,
            string? packageIdRenamesJson, string? installedVariantsJson, string? tvIp, string? tvDuid)
        {
            var rename = Apps2Samsung.Packaging.PackageIdRenameStore.RecordOf(packageIdRenamesJson, app.TizenId);
            if (rename is null || !string.IsNullOrWhiteSpace(rename.CatalogKey))
                return false;
            var installed = Apps2Samsung.Packaging.InstalledVariantStore.Find(installedVariantsJson, tvIp, catalogId, tvDuid);
            if (installed is null || string.IsNullOrWhiteSpace(installed.PackageFile) || installed.InstalledAtUtc <= rename.RenamedAtUtc)
                return false;
            if (rename.DeclinedAtUtc is { } declined && installed.InstalledAtUtc >= declined)
                return false;

            bool IsIt((GitHubRelease Release, Asset Asset) c) =>
                (string.IsNullOrWhiteSpace(installed.CatalogApp) || string.Equals(c.Release.Name, installed.CatalogApp, StringComparison.OrdinalIgnoreCase)) &&
                Apps2Samsung.Packaging.InstalledVariantStore.IsSameVariant(installed, c.Asset.FileName, c.Asset.Variant);
            // A copy newer than everything the written-down app offers is not that app's: another
            // build went over it since (the fork, installed from TV-Store or another device).
            bool CanBe((GitHubRelease Release, Asset Asset) c) =>
                !(TryParse(Normalize(app.Version), out var tv) && TryParse(Normalize(c.Asset.PackageVersion), out var offered) && tv > offered);
            // By name and file alone the record names the fork's file of that name too; a record without
            // a variant label is of an app without variants (as the match below reads it).
            var named = byId.Where(IsIt).ToList();
            var labelled = !string.IsNullOrWhiteSpace(installed.Variant);
            var agreeing = named.Where(c => c.Release.HasVariants == labelled).ToList();
            if (agreeing.Count > 0)
                named = agreeing;
            return !derived.Any(IsIt) && named.Any(CanBe);
        }

        /// <summary>
        /// When this head last installed exactly this catalog file on this TV, as it wrote down, or
        /// null when it has no such record. For <c>PackageIdPolicy.RecordedInstallUtc</c>: with it an
        /// install knows that the copy the TV has under another file's package id is this file, and
        /// lands on that copy (<see cref="CatalogMatch.UnderAnotherFilesId"/> is the same reading for
        /// the TV's app list).
        /// </summary>
        /// <remarks>
        /// The record is this TV's own, never the one other TVs agree on. It is told apart from a
        /// fork's file of the same name the way the match above does: by the app's name, the source,
        /// the variant, and by whether the record has a variant label where the app has variants.
        /// </remarks>
        public static DateTimeOffset? RecordedInstallOf(GitHubRelease? release, Asset? asset, string? installedVariantsJson, string? tvIp, string? tvDuid = null)
        {
            if (release is null || asset is null || string.IsNullOrWhiteSpace(asset.AppId) || string.IsNullOrWhiteSpace(asset.FileName))
                return null;
            var record = Apps2Samsung.Packaging.InstalledVariantStore.Read(installedVariantsJson).LastOrDefault(r =>
                string.Equals(r.AppId, asset.AppId, StringComparison.OrdinalIgnoreCase) &&
                ((!string.IsNullOrWhiteSpace(tvDuid) && string.Equals(r.TvDuid, tvDuid, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(tvIp) && string.Equals(r.TvIp, tvIp, StringComparison.OrdinalIgnoreCase))));
            if (record is null)
                return null;
            if (!string.IsNullOrWhiteSpace(record.CatalogApp) && !string.Equals(record.CatalogApp, release.Name, StringComparison.OrdinalIgnoreCase))
                return null;
            if (!string.IsNullOrWhiteSpace(record.Source) && !string.Equals(record.Source, release.Source.Key, StringComparison.Ordinal))
                return null;
            if (!Apps2Samsung.Packaging.InstalledVariantStore.IsSameVariant(record, asset.FileName, asset.Variant))
                return null;
            return release.HasVariants == !string.IsNullOrWhiteSpace(record.Variant) ? record.InstalledAtUtc : null;
        }

        /// <summary>Whether <paramref name="left"/> is a higher version than <paramref name="right"/>; false when either does not read as one.</summary>
        internal static bool IsHigher(string? left, string? right) =>
            TryParse(Normalize(left), out var a) && TryParse(Normalize(right), out var b) && a > b;

        // What makes two catalog entries releases of one app: the same name from the same repository.
        private static string AppKey(GitHubRelease release) => (release.Name ?? string.Empty) + "\n" + (release.SourceUrl ?? string.Empty);

        // The catalog files whose derived package id (PackageIdCollisions.DerivedId of their catalog
        // key) is the installed app's package, with the same application part ("Pkg.App"'s ".App").
        private static List<(GitHubRelease Release, Asset Asset)> DerivedMatches(string tizenId, IEnumerable<GitHubRelease> catalog)
        {
            var found = new List<(GitHubRelease, Asset)>();
            var dot = tizenId.IndexOf('.');
            if (dot != Apps2Samsung.Install.PackageIdCollisions.IdLength)
                return found;
            var package = tizenId[..dot];
            var appPart = tizenId[dot..];
            foreach (var release in catalog)
            {
                foreach (var asset in release.Assets)
                {
                    if (string.IsNullOrWhiteSpace(asset.AppId) || !asset.AppId.EndsWith(appPart, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var key = Apps2Samsung.Install.PackageIdCollisions.CatalogKey(release, asset);
                    if (key is not null && string.Equals(Apps2Samsung.Install.PackageIdCollisions.DerivedId(key), package, StringComparison.Ordinal))
                        found.Add((release, asset));
                }
            }
            return found;
        }

        /// <summary>
        /// Compares two manifest versions. Dotted numbers compare numerically ("2.1.0" is newer than
        /// "2.0.5", and "2.1" equals "2.1.0"); anything else only compares as equal or not.
        /// </summary>
        public static CatalogVersionState Compare(string? installed, string? catalog)
        {
            var have = Normalize(installed);
            var want = Normalize(catalog);
            if (want.Length == 0)
                return CatalogVersionState.Unknown;
            if (string.Equals(have, want, StringComparison.OrdinalIgnoreCase))
                return CatalogVersionState.UpToDate;

            if (TryParse(have, out var haveVersion) && TryParse(want, out var wantVersion))
                return wantVersion > haveVersion ? CatalogVersionState.UpdateAvailable : CatalogVersionState.UpToDate;

            return CatalogVersionState.Different;
        }

        private static DateTimeOffset PublishedAt(GitHubRelease release) =>
            DateTimeOffset.TryParse(release.PublishedAt, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
                ? at
                : DateTimeOffset.MinValue;

        private static string Normalize(string? s)
        {
            var t = (s ?? string.Empty).Trim();
            return t.Length > 1 && (t[0] == 'v' || t[0] == 'V') && char.IsDigit(t[1]) ? t.Substring(1) : t;
        }

        // Digits and dots only, one to four parts, padded to four so "2.1" and "2.1.0" compare
        // equal (System.Version treats a missing part as -1, not 0). Anything else ("2.1.0-beta",
        // "2026-10-23") is refused rather than guessed at.
        private static bool TryParse(string s, out Version version)
        {
            version = new Version(0, 0);
            if (s.Length == 0 || !s.All(c => char.IsDigit(c) || c == '.'))
                return false;
            var parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (parts.Count == 0 || parts.Count > 4)
                return false;
            while (parts.Count < 4)
                parts.Add("0");
            return Version.TryParse(string.Join(".", parts), out version!);
        }
    }
}
