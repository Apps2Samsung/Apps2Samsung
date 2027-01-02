using System;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// Which catalog apps the user starred (#755 favorites). A favorite is kept as the app's name
    /// and where it comes from, because two apps can share a name: TizenTube itself and the group
    /// "TizenTube" of its forks are both listed, and a star on one lit both (#1252).
    /// </summary>
    /// <remarks>
    /// Both heads keep the set as one ';'-separated setting. Before #1252 an entry was the name
    /// alone; such an entry still stars every app of that name, and turns into exact entries the
    /// first time one of them is unstarred, so nobody loses a favorite to the new form.
    /// </remarks>
    public static class CatalogFavorites
    {
        // Between the name and the source. A tab is in no app name and in no address.
        private const char Separator = '\t';
        // What stands for the source of a grouped app: its files come from several repositories,
        // and which one the group is stamped with depends on the order the catalog lists them in.
        private const string GroupSource = "group";

        /// <summary>The entry that stars exactly this app: its name and its repository, or for a
        /// grouped app its name and the fact that it is the group. A copy of the app from a source
        /// the user added (#1018) is a row of its own, so its entry names that source too.</summary>
        public static string Key(GitHubRelease release)
        {
            var where = release.IsGroup ? GroupSource : release.SourceUrl ?? string.Empty;
            if (release.Source.Kind != CatalogSourceKind.Official)
                where += Separator + release.Source.Key;
            // The setting is one ';'-separated line.
            return (release.Name ?? string.Empty) + Separator + where.Replace(';', ',');
        }

        /// <summary>Whether <paramref name="release"/> is starred.</summary>
        /// <param name="favorites">The stored entries.</param>
        /// <param name="release">The app asked about.</param>
        /// <param name="all">The catalog as listed, to tell whether a name is one app or several.</param>
        public static bool IsFavorite(ISet<string> favorites, GitHubRelease release, IReadOnlyCollection<GitHubRelease> all)
        {
            if (favorites.Count == 0)
                return false;
            var name = release.Name ?? string.Empty;
            if (favorites.Contains(Key(release)) || favorites.Contains(name))
                return true;
            // An app whose repository moved keeps its star, as long as the name still means one app.
            return Orphans(favorites, name, all).Count > 0 && IsOnlyAppOfItsName(release, all);
        }

        /// <summary>Stars or unstars <paramref name="release"/>, and nothing else of its name.</summary>
        public static void Set(ISet<string> favorites, GitHubRelease release, bool isFavorite, IReadOnlyCollection<GitHubRelease> all)
        {
            var name = release.Name ?? string.Empty;
            var key = Key(release);
            if (isFavorite)
            {
                favorites.Add(key);
                return;
            }
            favorites.Remove(key);
            // An entry from before #1252 starred every app of the name: the others keep their star.
            if (favorites.Remove(name))
            {
                foreach (var other in all.Where(r => SameName(r, name)).Select(Key).Where(k => !SameKey(k, key)))
                    favorites.Add(other);
            }
            // The star this app had through an entry for a repository it has left.
            if (IsOnlyAppOfItsName(release, all))
            {
                foreach (var orphan in Orphans(favorites, name, all))
                    favorites.Remove(orphan);
            }
        }

        // The exact entries for this name that no listed app answers to.
        private static List<string> Orphans(ISet<string> favorites, string name, IReadOnlyCollection<GitHubRelease> all)
        {
            var prefix = name + Separator;
            var candidates = favorites.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count == 0)
                return candidates;
            var listed = new HashSet<string>(all.Where(r => SameName(r, name)).Select(Key), StringComparer.OrdinalIgnoreCase);
            return candidates.Where(f => !listed.Contains(f)).ToList();
        }

        // Several releases of one app (a version history) share a key, so they count as one.
        private static bool IsOnlyAppOfItsName(GitHubRelease release, IReadOnlyCollection<GitHubRelease> all)
        {
            var name = release.Name ?? string.Empty;
            var key = Key(release);
            return all.Where(r => SameName(r, name)).All(r => SameKey(Key(r), key));
        }

        private static bool SameName(GitHubRelease release, string name) =>
            string.Equals(release.Name ?? string.Empty, name, StringComparison.OrdinalIgnoreCase);

        private static bool SameKey(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
