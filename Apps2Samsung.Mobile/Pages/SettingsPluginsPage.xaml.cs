using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Resources.Styles;
using Apps2Samsung.Mobile.Services;
using Apps2Samsung.Plugins;

namespace Apps2Samsung.Mobile.Pages;

/// <summary>
/// Settings > Plugins (TV-Store#206). A plugin of the catalog is on until turned off, and off takes
/// its apps out of the catalog. One added by its address is off until turned on, after a question:
/// nobody at Apps2Samsung has looked at it. The catalog reads the same list when it comes back in view.
/// </summary>
public partial class SettingsPluginsPage : ContentPage
{
	private bool _busy;

	public SettingsPluginsPage()
	{
		InitializeComponent();
		ShowRows();
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		// The files as they are now, not as the catalog load left them.
		await MobilePlugins.RefreshAsync(fresh: true);
		ShowRows();
	}

	private void Say(string text)
	{
		StatusLabel.Text = text;
		StatusLabel.IsVisible = text.Length > 0;
	}

	private void ShowRows()
	{
		Rows.Clear();
		if (MobilePlugins.Entries.Count == 0)
		{
			Rows.Add(new Label
			{
				Text = L10n.Get("lblPluginsNone"), Padding = new Thickness(16, 14), LineBreakMode = LineBreakMode.WordWrap,
				TextColor = DesignTheme.ColorOf("Muted"),
			});
			return;
		}
		var first = true;
		foreach (var entry in MobilePlugins.Entries)
		{
			if (!first)
				Rows.Add(new BoxView { HeightRequest = 1, Margin = new Thickness(16, 0, 0, 0), Color = DesignTheme.ColorOf("Hair") });
			first = false;
			Rows.Add(PluginRow(entry));
		}
	}

	private static Label Small(string text) => new()
	{
		Text = text, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap, TextColor = DesignTheme.ColorOf("Muted"),
	};

	private View PluginRow(StorePluginEntry entry)
	{
		var from = L10n.Get(entry.Origin == StorePluginOrigin.Catalog ? "lblPluginFromCatalog" : "lblPluginAddedByYou");
		var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
		text.Add(new Label { Text = entry.Name, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation });
		text.Add(Small(entry.Plugin?.By is { Length: > 0 } by ? string.Format(L10n.Get("lblPluginBy"), by) + " · " + from : from));
		if (entry.Plugin?.Tagline is { Length: > 0 } tagline)
			text.Add(Small(tagline));
		if (entry.Plugin?.HasScript == true)
			text.Add(Small(L10n.Get("lblPluginCodeTvOnly")));
		if (entry.Error is not null)
			text.Add(Small(string.Format(L10n.Get("lblPluginNotLoading"), entry.Error)));
		if (entry.Origin == StorePluginOrigin.User)
		{
			var remove = new Label
			{
				Text = L10n.Get("lblPluginRemove"), FontSize = 13, FontAttributes = FontAttributes.Bold, Padding = new Thickness(0, 6),
				TextColor = DesignTheme.ColorOf("Bad"), HorizontalOptions = LayoutOptions.Start,
			};
			var tap = new TapGestureRecognizer();
			tap.Tapped += async (_, _) => await RemoveAsync(entry);
			remove.GestureRecognizers.Add(tap);
			text.Add(remove);
		}

		var toggle = new Switch
		{
			IsToggled = entry.On, IsEnabled = entry.Plugin is not null, VerticalOptions = LayoutOptions.Center,
			OnColor = DesignTheme.ColorOf("Accent"),
		};
		toggle.Toggled += async (_, e) => await SwitchAsync(entry, toggle, e.Value);

		var grid = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
			ColumnSpacing = 12, Padding = new Thickness(16, 12), MinimumHeightRequest = 56,
		};
		grid.Add(MobilePlugins.MarkTile(entry.Plugin, MobilePlugins.MarkOf(entry), 40), 0, 0);
		grid.Add(text, 1, 0);
		grid.Add(toggle, 2, 0);
		return grid;
	}

	// Set while the switch is put back after a "no", so that does not ask again.
	private bool _puttingBack;

	private async Task SwitchAsync(StorePluginEntry entry, Switch toggle, bool on)
	{
		if (_puttingBack)
			return;
		if (on && entry.Origin == StorePluginOrigin.User)
		{
			var body = L10n.Get("lblPluginNotLookedAt") + (entry.Plugin?.HasScript == true ? " " + L10n.Get("lblPluginCodeTvOnly") : string.Empty);
			if (!await DisplayAlert(string.Format(L10n.Get("lblPluginTurnOnTitle"), entry.Name), body, L10n.Get("lblPluginTurnOn"), L10n.Get("lblCancel")))
			{
				_puttingBack = true;
				toggle.IsToggled = false;
				_puttingBack = false;
				return;
			}
		}
		var settings = MobilePlugins.Settings;
		settings.Set(entry.Id, on);
		MobilePlugins.Save(settings);
		await MobilePlugins.RefreshAsync();
		ShowRows();
	}

	private async Task RemoveAsync(StorePluginEntry entry)
	{
		var settings = MobilePlugins.Settings;
		if (!settings.Remove(entry.Id))
			return;
		MobilePlugins.Save(settings);
		Say(string.Format(L10n.Get("lblPluginRemoved"), entry.Name));
		await MobilePlugins.RefreshAsync();
		ShowRows();
	}

	/// <summary>Add by address: the file is read and checked, and kept turned off.</summary>
	private async void OnAddClicked(object? sender, EventArgs e)
	{
		if (_busy)
			return;
		var url = StorePluginFile.HttpsUrl(AddressEntry.Text);
		if (url.Length == 0)
		{
			Say(L10n.Get("lblPluginNeedsHttps"));
			return;
		}
		_busy = true;
		AddBtn.IsEnabled = false;
		try
		{
			Say(L10n.Get("lblPluginReading"));
			var (plugin, error) = await MobilePlugins.ReadAsync(url);
			if (plugin is null)
			{
				Say(string.Format(L10n.Get("lblPluginNotAPlugin"), error));
				return;
			}
			if (StorePlugins.Listed.Any(p => p.Id == plugin.Id))
			{
				Say(string.Format(L10n.Get("lblPluginInCatalog"), plugin.Name));
				return;
			}
			var settings = MobilePlugins.Settings;
			try { settings.Add(plugin, url); }
			catch (InvalidOperationException ex)
			{
				Say(ex.Message);
				return;
			}
			MobilePlugins.Save(settings);
			AddressEntry.Text = string.Empty;
			Say(string.Format(L10n.Get("lblPluginAdded"), plugin.Name));
			await MobilePlugins.RefreshAsync();
			ShowRows();
		}
		finally
		{
			_busy = false;
			AddBtn.IsEnabled = true;
		}
	}
}
