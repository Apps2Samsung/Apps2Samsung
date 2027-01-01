using Apps2Samsung.Apk;

namespace Apps2Samsung.Tests.Apk;

/// <summary>
/// The APK signature check (#1262), against the test APKs of the TizenForge APK wrapper: the same
/// files give the same signers and the same refusals as in TizenForge's own tests (tests/verify.rs).
/// </summary>
public sealed class ApkSignatureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("a2s-apksig-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Apk", "Fixtures", name);

    private static byte[] Der(string name) => File.ReadAllBytes(Fixture(name + ".der"));

    private string Changed(string name, byte[] data)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static void Replace(byte[] data, byte[] old, byte[] with)
    {
        int at = data.AsSpan().IndexOf(old);
        Assert.True(at >= 0);
        with.CopyTo(data, at);
    }

    [Theory]
    [InlineData("v1", ApkSignatureScheme.V1, "old", "")]
    [InlineData("v1-ec", ApkSignatureScheme.V1, "ec", "")]
    [InlineData("v1-md5", ApkSignatureScheme.V1, "md5", "")]
    [InlineData("v1-v2", ApkSignatureScheme.V2, "old", "")]
    [InlineData("v2-ec", ApkSignatureScheme.V2, "ec", "")]
    [InlineData("v2-two", ApkSignatureScheme.V2, "old,ec", "")]
    [InlineData("v2-v3", ApkSignatureScheme.V3, "old", "")]
    [InlineData("rotated", ApkSignatureScheme.V3, "new", "old,new")]
    // Its rotation counts from Android 13 on, and the TizenForge runtime is Android 12: the old key signs.
    [InlineData("rotated-33", ApkSignatureScheme.V3, "old", "")]
    public void FindsTheSigners(string apk, ApkSignatureScheme scheme, string certificates, string lineage)
    {
        var signers = ApkSignature.Verify(Fixture(apk + ".apk"));

        static byte[][] Wanted(string names) => names.Length == 0 ? [] : names.Split(',').Select(Der).ToArray();
        Assert.Equal(scheme, signers.Scheme);
        Assert.Equal(Wanted(certificates), signers.Certificates);
        Assert.Equal(Wanted(lineage), signers.Lineage.Select(entry => entry.Certificate));
    }

    [Fact]
    public void RefusesARemovedV3Signature()
    {
        // Without the known number of its scheme the v3 block counts as absent; the v2 one says it was there.
        var data = File.ReadAllBytes(Fixture("v2-v3.apk"));
        Replace(data, BitConverter.GetBytes(0xf05368c0u), [1, 2, 3, 4]);

        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Changed("stripped.apk", data)));
        Assert.Equal(ApkProblem.BadSignature, error.Problem);
        Assert.Contains("v3 was removed", error.Message);
    }

    [Fact]
    public void RefusesARemovedV2Signature()
    {
        // The v1 signature names the newer schemes the APK was signed with: v2 gone means it was taken out.
        var data = File.ReadAllBytes(Fixture("v1-v2.apk"));
        Replace(data, BitConverter.GetBytes(0x7109871au), [1, 2, 3, 4]);

        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Changed("stripped-v2.apk", data)));
        Assert.Equal(ApkProblem.BadSignature, error.Problem);
        Assert.Contains("v2 or v3 was removed", error.Message);
    }

    [Fact]
    public void RefusesV1Alone_ForAnAppMadeForAndroid11OrNewer()
    {
        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Fixture("v1-target33.apk")));
        Assert.Equal(ApkProblem.BadSignature, error.Problem);
        Assert.Contains("API level 30", error.Message);
    }

    [Fact]
    public void Open_GivesTheAppAndItsSigners()
    {
        var app = ApkFile.Open(Fixture("split-density.apk"), Fixture("split-base.apk"), Fixture("split-abi.apk"));

        Assert.Equal("org.example.Test", app.Info.Package);
        Assert.Equal(new[] { "config.armeabi_v7a", "config.xxhdpi" }, app.Info.Splits);
        Assert.Equal(new[] { Der("old") }, app.Signers.Certificates);
    }

    [Theory]
    [InlineData("split-abi-ec", ApkProblem.Unsupported, "another signer")]
    [InlineData("split-abi-update", ApkProblem.Damaged, "another app or version")]
    public void Open_RefusesAPartThatDoesNotBelong(string part, ApkProblem problem, string text)
    {
        var error = Assert.Throws<ApkException>(() => ApkFile.Open(Fixture("split-base.apk"), Fixture(part + ".apk")));
        Assert.Equal(problem, error.Problem);
        Assert.Contains(text, error.Message);
    }

    [Fact]
    public void Open_RefusesNoFiles()
    {
        Assert.Equal(ApkProblem.Unsupported, Assert.Throws<ApkException>(() => ApkFile.Open()).Problem);
    }

    // A v1 signature covers the files, not the archive: a name twice, an unsafe name or headers that
    // disagree could show one reader another app than the one that was signed.
    [Theory]
    [InlineData("classes.dex", "../../a.dex", "not safe")]
    [InlineData("classes.dex", "resources.a", "different")]
    public void RefusesAnArchiveTwoReadersCouldReadTwoWays(string name, string with, string text)
    {
        var data = File.ReadAllBytes(Fixture("v1.apk"));
        // Only in the central directory, which stands last: the local header keeps the old name.
        int at = data.AsSpan().LastIndexOf(System.Text.Encoding.ASCII.GetBytes(name));
        System.Text.Encoding.ASCII.GetBytes(with).CopyTo(data, at);

        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Changed("twisted.apk", data)));
        Assert.Equal(ApkProblem.Damaged, error.Problem);
        Assert.Contains(text, error.Message);
    }

    [Fact]
    public void RefusesAFileThatIsNoApk()
    {
        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Changed("notes.apk", "not a zip file at all, but long enough"u8.ToArray())));
        Assert.Equal(ApkProblem.Damaged, error.Problem);
    }

    // The heart of it: change one byte, or cut the file, and it must be refused. A change may only
    // pass inside the signing block, where the padding and the signature of the scheme that is not
    // used have no effect, and then the signers are the same. Every byte from the signing block to
    // the end is tried, and every 11th byte of the content before it.
    // Scheme v1 signs the files one by one, so there the fields of the archive and META-INF may
    // change unseen, and only the signers are held the same. Its file is tried at every third byte.
    [Theory]
    [InlineData("v2-v3", true)]
    [InlineData("rotated", true)]
    [InlineData("v2-two", true)]
    [InlineData("v1", false)]
    public void SurvivesDamage(string name, bool wholeFileSigned)
    {
        var data = File.ReadAllBytes(Fixture(name + ".apk"));
        var wanted = ApkSignature.Verify(Fixture(name + ".apk"));

        int directory = (int)BitConverter.ToUInt32(data, data.Length - 6);
        int blockStart = wholeFileSigned ? directory - (int)BitConverter.ToUInt64(data, directory - 24) - 8 : 0;
        var positions = Enumerable.Range(0, data.Length).Where(at => wholeFileSigned ? at >= blockStart || at % 11 == 0 : at % 3 == 0).ToArray();
        var unseen = new System.Collections.Concurrent.ConcurrentBag<int>();

        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, positions.Length), range =>
        {
            var path = Path.Combine(_dir, $"{name}-{range.Item1}.apk");
            for (int index = range.Item1; index < range.Item2; index++)
            {
                int at = positions[index];
                if (index % 8 == 0)
                {
                    File.WriteAllBytes(path, data[..at]);
                    Assert.Throws<ApkException>(() => ApkSignature.Verify(path));
                }

                var changed = (byte[])data.Clone();
                changed[at] ^= new byte[] { 0xff, 0x01, 0x80 }[at % 3];
                File.WriteAllBytes(path, changed);
                try
                {
                    var signers = ApkSignature.Verify(path);
                    unseen.Add(at);
                    Assert.Equal(wanted.Scheme, signers.Scheme);
                    Assert.Equal(wanted.Certificates, signers.Certificates);
                    Assert.Equal(wanted.Lineage.Select(entry => entry.Certificate), signers.Lineage.Select(entry => entry.Certificate));
                }
                catch (ApkException)
                {
                    // refused: what should happen
                }
            }
        });

        if (wholeFileSigned)
            Assert.All(unseen, at => Assert.InRange(at, blockStart, directory - 1));
    }

    [Fact]
    public void CertificateKey_IsTheKeyOfTheCertificate()
    {
        var der = Der("old");
        Assert.True(ApkDer.CertificateKey(der, out var key));
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(der);
        Assert.Equal(certificate.PublicKey.ExportSubjectPublicKeyInfo(), key.ToArray());

        Assert.False(ApkDer.CertificateKey(der.AsSpan(0, der.Length - 1), out _));
        Assert.False(ApkDer.CertificateKey([], out _));
    }
}
