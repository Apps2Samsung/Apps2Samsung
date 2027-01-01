using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Catalog;

/// <summary>Beta versions of catalog apps (#1191): where a beta comes from, and when a TV follows it.</summary>
public class BetaVersionsTests
{
    private static Asset File(string name, string? version = null, string url = "https://example.org/stable") =>
        new() { FileName = name, DownloadUrl = url, PackageVersion = version, AppId = "abc.Overscan", PackageId = "abc" };

    [Theory]
    [InlineData("Overscan.wgt.beta", true)]
    [InlineData("Tailscale.TPK.BETA", true)]
    [InlineData("Overscan.wgt", false)]
    [InlineData("Overscan.beta.wgt", false)]
    [InlineData("notes.beta", false)]
    [InlineData(null, false)]
    public void Knows_a_bundle_beta_file(string? name, bool expected) => Assert.Equal(expected, BetaVersions.IsBetaFile(name));

    [Fact]
    public void A_bundle_file_gets_its_beta_from_the_catalog_block()
    {
        var release = new GitHubRelease
        {
            TagName = "bundle-1",
            Assets = { File("Overscan.wgt"), File("Other.wgt") },
            BetaAssets = new List<Asset> { new() { FileName = "Overscan.wgt.beta", DownloadUrl = "https://example.org/beta", Size = 42 } },
        };
        var catalog = new CommunityCatalog
        {
            Apps =
            {
                new CommunityCatalogEntry
                {
                    File = "Overscan.wgt", Name = "Overscan", Version = "1.4.2", AppId = "abc.Overscan", PackageId = "abc",
                    Beta = new CommunityCatalogBeta { File = "Overscan.wgt.beta", Sha256 = "AB12", Version = "1.5.0" },
                },
                new CommunityCatalogEntry { File = "Other.wgt", Name = "Other", Version = "1.0.0" },
            },
        };

        var apps = CommunityAppList.Expand(new[] { release }, catalog, requiresPartner: false);

        var overscan = apps.Single(a => a.Name == "Overscan").Assets.Single();
        Assert.Equal("1.4.2", overscan.PackageVersion);
        Assert.Equal("Overscan.wgt", overscan.Beta!.FileName);
        Assert.Equal("https://example.org/beta", overscan.Beta.DownloadUrl);
        Assert.Equal("sha256:AB12", overscan.Beta.Digest);
        Assert.Equal("1.5.0", overscan.Beta.PackageVersion);
        Assert.Equal("abc", overscan.Beta.PackageId);
        Assert.Equal("1.5.0", BetaVersions.Label(apps.Single(a => a.Name == "Overscan")));
        Assert.Null(apps.Single(a => a.Name == "Other").Assets.Single().Beta);
        Assert.Equal(2, apps.Count);
    }

    [Theory]
    [InlineData("Other.wgt.beta")]      // another app's file
    [InlineData("https://evil.example/x.wgt")]
    [InlineData("Overscan.wgt")]
    public void A_block_that_points_elsewhere_is_ignored(string file)
    {
        var betas = new List<Asset> { new() { FileName = file, DownloadUrl = "https://example.org/beta" } };
        Assert.Null(BetaVersions.FromBundle(File("Overscan.wgt"), new CommunityCatalogBeta { File = file }, betas));
    }

    [Fact]
    public void A_block_without_its_file_in_the_release_is_ignored()
    {
        Assert.Null(BetaVersions.FromBundle(File("Overscan.wgt"), new CommunityCatalogBeta { File = "Overscan.wgt.beta" }, new List<Asset>()));
        Assert.Null(BetaVersions.FromBundle(File("Overscan.wgt"), new CommunityCatalogBeta { File = "Overscan.wgt.beta" }, null));
    }

    private static GitHubRelease Release(string tag, string published, bool prerelease, params string[] files) => new()
    {
        TagName = tag, PublishedAt = published, Prerelease = prerelease,
        Assets = files.Select(f => File(f, url: $"https://example.org/{tag}/{f}")).ToList(),
    };

    [Fact]
    public void A_newer_prerelease_becomes_the_beta_of_the_stable_release()
    {
        var list = new List<GitHubRelease>
        {
            Release("v2.2.0-rc1", "2026-11-20T00:00:00Z", true, "Moonfin.wgt"),
            Release("v2.1.0", "2026-11-01T00:00:00Z", false, "Moonfin.wgt", "Moonfin-old.wgt"),
            Release("v2.1.0-rc1", "2026-10-20T00:00:00Z", true, "Moonfin.wgt"),
            Release("v2.0.0", "2026-09-01T00:00:00Z", false, "Moonfin.wgt"),
        };

        var result = BetaVersions.SplitPrereleases(list);

        Assert.Equal(new[] { "v2.1.0", "v2.0.0" }, result.Select(r => r.TagName).ToArray());
        var asset = result[0].Assets[0];
        Assert.Equal("https://example.org/v2.2.0-rc1/Moonfin.wgt", asset.Beta!.DownloadUrl);
        Assert.Equal("Moonfin.wgt", asset.Beta.FileName);
        Assert.Equal("v2.2.0-rc1", BetaVersions.Label(asset));
        Assert.Null(result[0].Assets[1].Beta);
        Assert.Null(result[1].Assets[0].Beta);
    }

    [Fact]
    public void A_prerelease_the_stable_release_overtook_is_no_beta()
    {
        var result = BetaVersions.SplitPrereleases(new List<GitHubRelease>
        {
            Release("v2.1.0", "2026-11-01T00:00:00Z", false, "Moonfin.wgt"),
            Release("v2.1.0-rc1", "2026-10-20T00:00:00Z", true, "Moonfin.wgt"),
        });
        Assert.Single(result);
        Assert.Null(result[0].Assets[0].Beta);
    }

    [Fact]
    public void A_provider_with_only_prereleases_keeps_them_as_its_versions()
    {
        var list = new List<GitHubRelease>
        {
            Release("nightly-2", "2026-11-02T00:00:00Z", true, "App.wgt"),
            Release("nightly-1", "2026-11-01T00:00:00Z", true, "App.wgt"),
        };
        Assert.Same(list, BetaVersions.SplitPrereleases(list));
        Assert.Null(list[0].Assets[0].Beta);
    }

    [Fact]
    public void Pick_takes_the_beta_only_when_asked()
    {
        var asset = File("Overscan.wgt", "1.4.2");
        asset.Variant = "Tizen 8";
        asset.Beta = new Asset { FileName = "Overscan.wgt", DownloadUrl = "https://example.org/beta", PackageVersion = "1.5.0", Digest = "sha256:ab" };

        Assert.Same(asset, BetaVersions.Pick(asset, beta: false));
        var beta = BetaVersions.Pick(asset, beta: true);
        Assert.Equal("https://example.org/beta", beta.DownloadUrl);
        Assert.Equal("1.5.0", beta.PackageVersion);
        Assert.Equal("sha256:ab", beta.Digest);
        Assert.Equal("Tizen 8", beta.Variant);
        Assert.Equal("abc.Overscan", beta.AppId);

        var plain = File("Other.wgt", "1.0.0");
        Assert.Same(plain, BetaVersions.Pick(plain, beta: true));
    }

    [Theory]
    [InlineData("1.5.0", "1.4.2", "1.5.0", true)]            // the beta itself
    [InlineData("1.4.9", "1.4.2", "1.5.0", true)]            // an earlier beta, ahead of stable
    [InlineData("1.4.2", "1.4.2", "1.5.0", false)]           // on stable: never offered the beta
    [InlineData("1.3.0", "1.4.2", "1.5.0", false)]           // behind stable: the stable update
    [InlineData("1.5.0-beta.3", "1.4.2", "1.5.0-beta.3", true)]
    [InlineData("1.5.0-beta.2", "1.4.2", "1.5.0-beta.3", false)] // cannot be ordered: nothing is claimed
    [InlineData("1.4.2", "1.4.2", "1.4.2", false)]           // the developer did not raise the version
    [InlineData(null, "1.4.2", "1.5.0", false)]
    public void Tells_whether_the_tv_follows_the_beta(string? installed, string stable, string beta, bool expected)
    {
        var asset = File("Overscan.wgt", stable);
        asset.Beta = new Asset { FileName = "Overscan.wgt", PackageVersion = beta };
        Assert.Equal(expected, BetaVersions.OnBeta(asset, installed));
    }

    [Theory]
    [InlineData("1.4.9", false, CatalogVersionState.UpToDate, false, "1.4.2")]       // setting off: as before
    [InlineData("1.4.9", true, CatalogVersionState.UpdateAvailable, true, "1.5.0")]  // on an earlier beta: the next beta
    [InlineData("1.5.0", true, CatalogVersionState.UpToDate, true, "1.5.0")]
    [InlineData("1.4.2", true, CatalogVersionState.UpToDate, false, "1.4.2")]        // on stable: no beta offered
    [InlineData("1.3.0", true, CatalogVersionState.UpdateAvailable, false, "1.4.2")]
    public void The_update_check_follows_the_installed_channel(string installed, bool setting, CatalogVersionState state, bool onBeta, string comparedWith)
    {
        var asset = File("Overscan.wgt", "1.4.2");
        asset.Beta = new Asset { FileName = "Overscan.wgt", PackageVersion = "1.5.0" };
        var catalog = new[] { new GitHubRelease { Name = "Overscan", Assets = { asset } } };
        var app = new InstalledApp("Overscan", null, "abc.Overscan", installed, "2026-11-01", true);

        var match = InstalledAppUpdates.Find(app, catalog, betaVersions: setting);

        Assert.Equal(state, match!.State);
        Assert.Equal(onBeta, match.OnBeta);
        Assert.Equal(comparedWith, match.CatalogVersion);
    }

    [Fact]
    public void A_repository_beta_goes_to_the_stable_file_with_the_same_package_id()
    {
        var stable = new GitHubRelease
        {
            TagName = "v1.2.0",
            Assets =
            {
                new Asset { FileName = "Player.wgt", DownloadUrl = "https://example.org/s/Player.wgt", PackageId = "pkgPlayer", PackageVersion = "1.2.0" },
                new Asset { FileName = "Remote.wgt", DownloadUrl = "https://example.org/s/Remote.wgt", PackageId = "pkgRemote", PackageVersion = "1.2.0" },
            },
        };
        var beta = new GitHubRelease
        {
            TagName = "v1.3.0-beta.1",
            Assets =
            {
                // Another file name, the same package: it is still Player's beta.
                new Asset { FileName = "Player-beta.wgt", DownloadUrl = "https://example.org/b/Player-beta.wgt", PackageId = "pkgPlayer", PackageVersion = "1.3.0", Digest = "sha256:ab" },
                // The same file name, another package: not Remote's beta.
                new Asset { FileName = "Remote.wgt", DownloadUrl = "https://example.org/b/Remote.wgt", PackageId = "pkgOther", PackageVersion = "9.0.0" },
            },
        };

        BetaVersions.Attach(stable, beta);

        var player = stable.Assets[0].Beta!;
        Assert.Equal("Player.wgt", player.FileName);
        Assert.Equal("https://example.org/b/Player-beta.wgt", player.DownloadUrl);
        Assert.Equal("1.3.0", player.PackageVersion);
        Assert.Equal("sha256:ab", player.Digest);
        Assert.Equal("v1.3.0-beta.1", player.ReleaseTag);
        Assert.Null(stable.Assets[1].Beta);
    }

    [Fact]
    public void A_repository_file_may_carry_a_beta_release_and_it_is_held_to_the_release_rules()
    {
        var text = System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Catalog", "Repositories", "Fixtures", "valid.signed"));
        var payload = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(text[(text.IndexOf('\n') + 1)..])!;
        var provider = payload["providers"]![0]!.AsObject();
        Assert.Null(Apps2Samsung.Catalog.Repositories.RepositorySchema.Check(payload));

        var beta = provider["releases"]![0]!.DeepClone().AsObject();
        beta["tag_name"] = "v9.9.9-beta.1";
        provider["beta"] = beta;
        Assert.Null(Apps2Samsung.Catalog.Repositories.RepositorySchema.Check(payload));

        beta["assets"]![0]!["browser_download_url"] = "http://example.org/not-https.wgt";
        Assert.NotNull(Apps2Samsung.Catalog.Repositories.RepositorySchema.Check(payload));

        provider["beta"] = "v9.9.9";
        Assert.NotNull(Apps2Samsung.Catalog.Repositories.RepositorySchema.Check(payload));
    }

    [Theory]
    [InlineData("Moonfin_Tizen_Oblong_v3.1.1.wgt", "Moonfin_Tizen_Oblong_v3.2.0-beta.1.wgt")]
    [InlineData("Litefin-2.10.0-Tizen-Legacy.wgt", "Litefin-2.11.0-Tizen-Legacy.wgt")]
    [InlineData("Jellyfin-AVPlay-SmartHub-Oblonged-2026-11-29-0547.wgt", "Jellyfin-AVPlay-SmartHub-Oblonged-2026-12-01-0100.wgt")]
    [InlineData("App-1.2.wgt", "App-1.3rc1.wgt")]
    public void A_version_in_the_file_name_does_not_hide_the_beta(string stableName, string betaName)
    {
        Assert.Equal(BetaVersions.NameWithoutVersion(stableName), BetaVersions.NameWithoutVersion(betaName));
        var stable = new GitHubRelease { TagName = "s", Assets = { new Asset { FileName = stableName, DownloadUrl = "https://example.org/s" } } };
        var beta = new GitHubRelease { TagName = "b", Assets = { new Asset { FileName = betaName, DownloadUrl = "https://example.org/b" } } };

        BetaVersions.Attach(stable, beta);

        Assert.Equal("https://example.org/b", stable.Assets[0].Beta!.DownloadUrl);
        Assert.Equal(stableName, stable.Assets[0].Beta!.FileName);
    }

    [Fact]
    public void Variants_with_a_version_in_their_names_each_get_their_own_beta()
    {
        string[] kinds = { "Legacy", "Oblong", "Regular" };
        var stable = new GitHubRelease { TagName = "3.1.1", Assets = kinds.Select(k => new Asset { FileName = $"Moonfin_Tizen_{k}_v3.1.1.wgt", DownloadUrl = $"https://example.org/s/{k}" }).ToList() };
        // No Legacy build in the beta: that variant simply has none.
        var beta = new GitHubRelease { TagName = "3.2.0-beta.1", Assets = kinds.Skip(1).Reverse().Select(k => new Asset { FileName = $"Moonfin_Tizen_{k}_v3.2.0-beta.1.wgt", DownloadUrl = $"https://example.org/b/{k}" }).ToList() };

        BetaVersions.Attach(stable, beta);

        Assert.Null(stable.Assets[0].Beta);
        Assert.Equal("https://example.org/b/Oblong", stable.Assets[1].Beta!.DownloadUrl);
        Assert.Equal("https://example.org/b/Regular", stable.Assets[2].Beta!.DownloadUrl);
    }

    [Fact]
    public void Names_that_differ_in_more_than_the_version_are_not_matched()
    {
        Assert.NotEqual(BetaVersions.NameWithoutVersion("Litefin-2.10.0-Tizen-Legacy.wgt"), BetaVersions.NameWithoutVersion("Litefin-2.10.0-Tizen-Modern.wgt"));
        // "Tizen8" is not a version: a digit glued to a word stays.
        Assert.NotEqual(BetaVersions.NameWithoutVersion("App-Tizen8.wgt"), BetaVersions.NameWithoutVersion("App-Tizen9.wgt"));
        var stable = new GitHubRelease { Assets = { new Asset { FileName = "Player.wgt", DownloadUrl = "https://example.org/s" } } };
        var beta = new GitHubRelease { Assets = { new Asset { FileName = "Remote.wgt", DownloadUrl = "https://example.org/b" } } };
        BetaVersions.Attach(stable, beta);
        Assert.Null(stable.Assets[0].Beta);
    }

    [Fact]
    public void A_row_gets_its_beta_tag_only_with_the_setting_on()
    {
        var asset = File("Overscan.wgt", "1.4.2");
        asset.Beta = new Asset { FileName = "Overscan.wgt", PackageVersion = "1.5.0" };
        var release = new GitHubRelease { Name = "Overscan", Assets = { asset } };
        string L(string key) => key == "lblBetaLabel" ? "Beta {0}" : key;

        Assert.Empty(Apps2Samsung.Design.CatalogTags.For(release, null, L));
        var tag = Assert.Single(Apps2Samsung.Design.CatalogTags.For(release, null, L, betaVersions: true));
        Assert.Equal("Beta 1.5.0", tag.Text);
        Assert.False(tag.IsWarning);
        Assert.Empty(Apps2Samsung.Design.CatalogTags.For(new GitHubRelease { Name = "Other", Assets = { File("Other.wgt", "1.0") } }, null, L, betaVersions: true));
    }

    [Fact]
    public void An_update_installs_the_beta_only_for_a_tv_on_the_beta()
    {
        var asset = File("Overscan.wgt", "1.4.2");
        asset.Beta = new Asset { FileName = "Overscan.wgt", PackageVersion = "1.5.0", DownloadUrl = "https://example.org/beta" };
        var release = new GitHubRelease { Name = "Overscan", Assets = { asset } };

        var onBeta = BetaVersions.UpdateAsset(new CatalogMatch(release, asset, CatalogVersionState.UpdateAvailable, OnBeta: true));
        Assert.True(onBeta.IsBeta);
        Assert.Equal("https://example.org/beta", onBeta.DownloadUrl);
        Assert.Same(asset, BetaVersions.UpdateAsset(new CatalogMatch(release, asset, CatalogVersionState.UpdateAvailable)));

        // The row a head lists for a beta starts with what the head calls it.
        onBeta.BetaRowLabel = "Beta 1.5.0";
        Assert.StartsWith("Beta 1.5.0: Overscan.wgt", onBeta.LongDisplayText);
        Assert.StartsWith("Overscan.wgt", asset.LongDisplayText);
    }

    [Fact]
    public void The_snapshot_carries_betas_through()
    {
        var asset = File("Moonfin.wgt", "2.1.0");
        asset.Beta = new Asset { FileName = "Moonfin.wgt", DownloadUrl = "https://example.org/b", ReleaseTag = "v2.2.0-rc1" };
        var provider = new ResolvedProvider
        {
            Releases =
            {
                new GitHubRelease
                {
                    TagName = "v2.1.0", Assets = { asset },
                    BetaAssets = new List<Asset> { new() { FileName = "X.wgt.beta", DownloadUrl = "https://example.org/x" } },
                },
            },
            Catalog = new CommunityCatalog { Apps = { new CommunityCatalogEntry { File = "X.wgt", Beta = new CommunityCatalogBeta { File = "X.wgt.beta", Sha256 = "ab", Version = "2" } } } },
        };

        var json = JsonSerializer.Serialize(new ResolvedCatalog { Providers = { provider } }, JsonSerializerOptionsProvider.Indented);
        var back = ResolvedCatalogService.Parse(json)!.Providers[0];
        var copy = ResolvedCatalogService.CopyReleases(back, 1)[0];

        Assert.Equal("v2.2.0-rc1", copy.Assets[0].Beta!.ReleaseTag);
        Assert.Equal("X.wgt.beta", copy.BetaAssets!.Single().FileName);
        Assert.Equal("X.wgt.beta", back.Catalog!.Apps[0].Beta!.File);
        Assert.Equal("ab", back.Catalog.Apps[0].Beta!.Sha256);

        // A file without a beta writes no key at all, so today's snapshot stays byte for byte what it was.
        var plain = JsonSerializer.Serialize(new GitHubRelease { Assets = { File("A.wgt") } }, JsonSerializerOptionsProvider.Default);
        Assert.DoesNotContain("beta", plain.Replace("\"prerelease\"", ""));
    }
}
