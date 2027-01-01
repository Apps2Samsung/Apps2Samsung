using System.Net;
using Apps2Samsung.Cli.Commands;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using Spectre.Console;

namespace Apps2Samsung.Cli.Tests;

public sealed class LocalIpTests
{
    private const string Typed = "203.0.113.42";
    private readonly TestNetwork _network = new();

    [Fact]
    public void TypedAddressNotOnAnAdapterStillWins()
    {
        Assert.Equal(Typed, LocalIp.Of(_network, Typed, "192.168.1.20", null, "192.168.1.50"));
        Assert.Equal(0, _network.Lookups);
    }

    [Fact]
    public void TypedAddressIsIncludedInComparisonListEvenWhenEnumerationFails()
    {
        _network.Fail = true;
        var addresses = LocalIp.All(_network, Typed, null);
        Assert.Contains(Typed, addresses);
        var tv = Tv("192.168.1.50", Typed);
        Assert.True(TvState.From(tv, Typed, addresses).Ready);
    }

    [Fact]
    public void TypedAddressIsIncludedEvenWhenItIsAlsoTheCustomScanAddress()
    {
        Assert.Contains(Typed, LocalIp.All(_network, Typed, Typed));
    }

    [Fact]
    public void UnexpectedEnumerationFailureIsNotSwallowed()
    {
        _network.UnexpectedFailure = true;
        Assert.Throws<ArgumentException>(() => LocalIp.All(_network, Typed, null));
        Assert.Throws<ArgumentException>(() => LocalIp.Of(_network, null, null, null, null));
    }

    [Fact]
    public void AnEmptyTypedAddressIsNotAnAddress()
    {
        Assert.Equal("192.168.1.20", LocalIp.Of(_network, " ", null, null, "192.168.1.50"));
        Assert.DoesNotContain(" ", LocalIp.All(_network, " ", null));
    }

    [Fact]
    public void EachTvCarriesItsOwnAddressInJson()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(TvState.From(Tv("10.0.0.50", "10.0.0.20"), "10.0.0.20"));
        Assert.Contains("\"LocalIp\":\"10.0.0.20\"", json);
    }

    [Fact]
    public void MissingSavedAddressDoesNotWin()
    {
        Assert.Equal("192.168.1.20", LocalIp.Of(_network, null, Typed, null, "192.168.1.50"));
    }

    [Fact]
    public void DifferentAddressesAppearOnTheirOwnCards()
    {
        var first = TvState.From(Tv("192.168.1.50", "192.168.1.20"), "192.168.1.20");
        var second = TvState.From(Tv("10.0.0.50", "10.0.0.20"), "10.0.0.20");
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
        });
        console.Write(Views.Tvs(new[] { first, second }, null, Array.Empty<string>(), unicode: false));
        var text = output.ToString();
        Assert.Contains("Host PC IP for this TV: 192.168.1.20", text);
        Assert.Contains("Host PC IP for this TV: 10.0.0.20", text);
        Assert.True(text.IndexOf("192.168.1.50", StringComparison.Ordinal) < text.IndexOf("192.168.1.20", StringComparison.Ordinal));
        Assert.True(text.IndexOf("192.168.1.20", StringComparison.Ordinal) < text.IndexOf("10.0.0.50", StringComparison.Ordinal));
        Assert.True(text.IndexOf("10.0.0.50", StringComparison.Ordinal) < text.IndexOf("10.0.0.20", StringComparison.Ordinal));
    }

    private static NetworkDevice Tv(string ip, string host) => new()
    {
        IpAddress = ip, DeveloperMode = "1", DeveloperIP = host, DebugPortOpen = true,
    };

    private sealed class TestNetwork : INetworkService
    {
        public int Lookups { get; private set; }
        public bool Fail { get; set; }
        public bool UnexpectedFailure { get; set; }
        public IEnumerable<IPAddress> GetRelevantLocalIPs(bool virtualScan = false)
        {
            Lookups++;
            if (UnexpectedFailure) throw new ArgumentException();
            if (Fail) throw new InvalidOperationException();
            return new[] { IPAddress.Parse("192.168.1.20") };
        }
        public string? GetLocalIpOnSubnetOf(string? remoteIp) => "192.168.1.20";
        public bool IsDifferentSubnet(string ip1, string ip2) => false;
        public string InvertIPAddress(string ipAddress) => string.Join(".", ipAddress.Split('.').Reverse());
        public Task<IEnumerable<NetworkDevice>> GetLocalTizenAddresses(CancellationToken cancellationToken = default, bool virtualScan = false) => throw new NotSupportedException();
        public Task<NetworkDevice?> ValidateManualTizenAddress(string ip, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> IsPortOpenAsync(string ip, int port, CancellationToken ct) => throw new NotSupportedException();
        public string? GetLocalIPAddress() => "192.168.1.20";
        public Task<IReadOnlyList<NetworkInterfaceOption>> GetNetworkInterfaceOptionsAsync() => throw new NotSupportedException();
        public string? GetActiveVpnAdapterName() => null;
        public bool LastScanBlockedByOs => false;
    }
}
