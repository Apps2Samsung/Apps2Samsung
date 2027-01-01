using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Apps2Samsung.Tests.Sdb;

/// <summary>
/// A stand-in for a Samsung TV's sdbd on a loopback port, speaking enough of the wire protocol for
/// the real engine and the real <c>TizenSdb.Core</c> to run against it. It keeps the one rule of
/// the TV that the engine has to live with: one connection at a time. A second connection is
/// taken and closed without an answer, which is what a TV does and what the engine reports as
/// "Remote closed stream".
/// </summary>
internal sealed class FakeSdbd : IAsyncDisposable
{
    private const uint Cnxn = 0x4e584e43, Open = 0x4e45504f, Okay = 0x59414b4f, Clse = 0x45534c43, Wrte = 0x45545257;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private int _active;
    private int _connections;
    private int _refused;

    /// <summary>Every service a client opened, with the number of the connection it came in on.</summary>
    public ConcurrentQueue<(int Connection, string Service)> Opened { get; } = new();

    /// <summary>What a shell command answers; the key is the command without <c>shell:</c>.</summary>
    public ConcurrentDictionary<string, string> Replies { get; } = new(StringComparer.Ordinal);

    /// <summary>Commands that answer only once their task here is completed.</summary>
    public ConcurrentDictionary<string, TaskCompletionSource> Holds { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Commands that make the fake close the whole connection instead of answering, as a TV does for
    /// <c>0 was_kill</c> and <c>0 debug</c> with an id it will not take.
    /// </summary>
    public ConcurrentDictionary<string, bool> ClosesConnection { get; } = new(StringComparer.Ordinal);

    private TcpClient? _current;

    /// <summary>Closes the connection a client holds, as a TV that drops the link.</summary>
    public void DropConnection() => Volatile.Read(ref _current)?.Close();

    public FakeSdbd()
    {
        _listener.Start();
        _accepting = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Connections that got as far as being served.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Connections closed unanswered because another one was open.</summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>True while a client holds the one connection.</summary>
    public bool Busy => Volatile.Read(ref _active) != 0;

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }

            if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            {
                Interlocked.Increment(ref _refused);
                client.Close();
                continue;
            }

            var number = Interlocked.Increment(ref _connections);
            Volatile.Write(ref _current, client);
            _ = Task.Run(() => ServeAsync(client, number));
        }
    }

    private async Task ServeAsync(TcpClient client, int number)
    {
        var writing = new SemaphoreSlim(1, 1);
        var services = new ConcurrentDictionary<uint, string>();
        uint nextId = 100;
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var header = new byte[24];
                while (true)
                {
                    await stream.ReadExactlyAsync(header, _stop.Token);
                    var command = BinaryPrimitives.ReadUInt32LittleEndian(header);
                    var arg0 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                    var arg1 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                    var payload = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12))];
                    await stream.ReadExactlyAsync(payload, _stop.Token);

                    switch (command)
                    {
                        case Cnxn:
                            await SendAsync(stream, writing, Cnxn, 0x02000000, 262044, Encoding.ASCII.GetBytes("device::FakeTV::0\0"));
                            break;

                        case Open:
                        {
                            var service = Encoding.UTF8.GetString(payload).TrimEnd('\0');
                            var remote = nextId++;
                            services[remote] = service;
                            Opened.Enqueue((number, service));
                            if (service.StartsWith("shell:", StringComparison.Ordinal) && ClosesConnection.ContainsKey(service["shell:".Length..]))
                                return;
                            await SendAsync(stream, writing, Okay, remote, arg0, []);
                            if (service.StartsWith("shell:", StringComparison.Ordinal))
                                _ = Task.Run(() => AnswerShellAsync(stream, writing, services, remote, arg0, service["shell:".Length..]));
                            // Any other service with a reply set for its whole name (appcmd:...).
                            else if (Replies.ContainsKey(service))
                                _ = Task.Run(() => AnswerShellAsync(stream, writing, services, remote, arg0, service));
                            break;
                        }

                        case Wrte:
                            // arg0 is the client's id, arg1 ours. A tunnel echoes what it is sent.
                            await SendAsync(stream, writing, Okay, arg1, arg0, []);
                            if (services.TryGetValue(arg1, out var opened) && opened.StartsWith("tcp:", StringComparison.Ordinal))
                                await SendAsync(stream, writing, Wrte, arg1, arg0, [.. "echo:"u8, .. payload]);
                            break;

                        case Clse:
                            if (services.TryRemove(arg1, out _))
                                await SendAsync(stream, writing, Clse, arg1, arg0, []);
                            break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // The client hung up, or the fake is being stopped.
        }
        finally
        {
            Volatile.Write(ref _active, 0);
        }
    }

    private async Task AnswerShellAsync(
        NetworkStream stream, SemaphoreSlim writing, ConcurrentDictionary<uint, string> services, uint remote, uint local, string command)
    {
        try
        {
            if (Holds.TryGetValue(command, out var hold))
                await hold.Task.WaitAsync(_stop.Token);
            var reply = Replies.TryGetValue(command, out var text) ? text : $"unknown command {command}\n";
            await SendAsync(stream, writing, Wrte, remote, local, Encoding.UTF8.GetBytes(reply));
            // Out of the table first: the client's own CLSE for this stream then gets no second one.
            services.TryRemove(remote, out _);
            await SendAsync(stream, writing, Clse, remote, local, []);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // The connection went away under the command: the client sees that for itself.
        }
    }

    private async Task SendAsync(NetworkStream stream, SemaphoreSlim writing, uint command, uint arg0, uint arg1, byte[] payload)
    {
        var packet = new byte[24 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, command);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), arg1);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), (uint)payload.Length);
        uint sum = 0;
        foreach (var b in payload)
            sum += b;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), sum);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), command ^ 0xffffffff);
        payload.CopyTo(packet, 24);

        await writing.WaitAsync(_stop.Token);
        try { await stream.WriteAsync(packet, _stop.Token); }
        finally { writing.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _accepting; } catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
