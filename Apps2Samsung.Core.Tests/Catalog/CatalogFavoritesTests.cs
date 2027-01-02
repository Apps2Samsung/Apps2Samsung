using System;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;
using Xunit;

namespace Apps2Samsung.Core.Tests.Catalog;

public class CatalogFavoritesTests
{
    private static string Localize(string key) => key;

    private static HashSet<string> Stored(params string[] entries) => new(entries, StringComparer.OrdinalIgnoreCase);

    // The catalog of #1252: TizenTube itself, and the group "TizenTube" of its forks.
    private static readonly GitHubRelease Standalone = new()
    {
        Name = "TizenTube", Category = "streaming", SourceUrl = "https://github.com/reisxd/TizenTube",
    };
    private static readonly GitHubRelease Forks = new()
    {
        Name = "TizenTube", Category = "streaming", SourceUrl = "https://github.com/whoisjayd/TizenTube",
        HasVariants = true, IsGroup = true,
    };
    private static readonly GitHubRelease Other = new()
    {
        Name = "Jellyfin", Category = "media", SourceUrl = "https://github.com/jellyfin/jellyfin-tizen",
    };
    private static readonly List<GitHubRelease> Catalog = new() { Standalone, Forks, Other };

    private static string[] FavoriteRows(ISet<string> favorites, IReadOnlyCollection<GitHubRelease> catalog)
    {
        var groups = CatalogGroups.Build(catalog, null, new HashSet<string>(), Localize, favorites);
        return groups.Where(g => g.CategoryId == CatalogGroups.FavoritesId)
            .SelectMany(g => g.Rows)
            .Select(r => r.IsGroup ? r.Name + " (forks)" : r.Name)
            .ToArray();
    }

    [Fact]
    public void AStarOnOneApp_LeavesTheOtherAppOfThatNameAlone()
    {
        var favorites = Stored();

        CatalogFavorites.Set(favorites, Standalone, true, Catalog);

        Assert.True(CatalogFavorites.IsFavorite(favorites, Standalone, Catalog));
        Assert.False(CatalogFavorites.IsFavorite(favorites, Forks, Catalog));
        Assert.Equal(new[] { "TizenTube" }, FavoriteRows(favorites, Catalog));
    }

    [Fact]
    public void BothAppsOfOneName_CanBeStarred_AndUnstarredOneByOne()
    {
        var favorites = Stored();
        CatalogFavorites.Set(favorites, Standalone, true, Catalog);
        CatalogFavorites.Set(favorites, Forks, true, Catalog);
        Assert.Equal(new[] { "TizenTube", "TizenTube (forks)" }, FavoriteRows(favorites, Catalog));

        CatalogFavorites.Set(favorites, Standalone, false, Catalog);

        Assert.Equal(new[] { "TizenTube (forks)" }, FavoriteRows(favorites, Catalog));
    }

    // What the app stored before #1252: the name alone, which starred both.
    [Fact]
    public void AnEntryByNameAlone_StillStarsBoth_AndUnstarringOneKeepsTheOther()
    {
        var favorites = Stored("TizenTube", "Jellyfin");
        Assert.Equal(new[] { "TizenTube", "TizenTube (forks)", "Jellyfin" }, FavoriteRows(favorites, Catalog));

        CatalogFavorites.Set(favorites, Forks, false, Catalog);

        Assert.Equal(new[] { "TizenTube", "Jellyfin" }, FavoriteRows(favorites, Catalog));
        Assert.DoesNotContain("TizenTube", favorites);
        Assert.Contains(CatalogFavorites.Key(Standalone), favorites);
    }

    [Fact]
    public void AnEntryByNameAlone_ForAnAppThatIsAloneInItsName_IsSimplyRemoved()
    {
        var favorites = Stored("Jellyfin");

        CatalogFavorites.Set(favorites, Other, false, Catalog);

        Assert.Empty(favorites);
    }

    // A version history (Jellyfin) lists one app several times: one star covers its releases.
    [Fact]
    public void TheReleasesOfOneApp_ShareOneStar()
    {
        var older = new GitHubRelease { Name = "Jellyfin", Category = "media", SourceUrl = Other.SourceUrl, TagName = "old" };
        var catalog = new List<GitHubRelease> { Other, older };
        var favorites = Stored();

        CatalogFavorites.Set(favorites, older, true, catalog);

        Assert.True(CatalogFavorites.IsFavorite(favorites, Other, catalog));
        Assert.Single(favorites);
    }

    [Fact]
    public void AnAppWhoseRepositoryMoved_KeepsItsStar_AndCanLoseIt()
    {
        var favorites = Stored();
        CatalogFavorites.Set(favorites, Other, true, Catalog);
        var moved = new GitHubRelease { Name = "Jellyfin", Category = "media", SourceUrl = "https://github.com/someone/else" };
        var catalog = new List<GitHubRelease> { Standalone, Forks, moved };

        Assert.True(CatalogFavorites.IsFavorite(favorites, moved, catalog));

        CatalogFavorites.Set(favorites, moved, false, catalog);
        Assert.False(CatalogFavorites.IsFavorite(favorites, moved, catalog));
        Assert.Empty(favorites);
    }

    // With two apps of the name there is no telling which one a vanished entry meant.
    [Fact]
    public void AnEntryForARepositoryThatLeft_StarsNothing_WhenTheNameIsSeveralApps()
    {
        var favorites = Stored("TizenTube\thttps://github.com/gone/TizenTube");

        Assert.False(CatalogFavorites.IsFavorite(favorites, Standalone, Catalog));
        Assert.False(CatalogFavorites.IsFavorite(favorites, Forks, Catalog));
    }

    // Which repository a group is stamped with follows the catalog's order: a new fork listed
    // first must not cost the group its star. One file left does not either.
    [Fact]
    public void AGroupKeepsItsStar_WhenItsFilesChange()
    {
        var favorites = Stored();
        CatalogFavorites.Set(favorites, Forks, true, Catalog);
        var reordered = new GitHubRelease
        {
            Name = "TizenTube", Category = "streaming", SourceUrl = "https://github.com/newfork/TizenTube",
            HasVariants = false, IsGroup = true,
        };
        var catalog = new List<GitHubRelease> { Standalone, reordered, Other };

        Assert.Equal(new[] { "TizenTube (forks)" }, FavoriteRows(favorites, catalog));
    }

    // A source the user added can offer an app the official catalog has too (#1018): two rows.
    [Fact]
    public void TheSameAppFromAnAddedSource_HasItsOwnStar()
    {
        var copy = new GitHubRelease
        {
            Name = "Jellyfin", Category = "media", SourceUrl = Other.SourceUrl,
            Source = new CatalogSource(CatalogSourceKind.Repository, "Mine", "repo-1"),
        };
        var catalog = new List<GitHubRelease> { Other, copy };
        var favorites = Stored();

        CatalogFavorites.Set(favorites, copy, true, catalog);

        Assert.True(CatalogFavorites.IsFavorite(favorites, copy, catalog));
        Assert.False(CatalogFavorites.IsFavorite(favorites, Other, catalog));
    }

    [Fact]
    public void TheStoredLine_SurvivesItsRoundTrip()
    {
        var favorites = Stored();
        CatalogFavorites.Set(favorites, Standalone, true, Catalog);
        CatalogFavorites.Set(favorites, Other, true, Catalog);

        var line = string.Join(";", favorites);
        var read = Stored(line.Split(';', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(new[] { "TizenTube", "Jellyfin" }, FavoriteRows(read, Catalog));
    }
}
