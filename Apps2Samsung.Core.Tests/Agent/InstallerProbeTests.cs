using Apps2Samsung.Agent;
using Xunit;

namespace Apps2Samsung.Core.Tests.Agent;

public class InstallerProbeTests
{
    private const string Web = "{\"apps\":[{\"app_id\":\"Web0000001.App\",\"app_type\":2},{\"appId\":\"Web0000002.App\",\"app_type\":\"2\"}]}";

    [Fact]
    public void Bits_AreTheSixteenSingleBits()
    {
        Assert.Equal(16, InstallerProbe.Bits.Count);
        Assert.Equal(1, InstallerProbe.Bits[0]);
        Assert.Equal(32768, InstallerProbe.Bits[^1]);
    }

    [Fact]
    public void AppIdsAndTypes_AreReadFromEitherSpelling()
    {
        Assert.Equal(new[] { "Web0000001.App", "Web0000002.App" }, InstallerProbe.AppIds(Web));
        Assert.Equal("2 x2", InstallerProbe.AppTypes(Web));
        Assert.Empty(InstallerProbe.AppIds(null));
        Assert.Equal(string.Empty, InstallerProbe.AppTypes("{}"));
    }

    [Fact]
    public void Line_SaysWhatAReadBroughtBack()
    {
        Assert.Equal("type 2: status 200, 93 characters, 2 apps (Web0000001.App, Web0000002.App), app types in it: 2 x2",
            InstallerProbe.Line(new DebugAgentInstallerList(2, 200, Web, null)));
        Assert.Equal("type 8: status 200, 11 characters, 0 apps, app types in it: none named, says: {\"apps\":[]}",
            InstallerProbe.Line(new DebugAgentInstallerList(8, 200, "{\"apps\":[]}", null)));
        Assert.Equal("every type (65535): no answer: NetworkError: blocked",
            InstallerProbe.Line(new DebugAgentInstallerList(65535, null, string.Empty, "NetworkError: blocked")));
    }

    [Fact]
    public void Report_NamesTheSetAndSaysWhenTheInstallerWasNotReached()
    {
        var platform = new DebugAgentPlatform("0.6.0", "5.0", "UE55RU7020", null, string.Empty);
        var report = InstallerProbe.Report(new[] { new DebugAgentInstallerList(65535, null, string.Empty, "NetworkError: blocked") }, platform);
        Assert.StartsWith("The TV's installer (127.0.0.1:9013), its app list by type on UE55RU7020, Tizen 5.0, agent 0.6.0", report);
        Assert.EndsWith("The agent could not reach the installer, so the list was not read per type.", report);
    }
}
