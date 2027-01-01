// Fills each release asset's manifest version, ids, the Tizen version it asks for and its icon
// (Asset.PackageVersion / AppId / PackageId / RequiredVersion / Icon + IconDigest) for every provider
// whose packages are GitHub release assets: the Jellyfin family, TizenTube and the like, and the
// community bundle. For the bundle its catalog.json already carries the manifest fields and
// CommunityAppList stamps them on top; it is read here all the same since the icon only comes out
// of the package itself (#1000).
//
// The TV's app list reports the version from a package's own manifest, so recording that same
// manifest version in the snapshot is what lets the heads compare installed against catalog for
// these apps too (#820). An asset whose download URL and size are unchanged since the previous
// snapshot keeps the fields it had, so a 30-minute cron tick downloads nothing; only a genuinely
// new release costs its assets' bytes once.
//
// The same download also fills Asset.Digest (sha256:<hex>) when GitHub's API has none for the
// asset (releases from before GitHub started recording digests): TV-Store only installs a package
// whose hash is in the signed catalog (#881).
//
// And it takes the icon out of the package (WgtManifest.ReadIconAsync) and publishes it through
// IconStore, named by its SHA-256, with the URL and hash on the asset: TV-Store shows an icon only
// when its bytes hash to icon_digest (TV-Store#66), so the two always come from one file in one run.
//
// A Jellyfin build also gets the jellyfin-web version it was made from (Asset.WebVersion, #1113):
// all of them declare 0.1.0 in their manifest, so that is the version the heads compare on.

using System.Diagnostics;
using Apps2Samsung.Models;
using Apps2Samsung.Packaging;

internal static class ManifestInfo
{
    // TV-Store shows no icon above this (its icons.js MAX_BYTES), so none is published either.
    private const int MaxIconBytes = 1024 * 1024;
    // Package downloads in flight at once; GitHub's release CDN takes this without complaint.
    private const int Parallelism = 8;

    /// <summary>
    /// The version, ids and digest of each file's beta (#1191), read out of the beta package the
    /// same way as for the file itself. Without the version the heads could only call a beta by
    /// its tag, and could not tell that a TV runs it. A beta that was in the previous snapshot is
    /// carried over; only a new one is downloaded. (The community bundle's betas are not here:
    /// its catalog.json already carries all of this.)
    /// </summary>
    public static async Task FillBetasAsync(HttpClient downloads, string providerId, List<GitHubRelease> releases, ResolvedProvider? previous)
    {
        var known = (previous?.Releases ?? new List<GitHubRelease>())
            .SelectMany(r => r.Assets)
            .Where(a => a.Beta is { PackageVersion: not null } && !string.IsNullOrWhiteSpace(a.Beta.DownloadUrl))
            .GroupBy(a => a.Beta!.DownloadUrl, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Beta!, StringComparer.OrdinalIgnoreCase);

        var betas = releases.SelectMany(r => r.Assets).Where(a => a.Beta is not null).Select(a => a.Beta!).ToList();
        if (betas.Count == 0)
            return;
        int read = 0, reused = 0, failed = 0;
        await Parallel.ForEachAsync(betas, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (beta, _) =>
        {
            if (known.TryGetValue(beta.DownloadUrl, out var old) && old.Size == beta.Size)
            {
                beta.PackageVersion = old.PackageVersion;
                beta.AppId = old.AppId;
                beta.PackageId = old.PackageId;
                beta.RequiredVersion = old.RequiredVersion;
                beta.Digest ??= old.Digest;
                Interlocked.Increment(ref reused);
                return;
            }
            var tmp = Path.Combine(Path.GetTempPath(), $"a2s-snapshot-beta-{Guid.NewGuid():N}{Path.GetExtension(beta.FileName)}");
            try
            {
                using (var response = await downloads.GetAsync(beta.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    await using var file = File.Create(tmp);
                    await response.Content.CopyToAsync(file);
                }
                if (beta.Digest is null)
                {
                    await using var bytes = File.OpenRead(tmp);
                    beta.Digest = "sha256:" + Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(bytes));
                }
                var info = await WgtManifest.ReadPackageInfoAsync(tmp);
                beta.PackageVersion = info.Version;
                beta.AppId = info.ApplicationId;
                beta.PackageId = info.PackageId;
                beta.RequiredVersion = info.RequiredVersion;
                Interlocked.Increment(ref read);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                Console.WriteLine($"::warning::{providerId}: the beta of {beta.FileName} could not be read ({ex.Message}); it is listed by its tag only");
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        });
        Console.WriteLine($"{providerId}: {betas.Count} beta file(s), {read} read, {reused} carried over, {failed} failed");
    }

    /// <param name="rereadMissingIcons">Read every asset without an icon again, as the first icon
    /// pass did: for a run after the icon reader learned a new place to look (#1000).</param>
    /// <param name="rereadWebVersions">Read every Jellyfin build without a jellyfin-web version
    /// again: the one run after that field was added, or after its reader changed (#1113).</param>
    public static async Task FillAsync(HttpClient downloads, string providerId, List<GitHubRelease> releases, ResolvedProvider? previous, IconStore icons, bool rereadMissingIcons = false, bool rereadWebVersions = false)
    {
        var known = (previous?.Releases ?? new List<GitHubRelease>())
            .SelectMany(r => r.Assets)
            .Where(a => !string.IsNullOrWhiteSpace(a.DownloadUrl) &&
                        (a.PackageVersion is not null || a.AppId is not null || a.PackageId is not null || a.RequiredVersion is not null || a.Icon is not null))
            .GroupBy(a => a.DownloadUrl, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // The first run after icons were added (#1000) has to read every asset once more. An asset
        // without an icon in the previous snapshot is read again until this provider has one icon
        // in there: from then on an asset without one has been looked at and simply ships none.
        // (Per provider rather than for the whole snapshot, so a provider that was carried over as
        // ok:false during that first run still gets its icons when it is back.)
        var iconPassDone = !rereadMissingIcons && known.Values.Any(a => a.Icon is not null);

        int downloaded = 0, reused = 0, failed = 0, skipped = 0, withIcon = 0, withWebVersion = 0;
        var sw = Stopwatch.StartNew();
        var toRead = new List<(GitHubRelease Release, Asset Asset)>();
        foreach (var release in releases)
        {
            foreach (var asset in release.Assets)
            {
                var name = asset.FileName ?? string.Empty;
                if (!name.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                // An icon whose file is gone from the folder is read again too, so the published
                // URL is never a dead link.
                if (known.TryGetValue(asset.DownloadUrl, out var old) && old.Size == asset.Size &&
                    (asset.Digest is not null || old.Digest is not null) &&
                    (old.Icon is not null ? icons.Has(old.Icon) : iconPassDone) &&
                    !(rereadWebVersions && old.WebVersion is null && IsJellyfin(name)))
                {
                    asset.PackageVersion = old.PackageVersion;
                    asset.AppId = old.AppId;
                    asset.PackageId = old.PackageId;
                    asset.RequiredVersion = old.RequiredVersion;
                    asset.Icon = old.Icon;
                    asset.IconDigest = old.IconDigest;
                    asset.WebVersion = old.WebVersion;
                    asset.Digest ??= old.Digest;
                    reused++;
                    if (asset.Icon is not null)
                        withIcon++;
                    if (asset.WebVersion is not null)
                        withWebVersion++;
                    continue;
                }

                toRead.Add((release, asset));
            }
        }

        // A package takes a second or two to fetch, and the first pass after a new field (icons,
        // #1000) reads some 400 of them: one after another that is longer than the job's budget,
        // eight at a time it is a few minutes. Each asset is touched by one task only; the counters
        // are shared.
        await Parallel.ForEachAsync(toRead, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (item, _) =>
        {
            var asset = item.Asset;
            var name = asset.FileName ?? string.Empty;
            var tmp = Path.Combine(Path.GetTempPath(), $"a2s-snapshot-{Guid.NewGuid():N}{Path.GetExtension(name)}");
            try
            {
                using (var response = await downloads.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    await using var file = File.Create(tmp);
                    await response.Content.CopyToAsync(file);
                }

                if (asset.Digest is null)
                {
                    await using var read = File.OpenRead(tmp);
                    asset.Digest = "sha256:" + Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(read));
                }

                var info = await WgtManifest.ReadPackageInfoAsync(tmp);
                asset.PackageVersion = info.Version;
                asset.AppId = info.ApplicationId;
                asset.PackageId = info.PackageId;
                asset.RequiredVersion = info.RequiredVersion;
                Interlocked.Increment(ref downloaded);
                if (info.Version is null && info.ApplicationId is null)
                    Console.WriteLine($"::warning::{providerId}: {name} has no readable manifest; no version recorded");

                if (IsJellyfin(name))
                {
                    asset.WebVersion = JellyfinWebVersion.Read(tmp);
                    if (asset.WebVersion is null)
                        Console.WriteLine($"{providerId}: {name} has no jellyfin-web version in its main bundle; none recorded");
                    else
                        Interlocked.Increment(ref withWebVersion);
                }

                var icon = await WgtManifest.ReadIconAsync(tmp);
                if (icon is null)
                    Console.WriteLine($"{providerId}: {name} has no readable PNG/JPEG/GIF/WebP icon; none published");
                else if (icon.Bytes.Length > MaxIconBytes)
                    Console.WriteLine($"::warning::{providerId}: {name}'s icon is {icon.Bytes.Length:N0} bytes, more than TV-Store shows ({MaxIconBytes:N0}); none published");
                else
                {
                    (asset.Icon, asset.IconDigest) = icons.Store(icon);
                    Interlocked.Increment(ref withIcon);
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                Console.WriteLine($"::warning::{providerId}: could not read {name} ({ex.GetType().Name}: {ex.Message}); no version recorded");
            }
            finally
            {
                try { File.Delete(tmp); } catch { /* best effort */ }
            }
        });

        Console.WriteLine($"{providerId,-28} manifests: {downloaded} downloaded, {reused} carried over, {failed} failed, {skipped} skipped, {withIcon} with an icon, {withWebVersion} with a jellyfin-web version ({sw.Elapsed.TotalSeconds:0}s)");
    }

    // The rule JellyfinPackagePatcher goes by: the heads treat these files as a Jellyfin client.
    private static bool IsJellyfin(string fileName) =>
        fileName.Contains(Apps2Samsung.Helpers.Core.Constants.AppIdentifiers.JellyfinAppName, StringComparison.OrdinalIgnoreCase);
}
