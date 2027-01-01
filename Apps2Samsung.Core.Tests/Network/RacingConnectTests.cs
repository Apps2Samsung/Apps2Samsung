using System.Net;
using System.Net.Sockets;
using Apps2Samsung.Network;

namespace Apps2Samsung.Tests.Network;

/// <summary>
/// The connection race (#1267): two lookups, both families tried, the first that comes up wins, and
/// a limit that makes a dead host known in seconds.
/// </summary>
public sealed class RacingConnectTests
{
    private static readonly IPAddress V4 = IPAddress.Parse("192.0.2.1"), V6 = IPAddress.Parse("2001:db8::1");
    private static readonly TimeSpan Head = TimeSpan.FromMilliseconds(30), Limit = TimeSpan.FromSeconds(2);

    private static Task<IPAddress[]> Both(AddressFamily family, CancellationToken _) =>
        Task.FromResult(family == AddressFamily.InterNetwork ? new[] { V4 } : new[] { V6 });

    private static async Task<T> Never<T>(CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException();
    }

    [Fact]
    public async Task IPv6_wins_when_it_comes_up_at_once()
    {
        var tried = new List<IPAddress>();
        var won = await RacingConnect.RaceAsync(Both, (address, _) => { lock (tried) tried.Add(address); return Task.FromResult(address); }, Head, Limit, default);

        Assert.Equal(V6, won);
    }

    [Fact]
    public async Task A_dead_IPv6_route_does_not_keep_IPv4_waiting()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var won = await RacingConnect.RaceAsync(Both,
            (address, token) => address.AddressFamily == AddressFamily.InterNetworkV6 ? Never<IPAddress>(token) : Task.FromResult(address),
            Head, Limit, default);

        Assert.Equal(V4, won);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_lookup_that_never_answers_for_one_family_does_not_stop_the_other()
    {
        var won = await RacingConnect.RaceAsync(
            (family, token) => family == AddressFamily.InterNetworkV6 ? Never<IPAddress[]>(token) : Task.FromResult(new[] { V4 }),
            (address, _) => Task.FromResult(address), Head, Limit, default);

        Assert.Equal(V4, won);
    }

    [Fact]
    public async Task No_IPv6_address_means_IPv4_goes_at_once()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var won = await RacingConnect.RaceAsync(
            (family, _) => Task.FromResult(family == AddressFamily.InterNetwork ? new[] { V4 } : Array.Empty<IPAddress>()),
            (address, _) => Task.FromResult(address), TimeSpan.FromSeconds(30), Limit, default);

        Assert.Equal(V4, won);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_host_that_refuses_gives_the_reason()
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => RacingConnect.RaceAsync<IPAddress>(Both,
            (_, _) => Task.FromException<IPAddress>(new SocketException((int)SocketError.ConnectionRefused)), Head, Limit, default));

        Assert.IsType<SocketException>(error.InnerException);
        Assert.Null(error.StatusCode);   // counts as "never reached the server" for UnreachableHosts
        Assert.True(UnreachableHosts.IsConnectFailure(error));
    }

    [Fact]
    public async Task A_host_that_never_answers_is_given_up_at_the_limit()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => RacingConnect.RaceAsync(Both,
            (_, token) => Never<IPAddress>(token), Head, TimeSpan.FromMilliseconds(200), default));

        Assert.Contains("No connection came up", error.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task The_connection_that_comes_up_second_is_handed_back()
    {
        var lost = new TaskCompletionSource<IPAddress>();
        var won = await RacingConnect.RaceAsync(Both,
            async (address, _) =>
            {
                if (address.AddressFamily == AddressFamily.InterNetworkV6)
                    await Task.Delay(150);   // comes up late, and ignores the cancel as a real socket can
                return address;
            }, Head, Limit, default, lost: address => lost.TrySetResult(address));

        Assert.Equal(V4, won);
        Assert.Equal(V6, await lost.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    // Against a real listener on this machine: the handler connects and a request goes through.
    [Fact]
    public async Task The_handler_connects_for_real()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
        });

        using var http = new HttpClient(RacingConnect.CreateHandler()) { Timeout = TimeSpan.FromSeconds(5) };
        Assert.Equal("ok", await http.GetStringAsync($"http://localhost:{port}/"));
        Assert.Equal("ok", await Task.Run(async () =>
        {
            using var again = new TcpListener(IPAddress.Loopback, 0);
            again.Start();
            int p = ((IPEndPoint)again.LocalEndpoint).Port;
            var s = Task.Run(async () =>
            {
                using var c = await again.AcceptTcpClientAsync();
                var st = c.GetStream();
                _ = await st.ReadAsync(new byte[4096]);
                await st.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
            });
            using var h = new HttpClient(RacingConnect.CreateHandler()) { Timeout = TimeSpan.FromSeconds(5) };
            var text = await h.GetStringAsync($"http://127.0.0.1:{p}/");   // an address, not a name
            await s;
            return text;
        }));
        await server;
    }
}
