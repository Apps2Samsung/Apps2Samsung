using System;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>One group of the Install screen's catalog: a category, or the search results.</summary>
    /// <param name="CategoryId">The category id, or <see cref="CatalogGroups.SearchId"/>.</param>
    /// <param name="Title">What the group title says.</param>
    /// <param name="Count">How many apps the category holds in all.</param>
    /// <param name="Rows">The apps shown: the first few, or all of them when expanded.</param>
    /// <param name="IsTruncated">True when the group holds more than it shows.</param>
    /// <param name="IsExpanded">True when the group shows everything it holds although it could truncate.</param>
    public sealed record CatalogGroup(
        string CategoryId,
        string Title,
        int Count,
        IReadOnlyList<GitHubRelease> Rows,
        bool IsTruncated,
        bool IsExpanded)
    {
        /// <summary>Whether the group gets a "Show all" / "Show less" action.</summary>
        public bool CanToggle => IsTruncated || IsExpanded;
    }

    /// <summary>How a category's page orders its apps.</summary>
    public enum CatalogSort { Name, Downloads, Newest }

    /// <summary>
    /// The catalog as short groups (#755, the Install screen): one group per category with the
    /// first few apps and a "Show all" that expands it in place, so seventy apps are a screen of
    /// headings instead of a long scroll. A search replaces the groups with one flat result list
    /// across every category. Both heads build their list from this.
    /// </summary>
    public static class CatalogGroups
    {
        /// <summary>How many apps a collapsed group shows.</summary>
        public const int PerGroup = 3;
        /// <summary>The category id of the search-results group.</summary>
        public const string SearchId = "search";
        /// <summary>The category id of the favorites group.</summary>
        public const string FavoritesId = "favorites";
        /// <summary>The category id of the most-downloaded group.</summary>
        public const string PopularId = "popular";
        /// <summary>The category id of the recently-added group.</summary>
        public const string RecentId = "recent";

        /// <param name="favorites">The apps the user starred, as <see cref="CatalogFavorites"/> keeps
        /// them: they lead the list as a group of their own, never truncated, while the categories
        /// keep them too.</param>
        /// <remarks>After the favorites comes "Most downloaded": every app with a download count,
        /// highest first, truncated like a category, so "Show all" is the whole catalog by
        /// downloads. Left out when no counts were loaded. Then "Recently added" (#1226): every
        /// app the catalog has an added date for, newest first, truncated the same way. Left out
        /// when no app has a date.</remarks>
        public static IReadOnlyList<CatalogGroup> Build(
            IReadOnlyCollection<GitHubRelease> all,
            string? query,
            ISet<string> expanded,
            Func<string, string> localize,
            ISet<string>? favorites = null)
        {
            var q = (query ?? string.Empty).Trim();
            if (q.Length > 0)
            {
                // The app's name or who makes it (#888): "that app by XYZ" finds XYZ's apps, also
                // where XYZ's is one fork among the variants of a grouped app.
                var hits = all.Where(r => Matches(r, q)).ToList();
                return new[] { new CatalogGroup(SearchId, localize("lblResults"), hits.Count, hits, false, true) };
            }

            var groups = new List<CatalogGroup>();
            if (favorites is { Count: > 0 })
            {
                var starred = all.Where(r => CatalogFavorites.IsFavorite(favorites, r, all)).ToList();
                if (starred.Count > 0)
                    groups.Add(new CatalogGroup(FavoritesId, localize("lblFavorites"), starred.Count, starred, false, false));
            }
            // An app with several releases listed (the Jellyfin history) carries one count: rank it once.
            // Two apps of one name are not that: TizenTube and the group "TizenTube" of its forks are both listed.
            var popular = all.Where(r => r.Downloads > 0)
                .OrderByDescending(r => r.Downloads)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .GroupBy(AppKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (popular.Count > 0)
                groups.Add(Truncatable(PopularId, localize("lblMostDownloaded"), popular.Count, popular, expanded));
            // The same once-per-app rule: the releases of a version history share one date.
            var recent = CatalogAdded.Newest(all.Where(r => r.Added is not null))
                .GroupBy(AppKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (recent.Count > 0)
                groups.Add(Truncatable(RecentId, localize("lblRecentlyAdded"), recent.Count, recent, expanded));
            foreach (var (id, count) in CommunityAppList.Counts(all))
            {
                if (id == AppCategories.All)
                    continue;
                var rows = CommunityAppList.Filter(all, id).ToList();
                groups.Add(Truncatable(id, AppCategories.DisplayName(id, localize), count, rows, expanded));
            }
            return groups;
        }

        // What makes two catalog entries releases of one app: the same name from the same repository
        // (as InstalledAppUpdates tells them apart, #1252). The name alone folded two apps into one card.
        private static string AppKey(GitHubRelease r) => (r.Name ?? string.Empty) + "\n" + (r.SourceUrl ?? string.Empty);

        /// <summary>A search hit: the app's name or who makes it, also where that maker's is one
        /// fork among the variants of a grouped app (#888).</summary>
        private static bool Matches(GitHubRelease r, string q) =>
            r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (r.Author?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
            || (r.HasVariants && r.Assets.Any(a => a.Author?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));

        /// <summary>The order a category's page opens in: the two ranked groups keep their ranking,
        /// a category is by name.</summary>
        public static CatalogSort DefaultSort(string categoryId) => categoryId switch
        {
            PopularId => CatalogSort.Downloads,
            RecentId => CatalogSort.Newest,
            _ => CatalogSort.Name,
        };

        /// <summary>
        /// One category as a page of its own (the desktop's "Show all"): every app it holds, in the
        /// order asked for, narrowed by a search inside the category. Null when the catalog has no
        /// such group (any more). <see cref="CatalogGroup.Count"/> is what the page lists.
        /// </summary>
        public static CatalogGroup? Category(
            IReadOnlyCollection<GitHubRelease> all,
            string categoryId,
            string? query,
            CatalogSort sort,
            Func<string, string> localize)
        {
            var group = Build(all, null, new HashSet<string> { categoryId }, localize)
                .FirstOrDefault(g => g.CategoryId == categoryId);
            if (group is null)
                return null;
            var q = (query ?? string.Empty).Trim();
            IEnumerable<GitHubRelease> rows = q.Length > 0 ? group.Rows.Where(r => Matches(r, q)) : group.Rows;
            rows = sort switch
            {
                CatalogSort.Downloads => rows.OrderByDescending(r => r.Downloads).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
                CatalogSort.Newest => CatalogAdded.Newest(rows),
                _ => rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            };
            var list = rows.ToList();
            return new CatalogGroup(categoryId, group.Title, list.Count, list, false, false);
        }

        private static CatalogGroup Truncatable(string id, string title, int count, List<GitHubRelease> rows, ISet<string> expanded)
        {
            var isExpanded = expanded.Contains(id);
            var truncated = rows.Count > PerGroup && !isExpanded;
            return new CatalogGroup(
                id,
                title,
                count,
                truncated ? rows.Take(PerGroup).ToList() : rows,
                truncated,
                isExpanded && rows.Count > PerGroup);
        }
    }
}
