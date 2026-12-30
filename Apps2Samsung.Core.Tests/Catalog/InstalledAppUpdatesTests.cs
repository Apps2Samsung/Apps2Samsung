using Apps2Samsung.Catalog;
using Apps2Samsung.Models;
using Apps2Samsung.Packaging;

namespace Apps2Samsung.Tests.Catalog;

// An app with several variants (Litefin) ships them all under one application id and one
// version, so the TV cannot say which it runs. The installed-variant store (#975) can.
public class InstalledAppUpdatesTests
{
    private const string AppId = "AprZAARz4r.Litefin";

    private static Asset File(string name, string version, string? variant) => new()
    {
        FileName = name,
        DownloadUrl = $"https://example.test/{name}",
        PackageVersion = version,
        AppId = AppId,
        Variant = variant,
    };

    private static GitHubRelease Litefin(string version) => new()
    {
        Name = "Litefin",
        TagName = $"v{version}",
        PublishedAt = "2026-11-01T00:00:00Z",
        HasVariants = true,
        Assets = new List<Asset>
        {
            File($"Litefin-{version}-Tizen-Normal.wgt", version, "Normal"),
            File($"Litefin-{version}-Tizen-Legacy.wgt", version, "Legacy"),
            File($"Litefin-{version}-Tizen-Modern.wgt", version, "Modern"),
        },
    };

    private static InstalledApp OnTv(string version) => new("Litefin", null, AppId, version, "2026-11-01", true);

    private static string Remembered(string ip, string variant, string version = "2.0.30") =>
        InstalledVariantStore.Set(null, new InstalledVariantRecord
        {
            TvIp = ip,
            AppId = AppId,
            CatalogApp = "Litefin",
            Variant = variant,
            PackageFile = $"Litefin-{version}-Tizen-{variant}.wgt",
        });

    [Fact]
    public void WithoutARecord_SameVersion_IsUpToDate_OnWhicheverFile()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.30") });

        Assert.NotNull(match);
        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.False(match.VariantRemembered);
    }

    [Fact]
    public void WithoutARecord_NewerCatalog_NamesTheFirstFile()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.31") });

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Equal("Litefin-2.0.31-Tizen-Normal.wgt", match.Asset.FileName);
        Assert.False(match.VariantRemembered);
    }

    [Fact]
    public void WithARecord_TheUpdateIsTheSameVariant()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.31") }, null, Remembered("192.168.1.8", "Legacy"), "192.168.1.8");

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Equal("Litefin-2.0.31-Tizen-Legacy.wgt", match.Asset.FileName);
        Assert.Equal("Legacy", match.Asset.Variant);
        Assert.True(match.VariantRemembered);
    }

    [Fact]
    public void WithARecord_SameVersion_IsUpToDate_OnThatVariant()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.30") }, null, Remembered("192.168.1.8", "Modern"), "192.168.1.8");

        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.Equal("Modern", match.Asset.Variant);
        Assert.True(match.VariantRemembered);
    }

    [Fact]
    public void ARecordForAnotherTv_DoesNotApply()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.31") }, null, Remembered("192.168.1.9", "Legacy"), "192.168.1.8");

        // One TV in the store, so its variant is the best guess for an unknown address (#975);
        // the flag still says it was remembered, not read off this TV.
        Assert.Equal("Legacy", match!.Asset.Variant);
        Assert.True(match.VariantRemembered);

        var two = InstalledVariantStore.Set(Remembered("192.168.1.9", "Legacy"), new InstalledVariantRecord
        {
            TvIp = "192.168.1.10", AppId = AppId, CatalogApp = "Litefin", Variant = "Modern", PackageFile = "Litefin-2.0.30-Tizen-Modern.wgt",
        });
        match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.31") }, null, two, "192.168.1.8");
        Assert.Equal("Normal", match!.Asset.Variant);
        Assert.False(match.VariantRemembered);
    }

    [Fact]
    public void ARecordedVariantTheCatalogDropped_FallsBackToTheCatalogsPick()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.31") }, null, Remembered("192.168.1.8", "Ultra"), "192.168.1.8");

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Equal("Normal", match.Asset.Variant);
        Assert.False(match.VariantRemembered);
    }

    [Fact]
    public void ARecordOfARenamedApp_MatchesByTheOriginalId()
    {
        // Installed under a new package id (#839): the TV lists New.Litefin, the record and the
        // catalog both carry the id the file was built with.
        var renames = PackageIdRenameStore.Set(null, new PackageIdRenameRecord
        {
            TvDuid = "DUID", OriginalPackageId = "AprZAARz4r", NewPackageId = "New", OriginalAppId = AppId, NewAppId = "New.Litefin",
        });
        var onTv = new InstalledApp("Litefin", null, "New.Litefin", "2.0.30", "2026-11-01", true);

        var match = InstalledAppUpdates.Find(onTv, new[] { Litefin("2.0.31") }, renames, Remembered("192.168.1.8", "Legacy"), "192.168.1.8");

        Assert.Equal("Legacy", match!.Asset.Variant);
        Assert.True(match.VariantRemembered);
    }

    // ---- updates only from the source the app came from (#1018) ----

    private static GitHubRelease FromRepository(string version, string repositoryId = "io.github.someone.tizen")
    {
        var release = Litefin(version);
        release.Source = new CatalogSource(CatalogSourceKind.Repository, "Someone's apps", repositoryId);
        return release;
    }

    private static string RememberedFrom(string source) =>
        InstalledVariantStore.Set(null, new InstalledVariantRecord
        {
            TvIp = "10.0.0.5",
            AppId = AppId,
            CatalogApp = "Litefin",
            Variant = "Normal",
            PackageFile = "Litefin-2.0.30-Tizen-Normal.wgt",
            Source = source,
        });

    [Fact]
    public void A_repository_never_offers_an_update_for_an_app_installed_from_elsewhere()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.30"), FromRepository("9.9.9") });

        Assert.NotNull(match);
        Assert.Equal(CatalogSourceKind.Official, match!.Release.Source.Kind);
        Assert.Equal(CatalogVersionState.UpToDate, match.State);
    }

    [Fact]
    public void Without_a_record_an_app_only_a_repository_offers_is_not_matched()
    {
        Assert.Null(InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { FromRepository("2.1.0") }));
    }

    [Fact]
    public void An_app_installed_from_a_repository_updates_from_that_repository_only()
    {
        var catalog = new[] { Litefin("3.0.0"), FromRepository("2.1.0"), FromRepository("5.0.0", "org.example.other") };

        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), catalog, installedVariantsJson: RememberedFrom("io.github.someone.tizen"), tvIp: "10.0.0.5");

        Assert.NotNull(match);
        Assert.Equal("io.github.someone.tizen", match!.Release.Source.RepositoryId);
        Assert.Equal("2.1.0", match.CatalogVersion);
        Assert.Equal(CatalogVersionState.UpdateAvailable, match.State);
    }

    [Fact]
    public void An_app_installed_from_the_official_catalog_ignores_a_newer_repository_copy()
    {
        var match = InstalledAppUpdates.Find(OnTv("2.0.30"), new[] { Litefin("2.0.30"), FromRepository("2.1.0") },
            installedVariantsJson: RememberedFrom("official"), tvIp: "10.0.0.5");

        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.Equal(CatalogSourceKind.Official, match.Release.Source.Kind);
    }
}

// Every Jellyfin build declares 0.1.0, so an installed Jellyfin is compared on the jellyfin-web
// version the catalog reads out of the file and the head wrote down at install (#1113).
public class InstalledJellyfinUpdatesTests
{
    private const string AppId = "AprZAARz4r.Jellyfin";
    private const string Tv = "192.168.1.8";

    private static Asset Build(string name, string webVersion) => new()
    {
        FileName = name,
        DownloadUrl = $"https://example.test/{name}",
        PackageVersion = "0.1.0",
        AppId = AppId,
        WebVersion = webVersion,
    };

    private static GitHubRelease[] Catalog(string release, string branch, string master = "13.0.0") => new[]
    {
        new GitHubRelease
        {
            Name = "Jellyfin",
            TagName = "2026-11-15-1045",
            PublishedAt = "2026-11-15T10:54:41Z",
            Assets = new List<Asset>
            {
                Build("Jellyfin.wgt", release),
                Build("Jellyfin-12.z.wgt", branch),
                Build("Jellyfin-master.wgt", master),
            },
        },
    };

    private static InstalledApp OnTv() => new("Jellyfin", null, AppId, "0.1.0", "2026-10-23", true);

    private static string Installed(string file, string? webVersion, string ip = Tv) =>
        InstalledVariantStore.Set(null, new InstalledVariantRecord
        {
            TvIp = ip,
            AppId = AppId,
            CatalogApp = "Jellyfin",
            PackageFile = file,
            WebVersion = webVersion,
        });

    [Fact]
    public void ANewerWebVersion_IsAnUpdate_OfTheFileTheTvHas()
    {
        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.5.0", "12.5.0"), null, Installed("Jellyfin-12.z.wgt", "12.4.0"), Tv);

        Assert.NotNull(match);
        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.True(match.HasUpdate);
        Assert.Equal("Jellyfin-12.z.wgt", match.Asset.FileName);
        Assert.Equal("12.5.0", match.CatalogVersion);
        Assert.Equal("12.4.0", match.InstalledVersion);
        Assert.False(match.InstalledVersionUnknown);
    }

    [Fact]
    public void TheSameWebVersion_IsUpToDate_HoweverOftenItWasRebuilt()
    {
        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.4.0", "12.4.0"), null, Installed("Jellyfin.wgt", "12.4.0"), Tv);

        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.False(match.HasUpdate);
    }

    [Fact]
    public void Master_StaysUpToDate_UntilItsVersionIsRaised()
    {
        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.5.0", "12.5.0"), null, Installed("Jellyfin-master.wgt", "13.0.0"), Tv);

        Assert.Equal("Jellyfin-master.wgt", match!.Asset.FileName);
        Assert.Equal(CatalogVersionState.UpToDate, match.State);
    }

    [Fact]
    public void WithoutARecord_TheInstalledVersionIsNotKnown_AndNothingIsOffered()
    {
        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.5.0", "12.5.0"), null, null, Tv);

        Assert.NotNull(match);
        Assert.Equal(CatalogVersionState.Unknown, match!.State);
        Assert.True(match.InstalledVersionUnknown);
        Assert.False(match.HasUpdate);
        Assert.Null(match.InstalledVersion);
    }

    [Fact]
    public void ARecordFromBeforeTheVersionWasKept_ReadsAsNotKnown()
    {
        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.5.0", "12.5.0"), null, Installed("Jellyfin.wgt", null), Tv);

        Assert.Equal(CatalogVersionState.Unknown, match!.State);
        Assert.True(match.InstalledVersionUnknown);
        Assert.Equal("Jellyfin.wgt", match.Asset.FileName);
        Assert.Equal("12.5.0", match.CatalogVersion);
    }

    [Fact]
    public void RecordsOfTwoOtherTvsThatDisagree_SayNothingAboutThisOne()
    {
        // One record under another address is taken for this TV's (it changed address), as the
        // store does for the variant; two that name different files are not.
        var records = InstalledVariantStore.Set(Installed("Jellyfin.wgt", "12.4.0", "192.168.1.9"), new InstalledVariantRecord
        {
            TvIp = "192.168.1.10", TvDuid = "OTHER", AppId = AppId, CatalogApp = "Jellyfin", PackageFile = "Jellyfin-12.z.wgt", WebVersion = "12.4.0",
        });

        var match = InstalledAppUpdates.Find(OnTv(), Catalog("12.5.0", "12.5.0"), null, records, Tv);

        Assert.Equal(CatalogVersionState.Unknown, match!.State);
        Assert.True(match.InstalledVersionUnknown);
    }

    [Fact]
    public void ACatalogWithoutWebVersions_ComparesOnTheManifestAsBefore()
    {
        var catalog = Catalog("12.5.0", "12.5.0");
        foreach (var asset in catalog[0].Assets)
            asset.WebVersion = null;

        var match = InstalledAppUpdates.Find(OnTv(), catalog, null, Installed("Jellyfin.wgt", "12.4.0"), Tv);

        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.False(match.InstalledVersionUnknown);
        Assert.Equal("0.1.0", match.CatalogVersion);
    }

    [Fact]
    public void TheRecordKeepsTheWebVersionAndTheConfiguredMark()
    {
        var json = InstalledVariantStore.Set(null, new InstalledVariantRecord
        {
            TvIp = Tv, AppId = AppId, PackageFile = "Jellyfin.wgt", WebVersion = "12.4.0", Configured = true,
        });

        var record = InstalledVariantStore.Find(json, Tv, AppId);

        Assert.Equal("12.4.0", record!.WebVersion);
        Assert.True(record.Configured);
        // A record of another app carries neither field.
        Assert.DoesNotContain("webVersion", InstalledVariantStore.Set(null, new InstalledVariantRecord { TvIp = Tv, AppId = "x.y", PackageFile = "x.wgt" }));
    }

    // #1252: the TizenTube group folds a fork that shares the original's application id with a
    // build from another repository that has its own id, and only that other build has an icon.
    [Fact]
    public void AnUpdateFromAGroupedFork_ShowsItsVariant_AndNeverAnotherRepositorysIcon()
    {
        var old = new Asset
        {
            FileName = "TizenTube-old-tizen.wgt", PackageVersion = "2.5.7", AppId = "TTIconT029.IconTest",
            Variant = "numbereleven-a · Old Tizen (2.4 and 3.0)", CatalogRepo = "numbereleven-a/TizenTube-old-tizen",
            Icon = "https://apps2samsung.com/catalog/icons/" + new string('a', 64) + ".png", IconDigest = "sha256:" + new string('a', 64),
        };
        var fork = new Asset
        {
            FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = "xvvl3S1TT1.TizenTubeStandalone",
            Variant = "whoisjayd · Tizen 6+", CatalogRepo = "whoisjayd/TizenTube",
        };
        var forkOld = new Asset
        {
            FileName = "TizenTubeOld.wgt", PackageVersion = "2.4.1", AppId = "xvvl3S1TT1.TizenTubeStandalone",
            Variant = "whoisjayd · Tizen 3 to 5.5", CatalogRepo = "whoisjayd/TizenTube",
        };
        var group = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.5.7", PublishedAt = "2026-12-19T00:00:00Z", HasVariants = true,
            Assets = new List<Asset> { old, fork, forkOld },
        };
        var onTv = new InstalledApp("TizenTube", null, "xvvl3S1TT1.TizenTubeStandalone", "2.1.1", "2026-11-01", true);

        var match = InstalledAppUpdates.Find(onTv, new[] { group });

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Same(fork, match.Asset);
        Assert.Equal("whoisjayd · Tizen 6+", match.VariantName);
        // The group's own icon is the other repository's; the row must not take it.
        Assert.Same(old, CatalogIcons.IconAssetOf(match.Release));
        Assert.Null(CatalogIcons.IconAssetOfInstalled(match.Release, match.Asset));
        // With its own icon, as the catalog has it today, that is the one.
        fork.Icon = "https://apps2samsung.com/catalog/icons/" + new string('f', 64) + ".png";
        fork.IconDigest = "sha256:" + new string('f', 64);
        Assert.Same(fork, CatalogIcons.IconAssetOfInstalled(match.Release, match.Asset));
    }

    // An app on the TV shows the icon of the file it has, in a group or not: here a build that is
    // not the app's default and has an icon of its own.
    [Fact]
    public void AnInstalledFilesOwnIcon_WinsOverTheAppsDefault()
    {
        Asset WithIcon(string name, char c) => new()
        {
            FileName = name,
            Icon = "https://apps2samsung.com/catalog/icons/" + new string(c, 64) + ".png", IconDigest = "sha256:" + new string(c, 64),
        };
        var main = WithIcon("Jellyfin.wgt", 'a');
        var other = WithIcon("Jellyfin-intros.wgt", 'b');
        var release = new GitHubRelease { Name = "App", Assets = new List<Asset> { main, other } };

        Assert.Same(main, CatalogIcons.IconAssetOf(release, other));
        Assert.Same(other, CatalogIcons.IconAssetOfInstalled(release, other));
    }

    // #1252, the cause: the original and the community group of its forks are both named
    // "TizenTube" and share the application id. The group is the newer catalog entry, and it used
    // to push the original out as if that were an old release of the same app, so a TV on the
    // original's current version was offered the fork.
    [Fact]
    public void TwoCatalogAppsWithOneName_AreNotReleasesOfEachOther()
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        var original = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.1.1", PublishedAt = "2026-09-13T18:48:04Z",
            SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.1", AppId = id },
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.1.1", AppId = id },
            },
        };
        var forks = new GitHubRelease
        {
            Name = "TizenTube", TagName = "community-1226", PublishedAt = "2026-12-19T00:00:00Z", HasVariants = true,
            SourceUrl = "https://github.com/numbereleven-a/TizenTube-old-tizen",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 6+" },
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 3 to 5.5" },
            },
        };

        var match = InstalledAppUpdates.Find(new InstalledApp("TizenTube", null, id, "2.1.1", "2026-11-01", true), new[] { forks, original });

        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.Same(original, match.Release);
        Assert.Null(match.VariantName);
    }

    // A tester's TV and settings, 2026-12-30. On 24 December the fork's TizenTubeOld.wgt went on under
    // the id derived for it, QPFjkXv25Y, and the rename was remembered. On 26 December the original
    // was installed again and, sharing the package id, went under that id too. The TV then lists the
    // original 2.1.1 under the fork's id, and it was offered the fork's 2.4.1.
    [Theory]
    [InlineData("2026-12-26T01:08:56+00:00", null, null, true)]                          // his records as they are: the original
    [InlineData("2026-12-23T00:00:00+00:00", null, null, false)]                         // written down before the rename: says nothing of this copy
    [InlineData("2026-12-26T01:08:56+00:00", "whoisjayd/TizenTube/TizenTubeOld.wgt", null, false)]   // a record that knows its file: the id is right
    [InlineData("2026-12-31T00:00:00+00:00", null, "2026-12-30T12:00:00+00:00", false)]  // installed after the record was left out: under another id
    [InlineData("2026-12-26T01:08:56+00:00", null, "2026-12-30T12:00:00+00:00", true)]   // left out later: the earlier install is still this copy
    public void TheOriginalUnderAForksDerivedId_IsReadFromWhatWasWrittenDown(string installedAt, string? renameKey, string? declinedAt, bool original)
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        const string onTvId = "QPFjkXv25Y.TizenTubeStandalone";
        var reisxd = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.1.1", PublishedAt = "2026-09-13T18:48:04Z",
            SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.1", AppId = id },
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.1.1", AppId = id },
            },
        };
        var forks = new GitHubRelease
        {
            Name = "TizenTube", TagName = "community-1402", PublishedAt = "2026-12-30T00:00:00Z", HasVariants = true,
            SourceUrl = "https://github.com/numbereleven-a/TizenTube-old-tizen",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 3 to 5.5", CatalogRepo = "whoisjayd/TizenTube" },
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 6+", CatalogRepo = "whoisjayd/TizenTube" },
            },
        };
        Assert.Equal("QPFjkXv25Y", Apps2Samsung.Install.PackageIdCollisions.DerivedId(Apps2Samsung.Install.PackageIdCollisions.CatalogKey(forks, forks.Assets[0])!));

        var renames = Apps2Samsung.Packaging.PackageIdRenameStore.Set(null, new Apps2Samsung.Packaging.PackageIdRenameRecord
        {
            TvDuid = "ZPCB2NS2NOFBY", OriginalPackageId = "xvvl3S1TT1", NewPackageId = "QPFjkXv25Y", OriginalAppId = id, NewAppId = onTvId,
            PackageFile = "TizenTubeOld.wgt", RenamedAtUtc = DateTimeOffset.Parse("2026-12-24T14:02:19+00:00"),
            CatalogKey = renameKey, DeclinedAtUtc = declinedAt is null ? null : DateTimeOffset.Parse(declinedAt),
        });
        var installs = Apps2Samsung.Packaging.InstalledVariantStore.Set(null, new Apps2Samsung.Packaging.InstalledVariantRecord
        {
            TvIp = "192.168.1.233", AppId = id, CatalogApp = "TizenTube", PackageFile = "TizenTubeCobalt.wgt", Source = "official",
            InstalledAtUtc = DateTimeOffset.Parse(installedAt),
        });

        var match = InstalledAppUpdates.Find(new InstalledApp("TizenTube", null, onTvId, "2.1.1", "2026-12-26", true),
            new[] { forks, reisxd }, renames, installs, "192.168.1.233");

        if (original)
        {
            Assert.Same(reisxd, match!.Release);
            Assert.Equal(CatalogVersionState.UpToDate, match.State);
            // And TV-Store, which has only the id to go by, is told which file it is and at which version.
            Assert.True(match.UnderAnotherFilesId);
            Assert.Equal(new Apps2Samsung.TvStore.TvStoreToldApp("QPFjkXv25Y", "reisxd/TizenTube/TizenTubeCobalt.wgt", "2.1.1"),
                Apps2Samsung.TvStore.TvStoreTold.For(new InstalledApp("TizenTube", null, onTvId, "2.1.1", "2026-12-26", true), match));

            // The fork installed over it since, from TV-Store: 2.4.1 is newer than the original ever was, so the id is right again.
            var later = InstalledAppUpdates.Find(new InstalledApp("TizenTube", null, onTvId, "2.4.1", "2026-12-31", true),
                new[] { forks, reisxd }, renames, installs, "192.168.1.233");
            Assert.Same(forks, later!.Release);
            Assert.False(later.UnderAnotherFilesId);
        }
        else
        {
            Assert.Same(forks, match!.Release);
            Assert.Equal(CatalogVersionState.UpdateAvailable, match.State);
            Assert.Null(Apps2Samsung.TvStore.TvStoreTold.For(new InstalledApp("TizenTube", null, onTvId, "2.1.1", "2026-12-26", true), match));
        }
    }

    // The same two apps, on a TV whose install was written down: the record says "TizenTube" and
    // "TizenTubeCobalt.wgt" with no variant label, which names the original's file and, by name
    // and file alone, the fork's too. A record without a label is of an app without variants.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RememberedInstallOfTheOriginal_IsNotMatchedToTheForkWithTheSameFileName(bool forksFirst)
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        var original = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.1.1", PublishedAt = "2026-09-13T18:48:04Z",
            SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.1", AppId = id },
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.1.1", AppId = id },
            },
        };
        var forks = new GitHubRelease
        {
            Name = "TizenTube", TagName = "community-1343", PublishedAt = "2026-12-27T17:58:01Z", HasVariants = true,
            SourceUrl = "https://github.com/numbereleven-a/TizenTube-old-tizen",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 3 to 5.5" },
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 6+" },
            },
        };
        var onTv = new InstalledApp("TizenTube", null, id, "2.1.1", "2026-12-26", true);
        var catalog = forksFirst ? new[] { forks, original } : new[] { original, forks };

        var fromOriginal = Apps2Samsung.Packaging.InstalledVariantStore.Set(null, new Apps2Samsung.Packaging.InstalledVariantRecord
        {
            TvIp = "192.168.1.233", AppId = id, CatalogApp = "TizenTube", PackageFile = "TizenTubeCobalt.wgt", Source = "official",
        });
        var match = InstalledAppUpdates.Find(onTv, catalog, null, fromOriginal, "192.168.1.233");
        Assert.Equal(CatalogVersionState.UpToDate, match!.State);
        Assert.Same(original, match.Release);
        Assert.True(match.VariantRemembered);

        // And the other way round: a TV that got the fork is offered the fork's file, not the original's.
        var fromFork = Apps2Samsung.Packaging.InstalledVariantStore.Set(null, new Apps2Samsung.Packaging.InstalledVariantRecord
        {
            TvIp = "192.168.1.233", AppId = id, CatalogApp = "TizenTube", Variant = "whoisjayd · Tizen 6+", PackageFile = "TizenTubeCobalt.wgt", Source = "official",
        });
        match = InstalledAppUpdates.Find(onTv, catalog, null, fromFork, "192.168.1.233");
        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Same(forks, match.Release);
        Assert.Equal("whoisjayd · Tizen 6+", match.VariantName);
    }

    // The same two apps with nothing written down (#1276): which one the TV has is read as TV-Store
    // reads it. A TV behind both has the original and is offered the original's update, not the
    // fork's higher version; a version only the fork can be is the fork; the catalog's order of the
    // two entries does not matter.
    [Theory]
    [InlineData("2.0.0", true, "reisxd", "2.1.1", CatalogVersionState.UpdateAvailable)]
    [InlineData("2.0.0", false, "reisxd", "2.1.1", CatalogVersionState.UpdateAvailable)]
    [InlineData("2.1.1", true, "reisxd", "2.1.1", CatalogVersionState.UpToDate)]
    [InlineData("2.2.0", true, "TizenTube-old-tizen", "2.4.1", CatalogVersionState.UpdateAvailable)]
    [InlineData("2.2.0", false, "TizenTube-old-tizen", "2.4.1", CatalogVersionState.UpdateAvailable)]
    [InlineData("2.4.1", false, "TizenTube-old-tizen", "2.4.1", CatalogVersionState.UpToDate)]
    public void WithoutARecord_TheOriginalAndItsForks_AreToldApartAsTvStoreDoes(string onTvVersion, bool forksFirst, string repo, string catalogVersion, CatalogVersionState state)
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        var original = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.1.1", PublishedAt = "2026-09-13T18:48:04Z",
            SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.1", AppId = id },
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.1.1", AppId = id },
            },
        };
        var forks = new GitHubRelease
        {
            Name = "TizenTube", TagName = "community-1364", PublishedAt = "2026-12-28T19:00:31Z", HasVariants = true,
            SourceUrl = "https://github.com/numbereleven-a/TizenTube-old-tizen",
            Assets = new List<Asset>
            {
                new() { FileName = "TizenTubeOld.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 3 to 5.5", CatalogRepo = "whoisjayd/TizenTube" },
                new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 6+", CatalogRepo = "whoisjayd/TizenTube" },
            },
        };
        var catalog = forksFirst ? new[] { forks, original } : new[] { original, forks };

        var match = InstalledAppUpdates.Find(new InstalledApp("TizenTube", null, id, onTvVersion, "2026-12-26", true), catalog);

        Assert.Contains(repo, match!.Release.SourceUrl);
        Assert.Equal(catalogVersion, match.CatalogVersion);
        Assert.Equal(state, match.State);
        Assert.False(match.VariantRemembered);
    }

    // Forks that are all in the community catalog stay one pool, as before: a TV behind every one of
    // them is offered an update, and the highest is named.
    [Fact]
    public void WithoutARecord_AppsOfOneKind_AreStillComparedTogether()
    {
        const string id = "MoonLight0.Moonlight";
        GitHubRelease Fork(string name, string version) => new()
        {
            Name = name, TagName = "community-1", PublishedAt = "2026-12-01T00:00:00Z", SourceUrl = "https://github.com/x/" + name,
            Assets = new List<Asset> { new() { FileName = name + ".wgt", PackageVersion = version, AppId = id, CatalogRepo = "x/" + name } },
        };

        var match = InstalledAppUpdates.Find(new InstalledApp("Moonlight", null, id, "1.0.0", "2026-11-01", true),
            new[] { Fork("MoonA", "1.2.0"), Fork("MoonB", "1.5.0"), Fork("MoonC", "1.3.0") });

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Equal("MoonB", match.Release.Name);
    }

    // "Show all versions": the older releases of one app still stand aside for its newest.
    [Fact]
    public void OlderReleasesOfTheSameApp_StillStandAside()
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        GitHubRelease Release(string version, string date) => new()
        {
            Name = "TizenTube", TagName = "v" + version, PublishedAt = date, SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset> { new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = version, AppId = id } },
        };

        var match = InstalledAppUpdates.Find(new InstalledApp("TizenTube", null, id, "2.0.0", "2026-11-01", true),
            new[] { Release("2.0.0", "2026-08-01T00:00:00Z"), Release("2.1.1", "2026-09-13T00:00:00Z") });

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Equal("2.1.1", match.CatalogVersion);
    }

    [Fact]
    public void AnAppWithOneFile_HasNoVariantName()
    {
        var solo = new GitHubRelease
        {
            Name = "Solo", TagName = "v2", PublishedAt = "2026-11-01T00:00:00Z",
            Assets = new List<Asset> { new() { FileName = "Solo.wgt", PackageVersion = "2.0.0", AppId = "SoloApp001.Solo", Variant = "Solo" } },
        };

        var match = InstalledAppUpdates.Find(new InstalledApp("Solo", null, "SoloApp001.Solo", "1.0.0", "2026-11-01", true), new[] { solo });

        Assert.Equal(CatalogVersionState.UpdateAvailable, match!.State);
        Assert.Null(match.VariantName);
    }
    // When this head installed exactly this catalog file on this TV: what an install is given so
    // it lands on the copy the TV has under another file's id (PackageIdPolicy.RecordedInstallUtc).
    [Fact]
    public void RecordedInstallOf_IsThisFileOnThisTv_AndNotAForksFileOfTheSameName()
    {
        const string id = "xvvl3S1TT1.TizenTubeStandalone";
        var original = new GitHubRelease
        {
            Name = "TizenTube", TagName = "v2.1.2", SourceUrl = "https://github.com/reisxd/TizenTube",
            Assets = new List<Asset> { new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.2", AppId = id } },
        };
        var forks = new GitHubRelease
        {
            Name = "TizenTube", TagName = "community-1402", HasVariants = true, SourceUrl = "https://github.com/numbereleven-a/TizenTube-old-tizen",
            Assets = new List<Asset> { new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.4.1", AppId = id, Variant = "whoisjayd · Tizen 6+", CatalogRepo = "whoisjayd/TizenTube" } },
        };
        var at = DateTimeOffset.Parse("2026-12-26T01:08:00+00:00");
        var installs = Apps2Samsung.Packaging.InstalledVariantStore.Set(null, new Apps2Samsung.Packaging.InstalledVariantRecord
        {
            TvIp = "192.168.1.233", TvDuid = "ZPCB2NS2NOFBY", AppId = id, CatalogApp = "TizenTube", PackageFile = "TizenTubeCobalt.wgt", Source = "official", InstalledAtUtc = at,
        });

        Assert.Equal(at, InstalledAppUpdates.RecordedInstallOf(original, original.Assets[0], installs, "192.168.1.233"));
        // The TV changed address: its DUID still names it.
        Assert.Equal(at, InstalledAppUpdates.RecordedInstallOf(original, original.Assets[0], installs, "192.168.1.9", "ZPCB2NS2NOFBY"));
        // The fork's file has the same name and id; the record has no variant label, the fork's app has variants.
        Assert.Null(InstalledAppUpdates.RecordedInstallOf(forks, forks.Assets[0], installs, "192.168.1.233"));
        // Another TV's record says nothing about this one.
        Assert.Null(InstalledAppUpdates.RecordedInstallOf(original, original.Assets[0], installs, "192.168.1.50"));
        Assert.Null(InstalledAppUpdates.RecordedInstallOf(original, original.Assets[0], null, "192.168.1.233"));
        Assert.Null(InstalledAppUpdates.RecordedInstallOf(null, null, installs, "192.168.1.233"));

        // A record from another source (a signed repository) is not the official catalog's file.
        var fromRepo = Apps2Samsung.Packaging.InstalledVariantStore.Set(null, new Apps2Samsung.Packaging.InstalledVariantRecord
        {
            TvIp = "192.168.1.233", AppId = id, CatalogApp = "TizenTube", PackageFile = "TizenTubeCobalt.wgt", Source = "repo-1", InstalledAtUtc = at,
        });
        Assert.Null(InstalledAppUpdates.RecordedInstallOf(original, original.Assets[0], fromRepo, "192.168.1.233"));
    }
}
