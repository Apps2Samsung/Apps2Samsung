using System.Net;
using System.Text;
using Apps2Samsung.Catalog;

namespace Apps2Samsung.Tests.Catalog;

/// <summary>Sign in with GitHub through the device flow (#1192).</summary>
public class GitHubDeviceFlowTests
{
    private const string CodeAnswer = """{"device_code":"dev-1","user_code":"WDJB-MJHT","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}""";

    [Fact]
    public async Task Offers_nothing_without_a_client_id()
    {
        var github = new Script();
        var flow = new GitHubDeviceFlow(new HttpClient(github), "");
        Assert.False(flow.IsConfigured);
        Assert.Null(await flow.StartAsync());
        Assert.Empty(github.Forms);
    }

    [Fact]
    public async Task Asks_for_a_code_with_the_least_scope_a_build_download_takes()
    {
        var github = new Script(CodeAnswer);
        var code = await new GitHubDeviceFlow(new HttpClient(github), "client-1").StartAsync();

        Assert.Equal("WDJB-MJHT", code!.UserCode);
        Assert.Equal("https://github.com/login/device", code.VerificationUri);
        Assert.Equal(TimeSpan.FromSeconds(5), code.Interval);
        Assert.Equal("client_id=client-1&scope=public_repo", github.Forms.Single());
    }

    [Theory]
    [InlineData("""{"device_code":"d","user_code":"U","verification_uri":"https://evil.example/login"}""")]
    [InlineData("""{"device_code":"d","user_code":"U","verification_uri":"http://github.com/login/device"}""")]
    [InlineData("""{"user_code":"U","verification_uri":"https://github.com/login/device"}""")]
    [InlineData("""not json""")]
    public async Task Refuses_an_answer_it_cannot_trust(string answer)
    {
        Assert.Null(await new GitHubDeviceFlow(new HttpClient(new Script(answer)), "client-1").StartAsync());
    }

    [Fact]
    public async Task Waits_until_the_code_is_entered_and_slows_down_when_told()
    {
        var github = new Script(
            """{"error":"authorization_pending"}""",
            """{"error":"slow_down","interval":10}""",
            """{"error":"authorization_pending"}""",
            """{"access_token":"gho_abc","token_type":"bearer","scope":"public_repo"}""");
        var waits = new List<TimeSpan>();
        var code = new GitHubDeviceCode("U", "https://github.com/login/device", "dev-1", TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(5));

        var result = await new GitHubDeviceFlow(new HttpClient(github), "client-1")
            .WaitAsync(code, default, (t, _) => { waits.Add(t); return Task.CompletedTask; });

        Assert.Equal(GitHubSignInStatus.Ok, result.Status);
        Assert.Equal("gho_abc", result.Token);
        // Each wait is GitHub's interval plus the margin; after slow_down it is the interval GitHub named.
        Assert.Equal(new[] { 7, 7, 12, 12 }, waits.Select(w => (int)w.TotalSeconds).ToArray());
        Assert.All(github.Forms, f => Assert.Contains("device_code=dev-1", f));
    }

    [Theory]
    [InlineData("""{"error":"access_denied"}""", GitHubSignInStatus.Denied)]
    [InlineData("""{"error":"expired_token"}""", GitHubSignInStatus.Expired)]
    [InlineData("""{"error":"incorrect_client_credentials","error_description":"nope"}""", GitHubSignInStatus.Failed)]
    public async Task Stops_when_GitHub_says_so(string answer, GitHubSignInStatus expected)
    {
        var code = new GitHubDeviceCode("U", "https://github.com/login/device", "d", TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(5));
        var result = await new GitHubDeviceFlow(new HttpClient(new Script(answer)), "client-1").WaitAsync(code, default, (_, _) => Task.CompletedTask);
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task Gives_up_when_the_code_runs_out()
    {
        var github = new Script { Fallback = """{"error":"authorization_pending"}""" };
        var code = new GitHubDeviceCode("U", "https://github.com/login/device", "d", TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(5));
        var result = await new GitHubDeviceFlow(new HttpClient(github), "client-1").WaitAsync(code, default, (_, _) => Task.CompletedTask);
        Assert.Equal(GitHubSignInStatus.Expired, result.Status);
        Assert.Equal(3, github.Forms.Count);
    }

    /// <summary>Answers each request with the next line of the script.</summary>
    private sealed class Script(params string[] answers) : HttpMessageHandler
    {
        private readonly Queue<string> _answers = new(answers);
        public string? Fallback { get; init; }
        public List<string> Forms { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("github.com", request.RequestUri!.Host);
            Assert.Equal("application/json", request.Headers.Accept.Single().MediaType);
            Forms.Add(await request.Content!.ReadAsStringAsync(ct));
            var body = _answers.Count > 0 ? _answers.Dequeue() : Fallback ?? "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
