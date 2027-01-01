using Apps2Samsung.Agent;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Agent;

// Apps the platform reports that the TV's app list leaves out: found by comparing the two lists,
// removed by asking the TV and reading the platform's list again.
public class UnlistedAppsTests
{
    private static DebugAgentApp Platform(string id, string package, string? icon = null) =>
        new(id, id, package, "1.0.0", true, icon ?? $"/opt/usr/apps/{package}/shared/res/icon.png");

    private static InstalledApp Listed(string tizenId, string? appId = null) =>
        new("App", appId, tizenId, "1.0.0", "", true);

    private static readonly DebugAgentApp Stremio = Platform("StremioOrg.Origin", "StremioOrg", "/opt/usr/home/owner/apps_rw/StremioOrg/shared/res/icon.png");

    [Fact]
    public void Find_KeepsWhatTheAppListLacks_AndLeavesTheTvsOwnOut()
    {
        var platform = new[]
        {
            Stremio,
            Platform("A2STVStore.Store", "A2STVStore"),
            Platform("A2STVStore.Service", "A2STVStore"),
            Platform("9Ur5IzDKqV.TizenYouTube", "9Ur5IzDKqV"),
            Platform("org.tizen.netflix-app", "org.tizen.netflix-app"),
            Platform("com.samsung.tv.UniversalBrowse", "com.samsung.tv.UniversalBrowse"),
            Platform("3201907018807", "PreloadedOne", "/usr/apps/PreloadedOne/shared/res/icon.png"),
        };
        var listed = new[] { Listed("A2STVStore.Store", "A2STVStore.Store"), Listed("9Ur5IzDKqV.TizenYouTube", "111299001912") };

        var unlisted = UnlistedApps.Find(platform, listed);

        Assert.Equal(new[] { "StremioOrg.Origin" }, unlisted.Select(a => a.Id));
    }

    // The platform's list of a 2018 set (UA43NU7100, Tizen 4.0) on 2027-01-01, as the toolbox logged
    // it: 23 apps the TV's own list leaves out, four of them sideloaded. The other 19 are parts of
    // the TV in the writable area, and the removal would go on to the package manager for them.
    [Fact]
    public void Find_OnARealSetsList_OffersTheSideloadedAppsOnly()
    {
        static DebugAgentApp Row(string id, string package, bool show, string? icon) => new(id, id, package, "1.0.0", show, icon);
        static string Res(string package, string file) => $"/opt/usr/apps/{package}/shared/res/{file}";
        var platform = new[]
        {
            Row("adplatform.ADPlayer", "adplatform", false, Res("adplatform", "adplatform.ADPlayer.png")),
            Row("io.github.viren070.aiostreams", "io.github.viren070.aiostreams", true, Res("io.github.viren070.aiostreams", "icon.png")),
            Row("aQjWjLsPaO.MultiScreenWebLauncher", "aQjWjLsPaO", false, Res("aQjWjLsPaO", "aQjWjLsPaO.MultiScreenWebLauncher.png")),
            Row("NRi6kdBYJ0.AirPlayWebApp", "NRi6kdBYJ0", false, Res("NRi6kdBYJ0", "NRi6kdBYJ0.AirPlayWebApp.png")),
            Row("30IKH0OX8U.tilesservice", "30IKH0OX8U", true, Res("30IKH0OX8U", "30IKH0OX8U.tilesservice.png")),
            Row("30IKH0OX8U.cwservice", "30IKH0OX8U", true, Res("30IKH0OX8U", "30IKH0OX8U.cwservice.png")),
            Row("30IKH0OX8U.TestBGService", "30IKH0OX8U", false, Res("30IKH0OX8U", "30IKH0OX8U.TestBGService.png")),
            Row("WykOS4t4F0.cmsWebApp", "WykOS4t4F0", false, Res("WykOS4t4F0", "WykOS4t4F0.cmsWebApp.png")),
            Row("content-grab-service", "content-grab-service", false, null),
            Row("ContentServiceManager", "ContentServiceManager", false, null),
            Row("d75857a5-4148-4745-89e2-1da7ddaf7999", "ise-engine-default-tv", false, null),
            Row("JGHCDI7ctc.SmartTV", "JGHCDI7ctc", false, Res("JGHCDI7ctc", "JGHCDI7ctc.SmartTV.png")),
            Row("ewbs-daemon", "ewbs-daemon", true, null),
            Row("hdmicec-service", "hdmicec-service", false, null),
            Row("lib-ariafw-tv", "lib-ariafw-tv", false, null),
            Row("NuvioTV002.Nuvio", "NuvioTV002.Nuvio", true, Res("NuvioTV002.Nuvio", "NuvioTpk40.png")),
            Row("BtrOrigin1.StremioOrigin", "BtrOrigin1", true, Res("BtrOrigin1", "Origin.png")),
            Row("rcr-device", "rcr-device", false, null),
            Row("comss", "comss", false, null),
            Row("StrOrigTV1.StremioOrigin", "StrOrigTV1", true, Res("StrOrigTV1", "StremioOriginTile.png")),
            Row("ise-default-tv", "ise-default-tv", false, null),
            Row("ug-ttxUG-efl", "ug-ttxUG-efl", true, null),
            Row("ZODRT12q2l.WebAccountExtension", "ZODRT12q2l", false, Res("ZODRT12q2l", "ZODRT12q2l.WebAccountExtension.png")),
        };

        var unlisted = UnlistedApps.Find(platform, Array.Empty<InstalledApp>());

        Assert.Equal(
            new[] { "io.github.viren070.aiostreams", "NuvioTV002.Nuvio", "BtrOrigin1.StremioOrigin", "StrOrigTV1.StremioOrigin" },
            unlisted.Select(a => a.Id));
    }

    [Theory]
    [InlineData("30IKH0OX8U.tilesservice", "30IKH0OX8U", true, "/opt/usr/apps/30IKH0OX8U/shared/res/30IKH0OX8U.tilesservice.png")] // a known package of the TV
    [InlineData("Some.Service", "SomePkg001", false, "/opt/usr/apps/SomePkg001/shared/res/icon.png")] // hidden
    [InlineData("some-daemon", "some-daemon", true, null)] // no icon
    public async Task Remove_RefusesWhatCannotBeToldFromTheTvsOwn(string id, string package, bool show, string? icon)
    {
        var tv = new FakeTv();
        var app = new DebugAgentApp(id, id, package, "1.0.0", show, icon);

        await Assert.ThrowsAsync<InvalidOperationException>(() => UnlistedApps.RemoveAsync(tv, "192.168.1.8", app,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { app }), settle: TimeSpan.Zero));

        Assert.Empty(tv.Asked);
    }

    [Fact]
    public async Task Remove_GoneAfterTheAppId_IsRemoved_AndThePackageIdIsNotAsked()
    {
        var tv = new FakeTv();
        var looks = 0;

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(++looks < 2 ? new[] { Stremio } : Array.Empty<DebugAgentApp>()),
            settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Removed, result.Outcome);
        Assert.Equal(new[] { "StremioOrg.Origin" }, tv.Asked);
        Assert.Equal("uninstall completed", result.Reply);
    }

    [Fact]
    public async Task Remove_StillThere_AsksThePackageIdToo_AndIsKeptWhenItStays()
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]" };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { Stremio }), settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Kept, result.Outcome);
        Assert.Equal(new[] { "StremioOrg.Origin", "StremioOrg" }, tv.Asked);
        Assert.Equal(new[] { "StremioOrg.Origin", "StremioOrg" }, result.Asked);
        Assert.Equal("uninstall failed[132]", result.Reply);
        Assert.Equal(UnlistedKeptReason.NoRecord, result.Why);
    }

    // 132 = the app service has no record, so its uninstall cannot remove the app (three apps on a
    // tester's 2018 set, 2027-01-01). sdbd has a verb for the package manager's own uninstall.
    [Fact]
    public async Task Remove_NoRecord_AsksThePackageManagerItself_ByPackageId_AndIsRemovedWhenThePlatformDropsIt()
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]" };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(tv.Shell.Count == 0 ? new[] { Stremio } : Array.Empty<DebugAgentApp>()),
            settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Removed, result.Outcome);
        Assert.Equal(new[] { "StremioOrg.Origin", "StremioOrg" }, tv.Asked);
        Assert.Equal(new[] { "0 appuninstall StremioOrg" }, tv.Shell);
        Assert.Equal("__return_cb req_id[1] pkg_type[tpk] pkgid[StremioOrg] key[end] val[ok]", result.PackageManagerReply);
        Assert.Equal("uninstall failed[132]", result.Reply);
        Assert.True(UnlistedApps.ReinstallHelps(result));
        // The first way removed it: the second is not tried.
        Assert.Empty(tv.Services);
    }

    // A set whose sdbd plugin has no appuninstall verb (a 2019 image): sdbd's own app command
    // service is the second way to the package manager.
    [Fact]
    public async Task Remove_NoRecord_WhenTheVerbLeavesTheApp_AsksTheAppCommandService()
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]", ShellAnswer = "closed", ServiceAnswer = "appcmd_exitcode:0" };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(tv.Services.Count == 0 ? new[] { Stremio } : Array.Empty<DebugAgentApp>()),
            settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Removed, result.Outcome);
        Assert.Equal(new[] { "0 appuninstall StremioOrg" }, tv.Shell);
        Assert.Equal(new[] { "appcmd:uninstall:StremioOrg" }, tv.Services);
        Assert.Equal("appcmd_exitcode:0", result.PackageManagerReply);
        Assert.Equal("uninstall failed[132]", result.Reply);
    }

    [Fact]
    public async Task Remove_NoRecord_StillThereAfterThePackageManager_IsKept_WithTheReasonIntact()
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]", ShellAnswer = "closed", ServiceAnswer = "unknown command appuninstall" };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { Stremio }), settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Kept, result.Outcome);
        Assert.Equal(UnlistedKeptReason.NoRecord, result.Why);
        Assert.Equal("unknown command appuninstall", result.PackageManagerReply);
        Assert.Single(tv.Shell);
        Assert.Single(tv.Services);
        Assert.True(UnlistedApps.ReinstallHelps(result));
        // The message names the second route and what it answered.
        Assert.Equal("lblToolboxUnlistedNoRecord|Stremio|uninstall failed[132] lblToolboxUnlistedPackageManagerAsked|unknown command appuninstall",
            UnlistedApps.KeptMessage("Stremio", result, k => k == "lblToolboxUnlistedPackageManagerAsked" ? k + "|{0}" : k + "|{0}|{1}"));
    }

    [Fact]
    public async Task Remove_NoRecord_WithAListThatCannotBeReadAfterThePackageManager_IsUnverified()
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]" };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => tv.Shell.Count == 0
                ? Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { Stremio })
                : throw new InvalidOperationException("the agent went quiet"),
            settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Unverified, result.Outcome);
        Assert.NotNull(result.PackageManagerReply);
        // What a head shows for "could not be read back" is the answer to the request sent last.
        Assert.Equal(result.PackageManagerReply, result.LastReply);
    }

    // The TV refusing (131) or answering something unknown is not "no record": the package
    // manager is not asked behind the app service's back.
    [Theory]
    [InlineData("uninstall failed[131]")]
    [InlineData("can not uninstall app")]
    public async Task Remove_KeptForAnotherReason_DoesNotAskThePackageManager(string answer)
    {
        var tv = new FakeTv { Answer = answer };

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { Stremio }), settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Kept, result.Outcome);
        Assert.Empty(tv.Shell);
        Assert.Empty(tv.Services);
        Assert.Null(result.PackageManagerReply);
    }

    // The package id ends up in a command line on the TV.
    [Theory]
    [InlineData("Stremio Org")]
    [InlineData("StremioOrg;reboot")]
    [InlineData("-StremioOrg")]
    [InlineData("")]
    public async Task Remove_NoRecord_WithAPackageIdThatIsNotPlain_DoesNotAskThePackageManager(string package)
    {
        var tv = new FakeTv { Answer = "uninstall failed[132]" };
        var app = Platform("StremioOrg.Origin", package);

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", app,
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(new[] { app }), settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Kept, result.Outcome);
        Assert.Empty(tv.Shell);
        Assert.Empty(tv.Services);
    }

    [Theory]
    [InlineData("app_id[StremioOrg.Origin] uninstall start, app_id[StremioOrg.Origin] uninstall failed[132]", UnlistedKeptReason.NoRecord, "lblToolboxUnlistedNoRecord")]
    [InlineData("app_id[StremioOrg.Origin] uninstall failed[131]", UnlistedKeptReason.NotRemovable, "lblToolboxUnlistedNotRemovable")]
    [InlineData("can not uninstall app", UnlistedKeptReason.Unknown, "lblToolboxUnlistedKept")]
    [InlineData(null, UnlistedKeptReason.Unknown, "lblToolboxUnlistedKept")]
    public void Kept_ReadsTheTvsCode_AndPicksTheTextForIt(string? reply, UnlistedKeptReason why, string key)
    {
        var result = new UnlistedRemoval(UnlistedRemovalOutcome.Kept, reply, new[] { "StremioOrg.Origin" });

        Assert.Equal(why, result.Why);
        Assert.Equal($"{key}|Stremio|{reply ?? "lblToolboxUnlistedNoAnswer"}",
            UnlistedApps.KeptMessage("Stremio", result, k => k.StartsWith("lblToolboxUnlistedNoAnswer") ? k : k + "|{0}|{1}"));
    }

    [Fact]
    public void Why_IsOnlyReadForAnAppThatStayed()
    {
        var removed = new UnlistedRemoval(UnlistedRemovalOutcome.Removed, "uninstall failed[132]", new[] { "StremioOrg.Origin" });

        Assert.Equal(UnlistedKeptReason.Unknown, removed.Why);
    }

    [Fact]
    public async Task Remove_WithAPlatformListThatCannotBeRead_IsUnverified()
    {
        var tv = new FakeTv();

        var result = await UnlistedApps.RemoveAsync(tv, "192.168.1.8", Stremio,
            _ => throw new InvalidOperationException("the agent went quiet"), settle: TimeSpan.Zero);

        Assert.Equal(UnlistedRemovalOutcome.Unverified, result.Outcome);
        Assert.Equal(new[] { "StremioOrg.Origin" }, tv.Asked);
    }

    [Fact]
    public async Task Remove_RefusesAnAppOfTheTv()
    {
        var tv = new FakeTv();

        await Assert.ThrowsAsync<InvalidOperationException>(() => UnlistedApps.RemoveAsync(tv, "192.168.1.8",
            Platform("org.tizen.netflix-app", "org.tizen.netflix-app"),
            _ => Task.FromResult<IReadOnlyList<DebugAgentApp>>(Array.Empty<DebugAgentApp>()), settle: TimeSpan.Zero));

        Assert.Empty(tv.Asked);
    }

    [Fact]
    public void Describe_GivesSizeAndPlace_AndNothingForNothing()
    {
        Assert.Equal(string.Empty, UnlistedApps.Describe(null));
        Assert.Equal("/opt/media/USBDriveA1/app2usb/StremioOrg/shared/",
            UnlistedApps.Describe(new DebugAgentAppDetails("x", null, "file:///opt/media/USBDriveA1/app2usb/StremioOrg/shared/", null, null, null)));
        Assert.EndsWith(", /opt/x/icon.png", UnlistedApps.Describe(new DebugAgentAppDetails("x", "/opt/x/icon.png", null, 14_000_000, null, null)));
    }

    private sealed class FakeTv : ISdbEngine
    {
        public string Answer { get; init; } = "uninstall completed";
        public List<string> Asked { get; } = new();

        public Task<ProcessResult> UninstallAsync(string tvIpAddress, string packageId)
        {
            Asked.Add(packageId);
            return Task.FromResult(new ProcessResult { Output = Answer + "\nspend time for wascmd is [3]ms" });
        }

        public Task<ProcessResult> AppsAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> CapabilityAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> DiagnoseAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> ResignAsync(string packagePath, string authorP12, string distributorP12, string certPass) => throw new NotSupportedException();
        public Task<ProcessResult> InstallAsync(string tvIpAddress, string packagePath, string sdkToolPath, IProgress<int>? progress = null) => throw new NotSupportedException();
        public Task<ProcessResult> DevicesAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> DisconnectAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> DuidAsync(string tvIpAddress) => throw new NotSupportedException();
        public Task<ProcessResult> LaunchAsync(string tvIpAddress, string appId) => throw new NotSupportedException();
        public Task<ProcessResult> ExecuteAsync(string tvIpAddress, string appId) => throw new NotSupportedException();
        public Task<ProcessResult> PermitInstallAsync(string tvIpAddress, string deviceXml, string sdkToolPath) => throw new NotSupportedException();
        public string ShellAnswer { get; init; } = "__return_cb req_id[1] pkg_type[tpk] pkgid[StremioOrg] key[end] val[ok]";
        public List<string> Shell { get; } = new();

        public Task<ProcessResult> ShellAsync(string tvIpAddress, string command)
        {
            Shell.Add(command);
            return Task.FromResult(new ProcessResult { Output = ShellAnswer + "\nspend time for pkgcmd is [812]ms" });
        }

        public string ServiceAnswer { get; init; } = "appcmd_exitcode:1";
        public List<string> Services { get; } = new();

        public Task<ProcessResult> ServiceAsync(string tvIpAddress, string service)
        {
            Services.Add(service);
            return Task.FromResult(new ProcessResult { Output = ServiceAnswer });
        }

        public Task<IAsyncDisposable> ForwardAsync(string tvIpAddress, int localPort, int remotePort) => throw new NotSupportedException();
    }

    private static GitHubRelease InCatalog(string name, string appId) => new()
    {
        Name = name,
        TagName = "v1.0.0",
        PublishedAt = "2026-11-01T00:00:00Z",
        Assets = new List<Asset> { new() { FileName = name + ".tpk", DownloadUrl = "https://example.test/" + name + ".tpk", PackageVersion = "1.0.0", AppId = appId } },
    };

    [Fact]
    public void CatalogEntry_FindsTheEntryByTheAppsId()
    {
        var catalog = new[] { InCatalog("Other", "OtherPkg01.Other"), InCatalog("Stremio Origin", "StremioOrg.Origin") };

        var match = UnlistedApps.CatalogEntry(Stremio, catalog);

        Assert.NotNull(match);
        Assert.Equal("Stremio Origin", match!.Release.Name);
    }

    [Fact]
    public void CatalogEntry_IsNullForAnAppTheCatalogDoesNotKnow_AndWithoutACatalog()
    {
        Assert.Null(UnlistedApps.CatalogEntry(Stremio, new[] { InCatalog("Other", "OtherPkg01.Other") }));
        Assert.Null(UnlistedApps.CatalogEntry(Stremio, null));
    }

    [Fact]
    public void ReinstallHelps_AfterARemoval_AndWhenTheTvHasNoRecord()
    {
        Assert.True(UnlistedApps.ReinstallHelps(new UnlistedRemoval(UnlistedRemovalOutcome.Removed, "ok", Array.Empty<string>())));
        Assert.True(UnlistedApps.ReinstallHelps(new UnlistedRemoval(UnlistedRemovalOutcome.Kept, "uninstall failed[132]", Array.Empty<string>())));
        Assert.False(UnlistedApps.ReinstallHelps(new UnlistedRemoval(UnlistedRemovalOutcome.Kept, "uninstall failed[131]", Array.Empty<string>())));
        Assert.Equal("lblToolboxUnlistedNoRecordReinstallTitle",
            UnlistedApps.ReinstallQuestionKeys(new UnlistedRemoval(UnlistedRemovalOutcome.Kept, "uninstall failed[132]", Array.Empty<string>())).Title);
    }
}
