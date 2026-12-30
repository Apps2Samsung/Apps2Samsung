using System.Text.Json;
using System.Text.Json.Nodes;

namespace Apps2Samsung.Cli;

/// <summary>
/// The desktop app's <c>settings.json</c> in the shared data directory. The CLI reads the choices a
/// run should make the same way the desktop does (network adapter, extra scan IP, certificate
/// preference, extra DUIDs) and keeps the package-id renames (#839) in it, so an app installed
/// under another id by one is recognised by the other. A missing file reads as all-empty; a file
/// that does not parse is never written over.
/// </summary>
public sealed class DesktopSettings
{
    private const string RenamesKey = "PackageIdRenamesJson";
    private const string UserSourcesKey = "UserSourcesJson";
    private const string PluginsKey = "PluginsJson";
    private const string InstalledVariantsKey = "InstalledVariantsJson";

    private readonly string _path;
    private JsonObject? _root;
    private bool _writable;

    public DesktopSettings(string dataDir)
    {
        _path = Path.Combine(dataDir, "settings.json");
    }

    /// <summary>The adapter IP picked in Settings, empty for "automatic".</summary>
    public string LocalIp => Get("LocalIp");

    /// <summary>The name of the network card picked in the desktop's Settings (Advanced); see <see cref="LocalIpPicked"/>.</summary>
    public string SavedNetworkInterfaceName => Get("SavedNetworkInterfaceName");

    /// <summary>True: that card was picked. False: automatic. Null: a settings file from before the
    /// choice existed (Core <c>NetworkCardChoice</c> then tells from the card's place in the list).</summary>
    public bool? LocalIpPicked => Root["LocalIpPicked"] is JsonValue v && v.TryGetValue<bool>(out var picked) ? picked : null;

    /// <summary>The extra IP the desktop folds into its scan.</summary>
    public string UserCustomIp => Get("UserCustomIP");

    /// <summary>Extra DUIDs to put in the distributor certificate.</summary>
    public string ManualDuids => Get("ManualDuids");

    /// <summary>The values the desktop saved for packages that ask for some (#791); `update` reuses them (#1067).</summary>
    public string AppUserSettingsJson => Get("AppUserSettingsJson");

    /// <summary>Automatic / Public / Partner, as Core's <c>CertificatePreference</c> reads it. Set after
    /// <c>cert --import</c>, so the desktop signs at the imported level too (#921).</summary>
    public string CertificatePreference
    {
        get
        {
            var preference = Get("CertificatePreference");
            // A settings file from before the three-way choice only has the old on/off toggle.
            if (preference.Length == 0 && Root["PartnerSigning"] is JsonValue v && v.TryGetValue<bool>(out var partner) && partner)
                return Apps2Samsung.Certificate.CertificatePreference.Partner;
            return Apps2Samsung.Certificate.CertificatePreference.Normalize(preference);
        }
        set => Set("CertificatePreference", Apps2Samsung.Certificate.CertificatePreference.Normalize(value), "the certificate preference");
    }

    /// <summary>Samsung / Tizen (#988), the desktop's Settings > Installing choice (Core
    /// <c>CertificateKind</c>): the CLI signs the same way unless a run says otherwise with
    /// --tizen-cert or --samsung-cert.</summary>
    public string CertificateKind => Apps2Samsung.Certificate.CertificateKind.Normalize(Get("CertificateKind"));

    /// <summary>The GitHub token of Settings > Advanced, also where `login` keeps its sign-in (#1192).</summary>
    public string GitHubToken
    {
        get => Get("GitHubToken");
        set => Set("GitHubToken", value ?? string.Empty, "the GitHub sign-in");
    }

    public string PackageIdRenamesJson
    {
        get => Get(RenamesKey);
        set => Set(RenamesKey, value ?? string.Empty, "the package-id rename");
    }

    /// <summary>Which file of an app with variants each TV got (Core <c>InstalledVariantStore</c>, #975):
    /// the desktop's list, so an update from either side takes the variant that is on the TV.</summary>
    public string InstalledVariantsJson
    {
        get => Get(InstalledVariantsKey);
        set => Set(InstalledVariantsKey, value ?? string.Empty, "the installed variant");
    }

    /// <summary>The sources the user added themselves (Core <c>UserSources</c>), the desktop's list: a
    /// source added here is listed there and the other way round.</summary>
    public string UserSourcesJson
    {
        get => Get(UserSourcesKey);
        set => Set(UserSourcesKey, value ?? string.Empty, "the source");
    }

    /// <summary>The plugins added by address and the switches (Core <c>StorePluginSettings</c>), the
    /// desktop's list: a plugin turned off here is off there and the other way round.</summary>
    public string PluginsJson
    {
        get => Get(PluginsKey);
        set => Set(PluginsKey, value ?? string.Empty, "the plugin");
    }

    /// <summary>The launcher icon chosen per app (Core <c>CustomIconPackagePatcher</c>): the desktop's
    /// map of Settings > App icons, so an icon set by `icons set` shows there and the other way round.</summary>
    public string CustomAppIconsJson
    {
        get => Get("CustomAppIconsJson");
        set => Set("CustomAppIconsJson", value ?? string.Empty, "the app icon");
    }

    /// <summary>The launcher title chosen per app in the desktop's Settings > App icons; an install from here applies it too.</summary>
    public string CustomAppTitlesJson => Get("CustomAppTitlesJson");

    /// <summary>The desktop's "Include beta updates" (Settings): the CLI's `self-update` follows the
    /// same releases and `--channel` sets it. Null when nothing chose yet (no desktop on this device).</summary>
    public bool? IncludeBetaUpdates
    {
        get => Root["IncludeBetaUpdates"] is JsonValue v && v.TryGetValue<bool>(out var beta) ? beta : null;
        set => Set("IncludeBetaUpdates", JsonValue.Create(value ?? false), "the update channel");
    }

    /// <summary>The desktop's Settings > Backup switch (#1280): false stops the certificate backups
    /// that are otherwise written by themselves. On when nothing chose yet.</summary>
    public bool AutomaticCertificateBackups
    {
        get => Root["AutomaticCertificateBackups"] is not JsonValue v || !v.TryGetValue<bool>(out var on) || on;
        set => Set("AutomaticCertificateBackups", JsonValue.Create(value), "the automatic backup setting");
    }

    private void Set(string key, string value, string what) => Set(key, JsonValue.Create(value), what);

    // One key, written atomically; a file that did not parse is never written over.
    private void Set(string key, JsonNode value, string what)
    {
        _ = Root;
        if (!_writable)
            throw new InvalidOperationException($"{_path} could not be read, so {what} was not saved in it.");
        Root[key] = value;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, Root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, overwrite: true);
    }

    private JsonObject Root => _root ??= Load();

    private JsonObject Load()
    {
        if (!File.Exists(_path))
        {
            _writable = true;
            return new JsonObject();
        }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(_path)) is JsonObject root)
            {
                _writable = true;
                return root;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new JsonObject();
    }

    private string Get(string key) =>
        Root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : string.Empty;
}
