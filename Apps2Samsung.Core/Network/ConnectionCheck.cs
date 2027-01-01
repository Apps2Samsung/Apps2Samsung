using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Network
{
    /// <summary>How one address family of a host answered.</summary>
    public enum ReachState
    {
        /// <summary>A TLS connection on port 443 came up.</summary>
        Reachable,
        /// <summary>The name has no address of this family (github.com has no IPv6 one).</summary>
        NoAddress,
        /// <summary>There is an address, and it did not answer in time or refused.</summary>
        Failed,
    }

    /// <summary>One address family of one host.</summary>
    /// <param name="Address">The address that was tried last; null without one.</param>
    /// <param name="Milliseconds">How long the connection took, when it came up.</param>
    /// <param name="Error">Why it did not, in the system's words.</param>
    public sealed record FamilyReach(ReachState State, string? Address = null, long? Milliseconds = null, string? Error = null);

    /// <summary>What one host answered over IPv4 and over IPv6.</summary>
    /// <param name="DnsError">The name could not be looked up at all; both families are then <see cref="ReachState.Failed"/>.</param>
    public sealed record HostReach(string Host, FamilyReach IPv4, FamilyReach IPv6, string? DnsError = null);

    /// <summary>
    /// Settings &gt; Diagnostics &gt; Check connection: whether the addresses this app depends on answer
    /// from this device, per address family. A user whose IPv4 route was down saw every request to
    /// github.com time out while raw.githubusercontent.com (which also has IPv6 addresses) answered,
    /// and nothing in the app or its log said which of the two it was. Each host is looked up once and
    /// a TLS connection on port 443 is opened to an IPv4 and to an IPv6 address of it. The certificate
    /// is not judged here: this asks whether the address answers, the requests themselves check the rest.
    /// </summary>
    public static class ConnectionCheck
    {
        /// <summary>The hosts the catalog, the update check and the downloads go to.</summary>
        public static readonly IReadOnlyList<string> Hosts = new[]
        {
            "apps2samsung.com",
            "github.com",
            "api.github.com",
            "raw.githubusercontent.com",
        };

        /// <summary>How long one lookup and one connection each get.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);

        /// <summary>How many addresses of one family are tried before it counts as failed.</summary>
        private const int AddressesPerFamily = 2;

        /// <summary>
        /// Checks every host, side by side. Never throws for a host that does not answer; the result
        /// is also written to the debug log, so a shared log carries it.
        /// </summary>
        /// <param name="resolve">Override for tests; the system's lookup otherwise.</param>
        /// <param name="connect">Override for tests: completes when the address answers, throws when it does not.</param>
        public static async Task<IReadOnlyList<HostReach>> RunAsync(
            IEnumerable<string>? hosts = null,
            TimeSpan? timeout = null,
            Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
            Func<string, IPAddress, CancellationToken, Task>? connect = null,
            CancellationToken ct = default)
        {
            var wait = timeout ?? DefaultTimeout;
            resolve ??= (host, token) => Dns.GetHostAddressesAsync(host, token);
            connect ??= ConnectTlsAsync;

            var results = await Task.WhenAll((hosts ?? Hosts).Select(h => CheckAsync(h, wait, resolve, connect, ct))).ConfigureAwait(false);
            foreach (var result in results)
                Trace.WriteLine("[connection] " + Describe(result));
            Trace.WriteLine("[connection] verdict: " + VerdictOf(results));
            return results;
        }

        private static async Task<HostReach> CheckAsync(string host, TimeSpan wait,
            Func<string, CancellationToken, Task<IPAddress[]>> resolve,
            Func<string, IPAddress, CancellationToken, Task> connect, CancellationToken ct)
        {
            IPAddress[] addresses;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(wait);
                addresses = await resolve(host, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var reason = ex is OperationCanceledException ? $"no answer within {wait.TotalSeconds:0} s" : ex.Message;
                var failed = new FamilyReach(ReachState.Failed, Error: reason);
                return new HostReach(host, failed, failed, reason);
            }

            var v4 = FamilyAsync(host, addresses, AddressFamily.InterNetwork, wait, connect, ct);
            var v6 = FamilyAsync(host, addresses, AddressFamily.InterNetworkV6, wait, connect, ct);
            return new HostReach(host, await v4.ConfigureAwait(false), await v6.ConfigureAwait(false));
        }

        private static async Task<FamilyReach> FamilyAsync(string host, IPAddress[] addresses, AddressFamily family, TimeSpan wait,
            Func<string, IPAddress, CancellationToken, Task> connect, CancellationToken ct)
        {
            var mine = addresses.Where(a => a.AddressFamily == family).Take(AddressesPerFamily).ToList();
            if (mine.Count == 0)
                return new FamilyReach(ReachState.NoAddress);

            FamilyReach last = new(ReachState.Failed);
            foreach (var address in mine)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(wait);
                    await connect(host, address, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                    return new FamilyReach(ReachState.Reachable, address.ToString(), clock.ElapsedMilliseconds);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    var reason = ex is OperationCanceledException ? $"no answer within {wait.TotalSeconds:0} s" : ex.Message;
                    last = new FamilyReach(ReachState.Failed, address.ToString(), Error: reason);
                }
            }
            return last;
        }

        // A TCP connection and a TLS handshake, as a request would make them. Any certificate is
        // taken: a filter that swaps the certificate still means the address answers, and the
        // requests themselves report a certificate that does not hold.
        private static async Task ConnectTlsAsync(string host, IPAddress address, CancellationToken ct)
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(address, 443), ct).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await using var tls = new SslStream(stream, leaveInnerStreamOpen: true, (_, _, _, _) => true);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false);
        }

        /// <summary>What the results add up to.</summary>
        public enum Verdict
        {
            /// <summary>Every address there is answered.</summary>
            AllGood,
            /// <summary>Nothing answered over IPv4 while IPv6 did: GitHub itself is IPv4 only, so installs fail.</summary>
            IPv4Down,
            /// <summary>IPv4 is fine, the IPv6 addresses did not answer: harmless for this app, it falls back.</summary>
            IPv6Down,
            /// <summary>Nothing answered at all.</summary>
            Nothing,
            /// <summary>A mix that fits none of the above.</summary>
            Mixed,
        }

        public static Verdict VerdictOf(IReadOnlyList<HostReach> results)
        {
            var v4 = results.Select(r => r.IPv4).Where(f => f.State != ReachState.NoAddress).ToList();
            var v6 = results.Select(r => r.IPv6).Where(f => f.State != ReachState.NoAddress).ToList();
            var v4Up = v4.Count(f => f.State == ReachState.Reachable);
            var v6Up = v6.Count(f => f.State == ReachState.Reachable);

            if (v4Up == 0 && v6Up == 0)
                return Verdict.Nothing;
            if (v4Up == v4.Count && v6Up == v6.Count)
                return Verdict.AllGood;
            if (v4Up == 0)
                return Verdict.IPv4Down;
            if (v4Up == v4.Count && v6Up == 0)
                return Verdict.IPv6Down;
            return Verdict.Mixed;
        }

        /// <summary>The en.json key for a verdict.</summary>
        public static string VerdictKey(Verdict verdict) => verdict switch
        {
            Verdict.AllGood => "connectionVerdictAllGood",
            Verdict.IPv4Down => "connectionVerdictIPv4Down",
            Verdict.IPv6Down => "connectionVerdictIPv6Down",
            Verdict.Nothing => "connectionVerdictNothing",
            _ => "connectionVerdictMixed",
        };

        /// <summary>
        /// The report a head shows: one line per host, then the verdict. <paramref name="localize"/>
        /// turns an en.json key into its text.
        /// </summary>
        public static IReadOnlyList<string> Report(IReadOnlyList<HostReach> results, Func<string, string> localize)
        {
            ArgumentNullException.ThrowIfNull(results);
            ArgumentNullException.ThrowIfNull(localize);
            var lines = new List<string>(results.Count + 1);
            foreach (var r in results)
            {
                lines.Add(r.DnsError is not null
                    ? string.Format(localize("connectionLineNoLookup"), r.Host, r.DnsError)
                    : string.Format(localize("connectionLine"), r.Host, Family(r.IPv4, localize), Family(r.IPv6, localize)));
            }
            lines.Add(localize(VerdictKey(VerdictOf(results))));
            return lines;
        }

        private static string Family(FamilyReach reach, Func<string, string> localize) => reach.State switch
        {
            ReachState.Reachable => string.Format(localize("connectionFamilyOk"), reach.Milliseconds ?? 0),
            ReachState.NoAddress => localize("connectionFamilyNoAddress"),
            _ => string.Format(localize("connectionFamilyFailed"), reach.Error ?? "?"),
        };

        /// <summary>One host in plain English, for the debug log and the CLI.</summary>
        public static string Describe(HostReach reach)
        {
            if (reach.DnsError is not null)
                return $"{reach.Host}: the name could not be looked up ({reach.DnsError})";
            return $"{reach.Host}: IPv4 {Plain(reach.IPv4)}, IPv6 {Plain(reach.IPv6)}";
        }

        private static string Plain(FamilyReach reach) => reach.State switch
        {
            ReachState.Reachable => $"works ({reach.Address}, {reach.Milliseconds} ms)",
            ReachState.NoAddress => "has no address",
            _ => $"no answer ({reach.Address}: {reach.Error})",
        };
    }
}
