using Apps2Samsung.Catalog;
using Apps2Samsung.Models;

namespace Apps2Samsung.Cli.Commands;

public static class CatalogCommand
{
    /// <param name="Tizen">The Tizen version the file asks for ("6.0"), from the catalog; null when it does not say (TV-Store#47).</param>
    /// <param name="Beta">The file's beta version (#1191), listed with --beta; `install --beta` installs it.</param>
    /// <param name="Description">With <paramref name="Author"/> and <paramref name="Source"/>: what this file's own catalog entry says, only
    /// for an app whose variants come from more than one repository (forks). The entry's own description, author and source are those of one of them.</param>
    public sealed record FileInfo(string File, string? Variant, string? Version, long Size, bool Default, IReadOnlyList<SettingInfo>? Settings, string? Tizen = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Beta = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Description = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Author = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Source = null);
    public sealed record SettingInfo(string Key, string Label, string Type, bool Required, string? Pattern, string? HelpUrl,
        string? Default, long? Min, long? Max, IReadOnlyList<long>? Disallow);
    /// <param name="OwnSource">True for an app from a source the user added (`sources`, --source), not the catalog.</param>
    public sealed record Entry(string Name, string Category, string Description, bool RequiresPartner, bool HasVariants, bool Adult, bool Root,
        string? Tag, string? Published, string? Author, string? Source, long? Downloads, IReadOnlyList<FileInfo> Files, bool OwnSource = false,
        bool ClosedSource = false, bool SelfUpdating = false,
        string From = "Official", bool Installable = true,
        bool Paid = false, bool Freemium = false,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Added = null)
    {
        /// <summary>The line under a self-updating app (#1016), as the apps show it on the app sheet.</summary>
        public const string SelfUpdatingNote =
            "This app downloads and runs newer versions of itself after install. Only the version installed from the catalogue is scanned.";
    }

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        s.Out.Progress("Loading the app catalog…");
        var catalog = await s.Catalog.LoadAsync(s.Options.AllVersions, ct);
        if (catalog.FailedProviders > 0)
            s.Out.Warn($"{catalog.FailedProviders} source(s) could not be read; their apps are missing from this list");
        // A catalog in a newer format than this build knows (tizen-community-packages docs/catalog.md).
        if (CatalogSchema.Notice(s.Strings.GetString) is { } newer)
            s.Out.Warn(newer);

        // Adult-only entries are left out unless asked for, as the apps do until the user opts in (#850).
        // Closed-source apps are listed, as in the apps by default (#1016), with a "closed source" flag.
        // The apps of a plugin that was turned off are left out too (`plugins`).
        IEnumerable<GitHubRelease> entries = Apps2Samsung.Plugins.StorePlugins.Visible(
            CommunityAppList.Visible(catalog.Entries, s.Options.Adult), await PluginsCommand.HiddenAsync(s, ct));
        if (!string.IsNullOrWhiteSpace(s.Options.Category))
        {
            var id = AppCategories.Normalize(s.Options.Category);
            // A typo used to list the "other" category without a word (#1128).
            if (!AppCategories.Ordered.Contains(AppCategories.Clean(s.Options.Category)))
                return s.Out.Fail($"unknown category '{s.Options.Category}'. The categories: {string.Join(", ", AppCategories.Ordered)}", Output.Usage);
            entries = CommunityAppList.Filter(entries, id);
        }
        var words = s.Options.Arguments;
        if (words.Count > 0)
            entries = entries.Where(e => words.All(w =>
                e.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                e.Description.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                // A fork among the variants is found by its own description too.
                (e.HasVariants && e.Assets.Any(a => a.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) == true))));

        // --sort added (#1226): newest in the catalog first, apps without a date last. --popular is --sort downloads.
        var sort = s.Options.Sort?.Trim().ToLowerInvariant() ?? (s.Options.Popular ? "downloads" : null);
        if (sort is not (null or "added" or "downloads"))
            return s.Out.Fail($"unknown order '{s.Options.Sort}'. The orders: added, downloads", Output.Usage);
        if (sort == "downloads")
            entries = entries.OrderByDescending(e => e.Downloads);
        else if (sort == "added")
            entries = CatalogAdded.Newest(entries);
        var list = entries.Select(e => ToEntry(e, s.Options.Beta)).ToList();
        var text = new List<string>();
        if (list.Count == 0)
            text.Add("No app matches.");
        foreach (var e in list)
        {
            var flags = (e.RequiresPartner ? " (partner certificate)" : "") + (e.Adult ? " (18+)" : "") + (e.Root ? " (root)" : "")
                + (e.SelfUpdating ? " (self-updating)" : "") + (e.ClosedSource ? " (closed source)" : "")
                + (e.Paid ? " (paid)" : e.Freemium ? " (freemium)" : "")
                + (e.From == "Official" ? "" : $" ({e.From}{(e.Installable ? "" : ", not installable now")})");
            text.Add($"{e.Name}  [{e.Category}]{flags}{(e.Downloads is { } n ? $"  {n:N0} downloads" : "")}{(sort == "added" && e.Added is not null ? $"  added {e.Added}" : "")}");
            // Forks from several repositories: each file below says what it is, not the first for all.
            if (e.Description.Length > 0 && !e.Files.Any(f => f.Description is not null))
                text.Add($"    {e.Description}");
            if (e.SelfUpdating)
                text.Add($"    {Entry.SelfUpdatingNote}");
            if (e.Files.Count > 1 || e.Files.Any(f => f.Settings is not null))
            {
                foreach (var f in e.Files)
                {
                    var label = f.Variant is not null ? $"{f.Variant}: {f.File}" : f.File;
                    var version = f.Version is not null ? $" v{f.Version}" : "";
                    var tizen = f.Tizen is not null ? $"  Tizen {f.Tizen}+" : "";
                    text.Add($"    - {label}{version}{(f.Default ? " (default)" : "")}{tizen}{(f.Author is not null ? $"  by {f.Author}" : "")}");
                    if (f.Description is not null)
                        text.Add($"        {f.Description}");
                    if (f.Settings is not null)
                        foreach (var st in f.Settings)
                            text.Add($"        --set {st.Key}=…  {st.Label}{(st.Required ? "" : st.Default is null ? " (optional)" : $" (optional, default {st.Default})")}{(st.HelpUrl is null ? "" : $"  see {st.HelpUrl}")}");
                }
            }
            else if (e.Files.Count == 1)
            {
                // The package's own version when the catalog knows it, else the release tag.
                var version = e.Files[0].Version is not null ? $"v{e.Files[0].Version}" : e.Tag;
                var tizen = e.Files[0].Tizen is not null ? $"Tizen {e.Files[0].Tizen}+" : null;
                var beta = e.Files[0].Beta is not null ? $"beta {e.Files[0].Beta} (install --beta)" : null;
                if (version is not null || tizen is not null || beta is not null)
                    text.Add($"    {string.Join("  ", new[] { version, tizen, beta }.Where(x => x is not null))}");
            }
        }
        if (list.Count > 0)
            text.Add($"{list.Count} app(s). Install one with: apps2samsung-cli install \"<name>\" --tv <ip>");
        return s.Out.Result(new { ok = true, count = list.Count, apps = list }, text, rich: Views.Catalog(list, s.Out.Width, s.Out.Unicode, added: sort == "added"));
    }

    public static Entry ToEntry(GitHubRelease r, bool beta = false)
    {
        // Forks folded into one app: every file then says whose it is and what it is (VariantDetails).
        var forks = r.HasVariants && r.Assets.Select(a => a.CatalogRepo).Where(repo => !string.IsNullOrEmpty(repo))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        var files = r.Assets.Select(a => new FileInfo(
            a.FileName,
            string.IsNullOrWhiteSpace(a.Variant) ? null : a.Variant,
            a.PackageVersion,
            a.Size,
            a.IsDefault || (r.Assets.Count == 1),
            a.UserSettings is null ? null : a.UserSettings.Fields.Select(f =>
                new SettingInfo(f.Key, f.Label, f.Type, f.Required, f.Pattern, a.UserSettings.HelpUrl,
                    f.Default, f.Min, f.Max, f.Disallow)).ToList(),
            string.IsNullOrWhiteSpace(a.RequiredVersion) ? null : a.RequiredVersion,
            beta ? BetaVersions.Label(a) : null,
            forks && VariantDetails.Description(r, a) is { Length: > 0 } description ? description : null,
            forks ? VariantDetails.Author(r, a) : null,
            forks ? VariantDetails.SourceUrl(r, a) : null)).ToList();
        var published = DateTime.TryParse(r.PublishedAt, out var date) ? date.ToString("yyyy-MM-dd") : null;
        return new Entry(r.Name, AppCategories.Normalize(r.Category), r.Description, r.RequiresPartner, r.HasVariants, r.IsAdult, r.IsRoot,
            string.IsNullOrWhiteSpace(r.TagName) ? null : r.TagName, published, r.Author, r.SourceUrl,
            r.Downloads > 0 ? r.Downloads : null, files, r.IsUserSource, r.IsClosedSource, r.IsSelfUpdating,
            SourcesCommand.Label(r.Source), r.Source.CanInstall, r.IsPaid, r.IsFreemium, CatalogAdded.Text(r.Added));
    }
}
