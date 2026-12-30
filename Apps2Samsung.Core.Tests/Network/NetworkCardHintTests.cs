using System.Text.Json;
using Apps2Samsung.Services;

namespace Apps2Samsung.Tests.Network;

/// <summary>The line under the network card choice, with the texts of en.json.</summary>
public sealed class NetworkCardHintTests
{
    private static readonly Dictionary<string, string> En = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            File.ReadAllText(Path.Combine(FindRepoRoot(), "Apps2Samsung.Core", "Localization", "Languages", "en.json")))!
        .Where(p => p.Value.ValueKind == JsonValueKind.String)
        .ToDictionary(p => p.Key, p => p.Value.GetString()!);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "Apps2Samsung.Core", "Localization")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static (string Text, bool Warn) Line(NetworkCardHint.Input input) => NetworkCardHint.Describe(input, key => En[key]);

    [Fact]
    public void AutomaticNamesTheAddressAndItsCard()
    {
        var (text, warn) = Line(new(false, null, null, "192.168.1.50", "Living room TV", "192.168.1.20", "Wi-Fi"));
        Assert.Equal("For Living room TV (192.168.1.50) this PC is 192.168.1.20, over Wi-Fi.", text);
        Assert.False(warn);
    }

    [Fact]
    public void AutomaticWithAnAddressOnNoListedCard() =>
        Assert.Equal("For 192.168.1.50 this PC is 192.168.1.20.", Line(new(false, null, null, "192.168.1.50", " ", "192.168.1.20", null)).Text);

    [Fact]
    public void AutomaticWithoutATv()
    {
        var (text, warn) = Line(new(false, null, null, null, null, "192.168.1.20", "Wi-Fi"));
        Assert.Equal("Each TV gets the address of the network it is on. Select a TV to see it here.", text);
        Assert.False(warn);
    }

    [Fact]
    public void APickedCardIsGivenToEveryTv()
    {
        var (text, warn) = Line(new(true, "Wi-Fi", "192.168.1.20", "192.168.1.50", "Living room TV", "192.168.1.20", "Wi-Fi"));
        Assert.Equal("Every TV is given 192.168.1.20 as Host PC IP.", text);
        Assert.False(warn);
        Assert.Equal(text, Line(new(true, "Wi-Fi", "192.168.1.20", null, null, null, null, TvOnPickedNetwork: false)).Text);
    }

    [Fact]
    public void APickedCardOnAnotherNetworkThanTheTvWarns()
    {
        var (text, warn) = Line(new(true, "NordLynx", "10.5.0.2", "192.168.1.50", "Living room TV", "10.5.0.2", "NordLynx", TvOnPickedNetwork: false));
        Assert.Equal("Every TV is given 10.5.0.2 as Host PC IP. Living room TV (192.168.1.50) is not on this network.", text);
        Assert.True(warn);
    }

    [Fact]
    public void APickedCardThatIsGone()
    {
        var (text, warn) = Line(new(true, "Wi-Fi", "", "192.168.1.50", "Living room TV", "192.168.1.31", "Ethernet"));
        Assert.Equal("Until Wi-Fi is back, this PC is 192.168.1.31 for Living room TV (192.168.1.50), over Ethernet.", text);
        Assert.True(warn);
        Assert.Equal("Until Wi-Fi is back, this PC is 192.168.1.31 for 192.168.1.50.", Line(new(true, "Wi-Fi", "", "192.168.1.50", null, "192.168.1.31", "")).Text);
        Assert.Equal("Until Wi-Fi is back, each TV gets the address of the network it is on.", Line(new(true, "Wi-Fi", null, null, null, null, null)).Text);
    }

    [Fact]
    public void NoAddressAtAll()
    {
        var (text, warn) = Line(new(false, null, null, "192.168.1.50", null, null, null));
        Assert.Equal("This PC has no network address right now.", text);
        Assert.True(warn);
    }
}
