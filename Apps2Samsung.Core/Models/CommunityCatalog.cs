using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Apps2Samsung.Models
{
    /// <summary>
    /// The <c>catalog.json</c> asset the tizen-community-packages release ships next to its
    /// .wgt/.tpk files: one entry per file, carrying the package's display name, category and
    /// (for forks and per-Tizen builds of the same app) the group it folds into. Built by
    /// <c>scripts/build-catalog.sh</c> in that repo; a release without it (older bundles) simply
    /// yields the flat, uncategorised list the installer showed before.
    /// </summary>
    public sealed class CommunityCatalog
    {
        public int SchemaVersion { get; set; } = 1;

        /// <summary>
        /// SPDX id of the licence the catalog data is under ("CC-BY-SA-4.0"; tizen-community-packages
        /// docs/catalog.md, Licence and attribution). Null in a bundle built before the field existed;
        /// written only when present, so the copy of the catalog in resolved.json carries the same
        /// notice as catalog.json itself.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? License { get; set; }

        /// <summary>
        /// How to credit the catalog (name and link). Null in a bundle built before the field existed;
        /// written only when present, like <see cref="License"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CommunityCatalogAttribution? Attribution { get; set; }

        /// <summary>
        /// Category id → English display name (#1054). The key order is the display order, so it is
        /// kept as read and never sorted; the snapshot writes it back in that order. A head shows its
        /// own translation for an id it has one for, else this name.
        /// </summary>
        public Dictionary<string, string> Categories { get; set; } = new();

        /// <summary>
        /// Category id → tile colour ("#RRGGBB"), optional per id (#1054). Null in a bundle built
        /// before the field existed; written only when present, so the snapshot round-trips it into
        /// resolved.json, where TV-Store reads it.
        /// </summary>
        [JsonPropertyName("category_colors")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? CategoryColors { get; set; }

        /// <summary>
        /// The plugins the catalog vouches for (TV-Store#206): each a space of its own for one
        /// category, described by its maker in the file at its address. Null in a bundle built before
        /// the field existed; written only when present, so the snapshot round-trips it into
        /// resolved.json, where TV-Store reads it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommunityCatalogPlugin>? Plugins { get; set; }

        public List<CommunityCatalogEntry> Apps { get; set; } = new();

        /// <summary>
        /// Apps the community catalog stopped distributing, with the reason (#1033). Never installable
        /// and never in <see cref="Apps"/>: the heads only use them to flag an installed copy and to
        /// answer a search for the name. Null in a bundle built before removed apps were listed;
        /// written only when present, so the snapshot round-trips it as-is into resolved.json, where
        /// TV-Store reads it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommunityCatalogRemoved>? Removed { get; set; }
    }

    /// <summary>One entry of <c>plugins</c> in <c>catalog.json</c>: a plugin's id and where its maker keeps its file.</summary>
    public sealed class CommunityCatalogPlugin
    {
        public string Id { get; set; } = "";
        public string Url { get; set; } = "";
    }

    /// <summary>The <c>attribution</c> block of <c>catalog.json</c>: the name and link to credit the catalog with.</summary>
    public sealed class CommunityCatalogAttribution
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
    }

    /// <summary>
    /// One app under <c>removed</c> in <c>catalog.json</c> (#1033): what it was, why it is gone, and
    /// the ids its files had while it shipped, which is what an installed copy is matched on.
    /// </summary>
    public sealed class CommunityCatalogRemoved
    {
        public string Name { get; set; } = "";
        /// <summary>The community manifest's <c>repo</c> ("owner/repo"); with <see cref="Files"/> the key of the derived package id (#1028).</summary>
        public string Repo { get; set; } = "";
        public string Host { get; set; } = "github";
        public string Category { get; set; } = "";
        /// <summary>
        /// <c>unlicensed-content</c>, <c>unlicensed-service</c>, <c>unlicensed-game-data</c>,
        /// <c>takedown</c>, <c>superseded</c> or <c>upstream-gone</c>; anything else shows the
        /// generic "Removed from the catalogue".
        /// </summary>
        public string Reason { get; set; } = "";
        /// <summary>One neutral line of detail, English only. Never a link.</summary>
        public string? Note { get; set; }
        /// <summary>The file names the package shipped under in the bundle.</summary>
        public List<string>? Files { get; set; }
        /// <summary>The date it was first listed as removed (yyyy-MM-dd).</summary>
        public string? Since { get; set; }

        /// <summary>The package ids its files had in the last release that shipped them. Optional.</summary>
        [JsonPropertyName("package_ids")]
        public List<string>? PackageIds { get; set; }

        /// <summary>The application ids its files had in the last release that shipped them. Optional.</summary>
        [JsonPropertyName("app_ids")]
        public List<string>? AppIds { get; set; }
    }

    public sealed class CommunityCatalogEntry
    {
        /// <summary>The file name inside the bundle (the release asset name), the key the installer matches on.</summary>
        public string File { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>One of the catalog's <c>categories</c> ids, kept as written; the heads show anything unknown under "other".</summary>
        public string Category { get; set; } = "";
        /// <summary>When set, every file with the same group becomes one app entry with a variant picker.</summary>
        public string? Group { get; set; }
        /// <summary>Label of this file inside its group ("OneLiberty · Chrome", "Tizen 8").</summary>
        public string? Variant { get; set; }
        public string Repo { get; set; } = "";
        public string Host { get; set; } = "github";

        /// <summary>
        /// What the file's own manifest says (config.xml / tizen-manifest.xml), read when the bundle is
        /// assembled: the version the TV reports once the file is installed, and the ids an installed
        /// app is matched on (#820). Null in a bundle built before these were recorded.
        /// </summary>
        public string? Version { get; set; }
        [JsonPropertyName("app_id")]
        public string? AppId { get; set; }
        [JsonPropertyName("package_id")]
        public string? PackageId { get; set; }

        /// <summary>
        /// The Tizen version the file asks for (<c>required_version</c> in config.xml, <c>api-version</c>
        /// in tizen-manifest.xml), read with the three above. A TV older than this refuses the package
        /// with install failed[118, -19] (TV-Store#44), so TV-Store labels such an app and stops the
        /// install before the push. Null in a bundle built before it was recorded.
        /// </summary>
        [JsonPropertyName("required_version")]
        public string? RequiredVersion { get; set; }

        /// <summary>
        /// The day the app was added to the catalog (<c>added</c>, a UTC date <c>yyyy-MM-dd</c>, #1226):
        /// the day its manifest was merged in tizen-community-packages. Kept as the catalog wrote it
        /// and written only when present, so the snapshot round-trips it as-is and TV-Store reads it
        /// from resolved.json. Null in a bundle built before it was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Added { get; set; }

        /// <summary><see cref="Added"/> as a date; null when it is missing or not a date, which counts as old.</summary>
        [JsonIgnore]
        public System.DateOnly? AddedOn => Apps2Samsung.Catalog.CatalogAdded.Parse(Added);

        /// <summary>
        /// Where the file is (tizen-community-packages docs/catalog.md, "Where the files are"): a
        /// release asset of the community repository, with its size in bytes and its SHA-256 (hex).
        /// Not always an asset of the release this catalog came with: a bundle in delta mode only
        /// uploads the files that changed, and an unchanged file keeps the URL of the older release
        /// it was uploaded to. <c>CommunityBundle.Complete</c> puts such files on the release's
        /// asset list. Null in a bundle built before these were recorded.
        /// </summary>
        [JsonPropertyName("download_url")]
        public string? DownloadUrl { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }

        /// <summary>
        /// Values the user has to supply before this file installs (a per-user API key, a server
        /// address), written into the package by <c>UserSettingsPatcher</c>. Null for the usual
        /// package that needs nothing (#791).
        /// </summary>
        [JsonPropertyName("user_settings")]
        public UserSettingsSpec? UserSettings { get; set; }

        /// <summary>
        /// True for a package meant for adults only (#850). Independent of the category: the app
        /// keeps the category that says what it is. The heads leave such entries out of the list
        /// until the user turns "Show adult (18+) apps" on. The key is only written when true, the
        /// same shape the packages repo emits, so the snapshot round-trips it as-is.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Adult { get; set; }

        /// <summary>
        /// What the heads tell the user about the package (<c>flags</c> in the manifest): <c>root</c>
        /// (confirmed before install), <c>self-updating</c> (a badge and a line on the app sheet),
        /// <c>closed-source</c> (a neutral badge; hidden while "Show closed-source apps" is off) and
        /// the pricing labels <c>paid</c> and <c>freemium</c> (a neutral badge each, #1223).
        /// Unknown values are ignored. Null for the usual package; written only when present, so the
        /// snapshot round-trips it as-is.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Flags { get; set; }

        /// <summary>
        /// The certificate level the app needs to work (<c>cert_level</c> in the manifest, TV-Store
        /// #50): "partner" for an app that uses partner-level rights or hooks into a Samsung native
        /// package, which installs fine signed Public and then fails to run. Null for the usual
        /// package; written only when present, so the snapshot round-trips it as-is and TV-Store
        /// reads it from resolved.json.
        /// </summary>
        /// <summary>
        /// The independent repository this app moved to (#1018), copied by build-catalog.sh onto each
        /// of its files: the signed catalog vouches for that repository's key. Null when it did not move.
        /// </summary>
        [JsonPropertyName("moved_to")]
        public MovedTo? MovedTo { get; set; }

        /// <summary>
        /// The beta version of this file (#1191), in the bundle as <c>&lt;file&gt;.beta</c>. Present when
        /// the app's newest prerelease is newer than its stable release. Written only when present,
        /// so the snapshot round-trips it as-is.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CommunityCatalogBeta? Beta { get; set; }

        /// <summary>
        /// HTTPS URL of the app's 16:9 screenshot (<c>preview_image</c> in the manifest), copied onto
        /// each of its files. Takes over from the name-matched <c>communityApps</c> list in
        /// third-party-apps.json. Null when the package has none; written only when present.
        /// </summary>
        [JsonPropertyName("preview_image")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviewImage { get; set; }

        [JsonPropertyName("cert_level")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CertLevel { get; set; }

        /// <summary>The app only works when signed with a Partner certificate (<c>cert_level: "partner"</c>).</summary>
        [JsonIgnore]
        public bool RequiresPartner => string.Equals(CertLevel, "partner", System.StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The package gains root on the TV and runs a service from boot (<c>flags: ["root"]</c>).
        /// After install the user points Developer Mode's Host PC IP at 127.0.0.1, which locks every
        /// PC out of SDB until it is set back, so the heads confirm first.
        /// </summary>
        [JsonIgnore]
        public bool IsRoot => HasFlag("root");

        /// <summary>
        /// The app's source is not in the linked repository (<c>flags: ["closed-source"]</c>, #1016);
        /// the catalogue carries it because the author allows redistribution. A neutral badge, no
        /// confirmation; hidden while "Show closed-source apps" is off.
        /// </summary>
        [JsonIgnore]
        public bool IsClosedSource => HasFlag("closed-source");

        /// <summary>
        /// The app downloads and runs newer code after install, outside the catalogue and its scan
        /// (<c>flags: ["self-updating"]</c>, #1016). A badge and a line on the app sheet.
        /// </summary>
        [JsonIgnore]
        public bool IsSelfUpdating => HasFlag("self-updating");

        /// <summary>
        /// The app stops working, or loses its main features, without payment; a free trial may come
        /// first (<c>flags: ["paid"]</c>, #1223). A neutral badge.
        /// </summary>
        [JsonIgnore]
        public bool IsPaid => HasFlag("paid");

        /// <summary>
        /// The app keeps doing its main job for free; paying unlocks extras or raises limits
        /// (<c>flags: ["freemium"]</c>, #1223). A neutral badge. Never together with <c>paid</c>;
        /// an entry with neither is free and gets no badge.
        /// </summary>
        [JsonIgnore]
        public bool IsFreemium => HasFlag("freemium") && !IsPaid;

        private bool HasFlag(string flag) =>
            Flags?.Exists(f => string.Equals(f, flag, System.StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>
    /// A package's <c>user_settings</c> block: the fields whose values go into the package by
    /// exact-text replacement. Two forms, never mixed: <see cref="File"/> plus find/replace on every
    /// field (one file), or <see cref="UserSettingsField.Targets"/> on every field and no file (a
    /// value that lands in several places). The schema lives in tizen-community-packages
    /// (<c>packages.schema.json</c>); the catalog copies the block through as-is.
    /// </summary>
    /// <summary>The beta of a bundle file (#1191): where it is, its hash, and what its own manifest says.</summary>
    public sealed class CommunityCatalogBeta
    {
        public string File { get; set; } = "";
        public string? Sha256 { get; set; }
        public string? Version { get; set; }
        [JsonPropertyName("app_id")]
        public string? AppId { get; set; }
        [JsonPropertyName("package_id")]
        public string? PackageId { get; set; }
        [JsonPropertyName("required_version")]
        public string? RequiredVersion { get; set; }

        /// <summary>Where the beta file is and its size, as <see cref="CommunityCatalogEntry.DownloadUrl"/>. Null in an older bundle.</summary>
        [JsonPropertyName("download_url")]
        public string? DownloadUrl { get; set; }
        public long? Size { get; set; }
    }

    public sealed class UserSettingsSpec
    {
        /// <summary>A page that explains where the values come from; shown as a link above the form.</summary>
        [JsonPropertyName("help_url")]
        public string? HelpUrl { get; set; }

        /// <summary>The file to patch, relative to the package root. Empty when the fields use targets.</summary>
        public string File { get; set; } = "";

        public List<UserSettingsField> Fields { get; set; } = new();

        /// <summary>
        /// Whether the block can be applied: at least one field, and either a file with find/replace
        /// on every field or targets on every field. Anything else is a block this version can't
        /// write and is dropped, so the package installs as if it declared none.
        /// </summary>
        [JsonIgnore]
        public bool IsUsable =>
            Fields.Count > 0
            && (string.IsNullOrWhiteSpace(File)
                ? Fields.TrueForAll(f => f.Targets is { Count: > 0 } t && t.TrueForAll(x => x.IsUsable))
                : Fields.TrueForAll(f => f.Targets is null && !string.IsNullOrEmpty(f.Find)));
    }

    /// <summary>One place a field's value goes: a file in the package and the exact text replaced there.</summary>
    public sealed class UserSettingsTarget
    {
        public string File { get; set; } = "";
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";

        [JsonIgnore]
        public bool IsUsable => !string.IsNullOrWhiteSpace(File) && !string.IsNullOrEmpty(Find);
    }

    public sealed class UserSettingsField
    {
        /// <summary>Stable id the value is stored under, per package.</summary>
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        /// <summary><c>number</c> (digits only) or <c>text</c>.</summary>
        public string Type { get; set; } = "text";
        public bool Required { get; set; } = true;
        /// <summary>A regex the value must match, when the manifest gives one.</summary>
        public string? Pattern { get; set; }
        /// <summary>The exact text in the file that is replaced; the install fails when it is missing.</summary>
        public string Find { get; set; } = "";
        /// <summary>What replaces it; <c>{value}</c> is the user's value.</summary>
        public string Replace { get; set; } = "";
        /// <summary>Every place the value goes, instead of the spec's file plus <see cref="Find"/>/<see cref="Replace"/>.</summary>
        public List<UserSettingsTarget>? Targets { get; set; }
        /// <summary>Written instead when the field is optional and left empty, so every find is always replaced.</summary>
        public string? Default { get; set; }
        /// <summary>number only: the smallest and largest accepted value, inclusive.</summary>
        public long? Min { get; set; }
        public long? Max { get; set; }
        /// <summary>number only: values the form rejects (ports the TV itself uses).</summary>
        public List<long>? Disallow { get; set; }

        public bool IsNumber => string.Equals(Type, "number", System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where a catalog app moved to (#1018): its repository's link and the key fingerprint the official catalog vouches for.</summary>
    public sealed class MovedTo
    {
        [JsonPropertyName("url")]
        public string Url { get; set; } = "";

        [JsonPropertyName("fingerprint")]
        public string Fingerprint { get; set; } = "";
    }
}
