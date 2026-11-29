using System.IO.Compression;
using System.Net;
using System.Text;
using Apps2Samsung.Catalog;

namespace Apps2Samsung.Tests.Catalog;

/// <summary>Builds of a pull request (#1192): the link, what GitHub says about the build, and unpacking it.</summary>
public class PullRequestBuildsTests : IDisposable
{
    private static readonly PullRequestRef Pr = new("Apps2Samsung/Overscan", 212);
    private const string Sha = "a3f9c1e0b2d4f6a8c0e2a4b6c8d0e2f4a6b8c0d2";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "a2s-pr-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=212")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung%2FOverscan&pr=212")]
    [InlineData("https://apps2samsung.com/install?pr=212&repo=Apps2Samsung/Overscan")]
    public void Reads_a_pull_request_link(string text)
    {
        Assert.True(InstallLink.TryParse(text, out var link));
        Assert.Equal(InstallLinkKind.PullRequest, link!.Kind);
        Assert.Equal(Pr, link.PullRequest);
        Assert.Null(link.App);
    }

    [Fact]
    public void Writes_the_link_it_reads()
    {
        var link = new InstallLink(InstallLinkKind.PullRequest, PullRequest: Pr);
        Assert.Equal("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=212", link.ToSchemeUrl());
        Assert.Equal("https://apps2samsung.com/install?repo=Apps2Samsung/Overscan&pr=212", link.ToWebUrl());
        Assert.True(InstallLink.TryParse(link.ToWebUrl(), out var back));
        Assert.Equal(link, back);
    }

    [Theory]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan")]
    [InlineData("apps2samsung://install?pr=212")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=0")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=-1")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=12a")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=12345678901")]
    [InlineData("apps2samsung://install?repo=Overscan&pr=212")]
    [InlineData("apps2samsung://install?repo=a/b/c&pr=212")]
    [InlineData("apps2samsung://install?repo=../etc&pr=212")]
    [InlineData("apps2samsung://install?repo=owner/..&pr=212")]
    [InlineData("apps2samsung://install?repo=own%20er/name&pr=212")]
    [InlineData("apps2samsung://install?repo=https://evil.example/x&pr=212")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=212&app=Jellyfin")]
    [InlineData("apps2samsung://install?repo=Apps2Samsung/Overscan&pr=212&file=x.wgt")]
    public void Refuses_a_pull_request_link_that_is_not_one(string text)
    {
        Assert.False(InstallLink.TryParse(text, out _));
    }

    [Theory]
    [InlineData("Apps2Samsung/Overscan#212")]
    [InlineData("  Apps2Samsung/Overscan#212 ")]
    [InlineData("https://github.com/Apps2Samsung/Overscan/pull/212")]
    [InlineData("https://github.com/Apps2Samsung/Overscan/pull/212/files")]
    [InlineData("https://www.github.com/Apps2Samsung/Overscan/pull/212?diff=split#discussion_r1")]
    public void Reads_what_a_person_pastes(string text)
    {
        Assert.True(PullRequestRef.TryParse(text, out var pr));
        Assert.Equal(Pr, pr);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Overscan#212")]
    [InlineData("Apps2Samsung/Overscan")]
    [InlineData("http://github.com/Apps2Samsung/Overscan/pull/212")]
    [InlineData("https://github.com.evil.example/Apps2Samsung/Overscan/pull/212")]
    [InlineData("https://github.com/Apps2Samsung/Overscan/issues/212")]
    [InlineData("https://github.com/Apps2Samsung/Overscan/pull/abc")]
    public void Refuses_what_is_not_a_pull_request(string? text)
    {
        Assert.False(PullRequestRef.TryParse(text, out _));
    }

    [Fact]
    public async Task Finds_the_build_of_the_newest_commit()
    {
        var github = new FakeGitHub()
            .Json($"/repos/{Pr.Repo}/pulls/212", $$"""{"title":"Fix the back key","state":"open","merged":false,"user":{"login":"octo-dev"},"head":{"sha":"{{Sha}}" } }""")
            .Json($"/repos/{Pr.Repo}/actions/runs?head_sha={Sha}&per_page=50", """
                {"workflow_runs":[
                  {"id":11,"status":"completed","conclusion":"success","updated_at":"2026-11-29T10:00:00Z"},
                  {"id":12,"status":"completed","conclusion":"failure","updated_at":"2026-11-29T10:05:00Z"}]}
                """)
            .Json($"/repos/{Pr.Repo}/actions/runs/11/artifacts?per_page=100", """
                {"artifacts":[
                  {"id":501,"name":"logs","size_in_bytes":10,"expired":false,"created_at":"2026-11-29T10:00:00Z"},
                  {"id":502,"name":"Overscan-wgt","size_in_bytes":4200000,"expired":false,"created_at":"2026-11-29T09:59:00Z"},
                  {"id":503,"name":"old","size_in_bytes":1,"expired":true,"created_at":"2026-11-29T09:00:00Z"}]}
                """);
        var build = await new PullRequestBuilds(github.Client()).FindAsync(Pr);

        Assert.Equal(PullRequestBuildStatus.Found, build.Status);
        Assert.Equal("Fix the back key", build.Title);
        Assert.Equal("octo-dev", build.Author);
        Assert.Equal("a3f9c1e", build.ShortSha);
        Assert.Equal("open", build.State);
        Assert.Equal(new long[] { 502, 501 }, build.Artifacts.Select(a => a.Id).ToArray());
        Assert.True(build.Artifacts[0].LikelyPackage);
        Assert.DoesNotContain(github.Requested, r => r.Contains("/runs/12/"));
    }

    [Theory]
    [InlineData("""{"workflow_runs":[]}""", PullRequestBuildStatus.NoBuild)]
    [InlineData("""{"workflow_runs":[{"id":1,"status":"in_progress","conclusion":null}]}""", PullRequestBuildStatus.Building)]
    [InlineData("""{"workflow_runs":[{"id":1,"status":"completed","conclusion":"failure"}]}""", PullRequestBuildStatus.NoBuild)]
    public async Task Says_when_there_is_no_finished_build(string runs, PullRequestBuildStatus expected)
    {
        var github = new FakeGitHub()
            .Json($"/repos/{Pr.Repo}/pulls/212", $$"""{"title":"t","state":"open","head":{"sha":"{{Sha}}" } }""")
            .Json($"/repos/{Pr.Repo}/actions/runs?head_sha={Sha}&per_page=50", runs);
        Assert.Equal(expected, (await new PullRequestBuilds(github.Client()).FindAsync(Pr)).Status);
    }

    [Fact]
    public async Task Says_when_the_files_are_gone()
    {
        var github = new FakeGitHub()
            .Json($"/repos/{Pr.Repo}/pulls/212", $$"""{"title":"t","state":"closed","merged":true,"head":{"sha":"{{Sha}}" } }""")
            .Json($"/repos/{Pr.Repo}/actions/runs?head_sha={Sha}&per_page=50", """{"workflow_runs":[{"id":1,"status":"completed","conclusion":"success"}]}""")
            .Json($"/repos/{Pr.Repo}/actions/runs/1/artifacts?per_page=100", """{"artifacts":[{"id":5,"name":"wgt","expired":true}]}""");
        var build = await new PullRequestBuilds(github.Client()).FindAsync(Pr);
        Assert.Equal(PullRequestBuildStatus.Expired, build.Status);
        Assert.Equal("merged", build.State);
    }

    [Fact]
    public async Task Tells_a_missing_pull_request_from_a_used_up_limit_and_a_refused_token()
    {
        Assert.Equal(PullRequestBuildStatus.NotFound, (await new PullRequestBuilds(new FakeGitHub().Client()).FindAsync(Pr)).Status);

        var limited = new FakeGitHub().Status($"/repos/{Pr.Repo}/pulls/212", HttpStatusCode.Forbidden, ("x-ratelimit-remaining", "0"));
        Assert.Equal(PullRequestBuildStatus.RateLimited, (await new PullRequestBuilds(limited.Client()).FindAsync(Pr)).Status);

        var refused = new FakeGitHub().Status($"/repos/{Pr.Repo}/pulls/212", HttpStatusCode.Unauthorized);
        Assert.Equal(PullRequestBuildStatus.SignInRefused, (await new PullRequestBuilds(refused.Client(), () => "bad").FindAsync(Pr)).Status);
    }

    [Fact]
    public async Task Sends_the_token_when_there_is_one()
    {
        var github = new FakeGitHub();
        await new PullRequestBuilds(github.Client(), () => " tok ").FindAsync(Pr);
        Assert.Equal("Bearer tok", github.Authorizations.Single());

        var anonymous = new FakeGitHub();
        await new PullRequestBuilds(anonymous.Client()).FindAsync(Pr);
        Assert.Null(anonymous.Authorizations.Single());
    }

    [Fact]
    public async Task Takes_the_packages_out_of_the_download()
    {
        var zip = Zip(("build/Overscan.wgt", "widget"), ("notes.txt", "x"), ("../../escape.tpk", "native"));
        var github = new FakeGitHub().Bytes($"/repos/{Pr.Repo}/actions/artifacts/502/zip", zip);
        var artifact = new PullRequestArtifact(502, "Overscan-wgt", zip.Length, null, true);

        var result = await new PullRequestBuilds(github.Client(), () => "tok").DownloadAsync(Pr, artifact, _dir);

        Assert.Equal(PullRequestDownloadStatus.Ok, result.Status);
        Assert.Equal(new[] { "Overscan.wgt", "escape.tpk" }, result.Packages.Select(Path.GetFileName).ToArray());
        Assert.All(result.Packages, p => Assert.Equal(_dir, Path.GetDirectoryName(p)));
        Assert.Equal("widget", File.ReadAllText(result.Packages[0]));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task Keeps_a_download_that_is_the_package_itself()
    {
        var zip = Zip(("config.xml", "<widget/>"), ("index.html", "<html/>"));
        var github = new FakeGitHub().Bytes($"/repos/{Pr.Repo}/actions/artifacts/7/zip", zip);
        var result = await new PullRequestBuilds(github.Client()).DownloadAsync(Pr, new PullRequestArtifact(7, "Overscan", zip.Length, null, false), _dir);

        Assert.Equal(PullRequestDownloadStatus.Ok, result.Status);
        Assert.Equal("Overscan.wgt", Path.GetFileName(result.Packages.Single()));
        Assert.Equal(zip, File.ReadAllBytes(result.Packages[0]));
    }

    [Fact]
    public async Task Says_when_the_download_holds_no_package()
    {
        var zip = Zip(("Apps2Samsung.exe", "x"));
        var github = new FakeGitHub().Bytes($"/repos/{Pr.Repo}/actions/artifacts/7/zip", zip);
        var result = await new PullRequestBuilds(github.Client()).DownloadAsync(Pr, new PullRequestArtifact(7, "win-x64", zip.Length, null, false), _dir);
        Assert.Equal(PullRequestDownloadStatus.NoPackage, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, PullRequestDownloadStatus.SignInNeeded)]
    [InlineData(HttpStatusCode.Forbidden, PullRequestDownloadStatus.SignInNeeded)]
    [InlineData(HttpStatusCode.Gone, PullRequestDownloadStatus.Expired)]
    [InlineData(HttpStatusCode.InternalServerError, PullRequestDownloadStatus.Failed)]
    public async Task Says_why_a_download_did_not_come(HttpStatusCode code, PullRequestDownloadStatus expected)
    {
        var github = new FakeGitHub().Status($"/repos/{Pr.Repo}/actions/artifacts/7/zip", code);
        var result = await new PullRequestBuilds(github.Client()).DownloadAsync(Pr, new PullRequestArtifact(7, "x", 1, null, false), _dir);
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task Fails_on_a_download_that_is_no_archive()
    {
        var github = new FakeGitHub().Bytes($"/repos/{Pr.Repo}/actions/artifacts/7/zip", Encoding.UTF8.GetBytes("not a zip"));
        var result = await new PullRequestBuilds(github.Client()).DownloadAsync(Pr, new PullRequestArtifact(7, "x", 9, null, false), _dir);
        Assert.Equal(PullRequestDownloadStatus.Failed, result.Status);
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Answers api.github.com paths; anything it was not told about is a 404, as on GitHub.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new();
        public List<string> Requested { get; } = new();
        public List<string?> Authorizations { get; } = new();

        public HttpClient Client() => new(this);

        public FakeGitHub Json(string path, string json) =>
            Add(path, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

        public FakeGitHub Bytes(string path, byte[] bytes) =>
            Add(path, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });

        public FakeGitHub Status(string path, HttpStatusCode code, params (string Name, string Value)[] headers) =>
            Add(path, () =>
            {
                var response = new HttpResponseMessage(code) { Content = new StringContent("{}") };
                foreach (var (name, value) in headers)
                    response.Headers.TryAddWithoutValidation(name, value);
                return response;
            });

        private FakeGitHub Add(string path, Func<HttpResponseMessage> answer)
        {
            _answers[path] = answer;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            var path = request.RequestUri.PathAndQuery;
            Requested.Add(path);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(_answers.TryGetValue(path, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        }
    }
}
