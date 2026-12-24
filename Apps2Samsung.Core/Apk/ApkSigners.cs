namespace Apps2Samsung.Apk
{
    public enum ApkSignatureScheme { V1 = 1, V2 = 2, V3 = 3 }

    /// <summary>A certificate of a key rotation (scheme v3) with Android's capability flags for it.</summary>
    public sealed record ApkLineageEntry(byte[] Certificate, uint Flags);

    /// <summary>
    /// Who signed an APK (#1262), as <see cref="ApkSignature.Verify"/> found it. Android goes by these
    /// certificates to decide whether an update comes from the same developer.
    /// </summary>
    /// <param name="Scheme">The signature scheme that was verified.</param>
    /// <param name="Certificates">The DER certificate of each signer.</param>
    /// <param name="Lineage">The certificates of a key rotation, from the oldest to the present one; empty without one.</param>
    public sealed record ApkSigners(
        ApkSignatureScheme Scheme,
        IReadOnlyList<byte[]> Certificates,
        IReadOnlyList<ApkLineageEntry> Lineage);
}
