using Apps2Samsung.Helpers.Core;
using Apps2Samsung.TvStore;
using Apps2Samsung.Packaging;
using Apps2Samsung.Localization;
﻿using Avalonia.Controls.ApplicationLifetimes;
using Apps2Samsung.Extensions;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using Apps2Samsung.Services;
using Apps2Samsung.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Helpers.Core
{
    public class PackageHelper(
        ITizenInstallerService tizenInstaller,
        IDialogService dialogService,
        INetworkService networkService,
        Apps2Samsung.Interfaces.ISdbEngine? sdbEngine = null)
    {
        private readonly Apps2Samsung.Interfaces.ISdbEngine? _sdbEngine = sdbEngine;
        private readonly ITizenInstallerService _tizenInstaller = tizenInstaller;
        private readonly IDialogService _dialogService = dialogService;
        private readonly INetworkService _networkService = networkService;

        /// <param name="reportFailure">Update all (#1067): a failure goes here instead of an error dialog, so the run goes on.</param>
        public async Task<string?> DownloadReleaseAsync(GitHubRelease release, Asset? selectedAsset, ProgressCallback? progress = null, Action<string>? reportFailure = null)
        {
            Task Fail(string message)
            {
                if (reportFailure is null)
                    return _dialogService.ShowErrorAsync(message);
                reportFailure(message);
                return Task.CompletedTask;
            }

            if (release?.PrimaryDownloadUrl == null) return null;
            if (selectedAsset?.DownloadUrl == null) return null;

            // A signed repository that could not be checked now: listed, never installed from (#1018).
            if (Apps2Samsung.Catalog.Repositories.SignedRepositories.InstallBlocked(release, key => key.Localized()) is { } blocked)
            {
                await Fail(blocked);
                return null;
            }

            try
            {
                string downloadPath = await _tizenInstaller.DownloadPackageAsync(selectedAsset.DownloadUrl);
                // A repository's file installs only when its bytes are the ones it signed for (#1018).
                if (Apps2Samsung.Catalog.Repositories.SignedRepositories.DigestProblem(release, selectedAsset, downloadPath, key => key.Localized()) is { } digest)
                {
                    try { File.Delete(downloadPath); } catch (IOException) { /* best-effort */ }
                    progress?.Invoke("DownloadFailed".Localized());
                    await Fail(digest);
                    return null;
                }
                progress?.Invoke("DownloadCompleted".Localized());
                return downloadPath;
            }
            catch (Exception ex)
            {
                progress?.Invoke("DownloadFailed".Localized());
                // A connection problem gets a plain explanation; the exception goes to the log only.
                // Anything else keeps the full exception in the dialog, which reports rely on.
                if (Apps2Samsung.Services.NetworkFailure.LocalizationKey(ex) is { } key)
                {
                    Trace.WriteLine($"[Download] {selectedAsset.DownloadUrl}: {ex}");
                    await Fail($"{"DownloadFailed".Localized()} {key.Localized()}");
                }
                else
                    await Fail(reportFailure is null ? $"{"DownloadFailed".Localized()} {ex}" : $"{"DownloadFailed".Localized()} {ex.Message}");
                return null;
            }
        }
        /// <param name="recordedInstallUtc">When this app last installed this catalog file on this TV
        /// (InstalledAppUpdates.RecordedInstallOf): an update then lands on the copy the TV has, also
        /// when that copy sits under another file's package id.</param>
        /// <param name="catalogKey">The catalog entry the package is from (PackageIdCollisions.CatalogKey), which a
        /// colliding package's new id is derived from (#1028); null for a picked file.</param>
        /// <param name="reportFailure">Update all (#1067): no Installation complete window, and a failure goes here
        /// instead of an error dialog, so the run goes on to the next app. Questions (Developer Mode, removing a copy) still ask.</param>
        public async Task<bool> InstallPackageAsync(string? packagePath, NetworkDevice selectedDevice, CancellationToken cancellationToken, ProgressCallback? progress = null, Action? onSamsungLoginStarted = null, IProgress<int>? installProgress = null, string? catalogKey = null, Action<string>? reportFailure = null, DateTimeOffset? recordedInstallUtc = null)
        {
            if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath))
            {
                progress?.Invoke("NoPackageToInstall".Localized());
                await _dialogService.ShowErrorAsync("NoPackageToInstall".Localized());
                return false;
            }

            if (string.IsNullOrWhiteSpace(selectedDevice?.IpAddress))
            {
                progress?.Invoke("NoDeviceSelected".Localized());
                await _dialogService.ShowErrorAsync("NoDeviceSelected".Localized());
                return false;
            }

            ClearInstallFailure();

            // The USB drive (#1275): with the switch on, no install picks a place by itself (Core
            // UsbInstallQuestion). A .wgt is asked about every time; a package that cannot go on a
            // drive says so before it installs. Only TV-Store on the TV can install on a drive, and
            // it needs nothing of the developer connection, so this goes before those checks.
            var usbAppName = Path.GetFileNameWithoutExtension(packagePath);
            var usbTvTizen = await UsbInstallQuestion.TvTizenAsync(AppSettings.Default.InstallToUsb, packagePath, _sdbEngine, selectedDevice!.IpAddress);
            switch (UsbInstallQuestion.For(AppSettings.Default.InstallToUsb, packagePath, usbTvTizen))
            {
                case UsbInstallQuestionKind.AskWhere:
                    var onUsb = await _dialogService.ShowChoiceAsync(
                        string.Format("usbAskWhereTitle".Localized(), usbAppName),
                        "usbAskWhereBody".Localized(),
                        "usbAskWhereUsb".Localized(),
                        "usbAskWhereTv".Localized(),
                        "lblCancel".Localized());
                    if (onUsb is null)
                    {
                        progress?.Invoke("statusInstallCancelled".Localized());
                        return false;
                    }
                    if (onUsb == true)
                        return await InstallToUsbAsync(packagePath, selectedDevice!.IpAddress!, progress, cancellationToken);
                    break;
                case UsbInstallQuestionKind.TvStorageOnly:
                    if (!await _dialogService.ShowConfirmationAsync(
                            string.Format("usbTvOnlyTitle".Localized(), usbAppName),
                            string.Format("usbTvOnlyBody".Localized(), usbAppName),
                            "keyContinue".Localized(),
                            "lblCancel".Localized()))
                    {
                        progress?.Invoke("statusInstallCancelled".Localized());
                        return false;
                    }
                    break;
                case UsbInstallQuestionKind.TpkNeedsNewerTv:
                    if (!await _dialogService.ShowConfirmationAsync(
                            string.Format("usbTvOnlyTitle".Localized(), usbAppName),
                            string.Format("usbTpkOldBody".Localized(), usbAppName, usbTvTizen),
                            "keyContinue".Localized(),
                            "lblCancel".Localized()))
                    {
                        progress?.Invoke("statusInstallCancelled".Localized());
                        return false;
                    }
                    break;
            }

            // The device list is a scan snapshot; re-read the TV's Developer-Mode fields now so a
            // Developer-Mode IP corrected on the TV since the scan isn't still flagged as a mismatch.
            await TizenDeveloperInfo.RefreshAsync(_networkService, selectedDevice, cancellationToken);

            // Shared pre-install guards: Developer Mode off, a Developer-Mode IP pointing at another
            // machine (or typed back to front), a TV on another subnet, and a TV whose install service
            // isn't up yet. Same checks and wording as the mobile head, see Core InstallGuards.
            var localIps = LocalIps();
            var guardResult = InstallGuards.Evaluate(
                selectedDevice,
                new InstallGuardOptions
                {
                    LocalIps = localIps,
                    ConfiguredLocalIp = PreferredLocalIp(selectedDevice.IpAddress),
                    ReversedIpReading = AppSettings.Default.RTLReading,
                    SkipDevModeChecks = AppSettings.Default.SkipDevModeChecks,
                },
                _networkService);
            if (AppSettings.Default.SkipDevModeChecks)
                Trace.WriteLine("[install] Developer Mode checks skipped (setting)");

            // The checks are about the developer connection; TV-Store's upload page needs none of it
            // (#979). A TV the checks would stop that runs TV-Store gets the offer to take the package
            // that way instead: TV-Store asks on the screen and signs it itself. Only when TV-Store is
            // already up: nothing is started on the TV uninvited (the toolbox's button does that).
            var offerTvIp = guardResult.CorrectedTvIp ?? selectedDevice.IpAddress;
            if (guardResult.Guards.Count > 0 && await TvStoreUpload.IsAvailableAsync(offerTvIp, cancellationToken))
            {
                var detail = string.Join("\n", guardResult.Guards.Select(g => g.TitleKey.Localized()));
                if (await _dialogService.ShowConfirmationAsync(
                        "tvStoreOfferTitle".Localized(),
                        $"{"tvStoreOfferBody".Localized()}\n\n{detail}",
                        "keySendToTvStore".Localized(),
                        "keyUseDeveloperConnection".Localized()))
                {
                    return await SendToTvStoreAsync(packagePath, offerTvIp, progress, cancellationToken);
                }
            }

            // The Developer-Mode guards share one answer: the guide, which re-checks the TV while it
            // is open and turns into Continue once it is fixed. The rest stay a Continue/Stop question.
            var developerModeGuards = guardResult.Guards.Where(g => g.Kind is InstallGuardKind.RestartRequired
                or InstallGuardKind.DeveloperModeOff or InstallGuardKind.DeveloperIpReversed or InstallGuardKind.DeveloperIpMismatch).ToList();
            if (developerModeGuards.Count > 0 &&
                !await ShowDevModeGuideAsync(selectedDevice, localIps, fromInstall: true, cancellationToken))
                return false;

            foreach (var guard in guardResult.Guards.Except(developerModeGuards))
            {
                // Detail is measured facts (the IPs involved), not translatable prose.
                var message = string.IsNullOrEmpty(guard.Detail)
                    ? guard.MessageKey.Localized()
                    : $"{guard.MessageKey.Localized()}\n\n{guard.Detail}";

                bool continueExecution = await _dialogService.ShowConfirmationAsync(
                    guard.TitleKey.Localized(),
                    message,
                    "keyContinue".Localized(),
                    "keyStop".Localized());

                if (!continueExecution)
                    return false;
            }

            // The TV's Developer-Mode IP read back to front matches ours and the user reads IPs
            // right-to-left, so that reversed address is the one to install to.
            if (guardResult.CorrectedTvIp is not null)
                selectedDevice.IpAddress = guardResult.CorrectedTvIp;

            // Updating TV-Store through TV-Store's own relay (#1005): say once, before the install,
            // that the TV will drop this connection while it restarts TV-Store and that the update
            // still goes through, so the drop is not read as a failed install.
            if (await TvStoreSelfUpdate.AppliesAsync(selectedDevice.IpAddress, packagePath, AppSettings.Default.PackageIdRenamesJson, cancellationToken))
            {
                progress?.Invoke(TvStoreSelfUpdate.NoticeKey.Localized());
                await _dialogService.ShowMessageAsync(TvStoreSelfUpdate.NoticeTitleKey.Localized(), TvStoreSelfUpdate.NoticeKey.Localized());
            }

            try
            {
                var result = await _tizenInstaller.InstallPackageAsync(
                    packagePath,
                    selectedDevice.IpAddress,
                    cancellationToken,
                    progress,
                    onSamsungLoginStarted,
                    installProgress: installProgress,
                    catalogKey: catalogKey,
                    recordedInstallUtc: recordedInstallUtc);

                if (result.Success && reportFailure is not null)
                    return true;
                if (result.Success)
                {
                    var win = App.Services.GetRequiredService<InstallationCompleteWindow>();

                    var prettyName = GetPrettyPackageName(packagePath);

                    if (win.DataContext is InstallationCompleteViewModel vm)
                    {
                        vm.InstalledPackageName = prettyName;
                        vm.Note = result.Note;
                    }

                    if (Avalonia.Application.Current?.ApplicationLifetime is
                        IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        await win.ShowDialog(desktop.MainWindow);
                    }

                    return true;
                }
                else if (result.AlreadyShown)
                {
                    // A sheet or dialog already said what happened (or the user cancelled).
                    progress?.Invoke(result.ErrorMessage);
                    reportFailure?.Invoke(result.ErrorMessage);
                    return false;
                }
                else
                {
                    progress?.Invoke("InstallationFailed".Localized());
                    await NoteInstallFailureAsync(selectedDevice, result.ErrorMessage ?? "InstallationFailed".Localized());
                    if (reportFailure is not null)
                        reportFailure(result.ErrorMessage ?? "InstallationFailed".Localized());
                    else
                        await _dialogService.ShowErrorAsync($"{"InstallationFailed".Localized()}: {result.ErrorMessage}");
                    return false;
                }
            }
            catch (Exception ex)
            {
                progress?.Invoke("InstallationFailed".Localized());
                await NoteInstallFailureAsync(selectedDevice, ex.Message);
                if (reportFailure is not null)
                    reportFailure(ex.Message);
                else
                    await _dialogService.ShowErrorAsync($"{"InstallationFailed".Localized()}: {ex}");
                return false;
            }
        }

        /// <summary>
        /// The way in without the developer connection (#979): the package, customized as an install
        /// would (the values asked before install included) but not signed, goes to TV-Store's upload
        /// page on the TV. TV-Store comes to the front and asks there; the install happens when
        /// Install is pressed on the TV, so true here means the file waits on the TV.
        /// </summary>
        /// <summary>
        /// Install on a USB drive plugged into the TV (#1275): the package, customized as an install
        /// would, goes to TV-Store marked for the drive, and TV-Store installs it by itself. True
        /// when the app is on the TV; a file that waits on the TV for OK is not an install yet.
        /// </summary>
        private async Task<bool> InstallToUsbAsync(string packagePath, string tvIp, ProgressCallback? progress, CancellationToken cancellationToken)
        {
            Action<string> report = line => progress?.Invoke(ProgressText.Localize(line, k => k.Localized()));
            try
            {
                using var staged = StagedPackage.Create(packagePath);
                await _tizenInstaller.CustomizeAsync(tvIp, staged.FilePath);
                var result = await TvStoreUsbInstall.RunAsync(tvIp, staged.FilePath, Path.GetFileNameWithoutExtension(packagePath), k => k.Localized(), report, cancellationToken);
                progress?.Invoke(result.Title);
                if (result.Failed)
                    await _dialogService.ShowErrorAsync(result.Body);
                else
                    await _dialogService.ShowMessageAsync(result.Title, result.Body);
                return result.Installed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[TvStore] USB install failed: {ex}");
                progress?.Invoke("InstallationFailed".Localized());
                await _dialogService.ShowErrorAsync(string.Format("lblToolboxTvStoreFailed".Localized(), ex.Message));
                return false;
            }
        }

        private async Task<bool> SendToTvStoreAsync(string packagePath, string tvIp, ProgressCallback? progress, CancellationToken cancellationToken)
        {
            Action<string> report = line =>
            {
                var text = ProgressText.Localize(line, k => k.Localized());
                progress?.Invoke(text);
            };
            try
            {
                // A copy: the customization edits the file in place, never the download or the user's file.
                using var staged = StagedPackage.Create(packagePath);
                await _tizenInstaller.CustomizeAsync(tvIp, staged.FilePath);
                var sent = await TvStoreHandoff.SendAsync(tvIp, staged.FilePath, report, cancellationToken);
                var body = string.Format((sent.TvStoreOpened ? "tvStoreSentBody" : "tvStoreSentBodyClosed").Localized(), sent.Upload.Name);
                progress?.Invoke(body);
                await _dialogService.ShowMessageAsync("tvStoreSentTitle".Localized(), body);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[TvStore] hand-off failed: {ex}");
                progress?.Invoke("InstallationFailed".Localized());
                await _dialogService.ShowErrorAsync($"{"InstallationFailed".Localized()}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// What the last install on the selected TV failed with; null after a success, a cancel, or
        /// once the TV or the list changed. The TV card turns amber on it even when the TV reads as
        /// ready, so a refused connection does not leave a green card behind a closed dialog.
        /// </summary>
        public string? LastInstallFailure { get; private set; }

        /// <summary>Raised on any thread when <see cref="LastInstallFailure"/> changes.</summary>
        public event Action? InstallFailureChanged;

        public void ClearInstallFailure()
        {
            if (LastInstallFailure is null)
                return;
            LastInstallFailure = null;
            InstallFailureChanged?.Invoke();
        }

        // Re-read the TV first: a Host PC IP changed since the scan, or a relay just switched off,
        // is then what the card says, instead of the stale scan verdict.
        private async Task NoteInstallFailureAsync(NetworkDevice device, string message)
        {
            try { await TizenDeveloperInfo.RefreshAsync(_networkService, device); }
            catch (Exception ex) { Trace.WriteLine($"[install] Could not re-read the TV after the failure: {ex.Message}"); }
            LastInstallFailure = message;
            InstallFailureChanged?.Invoke();
        }

        /// <summary>Re-reads the TV's Developer-Mode fields, debug port and relay port (the card's Check again).</summary>
        public Task RefreshDeviceAsync(NetworkDevice device, CancellationToken cancellationToken = default)
            => TizenDeveloperInfo.RefreshAsync(_networkService, device, cancellationToken);
        /// <summary>
        /// The Developer Mode guide for <paramref name="device"/>. From Install it returns whether to
        /// go on; from the TV card it is just a guide.
        /// </summary>
        public Task<bool> ShowDevModeGuideAsync(NetworkDevice device, IReadOnlyCollection<string>? localIps = null, bool fromInstall = false, CancellationToken cancellationToken = default)
        {
            var name = string.IsNullOrWhiteSpace(device.DeviceName) ? device.IpAddress : device.DeviceName!;
            localIps ??= LocalIps();
            var localIp = PreferredLocalIp(device.IpAddress);
            return _dialogService.ShowDevModeGuideAsync(
                device,
                name,
                () => TizenDeveloperInfo.RefreshAsync(_networkService, device, cancellationToken),
                localIps,
                localIp,
                fromInstall);
        }

        // GetRelevantLocalIPs folds the hand-typed TV address (UserCustomIP) into the list for the
        // scan's benefit; it is not one of this machine's IPs, so keep it out of the "this device"
        // side of the comparison.
        public List<string> LocalIps() => _networkService.GetRelevantLocalIPs()
            .Select(ip => ip.ToString())
            .Where(ip => ip != AppSettings.Default.UserCustomIP)
            .ToList();

        /// <summary>
        /// Use the address of the card picked in Settings if still present, then the TV's subnet
        /// address, the OS route, or the first local candidate. With Settings on "Automatic", or
        /// while the picked card is gone, there is no picked address.
        /// </summary>
        public string? PreferredLocalIp(string? tvIp)
        {
            List<string> candidates;
            try
            {
                candidates = LocalIps().Concat(_networkService.GetRelevantLocalIPs(virtualScan: true)
                    .Select(ip => ip.ToString())
                    .Where(ip => ip != AppSettings.Default.UserCustomIP))
                    .Distinct()
                    .ToList();
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or SocketException)
            {
                candidates = new List<string>();
            }
            return LocalAddress.ForTv(tvIp, AppSettings.Default.PickedLocalIp, candidates, _networkService.GetLocalIpOnSubnetOf);
        }

        public async Task<bool> InstallCustomPackagesAsync(string[] packagePaths, NetworkDevice? device, CancellationToken cancellationToken, Action<string> onProgress, Action? onSamsungLoginStarted = null, IProgress<int>? installProgress = null)
        {
            if (device == null) return false;

            onProgress("UsingCustomWGT".Localized());

            var allSuccessful = true;

            foreach (var packagePath in packagePaths)
            {
                var filePath = packagePath.Trim();
                if (!File.Exists(filePath))
                {
                    await _dialogService.ShowErrorAsync(string.Format("statusPackageNotFound".Localized(), filePath));
                    allSuccessful = false;
                    break;
                }

                // The status line and the Samsung sign-in hint go along (#1100): without them the last text
                // on screen stayed the percentage, "Installing package on device... 100%", after the TV was done.
                var success = await InstallPackageAsync(filePath, device, cancellationToken, message => onProgress(message), onSamsungLoginStarted, installProgress: installProgress);
                if (!success)
                {
                    allSuccessful = false;
                    break;
                }
            }

            return allSuccessful;
        }
        // Deletes a package this app downloaded. Only that: the custom-package path hands the user's
        // own .wgt to the same cleanup, and eating a file someone picked from their own disk is not
        // what "Preserve WGT file" is offering to keep. Anything outside the download cache is left
        // exactly where it was found.
        public void CleanupDownloadedPackage(string? downloadedPackagePath)
        {
            try
            {
                if (downloadedPackagePath == null || !File.Exists(downloadedPackagePath))
                    return;

                if (!IsInDownloadCache(downloadedPackagePath))
                {
                    Trace.WriteLine($"[Cleanup] Keeping {downloadedPackagePath}: not a package this app downloaded.");
                    return;
                }

                File.Delete(downloadedPackagePath);
            }
            catch { /* Ignore cleanup errors */ }
        }

        private static bool IsInDownloadCache(string path)
        {
            try
            {
                var cache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppSettings.DownloadPath));
                var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(path) ?? ""));

                // Case-insensitive on Windows and macOS, case-sensitive on Linux, same as the file system.
                var comparison = OperatingSystem.IsLinux()
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;

                return string.Equals(cache, folder, comparison);
            }
            catch
            {
                return false;
            }
        }
        private static string GetPrettyPackageName(string packagePath)
        {
            var name = Path.GetFileNameWithoutExtension(packagePath);

            if (string.IsNullOrEmpty(name))
                return string.Empty;

            return char.ToUpper(name[0]) + name.Substring(1);
        }

    }
}
