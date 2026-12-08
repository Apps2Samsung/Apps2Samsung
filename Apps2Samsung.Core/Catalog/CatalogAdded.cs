using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// When an app was added to the community catalog (#1226): the catalog's <c>added</c> date per
    /// file, read here, and the "newest first" order and the "New" label built on it. An app without
    /// a date (an older bundle, an independent repository, a user source) counts as old.
    /// </summary>
    public static class CatalogAdded
    {
        /// <summary>How long an app keeps its "New" label after the day it was added.</summary>
        public const int NewForDays = 14;

        /// <summary>The catalog's <c>added</c> value (a UTC date, <c>yyyy-MM-dd</c>), or null when it is missing or not a date.</summary>
        public static DateOnly? Parse(string? added) =>
            DateOnly.TryParseExact(added?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;

        /// <summary><c>yyyy-MM-dd</c>, as the catalog writes it; null for an app without a date.</summary>
        public static string? Text(DateOnly? added) => added?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>
        /// The date of an app with several files: the earliest of them, so a new variant does not
        /// make an old app new. Null when any file has no date: that file was there before dates were.
        /// </summary>
        public static DateOnly? OfGroup(IReadOnlyCollection<Asset> files)
        {
            if (files.Count == 0 || files.Any(f => f.Added is null))
                return null;
            return files.Min(f => f.Added);
        }

        /// <summary>Newest first, the name as the tie-breaker; apps without a date come last, by name.</summary>
        public static IEnumerable<GitHubRelease> Newest(IEnumerable<GitHubRelease> apps) =>
            apps.OrderByDescending(r => r.Added ?? DateOnly.MinValue)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True for an app added in the last <see cref="NewForDays"/> days. A date one day ahead still
        /// counts (the catalog's date is UTC, the caller's clock may not be); one further ahead does not.
        /// </summary>
        public static bool IsRecent(GitHubRelease release, DateOnly today)
        {
            if (release.Added is not { } added)
                return false;
            var age = today.DayNumber - added.DayNumber;
            return age is >= -1 and <= NewForDays;
        }

        /// <summary>Today as the catalog counts days (UTC).</summary>
        public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    }
}
