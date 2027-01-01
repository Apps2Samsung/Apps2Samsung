using Apps2Samsung.Catalog;
using Apps2Samsung.Models;

namespace Apps2Samsung.Install
{
    /// <summary>
    /// "Move to its own package id" (#1276): an app that sits on a TV under the package id made for
    /// another catalog file (the original under a fork's, <see cref="CatalogMatch.UnderAnotherFilesId"/>)
    /// is installed again under the id its package was built with, and the old copy is removed.
    /// <para>
    /// The TV keeps an app's data with its package id, so the move starts the app empty: its sign-in
    /// and settings on the TV go with the old copy. That is why it is a thing the user asks for and
    /// confirms, never something an update does by itself (an update lands on the copy that is there).
    /// </para>
    /// <para>
    /// Order: the new copy first, the old one only once the TV lists the new one. A failed install
    /// then leaves the TV as it was.
    /// </para>
    /// </summary>
    public static class OwnIdMove
    {
        /// <summary>What a move would do: the catalog file to install and the copy to remove afterwards.</summary>
        /// <param name="OldAppId">The application id the app has on the TV now.</param>
        /// <param name="OwnAppId">The application id it gets: the one its package declares.</param>
        public sealed record Plan(GitHubRelease Release, Asset Asset, string OldAppId, string OwnAppId);

        /// <summary>
        /// The move for <paramref name="app"/>, or null when there is none to make: the app is not
        /// under another file's id, or the TV already has an app under this package's own id (the
        /// install would go over that one, which is not what was asked).
        /// </summary>
        public static Plan? For(InstalledApp? app, CatalogMatch? match, IEnumerable<InstalledApp>? installed)
        {
            if (app is null || match is not { UnderAnotherFilesId: true } || string.IsNullOrWhiteSpace(app.TizenId))
                return null;
            var asset = BetaVersions.UpdateAsset(match);
            var own = asset.AppId?.Trim();
            if (string.IsNullOrWhiteSpace(own) || string.Equals(own, app.TizenId, StringComparison.OrdinalIgnoreCase))
                return null;
            var ownPackage = PackageOf(own);
            if (installed is null || installed.Any(a => string.Equals(PackageOf(a.TizenId), ownPackage, StringComparison.Ordinal)))
                return null;
            return new Plan(match.Release, asset, app.TizenId, own);
        }

        /// <summary>Whether the TV's list, read after the install, has the app under its own id: only then is the old copy removed.</summary>
        public static bool Landed(Plan plan, IEnumerable<InstalledApp>? installed) =>
            installed is not null && installed.Any(a => string.Equals(a.TizenId, plan.OwnAppId, StringComparison.OrdinalIgnoreCase));

        /// <summary>The package id of an application id: the part before the first dot.</summary>
        public static string PackageOf(string? appId)
        {
            var id = appId ?? string.Empty;
            var dot = id.IndexOf('.');
            return dot > 0 ? id[..dot] : id;
        }
    }
}
