using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apps2Samsung.Packaging
{
    /// <summary>
    /// One package installed on one TV under an id other than its own (#839). Kept so every later
    /// install of that package on that TV (an update, a reinstall) lands on the same tile, and so
    /// the installed-apps view can tell which catalog entry a renamed app came from.
    /// </summary>
    public sealed class PackageIdRenameRecord
    {
        /// <summary>The TV the rename applies to; the same package keeps its own id on every other TV.</summary>
        [JsonPropertyName("tvDuid")]
        public string TvDuid { get; set; } = "";
        /// <summary>The package id the file was built with.</summary>
        [JsonPropertyName("originalPackageId")]
        public string OriginalPackageId { get; set; } = "";
        /// <summary>The id it was installed under.</summary>
        [JsonPropertyName("newPackageId")]
        public string NewPackageId { get; set; } = "";
        /// <summary>The application id the file was built with ("Pkg.App"), what the catalog records as <c>app_id</c>.</summary>
        [JsonPropertyName("originalAppId")]
        public string? OriginalAppId { get; set; }
        /// <summary>The application id the TV lists it under after the rename ("New.App").</summary>
        [JsonPropertyName("newAppId")]
        public string? NewAppId { get; set; }
        /// <summary>The package file name, for the record.</summary>
        [JsonPropertyName("packageFile")]
        public string? PackageFile { get; set; }
        /// <summary>
        /// The catalog file the rename was made for (<c>&lt;repo&gt;/&lt;file&gt;</c>, PackageIdCollisions.CatalogKey);
        /// null for a file that came from no catalog, and on records written before this was kept.
        /// </summary>
        [JsonPropertyName("catalogKey")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CatalogKey { get; set; }
        /// <summary>
        /// When a record without a <see cref="CatalogKey"/> was first left out for another catalog
        /// file. Until then every install of the original package id on this TV went under
        /// <see cref="NewPackageId"/>, whatever file it was; from then on that no longer holds.
        /// </summary>
        [JsonPropertyName("declinedAtUtc")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? DeclinedAtUtc { get; set; }
        [JsonPropertyName("renamedAtUtc")]
        public DateTimeOffset RenamedAtUtc { get; set; }
    }

    /// <summary>
    /// The rename records as the heads store them in one JSON string (<c>IAppConfig.PackageIdRenamesJson</c>):
    /// the desktop's settings.json (which the CLI shares), the phone's Preferences.
    /// </summary>
    public static class PackageIdRenameStore
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        public static List<PackageIdRenameRecord> Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<PackageIdRenameRecord>();
            try
            {
                return JsonSerializer.Deserialize<List<PackageIdRenameRecord>>(json, Json) ?? new List<PackageIdRenameRecord>();
            }
            catch (JsonException)
            {
                return new List<PackageIdRenameRecord>();
            }
        }

        public static string Write(List<PackageIdRenameRecord> records) =>
            records.Count == 0 ? string.Empty : JsonSerializer.Serialize(records, Json);

        /// <summary>The rename to apply when <paramref name="originalPackageId"/> is installed on <paramref name="tvDuid"/>, or null.</summary>
        public static PackageIdRenameRecord? Find(string? json, string? tvDuid, string? originalPackageId)
        {
            if (string.IsNullOrWhiteSpace(tvDuid) || string.IsNullOrWhiteSpace(originalPackageId))
                return null;
            return Read(json).LastOrDefault(r =>
                string.Equals(r.TvDuid, tvDuid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.OriginalPackageId, originalPackageId, StringComparison.Ordinal));
        }

        /// <summary>
        /// Whether <paramref name="record"/> was made for the file now being installed. An app and its
        /// forks are built with one package id, so the record's key (TV, original package id) fits them
        /// all; only the catalog file tells them apart.
        /// A file from no catalog (<paramref name="catalogKey"/> empty) takes the record as it always
        /// did. A record without a key (written before keys were kept) is another file's only when
        /// that can be read from it: its id is not the one derived for this file, and it names another
        /// package file.
        /// </summary>
        public static bool IsFor(PackageIdRenameRecord record, string? catalogKey, string? packageFile)
        {
            ArgumentNullException.ThrowIfNull(record);
            if (string.IsNullOrWhiteSpace(catalogKey))
                return true;
            var key = catalogKey.Trim();
            if (!string.IsNullOrWhiteSpace(record.CatalogKey))
                return string.Equals(record.CatalogKey.Trim(), key, StringComparison.OrdinalIgnoreCase);
            if (string.Equals(record.NewPackageId, Apps2Samsung.Install.PackageIdCollisions.DerivedId(key), StringComparison.Ordinal))
                return true;
            return string.IsNullOrWhiteSpace(record.PackageFile) || string.IsNullOrWhiteSpace(packageFile) ||
                   string.Equals(record.PackageFile.Trim(), packageFile.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Adds or replaces the record for (TV, original package id).</summary>
        public static string Set(string? json, PackageIdRenameRecord record)
        {
            var records = Read(json);
            records.RemoveAll(r =>
                string.Equals(r.TvDuid, record.TvDuid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.OriginalPackageId, record.OriginalPackageId, StringComparison.Ordinal));
            records.Add(record);
            return Write(records);
        }

        /// <summary>
        /// Whether <paramref name="originalPackageId"/> was installed under another id on any TV. For
        /// the app sheet, which has no DUID at hand yet offers the way back to the package's own id
        /// (<c>PackageIdPolicy.OwnId</c>) only when there is a rename to undo.
        /// </summary>
        public static bool IsRenamedAnywhere(string? json, string? originalPackageId) =>
            !string.IsNullOrWhiteSpace(originalPackageId) &&
            Read(json).Any(r => string.Equals(r.OriginalPackageId, originalPackageId, StringComparison.Ordinal));

        /// <summary>Forgets the rename for (TV, original package id); the next install uses the package's own id again.</summary>
        public static string Remove(string? json, string? tvDuid, string? originalPackageId)
        {
            var records = Read(json);
            var n = records.RemoveAll(r =>
                string.Equals(r.TvDuid, tvDuid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.OriginalPackageId, originalPackageId, StringComparison.Ordinal));
            return n == 0 ? json ?? string.Empty : Write(records);
        }

        /// <summary>
        /// The application id a package was built with, given the id the TV lists it under, or null
        /// when <paramref name="installedAppId"/> is not a renamed app. Not keyed by TV: a renamed id
        /// is random, so a hit is a hit, and the installed-apps views have no DUID at hand.
        /// </summary>
        public static string? OriginalAppIdOf(string? json, string? installedAppId)
        {
            if (string.IsNullOrWhiteSpace(installedAppId))
                return null;
            var record = Read(json).LastOrDefault(r =>
                !string.IsNullOrEmpty(r.NewAppId) && string.Equals(r.NewAppId, installedAppId, StringComparison.OrdinalIgnoreCase));
            if (record is not null)
                return record.OriginalAppId;

            // A record written before the app ids were known: match on the package part of the id.
            var dot = installedAppId.IndexOf('.');
            var installedPackage = dot > 0 ? installedAppId[..dot] : installedAppId;
            record = Read(json).LastOrDefault(r => string.Equals(r.NewPackageId, installedPackage, StringComparison.OrdinalIgnoreCase));
            return record is null ? null : dot > 0 ? record.OriginalPackageId + installedAppId[dot..] : record.OriginalPackageId;
        }

        /// <summary>The rename record behind the id the TV lists an app under, or null when it is not a renamed app.</summary>
        public static PackageIdRenameRecord? RecordOf(string? json, string? installedAppId)
        {
            if (string.IsNullOrWhiteSpace(installedAppId))
                return null;
            var records = Read(json);
            var dot = installedAppId.IndexOf('.');
            var installedPackage = dot > 0 ? installedAppId[..dot] : installedAppId;
            return records.LastOrDefault(r => !string.IsNullOrEmpty(r.NewAppId) && string.Equals(r.NewAppId, installedAppId, StringComparison.OrdinalIgnoreCase))
                ?? records.LastOrDefault(r => string.Equals(r.NewPackageId, installedPackage, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The installed application id for a catalog app id on <paramref name="tvDuid"/>, when it was renamed there; else the id itself.</summary>
        public static string InstalledAppIdOf(string? json, string? tvDuid, string appId)
        {
            var dot = appId.IndexOf('.');
            var package = dot > 0 ? appId[..dot] : appId;
            var record = Find(json, tvDuid, package);
            if (record is null)
                return appId;
            return !string.IsNullOrEmpty(record.NewAppId) && string.Equals(record.OriginalAppId, appId, StringComparison.OrdinalIgnoreCase)
                ? record.NewAppId!
                : dot > 0 ? record.NewPackageId + appId[dot..] : record.NewPackageId;
        }
    }
}
