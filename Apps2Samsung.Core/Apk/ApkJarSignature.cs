using System.Security.Cryptography;
using System.Text;

namespace Apps2Samsung.Apk
{
    /// <summary>
    /// The JAR signature (scheme v1) of an APK (#1262), as Android 12 verifies it for an APK without
    /// the schemes v2 and v3. A port of the TizenForge APK wrapper's check (GPL-3.0-only).
    /// <para>
    /// Unlike v2 and v3 it signs the files one by one, not the archive: META-INF and the ZIP's own
    /// fields are outside it. That is why the strict <see cref="ApkZip"/> matters here.
    /// </para>
    /// </summary>
    internal static class ApkJarSignature
    {
        private const string ManifestName = "META-INF/MANIFEST.MF";
        private const long MaxFile = 32 << 20;
        private const int MaxSigners = 10;

        /// <summary>The digests a signature can name, the strongest first, with the start of their attribute names.</summary>
        private static readonly (HashAlgorithmName Hash, string[] Names)[] Hashes =
        {
            (HashAlgorithmName.SHA512, new[] { "sha-512" }),
            (HashAlgorithmName.SHA384, new[] { "sha-384" }),
            (HashAlgorithmName.SHA256, new[] { "sha-256" }),
            (HashAlgorithmName.SHA1, new[] { "sha1", "sha-1" }),
        };

        private sealed record Section(Dictionary<string, string> Attributes, int Start, int Length)
        {
            /// <summary>The strongest digest with this end of its name, for example <c>-digest</c>.</summary>
            public (HashAlgorithmName Hash, string Value)? Digest(string end)
            {
                foreach (var (hash, names) in Hashes)
                    foreach (var name in names)
                        if (Attributes.TryGetValue(name + end, out var value))
                            return (hash, value);
                return null;
            }
        }

        private sealed record JarManifest(Section Main, Dictionary<string, Section> Files);

        private static List<Section> Sections(byte[] data)
        {
            var result = new List<Section>();
            int start = 0, at = 0;
            var lines = new List<List<byte>>();
            while (at < data.Length)
            {
                int newline = Array.IndexOf(data, (byte)'\n', at);
                int length = newline < 0 ? data.Length - at : newline - at + 1;
                var line = data.AsSpan(at, length);
                if (line.Length > 0 && line[^1] == '\n')
                    line = line[..^1];
                if (line.Length > 0 && line[^1] == '\r')
                    line = line[..^1];
                at += length;

                if (line.Length > 0)
                {
                    if (line[0] == ' ' && lines.Count > 0)
                        lines[^1].AddRange(line[1..]);
                    else
                        lines.Add(new List<byte>(line.ToArray()));
                }
                if (line.Length == 0 || at == data.Length)
                {
                    if (lines.Count > 0)
                    {
                        result.Add(new Section(Attributes(lines), start, at - start));
                        lines.Clear();
                    }
                    start = at;
                }
            }
            return result;
        }

        private static Dictionary<string, string> Attributes(List<List<byte>> lines)
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                string text;
                try
                {
                    text = strict.GetString(line.ToArray());
                }
                catch (ArgumentException)
                {
                    throw Damaged("a line of the JAR signature is wrong");
                }
                int split = text.IndexOf(": ", StringComparison.Ordinal);
                if (split < 0)
                    throw Damaged("a line of the JAR signature is wrong");
                if (!result.TryAdd(text[..split].ToLowerInvariant(), text[(split + 2)..]))
                    throw Damaged("the JAR signature has an attribute two times");
            }
            return result;
        }

        private static JarManifest Parse(byte[] data)
        {
            var all = Sections(data);
            if (all.Count == 0)
                throw Damaged("a file of the JAR signature is empty");
            var files = new Dictionary<string, Section>(StringComparer.Ordinal);
            foreach (var section in all.Skip(1))
            {
                if (!section.Attributes.TryGetValue("name", out var name))
                    throw Damaged("a part of the JAR signature has no name");
                if (!files.TryAdd(name, section))
                    throw Damaged("the JAR signature has a file two times");
            }
            return new JarManifest(all[0], files);
        }

        private sealed record Signer(byte[] Certificate, HashSet<string> Files);

        public static ApkSigners Verify(ApkZip zip)
        {
            var manifestEntry = zip.Find(ManifestName) ?? throw Bad("the APK is not signed");
            var manifestData = zip.Read(manifestEntry, MaxFile);
            var manifest = Parse(manifestData);

            var signers = new List<Signer>();
            int index = 0;
            foreach (var entry in zip.Entries)
            {
                if (!entry.Name.EndsWith(".SF", StringComparison.Ordinal))
                    continue;
                var stem = entry.Name[..^3];
                if (!IsSignatureFolder(stem))
                    continue;
                if (index++ == MaxSigners)
                    throw new ApkException(ApkProblem.TooLarge, "the APK has too many signers");
                var block = new[] { "RSA", "EC", "DSA" }.Select(end => zip.Find(stem + "." + end)).FirstOrDefault(found => found is not null);
                if (block is not null)
                    signers.Add(VerifySigner(zip, entry, block, manifestData, manifest));
            }
            if (signers.Count == 0)
                throw Bad("the APK is not signed");

            foreach (var entry in zip.Entries)
            {
                if (entry.IsFolder || entry.Name.StartsWith("META-INF/", StringComparison.Ordinal))
                    continue;
                if (signers.Any(signer => !signer.Files.Contains(entry.Name)))
                    throw Bad($"not all signers signed \"{entry.Name}\"");
                if (!manifest.Files.TryGetValue(entry.Name, out var section) || section.Digest("-digest") is not { } wanted)
                    throw Bad($"\"{entry.Name}\" has no digest");
                using var hash = IncrementalHash.CreateHash(wanted.Hash);
                zip.ReadContent(entry, chunk => hash.AppendData(chunk));
                if (Convert.ToBase64String(hash.GetHashAndReset()) != wanted.Value)
                    throw Bad($"\"{entry.Name}\" was changed");
            }
            return new ApkSigners(ApkSignatureScheme.V1, signers.Select(signer => signer.Certificate).ToList(), Array.Empty<ApkLineageEntry>());
        }

        private static bool IsSignatureFolder(string stem)
        {
            const string Folder = "META-INF/";
            return stem.StartsWith(Folder, StringComparison.Ordinal) && stem.Length > Folder.Length && stem.IndexOf('/', Folder.Length) < 0;
        }

        private static string Base64Hash(HashAlgorithmName hash, ReadOnlySpan<byte> data) =>
            Convert.ToBase64String(CryptographicOperations.HashData(hash, data));

        private static Signer VerifySigner(ApkZip zip, ApkZip.Entry file, ApkZip.Entry block, byte[] manifestData, JarManifest manifest)
        {
            var data = zip.Read(file, MaxFile);
            var certificate = VerifyPkcs7(zip.Read(block, MaxFile), data);
            var signed = Parse(data);

            // The signature file says which newer schemes the APK was signed with: one of them missing
            // means it was taken out to fall back on this weaker one.
            if (signed.Main.Attributes.TryGetValue("x-android-apk-signed", out var schemes)
                && schemes.Split(',').Any(scheme => scheme.Trim() is "2" or "3"))
                throw Bad("the signature of scheme v2 or v3 was removed");

            bool whole = signed.Main.Digest("-digest-manifest") is { } all && Base64Hash(all.Hash, manifestData) == all.Value;
            if (!whole)
            {
                foreach (var (name, section) in signed.Files)
                {
                    bool same = section.Digest("-digest") is { } wanted
                        && manifest.Files.TryGetValue(name, out var listed)
                        && Base64Hash(wanted.Hash, manifestData.AsSpan(listed.Start, listed.Length)) == wanted.Value;
                    if (!same)
                        throw Bad($"the digest of \"{name}\" was changed");
                }
            }
            return new Signer(certificate, signed.Files.Keys.ToHashSet(StringComparer.Ordinal));
        }

        private static HashAlgorithmName? HashOfOid(ReadOnlySpan<byte> oid)
        {
            if (oid.SequenceEqual((ReadOnlySpan<byte>)[0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 2, 5])) return HashAlgorithmName.MD5;
            if (oid.SequenceEqual((ReadOnlySpan<byte>)[0x2b, 14, 3, 2, 26])) return HashAlgorithmName.SHA1;
            if (oid.SequenceEqual((ReadOnlySpan<byte>)[0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, 1])) return HashAlgorithmName.SHA256;
            if (oid.SequenceEqual((ReadOnlySpan<byte>)[0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, 2])) return HashAlgorithmName.SHA384;
            if (oid.SequenceEqual((ReadOnlySpan<byte>)[0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, 3])) return HashAlgorithmName.SHA512;
            return null;
        }

        /// <summary>Verifies a PKCS #7 block over <paramref name="message"/> and gives the certificate of its signer.</summary>
        private static byte[] VerifyPkcs7(byte[] block, byte[] message)
        {
            if (!ParsePkcs7(block, out var certificate, out var hashOid, out var attributes, out var signature))
                throw Damaged("the block of the JAR signature is wrong");
            if (HashOfOid(hashOid) is not { } hash)
                throw new ApkException(ApkProblem.Unsupported, "the JAR signature has an old digest algorithm");
            if (certificate.IsEmpty || !ApkDer.CertificateKey(certificate, out var key))
                throw Bad("the JAR signature has no certificate");

            bool valid;
            if (!attributes.IsEmpty)
            {
                // The signature is over the attributes as a SET, but the block has them with the tag [0].
                var signedAttributes = attributes.ToArray();
                signedAttributes[0] = ApkDer.Set;
                valid = MessageDigest(attributes, out var digest)
                    && digest.SequenceEqual(CryptographicOperations.HashData(hash, message))
                    && ApkSignature.VerifyPlain(key, hash, signedAttributes, signature);
            }
            else
            {
                valid = ApkSignature.VerifyPlain(key, hash, message, signature);
            }
            if (!valid)
                throw Bad("the JAR signature does not match the key");
            return certificate.ToArray();
        }

        private static ReadOnlySpan<byte> SignedDataOid => [0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 1, 7, 2];
        private static ReadOnlySpan<byte> MessageDigestOid => [0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 1, 9, 4];

        private static bool ParsePkcs7(ReadOnlySpan<byte> block, out ReadOnlySpan<byte> certificate, out ReadOnlySpan<byte> hashOid,
            out ReadOnlySpan<byte> attributes, out ReadOnlySpan<byte> signature)
        {
            certificate = hashOid = attributes = signature = default;
            var outer = new ApkDer(block);
            if (!outer.Enter(ApkDer.Sequence, out var info) || !info.Expect(ApkDer.Oid, out var type) || !type.SequenceEqual(SignedDataOid))
                return false;
            if (!info.Enter(0xa0, out var wrapped) || !wrapped.Enter(ApkDer.Sequence, out var data))
                return false;
            if (!data.Skip() || !data.Expect(ApkDer.Set, out _) || !data.Expect(ApkDer.Sequence, out _))
                return false; // the version, the digest algorithms, the content
            if (!data.Enter(0xa0, out var certificates))
                return false;
            if (data.PeekTag == 0xa1 && !data.Skip())
                return false; // revocation lists
            if (!data.Enter(ApkDer.Set, out var signers) || !signers.Enter(ApkDer.Sequence, out var signer) || !signers.IsEmpty)
                return false; // exactly one signer in a block

            if (!signer.Skip() || !signer.Enter(ApkDer.Sequence, out var name))
                return false;
            if (!name.Next(out _, out _, out var issuer) || !name.Next(out _, out var serial, out _))
                return false;
            if (!signer.Enter(ApkDer.Sequence, out var hashAlgorithm) || !hashAlgorithm.Expect(ApkDer.Oid, out hashOid))
                return false;
            if (signer.PeekTag == 0xa0 && !signer.Next(out _, out _, out attributes))
                return false;
            if (!signer.Expect(ApkDer.Sequence, out _) || !signer.Expect(ApkDer.Octets, out signature))
                return false;

            // The certificate of the signer: the first one with that issuer and serial number.
            while (certificates.Next(out _, out _, out var whole))
            {
                if (ApkDer.Certificate(whole, out var itsSerial, out var itsIssuer, out _) && itsIssuer.SequenceEqual(issuer) && itsSerial.SequenceEqual(serial))
                {
                    certificate = whole;
                    break;
                }
            }
            return true;
        }

        private static bool MessageDigest(ReadOnlySpan<byte> attributes, out ReadOnlySpan<byte> digest)
        {
            digest = default;
            var outer = new ApkDer(attributes);
            if (!outer.Next(out _, out var content, out _))
                return false;
            var all = new ApkDer(content);
            while (all.Enter(ApkDer.Sequence, out var attribute))
            {
                if (!attribute.Expect(ApkDer.Oid, out var oid))
                    return false;
                if (oid.SequenceEqual(MessageDigestOid))
                    return attribute.Enter(ApkDer.Set, out var values) && values.Expect(ApkDer.Octets, out digest);
            }
            return false;
        }

        private static ApkException Damaged(string message) => new(ApkProblem.Damaged, message);

        private static ApkException Bad(string message) => new(ApkProblem.BadSignature, message);
    }
}
