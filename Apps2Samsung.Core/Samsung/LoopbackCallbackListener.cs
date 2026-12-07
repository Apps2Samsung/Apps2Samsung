using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Samsung
{
    /// <summary>
    /// The TCP side of the sign-in callback for the heads that run their own listener (CLI, mobile):
    /// one port on both loopback addresses and nowhere else. A browser may resolve the redirect's
    /// "localhost" to ::1 or to 127.0.0.1, so both are served, but the port is never open to the
    /// network (GHSA-j94p-cg69-66rf: a dual-stack "any" bind let another host deliver a callback).
    /// </summary>
    public sealed class LoopbackCallbackListener : IDisposable
    {
        private readonly TcpListener _v4;
        private TcpListener? _v6;
        private Task<TcpClient>? _pendingV4;
        private Task<TcpClient>? _pendingV6;

        /// <param name="port">The port to listen on; 0 takes a free one (see <see cref="Port"/>).</param>
        public LoopbackCallbackListener(int port)
        {
            _v4 = new TcpListener(IPAddress.Loopback, port);
        }

        /// <summary>The port in use once started.</summary>
        public int Port => ((IPEndPoint)_v4.LocalEndpoint).Port;

        /// <summary>
        /// Binds 127.0.0.1 (a <see cref="SocketException"/> when the port is taken) and ::1 on the
        /// same port. A machine without IPv6 has no ::1 to serve, which is not an error.
        /// </summary>
        public void Start()
        {
            _v4.Start();
            if (!Socket.OSSupportsIPv6)
                return;

            var v6 = new TcpListener(IPAddress.IPv6Loopback, Port);
            try
            {
                v6.Start();
                _v6 = v6;
            }
            catch (SocketException)
            {
                // IPv6 switched off on the loopback interface: 127.0.0.1 alone carries the callback.
            }
        }

        /// <summary>The next connection on either loopback address.</summary>
        public async Task<TcpClient> AcceptTcpClientAsync(CancellationToken ct)
        {
            _pendingV4 ??= _v4.AcceptTcpClientAsync(ct).AsTask();
            if (_v6 is not null)
                _pendingV6 ??= _v6.AcceptTcpClientAsync(ct).AsTask();

            var done = _pendingV6 is null
                ? _pendingV4
                : await Task.WhenAny(_pendingV4, _pendingV6).ConfigureAwait(false);
            if (done == _pendingV4)
                _pendingV4 = null;
            else
                _pendingV6 = null;
            return await done.ConfigureAwait(false);
        }

        public void Stop()
        {
            try { _v4.Stop(); } catch { /* already stopped */ }
            try { _v6?.Stop(); } catch { /* already stopped */ }
        }

        public void Dispose() => Stop();
    }
}
