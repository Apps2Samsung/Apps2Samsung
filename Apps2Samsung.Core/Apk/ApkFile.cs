namespace Apps2Samsung.Apk
{
    /// <summary>
    /// An Android app that was checked (#1262): what it says about itself, and who signed it. This is
    /// the way in for anything that installs: <see cref="Open"/> verifies before it reads, so there is
    /// no app in hand that was not proven to be its developer's file.
    /// </summary>
    /// <param name="Info">What the app says about itself.</param>
    /// <param name="Signers">Who signed it; the same for every part of the app.</param>
    public sealed record ApkFile(ApkInfo Info, ApkSigners Signers)
    {
        /// <summary>
        /// Opens an app from its APK files, in any order: the base APK and, for an app in parts, its
        /// splits. Each file's signature is verified with the newest scheme it has, as Android 12
        /// does, then the parts are held against each other (one app, one version, one signer).
        /// Throws <see cref="ApkException"/> with the reason.
        /// </summary>
        public static ApkFile Open(params string[] apkPaths)
        {
            if (apkPaths is null)
                throw new ArgumentNullException(nameof(apkPaths));
            var parts = new List<ApkReader.Part>();
            try
            {
                foreach (var path in apkPaths)
                {
                    var part = ApkReader.Part.Open(path);
                    parts.Add(part);
                    part.Signers = ApkSignature.SignersOf(part.Zip, part.Manifest.TargetSdk);
                }
                var info = ApkReader.Read(parts, out var basePart);
                var signers = basePart.Signers!;
                foreach (var part in parts)
                {
                    if (ReferenceEquals(part, basePart))
                        continue;
                    if (!SameCertificates(part.Signers!, signers))
                        throw new ApkException(ApkProblem.Unsupported, "a part of the app has another signer");
                    // A split does not always name the target API level itself.
                    ApkSignature.CheckSchemeFor(part.Signers!, basePart.Manifest.TargetSdk);
                }
                return new ApkFile(info, signers);
            }
            finally
            {
                foreach (var part in parts)
                    part.Dispose();
            }
        }

        private static bool SameCertificates(ApkSigners a, ApkSigners b) =>
            a.Certificates.Count == b.Certificates.Count
            && a.Certificates.Zip(b.Certificates).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));
    }
}
