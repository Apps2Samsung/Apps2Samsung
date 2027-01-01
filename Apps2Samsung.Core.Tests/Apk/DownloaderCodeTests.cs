using System.Net;
using Apps2Samsung.Apk;

namespace Apps2Samsung.Tests.Apk;

/// <summary>Downloader codes (#1262): the address behind a code, read from the service's page.</summary>
public sealed class DownloaderCodeTests
{
    // The parts of the service's page that carry the address, as it answered on 2026-12-24.
    private const string Page = """
        <title>Redirect: 250931 | AFTVnews URL Shortener | Codes for Downloader on Amazon Fire TV and Google Android TV</title>
        <div id="redirect_message" class="redirect-message" style="display:none">
          Redirecting <span id="countdown">in 6 seconds</span> to: <a href="https://example.org/files/app.apk?a=1&amp;b=2">https://example.org/files/app.apk?a=1&amp;b=2</a>
        </div>
        <script>
            window.location = "https://example.org/files/app.apk?a=1&b=2";
        </script>
        """;

    private const string UnknownPage = "<title>AFTVnews URL Shortener | Codes for Downloader on Amazon Fire TV and Google Android TV</title>";

    [Theory]
    [InlineData("250931", true)]
    [InlineData("7", true)]
    [InlineData("1234567890", true)]
    [InlineData("12345678901", false)]
    [InlineData("12a45", false)]
    [InlineData("١٢٣", false)]   // digits, but not the ones a code has
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCode_TakesOnlyAShortNumber(string? text, bool expected)
    {
        Assert.Equal(expected, DownloaderCode.IsCode(text));
    }

    [Fact]
    public void Destination_ReadsTheAddressThePageSendsTo()
    {
        Assert.Equal(new Uri("https://example.org/files/app.apk?a=1&b=2"), DownloaderCode.Destination(Page));
    }

    [Fact]
    public void Destination_FallsBackOnTheLinkThePageShows()
    {
        var withoutScript = Page[..Page.IndexOf("<script>", StringComparison.Ordinal)];
        Assert.Equal(new Uri("https://example.org/files/app.apk?a=1&b=2"), DownloaderCode.Destination(withoutScript));
    }

    [Theory]
    [InlineData("window.location = \"javascript:alert(1)\";")]
    [InlineData("window.location = \"file:///etc/passwd\";")]
    [InlineData("window.location = \"/relative\";")]
    [InlineData("nothing here")]
    public void Destination_TakesOnlyAWebAddress(string page)
    {
        Assert.Null(DownloaderCode.Destination(page));
    }

    private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Resolve_AsksTheServiceForTheCode()
    {
        var handler = new Answer(HttpStatusCode.OK, Page);
        var uri = await DownloaderCode.ResolveAsync(new HttpClient(handler), "250931");

        Assert.Equal(new Uri("https://aftv.news/250931"), handler.Asked);
        Assert.Equal("example.org", uri.Host);
    }

    [Fact]
    public async Task Resolve_SaysWhenACodeIsNotKnown()
    {
        var error = await Assert.ThrowsAsync<DownloaderCodeException>(() => DownloaderCode.ResolveAsync(new HttpClient(new Answer(HttpStatusCode.OK, UnknownPage)), "99999999"));
        Assert.Contains("not known", error.Message);
    }

    [Fact]
    public async Task Resolve_SaysWhenThePageChanged()
    {
        var changed = "<title>Redirect: 250931 | AFTVnews</title><p>something new</p>";
        var error = await Assert.ThrowsAsync<DownloaderCodeException>(() => DownloaderCode.ResolveAsync(new HttpClient(new Answer(HttpStatusCode.OK, changed)), "250931"));
        Assert.Contains("may have changed", error.Message);
    }

    [Fact]
    public async Task Resolve_RefusesWhatIsNoCode_WithoutAskingAnyone()
    {
        var handler = new Answer(HttpStatusCode.OK, Page);
        await Assert.ThrowsAsync<DownloaderCodeException>(() => DownloaderCode.ResolveAsync(new HttpClient(handler), "../admin"));
        Assert.Null(handler.Asked);
    }

    [Fact]
    public void TvRefusals_NameWhatStandsInTheWay()
    {
        var fine = new ApkInfo("org.example.app", 1, "1", "App", 21, 33, new[] { "armeabi-v7a", "x86" }, false, [], null, null);
        Assert.Empty(fine.TvRefusals());
        Assert.Empty((fine with { Abis = [] }).TvRefusals());   // no native code runs anywhere

        var wrong = fine with { MinSdk = 33, Watch = true, Abis = new[] { "arm64-v8a" } };
        Assert.Equal(new[] { ApkTvRefusal.NeedsNewerAndroid, ApkTvRefusal.WatchApp, ApkTvRefusal.NoCodeForTheTv }, wrong.TvRefusals());
    }
}
