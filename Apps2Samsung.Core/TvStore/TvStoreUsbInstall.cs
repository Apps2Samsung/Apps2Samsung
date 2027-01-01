using Apps2Samsung.Localization;

namespace Apps2Samsung.TvStore
{
    /// <summary>What a head tells its user after an install to the TV's USB drive (#1275): already in the user's language.</summary>
    /// <param name="Installed">True when the app is on the TV (on the drive, or on the TV's own storage when the drive did not take it).</param>
    public sealed record TvStoreUsbResult(bool Installed, bool Waiting, string Title, string Body)
    {
        public bool Failed => !Installed && !Waiting;
    }

    /// <summary>
    /// An install onto a USB drive plugged into the TV (#1275), start to end, for every head. Only
    /// TV-Store can do it (it asks the TV's own installer on the TV itself), so the package goes to
    /// TV-Store marked "USB drive, install now"; TV-Store installs it by itself and this waits for how
    /// it went. When TV-Store will not (the experiment is off at the TV, no drive, an older TV-Store)
    /// the file waits there for OK and the result says why.
    /// </summary>
    public static class TvStoreUsbInstall
    {
        /// <summary>How long TV-Store gets to sign and install before the head stops waiting.</summary>
        public static readonly TimeSpan InstallWait = TimeSpan.FromMinutes(8);

        /// <param name="text">en.json key to the user's language.</param>
        /// <param name="progress">Gets en.json keys, as the other TV-Store calls give them.</param>
        /// <exception cref="TvStoreUploadException">TV-Store refused the file or could not be reached.</exception>
        public static async Task<TvStoreUsbResult> RunAsync(string tvIp, string packagePath, string appName, Func<string, string> text, Action<string>? progress = null, CancellationToken ct = default, int port = TvStoreUpload.Port)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (!await TvStoreHandoff.EnsureRunningAsync(tvIp, progress, ct, port).ConfigureAwait(false))
                return new TvStoreUsbResult(false, false, text("usbInstallFailedTitle"), text("usbNeedsTvStore"));
            var sent = await TvStoreHandoff.SendAsync(tvIp, packagePath, progress, ct, port, usb: true, install: true).ConfigureAwait(false);
            TvStoreUploadOutcome? end = null;
            if (sent.Upload.InstallStarts == true)
            {
                progress?.Invoke(ProgressText.Key("usbInstallingStatus", appName));
                end = await TvStoreUpload.WaitForInstallAsync(tvIp, sent.Upload.Id, InstallWait, ct, port).ConfigureAwait(false);
            }
            return Describe(sent, end, appName, text);
        }

        /// <summary>The words for what happened; apart from <see cref="RunAsync"/> so they can be tested without a TV.</summary>
        public static TvStoreUsbResult Describe(TvStoreHandoffResult sent, TvStoreUploadOutcome? end, string appName, Func<string, string> text)
        {
            ArgumentNullException.ThrowIfNull(sent);
            ArgumentNullException.ThrowIfNull(text);
            var up = sent.Upload;
            if (up.InstallStarts != true)
            {
                // TV-Store will not install it by itself: the file waits for OK on the TV, as any file sent there.
                var why = text(up.InstallStarts is null ? "usbWhyTooOld" : up.InstallWhyNot switch
                {
                    "usb-off" => "usbWhyOff",
                    "no-drive" => "usbWhyNoDrive",
                    "not-a-wgt" => "usbWhyNotWgt",
                    _ => "usbWhyNotAllowed",
                });
                var waits = string.Format(text(sent.TvStoreOpened ? "tvStoreSentBody" : "tvStoreSentBodyClosed"), up.Name);
                return new TvStoreUsbResult(false, true, text("tvStoreSentTitle"), why + "\n\n" + waits);
            }
            if (end is null || !end.Ended)
                return new TvStoreUsbResult(false, false, text("usbInstallFailedTitle"), string.Format(text("usbInstallTimeout"), appName));
            if (end.State == "failed")
                return new TvStoreUsbResult(false, false, text("usbInstallFailedTitle"), string.Format(text("usbInstallFailed"), appName, end.Error ?? "?"));
            if (!end.OnUsb)
                return new TvStoreUsbResult(true, false, text("usbInstalledInternalTitle"), string.Format(text(up.TpkOnOlderTvStore ? "usbInstalledInternalTpkOld" : "usbInstalledInternal"), appName));
            return new TvStoreUsbResult(true, false, text("usbInstalledTitle"), string.Format(text(end.Confirmed == true ? "usbInstalledBody" : "usbInstalledUnchecked"), appName));
        }
    }
}
