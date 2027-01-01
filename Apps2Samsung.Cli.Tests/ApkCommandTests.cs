using Apps2Samsung.Apk;
using Apps2Samsung.Cli.Commands;

namespace Apps2Samsung.Cli.Tests;

/// <summary>The <c>apk</c> verb (#1262): what it says about an app, apart from the reading Core does.</summary>
public sealed class ApkCommandTests
{
    private static readonly ApkInfo Fine = new("org.example.app", 1, "1", "App", 21, 33, new[] { "armeabi-v7a" }, false, [], null, null);

    [Fact]
    public void The_verb_and_its_help_exist()
    {
        Assert.Contains("apk", Dispatch.Verbs);
        Assert.Contains("Downloader code", Help.For("apk"));
    }

    [Fact]
    public void A_fingerprint_is_the_sha256_in_hex_pairs()
    {
        // SHA-256 of nothing.
        Assert.Equal("E3:B0:C4:42:98:FC:1C:14:9A:FB:F4:C8:99:6F:B9:24:27:AE:41:E4:64:9B:93:4C:A4:95:99:1B:78:52:B8:55", ApkCommand.Fingerprint([]));
    }

    [Fact]
    public void An_app_that_fits_has_no_reasons()
    {
        Assert.Empty(ApkCommand.Reasons(Fine));
    }

    [Fact]
    public void Each_reason_names_what_the_app_has_and_what_a_TV_needs()
    {
        var reasons = ApkCommand.Reasons(Fine with { MinSdk = 34, Watch = true, Abis = new[] { "arm64-v8a", "x86_64" } });

        Assert.Equal(3, reasons.Count);
        Assert.Contains("level 34", reasons[0]);
        Assert.Contains("level 31", reasons[0]);
        Assert.Contains("watch", reasons[1]);
        Assert.Contains("arm64-v8a, x86_64", reasons[2]);
        Assert.Contains("armeabi-v7a", reasons[2]);
    }
}
