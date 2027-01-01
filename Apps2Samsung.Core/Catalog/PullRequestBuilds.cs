using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// One pull request on GitHub (#1192): the repository as <c>owner/name</c> and the number.
    /// </summary>
    public sealed record PullRequestRef(string Repo, int Number)
    {
        // GitHub's own limits: an owner is 1 to 39 letters, digits or single hyphens; a repository
        // name is letters, digits, dot, hyphen, underscore.
        private static readonly Regex RepoPattern = new(
            @"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);

        private static readonly Regex ShortForm = new(
            @"^(?<repo>[^\s#]+/[^\s#]+)#(?<n>[0-9]{1,9})$", RegexOptions.CultureInvariant);

        public string WebUrl => $"https://github.com/{Repo}/pull/{Number}";

        /// <summary><c>owner/name#12</c>, the way GitHub itself writes it.</summary>
        public string Display => $"{Repo}#{Number}";

        public static bool IsRepo(string? repo) =>
            !string.IsNullOrEmpty(repo) && RepoPattern.IsMatch(repo)
            && !repo.EndsWith("/.", StringComparison.Ordinal) && !repo.EndsWith("/..", StringComparison.Ordinal);

        /// <summary>Builds a reference from a link's two values; false when either is not what GitHub allows.</summary>
        public static bool TryCreate(string? repo, string? number, out PullRequestRef? pr)
        {
            pr = null;
            var r = repo?.Trim();
            var n = number?.Trim();
            if (!IsRepo(r) || string.IsNullOrEmpty(n) || n.Length > 9 || !n.All(c => c is >= '0' and <= '9'))
                return false;
            var value = int.Parse(n, System.Globalization.CultureInfo.InvariantCulture);
            if (value < 1)
                return false;
            pr = new PullRequestRef(r!, value);
            return true;
        }

        /// <summary>
        /// Reads what a person pastes: the pull request's page on github.com (with or without
        /// <c>/files</c>, <c>/commits</c>, a query or a fragment behind it), or <c>owner/name#12</c>.
        /// </summary>
        public static bool TryParse(string? text, out PullRequestRef? pr)
        {
            pr = null;
            var t = text?.Trim();
            if (string.IsNullOrEmpty(t) || t.Length > 500)
                return false;

            var m = ShortForm.Match(t);
            if (m.Success)
                return TryCreate(m.Groups["repo"].Value, m.Groups["n"].Value, out pr);

            if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                return false;
            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
                return false;
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !parts[2].Equals("pull", StringComparison.OrdinalIgnoreCase))
                return false;
            return TryCreate(parts[0] + "/" + parts[1], parts[3], out pr);
        }
    }

    public enum PullRequestBuildStatus
    {
        /// <summary>The newest commit has a finished build with at least one file to download.</summary>
        Found,
        /// <summary>No such repository or pull request (or a private one the sign-in cannot see).</summary>
        NotFound,
        /// <summary>The newest commit has no successful build.</summary>
        NoBuild,
        /// <summary>A build of the newest commit is still running.</summary>
        Building,
        /// <summary>There was a build, but GitHub has removed its files (kept 90 days by default).</summary>
        Expired,
        /// <summary>GitHub's hourly limit for requests without a sign-in is used up.</summary>
        RateLimited,
        /// <summary>GitHub refused the stored token.</summary>
        SignInRefused,
        /// <summary>GitHub could not be reached, or answered something unreadable.</summary>
        Failed,
    }

    /// <summary>One downloadable file of a build. <c>LikelyPackage</c>: its name says it holds a TV package.</summary>
    public sealed record PullRequestArtifact(long Id, string Name, long SizeBytes, DateTimeOffset? CreatedAt, bool LikelyPackage);

    /// <summary>What GitHub says about a pull request and the build of its newest commit.</summary>
    public sealed record PullRequestBuild(
        PullRequestBuildStatus Status,
        PullRequestRef PullRequest,
        string? Title = null,
        string? Author = null,
        string? HeadSha = null,
        string? State = null,
        DateTimeOffset? BuiltAt = null,
        IReadOnlyList<PullRequestArtifact>? Files = null)
    {
        public IReadOnlyList<PullRequestArtifact> Artifacts { get; } = Files ?? Array.Empty<PullRequestArtifact>();

        /// <summary>The first seven characters of the commit, as GitHub shows it.</summary>
        public string? ShortSha => HeadSha is { Length: >= 7 } ? HeadSha.Substring(0, 7) : HeadSha;
    }

    public enum PullRequestDownloadStatus
    {
        Ok,
        /// <summary>GitHub wants a signed-in user for this download (always, for build files).</summary>
        SignInNeeded,
        Expired,
        /// <summary>The download holds no .wgt or .tpk.</summary>
        NoPackage,
        Failed,
    }

    /// <summary>The packages a download produced, as full paths.</summary>
    public sealed record PullRequestDownload(PullRequestDownloadStatus Status, IReadOnlyList<string> Packages, string? Error = null);

    /// <summary>
    /// Finds and fetches the build of a pull request (#1192), so a reporter can try a fix before it
    /// is merged. Looking a build up works without a sign-in on a public repository; downloading its
    /// files never does, GitHub only hands those to a signed-in user.
    /// </summary>
    public sealed class PullRequestBuilds
    {
        private const string Api = "https://api.github.com";

        /// <summary>Nothing a TV app ships comes near this; it stops a hostile archive from filling the disk.</summary>
        public const long MaxPackageBytes = 1024L * 1024 * 1024;

        private readonly HttpClient _http;
        private readonly Func<string?>? _tokenProvider;

        /// <param name="tokenProvider">
        /// The GitHub token, when the head keeps one. The desktop leaves this null: its HttpClient
        /// handler adds the token itself.
        /// </param>
        public PullRequestBuilds(HttpClient http, Func<string?>? tokenProvider = null)
        {
            _http = http;
            _tokenProvider = tokenProvider;
        }

        /// <summary>Whether an artifact's name says it carries a TV package.</summary>
        public static bool NamesPackage(string? name)
        {
            var n = name ?? "";
            return n.Contains("wgt", StringComparison.OrdinalIgnoreCase)
                || n.Contains("tpk", StringComparison.OrdinalIgnoreCase)
                || n.Contains("tizen", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The pull request and the files of the newest successful build of its newest commit.
        /// Never throws for what GitHub answers; cancellation passes through.
        /// </summary>
        public async Task<PullRequestBuild> FindAsync(PullRequestRef pr, CancellationToken ct = default)
        {
            try
            {
                var (status, pull) = await GetAsync($"{Api}/repos/{pr.Repo}/pulls/{pr.Number}", ct).ConfigureAwait(false);
                if (pull is null)
                    return new PullRequestBuild(status, pr);

                string? title, author, sha, state;
                using (pull)
                {
                    var root = pull.RootElement;
                    title = Text(root, "title");
                    author = root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object ? Text(user, "login") : null;
                    sha = root.TryGetProperty("head", out var head) && head.ValueKind == JsonValueKind.Object ? Text(head, "sha") : null;
                    state = root.TryGetProperty("merged", out var merged) && merged.ValueKind == JsonValueKind.True ? "merged" : Text(root, "state");
                }
                PullRequestBuild With(PullRequestBuildStatus s, DateTimeOffset? builtAt = null, IReadOnlyList<PullRequestArtifact>? files = null) =>
                    new(s, pr, title, author, sha, state, builtAt, files);

                if (string.IsNullOrEmpty(sha) || !sha.All(Uri.IsHexDigit))
                    return With(PullRequestBuildStatus.Failed);

                var (runsStatus, runs) = await GetAsync($"{Api}/repos/{pr.Repo}/actions/runs?head_sha={sha}&per_page=50", ct).ConfigureAwait(false);
                if (runs is null)
                    return With(runsStatus == PullRequestBuildStatus.NotFound ? PullRequestBuildStatus.NoBuild : runsStatus);

                var succeeded = new List<(long Id, DateTimeOffset? At)>();
                var running = false;
                using (runs)
                {
                    if (runs.RootElement.TryGetProperty("workflow_runs", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var run in list.EnumerateArray())
                        {
                            var runStatus = Text(run, "status");
                            if (!string.Equals(runStatus, "completed", StringComparison.OrdinalIgnoreCase))
                            {
                                running = true;
                                continue;
                            }
                            if (string.Equals(Text(run, "conclusion"), "success", StringComparison.OrdinalIgnoreCase)
                                && run.TryGetProperty("id", out var id) && id.TryGetInt64(out var runId))
                                succeeded.Add((runId, Date(run, "updated_at")));
                        }
                    }
                }
                if (succeeded.Count == 0)
                    return With(running ? PullRequestBuildStatus.Building : PullRequestBuildStatus.NoBuild);

                var files = new List<PullRequestArtifact>();
                var expired = false;
                DateTimeOffset? builtAt = null;
                foreach (var run in succeeded)
                {
                    var (artifactsStatus, artifacts) = await GetAsync($"{Api}/repos/{pr.Repo}/actions/runs/{run.Id}/artifacts?per_page=100", ct).ConfigureAwait(false);
                    if (artifacts is null)
                    {
                        if (artifactsStatus is PullRequestBuildStatus.RateLimited or PullRequestBuildStatus.SignInRefused)
                            return With(artifactsStatus);
                        continue;
                    }
                    using (artifacts)
                    {
                        if (!artifacts.RootElement.TryGetProperty("artifacts", out var list) || list.ValueKind != JsonValueKind.Array)
                            continue;
                        foreach (var a in list.EnumerateArray())
                        {
                            if (a.TryGetProperty("expired", out var gone) && gone.ValueKind == JsonValueKind.True)
                            {
                                expired = true;
                                continue;
                            }
                            if (!a.TryGetProperty("id", out var id) || !id.TryGetInt64(out var artifactId))
                                continue;
                            var name = Text(a, "name") ?? artifactId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            var size = a.TryGetProperty("size_in_bytes", out var bytes) && bytes.TryGetInt64(out var b) ? b : 0;
                            files.Add(new PullRequestArtifact(artifactId, name, size, Date(a, "created_at"), NamesPackage(name)));
                            if (builtAt is null || run.At > builtAt)
                                builtAt = run.At;
                        }
                    }
                }
                if (files.Count == 0)
                    return With(expired ? PullRequestBuildStatus.Expired : PullRequestBuildStatus.NoBuild);

                // A file whose name says it is a TV package goes first, then the newest.
                var ordered = files
                    .OrderByDescending(f => f.LikelyPackage)
                    .ThenByDescending(f => f.CreatedAt ?? DateTimeOffset.MinValue)
                    .ToList();
                return With(PullRequestBuildStatus.Found, builtAt, ordered);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException)
            {
                System.Diagnostics.Trace.WriteLine($"[pr-build] {pr.Display}: {ex.Message}");
                return new PullRequestBuild(PullRequestBuildStatus.Failed, pr);
            }
        }

        /// <summary>
        /// Downloads one file of a build into <paramref name="directory"/> and takes the .wgt and .tpk
        /// packages out of it. GitHub wraps every build file in a zip; a download that is itself a
        /// package (a widget is a zip too) is kept as one.
        /// </summary>
        public async Task<PullRequestDownload> DownloadAsync(
            PullRequestRef pr, PullRequestArtifact artifact, string directory,
            IProgress<double>? progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(directory);
            var archive = Path.Combine(directory, $"artifact-{artifact.Id}.zip.part");
            try
            {
                using (var request = Request($"{Api}/repos/{pr.Repo}/actions/artifacts/{artifact.Id}/zip"))
                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Gone)
                        return new PullRequestDownload(PullRequestDownloadStatus.Expired, Array.Empty<string>());
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                        return new PullRequestDownload(PullRequestDownloadStatus.SignInNeeded, Array.Empty<string>());
                    if (!response.IsSuccessStatusCode)
                        return new PullRequestDownload(PullRequestDownloadStatus.Failed, Array.Empty<string>(), $"GitHub answered {(int)response.StatusCode}");

                    var total = response.Content.Headers.ContentLength ?? (artifact.SizeBytes > 0 ? artifact.SizeBytes : (long?)null);
                    if (total > MaxPackageBytes)
                        return new PullRequestDownload(PullRequestDownloadStatus.Failed, Array.Empty<string>(), "the download is larger than 1 GB");

                    await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var target = File.Create(archive);
                    var buffer = new byte[81920];
                    long done = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        done += read;
                        if (done > MaxPackageBytes)
                            return new PullRequestDownload(PullRequestDownloadStatus.Failed, Array.Empty<string>(), "the download is larger than 1 GB");
                        await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        if (total is > 0)
                            progress?.Report(Math.Min(1.0, (double)done / total.Value));
                    }
                }

                var packages = Unpack(archive, artifact.Name, directory);
                return packages.Count == 0
                    ? new PullRequestDownload(PullRequestDownloadStatus.NoPackage, packages)
                    : new PullRequestDownload(PullRequestDownloadStatus.Ok, packages);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                System.Diagnostics.Trace.WriteLine($"[pr-build] download {artifact.Id}: {ex.Message}");
                return new PullRequestDownload(PullRequestDownloadStatus.Failed, Array.Empty<string>(), ex.Message);
            }
            finally
            {
                try { File.Delete(archive); } catch { /* a leftover .part in a temp folder is harmless */ }
            }
        }

        /// <summary>
        /// The packages inside a downloaded archive, written flat into <paramref name="directory"/>.
        /// Only the entry's own file name is used, so an archive cannot write outside the folder.
        /// </summary>
        public static IReadOnlyList<string> Unpack(string archivePath, string artifactName, string directory)
        {
            var written = new List<string>();
            var isWidget = false;
            var isNative = false;
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.Equals("config.xml", StringComparison.OrdinalIgnoreCase))
                        isWidget = true;
                    else if (entry.FullName.Equals("tizen-manifest.xml", StringComparison.OrdinalIgnoreCase))
                        isNative = true;

                    var name = Path.GetFileName(entry.FullName.Replace('\\', '/'));
                    if (!IsPackageName(name))
                        continue;
                    if (entry.Length > MaxPackageBytes)
                        throw new InvalidDataException($"{name} is larger than 1 GB");
                    var path = Unique(Path.Combine(directory, SafeName(name)), written);
                    using var source = entry.Open();
                    using var target = File.Create(path);
                    CopyLimited(source, target, MaxPackageBytes, name);
                    written.Add(path);
                }
            }
            if (written.Count > 0)
                return written;

            // Not a wrapper: the download is the package itself.
            if (isWidget || isNative)
            {
                var extension = isNative ? ".tpk" : ".wgt";
                var baseName = SafeName(artifactName);
                if (baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    baseName = baseName.Substring(0, baseName.Length - 4);
                if (!IsPackageName(baseName))
                    baseName += extension;
                var path = Path.Combine(directory, baseName);
                File.Copy(archivePath, path, overwrite: true);
                written.Add(path);
            }
            return written;
        }

        private static bool IsPackageName(string name) =>
            name.Length > 4 && (name.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase));

        private static string SafeName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray()).Trim().TrimStart('.');
            return clean.Length == 0 ? "package" : clean;
        }

        private static string Unique(string path, List<string> taken)
        {
            if (!taken.Contains(path, StringComparer.OrdinalIgnoreCase))
                return path;
            var dir = Path.GetDirectoryName(path)!;
            var stem = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            for (var i = 2; ; i++)
            {
                var next = Path.Combine(dir, $"{stem}-{i}{ext}");
                if (!taken.Contains(next, StringComparer.OrdinalIgnoreCase))
                    return next;
            }
        }

        private static void CopyLimited(Stream source, Stream target, long limit, string name)
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                done += read;
                // The size an archive states is not to be trusted; count what really comes out.
                if (done > limit)
                    throw new InvalidDataException($"{name} is larger than 1 GB");
                target.Write(buffer, 0, read);
            }
        }

        private HttpRequestMessage Request(string url)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Apps2Samsung");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            var token = _tokenProvider?.Invoke();
            if (!string.IsNullOrWhiteSpace(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            return request;
        }

        // The parsed answer, or the status that says why there is none.
        private async Task<(PullRequestBuildStatus Status, JsonDocument? Json)> GetAsync(string url, CancellationToken ct)
        {
            using var request = Request(url);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return (PullRequestBuildStatus.Found, JsonDocument.Parse(text));
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return (PullRequestBuildStatus.SignInRefused, null);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                var remaining = response.Headers.TryGetValues("x-ratelimit-remaining", out var values) ? values.FirstOrDefault() : null;
                return (remaining == "0" || response.StatusCode == HttpStatusCode.TooManyRequests
                    ? PullRequestBuildStatus.RateLimited
                    : PullRequestBuildStatus.NotFound, null);
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
                return (PullRequestBuildStatus.NotFound, null);
            return (PullRequestBuildStatus.Failed, null);
        }

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static DateTimeOffset? Date(JsonElement element, string name) =>
            Text(element, name) is { } text && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }
}
