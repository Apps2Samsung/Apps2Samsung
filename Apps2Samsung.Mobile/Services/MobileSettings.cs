using Apps2Samsung.Packaging;
using Microsoft.Maui.Storage;

namespace Apps2Samsung.Mobile.Services;

/// <summary>
/// Mobile-native settings store. The desktop keeps a single settings.json god-object; on mobile
/// we persist only the install-relevant subset via <see cref="Preferences"/> (scalars/flags) and
/// <see cref="SecureStorage"/> (the GitHub PAT). Values are read/written eagerly, mirroring the
/// desktop's auto-save-on-change behavior.
/// </summary>
public static class MobileSettings
{
	private const string KeyLanguage = "language";
	private const string KeyRemoveOld = "remove_old_version";
	private const string KeyOpenAfter = "open_after_install";
	private const string KeyKeepWgt = "keep_wgt_file";
	private const string KeyShowAllJf = "show_all_jellyfin_versions";
	private const string KeyShowAdult = "show_adult_apps";
	private const string KeyShowRoot = "show_root_apps";
	private const string KeyShowBeta = "show_beta_versions";
	private const string KeyShowClosedSource = "show_closed_source_apps";
	private const string KeyUserSources = "user_sources_json";
	private const string KeyPlugins = "plugins_json";
	private const string KeyInstalledOrder = "installed_apps_order";
	private const string KeyManualDuids = "manual_duids";
	private const string KeySkipDevModeChecks = "skip_devmode_checks";
	private const string KeyInstallToUsb = "install_to_usb";
	private const string KeyAutomaticCertificateBackups = "automatic_certificate_backups";
	private const string KeyTvAppChannels = "tvapp_channels_json";
	private const string KeyImmiTvServerUrl = "immitv_server_url";
	private const string KeyImmiTvEmail = "immitv_email";
	private const string KeyImmiTvPassword = "immitv_password"; // SecureStorage
	private const string KeyImmiTvApiKey = "immitv_api_key"; // SecureStorage
	private const string KeyTizenTubeProxyOverride = "tizentube_proxy_override";
	private const string KeyTizenTubeProxyHost = "tizentube_proxy_host";
	private const string KeyCameraPipConfig = "camerapip_config_json";
	private const string KeyAppUserSettings = "app_user_settings_json";
	private const string KeyPackageIdRenames = "package_id_renames_json";
	private const string KeyInstalledVariants = "installed_variants_json";
	private const string KeyPartnerSigning = "partner_signing";
	private const string KeyForceLogin = "force_samsung_login";
	private const string KeyTryOverwrite = "try_overwrite";
	private const string KeyGitHubToken = "github_token"; // SecureStorage
	private const string KeyJellyfinServerUrl = "jellyfin_server_url";
	private const string KeyJellyfinUserId = "jellyfin_user_id";
	private const string KeyJellyfinServerId = "jellyfin_server_id";
	private const string KeyJellyfinServerName = "jellyfin_server_name";
	private const string KeyJellyfinServerLocalAddress = "jellyfin_server_local_address";
	private const string KeyJellyfinCustomCss = "jellyfin_custom_css";
	private const string KeyJellyfinPatchYoutube = "jellyfin_patch_youtube";
	private const string KeyJellyfinAccessToken = "jellyfin_access_token"; // SecureStorage
	private const string KeyRemoteTokenPrefix = "remote_token_"; // one per TV, keyed by the set's id (IP on older builds/sets)
	private const string KeyRemoteMacPrefix = "remote_mac_"; // one per TV, keyed by IP

	/// <summary>Uninstall the previous version before installing (desktop: "Remove old version").</summary>
	public static bool DeletePreviousInstall
	{
		get => Preferences.Get(KeyRemoveOld, false);
		set => Preferences.Set(KeyRemoveOld, value);
	}

	/// <summary>Launch the app on the TV after installing (desktop: "Open after installation").</summary>
	public static bool OpenAfterInstall
	{
		get => Preferences.Get(KeyOpenAfter, false);
		set => Preferences.Set(KeyOpenAfter, value);
	}

	/// <summary>Keep the downloaded .wgt instead of deleting it (desktop: "Preserve WGT file").</summary>
	public static bool KeepWgtFile
	{
		get => Preferences.Get(KeyKeepWgt, false);
		set => Preferences.Set(KeyKeepWgt, value);
	}

	/// <summary>List the catalog entries flagged adult-only (#850); off until the user confirms they are 18 or older.</summary>
	public static bool ShowAdultApps
	{
		get => Preferences.Get(KeyShowAdult, false);
		set => Preferences.Set(KeyShowAdult, value);
	}

	/// <summary>List the catalog entries flagged root (they gain root on the TV); on by default, the install asks first.</summary>
	public static bool ShowRootApps
	{
		get => Preferences.Get(KeyShowRoot, true);
		set => Preferences.Set(KeyShowRoot, value);
	}

	/// <summary>Offer the beta version of the apps that have one (#1191); off by default. Stable stays the preselected choice.</summary>
	public static bool ShowBetaVersions
	{
		get => Preferences.Get(KeyShowBeta, false);
		set => Preferences.Set(KeyShowBeta, value);
	}

	/// <summary>List the catalog files flagged closed-source (#1016); on by default. Off, a grouped app keeps its open-source variants.</summary>
	public static bool ShowClosedSourceApps
	{
		get => Preferences.Get(KeyShowClosedSource, true);
		set => Preferences.Set(KeyShowClosedSource, value);
	}

	/// <summary>Sources the user added themselves (Core <c>UserSources</c>): JSON array of { name, url, category, partner },
	/// listed in the catalog next to the manifest's providers on every load.</summary>
	public static string UserSourcesJson
	{
		get => Preferences.Get(KeyUserSources, string.Empty);
		set => Preferences.Set(KeyUserSources, value ?? string.Empty);
	}

	/// <summary>Plugins (TV-Store#206): the ones added by address and the switches, Core
	/// <c>StorePluginSettings</c> as JSON.</summary>
	public static string PluginsJson
	{
		get => Preferences.Get(KeyPlugins, string.Empty);
		set => Preferences.Set(KeyPlugins, value ?? string.Empty);
	}

	/// <summary>How On the TV orders the apps (#888); largest first until the user picks another.</summary>
	public static Apps2Samsung.Sdb.InstalledAppOrder InstalledAppOrder
	{
		get => Enum.TryParse<Apps2Samsung.Sdb.InstalledAppOrder>(Preferences.Get(KeyInstalledOrder, string.Empty), out var order)
			? order
			: Apps2Samsung.Sdb.InstalledAppOrder.Size;
		set => Preferences.Set(KeyInstalledOrder, value.ToString());
	}

	/// <summary>List every Jellyfin release, not just the latest (desktop: "Show all Jellyfin versions").</summary>
	public static bool ShowAllJellyfinVersions
	{
		get => Preferences.Get(KeyShowAllJf, false);
		set => Preferences.Set(KeyShowAllJf, value);
	}

	/// <summary>Offer beta (pre-release) versions in the in-app update check, and download that beta
	/// rather than the older stable. On by default, the mobile app has historically shipped as -beta
	/// builds, so keep existing users on the beta channel unless they turn it off.</summary>
	public static bool IncludeBetaUpdates
	{
		get => Preferences.Get("include_beta_updates", true);
		set => Preferences.Set("include_beta_updates", value);
	}

	/// <summary>Android: draw the app in the phone's own look (Material You colours, system font,
	/// Material 3 lists and top bars) instead of the app's design (#1210); off by default.</summary>
	public static bool UseSystemTheme
	{
		get => Preferences.Get("use_system_theme", false);
		set => Preferences.Set("use_system_theme", value);
	}

	/// <summary>Force a fresh Samsung login + certificate even when a reusable one exists (desktop:
	/// "Force Samsung login"). Off by default.</summary>
	public static bool ForceSamsungLogin
	{
		get => Preferences.Get(KeyForceLogin, false);
		set => Preferences.Set(KeyForceLogin, value);
	}

	/// <summary>Attempt an overwrite-install and, on failure, retry after removing the old copy
	/// (desktop: "Override existing app"). On by default, matches the desktop's recovery behaviour.</summary>
	public static bool TryOverwrite
	{
		get => Preferences.Get(KeyTryOverwrite, true);
		set => Preferences.Set(KeyTryOverwrite, value);
	}

	/// <summary>
	/// Opt-in Partner-level distributor signing (experimental). Default false = Public. Only apps
	/// that use restricted privileges (e.g. vpnservice) need it; some TVs may reject partner-signed
	/// installs, and Samsung may not issue Partner certs for individual accounts.
	/// </summary>
	public static bool PartnerSigning
	{
		// Kept as a derived alias so IAppConfig/MobileAppConfig readers still work; the source of truth
		// is CertificatePreference (a 3-way choice), the same one the desktop has.
		get => CertificatePreference == CertificatePreferencePartner;
		set => CertificatePreference = value ? CertificatePreferencePartner : CertificatePreferenceAuto;
	}

	public const string CertificateKindSamsung = Apps2Samsung.Certificate.CertificateKind.Samsung;
	public const string CertificateKindTizen = Apps2Samsung.Certificate.CertificateKind.Tizen;
	private const string KeyCertKind = "certificate_kind";

	/// <summary>Samsung or Tizen (#988), the same choice as the desktop's (Core CertificateKind): a
	/// Tizen certificate is the SDK's, made on the phone with no account and no DUID; some TVs refuse it.</summary>
	public static string CertificateKind
	{
		get => Apps2Samsung.Certificate.CertificateKind.Normalize(Preferences.Get(KeyCertKind, CertificateKindSamsung));
		set => Preferences.Set(KeyCertKind, Apps2Samsung.Certificate.CertificateKind.Normalize(value));
	}

	public static bool UsesTizenCertificate => Apps2Samsung.Certificate.CertificateKind.IsTizen(CertificateKind);

	public const string CertificatePreferenceAuto = Apps2Samsung.Certificate.CertificatePreference.Automatic;
	public const string CertificatePreferencePublic = Apps2Samsung.Certificate.CertificatePreference.Public;
	public const string CertificatePreferencePartner = Apps2Samsung.Certificate.CertificatePreference.Partner;
	private const string KeyCertPreference = "certificate_preference";

	/// <summary>Which signing certificate/level to use: "Automatic" (Public unless a package requires
	/// Partner), "Public", or "Partner", the same choice as the desktop's (Core CertificatePreference). Migrates from the old
	/// <see cref="KeyPartnerSigning"/> flag on first read.</summary>
	public static string CertificatePreference
	{
		get => Preferences.Get(KeyCertPreference,
			Preferences.Get(KeyPartnerSigning, false) ? CertificatePreferencePartner : CertificatePreferenceAuto);
		set => Preferences.Set(KeyCertPreference, value ?? CertificatePreferenceAuto);
	}

	private const string KeyFavoriteApps = "favorite_apps";
	/// <summary>The catalog apps the user starred, ';'-separated, as <c>CatalogFavorites</c> keeps them (#755 favorites).</summary>
	public static string FavoriteApps
	{
		get => Preferences.Get(KeyFavoriteApps, string.Empty);
		set => Preferences.Set(KeyFavoriteApps, value ?? string.Empty);
	}

	private const string KeySkippedUpdate = "skipped_update_version";
	/// <summary>The release tag the user chose to skip in the update sheet; offered again only when a
	/// newer one appears.</summary>
	public static string SkippedUpdateVersion
	{
		get => Preferences.Get(KeySkippedUpdate, string.Empty);
		set => Preferences.Set(KeySkippedUpdate, value ?? string.Empty);
	}

	private const string KeyBirthdayDismissedYear = "birthday_dismissed_year";
	/// <summary>The year whose birthday row (13 May, Install tab) was hidden with its cross; the row
	/// comes back the next year.</summary>
	public static int BirthdayDismissedYear
	{
		get => Preferences.Get(KeyBirthdayDismissedYear, 0);
		set => Preferences.Set(KeyBirthdayDismissedYear, value);
	}

	/// <summary>Extra TV DUIDs to pre-authorize in the signing cert (one per line/comma-separated).</summary>
	public static string ManualDuids
	{
		get => Preferences.Get(KeyManualDuids, string.Empty);
		set => Preferences.Set(KeyManualDuids, value ?? string.Empty);
	}

	/// <summary>Settings > Advanced > Skip Developer Mode checks (#1026), for testing: a TV that reports
	/// Developer Mode off or whose install port didn't answer can still be installed to, so the tester
	/// sees where it really fails. Off by default.</summary>
	public static bool SkipDevModeChecks
	{
		get => Preferences.Get(KeySkipDevModeChecks, false);
		set => Preferences.Set(KeySkipDevModeChecks, value);
	}

	/// <summary>Settings > Backup > Back up certificates automatically (#1280). On by default; off
	/// stops the copies Core otherwise writes by itself for every new, renewed or imported certificate.</summary>
	public static bool AutomaticCertificateBackups
	{
		get => Preferences.Get(KeyAutomaticCertificateBackups, true);
		set => Preferences.Set(KeyAutomaticCertificateBackups, value);
	}

	/// <summary>An experiment (#1275): Install puts a .wgt on a USB drive plugged into the TV, through
	/// TV-Store on the TV, instead of on the TV's own storage. Off by default.</summary>
	public static bool InstallToUsb
	{
		get => Preferences.Get(KeyInstallToUsb, false);
		set => Preferences.Set(KeyInstallToUsb, value);
	}

	// SecureStorage is async; cache secrets so callers on the request path can read them synchronously.
	private static string _gitHubToken = string.Empty;
	private static string _jellyfinAccessToken = string.Empty;
	private static string _immiTvPassword = string.Empty;
	private static string _immiTvApiKey = string.Empty;

	/// <summary>The GitHub PAT (empty if unset). Backed by <see cref="SecureStorage"/>.</summary>
	public static string GitHubToken => _gitHubToken;

	/// <summary>Loads secure values into memory. Call once at startup before the catalog loads.</summary>
	public static async Task InitAsync()
	{
		try { _gitHubToken = await SecureStorage.GetAsync(KeyGitHubToken) ?? string.Empty; }
		catch { _gitHubToken = string.Empty; }

		try { _jellyfinAccessToken = await SecureStorage.GetAsync(KeyJellyfinAccessToken) ?? string.Empty; }
		catch { _jellyfinAccessToken = string.Empty; }

		try { _immiTvPassword = await SecureStorage.GetAsync(KeyImmiTvPassword) ?? string.Empty; }
		catch { _immiTvPassword = string.Empty; }

		try { _immiTvApiKey = await SecureStorage.GetAsync(KeyImmiTvApiKey) ?? string.Empty; }
		catch { _immiTvApiKey = string.Empty; }
	}

	public static async Task SetGitHubTokenAsync(string? value)
	{
		_gitHubToken = value?.Trim() ?? string.Empty;
		try
		{
			if (string.IsNullOrEmpty(_gitHubToken))
				SecureStorage.Remove(KeyGitHubToken);
			else
				await SecureStorage.SetAsync(KeyGitHubToken, _gitHubToken);
		}
		catch { /* secure storage unavailable, keep the in-memory value for this run */ }
	}

	// ---- Jellyfin (Settings → Jellyfin): injected into a Jellyfin .wgt at install by the shared
	// JellyfinPackagePatcher via IAppConfig/MobileAppConfig. ----

	/// <summary>Full Jellyfin server URL as entered by the user (scheme://host:port[/base]).</summary>
	public static string JellyfinServerUrl
	{
		get => Preferences.Get(KeyJellyfinServerUrl, string.Empty);
		set => Preferences.Set(KeyJellyfinServerUrl, value ?? string.Empty);
	}

	/// <summary>Authenticated user id (from username/password login); paired with the access token.</summary>
	public static string JellyfinUserId
	{
		get => Preferences.Get(KeyJellyfinUserId, string.Empty);
		set => Preferences.Set(KeyJellyfinUserId, value ?? string.Empty);
	}

	/// <summary>Real server GUID from /System/Info/Public (prevents ServerMismatch on auto-login).</summary>
	public static string JellyfinServerId
	{
		get => Preferences.Get(KeyJellyfinServerId, string.Empty);
		set => Preferences.Set(KeyJellyfinServerId, value ?? string.Empty);
	}

	/// <summary>Human-readable server name shown in the Jellyfin server picker.</summary>
	public static string JellyfinServerName
	{
		get => Preferences.Get(KeyJellyfinServerName, string.Empty);
		set => Preferences.Set(KeyJellyfinServerName, value ?? string.Empty);
	}

	/// <summary>Server's self-reported LAN address, used as a reachable fallback in the server list.</summary>
	public static string JellyfinServerLocalAddress
	{
		get => Preferences.Get(KeyJellyfinServerLocalAddress, string.Empty);
		set => Preferences.Set(KeyJellyfinServerLocalAddress, value ?? string.Empty);
	}

	/// <summary>User custom CSS injected into index.html (empty = none).</summary>
	public static string JellyfinCustomCss
	{
		get => Preferences.Get(KeyJellyfinCustomCss, string.Empty);
		set => Preferences.Set(KeyJellyfinCustomCss, value ?? string.Empty);
	}

	/// <summary>Apply the YouTube-plugin ("error 153") fix to the package.</summary>
	public static bool JellyfinPatchYoutube
	{
		get => Preferences.Get(KeyJellyfinPatchYoutube, false);
		set => Preferences.Set(KeyJellyfinPatchYoutube, value);
	}

	/// <summary>Jellyfin access token (empty if unset). Backed by <see cref="SecureStorage"/>.</summary>
	public static string JellyfinAccessToken => _jellyfinAccessToken;

	public static async Task SetJellyfinAccessTokenAsync(string? value)
	{
		_jellyfinAccessToken = value?.Trim() ?? string.Empty;
		try
		{
			if (string.IsNullOrEmpty(_jellyfinAccessToken))
				SecureStorage.Remove(KeyJellyfinAccessToken);
			else
				await SecureStorage.SetAsync(KeyJellyfinAccessToken, _jellyfinAccessToken);
		}
		catch { /* secure storage unavailable, keep the in-memory value for this run */ }
	}

	/// <summary>Persisted TVApp channels as a JSON array of {name,url} (empty when unset).</summary>
	public static string TvAppChannelsJson
	{
		get => Preferences.Get(KeyTvAppChannels, string.Empty);
		set => Preferences.Set(KeyTvAppChannels, value ?? string.Empty);
	}

	/// <summary>The configured TVApp channels, injected into a TVApp wgt at install time.</summary>
	public static IReadOnlyList<TvChannel> GetTvAppChannels() =>
		TvAppChannelInjector.ParseChannelsJson(TvAppChannelsJson);

	// ---- ImmiTV (Immich TV client) ----
	// Written into the wgt's js/config.js IMMICH_DEFAULTS by the shared ImmiTvPackagePatcher so the
	// app's setup screen is pre-filled. Server + email are plain Preferences; the password and API
	// key are secrets and live in SecureStorage (cached in memory like the Jellyfin access token).

	/// <summary>Immich server URL, e.g. http://192.168.1.10:2283 (empty = ask on the TV).</summary>
	public static string ImmiTvServerUrl
	{
		get => Preferences.Get(KeyImmiTvServerUrl, string.Empty);
		set => Preferences.Set(KeyImmiTvServerUrl, value?.Trim() ?? string.Empty);
	}

	/// <summary>Immich account email (empty = ask on the TV).</summary>
	public static string ImmiTvEmail
	{
		get => Preferences.Get(KeyImmiTvEmail, string.Empty);
		set => Preferences.Set(KeyImmiTvEmail, value?.Trim() ?? string.Empty);
	}

	/// <summary>Immich account password (empty if unset). Backed by <see cref="SecureStorage"/>.</summary>
	public static string ImmiTvPassword => _immiTvPassword;

	public static async Task SetImmiTvPasswordAsync(string? value)
	{
		_immiTvPassword = value ?? string.Empty;
		try
		{
			if (string.IsNullOrEmpty(_immiTvPassword))
				SecureStorage.Remove(KeyImmiTvPassword);
			else
				await SecureStorage.SetAsync(KeyImmiTvPassword, _immiTvPassword);
		}
		catch { /* secure storage unavailable, keep the in-memory value for this run */ }
	}

	/// <summary>Immich API key (empty if unset). Backed by <see cref="SecureStorage"/>.</summary>
	public static string ImmiTvApiKey => _immiTvApiKey;

	public static async Task SetImmiTvApiKeyAsync(string? value)
	{
		_immiTvApiKey = value?.Trim() ?? string.Empty;
		try
		{
			if (string.IsNullOrEmpty(_immiTvApiKey))
				SecureStorage.Remove(KeyImmiTvApiKey);
			else
				await SecureStorage.SetAsync(KeyImmiTvApiKey, _immiTvApiKey);
		}
		catch { /* secure storage unavailable, keep the in-memory value for this run */ }
	}

	/// <summary>Opt-in: point a TizenTube Cobalt build's proxy at a LAN address (Tizen 9 fix). Off by default.</summary>
	public static bool TizenTubeProxyOverride
	{
		get => Preferences.Get(KeyTizenTubeProxyOverride, false);
		set => Preferences.Set(KeyTizenTubeProxyOverride, value);
	}

	/// <summary>Host[:port] for that proxy; empty = the IP of the TV being installed to.</summary>
	public static string TizenTubeProxyHost
	{
		get => Preferences.Get(KeyTizenTubeProxyHost, string.Empty);
		set => Preferences.Set(KeyTizenTubeProxyHost, value ?? string.Empty);
	}

	// ---- Camera PiP ----
	/// <summary>
	/// Cameras + mosaic style + sound as <c>CameraPipConfigInjector.ToJson</c> writes them (empty when
	/// unset); written into the widget's config.js by the shared CameraPipPackagePatcher at install.
	/// </summary>
	public static string CameraPipConfigJson
	{
		get => Preferences.Get(KeyCameraPipConfig, string.Empty);
		set => Preferences.Set(KeyCameraPipConfig, value ?? string.Empty);
	}

	/// <summary>A community package's user_settings values (#791), by package file, with the find /
	/// replace pairs they go into (Core UserSettingsStore); written into the package at install by
	/// the shared UserSettingsPatcher. Can hold a credential: never logged.</summary>
	public static string AppUserSettingsJson
	{
		get => Preferences.Get(KeyAppUserSettings, string.Empty);
		set => Preferences.Set(KeyAppUserSettings, value ?? string.Empty);
	}

	/// <summary>Packages installed under another id, per TV (#839, PackageIdRenameStore).</summary>
	public static string PackageIdRenamesJson
	{
		get => Preferences.Get(KeyPackageIdRenames, string.Empty);
		set => Preferences.Set(KeyPackageIdRenames, value ?? string.Empty);
	}

	/// <summary>Which file of an app with variants each TV got (#975, InstalledVariantStore).</summary>
	public static string InstalledVariantsJson
	{
		get => Preferences.Get(KeyInstalledVariants, string.Empty);
		set => Preferences.Set(KeyInstalledVariants, value ?? string.Empty);
	}

	/// <summary>Per-app custom launcher icons: JSON map { appKey -> "oblong" | custom PNG path },
	/// applied to the wgt at install by the shared CustomIconPackagePatcher. (Same Preferences key as
	/// MobileAppConfig.CustomAppIconsJson, so the settings page and the patcher share one store.)</summary>
	public static string CustomAppIconsJson
	{
		get => Preferences.Get("custom_app_icons_json", string.Empty);
		set => Preferences.Set("custom_app_icons_json", value ?? string.Empty);
	}

	/// <summary>Per-app custom launcher titles: JSON map { appKey -> title }, written into the wgt's
	/// config.xml &lt;name&gt; at install by the shared AppTitlePackagePatcher. (Same Preferences key as
	/// MobileAppConfig.CustomAppTitlesJson.)</summary>
	public static string CustomAppTitlesJson
	{
		get => Preferences.Get("custom_app_titles_json", string.Empty);
		set => Preferences.Set("custom_app_titles_json", value ?? string.Empty);
	}

	/// <summary>Splits <see cref="ManualDuids"/> into individual DUIDs.</summary>
	public static string[] ParseDuids() =>
		ManualDuids.Split(new[] { '\n', '\r', ',', ';' },
			StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

	/// <summary>
	/// The UI language as a two-letter code. Empty until the first run has detected one, which is when
	/// the shared catalog commits the OS language (see L10n), the same detect-once behaviour as the
	/// desktop head's AppSettings.Language.
	/// </summary>
	public static string Language
	{
		get => Preferences.Get(KeyLanguage, string.Empty);
		set => Preferences.Set(KeyLanguage, value);
	}

	/// <summary>
	/// The TV's remote-control pairing token, or null when this TV hasn't been paired yet. Kept in
	/// <see cref="Preferences"/> rather than SecureStorage: it only authorizes button presses to one
	/// TV on the local network, and it has to be readable synchronously while the remote page opens.
	/// </summary>
	public static string? GetRemoteToken(string tvKey)
	{
		var token = Preferences.Get(KeyRemoteTokenPrefix + tvKey, string.Empty);
		return string.IsNullOrEmpty(token) ? null : token;
	}

	/// <summary>Stores the token the TV handed back, so the next session connects without prompting.</summary>
	public static void SetRemoteToken(string tvKey, string token) =>
		Preferences.Set(KeyRemoteTokenPrefix + tvKey, token);

	/// <summary>
	/// The TV's MAC, remembered from a moment when the set was awake. A sleeping TV answers nothing,
	/// so this cache is what makes powering one back on possible at all (Wake-on-LAN).
	/// </summary>
	public static string? GetRemoteMac(string tvIpAddress)
	{
		var mac = Preferences.Get(KeyRemoteMacPrefix + tvIpAddress, string.Empty);
		return string.IsNullOrEmpty(mac) ? null : mac;
	}

	/// <summary>Remembers the TV's MAC for a later wake.</summary>
	public static void SetRemoteMac(string tvIpAddress, string macAddress) =>
		Preferences.Set(KeyRemoteMacPrefix + tvIpAddress, macAddress);
}

