using Apps2Samsung.Models;
using System;
using System.Threading.Tasks;

namespace Apps2Samsung.Interfaces
{
    /// <summary>
    /// Abstraction over the Tizen SDB engine — the layer that actually talks to the TV over the
    /// developer protocol (connect/install/uninstall/resign/…). The desktop head implements this
    /// by shelling out to the downloaded <c>TizenSdb.exe</c>; a mobile head implements it by
    /// calling <c>TizenSdb.Core</c> in-process. Each method returns the raw <see cref="ProcessResult"/>
    /// so the orchestration/output-parsing above it stays engine-agnostic.
    /// </summary>
    public interface ISdbEngine
    {
        /// <summary>Lists the connected device (used to read the TV's friendly name).</summary>
        Task<ProcessResult> DevicesAsync(string tvIpAddress);

        /// <summary>Drops the SDB connection to the TV.</summary>
        Task<ProcessResult> DisconnectAsync(string tvIpAddress);

        /// <summary>Queries the device capability report (platform version, SDK tool path, …).</summary>
        Task<ProcessResult> CapabilityAsync(string tvIpAddress);

        /// <summary>Reads the TV's DUID (needed for the distributor certificate).</summary>
        Task<ProcessResult> DuidAsync(string tvIpAddress);

        /// <summary>Runs the engine's self-diagnostic against the TV.</summary>
        Task<ProcessResult> DiagnoseAsync(string tvIpAddress);

        /// <summary>Lists the apps installed on the TV.</summary>
        Task<ProcessResult> AppsAsync(string tvIpAddress);

        /// <summary>Launches an installed app by id.</summary>
        Task<ProcessResult> LaunchAsync(string tvIpAddress, string appId);

        /// <summary>
        /// <c>0 execute &lt;appId&gt;</c>: sdbd's other launcher verb, found by the verb probe on a 2019
        /// retail set. Unlike <see cref="LaunchAsync"/> (<c>was_execute</c>, the Smart Hub launcher) it
        /// answers in the platform's own words, e.g. "The app with ID: x is not available for the user
        /// 5001", so it is the verb to try for a service or an id Smart Hub does not know. Success is
        /// the TV's reply, verbatim and unparsed; firmware without the verb closes the channel, which
        /// comes back as a failed result.
        /// </summary>
        Task<ProcessResult> ExecuteAsync(string tvIpAddress, string appId);

        /// <summary>Re-signs a .wgt with the given author/distributor PKCS#12 certificates.</summary>
        Task<ProcessResult> ResignAsync(string packagePath, string authorP12, string distributorP12, string certPass);

        /// <summary>
        /// Pushes and installs a .wgt onto the TV. <paramref name="progress"/>, when given, receives the
        /// percentage the TV reports while it installs (<c>installing[9]</c> … <c>installing[100]</c>, see
        /// <c>TizenInstallProgress</c>), on the engine's thread and in the order the TV sent it. The push
        /// that precedes the install reports nothing, so the first value may take a while to arrive.
        /// </summary>
        Task<ProcessResult> InstallAsync(string tvIpAddress, string packagePath, string sdkToolPath, IProgress<int>? progress = null);

        /// <summary>Uninstalls an app from the TV by package id.</summary>
        Task<ProcessResult> UninstallAsync(string tvIpAddress, string packageId);

        /// <summary>Pushes the distributor device-profile XML that permits sideloading.</summary>
        Task<ProcessResult> PermitInstallAsync(string tvIpAddress, string deviceXml, string sdkToolPath);

        /// <summary>Executes a generic shell command on the TV.</summary>
        Task<ProcessResult> ShellAsync(string tvIpAddress, string command);

        /// <summary>
        /// As <see cref="ShellAsync"/>, for a command whose answer is complete before the TV closes the
        /// channel, or that the TV may never close the channel for. Reading stops shortly after
        /// <paramref name="answered"/> accepts what has arrived so far, or when the TV closes the
        /// channel, whichever comes first. A TV that does neither within <paramref name="timeout"/>
        /// gives a failed result that <see cref="Apps2Samsung.Sdb.SdbTransportErrors.IsNoAnswer"/>
        /// recognises and that carries whatever the TV did send.
        /// </summary>
        /// <remarks>
        /// The connection is left with a channel that was closed from this side, so callers drop it
        /// (<see cref="DisconnectAsync"/>) before the next command. An engine without a way to stop
        /// reading early falls back to <see cref="ShellAsync"/>.
        /// </remarks>
        Task<ProcessResult> ShellUntilAsync(string tvIpAddress, string command, Func<string, bool> answered, TimeSpan timeout) =>
            ShellAsync(tvIpAddress, command);

        /// <summary>
        /// Opens one of sdbd's services that is not a shell (<c>appcmd:uninstall:&lt;package id&gt;</c>)
        /// and gives what it wrote until it closed. An engine without it answers with a failure.
        /// </summary>
        Task<ProcessResult> ServiceAsync(string tvIpAddress, string service) =>
            Task.FromResult(new ProcessResult { ExitCode = 1, Output = "This connection cannot open that service.", Error = "This connection cannot open that service." });

        /// <summary>Forwards a local TCP port to a remote TCP port on the TV.</summary>
        Task<IAsyncDisposable> ForwardAsync(string tvIpAddress, int localPort, int remotePort);
    }
}
