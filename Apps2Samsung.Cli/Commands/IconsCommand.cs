using System.Text.Json;
using System.Text.RegularExpressions;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;
using Apps2Samsung.Packaging;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>icons</c>: the user's own launcher icon per app (#975), the map Core's
/// <see cref="CustomIconPackagePatcher"/> reads at install, kept in the desktop app's settings.json
/// so the desktop's Settings > App icons and the CLI share one list. <c>icons</c> lists the
/// choices, <c>icons set &lt;app|file.wgt&gt; &lt;image.png&gt;</c> stores one, <c>icons reset &lt;app&gt;</c>
/// drops one. Nothing here talks to a TV: the icon goes into the package the next time it installs.
/// </summary>
public static class IconsCommand
{
    /// <param name="App">The key: the part of the package's file name the icon applies to.</param>
    /// <param name="Icon">The image file, or "oblong" for the desktop's bundled 16:9 tile.</param>
    /// <param name="Applies">False when an install from here leaves the package's own icon: the file is gone, or the choice is the desktop's tile.</param>
    /// <param name="Title">The launcher title the desktop app set for the same app, when there is one.</param>
    public sealed record Entry(string App, string? Icon, bool Applies, string? Title = null);

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    // Where a version or a build date starts in a file name: "-10.11.z", "_v3.1.1", "-2026-12-12".
    private static readonly Regex VersionPart = new(@"[-_ .]v?\d+[._-]\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var verb = s.Options.Arguments.Count > 0 ? s.Options.Arguments[0].ToLowerInvariant() : "list";
        return verb switch
        {
            "list" or "ls" => List(s),
            "set" or "add" => await SetAsync(s, ct),
            "reset" or "remove" or "rm" or "clear" => await ResetAsync(s, ct),
            _ => s.Out.Fail($"unknown icons verb '{verb}'\n{Help.For("icons")}", Output.Usage),
        };
    }

    // ---- the key ----

    /// <summary>
    /// What a package's file name is matched on. The patcher applies a choice to every file whose name
    /// contains the key, so the key is the name without its version: "Moonfin_Tizen_Legacy_v3.1.1.wgt"
    /// gives "Moonfin_Tizen_Legacy", and the next release still gets the icon. A name with no version
    /// in it is the key as it is.
    /// </summary>
    public static string KeyOf(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).Trim();
        var version = VersionPart.Match(stem);
        var key = version.Success ? stem[..version.Index].TrimEnd('-', '_', ' ', '.') : stem;
        return key.Length >= 3 ? key : stem;
    }

    /// <summary>
    /// The keys of a catalog app, so that every .wgt variant it offers gets the icon: what the
    /// variants' names start with when that says which app it is ("Moonfin_Tizen" for Legacy, Oblong
    /// and Regular), else one key per file. Empty for a native (.tpk only) app.
    /// </summary>
    public static IReadOnlyList<string> KeysOf(GitHubRelease release) => KeysOf(release.Assets.Select(a => a.FileName));

    public static IReadOnlyList<string> KeysOf(IEnumerable<string> fileNames)
    {
        var keys = fileNames
            .Where(f => f.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase))
            .Select(KeyOf)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (keys.Count < 2)
            return keys;
        var shared = keys[0];
        foreach (var key in keys.Skip(1))
        {
            var n = 0;
            while (n < shared.Length && n < key.Length && char.ToUpperInvariant(shared[n]) == char.ToUpperInvariant(key[n]))
                n++;
            shared = shared[..n];
        }
        shared = shared.TrimEnd('-', '_', ' ', '.');
        return shared.Length >= 4 ? new[] { shared } : keys;
    }

    /// <summary>The icon an install of <paramref name="packageFileName"/> gets, as the patcher decides it; null for the package's own.</summary>
    public static string? IconFor(string iconsJson, string packageFileName)
    {
        foreach (var (key, value) in Load(iconsJson))
        {
            if (string.IsNullOrWhiteSpace(value) || !packageFileName.Contains(key, StringComparison.OrdinalIgnoreCase))
                continue;
            // The desktop's bundled tile: this head has none.
            if (string.Equals(value, CustomIconPackagePatcher.OblongValue, StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.Exists(value))
                return value;
        }
        return null;
    }

    // ---- list ----

    private static int List(CliServices s)
    {
        var icons = Load(s.Desktop.CustomAppIconsJson);
        var titles = Load(s.Desktop.CustomAppTitlesJson);
        var entries = icons.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .Select(kv => new Entry(kv.Key, kv.Value, !IsOblong(kv.Value) && File.Exists(kv.Value), titles.GetValueOrDefault(kv.Key)))
            .Concat(titles.Where(kv => !string.IsNullOrWhiteSpace(kv.Value) && !icons.ContainsKey(kv.Key))
                .Select(kv => new Entry(kv.Key, null, false, kv.Value)))
            .OrderBy(e => e.App, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (entries.Count == 0)
            return s.Out.Result(new { ok = true, icons = entries },
                new[] { "No app has an icon of your own. `icons set <app> <image.png>` gives one to a catalog app or a .wgt file." });
        var text = new List<string>();
        foreach (var e in entries)
        {
            if (e.Icon is null)
                text.Add($"{e.App}  its own icon");
            else if (IsOblong(e.Icon))
                text.Add($"{e.App}  the desktop app's 16:9 tile, used by the desktop app only");
            else
            {
                text.Add($"{e.App}  {Path.GetFileName(e.Icon)}{(e.Applies ? "" : "  (the file is gone, so the app's own icon is used)")}");
                text.Add($"    {e.Icon}");
            }
            if (e.Title is not null)
                text.Add($"    title \"{e.Title}\", set in the desktop app");
        }
        return s.Out.Result(new { ok = true, icons = entries }, text, rich: Views.Sources(text, s.Out.Unicode));
    }

    // ---- set ----

    private static async Task<int> SetAsync(CliServices s, CancellationToken ct)
    {
        if (s.Options.Arguments.Count < 3)
            return s.Out.Fail("usage: apps2samsung-cli icons set <app|file.wgt> <image.png>", Output.Usage);
        var target = s.Options.Arguments[1].Trim();
        var image = s.Options.Arguments[2].Trim();

        if (!File.Exists(image))
            return s.Out.Fail($"No such file: {Path.GetFullPath(image)}");
        if (!IsPng(image))
            return s.Out.Fail($"{Path.GetFileName(image)} is not a PNG image. The TV's launcher reads the app's icon as a PNG, so convert it first.");

        var (exit, name, keys) = await ResolveAsync(s, target, ct);
        if (keys is null)
            return exit;

        // A copy of our own: the picked file may sit in Downloads and be gone by the next install.
        var folder = Path.Combine(CliPaths.DataDir, "app-icons");
        Directory.CreateDirectory(folder);
        var safe = string.Concat(keys[0].Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        var stored = Path.Combine(folder, safe + ".png");
        if (!string.Equals(Path.GetFullPath(image), stored, StringComparison.Ordinal))
            File.Copy(image, stored, overwrite: true);

        var icons = Load(s.Desktop.CustomAppIconsJson);
        foreach (var key in keys)
            icons[key] = stored;
        s.Desktop.CustomAppIconsJson = JsonSerializer.Serialize(icons);

        return s.Out.Result(new { ok = true, set = new { app = name, keys, icon = stored } }, new[]
        {
            $"{name} gets {Path.GetFileName(image)} as its icon from the next install on.",
            $"A copy already on the TV keeps its icon until it is installed again: apps2samsung-cli install {Shell.Quote(target)} --tv <ip>",
        });
    }

    // ---- reset ----

    private static async Task<int> ResetAsync(CliServices s, CancellationToken ct)
    {
        if (s.Options.Arguments.Count < 2)
            return s.Out.Fail("icons reset needs the app whose icon goes back to its own", Output.Usage);
        var target = s.Options.Arguments[1].Trim();
        var icons = Load(s.Desktop.CustomAppIconsJson);

        // The name as `icons` lists it first, so a reset needs no catalog; then the app by its catalog name.
        var keys = icons.Keys.Where(k => string.Equals(k, target, StringComparison.OrdinalIgnoreCase)).ToList();
        var name = target;
        if (keys.Count == 0 && target.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase))
            keys = icons.Keys.Where(k => string.Equals(k, KeyOf(target), StringComparison.OrdinalIgnoreCase)).ToList();
        if (keys.Count == 0 && icons.Count > 0)
        {
            var (exit, resolved, appKeys) = await ResolveAsync(s, target, ct, $"No app called '{target}' has an icon of your own; `apps2samsung-cli icons` lists the apps that do.");
            if (appKeys is null)
                return exit;
            name = resolved;
            keys = icons.Keys.Where(k => appKeys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        }
        if (keys.Count == 0)
            return s.Out.Fail($"{name} has no icon of your own; `apps2samsung-cli icons` lists the apps that do.");

        var files = keys.Select(k => icons[k]).Distinct(StringComparer.Ordinal).ToList();
        foreach (var key in keys)
            icons.Remove(key);
        s.Desktop.CustomAppIconsJson = icons.Count == 0 ? string.Empty : JsonSerializer.Serialize(icons);

        // Our own copy goes with it, unless another app still uses it; a file the desktop app picked is the user's.
        var folder = Path.Combine(CliPaths.DataDir, "app-icons") + Path.DirectorySeparatorChar;
        foreach (var file in files)
        {
            if (!file.StartsWith(folder, StringComparison.Ordinal) || icons.Values.Contains(file, StringComparer.Ordinal))
                continue;
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return s.Out.Result(new { ok = true, reset = new { app = name, keys } }, new[]
        {
            $"{name} goes back to its own icon from the next install on.",
        });
    }

    // ---- the pieces ----

    /// <summary>The app a command names: a .wgt file by its name, or a catalog app as `install` finds it. Keys null with the exit code when it stops.</summary>
    private static async Task<(int Exit, string Name, IReadOnlyList<string>? Keys)> ResolveAsync(CliServices s, string target, CancellationToken ct, string? notFound = null)
    {
        if (target.EndsWith(".tpk", StringComparison.OrdinalIgnoreCase))
            return (s.Out.Fail("a native .tpk app's icon cannot be swapped; an icon of your own goes into .wgt web apps only", Output.Usage), target, null);
        if (target.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase))
            return (Output.Ok, Path.GetFileName(target), new[] { KeyOf(target) });

        s.Out.Progress("Loading the app catalog…");
        var catalog = await s.Catalog.LoadAsync(false, ct);
        var visible = CommunityAppList.Visible(catalog.Entries, s.Options.Adult).ToList();
        if (!string.IsNullOrWhiteSpace(s.Options.From))
            visible = visible.Where(e => SourcesCommand.Matches(e.Source, s.Options.From)).ToList();
        var (match, candidates) = CatalogLoader.Find(visible, target);
        if (match is null)
            return (candidates.Count == 0
                ? s.Out.Fail(notFound ?? $"No catalog app matches '{target}'. `apps2samsung-cli catalog {target}` searches descriptions too; for a file of your own, give its .wgt name.")
                : s.Out.Fail($"'{target}' matches several apps; use the exact name: {string.Join(" | ", candidates.Select(c => c.Name))}",
                    details: new { candidates = candidates.Select(c => c.Name) }), target, null);
        // Every source that offers the app under this name: the icon is the user's choice for the app, whoever ships it.
        var keys = KeysOf(candidates.SelectMany(c => c.Assets).Select(a => a.FileName));
        if (keys.Count == 0)
            return (s.Out.Fail($"{match.Name} is a native app (.tpk): its icon cannot be swapped. An icon of your own goes into .wgt web apps only."), match.Name, null);
        return (Output.Ok, match.Name, keys);
    }

    private static bool IsOblong(string? value) => string.Equals(value, CustomIconPackagePatcher.OblongValue, StringComparison.OrdinalIgnoreCase);

    private static bool IsPng(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[PngSignature.Length];
            return file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.AsSpan().SequenceEqual(PngSignature);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The map as the patcher reads it; one that does not parse reads as empty.</summary>
    public static Dictionary<string, string> Load(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return map;
        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, string>>(json) is { } parsed)
                foreach (var (key, value) in parsed)
                    map[key] = value;
        }
        catch (JsonException)
        {
        }
        return map;
    }
}
