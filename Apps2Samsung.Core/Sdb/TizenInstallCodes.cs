using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Apps2Samsung.Sdb
{
    /// <summary>The numbers in a TV's "install failed[118, -12]" line.</summary>
    /// <param name="Verb">"install", "download", "uninstall" or "launch", lower case.</param>
    /// <param name="Service">The app service's code, the first number.</param>
    /// <param name="Installer">The package installer's code, the second number; null when the TV gave one number.</param>
    /// <param name="Reason">The text after "reason:" on sets that print one, else null.</param>
    public sealed record TizenInstallCode(string Verb, int Service, int? Installer, string? Reason)
    {
        /// <summary>"[118, -12]" or "[132]".</summary>
        public string Bracket => Installer is { } i ? $"[{Service}, {i}]" : $"[{Service}]";
    }

    /// <summary>
    /// What the codes in a TV's install, uninstall and launch failures mean, read from a TV's firmware
    /// instead of collected one report at a time.
    /// </summary>
    /// <remarks>
    /// Source: firmware T-KTSU2UABC (a 2020 set). The first number is the app service's
    /// (org.tizen.webappservice, the pre-checks in <c>CInstallerContext</c>); 118 means the package
    /// installer refused and the second number is its code, the table behind
    /// <c>pkgmgr_installer_error_to_string</c> in libpkgmgr_installer.so. The codes seen on other sets
    /// agree with it: [118, -12] "Check certificate error", [118, -11] "Author certificate not match",
    /// [118, -4] "Operation not allowed", [118, -19] "Parsing error", [118, -22] "Security error". A
    /// 2018 set prints both numbers as six digits (118012) and no reason.
    /// </remarks>
    public static class TizenInstallCodes
    {
        /// <summary>The app service refused before the package installer was asked.</summary>
        public const int PackageUnreadable = 16;
        public const int PackageTypeNotSupported = 110;
        public const int UsbFolderInvalid = 112;
        public const int NotEnoughRoom = 116;
        public const int VersionNotChanged = 117;
        /// <summary>The package installer refused; the second number says why.</summary>
        public const int InstallerRefused = 118;
        public const int NoFileExtension = 119;
        /// <summary>Uninstall: the TV's own app, or one marked not removable.</summary>
        public const int NotRemovable = 131;
        /// <summary>Uninstall: the app service has no record of the app.</summary>
        public const int NotInstalled = 132;

        public const int PrivilegeError = -20;
        public const int SignatureError = -14;
        public const int SignatureInvalid = -13;
        public const int OutOfDiscSpace = -3;

        // libpkgmgr_installer.so, pkgmgr_installer_error_to_string: the installer's own names.
        private static readonly IReadOnlyDictionary<int, string> InstallerNames = new Dictionary<int, string>
        {
            [-26] = "Global symlink error",
            [-25] = "Grant permission error",
            [-24] = "Image error",
            [-23] = "Unzip error",
            [-22] = "Security error",
            [-21] = "Register application error",
            [-20] = "Privilege error",
            [-19] = "Parsing error",
            [-18] = "Recovery error",
            [-17] = "Delta patch error",
            [-16] = "Application directory error",
            [-15] = "Configuration error",
            [-14] = "Signature error",
            [-13] = "Signature invalid",
            [-12] = "Check certificate error",
            [-11] = "Author certificate not match",
            [-10] = "Author certificate not found",
            [-9] = "Icon error",
            [-8] = "Icon not found",
            [-7] = "Manifest error",
            [-6] = "Manifest not found",
            [-5] = "Package not found",
            [-4] = "Operation not allowed",
            [-3] = "Out of disc space",
            [-2] = "Invalid argument",
            [-1] = "General error",
        };

        // org.tizen.webappservice, the checks an install or uninstall passes before the installer runs.
        private static readonly IReadOnlyDictionary<int, string> ServiceNames = new Dictionary<int, string>
        {
            [PackageUnreadable] = "the TV's app service could not find or read the package file",
            [PackageTypeNotSupported] = "this TV's app service does not install this kind of package",
            [UsbFolderInvalid] = "the TV does not accept that USB folder",
            [NotEnoughRoom] = "not enough free space for the package",
            [VersionNotChanged] = "the TV already has this version",
            [InstallerRefused] = "the TV's package installer refused the package",
            [NoFileExtension] = "the package file has no extension",
            [NotRemovable] = "the TV does not allow this app to be removed",
            [NotInstalled] = "the TV's app service has no record of this app",
        };

        // app_id[x] install failed[118, -12], reason: ... / install failed[118012] / uninstall failed[132]
        private static readonly Regex Line = new(
            @"\b(install|download|uninstall|launch)\s+failed\s*\[\s*(-?\d+)\s*(?:,\s*(-?\d+)\s*)?\](?:\s*,\s*reason:\s*([^\r\n]*))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The first failure line in <paramref name="output"/>, null when it holds none.</summary>
        public static TizenInstallCode? Parse(string? output)
        {
            if (string.IsNullOrEmpty(output))
                return null;
            var m = Line.Match(output);
            if (!m.Success)
                return null;
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var first))
                return null;
            int? second = null;
            if (m.Groups[3].Success && int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
                second = s;
            else if (m.Groups[2].Value.Length == 6 && first > 0)
            {
                // A 2018 set: 118012 is [118, -12].
                second = -(first % 1000);
                first /= 1000;
            }
            var reason = m.Groups[4].Success ? m.Groups[4].Value.Trim() : null;
            return new TizenInstallCode(m.Groups[1].Value.ToLowerInvariant(), first, second, string.IsNullOrEmpty(reason) ? null : reason);
        }

        /// <summary>The package installer's name for its code ("Privilege error"), null for one it does not have.</summary>
        public static string? InstallerName(int code) => InstallerNames.TryGetValue(code, out var name) ? name : null;

        /// <summary>What the app service's code means, in words; null for one not read from the firmware.</summary>
        public static string? ServiceMeaning(int code) => ServiceNames.TryGetValue(code, out var name) ? name : null;

        /// <summary>
        /// The failure in words for a message that would otherwise show the bare line: "the TV's package
        /// installer said "Privilege error" [118, -20]". Null when the output has no failure line, the
        /// code is not known, or the TV already printed that name as its reason.
        /// </summary>
        public static string? Explain(string? output)
        {
            if (Parse(output) is not { } code)
                return null;
            if (code.Service == InstallerRefused && code.Installer is { } second)
            {
                if (InstallerName(second) is not { } name)
                    return null;
                if (code.Reason is { } reason && reason.Contains(name, StringComparison.OrdinalIgnoreCase))
                    return Hint(second);
                var said = $"the TV's package installer said \"{name}\" {code.Bracket}";
                return Hint(second) is { } hint ? $"{said}. {hint}" : said;
            }
            // A bare [118] says the installer refused and not why: nothing to add to the TV's line.
            if (code.Service == InstallerRefused)
                return null;
            return ServiceMeaning(code.Service) is { } meaning ? $"{meaning} {code.Bracket}" : null;
        }

        // What a person can do about an installer code that has no handling of its own elsewhere.
        private static string? Hint(int installer) => installer switch
        {
            PrivilegeError => "The package asks for a privilege this certificate may not use, which usually means it needs a Partner certificate.",
            SignatureError or SignatureInvalid => "The package's signature did not verify on the TV: sign it again, and make sure nothing changed the file after signing.",
            OutOfDiscSpace => "The TV ran out of room while unpacking: remove an app or two on the TV and try again.",
            -23 => "The TV could not unpack the file: download it again, it may be damaged.",
            -7 or -6 => "The TV could not use the package's manifest (config.xml or tizen-manifest.xml).",
            -9 or -8 => "The package names an icon the TV could not use.",
            _ => null,
        };
    }
}
