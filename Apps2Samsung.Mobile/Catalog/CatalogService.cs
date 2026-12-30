using System.Net.Http.Headers;
using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;
using Apps2Samsung.Mobile.Services;
using Microsoft.Maui.Storage;

namespace Apps2Samsung.Mobile.Catalog;

/// <summary>
/// Builds the App/Version catalog, mirroring the desktop. Loads the provider manifest
/// (remote → local cache → bundled fallback), then fetches each provider's GitHub releases via the
/// shared Core <see cref="AddLatestRelease"/> (which carries a User-Agent + the settings PAT to
/// dodge rate limits) and flattens them into a sorted list of selectable releases. Models and the
/// fetcher live in Apps2Samsung.Core, this class is just the mobile-side loader/orchestration.
/// </summary>
public sealed class CatalogService
{
	private const string ManifestUrl =
		"https://raw.githubusercontent.com/Apps2Samsung/Apps2Samsung/main/third-party-apps.json";
	private const string BundledAsset = "third-party-apps.json";
	private const string CacheFileName = "third-party-apps.cache.json";

	private readonly HttpClient _http;
	private readonly AddLatestRelease _releases;
	private readonly BuildInfoService _buildInfo;
	private readonly DownloadStatsService _downloadStats;

	/// <summary>
	/// The signed repositories the user approved (#1018): read on every catalog load, probed by Add
	/// a source, and asked again by the key-changed sheet. Their last verified copies live under
	/// the app's data folder, so a repository that cannot be checked is still listed (not installable).
	/// </summary>
	public Apps2Samsung.Catalog.Repositories.SignedRepositories Repositories { get; }

	public CatalogService(HttpClient http, ResolvedCatalogService resolvedCatalog, DownloadStatsService downloadStats)
	{
		_http = http;
		_downloadStats = downloadStats;
		Repositories = new Apps2Samsung.Catalog.Repositories.SignedRepositories(http, Path.Combine(FileSystem.AppDataDirectory, "repositories"));
		// Mobile has no auth handler on its HttpClient, so supply the PAT here. The pre-resolved
		// snapshot comes first either way; the PAT only matters for the providers it lacks.
		_releases = new AddLatestRelease(http, () => MobileSettings.GitHubToken, resolvedCatalog);
		_buildInfo = new BuildInfoService(http, () => MobileSettings.GitHubToken, resolvedCatalog);
	}

	/// <summary>Loads the "app preview + versions" catalog for the info view (the "?" button).</summary>
	public async Task<BuildInfoResult> LoadBuildInfoAsync()
	{
		var manifest = await GetManifestAsync();
		return await _buildInfo.LoadAsync(manifest);
	}

	/// <summary>The catalog plus how many providers failed to load (e.g. GitHub rate limit).</summary>
	/// <param name="Removed">Apps the official catalog stopped distributing (#1033): never listed, only
	/// named under a search for them and flagged on an installed copy.</param>
	/// <param name="SavedAt">Set when the list is the copy saved on disk (<see cref="SavedCatalogCopy"/>): when it was saved.</param>
	public sealed record CatalogResult(IReadOnlyList<GitHubRelease> Releases, int Failed, int Total,
		IReadOnlyList<CommunityCatalogRemoved>? Removed = null, DateTimeOffset? SavedAt = null);

	/// <summary>Loads the catalog and returns the selectable releases, sorted by name.</summary>
	public async Task<CatalogResult> LoadReleasesAsync()
	{
		var manifest = await GetManifestAsync();
		// The manifest's providers, then the sources the user added themselves (UserSources): a
		// developer's own repository, nightly or feed, listed without waiting for the community packages.
		// Signed repositories (#1018) come along, each checked against the key the user approved.
		var providers = (await UserSources.ResolveAsync(_http, manifest.Providers, UserSources.Parse(MobileSettings.UserSourcesJson),
				repositories: Repositories))
			.Where(p => !string.IsNullOrWhiteSpace(p.Url)).ToList();
		// Fetched alongside the providers; never fails, at worst there are no counts.
		var stats = _downloadStats.GetAsync();
		var removed = new List<CommunityCatalogRemoved>();

		// Every load, Reload included, tries each host again (#1267).
		_releases.StartLoad();
		// Fetch every provider concurrently, one slow/failing source no longer blocks the rest.
		var tasks = providers.Select(async provider =>
		{
			var take = provider.Take;
			if (take > 1 && !MobileSettings.ShowAllJellyfinVersions)
				take = 1; // collapse Jellyfin history to latest unless opted in

			// Snapshot → live API → cached snapshot; Ok is false only when all three came up empty.
			var fetched = await _releases.GetProviderReleasesAsync(provider, take);
			var (releases, ok) = (fetched.Releases, fetched.Ok);

			// Apps declaring cert_level: partner auto-request Partner signing at install.
			var requiresPartner = string.Equals(provider.CertLevel, "partner", StringComparison.OrdinalIgnoreCase);

			var entries = new List<GitHubRelease>();
			if (provider.ExpandAssets)
			{
				// The community bundle: one entry per file, or one per app when the release's
				// catalog.json groups files into variants. Shared shaping with the desktop (Core).
				var catalog = fetched.Catalog ?? (releases.Count > 0
					? await _releases.GetCommunityCatalogAsync(releases[0].CatalogUrl)
					: null);
				entries.AddRange(CommunityAppList.Expand(releases, catalog, requiresPartner));
				if (RemovedApps.IsOfficial(provider))
				{
					lock (removed) removed.AddRange(CommunityAppList.Removed(catalog));
					// The official catalog decides the categories, their order and tile colours (#1054).
					AppCategories.Use(catalog);
					CatalogPreviews.Use(catalog);
					CatalogSchema.Use(catalog);
					Apps2Samsung.Plugins.StorePlugins.Use(catalog);
				}
			}
			else
			{
				var category = AppCategories.Clean(provider.Category);
				foreach (var r in releases)
				{
					r.RequiresPartner = requiresPartner;
					r.Category = category;
					r.IsUserSource = provider.IsUserSource;
					SourceRepo.StampFromApiUrl(r, provider.Url);
					r.Description = provider.BuildInfo?.Description?.Trim() ?? string.Empty;
				}
				entries.AddRange(releases);
			}
			DownloadStatsService.Stamp(entries, provider, await stats);

			return (Entries: entries, Ok: ok, fetched.SavedAt);
		}).ToList();

		var results = await Task.WhenAll(tasks);
		var list = results.SelectMany(r => r.Entries).ToList();
		var failed = results.Count(r => !r.Ok);

		list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
		return new CatalogResult(list, failed, providers.Count, removed, SavedCatalogCopy.Oldest(results.Select(r => r.SavedAt)));
	}

	/// <summary>Fetches the provider manifest (remote, else cached, else empty). Public so the
	/// icon/title editor can feed it to the shared <see cref="Apps2Samsung.Catalog.AppCatalog"/>.</summary>
	public async Task<ProviderManifest> GetManifestAsync()
	{
		var cachePath = Path.Combine(FileSystem.AppDataDirectory, CacheFileName);

		// 1) Remote (and refresh the cache).
		try
		{
			using var req = NewGet(ManifestUrl);
			using var resp = await _http.SendAsync(req);
			resp.EnsureSuccessStatusCode();
			var json = await resp.Content.ReadAsStringAsync();
			var manifest = JsonSerializer.Deserialize<ProviderManifest>(json, JsonSerializerOptionsProvider.Default);
			if (manifest is { Providers.Count: > 0 })
			{
				try { File.WriteAllText(cachePath, json); } catch { /* cache is best-effort */ }
				return manifest;
			}
		}
		catch { /* fall through to cache/bundled */ }

		// 2) Last known good cache.
		try
		{
			if (File.Exists(cachePath))
			{
				var manifest = JsonSerializer.Deserialize<ProviderManifest>(
					File.ReadAllText(cachePath), JsonSerializerOptionsProvider.Default);
				if (manifest is { Providers.Count: > 0 })
					return manifest;
			}
		}
		catch { /* fall through to bundled */ }

		// 3) Bundled fallback (always present).
		try
		{
			using var src = await FileSystem.OpenAppPackageFileAsync(BundledAsset);
			using var reader = new StreamReader(src);
			var manifest = JsonSerializer.Deserialize<ProviderManifest>(
				await reader.ReadToEndAsync(), JsonSerializerOptionsProvider.Default);
			if (manifest is not null)
				return manifest;
		}
		catch { /* give up gracefully */ }

		return new ProviderManifest();
	}

	// A GET carrying a User-Agent and, for GitHub hosts, the PAT.
	private static HttpRequestMessage NewGet(string url)
	{
		var req = new HttpRequestMessage(HttpMethod.Get, url);
		req.Headers.UserAgent.ParseAdd("Apps2Samsung");

		var token = MobileSettings.GitHubToken;
		if (!string.IsNullOrWhiteSpace(token) && new Uri(url).Host.Contains("github", StringComparison.OrdinalIgnoreCase))
			req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

		return req;
	}
}
