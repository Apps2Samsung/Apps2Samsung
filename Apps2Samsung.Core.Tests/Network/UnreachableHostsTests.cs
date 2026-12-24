using System.Net;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Network;

namespace Apps2Samsung.Tests.Network;

/// <summary>
/// A host that did not connect is left alone for a minute (#1267): a catalog load asked it again
/// for every source, 30 seconds each, and took minutes to give up.
/// </summary>
public sealed class UnreachableHostsTests
{
    [Fact]
    public void A_marked_host_is_left_alone_for_the_window_and_then_tried_again()
    {
        var now = DateTimeOffset.UtcNow;
        var hosts = new UnreachableHosts(() => now);

        Assert.False(hosts.Contains("api.github.com"));
        hosts.Mark("api.github.com");
        Assert.True(hosts.Contains("API.GitHub.com"));
        Assert.False(hosts.Contains("apps2samsung.com"));

        now += UnreachableHosts.Window - TimeSpan.FromSeconds(1);
        Assert.True(hosts.Contains("api.github.com"));
        now += TimeSpan.FromSeconds(2);
        Assert.False(hosts.Contains("api.github.com"));
    }

    [Fact]
    public void Only_a_request_that_never_reached_the_server_counts()
    {
        Assert.True(UnreachableHosts.IsConnectFailure(new TaskCanceledException()));
        Assert.True(UnreachableHosts.IsConnectFailure(new HttpRequestException("no route")));
        Assert.False(UnreachableHosts.IsConnectFailure(new HttpRequestException("rate limit", null, HttpStatusCode.Forbidden)));
        Assert.False(UnreachableHosts.IsConnectFailure(new InvalidOperationException()));
    }

    private sealed class Server : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => throw new TaskCanceledException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(Answer(request));
        }
    }

    [Fact]
    public async Task After_one_timeout_the_other_sources_on_that_host_are_not_waited_for()
    {
        var server = new Server();
        var releases = new AddLatestRelease(new HttpClient(server));

        var first = await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/one/releases", "", "One");
        var second = await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/two/releases", "", "Two");
        var elsewhere = await releases.GetReleasesWithStatusAsync("https://example.org/repos/a/three/releases", "", "Three");

        Assert.False(first.Ok);
        Assert.False(second.Ok);
        Assert.False(elsewhere.Ok);
        // The second source was answered without a request; another host is still asked.
        Assert.Equal(new[] { "https://api.github.com/repos/a/one/releases", "https://example.org/repos/a/three/releases" }, server.Asked);
    }

    // Refresh must be a real try: the skip is for the rest of one load, not for the next one.
    [Fact]
    public async Task A_new_load_tries_the_host_again()
    {
        var server = new Server();
        var releases = new AddLatestRelease(new HttpClient(server));
        await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/one/releases", "", "One");

        releases.StartLoad();
        await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/one/releases", "", "One");

        Assert.Equal(2, server.Asked.Count);
    }

    [Fact]
    public async Task A_host_that_answers_with_an_error_is_asked_again()
    {
        var server = new Server { Answer = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) };
        var releases = new AddLatestRelease(new HttpClient(server));

        await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/one/releases", "", "One");
        await releases.GetReleasesWithStatusAsync("https://api.github.com/repos/a/two/releases", "", "Two");

        Assert.Equal(2, server.Asked.Count);
    }
}
