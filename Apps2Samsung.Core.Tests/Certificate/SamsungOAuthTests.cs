using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Samsung;

namespace Apps2Samsung.Tests.Certificate;

/// <summary>
/// The sign-in callback's two guards (GHSA-j94p-cg69-66rf): a state made per attempt that the
/// callback has to hand back, and a listener that only the machine itself can reach.
/// </summary>
public class SamsungOAuthTests
{
    [Fact]
    public void EveryAttemptGetsItsOwnState()
    {
        var first = SamsungOAuth.NewState();
        var second = SamsungOAuth.NewState();

        Assert.Equal(32, first.Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TheAuthorizeUrlCarriesTheAttemptsState()
    {
        var state = SamsungOAuth.NewState();

        var url = SamsungOAuth.BuildAuthorizeUrl(SamsungOAuth.LoopbackRedirectUri, state);

        Assert.Contains($"&state={state}&", url);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A4794%2Fsignin%2Fcallback", url);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdee", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "accountcheckdogeneratedstatetext", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "", false)]
    [InlineData("0123456789abcdef0123456789abcdef", null, false)]
    [InlineData("", "", false)]
    [InlineData(null, null, false)]
    public void OnlyTheStateThatWasSentIsAccepted(string? expected, string? actual, bool valid)
    {
        Assert.Equal(valid, SamsungOAuth.IsValidState(expected, actual));
    }

    [Fact]
    public async Task TheListenerAnswersOnLoopback()
    {
        using var listener = new LoopbackCallbackListener(0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var accept = listener.AcceptTcpClientAsync(timeout.Token);
        using var caller = new TcpClient(AddressFamily.InterNetwork);
        await caller.ConnectAsync(IPAddress.Loopback, listener.Port, timeout.Token);
        using var served = await accept;

        Assert.True(IPAddress.IsLoopback(((IPEndPoint)served.Client.LocalEndPoint!).Address));
    }

    [Fact]
    public async Task TheListenerIsNotReachableFromTheNetwork()
    {
        var lanAddress = await FindLanAddressAsync();
        if (lanAddress is null)
            return;   // no network interface on this machine: nothing to reach it over

        using var listener = new LoopbackCallbackListener(0);
        listener.Start();

        using var caller = new TcpClient(AddressFamily.InterNetwork);
        await Assert.ThrowsAnyAsync<SocketException>(() => caller.ConnectAsync(lanAddress, listener.Port));
    }

    private static async Task<IPAddress?> FindLanAddressAsync()
    {
        try
        {
            foreach (var address in await Dns.GetHostAddressesAsync(Dns.GetHostName()))
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                    return address;
        }
        catch (SocketException)
        {
            // host name does not resolve: treated as no network
        }
        return null;
    }
}
