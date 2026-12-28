using Apps2Samsung.Packaging;

namespace Apps2Samsung.Tests.Packaging;

public class InstalledVariantStoreTests
{
    private static InstalledVariantRecord Record(string ip, string appId, string file, string? variant = null, string? duid = null, string? app = "Litefin") => new()
    {
        TvIp = ip,
        TvDuid = duid,
        AppId = appId,
        CatalogApp = app,
        Variant = variant,
        PackageFile = file,
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"a\":1}")]
    public void Read_NothingUsable_IsEmpty(string? json)
    {
        Assert.Empty(InstalledVariantStore.Read(json));
    }

    [Fact]
    public void Set_ReplacesTheRecordForTheSameTvAndApp()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Legacy.wgt", "Legacy"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal"));

        var records = InstalledVariantStore.Read(json);
        Assert.Equal(2, records.Count);
        Assert.Equal("Legacy", InstalledVariantStore.Find(json, "192.168.1.8", "Pkg.Litefin")!.Variant);
        Assert.Equal("Normal", InstalledVariantStore.Find(json, "192.168.1.9", "Pkg.Litefin")!.Variant);
    }

    [Fact]
    public void Set_WithoutAppIdOrFile_KeepsNothing()
    {
        Assert.Equal(string.Empty, InstalledVariantStore.Set(null, Record("192.168.1.8", "", "Litefin.wgt")));
        Assert.Equal(string.Empty, InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "")));
    }

    [Fact]
    public void Find_PrefersTheDuidOverTheAddress()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal", duid: "DUID-A"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Legacy.wgt", "Legacy", duid: "DUID-B"));

        // The TVs swapped addresses: the DUID says which is which.
        Assert.Equal("Legacy", InstalledVariantStore.Find(json, "192.168.1.8", "Pkg.Litefin", "DUID-B")!.Variant);
        Assert.Equal("Normal", InstalledVariantStore.Find(json, "192.168.1.9", "Pkg.Litefin", "DUID-A")!.Variant);
    }

    [Fact]
    public void Find_UnknownTv_TakesTheOneVariantEveryTvAgreesOn()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Litefin", "Litefin-2.0.29-Tizen-Normal.wgt", "Normal"));

        // A TV that changed address still gets its variant...
        Assert.Equal("Normal", InstalledVariantStore.Find(json, "192.168.1.50", "Pkg.Litefin")!.Variant);

        // ...unless the TVs disagree, when guessing would be wrong half the time.
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Legacy.wgt", "Legacy"));
        Assert.Null(InstalledVariantStore.Find(json, "192.168.1.50", "Pkg.Litefin"));
        Assert.Null(InstalledVariantStore.Find(json, "192.168.1.8", "Other.App"));
    }

    [Theory]
    [InlineData("Litefin-2.0.30-Tizen-Normal.wgt", "litefin-tizen-normal.wgt")]
    [InlineData("Litefin-2.0.31-Tizen-Normal.wgt", "litefin-tizen-normal.wgt")]
    [InlineData("Litefin-2.0.30-Tizen-Ultra-Legacy-NoService.wgt", "litefin-tizen-ultra-legacy-noservice.wgt")]
    [InlineData("Jellyfin.wgt", "jellyfin.wgt")]
    [InlineData("Moonlight_v1.2.3-beta.4_secondary.wgt", "moonlight_secondary.wgt")]
    [InlineData("TizenTube-Cobalt-5.0.tpk", "tizentube-cobalt.tpk")]
    [InlineData("", "")]
    public void Family_TakesTheVersionOut(string file, string family)
    {
        Assert.Equal(family, InstalledVariantStore.Family(file));
    }

    [Fact]
    public void IsSameVariant_ByLabelWhenBothHaveOne_ElseByFileFamily()
    {
        var labelled = Record("ip", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal");
        Assert.True(InstalledVariantStore.IsSameVariant(labelled, "Litefin-2.0.31-Tizen-Normal.wgt", "Normal"));
        Assert.False(InstalledVariantStore.IsSameVariant(labelled, "Litefin-2.0.31-Tizen-Legacy.wgt", "Legacy"));
        // A catalog that lost its labels: the file name still tells.
        Assert.True(InstalledVariantStore.IsSameVariant(labelled, "Litefin-2.0.31-Tizen-Normal.wgt", null));

        var unlabelled = Record("ip", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt");
        Assert.True(InstalledVariantStore.IsSameVariant(unlabelled, "Litefin-2.0.31-Tizen-Normal.wgt", "Normal"));
        Assert.False(InstalledVariantStore.IsSameVariant(unlabelled, "Litefin-2.0.31-Tizen-Legacy.wgt", "Legacy"));
        Assert.False(InstalledVariantStore.IsSameVariant(unlabelled, null, null));
    }

    // ---- Forgetting records of apps that are gone (#1280) ----

    private static string Rename(string duid, string originalApp, string newApp) =>
        PackageIdRenameStore.Write(new List<PackageIdRenameRecord>
        {
            new()
            {
                TvDuid = duid,
                OriginalPackageId = originalApp[..originalApp.IndexOf('.')],
                NewPackageId = newApp[..newApp.IndexOf('.')],
                OriginalAppId = originalApp,
                NewAppId = newApp,
            },
        });

    [Fact]
    public void Remove_DropsOnlyThatTvAndApp()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.8", "Pkg.Other", "Other-1.0.wgt"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Legacy.wgt", "Legacy"));

        var after = InstalledVariantStore.Remove(json, "192.168.1.8", "pkg.litefin");

        var left = InstalledVariantStore.Read(after);
        Assert.Equal(2, left.Count);
        Assert.DoesNotContain(left, r => r.TvIp == "192.168.1.8" && r.AppId == "Pkg.Litefin");
        // Nothing to drop: the very same string, so a head need not write its settings.
        Assert.Same(after, InstalledVariantStore.Remove(after, "192.168.1.8", "Pkg.Litefin"));
        Assert.Same(after, InstalledVariantStore.Remove(after, "192.168.1.8", null));
    }

    [Fact]
    public void Remove_TheLastRecord_LeavesAnEmptyString()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt"));
        Assert.Equal(string.Empty, InstalledVariantStore.Remove(json, "192.168.1.8", "Pkg.Litefin"));
    }

    [Fact]
    public void Forget_ARenamedApp_DropsTheRecordUnderItsOwnId()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal", duid: "TV1"));
        var renames = Rename("TV1", "Pkg.Litefin", "ln9ooxgrYz.Litefin");

        // The TV lists the app under the id it was installed with; the record has the catalog's.
        Assert.Equal(json, InstalledVariantStore.Forget(json, null, "192.168.1.8", "ln9ooxgrYz.Litefin"));
        Assert.Equal(string.Empty, InstalledVariantStore.Forget(json, renames, "192.168.1.8", "ln9ooxgrYz.Litefin"));
    }

    [Fact]
    public void Prune_DropsThisTvsRecordsOfAppsThatAreGone()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt", "Normal", duid: "TV1"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.8", "Pkg.Gone", "Gone-1.0.wgt", duid: "TV1", app: "Gone"));
        json = InstalledVariantStore.Set(json, Record("192.168.1.8", "Pkg.Renamed", "Renamed-1.0.wgt", duid: "TV1", app: "Renamed"));
        // Written when the TV had another address: the DUID still says it is this TV.
        json = InstalledVariantStore.Set(json, Record("192.168.1.20", "Pkg.OldAddress", "Old-1.0.wgt", duid: "TV1", app: "Old"));
        // Another TV: not this run's business, whatever is on it.
        json = InstalledVariantStore.Set(json, Record("192.168.1.9", "Pkg.Gone", "Gone-1.0.wgt", duid: "TV2", app: "Gone"));
        var renames = Rename("TV1", "Pkg.Renamed", "Zz9.Renamed");

        var after = InstalledVariantStore.Prune(json, renames, "192.168.1.8", "TV1",
            new[] { "pkg.litefin", "Zz9.Renamed", "org.tizen.browser" }, out var removed);

        Assert.Equal(new[] { "Pkg.Gone", "Pkg.OldAddress" }, removed.Select(r => r.AppId).OrderBy(x => x));
        var left = InstalledVariantStore.Read(after);
        Assert.Equal(3, left.Count);
        Assert.Contains(left, r => r.AppId == "Pkg.Litefin");
        Assert.Contains(left, r => r.AppId == "Pkg.Renamed");
        Assert.Contains(left, r => r.AppId == "Pkg.Gone" && r.TvDuid == "TV2");
    }

    [Fact]
    public void Prune_NothingGone_GivesTheSameStringBack()
    {
        var json = InstalledVariantStore.Set(null, Record("192.168.1.8", "Pkg.Litefin", "Litefin-2.0.30-Tizen-Normal.wgt"));

        Assert.Same(json, InstalledVariantStore.Prune(json, null, "192.168.1.8", null, new[] { "Pkg.Litefin" }, out var removed));
        Assert.Empty(removed);
    }
}
