using Apps2Samsung.Models;
using Apps2Samsung.Services;

namespace Apps2Samsung.Tests.Network;

/// <summary>The desktop's Settings choice for this machine's address, as the desktop and the CLI read it.</summary>
public sealed class NetworkCardChoiceTests
{
    private static NetworkInterfaceOption Card(string name, string ip) => new() { Name = name, IpAddress = ip };
    private static readonly NetworkInterfaceOption[] Cards = { Card("tun0", "10.8.0.2"), Card("wlan0", "192.168.1.20") };

    [Fact]
    public void AutomaticHasNoAddress()
    {
        var r = NetworkCardChoice.Resolve(false, "wlan0", Cards);
        Assert.False(r.Picked);
        Assert.Equal(string.Empty, r.Address);
    }

    [Fact]
    public void APickedCardGivesItsAddressAsItIsNow()
    {
        var r = NetworkCardChoice.Resolve(true, "wlan0", Cards);
        Assert.True(r.Picked);
        Assert.Equal("192.168.1.20", r.Address);
    }

    [Fact]
    public void APickedCardThatIsGoneStaysPickedAndHasNoAddress()
    {
        var r = NetworkCardChoice.Resolve(true, "eth0", Cards);
        Assert.True(r.Picked);
        Assert.Null(r.Card);
        Assert.Equal(string.Empty, r.Address);
    }

    [Fact]
    public void APickedFirstCardIsAPick() =>
        Assert.Equal("10.8.0.2", NetworkCardChoice.Resolve(true, "tun0", Cards).Address);

    [Fact]
    public void AnOlderFileWithTheFirstCardIsAutomatic()
    {
        // The old Settings wrote the first card's name down by itself: a tunnel card listed first is not a choice.
        var r = NetworkCardChoice.Resolve(null, "tun0", Cards);
        Assert.False(r.Picked);
        Assert.Equal(string.Empty, r.Address);
    }

    [Fact]
    public void AnOlderFileWithAnotherCardWasPicked()
    {
        var r = NetworkCardChoice.Resolve(null, "wlan0", Cards);
        Assert.True(r.Picked);
        Assert.Equal("192.168.1.20", r.Address);
    }

    [Fact]
    public void AnOlderFileWhoseCardIsGoneIsNotDecidedYet()
    {
        var r = NetworkCardChoice.Resolve(null, "eth0", Cards);
        Assert.Null(r.Picked);
        Assert.Equal(string.Empty, r.Address);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NoRememberedCardIsAutomatic(string? name)
    {
        Assert.False(NetworkCardChoice.Resolve(null, name, Cards).Picked);
        Assert.False(NetworkCardChoice.Resolve(true, name, Cards).Picked);
    }

    [Fact]
    public void NoCardsAtAll()
    {
        Assert.Null(NetworkCardChoice.Resolve(null, "wlan0", null).Picked);
        Assert.Equal(string.Empty, NetworkCardChoice.Resolve(true, "wlan0", System.Array.Empty<NetworkInterfaceOption>()).Address);
    }
}
