using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// The community bundle as its <c>catalog.json</c> defines it, not as its GitHub release happens
    /// to hold it (tizen-community-packages#362, docs/catalog.md "Where the files are").
    /// A bundle used to carry every package as an asset of its own release. In delta mode the
    /// release only carries the files that changed since the previous bundle; the catalog names,
    /// per file, the release asset that holds it (<c>download_url</c>, <c>size</c>, <c>sha256</c>),
    /// which for an unchanged file is an asset of an older release.
    /// </summary>
    public static class CommunityBundle
    {
        private const string ReleaseDownload = "/releases/download/";

        /// <summary>
        /// Puts every file the catalog locates on the release's asset list, as if the release held
        /// it: its name, the catalog's download URL, size and hash. A file the release holds itself
        /// keeps its own asset unless the catalog points somewhere else, and then the catalog wins:
        /// it is what the bundle's hashes and versions were written for. Beta files go to
        /// <see cref="GitHubRelease.BetaAssets"/> the same way. Package assets of the release that
        /// the catalog does not name stay listed, as before.
        /// Only URLs under the releases of the repository the catalog itself came from are taken; a
        /// catalog without locations (an older bundle) changes nothing. Returns how many files were
        /// added or pointed elsewhere.
        /// </summary>
        public static int Complete(GitHubRelease release, CommunityCatalog? catalog)
        {
            if (release is null || catalog?.Apps is null)
                return 0;

            // https://github.com/<owner>/<repo>/releases/download/ : where the catalog was downloaded from.
            var at = (release.CatalogUrl ?? string.Empty).IndexOf(ReleaseDownload, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return 0;
            var prefix = release.CatalogUrl![..(at + ReleaseDownload.Length)];
            if (!prefix.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return 0;

            release.Assets ??= new List<Asset>();
            var changed = 0;

            foreach (var entry in catalog.Apps)
            {
                if (entry is null || !IsPackage(entry.File))
                    continue;
                if (Located(entry.File, entry.DownloadUrl, entry.Size, entry.Sha256, prefix) is { } file)
                    changed += Put(release.Assets, file);

                var beta = entry.Beta;
                if (beta is null || !string.Equals(beta.File, entry.File + BetaVersions.BetaSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Located(beta.File, beta.DownloadUrl, beta.Size, beta.Sha256, prefix) is { } betaFile)
                {
                    release.BetaAssets ??= new List<Asset>();
                    changed += Put(release.BetaAssets, betaFile);
                }
            }

            return changed;
        }

        /// <summary>
        /// A listing of bundle releases with the one published last first. GitHub's own order is
        /// not that: when the bundle number went from three digits to four, its listing had
        /// <c>community-999</c> before <c>community-1001</c>, and every reader of "the first
        /// release" kept serving the older bundle. A listing in which no published release
        /// carries a <c>catalog.json</c> is not the bundle's and comes back as it is. Releases
        /// without a readable date (drafts) go last, in the order they had.
        /// </summary>
        public static List<GitHubRelease> NewestFirst(List<GitHubRelease> releases)
        {
            if (releases is null || !releases.Any(r => !r.Draft && !string.IsNullOrWhiteSpace(r.CatalogUrl)))
                return releases ?? new List<GitHubRelease>();
            return releases.OrderByDescending(Published).ToList(); // a stable sort: ties keep GitHub's order
        }

        private static DateTimeOffset Published(GitHubRelease release) =>
            DateTimeOffset.TryParse(release.PublishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at
                : DateTimeOffset.MinValue;

        private static bool IsPackage(string? fileName) =>
            !string.IsNullOrWhiteSpace(fileName) &&
            (fileName.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) ||
             fileName.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase));

        // The catalog's location of one file as an asset; null unless it is complete and in the bundle's own repository.
        private static Asset? Located(string name, string? url, long? size, string? sha256, string prefix)
        {
            url = url?.Trim();
            sha256 = sha256?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(url) || size is not > 0 || string.IsNullOrEmpty(sha256))
                return null;
            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                return null;
            if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || url.Contains(".."))
                return null;
            return new Asset { FileName = name, DownloadUrl = url, Size = size.Value, Digest = "sha256:" + sha256 };
        }

        private static int Put(List<Asset> assets, Asset file)
        {
            var own = assets.FirstOrDefault(a => string.Equals(a.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
            if (own is null)
            {
                assets.Add(file);
                return 1;
            }
            if (string.Equals(own.DownloadUrl, file.DownloadUrl, StringComparison.OrdinalIgnoreCase))
            {
                own.Digest ??= file.Digest;
                return 0;
            }
            own.DownloadUrl = file.DownloadUrl;
            own.Size = file.Size;
            own.Digest = file.Digest;
            return 1;
        }
    }
}
