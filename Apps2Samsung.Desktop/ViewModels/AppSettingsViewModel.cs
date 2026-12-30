using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Apps2Samsung.Helpers;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Helpers.Tizen.Certificate;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Apps2Samsung.Extensions;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// App-wide settings that apply regardless of which app is being installed
    /// (language, signing certificate, local network interface, GitHub token,
    /// install options, dark mode, diagnostics). App-specific settings live in
    /// their own <see cref="IAppSettingsProvider"/> sections.
    /// </summary>
    public partial class AppSettingsViewModel : ViewModelBase, IDisposable
    {
        private readonly ILocalizationService _localizationService;
        private readonly IDialogService _dialogService;
        private readonly CertificateHelper _certificateHelper;
        private readonly INetworkService _networkService;
        private readonly IThemeService _themeService;

        [ObservableProperty]
        private LanguageOption? selectedLanguage;

        [ObservableProperty]
        private ExistingCertificates? selectedCertificateObject;

        [ObservableProperty]
        private string selectedCertificate = string.Empty;

        [ObservableProperty]
        private string localIP = string.Empty;

        [ObservableProperty]
        private bool tryOverwrite;

        [ObservableProperty]
        private bool deletePreviousInstall;

        [ObservableProperty]
        private bool forceSamsungLogin;

        // Automatic / Public / Partner, the same choice as the phone (Core CertificatePreference).
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CertificateAutomatic), nameof(CertificatePublic), nameof(CertificatePartner))]
        private string certificatePreference = Apps2Samsung.Certificate.CertificatePreference.Automatic;

        // One per segment of the switch (RadioButtons bind a bool each).
        public bool CertificateAutomatic
        {
            get => CertificatePreference == Apps2Samsung.Certificate.CertificatePreference.Automatic;
            set { if (value) CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Automatic; }
        }
        public bool CertificatePublic
        {
            get => CertificatePreference == Apps2Samsung.Certificate.CertificatePreference.Public;
            set { if (value) CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Public; }
        }
        public bool CertificatePartner
        {
            get => CertificatePreference == Apps2Samsung.Certificate.CertificatePreference.Partner;
            set { if (value) CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Partner; }
        }

        // Public and Partner are Samsung's names for the two levels, not translated (as on the phone).
        // The two levels are shown through the same keys as the certificate sheet's level pill, not
        // the stored preference values (which are the English words, whatever the language).
        public string LblCertificatePublic => _localizationService.GetString("certLevelPublic");
        public string LblCertificatePartner => _localizationService.GetString("certLevelPartner");

        // Samsung / Tizen (#988): the two rows above the level switch, the same choice as the phone
        // (Core CertificateKind). The status line under them says what is in the store for the choice.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CertificateSamsung), nameof(CertificateTizen))]
        private string certificateKind = Apps2Samsung.Certificate.CertificateKind.Samsung;

        public bool CertificateSamsung => !Apps2Samsung.Certificate.CertificateKind.IsTizen(CertificateKind);
        public bool CertificateTizen => Apps2Samsung.Certificate.CertificateKind.IsTizen(CertificateKind);

        [RelayCommand]
        private void SelectCertificateKind(string kind) =>
            CertificateKind = Apps2Samsung.Certificate.CertificateKind.Normalize(kind);

        [ObservableProperty]
        private string certificateStatusText = string.Empty;

        public string LblCertificateSamsung => _localizationService.GetString("lblCertificateSamsung");
        public string HintCertificateSamsung => _localizationService.GetString("hintCertificateSamsung");
        public string LblCertificateTizen => _localizationService.GetString("lblCertificateTizen");
        public string HintCertificateTizen => _localizationService.GetString("hintCertificateTizen");
        public string LblCertificateLevel => _localizationService.GetString("lblCertificateLevel");

        /// <summary>
        /// What the store holds for the chosen certificate and level: the Samsung profile's expiry
        /// and the TVs it covers, or the Tizen profile's expiry; "none yet" otherwise. Read again
        /// after every change of the choice and after Prepare the certificate now.
        /// </summary>
        public void RefreshCertificateStatus()
        {
            try
            {
                var store = AppSettings.CertificatePath;
                var requirePartner = AppSettings.Default.RequiresPartnerSigning;
                string text;
                if (CertificateTizen)
                {
                    var level = Apps2Samsung.Certificate.CertificateKind.TizenLevel(CertificatePreference, requirePartner);
                    var dir = Apps2Samsung.Certificate.TizenProfileStore.ProfileDir(store, level);
                    var until = Apps2Samsung.Certificate.TizenProfileStore.HasProfile(store, level)
                        ? Apps2Samsung.Certificate.CertificateProvisioningService.AuthorValidUntil(dir)
                        : null;
                    text = until is { } u
                        ? string.Format(_localizationService.GetString("certStatusTizen"), level, u.ToString("d"))
                        : string.Format(_localizationService.GetString("certStatusTizenNone"), level);
                }
                else
                {
                    var level = Apps2Samsung.Certificate.CertificatePreference.ResolveLevel(CertificatePreference, requirePartner);
                    var dir = Path.Combine(store, Apps2Samsung.Certificate.CertificateProvisioningService.ProfileName(level));
                    var until = Apps2Samsung.Certificate.CertificateProvisioningService.HasProfile(store, level)
                        ? Apps2Samsung.Certificate.CertificateProvisioningService.AuthorValidUntil(dir)
                        : null;
                    text = until is { } u
                        ? string.Format(_localizationService.GetString("certStatusSamsung"), level, u.ToString("d"),
                            Apps2Samsung.Certificate.CertificateProvisioningService.GetCoveredDuids(dir).Count)
                        : string.Format(_localizationService.GetString("certStatusSamsungNone"), level);
                }
                CertificateStatusText = text;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[Settings] Certificate status: {ex.Message}");
                CertificateStatusText = string.Empty;
            }
        }

        [ObservableProperty]
        private bool includeBetaUpdates;

        [ObservableProperty]
        private bool rtlReading;

        [ObservableProperty]
        private bool openAfterInstall;

        [ObservableProperty]
        private bool keepWGTFile;

        // The catalog ⋯ > Show adult (18+) apps (#850). Turning it on first asks "I am 18 or
        // older"; the stored value only changes once that is confirmed, and the switch springs back
        // when it is not. Fires ShowAdultAppsChanged for the main window to refilter the catalog.
        [ObservableProperty]
        private bool showAdultApps;
        private bool _revertingShowAdultApps;
        public event Action? ShowAdultAppsChanged;

        // The catalog ⋯ > Show root apps: on by default, no confirmation (the install asks).
        // Fires ShowRootAppsChanged for the main window to refilter the catalog.
        [ObservableProperty]
        private bool showRootApps;
        public event Action? ShowRootAppsChanged;

        // The catalog ⋯ > Show beta versions (#1191): off by default, no confirmation (the sheet says what a beta is).
        // Fires ShowBetaVersionsChanged for the main window to rebuild its rows.
        [ObservableProperty]
        private bool showBetaVersions;
        public event Action? ShowBetaVersionsChanged;

        // The catalog ⋯ > Show closed-source apps (#1016): on by default, no confirmation.
        // Fires ShowClosedSourceAppsChanged for the main window to refilter the catalog.
        [ObservableProperty]
        private bool showClosedSourceApps;
        public event Action? ShowClosedSourceAppsChanged;

        // Settings > Advanced > Skip Developer Mode checks (#1026): for testing, Install no longer
        // waits for the TV's Developer Mode. Fires SkipDevModeChecksChanged for the main window to
        // re-evaluate Install and the TV card.
        [ObservableProperty]
        private bool skipDevModeChecks;
        public event Action? SkipDevModeChecksChanged;

        // Settings > Advanced > Install apps on the TV's USB drive (#1275), an experiment.
        [ObservableProperty]
        private bool installToUsb;

        /// <summary>
        /// Settings > Installing > Your sources, and the catalog ⋯ > Add a source: the repositories,
        /// releases and file links the user added (<see cref="Apps2Samsung.Catalog.UserSources"/>),
        /// as rows with a Remove button. Fires <see cref="UserSourcesChanged"/> for the main window to
        /// reload the catalog.
        /// </summary>
        public ObservableCollection<UserSourceRow> OwnSources { get; } = new();
        public bool HasOwnSources => OwnSources.Count > 0;
        public event Action? UserSourcesChanged;

        /// <summary>One source as the list shows it: the name, then what it points at.</summary>
        /// <param name="Status">"Signed · verified", "Key changed · apps hidden", "Unverified · not signed" (#1018).</param>
        /// <param name="State">The repository's last load; null for an unverified source or one not loaded yet.</param>
        public sealed record UserSourceRow(Apps2Samsung.Catalog.UserSource Source, string Name, string Detail,
            string Status = "", Apps2Samsung.Catalog.Repositories.RepositoryState? State = null)
        {
            public bool IsOk => State == Apps2Samsung.Catalog.Repositories.RepositoryState.Ok;
            public bool IsStale => State == Apps2Samsung.Catalog.Repositories.RepositoryState.Stale;
            public bool IsBad => State is Apps2Samsung.Catalog.Repositories.RepositoryState.KeyChanged or Apps2Samsung.Catalog.Repositories.RepositoryState.Failed;
            /// <summary>The publisher's key changed: Review opens the new key.</summary>
            public bool CanReview => State == Apps2Samsung.Catalog.Repositories.RepositoryState.KeyChanged;
        }

        [ObservableProperty]
        private bool darkMode;

        [ObservableProperty]
        private string gitHubToken = string.Empty;

        [ObservableProperty]
        private bool showGitHubToken = false;

        [ObservableProperty]
        private string manualDuids = string.Empty;

        [ObservableProperty]
        private NetworkInterfaceOption? selectedNetworkInterface;

        public ObservableCollection<LanguageOption> AvailableLanguages { get; }
        // "Own certificate": "None" first, then the certificates the user added to the certificate
        // folder. The app's generated ones are what the Automatic/Public/Partner switch picks, so
        // they're not in here. The row only shows when there is something to pick.
        public ObservableCollection<ExistingCertificates> AvailableCertificates { get; } = new();

        [ObservableProperty]
        private bool hasOwnCertificates;
        public ObservableCollection<NetworkInterfaceOption> NetworkInterfaces { get; } = new();

        public char GitHubTokenPasswordChar => ShowGitHubToken ? '\0' : '*';

        // Localized labels
        public string LblTabMainSettings => _localizationService.GetString("lblTabMainSettings");
        public string LblMainSettings => _localizationService.GetString("lblMainSettings");
        public string LblLanguage => _localizationService.GetString("lblLanguage");
        public string LblCertificate => _localizationService.GetString("lblCertifcate");
        public string LblLocalIP => _localizationService.GetString("lblLocalIP");
        public string LblTryOverwrite => _localizationService.GetString("lblTryOverwrite");
        public string LblLaunchOnInstall => _localizationService.GetString("lblLaunchOnInstall");
        public string LblRememberIp => _localizationService.GetString("lblRememberIp");
        public string LblDeletePrevious => _localizationService.GetString("lblDeletePrevious");
        public string LblForceLogin => _localizationService.GetString("lblForceSamsungLogin");
        public string LblIncludeBetaUpdates => _localizationService.GetString("lblIncludeBetaUpdates");
        public string LblShowAdultApps => _localizationService.GetString("lblShowAdultApps");
        public string LblShowRootApps => _localizationService.GetString("lblShowRootApps");
        public string LblShowBetaVersions => _localizationService.GetString("lblShowBetaVersions");
        public string LblShowClosedSourceApps => _localizationService.GetString("lblShowClosedSourceApps");
        public string LblUserSources => _localizationService.GetString("lblUserSources");
        public string LblAddSource => _localizationService.GetString("lblAddSource");
        public string LblUserSourcesEmpty => _localizationService.GetString("lblUserSourcesEmpty");
        public string LblRTL => _localizationService.GetString("lblRTL");
        public string LblKeepWGTFile => _localizationService.GetString("lblKeepWGTFile");
        public string LblSettingsHeader => _localizationService.GetString("lblSettings");
        public string LblGitHubToken => _localizationService.GetString("lblGitHubToken");
        public string LblGitHubTokenHint => _localizationService.GetString("lblGitHubTokenHint");
        public string LblManualDuids => _localizationService.GetString("lblManualDuids");
        public string LblManualDuidsHint => _localizationService.GetString("lblManualDuidsHint");
        public string LblSkipDevModeChecks => _localizationService.GetString("lblSkipDevModeChecks");
        public string LblSkipDevModeChecksHint => _localizationService.GetString("hintSkipDevModeChecks");
        public string LblInstallToUsb => _localizationService.GetString("lblInstallToUsb");
        public string LblInstallToUsbHint => _localizationService.GetString("hintInstallToUsb");
        public string LblOpenLogsFolder => _localizationService.GetString("lblOpenLogsFolder");

        public AppSettingsViewModel(
            ILocalizationService localizationService,
            CertificateHelper certificateHelper,
            INetworkService networkService,
            IThemeService themeService,
            IDialogService dialogService)
        {
            _localizationService = localizationService;
            _dialogService = dialogService;
            _certificateHelper = certificateHelper;
            _networkService = networkService;
            _themeService = themeService;

            _localizationService.LanguageChanged += OnLanguageChanged;
            _themeService.ThemeChanged += OnThemeChanged;
            AppSettings.PartnerSigningAutoEnabled += OnPartnerSigningAutoEnabled;
            AppSettings.CertificateKindChanged += OnCertificateKindAutoChanged;
            InitCertificateBackups();
            InitSavedTvs();

            AvailableLanguages = new ObservableCollection<LanguageOption>(
                _localizationService.AvailableLanguages
                    .Select(code => new LanguageOption
                    {
                        Code = code,
                        Name = _localizationService.GetDisplayName(code)
                    })
                    .OrderBy(lang => lang.Name)
            );

            InitializeMainSettings();
            _ = LoadNetworkInterfacesAsync();
            _ = InitializeCertificatesAsync();
        }

        // The installer switched the certificate to Partner for a package that requires it, mirror it
        // onto the switch so this (singleton) view model doesn't keep showing the pre-install value.
        private void OnPartnerSigningAutoEnabled() =>
            Dispatcher.UIThread.Post(() => CertificatePreference = AppSettings.Default.CertificatePreference);

        // The installer switched from Tizen to Samsung after a TV refused the Tizen certificate (#988).
        private void OnCertificateKindAutoChanged() =>
            Dispatcher.UIThread.Post(() => CertificateKind = AppSettings.Default.CertificateKind);

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            RefreshLocalizedProperties();
        }

        private void OnThemeChanged(object? sender, bool isDarkMode)
        {
            DarkMode = isDarkMode;
        }

        private void RefreshLocalizedProperties()
        {
            OnPropertyChanged(nameof(LblTabMainSettings));
            OnPropertyChanged(nameof(LblMainSettings));
            OnPropertyChanged(nameof(LblLanguage));
            OnPropertyChanged(nameof(LblCertificate));
            OnPropertyChanged(nameof(LblCertificatePublic));
            OnPropertyChanged(nameof(LblCertificatePartner));
            OnPropertyChanged(nameof(LblCertificateSamsung));
            OnPropertyChanged(nameof(HintCertificateSamsung));
            OnPropertyChanged(nameof(LblCertificateTizen));
            OnPropertyChanged(nameof(HintCertificateTizen));
            OnPropertyChanged(nameof(LblCertificateLevel));
            RefreshCertificateStatus();
            OnPropertyChanged(nameof(LblLocalIP));
            _ = LoadNetworkInterfacesAsync();   // the "Automatic" entry is a text
            OnPropertyChanged(nameof(LblTryOverwrite));
            OnPropertyChanged(nameof(LblLaunchOnInstall));
            OnPropertyChanged(nameof(LblRememberIp));
            OnPropertyChanged(nameof(LblDeletePrevious));
            OnPropertyChanged(nameof(LblForceLogin));
            OnPropertyChanged(nameof(LblIncludeBetaUpdates));
            OnPropertyChanged(nameof(LblShowAdultApps));
            OnPropertyChanged(nameof(LblShowRootApps));
            OnPropertyChanged(nameof(LblShowBetaVersions));
            OnPropertyChanged(nameof(LblShowClosedSourceApps));
            OnPropertyChanged(nameof(LblUserSources));
            OnPropertyChanged(nameof(LblAddSource));
            OnPropertyChanged(nameof(LblUserSourcesEmpty));
            LoadOwnSources();
            OnPropertyChanged(nameof(LblRTL));
            OnPropertyChanged(nameof(LblKeepWGTFile));
            OnPropertyChanged(nameof(LblSettingsHeader));
            OnPropertyChanged(nameof(LblGitHubToken));
            OnPropertyChanged(nameof(LblGitHubTokenHint));
            OnPropertyChanged(nameof(LblManualDuids));
            OnPropertyChanged(nameof(LblManualDuidsHint));
            OnPropertyChanged(nameof(LblSkipDevModeChecks));
            OnPropertyChanged(nameof(LblSkipDevModeChecksHint));
            OnPropertyChanged(nameof(LblInstallToUsb));
            OnPropertyChanged(nameof(LblInstallToUsbHint));
            OnPropertyChanged(nameof(LblOpenLogsFolder));
        }

        private void InitializeMainSettings()
        {
            // Use current language from LocalizationService or fallback to saved setting
            var currentLangCode = _localizationService.CurrentLanguage ?? AppSettings.Default.Language ?? "en";

            SelectedLanguage = AvailableLanguages
                .FirstOrDefault(lang => string.Equals(lang.Code, currentLangCode, StringComparison.OrdinalIgnoreCase))
                ?? AvailableLanguages.FirstOrDefault();

            DeletePreviousInstall = AppSettings.Default.DeletePreviousInstall;
            ForceSamsungLogin = AppSettings.Default.ForceSamsungLogin;
            CertificatePreference = AppSettings.Default.CertificatePreference;
            CertificateKind = AppSettings.Default.CertificateKind;
            RefreshCertificateStatus();
            IncludeBetaUpdates = AppSettings.Default.IncludeBetaUpdates;
            RtlReading = AppSettings.Default.RTLReading;
            LocalIP = AppSettings.Default.PickedLocalIp;
            TryOverwrite = AppSettings.Default.TryOverwrite;
            OpenAfterInstall = AppSettings.Default.OpenAfterInstall;
            KeepWGTFile = AppSettings.Default.KeepWGTFile;
            ShowAdultApps = AppSettings.Default.ShowAdultApps;
            ShowRootApps = AppSettings.Default.ShowRootApps;
            ShowBetaVersions = AppSettings.Default.ShowBetaVersions;
            ShowClosedSourceApps = AppSettings.Default.ShowClosedSourceApps;
            LoadOwnSources();
            DarkMode = AppSettings.Default.DarkMode;
            GitHubToken = AppSettings.Default.GitHubToken ?? string.Empty;
            ManualDuids = AppSettings.Default.ManualDuids ?? string.Empty;
            SkipDevModeChecks = AppSettings.Default.SkipDevModeChecks;
            InstallToUsb = AppSettings.Default.InstallToUsb;
        }

        /// <summary>The line under the network card choice: this PC's address for the selected TV.</summary>
        [ObservableProperty]
        private string localIpHint = string.Empty;

        [ObservableProperty]
        private bool localIpHintWarn;

        /// <summary>Raised when the list of cards was read again or the user picked an entry: the
        /// main window then works out this PC's address for the selected TV and the line above.</summary>
        public event Action? NetworkCardChoiceChanged;

        /// <summary>The name of the card an address is on, empty when it is on none of the listed ones.</summary>
        public string CardNameOf(string? address) =>
            string.IsNullOrEmpty(address) ? string.Empty
                : NetworkInterfaces.FirstOrDefault(i => i.IpAddress == address)?.Name ?? string.Empty;

        // True while LoadNetworkInterfacesAsync restores the selection: a programmatic pick must
        // not overwrite the card the user chose (see OnSelectedNetworkInterfaceChanged).
        private bool _restoringNetworkInterfaces;

        /// <summary>
        /// Re-reads the network cards and this machine's local IP from them. Called before every
        /// TV scan and when the OS reports an address change: after a sleep the Wi-Fi interface is
        /// torn down and re-created, so the IP picked at startup can describe an interface that no
        /// longer exists, and the TV then looks not ready until a relaunch re-reads it (#922).
        /// </summary>
        public System.Threading.Tasks.Task RefreshNetworkInterfacesAsync() => LoadNetworkInterfacesAsync();

        private async System.Threading.Tasks.Task LoadNetworkInterfacesAsync()
        {
            try
            {
                var interfaces = await _networkService.GetNetworkInterfaceOptionsAsync();

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    // From here on: emptying and refilling the list moves the selection, and none of
                    // that is a pick by the user.
                    _restoringNetworkInterfaces = true;
                    try
                    {
                    NetworkInterfaces.Clear();

                    foreach (var ni in interfaces)
                        NetworkInterfaces.Add(ni);

                    // The first entry is "Automatic": the address this machine reaches each TV from.
                    var automatic = new NetworkInterfaceOption { Label = _localizationService.GetString("lblNetworkCardAutomatic") };
                    NetworkInterfaces.Insert(0, automatic);

                    var choice = Apps2Samsung.Services.NetworkCardChoice.Resolve(
                        AppSettings.Default.LocalIpPicked, AppSettings.Default.SavedNetworkInterfaceName, interfaces);
                    if (AppSettings.Default.LocalIpPicked != choice.Picked)
                    {
                        // A settings file from before the choice existed, now that its card can be read.
                        AppSettings.Default.LocalIpPicked = choice.Picked;
                        if (choice.Picked == false)
                            AppSettings.Default.SavedNetworkInterfaceName = "";
                        AppSettings.Default.Save();
                    }

                    var shown = automatic;
                    if (choice.Picked == true)
                    {
                        shown = choice.Card is null ? null : NetworkInterfaces.FirstOrDefault(i => ReferenceEquals(i, choice.Card));
                        if (shown is null)
                        {
                            // The picked card is gone (unplugged, Wi-Fi off). It stays the choice and wins
                            // again when it is back; until then every TV gets the automatic address.
                            shown = new NetworkInterfaceOption
                            {
                                Name = AppSettings.Default.SavedNetworkInterfaceName,
                                Label = string.Format(_localizationService.GetString("lblNetworkCardGone"), AppSettings.Default.SavedNetworkInterfaceName),
                            };
                            NetworkInterfaces.Add(shown);
                        }
                    }

                    // Before LocalIP below, which raises the change the TV card listens to.
                    AppSettings.Default.PickedLocalIp = choice.Address;
                    SelectedNetworkInterface = shown;
                    LocalIP = choice.Address;
                    }
                    finally
                    {
                        _restoringNetworkInterfaces = false;
                    }
                    NetworkCardChoiceChanged?.Invoke();
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to load network interfaces: {ex}");
            }
        }

        private async System.Threading.Tasks.Task InitializeCertificatesAsync()
        {
            var certificates = _certificateHelper.GetAvailableCertificates(
                AppSettings.CertificatePath, AppSettings.BundledCertificatePath);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var savedCertName = AppSettings.Default.Certificate;
                foreach (var cert in certificates)
                {
                    // "Jelly2Sams (default)" is the "None" entry; the other generated "Jelly2Sams - …"
                    // profiles belong to the switch. The shipped "Jellyfin" certificate (older TVs
                    // get it by themselves) only stays listed while it is the saved pick.
                    if (cert.Name == Constants.AppIdentifiers.Jelly2SamsDefault)
                        cert.DisplayName = _localizationService.GetString("lblOwnCertificateNone");
                    else if (cert.Name.StartsWith(Constants.AppIdentifiers.Jelly2Sams, StringComparison.OrdinalIgnoreCase) ||
                             (cert.Name == Constants.AppIdentifiers.JellyfinAppName && cert.Name != savedCertName))
                        continue;
                    AvailableCertificates.Add(cert);
                }
                HasOwnCertificates = AvailableCertificates.Count > 1;

                var selectedCert = AvailableCertificates.FirstOrDefault(c => c.Name == savedCertName)
                    ?? AvailableCertificates.FirstOrDefault(c => c.Name == Constants.AppIdentifiers.Jelly2SamsDefault);

                if (selectedCert != null)
                    SelectedCertificate = selectedCert.Name;

                AppSettings.Default.ChosenCertificates = selectedCert;
            });
        }


        [ObservableProperty]
        private string backupStatus = string.Empty;

        // Export settings.json + the generated signing certificates to a single .zip the user can copy
        // to another computer or phone (#510). Uses the shared Core BackupService so the archive format
        // matches the mobile head.
        [RelayCommand]
        private async Task ExportBackup()
        {
            try
            {
                var storage = GetActiveStorageProvider();
                if (storage is null)
                    return;

                var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "lblExportBackup".Localized(),
                    SuggestedFileName = "apps2samsung-backup.zip",
                    DefaultExtension = "zip",
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("lblBackupFile".Localized()) { Patterns = new[] { "*.zip" } }
                    }
                });
                if (file is null)
                    return;

                var settingsJson = JsonSerializer.Serialize(AppSettings.Default,
                    new JsonSerializerOptions { WriteIndented = true });

                await using (var stream = await file.OpenWriteAsync())
                    Apps2Samsung.Backup.BackupService.Export(stream, settingsJson, AppSettings.CertificatePath);

                BackupStatus = "statusBackupExported".Localized();
            }
            catch (Exception ex)
            {
                BackupStatus = string.Format("statusExportFailed".Localized(), ex.Message);
                Trace.WriteLine($"[Backup] export failed: {ex}");
            }
        }

        // Import a backup .zip: restore the certificates and merge the settings. Settings take effect on
        // next launch.
        [RelayCommand]
        private async Task ImportBackup()
        {
            try
            {
                var storage = GetActiveStorageProvider();
                if (storage is null)
                    return;

                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "lblImportBackup".Localized(),
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("lblBackupFile".Localized()) { Patterns = new[] { "*.zip" } }
                    }
                });
                var file = files.FirstOrDefault();
                if (file is null)
                    return;

                Apps2Samsung.Backup.BackupImportResult result;
                await using (var stream = await file.OpenReadAsync())
                    result = Apps2Samsung.Backup.BackupService.Import(stream, AppSettings.CertificatePath);

                if (!string.IsNullOrEmpty(result.SettingsJson))
                    MergeImportedSettings(result.SettingsJson!);

                BackupStatus = string.Format("statusImportedDesktop".Localized(), result.CertificateFilesRestored);
            }
            catch (Exception ex)
            {
                BackupStatus = string.Format("statusImportFailed".Localized(), ex.Message);
                Trace.WriteLine($"[Backup] import failed: {ex}");
            }
        }

        // The certificate on its own (#921): no settings in the file, so importing it on another head
        // changes nothing there but the signing profile. Preview first; the import replaces a profile
        // of the same name whole and refuses an expired author certificate (Core CertificateArchive).
        [RelayCommand]
        private async Task ExportCertificate()
        {
            try
            {
                var storage = GetActiveStorageProvider();
                if (storage is null)
                    return;

                if (!Apps2Samsung.Certificate.CertificateProvisioningService.HasProfile(AppSettings.CertificatePath, CertificatePrivilegeLevel.Public)
                    && !Apps2Samsung.Certificate.CertificateProvisioningService.HasProfile(AppSettings.CertificatePath, CertificatePrivilegeLevel.Partner))
                {
                    BackupStatus = "certArchiveNothingToExport".Localized();
                    return;
                }

                var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "certArchiveExportTitle".Localized(),
                    SuggestedFileName = Apps2Samsung.Certificate.CertificateArchive.SuggestedFileName,
                    DefaultExtension = Apps2Samsung.Certificate.CertificateArchive.FileExtension.TrimStart('.'),
                    FileTypeChoices = Views.CertificateArchiveFiles.PickerTypes(key => key.Localized()),
                });
                if (file is null)
                    return;

                await using (var stream = await file.OpenWriteAsync())
                    Apps2Samsung.Certificate.CertificateArchive.Export(stream, AppSettings.CertificatePath);

                BackupStatus = "statusCertificateExported".Localized();
            }
            catch (Exception ex)
            {
                BackupStatus = string.Format("statusCertificateExportFailed".Localized(), ex.Message);
                Trace.WriteLine($"[Backup] certificate export failed: {ex}");
            }
        }

        [RelayCommand]
        private async Task ImportCertificate()
        {
            try
            {
                var storage = GetActiveStorageProvider();
                if (storage is null)
                    return;

                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "certArchiveImportTitle".Localized(),
                    AllowMultiple = false,
                    FileTypeFilter = Views.CertificateArchiveFiles.PickerTypes(key => key.Localized()),
                });
                var file = files.FirstOrDefault();
                if (file is null)
                    return;

                // No TV is selected here, so the preview says nothing about coverage of one.
                var outcome = await Views.CertificateArchiveFiles.ImportWithPreviewAsync(file, tvDuid: null, key => key.Localized(),
                    (title, text) => _dialogService.ShowConfirmationAsync(title, text, "lblImport".Localized(), "lblCancel".Localized()));
                if (outcome is null)
                    return;

                CertificatePreference = AppSettings.Default.CertificatePreference;
                _ = InitializeCertificatesAsync();
                BackupStatus = string.Format("statusCertificateImported".Localized(), outcome.FileCount);
            }
            catch (Exception ex)
            {
                BackupStatus = string.Format("statusCertificateImportFailed".Localized(), ex.Message);
                Trace.WriteLine($"[Backup] certificate import failed: {ex}");
            }
        }

        // Merge the imported settings.json into the current settings.json: imported keys win, and keys the
        // backup doesn't contain (e.g. desktop-only fields absent from a mobile export) keep their current
        // value, so importing never silently resets unrelated settings. Applied on next Load().
        private static void MergeImportedSettings(string importedJson)
        {
            var current = JsonNode.Parse(JsonSerializer.Serialize(AppSettings.Default))?.AsObject() ?? new JsonObject();
            var imported = JsonNode.Parse(importedJson)?.AsObject();
            if (imported is not null)
            {
                foreach (var kv in imported)
                    current[kv.Key] = kv.Value?.DeepClone();
            }

            var dir = Path.GetDirectoryName(AppSettings.FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(AppSettings.FilePath,
                current.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        private static IStorageProvider? GetActiveStorageProvider()
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                return (desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow)?.StorageProvider;

            return null;
        }

        [RelayCommand]
        private void OpenLogsFolder()
        {
            var logFolder = Apps2Samsung.Diagnostics.FileLog.DefaultLogDirectory;
            try
            {
                Directory.CreateDirectory(logFolder);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to create the Logs folder: {ex}");
                return;
            }
            OpenWithShell(logFolder);
        }

        [ObservableProperty]
        private string tvStoreLogStatus = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(GetTvStoreLogCommand))]
        private bool isGettingTvStoreLog;

        /// <summary>
        /// Backup and diagnostics > Get the TV-Store log: TV-Store's own log from the selected TV,
        /// saved next to the debug logs and opened. TV-Store has to be open on the TV.
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanGetTvStoreLog))]
        private async Task GetTvStoreLog()
        {
            var tvIp = AppSettings.Default.TvIp;
            if (string.IsNullOrWhiteSpace(tvIp))
            {
                TvStoreLogStatus = "statusTvStoreLogNoTv".Localized();
                return;
            }

            IsGettingTvStoreLog = true;
            TvStoreLogStatus = string.Format("statusTvStoreLogFetching".Localized(), tvIp);
            try
            {
                var path = await Apps2Samsung.TvStore.TvStoreLog.SaveAsync(tvIp, Apps2Samsung.Diagnostics.FileLog.DefaultLogDirectory);
                TvStoreLogStatus = string.Format("statusTvStoreLogSaved".Localized(), path);
                OpenWithShell(path);
            }
            catch (Apps2Samsung.TvStore.TvStoreLogUnavailableException ex)
            {
                Trace.WriteLine($"[tvstore] {ex.Message}");
                TvStoreLogStatus = string.Format("statusTvStoreLogFailed".Localized(), tvIp, ex.Reason);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"[tvstore] saving TV-Store's log failed: {ex}");
                TvStoreLogStatus = string.Format("statusTvStoreLogFailed".Localized(), tvIp, ex.Message);
            }
            finally
            {
                IsGettingTvStoreLog = false;
            }
        }

        private bool CanGetTvStoreLog() => !IsGettingTvStoreLog;

        [ObservableProperty]
        private string connectionStatus = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(CheckConnectionCommand))]
        private bool isCheckingConnection;

        /// <summary>
        /// Backup and diagnostics > Check connection: whether apps2samsung.com and GitHub answer from
        /// this PC over IPv4 and over IPv6, one line per address and a verdict.
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanCheckConnection))]
        private async Task CheckConnection()
        {
            IsCheckingConnection = true;
            ConnectionStatus = "statusCheckingConnection".Localized();
            try
            {
                var results = await Apps2Samsung.Network.ConnectionCheck.RunAsync();
                ConnectionStatus = string.Join(Environment.NewLine, Apps2Samsung.Network.ConnectionCheck.Report(results, key => key.Localized()));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[connection] the check failed: {ex}");
                ConnectionStatus = ex.Message;
            }
            finally
            {
                IsCheckingConnection = false;
            }
        }

        private bool CanCheckConnection() => !IsCheckingConnection;

        // A folder in the file manager, a file in its default app.
        private static void OpenWithShell(string path)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    Process.Start(new ProcessStartInfo { FileName = "open", Arguments = $"\"{path}\"", UseShellExecute = false });
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                    Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = $"\"{path}\"", UseShellExecute = false });
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Directory.Exists(path))
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{path}\"", UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to open {path}: {ex}");
            }
        }

        partial void OnSelectedNetworkInterfaceChanged(NetworkInterfaceOption? value)
        {
            // While the list is being restored the load sets everything itself; only a pick by the
            // user changes the choice.
            if (value == null || _restoringNetworkInterfaces)
                return;
            // The entry of a picked card that is gone has a name and no address: nothing to change.
            if (value.Name.Length > 0 && value.IpAddress.Length == 0)
                return;

            var automatic = value.Name.Length == 0;
            AppSettings.Default.LocalIpPicked = !automatic;
            AppSettings.Default.SavedNetworkInterfaceName = value.Name;
            AppSettings.Default.PickedLocalIp = value.IpAddress;
            AppSettings.Default.Save();
            LocalIP = value.IpAddress;
            NetworkCardChoiceChanged?.Invoke();
        }

        partial void OnSelectedLanguageChanged(LanguageOption? value)
        {
            if (value is null)
                return;

            AppSettings.Default.Language = value.Code;
            AppSettings.Default.Save();

            // Update the global LocalizationService
            _localizationService.SetLanguage(value.Code);
        }

        partial void OnSelectedCertificateObjectChanged(ExistingCertificates? value)
        {
            if (value != null)
            {
                SelectedCertificate = value.Name;
                AppSettings.Default.Certificate = value.Name;
                AppSettings.Default.Save();
            }
        }

        partial void OnSelectedCertificateChanged(string value)
        {
            AppSettings.Default.Certificate = value;
            AppSettings.Default.Save();

            SelectedCertificateObject = AvailableCertificates.FirstOrDefault(c => c.Name == value);
            AppSettings.Default.ChosenCertificates = SelectedCertificateObject;
        }

        partial void OnTryOverwriteChanged(bool value)
        {
            AppSettings.Default.TryOverwrite = value;
            AppSettings.Default.Save();
        }

        partial void OnForceSamsungLoginChanged(bool value)
        {
            AppSettings.Default.ForceSamsungLogin = value;
            AppSettings.Default.Save();
        }

        partial void OnCertificatePreferenceChanged(string value)
        {
            AppSettings.Default.CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Normalize(value);
            AppSettings.Default.Save();
            RefreshCertificateStatus();
        }

        partial void OnCertificateKindChanged(string value)
        {
            AppSettings.Default.CertificateKind = Apps2Samsung.Certificate.CertificateKind.Normalize(value);
            AppSettings.Default.Save();
            RefreshCertificateStatus();
        }

        partial void OnIncludeBetaUpdatesChanged(bool value)
        {
            AppSettings.Default.IncludeBetaUpdates = value;
            AppSettings.Default.Save();
        }

        partial void OnShowAdultAppsChanged(bool value)
        {
            if (_revertingShowAdultApps || value == AppSettings.Default.ShowAdultApps)
                return;
            if (value)
            {
                _ = ConfirmShowAdultAppsAsync();
                return;
            }
            AppSettings.Default.ShowAdultApps = false;
            AppSettings.Default.Save();
            ShowAdultAppsChanged?.Invoke();
        }

        partial void OnShowBetaVersionsChanged(bool value)
        {
            if (value == AppSettings.Default.ShowBetaVersions)
                return;
            AppSettings.Default.ShowBetaVersions = value;
            AppSettings.Default.Save();
            ShowBetaVersionsChanged?.Invoke();
        }

        partial void OnShowRootAppsChanged(bool value)
        {
            if (value == AppSettings.Default.ShowRootApps)
                return;
            AppSettings.Default.ShowRootApps = value;
            AppSettings.Default.Save();
            ShowRootAppsChanged?.Invoke();
        }

        partial void OnShowClosedSourceAppsChanged(bool value)
        {
            if (value == AppSettings.Default.ShowClosedSourceApps)
                return;
            AppSettings.Default.ShowClosedSourceApps = value;
            AppSettings.Default.Save();
            ShowClosedSourceAppsChanged?.Invoke();
        }

        // Your sources: the stored list as rows. Re-run on a language change, as the category name
        // in the detail line is localized.
        private void LoadOwnSources()
        {
            OwnSources.Clear();
            foreach (var source in Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson))
            {
                var detail = Apps2Samsung.Catalog.UserSources.IsApprovedRepository(source)
                    ? $"{source.Url.Trim()} · {source.RepositoryId}"
                    : Apps2Samsung.Catalog.UserSources.IsFeed(source.Url)
                    ? $"{source.Url.Trim()} · {_localizationService.GetString("lblUserSourceFeed")}"
                    : $"{source.Url.Trim()} · {Apps2Samsung.Catalog.AppCategories.DisplayName(source.Category, _localizationService.GetString)}";
                if (source.Partner)
                    detail += $" · {_localizationService.GetString("certLevelPartner")}";
                var (status, state) = Apps2Samsung.Catalog.CatalogSourceLabels.Status(source, _localizationService.GetString);
                OwnSources.Add(new UserSourceRow(source, Apps2Samsung.Catalog.UserSources.DisplayName(source), detail, status, state));
            }
            OnPropertyChanged(nameof(HasOwnSources));
        }

        private void SaveOwnSources(List<Apps2Samsung.Catalog.UserSource> sources)
        {
            AppSettings.Default.UserSourcesJson = Apps2Samsung.Catalog.UserSources.Serialize(sources);
            AppSettings.Default.Save();
            LoadOwnSources();
            UserSourcesChanged?.Invoke();
        }

        /// <summary>The Add a source form; a source it returns is stored and the catalog reloads.</summary>
        [RelayCommand]
        private async Task AddUserSourceAsync()
        {
            var sources = Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson);
            var added = await _dialogService.ShowAddUserSourceAsync(sources);
            if (added is null)
                return;
            sources.Add(added);
            SaveOwnSources(sources);
        }

        /// <summary>Set by the main window: asks for a pull request and puts its build ready to install (#1192).</summary>
        public Func<Task>? InstallFromPullRequestHandler { get; set; }

        [RelayCommand]
        private async Task InstallFromPullRequestAsync()
        {
            if (InstallFromPullRequestHandler is { } handler)
                await handler();
        }

        /// <summary>A source link (#1066): the Add a source form, filled in with it; stored only when the user adds it.</summary>
        public async Task AddUserSourceFromLinkAsync(string url)
        {
            var sources = Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson);
            var added = await _dialogService.ShowAddUserSourceAsync(sources, url);
            if (added is null)
                return;
            sources.Add(added);
            SaveOwnSources(sources);
        }

        /// <summary>A repository whose key changed (#1018): the new key, to trust or not; trusted, it replaces the stored one.</summary>
        [RelayCommand]
        private async Task ReviewUserSourceAsync(UserSourceRow? row)
        {
            if (row is null)
                return;
            var approved = await _dialogService.ShowReviewRepositoryKeyAsync(row.Source);
            if (approved is null)
                return;
            var sources = Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson);
            var index = sources.FindIndex(s => string.Equals(s.Url.Trim(), row.Source.Url.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return;
            approved.Category = sources[index].Category;
            approved.Partner = sources[index].Partner;
            sources[index] = approved;
            SaveOwnSources(sources);
        }

        [RelayCommand]
        private async Task RemoveUserSourceAsync(UserSourceRow? row)
        {
            if (row is null)
                return;
            var ok = await _dialogService.ShowConfirmationAsync(
                _localizationService.GetString("lblRemoveSourceTitle"),
                string.Format(_localizationService.GetString("lblRemoveSourceBody"), row.Name),
                _localizationService.GetString("lblRemove"),
                _localizationService.GetString("lblCancel"),
                destructive: true);
            if (!ok)
                return;
            var sources = Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson);
            var api = Apps2Samsung.Catalog.UserSources.ApiUrl(row.Source.Url);
            sources.RemoveAll(s => string.Equals(Apps2Samsung.Catalog.UserSources.ApiUrl(s.Url), api, StringComparison.OrdinalIgnoreCase));
            SaveOwnSources(sources);
        }

        // The one-time "I am 18 or older" before adult entries get listed (#850).
        private async Task ConfirmShowAdultAppsAsync()
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                _localizationService.GetString("lblAdultConfirmTitle"),
                _localizationService.GetString("lblAdultConfirmBody"),
                _localizationService.GetString("lblAdultConfirmYes"),
                _localizationService.GetString("keyNo"));
            if (confirmed)
            {
                AppSettings.Default.ShowAdultApps = true;
                AppSettings.Default.Save();
                ShowAdultAppsChanged?.Invoke();
                return;
            }
            _revertingShowAdultApps = true;
            try { ShowAdultApps = false; }
            finally { _revertingShowAdultApps = false; }
        }

        partial void OnDeletePreviousInstallChanged(bool value)
        {
            AppSettings.Default.DeletePreviousInstall = value;
            AppSettings.Default.Save();
        }

        partial void OnRtlReadingChanged(bool value)
        {
            AppSettings.Default.RTLReading = value;
            AppSettings.Default.Save();
        }

        partial void OnOpenAfterInstallChanged(bool value)
        {
            AppSettings.Default.OpenAfterInstall = value;
            AppSettings.Default.Save();
        }

        partial void OnKeepWGTFileChanged(bool value)
        {
            AppSettings.Default.KeepWGTFile = value;
            AppSettings.Default.Save();
        }

        partial void OnDarkModeChanged(bool value)
        {
            _themeService.SetTheme(value);
        }

        partial void OnInstallToUsbChanged(bool value)
        {
            if (value == AppSettings.Default.InstallToUsb)
                return;
            AppSettings.Default.InstallToUsb = value;
            AppSettings.Default.Save();
        }

        partial void OnSkipDevModeChecksChanged(bool value)
        {
            if (value == AppSettings.Default.SkipDevModeChecks)
                return;
            AppSettings.Default.SkipDevModeChecks = value;
            AppSettings.Default.Save();
            SkipDevModeChecksChanged?.Invoke();
        }

        partial void OnManualDuidsChanged(string value)
        {
            AppSettings.Default.ManualDuids = value;
            AppSettings.Default.Save();
        }

        partial void OnGitHubTokenChanged(string value)
        {
            AppSettings.Default.GitHubToken = value;
            AppSettings.Default.Save();
        }

        partial void OnShowGitHubTokenChanged(bool value)
        {
            OnPropertyChanged(nameof(GitHubTokenPasswordChar));
        }

        public void Dispose()
        {
            _localizationService.LanguageChanged -= OnLanguageChanged;
            _themeService.ThemeChanged -= OnThemeChanged;
            AppSettings.PartnerSigningAutoEnabled -= OnPartnerSigningAutoEnabled;
        }
    }
}
