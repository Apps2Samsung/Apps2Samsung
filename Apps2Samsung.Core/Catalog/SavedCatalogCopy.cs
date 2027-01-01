using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Apps2Samsung.Catalog
{
    /// <summary>
    /// The catalog on screen is the copy this machine saved earlier: neither apps2samsung.com nor
    /// the GitHub API answered, so <see cref="Apps2Samsung.Helpers.Core.AddLatestRelease"/> served
    /// the last snapshot from disk, however old. The heads say so, with the day it was saved, so
    /// a list that lacks a newer version explains itself.
    /// </summary>
    public static class SavedCatalogCopy
    {
        public const string NoticeKey = "statusCatalogSavedCopy";

        /// <summary>The oldest saved copy among one load's providers; null when none came from disk.</summary>
        public static DateTimeOffset? Oldest(IEnumerable<DateTimeOffset?> savedAt)
        {
            var saved = savedAt.Where(s => s is not null).Select(s => s!.Value).ToList();
            return saved.Count == 0 ? null : saved.Min();
        }

        /// <summary>The line for the user, or null when the catalog was read from the server.</summary>
        public static string? Notice(DateTimeOffset? savedAt, Func<string, string> localize) =>
            savedAt is { } at
                ? string.Format(localize(NoticeKey), at.ToLocalTime().ToString("d", CultureInfo.CurrentCulture))
                : null;
    }
}
