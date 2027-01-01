using System.Net;
using System.Net.Sockets;

namespace Apps2Samsung.Network
{
    /// <summary>
    /// How the heads' HTTP clients set up a connection (#1267), in place of .NET's own way, which
    /// stalled for one user while <c>curl</c> answered at once.
    /// <list type="bullet">
    /// <item>IPv4 and IPv6 addresses are looked up as two separate questions. One lookup for both
    /// sends two queries together, and some routers and resolvers drop one of them, which stalls the
    /// lookup for seconds per try.</item>
    /// <item>Both families are tried, IPv6 first and IPv4 a moment later, and the first connection
    /// that comes up is used. .NET tries the addresses one after another, so a dead IPv6 route cost
    /// the whole timeout before IPv4 got a turn.</item>
    /// <item>Setting up a connection has a limit of its own, far below the limit for a whole
    /// request: a host that does not connect is known within seconds.</item>
    /// </list>
    /// </summary>
    public static class RacingConnect
    {
        /// <summary>How long setting up one connection may take, lookups included.</summary>
        public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        /// <summary>How long IPv4 waits for IPv6 to come up first.</summary>
        public static readonly TimeSpan HeadStart = TimeSpan.FromMilliseconds(250);

        private const int AddressesPerFamily = 2;

        /// <summary>A handler for an <see cref="HttpClient"/> that connects this way.</summary>
        public static SocketsHttpHandler CreateHandler() => new()
        {
            ConnectCallback = ConnectAsync,
            ConnectTimeout = Limit,
        };

        /// <summary>For <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
        public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var endPoint = context.DnsEndPoint;
            Socket socket;
            if (IPAddress.TryParse(endPoint.Host, out var literal))
                socket = await OpenAsync(literal, endPoint.Port, cancellationToken).ConfigureAwait(false);
            else
                socket = await RaceAsync(
                    (family, token) => Dns.GetHostAddressesAsync(endPoint.Host, family, token),
                    (address, token) => OpenAsync(address, endPoint.Port, token),
                    HeadStart, Limit, cancellationToken, lost: other => other.Dispose()).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }

        private static async Task<Socket> OpenAsync(IPAddress address, int port, CancellationToken cancellationToken)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The race itself, apart from sockets so it can be tested. Looks both families up side by
        /// side, connects to IPv6 first and to IPv4 after <paramref name="headStart"/> (or at once
        /// when IPv6 has no address or failed), and gives the first connection that comes up. A
        /// connection that comes up after another one won goes to <paramref name="lost"/>.
        /// Throws <see cref="HttpRequestException"/> when none does within <paramref name="limit"/>.
        /// </summary>
        internal static async Task<T> RaceAsync<T>(
            Func<AddressFamily, CancellationToken, Task<IPAddress[]>> resolve,
            Func<IPAddress, CancellationToken, Task<T>> connect,
            TimeSpan headStart, TimeSpan limit, CancellationToken cancellationToken, Action<T>? lost = null)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(limit);
            var token = cts.Token;

            async Task<T> Family(AddressFamily family, Task? wait)
            {
                var lookup = resolve(family, token);
                if (wait is not null)
                    await wait.ConfigureAwait(false);
                var addresses = await lookup.WaitAsync(token).ConfigureAwait(false);
                Exception? last = null;
                foreach (var address in addresses.Where(a => a.AddressFamily == family).Take(AddressesPerFamily))
                {
                    try
                    {
                        return await connect(address, token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        last = e;
                    }
                }
                throw last ?? new SocketException((int)SocketError.HostNotFound);
            }

            var v6 = Family(AddressFamily.InterNetworkV6, null);
            // IPv4 starts when IPv6 has had its head start, or sooner when IPv6 is already out.
            var v4 = Family(AddressFamily.InterNetwork, Task.WhenAny(v6, Task.Delay(headStart, token)));

            var pending = new List<Task<T>> { v6, v4 };
            Exception? failure = null;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                if (done.IsCompletedSuccessfully)
                {
                    cts.Cancel();
                    foreach (var other in pending)
                        _ = other.ContinueWith(t => { if (t.IsCompletedSuccessfully) lost?.Invoke(t.Result); else _ = t.Exception; }, TaskScheduler.Default);
                    return done.Result;
                }
                // The first real reason is the one worth telling; a cancel after it says nothing.
                var reason = done.Exception?.GetBaseException();
                if (failure is null || failure is OperationCanceledException)
                    failure = reason ?? failure;
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw failure is OperationCanceledException or null
                ? new HttpRequestException($"No connection came up within {limit.TotalSeconds:0} seconds.", new TimeoutException())
                : new HttpRequestException(failure.Message, failure);
        }
    }
}
