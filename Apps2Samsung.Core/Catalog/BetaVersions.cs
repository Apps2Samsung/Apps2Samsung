using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// Beta versions of catalog apps (#1191). The catalog stays what it is: every app lists its
    /// stable version. A file whose developer has a newer prerelease carries it as
    /// <see cref="Asset.Beta"/>, and the heads only offer that while "Show beta versions" is on.
    /// A beta keeps the stable file's name and ids, so it installs over the stable version, and
    /// installing the stable one again goes back.
    /// <para>Two places a beta comes from: the community bundle ships it as <c>&lt;file&gt;.beta</c> with
    /// a <c>beta</c> block in <c>catalog.json</c>; a provider with releases of its own has it as a
    /// GitHub prerelease.</para>
    /// </summary>
    public static class BetaVersions
    {
        public const string BetaSuffix = ".beta";

        /// <summary>Whether a release asset is a bundle beta file: <c>X.wgt.beta</c> or <c>X.tpk.beta</c>.</summary>
        public static bool IsBetaFile(string? fileName)
        {
            var n = fileName ?? string.Empty;
            return n.EndsWith(".wgt" + BetaSuffix, StringComparison.OrdinalIgnoreCase)
                || n.EndsWith(".tpk" + BetaSuffix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The beta of a bundle file, from the catalog's <c>beta</c> block and the release's beta
        /// files. Null unless the block names exactly <c>&lt;file&gt;.beta</c> and the release has it:
        /// a block that points anywhere else is ignored.
        /// </summary>
        public static Asset? FromBundle(Asset stable, CommunityCatalogBeta? block, IReadOnlyList<Asset>? betaAssets)
        {
            if (block is null || betaAssets is null || string.IsNullOrWhiteSpace(stable.FileName))
                return null;
            if (!string.Equals(block.File, stable.FileName + BetaSuffix, StringComparison.OrdinalIgnoreCase))
                return null;
            var file = betaAssets.FirstOrDefault(a => string.Equals(a.FileName, block.File, StringComparison.OrdinalIgnoreCase));
            if (file is null || string.IsNullOrWhiteSpace(file.DownloadUrl))
                return null;
            var sha = Clean(block.Sha256);
            return new Asset
            {
                // The stable file's name: what is downloaded is saved, signed and installed as that file.
                FileName = stable.FileName,
                DownloadUrl = file.DownloadUrl,
                Size = file.Size,
                Digest = sha is null ? file.Digest : (sha.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? sha : "sha256:" + sha),
                PackageVersion = Clean(block.Version),
                AppId = Clean(block.AppId) ?? stable.AppId,
                PackageId = Clean(block.PackageId) ?? stable.PackageId,
                RequiredVersion = Clean(block.RequiredVersion) ?? stable.RequiredVersion,
            };
        }

        /// <summary>
        /// A provider's release list (newest first) without its prereleases, the newest prerelease
        /// that is newer than the newest stable release hung on that release's files as their beta.
        /// A provider that only ever publishes prereleases is left as it is: those are its versions.
        /// </summary>
        public static List<GitHubRelease> SplitPrereleases(List<GitHubRelease> releases)
        {
            var stable = releases.Where(r => !r.Prerelease).ToList();
            if (stable.Count == 0 || stable.Count == releases.Count)
                return releases;

            var newest = stable[0];
            var since = Published(newest);
            var beta = releases.FirstOrDefault(r => r.Prerelease && !r.Draft && Published(r) > since);
            if (beta is not null)
                Attach(newest, beta);
            return stable;
        }

        // A version inside a file name: 3.1.1, v2.10.0, 3.2.0-beta.1, and a build date such as 2026-11-29-0547.
        private static readonly System.Text.RegularExpressions.Regex VersionInName = new(
            @"v?\d+(?:\.\d+)+(?:[-.]?(?:alpha|beta|rc|pre|preview|dev|nightly)[-.]?\d*(?:\.\d+)*)?|\d{4}-\d{2}-\d{2}(?:-\d{4})?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// A file name without the version in it: <c>Moonfin_Tizen_Oblong_v3.1.1.wgt</c> and
        /// <c>Moonfin_Tizen_Oblong_v3.2.0-beta.1.wgt</c> give the same key. Apps that put the version
        /// in the file name never have a beta under the stable file's own name.
        /// </summary>
        public static string NameWithoutVersion(string? fileName) =>
            VersionInName.Replace(fileName ?? string.Empty, string.Empty).ToLowerInvariant();

        /// <summary>
        /// Hangs the packages of a beta release on the files of the stable release they belong to:
        /// the one with the same file name; else the one whose name is the same once the version is
        /// taken out of both, when that names exactly one file on each side; else the one with the
        /// same package id, again when it names one file on each side (builds of one app per Tizen
        /// version share an id, and then only the name says which is which). A beta package with no
        /// stable counterpart is left out; there is nothing it would install over.
        /// </summary>
        public static void Attach(GitHubRelease stable, GitHubRelease beta)
        {
            foreach (var asset in stable.Assets)
            {
                var id = Clean(asset.PackageId);
                var match = beta.Assets.FirstOrDefault(a => string.Equals(a.FileName, asset.FileName, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    var key = NameWithoutVersion(asset.FileName);
                    if (key != asset.FileName.ToLowerInvariant()
                        && stable.Assets.Count(a => NameWithoutVersion(a.FileName) == key) == 1)
                    {
                        var sameKey = beta.Assets.Where(a => NameWithoutVersion(a.FileName) == key).ToList();
                        if (sameKey.Count == 1)
                            match = sameKey[0];
                    }
                }
                if (match is null && id is not null
                    && stable.Assets.Count(a => string.Equals(Clean(a.PackageId), id, StringComparison.Ordinal)) == 1)
                {
                    var sameId = beta.Assets.Where(a => string.Equals(Clean(a.PackageId), id, StringComparison.Ordinal)).ToList();
                    if (sameId.Count == 1)
                        match = sameId[0];
                }
                if (match is null || string.IsNullOrWhiteSpace(match.DownloadUrl))
                    continue;
                // A package that is some other app's (its id differs from this file's) is not this file's beta.
                if (id is not null && Clean(match.PackageId) is { } other && !string.Equals(other, id, StringComparison.Ordinal))
                    continue;
                asset.Beta = new Asset
                {
                    // The stable file's name: what is downloaded is saved, signed and installed as that file.
                    FileName = asset.FileName,
                    DownloadUrl = match.DownloadUrl,
                    Size = match.Size,
                    Digest = match.Digest,
                    PackageVersion = match.PackageVersion,
                    AppId = match.AppId,
                    PackageId = match.PackageId,
                    RequiredVersion = match.RequiredVersion,
                    ReleaseTag = Clean(beta.TagName),
                };
            }
        }

        /// <summary>Whether any file of the app has a beta.</summary>
        public static bool HasBeta(GitHubRelease release) => release.Assets.Any(a => a.Beta is not null);

        /// <summary>What to call a file's beta: its package version, else the tag of its prerelease. Null without a beta.</summary>
        public static string? Label(Asset asset) =>
            asset.Beta is null ? null : Clean(asset.Beta.PackageVersion) ?? Clean(asset.Beta.ReleaseTag);

        /// <summary>The label of the app's beta for a list row: that of its default file, else of the first file that has one.</summary>
        public static string? Label(GitHubRelease release)
        {
            var asset = release.Assets.FirstOrDefault(a => a.IsDefault && a.Beta is not null)
                ?? release.Assets.FirstOrDefault(a => a.Beta is not null);
            return asset is null ? null : Label(asset);
        }

        /// <summary>
        /// The file to download: the beta when it is asked for and there is one, else the file itself.
        /// What the catalog knows about the stable file and its beta does not (the settings it asks
        /// for, its variant, where it moved to) is carried over.
        /// </summary>
        public static Asset Pick(Asset asset, bool beta)
        {
            if (!beta || asset.Beta is not { } b)
                return asset;
            return new Asset
            {
                FileName = asset.FileName,
                DownloadUrl = b.DownloadUrl,
                Size = b.Size,
                Digest = b.Digest,
                PackageVersion = b.PackageVersion,
                AppId = b.AppId ?? asset.AppId,
                PackageId = b.PackageId ?? asset.PackageId,
                RequiredVersion = b.RequiredVersion ?? asset.RequiredVersion,
                ReleaseTag = b.ReleaseTag,
                IsBeta = true,
                Icon = asset.Icon,
                IconDigest = asset.IconDigest,
                Variant = asset.Variant,
                UserSettings = asset.UserSettings,
                IsClosedSource = asset.IsClosedSource,
                IsSelfUpdating = asset.IsSelfUpdating,
                IsPaid = asset.IsPaid,
                IsFreemium = asset.IsFreemium,
                Added = asset.Added,
                CatalogRepo = asset.CatalogRepo,
                Description = asset.Description,
                PreviewImage = asset.PreviewImage,
                SourceUrl = asset.SourceUrl,
                Author = asset.Author,
                MovedTo = asset.MovedTo,
            };
        }

        /// <summary>The file an update installs: the beta for a TV on the beta line, else the file itself.</summary>
        public static Asset UpdateAsset(CatalogMatch match) => Pick(match.Asset, match.OnBeta);

        /// <summary>
        /// Whether the version on the TV is from this file's beta line: the update check then
        /// compares with the beta instead of the stable version. True when the TV has the beta
        /// itself, or a version ahead of the stable one and behind the beta (an earlier beta).
        /// A TV on the stable version, or behind it, is never on the beta line, so it is never
        /// offered a beta as an update.
        /// </summary>
        public static bool OnBeta(Asset asset, string? installedVersion)
        {
            var beta = Clean(asset.Beta?.PackageVersion);
            var stable = Clean(asset.PackageVersion);
            var have = Clean(installedVersion);
            if (beta is null || have is null)
                return false;
            // The developer did not raise the version for the beta: the TV cannot say which it has.
            if (InstalledAppUpdates.Compare(stable, beta) == CatalogVersionState.UpToDate
                && InstalledAppUpdates.Compare(beta, stable) == CatalogVersionState.UpToDate)
                return false;
            var againstBeta = InstalledAppUpdates.Compare(have, beta);
            if (againstBeta == CatalogVersionState.UpToDate && InstalledAppUpdates.Compare(beta, have) == CatalogVersionState.UpToDate)
                return true;
            if (stable is null)
                return false;
            var aheadOfStable = InstalledAppUpdates.Compare(have, stable) == CatalogVersionState.UpToDate
                && InstalledAppUpdates.Compare(stable, have) == CatalogVersionState.UpdateAvailable;
            return aheadOfStable && againstBeta == CatalogVersionState.UpdateAvailable;
        }

        private static DateTimeOffset Published(GitHubRelease release) =>
            DateTimeOffset.TryParse(release.PublishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at
                : DateTimeOffset.MinValue;

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
