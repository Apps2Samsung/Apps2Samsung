using System;
using System.Collections.Generic;
using System.Globalization;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;

namespace Apps2Samsung.Design
{
    /// <summary>One tag on a catalog row: a word at the start of the row's grey line.</summary>
    /// <param name="Text">What the row shows, with a capital first letter.</param>
    /// <param name="IsWarning">Amber (asks for care before installing) rather than the grey of plain information.</param>
    /// <param name="Tooltip">The longer explanation, for a head that has hover.</param>
    public sealed record CatalogTag(string Text, bool IsWarning, string? Tooltip);

    /// <summary>
    /// The tags of a catalog row, the same on every head (#1041 follow-up, option B): words at the
    /// start of the grey line under the name instead of chips next to it, so a long name never pushes
    /// them into the chevron. The warnings come first (18+, root, self-updating, Needs Tizen X), then
    /// "Closed source" and the pricing label ("Paid" or "Freemium", #1223), which are information
    /// only; the rest of the grey line shortens before a tag does.
    /// </summary>
    public static class CatalogTags
    {
        /// <param name="betaVersions">"Show beta versions" (#1191): an app with a beta gets a last, grey tag naming it.</param>
        public static IReadOnlyList<CatalogTag> For(GitHubRelease release, Version? tvVersion, Func<string, string> localize, bool betaVersions = false)
        {
            ArgumentNullException.ThrowIfNull(release);
            ArgumentNullException.ThrowIfNull(localize);
            var tags = new List<CatalogTag>();
            if (release.IsAdult)
                tags.Add(new CatalogTag(Capital(localize("lblAdultBadge")), true, localize("lblAdultOnly")));
            if (release.IsRoot)
                tags.Add(new CatalogTag(Capital(localize("lblRootBadge")), true, localize("lblRootPackage")));
            if (release.IsSelfUpdating)
                tags.Add(new CatalogTag(Capital(localize("lblSelfUpdatingBadge")), true, localize("lblSelfUpdatingPackage")));
            if (TizenRequirement.NoneFits(release, tvVersion))
                tags.Add(new CatalogTag(string.Format(CultureInfo.CurrentCulture, localize("lblNeedsTizenBadge"), TizenRequirement.Lowest(release.Assets)), true, null));
            if (release.IsClosedSource)
                tags.Add(new CatalogTag(Capital(localize("lblClosedSourceBadge")), false, localize("lblClosedSourcePackage")));
            // Pricing (#1223): one of the two at most; a free app gets no tag.
            if (release.IsPaid)
                tags.Add(new CatalogTag(Capital(localize("lblPaidBadge")), false, localize("lblPaidPackage")));
            else if (release.IsFreemium)
                tags.Add(new CatalogTag(Capital(localize("lblFreemiumBadge")), false, localize("lblFreemiumPackage")));
            if (betaVersions && BetaVersions.Label(release) is { } beta)
                tags.Add(new CatalogTag(string.Format(CultureInfo.CurrentCulture, localize("lblBetaLabel"), beta), false, localize("hintBetaVersion")));
            return tags;
        }

        // "self-updating" reads as a tag at the start of a line: "Self-updating".
        private static string Capital(string text) =>
            string.IsNullOrEmpty(text) ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }
}
