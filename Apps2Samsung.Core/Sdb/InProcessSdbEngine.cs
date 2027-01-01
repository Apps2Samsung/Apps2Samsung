using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using TizenSdb;
using TizenSdb.SdbClient;
using TizenSdb.SigningManager;

namespace Apps2Samsung.Sdb
{
    /// <summary>
    /// The <see cref="ISdbEngine"/> both heads run on: drives <c>TizenSdb.Core</c> in-process, so
    /// there is no external binary to download, update or ship (#549).
    /// <para>
    /// One <see cref="SdbTcpDevice"/> connection is kept per TV and reused across sequential calls to
    /// that TV rather than reconnecting per command — the reconnect churn is what makes Samsung's sdbd
    /// close a fresh connection mid-handshake. Each TV has its own gate, so the desktop's network scan
    /// can resolve several TVs' names concurrently while calls to one TV stay serialized. A connection
    /// is dropped on any failure, so the next call reconnects on a fresh socket.
    /// </para>
    /// </summary>
    public sealed class InProcessSdbEngine : ISdbEngine, IAsyncDisposable
    {
        // How long a pooled connection may sit unused before the next call reconnects instead of
        // trusting it. Reuse exists to avoid back-to-back reconnect churn, which is a matter of
        // milliseconds; a connection idle for longer than this is likely already dead on the TV's
        // side (it sleeps, drops the link, or sdbd times it out). Without this, the first command
        // after the user pauses — e.g. picking a version between the network scan and the install —
        // would fail on a stale socket, and an install is not retried.
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

        // Serializes the Console.Out redirect used to capture an install log (see RunCapturingDeviceLog).
        private static readonly SemaphoreSlim ConsoleCaptureGate = new(1, 1);

        /// <summary>
        /// Clears whatever else on this machine may be holding the TV's single debug connection, and
        /// is called right before every fresh connect attempt. Samsung's sdbd (and the TV emulator's)
        /// serves one host at a time: while a Tizen Studio <c>sdb</c> server is attached, our own
        /// connect dies in the handshake with "Remote closed stream". The desktop head used to stop
        /// that server once, at startup, but Device Manager and Emulator Manager restart it within
        /// seconds, so a connection made minutes later (the TV-information view, the app list, the
        /// install) lost the race again. The desktop head wires this to its process helper; the
        /// mobile head leaves it null, as a phone runs no sdb server. Returns true when a competitor
        /// was found and stopped, which is what turns a final failure into a message that names it.
        /// </summary>
        public static Func<bool>? ClearCompetingSdbServer { get; set; }

        private const string CompetingServerHint =
            "Another sdb server on this computer (Tizen Studio's Device Manager or Emulator Manager) " +
            "was holding the TV's connection. Close it and try again.";

        private readonly ConcurrentDictionary<string, DeviceSlot> _slots = new();

        // Commands ListApps tries in order (first useful reply wins) — ported from the CLI.
        private static readonly string[] AppListCommands =
        {
            "0 vd_applist", "applist", "pkgcmd -l", "pm list packages", "ls /usr/apps", "ls /opt/usr/apps",
        };

        // Commands diagnose probes — ported from the CLI. The "0 vd_appuninstall test" line is what the
        // diagnose parser keys on, so its exact "Testing '…': SUCCESS/FAILED" format is preserved.
        private static readonly string[] DiagnoseCommands =
        {
            "0 getduid", "host:version", "host:features", "shell:uname -a", "shell:ls /usr/apps",
            "shell:pwd", "shell:whoami", "0 vd_applist", "0 vd_appuninstall test", "pkgcmd -l",
        };

        public async Task<ProcessResult> DevicesAsync(string tvIpAddress) => await RunWithRetry(tvIpAddress, $"devices {tvIpAddress}", device =>
        {
            var parts = device.DeviceId.Split("::", StringSplitOptions.RemoveEmptyEntries);
            return Task.FromResult(parts.Length >= 2 ? parts[1] : string.Empty);
        });

        public async Task<ProcessResult> DisconnectAsync(string tvIpAddress)
        {
            // Drop the reused connection so the next call reconnects.
            if (_slots.TryGetValue(tvIpAddress, out var slot))
            {
                await slot.Gate.WaitAsync().ConfigureAwait(false);
                try { await slot.DropAsync(); }
                finally { slot.Gate.Release(); }
            }
            var result = Ok($"* Disconnected from {tvIpAddress}");
            Log($"disconnect {tvIpAddress}", result);
            return result;
        }

        public async Task<ProcessResult> CapabilityAsync(string tvIpAddress) => await RunWithRetry(tvIpAddress, $"capability {tvIpAddress}", async device =>
        {
            var caps = await device.CapabilityAsync();
            var sb = new StringBuilder();
            foreach (var cap in caps)
                sb.AppendLine($"  {cap.Key}: {cap.Value}");
            return sb.ToString();
        });

        public async Task<ProcessResult> DuidAsync(string tvIpAddress) => await RunWithRetry(tvIpAddress, $"duid {tvIpAddress}", async device =>
        {
            var duid = await device.ShellCommandAsync("0 getduid");
            return duid.Trim();
        });

        public async Task<ProcessResult> DiagnoseAsync(string tvIpAddress) => await RunWithRetry(tvIpAddress, $"diagnose {tvIpAddress}", async device =>
        {
            var sb = new StringBuilder();
            foreach (var cmd in DiagnoseCommands)
            {
                try
                {
                    var result = await device.ShellCommandAsync(cmd);
                    sb.AppendLine($"  Testing '{cmd}': SUCCESS ({result.Length} chars)");
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"  Testing '{cmd}': FAILED - {ex.Message}");
                }
            }

            // No sdbd verb probe here any more. The probe (TizenSdb.Core's SdbShellVerbs.Candidates)
            // sends "0 was_execute probe.invalid" and the other launcher verbs with an id that does not
            // exist, and Smart Hub reacts to that like any failed app start: the TV shows "Error.
            // Please wait and try again" on screen, in the middle of an install (#839). The diagnose
            // runs on the retry and recovery paths of the desktop install, so the popup appeared right
            // before the package was pushed. The question the probe answered (which launcher verbs a
            // set exposes) is settled for the sets that mattered; a future toolbox button can ask it
            // on demand, where a popup on the TV is expected.

            return sb.ToString();
        });

        public async Task<ProcessResult> AppsAsync(string tvIpAddress) => await RunWithRetry(tvIpAddress, $"apps {tvIpAddress}", async device =>
        {
            // On an open tunnel's connection only the TV's own verb is sent (see OnTunnel).
            foreach (var cmd in OnTunnel.Value ? AppListCommands.Take(1) : AppListCommands)
            {
                try
                {
                    var result = await device.ShellCommandAsync(cmd);
                    if (!string.IsNullOrEmpty(result) && !result.Contains("not found") && !result.Contains("No such"))
                    {
                        var sb = new StringBuilder();
                        foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        {
                            var trimmed = line.Trim();
                            if (trimmed.Length > 1)
                                sb.AppendLine(Regex.Replace(trimmed, @"\e\[[0-9;]*m", ""));
                        }
                        return sb.ToString();
                    }
                }
                // A tunnel's connection that is gone answers nothing: say so, which sends the list to
                // a connection of its own (see RunOnSlot). The library ends a command on a dead
                // connection as cancelled. Off the tunnel nothing changes: the next command is tried.
                catch (Exception ex) when (!(OnTunnel.Value && (ConnectionIsGone(ex.Message) || ex is OperationCanceledException))) { /* try next command */ }
            }
            return "Could not retrieve app list";
        }, shareTunnel: true);

        public async Task<ProcessResult> LaunchAsync(string tvIpAddress, string appId) => await RunConnected(tvIpAddress, $"launch {tvIpAddress} \"{appId}\"", async device =>
        {
            // Sent here rather than through the engine's LaunchAppAsync, which discards the reply: the
            // TV refuses a launch in text, with no failing status, the way it refuses an install. A
            // flat "App launched." therefore read as success on every attempt — tolerable while this
            // only opened the user's own sideloaded app, wrong now that the toolbox aims it at
            // platform apps the set may well refuse (#641). The raw reply travels back in either
            // case, so the caller can show the user what the TV actually said.
            var reply = (await device.ShellCommandAsync($"0 was_execute {appId}")).Trim();

            switch (TizenLaunchReply.Parse(reply))
            {
                case TizenLaunchVerdict.NotASmartHubApp:
                case TizenLaunchVerdict.Refused:
                    throw new Exception($"The TV would not open {appId}: {reply}");

                case TizenLaunchVerdict.Unknown when reply.Length == 0:
                    // Silence is not a launch. The launcher names every outcome it knows about, so an
                    // empty reply means the verb never reached it (a dropped connection, sdbd cutting
                    // the shell short) — and a claimed success here is what hid every refusal before.
                    throw new Exception($"The TV gave no answer to the launch of {appId}.");

                default:
                    return reply;
            }
        });

        public async Task<ProcessResult> ResignAsync(string packagePath, string authorP12, string distributorP12, string certPass)
        {
            // Resign is a local file operation — no device connection. The certificate password is
            // deliberately left out of the log line.
            var command = $"resign \"{packagePath}\"";
            ProcessResult result;
            try
            {
                var output = await TizenWgtSigner.ReSignWgtWithCertsInPlace(packagePath, authorP12, distributorP12, certPass, backupPath: null);
                result = Ok($"Re-signed in place: {output}");
            }
            catch (Exception ex)
            {
                result = Fail(ex);
            }

            Log(command, result);
            return result;
        }

        public async Task<ProcessResult> InstallAsync(string tvIpAddress, string packagePath, string sdkToolPath, IProgress<int>? progress = null) =>
            await RunCapturingDeviceLog(tvIpAddress, $"install {tvIpAddress} \"{packagePath}\" {sdkToolPath}", device =>
            {
                var installer = new TizenInstaller(packagePath, device, sdkToolPath);
                return installer.InstallApp();
            }, line =>
            {
                // The TV's log is the only place the install reports how far it is; read the
                // percentage off each line as it arrives instead of after the install returns.
                if (progress is not null && TizenInstallProgress.TryParsePercent(line, out var percent))
                    progress.Report(percent);
            });

        /// <summary>
        /// The name pkgcmd removes: the package id. A web app is often given as its application id
        /// (<c>AprZAARz4r.Jellyfin</c>), whose package id is the ten characters before the dot. A
        /// native package id has dots of its own (<c>io.github.tizenforge.atl</c>, #1262) and is
        /// kept whole.
        /// </summary>
        internal static string PkgcmdName(string packageId)
        {
            var dot = packageId.IndexOf('.');
            return dot == Apps2Samsung.Install.PackageIdCollisions.IdLength && packageId.Take(dot).All(char.IsAsciiLetterOrDigit)
                ? packageId[..dot]
                : packageId;
        }

        public async Task<ProcessResult> UninstallAsync(string tvIpAddress, string packageId) => await RunWithRetry(tvIpAddress, $"uninstall {tvIpAddress} {packageId}", async device =>
        {
            // The TV's refusal in its own words (#1175): what the user is shown when the fallback
            // below has nothing better to say, which on a retail set (no shell) is always.
            string? refusal = null;
            try
            {
                var result = await device.ShellCommandAsync($"0 vd_appuninstall {packageId}");
                if (result.Contains("fail", StringComparison.OrdinalIgnoreCase) || result.Contains("error", StringComparison.OrdinalIgnoreCase))
                {
                    refusal = result.Trim();
                    throw new Exception("Uninstallation failed");
                }
                return result;
            }
            catch (Exception ex) when (SdbTransportErrors.IsTransient(ex.Message))
            {
                // The channel closed before the verb ran (the Tizen-3 "Remote closed channel before
                // sending OKAY"): the pkgcmd fallback on this same wedged connection would close too,
                // so let RunWithRetry repeat the whole thing on a fresh connection instead.
                throw;
            }
            catch
            {
                // On an open tunnel's connection the TV's answer stands, and so does a failure
                // (see OnTunnel): nothing else is sent there.
                if (OnTunnel.Value)
                {
                    if (!string.IsNullOrEmpty(refusal))
                        throw new InvalidOperationException(refusal);
                    throw;
                }

                // A real refusal (not a dropped link): fall back to pkgcmd, matching the CLI.
                var pkgName = PkgcmdName(packageId);
                string fallback;
                try
                {
                    fallback = await device.ShellCommandAsync($"pkgcmd -u -n {pkgName} -q");
                }
                catch when (!string.IsNullOrEmpty(refusal))
                {
                    // The TV answered the uninstall and then dropped the shell command: the answer
                    // is the finding, not the dropped channel, and asking again changes nothing.
                    throw new InvalidOperationException(refusal);
                }
                return string.IsNullOrWhiteSpace(fallback) && !string.IsNullOrEmpty(refusal) ? refusal : fallback;
            }
        }, shareTunnel: true);

        public async Task<ProcessResult> PermitInstallAsync(string tvIpAddress, string deviceXml, string sdkToolPath) =>
            await RunCapturingDeviceLog(tvIpAddress, $"permit-install {tvIpAddress} \"{deviceXml}\" {sdkToolPath}", device =>
            {
                var installer = new TizenInstaller(deviceXml, device, sdkToolPath);
                return installer.PermitInstallApp();
            });

        // No verdict is read off the reply: the verb is new, its vocabulary unknown beyond the one
        // refusal seen so far, and the point of the button is to show the user the TV's own words.
        public async Task<ProcessResult> ExecuteAsync(string tvIpAddress, string appId) => await RunConnected(tvIpAddress, $"execute {tvIpAddress} \"{appId}\"", async device =>
        {
            return (await device.ShellCommandAsync($"0 execute {appId}")).Trim();
        });

        public async Task<ProcessResult> ShellAsync(string tvIpAddress, string command) => await RunConnected(tvIpAddress, $"shell {tvIpAddress} {command}", async device =>
        {
            return await device.ShellCommandAsync(command);
        }, shareTunnel: SharesTunnel(command));

        // How long a service may take to write its answer and close.
        private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(60);

        public async Task<ProcessResult> ServiceAsync(string tvIpAddress, string service) => await RunConnected(tvIpAddress, $"service {tvIpAddress} {service}", async device =>
        {
            using var stop = new CancellationTokenSource(ServiceTimeout);
            var text = new StringBuilder();
            var buffer = new byte[4096];
            var decoder = Encoding.UTF8.GetDecoder();
            var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
            await using var channel = await device.OpenAsync(service, stop.Token);
            try
            {
                while (true)
                {
                    var read = await channel.ReadAsync(buffer, stop.Token);
                    if (read <= 0)
                        break;
                    text.Append(chars, 0, decoder.GetChars(buffer, 0, read, chars, 0));
                }
            }
            catch (Exception ex) when (text.Length > 0 && !stop.IsCancellationRequested && !ConnectionIsGone(ex.Message))
            {
                // The TV closed the service after its answer: the answer is what counts.
            }
            return text.ToString();
        }, shareTunnel: service.StartsWith(Agent.UnlistedApps.AppCommandUninstall, StringComparison.Ordinal));

        // The shell commands that may run on an open tunnel's connection: the package manager's own
        // uninstall, which the toolbox sends with the debug agent attached. Everything else keeps to
        // a connection of its own (see RunOnSlot).
        internal static bool SharesTunnel(string command) =>
            command.StartsWith(Agent.UnlistedApps.PackageManagerUninstall + " ", StringComparison.Ordinal);

        // How long reading goes on after the answer was recognised: the TV may deliver it in pieces
        // (a port number cut in two), and a TV that closes the channel by itself gets the time to.
        private static readonly TimeSpan AnswerSettle = TimeSpan.FromMilliseconds(500);

        public async Task<ProcessResult> ShellUntilAsync(
            string tvIpAddress, string command, Func<string, bool> answered, TimeSpan timeout) =>
            await WithDevice(tvIpAddress, $"shell {tvIpAddress} {command}", async device =>
            {
                using var stop = new CancellationTokenSource(timeout);
                using var reply = new ReplyStream(answered, () => stop.CancelAfter(AnswerSettle));
                try
                {
                    await device.ShellCommandAsync(command, reply, stop.Token);
                }
                catch (OperationCanceledException) when (reply.Answered)
                {
                    // The answer is in and the TV is still holding the channel: stop waiting for the
                    // close. Disposing the channel on the way out of ShellCommandAsync sent ours.
                    Trace.WriteLine($"[sdb] {command}: answered, the TV left the channel open");
                }
                catch (OperationCanceledException)
                {
                    var sent = reply.Text.Trim();
                    var message =
                        $"The TV {SdbTransportErrors.NoAnswerMarker} `{command}` for {timeout.TotalSeconds:0} s. " +
                        (sent.Length == 0 ? "It sent nothing." : $"It sent: {sent}");
                    return new ProcessResult { ExitCode = 1, Output = message, Error = message };
                }

                return Ok(reply.Text);
            });

        /// <summary>
        /// Collects a shell reply as it arrives and reports, once, the moment the caller's test accepts
        /// it. Bytes are kept and decoded as a whole each time, so a character cut across two frames
        /// is never decoded in halves; these replies are a few hundred bytes.
        /// </summary>
        private sealed class ReplyStream : Stream
        {
            private readonly MemoryStream _bytes = new();
            private readonly Func<string, bool> _answered;
            private readonly Action _onAnswered;

            public ReplyStream(Func<string, bool> answered, Action onAnswered)
            {
                _answered = answered;
                _onAnswered = onAnswered;
            }

            public bool Answered { get; private set; }

            public string Text
            {
                get { lock (_bytes) return Encoding.UTF8.GetString(_bytes.GetBuffer(), 0, (int)_bytes.Length); }
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                lock (_bytes) _bytes.Write(buffer, offset, count);
                if (Answered || !_answered(Text))
                    return;

                Answered = true;
                _onAnswered();
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _bytes.Length;
            public override long Position { get => _bytes.Length; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    _bytes.Dispose();
                base.Dispose(disposing);
            }
        }

        // The connection the tunnels to one TV run on, and how many of them there are. Guarded by
        // _tunnelGate.
        private readonly Dictionary<string, TunnelConnection> _tunnels = new();
        private readonly SemaphoreSlim _tunnelGate = new(1, 1);

        // _tunnels.Count, readable without the gate.
        private int _tunnelCount;

        private sealed class TunnelConnection
        {
            public TunnelConnection(SdbTcpDevice device) => Device = device;
            public SdbTcpDevice Device { get; }
            public int Forwards { get; set; }

            // Commands running on this connection right now (see RunOnSlot). The connection is closed
            // when the last tunnel AND the last command are done with it, whichever ends later.
            public int Commands { get; set; }
        }

        /// <summary>
        /// Opens a local→TV TCP tunnel (used to attach a debugger to a running app). Unlike every other
        /// call this does not use the pooled connection: the tunnel outlives the call that created it,
        /// and callers routinely <see cref="DisconnectAsync"/> the TV right afterwards, which would
        /// tear the tunnel down with the pooled connection. While a tunnel is open, the commands that
        /// ask for it (the app list and the uninstalls) run on the tunnels' connection instead of the
        /// pooled one (see RunOnSlot).
        ///
        /// Every tunnel to the same TV runs over one connection, opened for the first and closed with
        /// the last. The TV's sdbd takes one developer connection at a time (TV-Store#73), so a second
        /// tunnel on a connection of its own was closed by the TV while the first was up (#1140); the
        /// protocol carries any number of streams on one connection, so they share. Disposing the
        /// returned session closes that tunnel only.
        /// </summary>
        public async Task<IAsyncDisposable> ForwardAsync(string tvIpAddress, int localPort, int remotePort)
        {
            Trace.WriteLine($"[sdb] forward {tvIpAddress} tcp:{localPort} tcp:{remotePort}");

            await _tunnelGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_tunnels.TryGetValue(tvIpAddress, out var tunnel))
                {
                    tunnel = new TunnelConnection(await ConnectWithRetryAsync(tvIpAddress));
                    _tunnels[tvIpAddress] = tunnel;
                    Volatile.Write(ref _tunnelCount, _tunnels.Count);
                }
                else
                {
                    Trace.WriteLine($"[sdb] forward {tvIpAddress}: sharing the connection of {tunnel.Forwards} open tunnel(s)");
                }

                try
                {
                    var session = await tunnel.Device.ForwardAsync(localPort, remotePort);
                    tunnel.Forwards++;
                    return new ForwardSession(this, tvIpAddress, tunnel, session);
                }
                catch
                {
                    if (tunnel.Forwards == 0 && tunnel.Commands == 0)
                    {
                        _tunnels.Remove(tvIpAddress);
                        Volatile.Write(ref _tunnelCount, _tunnels.Count);
                        try { await tunnel.Device.DisposeAsync(); } catch { /* already torn down */ }
                    }
                    throw;
                }
            }
            finally
            {
                _tunnelGate.Release();
            }
        }

        private async Task CloseForwardAsync(string tvIpAddress, TunnelConnection tunnel, IAsyncDisposable session)
        {
            await _tunnelGate.WaitAsync().ConfigureAwait(false);
            try
            {
                try { await session.DisposeAsync(); } catch { /* tunnel already down */ }

                tunnel.Forwards--;
                await CloseTunnelIfUnusedAsync(tvIpAddress, tunnel).ConfigureAwait(false);
            }
            finally
            {
                _tunnelGate.Release();
            }
        }

        // Under _tunnelGate. Out of the table first, so nothing new starts on a connection being closed.
        private async Task CloseTunnelIfUnusedAsync(string tvIpAddress, TunnelConnection tunnel)
        {
            if (tunnel.Forwards > 0 || tunnel.Commands > 0)
                return;

            if (_tunnels.TryGetValue(tvIpAddress, out var current) && ReferenceEquals(current, tunnel))
                _tunnels.Remove(tvIpAddress);
            Volatile.Write(ref _tunnelCount, _tunnels.Count);
            try { await tunnel.Device.DisposeAsync(); } catch { /* already torn down */ }
        }

        // Wordings that say the connection itself is gone, whichever stream was using it. A channel
        // the TV refused ("Remote closed channel before sending OKAY") is not one of them: that is
        // an answer on a connection that lives.
        private static readonly string[] ConnectionGoneMarkers =
        {
            "Unable to write data to the transport connection",
            "Unable to read data from the transport connection",
            "Remote closed stream while reading",
            "Connection reset by peer",
            "forcibly closed by the remote host",
            "Broken pipe",
            "Cannot access a disposed object",
        };

        internal static bool ConnectionIsGone(string? text) =>
            !string.IsNullOrEmpty(text) &&
            ConnectionGoneMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));

        private static bool TunnelLinkIsDown(ProcessResult result) =>
            result.ExitCode != 0 && ConnectionIsGone($"{result.Error} {result.Output}");

        // True while a command's body runs on an open tunnel's connection (see RunOnSlot). There the
        // body sends only the verbs sdbd is known to answer: a plain shell command is what a retail
        // TV drops, and a TV that drops the whole connection would end the attached agent.
        private static readonly AsyncLocal<bool> OnTunnel = new();

        // The tunnels' connection to this TV when one is open, marked as in use by one more command.
        private async Task<TunnelConnection?> BorrowTunnelAsync(string ip)
        {
            // No tunnel to any TV (the usual case): no reason to queue behind _tunnelGate, which a
            // forward to another TV may be holding while it connects.
            if (Volatile.Read(ref _tunnelCount) == 0)
                return null;

            await _tunnelGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_tunnels.TryGetValue(ip, out var tunnel))
                    return null;
                tunnel.Commands++;
                return tunnel;
            }
            finally
            {
                _tunnelGate.Release();
            }
        }

        private async Task ReturnTunnelAsync(string ip, TunnelConnection tunnel)
        {
            await _tunnelGate.WaitAsync().ConfigureAwait(false);
            try
            {
                tunnel.Commands--;
                await CloseTunnelIfUnusedAsync(ip, tunnel).ConfigureAwait(false);
            }
            finally
            {
                _tunnelGate.Release();
            }
        }

        // Runs <paramref name="body"/> on the connection reused for <paramref name="ip"/>, letting it
        // build its own result. Connecting or throwing → ExitCode 1 with the message; a non-zero result
        // (however the body decided that) drops the connection too, so the next call reconnects. There
        // is no body-level retry here, so a failed install is never silently re-run — callers keep
        // their own recovery logic.
        private async Task<ProcessResult> WithDevice(
            string ip, string command, Func<SdbTcpDevice, Task<ProcessResult>> body, bool logOutput = true, bool shareTunnel = false)
        {
            var result = await RunOnSlot(ip, body, shareTunnel);
            Log(command, result, logOutput);
            return result;
        }

        // shareTunnel: run on the tunnels' connection when one is open to this TV. Only for commands
        // that are known not to make sdbd close the whole connection: `0 was_kill` and `0 debug` for
        // an id the TV will not take do exactly that (#659), and on the tunnels' connection that
        // would take an attached debugger or agent down with them.
        private async Task<ProcessResult> RunOnSlot(string ip, Func<SdbTcpDevice, Task<ProcessResult>> body, bool shareTunnel = false)
        {
            var slot = _slots.GetOrAdd(ip, _ => new DeviceSlot());

            await slot.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // A tunnel to this TV is open (a debugger or the debug agent is attached): the TV's
                // sdbd takes one connection at a time and closes a second one without answering, so
                // a command that asked for it goes over the tunnels' connection as one more stream.
                // On a connection of its own it failed with "Remote closed stream" for as long as the
                // agent stayed attached, which is what left the toolbox without the TV's app list.
                var tunnel = shareTunnel ? await BorrowTunnelAsync(ip).ConfigureAwait(false) : null;
                if (tunnel is not null)
                {
                    ProcessResult shared;
                    var ended = false;
                    try
                    {
                        // No pooled connection may stay open beside it.
                        await slot.DropAsync().ConfigureAwait(false);
                        OnTunnel.Value = true;
                        try
                        {
                            shared = await body(tunnel.Device).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException ex)
                        {
                            // No command that runs here can be cancelled by its caller: this is the
                            // library ending it because the connection's reader stopped.
                            shared = Fail(ex);
                            ended = true;
                        }
                        catch (Exception ex)
                        {
                            shared = Fail(ex);
                        }
                        finally
                        {
                            OnTunnel.Value = false;
                        }
                    }
                    finally
                    {
                        await ReturnTunnelAsync(ip, tunnel).ConfigureAwait(false);
                    }

                    // The connection is left alone whatever happened: it carries the tunnels. A link
                    // failure may mean the tunnels' connection is dead while nobody has closed it yet
                    // (a TV that dropped it), so the command goes on to a connection of its own below,
                    // as it did before tunnels were shared. A command that died with the link never
                    // ran (see RunWithRetry), so nothing runs twice.
                    if (!ended && !TunnelLinkIsDown(shared))
                        return shared;
                    Trace.WriteLine($"[sdb] {ip}: the command did not get through on the open tunnel's connection, trying a connection of its own");
                }

                SdbTcpDevice device;
                try
                {
                    device = await slot.GetOrConnectAsync(ip);
                }
                catch (Exception ex)
                {
                    await slot.DropAsync();
                    return Fail(ex);
                }

                ProcessResult result;
                try
                {
                    result = await body(device);
                }
                catch (Exception ex)
                {
                    await slot.DropAsync();
                    return await WithRelayHintAsync(ip, Fail(ex));
                }

                if (result.ExitCode != 0)
                {
                    await slot.DropAsync();
                    result = await WithRelayHintAsync(ip, result);
                }

                return result;
            }
            finally
            {
                slot.Gate.Release();
            }
        }

        // The connect to the relay worked (else ConnectWithRetryAsync already said it is down) but the
        // relay then dropped the link. TV-Store 0.3.15+ says why at GET /relay, which is better than
        // any guess; an older one (404), no answer, or a failure that is not this one falls back to
        // the generic hint.
        internal static async Task<ProcessResult> WithRelayHintAsync(string ip, ProcessResult result)
        {
            if (!SdbEndpoint.UsesRelay(ip) || !SdbTransportErrors.IsTransient(result) ||
                $"{result.Error} {result.Output}".Contains(SdbEndpoint.RelayHintMarker, StringComparison.Ordinal))
                return result;

            string? reason = null;
            try
            {
                reason = await SdbEndpoint.RelayReasonAsync(ip).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[sdb] {ip}: could not read the relay's reason: {ex.Message}");
            }

            var hint = reason ?? SdbEndpoint.RelayDroppedHint(ip, SdbEndpoint.RelayPort(ip));
            return new ProcessResult
            {
                ExitCode = result.ExitCode,
                Output = $"{result.Output} {hint}".Trim(),
                Error = $"{result.Error} {hint}".Trim(),
            };
        }

        // Success → ExitCode 0 with the body's text.
        private Task<ProcessResult> RunConnected(string ip, string command, Func<SdbTcpDevice, Task<string>> body, bool shareTunnel = false) =>
            WithDevice(ip, command, async device => Ok(await body(device)), shareTunnel: shareTunnel);

        /// <summary>
        /// For install / permit-install: <c>TizenSdb.Core</c> streams the TV's own install log
        /// (<c>installing[100]</c>, <c>install failed[118012]</c>, …) to the console rather than
        /// returning it, and that text is precisely what <see cref="TizenInstallDiagnostics"/>
        /// classifies — the TV reports a failed install with a zero exit status, so the log is the only
        /// signal. The exe used to hand it over as captured process output; capture it here so both
        /// heads keep classifying failures instead of reading a bare "install completed".
        /// The capture tees rather than swallows: the host console stays wired up, so
        /// <see cref="Diagnostics.FileLog"/> keeps mirroring the same lines into the session log the
        /// way it did when this output came from the exe. The redirect is process-wide, so one capture
        /// runs at a time. <paramref name="onLine"/> sees each complete line as it is written, which
        /// is how an install's percentage reaches the UI while the install is still running.
        /// <para>
        /// <paramref name="onLine"/> runs on a task of its own, never inside the console write (#975).
        /// On Linux and Android .NET takes the <c>Console.Out</c> lock for every write to the
        /// terminal, stderr included, and the tee runs under that same lock. A handler that waits for
        /// a lock of its own (the CLI's progress line, which a spinner timer also takes to write to
        /// stderr) then deadlocked the install mid-percentage: the TV finished, the app froze.
        /// </para>
        /// </summary>
        private Task<ProcessResult> RunCapturingDeviceLog(
            string ip, string command, Func<SdbTcpDevice, Task> body, Action<string>? onLine = null) =>
            // logOutput: false — the TV's log already reached the session log through the console tee.
            WithDevice(ip, command, async device =>
            {
                await ConsoleCaptureGate.WaitAsync().ConfigureAwait(false);
                var log = new StringWriter();
                var previous = Console.Out;
                await using var relay = onLine is null ? null : new LineRelay(onLine);
                Console.SetOut(new TeeTextWriter(previous, log, relay is null ? null : relay.Post));
                try
                {
                    await body(device);
                    return Ok(log.ToString());
                }
                catch (Exception ex)
                {
                    // Keep the partial log: it carries the TV's error codes, which is what the failure
                    // is classified on. The exception message is appended, not substituted.
                    return new ProcessResult
                    {
                        ExitCode = 1,
                        Output = $"{log}{ex.Message}",
                        Error = ex.Message,
                    };
                }
                finally
                {
                    Console.SetOut(previous);
                    ConsoleCaptureGate.Release();
                }
            }, logOutput: false);

        // As RunConnected, but retries a TRANSIENT transport failure on a fresh connection: the TV
        // drops the link mid-handshake or closes a freshly-opened channel before OKAY, which is a race
        // on it rather than a real failure (a single such reset on the device-info read produced a
        // spurious "TV Name could not be found" for a just-discovered TV, #524). Only transient
        // results repeat, and a channel closed before OKAY means the command never ran — so this is
        // safe for the idempotent reads AND for uninstall (seen closing the channel on Tizen 3 sets
        // where install works). Never wrap install/resign, whose partial failures are not transient
        // and must not blindly repeat. See SdbTransportErrors.
        private async Task<ProcessResult> RunWithRetry(
            string ip, string command, Func<SdbTcpDevice, Task<string>> body, int attempts = 3, bool shareTunnel = false)
        {
            var result = await RunConnected(ip, command, body, shareTunnel);
            for (int i = 1; i < attempts && SdbTransportErrors.IsTransient(result); i++)
            {
                await Task.Delay(400 * i).ConfigureAwait(false); // brief backoff before retrying the reset
                result = await RunConnected(ip, command, body, shareTunnel);
            }
            return result;
        }

        // Samsung sdbd sometimes closes a freshly-opened connection mid-handshake
        // ("Remote closed stream while reading"), typically right after a previous connection was
        // torn down. The command never runs — it dies in the CNXN/AUTH handshake — so retry the
        // connect a few times on a fresh socket before giving up. A genuinely offline TV still fails
        // fast (3 quick attempts).
        private static async Task<SdbTcpDevice> ConnectWithRetryAsync(string ip)
        {
            var address = IPAddress.Parse(ip);
            // 26101, or TV-Store's relay port when the TV's Host PC IP is 127.0.0.1 (TV-Store#52):
            // sdbd then refuses every direct connection and the relay on the TV is the one way in.
            var port = await SdbEndpoint.ResolvePortAsync(ip);
            if (port != SdbEndpoint.DirectPort)
                Trace.WriteLine($"[sdb] {ip}: Host PC IP is 127.0.0.1, connecting through {SdbEndpoint.Describe(ip, port)}");
            Exception? last = null;
            bool competitorSeen = false;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                competitorSeen |= StopCompetingSdbServer();

                var device = new SdbTcpDevice(address, port);
                try
                {
                    await device.ConnectAsync();
                    return device;
                }
                catch (Exception ex)
                {
                    last = ex;
                    await device.DisposeAsync();
                    if (attempt < 3)
                        await Task.Delay(400);
                }
            }

            var failure = last ?? new InvalidOperationException($"Could not connect to {SdbEndpoint.Describe(ip, port)}.");

            // The relay port did not answer: the user can act on that (turn the relay on in
            // TV-Store, or point Host PC IP back at this device), not on a bare socket error.
            if (port != SdbEndpoint.DirectPort)
                throw new InvalidOperationException($"{failure.Message} {SdbEndpoint.RelayDownHint(ip, port)}", failure);

            // The connect still died after a competing server was stopped: either it came straight
            // back (Tizen Studio relaunches it) or the TV has not let go of the old link yet. Either
            // way the user can act on the server's name, not on a bare socket error.
            if (competitorSeen && SdbTransportErrors.IsTransient(failure.Message))
                throw new InvalidOperationException($"{failure.Message} {CompetingServerHint}", failure);

            throw failure;
        }

        private static bool StopCompetingSdbServer()
        {
            var clear = ClearCompetingSdbServer;
            if (clear is null)
                return false;

            try
            {
                return clear();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[sdb] could not stop a competing sdb server: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Writes the command and its result to the session log. The exe engine wrote one
        /// <c>Logs/process_&lt;command&gt;_&lt;timestamp&gt;.log</c> file per invocation, holding the merged
        /// stdout/stderr — the record users attach to bug reports. Driving the engine in-process
        /// produces no such files, so the same information is traced into the one
        /// <c>debug_&lt;timestamp&gt;.log</c> instead: same content, in call order, retries included.
        /// </summary>
        private static void Log(string command, ProcessResult result, bool logOutput = true)
        {
            Trace.WriteLine($"[sdb] {command} → exit {result.ExitCode}");

            if (!logOutput)
                return;

            var body = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
            if (!string.IsNullOrWhiteSpace(body))
                Trace.WriteLine(body.TrimEnd());
        }

        private static ProcessResult Ok(string output) => new() { ExitCode = 0, Output = output, Error = string.Empty };

        // The message goes in Output as well as Error: the exe engine merged the process' stderr into
        // Output, so that is where callers both classify failures ("Remote closed channel", transport
        // resets) and read the text they show the user (e.g. "Package resigning failed: {Output}").
        private static ProcessResult Fail(Exception ex) => new() { ExitCode = 1, Output = ex.Message, Error = ex.Message };

        public async ValueTask DisposeAsync()
        {
            foreach (var slot in _slots.Values)
            {
                await slot.Gate.WaitAsync().ConfigureAwait(false);
                try { await slot.DropAsync(); }
                finally { slot.Gate.Release(); }
            }
            _slots.Clear();

            await _tunnelGate.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var tunnel in _tunnels.Values)
                {
                    try { await tunnel.Device.DisposeAsync(); } catch { /* already torn down */ }
                }
                _tunnels.Clear();
            }
            finally
            {
                _tunnelGate.Release();
            }
        }

        /// <summary>One TV's reused connection plus the gate that serializes calls to it.</summary>
        private sealed class DeviceSlot
        {
            public SemaphoreSlim Gate { get; } = new(1, 1);
            private SdbTcpDevice? _device;
            private DateTime _lastUsedUtc;

            public async Task<SdbTcpDevice> GetOrConnectAsync(string ip)
            {
                if (_device is not null && DateTime.UtcNow - _lastUsedUtc > IdleTimeout)
                    await DropAsync();

                if (_device is null)
                    _device = await ConnectWithRetryAsync(ip);

                _lastUsedUtc = DateTime.UtcNow;
                return _device;
            }

            public async Task DropAsync()
            {
                var device = _device;
                _device = null;
                if (device is not null)
                {
                    try { await device.DisposeAsync(); } catch { /* already torn down */ }
                }
            }
        }

        /// <summary>
        /// Writes to the original console AND a capture buffer (see RunCapturingDeviceLog), and hands
        /// each completed line to an optional observer. <c>TizenSdb.Core</c> writes whole lines, but the
        /// observer is fed from every write and cut on newlines, so it also sees a line that arrives in
        /// pieces. The observer runs on the writing thread and may not break the capture: an exception
        /// there would surface as a failed install.
        /// </summary>
        private sealed class TeeTextWriter : TextWriter
        {
            private readonly TextWriter _console;
            private readonly TextWriter _capture;
            private readonly Action<string>? _onLine;
            private readonly StringBuilder _pending = new();

            public TeeTextWriter(TextWriter console, TextWriter capture, Action<string>? onLine = null)
            {
                _console = console;
                _capture = capture;
                _onLine = onLine;
            }

            public override Encoding Encoding => _console.Encoding;

            public override void Write(char value)
            {
                _console.Write(value);
                _capture.Write(value);
                Observe(value.ToString());
            }

            public override void Write(string? value)
            {
                _console.Write(value);
                _capture.Write(value);
                Observe(value);
            }

            public override void WriteLine(string? value)
            {
                _console.WriteLine(value);
                _capture.WriteLine(value);
                Observe(value);
                Observe("\n");
            }

            private void Observe(string? text)
            {
                if (_onLine is null || string.IsNullOrEmpty(text))
                    return;

                foreach (var ch in text)
                {
                    if (ch != '\n')
                    {
                        _pending.Append(ch);
                        continue;
                    }

                    var line = _pending.ToString().TrimEnd('\r');
                    _pending.Clear();
                    try { _onLine(line); }
                    catch (Exception ex) { Trace.WriteLine($"[sdb] install log observer failed: {ex.Message}"); }
                }
            }
        }

        /// <summary>
        /// Hands lines to an observer on a task of its own, in the order they were posted, so the
        /// writer that posts them (the console tee, under the console's lock) never waits on the
        /// observer. Disposing drains what is queued before it returns, so every line of an install
        /// has reached the observer before its result does.
        /// </summary>
        internal sealed class LineRelay : IAsyncDisposable
        {
            private readonly System.Threading.Channels.Channel<string> _lines =
                System.Threading.Channels.Channel.CreateUnbounded<string>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
            private readonly Task _pump;

            public LineRelay(Action<string> observer)
            {
                _pump = Task.Run(async () =>
                {
                    await foreach (var line in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
                    {
                        try { observer(line); }
                        catch (Exception ex) { Trace.WriteLine($"[sdb] install log observer failed: {ex.Message}"); }
                    }
                });
            }

            public void Post(string line) => _lines.Writer.TryWrite(line);

            public async ValueTask DisposeAsync()
            {
                _lines.Writer.TryComplete();
                await _pump.ConfigureAwait(false);
            }
        }

        /// <summary>One tunnel on the connection the tunnels to its TV share.</summary>
        private sealed class ForwardSession : IAsyncDisposable
        {
            private readonly InProcessSdbEngine _engine;
            private readonly string _tvIpAddress;
            private readonly TunnelConnection _tunnel;
            private readonly IAsyncDisposable _session;
            private int _disposed;

            public ForwardSession(InProcessSdbEngine engine, string tvIpAddress, TunnelConnection tunnel, IAsyncDisposable session)
            {
                _engine = engine;
                _tvIpAddress = tvIpAddress;
                _tunnel = tunnel;
                _session = session;
            }

            public async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
                await _engine.CloseForwardAsync(_tvIpAddress, _tunnel, _session);
            }
        }
    }
}
