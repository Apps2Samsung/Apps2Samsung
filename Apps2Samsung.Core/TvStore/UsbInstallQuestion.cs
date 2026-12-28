using System;

namespace Apps2Samsung.TvStore
{
    /// <summary>What a head asks before an install while "Install apps on the TV's USB drive" is on (#1275).</summary>
    public enum UsbInstallQuestionKind
    {
        /// <summary>The switch is off (or there is no file): the install goes on as always, nothing is asked.</summary>
        None,
        /// <summary>A .wgt: ask where it goes, the USB drive or the TV's own storage (or cancel).</summary>
        AskWhere,
        /// <summary>Another kind of package (a .tpk): it cannot go on a drive, so say it installs on the TV's own storage.</summary>
        TvStorageOnly,
    }

    /// <summary>
    /// The one rule the heads share for the USB drive switch: with it on, no install picks a place
    /// by itself. A .wgt is asked about on every install, and a package that cannot go on a drive
    /// says so before it installs, so "not enough free space" on the TV is never taken for the drive.
    /// </summary>
    public static class UsbInstallQuestion
    {
        /// <summary>Only a .wgt can go on a USB drive: TV-Store knows no way to put a .tpk there.</summary>
        public static bool CanGoOnUsb(string? fileName) =>
            !string.IsNullOrWhiteSpace(fileName) && fileName.Trim().EndsWith(".wgt", StringComparison.OrdinalIgnoreCase);

        /// <param name="switchOn">The head's "Install apps on the TV's USB drive" setting.</param>
        /// <param name="fileName">The package's file name or path; only its extension is read.</param>
        public static UsbInstallQuestionKind For(bool switchOn, string? fileName)
        {
            if (!switchOn || string.IsNullOrWhiteSpace(fileName)) return UsbInstallQuestionKind.None;
            return CanGoOnUsb(fileName) ? UsbInstallQuestionKind.AskWhere : UsbInstallQuestionKind.TvStorageOnly;
        }
    }
}
