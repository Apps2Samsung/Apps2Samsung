using System.Text.Json.Nodes;
using Apps2Samsung.Cli.Commands;
using Apps2Samsung.Models;

namespace Apps2Samsung.Cli.Tests;

public sealed class IconsCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "a2s-icons-" + Guid.NewGuid().ToString("N"));

    public IconsCommandTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    // A version or a build date in the name is left out, so the next release keeps the icon.
    [InlineData("Moonfin_Tizen_Legacy_v3.1.1.wgt", "Moonfin_Tizen_Legacy")]
    [InlineData("Litefin-2.12.0-Tizen-Modern.wgt", "Litefin")]
    [InlineData("Jellyfin-10.11.z-GrayFix.wgt", "Jellyfin")]
    [InlineData("Jellyfin-AVPlay-SmartHub-Oblonged-2026-12-12-0512.wgt", "Jellyfin-AVPlay-SmartHub-Oblonged")]
    // No version: the name as it is.
    [InlineData("TizenTubeCobalt.wgt", "TizenTubeCobalt")]
    [InlineData("inet-speed-old-tizen.wgt", "inet-speed-old-tizen")]
    [InlineData("/some/folder/My App.wgt", "My App")]
    // Too little left before the version to tell apps apart.
    [InlineData("TV-1.2.wgt", "TV-1.2")]
    public void KeyOf_IsTheFileNameWithoutItsVersion(string file, string expected)
    {
        Assert.Equal(expected, IconsCommand.KeyOf(file));
    }

    [Fact]
    public void KeysOf_CoversEveryWgtVariantAndNoTpk()
    {
        var release = new GitHubRelease
        {
            Name = "Moonfin",
            Assets =
            {
                new Asset { FileName = "Moonfin_Tizen_Legacy_v3.1.1.wgt" },
                new Asset { FileName = "Moonfin_Tizen_Regular_v3.1.1.wgt" },
                new Asset { FileName = "Moonfin_Native_v3.1.1.tpk" },
            },
        };
        // What the variants share names the app: one key, and a new variant gets the icon too.
        Assert.Equal(new[] { "Moonfin_Tizen" }, IconsCommand.KeysOf(release));
        // Nothing in common: a key per file.
        Assert.Equal(new[] { "Alpha", "Beta" }, IconsCommand.KeysOf(new[] { "Alpha.wgt", "Beta.wgt" }));
        Assert.Equal(new[] { "TizenTube" }, IconsCommand.KeysOf(new[] { "TizenTubeCobalt.wgt", "TizenTubeOld.wgt" }));

        var litefin = new GitHubRelease { Assets = { new Asset { FileName = "Litefin-2.12.0-Tizen-Legacy.wgt" }, new Asset { FileName = "Litefin-2.12.0-Tizen-Modern.wgt" } } };
        Assert.Equal(new[] { "Litefin" }, IconsCommand.KeysOf(litefin));

        Assert.Empty(IconsCommand.KeysOf(new GitHubRelease { Assets = { new Asset { FileName = "Native.tpk" } } }));
    }

    [Fact]
    public void IconFor_FollowsThePatcher_AFileThatIsGoneOrTheDesktopsTileGivesNone()
    {
        var png = Path.Combine(_dir, "mine.png");
        File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var json = new JsonObject
        {
            ["Moonfin_Tizen_Legacy"] = png,
            ["Litefin"] = Path.Combine(_dir, "gone.png"),
            ["TVApp"] = "oblong",
        }.ToJsonString();

        Assert.Equal(png, IconsCommand.IconFor(json, "moonfin_tizen_legacy_v3.2.0.wgt"));
        Assert.Null(IconsCommand.IconFor(json, "Moonfin_Tizen_Regular_v3.2.0.wgt"));
        Assert.Null(IconsCommand.IconFor(json, "Litefin-2.13.0-Tizen-Modern.wgt"));
        Assert.Null(IconsCommand.IconFor(json, "TVApp.wgt"));
        Assert.Null(IconsCommand.IconFor("not json", "Moonfin_Tizen_Legacy_v3.2.0.wgt"));
    }

    [Fact]
    public void TheIconMap_IsSharedWithTheDesktopsSettingsFile()
    {
        // `icons set` writes the key the desktop's Settings > App icons reads, and keeps the rest of the file.
        var settings = Path.Combine(_dir, "settings.json");
        File.WriteAllText(settings, new JsonObject { ["LocalIp"] = "192.168.1.10", ["CustomAppTitlesJson"] = "{\"Jellyfin\":\"Films\"}" }.ToJsonString());
        Assert.Equal(string.Empty, new DesktopSettings(_dir).CustomAppIconsJson);

        new CliAppConfig(new DesktopSettings(_dir)).CustomAppIconsJson = "{\"Jellyfin\":\"/icons/j.png\"}";

        var reread = new CliAppConfig(new DesktopSettings(_dir));
        Assert.Equal("/icons/j.png", IconsCommand.Load(reread.CustomAppIconsJson)["jellyfin"]);
        Assert.Equal("Films", IconsCommand.Load(reread.CustomAppTitlesJson)["Jellyfin"]);
        var root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal("192.168.1.10", root["LocalIp"]!.GetValue<string>());
        Assert.Equal("{\"Jellyfin\":\"/icons/j.png\"}", root["CustomAppIconsJson"]!.GetValue<string>());
    }

    [Fact]
    public void Icons_IsAVerb()
    {
        var (o, error) = CliOptions.Parse(new[] { "icons", "set", "Moonfin", "icon.png" });
        Assert.Null(error);
        Assert.Equal("icons", o.Command);
        Assert.Equal(new[] { "set", "Moonfin", "icon.png" }, o.Arguments);
        Assert.Contains("icons", Dispatch.Verbs);
        Assert.Contains("icons set", Help.For("icons"));
    }
}
