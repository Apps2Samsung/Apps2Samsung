using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Apps2Samsung.Apk
{
    /// <summary>
    /// A code of the Downloader app by AFTVnews (#1262): a short number that stands for a web
    /// address, well known among Fire TV and Android TV users as the way to hand someone an APK.
    /// <c>aftv.news/&lt;code&gt;</c> answers with a page that names the address and sends a browser
    /// on to it; this reads the address from that page.
    /// <para>
    /// The service is AFTVnews's, not ours: the page can change, and then this stops finding the
    /// address and says so. A code is a pointer and no promise about the file behind it, so whatever
    /// is downloaded goes through <see cref="ApkFile.Open"/> like any other APK.
    /// </para>
    /// </summary>
    public static partial class DownloaderCode
    {
        private const int MaxPage = 512 << 10;

        /// <summary>Whether a text looks like a code: nothing but 1 to 10 digits.</summary>
        public static bool IsCode(string? text) =>
            text is { Length: >= 1 and <= 10 } && text.All(char.IsAsciiDigit);

        /// <summary>
        /// The address a code stands for. Throws <see cref="DownloaderCodeException"/> when the code is
        /// not known, the service does not answer as expected, or the address is not http or https.
        /// </summary>
        public static async Task<Uri> ResolveAsync(HttpClient http, string code, CancellationToken cancellationToken = default)
        {
            if (!IsCode(code))
                throw new DownloaderCodeException($"'{code}' is not a Downloader code: a code is a number of up to 10 digits.");

            using var request = new HttpRequestMessage(HttpMethod.Get, "https://aftv.news/" + code);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException e)
            {
                throw new DownloaderCodeException($"The Downloader code service (aftv.news) did not answer: {e.Message}", e);
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new DownloaderCodeException($"The Downloader code {code} is not known.");
                if (!response.IsSuccessStatusCode)
                    throw new DownloaderCodeException($"The Downloader code service (aftv.news) answered {(int)response.StatusCode}.");

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[MaxPage];
                int length = 0, read;
                while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
                    length += read;
                var page = Encoding.UTF8.GetString(buffer, 0, length);

                return Destination(page) ?? throw new DownloaderCodeException(
                    page.Contains("Redirect:", StringComparison.Ordinal)
                        ? $"The page for the Downloader code {code} names no address this version can read. The service may have changed."
                        : $"The Downloader code {code} is not known.");
            }
        }

        /// <summary>The address in the service's page for a code; null when the page names none.</summary>
        internal static Uri? Destination(string page)
        {
            foreach (var pattern in new[] { ScriptRedirect(), LinkRedirect() })
            {
                var match = pattern.Match(page);
                if (!match.Success)
                    continue;
                var text = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                    return uri;
            }
            return null;
        }

        // What sends the browser on: window.location = "https://...";
        [GeneratedRegex("""window\.location(?:\.href)?\s*=\s*"([^"\\]{1,2048})"\s*;""")]
        private static partial Regex ScriptRedirect();

        // What the page shows meanwhile: Redirecting ... to: <a href="https://...">
        [GeneratedRegex("""id="redirect_message"[^>]*>[^<]*(?:<span[^>]*>[^<]*</span>)?[^<]*<a\s+href="([^"]{1,2048})"\s*>""")]
        private static partial Regex LinkRedirect();
    }

    public sealed class DownloaderCodeException : Exception
    {
        public DownloaderCodeException(string message, Exception? inner = null) : base(message, inner) { }
    }
}
