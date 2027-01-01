using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Catalog;

public class CommunityAppListTests
{
    // The shape tizen-community-packages' build-catalog.sh emits for Vetro, a legacy single-file
    // package, a mixed block this version can't write, and a root group.
    private const string CatalogJson = """
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "Vetro.wgt", "name": "Vetro", "category": "tools", "repo": "andrearicci93/vetro", "flags": ["root"], "required_version": "6.0",
              "user_settings": { "fields": [ { "key": "port", "label": "Port", "type": "number", "required": false, "default": "8099",
                "min": 1024, "max": 65535, "disallow": [8001, 8002, 26101],
                "targets": [ { "file": "config.xml", "find": "8099", "replace": "{value}" } ] } ] } },
            { "file": "Frame-Dashboard.wgt", "name": "Frame Dashboard", "category": "other", "repo": "a/b",
              "user_settings": { "file": "dashboard-url.js", "fields": [ { "key": "dashboard_url", "label": "URL", "type": "text", "find": "x", "replace": "{value}" } ] } },
            { "file": "Mixed.wgt", "name": "Mixed", "category": "other", "repo": "a/c",
              "user_settings": { "file": "a.js", "fields": [ { "key": "k", "label": "K", "type": "text", "targets": [ { "file": "a.js", "find": "x", "replace": "{value}" } ] } ] } },
            { "file": "Rooted-A.wgt", "name": "Rooted", "group": "Rooted", "category": "tools", "repo": "a/d" },
            { "file": "Rooted-B.wgt", "name": "Rooted", "group": "Rooted", "category": "tools", "repo": "a/d", "flags": ["root"] },
            { "file": "yt-5.5.wgt", "name": "YouTube for Tizen", "group": "YouTube for Tizen", "category": "streaming", "repo": "SushyDev/tizen-youtube", "cert_level": "partner" },
            { "file": "yt-5.0.wgt", "name": "YouTube for Tizen", "group": "YouTube for Tizen", "category": "streaming", "repo": "SushyDev/tizen-youtube", "cert_level": "partner" },
            { "file": "Public-Only.wgt", "name": "Public Only", "category": "other", "repo": "a/e", "cert_level": "public" }
          ]
        }
        """;

    private static List<GitHubRelease> Expand()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(CatalogJson, JsonSerializerOptionsProvider.Default)!;
        var bundle = new GitHubRelease
        {
            Name = "community",
            TagName = "community-1",
            Assets = catalog.Apps.Select(a => new Asset { FileName = a.File }).ToList(),
        };
        return CommunityAppList.Expand(new[] { bundle }, catalog, requiresPartner: false);
    }

    private static GitHubRelease Named(List<GitHubRelease> list, string name) => list.Single(r => r.Name == name);

    [Fact]
    public void RequiredVersion_IsStampedOnTheAsset_AndNullWhenTheCatalogHasNone()
    {
        var list = Expand();

        Assert.Equal("6.0", Named(list, "Vetro").Assets[0].RequiredVersion);
        Assert.Null(Named(list, "Frame Dashboard").Assets[0].RequiredVersion);
    }

    [Fact]
    public void RootFlag_IsStamped_AndAGroupIsRootWhenAnyFileIs()
    {
        var list = Expand();

        Assert.True(Named(list, "Vetro").IsRoot);
        Assert.False(Named(list, "Frame Dashboard").IsRoot);
        Assert.True(Named(list, "Rooted").IsRoot);
    }

    [Fact]
    public void CertLevel_Partner_IsStamped_AndAGroupNeedsPartnerWhenAnyFileDoes()
    {
        var list = Expand();

        Assert.True(Named(list, "YouTube for Tizen").RequiresPartner);
        Assert.False(Named(list, "Public Only").RequiresPartner);
        Assert.False(Named(list, "Vetro").RequiresPartner);
    }

    [Fact]
    public void CertLevel_RoundTripsThroughTheSnapshot()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(CatalogJson, JsonSerializerOptionsProvider.Default)!;
        var json = JsonSerializer.Serialize(catalog, JsonSerializerOptionsProvider.Default);
        var again = JsonSerializer.Deserialize<CommunityCatalog>(json, JsonSerializerOptionsProvider.Default)!;

        Assert.Equal("partner", again.Apps.Single(a => a.File == "yt-5.5.wgt").CertLevel);
        Assert.Null(again.Apps.Single(a => a.File == "Vetro.wgt").CertLevel);
        Assert.DoesNotContain("\"cert_level\":null", json);
    }

    [Fact]
    public void Visible_HidesRootEntries_OnlyWhenAskedTo()
    {
        var list = Expand();

        Assert.Contains(CommunityAppList.Visible(list, showAdult: false), r => r.Name == "Vetro");
        Assert.DoesNotContain(CommunityAppList.Visible(list, showAdult: false, showRoot: false), r => r.IsRoot);
        Assert.Contains(CommunityAppList.Visible(list, showAdult: false, showRoot: false), r => r.Name == "Frame Dashboard");
    }

    [Fact]
    public void UserSettings_TargetsAndSingleFile_AreKept_MixedIsDropped()
    {
        var list = Expand();

        var port = Assert.Single(Named(list, "Vetro").Assets[0].UserSettings!.Fields);
        Assert.Equal("8099", port.Default);
        Assert.Equal(1024, port.Min);
        Assert.Equal(65535, port.Max);
        Assert.Equal(new long[] { 8001, 8002, 26101 }, port.Disallow);
        Assert.Equal("config.xml", Assert.Single(port.Targets!).File);

        Assert.Equal("dashboard-url.js", Named(list, "Frame Dashboard").Assets[0].UserSettings!.File);
        Assert.Null(Named(list, "Mixed").Assets[0].UserSettings);
    }

    // #1016: closed-source and self-updating, alone, together with root, and in groups that are
    // mixed (one open, one closed file) or closed throughout.
    private const string FlagsCatalogJson = """
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "APL-Launcher.wgt", "name": "APL Launcher", "category": "tools", "repo": "a/apl", "flags": ["self-updating"] },
            { "file": "Reelo.wgt", "name": "Reelo", "category": "streaming", "repo": "a/reelo", "flags": ["Closed-Source"] },
            { "file": "Vetro.wgt", "name": "Vetro", "category": "tools", "repo": "a/vetro", "flags": ["root", "self-updating", "closed-source"] },
            { "file": "Plain.wgt", "name": "Plain", "category": "other", "repo": "a/plain" },
            { "file": "Mixed-Open.wgt", "name": "Mixed", "group": "Mixed", "variant": "Open", "category": "other", "repo": "a/mixed" },
            { "file": "Mixed-Closed.wgt", "name": "Mixed", "group": "Mixed", "variant": "Closed", "category": "other", "repo": "a/mixed", "flags": ["closed-source", "self-updating"] },
            { "file": "Shut-A.wgt", "name": "Shut", "group": "Shut", "variant": "A", "category": "other", "repo": "a/shut", "flags": ["closed-source"] },
            { "file": "Shut-B.wgt", "name": "Shut", "group": "Shut", "variant": "B", "category": "other", "repo": "a/shut", "flags": ["closed-source"] }
          ]
        }
        """;

    private static List<GitHubRelease> ExpandFlags()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(FlagsCatalogJson, JsonSerializerOptionsProvider.Default)!;
        var bundle = new GitHubRelease
        {
            Name = "community",
            TagName = "community-1",
            Assets = catalog.Apps.Select(a => new Asset { FileName = a.File }).ToList(),
        };
        return CommunityAppList.Expand(new[] { bundle }, catalog, requiresPartner: false);
    }

    // #1226: the day an app was added. A group takes its earliest file; a missing or broken date counts as old.
    private const string AddedCatalogJson = """
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "Fresh.wgt", "name": "Fresh", "category": "tools", "repo": "a/fresh", "added": "2026-12-01" },
            { "file": "Broken.wgt", "name": "Broken", "category": "tools", "repo": "a/broken", "added": "last week" },
            { "file": "Undated.wgt", "name": "Undated", "category": "tools", "repo": "a/undated" },
            { "file": "Forks-A.wgt", "name": "Forks", "group": "Forks", "variant": "A", "category": "other", "repo": "a/forks", "added": "2026-03-10" },
            { "file": "Forks-B.wgt", "name": "Forks", "group": "Forks", "variant": "B", "category": "other", "repo": "b/forks", "added": "2026-11-30" },
            { "file": "Mixed-A.wgt", "name": "Mixed", "group": "Mixed", "variant": "A", "category": "other", "repo": "a/mixed" },
            { "file": "Mixed-B.wgt", "name": "Mixed", "group": "Mixed", "variant": "B", "category": "other", "repo": "a/mixed", "added": "2026-12-02" }
          ]
        }
        """;

    [Fact]
    public void Added_IsRead_AGroupTakesItsEarliestFile_AndItRoundTripsThroughTheSnapshot()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(AddedCatalogJson, JsonSerializerOptionsProvider.Default)!;
        var bundle = new GitHubRelease { Name = "community", TagName = "community-1", Assets = catalog.Apps.Select(a => new Asset { FileName = a.File }).ToList() };
        var list = CommunityAppList.Expand(new[] { bundle }, catalog, requiresPartner: false);

        Assert.Equal(new DateOnly(2026, 12, 1), Named(list, "Fresh").Added);
        Assert.Null(Named(list, "Broken").Added);
        Assert.Null(Named(list, "Undated").Added);
        // A new variant does not make an old app new...
        Assert.Equal(new DateOnly(2026, 3, 10), Named(list, "Forks").Added);
        Assert.Equal(new DateOnly(2026, 11, 30), Named(list, "Forks").Assets.Single(a => a.Variant == "B").Added);
        // ...and neither does a dated variant of an app that was there before the dates were.
        Assert.Null(Named(list, "Mixed").Added);

        Assert.Equal(new[] { "Fresh", "Forks", "Broken", "Mixed", "Undated" }, CatalogAdded.Newest(list).Select(r => r.Name));

        var today = new DateOnly(2026, 12, 8);
        Assert.True(CatalogAdded.IsRecent(Named(list, "Fresh"), today));
        Assert.True(CatalogAdded.IsRecent(Named(list, "Fresh"), new DateOnly(2026, 12, 15)));
        Assert.False(CatalogAdded.IsRecent(Named(list, "Fresh"), new DateOnly(2026, 12, 16)));
        Assert.True(CatalogAdded.IsRecent(Named(list, "Fresh"), new DateOnly(2026, 11, 30)));
        Assert.False(CatalogAdded.IsRecent(Named(list, "Fresh"), new DateOnly(2026, 11, 29)));
        Assert.False(CatalogAdded.IsRecent(Named(list, "Forks"), today));
        Assert.False(CatalogAdded.IsRecent(Named(list, "Undated"), today));

        // The signed snapshot is this model written back out: the value passes through as written, and only when present.
        var json = JsonSerializer.Serialize(catalog, JsonSerializerOptionsProvider.Default);
        var back = JsonSerializer.Deserialize<CommunityCatalog>(json, JsonSerializerOptionsProvider.Default)!;
        Assert.Equal("2026-12-01", back.Apps[0].Added);
        Assert.Equal("last week", back.Apps[1].Added);
        Assert.Null(back.Apps[2].Added);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(json, "\"[aA]dded\"").Count);
    }

    // #1223: the pricing labels, alone, in a group, and with a value no version knows yet.
    private const string PricingCatalogJson = """
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "Air-Player.wgt", "name": "Air Player", "category": "streaming", "repo": "a/air", "flags": ["Paid"] },
            { "file": "KM-TV.wgt", "name": "KM TV", "category": "iptv", "repo": "a/km", "flags": ["closed-source", "freemium", "something-new"] },
            { "file": "Free.wgt", "name": "Free", "category": "other", "repo": "a/free" },
            { "file": "Tiers-Lite.wgt", "name": "Tiers", "group": "Tiers", "variant": "Lite", "category": "other", "repo": "a/tiers", "flags": ["freemium"] },
            { "file": "Tiers-Pro.wgt", "name": "Tiers", "group": "Tiers", "variant": "Pro", "category": "other", "repo": "a/tiers", "flags": ["paid", "closed-source"] },
            { "file": "Extras-A.wgt", "name": "Extras", "group": "Extras", "variant": "A", "category": "other", "repo": "a/extras" },
            { "file": "Extras-B.wgt", "name": "Extras", "group": "Extras", "variant": "B", "category": "other", "repo": "a/extras", "flags": ["freemium"] }
          ]
        }
        """;

    [Fact]
    public void PaidAndFreemium_AreParsed_AndAGroupWithAPaidFileIsPaid()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(PricingCatalogJson, JsonSerializerOptionsProvider.Default)!;
        var bundle = new GitHubRelease { Name = "community", TagName = "community-1", Assets = catalog.Apps.Select(a => new Asset { FileName = a.File }).ToList() };
        var list = CommunityAppList.Expand(new[] { bundle }, catalog, requiresPartner: false);

        var air = Named(list, "Air Player");
        Assert.True(air.IsPaid);
        Assert.False(air.IsFreemium);
        Assert.True(air.Assets[0].IsPaid);

        var km = Named(list, "KM TV");
        Assert.True(km.IsFreemium);
        Assert.False(km.IsPaid);
        Assert.True(km.IsClosedSource);

        var free = Named(list, "Free");
        Assert.False(free.IsPaid || free.IsFreemium);

        var tiers = Named(list, "Tiers");
        Assert.True(tiers.IsPaid);
        Assert.False(tiers.IsFreemium);
        Assert.True(tiers.Assets.Single(a => a.Variant == "Lite").IsFreemium);
        Assert.True(tiers.Assets.Single(a => a.Variant == "Pro").IsPaid);
        // With the closed-source (paid) file hidden, what is left is freemium.
        var open = tiers.WithoutClosedSourceVariants()!;
        Assert.False(open.IsPaid);
        Assert.True(open.IsFreemium);

        var extras = Named(list, "Extras");
        Assert.True(extras.IsFreemium);
        Assert.False(extras.IsPaid);
    }

    [Fact]
    public void ClosedSourceAndSelfUpdating_AreParsed_CaseInsensitively()
    {
        var list = ExpandFlags();

        Assert.True(Named(list, "APL Launcher").IsSelfUpdating);
        Assert.False(Named(list, "APL Launcher").IsClosedSource);
        Assert.True(Named(list, "Reelo").IsClosedSource);
        Assert.False(Named(list, "Reelo").IsSelfUpdating);
        Assert.True(Named(list, "Reelo").Assets[0].IsClosedSource);

        var plain = Named(list, "Plain");
        Assert.False(plain.IsClosedSource || plain.IsSelfUpdating || plain.IsRoot || plain.IsAdult);
    }

    [Fact]
    public void Flags_CombineWithRoot_AndAGroupTakesThemFromAnyFile()
    {
        var list = ExpandFlags();

        var vetro = Named(list, "Vetro");
        Assert.True(vetro.IsRoot);
        Assert.True(vetro.IsSelfUpdating);
        Assert.True(vetro.IsClosedSource);

        var mixed = Named(list, "Mixed");
        Assert.True(mixed.IsClosedSource);
        Assert.True(mixed.IsSelfUpdating);
        Assert.False(mixed.Assets.Single(a => a.Variant == "Open").IsClosedSource);
        Assert.True(mixed.Assets.Single(a => a.Variant == "Closed").IsClosedSource);
    }

    [Fact]
    public void Visible_ShowsEverything_WithClosedSourceOn()
    {
        var list = ExpandFlags();

        var visible = CommunityAppList.Visible(list, showAdult: false).ToList();

        Assert.Equal(list.Count, visible.Count);
        Assert.Equal(2, Named(visible, "Mixed").Assets.Count);
        Assert.Same(Named(list, "Mixed"), Named(visible, "Mixed"));
    }

    [Fact]
    public void Visible_WithClosedSourceOff_HidesClosedFiles_KeepsMixedGroups()
    {
        var list = ExpandFlags();

        var visible = CommunityAppList.Visible(list, showAdult: false, showClosedSource: false).ToList();

        // A closed single file is gone, and so is a group whose every file is closed.
        Assert.DoesNotContain(visible, r => r.Name == "Reelo");
        Assert.DoesNotContain(visible, r => r.Name == "Vetro");
        Assert.DoesNotContain(visible, r => r.Name == "Shut");
        // Open apps stay as they are.
        Assert.Same(Named(list, "Plain"), Named(visible, "Plain"));
        Assert.Same(Named(list, "APL Launcher"), Named(visible, "APL Launcher"));

        // The mixed group stays with only its open file, and loses the closed file's flags.
        var mixed = Named(visible, "Mixed");
        var open = Assert.Single(mixed.Assets);
        Assert.Equal("Open", open.Variant);
        Assert.False(mixed.IsClosedSource);
        Assert.False(mixed.IsSelfUpdating);
        Assert.False(mixed.HasVariants);
        // The catalog itself is untouched, and a re-filter hands out the same entry.
        Assert.Equal(2, Named(list, "Mixed").Assets.Count);
        Assert.Same(mixed, Named(CommunityAppList.Visible(list, showAdult: false, showClosedSource: false).ToList(), "Mixed"));
    }

    // Two forks folded into one app, as "PS Remote Play" was: different repositories, descriptions
    // and Tizen floors, and only one of them with a screenshot.
    private const string ForksJson = """
        {
          "schemaVersion": 1,
          "apps": [
            { "file": "Fork-A.wgt", "name": "Fork A", "group": "Remote Play", "variant": "alice", "category": "games", "repo": "alice/fork-a",
              "description": "The original." },
            { "file": "Fork-B.wgt", "name": "Fork B", "group": "Remote Play", "variant": "bob", "category": "games", "repo": "bob/fork-b",
              "description": "A fork with a new interface.", "preview_image": "https://example.org/b.png" },
            { "file": "Fork-B-Old.wgt", "name": "Fork B", "group": "Remote Play", "variant": "bob, older TVs", "category": "games", "repo": "bob/fork-b" },
            { "file": "Solo.wgt", "name": "Solo", "category": "games", "repo": "carol/solo", "description": "On its own.", "preview_image": "https://example.org/solo.png" }
          ]
        }
        """;

    private static List<GitHubRelease> ExpandForks()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(ForksJson, JsonSerializerOptionsProvider.Default)!;
        var bundle = new GitHubRelease
        {
            Name = "community",
            TagName = "community-1",
            Assets = catalog.Apps.Select(a => new Asset { FileName = a.File }).ToList(),
        };
        return CommunityAppList.Expand(new[] { bundle }, catalog, requiresPartner: false);
    }

    [Fact]
    public void AGroupOfForks_DescribesTheSelectedFile_NotTheFirst()
    {
        var group = Named(ExpandForks(), "Remote Play");
        var a = group.Assets.Single(x => x.FileName == "Fork-A.wgt");
        var b = group.Assets.Single(x => x.FileName == "Fork-B.wgt");

        Assert.Equal("The original.", VariantDetails.Description(group, a));
        Assert.Equal("alice", VariantDetails.Author(group, a));
        Assert.Equal("https://github.com/alice/fork-a", VariantDetails.SourceUrl(group, a));

        Assert.Equal("A fork with a new interface.", VariantDetails.Description(group, b));
        Assert.Equal("bob", VariantDetails.Author(group, b));
        Assert.Equal("https://github.com/bob/fork-b", VariantDetails.SourceUrl(group, b));
    }

    [Fact]
    public void AGroupOfForks_NeverShowsAnotherRepositorysScreenshot()
    {
        var group = Named(ExpandForks(), "Remote Play");
        var a = group.Assets.Single(x => x.FileName == "Fork-A.wgt");
        var b = group.Assets.Single(x => x.FileName == "Fork-B.wgt");

        // The entry itself still has one for the list row; the sheet of fork A does not borrow it.
        Assert.Equal("https://example.org/b.png", group.PreviewImage);
        Assert.Null(VariantDetails.PreviewImage(group, a));
        Assert.Null(CatalogPreviews.For(null, group, a));
        Assert.Equal("https://example.org/b.png", VariantDetails.PreviewImage(group, b));
        Assert.Equal("https://example.org/b.png", CatalogPreviews.For(null, group, b));
    }

    [Fact]
    public void AFileWithoutItsOwnDetails_TakesThoseOfItsOwnRepository()
    {
        var group = Named(ExpandForks(), "Remote Play");
        var old = group.Assets.Single(x => x.FileName == "Fork-B-Old.wgt");

        Assert.Equal("A fork with a new interface.", VariantDetails.Description(group, old));
        Assert.Equal("https://example.org/b.png", VariantDetails.PreviewImage(group, old));
    }

    [Fact]
    public void WithoutASelection_OrForASingleFile_TheEntrySpeaks()
    {
        var list = ExpandForks();
        var group = Named(list, "Remote Play");
        var solo = Named(list, "Solo");

        Assert.Equal(group.Description, VariantDetails.Description(group, null));
        Assert.Equal(group.PreviewImage, VariantDetails.PreviewImage(group, null));
        Assert.Equal(group.Author, VariantDetails.Author(group, null));

        Assert.Equal("On its own.", VariantDetails.Description(solo, solo.Assets[0]));
        Assert.Equal("https://example.org/solo.png", VariantDetails.PreviewImage(solo, solo.Assets[0]));
        Assert.Equal("carol", VariantDetails.Author(solo, solo.Assets[0]));
    }

    [Fact]
    public void ABetaOfAFork_KeepsThatForksDetails()
    {
        var group = Named(ExpandForks(), "Remote Play");
        var b = group.Assets.Single(x => x.FileName == "Fork-B.wgt");
        b.Beta = new Asset { FileName = "Fork-B.wgt", DownloadUrl = "https://example.org/b-beta.wgt", PackageVersion = "2.0.0" };

        var beta = BetaVersions.Pick(b, beta: true);

        Assert.True(beta.IsBeta);
        Assert.Equal("A fork with a new interface.", VariantDetails.Description(group, beta));
        Assert.Equal("bob", VariantDetails.Author(group, beta));
        Assert.Equal("https://example.org/b.png", VariantDetails.PreviewImage(group, beta));
    }

    [Fact]
    public void Search_FindsAGroupByTheAuthorOfOneOfItsForks()
    {
        var list = ExpandForks();

        var hits = CatalogGroups.Build(list, "bob", new HashSet<string>(), key => key).Single().Rows;

        Assert.Contains(hits, r => r.Name == "Remote Play");
        Assert.DoesNotContain(hits, r => r.Name == "Solo");
    }

    [Fact]
    public void TheIconOfAFork_IsItsOwn_OrNone()
    {
        var group = Named(ExpandForks(), "Remote Play");
        var a = group.Assets.Single(x => x.FileName == "Fork-A.wgt");
        var b = group.Assets.Single(x => x.FileName == "Fork-B.wgt");
        var old = group.Assets.Single(x => x.FileName == "Fork-B-Old.wgt");
        b.Icon = "https://apps2samsung.com/catalog/icons/" + new string('b', 64) + ".png";
        b.IconDigest = "sha256:" + new string('b', 64);

        Assert.Same(b, CatalogIcons.IconAssetOf(group));
        Assert.Null(CatalogIcons.IconAssetOf(group, a));
        Assert.Same(b, CatalogIcons.IconAssetOf(group, b));
        Assert.Same(b, CatalogIcons.IconAssetOf(group, old));
        Assert.Same(b, CatalogIcons.IconAssetOf(group, null));
    }
}
