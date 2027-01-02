using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apps2Samsung.Helpers
{
    public class AppSettings : Apps2Samsung.Configuration.IAppConfig
    {
        private const string FileName = "settings.json";

        // Shipped assets and regenerable caches live next to the binary (inside the .app bundle on macOS).
        public static readonly string FolderPath = AppContext.BaseDirectory;

        // User settings live in the per-user OS data directory so they survive app updates that
        // replace the install folder/bundle (e.g. a macOS .dmg reinstall).
        //   Windows: %APPDATA%\Apps2Samsung   macOS/Linux: ~/.config/Apps2Samsung
        public static readonly string DataFolderPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "Apps2Samsung");
        public static readonly string FilePath = Path.Combine(DataFolderPath, FileName);

        // Pre-2.5.1 location: next to the binary. Used once to migrate existing users' settings.
        private static readonly string LegacyFilePath = Path.Combine(FolderPath, FileName);

        // Generated signing certificates live in the per-user data dir so they survive app/bundle
        // updates. A macOS .dmg (or an installer) replaces the whole install folder/bundle; if the
        // author cert lived there it would be wiped, a new one generated, and already-installed apps
        // could no longer be overwritten ("same id, different certificate").
        public static readonly string CertificatePath = Path.Combine(DataFolderPath, "Certificate");
        // Shipped, read-only default certificate(s) that ride along inside the install folder/bundle.
        public static readonly string BundledCertificatePath = Path.Combine(FolderPath, "Assets", "Certificate");

        public static readonly string ProfilePath = Path.Combine(FolderPath, "Assets", "TizenProfile");
        public static readonly string EsbuildPath = Path.Combine(FolderPath, "Assets", "esbuild");

        // Downloaded-package (.wgt) cache. Not inside the install directory on macOS or Linux: writing
        // into the ad-hoc-signed .app bundle breaks signature validation (#498), and a Linux package
        // can be installed read-only, root-owned under /opt, or a squashfs mount in an AppImage, where
        // the download itself would fail (#589). Windows keeps it next to the binary (unchanged).
        public static readonly string DownloadPath =
            Apps2Samsung.Portability.UserPaths.Cache(FolderPath, "Downloads");

        private static AppSettings? _instance;

        // --- Runtime-only cached object (not saved to disk) ---
        [JsonIgnore]
        public ExistingCertificates? ChosenCertificates { get; set; }
        [JsonIgnore]
        public string CustomWgtPath { get; set; } = "";
        // Set per-install from the selected package's manifest cert_level ("partner"); bumps this
        // install to Partner signing even when the global PartnerSigning toggle is off. Runtime-only.
        [JsonIgnore]
        public bool RequiresPartnerSigning { get; set; }
        /// <summary>
        /// Runtime: this machine's address as the selected TV reaches it (the card picked in
        /// Settings, else the network the TV is on). The main window keeps it up to date; the
        /// Jellyfin dev-logs shim is built with it.
        /// </summary>
        [JsonIgnore]
        public string LocalIp { get; set; } = "";

        /// <summary>
        /// Settings, Advanced, the network card: true for one card (its name is
        /// <see cref="SavedNetworkInterfaceName"/>), false for automatic. Null in a settings file
        /// from before the choice existed, until <c>NetworkCardChoice.Resolve</c> can tell.
        /// </summary>
        public bool? LocalIpPicked { get; set; }

        /// <summary>Runtime: the picked card's address now; empty when automatic or while that card is gone.</summary>
        [JsonIgnore]
        public string PickedLocalIp { get; set; } = "";
        [JsonIgnore]
        public string TvIp { get; set; } = "";
        /// <summary>The catalog apps the user starred, ';'-separated, as <c>CatalogFavorites</c> keeps them (#755 favorites).</summary>
        public string FavoriteApps { get; set; } = "";
        /// <summary>How On the TV orders the apps (#888): an <see cref="Apps2Samsung.Sdb.InstalledAppOrder"/> name.</summary>
        public string InstalledAppsOrder { get; set; } = nameof(Apps2Samsung.Sdb.InstalledAppOrder.Size);
        public static AppSettings Default => _instance ??= Load();

        // ----- User-scoped settings -----
        // Empty = no choice made yet → on first run the app auto-detects the OS
        // language (falling back to English) and then persists the result here.
        // Existing installs already have a concrete value, so they're never changed.
        public string Language { get; set; } = "";
        // A certificate the user added themselves (or the shipped "Jellyfin" one) to sign every
        // install with, by folder name. "Jelly2Sams (default)" = none: CertificatePreference decides.
        public string Certificate { get; set; } = Constants.AppIdentifiers.Jelly2SamsDefault;
        public bool DeletePreviousInstall { get; set; } = false;
        public string UserCustomIP { get; set; } = "";

        /// <summary>
        /// Which app's on-screen keyboard the remote types into. Grid walking is only correct for the
        /// app its profile was measured on, so this is stored rather than guessed (see
        /// SamsungRemoteKeyboardProfiles).
        /// </summary>
        public string KeyboardProfileAppId { get; set; } = Remote.SamsungRemoteKeyboardProfiles.DefaultAppId;

        /// <summary>
        /// User profiles for apps we don't ship, keyed by app id, stored as the editable JSON from
        /// SamsungRemoteKeyboardJson. A built-in profile can be overridden by adding its app id here.
        /// </summary>
        public Dictionary<string, string> KeyboardProfiles { get; set; } = new();

        /// <summary>Empty the app's search field before typing: these apps append, so without this a
        /// second search becomes the two queries run together.</summary>
        public bool KeyboardClearBeforeTyping { get; set; } = true;

        /// <summary>Press the app's search cell after typing: typing alone only fills the box and shows
        /// suggestions, it does not search.</summary>
        public bool KeyboardSubmitAfterTyping { get; set; } = true;
        public string SavedNetworkInterfaceName { get; set; } = "";
        public bool ForceSamsungLogin { get; set; } = false;
        // Automatic / Public / Partner, the same choice as the phone (Core CertificatePreference).
        // Partner is only for apps with restricted privileges (e.g. vpnservice); some TVs may reject
        // partner-signed installs, and svdca may not issue Partner certs for individual accounts.
        public string CertificatePreference { get; set; } = Apps2Samsung.Certificate.CertificatePreference.Automatic;
        // Samsung / Tizen (#988), the same choice as the phone (Core CertificateKind): a Tizen
        // certificate is the SDK's, made here with no account and no DUID; some TVs refuse it.
        public string CertificateKind { get; set; } = Apps2Samsung.Certificate.CertificateKind.Samsung;
        // The old on/off toggle, still in settings.json: an older build reads it, and a settings file
        // from before CertificatePreference turns it into Partner here. Only a real change moves the
        // preference, so reading it after CertificatePreference can't turn "Public" into "Automatic".
        public bool PartnerSigning
        {
            get => CertificatePreference == Apps2Samsung.Certificate.CertificatePreference.Partner;
            set
            {
                if (value != PartnerSigning)
                    CertificatePreference = value
                        ? Apps2Samsung.Certificate.CertificatePreference.Partner
                        : Apps2Samsung.Certificate.CertificatePreference.Automatic;
            }
        }
        public bool ShowAllJellyfinVersions { get; set; } = false;
        // Catalog entries flagged adult-only (#850) stay out of the app list until this is on.
        public bool ShowAdultApps { get; set; } = false;
        // Catalog entries flagged root (they gain root on the TV) are listed unless this is turned off.
        public bool ShowRootApps { get; set; } = true;
        /// <summary>Offer the beta version of the apps that have one (#1191); off by default.</summary>
        public bool ShowBetaVersions { get; set; } = false;
        // Catalog files flagged closed-source (#1016) are listed unless this is turned off; then a
        // grouped app keeps its open-source variants.
        public bool ShowClosedSourceApps { get; set; } = true;
        // Sources the user added themselves (UserSources): JSON array of { name, url, category, partner },
        // listed in the catalog next to the manifest's providers on every load.
        public string UserSourcesJson { get; set; } = "";
        // Plugins (TV-Store#206): the ones added by address and the switches, Core StorePluginSettings
        // as JSON. The CLI reads and writes the same key.
        public string PluginsJson { get; set; } = "";
        // When on, the in-app update check offers beta (pre-release) versions too, and downloads that
        // beta, not the older stable. Off by default on desktop (stable channel).
        public bool IncludeBetaUpdates { get; set; } = false;
        public bool RTLReading { get; set; } = false;
        public string JellyfinIP { get; set; } = "";
        public string JellyfinBasePath { get; set; } = "";
        public string ServerInputMode { get; set; } = "IP : Port";
        public string JellyfinUsername { get; set; } = "";
        public string JellyfinPassword { get; set; } = "";
        public string JellyfinAccessToken { get; set; } = "";
        public string JellyfinServerId { get; set; } = "";
        public string JellyfinServerLocalAddress { get; set; } = "";
        public string JellyfinServerName { get; set; } = "";
        public string AudioLanguagePreference { get; set; } = "";
        public string SubtitleLanguagePreference { get; set; } = "";
        public bool EnableBackdrops { get; set; } = false;
        public bool EnableThemeSongs { get; set; } = false;
        public bool EnableThemeVideos { get; set; } = false;
        public bool BackdropScreensaver { get; set; } = false;
        public bool DetailsBanner { get; set; } = false;
        public bool CinemaMode { get; set; } = false;
        public bool NextUpEnabled { get; set; } = false;
        public bool EnableExternalVideoPlayers { get; set; } = false;
        public bool SkipIntros { get; set; } = false;
        public string SelectedTheme { get; set; } = "dark";
        public string SelectedSubtitleMode { get; set; } = "Default";
        public string JellyfinUserId { get; set; } = "";
        public bool IsJellyfinAdmin { get; set; } = false;
        public string SelectedUserIds { get; set; } = "";  // Comma-separated list of selected user IDs for multi-user config
        public string DistributorsEndpoint_V1 { get; set; } = "https://svdca.samsungqbe.com/apis/v1/distributors";
        public string DistributorsEndpoint_V3 { get; set; } = "https://svdca.samsungqbe.com/apis/v3/distributors";
        public string AuthorEndpoint_V3 { get; set; } = "https://svdca.samsungqbe.com/apis/v3/authors";
        public bool TryOverwrite { get; set; } = true;
        public bool UseServerScripts { get; set; } = false;
        public string DisabledPluginIds { get; set; } = "";  // CSV of plugin Ids the user opted out of patching
        public bool OpenAfterInstall { get; set; } = false;
        public bool EnableDevLogs { get; set; } = false;
        public bool KeepWGTFile { get; set; } = false;
        public bool PatchYoutubePlugin { get; set; } = false;
        public string CustomCss { get; set; } = "";
        public bool DarkMode { get; set; } = false;
        // Where the main window was left (#1129): its size, its top-left corner in screen pixels
        // and whether it was maximized. Null until the window has been closed once.
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        public bool WindowMaximized { get; set; }
        // Where the user dragged the two pane dividers (#1334): the sidebar's width and the
        // Settings list's. Null until a divider has been dragged, and again after a double click on it.
        public double? SidebarWidth { get; set; }
        public double? SettingsListWidth { get; set; }
        public string GitHubToken { get; set; } = "";
        public string LocalYoutubeServer { get; set; } = string.Empty;
        public string TvAppChannelsJson { get; set; } = "";  // JSON array of {name,url} for TVApp
        // ImmiTV (Immich TV client): written into the wgt's js/config.js IMMICH_DEFAULTS at install
        public string ImmiTvServerUrl { get; set; } = "";
        public string ImmiTvEmail { get; set; } = "";
        public string ImmiTvPassword { get; set; } = "";
        public string ImmiTvApiKey { get; set; } = "";
        // Camera PiP: cameras + mosaic style + sound (CameraPipConfigInjector.ToJson), written into
        // the widget's config.js window.PIP_CONFIG at install
        public string CameraPipConfigJson { get; set; } = "";
        public bool TizenTubeProxyOverride { get; set; } = false;  // opt-in: point TizenTube Cobalt's --proxy at a LAN address (Tizen 9 fix)
        public string TizenTubeProxyHost { get; set; } = "";  // host[:port] for that proxy; empty = the TV being installed to
        public bool TvAppUseOblongIcon { get; set; } = false;  // legacy: migrated into CustomAppIconsJson ("oblong")
        public bool LitefinUseOblongIcon { get; set; } = false;  // legacy: migrated into CustomAppIconsJson ("oblong")
        // Settings > Advanced > Skip Developer Mode checks (#1026), for testing: install to a TV that
        // reports Developer Mode off or whose install port didn't answer. Off by default.
        public bool SkipDevModeChecks { get; set; } = false;
        // Settings > Advanced > Install apps on the TV's USB drive (#1275), an experiment: Install puts
        // a .wgt on a USB drive plugged into the TV, through TV-Store on the TV. Off by default.
        public bool InstallToUsb { get; set; } = false;
        public string ManualDuids { get; set; } = "";  // extra Tizen DUIDs to pre-authorize in the distributor cert (one per line / comma-separated)
        public string CustomAppIconsJson { get; set; } = "";  // JSON map { appKey -> "oblong" | custom launcher PNG path } applied to the wgt at install
        public string CustomAppTitlesJson { get; set; } = "";  // JSON map { appKey -> custom title } written into the wgt's config.xml <name> at install
        public string AppUserSettingsJson { get; set; } = "";
        public string PackageIdRenamesJson { get; set; } = "";  // JSON list of PackageIdRenameRecord: packages installed under another id, per TV (#839, PackageIdRenameStore)
        // Settings > Backup > Back up certificates automatically (#1280), shared with the CLI. On by default.
        public bool AutomaticCertificateBackups { get; set; } = true;
        public string InstalledVariantsJson { get; set; } = "";  // JSON list of InstalledVariantRecord: which file of an app with variants each TV got (#975, InstalledVariantStore); shared with the CLI
        /// <summary>The app sheet's "Install under a new package id" for the install that follows (#839). Runtime-only.</summary>
        [JsonIgnore]
        public bool InstallUnderNewPackageId { get; set; }
        /// <summary>The app sheet's "Back to its own package id" for the install that follows (#839): forget the rename remembered for this TV. Runtime-only.</summary>
        [JsonIgnore]
        public bool InstallUnderOwnPackageId { get; set; }  // JSON map { package file -> the user's user_settings values + find/replace } written into the package at install (#791, UserSettingsStore)
        // Remote control (#544), keyed by TV IP: the pairing token the TV handed back, and the MAC
        // read from /api/v2/ while it was awake (the only way to wake it later). See RemoteStore.
        public string RemoteTokensJson { get; set; } = "";
        public string RemoteMacsJson { get; set; } = "";

        // ----- IAppConfig adapters (not serialized; map the interface onto existing state) -----
        [JsonIgnore]
        public bool KeepWgtFile { get => KeepWGTFile; set => KeepWGTFile = value; }
        [JsonIgnore]
        public string CertificateStorePath => CertificatePath;

        // ----- Updater settings -----
        public bool CheckForUpdatesOnStartup { get; set; } = true;
        public string SkippedUpdateVersion { get; set; } = string.Empty;
        public DateTime? LastUpdateCheck { get; set; } = null;

        /// <summary>The year whose birthday row (13 May, under the TV card) was hidden with its
        /// cross; the row comes back the next year.</summary>
        public int BirthdayDismissedYear { get; set; }

        // ----- Application-scoped settings (readonly at runtime) -----
        // [JsonIgnore] so these always reflect the shipped code defaults. If they were
        // serialized, a preserved settings.json would freeze them at the value first
        // written, e.g. an upgraded user would keep seeing their old AppVersion and
        // stale endpoint URLs after an update.
        [JsonIgnore]
        public string AuthorEndpoint { get; set; } = "https://dev.tizen.samsung.com/apis/v2/authors";
        [JsonIgnore]
        public string AppVersion { get; set; } = "v3.3.4";
        [JsonIgnore]
        public string JellyfinAvReleaseFork { get; set; } = "https://api.github.com/repos/asamahy/tizen-jellyfin-avplay/releases";
        [JsonIgnore]
        public string ReleaseInfo { get; set; } = "https://raw.githubusercontent.com/jeppevinkel/jellyfin-tizen-builds/refs/heads/master/README.md";
        [JsonIgnore]
        public string CommunityInfo { get; set; } = "https://raw.githubusercontent.com/Apps2Samsung/tizen-community-packages/refs/heads/main/README.md";
        public AppSettings() { }

        /// <summary>
        /// Gets the full Jellyfin URL including base path for reverse proxy setups.
        /// Example: https://xxx.seedhost.eu/xxx/jellyfin
        /// </summary>
        [JsonIgnore]
        public string JellyfinFullUrl
        {
            get
            {
                var baseUrl = Core.UrlHelper.NormalizeServerUrl(JellyfinIP);
                var basePath = JellyfinBasePath?.Trim('/') ?? "";

                if (string.IsNullOrEmpty(basePath))
                    return baseUrl;

                return $"{baseUrl}/{basePath}";
            }
        }

        /// <summary>
        /// Raised when the app itself switches the certificate choice to Partner because the package
        /// being installed declares a Partner-only privilege. An already-constructed Settings view
        /// listens for this so it shows the new choice instead of a stale one.
        /// </summary>
        public static event Action? PartnerSigningAutoEnabled;

        /// <summary>
        /// Switches the certificate choice to Partner and persists it, then notifies the UI. Called
        /// when the selected package can only be installed with a Partner-signed certificate and the
        /// user has none yet (Core CertificatePreference.ShouldSwitchToPartner, the same as on the
        /// phone): Settings then shows the level the app signs with, and the user can switch back.
        /// </summary>
        public void EnablePartnerSigning()
        {
            if (PartnerSigning)
                return;

            CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Partner;
            Save();
            PartnerSigningAutoEnabled?.Invoke();
        }

        /// <summary>
        /// Raised when the app itself switches the certificate from Tizen to Samsung, after a TV
        /// refused the Tizen one (#988), so an open Settings view shows the new choice.
        /// </summary>
        public static event Action? CertificateKindChanged;

        /// <summary>Switches the certificate to Samsung and persists it, then notifies the UI (#988).</summary>
        public void UseSamsungCertificate()
        {
            if (!Apps2Samsung.Certificate.CertificateKind.IsTizen(CertificateKind))
                return;

            CertificateKind = Apps2Samsung.Certificate.CertificateKind.Samsung;
            Save();
            CertificateKindChanged?.Invoke();
        }

        public void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir!);

                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(FilePath, json);
            }
            catch
            {
                // Ignore errors for now
            }
        }

        public static AppSettings Load()
        {
            MigrateCertificatesIfNeeded();
            MigrateJelly2SamsToLevelFolderIfNeeded();

            try
            {
                // One-time migration: if no settings exist in the new per-user location but a
                // legacy file sits next to the binary, adopt it and persist to the new location.
                if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
                {
                    var legacyJson = File.ReadAllText(LegacyFilePath);
                    var legacy = JsonSerializer.Deserialize<AppSettings>(legacyJson);
                    if (legacy != null)
                    {
                        _instance = legacy;
                        legacy.Save();
                        return _instance;
                    }
                }

                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null)
                        _instance = settings;
                }
            }
            catch
            {
                // ignore load errors
            }

            _instance ??= new AppSettings();
            MigrateOblongToCustomIcons(_instance);
            MigrateCertificatePick(_instance);
            return _instance;
        }

        /// <summary>
        /// Since the Automatic / Public / Partner choice (#755) <see cref="Certificate"/> only names a
        /// certificate the user added themselves. A generated "Jelly2Sams[ - Public/Partner]" pick
        /// from the old dropdown meant "the app's own certificate" and becomes "none"; the level it
        /// signed at already came from <see cref="PartnerSigning"/>, which the JSON read migrated.
        /// </summary>
        private static void MigrateCertificatePick(AppSettings s)
        {
            s.CertificatePreference = Apps2Samsung.Certificate.CertificatePreference.Normalize(s.CertificatePreference);
            s.CertificateKind = Apps2Samsung.Certificate.CertificateKind.Normalize(s.CertificateKind);
            bool generatedPick = string.IsNullOrEmpty(s.Certificate) ||
                                 s.Certificate.StartsWith(Constants.AppIdentifiers.Jelly2Sams, StringComparison.OrdinalIgnoreCase);
            if (!generatedPick || s.Certificate == Constants.AppIdentifiers.Jelly2SamsDefault)
                return;

            s.Certificate = Constants.AppIdentifiers.Jelly2SamsDefault;
            s.Save();
        }

        /// <summary>
        /// One-time fold of the old per-app oblong-icon toggles into the unified
        /// <see cref="CustomAppIconsJson"/> map (value <c>"oblong"</c>), then clears the legacy
        /// flags. Keeps a user's existing oblong choice working after the settings were unified.
        /// </summary>
        private static void MigrateOblongToCustomIcons(AppSettings s)
        {
            if (!s.TvAppUseOblongIcon && !s.LitefinUseOblongIcon)
                return;

            try
            {
                var map = string.IsNullOrWhiteSpace(s.CustomAppIconsJson)
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(
                        JsonSerializer.Deserialize<Dictionary<string, string>>(s.CustomAppIconsJson)
                            ?? new Dictionary<string, string>(),
                        StringComparer.OrdinalIgnoreCase);

                if (s.TvAppUseOblongIcon && !map.ContainsKey("TVApp"))
                    map["TVApp"] = "oblong";
                if (s.LitefinUseOblongIcon && !map.ContainsKey("Litefin"))
                    map["Litefin"] = "oblong";

                s.CustomAppIconsJson = JsonSerializer.Serialize(map);
                s.TvAppUseOblongIcon = false;
                s.LitefinUseOblongIcon = false;
                s.Save();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Oblong→CustomIcons migration failed: {ex.Message}");
            }
        }

        /// <summary>
        /// One-time move of the user's generated signing cert from the old in-bundle location
        /// (<see cref="BundledCertificatePath"/>/Jelly2Sams) to the per-user data dir, so it isn't
        /// lost on the next app/bundle update. The shipped default cert stays in the bundle.
        /// On bundle-replacing updates the old copy may already be gone, then this is a no-op and
        /// a fresh cert is generated once on the next install.
        /// </summary>
        private static void MigrateCertificatesIfNeeded()
        {
            try
            {
                var legacyGenerated = Path.Combine(BundledCertificatePath, "Jelly2Sams");
                var newGenerated = Path.Combine(CertificatePath, "Jelly2Sams");

                if (Directory.Exists(legacyGenerated) && !Directory.Exists(newGenerated))
                    CopyDirectory(legacyGenerated, newGenerated);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Certificate migration failed: {ex.Message}");
            }
        }

        /// <summary>
        /// One-time: the auto-generated cert used to live in a single "Jelly2Sams" folder. Now that
        /// Public and Partner are separate profiles, move an existing "Jelly2Sams" into the folder
        /// matching the level it was actually issued at (read from the distributor cert's issuer, so a
        /// Partner cert isn't mislabeled Public), preserving the user's cert instead of regenerating.
        /// </summary>
        private static void MigrateJelly2SamsToLevelFolderIfNeeded()
        {
            try
            {
                var legacy = Path.Combine(CertificatePath, "Jelly2Sams");
                if (!Directory.Exists(legacy))
                    return;

                // Already split into level-specific profiles? Then leave the legacy folder alone.
                if (Directory.Exists(Path.Combine(CertificatePath, "Jelly2Sams - Public")) ||
                    Directory.Exists(Path.Combine(CertificatePath, "Jelly2Sams - Partner")))
                    return;

                // Detect the level from the distributor cert's issuer CN; default to Public.
                var level = "Public";
                try
                {
                    var distributor = Path.Combine(legacy, "distributor.p12");
                    var passwordFile = Path.Combine(legacy, "password.txt");
                    if (File.Exists(distributor) && File.Exists(passwordFile))
                    {
                        var password = File.ReadAllText(passwordFile).Trim();
                        using var cert = new X509Certificate2(distributor, password, X509KeyStorageFlags.Exportable);
                        if (cert.Issuer.Contains("Partner", StringComparison.OrdinalIgnoreCase))
                            level = "Partner";
                    }
                }
                catch { /* keep default Public */ }

                Directory.Move(legacy, Path.Combine(CertificatePath, $"Jelly2Sams - {level}"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Jelly2Sams level-folder migration failed: {ex.Message}");
            }
        }

        private static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(dest, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
    }
}
