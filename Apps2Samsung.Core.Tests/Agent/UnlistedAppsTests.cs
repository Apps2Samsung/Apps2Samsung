using Apps2Samsung.Agent;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Agent;

// Apps the platform reports that the TV's app list leaves out: found by comparing the two lists,
// removed by asking the TV and reading the platform's list again.
public class UnlistedAppsTests
{
    private static DebugAgentApp Platform(string id, string package, string? icon = null) =>
        new(id, id, package, "1.0.0", true, icon);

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
        public Task<ProcessResult> ShellAsync(string tvIpAddress, string command) => throw new NotSupportedException();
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
