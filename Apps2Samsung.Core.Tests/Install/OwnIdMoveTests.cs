using Apps2Samsung.Catalog;
using Apps2Samsung.Install;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Install;

// "Move to its own package id" (#1276): which app can be moved, and when the old copy may go.
public sealed class OwnIdMoveTests
{
    private const string OwnAppId = "xvvl3S1TT1.TizenTubeStandalone";
    private const string OldAppId = "QPFjkXv25Y.TizenTubeStandalone";

    private static readonly GitHubRelease Release = new()
    {
        Name = "TizenTube", TagName = "v2.1.1", SourceUrl = "https://github.com/reisxd/TizenTube",
        Assets = new List<Asset> { new() { FileName = "TizenTubeCobalt.wgt", PackageVersion = "2.1.1", AppId = OwnAppId } },
    };

    private static InstalledApp App(string id, string version = "2.1.1") => new("TizenTube", null, id, version, "2026-12-26", true);

    private static CatalogMatch Match(bool misplaced) =>
        new(Release, Release.Assets[0], CatalogVersionState.UpToDate, VariantRemembered: true, UnderAnotherFilesId: misplaced);

    [Fact]
    public void AnAppUnderAnotherFilesId_CanBeMovedToItsOwn()
    {
        var app = App(OldAppId);
        var plan = OwnIdMove.For(app, Match(misplaced: true), new[] { app, App("org.tizen.browser") });

        Assert.NotNull(plan);
        Assert.Equal(OldAppId, plan!.OldAppId);
        Assert.Equal(OwnAppId, plan.OwnAppId);
        Assert.Same(Release.Assets[0], plan.Asset);
    }

    [Fact]
    public void NoMove_WhenTheAppIsWhereItBelongs_OrItsOwnIdIsTaken_OrTheListIsUnknown()
    {
        var app = App(OldAppId);
        // Under an id of its own making (a rename the user asked for, or TV-Store's): not this case.
        Assert.Null(OwnIdMove.For(app, Match(misplaced: false), new[] { app }));
        Assert.Null(OwnIdMove.For(App(OwnAppId), Match(misplaced: true), new[] { App(OwnAppId) }));
        // Another app holds the package's own id: the install would go over that one.
        Assert.Null(OwnIdMove.For(app, Match(misplaced: true), new[] { app, App("xvvl3S1TT1.Other") }));
        Assert.Null(OwnIdMove.For(app, Match(misplaced: true), null));
        Assert.Null(OwnIdMove.For(app, null, new[] { app }));
        Assert.Null(OwnIdMove.For(null, Match(misplaced: true), new[] { app }));
    }

    [Fact]
    public void TheOldCopyGoes_OnlyOnceTheTvListsTheAppUnderItsOwnId()
    {
        var app = App(OldAppId);
        var plan = OwnIdMove.For(app, Match(misplaced: true), new[] { app })!;

        Assert.True(OwnIdMove.Landed(plan, new[] { app, App(OwnAppId) }));
        Assert.False(OwnIdMove.Landed(plan, new[] { app }));
        Assert.False(OwnIdMove.Landed(plan, null));
    }

    [Theory]
    [InlineData("QPFjkXv25Y.TizenTubeStandalone", "QPFjkXv25Y")]
    [InlineData("org.tizen.netflix-app", "org")]
    [InlineData("nodots", "nodots")]
    [InlineData(null, "")]
    public void PackageOf_IsThePartBeforeTheFirstDot(string? appId, string expected) =>
        Assert.Equal(expected, OwnIdMove.PackageOf(appId));
}
