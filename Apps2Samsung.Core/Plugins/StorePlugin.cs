using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Apps2Samsung.Plugins
{
    /// <summary>The package a plugin's apps need (its <c>runtime</c>): a head says whether the TV has it.</summary>
    public sealed record StorePluginRuntime(string PackageId, string Name, string Missing);

    /// <summary>
    /// A plugin (TV-Store#206): a space of its own in the catalog for one category, described by its
    /// maker in one JSON file at the maker's own address. Nothing about any one plugin is in the
    /// heads' code: the card, the texts and the colours all come from this file, checked field by
    /// field. TV-Store reads the same file with the same rules (its <c>service/plugins.js</c>).
    /// </summary>
    /// <param name="Colors">Every key of <see cref="StorePluginFile.ColorKeys"/>, each <c>#RRGGBB</c>.</param>
    /// <param name="Script">The https address of the plugin's own code, or empty. The heads never run it:
    /// it runs on the TV only, in TV-Store's closed frame.</param>
    public sealed record StorePlugin(
        string Id, string Name, string By, string Mark, string Tagline, string Description, string Badge,
        string Category, string Heading, IReadOnlyDictionary<string, string> Colors, StorePluginRuntime? Runtime,
        string Script, string Url)
    {
        public bool HasScript => Script.Length > 0;

        /// <summary>The host the file came from, as shown next to the plugin's name.</summary>
        public string Domain => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : string.Empty;
    }

    /// <summary>A plugin file that is not a plugin; the message says which rule it breaks.</summary>
    public sealed class StorePluginException : Exception
    {
        public StorePluginException(string message) : base(message) { }
    }

    /// <summary>Reads and checks a plugin file. Nothing in it is passed on unchecked.</summary>
    public static class StorePluginFile
    {
        public const int KnownSchema = 1;
        public const int MaxBytes = 64 * 1024;

        /// <summary>The colours a plugin may set; one left out is <see cref="DefaultColors"/>'s.</summary>
        public static readonly IReadOnlyList<string> ColorKeys = new[]
            { "ground", "panel", "panelFocus", "accent", "accentStrong", "text", "body", "muted", "markGround" };

        public static readonly IReadOnlyDictionary<string, string> DefaultColors = new Dictionary<string, string>
        {
            ["ground"] = "#0D1B2A", ["panel"] = "#1F2C3A", ["panelFocus"] = "#2B3A4B", ["accent"] = "#2DD4BF", ["accentStrong"] = "#2DD4BF",
            ["text"] = "#F4F7FB", ["body"] = "#9FB0C6", ["muted"] = "#9FB0C6", ["markGround"] = "#142638",
        };

        private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{1,31}$", RegexOptions.CultureInvariant);
        private static readonly Regex ColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);
        private static readonly Regex PackagePattern = new("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex UrlPattern = new(@"^https://[A-Za-z0-9.-]+(:\d+)?(/[^\s""'<>\\]*)?$", RegexOptions.CultureInvariant);
        private static readonly Regex Control = new(@"[\u0000-\u001f\u007f]+", RegexOptions.CultureInvariant);

        public static bool IsId(string? id) => id is not null && IdPattern.IsMatch(id);

        /// <summary>An https address without a user name in it, or empty.</summary>
        public static string HttpsUrl(string? value)
        {
            var s = (value ?? string.Empty).Trim();
            return s.Length <= 500 && UrlPattern.IsMatch(s) ? s : string.Empty;
        }

        /// <summary>The plugin <paramref name="json"/> describes, fetched from <paramref name="url"/>.</summary>
        /// <exception cref="StorePluginException">The file is not a plugin.</exception>
        public static StorePlugin Parse(string json, string url)
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
                throw new StorePluginException($"the plugin file is larger than {MaxBytes} bytes");
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json.TrimStart('\uFEFF')); }
            catch (JsonException e) { throw new StorePluginException($"the plugin file is not JSON ({e.Message})"); }
            using (doc)
            {
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object)
                    throw new StorePluginException("the plugin file is not an object");
                if (!o.TryGetProperty("schemaVersion", out var v) || !v.TryGetInt32(out var version) || version < 1)
                    throw new StorePluginException("the plugin file names no schemaVersion");
                if (version > KnownSchema)
                    throw new StorePluginException($"the plugin file is format version {version}, this version knows {KnownSchema}: update Apps2Samsung");
                var id = Text(o, "id", 40);
                if (!IdPattern.IsMatch(id))
                    throw new StorePluginException("the plugin's id must be 2 to 32 of a-z, 0-9 and -");
                var name = Text(o, "name", 40);
                if (name.Length == 0)
                    throw new StorePluginException("the plugin has no name");
                var category = Text(o, "category", 40);
                if (!IdPattern.IsMatch(category))
                    throw new StorePluginException("the plugin names no catalog category (2 to 32 of a-z, 0-9 and -)");

                var colors = new Dictionary<string, string>();
                var given = o.TryGetProperty("colors", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
                foreach (var key in ColorKeys)
                {
                    if (given.ValueKind != JsonValueKind.Object || !given.TryGetProperty(key, out var col) || col.ValueKind == JsonValueKind.Null)
                    {
                        colors[key] = DefaultColors[key];
                        continue;
                    }
                    if (col.ValueKind != JsonValueKind.String || !ColorPattern.IsMatch(col.GetString()!))
                        throw new StorePluginException($"the colour \"{key}\" is not of the form #RRGGBB");
                    colors[key] = col.GetString()!.ToUpperInvariant();
                }

                StorePluginRuntime? runtime = null;
                if (o.TryGetProperty("runtime", out var rt) && rt.ValueKind != JsonValueKind.Null)
                {
                    var pkg = rt.ValueKind == JsonValueKind.Object ? Text(rt, "packageId", 120) : string.Empty;
                    if (pkg.Length == 0 || !PackagePattern.IsMatch(pkg))
                        throw new StorePluginException("the plugin's runtime names no package id");
                    var rtName = Text(rt, "name", 40);
                    runtime = new StorePluginRuntime(pkg, rtName.Length > 0 ? rtName : "Runtime", Text(rt, "missing", 120));
                }

                var script = string.Empty;
                if (o.TryGetProperty("script", out var sc) && sc.ValueKind != JsonValueKind.Null && !(sc.ValueKind == JsonValueKind.String && sc.GetString()!.Length == 0))
                {
                    script = sc.ValueKind == JsonValueKind.String ? HttpsUrl(sc.GetString()) : string.Empty;
                    if (script.Length == 0)
                        throw new StorePluginException("the plugin's script must be an https address");
                }

                var mark = Text(o, "mark", 3);
                return new StorePlugin(id, name, Text(o, "by", 40), mark.Length > 0 ? mark : name[..1].ToUpperInvariant(),
                    Text(o, "tagline", 60), Text(o, "description", 400), Text(o, "badge", 24), category, Text(o, "heading", 60),
                    colors, runtime, script, url ?? string.Empty);
            }
        }

        // A text of at most max characters, without control characters; empty when it is not a text.
        private static string Text(JsonElement o, string name, int max)
        {
            if (!o.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String)
                return string.Empty;
            var s = Control.Replace(e.GetString()!, " ").Trim();
            return s.Length > max ? s[..max] : s;
        }
    }
}
