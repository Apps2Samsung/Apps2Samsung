using System.Net;
using System.Text;
using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Catalog;

// The community bundle in delta mode (tizen-community-packages#362): the release only holds the
// files that changed, catalog.json says where every file is.
public class CommunityBundleTests
{
    private const string Repo = "https://github.com/Apps2Samsung/tizen-community-packages/releases/download/";
    private const string Api = "https://api.github.com/repos/Apps2Samsung/tizen-community-packages/releases";
    private static readonly string ShaA = new('a', 64), ShaB = new('b', 64), ShaC = new('c', 64), ShaD = new('d', 64);

    // community-12 changed New.wgt; Old.wgt and Older.tpk stayed in the releases they were uploaded to.
    private static string CatalogJson => $$"""
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "New.wgt", "name": "New", "category": "tools", "repo": "a/new",
              "download_url": "{{Repo}}community-12/New.wgt", "size": 100, "sha256": "{{ShaA}}" },
            { "file": "Old.wgt", "name": "Old", "category": "tools", "repo": "a/old",
              "download_url": "{{Repo}}community-9/Old.wgt", "size": 200, "sha256": "{{ShaB}}",
              "beta": { "file": "Old.wgt.beta", "sha256": "{{ShaD}}", "version": "2.0.0",
                        "download_url": "{{Repo}}community-10/Old.wgt.beta", "size": 250 } },
            { "file": "Older.tpk", "name": "Older", "category": "games", "repo": "a/older",
              "download_url": "{{Repo}}community-3/Older.tpk", "size": 300, "sha256": "{{ShaC}}" }
          ]
        }
        """;

    private static CommunityCatalog Catalog(string json) =>
        JsonSerializer.Deserialize<CommunityCatalog>(json, JsonSerializerOptionsProvider.Default)!;

    private static GitHubRelease Release(params Asset[] assets) => new()
    {
        TagName = "community-12",
        CatalogUrl = Repo + "community-12/catalog.json",
        Assets = assets.ToList(),
    };

    [Fact]
    public void Complete_AddsTheFilesTheReleaseDoesNotHold()
    {
        var release = Release(new Asset { FileName = "New.wgt", DownloadUrl = Repo + "community-12/New.wgt", Size = 100, Digest = "sha256:" + ShaA });

        var changed = CommunityBundle.Complete(release, Catalog(CatalogJson));

        Assert.Equal(3, changed); // Old.wgt, its beta, Older.tpk
        Assert.Equal(new[] { "New.wgt", "Old.wgt", "Older.tpk" }, release.Assets.Select(a => a.FileName));
        var old = release.Assets[1];
        Assert.Equal(Repo + "community-9/Old.wgt", old.DownloadUrl);
        Assert.Equal(200, old.Size);
        Assert.Equal("sha256:" + ShaB, old.Digest);
        var beta = Assert.Single(release.BetaAssets!);
        Assert.Equal("Old.wgt.beta", beta.FileName);
        Assert.Equal(Repo + "community-10/Old.wgt.beta", beta.DownloadUrl);
        Assert.Equal("sha256:" + ShaD, beta.Digest);
    }

    [Fact]
    public void Complete_AReleaseWithEveryFileStaysAsItIs()
    {
        // Full mode: every download_url points into the release itself.
        var json = CatalogJson.Replace("community-9/", "community-12/").Replace("community-3/", "community-12/").Replace("community-10/", "community-12/");
        var release = Release(
            new Asset { FileName = "New.wgt", DownloadUrl = Repo + "community-12/New.wgt", Size = 100 },
            new Asset { FileName = "Old.wgt", DownloadUrl = Repo + "community-12/Old.wgt", Size = 200 },
            new Asset { FileName = "Older.tpk", DownloadUrl = Repo + "community-12/Older.tpk", Size = 300 },
            new Asset { FileName = "Unlisted.wgt", DownloadUrl = Repo + "community-12/Unlisted.wgt", Size = 5 });
        release.BetaAssets = new List<Asset> { new() { FileName = "Old.wgt.beta", DownloadUrl = Repo + "community-12/Old.wgt.beta", Size = 250 } };

        Assert.Equal(0, CommunityBundle.Complete(release, Catalog(json)));

        Assert.Equal(4, release.Assets.Count); // a package the catalog does not name is still listed
        Assert.Equal("sha256:" + ShaA, release.Assets[0].Digest); // the catalog's hash where GitHub gave none
        Assert.Single(release.BetaAssets!);
    }

    [Fact]
    public void Complete_TheCatalogWinsOverAnAssetOfTheSameName()
    {
        var release = Release(new Asset { FileName = "Old.wgt", DownloadUrl = Repo + "community-12/Old.wgt", Size = 1, Digest = "sha256:" + ShaD });

        CommunityBundle.Complete(release, Catalog(CatalogJson));

        var old = release.Assets.Single(a => a.FileName == "Old.wgt");
        Assert.Equal(Repo + "community-9/Old.wgt", old.DownloadUrl);
        Assert.Equal(200, old.Size);
        Assert.Equal("sha256:" + ShaB, old.Digest);
    }

    [Theory]
    [InlineData("https://evil.example/releases/download/x/Old.wgt")]                              // another host
    [InlineData("https://github.com/someone/else/releases/download/v1/Old.wgt")]                  // another repository
    [InlineData("https://github.com/Apps2Samsung/tizen-community-packages/releases/download/../../../x/Old.wgt")]
    [InlineData("")]
    public void Complete_IgnoresALocationOutsideTheBundlesOwnRepository(string url)
    {
        var json = CatalogJson.Replace(Repo + "community-9/Old.wgt", url);
        var release = Release();

        CommunityBundle.Complete(release, Catalog(json));

        Assert.DoesNotContain(release.Assets, a => a.FileName == "Old.wgt");
        Assert.Contains(release.Assets, a => a.FileName == "Older.tpk");
    }

    [Fact]
    public void Complete_ACatalogWithoutLocationsChangesNothing()
    {
        var release = Release(new Asset { FileName = "New.wgt", DownloadUrl = Repo + "community-12/New.wgt", Size = 100 });
        var catalog = Catalog("""{ "apps": [ { "file": "New.wgt", "name": "New" }, { "file": "Old.wgt", "name": "Old", "sha256": "zz", "size": 3 } ] }""");

        Assert.Equal(0, CommunityBundle.Complete(release, catalog));
        Assert.Single(release.Assets);
        Assert.Null(release.BetaAssets);
        Assert.Equal(0, CommunityBundle.Complete(release, null));
    }

    [Fact]
    public async Task LiveListing_ADeltaReleaseListsTheWholeBundle()
    {
        // The newest release holds one package; the one before it is an older, complete bundle.
        var listing = $$"""
            [
              { "tag_name": "community-12", "name": "Community Packages 12", "published_at": "2026-12-08T10:00:00Z", "assets": [
                  { "name": "New.wgt", "browser_download_url": "{{Repo}}community-12/New.wgt", "size": 100, "digest": "sha256:{{ShaA}}" },
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-12/catalog.json", "size": 10 },
                  { "name": "scan.json", "browser_download_url": "{{Repo}}community-12/scan.json", "size": 10 } ] },
              { "tag_name": "community-11", "name": "Community Packages 11", "published_at": "2026-12-08T08:00:00Z", "assets": [
                  { "name": "Stale.wgt", "browser_download_url": "{{Repo}}community-11/Stale.wgt", "size": 1 } ] }
            ]
            """;
        var releases = new AddLatestRelease(Http(new() { [Api] = listing, [Repo + "community-12/catalog.json"] = CatalogJson }));

        var (list, ok) = await releases.GetReleasesWithStatusAsync(Api, "", "Tizen Community", take: 1);

        Assert.True(ok);
        var bundle = Assert.Single(list);
        Assert.Equal("community-12", bundle.TagName);
        Assert.Equal(new[] { "New.wgt", "Old.wgt", "Older.tpk" }, bundle.Assets.Select(a => a.FileName));
        Assert.Equal(Repo + "community-3/Older.tpk", bundle.Assets[2].DownloadUrl);
        Assert.Equal("Old.wgt.beta", Assert.Single(bundle.BetaAssets!).FileName);

        // And through the catalog, as the heads list it: the beta hangs on its stable file.
        var apps = CommunityAppList.Expand(new[] { bundle }, Catalog(CatalogJson), requiresPartner: false);
        var old = apps.SelectMany(a => a.Assets).Single(a => a.FileName == "Old.wgt");
        Assert.Equal(Repo + "community-10/Old.wgt.beta", old.Beta!.DownloadUrl);
        Assert.Equal("2.0.0", old.Beta.PackageVersion);
    }

    [Fact]
    public async Task LiveListing_AReleaseWithNoPackagesOfItsOwnIsStillTheBundle()
    {
        // Only descriptions changed: catalog.json and the scan report, no package file.
        var listing = $$"""
            [
              { "tag_name": "community-12", "name": "Community Packages 12", "published_at": "2026-12-08T10:00:00Z", "assets": [
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-12/catalog.json", "size": 10 } ] },
              { "tag_name": "community-11", "name": "Community Packages 11", "published_at": "2026-12-08T08:00:00Z", "assets": [
                  { "name": "Stale.wgt", "browser_download_url": "{{Repo}}community-11/Stale.wgt", "size": 1 } ] }
            ]
            """;
        var releases = new AddLatestRelease(Http(new() { [Api] = listing, [Repo + "community-12/catalog.json"] = CatalogJson }));

        var (list, ok) = await releases.GetReleasesWithStatusAsync(Api, "", "Tizen Community", take: 1);

        Assert.True(ok);
        Assert.Equal("community-12", Assert.Single(list).TagName);
        Assert.Equal(3, list[0].Assets.Count);
    }

    [Fact]
    public async Task LiveListing_TheBundlePublishedLastCountsNotTheFirstOneListed()
    {
        // GitHub's own order once the bundle number had four digits: community-999 first.
        var listing = $$"""
            [
              { "tag_name": "community-999", "name": "Community Packages 999", "published_at": "2026-12-07T10:09:12Z", "assets": [
                  { "name": "Stale.wgt", "browser_download_url": "{{Repo}}community-999/Stale.wgt", "size": 1 },
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-999/catalog.json", "size": 10 } ] },
              { "tag_name": "community-12", "name": "Community Packages 12", "published_at": "2026-12-07T10:33:16Z", "assets": [
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-12/catalog.json", "size": 10 } ] },
              { "tag_name": "community-11", "name": "Community Packages 11", "published_at": "2026-12-07T10:30:04Z", "assets": [
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-11/catalog.json", "size": 10 } ] }
            ]
            """;
        var releases = new AddLatestRelease(Http(new() { [Api] = listing, [Repo + "community-12/catalog.json"] = CatalogJson }));

        var (list, ok) = await releases.GetReleasesWithStatusAsync(Api, "", "Tizen Community", take: 1);

        Assert.True(ok);
        Assert.Equal("community-12", Assert.Single(list).TagName);
        Assert.Equal(new[] { "New.wgt", "Old.wgt", "Older.tpk" }, list[0].Assets.Select(a => a.FileName));
    }

    [Fact]
    public async Task LatestTag_IsTheBundlePublishedLast()
    {
        var listing = $$"""
            [
              { "tag_name": "community-999", "published_at": "2026-12-07T10:09:12Z", "assets": [
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-999/catalog.json", "size": 10 } ] },
              { "tag_name": "community-1001", "published_at": "2026-12-07T10:33:16Z", "assets": [
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-1001/catalog.json", "size": 10 } ] }
            ]
            """;
        var buildInfo = new BuildInfoService(Http(new() { [Api] = listing }));

        Assert.Equal("community-1001", await buildInfo.FetchLatestReleaseTagAsync(Api));
    }

    [Fact]
    public void NewestFirst_LeavesAListingThatIsNotTheBundleAsItIs()
    {
        var listing = new List<GitHubRelease>
        {
            new() { TagName = "v1.0", PublishedAt = "2026-01-01T00:00:00Z" },
            new() { TagName = "v2.0-beta", PublishedAt = "2026-03-01T00:00:00Z" },
        };

        Assert.Equal(new[] { "v1.0", "v2.0-beta" }, CommunityBundle.NewestFirst(listing).Select(r => r.TagName));
    }

    [Fact]
    public void NewestFirst_PutsReleasesWithoutADateLast()
    {
        var listing = new List<GitHubRelease>
        {
            new() { TagName = "community-13", Draft = true, CatalogUrl = Repo + "community-13/catalog.json" },
            new() { TagName = "community-9", PublishedAt = "2026-12-07T10:00:00Z", CatalogUrl = Repo + "community-9/catalog.json" },
            new() { TagName = "community-12", PublishedAt = "2026-12-07T12:00:00Z", CatalogUrl = Repo + "community-12/catalog.json" },
        };

        Assert.Equal(new[] { "community-12", "community-9", "community-13" }, CommunityBundle.NewestFirst(listing).Select(r => r.TagName));
    }

    [Fact]
    public async Task LiveListing_ABundleWhoseCatalogCannotBeReadIsAFailedFetch()
    {
        var listing = $$"""
            [ { "tag_name": "community-12", "name": "Community Packages 12", "published_at": "2026-12-08T10:00:00Z", "assets": [
                  { "name": "New.wgt", "browser_download_url": "{{Repo}}community-12/New.wgt", "size": 100 },
                  { "name": "catalog.json", "browser_download_url": "{{Repo}}community-12/catalog.json", "size": 10 } ] } ]
            """;
        var releases = new AddLatestRelease(Http(new() { [Api] = listing })); // catalog.json answers 404

        var (list, ok) = await releases.GetReleasesWithStatusAsync(Api, "", "Tizen Community", take: 1);

        Assert.False(ok); // the caller serves its cached snapshot instead of one app out of three
        Assert.Empty(list);
    }

    private static HttpClient Http(Dictionary<string, string> served) => new(new Handler(request =>
        served.TryGetValue(request.RequestUri!.AbsoluteUri, out var body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound)));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
