using System;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// What an app's sheet says about the file that is selected in it. For an app with one file
    /// that is what the entry says. A grouped app can fold files from several repositories (forks
    /// by different people, with their own description and screenshot), and its entry carries the
    /// details of one of them: the sheet then described one app while another was about to be
    /// installed. Here every detail follows the selected file, and nothing is borrowed from another
    /// repository in the group. The list row keeps the entry's own values: nothing is selected there.
    /// </summary>
    public static class VariantDetails
    {
        public static string Description(GitHubRelease release, Asset? asset) =>
            Variant(release, asset) is { } own
                ? own.Description ?? Sibling(release, own, a => a.Description) ?? string.Empty
                : release.Description;

        /// <summary>The selected file's screenshot; for a grouped app, never that of another repository.</summary>
        public static string? PreviewImage(GitHubRelease release, Asset? asset) =>
            Variant(release, asset) is { } own
                ? own.PreviewImage ?? Sibling(release, own, a => a.PreviewImage)
                : release.PreviewImage;

        public static string? SourceUrl(GitHubRelease release, Asset? asset) =>
            Variant(release, asset)?.SourceUrl ?? release.SourceUrl;

        public static string? Author(GitHubRelease release, Asset? asset) =>
            Variant(release, asset) is { SourceUrl: not null } own ? own.Author : release.Author;

        /// <summary>Both files are listed for the same catalog repository; false when either has none.</summary>
        public static bool SameRepository(Asset a, Asset b) =>
            !string.IsNullOrEmpty(a.CatalogRepo) && string.Equals(a.CatalogRepo, b.CatalogRepo, StringComparison.OrdinalIgnoreCase);

        // The file, when it is one variant of a grouped app the catalog knows the repository of.
        private static Asset? Variant(GitHubRelease release, Asset? asset) =>
            release.HasVariants && asset is { CatalogRepo.Length: > 0 } ? asset : null;

        // What another file of the same repository says, for a file whose own entry leaves it out.
        private static string? Sibling(GitHubRelease release, Asset own, Func<Asset, string?> detail) =>
            release.Assets.Where(a => !ReferenceEquals(a, own) && SameRepository(a, own)).Select(detail).FirstOrDefault(v => !string.IsNullOrEmpty(v));
    }
}
