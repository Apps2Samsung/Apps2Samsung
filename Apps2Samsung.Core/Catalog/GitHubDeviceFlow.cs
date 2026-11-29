using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Catalog
{
    /// <summary>The code a person types on GitHub, and where.</summary>
    public sealed record GitHubDeviceCode(string UserCode, string VerificationUri, string DeviceCode, TimeSpan ExpiresIn, TimeSpan Interval);

    public enum GitHubSignInStatus
    {
        Ok,
        /// <summary>The person pressed Cancel on GitHub.</summary>
        Denied,
        /// <summary>The code ran out before it was entered.</summary>
        Expired,
        Failed,
    }

    public sealed record GitHubSignIn(GitHubSignInStatus Status, string? Token = null, string? Error = null);

    /// <summary>
    /// "Sign in with GitHub" without a password or a token to paste (#1192): GitHub's device flow.
    /// The app shows a short code, the person enters it on github.com where they sign in as they
    /// always do, and GitHub hands the app a token. No scope is asked for, so the token only reads
    /// what is public; that is what a build download of a public repository needs.
    /// </summary>
    public sealed class GitHubDeviceFlow
    {
        /// <summary>
        /// The client id of the Apps2Samsung OAuth App (device flow on). Not a secret; the device
        /// flow has none. Empty until the app is registered: the heads then only offer the token field.
        /// </summary>
        public const string DefaultClientId = "";

        private const string CodeUrl = "https://github.com/login/device/code";
        private const string TokenUrl = "https://github.com/login/oauth/access_token";

        private readonly HttpClient _http;
        private readonly string _clientId;

        public GitHubDeviceFlow(HttpClient http, string? clientId = null)
        {
            _http = http;
            _clientId = (clientId ?? DefaultClientId).Trim();
        }

        /// <summary>Whether a sign-in can be offered at all.</summary>
        public bool IsConfigured => _clientId.Length > 0;

        /// <summary>Asks GitHub for a code. Null when it cannot be had (not configured, offline, refused).</summary>
        public async Task<GitHubDeviceCode?> StartAsync(CancellationToken ct = default)
        {
            if (!IsConfigured)
                return null;
            try
            {
                using var json = await PostAsync(CodeUrl, new Dictionary<string, string> { ["client_id"] = _clientId }, ct).ConfigureAwait(false);
                if (json is null)
                    return null;
                var root = json.RootElement;
                var user = Text(root, "user_code");
                var device = Text(root, "device_code");
                var uri = Text(root, "verification_uri");
                if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(device) || string.IsNullOrEmpty(uri))
                    return null;
                // Only ever GitHub's own page: the address is opened in the person's browser.
                if (!Uri.TryCreate(uri, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps
                    || !page.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                    return null;
                var expires = Number(root, "expires_in", 900);
                var interval = Number(root, "interval", 5);
                return new GitHubDeviceCode(user, uri, device, TimeSpan.FromSeconds(Math.Clamp(expires, 60, 3600)), TimeSpan.FromSeconds(Math.Clamp(interval, 1, 60)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                System.Diagnostics.Trace.WriteLine($"[github-sign-in] start: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Waits until the person has entered the code (or declined, or let it run out), asking GitHub
        /// no faster than it allows. <paramref name="delay"/> is for tests.
        /// </summary>
        public async Task<GitHubSignIn> WaitAsync(GitHubDeviceCode code, CancellationToken ct = default, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            delay ??= Task.Delay;
            var interval = code.Interval;
            var waited = TimeSpan.Zero;
            var form = new Dictionary<string, string>
            {
                ["client_id"] = _clientId,
                ["device_code"] = code.DeviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            };
            while (waited < code.ExpiresIn)
            {
                await delay(interval, ct).ConfigureAwait(false);
                waited += interval;
                JsonDocument? json;
                try
                {
                    json = await PostAsync(TokenUrl, form, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                {
                    // A dropped connection while the person is on GitHub's page: keep waiting.
                    System.Diagnostics.Trace.WriteLine($"[github-sign-in] poll: {ex.Message}");
                    continue;
                }
                if (json is null)
                    continue;
                using (json)
                {
                    var root = json.RootElement;
                    var token = Text(root, "access_token");
                    if (!string.IsNullOrEmpty(token))
                        return new GitHubSignIn(GitHubSignInStatus.Ok, token);
                    switch (Text(root, "error"))
                    {
                        case "authorization_pending":
                            break;
                        case "slow_down":
                            // GitHub says by how much; five seconds more when it does not.
                            var asked = Number(root, "interval", 0);
                            interval = asked > 0 ? TimeSpan.FromSeconds(Math.Clamp(asked, 1, 120)) : interval + TimeSpan.FromSeconds(5);
                            break;
                        case "access_denied":
                            return new GitHubSignIn(GitHubSignInStatus.Denied);
                        case "expired_token":
                            return new GitHubSignIn(GitHubSignInStatus.Expired);
                        case { } other:
                            return new GitHubSignIn(GitHubSignInStatus.Failed, Error: Text(root, "error_description") ?? other);
                    }
                }
            }
            return new GitHubSignIn(GitHubSignInStatus.Expired);
        }

        private async Task<JsonDocument?> PostAsync(string url, Dictionary<string, string> form, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
            request.Headers.UserAgent.ParseAdd("Apps2Samsung");
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonDocument.Parse(text);
        }

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static int Number(JsonElement element, string name, int fallback) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetInt32(out var n) ? n : fallback;
    }
}
