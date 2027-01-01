using System.Text;
using static Apps2Samsung.Apk.AndroidBinary;

namespace Apps2Samsung.Apk
{
    /// <summary>
    /// Reads what an Android app says about itself from its APK files (#1262): the base APK and, for
    /// an app that ships in parts, its splits. Used to show the user what they picked and to build
    /// the TizenForge wrapper around it.
    /// <para>
    /// The rules are those of the TizenForge APK wrapper
    /// (https://github.com/TizenForge/apk-wrapper, GPL-3.0-only), which follows Android 12, so an
    /// app reads the same here as it does in TizenForge's own tool.
    /// </para>
    /// <para>
    /// This reads; it does not verify. It is internal for that reason: <see cref="ApkFile.Open"/> is
    /// the way in, and it checks each file's signature before anything read here is used.
    /// </para>
    /// </summary>
    internal static class ApkReader
    {
        internal const long MaxManifest = 8 << 20;
        private const long MaxResources = 64 << 20;
        private const long MaxIcon = 8 << 20;
        private const int MaxLabel = 100;

        private static readonly byte[] PngSignature = { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>Reads an app from its APK files, in any order, without checking a signature. For tests.</summary>
        internal static ApkInfo Read(params string[] apkPaths)
        {
            var parts = new List<Part>();
            try
            {
                foreach (var path in apkPaths)
                    parts.Add(Part.Open(path));
                return Read(parts, out _);
            }
            finally
            {
                foreach (var part in parts)
                    part.Dispose();
            }
        }

        internal static ApkInfo Read(List<Part> parts, out Part theBase)
        {
            Part? basePart = null;
            var splits = new List<Part>();
            foreach (var part in parts)
            {
                if (part.Manifest.Split is not null)
                    splits.Add(part);
                else if (basePart is not null)
                    throw new ApkException(ApkProblem.Damaged, "the app has two base APKs");
                else
                    basePart = part;
            }
            if (basePart is null)
                throw new ApkException(ApkProblem.Unsupported, "it is only a part of an app");
            theBase = basePart;
            var manifest = basePart.Manifest;
            if (manifest.SplitRequired && splits.Count == 0)
                throw new ApkException(ApkProblem.Unsupported, "the other parts of the app are absent");

            splits.Sort((a, b) => string.CompareOrdinal(a.Manifest.Split, b.Manifest.Split));
            for (int i = 1; i < splits.Count; i++)
                if (splits[i - 1].Manifest.Split == splits[i].Manifest.Split)
                    throw new ApkException(ApkProblem.Damaged, "two parts of the app have the same name");
            foreach (var split in splits)
                if (split.Manifest.Package != manifest.Package || split.Manifest.VersionCode != manifest.VersionCode)
                    throw new ApkException(ApkProblem.Damaged, "a part belongs to another app or version");

            var ordered = new List<Part> { basePart };
            ordered.AddRange(splits);

            var abis = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var part in ordered)
                foreach (var name in part.EntryNames)
                    if (AbiOf(name) is { } abi)
                        abis.Add(abi);

            var label = Label(manifest.Label, basePart.Resources()) ?? manifest.Package;
            var banner = Image(manifest.Banner, ordered);
            var icon = Image(manifest.Icon, ordered);

            return new ApkInfo(
                manifest.Package,
                manifest.VersionCode,
                manifest.VersionName,
                label,
                manifest.MinSdk,
                manifest.TargetSdk,
                abis.ToList(),
                manifest.Watch,
                splits.Select(split => split.Manifest.Split!).ToList(),
                banner ?? icon,
                banner is null ? null : icon);
        }

        /// <summary>The processor type of a native library entry, <c>lib/&lt;abi&gt;/...so</c>; else null.</summary>
        internal static string? AbiOf(string entryName)
        {
            if (!entryName.StartsWith("lib/", StringComparison.Ordinal))
                return null;
            var rest = entryName.AsSpan(4);
            int slash = rest.IndexOf('/');
            if (slash < 0 || !rest[(slash + 1)..].EndsWith(".so", StringComparison.Ordinal))
                return null;
            return rest[..slash].ToString();
        }

        private static string? Label(Value value, AndroidResourceTable? table)
        {
            string? text;
            if (value.Kind == ValueKind.Text)
            {
                text = value.Text;
            }
            else if (value.Kind == ValueKind.Reference && table is not null)
            {
                // The name that is not for one language first; OrderBy keeps the file's order otherwise.
                text = table.Values(value.Number)
                    .OrderBy(item => item.Config.AnyLanguage ? 0 : 1)
                    .Where(item => item.Value.Kind == ValueKind.Text)
                    .Select(item => item.Value.Text)
                    .FirstOrDefault();
            }
            else
            {
                return null;
            }
            if (text is null)
                return null;

            var clean = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
                clean.Append(Rune.IsControl(rune) || rune.Value is 0xFFFE or 0xFFFF ? " " : rune.ToString());
            var trimmed = clean.ToString().Trim();

            var cut = new StringBuilder();
            int taken = 0;
            foreach (var rune in trimmed.EnumerateRunes())
            {
                if (taken++ == MaxLabel)
                    break;
                cut.Append(rune.ToString());
            }
            return cut.Length == 0 ? null : cut.ToString();
        }

        /// <summary>
        /// The picture a manifest value names, as a PNG file: the one with the highest density that is
        /// a PNG. Null when it has none (a vector or adaptive icon, or only WebP).
        /// </summary>
        private static byte[]? Image(Value value, List<Part> parts)
        {
            const int AnyDensity = 0xfffe;
            var candidates = new List<(int Density, string Name)>();
            if (value.Kind == ValueKind.Text && value.Text is { } direct)
            {
                candidates.Add((0, direct));
            }
            else if (value.Kind == ValueKind.Reference)
            {
                foreach (var part in parts)
                {
                    if (part.Resources() is not { } table)
                        continue;
                    foreach (var (config, found) in table.Values(value.Number))
                        if (found.Kind == ValueKind.Text && found.Text is { } name)
                            candidates.Add((config.Density >= AnyDensity ? 0 : config.Density, name));
                }
            }

            foreach (var (_, name) in candidates.OrderByDescending(candidate => candidate.Density))
            {
                foreach (var part in parts)
                {
                    if (part.TryRead(name, MaxIcon) is not { } data)
                        continue;
                    if (data.AsSpan().StartsWith(PngSignature))
                        return data;
                    break; // found, but not a PNG: try the next density
                }
            }
            return null;
        }

        /// <summary>One APK file of an app.</summary>
        internal sealed class Part : IDisposable
        {
            private AndroidResourceTable? _resources;
            private bool _resourcesRead;

            private Part(ApkZip zip, ApkManifest manifest)
            {
                Zip = zip;
                Manifest = manifest;
            }

            public ApkZip Zip { get; }

            public ApkManifest Manifest { get; }

            /// <summary>Who signed this file; set once its signature is verified.</summary>
            public ApkSigners? Signers { get; set; }

            public IEnumerable<string> EntryNames => Zip.Entries.Select(entry => entry.Name);

            public static Part Open(string path)
            {
                var zip = ApkZip.Open(path);
                try
                {
                    var entry = zip.Find("AndroidManifest.xml")
                        ?? throw new ApkException(ApkProblem.Damaged, "it has no AndroidManifest.xml");
                    return new Part(zip, ApkManifest.Read(zip.Read(entry, MaxManifest)));
                }
                catch
                {
                    zip.Dispose();
                    throw;
                }
            }

            /// <summary>The resource table, or null when the APK has none that can be read.</summary>
            public AndroidResourceTable? Resources()
            {
                if (_resourcesRead)
                    return _resources;
                _resourcesRead = true;
                if (TryRead("resources.arsc", MaxResources) is { } data)
                    _resources = AndroidResourceTable.Parse(data);
                return _resources;
            }

            /// <summary>The bytes of an entry; null when it is missing, too large or damaged.</summary>
            public byte[]? TryRead(string name, long limit)
            {
                try
                {
                    return Zip.Find(name) is { } entry && !entry.IsFolder ? Zip.Read(entry, limit) : null;
                }
                catch (Exception e) when (e is ApkException or IOException)
                {
                    return null;
                }
            }

            public void Dispose() => Zip.Dispose();
        }
    }
}
