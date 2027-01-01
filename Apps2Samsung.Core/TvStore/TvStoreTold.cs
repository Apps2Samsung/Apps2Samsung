using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Catalog;
using Apps2Samsung.Install;
using Apps2Samsung.Models;

namespace Apps2Samsung.TvStore
{
    /// <summary>One app TV-Store is told about: the package id it has on the TV, the catalog file it really is, and the version seen there.</summary>
    public sealed record TvStoreToldApp(string PackageId, string CatalogKey, string Version);

    /// <summary>
    /// Tells TV-Store on a TV which catalog file sits under a package id there (TV-Store 0.3.68,
    /// <c>POST /told</c>). An app and its forks are built with one package id, and an Apps2Samsung from
    /// before 3.3.4 put the original under the id it had remembered for a fork's file. TV-Store has
    /// only the id to go by and names the fork; this head has the install written down
    /// (<see cref="CatalogMatch.UnderAnotherFilesId"/>). TV-Store believes it while the TV still has
    /// that version under that id.
    /// </summary>
    public static class TvStoreTold
    {
        private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>What to tell about one app of the TV's list, or null when there is nothing to say about it.</summary>
        public static TvStoreToldApp? For(InstalledApp? app, CatalogMatch? match)
        {
            if (app is null || match is not { UnderAnotherFilesId: true } || string.IsNullOrWhiteSpace(app.Version))
                return null;
            var dot = app.TizenId?.IndexOf('.') ?? -1;
            var key = PackageIdCollisions.CatalogKey(match.Release, match.Asset);
            return dot > 0 && key is not null ? new TvStoreToldApp(app.TizenId![..dot], key, app.Version.Trim()) : null;
        }

        /// <summary>
        /// Sends it. Nothing is sent for an empty list. Never throws: a TV without TV-Store, one that
        /// is closed, or one older than 0.3.68 simply does not take it, and the next read of the TV's
        /// list says it again.
        /// </summary>
        public static async Task<bool> SendAsync(string tvIp, IEnumerable<TvStoreToldApp?> apps, CancellationToken ct = default, int port = TvStoreUpload.Port)
        {
            var list = apps?.Where(a => a is not null).Select(a => a!).ToList() ?? new List<TvStoreToldApp>();
            if (list.Count == 0 || string.IsNullOrWhiteSpace(tvIp))
                return false;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var body = new { apps = list.Select(a => new { packageId = a.PackageId, catalogKey = a.CatalogKey, version = a.Version }) };
                using var response = await Http.PostAsJsonAsync(new Uri($"http://{tvIp}:{port}/told"), body, cts.Token).ConfigureAwait(false);
                Trace.WriteLine($"[TvStore] told {tvIp} what is under {string.Join(", ", list.Select(a => $"{a.PackageId} ({a.CatalogKey} v{a.Version})"))}: HTTP {(int)response.StatusCode}");
                return response.IsSuccessStatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                Trace.WriteLine($"[TvStore] could not tell {tvIp} what is under {string.Join(", ", list.Select(a => a.PackageId))}: {ex.Message}");
                return false;
            }
        }
    }
}
