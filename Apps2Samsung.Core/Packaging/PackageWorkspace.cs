using System.Diagnostics;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace Apps2Samsung.Helpers.Core
{
    /// <summary>
    /// Extract-edit-repack helper for a <c>.wgt</c> package (a zip). Extracts to a temp dir next
    /// to the package, lets callers edit files under <see cref="Root"/>, then repacks in place.
    /// Portable (System.IO.Compression only) — shared by the desktop and mobile heads.
    /// <para>
    /// One install opens <b>one</b> workspace and every matching
    /// <see cref="Apps2Samsung.Interfaces.IPackagePatcher"/> edits it in turn, so a package is
    /// unpacked and rezipped once however many patchers apply to it.
    /// </para>
    /// </summary>
    public sealed class PackageWorkspace : IDisposable
    {
        public string Root { get; }

        /// <summary>
        /// The package this workspace was extracted from. Patchers decide what applies from the file
        /// name (a TVApp build, a Jellyfin build, the user's per-app icon and title choices), so they
        /// need it even though they never open it themselves.
        /// </summary>
        public string PackagePath => _originalPackage;

        /// <summary>
        /// IP of the TV this package is being installed to, when the installer knows it. For patches
        /// that bake the TV's own address into the package (the TizenTube Cobalt proxy host).
        /// </summary>
        public string? TargetDeviceIp { get; }

        /// <summary>
        /// Tizen version of the TV this package is being installed to, when the installer knows it.
        /// For patches that only work from a given Tizen version (plugin scripts need Tizen 4.0).
        /// </summary>
        public Version? TargetTizenVersion { get; }

        private readonly string _originalPackage;
        private readonly string _tempPackage;
        private readonly string _asExtracted;

        private PackageWorkspace(string root, string original, string temp, string? targetDeviceIp, Version? targetTizenVersion)
        {
            Root = root;
            TargetDeviceIp = targetDeviceIp;
            TargetTizenVersion = targetTizenVersion;
            _originalPackage = original;
            _tempPackage = temp;
            _asExtracted = Fingerprint(root);
        }

        public static PackageWorkspace Extract(string packagePath, string? targetDeviceIp = null, Version? targetTizenVersion = null)
        {
            var baseDir = Path.GetDirectoryName(packagePath)!;
            var tempDir = Path.Combine(baseDir, $"JellyTemp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            ZipFile.ExtractToDirectory(packagePath, tempDir);
            return new PackageWorkspace(tempDir, packagePath, packagePath + ".tmp", targetDeviceIp, targetTizenVersion);
        }

        /// <summary>
        /// True once something under <see cref="Root"/> has been added, removed or written.
        /// <para>
        /// Compares what is in the files, not when they were written. This used to look at the newest
        /// write time under <see cref="Root"/>, on the idea that anything written during patching is
        /// newer than the package. It is not: a zip entry's timestamp carries no time zone and is read
        /// as local time, so a package built on a UTC runner unpacks hours in the future anywhere west
        /// of UTC, the patched file is then the oldest one in the tree, and the package went to the TV
        /// as downloaded with the user's settings left out (#1208).
        /// </para>
        /// <para>
        /// The point of the check is to tell an edited package from one where every patcher looked and
        /// decided it had nothing to do (a Jellyfin install with no server configured, a TVApp build
        /// with no channels), which should be handed to the TV exactly as downloaded rather than as a
        /// recompressed copy of itself.
        /// </para>
        /// </summary>
        public bool HasChanges => Fingerprint(Root) != _asExtracted;

        /// <summary>Repacks only if a patcher actually changed something. Returns whether it did.</summary>
        public bool RepackIfChanged()
        {
            if (!HasChanges)
            {
                Trace.WriteLine($"[Package] {Path.GetFileName(_originalPackage)} unchanged by the patchers; leaving it as downloaded.");
                return false;
            }

            Repack();
            return true;
        }

        public void Repack()
        {
            if (File.Exists(_tempPackage))
                File.Delete(_tempPackage);

            // SmallestSize, not the default Optimal: the packages we repack were built with a stronger
            // deflate than .NET's default, so repacking at Optimal handed the TV a bigger file than the
            // one that was downloaded (measured on a 10.8 MB Jellyfin build: +110 KB at Optimal against
            // +3.8 KB here, for ~0.8 s more on the one repack an install does). TV app storage is the
            // scarce resource, not the second.
            ZipFile.CreateFromDirectory(Root, _tempPackage, CompressionLevel.SmallestSize, includeBaseDirectory: false);

            // Overwrite in one move rather than delete-then-move: a crash (or a kill) between the two
            // used to leave no package at all, and the next run then re-downloaded silently.
            File.Move(_tempPackage, _originalPackage, overwrite: true);

            // The size of a repacked package is the cheapest signal that a patch did something odd —
            // it is the number that grows run over run when injections stack up (#702) — and a bug
            // report is the only place anyone ever sees it.
            var repacked = new FileInfo(_originalPackage);
            Trace.WriteLine(
                $"[Package] Repacked {Path.GetFileName(_originalPackage)}: " +
                $"{Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Count()} files, {repacked.Length:N0} bytes.");
        }

        /// <summary>
        /// One hash over every file's relative path and content, in a fixed order. Reads the whole
        /// tree, which for the packages we patch (a few MB, the largest around 100 MB) is a fraction of
        /// the repack it decides on.
        /// </summary>
        private static string Fingerprint(string root)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                var length = new FileInfo(file).Length;
                hash.AppendData(System.Text.Encoding.UTF8.GetBytes(
                    $"{Path.GetRelativePath(root, file)}\0{length}\0"));

                using var stream = File.OpenRead(file);
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    hash.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
            try { if (File.Exists(_tempPackage)) File.Delete(_tempPackage); } catch { }
        }
    }
}
