using System.Net;
using System.Net.Sockets;
using System.Text;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.Tests.Sdb;

// A TV's sdbd takes one developer connection at a time. With the debug agent attached (a tunnel
// open), every command used to go out on a second connection, which the TV closed unanswered:
// the toolbox could not read the TV's app list, so no app was marked "Not in the TV's list" and
// none got an Uninstall button (a tester's 2018 set, 2027-01-01). Now the app list and the
// uninstalls go over the open tunnel's connection. Other commands do not: some make the TV close
// the whole connection, which would take the attached agent with it. These run the real engine
// and the real TizenSdb.Core against a fake sdbd that keeps the one-connection rule.
public sealed class InProcessSdbEngineTunnelTests : IAsyncLifetime
{
    private const string Tv = "127.0.0.1";
    private readonly FakeSdbd _tv = new();
    private readonly InProcessSdbEngine _engine = new();

    public Task InitializeAsync()
    {
        // A TV whose Host PC IP is 127.0.0.1 is reached on a port of its own: that is the hook that
        // points the engine at the fake.
        SdbEndpoint.SetRelayPort(Tv, _tv.Port);
        SdbEndpoint.Remember(Tv, "127.0.0.1");
        _tv.Replies["0 getduid"] = "FAKEDUID0001\n";
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        await _tv.DisposeAsync();
        SdbEndpoint.Forget(Tv);
        SdbEndpoint.SetRelayPort(Tv, SdbEndpoint.DefaultRelayPort);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<string> EchoAsync(NetworkStream stream, string text)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text));
        var want = "echo:" + text;
        var buffer = new byte[want.Length];
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await stream.ReadExactlyAsync(buffer, limit.Token);
        return Encoding.ASCII.GetString(buffer);
    }

    private int ConnectionOf(string service) => _tv.Opened.Last(o => o.Service == service).Connection;

    [Fact]
    public async Task TheFake_RefusesASecondConnection_LikeATv()
    {
        using var first = new TcpClient();
        await first.ConnectAsync(IPAddress.Loopback, _tv.Port);
        await WaitUntilAsync(() => _tv.Busy);

        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, _tv.Port);
        var read = await second.GetStream().ReadAsync(new byte[1]);

        Assert.Equal(0, read);
        Assert.Equal(1, _tv.Refused);
    }

    private const string EmptyList = "get app list...\napps count: 0\nspend time for wascmd is [9]ms\n";

    private async Task<(IAsyncDisposable Forward, TcpClient Client)> OpenTunnelAsync(int remotePort = 9999)
    {
        var local = FreePort();
        var forward = await _engine.ForwardAsync(Tv, local, remotePort);
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, local);
        Assert.Equal("echo:hello", await EchoAsync(client.GetStream(), "hello"));
        return (forward, client);
    }

    [Fact]
    public async Task TheAppList_WhileATunnelIsOpen_RunsOnTheTunnelsConnection()
    {
        _tv.Replies["0 vd_applist"] = EmptyList;
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;
        var refusedBefore = _tv.Refused;

        var result = await _engine.AppsAsync(Tv);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("apps count: 0", result.Output);
        Assert.Equal(ConnectionOf("tcp:9999"), ConnectionOf("shell:0 vd_applist"));
        Assert.Equal(refusedBefore, _tv.Refused);
        // The tunnel is still up after the command.
        Assert.Equal("echo:again", await EchoAsync(client.GetStream(), "again"));
    }

    [Fact]
    public async Task BothUninstalls_WhileATunnelIsOpen_RunOnTheTunnelsConnection()
    {
        _tv.Replies["0 vd_appuninstall Pkg0000001.App"] = "uninstall completed\n";
        _tv.Replies["0 appuninstall Pkg0000001"] = "key[end] val[ok]\n";
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;

        var service = await _engine.UninstallAsync(Tv, "Pkg0000001.App");
        var packageManager = await _engine.ShellAsync(Tv, "0 appuninstall Pkg0000001");

        Assert.Equal(0, service.ExitCode);
        Assert.Contains("uninstall completed", service.Output);
        Assert.Equal(0, packageManager.ExitCode);
        Assert.Contains("val[ok]", packageManager.Output);
        Assert.Single(_tv.Opened.Select(o => o.Connection).Distinct());
    }

    // `0 was_kill` and `0 debug` for an id the TV will not take make it close the whole connection
    // (#659). On the tunnels' connection that would end the attached agent, so such a command
    // keeps to a connection of its own, where the TV refuses it and the tunnel lives on.
    [Fact]
    public async Task ACommandThatMayCloseTheConnection_StaysOffTheTunnel_AndTheTunnelLives()
    {
        _tv.ClosesConnection["0 was_kill Nope000001.App"] = true;
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;

        var result = await _engine.ShellAsync(Tv, "0 was_kill Nope000001.App");

        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain(_tv.Opened, o => o.Service == "shell:0 was_kill Nope000001.App");
        Assert.Equal("echo:alive", await EchoAsync(client.GetStream(), "alive"));
    }

    [Theory]
    [InlineData("0 appuninstall Pkg0000001", true)]
    [InlineData("0 appuninstall", false)]
    [InlineData("0 was_kill Pkg0000001.App", false)]
    [InlineData("0 debug Pkg0000001.App", false)]
    [InlineData("0 execute Pkg0000001.App", false)]
    [InlineData("0 getduid", false)]
    public void OnlyThePackageManagersUninstall_IsAShellCommandThatSharesTheTunnel(string command, bool shares) =>
        Assert.Equal(shares, InProcessSdbEngine.SharesTunnel(command));

    // The TV dropped the tunnels' connection and nobody has closed the tunnel yet: the command must
    // not stay stuck on the dead connection.
    [Fact]
    public async Task ADeadTunnelConnection_DoesNotKeepTheUninstallFromAConnectionOfItsOwn()
    {
        _tv.Replies["0 vd_appuninstall Pkg0000001.App"] = "uninstall completed\n";
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;
        var tunnelConnection = ConnectionOf("tcp:9999");
        _tv.DropConnection();
        await WaitUntilAsync(() => !_tv.Busy);

        var result = await _engine.UninstallAsync(Tv, "Pkg0000001.App");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("uninstall completed", result.Output);
        Assert.NotEqual(tunnelConnection, ConnectionOf("shell:0 vd_appuninstall Pkg0000001.App"));
    }

    [Fact]
    public async Task ADeadTunnelConnection_DoesNotKeepTheAppListFromAConnectionOfItsOwn()
    {
        _tv.Replies["0 vd_applist"] = EmptyList;
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;
        var tunnelConnection = ConnectionOf("tcp:9999");
        _tv.DropConnection();
        await WaitUntilAsync(() => !_tv.Busy);

        var result = await _engine.AppsAsync(Tv);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("apps count: 0", result.Output);
        Assert.NotEqual(tunnelConnection, ConnectionOf("shell:0 vd_applist"));
    }

    // A refusal on the tunnel's connection is the answer: no plain shell command follows it there
    // (a retail TV drops those, and one that drops the whole connection would end the agent).
    [Fact]
    public async Task ARefusedUninstall_OnTheTunnel_SendsNoPlainShellCommand()
    {
        _tv.Replies["0 vd_appuninstall Pkg0000001.App"] = "app_id[Pkg0000001.App] uninstall failed[132]\n";
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;

        var result = await _engine.UninstallAsync(Tv, "Pkg0000001.App");

        Assert.Contains("uninstall failed[132]", $"{result.Output} {result.Error}");
        Assert.DoesNotContain(_tv.Opened, o => o.Service.Contains("pkgcmd", StringComparison.Ordinal));
        Assert.Single(_tv.Opened, o => o.Service == "shell:0 vd_appuninstall Pkg0000001.App");
        Assert.Equal("echo:alive", await EchoAsync(client.GetStream(), "alive"));
    }

    [Fact]
    public async Task AnAppListTheTvDoesNotGive_OnTheTunnel_SendsNoPlainShellCommand()
    {
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;

        await _engine.AppsAsync(Tv);

        Assert.All(_tv.Opened.Where(o => o.Service.StartsWith("shell:", StringComparison.Ordinal)),
            o => Assert.Equal("shell:0 vd_applist", o.Service));
    }

    [Theory]
    [InlineData("Remote closed channel before sending OKAY", false)]
    [InlineData("Remote opened channel but did not supply remote id", false)]
    [InlineData("uninstall failed[132]", false)]
    [InlineData("Remote closed stream while reading", true)]
    [InlineData("Unable to write data to the transport connection: Broken pipe.", true)]
    [InlineData("Unable to read data from the transport connection: Connection reset by peer.", true)]
    public void ARefusedChannel_IsNotAConnectionThatIsGone(string text, bool gone) =>
        Assert.Equal(gone, InProcessSdbEngine.ConnectionIsGone(text));

    [Fact]
    public async Task TheAppCommandService_GivesItsAnswer_WithAndWithoutATunnel()
    {
        const string service = "appcmd:uninstall:Pkg0000001";
        _tv.Replies[service] = "\nappcmd_exitcode:0\n";

        var alone = await _engine.ServiceAsync(Tv, service);
        Assert.True(alone.ExitCode == 0, alone.Output);
        Assert.Contains("appcmd_exitcode:0", alone.Output);

        // As every caller does before it opens a tunnel: the pooled connection is let go first.
        await _engine.DisconnectAsync(Tv);
        await WaitUntilAsync(() => !_tv.Busy);
        var (forward, client) = await OpenTunnelAsync();
        await using var _ = forward;
        using var __ = client;
        var shared = await _engine.ServiceAsync(Tv, service);

        Assert.True(shared.ExitCode == 0, shared.Output);
        Assert.Contains("appcmd_exitcode:0", shared.Output);
        Assert.Equal(ConnectionOf("tcp:9999"), _tv.Opened.Last(o => o.Service == service).Connection);
        Assert.Equal("echo:alive", await EchoAsync(client.GetStream(), "alive"));
    }

    [Fact]
    public async Task ACommandStillRunning_WhenTheLastTunnelCloses_KeepsItsConnection()
    {
        const string command = "0 appuninstall Slow000001";
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tv.Replies[command] = "done\n";
        _tv.Holds[command] = hold;
        var forward = await _engine.ForwardAsync(Tv, FreePort(), 9999);

        var running = _engine.ShellAsync(Tv, command);
        await WaitUntilAsync(() => _tv.Opened.Any(o => o.Service == "shell:" + command));
        await forward.DisposeAsync();
        Assert.False(running.IsCompleted);
        hold.SetResult();
        var result = await running;

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("done", result.Output);
        Assert.Equal(0, _tv.Refused);
    }

    [Fact]
    public async Task AfterTheTunnelCloses_TheAppListGoesBackToAConnectionOfItsOwn()
    {
        _tv.Replies["0 vd_applist"] = EmptyList;
        var forward = await _engine.ForwardAsync(Tv, FreePort(), 9999);
        Assert.Equal(0, (await _engine.AppsAsync(Tv)).ExitCode);
        var during = ConnectionOf("shell:0 vd_applist");
        await forward.DisposeAsync();

        var result = await _engine.AppsAsync(Tv);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("apps count: 0", result.Output);
        Assert.NotEqual(during, ConnectionOf("shell:0 vd_applist"));
    }

    [Fact]
    public async Task TwoTunnelsAndTheAppList_ShareOneConnection()
    {
        _tv.Replies["0 vd_applist"] = EmptyList;
        var (a, ca) = await OpenTunnelAsync(9001);
        var (b, cb) = await OpenTunnelAsync(9002);
        await using var _ = a;
        await using var __ = b;
        using var ___ = ca;
        using var ____ = cb;

        var result = await _engine.AppsAsync(Tv);

        Assert.Equal(0, result.ExitCode);
        Assert.Single(_tv.Opened.Select(o => o.Connection).Distinct());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "the fake TV never got there");
            await Task.Delay(20);
        }
    }
}
