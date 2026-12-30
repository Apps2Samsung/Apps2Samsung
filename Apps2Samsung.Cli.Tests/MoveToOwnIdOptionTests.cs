using Apps2Samsung.Cli;
using Apps2Samsung.Cli.Commands;

namespace Apps2Samsung.Cli.Tests;

// `update <app> --tv <ip> --move-to-own-id` (#1276).
public sealed class MoveToOwnIdOptionTests
{
    [Fact]
    public void TheFlagIsRead_AndIsOffByItself()
    {
        Assert.True(CliOptions.Parse(new[] { "update", "TizenTube", "--tv", "192.168.1.233", "--move-to-own-id" }).Options.MoveToOwnId);
        Assert.False(CliOptions.Parse(new[] { "update", "TizenTube", "--tv", "192.168.1.233" }).Options.MoveToOwnId);
    }

    [Fact]
    public void TheHelpOfUpdateSaysWhatItDoesToTheAppsData()
    {
        var help = Help.For("update");
        Assert.Contains("--move-to-own-id", help);
        Assert.Contains("starts empty", help);
    }
}
