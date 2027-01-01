using Apps2Samsung.Catalog;
using Apps2Samsung.Agent;
using Apps2Samsung.Certificate;
using Apps2Samsung.Install;
using Apps2Samsung.TvStore;
using Apps2Samsung.Models;
using Apps2Samsung.Services;
using Apps2Samsung.Extensions;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Remote;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// The TV toolbox (#635): opening an app by id, and sending a documented service-menu key
    /// combination. The key combinations go over the remote channel, which needs no Developer Mode , 
    /// the point, since the sets this is for (hospitality firmware, a dead or numberless remote) may
    /// have none to switch on.
    /// <para>
    /// The system-app list is the exception: the TV's own menus were never store apps, so no deep link
    /// addresses them, and, it turned out, SDB's launcher refuses them too (#641, then #34). They go
    /// through the debug agent: a small app of ours on the TV that asks the platform directly. The
    /// agent also yields the one honest app list a hospitality set has, hidden flags and all.
    /// </para>
    /// <para>
    /// Its own screen rather than a panel under the remote's keys: these aren't remote buttons, and the
    /// app list is not the installed-apps list (that one goes over SDB, needs Developer Mode, and
    /// reports what is really installed, this one launches by id whether the TV admits to the app or
    /// not).
    /// </para>
    /// </summary>
    public partial class TvToolboxViewModel : ViewModelBase, IAsyncDisposable
    {
        private readonly string _tvIp;

        // The developer channel, where this head has one. Null is a route missing, not a failure: the
        // toolbox is offered for any TV on the network, Developer Mode or not.
        private readonly ISdbEngine? _sdb;

        private SamsungRemoteClient? _remote;

        // How this head puts a .wgt on the TV, certificate, resign, push, so the agent installs
        // like any package. Null where the head can't (no installer wired up); the agent then has to
        // be on the set already.
        private readonly Func<string, Action<string>, Task<bool>>? _installWgt;

        private DebugAgentClient? _agent;

        // The head's certificate flow for this TV (#844): the signing profile an install would use,
        // made (with the Samsung sign-in) when none covers the set yet; null when that was cancelled.
        // What Arm TV-Store hands over. Null where the head has no certificate flow.
        private readonly Func<bool, Action<string>, Task<SigningProfile?>>? _signingProfile;

        // The Package file section's pickers and customization step, from the main window (#979).
        private readonly TvToolboxPackageHooks? _packageHooks;

        // The full list behind the filtered one shown.
        private IReadOnlyList<SamsungRemoteLaunchTarget> _targets = Array.Empty<SamsungRemoteLaunchTarget>();

        // Everything the agent reported installed, behind the filtered AgentApps.
        private IReadOnlyList<DebugAgentApp> _agentApps = Array.Empty<DebugAgentApp>();

        // The ids of the apps in _agentApps that the TV's own app list leaves out.
        private HashSet<string> _unlisted = new(StringComparer.Ordinal);
        // False when the TV's own app list could not be read: then nothing is marked, and the status says so.
        private bool _unlistedKnown;

        /// <summary>Asks before something that cannot be undone (title, question). Set by whoever opens the window.</summary>
        public Func<string, string, Task<bool>>? Confirm { get; set; }

        /// <summary>
        /// After an app the TV's list leaves out is removed, or the TV says it has no record of it:
        /// offers to install it again from the catalog. True when the offer was taken; the window then
        /// closes and whoever opened it runs the install. Set by whoever opens the window; without it
        /// nothing is offered.
        /// </summary>
        public Func<DebugAgentApp, UnlistedRemoval, Task<bool>>? OfferReinstall { get; set; }

        public string TvLabel { get; }

        /// <summary>The combinations this channel can deliver, as buttons.</summary>
        public IReadOnlyList<ToolboxSequence> Sequences { get; }

        /// <summary>
        /// The combinations that start from standby. No button can reach them, a sleeping set serves
        /// nothing, so they are printed with <see cref="StandbySteps"/> for the physical remote (#639).
        /// </summary>
        public IReadOnlyList<ToolboxSequence> StandbySequences { get; }

        /// <summary>How to enter one of <see cref="StandbySequences"/> by hand, in order.</summary>
        public IReadOnlyList<string> StandbySteps { get; }

        /// <summary>What the filter box currently leaves visible.</summary>
        public ObservableCollection<ToolboxApp> Apps { get; } = new();

        /// <summary>
        /// The built-in apps a hospitality set hides, the hotel menu above all (#641). Fixed, not
        /// filtered: it is a short list of ids to try in order, not something to search.
        /// </summary>
        public IReadOnlyList<SamsungSystemAppRow> SystemApps { get; } =
            SamsungSystemApps.Rows(key => key.Localized());

        /// <summary>What the agent-app filter currently leaves visible.</summary>
        public ObservableCollection<ToolboxAgentApp> AgentApps { get; } = new();

        /// <summary>Whether this head has a developer channel to reach the agent over at all.</summary>
        public bool HasSdb => _sdb is not null;

        [ObservableProperty]
        private bool isAgentAttached;

        /// <summary>The agent's own status line, separate from the channel's.</summary>
        [ObservableProperty]
        private string agentStatus = string.Empty;

        /// <summary>The install-leftovers card's own status line.</summary>
        [ObservableProperty]
        private string stagingStatus = string.Empty;

        /// <summary>The staging folder's contents as the agent last listed them.</summary>
        public ObservableCollection<ToolboxStagedFile> StagedFiles { get; } = new();

        /// <summary>Whether there is anything a clear would delete, what enables the Clear button.</summary>
        [ObservableProperty]
        private bool hasStagedPackages;

        [ObservableProperty]
        private string agentFilter = string.Empty;

        /// <summary>Show only the apps the platform flags as hidden, the set the launcher won't.</summary>
        [ObservableProperty]
        private bool agentHiddenOnly;

        /// <summary>Show only the apps the platform reports that the TV's own app list leaves out.</summary>
        [ObservableProperty]
        private bool agentUnlistedOnly;

        /// <summary>An expression to run inside the agent, for what isn't a button yet.</summary>
        [ObservableProperty]
        private string agentExpression = string.Empty;

        [ObservableProperty]
        private string agentExpressionResult = string.Empty;

        [ObservableProperty]
        private string statusText = string.Empty;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private bool isConnected;

        [ObservableProperty]
        private string appFilter = string.Empty;

        /// <summary>An id typed by hand, for an app in neither list.</summary>
        [ObservableProperty]
        private string manualAppId = string.Empty;

        /// <summary>Gap between the presses of a combination, in milliseconds.</summary>
        [ObservableProperty]
        private double gapMs = SamsungRemoteSequences.DefaultGapMs;

        /// <summary>Set while the app list is still the catalogue alone (offline, or the TV said nothing).</summary>
        [ObservableProperty]
        private bool isCatalogueOffline;

        /// <summary>
        /// The probe says this is a hospitality set. Worth one line of its own: no Smart Hub means no
        /// app store, which is the single most confusing thing about these TVs, the apps aren't
        /// hidden, there is no store to hide them in (#639).
        /// </summary>
        [ObservableProperty]
        private bool isHospitality;

        // From the probe: an ordinary set with Smart Hub. Shows the consumer notice, and vouches for
        // the app-status endpoint so a 404 can be reported as "not on this TV".
        [ObservableProperty]
        private bool isConsumer;

        /// <summary>
        /// The one tool card that is open (#1041); null, all closed, is how the window opens, so
        /// every tool is in view as a row instead of the app list filling the screen.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsAppsOpen), nameof(IsSystemAppsOpen),
            nameof(IsPackageOpen), nameof(IsStagingOpen), nameof(IsSequencesOpen), nameof(IsStandbyOpen))]
        private string? openSection;

        public bool IsAppsOpen => OpenSection == "Apps";
        public bool IsSystemAppsOpen => OpenSection == "SystemApps";
        public bool IsPackageOpen => OpenSection == "Package";
        public bool IsStagingOpen => OpenSection == "Staging";
        public bool IsSequencesOpen => OpenSection == "Sequences";
        public bool IsStandbyOpen => OpenSection == "Standby";

        /// <summary>Opens a tool card, closing the one that was open; the open one's header closes it.</summary>
        [RelayCommand]
        private void ToggleSection(string? name) => OpenSection = OpenSection == name ? null : name;

        /// <summary>
        /// Open an app shows the agent's list (everything really installed) instead of the known
        /// apps. Only reachable while the agent is attached; attaching switches to it.
        /// </summary>
        [ObservableProperty]
        private bool showAgentApps;

        public event Action? OnRequestClose;

        public TvToolboxViewModel(
            string tvIp, string tvLabel, ISdbEngine? sdb = null, Func<string, Action<string>, Task<bool>>? installWgt = null,
            Func<bool, Action<string>, Task<SigningProfile?>>? signingProfile = null,
            TvToolboxPackageHooks? packageHooks = null)
        {
            _tvIp = tvIp;
            TvLabel = tvLabel;
            _sdb = sdb;
            _installWgt = installWgt;
            _signingProfile = signingProfile;
            _packageHooks = packageHooks;
            Sequences = SamsungRemoteSequences.Sendable.Select(s => new ToolboxSequence(s)).ToList();
            StandbySequences = SamsungRemoteSequences.StandbyOnly.Select(s => new ToolboxSequence(s)).ToList();
            StandbySteps = SamsungRemoteSequences.StandbyStepKeys.Select(k => k.Localized()).ToList();
        }

        [RelayCommand]
        private void Close() => OnRequestClose?.Invoke();

        /// <summary>
        /// Fills the app list and opens the channel. The list comes first and doesn't wait for the TV:
        /// it is the community catalogue, which is what makes an app the launcher hides reachable, and
        /// it renders even while the set is still being woken.
        /// </summary>
        [RelayCommand]
        private async Task Load()
        {
            IsBusy = true;
            try
            {
                await LoadAppsAsync();
                await ConnectAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadAppsAsync()
        {
            _targets = await SamsungRemoteApps.CatalogueTargetsAsync();
            IsCatalogueOffline = SamsungTvAppCatalog.IsOffline;
            ApplyFilter();
        }

        private async Task ConnectAsync()
        {
            var progress = new Progress<string>(key => StatusText = key.Localized());
            var session = await RemoteSession.ConnectAsync(_tvIp, RemoteStore.Credentials.Instance, progress);

            // Read off the probe, which happens even on the runs that then fail to open the channel , 
            // a refused pairing still told us what kind of set this is.
            IsHospitality = session.Capability.Supported && session.Capability.IsHospitality;
            IsConsumer = session.Capability.Supported && session.Capability.IsConsumer;

            if (!session.Connected)
            {
                StatusText = RemoteStore.StatusKeyFor(session.Outcome).Localized();
                return;
            }

            _remote = session.Client;
            IsConnected = true;
            StatusText = "lblRemoteConnected".Localized();

            // Older sets answer "what have you got installed?"; Tizen dropped the query around 2020 and
            // most current firmware simply never replies, so this enriches the list rather than filling
            // it, and it runs after the list is already on screen.
            _ = AskTheTvAsync(session.Client!);
        }

        private async Task AskTheTvAsync(SamsungRemoteClient client)
        {
            var reported = await SamsungRemoteApps.ListInstalledAsync(client);
            if (reported.Count == 0 || !ReferenceEquals(client, _remote))
                return;

            _targets = SamsungRemoteApps.Merge(await SamsungTvAppCatalog.GetAsync(), reported);
            ApplyFilter();
        }

        partial void OnAppFilterChanged(string value) => ApplyFilter();

        private void ApplyFilter()
        {
            var filter = AppFilter?.Trim() ?? string.Empty;
            var matches = string.IsNullOrEmpty(filter)
                ? _targets
                : _targets.Where(t =>
                    t.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                    t.AppId.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

            Apps.Clear();
            foreach (var target in matches)
                Apps.Add(new ToolboxApp(target));

            // Icons arrive from Samsung's CDN one at a time; the list is usable meanwhile.
            _ = LoadIconsAsync(Apps.ToList());
        }

        private static async Task LoadIconsAsync(IReadOnlyList<ToolboxApp> apps)
        {
            foreach (var app in apps)
                await app.LoadIconAsync();
        }

        [RelayCommand]
        private Task LaunchApp(ToolboxApp? app) =>
            app is null ? Task.CompletedTask : LaunchAsync(app.Target);

        // Through the agent where it is attached: that is the route that reaches these. Without it
        // the SDB attempt still runs, so the user sees the TV's own refusal rather than a toast.
        [RelayCommand]
        private Task LaunchSystemApp(SamsungSystemAppRow? row) =>
            row is null ? Task.CompletedTask
            : _agent is not null ? LaunchViaAgentAsync(row.AppId, row.Name, control: false)
            : LaunchAsync(row.Target);

        [RelayCommand]
        private Task LaunchManual()
        {
            var id = ManualAppId?.Trim();
            if (string.IsNullOrEmpty(id))
                return Task.CompletedTask;

            // No name to go with it, so the DIAL attempt is out; the other two paths take an id.
            return LaunchAsync(new SamsungRemoteLaunchTarget(id, id, IconUrl: null, AppType: 0, ReportedByTv: false));
        }

        /// <summary>
        /// <c>0 execute &lt;id&gt;</c> over SDB, the platform launcher rather than Smart Hub's, with the
        /// TV's reply shown as it came. For a service or an id <c>was_execute</c> answers [400] to.
        /// </summary>
        [RelayCommand]
        private async Task ExecuteManual()
        {
            var id = ManualAppId?.Trim();
            if (string.IsNullOrEmpty(id))
                return;

            if (_sdb is null)
            {
                StatusText = "lblToolboxExecuteNeedsSdb".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                StatusText = string.Format("lblToolboxExecuteSending".Localized(), id);
                var result = await _sdb.ExecuteAsync(_tvIp, id);
                var reply = (result.ExitCode == 0 ? result.Output : (string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error)).Trim();
                StatusText = result.ExitCode != 0
                    ? string.Format("lblToolboxExecuteFailed".Localized(), id, reply)
                    : reply.Length == 0
                        ? string.Format("lblToolboxExecuteNoAnswer".Localized(), id)
                        : string.Format("lblToolboxExecuteReply".Localized(), id, reply.Replace("\r", string.Empty).Replace("\n", " | "));
            }
            catch (Exception ex)
            {
                StatusText = string.Format("lblToolboxExecuteFailed".Localized(), id, ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LaunchAsync(SamsungRemoteLaunchTarget target)
        {
            var remote = _remote;

            // A system app is launched over SDB, which is a different channel entirely, so an
            // unpaired set only blocks the launches that actually need the remote one.
            if (remote is null && _sdb is null)
            {
                StatusText = "lblRemoteNotConnected".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                StatusText = string.Format("lblToolboxLaunching".Localized(), target.Name);
                var result = await SamsungRemoteApps.LaunchAsync(remote, _tvIp, target, _sdb, trustNotInstalled: IsConsumer);

                StatusText = result switch
                {
                    { Succeeded: true, Verified: true } => string.Format("lblToolboxLaunched".Localized(), target.Name),
                    // The message went out and the set never says what became of it, common firmware
                    // behaviour, and not something to dress up as a confirmed launch.
                    { Succeeded: true } => string.Format("lblToolboxLaunchSent".Localized(), target.Name),
                    // The launcher's own verdicts, in its words: no route below it can do better.
                    { NotInstalled: true } => string.Format("lblToolboxLaunchNotInstalled".Localized(), target.Name),
                    { NotASmartHubApp: true } => string.Format("lblToolboxLaunchNotSmartHub".Localized(), target.Name, result.TvReply),
                    { TvReply: not null } => string.Format("lblToolboxLaunchRefused".Localized(), target.Name, result.TvReply),
                    _ => string.Format("lblToolboxLaunchFailed".Localized(), target.Name),
                };

                IsConnected = remote?.IsConnected == true;
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ---------------------------------------------------------------------------------------
        // Install leftovers, through the agent (sdbd's own "0 rmfile" deletes nothing on retail firmware)
        // ---------------------------------------------------------------------------------------

        /// <summary>Reads the staging folder again. Read-only; the list and the status line follow.</summary>
        [RelayCommand]
        private async Task RefreshStaging()
        {
            var agent = _agent;
            if (agent is null)
            {
                StagingStatus = "lblToolboxStagingNeedsAgent".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                await RefreshStagingCoreAsync(agent);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task RefreshStagingCoreAsync(DebugAgentClient agent)
        {
            if (!agent.SupportsStaging)
            {
                StagedFiles.Clear();
                HasStagedPackages = false;
                StagingStatus = string.Format("lblToolboxStagingAgentTooOld".Localized(), agent.AgentVersion, DebugAgentClient.StagingSince);
                return;
            }

            try
            {
                StagingStatus = "lblToolboxStagingListing".Localized();
                var listing = await LoadStagedFilesAsync(agent);
                var packages = listing.Packages.ToList();
                StagingStatus = listing.Errors.Count > 0 && listing.Files.Count == 0
                    ? string.Format("lblToolboxStagingFailed".Localized(), string.Join("; ", listing.Errors))
                    : packages.Count == 0
                        ? "lblToolboxStagingEmpty".Localized()
                        : string.Format("lblToolboxStagingSummary".Localized(), packages.Count, InstalledApp.FormatSize(listing.PackageBytes));
            }
            catch (Exception ex)
            {
                StagingStatus = string.Format("lblToolboxStagingFailed".Localized(), ex.Message);
            }
        }

        private async Task<DebugAgentStaging> LoadStagedFilesAsync(DebugAgentClient agent)
        {
            var listing = await agent.ListStagingAsync();
            var kept = "lblToolboxStagingKept".Localized();
            StagedFiles.Clear();
            foreach (var file in listing.Files)
                StagedFiles.Add(new ToolboxStagedFile(file, kept, agent.SupportsStagedDelete));
            HasStagedPackages = listing.Packages.Any();
            return listing;
        }

        /// <summary>
        /// Deletes the package files in the TV's staging folder, where every package this app ever
        /// pushed is still sitting. On request only: nothing in the install flow calls this.
        /// </summary>
        [RelayCommand]
        private async Task ClearStaging()
        {
            var agent = _agent;
            if (agent is null)
            {
                StagingStatus = "lblToolboxStagingNeedsAgent".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                StagingStatus = "lblToolboxStagingClearing".Localized();
                var result = await agent.ClearStagingAsync();
                var status = result.Failed.Count == 0
                    ? string.Format("lblToolboxStagingCleared".Localized(), result.Deleted.Count, InstalledApp.FormatSize(result.FreedBytes))
                    : string.Format("lblToolboxStagingPartial".Localized(), result.Deleted.Count, result.Failed.Count, string.Join("; ", result.Failed));

                // Show what is left, but keep the verdict: the clear is the news here, not the listing.
                try { await LoadStagedFilesAsync(agent); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[toolbox] staging re-list after clear: {ex.Message}"); }
                StagingStatus = status;
            }
            catch (Exception ex)
            {
                StagingStatus = string.Format("lblToolboxStagingFailed".Localized(), ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Deletes one staged file, package or not: the row's ✕. A clear only takes packages, so a
        /// .zip or an .xml another tool left behind can only go this way (#681).
        /// </summary>
        [RelayCommand]
        private async Task DeleteStagedFile(ToolboxStagedFile? file)
        {
            var agent = _agent;
            if (agent is null)
            {
                StagingStatus = "lblToolboxStagingNeedsAgent".Localized();
                return;
            }

            if (file is null || IsBusy)
                return;

            IsBusy = true;
            try
            {
                StagingStatus = string.Format("lblToolboxStagingDeleting".Localized(), file.Name);
                await agent.DeleteStagedFileAsync(file.File);
                var status = string.Format("lblToolboxStagingDeleted".Localized(), file.Name, InstalledApp.FormatSize(file.File.Size));

                try { await LoadStagedFilesAsync(agent); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[toolbox] staging re-list after delete: {ex.Message}"); }
                StagingStatus = status;
            }
            catch (Exception ex)
            {
                StagingStatus = string.Format("lblToolboxStagingDeleteFailed".Localized(), file.Name, ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ---------------------------------------------------------------------------------------
        // Package file (#979), then the debug agent (#34)
        // ---------------------------------------------------------------------------------------

        [ObservableProperty]
        private string packageStatus = string.Empty;

        /// <summary>
        /// Sign a package… (#979): a .wgt/.tpk from disk, signed with the certificate that covers this
        /// TV (made first when none does, the same sheet as an install) and saved where the user
        /// says, without installing it. For tools that install another way. The input is never changed.
        /// </summary>
        [RelayCommand]
        private async Task SignPackage()
        {
            if (_packageHooks is null || _signingProfile is null || IsBusy)
                return;
            if (_sdb is null)
            {
                PackageStatus = "lblToolboxAgentNeedsSdb".Localized();
                return;
            }

            var input = await _packageHooks.PickPackage();
            if (string.IsNullOrWhiteSpace(input))
                return;
            if (!PackageSigner.IsPackage(input))
            {
                PackageStatus = "statusChooseWgt".Localized();
                return;
            }
            var output = await _packageHooks.PickSavePath(PackageSigner.SuggestedOutputName(input));
            if (string.IsNullOrWhiteSpace(output))
                return;

            IsBusy = true;
            try
            {
                // Partner when the package needs it, as an install would; the status says so.
                var needsPartner = Apps2Samsung.Packaging.WgtPrivileges.RequiresPartner(input);
                PackageStatus = "lblToolboxTvStoreCertificate".Localized();
                // Null comes with the reason already in the status (the DUID that could not be read,
                // or no certificate): "no certificate" over it hid the developer connection as the cause.
                var profile = await _signingProfile(needsPartner, message => PackageStatus = message);
                if (profile is null)
                    return;

                PackageStatus = string.Format("lblToolboxPackageSigning".Localized(), System.IO.Path.GetFileName(input));
                var signed = await PackageSigner.SignCopyAsync(_sdb, input, output, profile,
                    line => PackageStatus = Apps2Samsung.Localization.ProgressText.Localize(line, k => k.Localized()));
                PackageStatus = string.Format("lblToolboxPackageSigned".Localized(), System.IO.Path.GetFileName(input), TvLabel, signed.Path);
            }
            catch (CertificateNotYetValidException ex)
            {
                PackageStatus = ex.Message;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[toolbox] sign package failed: {ex}");
                PackageStatus = string.Format("lblToolboxPackageSignFailed".Localized(), ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Installs the agent if the TV doesn't list it, starts it in debug mode, attaches, and reads
        /// the platform and the app list. Every step reports into <see cref="AgentStatus"/>.
        /// </summary>
        [RelayCommand]
        private async Task AttachAgent()
        {
            if (_sdb is null)
            {
                AgentStatus = "lblToolboxAgentNeedsSdb".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                await DetachAgentCoreAsync();

                var progress = new Progress<string>(key => AgentStatus = key.Localized());
                var agent = await DebugAgentClient.AttachCurrentAsync(
                    _sdb, _tvIp, _installWgt, message => AgentStatus = message, progress);
                agent.Disconnected += OnAgentDisconnected;
                _agent = agent;

                var platform = await agent.PlatformAsync();
                _agentApps = await agent.ListAppsAsync();
                await FindUnlistedAsync();
                ApplyAgentFilter();

                IsAgentAttached = true;
                ShowAgentApps = true;
                AgentStatus = string.Format("lblToolboxAgentAttached".Localized(),
                    agent.AgentVersion, _agentApps.Count, _agentApps.Count(a => !a.Show), platform.Tizen ?? "?");
                if (_unlisted.Count > 0)
                    AgentStatus += " " + string.Format("lblToolboxAgentUnlistedCount".Localized(), _unlisted.Count);
                else if (!_unlistedKnown)
                    AgentStatus += " " + "lblToolboxAgentUnlistedUnknown".Localized();

                // Read-only, and the one look at the folder that tells whether a clear is worth a click.
                await RefreshStagingCoreAsync(agent);
            }
            catch (DebugAgentInstallException ex)
            {
                System.Diagnostics.Trace.WriteLine($"[toolbox] agent install: {ex.Message}");
                AgentStatus = ex.Key.Localized();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[toolbox] agent attach failed: {ex}");
                AgentStatus = string.Format("lblToolboxAgentFailed".Localized(), ex.Message);
                await DetachAgentCoreAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task DetachAgent()
        {
            await DetachAgentCoreAsync();
            AgentStatus = "lblToolboxAgentDetached".Localized();
        }

        private async Task DetachAgentCoreAsync()
        {
            var agent = _agent;
            _agent = null;
            IsAgentAttached = false;
            ShowAgentApps = false;
            _agentApps = Array.Empty<DebugAgentApp>();
            _unlisted = new HashSet<string>(StringComparer.Ordinal);
            AgentApps.Clear();
            StagedFiles.Clear();
            HasStagedPackages = false;
            StagingStatus = string.Empty;

            if (agent is not null)
            {
                agent.Disconnected -= OnAgentDisconnected;
                await agent.DisposeAsync();
            }
        }

        // Raised off the UI thread by the inspector's receive loop.
        private void OnAgentDisconnected(string? reason) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                if (_agent is null)
                    return;
                await DetachAgentCoreAsync();
                AgentStatus = string.Format("lblToolboxAgentDisconnected".Localized(), reason ?? string.Empty);
            });

        partial void OnAgentFilterChanged(string value) => ApplyAgentFilter();
        partial void OnAgentHiddenOnlyChanged(bool value) => ApplyAgentFilter();
        partial void OnAgentUnlistedOnlyChanged(bool value) => ApplyAgentFilter();

        /// <summary>
        /// Marks the apps the platform reports that the TV's own app list leaves out. Without that
        /// list nothing is marked: an app is only called unlisted against a list that was read.
        /// </summary>
        private async Task FindUnlistedAsync()
        {
            _unlisted = new HashSet<string>(StringComparer.Ordinal);
            _unlistedKnown = false;
            if (_sdb is null)
                return;
            try
            {
                var listed = Apps2Samsung.Sdb.TizenInstalledApps.ParseOrThrow(await _sdb.AppsAsync(_tvIp));
                var unlisted = UnlistedApps.Find(_agentApps, listed);
                UnlistedApps.Log(_tvIp, unlisted);
                _unlisted = new HashSet<string>(unlisted.Select(a => a.Id), StringComparer.Ordinal);
                _unlistedKnown = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[toolbox] the TV's app list could not be read, no app is marked as unlisted: {ex.Message}");
            }
        }

        private void ApplyAgentFilter()
        {
            var filter = AgentFilter?.Trim() ?? string.Empty;
            var matches = _agentApps.Where(a =>
                (!AgentHiddenOnly || !a.Show) &&
                (!AgentUnlistedOnly || _unlisted.Contains(a.Id)) &&
                (string.IsNullOrEmpty(filter) ||
                 a.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                 a.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                 a.PackageId.Contains(filter, StringComparison.OrdinalIgnoreCase)));

            AgentApps.Clear();
            foreach (var app in matches)
                AgentApps.Add(new ToolboxAgentApp(app, "lblToolboxAgentHidden".Localized(),
                    _unlisted.Contains(app.Id) ? "lblToolboxAgentUnlisted".Localized() : string.Empty));
        }

        /// <summary>
        /// Removes an app the TV's app list leaves out, after asking, and says what the platform's own
        /// list shows afterwards: the app list cannot tell, it never had the app.
        /// </summary>
        [RelayCommand]
        private async Task UninstallAgentApp(ToolboxAgentApp? row)
        {
            var agent = _agent;
            if (row is null || !row.IsUnlisted || _sdb is null)
                return;
            if (agent is null)
            {
                StatusText = "lblToolboxAgentNotAttached".Localized();
                return;
            }
            if (IsBusy)
                return;

            var reinstall = false;
            IsBusy = true;
            try
            {
                DebugAgentAppDetails? details = null;
                try { details = await agent.AppDetailsAsync(row.AppId); }
                catch (Exception ex) when (ex is not ObjectDisposedException)
                {
                    System.Diagnostics.Trace.WriteLine($"[toolbox] details of {row.AppId}: {ex.Message}");
                }
                var about = UnlistedApps.Describe(details);
                System.Diagnostics.Trace.WriteLine($"[unlisted] {row.AppId}: {(about.Length > 0 ? about : "no size or place known")}");

                var question = string.Format("statusConfirmUninstallUnlisted".Localized(), row.Name, row.AppId, TvLabel);
                if (about.Length > 0)
                    question += "\n\n" + about;
                if (Confirm is null || !await Confirm("lblUninstallApp".Localized(), question))
                    return;

                StatusText = string.Format("statusRemoving".Localized(), row.Name);
                var result = await UnlistedApps.RemoveAsync(_sdb, _tvIp, row.App, ct => agent.ListAppsAsync(ct));
                StatusText = UnlistedRemovalText(result, row.Name);

                if (result.Outcome == UnlistedRemovalOutcome.Removed)
                {
                    _agentApps = _agentApps.Where(a => !string.Equals(a.Id, row.AppId, StringComparison.Ordinal)).ToList();
                    _unlisted.Remove(row.AppId);
                    ApplyAgentFilter();
                }
                if (UnlistedApps.ReinstallHelps(result) && OfferReinstall is { } offer)
                    reinstall = await offer(row.App, result);
            }
            catch (Exception ex)
            {
                StatusText = string.Format("lblToolboxAgentFailed".Localized(), ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
            // The install runs in the main window, on the same TV, so this window makes way for it.
            if (reinstall)
                OnRequestClose?.Invoke();
        }

        private static string UnlistedRemovalText(UnlistedRemoval result, string name) => result.Outcome switch
        {
            UnlistedRemovalOutcome.Removed => string.Format("lblToolboxUnlistedRemoved".Localized(), name),
            UnlistedRemovalOutcome.Kept => UnlistedApps.KeptMessage(name, result, key => key.Localized()),
            _ => string.Format("lblToolboxUnlistedUnverified".Localized(), name, result.LastReply ?? "lblToolboxUnlistedNoAnswer".Localized()),
        };

        [RelayCommand]
        private Task LaunchAgentApp(ToolboxAgentApp? app) =>
            app is null ? Task.CompletedTask : LaunchViaAgentAsync(app.AppId, app.Name, control: false);

        [RelayCommand]
        private Task LaunchAgentAppControl(ToolboxAgentApp? app) =>
            app is null ? Task.CompletedTask : LaunchViaAgentAsync(app.AppId, app.Name, control: true);

        /// <summary>
        /// One launch through the agent, reported in the platform's own terms: accepted and running,
        /// accepted with no context, refused with the error's name, or the agent gone quiet because
        /// something took the screen.
        /// </summary>
        private async Task LaunchViaAgentAsync(string appId, string name, bool control)
        {
            var agent = _agent;
            if (agent is null)
            {
                StatusText = "lblToolboxAgentNotAttached".Localized();
                return;
            }

            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                // App control goes to an operation the target actually registers, when the probe finds
                // one; `main` is only the guess for a target that registers none of the probed set.
                string? operation = null;
                if (control)
                {
                    StatusText = string.Format("lblToolboxAgentProbing".Localized(), name);
                    operation = (await agent.ProbeAppControlsAsync(appId)).FirstOrDefault();
                }

                StatusText = string.Format("lblToolboxAgentLaunching".Localized(), name);
                var result = control
                    ? await agent.LaunchControlAsync(appId, operation ?? DebugAgentClient.MainOperation)
                    : await agent.LaunchAsync(appId);

                var status = result.State switch
                {
                    DebugAgentLaunchState.Launched => string.Format("lblToolboxAgentLaunched".Localized(), name),
                    DebugAgentLaunchState.LaunchedNoContext => string.Format("lblToolboxAgentLaunchedNoContext".Localized(), name),
                    DebugAgentLaunchState.Refused => string.Format("lblToolboxAgentLaunchRefused".Localized(), name, result.ErrorName, result.ErrorMessage),
                    _ => string.Format("lblToolboxAgentUnresponsive".Localized(), name),
                };
                if (control)
                    status += " " + string.Format("lblToolboxAgentOperationUsed".Localized(), operation ?? DebugAgentClient.MainOperation);

                // A refusal or a launch that went nowhere is the moment to learn what the target does
                // answer to: the operations it registers decide the next attempt.
                if (!control && result.State is DebugAgentLaunchState.Refused or DebugAgentLaunchState.LaunchedNoContext)
                {
                    StatusText = status;
                    var operations = await agent.ProbeAppControlsAsync(appId);
                    status += " " + (operations.Count > 0
                        ? string.Format("lblToolboxAgentOperations".Localized(), name, string.Join(", ", operations.Select(ShortOperation)))
                        : string.Format("lblToolboxAgentOperationsNone".Localized(), name, DebugAgentClient.ProbedOperationCount));
                }

                StatusText = status;
            }
            catch (Exception ex)
            {
                StatusText = string.Format("lblToolboxAgentFailed".Localized(), ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // "http://tizen.org/appcontrol/operation/main" reads as "tizen.org/main" in a status line.
        private static string ShortOperation(string operation) =>
            operation.Replace("http://", string.Empty).Replace("/appcontrol/operation/", "/");

        /// <summary>Runs <see cref="AgentExpression"/> inside the agent and shows what came back, verbatim.</summary>
        [RelayCommand]
        private async Task EvaluateAgent()
        {
            var agent = _agent;
            var expression = AgentExpression?.Trim();
            if (agent is null)
            {
                AgentExpressionResult = "lblToolboxAgentNotAttached".Localized();
                return;
            }
            if (string.IsNullOrEmpty(expression))
                return;

            try
            {
                AgentExpressionResult = await agent.EvaluateAsync(expression);
            }
            catch (Exception ex)
            {
                AgentExpressionResult = ex.Message;
            }
        }

        /// <summary>
        /// Reads the app list of the TV's own installer (127.0.0.1:9013) once per app type, through
        /// the agent, and shows the report where an evaluation's answer goes. Reads only.
        /// </summary>
        [RelayCommand]
        private async Task ProbeInstaller()
        {
            var agent = _agent;
            if (agent is null)
            {
                AgentExpressionResult = "lblToolboxAgentNotAttached".Localized();
                return;
            }

            try
            {
                DebugAgentPlatform? platform = null;
                try { platform = await agent.PlatformAsync(); }
                catch (Exception ex) when (ex is not ObjectDisposedException) { }
                var rows = await InstallerProbe.RunAsync(agent, (done, total) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        AgentExpressionResult = string.Format("lblToolboxInstallerProbeProgress".Localized(), done + 1, total)));
                var report = InstallerProbe.Report(rows, platform);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AgentExpressionResult = report);
            }
            catch (Exception ex)
            {
                AgentExpressionResult = ex.Message;
            }
        }

        /// <summary>
        /// Walks one documented combination through the channel, reporting each press as it goes. What
        /// comes back is delivery, not effect: nothing on this channel says whether the TV acted on the
        /// combination, so the status line says what was sent and leaves the verdict to the screen.
        /// </summary>
        [RelayCommand]
        private async Task SendSequence(ToolboxSequence? row)
        {
            if (row is null)
                return;

            var remote = _remote;
            if (remote is null)
            {
                StatusText = "lblRemoteNotConnected".Localized();
                return;
            }

            // One at a time: a second combination sent on top of a running one would interleave its
            // presses with the first one's, which is not a combination the TV was ever shown.
            if (IsBusy)
                return;

            IsBusy = true;
            try
            {
                var total = row.Sequence.Keys.Count;
                var progress = new Progress<SamsungRemoteKeyDelivery>(d =>
                    StatusText = string.Format("lblToolboxSending".Localized(), row.Name, d.Index + 1, total));

                var result = await SamsungRemoteSequences.SendAsync(
                    remote, row.Sequence, (int)Math.Round(GapMs), progress);

                StatusText = result.Completed
                    ? string.Format("lblToolboxSeqDelivered".Localized(), row.Name, total)
                    : string.Format("lblToolboxSeqStopped".Localized(), row.Name, result.DeliveredCount + 1, total);

                IsConnected = remote.IsConnected;
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await DetachAgentCoreAsync();

            var remote = _remote;
            _remote = null;
            IsConnected = false;
            if (remote is not null)
                await remote.DisposeAsync();
        }
    }

    /// <summary>One row of the sequence list, with the Core sequence's keys spelled out.</summary>
    public sealed class ToolboxSequence
    {
        public ToolboxSequence(SamsungRemoteSequence sequence)
        {
            Sequence = sequence;
            Name = sequence.NameKey.Localized();
            Description = sequence.DescriptionKey.Localized();
            Caveat = sequence.CaveatKey?.Localized() ?? string.Empty;
            // "KEY_MUTE" reads as "MUTE", the label on the physical remote, which is what the manuals
            // that document these combinations print.
            Keys = string.Join(" · ", sequence.Keys.Select(k => k.StartsWith("KEY_", StringComparison.Ordinal) ? k[4..] : k));
        }

        public SamsungRemoteSequence Sequence { get; }
        public string Name { get; }
        public string Description { get; }
        public string Caveat { get; }
        public bool HasCaveat => !string.IsNullOrEmpty(Caveat);
        public string Keys { get; }
    }

    /// <summary>One row of the agent's app list: what the platform reports installed.</summary>
    public sealed class ToolboxAgentApp
    {
        public ToolboxAgentApp(DebugAgentApp app, string hiddenLabel, string unlistedLabel = "")
        {
            App = app;
            HiddenLabel = app.Show ? string.Empty : hiddenLabel;
            UnlistedLabel = unlistedLabel;
        }

        /// <summary>"not in the TV's app list" for an app the platform reports and that list leaves out; empty for the rest.</summary>
        public string UnlistedLabel { get; }
        public bool IsUnlisted => UnlistedLabel.Length > 0;

        public DebugAgentApp App { get; }
        public string Name => App.DisplayName;
        public string AppId => App.Id;
        public string Version => App.Version;
        public bool IsHidden => !App.Show;

        /// <summary>"hidden" for an app the platform's launcher does not show; empty for the rest.</summary>
        public string HiddenLabel { get; }
    }

    /// <summary>One file in the TV's install staging folder, as the agent listed it.</summary>
    public sealed class ToolboxStagedFile
    {
        public ToolboxStagedFile(DebugAgentStagedFile file, string keptLabel, bool canDelete)
        {
            File = file;
            CanDelete = canDelete;
            var detail = InstalledApp.FormatSize(file.Size);
            if (file.Modified is { } modified)
                detail += $" · {modified.LocalDateTime:g}";
            // A file a clear leaves alone (not a package) says so, so the list and the count agree.
            if (!file.IsPackage)
                detail += $" · {keptLabel}";
            Detail = detail;
        }

        public DebugAgentStagedFile File { get; }
        public string Name => File.Name;
        public bool IsPackage => File.IsPackage;
        public string Detail { get; }

        /// <summary>Whether the agent on the TV can delete this one file (v0.5.0 and later).</summary>
        public bool CanDelete { get; }
    }

    /// <summary>One row of the app list.</summary>
    public sealed partial class ToolboxApp : ObservableObject
    {
        // The icons are store URLs on Samsung's CDN, shared between rows and between openings of the
        // window, so fetch each one once per run.
        private static readonly System.Net.Http.HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(8) };
        private static readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap?> IconCache = new();

        public ToolboxApp(SamsungRemoteLaunchTarget target)
        {
            Target = target;
            Origin = target.ReportedByTv ? "lblToolboxOnTv".Localized() : string.Empty;
        }

        public SamsungRemoteLaunchTarget Target { get; }
        public string Name => Target.Name;
        public string AppId => Target.AppId;

        [ObservableProperty]
        private Avalonia.Media.Imaging.Bitmap? iconBitmap;

        /// <summary>"On this TV" for an app the set itself listed; empty for the rest.</summary>
        public string Origin { get; }
        public bool HasOrigin => !string.IsNullOrEmpty(Origin);

        /// <summary>Best-effort: a row whose icon can't be fetched simply shows none.</summary>
        public async Task LoadIconAsync()
        {
            var url = Target.IconUrl;
            if (string.IsNullOrEmpty(url) || IconBitmap is not null)
                return;

            if (IconCache.TryGetValue(url, out var cached))
            {
                IconBitmap = cached;
                return;
            }

            try
            {
                var bytes = await IconHttp.GetByteArrayAsync(url);
                using var stream = new System.IO.MemoryStream(bytes);
                var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                IconCache[url] = bitmap;
                IconBitmap = bitmap;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[toolbox] could not load the icon for {Name}: {ex.Message}");
                IconCache[url] = null;
            }
        }
    }
}
