// Builds docs/catalog/resolved.json: the app catalog with every provider's GitHub releases already
// fetched, so the heads can list apps without a single api.github.com call (see
// Apps2Samsung.Core/Models/ResolvedCatalog.cs for the why).
//
//   dotnet run --project tools/CatalogSnapshot -- <third-party-apps.json> <out: resolved.json>
//
// GITHUB_TOKEN in the environment authenticates the API calls (the workflow's token: ~1000 req/h
// instead of 60). Without it the tool still works, for a local dry run.
//
// Each package's icon is published next to the output as <out dir>/icons/<sha256>.<ext> and
// referenced from the asset by its https://apps2samsung.com/catalog/icons/ URL (#1000); files no
// asset refers to any more are deleted after a successful run.
//
// A provider the API fails on is written with ok:false and the releases carried over from the
// previous file at <out>, so one flaky upstream never removes an app from everyone's list; the
// heads skip ok:false entries and fetch those providers live themselves. The community bundle is
// the exception: it is carried over as ok:true with staleSince set (see below). Exit code 1 when nothing
// at all could be resolved (the file is then left untouched), so the workflow never publishes an
// empty catalog.

using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: CatalogSnapshot <third-party-apps.json> <resolved.json>");
    return 2;
}

var manifestPath = args[0];
var outputPath = args[1];

var manifest = JsonSerializer.Deserialize<ProviderManifest>(
    await File.ReadAllTextAsync(manifestPath), JsonSerializerOptionsProvider.Default);
if (manifest is null || manifest.Providers.Count == 0)
{
    Console.Error.WriteLine($"::error::{manifestPath} has no providers");
    return 1;
}

ResolvedCatalog? previous = null;
if (File.Exists(outputPath))
{
    previous = ResolvedCatalogService.Parse(await File.ReadAllTextAsync(outputPath));
    Console.WriteLine(previous is null
        ? $"Previous snapshot at {outputPath} did not parse; starting fresh."
        : $"Previous snapshot: generated {previous.GeneratedAt:u}, {previous.Providers.Count} providers.");
}

var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
// A one-off after a change to the icon reader (#1000): the assets that had no icon are read again
// instead of carried over. The workflow's "reread_icons" input sets it.
var rereadMissingIcons = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("A2S_REREAD_MISSING_ICONS"));
if (rereadMissingIcons)
    Console.WriteLine("Icons: reading every asset without an icon again (A2S_REREAD_MISSING_ICONS).");
// The same for the jellyfin-web version of the Jellyfin builds (#1113); "reread_web_versions" sets it.
var rereadWebVersions = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("A2S_REREAD_WEB_VERSIONS"));
if (rereadWebVersions)
    Console.WriteLine("Jellyfin: reading every build without a jellyfin-web version again (A2S_REREAD_WEB_VERSIONS).");
Console.WriteLine(string.IsNullOrWhiteSpace(token)
    ? "No GITHUB_TOKEN: resolving unauthenticated (60 req/h)."
    : "Resolving with GITHUB_TOKEN.");

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
// Package downloads for the manifest read (ManifestInfo): tens of MB each, so a longer budget.
using var downloads = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
var releases = new AddLatestRelease(http, () => token);
var buildInfo = new BuildInfoService(http, () => token);
// The icons live next to resolved.json and are served from the same place, so their URL base is
// the catalog's own with the file name swapped for icons/: the two cannot drift apart.
var icons = new IconStore(
    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, "icons"),
    ResolvedCatalogService.ResolvedCatalogUrl[..(ResolvedCatalogService.ResolvedCatalogUrl.LastIndexOf('/') + 1)] + "icons/");

var snapshot = new ResolvedCatalog
{
    GeneratedAt = DateTimeOffset.UtcNow,
    ManifestSchemaVersion = manifest.SchemaVersion,
};

var okCount = 0;
foreach (var provider in manifest.Providers)
{
    if (string.IsNullOrWhiteSpace(provider.Url))
        continue;

    var entry = new ResolvedProvider { Id = provider.Id ?? string.Empty, Url = provider.Url };
    snapshot.Providers.Add(entry);

    // The full take: the heads trim to 1 themselves unless the user opted into the Jellyfin history.
    var (list, ok) = await releases.GetReleasesWithStatusAsync(
        provider.Url, provider.Prefix, provider.DisplayName, provider.Take);

    // Drafts sort to the top of an authenticated /releases listing and their assets 404; a head
    // reading the snapshot cannot know, so never let one through. (Only ever visible for repos the
    // token can write, i.e. this organisation's own.)
    list = list.Where(r => !r.Draft).ToList();

    var tag = ok ? await buildInfo.FetchLatestReleaseTagAsync(provider.Url) : string.Empty;
    if (ok && string.IsNullOrEmpty(tag) && list.Count > 0)
        tag = list[0].TagName;

    var old = previous?.Providers.FirstOrDefault(p =>
        (!string.IsNullOrWhiteSpace(entry.Id) && string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
        || string.Equals(p.Url, entry.Url, StringComparison.OrdinalIgnoreCase));

    if (!ok)
    {
        entry.LatestTag = old?.LatestTag ?? string.Empty;
        entry.Releases = old?.Releases ?? new List<GitHubRelease>();
        entry.Catalog = old?.Catalog;
        // The community bundle stays ok:true on its last resolved list. ok:false sends a head to
        // list the newest release itself, and in delta mode that release only holds the files
        // that changed (tizen-community-packages#362): heads without CommunityBundle.Complete
        // would show a handful of apps. The carried list is whole and its files still exist; it
        // only misses the newest bundle. staleSince says since when, and the workflow fails once
        // that is a day ago, so a generator that stays broken does not go unnoticed.
        if (provider.ExpandAssets && entry.Releases.Any(r => r.Assets.Count > 0))
        {
            entry.Ok = true;
            entry.StaleSince = old!.StaleSince ?? snapshot.GeneratedAt;
            Console.WriteLine($"::warning::{provider.Id} ({provider.Url}): fetch failed; serving the bundle {entry.LatestTag} from the previous snapshot (stale since {entry.StaleSince:u})");
            continue;
        }
        entry.Ok = false;
        Console.WriteLine($"::warning::{provider.Id} ({provider.Url}): fetch failed; carried over {entry.Releases.Count} release(s) from the previous snapshot as ok:false");
        continue;
    }

    entry.Ok = true;
    entry.LatestTag = tag;
    entry.Releases = list;
    // The community bundle's catalog.json lives on github.com/.../releases/download (not rate
    // limited), but inlining it saves the heads that request as well.
    if (provider.ExpandAssets && list.Count > 0)
        entry.Catalog = await releases.GetCommunityCatalogAsync(list[0].CatalogUrl);
    // The version and ids from inside each asset, so the heads can compare an installed Jellyfin
    // or TizenTube against the catalog the same way as a community app (#820), and the icon for
    // TV-Store (#1000). Unchanged assets keep last snapshot's values; only new releases are
    // downloaded.
    await ManifestInfo.FillAsync(downloads, entry.Id, list, old, icons, rereadMissingIcons, rereadWebVersions);
    // The same for each file's beta (#1191): its version is what the heads show and compare with.
    await ManifestInfo.FillBetasAsync(downloads, entry.Id, list, old);

    okCount++;
    var assets = list.Sum(r => r.Assets.Count);
    Console.WriteLine($"{provider.Id,-28} {tag,-18} {list.Count} release(s), {assets} asset(s){(entry.Catalog is null ? "" : $", catalog with {entry.Catalog.Apps.Count} apps")}");
}

if (okCount == 0)
{
    Console.Error.WriteLine("::error::No provider could be resolved; leaving the existing snapshot untouched.");
    return 1;
}

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
var json = JsonSerializer.Serialize(snapshot, JsonSerializerOptionsProvider.Indented);
await File.WriteAllTextAsync(outputPath, json + "\n");
Console.WriteLine($"Wrote {outputPath}: {okCount}/{snapshot.Providers.Count} providers ok, {json.Length:N0} bytes.");

// Only after the snapshot is on disk: the icons of a provider carried over as ok:false are still
// referenced, so they stay; what nothing refers to any more goes.
var iconUrls = snapshot.Providers.SelectMany(p => p.Releases).SelectMany(r => r.Assets).Select(a => a.Icon).ToList();
var pruned = icons.Prune(iconUrls);
Console.WriteLine($"Icons: {iconUrls.Count(u => u is not null)} asset(s) with an icon, {iconUrls.Where(u => u is not null).Distinct().Count()} file(s) in {icons.Directory}, {pruned} unreferenced file(s) deleted.");
return 0;
