using System.Security.Cryptography;
using Apps2Samsung.Apk;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>apk &lt;file.apk ...|code&gt;</c>: what an Android app is and whether it can run on a TV
/// through the TizenForge runtime (#1262). It takes the app's APK file (and its split APKs, for an
/// app in parts) or a Downloader code, which it resolves and downloads. The signature is verified
/// before anything is shown. Nothing here talks to a TV: installing an APK comes later.
/// </summary>
public static class ApkCommand
{
    private const long MaxDownload = 512L << 20;

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var args = s.Options.Arguments;
        if (args.Count == 0)
            return s.Out.Fail($"apk needs an APK file or a Downloader code\n{Help.For("apk")}", Output.Usage);

        string? temp = null;
        try
        {
            string[] files;
            string? code = null;
            Uri? address = null;
            if (args.Count == 1 && !File.Exists(args[0]) && DownloaderCode.IsCode(args[0]))
            {
                code = args[0];
                s.Out.Progress($"Asking aftv.news for the code {code}…");
                address = await DownloaderCode.ResolveAsync(s.Http, code, ct);
                s.Out.Progress($"Downloading {address}…");
                temp = Path.Combine(Path.GetTempPath(), "a2s-apk-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                var file = Path.Combine(temp, "download.apk");
                await DownloadAsync(s.Http, address, file, ct);
                files = new[] { file };
            }
            else
            {
                var missing = args.FirstOrDefault(a => !File.Exists(a));
                if (missing is not null)
                    return s.Out.Fail(DownloaderCode.IsCode(missing)
                        ? $"'{missing}' looks like a Downloader code; give a code on its own, not next to files"
                        : $"no such file: {missing}", Output.Usage);
                files = args.ToArray();
            }

            ApkFile app;
            try
            {
                app = ApkFile.Open(files);
            }
            catch (ApkException e) when (address is not null && e.Problem == ApkProblem.Damaged)
            {
                return s.Out.Fail($"the code {code} leads to {address}, which is not an APK file ({e.Message}). Many codes lead to a web page.");
            }
            return Show(s, app, code, address);
        }
        catch (DownloaderCodeException e)
        {
            return s.Out.Fail(e.Message);
        }
        catch (ApkException e)
        {
            return s.Out.Fail(e.Problem == ApkProblem.BadSignature
                ? $"the APK is not what its developer signed: {e.Message}"
                : $"the APK cannot be used: {e.Message}");
        }
        catch (HttpRequestException e)
        {
            return s.Out.Fail($"the download failed: {e.Message}");
        }
        finally
        {
            if (temp is not null)
                try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(HttpClient http, Uri address, string file, CancellationToken ct)
    {
        using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxDownload)
            throw new ApkException(ApkProblem.TooLarge, "the file behind the code is larger than 512 MB");
        await using var from = await response.Content.ReadAsStreamAsync(ct);
        await using var to = File.Create(file);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, ct)) > 0)
        {
            // The size the server names is a claim: stop at the limit whatever it says.
            if ((total += read) > MaxDownload)
                throw new ApkException(ApkProblem.TooLarge, "the file behind the code is larger than 512 MB");
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    /// <summary>A certificate as people compare it: the SHA-256 of it, in hex pairs.</summary>
    public static string Fingerprint(byte[] certificate) =>
        string.Join(':', SHA256.HashData(certificate).Select(b => b.ToString("X2")));

    /// <summary>One line per reason the app cannot run on a TV.</summary>
    public static IReadOnlyList<string> Reasons(ApkInfo info) => info.TvRefusals().Select(reason => reason switch
    {
        ApkTvRefusal.NeedsNewerAndroid => $"it needs Android API level {info.MinSdk}; the TizenForge runtime is level {ApkInfo.RuntimeSdk} (Android 12)",
        ApkTvRefusal.WatchApp => "it is made for a watch",
        ApkTvRefusal.NoCodeForTheTv => $"its native code is for {string.Join(", ", info.Abis)}; a TV needs {ApkInfo.TvAbi}",
        _ => reason.ToString(),
    }).ToList();

    private static int Show(CliServices s, ApkFile app, string? code, Uri? address)
    {
        var info = app.Info;
        var reasons = Reasons(info);
        var fingerprints = app.Signers.Certificates.Select(Fingerprint).ToList();

        var text = new List<string>
        {
            $"{info.Label}  {info.Package}",
            $"  version      {(info.VersionName.Length > 0 ? info.VersionName + " " : "")}(code {info.VersionCode})",
            $"  Android      from API level {info.MinSdk}, made for {info.TargetSdk}",
            $"  native code  {(info.Abis.Count > 0 ? string.Join(", ", info.Abis) : "none")}",
        };
        if (info.Splits.Count > 0)
            text.Add($"  parts        {string.Join(", ", info.Splits)}");
        if (address is not null)
            text.Add($"  from         code {code}: {address}");
        text.Add($"  signature    verified, scheme v{(int)app.Signers.Scheme}");
        foreach (var fingerprint in fingerprints)
            text.Add($"  signed by    SHA-256 {fingerprint}");
        if (app.Signers.Lineage.Count > 1)
            text.Add($"  key rotation {app.Signers.Lineage.Count} certificates, the last one signs");
        text.Add("");
        if (reasons.Count == 0)
            text.Add("Nothing in the APK stands in the way of the TizenForge runtime on a TV. Whether it works there is another matter: apps that need Google Play services do not.");
        else
            foreach (var reason in reasons)
                text.Add($"It cannot run on a TV: {reason}.");
        text.Add("Installing an APK on a TV is not in this version yet.");

        return s.Out.Result(new
        {
            ok = true,
            package = info.Package,
            label = info.Label,
            versionName = info.VersionName,
            versionCode = info.VersionCode,
            minSdk = info.MinSdk,
            targetSdk = info.TargetSdk,
            abis = info.Abis,
            splits = info.Splits,
            code,
            url = address?.ToString(),
            signatureScheme = (int)app.Signers.Scheme,
            signers = fingerprints,
            fitsTv = reasons.Count == 0,
            reasons,
        }, text);
    }
}
