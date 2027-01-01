using System.Collections.Concurrent;

namespace Apps2Samsung.Network
{
    /// <summary>
    /// Hosts that just failed to connect (#1267). A catalog load asks one host for dozens of sources,
    /// one after another; when the first request cannot even set up a connection, every next one
    /// would wait out the same timeout, and the load takes minutes to say what was known after one
    /// try. This is for the length of one load: a new load, by itself or because someone pressed
    /// Refresh, clears it and tries every host again. The window is the backstop for a head that
    /// forgets to.
    /// </summary>
    public sealed class UnreachableHosts
    {
        /// <summary>How long a host is left alone after a connection to it failed.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

        private readonly ConcurrentDictionary<string, DateTimeOffset> _until = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<DateTimeOffset> _now;

        public UnreachableHosts(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);

        public void Mark(string host) => _until[host] = _now() + Window;

        /// <summary>Forgets every host: the next request to each one is a real try.</summary>
        public void Clear() => _until.Clear();

        public bool Contains(string host)
        {
            if (!_until.TryGetValue(host, out var until))
                return false;
            if (_now() < until)
                return true;
            _until.TryRemove(host, out _);
            return false;
        }

        /// <summary>
        /// Whether a failed request never reached the server: a timeout, or an error without an HTTP
        /// status. An answer with an error status (a rate limit, a 404) is a host that is there.
        /// </summary>
        public static bool IsConnectFailure(Exception ex) =>
            ex is OperationCanceledException or TimeoutException
            || (ex is HttpRequestException { StatusCode: null });

        /// <summary>The host of an address; null when it is not an absolute one.</summary>
        public static string? HostOf(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;
    }
}
