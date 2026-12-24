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
    public void AnApkWithOnlyAV1Signature_IsNotSupportedYet()
    {
        var error = Assert.Throws<ApkException>(() => ApkSignature.Verify(Fixture("v1.apk")));
        Assert.Equal(ApkProblem.Unsupported, error.Problem);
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
    [Theory]
    [InlineData("v2-v3")]
    [InlineData("rotated")]
    [InlineData("v2-two")]
    public void SurvivesDamage(string name)
    {
        var data = File.ReadAllBytes(Fixture(name + ".apk"));
        var wanted = ApkSignature.Verify(Fixture(name + ".apk"));

        int directory = (int)BitConverter.ToUInt32(data, data.Length - 6);
        int blockStart = directory - (int)BitConverter.ToUInt64(data, directory - 24) - 8;
        var positions = Enumerable.Range(0, data.Length).Where(at => at >= blockStart || at % 11 == 0).ToArray();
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

        Assert.All(unseen, at => Assert.InRange(at, blockStart, directory - 1));
    }

    [Fact]
    public void CertificateKey_IsTheKeyOfTheCertificate()
    {
        var der = Der("old");
        Assert.True(ApkSignature.CertificateKey(der, out var key));
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(der);
        Assert.Equal(certificate.PublicKey.ExportSubjectPublicKeyInfo(), key.ToArray());

        Assert.False(ApkSignature.CertificateKey(der.AsSpan(0, der.Length - 1), out _));
        Assert.False(ApkSignature.CertificateKey([], out _));
    }
}
