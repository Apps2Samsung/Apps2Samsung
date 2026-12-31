using System;
using System.Threading.Tasks;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Sdb;

namespace Apps2Samsung.TvStore
{
    /// <summary>What a head asks before an install while "Install apps on the TV's USB drive" is on (#1275).</summary>
    public enum UsbInstallQuestionKind
    {
        /// <summary>The switch is off (or there is no file): the install goes on as always, nothing is asked.</summary>
        None,
        /// <summary>A .wgt or a .tpk: ask where it goes, the USB drive or the TV's own storage (or cancel).</summary>
        AskWhere,
        /// <summary>A file that is no package TV-Store takes: it cannot go on a drive, so say it installs on the TV's own storage.</summary>
        TvStorageOnly,
        /// <summary>A .tpk for a TV older than Tizen 5.5: that TV cannot put a .tpk on a drive, so say it installs on the TV's own storage.</summary>
        TpkNeedsNewerTv,
    }

    /// <summary>
    /// The one rule the heads share for the USB drive switch: with it on, no install picks a place
    /// by itself. A package is asked about on every install, and a file that cannot go on a drive
    /// says so before it installs, so "not enough free space" on the TV is never taken for the drive.
    /// </summary>
    public static class UsbInstallQuestion
    {
        /// <summary>
        /// A .wgt or a .tpk: both are handed to TV-Store for the drive. TV-Store 0.3.67 and newer hand
        /// a .tpk to the TV's installer the way a .wgt goes (appType 0), which is what a TV takes;
        /// when the TV does not take it, TV-Store installs it on the TV's own storage and says so.
        /// </summary>
        public static bool CanGoOnUsb(string? fileName)
        {
            var name = fileName?.Trim() ?? "";
            return name.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) || IsTpk(name);
        }

        /// <summary>
        /// The first Tizen whose installer puts a .tpk on a drive. Read in two firmware images: the
        /// 2020 one (Tizen 5.5) has the pieces for it, the 2018 one (Tizen 4.0) has none, yet still
        /// accepts the request and leaves an app the TV's own list does not show. Tizen 5.0 (2019)
        /// was not read and is held to the older rule.
        /// </summary>
        public static readonly Version TpkOnUsbFrom = new(5, 5);

        /// <summary>
        /// <see cref="CanGoOnUsb(string?)"/> for one TV: a .tpk goes on a drive from Tizen 5.5 on.
        /// A TV whose version is not known is not held back here; TV-Store on the TV knows its own
        /// version and keeps the same rule.
        /// </summary>
        public static bool CanGoOnUsb(string? fileName, Version? tvTizen) =>
            CanGoOnUsb(fileName) && !TpkTooOld(fileName, tvTizen);

        private static bool IsTpk(string? fileName) =>
            (fileName?.Trim() ?? "").EndsWith(".tpk", StringComparison.OrdinalIgnoreCase);

        private static bool TpkTooOld(string? fileName, Version? tvTizen) =>
            tvTizen is not null && tvTizen < TpkOnUsbFrom && IsTpk(fileName);

        /// <param name="switchOn">The head's "Install apps on the TV's USB drive" setting.</param>
        /// <param name="fileName">The package's file name or path; only its extension is read.</param>
        /// <param name="tvTizen">The TV's Tizen version when it is known; null leaves the .tpk rule to TV-Store.</param>
        public static UsbInstallQuestionKind For(bool switchOn, string? fileName, Version? tvTizen = null)
        {
            if (!switchOn || string.IsNullOrWhiteSpace(fileName)) return UsbInstallQuestionKind.None;
            if (TpkTooOld(fileName, tvTizen)) return UsbInstallQuestionKind.TpkNeedsNewerTv;
            return CanGoOnUsb(fileName) ? UsbInstallQuestionKind.AskWhere : UsbInstallQuestionKind.TvStorageOnly;
        }

        /// <summary>
        /// The TV's Tizen version for the .tpk rule: what this process already knows, else one
        /// capability read over SDB held to a few seconds. Only a .tpk with the switch on asks the
        /// TV; null when the TV does not say in time, which leaves the rule to TV-Store.
        /// </summary>
        public static async Task<Version?> TvTizenAsync(bool switchOn, string? fileName, ISdbEngine? sdb, string? tvIp, TimeSpan? wait = null)
        {
            if (!switchOn || !IsTpk(fileName) || string.IsNullOrWhiteSpace(tvIp)) return null;
            if (TizenVersionCache.TryGet(tvIp) is { } known) return known;
            if (sdb is null) return null;
            var probe = TizenVersionCache.ProbeAsync(sdb, tvIp);
            await Task.WhenAny(probe, Task.Delay(wait ?? TimeSpan.FromSeconds(4))).ConfigureAwait(false);
            return TizenVersionCache.TryGet(tvIp);
        }
    }
}
