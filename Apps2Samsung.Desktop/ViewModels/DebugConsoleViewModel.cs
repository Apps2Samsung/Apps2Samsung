using Apps2Samsung.Diagnostics;
using Apps2Samsung.Styles;
using Apps2Samsung.Extensions;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using Apps2Samsung.Sdb;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// The console for an app running on the TV — the desktop twin of the mobile head's
    /// <c>DebugConsolePage</c>, built on the same Core pieces (<see cref="Apps2Samsung.Sdb.TizenAppDebugger"/>
    /// via the installer service, <see cref="DevToolsInspector"/>, <see cref="DevToolsConsole"/>).
    ///
    /// Before this the desktop only forwarded the inspector port and tried to launch Chrome at
    /// <c>chrome://inspect</c>, leaving the user to find the tab, enable discovery and click through.
    /// Now the log streams straight into this window, the same way it does on the phone; the full
    /// DevTools frontend the TV hosts is one click away for anyone who wants more than the console.
    ///
    /// Owns the whole debug lifecycle: stop the app, relaunch it in debug mode, tunnel the inspector
    /// back here, attach over the DevTools protocol, and tear it all down again when the window closes.
    /// </summary>
    public partial class DebugConsoleViewModel : ViewModelBase
    {
        // Enough scrollback for a long session without every retained row costing a live control.
        private const int MaxRows = 5000;

        private readonly ITizenInstallerService _installer;
        private readonly IDialogService _dialogService;
        private readonly string _tvIp;
        private readonly InstalledApp _app;

        private TizenDebugSession? _session;
        private int _localPort;
        private DevToolsConsole? _console;
        private bool _switchingTarget;
        private bool _detaching;

        // A packaged service runs in its own process, so its console is its own debug session next to
        // the app's: a second tunnel, a second protocol connection, one shared transcript. Both
        // tunnels run over the one developer connection the TV allows (#1140).
        private TizenDebugSession? _serviceSession;
        private bool _handingOver;
        private DevToolsConsole? _serviceConsole;
        private string _attachedServiceId = string.Empty;

        public ObservableCollection<ConsoleRowViewModel> Rows { get; } = new();
        public ObservableCollection<DevToolsTarget> Targets { get; } = new();

        /// <summary>Ids installed under the app's own package — what a packaged service is called, when the TV lists it.</summary>
        public ObservableCollection<string> ServiceSuggestions { get; } = new();

        // What a network line is tagged with, the way a service's lines are tagged with its id.
        private static readonly string NetworkSource = "lblDebugNetwork".Localized();

        public string AppName => _app.DisplayName;
        public string TizenId => _app.TizenId;
        public string WindowTitle => $"{"lblDebugConsole".Localized()} · {_app.DisplayName}";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanEvaluate))]
        [NotifyPropertyChangedFor(nameof(CanOpenInBrowser))]
        private bool isAttaching;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanEvaluate))]
        [NotifyPropertyChangedFor(nameof(CanOpenInBrowser))]
        private bool isAttached;

        /// <summary>True once the tunnel and console are gone; the window may close for real.</summary>
        public bool IsDetached { get; private set; }

        [ObservableProperty]
        private string statusText = "statusDebugDetached".Localized();

        [ObservableProperty]
        private IBrush statusBrush = DetachedBrush;

        [ObservableProperty]
        private string subtitle = string.Empty;

        [ObservableProperty]
        private string expression = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanOpenInBrowser))]
        private DevToolsTarget? selectedTarget;

        /// <summary>The packaged service to attach a second console to; free text, since the TV's listing may not name it.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanAttachService))]
        private string serviceId = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanAttachService))]
        private bool isServiceBusy;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsServiceDetached))]
        private bool isServiceAttached;

        /// <summary>Port the service listens on, on the TV's own loopback address.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanQueryEndpoint))]
        private string endpointPort = string.Empty;

        [ObservableProperty]
        private string endpointPath = "/diagnostics";

        /// <summary>Whether the inspector reports request timings; off until asked for.</summary>
        [ObservableProperty]
        private bool networkEnabled;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanQueryEndpoint))]
        private bool isQueryingEndpoint;

        public bool HasMultipleTargets => Targets.Count > 1;
        public bool HasRows => Rows.Count > 0;
        public bool CanEvaluate => IsAttached && !IsAttaching;
        public bool CanOpenInBrowser => SelectedTarget is not null && !IsAttaching;
        public bool CanAttachService => !IsServiceBusy && !string.IsNullOrWhiteSpace(ServiceId);
        public bool CanQueryEndpoint => !IsQueryingEndpoint && ParsedEndpointPort is not null;
        public bool IsServiceDetached => !IsServiceAttached;

        private int? ParsedEndpointPort =>
            int.TryParse(EndpointPort?.Trim(), out var port) && port is >= 1 and <= 65535 ? port : null;

        /// <summary>Raised once the console is streaming, with the local inspector port.</summary>
        public event Action<int>? Attached;

        /// <summary>Raised when the view model wants its window closed.</summary>
        public event Action? OnRequestClose;

        /// <summary>Raised after <see cref="DetachAsync"/> has torn everything down.</summary>
        public event Action? Detached;

        // Same colour language as the TV-log window and the phone: blue while working, green attached,
        // grey once it is over.
        private static IBrush AttachingBrush => DesignTheme.Brush("Accent");
        private static IBrush AttachedBrush => DesignTheme.Brush("Ok");
        private static IBrush DetachedBrush => DesignTheme.Brush("Muted");

        public DebugConsoleViewModel(ITizenInstallerService installer, IDialogService dialogService, string tvIp, InstalledApp app)
        {
            _installer = installer;
            _dialogService = dialogService;
            _tvIp = tvIp;
            _app = app;
            Subtitle = $"{app.DisplayName} · {app.TizenId}";

            Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRows));
            Targets.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMultipleTargets));
        }

        /// <summary>Stops the app, relaunches it in debug mode and attaches the console. Call once, from the window.</summary>
        public async Task AttachAsync()
        {
            if (_session is not null || _detaching)
                return;

            SetStatus(ConsoleStatus.Attaching);
            IsAttaching = true;
            try
            {
                // Asked before the tunnel exists: the TV takes one developer connection at a time, and
                // from the attach on the tunnel is it, so the app list would not get through.
                await LoadServiceSuggestionsAsync();
                if (await AbandonIfClosedAsync())
                    return;

                // Debug mode only reports an inspector port for the launch it performs itself, so the
                // app has to be down first. It may well not be running — that is not a failure.
                try
                {
                    await _installer.StopAppAsync(_tvIp, _app.TizenId);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[debug] pre-stop of {_app.TizenId} failed (continuing): {ex.Message}");
                }

                if (await AbandonIfClosedAsync())
                    return;

                var (port, session) = await _installer.DebugAppAsync(_tvIp, _app.TizenId);
                _session = session;
                _localPort = port;
                if (await AbandonIfClosedAsync())
                    return;

                var targets = await DevToolsInspector.ListTargetsAsync(port);
                if (await AbandonIfClosedAsync())
                    return;
                foreach (var target in targets)
                    Targets.Add(target);

                // A .wgt normally has exactly one page. When the TV reports several, attach to the
                // first and let the picker in the header switch — no modal question on the way in.
                await ConnectAsync(targets[0]);
                if (await AbandonIfClosedAsync())
                    return;
                Attached?.Invoke(port);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[debug] attach to {_app.TizenId} failed: {ex}");

                // Closed while attaching: nobody is looking at this console any more, so no
                // error dialog over a window that is gone.
                if (await AbandonIfClosedAsync())
                    return;

                SetStatus(ConsoleStatus.Detached);
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusDebugAttachFailed".Localized(), _app.DisplayName, Apps2Samsung.Sdb.TizenAppDebugger.FailureText(ex, key => key.Localized())), null));
                await DetachAsync();
                await _dialogService.ShowErrorAsync(
                    string.Format("statusDebugAttachFailed".Localized(), _app.DisplayName, Apps2Samsung.Sdb.TizenAppDebugger.FailureText(ex, key => key.Localized())));
            }
            finally
            {
                IsAttaching = false;
            }
        }

        // The window can be closed while the TV is still answering the attach. The detach that
        // close runs finds nothing to take down yet, so whatever the attach brings up after it
        // (the tunnel, the console) is taken down here; otherwise it would stay up behind a closed
        // window and keep the TV's one developer connection.
        private async Task<bool> AbandonIfClosedAsync()
        {
            if (!_detaching && !IsDetached)
                return false;

            await CloseConsoleAsync();

            var session = _session;
            _session = null;
            if (session is not null)
            {
                try { await session.DisposeAsync(); }
                catch (Exception ex) { Trace.WriteLine($"[debug] tunnel teardown: {ex.Message}"); }
            }

            return true;
        }

        private async Task ConnectAsync(DevToolsTarget target, ConsoleReplayMark seen = default)
        {
            var console = new DevToolsConsole { SkipThrough = seen };
            console.EntryReceived += OnEntryReceived;
            console.Disconnected += OnDisconnected;
            console.NetworkRequestCompleted += OnNetworkRequestCompleted;
            await console.ConnectAsync(target.WebSocketUrl);
            _console = console;

            // The switch survives a target change: the user asked for timings, not for timings on one
            // particular page.
            if (NetworkEnabled)
            {
                try
                {
                    await console.SetNetworkEnabledAsync(true);
                }
                catch (InvalidOperationException ex)
                {
                    // An older inspector (a 2017 set) has no Network domain: attach without timings
                    // rather than failing the whole attach over an optional switch.
                    Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                        string.Format("statusNetworkFailed".Localized(), ex.Message), null, NetworkSource));
                }
            }

            _switchingTarget = true;
            SelectedTarget = target;
            _switchingTarget = false;

            IsAttached = true;
            SetStatus(ConsoleStatus.Attached);
            Subtitle = string.IsNullOrWhiteSpace(target.Title)
                ? $"{_app.DisplayName} · {_app.TizenId}"
                : $"{_app.DisplayName} · {target.Title}";
        }

        partial void OnSelectedTargetChanged(DevToolsTarget? value)
        {
            // During a hand-over the tunnel is down; the reattach that ends it reads the selection.
            if (_switchingTarget || value is null || _session is null || _detaching || _handingOver)
                return;
            _ = SwitchTargetAsync(value);
        }

        // Re-attach the console to another of the app's pages; the tunnel stays up.
        private async Task SwitchTargetAsync(DevToolsTarget target)
        {
            IsAttaching = true;
            try
            {
                await CloseConsoleAsync();
                await ConnectAsync(target);
            }
            catch (Exception ex)
            {
                SetStatus(ConsoleStatus.Detached);
                IsAttached = false;
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusDebugAttachFailed".Localized(), _app.DisplayName, Apps2Samsung.Sdb.TizenAppDebugger.FailureText(ex, key => key.Localized())), null));
            }
            finally
            {
                IsAttaching = false;
            }
        }

        private async Task CloseConsoleAsync()
        {
            if (_console is null)
                return;

            _console.EntryReceived -= OnEntryReceived;
            _console.Disconnected -= OnDisconnected;
            _console.NetworkRequestCompleted -= OnNetworkRequestCompleted;
            try { await _console.DisposeAsync(); }
            catch (Exception ex) { Trace.WriteLine($"[debug] console teardown: {ex.Message}"); }
            _console = null;
            IsAttached = false;
        }

        /// <summary>Drops the console and the inspector tunnel. Safe to call more than once.</summary>
        public async Task DetachAsync()
        {
            if (_detaching || IsDetached)
                return;
            _detaching = true;

            await CloseConsoleAsync();
            await CloseServiceConsoleAsync();

            var session = _session;
            _session = null;
            if (session is not null)
            {
                try { await session.DisposeAsync(); }
                catch (Exception ex) { Trace.WriteLine($"[debug] tunnel teardown: {ex.Message}"); }
            }

            if (_serviceSession is not null)
            {
                try { await _serviceSession.DisposeAsync(); }
                catch (Exception ex) { Trace.WriteLine($"[debug] service tunnel teardown: {ex.Message}"); }
                _serviceSession = null;
            }

            SetStatus(ConsoleStatus.Detached);
            IsDetached = true;
            _detaching = false;
            Detached?.Invoke();
        }

        // Raised off the UI thread by the receive loop.
        private void OnEntryReceived(ConsoleEntry entry) =>
            Dispatcher.UIThread.Post(() => Append(entry));

        private void OnDisconnected(string? reason) => Dispatcher.UIThread.Post(() =>
        {
            IsAttached = false;
            SetStatus(ConsoleStatus.Detached);

            if (reason is not null)
            {
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusDebugConnectionLost".Localized(), reason), null));
            }
        });

        private void Append(ConsoleEntry entry)
        {
            Rows.Add(new ConsoleRowViewModel(entry));
            while (Rows.Count > MaxRows)
                Rows.RemoveAt(0);
        }

        // The TV lists what is installed; a packaged service, when it lists one, is an id under the
        // app's own package. Best-effort: the field takes a typed id just as well.
        private async Task LoadServiceSuggestionsAsync()
        {
            try
            {
                var installed = await _installer.GetInstalledAppsAsync(_tvIp);
                var siblings = TizenPackageServices.SiblingIdsOf(installed, _app.TizenId);
                if (siblings.Count == 0)
                    return;

                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var id in siblings)
                        ServiceSuggestions.Add(id);

                    if (string.IsNullOrWhiteSpace(ServiceId))
                        ServiceId = siblings[0];
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[debug] service suggestions for {_app.TizenId}: {ex.Message}");
            }
        }

        /// <summary>
        /// Attaches a second console to a packaged service of the app. The service is relaunched in
        /// debug mode the same way the app was, because that is the only launch the TV hands an
        /// inspector port to — so this restarts the service, and with it whatever the app was getting
        /// from it.
        /// </summary>
        /// <remarks>
        /// The TV takes one developer connection at a time and the app's tunnel holds it, so the stop
        /// and the debug launch of the service were turned away on a connection of their own (#1140).
        /// The app's console therefore lets go for the moment those take and reattaches afterwards,
        /// with both tunnels on one connection. The app itself keeps running, and what it logs in
        /// between is replayed by its inspector on the reattach.
        /// </remarks>
        [RelayCommand]
        private async Task AttachService()
        {
            var id = ServiceId?.Trim() ?? string.Empty;
            if (id.Length == 0 || IsServiceBusy || _detaching)
                return;

            IsServiceBusy = true;
            try
            {
                await CloseServiceConsoleAsync();
                await CloseServiceTunnelAsync();

                bool appWasAttached = _console is not null;
                var seen = _console?.Mark ?? default;
                _handingOver = true;
                TizenDebugSession session;
                try
                {
                    await CloseConsoleAsync();
                    session = await _installer.DebugServiceAsync(_tvIp, id, _session);
                }
                finally
                {
                    if (appWasAttached)
                        await ReattachAppConsoleAsync(seen);
                    _handingOver = false;
                }

                // The window was closed while the TV was being asked: nothing is left to attach to.
                if (_detaching || IsDetached)
                {
                    await session.DisposeAsync();
                    return;
                }

                _serviceSession = session;

                var targets = await DevToolsInspector.ListTargetsAsync(session.LocalPort);
                var console = new DevToolsConsole();
                console.EntryReceived += OnServiceEntryReceived;
                console.Disconnected += OnServiceDisconnected;
                await console.ConnectAsync(targets[0].WebSocketUrl);

                _serviceConsole = console;
                _attachedServiceId = id;
                IsServiceAttached = true;
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Info,
                    string.Format("statusServiceLogAttached".Localized(), id), null, id));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[debug] attach to service {id} failed: {ex}");
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusServiceLogAttachFailed".Localized(), id, ex.Message), null, id));
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Info,
                    "statusServiceLogAttachHint".Localized(), null, id));
                await CloseServiceConsoleAsync();
                await CloseServiceTunnelAsync();
            }
            finally
            {
                IsServiceBusy = false;
            }
        }

        // The app's console after its tunnel was handed over and came back: same page when the TV
        // still lists it, without the lines it already showed. A failure here is the app's console
        // being gone, said the way a lost connection is said.
        private async Task ReattachAppConsoleAsync(ConsoleReplayMark seen)
        {
            if (_session is null || _session.IsSuspended || _detaching || IsDetached)
                return;

            try
            {
                var wanted = SelectedTarget;
                var targets = await DevToolsInspector.ListTargetsAsync(_localPort);

                _switchingTarget = true;
                try
                {
                    Targets.Clear();
                    foreach (var listed in targets)
                        Targets.Add(listed);
                }
                finally
                {
                    _switchingTarget = false;
                }

                var target = targets.FirstOrDefault(t => wanted is not null && t.Url == wanted.Url && t.Title == wanted.Title)
                    ?? targets[0];
                await ConnectAsync(target, seen);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[debug] reattach to {_app.TizenId} after the hand-over failed: {ex}");
                IsAttached = false;
                SetStatus(ConsoleStatus.Detached);
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusDebugConnectionLost".Localized(), ex.Message), null));
            }
        }

        [RelayCommand]
        private async Task DetachService()
        {
            if (IsServiceBusy)
                return;

            IsServiceBusy = true;
            try
            {
                var id = _attachedServiceId;
                await CloseServiceConsoleAsync();
                await CloseServiceTunnelAsync();

                if (id.Length > 0)
                {
                    Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Debug,
                        string.Format("statusServiceLogDetached".Localized(), id), null, id));
                }
            }
            finally
            {
                IsServiceBusy = false;
            }
        }

        private async Task CloseServiceConsoleAsync()
        {
            if (_serviceConsole is null)
            {
                IsServiceAttached = false;
                return;
            }

            _serviceConsole.EntryReceived -= OnServiceEntryReceived;
            _serviceConsole.Disconnected -= OnServiceDisconnected;
            try { await _serviceConsole.DisposeAsync(); }
            catch (Exception ex) { Trace.WriteLine($"[debug] service console teardown: {ex.Message}"); }
            _serviceConsole = null;
            IsServiceAttached = false;
        }

        private async Task CloseServiceTunnelAsync()
        {
            if (_serviceSession is null)
                return;

            try { await _serviceSession.DisposeAsync(); }
            catch (Exception ex) { Trace.WriteLine($"[debug] service tunnel teardown: {ex.Message}"); }
            _serviceSession = null;
        }

        // Raised off the UI thread by the service's receive loop. Tagged with the service id so the
        // two processes stay apart in the one transcript.
        private void OnServiceEntryReceived(ConsoleEntry entry) =>
            Dispatcher.UIThread.Post(() => Append(entry with { Source = _attachedServiceId }));

        private void OnServiceDisconnected(string? reason) => Dispatcher.UIThread.Post(() =>
        {
            var id = _attachedServiceId;
            IsServiceAttached = false;

            // A service that exits is exactly what this console is here to show, so the reason is a
            // line in the log rather than a dialog.
            Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                string.Format("statusServiceLogEnded".Localized(), id,
                    reason ?? "statusServiceLogEndedQuietly".Localized()), null, id));
        });

        partial void OnNetworkEnabledChanged(bool value) => _ = ApplyNetworkAsync(value);

        /// <summary>
        /// Turns request timings on or off on the attached console. Nothing to apply while detached —
        /// the switch is read again on the next attach.
        /// </summary>
        private async Task ApplyNetworkAsync(bool enabled)
        {
            var console = _console;
            if (console is null)
                return;

            try
            {
                await console.SetNetworkEnabledAsync(enabled);
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Debug,
                    (enabled ? "statusNetworkOn" : "statusNetworkOff").Localized(), null, NetworkSource));
            }
            catch (Exception ex)
            {
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusNetworkFailed".Localized(), ex.Message), null, NetworkSource));
            }
        }

        // Raised off the UI thread when a request finishes. A failure or an error status is a red line:
        // those are the ones being looked for when someone turns this on.
        private void OnNetworkRequestCompleted(NetworkRequest request) => Dispatcher.UIThread.Post(() =>
            Append(new ConsoleEntry(
                request.Started,
                request.Failed ? ConsoleLevel.Error : ConsoleLevel.Log,
                request.Summary(),
                null,
                NetworkSource)));

        /// <summary>
        /// GETs a path from a port on the TV's loopback address and writes the answer into the
        /// transcript — the diagnostics endpoint a packaged service publishes for itself, which
        /// otherwise takes a shell on the TV that a retail set does not hand out.
        /// </summary>
        [RelayCommand]
        private async Task QueryEndpoint()
        {
            if (ParsedEndpointPort is not int port || IsQueryingEndpoint)
                return;

            var path = TizenServiceEndpoint.NormalizePath(EndpointPath);
            var source = $"127.0.0.1:{port}";
            IsQueryingEndpoint = true;
            try
            {
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Debug,
                    $"> GET http://{source}{path}", null, source));

                var result = await _installer.QueryServiceEndpointAsync(_tvIp, port, path);

                Append(new ConsoleEntry(DateTimeOffset.Now,
                    result.IsSuccess ? ConsoleLevel.Info : ConsoleLevel.Warning,
                    string.Format("statusServiceEndpointAnswered".Localized(),
                        result.StatusCode, result.ReasonPhrase ?? string.Empty,
                        (int)result.Duration.TotalMilliseconds), null, source));

                if (!string.IsNullOrWhiteSpace(result.Body))
                    Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Log, result.Body, null, source));

                if (result.Masked)
                {
                    Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Debug,
                        "statusServiceEndpointMasked".Localized(), null, source));
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[debug] endpoint query {source}{path} failed: {ex}");
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusServiceEndpointFailed".Localized(), $"{source}{path}", ex.Message),
                    null, source));
            }
            finally
            {
                IsQueryingEndpoint = false;
            }
        }

        [RelayCommand]
        private async Task Evaluate()
        {
            var expression = Expression;
            if (string.IsNullOrWhiteSpace(expression) || _console is null)
                return;

            Expression = string.Empty;

            // Echo the expression so the transcript reads like a session rather than bare answers.
            Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Debug, $"> {expression}", null));
            try
            {
                var result = await _console.EvaluateAsync(expression);
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Info, result, null));
            }
            catch (Exception ex)
            {
                Append(new ConsoleEntry(DateTimeOffset.Now, ConsoleLevel.Error,
                    string.Format("statusDebugEvaluateFailed".Localized(), ex.Message), null));
            }
        }

        // The TV serves the DevTools frontend itself, so the system browser can open it directly —
        // no chrome://inspect, no discovery settings, and it works with whichever Chromium-based
        // browser (Chrome, Edge, Brave, Chromium…) is the default, on Windows, macOS and Linux alike.
        [RelayCommand]
        private async Task OpenInBrowser()
        {
            var target = SelectedTarget;
            if (target is null)
                return;

            try
            {
                Process.Start(new ProcessStartInfo { FileName = target.FrontendUrl.ToString(), UseShellExecute = true });
            }
            catch (Exception ex)
            {
                await _dialogService.ShowMessageAsync("lblDebugConsole".Localized(),
                    string.Format("statusDebugOpenBrowserFailed".Localized(), target.FrontendUrl, ex.Message));
            }
        }

        [RelayCommand]
        private async Task CopyLog(Window? owner)
        {
            if (owner?.Clipboard is null || Rows.Count == 0)
                return;
            await owner.Clipboard.SetTextAsync(Transcript());
        }

        [RelayCommand]
        private async Task SaveLog(Window? owner)
        {
            if (owner is null || Rows.Count == 0)
                return;

            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"tv-console-{_app.TizenId}-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExtension = "txt",
                FileTypeChoices = new[] { new FilePickerFileType("Text") { Patterns = new[] { "*.txt" } } },
            });
            if (file is null)
                return;

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new System.IO.StreamWriter(stream, Encoding.UTF8);
            await writer.WriteAsync(Transcript());
        }

        [RelayCommand]
        private void ClearLog() => Rows.Clear();

        [RelayCommand]
        private void Close() => OnRequestClose?.Invoke();

        private string Transcript()
        {
            var transcript = new StringBuilder();
            transcript.AppendLine($"{_app.DisplayName} ({_app.TizenId}) on {_tvIp}, inspector at 127.0.0.1:{_localPort}");
            transcript.AppendLine();
            foreach (var row in Rows)
                transcript.AppendLine(row.AsTextLine());
            return transcript.ToString();
        }

        private enum ConsoleStatus { Attaching, Attached, Detached }

        private void SetStatus(ConsoleStatus status)
        {
            (StatusText, StatusBrush) = status switch
            {
                ConsoleStatus.Attaching => (string.Format("statusDebugAttaching".Localized(), _app.DisplayName), AttachingBrush),
                ConsoleStatus.Attached => ("statusDebugAttached".Localized(), AttachedBrush),
                _ => ("statusDebugDetached".Localized(), DetachedBrush),
            };
        }
    }

    /// <summary>One console line, shaped for the row template.</summary>
    public sealed class ConsoleRowViewModel
    {
        private readonly ConsoleEntry _entry;

        public ConsoleRowViewModel(ConsoleEntry entry) => _entry = entry;

        public string Clock => _entry.Timestamp.ToString("HH:mm:ss");
        public string Text => _entry.Text;
        public string? Origin => _entry.Origin;
        public bool HasOrigin => !string.IsNullOrEmpty(_entry.Origin);

        /// <summary>Which process this line came from; empty for the app's own console.</summary>
        public string? Source => _entry.Source;
        public bool HasSource => !string.IsNullOrEmpty(_entry.Source);

        // Same level colours as the phone's console, tuned for the dark ground the log sits on.
        public IBrush Brush => _entry.Level switch
        {
            ConsoleLevel.Error => ErrorBrush,
            ConsoleLevel.Warning => WarningBrush,
            ConsoleLevel.Info => InfoBrush,
            ConsoleLevel.Debug => DebugBrush,
            _ => LogBrush,
        };

        public string AsTextLine()
        {
            var level = _entry.Level.ToString().ToUpperInvariant();
            var source = HasSource ? $"[{_entry.Source}] " : string.Empty;
            var origin = HasOrigin ? $"   ({_entry.Origin})" : string.Empty;
            return $"{Clock} {level,-7} {source}{_entry.Text}{origin}";
        }

        private static IBrush ErrorBrush => DesignTheme.Brush("Bad");
        private static IBrush WarningBrush => DesignTheme.Brush("Warn");
        private static IBrush InfoBrush => DesignTheme.Brush("Accent");
        private static IBrush DebugBrush => DesignTheme.Brush("GlassMuted");
        private static IBrush LogBrush => DesignTheme.Brush("GlassInk");
    }
}
