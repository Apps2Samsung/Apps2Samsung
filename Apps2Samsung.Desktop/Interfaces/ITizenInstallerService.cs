using Apps2Samsung.Diagnostics;
using Apps2Samsung.Extensions;
using Apps2Samsung.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Interfaces
{
    /// <summary>How <see cref="ITizenInstallerService.PrepareCertificateAsync"/> ended.</summary>
    public enum CertificatePreparation
    {
        /// <summary>A certificate was made (the sheet was shown).</summary>
        Created,
        /// <summary>A certificate already covered the TV; nothing was made and nothing shown.</summary>
        Reused,
        /// <summary>Cancelled or failed; the user has been told already.</summary>
        Failed,
    }

    public interface ITizenInstallerService
    {
        Task<string> GetTvNameAsync(string tvIpAddress);
        Task<string> DownloadPackageAsync(string downloadUrl);
        /// <param name="installProgress">Receives the percentage the TV reports while it installs the
        /// package (0–100), separate from the status lines in <paramref name="progress"/>. Reported on
        /// the engine's thread; a retry starts again from the TV's first report.</param>
        Task<InstallResult> InstallPackageAsync(string packageUrl, string tvIpAddress, CancellationToken cancellationToken, ProgressCallback? progress = null, Action? onSamsungLoginStarted = null, bool? wasAlreadyInstalled = null, IProgress<int>? installProgress = null, string? catalogKey = null, DateTimeOffset? recordedInstallUtc = null);

        /// <summary>Lists the apps installed on the TV (queries the TV and parses the reply). Empty
        /// when the TV listed nothing; throws when it sent no listing at all.</summary>
        Task<IReadOnlyList<Apps2Samsung.Models.InstalledApp>> GetInstalledAppsAsync(string tvIpAddress);

        /// <summary>Uninstalls an app from the TV by its Tizen id. Returns the raw SDB result.</summary>
        Task<Apps2Samsung.Models.ProcessResult> UninstallAppAsync(string tvIpAddress, string tizenId);
        /// <summary>
        /// Takes TV-Store's own backup off the TV (#1179); <paramref name="secrets"/> false leaves its
        /// certificates and the settings typed on the TV out. Never throws: the message says, in the
        /// user's language, what became of it.
        /// </summary>
        Task<(Apps2Samsung.TvStore.TvStoreBackupTaken Taken, string Message)> BackUpTvStoreAsync(string tvIpAddress, bool secrets, System.IProgress<string>? progress = null);
        /// <summary>
        /// Hands a TV-Store backup back to TV-Store on the TV (#1179) and waits for the answer given
        /// there. Never throws: the message says what happened.
        /// </summary>
        Task<(bool Restored, string Message)> RestoreTvStoreAsync(string tvIpAddress, System.Text.Json.JsonElement backup, System.IProgress<string>? progress = null);
        /// <summary>Removes an app and reads the TV's app list again for what became of it (#1175).</summary>
        Task<Apps2Samsung.Sdb.UninstallVerdict> UninstallAndCheckAsync(string tvIpAddress, string tizenId);

        /// <summary>Gathers the TV's details (DUID, Tizen version, developer mode/IP, …) for the
        /// "TV information" view, using the shared Core gatherer.</summary>
        Task<Apps2Samsung.Models.TizenDeviceInfo> GetDeviceInfoAsync(string tvIpAddress, bool debugPortOpen, string? localIp = null);

        /// <summary>
        /// Settings › Installing › Prepare the certificate now: the install's automatic certificate
        /// for the TV at <paramref name="tvIpAddress"/>, made now instead of at the first install.
        /// Reuses one that already covers the TV without a sign-in; opens the certificate sheet
        /// only when one has to be made. Whatever goes wrong is explained here (the sheet, the
        /// account page or a dialog), so the caller only reports <see cref="CertificatePreparation.Created"/>
        /// and <see cref="CertificatePreparation.Reused"/>.
        /// </summary>
        /// <param name="requirePartner">The certificate has to be Partner (the package to sign needs it, #979).</param>
        Task<CertificatePreparation> PrepareCertificateAsync(string tvIpAddress, CancellationToken cancellationToken = default, bool requirePartner = false);

        /// <summary>
        /// The per-app modifications an install makes before signing (the registered patchers, the
        /// values asked before install among them), on <paramref name="packagePath"/> in place, for a
        /// package that is signed and installed elsewhere: TV-Store's upload page (#979).
        /// </summary>
        Task CustomizeAsync(string tvIpAddress, string packagePath);

        Task LaunchAppAsync(string tvIpAddress, string tizenId);
        Task StopAppAsync(string tvIpAddress, string tizenId);
        /// <summary>
        /// Relaunches an app in debug mode and tunnels its inspector here. The default local port is
        /// the one Chrome's inspect page looks at.
        /// </summary>
        Task<(int LocalPort, Apps2Samsung.Sdb.TizenDebugSession ForwardSession)> DebugAppAsync(
            string tvIpAddress, string tizenId, int localPort = 9222);

        /// <summary>
        /// Stops a packaged service, relaunches it in debug mode and tunnels its inspector to a free
        /// local port, next to the app's session. The TV takes one developer connection at a time, so
        /// <paramref name="appSession"/> gives its tunnel up while this runs and has it back when this
        /// returns or throws (#1140): whatever is attached through it must reattach afterwards.
        /// </summary>
        Task<Apps2Samsung.Sdb.TizenDebugSession> DebugServiceAsync(
            string tvIpAddress, string serviceId, Apps2Samsung.Sdb.TizenDebugSession? appSession);

        /// <summary>
        /// GETs a path from a port on the TV's own loopback address, over an SDB tunnel — the
        /// diagnostics endpoint a packaged service exposes, which nothing outside the TV can reach.
        /// </summary>
        Task<ServiceEndpointResult> QueryServiceEndpointAsync(
            string tvIpAddress, int port, string path, CancellationToken cancellationToken = default);
    }
}
