using Apps2Samsung.Plugins;

namespace Apps2Samsung.Mobile.Services;

/// <summary>
/// Plugins on the phone (TV-Store#206): every plugin known here as last loaded, shared by
/// Settings > Plugins (the list and the switches) and the catalog (the cards and the spaces).
/// A plugin's own code is never run here: only on the TV, in TV-Store.
/// </summary>
public static class MobilePlugins
{
	private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

	public static IReadOnlyList<StorePluginEntry> Entries { get; private set; } = Array.Empty<StorePluginEntry>();

	public static StorePluginSettings Settings => StorePluginSettings.Parse(MobileSettings.PluginsJson);

	public static void Save(StorePluginSettings settings) => MobileSettings.PluginsJson = settings.ToJson();

	/// <summary>Reads every plugin's file (kept for ten minutes). Never throws.</summary>
	public static async Task RefreshAsync(bool fresh = false)
	{
		try
		{
			Entries = await StorePlugins.LoadAsync(Http, Settings, fresh);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Trace.WriteLine($"[plugins] could not be loaded: {ex.Message}");
			Entries = Array.Empty<StorePluginEntry>();
		}
	}

	public static Task<(StorePlugin? Plugin, string? Error)> ReadAsync(string url) => StorePlugins.ReadAsync(Http, url, fresh: true);

	/// <summary>A plugin's colour; the store's own when the plugin names none.</summary>
	public static Color ColorOf(StorePlugin? plugin, string key)
	{
		var value = plugin is not null && plugin.Colors.TryGetValue(key, out var own) ? own : StorePluginFile.DefaultColors[key];
		return Color.TryParse(value, out var color) ? color : Colors.Gray;
	}

	public static string MarkOf(StorePluginEntry entry) =>
		entry.Plugin?.Mark is { Length: > 0 } mark ? mark : entry.Name[..1].ToUpperInvariant();

	/// <summary>The square with the plugin's mark, as on its card and in the list.</summary>
	public static Border MarkTile(StorePlugin? plugin, string mark, double size) => new()
	{
		WidthRequest = size, HeightRequest = size, StrokeThickness = 0,
		StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = size * 0.24 },
		BackgroundColor = ColorOf(plugin, "markGround"),
		VerticalOptions = LayoutOptions.Start, HorizontalOptions = LayoutOptions.Start,
		Content = new Label
		{
			Text = mark, FontAttributes = FontAttributes.Bold, FontSize = size * 0.4, TextColor = ColorOf(plugin, "accent"),
			HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
		},
	};
}
