using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Apps2Samsung.Apk
{
    /// <summary>
    /// Verifies that an APK is what its developer signed (#1262): the APK Signature Schemes v3 and v2,
    /// as Android 12 (API level 31) verifies them. That is the Android version the TizenForge runtime
    /// behaves as, so a file passes here exactly when it would pass there.
    /// <para>
    /// A C# port of the TizenForge APK wrapper's verification
    /// (https://github.com/TizenForge/apk-wrapper, GPL-3.0-only). Both schemes sign every byte of
    /// the file outside the signing block, so a file that passes is the developer's file, whole.
    /// </para>
    /// </summary>
    public static class ApkSignature
    {
        private const uint Sdk = 31;
        private const uint V2 = 0x7109871a;
        private const uint V3 = 0xf05368c0;
        private const uint StrippingProtection = 0xbeeff00d;
        private const uint ProofOfRotation = 0x3ba06f8c;
                private const long MaxBlock = 16 << 20;
        private const int MaxSigners = 10;
        private const int MaxLineage = 64;
        private const int Chunk = 1 << 20;

        /// <summary>Android 12 refuses an app for API level 30 or higher that has only the scheme v1.</summary>
        private const int FirstTargetWithoutV1 = 30;
        private const string NeedsV2 = "an app for API level 30 or higher needs the scheme v2 or v3";

        /// <summary>
        /// The signers of one APK file, by the newest scheme it has: v3, else v2, else v1 (the JAR
        /// signature) for an app made for an Android version that still accepts it. Throws
        /// <see cref="ApkException"/>: <see cref="ApkProblem.BadSignature"/> when the file is not what
        /// was signed, <see cref="ApkProblem.Unsupported"/> for an algorithm this cannot check.
        /// For an app in several parts use <see cref="ApkFile.Open"/>, which also holds the parts
        /// against each other.
        /// </summary>
        public static ApkSigners Verify(string apkPath)
        {
            using var zip = ApkZip.Open(apkPath);
            var entry = zip.Find("AndroidManifest.xml") ?? throw Damaged("it has no AndroidManifest.xml");
            var manifest = ApkManifest.Read(zip.Read(entry, ApkReader.MaxManifest));
            return SignersOf(zip, manifest.TargetSdk);
        }

        internal static ApkSigners SignersOf(ApkZip zip, int targetSdk)
        {
            try
            {
                var layout = Layout.Read(zip);
                ApkSigners? signers = null;
                if (layout.Block is not null)
                {
                    if (Find(layout.Block, V3) is { } v3)
                        signers = VerifyV3(zip.File, layout, v3);
                    else if (Find(layout.Block, V2) is { } v2)
                        signers = VerifyV2(zip.File, layout, v2);
                }
                if (signers is not null)
                {
                    zip.CheckFiles();
                    return signers;
                }
                if (targetSdk >= FirstTargetWithoutV1)
                    throw Bad(NeedsV2);
                return ApkJarSignature.Verify(zip);
            }
            catch (System.Security.Cryptography.CryptographicException e)
            {
                throw Bad("a key or a signature cannot be read", e);
            }
        }

        /// <summary>The rule for a part of an app, which does not always name the target itself.</summary>
        internal static void CheckSchemeFor(ApkSigners signers, int targetSdk)
        {
            if (signers.Scheme == ApkSignatureScheme.V1 && targetSdk >= FirstTargetWithoutV1)
                throw Bad(NeedsV2);
        }

        /// <summary>Where the parts of the file are: the signing block, the central directory, the end record.</summary>
        private sealed record Layout(long BlockStart, byte[]? Block, long Directory, long End, byte[] EndRecord)
        {
            public static Layout Read(ApkZip zip)
            {
                long directory = zip.Directory;
                var none = new Layout(directory, null, directory, zip.End, zip.EndRecord);
                if (directory < 32)
                    return none;
                var footer = ApkZip.ReadAt(zip.File, directory - 24, 24);
                if (!footer.AsSpan(8).SequenceEqual("APK Sig Block 42"u8))
                    return none;
                ulong blockSize = BinaryPrimitives.ReadUInt64LittleEndian(footer);
                if (blockSize > MaxBlock)
                    throw new ApkException(ApkProblem.TooLarge, "the signing block is too large");
                if (blockSize < 24 || (long)blockSize + 8 > directory)
                    throw Damaged("the size of the signing block is wrong");
                long start = directory - (long)blockSize - 8;
                var data = ApkZip.ReadAt(zip.File, start, (int)blockSize - 16);
                if (BinaryPrimitives.ReadUInt64LittleEndian(data) != blockSize)
                    throw Damaged("the signing block has two sizes");
                return new Layout(start, data[8..], directory, zip.End, zip.EndRecord);
            }
        }

        /// <summary>Reads the length-prefixed blocks the signing block is made of.</summary>
        private ref struct Cursor
        {
            public ReadOnlySpan<byte> Data;

            public Cursor(ReadOnlySpan<byte> data) => Data = data;

            public readonly bool IsEmpty => Data.IsEmpty;

            public ReadOnlySpan<byte> Take(long length)
            {
                if (length < 0 || length > Data.Length)
                    throw Damaged("a block ends too early");
                var head = Data[..(int)length];
                Data = Data[(int)length..];
                return head;
            }

            public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

            public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

            public Cursor Block() => new(Take(U32()));
        }

        /// <summary>The value of one scheme in the signing block, or null. The same scheme twice is refused.</summary>
        private static byte[]? Find(byte[] block, uint wanted)
        {
            var pairs = new Cursor(block);
            byte[]? found = null;
            while (!pairs.IsEmpty)
            {
                ulong length = pairs.U64();
                var pair = new Cursor(pairs.Take(length > int.MaxValue ? -1 : (long)length));
                if (pair.U32() != wanted)
                    continue;
                if (found is not null)
                    throw Damaged("the signing block has a scheme two times");
                found = pair.Data.ToArray();
            }
            return found;
        }

        private static ApkSigners VerifyV2(FileStream file, Layout layout, byte[] value)
        {
            var block = new Cursor(value);
            var signers = block.Block();
            var certificates = new List<byte[]>();
            var digests = new List<(HashAlgorithmName, byte[])>();
            while (!signers.IsEmpty)
            {
                var signer = signers.Block();
                var signed = signer.Block();
                var signatures = signer.Block();
                var key = signer.Block();
                var body = VerifySigner(signed.Data, signatures, key.Data, out var rest);

                var attributes = new Cursor(rest).Block();
                while (!attributes.IsEmpty)
                {
                    var attribute = attributes.Block();
                    if (attribute.U32() == StrippingProtection && attribute.U32() == 3)
                        throw Bad("the signature of scheme v3 was removed");
                }
                certificates.Add(body.Certificate);
                digests.Add(body.Digest);
                if (certificates.Count > MaxSigners)
                    throw new ApkException(ApkProblem.TooLarge, "the APK has too many signers");
            }
            if (certificates.Count == 0)
                throw Bad("there is no signer");
            CheckContent(file, layout, digests);
            return new ApkSigners(ApkSignatureScheme.V2, certificates, Array.Empty<ApkLineageEntry>());
        }

        private static ApkSigners VerifyV3(FileStream file, Layout layout, byte[] value)
        {
            var block = new Cursor(value);
            var signers = block.Block();
            (byte[] Certificate, (HashAlgorithmName, byte[]) Digest, List<ApkLineageEntry> Lineage)? result = null;
            while (!signers.IsEmpty)
            {
                var signer = signers.Block();
                var signed = signer.Block();
                uint min = signer.U32(), max = signer.U32();
                var signatures = signer.Block();
                var key = signer.Block();
                if (Sdk < min || Sdk > max)
                    continue;

                var body = VerifySigner(signed.Data, signatures, key.Data, out var restData);
                var rest = new Cursor(restData);
                if (rest.U32() != min || rest.U32() != max)
                    throw Bad("the signed Android versions are different");
                var attributes = rest.Block();
                var lineage = new List<ApkLineageEntry>();
                while (!attributes.IsEmpty)
                {
                    var attribute = attributes.Block();
                    if (attribute.U32() != ProofOfRotation)
                        continue;
                    lineage = VerifyLineage(attribute);
                    if (lineage.Count == 0 || !lineage[^1].Certificate.AsSpan().SequenceEqual(body.Certificate))
                        throw Bad("the key rotation does not end at the signer");
                }
                if (result is not null)
                    throw Bad("more than one signer is for this Android version");
                result = (body.Certificate, body.Digest, lineage);
            }
            if (result is not { } found)
                throw Bad("no signer is for this Android version");
            CheckContent(file, layout, new[] { found.Digest });
            return new ApkSigners(ApkSignatureScheme.V3, new[] { found.Certificate }, found.Lineage);
        }

        private readonly record struct Algorithm(HashAlgorithmName Hash, Padding Padding);

        private enum Padding { Pkcs1, Pss, Ecdsa }

        private static Algorithm? AlgorithmOf(uint id) => id switch
        {
            0x0101 => new(HashAlgorithmName.SHA256, Padding.Pss),
            0x0102 => new(HashAlgorithmName.SHA512, Padding.Pss),
            0x0103 => new(HashAlgorithmName.SHA256, Padding.Pkcs1),
            0x0104 => new(HashAlgorithmName.SHA512, Padding.Pkcs1),
            0x0201 => new(HashAlgorithmName.SHA256, Padding.Ecdsa),
            0x0202 => new(HashAlgorithmName.SHA512, Padding.Ecdsa),
            _ => null,
        };

        /// <summary>
        /// Checks one signer: the strongest supported signature over the signed data, that the
        /// certificate carries the key that signed, and that the digests and signatures name the same
        /// algorithms. <paramref name="rest"/> is the signed data after the certificates.
        /// </summary>
        private static (byte[] Certificate, (HashAlgorithmName, byte[]) Digest) VerifySigner(
            ReadOnlySpan<byte> signed, Cursor signatures, ReadOnlySpan<byte> key, out ReadOnlySpan<byte> rest)
        {
            var ids = new List<uint>();
            (uint Id, Algorithm Algorithm)? best = null;
            ReadOnlySpan<byte> bestSignature = default;
            while (!signatures.IsEmpty)
            {
                var signature = signatures.Block();
                uint id = signature.U32();
                var bytes = signature.Block().Data;
                ids.Add(id);
                if (AlgorithmOf(id) is { } algorithm
                    && (best is null || (best.Value.Algorithm.Hash == HashAlgorithmName.SHA256 && algorithm.Hash == HashAlgorithmName.SHA512)))
                {
                    best = (id, algorithm);
                    bestSignature = bytes;
                }
            }
            if (best is not { } chosen)
                throw new ApkException(ApkProblem.Unsupported, "no signature has a supported algorithm");
            if (!VerifyWithKey(key, chosen.Algorithm, signed, bestSignature))
                throw Bad("the signature does not match the key");

            var body = new Cursor(signed);
            var digests = body.Block();
            var digestIds = new List<uint>();
            byte[]? digest = null;
            while (!digests.IsEmpty)
            {
                var item = digests.Block();
                uint digestId = item.U32();
                digestIds.Add(digestId);
                if (digestId == chosen.Id)
                    digest = item.Block().Data.ToArray();
            }
            var certificates = body.Block();
            var certificate = certificates.Block().Data;
            if (!ApkDer.CertificateKey(certificate, out var certificateKey) || !certificateKey.SequenceEqual(key))
                throw Bad("the certificate has another key");
            if (digest is null || !digestIds.SequenceEqual(ids))
                throw Bad("the algorithms of the digests and the signatures are different");

            rest = body.Data;
            return (certificate.ToArray(), (chosen.Algorithm.Hash, digest));
        }

        /// <summary>Each certificate signs the next one, from the oldest to the newest.</summary>
        private static List<ApkLineageEntry> VerifyLineage(Cursor proof)
        {
            if (proof.U32() != 1)
                throw new ApkException(ApkProblem.Unsupported, "the key rotation has an unknown version");
            var lineage = new List<ApkLineageEntry>();
            uint lastAlgorithm = 0;
            while (!proof.IsEmpty)
            {
                var level = proof.Block();
                var signed = level.Block();
                uint flags = level.U32(), nextAlgorithm = level.U32();
                var signature = level.Block();
                var body = new Cursor(signed.Data);
                var certificate = body.Block().Data.ToArray();
                uint signedAlgorithm = body.U32();

                if (lineage.Count > 0)
                {
                    if (AlgorithmOf(lastAlgorithm) is not { } algorithm)
                        throw new ApkException(ApkProblem.Unsupported, "the key rotation has an unknown algorithm");
                    if (signedAlgorithm != lastAlgorithm
                        || !ApkDer.CertificateKey(lineage[^1].Certificate, out var key)
                        || !VerifyWithKey(key, algorithm, signed.Data, signature.Data))
                        throw Bad("the key rotation is not valid");
                }
                foreach (var entry in lineage)
                    if (entry.Certificate.AsSpan().SequenceEqual(certificate))
                        throw Bad("the key rotation has a certificate two times");
                if (lineage.Count == MaxLineage)
                    throw new ApkException(ApkProblem.TooLarge, "the key rotation is too long");
                lineage.Add(new ApkLineageEntry(certificate, flags));
                lastAlgorithm = nextAlgorithm;
            }
            return lineage;
        }

        /// <summary>A signature with the key of a certificate: PKCS #1 v1.5 for an RSA key, else ECDSA.</summary>
        internal static bool VerifyPlain(ReadOnlySpan<byte> spki, HashAlgorithmName hash, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) =>
            VerifyWithKey(spki, new Algorithm(hash, ApkDer.IsRsaKey(spki) ? Padding.Pkcs1 : Padding.Ecdsa), message, signature);

        private static bool VerifyWithKey(ReadOnlySpan<byte> spki, Algorithm algorithm, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
        {
            try
            {
                if (algorithm.Padding == Padding.Ecdsa)
                {
                    using var ec = ECDsa.Create();
                    ec.ImportSubjectPublicKeyInfo(spki, out int used);
                    return used == spki.Length
                        && ec.KeySize is 256 or 384 or 521
                        && ec.VerifyData(message, signature, algorithm.Hash, DSASignatureFormat.Rfc3279DerSequence);
                }
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(spki, out int read);
                return read == spki.Length
                    && rsa.KeySize is >= 1024 and <= 16384
                    && rsa.VerifyData(message, signature, algorithm.Hash,
                        algorithm.Padding == Padding.Pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
            }
            catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or ArgumentException)
            {
                // Not a key of this kind, a curve this platform does not have, or a signature that
                // cannot be read: all of them mean the signature is not proven.
                return false;
            }
        }

        private static void CheckContent(FileStream file, Layout layout, IReadOnlyList<(HashAlgorithmName Hash, byte[] Digest)> digests)
        {
            foreach (var hash in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA512 })
            {
                var wanted = digests.Where(item => item.Hash == hash).ToList();
                if (wanted.Count == 0)
                    continue;
                var actual = ContentDigest(file, layout, hash);
                if (wanted.Any(item => !CryptographicOperations.FixedTimeEquals(item.Digest, actual)))
                    throw Bad("the content of the APK was changed");
            }
        }

        /// <summary>
        /// Android's digest of an APK: the file outside the signing block in chunks of 1 MiB, each
        /// hashed, and then the hash of those hashes.
        /// </summary>
        private static byte[] ContentDigest(FileStream file, Layout layout, HashAlgorithmName hash)
        {
            // The end record counts as if the signing block were absent.
            var endRecord = (byte[])layout.EndRecord.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(endRecord.AsSpan(16), (uint)layout.BlockStart);

            using var chunkHash = IncrementalHash.CreateHash(hash);
            using var all = new MemoryStream();
            uint count = 0;
            var buffer = new byte[Chunk];
            Span<byte> prefix = stackalloc byte[5];

            void Add(ReadOnlySpan<byte> data)
            {
                Span<byte> head = stackalloc byte[5];
                head[0] = 0xa5;
                BinaryPrimitives.WriteUInt32LittleEndian(head[1..], (uint)data.Length);
                chunkHash.AppendData(head);
                chunkHash.AppendData(data);
                all.Write(chunkHash.GetHashAndReset());
                count++;
            }

            foreach (var (start, end) in new[] { (0L, layout.BlockStart), (layout.Directory, layout.End) })
            {
                file.Position = start;
                for (long at = start; at < end; at += Chunk)
                {
                    int length = (int)Math.Min(Chunk, end - at);
                    file.ReadExactly(buffer, 0, length);
                    Add(buffer.AsSpan(0, length));
                }
            }
            Add(endRecord);

            prefix[0] = 0x5a;
            BinaryPrimitives.WriteUInt32LittleEndian(prefix[1..], count);
            chunkHash.AppendData(prefix);
            chunkHash.AppendData(all.GetBuffer().AsSpan(0, (int)all.Length));
            return chunkHash.GetHashAndReset();
        }

        private static ApkException Damaged(string message) => new(ApkProblem.Damaged, message);

        private static ApkException Bad(string message, Exception? inner = null) => new(ApkProblem.BadSignature, message, inner);
    }
}
