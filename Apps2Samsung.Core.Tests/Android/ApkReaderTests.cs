using System.Buffers.Binary;
using Apps2Samsung.Android;

namespace Apps2Samsung.Tests.Android;

/// <summary>
/// The APK reader (#1262), against the test APKs of the TizenForge APK wrapper: the same files give
/// the same answers as in TizenForge's own tests (tests/verify.rs).
/// </summary>
public sealed class ApkReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("a2s-apk-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Android", "Fixtures", name);

    private static int PngWidth(byte[] png) => (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));

    [Fact]
    public void ReadsTheManifestAndTheResources()
    {
        var info = ApkReader.Read(Fixture("v2-v3.apk"));

        Assert.Equal("org.example.Test", info.Package);
        Assert.Equal(7, info.VersionCode);
        Assert.Equal("1.7", info.VersionName);
        Assert.Equal("Test & <App>", info.Label); // the name that is not for one language, not the German one
        Assert.Equal(21, info.MinSdk);
        Assert.Equal(33, info.TargetSdk);
        Assert.Equal(new[] { "armeabi-v7a", "x86" }, info.Abis);
        Assert.False(info.Watch);
        Assert.False(info.LacksTvCode);
        Assert.Empty(info.Splits);
        Assert.NotNull(info.Icon);
        Assert.Equal(8, PngWidth(info.Icon!)); // the icon with the highest density
        Assert.Null(info.SquareIcon);
    }

    [Fact]
    public void ReadsAnOlderTarget()
    {
        var info = ApkReader.Read(Fixture("v1.apk"));

        Assert.Equal(("org.example.Test", 28), (info.Package, info.TargetSdk));
    }

    [Fact]
    public void JoinsTheSplitsOfAnApp_InAnyOrder()
    {
        var info = ApkReader.Read(Fixture("split-density.apk"), Fixture("split-base.apk"), Fixture("split-abi.apk"));

        Assert.Equal("org.example.Test", info.Package);
        Assert.Equal("Test & <App>", info.Label);
        Assert.Equal(new[] { "armeabi-v7a" }, info.Abis);
        Assert.Equal(new[] { "config.armeabi_v7a", "config.xxhdpi" }, info.Splits);
        Assert.Equal(12, PngWidth(info.Icon!)); // the icon of the density split
    }

    [Fact]
    public void RefusesWrongSplits()
    {
        var alone = Assert.Throws<ApkException>(() => ApkReader.Read(Fixture("split-base.apk")));
        Assert.Equal(ApkProblem.Unsupported, alone.Problem);
        Assert.Contains("other parts", alone.Message);

        var onlyPart = Assert.Throws<ApkException>(() => ApkReader.Read(Fixture("split-abi.apk")));
        Assert.Equal(ApkProblem.Unsupported, onlyPart.Problem);

        var twoBases = Assert.Throws<ApkException>(() => ApkReader.Read(Fixture("split-base.apk"), Fixture("v2-v3.apk")));
        Assert.Contains("two base", twoBases.Message);

        var copy = Path.Combine(_dir, "again.apk");
        File.Copy(Fixture("split-abi.apk"), copy);
        var twice = Assert.Throws<ApkException>(() => ApkReader.Read(Fixture("split-base.apk"), Fixture("split-abi.apk"), copy));
        Assert.Contains("same name", twice.Message);
    }

    [Fact]
    public void RefusesAFileThatIsNoApk()
    {
        var text = Path.Combine(_dir, "notes.apk");
        File.WriteAllText(text, "not a zip file at all");
        Assert.Equal(ApkProblem.Damaged, Assert.Throws<ApkException>(() => ApkReader.Read(text)).Problem);

        var zip = Path.Combine(_dir, "empty.apk");
        using (System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create)) { }
        var noManifest = Assert.Throws<ApkException>(() => ApkReader.Read(zip));
        Assert.Contains("AndroidManifest.xml", noManifest.Message);
    }

    // A damaged manifest or resource table must give an answer or a refusal, never a crash: every
    // truncation of both files is tried.
    [Fact]
    public void SurvivesDamage()
    {
        using var source = System.IO.Compression.ZipFile.OpenRead(Fixture("v2-v3.apk"));
        foreach (var name in new[] { "AndroidManifest.xml", "resources.arsc" })
        {
            using var stream = source.GetEntry(name)!.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var whole = memory.ToArray();

            for (int length = 0; length < whole.Length; length += 7)
            {
                var path = Path.Combine(_dir, $"cut-{name}-{length}.apk");
                using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
                {
                    foreach (var entry in source.Entries)
                    {
                        using var target = zip.CreateEntry(entry.FullName).Open();
                        if (entry.FullName == name)
                        {
                            target.Write(whole, 0, length);
                        }
                        else
                        {
                            using var from = entry.Open();
                            from.CopyTo(target);
                        }
                    }
                }
                try
                {
                    var info = ApkReader.Read(path);
                    Assert.Equal("org.example.Test", info.Package);
                }
                catch (ApkException)
                {
                    // refused: fine
                }
                File.Delete(path);
            }
        }
    }

    [Theory]
    [InlineData("lib/armeabi-v7a/libtest.so", "armeabi-v7a")]
    [InlineData("lib/x86/deep/libtest.so", "x86")]
    [InlineData("lib/armeabi-v7a/readme.txt", null)]
    [InlineData("lib/libtest.so", null)]
    [InlineData("assets/lib/x86/libtest.so", null)]
    public void AbiOf_ReadsTheFolderOfANativeLibrary(string entry, string? expected)
    {
        Assert.Equal(expected, ApkReader.AbiOf(entry));
    }
}
