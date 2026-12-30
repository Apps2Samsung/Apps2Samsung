using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Catalog;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Models;
using Apps2Samsung.Plugins;
using Apps2Samsung.TvStore;
using Xunit;

namespace Apps2Samsung.Core.Tests.Plugins;

// StorePlugins.Use swaps process-wide state, so these run on their own.
[CollectionDefinition(nameof(StorePluginTests), DisableParallelization = true)]
public sealed class StorePluginCollection;

/// <summary>
/// Plugins (TV-Store#206): a plugin is its maker's file, checked field by field; the catalog lists
/// the ones it vouches for (on until turned off), the user adds others by address (off until turned
/// on). The file is TizenForge's own, the same one TV-Store tests against.
/// </summary>
[Collection(nameof(StorePluginTests))]
public sealed class StorePluginTests : IDisposable
{
    private static readonly string Forge = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plugins", "tizenforge.json"));
    private const string ForgeUrl = "https://maker.test/tizenforge.json";

    public void Dispose() => StorePlugins.Use(new CommunityCatalog());

    private static string Changed(Action<JsonObject> change)
    {
        var o = JsonNode.Parse(Forge)!.AsObject();
        change(o);
        return o.ToJsonString();
    }

    private sealed class Web(Dictionary<string, string> pages) : HttpMessageHandler
    {
        public int Asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(pages.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public void The_file_becomes_the_fixed_fields()
    {
        var p = StorePluginFile.Parse(Forge, ForgeUrl);
        Assert.Equal("tizenforge", p.Id);
        Assert.Equal("TizenForge", p.Name);
        Assert.Equal("tizenforge", p.Category);
        Assert.Equal("TF", p.Mark);
        Assert.Equal("#FF753A", p.Colors["accent"]);
        Assert.Equal("#C3C8D1", p.Colors["body"]);
        Assert.Equal("io.github.tizenforge.atl", p.Runtime!.PackageId);
        Assert.False(p.HasScript);
        Assert.Equal("maker.test", p.Domain);
        Assert.Equal(StorePluginFile.ColorKeys.Count, p.Colors.Count);
    }

    [Theory]
    [InlineData("id", "\"Tizen Forge\"", "id must be")]
    [InlineData("category", "\"../x\"", "no catalog category")]
    [InlineData("script", "\"http://maker.test/p.js\"", "script must be an https address")]
    [InlineData("script", "\"javascript:alert(1)\"", "script must be an https address")]
    [InlineData("schemaVersion", "2", "format version 2")]
    [InlineData("runtime", "{\"name\":\"x\"}", "runtime names no package id")]
    public void A_file_that_breaks_a_rule_says_which(string field, string value, string why)
    {
        var e = Assert.Throws<StorePluginException>(() => StorePluginFile.Parse(Changed(o => o[field] = JsonNode.Parse(value)), ForgeUrl));
        Assert.Contains(why, e.Message);
    }

    [Fact]
    public void A_colour_is_a_colour_and_a_text_has_an_end()
    {
        var e = Assert.Throws<StorePluginException>(() => StorePluginFile.Parse(Changed(o => o["colors"]!["accent"] = "red;} body{display:none"), ForgeUrl));
        Assert.Contains("colour \"accent\"", e.Message);
        Assert.Contains("no name", Assert.Throws<StorePluginException>(() => StorePluginFile.Parse(Changed(o => o.Remove("name")), ForgeUrl)).Message);
        Assert.Contains("no schemaVersion", Assert.Throws<StorePluginException>(() => StorePluginFile.Parse(Changed(o => o.Remove("schemaVersion")), ForgeUrl)).Message);
        Assert.Contains("not an object", Assert.Throws<StorePluginException>(() => StorePluginFile.Parse("[1]", ForgeUrl)).Message);
        Assert.Contains("not JSON", Assert.Throws<StorePluginException>(() => StorePluginFile.Parse("{ nope", ForgeUrl)).Message);
        Assert.Contains("larger than", Assert.Throws<StorePluginException>(() => StorePluginFile.Parse(new string('x', StorePluginFile.MaxBytes + 1), ForgeUrl)).Message);

        var p = StorePluginFile.Parse(Changed(o =>
        {
            o["name"] = new string('n', 200);
            o["tagline"] = "a\u0000b\nc";
            o["mark"] = "ABCDE";
            o.Remove("colors");
            o["script"] = "https://maker.test/p.js";
        }), ForgeUrl);
        Assert.Equal(40, p.Name.Length);
        Assert.Equal("a b c", p.Tagline);
        Assert.Equal("ABC", p.Mark);
        Assert.Equal(StorePluginFile.DefaultColors["ground"], p.Colors["ground"]);
        Assert.True(p.HasScript);
    }

    [Fact]
    public void The_settings_keep_each_switch_where_its_plugin_comes_from()
    {
        var s = StorePluginSettings.Parse("");
        s.Set("tizenforge", false);
        Assert.Equal(new[] { "tizenforge" }, s.Off);
        s.Set("tizenforge", true);
        Assert.Empty(s.Off);

        var retro = StorePluginFile.Parse(Changed(o => { o["id"] = "retro"; o["name"] = "Retro shelf"; }), "https://other.test/retro.json");
        s.Add(retro, retro.Url);
        Assert.Empty(s.On);          // added is not on
        s.Set("retro", true);
        Assert.Equal(new[] { "retro" }, s.On);
        Assert.Empty(s.Off);

        var back = StorePluginSettings.Parse(s.ToJson());
        Assert.Equal("https://other.test/retro.json", Assert.Single(back.Added).Url);
        Assert.Equal(new[] { "retro" }, back.On);
        Assert.True(back.Remove("retro"));
        Assert.Empty(back.On);
        Assert.False(back.Remove("tizenforge"));

        // What does not have the form is dropped, and a broken setting is an empty one.
        var odd = StorePluginSettings.Parse("""{"added":[{"id":"BAD","url":"https://x.test/a"},{"id":"plain","url":"http://x.test/a"},{"id":"ok-1","url":"https://x.test/a"}],"off":["NOT AN ID","fine"],"on":null}""");
        Assert.Equal("ok-1", Assert.Single(odd.Added).Id);
        Assert.Equal(new[] { "fine" }, odd.Off);
        Assert.Empty(StorePluginSettings.Parse("{ nope").Added);
    }

    [Fact]
    public async Task The_catalogs_plugins_are_on_until_turned_off_and_an_added_one_is_off_until_turned_on()
    {
        StorePlugins.Use(JsonSerializer.Deserialize<CommunityCatalog>("""
            { "schemaVersion": 1, "apps": [], "plugins": [
                { "id": "tizenforge", "url": "https://maker.test/tizenforge.json" },
                { "id": "gone", "url": "https://maker.test/gone.json" },
                { "id": "liar", "url": "https://maker.test/liar.json" },
                { "id": "plain", "url": "http://maker.test/plain.json" },
                { "id": "tizenforge", "url": "https://maker.test/twice.json" } ] }
            """, JsonSerializerOptionsProvider.Default));
        Assert.Equal(new[] { "tizenforge", "gone", "liar" }, StorePlugins.Listed.Select(p => p.Id));

        var web = new Web(new()
        {
            [ForgeUrl] = Forge,
            ["https://maker.test/liar.json"] = Changed(o => o["id"] = "other"),
            ["https://other.test/retro.json"] = Changed(o => { o["id"] = "retro"; o["name"] = "Retro shelf"; o["category"] = "media"; }),
        });
        using var http = new HttpClient(web);
        var settings = new StorePluginSettings();
        settings.Add(StorePluginFile.Parse(Changed(o => { o["id"] = "retro"; o["name"] = "Retro shelf"; o["category"] = "media"; }), "https://other.test/retro.json"), "https://other.test/retro.json");

        var all = await StorePlugins.LoadAsync(http, settings, fresh: true);
        Assert.Equal(new[] { "tizenforge", "gone", "liar", "retro" }, all.Select(e => e.Id));
        var forge = all[0];
        Assert.True(forge.On);
        Assert.Equal(StorePluginOrigin.Catalog, forge.Origin);
        Assert.Equal("TizenForge", forge.Plugin!.Name);
        Assert.Null(all[1].Plugin);
        Assert.Contains("HTTP 404", all[1].Error);
        Assert.Null(all[2].Plugin);
        Assert.Contains("is the plugin \"other\", not \"liar\"", all[2].Error);
        Assert.False(all[3].On);
        Assert.Equal(StorePluginOrigin.User, all[3].Origin);

        // On: TizenForge has its category. Nothing is hidden: an added plugin that is off hides nothing.
        Assert.Equal("tizenforge", Assert.Single(StorePlugins.Spaces(all)).Id);
        Assert.Empty(StorePlugins.HiddenCategories(all));
        Assert.Equal("tizenforge", StorePlugins.SpaceOf(all, "TizenForge")!.Id);
        Assert.Null(StorePlugins.SpaceOf(all, "media"));

        // Off: its apps are out of the list; the added one, turned on, has a space.
        settings.Set("tizenforge", false);
        settings.Set("retro", true);
        var asked = web.Asked;
        all = await StorePlugins.LoadAsync(http, settings);
        Assert.True(web.Asked - asked <= 1);    // the good files are kept; only a failure may be asked again
        Assert.Equal(new[] { "tizenforge" }, StorePlugins.HiddenCategories(all));
        Assert.Equal("retro", Assert.Single(StorePlugins.Spaces(all)).Id);
        var list = new[]
        {
            new GitHubRelease { Name = "Launcher", Category = "tizenforge" },
            new GitHubRelease { Name = "Player", Category = "media" },
        };
        Assert.Equal(new[] { "Player" }, StorePlugins.Visible(list, StorePlugins.HiddenCategories(all)).Select(r => r.Name));
    }

    [Fact]
    public void The_snapshot_carries_the_list_and_an_old_bundle_has_none()
    {
        var catalog = JsonSerializer.Deserialize<CommunityCatalog>(
            """{ "schemaVersion": 1, "apps": [], "plugins": [ { "id": "tizenforge", "url": "https://maker.test/tizenforge.json" } ] }""", JsonSerializerOptionsProvider.Default)!;
        var written = JsonSerializer.Serialize(catalog, JsonSerializerOptionsProvider.Default);
        var plugins = JsonNode.Parse(written)!["plugins"]!.AsArray();
        Assert.Equal("tizenforge", Assert.Single(plugins)!["id"]!.ToString());
        Assert.Equal("https://maker.test/tizenforge.json", plugins[0]!["url"]!.ToString());
        var old = JsonSerializer.Deserialize<CommunityCatalog>("""{ "schemaVersion": 1, "apps": [] }""", JsonSerializerOptionsProvider.Default)!;
        Assert.DoesNotContain("plugins", JsonSerializer.Serialize(old, JsonSerializerOptionsProvider.Default));
    }

    [Fact]
    public void Only_https_addresses_go_to_the_TV()
    {
        Assert.Equal("""[{"url":"https://other.test/retro.json"}]""",
            TvStoreClient.PluginsPayload(new[] { "https://other.test/retro.json", "http://other.test/plain.json", "javascript:alert(1)", "https://other.test/retro.json" }));
        Assert.Throws<ArgumentException>(() => TvStoreClient.PluginsPayload(new[] { "http://other.test/plain.json" }));
    }
}
