using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Models;

namespace Apps2Samsung.Plugins
{
    /// <summary>Where a plugin comes from: the signed catalog lists it, or the user added its address.</summary>
    public enum StorePluginOrigin { Catalog, User }

    /// <summary>One plugin a head knows: where it is, whether it is on, and its file when that loaded.</summary>
    /// <param name="Plugin">Null when the file did not come or is not a plugin; <paramref name="Error"/> says why.</param>
    public sealed record StorePluginEntry(string Id, string Url, StorePluginOrigin Origin, bool On, StorePlugin? Plugin, string? Error)
    {
        public string Name => Plugin?.Name ?? Id;
    }

    /// <summary>A plugin the user added by its address.</summary>
    public sealed class AddedPlugin
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// What a head keeps about plugins, as JSON in its settings: the ones added by address, the
    /// catalog's that were turned off, and the added ones that were turned on. A plugin of the
    /// catalog is on unless turned off; an added one is off unless turned on.
    /// </summary>
    public sealed class StorePluginSettings
    {
        public const int MaxAdded = 12;

        [JsonPropertyName("added")] public List<AddedPlugin> Added { get; set; } = new();
        [JsonPropertyName("off")] public List<string> Off { get; set; } = new();
        [JsonPropertyName("on")] public List<string> On { get; set; } = new();

        public static StorePluginSettings Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new StorePluginSettings();
            try
            {
                var s = JsonSerializer.Deserialize<StorePluginSettings>(json) ?? new StorePluginSettings();
                s.Added = (s.Added ?? new()).Where(a => a is not null && StorePluginFile.IsId(a.Id) && StorePluginFile.HttpsUrl(a.Url).Length > 0)
                    .GroupBy(a => a.Id).Select(g => g.First()).Take(MaxAdded).ToList();
                s.Off = (s.Off ?? new()).Where(StorePluginFile.IsId).Distinct().ToList();
                s.On = (s.On ?? new()).Where(StorePluginFile.IsId).Distinct().ToList();
                return s;
            }
            catch (JsonException) { return new StorePluginSettings(); }
        }

        public string ToJson() => JsonSerializer.Serialize(this);

        public bool IsAdded(string id) => Added.Any(a => a.Id == id);

        /// <summary>Turns a plugin on or off. Which list holds it depends on where the plugin comes from.</summary>
        public void Set(string id, bool on)
        {
            if (IsAdded(id))
            {
                On.Remove(id);
                if (on) On.Add(id);
            }
            else
            {
                Off.Remove(id);
                if (!on) Off.Add(id);
            }
        }

        /// <summary>Keeps a plugin that was read from <paramref name="url"/>. It is off until turned on.</summary>
        /// <exception cref="InvalidOperationException">The list is full.</exception>
        public void Add(StorePlugin plugin, string url)
        {
            var had = Added.FirstOrDefault(a => a.Id == plugin.Id);
            if (had is null && Added.Count >= MaxAdded)
                throw new InvalidOperationException($"at most {MaxAdded} plugins can be added: remove one first");
            if (had is null)
                Added.Add(new AddedPlugin { Id = plugin.Id, Url = url, Name = plugin.Name });
            else
            {
                had.Url = url;
                had.Name = plugin.Name;
            }
        }

        public bool Remove(string id)
        {
            On.Remove(id);
            return Added.RemoveAll(a => a.Id == id) > 0;
        }
    }

    /// <summary>
    /// The plugins of the catalog and of the user, and what they do to the catalog a head shows.
    /// The official catalog names its plugins (<c>plugins</c> in catalog.json); the heads hand it to
    /// <see cref="Use"/> next to <c>AppCategories.Use</c>.
    /// </summary>
    public static class StorePlugins
    {
        private static volatile IReadOnlyList<CommunityCatalogPlugin> _listed = Array.Empty<CommunityCatalogPlugin>();
        private static readonly ConcurrentDictionary<string, (DateTimeOffset At, StorePlugin? Plugin, string? Error)> Cache = new();
        private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10), FreshFailure = TimeSpan.FromMinutes(2);

        /// <summary>The plugins the official catalog lists, in its order.</summary>
        public static IReadOnlyList<CommunityCatalogPlugin> Listed => _listed;

        /// <summary>Takes the official catalog in. No catalog at all keeps what was there.</summary>
        public static void Use(CommunityCatalog? catalog)
        {
            if (catalog is null)
                return;
            _listed = (catalog.Plugins ?? new())
                .Where(p => p is not null && StorePluginFile.IsId(p.Id) && StorePluginFile.HttpsUrl(p.Url).Length > 0)
                .GroupBy(p => p.Id).Select(g => g.First())
                .Select(p => new CommunityCatalogPlugin { Id = p.Id, Url = StorePluginFile.HttpsUrl(p.Url) }).ToList();
        }

        /// <summary>One plugin file, read and checked. A good answer is kept ten minutes, a failure two.</summary>
        public static async Task<(StorePlugin? Plugin, string? Error)> ReadAsync(HttpClient http, string url, bool fresh = false, CancellationToken ct = default)
        {
            var address = StorePluginFile.HttpsUrl(url);
            if (address.Length == 0)
                return (null, "a plugin's address must start with https://");
            if (!fresh && Cache.TryGetValue(address, out var had) && DateTimeOffset.UtcNow - had.At < (had.Plugin is null ? FreshFailure : Fresh))
                return (had.Plugin, had.Error);
            (StorePlugin?, string?) result;
            try
            {
                using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    result = (null, $"HTTP {(int)response.StatusCode} for {address}");
                else if (response.Content.Headers.ContentLength > StorePluginFile.MaxBytes)
                    result = (null, $"the plugin file is larger than {StorePluginFile.MaxBytes} bytes");
                else
                    result = (StorePluginFile.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), address), null);
            }
            catch (StorePluginException e) { result = (null, e.Message); }
            catch (HttpRequestException e) { result = (null, e.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { result = (null, $"no answer from {address}"); }
            Cache[address] = (DateTimeOffset.UtcNow, result.Item1, result.Item2);
            return result;
        }

        /// <summary>
        /// Every plugin this head knows, the catalog's first, each with its file when that loaded.
        /// A file that carries another id than its list entry is not that plugin.
        /// </summary>
        public static async Task<IReadOnlyList<StorePluginEntry>> LoadAsync(HttpClient http, StorePluginSettings settings, bool fresh = false, CancellationToken ct = default)
        {
            var all = Listed.Select(p => (p.Id, p.Url, Origin: StorePluginOrigin.Catalog)).ToList();
            all.AddRange(settings.Added.Where(a => all.All(x => x.Id != a.Id)).Select(a => (a.Id, a.Url, Origin: StorePluginOrigin.User)));
            var entries = await Task.WhenAll(all.Select(async x =>
            {
                var (plugin, error) = await ReadAsync(http, x.Url, fresh, ct).ConfigureAwait(false);
                if (plugin is not null && plugin.Id != x.Id)
                    (plugin, error) = (null, $"the file at that address is the plugin \"{plugin.Id}\", not \"{x.Id}\"");
                var on = x.Origin == StorePluginOrigin.Catalog ? !settings.Off.Contains(x.Id) : settings.On.Contains(x.Id);
                return new StorePluginEntry(x.Id, x.Url, x.Origin, on, plugin, error);
            })).ConfigureAwait(false);
            return entries;
        }

        /// <summary>The plugins that are on and loaded; of two that name one category the first has it.</summary>
        public static IReadOnlyList<StorePluginEntry> Spaces(IEnumerable<StorePluginEntry> entries) =>
            entries.Where(e => e.On && e.Plugin is not null).GroupBy(e => e.Plugin!.Category).Select(g => g.First()).ToList();

        /// <summary>The plugin whose space shows <paramref name="category"/>, or null.</summary>
        public static StorePluginEntry? SpaceOf(IEnumerable<StorePluginEntry> entries, string? category) =>
            Spaces(entries).FirstOrDefault(e => string.Equals(e.Plugin!.Category, category, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The categories whose apps are out of the catalog: those of a catalog plugin that is turned
        /// off. An added plugin that is off hides nothing, or it could hide a category it only names.
        /// </summary>
        public static IReadOnlySet<string> HiddenCategories(IEnumerable<StorePluginEntry> entries) =>
            entries.Where(e => e.Origin == StorePluginOrigin.Catalog && !e.On && e.Plugin is not null)
                .Select(e => e.Plugin!.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>The entries a head lists: everything but the apps of a hidden category.</summary>
        public static IEnumerable<GitHubRelease> Visible(IEnumerable<GitHubRelease> entries, IReadOnlySet<string> hiddenCategories) =>
            hiddenCategories.Count == 0 ? entries : entries.Where(e => !hiddenCategories.Contains(Apps2Samsung.Catalog.AppCategories.Clean(e.Category)));
    }
}
