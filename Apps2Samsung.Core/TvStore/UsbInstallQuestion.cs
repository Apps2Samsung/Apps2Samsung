using System;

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
            return name.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase);
        }

        /// <param name="switchOn">The head's "Install apps on the TV's USB drive" setting.</param>
        /// <param name="fileName">The package's file name or path; only its extension is read.</param>
        public static UsbInstallQuestionKind For(bool switchOn, string? fileName)
        {
            if (!switchOn || string.IsNullOrWhiteSpace(fileName)) return UsbInstallQuestionKind.None;
            return CanGoOnUsb(fileName) ? UsbInstallQuestionKind.AskWhere : UsbInstallQuestionKind.TvStorageOnly;
        }
    }
}
