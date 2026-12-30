using Apps2Samsung.Plugins;
using Apps2Samsung.TvStore;

namespace Apps2Samsung.Cli.Commands;

/// <summary>
/// <c>plugins</c> (TV-Store#206): the plugins of the catalog and the ones added by address, kept in
/// the desktop app's settings.json so the desktop and the CLI hold the same list and switches.
/// <c>plugins</c> lists them, <c>plugins on|off &lt;id&gt;</c> turns one on or off,
/// <c>plugins add &lt;https address&gt;</c> reads a plugin file and keeps it (off until turned on),
/// <c>plugins remove &lt;id&gt;</c> drops an added one. <c>tvstore plugins --tv &lt;ip&gt;</c> hands the
/// added ones to TV-Store. A plugin's own code never runs here: only on the TV, in TV-Store.
/// </summary>
public static class PluginsCommand
{
    public sealed record Row(string Id, string Name, string By, string From, bool On, string Category, bool Code, string Url, string? Error);

    public static async Task<int> RunAsync(CliServices s, CancellationToken ct)
    {
        var verb = s.Options.Arguments.Count > 0 ? s.Options.Arguments[0].ToLowerInvariant() : "list";
        return verb switch
        {
            "list" or "ls" => await ListAsync(s, ct),
            "on" or "enable" => await SwitchAsync(s, true, ct),
            "off" or "disable" => await SwitchAsync(s, false, ct),
            "add" => await AddAsync(s, ct),
            "remove" or "rm" or "delete" => Remove(s),
            _ => s.Out.Fail($"unknown plugins verb '{verb}'\n{Help.For("plugins")}", Output.Usage),
        };
    }

    /// <summary>Every plugin this machine knows. The catalog is loaded first: it names the listed ones.</summary>
    public static async Task<IReadOnlyList<StorePluginEntry>> LoadAsync(CliServices s, CancellationToken ct, bool fresh = false)
    {
        await s.Catalog.LoadAsync(false, ct);
        return await StorePlugins.LoadAsync(s.Http, StorePluginSettings.Parse(s.Desktop.PluginsJson), fresh, ct);
    }

    /// <summary>
    /// The categories `catalog` and the menu leave out: those of a catalog plugin that was turned off.
    /// Nothing is turned off for most people, and then nothing is fetched.
    /// </summary>
    public static async Task<IReadOnlySet<string>> HiddenAsync(CliServices s, CancellationToken ct)
    {
        var settings = StorePluginSettings.Parse(s.Desktop.PluginsJson);
        if (settings.Off.Count == 0)
            return new HashSet<string>();
        return StorePlugins.HiddenCategories(await StorePlugins.LoadAsync(s.Http, settings, false, ct));
    }

    private static Row ToRow(StorePluginEntry e) => new(e.Id, e.Name, e.Plugin?.By ?? string.Empty,
        e.Origin == StorePluginOrigin.Catalog ? "catalog" : "added", e.On, e.Plugin?.Category ?? string.Empty, e.Plugin?.HasScript == true, e.Url, e.Error);

    private static async Task<int> ListAsync(CliServices s, CancellationToken ct)
    {
        var rows = (await LoadAsync(s, ct, fresh: true)).Select(ToRow).ToList();
        var text = new List<string>();
        if (rows.Count == 0)
            text.Add("No plugins: the catalog lists none and none was added. `plugins add <https address>` adds one by the address of its file.");
        foreach (var r in rows)
        {
            text.Add($"{r.Id}  {r.Name}{(r.By.Length > 0 ? " by " + r.By : "")}  [{(r.On ? "on" : "off")}, {(r.From == "catalog" ? "from the catalog" : "added by you")}{(r.Code ? ", code runs on the TV only" : "")}]");
            text.Add(r.Error is null ? $"    shows the category '{r.Category}' as a space of its own · {r.Url}" : $"    not loading: {r.Error} · {r.Url}");
        }
        return s.Out.Result(new { ok = true, plugins = rows }, text);
    }

    private static async Task<int> SwitchAsync(CliServices s, bool on, CancellationToken ct)
    {
        var id = s.Options.Arguments.Skip(1).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id))
            return s.Out.Fail($"plugins {(on ? "on" : "off")} needs the plugin's id; `plugins` lists them", Output.Usage);
        var entry = (await LoadAsync(s, ct)).FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return s.Out.Fail($"No plugin '{id}'; `plugins` lists them.", Output.Usage);
        // One that is not from the catalog was looked at by nobody here: say so before it is on.
        if (on && entry.Origin == StorePluginOrigin.User && !s.Options.Yes)
            return s.Out.Fail($"'{entry.Name}' is not in the catalog. Nobody at Apps2Samsung has looked at it. Turn it on with `plugins on {entry.Id} --yes` only when you trust who made it.", Output.Stopped);
        var settings = StorePluginSettings.Parse(s.Desktop.PluginsJson);
        settings.Set(entry.Id, on);
        s.Desktop.PluginsJson = settings.ToJson();
        return s.Out.Result(new { ok = true, id = entry.Id, on },
            new[] { on ? $"{entry.Name} is on: its apps stand in a space of their own." : entry.Origin == StorePluginOrigin.Catalog
                ? $"{entry.Name} is off: its apps are left out of `catalog`." : $"{entry.Name} is off." });
    }

    private static async Task<int> AddAsync(CliServices s, CancellationToken ct)
    {
        var url = StorePluginFile.HttpsUrl(s.Options.Arguments.Skip(1).FirstOrDefault());
        if (url.Length == 0)
            return s.Out.Fail("plugins add needs the https address of a plugin file", Output.Usage);
        var (plugin, error) = await StorePlugins.ReadAsync(s.Http, url, fresh: true, ct);
        if (plugin is null)
            return s.Out.Fail($"That is not a plugin: {error}");
        await s.Catalog.LoadAsync(false, ct);
        if (StorePlugins.Listed.Any(p => p.Id == plugin.Id))
            return s.Out.Fail($"{plugin.Name} is in the catalog already: `plugins on {plugin.Id}` turns it on.", Output.Stopped);
        var settings = StorePluginSettings.Parse(s.Desktop.PluginsJson);
        try { settings.Add(plugin, url); }
        catch (InvalidOperationException ex) { return s.Out.Fail(ex.Message, Output.Stopped); }
        s.Desktop.PluginsJson = settings.ToJson();
        return s.Out.Result(new { ok = true, id = plugin.Id, name = plugin.Name, on = false, code = plugin.HasScript }, new[]
        {
            $"Added {plugin.Name}{(plugin.By.Length > 0 ? " by " + plugin.By : "")} ({plugin.Id}), turned off.",
            "It is not in the catalog: nobody at Apps2Samsung has looked at it." + (plugin.HasScript ? " It brings code of its own, which only ever runs on the TV, in TV-Store." : ""),
            $"`plugins on {plugin.Id} --yes` turns it on here; `tvstore plugins --tv <ip>` sends it to TV-Store, which asks at the TV.",
        });
    }

    private static int Remove(CliServices s)
    {
        var id = s.Options.Arguments.Skip(1).FirstOrDefault() ?? string.Empty;
        var settings = StorePluginSettings.Parse(s.Desktop.PluginsJson);
        if (!settings.Remove(id))
            return s.Out.Fail($"No added plugin '{id}'. A plugin of the catalog cannot be removed: `plugins off <id>` turns it off.", Output.Usage);
        s.Desktop.PluginsJson = settings.ToJson();
        return s.Out.Result(new { ok = true, id }, new[] { $"Removed {id}." });
    }

    /// <summary>
    /// <c>tvstore plugins --tv &lt;ip&gt; [id ...]</c>: hands the plugins added here (every one, or
    /// those named) to TV-Store by their address. The TV shows what each is and asks; this waits.
    /// </summary>
    public static async Task<int> SendAsync(CliServices s, CancellationToken ct)
    {
        var ip = s.Options.Tv;
        if (string.IsNullOrWhiteSpace(ip))
            return s.Out.Fail("tvstore plugins needs --tv <ip>", Output.Usage);
        var wanted = s.Options.Arguments.Skip(1).ToList();
        var added = StorePluginSettings.Parse(s.Desktop.PluginsJson).Added
            .Where(a => wanted.Count == 0 || wanted.Any(w => string.Equals(w, a.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (added.Count == 0)
            return s.Out.Fail(wanted.Count == 0
                ? "No plugin to send: add one with `plugins add <https address>`. The catalog's plugins need no sending, TV-Store reads the same catalog."
                : $"No added plugin matches {string.Join(", ", wanted)}; `plugins` lists them.", Output.Usage);

        var progress = new Progress<string>(key => s.Out.Progress(s.Strings.GetString(key)));
        try
        {
            await using var store = await TvStoreClient.AttachAsync(s.Sdb, ip, progress, s.Config.PackageIdRenamesJson, ct);
            s.Out.Progress($"Sending {added.Count} plugin(s) to TV-Store on {ip}: confirm each one on the TV…");
            var results = await store.AddPluginsAsync(added.Select(a => a.Url).ToList(), ct);
            var lines = results.Select(r => r.Added ? $"{r.Name ?? r.Url}: added on the TV." : $"{r.Name ?? r.Url}: not added ({r.Error})").ToList();
            var count = results.Count(r => r.Added);
            return s.Out.Result(new { ok = count > 0, tv = ip, results }, lines, count == results.Count ? Output.Ok : Output.Stopped);
        }
        catch (TvStoreNotInstalledException ex)
        {
            return s.Out.Fail(ex.IsOutdated
                ? $"An old TV-Store is installed on {ip}; update it first (the .wgt comes from {TvStorePackage.RepositoryUrl})."
                : $"TV-Store is not installed on {ip}; install it first (the .wgt comes from {TvStorePackage.RepositoryUrl}).");
        }
        catch (TvStoreUnreachableException ex)
        {
            return s.Out.Fail($"TV-Store on {ip} could not be reached ({ex.Reason}). Developer Mode must be on with this machine as Host PC IP, and TV-Store open on the TV.");
        }
        catch (NotSupportedException ex)
        {
            return s.Out.Fail(ex.Message);
        }
    }
}
