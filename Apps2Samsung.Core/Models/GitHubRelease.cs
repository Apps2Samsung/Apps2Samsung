using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Apps2Samsung.Models
{
    public class GitHubRelease
    {
        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("published_at")]
        public string PublishedAt { get; set; } = string.Empty;

        // GitHub always sorts draft releases to the TOP of the /releases list, and drafts appear
        // there once the request is authenticated (token/gh). A draft's asset browser_download_url
        // 404s, so blindly taking releases[0] breaks whenever a release run leaves a draft behind.
        // Callers must skip drafts and take the newest published release.
        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        /// <summary>GitHub's own mark for a release that is not the stable one. See <c>BetaVersions</c> (#1191).</summary>
        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("assets")]
        public List<Asset> Assets { get; set; } = new();

        /// <summary>
        /// The community bundle's beta files (<c>Overscan.wgt.beta</c>, #1191): kept apart from
        /// <see cref="Assets"/>, where every file is an app. The bundle's catalog names the stable
        /// file each one belongs to; <c>CommunityAppList.Expand</c> hangs it on that file's
        /// <see cref="Asset.Beta"/>. Null when the release has none.
        /// </summary>
        [JsonPropertyName("beta_assets")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<Asset>? BetaAssets { get; set; }

        [JsonIgnore]
        public string? PrimaryDownloadUrl => Assets?.FirstOrDefault()?.DownloadUrl;

        /// <summary>
        /// True when the source provider declared <c>cert_level: partner</c>, the installer then
        /// auto-requests Partner signing for this package. Stamped from the manifest, not serialized.
        /// </summary>
        [JsonIgnore]
        public bool RequiresPartner { get; set; }

        /// <summary>
        /// Category id (see <c>AppCategories</c>) the installer's filter groups this entry under.
        /// Stamped from the provider manifest or the community catalog, never from GitHub.
        /// </summary>
        [JsonIgnore]
        public string Category { get; set; } = "other";

        /// <summary>
        /// True when this entry folds several community files of the same app (forks, per-Tizen
        /// builds): its assets are then variants to choose from, not versions of one package.
        /// </summary>
        [JsonIgnore]
        public bool HasVariants { get; set; }

        /// <summary>
        /// True when the community catalog lists this entry as a group of files under one name.
        /// Unlike <see cref="HasVariants"/> it stays true when the group holds one file, or shows
        /// one after a filter: it says what the entry is, not whether there is a choice to make.
        /// </summary>
        [JsonIgnore]
        public bool IsGroup { get; set; }

        /// <summary>
        /// True when the community catalog flags this app adult-only (#850); a grouped app is adult
        /// when any of its files is. Hidden from every list, count and search until the user opts
        /// in (<c>CommunityAppList.Visible</c>), and shown with an 18+ badge after that. Stamped
        /// from the catalog, never serialized: the snapshot carries the catalog itself.
        /// </summary>
        [JsonIgnore]
        public bool IsAdult { get; set; }

        /// <summary>
        /// True when the community catalog flags this app <c>root</c>: it gains root on the TV and
        /// runs a service from boot, and afterwards Host PC IP has to point at 127.0.0.1, which locks
        /// every PC out of SDB. The heads confirm before installing it and show a root badge; a
        /// grouped app is root when any of its files is. Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsRoot { get; set; }

        /// <summary>
        /// Where this entry comes from (#1018): the official catalog, a signed repository, or an
        /// unverified source the user added. Stamped by <c>AddLatestRelease</c> from the provider,
        /// never serialized. Labels the entry in every head, and <see cref="CatalogSource.CanInstall"/>
        /// is false for a repository listed from its last verified copy.
        /// </summary>
        [JsonIgnore]
        public CatalogSource Source { get; set; } = CatalogSource.Official;

        /// <summary>
        /// True when the community catalog flags this app <c>closed-source</c> (#1016): its source is
        /// not in the linked repository. A grouped app is closed source when any of its files is
        /// (<see cref="Asset.IsClosedSource"/> says which); with "Show closed-source apps" off,
        /// <c>CommunityAppList.Visible</c> drops only those files. Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsClosedSource { get; set; }

        /// <summary>
        /// True when the community catalog flags this app <c>self-updating</c> (#1016): it downloads
        /// and runs newer versions of itself after install, which the catalogue's scan never sees.
        /// A grouped app is self-updating when any of its files is. Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsSelfUpdating { get; set; }

        /// <summary>
        /// True when the catalog flags this app <c>paid</c> (#1223): it stops working, or loses its
        /// main features, without payment. A grouped app is paid when any of its files is
        /// (<see cref="Asset.IsPaid"/> says which). Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsPaid { get; set; }

        /// <summary>
        /// True when the catalog flags this app <c>freemium</c> (#1223): its main job stays free and
        /// paying unlocks extras. Never together with <see cref="IsPaid"/>: a grouped app with a paid
        /// file is shown as paid. Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsFreemium { get; set; }

        /// <summary>
        /// The day the app was added to the community catalog (#1226): the "Recently added" group's
        /// order and the "New" label. A grouped app takes the earliest of its files. Null for an app
        /// without a date (an older bundle, a repository, a user source), which counts as old.
        /// Stamped from the catalog, never serialized.
        /// </summary>
        [JsonIgnore]
        public DateOnly? Added { get; set; }

        /// <summary>Stamps the pricing labels of a grouped app from its files (#1223): paid wins over freemium.</summary>
        public void StampPricingFromAssets()
        {
            IsPaid = Assets.Exists(a => a.IsPaid);
            IsFreemium = !IsPaid && Assets.Exists(a => a.IsFreemium);
        }

        /// <summary>
        /// The screenshot the community catalog gives this app (<c>preview_image</c>), already checked
        /// to be an absolute HTTPS URL. A grouped app takes the first of its files that has one.
        /// Stamped from the catalog, never serialized; <see cref="Catalog.CatalogPreviews.For"/> prefers it.
        /// </summary>
        [JsonIgnore]
        public string? PreviewImage { get; set; }

        // The same entry without its closed-source variants, built once by WithoutClosedSourceVariants
        // so a re-filter hands out the same instance and a selection survives it.
        private GitHubRelease? _openVariants;

        /// <summary>
        /// This grouped app with only its open-source variants (#1016), or null when every file is
        /// closed source. The entry itself when none is. Shares everything but the asset list, so it
        /// is only valid once the entry is fully stamped.
        /// </summary>
        public GitHubRelease? WithoutClosedSourceVariants()
        {
            var open = Assets.Where(a => !a.IsClosedSource).ToList();
            if (open.Count == 0)
                return null;
            if (open.Count == Assets.Count)
                return this;
            if (_openVariants is null)
            {
                var copy = (GitHubRelease)MemberwiseClone();
                copy._openVariants = null;
                copy.Assets = open;
                copy.HasVariants = HasVariants && open.Count > 1;
                copy.IsClosedSource = false;
                copy.IsSelfUpdating = open.Exists(a => a.IsSelfUpdating);
                copy.StampPricingFromAssets();
                _openVariants = copy;
            }
            return _openVariants;
        }

        /// <summary>
        /// Download URL of the release's <c>catalog.json</c>, when the release ships one (the
        /// community bundle). Captured before the asset list is narrowed to .wgt/.tpk. Serialized
        /// (GitHub itself never sends a <c>catalog_url</c>) so the pre-resolved snapshot
        /// (<see cref="ResolvedCatalog"/>) carries it across.
        /// </summary>
        [JsonPropertyName("catalog_url")]
        public string? CatalogUrl { get; set; }

        /// <summary>
        /// The app's own repository page (https://github.com/owner/repo), shown on the app sheet as
        /// the way to its source, releases and licence (#820). Stamped by <c>SourceRepo</c> from the
        /// provider URL or the community catalog; null when neither names a repository.
        /// </summary>
        [JsonIgnore]
        public string? SourceUrl { get; set; }

        /// <summary>Who makes the app: the owner of <see cref="SourceUrl"/>'s repository.</summary>
        [JsonIgnore]
        public string? Author { get; set; }

        /// <summary>
        /// What the app is, in a sentence or two, shown on the app sheet above the category and
        /// source line (#835). Stamped from the community catalog's per-package description or the
        /// provider manifest's build info; empty when neither has one, and the sheet then shows
        /// only the info line.
        /// </summary>
        [JsonIgnore]
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// All-time downloads of this app (<c>DownloadStatsService.Stamp</c>): the "Most downloaded"
        /// group's order and the count in its row. 0 when the counts could not be loaded.
        /// </summary>
        [JsonIgnore]
        public long Downloads { get; set; }

        /// <summary>
        /// True when this entry comes from a source the user added themselves (<c>UserSources</c>):
        /// a repository or file link of their own, not the manifest or the community bundle. Shown
        /// with an "own source" badge so it is clear who vouches for it. Stamped by the heads from
        /// <see cref="ProviderEntry.IsUserSource"/>, never serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsUserSource { get; set; }

        public GitHubRelease()
        {
        }
    }

    public class Asset
    {
        [JsonPropertyName("name")]
        public string FileName { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        /// <summary>
        /// The file's SHA-256 as <c>sha256:&lt;hex&gt;</c>: GitHub's releases API reports it per asset,
        /// and the snapshot tool computes it for an asset GitHub has none for. TV-Store installs a
        /// download only when its bytes match this hash from the signed catalog (#881); null in a
        /// live listing of an old release.
        /// </summary>
        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        /// <summary>
        /// The beta version of this file, when its developer has published one that is newer than
        /// the stable release (#1191). It keeps this file's name, so it installs over it; its
        /// <see cref="DownloadUrl"/>, <see cref="Digest"/>, version and ids are its own. The heads
        /// only offer it while "Show beta versions" is on. Null for the usual file.
        /// </summary>
        [JsonPropertyName("beta")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Asset? Beta { get; set; }

        /// <summary>True on the file <c>BetaVersions.Pick</c> hands out for a beta: what is being installed is the beta. Never serialized.</summary>
        [JsonIgnore]
        public bool IsBeta { get; set; }

        /// <summary>On a beta (<see cref="Beta"/>) from a provider's own releases: the tag of the prerelease it comes from.</summary>
        [JsonPropertyName("release_tag")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ReleaseTag { get; set; }

        /// <summary>The repository this file's app moved to (#1018), from the community catalog; stamped, never serialized.</summary>
        [JsonIgnore]
        public MovedTo? MovedTo { get; set; }

        /// <summary>
        /// The catalog repository this file is listed for (<c>repo</c> in its tizen-community-packages
        /// manifest, "owner/repo"). Part of the key the package id of a colliding install is derived
        /// from (#1028), so TV-Store, reading the same catalog, arrives at the same id. Null outside the
        /// community bundle; a group can span repositories, which is why it is per file.
        /// </summary>
        [JsonIgnore]
        public string? CatalogRepo { get; set; }

        /// <summary>
        /// What this file's own catalog entry says about it: the description, the screenshot
        /// (<c>preview_image</c>, already checked to be HTTPS), the repository and its owner. Per file
        /// because a group can fold apps from several repositories (forks); a sheet showing the
        /// group's first description next to another fork's file describes the wrong app. Read through
        /// <see cref="Catalog.VariantDetails"/>. Stamped by <c>CommunityAppList</c>, never serialized.
        /// </summary>
        [JsonIgnore]
        public string? Description { get; set; }
        [JsonIgnore]
        public string? PreviewImage { get; set; }
        [JsonIgnore]
        public string? SourceUrl { get; set; }
        [JsonIgnore]
        public string? Author { get; set; }

        [JsonIgnore]
        public bool IsDefault => FileName.Equals("Jellyfin.wgt", StringComparison.OrdinalIgnoreCase);


        /// <summary>The file name, its manifest version when the catalog knows it, and the size.</summary>
        [JsonIgnore]
        public string DisplayText => string.IsNullOrWhiteSpace(PackageVersion)
            ? $"{FileName} ({FormatFileSize(Size)})"
            : $"{FileName} · v{PackageVersion} ({FormatFileSize(Size)})";

        /// <summary>
        /// The version in this file's manifest and the ids it declares (#820). The version is what the
        /// TV's app list shows once the file is installed; the app id is what an installed app is
        /// matched on. For the community bundle they come from its catalog.json and are stamped by
        /// <c>CommunityAppList</c>; for every other provider the snapshot tool reads them out of the
        /// asset itself and they travel in resolved.json. Null when neither has a record: a live
        /// GitHub API listing never carries them.
        /// </summary>
        [JsonPropertyName("package_version")]
        public string? PackageVersion { get; set; }
        [JsonPropertyName("app_id")]
        public string? AppId { get; set; }
        [JsonPropertyName("package_id")]
        public string? PackageId { get; set; }

        /// <summary>
        /// The Tizen version the file asks for (config.xml <c>required_version</c> or tizen-manifest.xml
        /// <c>api-version</c>), recorded next to the three above the same way (TV-Store#47). Null when
        /// unknown; a TV below it refuses the package.
        /// </summary>
        [JsonPropertyName("required_version")]
        public string? RequiredVersion { get; set; }

        /// <summary>
        /// The icon the package ships, published by the snapshot tool next to resolved.json for
        /// TV-Store (#1000, TV-Store#66): <see cref="Icon"/> is its URL, <see cref="IconDigest"/> the
        /// SHA-256 of the exact bytes served there as <c>sha256:&lt;hex&gt;</c>, and the file is named by
        /// that hash so identical icons share one file. TV-Store shows an icon only when its bytes
        /// hash to this. Both null when the package has no readable raster icon; never empty.
        /// </summary>
        [JsonPropertyName("icon")]
        public string? Icon { get; set; }
        [JsonPropertyName("icon_digest")]
        public string? IconDigest { get; set; }

        /// <summary>
        /// The jellyfin-web version a Jellyfin build was made from (#1113), read out of the package by
        /// the snapshot tool (<c>JellyfinWebVersion</c>). Every Jellyfin build declares 0.1.0 as its
        /// <see cref="PackageVersion"/>, so this is the version an installed Jellyfin is compared on,
        /// against what the head wrote down when it installed the file. Null for every other app.
        /// </summary>
        [JsonPropertyName("web_version")]
        public string? WebVersion { get; set; }

        /// <summary>"Tizen 6.0+" for the version picker, empty when the catalog does not say.</summary>
        [JsonIgnore]
        public string RequiredVersionText => string.IsNullOrWhiteSpace(RequiredVersion) ? string.Empty : $"Tizen {RequiredVersion}+";
        [JsonIgnore]
        public bool HasRequiredVersion => !string.IsNullOrWhiteSpace(RequiredVersion);

        /// <summary>Label from the community catalog when this file is one variant of a grouped app.</summary>
        [JsonIgnore]
        public string? Variant { get; set; }

        /// <summary>
        /// What the user has to fill in before this file installs, from the community catalog
        /// (#791). Null for a file that needs nothing. Stamped by <c>CommunityAppList</c>, never
        /// serialized: the snapshot carries the catalog URL, and the catalog is read live.
        /// </summary>
        [JsonIgnore]
        public UserSettingsSpec? UserSettings { get; set; }

        /// <summary>This file's <c>closed-source</c> and <c>self-updating</c> flags from the community catalog (#1016); stamped by <c>CommunityAppList</c>.</summary>
        [JsonIgnore]
        public bool IsClosedSource { get; set; }
        [JsonIgnore]
        public bool IsSelfUpdating { get; set; }
        /// <summary>This file's pricing labels from the catalog (#1223): <c>paid</c> or <c>freemium</c>, never both; neither means free.</summary>
        [JsonIgnore]
        public bool IsPaid { get; set; }
        [JsonIgnore]
        public bool IsFreemium { get; set; }
        /// <summary>The day this file was added to the community catalog (#1226); null when the catalog has no date for it.</summary>
        [JsonIgnore]
        public DateOnly? Added { get; set; }

        /// <summary>The variant label, or the bare file name when the file is not part of a group.</summary>
        [JsonIgnore]
        public string VariantLabel => string.IsNullOrWhiteSpace(Variant)
            ? System.IO.Path.GetFileNameWithoutExtension(FileName)
            : Variant;

        /// <summary>What the desktop's version/variant dropdown shows: the variant label, then the file, when there is one.</summary>
        [JsonIgnore]
        public string LongDisplayText
        {
            get
            {
                var text = string.IsNullOrWhiteSpace(Variant) ? DisplayText : $"{Variant}: {DisplayText}";
                return string.IsNullOrWhiteSpace(BetaRowLabel) ? text : $"{BetaRowLabel}: {text}";
            }
        }

        /// <summary>On a beta a head lists next to its stable file (#1191): the localized "Beta 1.5.0" its row starts with. Never serialized.</summary>
        [JsonIgnore]
        public string? BetaRowLabel { get; set; }

        private static string FormatFileSize(long bytes)
        {
            string[] sizes = ["B", "KB", "MB", "GB"];
            int order = 0;
            double len = bytes;

            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len /= 1024;
            }

            return $"{len:0.##} {sizes[order]}";
        }

        public Asset()
        {
        }
    }
}
