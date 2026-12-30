using System.Globalization;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Catalog;

public class DownloadStatsTests
{
    // The shape tools/DownloadStats writes: the community bundle per file, the others as a total.
    private const string StatsJson = """
        {
          "schemaVersion": 1,
          "generatedAt": "2026-10-27T04:17:00Z",
          "recentSince": "2026-09-27",
          "providers": {
            "tizen-community": {
              "total": 900, "recent": 90,
              "files": {
                "Moonlight-Tizen.wgt": { "total": 500, "recent": 50 },
                "Rooted-A.wgt": { "total": 150, "recent": 10 },
                "Rooted-B.wgt": { "total": 250, "recent": 30 }
              }
            },
            "tizentube": { "total": 700, "recent": 70 }
          }
        }
        """;

    private static GitHubRelease App(string name, params string[] files) => new()
    {
        Name = name,
        Assets = files.Select(f => new Asset { FileName = f }).ToList(),
    };

    private static string Localize(string key) => key;

    [Fact]
    public void Stamp_SumsAGroupedAppsFiles_AndGivesOtherProvidersTheirTotal()
    {
        var stats = DownloadStatsService.Parse(StatsJson);
        var moonlight = App("Moonlight", "Moonlight-Tizen.wgt");
        var rooted = App("Rooted", "Rooted-A.wgt", "Rooted-B.wgt");
        var unknown = App("New app", "New.wgt");
        var tizentube = App("TizenTube", "TizenTube.wgt");

        DownloadStatsService.Stamp(new[] { moonlight, rooted, unknown }, new ProviderEntry { Id = "tizen-community", ExpandAssets = true }, stats);
        DownloadStatsService.Stamp(new[] { tizentube }, new ProviderEntry { Id = "tizentube" }, stats);

        Assert.Equal(500, moonlight.Downloads);
        Assert.Equal(400, rooted.Downloads);
        Assert.Equal(0, unknown.Downloads);
        Assert.Equal(700, tizentube.Downloads);
    }

    [Fact]
    public void Stamp_LeavesEntriesAlone_WithoutStatsOrAMatchingProvider()
    {
        var app = App("Litefin", "Litefin.wgt");

        DownloadStatsService.Stamp(new[] { app }, new ProviderEntry { Id = "litefin" }, null);
        DownloadStatsService.Stamp(new[] { app }, new ProviderEntry { Id = "litefin" }, DownloadStatsService.Parse(StatsJson));

        Assert.Equal(0, app.Downloads);
    }

    [Fact]
    public void Parse_RejectsAnUnknownSchema()
    {
        Assert.Null(DownloadStatsService.Parse("""{ "schemaVersion": 2, "providers": {} }"""));
        Assert.Null(DownloadStatsService.Parse("not json"));
    }

    [Theory]
    [InlineData(842, "842")]
    [InlineData(4_821, "4.8k")]
    [InlineData(29_333, "29k")]
    [InlineData(1_234_567, "1.2M")]
    public void Compact_ShortensLargeCounts(long count, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, DownloadStatsService.Compact(count));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void MostDownloaded_FollowsFavorites_RanksOnce_AndExpandsToEveryCountedApp()
    {
        var apps = new List<GitHubRelease>
        {
            new() { Name = "A", Category = "media", Downloads = 10 },
            new() { Name = "B", Category = "media", Downloads = 300 },
            new() { Name = "C", Category = "games", Downloads = 200 },
            new() { Name = "Jellyfin", Category = "media", Downloads = 900 },
            new() { Name = "Jellyfin", Category = "media", Downloads = 900 },
            new() { Name = "D", Category = "tools" },
        };
        var favorites = new HashSet<string> { "D" };

        var groups = CatalogGroups.Build(apps, null, new HashSet<string>(), Localize, favorites);

        Assert.Equal(CatalogGroups.FavoritesId, groups[0].CategoryId);
        var popular = groups[1];
        Assert.Equal(CatalogGroups.PopularId, popular.CategoryId);
        Assert.Equal(4, popular.Count);
        Assert.Equal(new[] { "Jellyfin", "B", "C" }, popular.Rows.Select(r => r.Name));
        Assert.True(popular.IsTruncated);

        var expanded = CatalogGroups.Build(apps, null, new HashSet<string> { CatalogGroups.PopularId }, Localize);
        Assert.Equal(new[] { "Jellyfin", "B", "C", "A" }, expanded[0].Rows.Select(r => r.Name));
    }

    // A tester's Install page: TizenTube itself and the group "TizenTube" of its forks are two apps
    // of one name, and only one of them had a card in "Most downloaded" and "Recently added".
    [Fact]
    public void TwoAppsOfOneName_BothKeepTheirCard_WhileOneAppsReleasesStillFold()
    {
        var day = new DateOnly(2026, 12, 1);
        var apps = new List<GitHubRelease>
        {
            new() { Name = "TizenTube", Category = "media", Downloads = 900, Added = day, SourceUrl = "https://github.com/maker/app" },
            new() { Name = "TizenTube", Category = "media", Downloads = 900, Added = day, SourceUrl = "https://github.com/maker/app" },
            new() { Name = "TizenTube", Category = "media", Downloads = 40, Added = day, SourceUrl = "https://github.com/fork/app" },
        };
        var all = new HashSet<string> { CatalogGroups.PopularId, CatalogGroups.RecentId };

        var groups = CatalogGroups.Build(apps, null, all, Localize);

        var popular = groups.Single(g => g.CategoryId == CatalogGroups.PopularId);
        Assert.Equal(new[] { "https://github.com/maker/app", "https://github.com/fork/app" }, popular.Rows.Select(r => r.SourceUrl));
        var recent = groups.Single(g => g.CategoryId == CatalogGroups.RecentId);
        Assert.Equal(2, recent.Rows.Count);
    }

    // #1226: "Recently added" follows "Most downloaded": dated apps only, newest first, the name on a tie.
    [Fact]
    public void RecentlyAdded_FollowsMostDownloaded_NewestFirst_AndIsLeftOutWithoutDates()
    {
        var apps = new List<GitHubRelease>
        {
            new() { Name = "Old", Category = "media", Downloads = 10, Added = new DateOnly(2026, 1, 5) },
            new() { Name = "Zed", Category = "media", Added = new DateOnly(2026, 12, 1) },
            new() { Name = "Alpha", Category = "games", Added = new DateOnly(2026, 12, 1) },
            new() { Name = "Mid", Category = "tools", Added = new DateOnly(2026, 6, 1) },
            new() { Name = "Jellyfin", Category = "media", Added = new DateOnly(2026, 11, 1) },
            new() { Name = "Jellyfin", Category = "media", Added = new DateOnly(2026, 11, 1) },
            new() { Name = "Undated", Category = "tools" },
        };

        var groups = CatalogGroups.Build(apps, null, new HashSet<string>(), Localize);

        Assert.Equal(CatalogGroups.PopularId, groups[0].CategoryId);
        var recent = groups[1];
        Assert.Equal(CatalogGroups.RecentId, recent.CategoryId);
        Assert.Equal(5, recent.Count);
        Assert.Equal(new[] { "Alpha", "Zed", "Jellyfin" }, recent.Rows.Select(r => r.Name));
        Assert.True(recent.IsTruncated);

        var expanded = CatalogGroups.Build(apps, null, new HashSet<string> { CatalogGroups.RecentId }, Localize);
        Assert.Equal(new[] { "Alpha", "Zed", "Jellyfin", "Mid", "Old" }, expanded.Single(g => g.CategoryId == CatalogGroups.RecentId).Rows.Select(r => r.Name));

        Assert.DoesNotContain(CatalogGroups.Build(new List<GitHubRelease> { new() { Name = "A" } }, null, new HashSet<string>(), Localize),
            g => g.CategoryId == CatalogGroups.RecentId);
        Assert.DoesNotContain(CatalogGroups.Build(apps, "Zed", new HashSet<string>(), Localize),
            g => g.CategoryId == CatalogGroups.RecentId);
    }

    [Fact]
    public void MostDownloaded_IsLeftOut_WithoutCounts_AndWhileSearching()
    {
        var apps = new List<GitHubRelease> { new() { Name = "A", Category = "media", Downloads = 10 } };

        Assert.DoesNotContain(CatalogGroups.Build(new List<GitHubRelease> { new() { Name = "A" } }, null, new HashSet<string>(), Localize),
            g => g.CategoryId == CatalogGroups.PopularId);
        Assert.DoesNotContain(CatalogGroups.Build(apps, "A", new HashSet<string>(), Localize),
            g => g.CategoryId == CatalogGroups.PopularId);
    }

    [Fact]
    public void Category_page_lists_everything_in_the_order_asked_and_searches_inside()
    {
        var apps = new List<GitHubRelease>
        {
            new() { Name = "Beta", Category = "media", Downloads = 300 },
            new() { Name = "alpha", Category = "media", Downloads = 10 },
            new() { Name = "Delta", Category = "media", Downloads = 900 },
            new() { Name = "Gamma", Category = "media" },
            new() { Name = "Other", Category = "games", Downloads = 5000 },
        };

        var byName = CatalogGroups.Category(apps, "media", null, CatalogSort.Name, Localize)!;
        Assert.Equal(new[] { "alpha", "Beta", "Delta", "Gamma" }, byName.Rows.Select(r => r.Name));
        Assert.Equal(4, byName.Count);
        Assert.False(byName.CanToggle);

        var byDownloads = CatalogGroups.Category(apps, "media", null, CatalogSort.Downloads, Localize)!;
        Assert.Equal(new[] { "Delta", "Beta", "alpha", "Gamma" }, byDownloads.Rows.Select(r => r.Name));

        var searched = CatalogGroups.Category(apps, "media", "ta", CatalogSort.Name, Localize)!;
        Assert.Equal(new[] { "Beta", "Delta" }, searched.Rows.Select(r => r.Name));
        Assert.Equal(2, searched.Count);

        var popular = CatalogGroups.Category(apps, CatalogGroups.PopularId, null, CatalogGroups.DefaultSort(CatalogGroups.PopularId), Localize)!;
        Assert.Equal(new[] { "Other", "Delta", "Beta", "alpha" }, popular.Rows.Select(r => r.Name));

        Assert.Null(CatalogGroups.Category(apps, "nothing", null, CatalogSort.Name, Localize));
        Assert.Equal(CatalogSort.Newest, CatalogGroups.DefaultSort(CatalogGroups.RecentId));
        Assert.Equal(CatalogSort.Name, CatalogGroups.DefaultSort("media"));
    }
}
