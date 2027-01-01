using System.Globalization;
using System.Net;
using System.Text.Json;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;

namespace Apps2Samsung.Tests.Catalog;

// The list is the copy saved on disk when neither apps2samsung.com nor the GitHub API answers:
// the heads say so, with the day it was saved.
public class SavedCatalogCopyTests
{
    private const string ProviderUrl = "https://api.github.com/repos/example/app/releases";

    private sealed class Server : HttpMessageHandler
    {
        public string Body { get; set; } = string.Empty;
        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Down
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) });
    }

    private static string Snapshot(DateTimeOffset generatedAt) =>
        JsonSerializer.Serialize(new ResolvedCatalog
        {
            GeneratedAt = generatedAt,
            Providers =
            {
                new ResolvedProvider
                {
                    Id = "app", Url = ProviderUrl, Ok = true, LatestTag = "v1.0.0",
                    Releases = { new GitHubRelease { Name = "App", TagName = "v1.0.0" } },
                },
            },
        }, JsonSerializerOptionsProvider.Default);

    private static readonly ProviderEntry Provider = new() { Id = "app", Url = ProviderUrl, DisplayName = "App" };

    [Fact]
    public async Task A_provider_served_from_disk_carries_the_day_the_copy_was_saved()
    {
        var savedAt = DateTimeOffset.UtcNow.AddDays(-21);
        var cachePath = Path.Combine(Path.GetTempPath(), $"a2s-saved-copy-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(cachePath, Snapshot(savedAt));
        try
        {
            var http = new HttpClient(new Server { Down = true });
            var releases = new AddLatestRelease(http, snapshot: new ResolvedCatalogService(http, cachePath));

            var fetched = await releases.GetProviderReleasesAsync(Provider, 1);

            Assert.Equal(AddLatestRelease.ProviderReleaseSource.CachedSnapshot, fetched.Source);
            Assert.Equal(savedAt, fetched.SavedAt);
            Assert.Equal("v1.0.0", Assert.Single(fetched.Releases).TagName);
        }
        finally
        {
            File.Delete(cachePath);
        }
    }

    [Fact]
    public async Task A_provider_read_from_the_server_is_not_a_saved_copy()
    {
        var http = new HttpClient(new Server { Body = Snapshot(DateTimeOffset.UtcNow.AddMinutes(-5)) });
        var releases = new AddLatestRelease(http, snapshot: new ResolvedCatalogService(http, cachePath: null));

        var fetched = await releases.GetProviderReleasesAsync(Provider, 1);

        Assert.Equal(AddLatestRelease.ProviderReleaseSource.Snapshot, fetched.Source);
        Assert.Null(fetched.SavedAt);
    }

    [Fact]
    public void The_oldest_copy_of_a_load_is_the_one_named()
    {
        var older = new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);
        var newer = older.AddDays(3);

        Assert.Equal(older, SavedCatalogCopy.Oldest(new DateTimeOffset?[] { null, newer, older }));
        Assert.Null(SavedCatalogCopy.Oldest(new DateTimeOffset?[] { null, null }));
    }

    [Fact]
    public void The_notice_names_the_day_and_stays_away_when_the_server_answered()
    {
        var savedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        string Localize(string key) => key == SavedCatalogCopy.NoticeKey ? "Saved on {0}." : key;

        var expected = $"Saved on {savedAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)}.";
        Assert.Equal(expected, SavedCatalogCopy.Notice(savedAt, Localize));
        Assert.Null(SavedCatalogCopy.Notice(null, Localize));
    }
}
