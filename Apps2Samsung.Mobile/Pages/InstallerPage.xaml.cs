using Apps2Samsung.Helpers.Core;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Catalog;
using Apps2Samsung.Catalog.Repositories;
using Apps2Samsung.Mobile.Resources.Styles;
using Apps2Samsung.Certificate;
using Apps2Samsung.Design;
using Apps2Samsung.Install;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Sdb;
using Apps2Samsung.Models;
using Apps2Samsung.Services;
using Apps2Samsung.Mobile.Catalog;
using Apps2Samsung.Mobile.Controls;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Services;
using Apps2Samsung.Packaging;
using Apps2Samsung.TvStore;
using Apps2Samsung.Localization;
using Apps2Samsung.Update;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace Apps2Samsung.Mobile.Pages;

public partial class InstallerPage : ContentPage
{
	private readonly INetworkService _networkService;
	private readonly ISamsungLoginService _loginService;
	private readonly CertificateFlow _certFlow;
	private readonly WgtInstaller _installer;
	private readonly CatalogService _catalog;
	private readonly UpdateFlow _updates;
	private readonly SessionState _session;
	private readonly ISdbEngine _sdb;
	// The TVs and the one in use, shared with the other tabs (the ▾ in every top bar picks from it).
	private readonly TvSelection _tv;
	// The catalog's app icons (#1000), for the list tiles and the app sheet.
	private readonly CatalogIcons _icons;
	// Every catalog entry; the list shows the slice in the chosen category that matches the search.
	private IReadOnlyList<GitHubRelease> _allReleases = new List<GitHubRelease>();
	private string _query = string.Empty;
	// Categories the user expanded with "Show all".
	private readonly HashSet<string> _expanded = new();
	// The apps the user starred (#755 favorites): a group of their own at the top of the list.
	private readonly HashSet<string> _favorites = new(
		MobileSettings.FavoriteApps.Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

	// One app, not every app of its name (#1252): CatalogFavorites keeps the name with the repository.
	private void SetFavorite(GitHubRelease release, bool isFavorite)
	{
		CatalogFavorites.Set(_favorites, release, isFavorite, _allReleases);
		MobileSettings.FavoriteApps = string.Join(";", _favorites);
		RebuildCatalog();
	}
	private bool _catalogLoading;
	private int _catalogFailed;
	// A newer catalog while the app is open (#1157): the watcher says when the server has one, the
	// news is what it brought (the "New" labels stay for the session), and pending means one arrived
	// while the user was in the middle of something.
	private readonly CatalogWatcher _catalogWatcher;
	private CatalogChanges _catalogNews = CatalogChanges.None;
	private bool _catalogRefreshPending;
	private bool _catalogRefreshing;
	// Set while the list on screen is the copy saved on disk (SavedCatalogCopy): when it was saved.
	private DateTimeOffset? _catalogSavedAt;
	private IDispatcherTimer? _catalogTimer;
	// The provider manifest, for the preview images the app sheet shows; null until it loaded.
	private ProviderManifest? _manifest;

	private bool _initialized;
	private bool _uiReady;
	// What the TV card shows besides the TV itself: the last status line, and whether an install is
	// running (download, signing, install) so its LED pulses.
	private string _status = string.Empty;
	private bool _busy;
	// The progress sheet of the running install; null when none is up.
	private InstallProgressPage? _progress;

	public InstallerPage(INetworkService networkService, ISamsungLoginService loginService,
		CertificateFlow certFlow, WgtInstaller installer, CatalogService catalog,
		UpdateFlow updates, SessionState session, ISdbEngine sdb, TvSelection tv, CatalogIcons icons,
		CatalogWatcher catalogWatcher)
	{
		InitializeComponent();
		_catalogWatcher = catalogWatcher;
		_tv = tv;
		_icons = icons;
		_networkService = networkService;
		_loginService = loginService;
		_certFlow = certFlow;
		_installer = installer;
		_catalog = catalog;
		_updates = updates;
		_session = session;
		_sdb = sdb;

		// Shows the app version (ApplicationDisplayVersion), so it stays in sync with the build.
		VersionLabel.Text = $"v{AppInfo.Current.VersionString}";
		TvCard.Tapped += OnTvCardTapped;
	}

	// A TV that isn't ready yet: the card opens the Developer Mode guide.
	private async void OnTvCardTapped(object? sender, EventArgs e)
	{
		if (_busy || !DevModeGuidePage.IsNeeded(_tv, LocalIps()))
			return;
		var guide = new DevModeGuidePage(_tv, LocalIps, fromInstall: false);
		await Navigation.PushModalAsync(guide);
		await guide.Completion;
		UpdateTvCard();
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		// The TV may have been changed from another tab's ▾ while this one was hidden.
		_tv.Changed -= OnTvChanged;
		_tv.Changed += OnTvChanged;
		UpdateTvCard();
		if (_initialized)
		{
			// A source of the user's own added or removed under Settings > Installing while this tab
			// was hidden: the catalog is read again with it.
			if (_loadedSources != MobileSettings.UserSourcesJson)
			{
				_ = LoadCatalogAsync();
				return;
			}
			// A plugin switched, added or removed under Settings > Plugins while this tab was hidden.
			if (_drawnPlugins != MobileSettings.PluginsJson)
			{
				await MobilePlugins.RefreshAsync();
				RebuildCatalog();
			}
			// Show adult (18+) apps / Show root apps changed from another tab's ⋯ while this one was hidden (#850).
			if (_listedAdult != MobileSettings.ShowAdultApps || _listedRoot != MobileSettings.ShowRootApps
				|| _listedClosedSource != MobileSettings.ShowClosedSourceApps || _listedBeta != MobileSettings.ShowBetaVersions)
				RebuildCatalog();
			// Back on this tab: the moment to show a catalog that arrived meanwhile (#1157).
			_ = CheckForNewerCatalogAsync();
			return;
		}
		_initialized = true;
		// While the app is open the catalog on the server moves on; ask again now and then, and
		// when the app comes back to the front (#1157).
		_catalogTimer = Dispatcher.CreateTimer();
		_catalogTimer.Interval = CatalogWatcher.Interval;
		_catalogTimer.Tick += (_, _) =>
		{
			// A page that was replaced (a language change rebuilds it) stops asking.
			if (Handler is null)
			{
				_catalogTimer?.Stop();
				return;
			}
			_ = CheckForNewerCatalogAsync();
		};
		_catalogTimer.Start();
		if (Window is { } window)
			window.Resumed += (_, _) => _ = CheckForNewerCatalogAsync();
		CatalogStore.Refresh = async () => { await LoadCatalogAsync(); };
		// "Update" and "View in catalog" on the On the TV tab (#820, #888): that app's sheet, here
		// where installs run.
		CatalogStore.Open = request => OpenAppAsync(request.Release, SublineFor(request.Release), request.InstalledVersion, request.IsUpdate, request.Asset, request.FromLink);
		CatalogStore.Search = text => SearchEntry.Text = text;
		// The build of a pull request (#1192): fetched by its own flow, installed here like a picked file.
		CatalogStore.InstallFile = path => _busy ? Task.CompletedTask : InstallAsync(null, null, path);
		// Install links (#1066), from now on and any that came while the app started.
		InstallLinkInbox.Subscribe(link => _ = InstallLinkHandler.HandleAsync(link, Navigation, this));
		CatalogStore.UpdateAll = items => UpdateAllAsync(items);
		CatalogStore.Restore = items => UpdateAllAsync(items, restore: true);
		CatalogStore.InstallUnderOwnId = InstallUnderOwnIdAsync;
		CatalogStore.UpdatesChanged += () => MainThread.BeginInvokeOnMainThread(ShowUpdatesRow);

		await MobileSettings.InitAsync();
		var catalog = await LoadCatalogAsync();
		// A TV already picked (this page was rebuilt for a language change) is kept; otherwise scan.
		if (!_tv.HasTv)
			await _tv.ScanAsync();
		else
			SetStatus(_tv.SelectedStatus());

		// A catalog problem is more actionable than the scan result, so let it have the last word.
		// (The "Custom WGT / TPK" entry is always available, so an empty catalog isn't a dead end.)
		if (catalog is null)
			SetStatus(L10n.Get("statusCatalogUnavailable"));
		else if (catalog.Releases.Count == 0)
			SetStatus(L10n.Get("statusCatalogEmpty"));
		else if (catalog.Failed > 0)
			SetStatus(string.Format(L10n.Get("statusCatalogPartial"), catalog.Failed, catalog.Total));
		else if (SavedCatalogCopy.Notice(catalog.SavedAt, L10n.Get) is { } savedCopy)
			SetStatus(savedCopy);

		// Quietly check for a newer build (best-effort; never blocks the UI).
		_ = CheckForUpdatesAsync();
	}

	// The in-app updater (UpdateFlow): quiet at startup, it only speaks up for a new build the
	// user hasn't skipped. Settings has the manual check.
	private async Task CheckForUpdatesAsync()
	{
		try { await _updates.RunAsync(this, manual: false); }
		catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[installer] Update check failed: {ex.Message}"); }
	}

	/// <summary>
	/// Asked on a timer, when the app comes back to the front and when this tab is shown again
	/// (#1157): when the server has a newer catalog, the list is rebuilt from it without the loading
	/// placeholder, and the status line says what it brought. While the user is in the middle of
	/// something (an install, a sheet on top, a search typed, another tab) it waits for the next ask.
	/// </summary>
	private async Task CheckForNewerCatalogAsync()
	{
		try
		{
			if (!_uiReady || _catalogLoading || _catalogRefreshing || _allReleases.Count == 0)
				return;
			if (!_catalogRefreshPending && !await _catalogWatcher.HasNewerAsync())
				return;

			bool onScreen = Shell.Current?.CurrentPage == this && Navigation.ModalStack.Count == 0;
			if (_busy || !onScreen || !string.IsNullOrEmpty(_query))
			{
				_catalogRefreshPending = true;
				return;
			}

			_catalogRefreshPending = false;
			_catalogRefreshing = true;
			CatalogService.CatalogResult result;
			try
			{
				result = await _catalog.LoadReleasesAsync();
			}
			finally
			{
				_catalogRefreshing = false;
			}
			// Nothing came back (offline by now): the list on screen is worth more than an empty one.
			if (result.Releases.Count == 0)
				return;

			var changes = CatalogChanges.Between(_allReleases, result.Releases);
			_catalogNews = changes.After(_catalogNews);
			_allReleases = result.Releases;
			CatalogStore.Set(_allReleases, result.Removed);
			_catalogFailed = result.Failed;
			_catalogSavedAt = result.SavedAt;
			_catalogWatcher.MarkShown();
			await MobilePlugins.RefreshAsync();
			RebuildCatalog();
			if (changes.Any)
				SetStatus(changes.Describe(L10n.Get));
		}
		catch (Exception ex)
		{
			// A refresh nobody asked for stays quiet when it fails.
			System.Diagnostics.Trace.WriteLine($"[installer] Catalog refresh failed: {ex.Message}");
		}
	}

	private async Task<CatalogService.CatalogResult?> LoadCatalogAsync()
	{
		SetStatus(L10n.Get("lblLoadingAppList"));
		_catalogLoading = true;
		_loadedSources = MobileSettings.UserSourcesJson;
		RebuildCatalog();
		CatalogService.CatalogResult? result = null;
		try
		{
			result = await _catalog.LoadReleasesAsync();
			_allReleases = result.Releases;
			CatalogStore.Set(_allReleases, result.Removed);
			_catalogFailed = result.Failed;
			_catalogSavedAt = result.SavedAt;
			_catalogWatcher.MarkShown();
		}
		catch (Exception ex)
		{
			SetStatus(string.Format(L10n.Get("statusCatalogFailed"), ex.Message));
			_catalogSavedAt = null;
			_allReleases = new List<GitHubRelease>();
			CatalogStore.Set(_allReleases);
		}
		finally
		{
			_catalogLoading = false;
		}

		// The manifest feeds the sheet's preview image and says which apps keep several releases (one
		// row each in the list, the releases in the sheet); a failure costs the picture and lists those
		// releases as rows of their own.
		try { _manifest = await _catalog.GetManifestAsync(); }
		catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[installer] Manifest for previews failed: {ex.Message}"); }

		// The catalog just named its plugins: their files are read before the list is drawn.
		await MobilePlugins.RefreshAsync();
		RebuildCatalog();
		_uiReady = true;
		return result;
	}

	// Apps whose provider keeps more than one release (Jellyfin): the list shows each once, the app
	// sheet lists the releases.
	private bool HasSeveralReleases(string name) =>
		_manifest?.Providers.Any(p => p.Take > 1 && string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase)) ?? false;

	// The releases of one app from one source, newest first: another source's copy of the app is a
	// row (and a sheet) of its own (#1018).
	private List<GitHubRelease> VersionsOf(GitHubRelease release) => _allReleases
		.Where(r => string.Equals(r.Name, release.Name, StringComparison.OrdinalIgnoreCase) && r.Source.Key == release.Source.Key)
		.OrderByDescending(r => DateTime.TryParse(r.PublishedAt, out var d) ? d : DateTime.MinValue)
		.ToList();

	// Whether the list was last built with the adult-only entries in (#850), to refilter on a change.
	private bool _listedAdult;
	// The same for the root entries ("Show root apps").
	private bool _listedRoot;
	private bool _listedClosedSource;
	private bool _listedBeta;
	// The user's own sources (UserSources) the catalog was last read with; a change reloads it.
	private string _loadedSources = string.Empty;

	// Plugins (TV-Store#206): the settings the list was last drawn with, and the category of the
	// plugin whose space is open (null on the groups).
	private string _drawnPlugins = string.Empty;
	private string? _openSpace;
	// The last install on the selected TV failed: the card stays amber until the TV changes or the next install starts.
	private bool _installFailed;

	// Update all (#1067): set while InstallAsync runs as one app of the run. It then takes saved values
	// without the sheet, says "Updating 2 of 3" on the progress sheet, shows no Install complete page,
	// and a failure closes the sheet and is kept here instead of waiting on Close.
	private sealed class BatchRun
	{
		public int Index;
		public int Count;
		// Restore a TV (#1069): the same run, worded as a restore.
		public bool Restore;
		public bool Succeeded;
		public bool Stop;
		public string? Failure;
	}
	private BatchRun? _batch;
	private string? _failedTvIp;

	// The catalog as listed: an app with several releases once, as its newest; without the
	// adult-only entries until the user opted in (#850).
	private List<GitHubRelease> ListedReleases()
	{
		var listed = new List<GitHubRelease>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		_listedAdult = MobileSettings.ShowAdultApps;
		_listedRoot = MobileSettings.ShowRootApps;
		_listedClosedSource = MobileSettings.ShowClosedSourceApps;
		_listedBeta = MobileSettings.ShowBetaVersions;
		// With Show closed-source apps off a grouped app keeps only its open-source variants (#1016).
		// The apps of a catalog plugin that is turned off are out as well (TV-Store#206).
		var hidden = Apps2Samsung.Plugins.StorePlugins.HiddenCategories(MobilePlugins.Entries);
		foreach (var release in Apps2Samsung.Plugins.StorePlugins.Visible(CommunityAppList.Visible(_allReleases, _listedAdult, _listedRoot, _listedClosedSource), hidden))
		{
			if (!HasSeveralReleases(release.Name))
				listed.Add(release);
			else if (seen.Add(release.Name + "\n" + release.Source.Key))
				listed.Add(VersionsOf(release)[0]);
		}
		return listed;
	}

	// The catalog as short groups per category (Core's CatalogGroups), each with "Show all" to
	// expand in place; a search is one flat result group. Three placeholder rows while loading.
	private void RebuildCatalog()
	{
		CatalogList.Clear();
		if (_catalogLoading)
		{
			var skeleton = new VerticalStackLayout();
			for (var i = 0; i < 3; i++)
			{
				if (i > 0)
					skeleton.Add(Hairline());
				skeleton.Add(new BoxView { HeightRequest = 66, Color = DesignTheme.ColorOf("Surface2"), Opacity = 0.7 });
			}
			CatalogList.Add(GroupBorder(skeleton));
			CatalogFoot.Text = string.Empty;
			return;
		}

		var listed = ListedReleases();
		_drawnPlugins = MobileSettings.PluginsJson;

		// Plugins (TV-Store#206): a plugin that is on stands in the Hubs row as a card and its apps
		// are behind it, not among the groups. A search finds them all, and leaves an open space.
		var spaces = Apps2Samsung.Plugins.StorePlugins.Spaces(MobilePlugins.Entries)
			.Select(e => (Plugin: e.Plugin!, Apps: listed.Where(r => string.Equals(AppCategories.Clean(r.Category), e.Plugin!.Category, StringComparison.OrdinalIgnoreCase)).ToList()))
			.Where(s => s.Apps.Count > 0)
			.ToList();
		var searching = _query.Length > 0;
		if (searching)
			_openSpace = null;
		if (_openSpace is not null)
		{
			var open = spaces.FirstOrDefault(s => s.Plugin.Category == _openSpace);
			if (open.Plugin is not null)
			{
				CatalogList.Add(SpaceView(open.Plugin, open.Apps));
				CatalogFoot.Text = string.Empty;
				return;
			}
			// The plugin was turned off or left the catalog: back to the groups.
			_openSpace = null;
		}
		var behind = spaces.Select(s => s.Plugin.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var grouped = searching || behind.Count == 0 ? listed : listed.Where(r => !behind.Contains(AppCategories.Clean(r.Category))).ToList();
		var groups = CatalogGroups.Build(grouped, _query, _expanded, L10n.Get, _favorites);
		var any = false;
		if (!searching && spaces.Count > 0)
		{
			any = true;
			CatalogList.Add(new Label
			{
				Text = L10n.Get("lblHubs"), FontSize = 15, FontAttributes = FontAttributes.Bold,
				TextColor = DesignTheme.ColorOf("Muted"), Margin = new Thickness(4, 8, 4, 0),
			});
			foreach (var space in spaces)
				CatalogList.Add(PluginCard(space.Plugin, space.Apps.Count));
		}
		foreach (var group in groups)
		{
			if (group.Rows.Count == 0)
				continue;
			any = true;
			CatalogList.Add(GroupTitle(group));
			var list = new VerticalStackLayout();
			var first = true;
			foreach (var release in group.Rows)
			{
				if (!first)
					list.Add(Hairline());
				first = false;
				list.Add(CatalogRow(release, SublineFor(release)));
			}
			CatalogList.Add(GroupBorder(list));
		}
		if (!any)
		{
			CatalogList.Add(GroupBorder(new Label
			{
				Text = L10n.Get(listed.Count == 0 ? "statusCatalogEmpty" : "lblNoAppMatches"),
				TextColor = DesignTheme.ColorOf("Muted"), Padding = new Thickness(16, 14),
			}));
		}
		// Removed apps the search names (#1033, S2): a footnote under the results, never a row to install.
		var gone = RemovedApps.Search(_query, CatalogStore.Removed);
		if (gone.Count > 0)
		{
			var notes = new VerticalStackLayout { Spacing = 8, Margin = new Thickness(4, 14, 4, 0) };
			foreach (var r in gone)
				notes.Add(new Label { Text = RemovedApps.SearchLine(r, L10n.Get), FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, TextColor = DesignTheme.ColorOf("Muted") });
			notes.Add(new Label { Text = L10n.Get(RemovedApps.SearchFooterKey), FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, TextColor = DesignTheme.ColorOf("Muted") });
			CatalogList.Add(notes);
		}
		CatalogFoot.Text = _catalogFailed > 0
			? string.Format(L10n.Get("lblCatalogFootFailed"), listed.Count, _catalogFailed)
			: string.Format(L10n.Get("lblCatalogFoot"), listed.Count);
		// A catalog in a newer format than this build knows: said under the list.
		if (CatalogSchema.Notice(L10n.Get) is { } newer)
			CatalogFoot.Text += " " + newer;
		if (SavedCatalogCopy.Notice(_catalogSavedAt, L10n.Get) is { } savedCopy)
			CatalogFoot.Text += " " + savedCopy;
	}

	// A plugin's card in the Hubs row, in its maker's colours: a tap opens its space.
	private View PluginCard(Apps2Samsung.Plugins.StorePlugin plugin, int apps)
	{
		var count = string.Format(L10n.Get("lblPluginApps"), apps);
		var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
		text.Add(new Label { Text = plugin.Name, FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = MobilePlugins.ColorOf(plugin, "text"), LineBreakMode = LineBreakMode.TailTruncation });
		text.Add(new Label
		{
			Text = plugin.Tagline.Length > 0 ? plugin.Tagline + " · " + count : count, FontSize = 12,
			TextColor = MobilePlugins.ColorOf(plugin, "muted"), LineBreakMode = LineBreakMode.WordWrap,
		});
		if (plugin.Badge.Length > 0)
			text.Add(new Border
			{
				StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 999 },
				BackgroundColor = MobilePlugins.ColorOf(plugin, "panel"), Padding = new Thickness(8, 2), Margin = new Thickness(0, 4, 0, 0),
				HorizontalOptions = LayoutOptions.Start,
				Content = new Label { Text = plugin.Badge, FontSize = 11, TextColor = MobilePlugins.ColorOf(plugin, "accent") },
			});
		var grid = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
			ColumnSpacing = 12,
		};
		grid.Add(MobilePlugins.MarkTile(plugin, plugin.Mark.Length > 0 ? plugin.Mark : plugin.Name[..1].ToUpperInvariant(), 44), 0, 0);
		grid.Add(text, 1, 0);
		var card = new Border
		{
			Stroke = new SolidColorBrush(MobilePlugins.ColorOf(plugin, "accent")), StrokeThickness = 1.5,
			StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
			BackgroundColor = MobilePlugins.ColorOf(plugin, "ground"), Padding = new Thickness(14), Content = grid,
		};
		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) =>
		{
			_openSpace = plugin.Category;
			RebuildCatalog();
		};
		card.GestureRecognizers.Add(tap);
		return card;
	}

	// A plugin's space: the way back, its mark, name and words, and its apps, all in its maker's
	// colours. A row opens the app's sheet, as anywhere in the catalog.
	private View SpaceView(Apps2Samsung.Plugins.StorePlugin plugin, List<GitHubRelease> apps)
	{
		var ink = MobilePlugins.ColorOf(plugin, "text");
		var muted = MobilePlugins.ColorOf(plugin, "muted");
		var accent = MobilePlugins.ColorOf(plugin, "accent");

		var back = new Border
		{
			StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 999 },
			BackgroundColor = MobilePlugins.ColorOf(plugin, "panel"), Padding = new Thickness(14, 8), HorizontalOptions = LayoutOptions.Start,
			Content = new Label { Text = "‹ " + L10n.Get("lblPluginBack"), FontSize = 13, TextColor = ink },
		};
		var leave = new TapGestureRecognizer();
		leave.Tapped += (_, _) =>
		{
			_openSpace = null;
			RebuildCatalog();
		};
		back.GestureRecognizers.Add(leave);

		var words = new VerticalStackLayout { Spacing = 4 };
		words.Add(new Label { Text = L10n.Get("lblPluginInApps2Samsung"), FontSize = 11, TextColor = muted });
		words.Add(new Label { Text = plugin.Name, FontSize = 24, FontAttributes = FontAttributes.Bold, TextColor = ink });
		if (plugin.Description.Length > 0)
			words.Add(new Label { Text = plugin.Description, FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, TextColor = MobilePlugins.ColorOf(plugin, "body") });
		if (plugin.Runtime is { } runtime)
			words.Add(new Label { Text = string.Format(L10n.Get("lblPluginNeedsRuntime"), runtime.Name), FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, TextColor = accent });
		if (plugin.HasScript)
			words.Add(new Label { Text = L10n.Get("lblPluginCodeTvOnly"), FontSize = 12, LineBreakMode = LineBreakMode.WordWrap, TextColor = muted });
		var head = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
			ColumnSpacing = 14,
		};
		head.Add(MobilePlugins.MarkTile(plugin, plugin.Mark.Length > 0 ? plugin.Mark : plugin.Name[..1].ToUpperInvariant(), 56), 0, 0);
		head.Add(words, 1, 0);

		var rows = new VerticalStackLayout();
		var first = true;
		foreach (var release in apps.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
		{
			if (!first)
				rows.Add(new BoxView { HeightRequest = 1, Margin = new Thickness(16, 0, 0, 0), Color = MobilePlugins.ColorOf(plugin, "panelFocus") });
			first = false;
			var subline = SublineFor(release);
			var text = new VerticalStackLayout
			{
				Spacing = 1, VerticalOptions = LayoutOptions.Center,
				Children =
				{
					new Label { Text = release.Name, FontAttributes = FontAttributes.Bold, TextColor = ink, LineBreakMode = LineBreakMode.TailTruncation },
					new Label { Text = subline, FontSize = 12, TextColor = muted, LineBreakMode = LineBreakMode.TailTruncation },
				},
			};
			var row = new Grid
			{
				ColumnDefinitions = { new ColumnDefinition(44), new ColumnDefinition(GridLength.Star) },
				ColumnSpacing = 12, Padding = new Thickness(16, 11), MinimumHeightRequest = 52,
			};
			row.Add(AppTile(release, _icons), 0, 0);
			row.Add(text, 1, 0);
			var open = new TapGestureRecognizer();
			open.Tapped += async (_, _) => await OpenAppAsync(release, subline);
			row.GestureRecognizers.Add(open);
			rows.Add(row);
		}

		var body = new VerticalStackLayout { Spacing = 14 };
		body.Add(back);
		body.Add(head);
		body.Add(new Label
		{
			Text = $"{(plugin.Heading.Length > 0 ? plugin.Heading : plugin.Name)} · {apps.Count}", FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = muted,
		});
		body.Add(new Border
		{
			StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
			BackgroundColor = MobilePlugins.ColorOf(plugin, "panel"), Content = rows,
		});
		return new Border
		{
			StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
			BackgroundColor = MobilePlugins.ColorOf(plugin, "ground"), Padding = new Thickness(16), Content = body,
		};
	}

	// The phone's back button inside a plugin's space leaves the space, not the app.
	protected override bool OnBackButtonPressed()
	{
		if (_openSpace is null)
			return base.OnBackButtonPressed();
		_openSpace = null;
		RebuildCatalog();
		return true;
	}

	private static Border GroupBorder(View content) => new()
	{
		StrokeThickness = 0, BackgroundColor = DesignTheme.ColorOf("Surface"), Content = content,
		StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
	};

	// "Media  31" on the left, "Show all" / "Show less" on the right.
	private View GroupTitle(CatalogGroup group)
	{
		var title = new Label
		{
			Text = $"{group.Title}  {group.Count}", FontSize = 15, FontAttributes = FontAttributes.Bold,
			TextColor = DesignTheme.ColorOf("Muted"), VerticalOptions = LayoutOptions.Center,
		};
		var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Margin = new Thickness(4, 8, 4, 0) };
		grid.Add(title, 0, 0);
		if (group.CanToggle)
		{
			var toggle = new Label
			{
				Text = L10n.Get(group.IsExpanded ? "lblShowLess" : "lblShowAll"), FontSize = 14, FontAttributes = FontAttributes.Bold,
				TextColor = DesignTheme.ColorOf("Accent"), VerticalOptions = LayoutOptions.Center, Padding = new Thickness(8, 4),
			};
			var tap = new TapGestureRecognizer();
			tap.Tapped += (_, _) =>
			{
				if (!_expanded.Remove(group.CategoryId))
					_expanded.Add(group.CategoryId);
				RebuildCatalog();
			};
			toggle.GestureRecognizers.Add(tap);
			grid.Add(toggle, 1, 0);
		}
		return grid;
	}

	private string SublineFor(GitHubRelease release)
	{
		var category = AppCategories.DisplayName(release.Category, L10n.Get);
		var subline = release.HasVariants
			? $"{category} · {string.Format(L10n.Get("lblVariantsCount"), release.Assets.Count)}"
			: category;
		return release.Downloads > 0
			? $"{subline} · {string.Format(L10n.Get("lblDownloadsCount"), DownloadStatsService.Compact(release.Downloads))}"
			: subline;
	}

	private static BoxView Hairline() => new() { HeightRequest = 1, Margin = new Thickness(16, 0, 0, 0), Color = DesignTheme.ColorOf("Hair") };

	// One list row: the letter tile (the app's icon once it is loaded, #1000), name and subline, the
	// source line for an app that is not from the official catalog (#1018), a chevron; tapping opens
	// the app sheet. A repository that could not be checked is listed faded: nothing installs from it.
	private View CatalogRow(GitHubRelease release, string subline)
	{
		var tile = AppTile(release, _icons);
		var text = new VerticalStackLayout
		{
			Spacing = 1, VerticalOptions = LayoutOptions.Center,
			Children =
			{
				NameLine(release),
				TaggedSubline(release, SelectedTvVersion, subline),
			},
		};
		var sourceLine = CatalogSourceLabels.Line(release.Source, L10n.Get);
		if (SourceLineView.Build(sourceLine) is { } source)
			text.Children.Add(source);
		var chevron = new Microsoft.Maui.Controls.Shapes.Path
		{
			Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter().ConvertFromInvariantString("M1,1 L7,6.5 L1,12")!,
			Stroke = new SolidColorBrush(DesignTheme.ColorOf("Ink")), StrokeThickness = 2, Opacity = 0.35,
			WidthRequest = 8, HeightRequest = 13, VerticalOptions = LayoutOptions.Center,
		};
		var grid = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(44), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
			ColumnSpacing = 12, Padding = new Thickness(16, 11), MinimumHeightRequest = 52,
		};
		grid.Add(tile, 0, 0);
		grid.Add(text, 1, 0);
		grid.Add(chevron, 2, 0);
		if (sourceLine.Kind == SourceLineKind.Blocked)
			grid.Opacity = 0.6;
		var tap = new TapGestureRecognizer();
		tap.Tapped += async (_, _) => await OpenAppAsync(release, subline);
		grid.GestureRecognizers.Add(tap);
		return grid;
	}

	// The app's name, with "New" behind it on an app a catalog brought while the app was open (#1157)
	// or that was added to the catalog in the last 14 days (#1226).
	private View NameLine(GitHubRelease release)
	{
		var name = new Label { Text = release.Name, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation };
		if (!_catalogNews.IsNew(release) && !CatalogAdded.IsRecent(release, CatalogAdded.Today))
			return name;

		var pill = new Border
		{
			StrokeThickness = 0,
			StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 999 },
			BackgroundColor = DesignTheme.ColorOf("AccentSoft"),
			Padding = new Thickness(8, 1),
			VerticalOptions = LayoutOptions.Center,
			Content = new Label
			{
				Text = L10n.Get("lblCatalogNew"), FontSize = 11, FontAttributes = FontAttributes.Bold,
				TextColor = DesignTheme.ColorOf("Accent"),
			},
		};
		var line = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) },
			ColumnSpacing = 8,
		};
		line.Add(name, 0, 0);
		line.Add(pill, 1, 0);
		return line;
	}

	/// <summary>
	/// The 44 px tile before an app's name: its letter on the category colour, replaced by the icon
	/// from the catalog once that is on disk (#1000). A cached icon shows at once; none keeps the letter.
	/// </summary>
	internal static Border AppTile(GitHubRelease release, CatalogIcons? icons) => AppTile(release, icons, CatalogIcons.IconAssetOf(release));

	/// <param name="iconAsset">The file whose icon the tile shows; null leaves the letter.</param>
	internal static Border AppTile(GitHubRelease release, CatalogIcons? icons, Asset? iconAsset)
	{
		var letter = new Label
		{
			Text = AppTiles.Letter(release.Name), FontSize = 20, FontAttributes = FontAttributes.Bold,
			TextColor = DesignTheme.ColorOf("OnAccent"), HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
		};
		var image = new Image { Aspect = Aspect.AspectFill, IsVisible = false };
		var tile = new Border
		{
			WidthRequest = 44, HeightRequest = 44, StrokeThickness = 0,
			StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 11 },
			BackgroundColor = DesignTheme.TileColor(release.Category, release.Name),
			Content = new Grid { Children = { letter, image } },
		};
		if (icons is not null && iconAsset is not null)
			_ = ShowIconAsync(icons, iconAsset, image, letter);
		return tile;
	}

	private static async Task ShowIconAsync(CatalogIcons icons, Asset asset, Image image, Label letter)
	{
		var path = await icons.PathForAsync(asset);
		if (path is null)
			return;
		await MainThread.InvokeOnMainThreadAsync(() =>
		{
			image.Source = ImageSource.FromFile(path);
			image.IsVisible = true;
			letter.IsVisible = false;
		});
	}

	// The grey line under the name, opened by the row's tags (#1041 follow-up, option B; Core
	// CatalogTags): amber for a warning, grey for information. The tags never shorten; the category
	// and downloads after them do. The same tags as the desktop.
	private static View TaggedSubline(GitHubRelease release, Version? tvVersion, string subline)
	{
		var rest = new Label { Text = subline, FontSize = 13, TextColor = DesignTheme.ColorOf("Muted"), LineBreakMode = LineBreakMode.TailTruncation };
		// With Show beta versions on (#1191), an app with a beta gets a "Beta x" tag.
		var tags = Apps2Samsung.Design.CatalogTags.For(release, tvVersion, L10n.Get, MobileSettings.ShowBetaVersions);
		if (tags.Count == 0)
			return rest;
		var text = new FormattedString();
		foreach (var tag in tags)
		{
			text.Spans.Add(new Span { Text = tag.Text, FontAttributes = FontAttributes.Bold, TextColor = DesignTheme.ColorOf(tag.IsWarning ? "Warn" : "Muted") });
			text.Spans.Add(new Span { Text = " · ", TextColor = DesignTheme.ColorOf("Muted") });
		}
		var line = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
		line.Add(new Label { FormattedText = text, FontSize = 13, LineBreakMode = LineBreakMode.NoWrap }, 0, 0);
		line.Add(rest, 1, 0);
		return line;
	}

	// The catalog is rebuilt once typing pauses: a rebuild lays out every matching row, and one letter
	// matches most of the catalog, so rebuilding per keystroke froze the field while typing.
	private CancellationTokenSource? _searchPause;
	private static readonly TimeSpan SearchPause = TimeSpan.FromMilliseconds(250);

	private async void OnSearchChanged(object? sender, TextChangedEventArgs e)
	{
		_query = (e.NewTextValue ?? string.Empty).Trim();
		_searchPause?.Cancel();
		var pause = _searchPause = new CancellationTokenSource();
		// Clearing the field shows the groups again at once.
		if (_query.Length > 0)
		{
			try { await Task.Delay(SearchPause, pause.Token); }
			catch (TaskCanceledException) { return; }
		}
		if (!pause.IsCancellationRequested)
			RebuildCatalog();
	}

	// The app sheet: preview, description, the version or variant to install, Install for the
	// selected TV. Hands back the release and file, or null when closed.
	private async Task OpenAppAsync(GitHubRelease release, string subline, string? installedVersion = null, bool isUpdate = false, Asset? openOn = null, bool fromLink = false)
	{
		if (_busy)
			return;
		var tvName = _tv.HasTv ? _tv.DisplayName : null;
		// Settings > Advanced > Skip Developer Mode checks (#1026): Install without the sdb port, so
		// a tester sees where the install really fails.
		var tvReady = _tv.HasTv && (_tv.DebugPortOpen || MobileSettings.SkipDevModeChecks);

		var several = HasSeveralReleases(release.Name);
		IReadOnlyList<GitHubRelease> versions = several ? VersionsOf(release) : new List<GitHubRelease> { release };
		if (versions.Count == 0)
			versions = new List<GitHubRelease> { release };

		// "Show all versions" stores the setting and reloads the catalog: older releases are only
		// fetched while it is on.
		Func<bool, Task<IReadOnlyList<GitHubRelease>>>? showAll = several
			? async on =>
			{
				MobileSettings.ShowAllJellyfinVersions = on;
				await LoadCatalogAsync();
				return VersionsOf(release);
			}
			: null;

		// The version the TV runs, when this sheet came from the On the TV tab (#888).
		if (!string.IsNullOrWhiteSpace(installedVersion))
			subline = string.Format(L10n.Get("lblInstalledVersionOnTv"), installedVersion) + " · " + subline;
		var sheet = new AppSheetPage(versions, (version, asset) => CatalogPreviews.For(_manifest, version, asset), subline, tvName, tvReady,
			CatalogFavorites.IsFavorite(_favorites, release, _allReleases), (_, on) => SetFavorite(release, on), showAll, isUpdate,
			// The developer's name tapped: the search box takes it, and the list shows their apps (#888).
			searchAuthor: author => SearchEntry.Text = author,
			tvVersion: SelectedTvVersion,
			// The variant the TV got (#975), when the sheet came from On the TV.
			openOn: openOn,
			icons: _icons,
			// The same app from the other sources that list it (#1018): a tap opens that one's sheet.
			alsoOffered: AlsoOffered(release),
			openOther: other => _ = OpenAppAsync(other, SublineFor(other)),
			fromLink: fromLink);
		await Navigation.PushModalAsync(sheet);
		var choice = await sheet.Result;
		if (choice is not null)
			await InstallAsync(choice.Release, choice.Asset, null, choice.NewPackageId, choice.OwnPackageId);
	}

	// The newest copy of the app from every other source in the list (#1018), one per source.
	private List<GitHubRelease> AlsoOffered(GitHubRelease release) => ListedReleases()
		.Where(r => string.Equals(r.Name, release.Name, StringComparison.OrdinalIgnoreCase) && r.Source.Key != release.Source.Key)
		.GroupBy(r => r.Source.Key)
		.Select(g => g.First())
		.ToList();

	// "Your own package": a .wgt or .tpk from the phone, then the same install as a catalog app.
	private async void OnOwnFileTapped(object? sender, TappedEventArgs e)
	{
		if (_busy)
			return;
		var path = await PickCustomWgtAsync();
		if (path is not null)
			await InstallAsync(null, null, path);
	}

	// Lets the user pick a local .wgt or .tpk (the desktop takes both); copies it into the cache so re-signing/cleanup never touches
	// their original file. Returns the cache copy's path, or null when nothing valid was picked.
	private Task<string?> PickCustomWgtAsync() => TvToolHooks.PickPackageCopyAsync(SetStatus);

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_tv.Changed -= OnTvChanged;
	}

	// The list, the selection or the scan changed (here or from another tab's ▾): the scan's or the
	// picker's word goes on the card, unless an install is talking.
	private void OnTvChanged()
	{
		if (!_busy && !string.IsNullOrEmpty(_tv.Status))
			_status = _tv.Status;
		if (_tv.Ip != _failedTvIp)
			_installFailed = false;
		UpdateTvCard();
		if (_tv.HasTv && _tv.DebugPortOpen && _tv.Selected is { } tv && TizenVersionCache.TryGet(tv.Ip) is null)
			_ = ProbeTizenVersionAsync(tv.Ip);
	}

	/// <summary>The selected TV's Tizen version, once a capability report or a probe said it; null until then.</summary>
	private Version? SelectedTvVersion => _tv.Selected is { } tv ? TizenVersionCache.TryGet(tv.Ip) : null;

	// One capability round-trip when a ready TV is selected (TV-Store#47): the catalog can then say
	// which apps this set is too old for. The list is rebuilt when the answer comes in.
	private async Task ProbeTizenVersionAsync(string ip)
	{
		await TizenVersionCache.ProbeAsync(_sdb, ip);
		if (TizenVersionCache.TryGet(ip) is not null && _tv.Selected?.Ip == ip)
			MainThread.BeginInvokeOnMainThread(RebuildCatalog);
	}

	// The TV pill in the top bar (only with more than one TV): the Switch TV sheet.
	private async void OnChangeTvClicked(object? sender, EventArgs e)
	{
		if (_busy)
			return;
		await TvPicker.ChooseAsync(this, _tv);
	}

	// The ⋯ in the top bar: what used to be the chips on the TV card, plus adding a TV the scan
	// didn't find, then what the catalog lists. TV information and the toolbox need a TV, so they
	// only show with one.
	private async void OnMoreClicked(object? sender, EventArgs e)
	{
		var entries = new List<(MoreMenuItem Item, Func<Task> Run)>
		{
			(new(L10n.Get("lblRescanForTvs"), MoreMenu.IconRescan), RescanAsync),
			(new(L10n.Get("lblAddTvByIp"), MoreMenu.IconAdd), AddTvByIpAsync),
		};
		if (_tv.HasTv)
		{
			entries.Add((new(L10n.Get("lblTvInformation"), MoreMenu.IconInfo), ShowDeviceInfoAsync));
			entries.Add((new(L10n.Get("lblToolbox"), MoreMenu.IconToolbox), ShowTvToolboxAsync));
		}
		entries.Add((new(L10n.Get("lblShowAdultApps"), MoreMenu.IconShow, Checked: MobileSettings.ShowAdultApps), ToggleAdultAppsAsync));
		entries.Add((new(L10n.Get("lblShowRootApps"), MoreMenu.IconShow, Checked: MobileSettings.ShowRootApps), ToggleRootAppsAsync));
		entries.Add((new(L10n.Get("lblShowClosedSourceApps"), MoreMenu.IconShow, Checked: MobileSettings.ShowClosedSourceApps), ToggleClosedSourceAppsAsync));
		entries.Add((new(L10n.Get("lblShowBetaVersions"), MoreMenu.IconShow, Checked: MobileSettings.ShowBetaVersions), ToggleBetaVersionsAsync));
		// A source of the user's own (a repository, release or file link), listed from the next refresh.
		entries.Add((new(L10n.Get("lblAddSource"), MoreMenu.IconAdd), AddSourceAsync));
		entries.Add((new(L10n.Get("lblReloadCatalog"), MoreMenu.IconRescan), ReloadCatalogAsync));

		var chosen = await MoreMenu.ShowAsync(this, entries.Select(entry => entry.Item).ToArray());
		if (chosen >= 0)
			await entries[chosen].Run();
	}

	// Show adult (18+) apps (#850): turning it on asks "I am 18 or older" first; declined, nothing
	// is stored. The list follows at once.
	private async Task ToggleAdultAppsAsync()
	{
		if (!MobileSettings.ShowAdultApps
			&& !await DisplayAlert(L10n.Get("lblAdultConfirmTitle"), L10n.Get("lblAdultConfirmBody"), L10n.Get("lblAdultConfirmYes"), L10n.Get("keyNo")))
			return;
		MobileSettings.ShowAdultApps = !MobileSettings.ShowAdultApps;
		RebuildCatalog();
	}

	// Show root apps: on by default, no confirmation (the install asks).
	private Task ToggleRootAppsAsync()
	{
		MobileSettings.ShowRootApps = !MobileSettings.ShowRootApps;
		RebuildCatalog();
		return Task.CompletedTask;
	}

	// Show beta versions (#1191): off by default. On, an app with a beta says so and its sheet offers it;
	// the stable version stays the one that is selected.
	private Task ToggleBetaVersionsAsync()
	{
		MobileSettings.ShowBetaVersions = !MobileSettings.ShowBetaVersions;
		RebuildCatalog();
		return Task.CompletedTask;
	}

	// Show closed-source apps (#1016): on by default, no confirmation; off hides only the closed files.
	private Task ToggleClosedSourceAppsAsync()
	{
		MobileSettings.ShowClosedSourceApps = !MobileSettings.ShowClosedSourceApps;
		RebuildCatalog();
		return Task.CompletedTask;
	}

	// Add a source: the form, then the catalog is read again with the new source in it. The same
	// list lives under Settings > Installing > Your sources, where a source is removed.
	private async Task AddSourceAsync()
	{
		var sources = UserSources.Parse(MobileSettings.UserSourcesJson);
		var added = await UserSourceSheetPage.AskAsync(Navigation, sources);
		if (added is null)
			return;
		sources.Add(added);
		MobileSettings.UserSourcesJson = UserSources.Serialize(sources);
		if (!_catalogLoading)
			await LoadCatalogAsync();
	}

	// Reads the catalog again: the way out of an empty list after a failed load (#1127). Asked for
	// by hand, from the menu or by pulling the list (#1162): past the ten minutes a download is
	// otherwise reused for. When it ends on the saved copy again, the status line says so.
	private async Task ReloadCatalogAsync()
	{
		if (_catalogLoading)
			return;
		_catalogWatcher.Invalidate();
		var result = await LoadCatalogAsync();
		if (SavedCatalogCopy.Notice(result?.SavedAt, L10n.Get) is { } savedCopy)
			SetStatus(savedCopy);
	}

	private async void OnCatalogPulled(object? sender, EventArgs e)
	{
		try { await ReloadCatalogAsync(); }
		finally { CatalogRefresher.IsRefreshing = false; }
	}

	private async Task RescanAsync()
	{
		if (!_busy)
			await _tv.ScanAsync();
	}

	private async Task AddTvByIpAsync()
	{
		if (!_busy)
			await TvPicker.AddByIpAsync(this, _tv);
	}

	// The buttons on the no-TV card.
	private async void OnNoTvRescanClicked(object? sender, EventArgs e) => await RescanAsync();
	private async void OnNoTvAddClicked(object? sender, EventArgs e) => await AddTvByIpAsync();

	// The app's own page in the system Settings, where the Local Network switch lives on iOS (#824).
	private void OnNoTvSettingsClicked(object? sender, EventArgs e) => AppInfo.Current.ShowSettingsUI();

	private async Task ShowDeviceInfoAsync()
	{
		if (!_tv.HasTv)
		{
			SetStatus(L10n.Get("statusSelectTvFirst"));
			return;
		}
		await Navigation.PushAsync(new DeviceInfoPage(_sdb, _tv.Ip!, _tv.Label, _tv.DebugPortOpen));
	}

	// Same story as the remote: the toolbox rides the network channel, so it is offered for any TV
	// on the network, Developer Mode or not.
	private async Task ShowTvToolboxAsync()
	{
		if (!_tv.HasTv)
		{
			SetStatus(L10n.Get("statusSelectTvFirst"));
			return;
		}
		var tvIp = _tv.Ip!;
		var label = _tv.Label;

		// The toolbox's debug agent is a .wgt like any other: the normal pipeline (certificate, resign,
		// push) puts it on the TV when the set doesn't have it yet (#34).
		Func<string, Action<string>, Task<bool>> installWgt = async (wgtPath, report) =>
		{
			var (cert, _) = await _certFlow.RunAsync(Navigation, tvIp, label, false, report, new CancellationTokenSource());
			try
			{
				await _installer.InstallAsync(tvIp, wgtPath, cert, report,
					confirmRemove: () => ConfirmRemoveAsync(Path.GetFileNameWithoutExtension(wgtPath)));
			}
			catch (CertificateChainRejectedException refused) when (cert.Tizen is { } tizen)
			{
				// The TV only takes a Samsung certificate (#988): offer it, then sign and push again.
				report(string.Format(L10n.Get("statusTizenCertificateRefused"), label));
				if (!await _certFlow.ShowTizenRefusedAsync(Navigation, label, tizen, refused.Reason))
					return false;
				(cert, _) = await _certFlow.RunAsync(Navigation, tvIp, label, false, report, new CancellationTokenSource());
				await _installer.InstallAsync(tvIp, wgtPath, cert, report,
					confirmRemove: () => ConfirmRemoveAsync(Path.GetFileNameWithoutExtension(wgtPath)));
			}
			return true;
		};

		// Sign a package (#979) signs with the profile an install would use (TvToolHooks).
		var signingProfile = TvToolHooks.SigningProfileFor(_certFlow, _sdb, Navigation, tvIp, label);

		// The Package file section (#979): the same picker as "Your own package" (a cache copy, never
		// the user's file).
		Func<Task<string?>> pickPackage = PickCustomWgtAsync;

		await Navigation.PushAsync(new TvToolboxPage(_sdb, tvIp, label, installWgt, signingProfile, pickPackage));
	}

	// Downloads (or takes the picked file), provisions the certificate, installs on the selected
	// TV. The progress sheet walks through the steps; the TV card's LED pulses for the duration and
	// keeps the status line for when the sheet is swiped away.
	/// <summary>
	/// The values a community package asks for before it installs (#791): the sheet, prefilled
	/// with what was given last time, then stored for the patcher and for the next update. False
	/// when the user cancelled. A package whose catalog entry stopped asking forgets what was
	/// stored, so the patcher stays out of it.
	/// </summary>
	private async Task<bool> CollectUserSettingsAsync(GitHubRelease release, Asset asset)
	{
		if (asset.UserSettings is not { } spec)
		{
			var cleared = UserSettingsStore.Remove(MobileSettings.AppUserSettingsJson, asset.FileName);
			if (cleared != MobileSettings.AppUserSettingsJson)
				MobileSettings.AppUserSettingsJson = cleared;
			return true;
		}

		var current = UserSettingsStore.Get(MobileSettings.AppUserSettingsJson, asset.FileName)?.Values
			?? new Dictionary<string, string>();
		var sheet = new UserSettingsSheetPage(release.Name, spec, current);
		await Navigation.PushModalAsync(sheet);
		var values = await sheet.Result;
		if (values is null)
		{
			SetStatus(L10n.Get("statusInstallCancelled"));
			return false;
		}
		MobileSettings.AppUserSettingsJson = UserSettingsStore.Set(MobileSettings.AppUserSettingsJson, asset.FileName, spec, values);
		return true;
	}

	/// <param name="newPackageId">The sheet's "Install under a new package id" (#839); a rename made
	/// earlier for this TV applies either way.</param>
	/// <param name="ownPackageId">The sheet's "Back to its own package id" (#839): forget the rename
	/// remembered for this TV and install under the package's own id.</param>
	/// <summary>
	/// Writes down which of an app's files a TV got (#975, Core <c>InstalledVariantStore</c>): an app
	/// with several variants ships them under one id and version, so the TV's own list cannot tell
	/// them apart. Keyed by the catalog's app id, the id On the TV matches on.
	/// </summary>
	private static void RememberInstalledVariant(string tvIp, string? tvDuid, GitHubRelease release, Asset asset)
	{
		if (string.IsNullOrWhiteSpace(asset.AppId))
			return;
		MobileSettings.InstalledVariantsJson = Apps2Samsung.Packaging.InstalledVariantStore.Set(
			MobileSettings.InstalledVariantsJson,
			new Apps2Samsung.Packaging.InstalledVariantRecord
			{
				TvIp = tvIp,
				TvDuid = string.IsNullOrWhiteSpace(tvDuid) ? null : tvDuid,
				AppId = asset.AppId,
				CatalogApp = release.Name,
				Variant = asset.Variant,
				PackageFile = asset.FileName,
				InstalledAtUtc = DateTimeOffset.UtcNow,
				Source = release.Source.Key,
				WebVersion = string.IsNullOrWhiteSpace(asset.WebVersion) ? null : asset.WebVersion,
			});
	}

	private async Task InstallAsync(GitHubRelease? release, Asset? asset, string? customPath, bool newPackageId = false, bool ownPackageId = false)
	{
		if (_tv.Selected is not { } tv)
		{
			SetStatus(L10n.Get("statusSelectTvFirst"));
			return;
		}
		var custom = customPath is not null;
		if (!custom && (release is null || asset is null))
		{
			SetStatus(L10n.Get("statusSelectAppFirst"));
			return;
		}
		if (!custom && !await InstallAllowedAsync(release!))
			return;

		var tvIp = tv.Ip;

		// The USB drive (#1275): with the switch on, no install picks a place by itself (Core
		// UsbInstallQuestion). A .wgt is asked about every time; a package that cannot go on a drive
		// says so before it installs. Only TV-Store on the TV can install on a drive, and it needs
		// nothing of the developer connection, so this goes before those checks.
		var usbFileName = custom ? customPath! : asset!.FileName;
		var usbAppName = custom ? Path.GetFileNameWithoutExtension(customPath!) : release!.Name;
		var usbTvTizen = await Apps2Samsung.TvStore.UsbInstallQuestion.TvTizenAsync(MobileSettings.InstallToUsb, usbFileName, _sdb, tvIp);
		switch (Apps2Samsung.TvStore.UsbInstallQuestion.For(MobileSettings.InstallToUsb, usbFileName, usbTvTizen))
		{
			case Apps2Samsung.TvStore.UsbInstallQuestionKind.AskWhere:
			{
				var toUsb = L10n.Get("usbAskWhereUsb");
				var toTv = L10n.Get("usbAskWhereTv");
				var picked = await DisplayActionSheet(
					string.Format(L10n.Get("usbAskWhereTitle"), usbAppName), L10n.Get("lblCancel"), null, toUsb, toTv);
				if (picked == toUsb)
				{
					await SendToTvStoreAsync(release, asset, customPath, tvIp, usb: true);
					return;
				}
				// Cancel, a tap outside the sheet or the back button: nothing installs.
				if (picked != toTv)
				{
					SetStatus(L10n.Get("statusInstallCancelled"));
					return;
				}
				break;
			}
			case Apps2Samsung.TvStore.UsbInstallQuestionKind.TvStorageOnly:
				if (!await DisplayAlert(
						string.Format(L10n.Get("usbTvOnlyTitle"), usbAppName),
						string.Format(L10n.Get("usbTvOnlyBody"), usbAppName),
						L10n.Get("keyContinue"), L10n.Get("lblCancel")))
				{
					SetStatus(L10n.Get("statusInstallCancelled"));
					return;
				}
				break;
			case Apps2Samsung.TvStore.UsbInstallQuestionKind.TpkNeedsNewerTv:
				if (!await DisplayAlert(
						string.Format(L10n.Get("usbTvOnlyTitle"), usbAppName),
						string.Format(L10n.Get("usbTpkOldBody"), usbAppName, usbTvTizen),
						L10n.Get("keyContinue"), L10n.Get("lblCancel")))
				{
					SetStatus(L10n.Get("statusInstallCancelled"));
					return;
				}
				break;
		}

		// The device list is a scan snapshot; re-read the TV's Developer-Mode fields now so a
		// Developer-Mode IP corrected on the TV since the scan isn't still flagged as a mismatch.
		await _tv.RefreshSelectedAsync();

		// Shared pre-install guards (Core): a TV that still needs a restart, Developer Mode off, a
		// Developer-Mode IP pointing at another device or typed back to front, a TV on another subnet.
		// Same checks and wording as the desktop head, each one is Continue/Stop, never a hard block.
		var guardResult = InstallGuards.Evaluate(
			tv.Device,
			new InstallGuardOptions
			{
				LocalIps = LocalIps(),
				ConfiguredLocalIp = NetworkInfo.LocalIpFor(tv.Ip),
				SkipDevModeChecks = MobileSettings.SkipDevModeChecks,
			},
			_networkService);
		if (MobileSettings.SkipDevModeChecks)
			System.Diagnostics.Trace.WriteLine("[install] Developer Mode checks skipped (setting)");

		// The checks are about the developer connection; TV-Store's upload page needs none of it
		// (#979). A TV the checks would stop that runs TV-Store gets the offer to take the package
		// that way instead: TV-Store asks on the screen and signs it itself. Only when TV-Store is
		// already up: nothing is started on the TV uninvited (the toolbox's button does that).
		var offerTvIp = guardResult.CorrectedTvIp ?? tvIp;
		if (guardResult.Guards.Count > 0 && await TvStoreUpload.IsAvailableAsync(offerTvIp))
		{
			var detail = string.Join("\n", guardResult.Guards.Select(g => L10n.Get(g.TitleKey)));
			if (await DisplayAlert(
					L10n.Get("tvStoreOfferTitle"),
					$"{L10n.Get("tvStoreOfferBody")}\n\n{detail}",
					L10n.Get("keySendToTvStore"),
					L10n.Get("keyUseDeveloperConnection")))
			{
				await SendToTvStoreAsync(release, asset, customPath, offerTvIp);
				return;
			}
		}

		// The Developer-Mode guards share one answer: the guide, which re-checks the TV while it is
		// open and turns into Continue once it is fixed. The rest stay a Continue/Stop question.
		var developerModeGuards = guardResult.Guards.Where(g => g.Kind is InstallGuardKind.RestartRequired
			or InstallGuardKind.DeveloperModeOff or InstallGuardKind.DeveloperIpReversed or InstallGuardKind.DeveloperIpMismatch).ToList();
		if (developerModeGuards.Count > 0)
		{
			var guide = new DevModeGuidePage(_tv, LocalIps, fromInstall: true);
			await Navigation.PushModalAsync(guide);
			var goOn = await guide.Completion;
			UpdateTvCard();
			if (!goOn)
				return;
		}

		foreach (var guard in guardResult.Guards.Except(developerModeGuards))
		{
			var message = L10n.Get(guard.MessageKey);
			bool continueAnyway = await DisplayAlert(
				L10n.Get(guard.TitleKey),
				string.IsNullOrEmpty(guard.Detail) ? message : $"{message}\n\n{guard.Detail}",
				L10n.Get("keyContinue"), L10n.Get("keyStop"));
			if (!continueAnyway)
				return;
		}

		tvIp = guardResult.CorrectedTvIp ?? tvIp;

		// A package that gains root: what that means for this TV, before anything else.
		if (!custom && _batch is null && release!.IsRoot && !await DisplayAlert(
				string.Format(L10n.Get("lblRootConfirmTitle"), release.Name),
				string.Format(L10n.Get("lblRootConfirmBody"), release.Name),
				L10n.Get("lblRootConfirmYes"), L10n.Get("lblCancel")))
		{
			SetStatus(L10n.Get("statusInstallCancelled"));
			return;
		}

		// A community package that needs the user's own values (#791): the sheet first. Update all
		// reuses saved values that still pass, and asks only when something is missing (#1067).
		if (!custom && !(_batch is not null && SavedValuesComplete(asset!)) && !await CollectUserSettingsAsync(release!, asset!))
			return;

		// Updating TV-Store through TV-Store's own relay (#1005): say once, before the install, that
		// the TV will drop this connection while it restarts TV-Store and that the update still goes
		// through, so the drop is not read as a failed install. The catalog names the package id;
		// a picked file is read for it.
		if (await SdbEndpoint.ResolvePortAsync(tvIp) != SdbEndpoint.DirectPort)
		{
			var renames = MobileSettings.PackageIdRenamesJson;
			var selfUpdate = custom
				? await TvStoreSelfUpdate.AppliesAsync(tvIp, customPath!, renames)
				: TvStoreSelfUpdate.IsTvStore(asset!.PackageId, null, renames);
			if (selfUpdate)
				await DisplayAlert(L10n.Get(TvStoreSelfUpdate.NoticeTitleKey), L10n.Get(TvStoreSelfUpdate.NoticeKey), L10n.Get("lblOk"));
		}

		var appName = custom ? Path.GetFileNameWithoutExtension(customPath!) : release!.Name;
		var appTitle = custom || string.IsNullOrWhiteSpace(release!.TagName) || !HasSeveralReleases(release.Name)
			? appName
			: $"{appName} {release.TagName}";
		if (_batch is { } run)
			appTitle = string.Format(L10n.Get(run.Restore ? "lblRestoreProgressApp" : "lblUpdateAllProgress"), run.Index + 1, run.Count, appName);
		// Auto-request Partner signing if the selected app's manifest declares cert_level: partner.
		var requirePartner = !custom && release!.RequiresPartner;

		_busy = true;
		_installFailed = false;
		_tv.IsLocked = true;
		UpdateTvCard();
		// Not disposed: it has no timer, and Cancel on a disposed source would throw from the sheet.
		var cancel = new CancellationTokenSource();
		_progress = new InstallProgressPage(appTitle, custom ? null : release!.Category, _tv.DisplayName, MobileSettings.OpenAfterInstall);
		_progress.CancelRequested += (_, _) => cancel.Cancel();
		await Navigation.PushModalAsync(_progress);
		// The install must finish in the foreground: iOS suspends a backgrounded app, and a screen
		// timeout halfway through the push would leave the TV without the old copy or the new one.
		DeviceDisplay.Current.KeepScreenOn = true;
		string? wgtPath = null;
		// True while the package downloads, so a connection failure there gets its own message.
		bool downloading = false;
		try
		{
			// Download first so we can inspect the package's declared privileges before signing.
			SetStep(InstallStep.Download);
			downloading = !custom;
			wgtPath = custom ? customPath! : await _installer.DownloadAsync(asset!.DownloadUrl, SetStatus, cancel.Token);
			downloading = false;
			cancel.Token.ThrowIfCancellationRequested();
			if (!custom && DigestProblem(release!, asset!, wgtPath) is { } digest)
			{
				wgtPath = null;
				FailProgress(digest);
				return;
			}

			// Partner if the manifest declared it OR the .wgt itself needs a partner-level privilege.
			var needsPartner = requirePartner || WgtPrivileges.RequiresPartner(wgtPath);
			// Provisioning reuses a valid cert already covering this TV and only triggers a Samsung
			// sign-in when it must (re)generate, so no login prompt when a cert is already in place.
			SetStep(InstallStep.Certificate);
			var (cert, _) = await _certFlow.RunAsync(Navigation, tvIp, _tv.DisplayName, needsPartner, SetStatus, cancel);
			cancel.Token.ThrowIfCancellationRequested();

			// The signing certificate's validity period may not have started yet, a Samsung TV
			// rejects such a package ("Certificate in signature is not valid yet"). Hold the install
			// behind a countdown to the moment it becomes valid instead of pushing something the TV
			// will refuse; the loop re-runs the check once the user chooses to continue.
			// The catalog entry a colliding package's new id is derived from (#1028); a picked file
			// is keyed on its own id and name.
			var catalogKey = custom ? null : PackageIdCollisions.CatalogKey(release, asset);
			PackageIdRename? rename = null;
			while (true)
			{
				try
				{
					await _installer.InstallAsync(tvIp, wgtPath, cert, SetStatus, SetStep, cancel.Token,
						confirmRemove: () => ConfirmRemoveAsync(appName),
						packageId: new PackageIdPolicy(cert.Duid, newPackageId, ownPackageId, catalogKey,
							custom ? null : Apps2Samsung.Catalog.InstalledAppUpdates.RecordedInstallOf(release, asset, MobileSettings.InstalledVariantsJson, tvIp, cert.Duid)),
						confirmReplace: ConfirmReplaceAsync,
						renamed: r => rename = r);
					break;
				}
				catch (CertificateNotYetValidException notYetValid)
				{
					SetStatus(L10n.Get("certificateWaiting"));
					var wait = new CertificateWaitPage(notYetValid.Result);
					await Navigation.PushModalAsync(wait);
					if (!await wait.Completion)
					{
						FailProgress(L10n.Get("certificateWaitCancelled"));
						return;
					}
				}
				catch (CertificateChainRejectedException refused) when (cert.Tizen is { } tizen)
				{
					// The TV refused the Tizen certificate's chain (#988): it only takes a Samsung one.
					// The sheet says so and offers the switch; a yes signs this package again, Samsung.
					var message = string.Format(L10n.Get("statusTizenCertificateRefused"), _tv.DisplayName);
					SetStatus(message);
					if (!await _certFlow.ShowTizenRefusedAsync(Navigation, _tv.DisplayName, tizen, refused.Reason))
					{
						FailProgress(message);
						return;
					}
					SetStep(InstallStep.Certificate);
					(cert, _) = await _certFlow.RunAsync(Navigation, tvIp, _tv.DisplayName, needsPartner, SetStatus, cancel);
					cancel.Token.ThrowIfCancellationRequested();
				}
			}

			// Which file this TV got (#975): On the TV compares with it and its Update opens the sheet on it.
			if (!custom)
				RememberInstalledVariant(tvIp, cert.Duid, release!, asset!);

			SetStatus("✓ " + string.Format(L10n.Get("statusInstalledOpenApps"), appName));
			await CloseProgressAsync();
			if (_batch is { } done)
			{
				done.Succeeded = true;
				return;
			}
			// The step only the user can take, now that the package is on the TV.
			if (!custom && release!.IsRoot)
				await DisplayAlert(string.Format(L10n.Get("lblRootAfterInstallTitle"), appName), L10n.Get("lblRootAfterInstallBody"), L10n.Get("lblOk"));
			await Navigation.PushModalAsync(new InstallCompletePage(appName, SeparateAppNote(rename)));
		}
		catch (OperationCanceledException) when (cancel.IsCancellationRequested)
		{
			// Cancel on the sheet: it stops before the old copy is removed or the package pushed, so the
			// TV still has what it had and there is nothing to report but that. In Update all it stops the run.
			SetStatus(L10n.Get("statusInstallCancelled"));
			if (_batch is { } stopped)
			{
				stopped.Stop = true;
				stopped.Failure = L10n.Get("statusInstallCancelled");
			}
			await CloseProgressAsync();
		}
		catch (Exception ex) when (downloading && NetworkFailure.LocalizationKey(ex) is { } networkKey)
		{
			// The connection, not the app: an HttpClient timeout is a TaskCanceledException too, and
			// used to fall into the sign-in catch below and say "sign-in cancelled" (#809).
			System.Diagnostics.Trace.WriteLine($"[installer] Download failed: {ex}");
			FailProgress($"{L10n.Get("DownloadFailed")} {L10n.Get(networkKey)}");
		}
		catch (TaskCanceledException)
		{
			FailProgress(L10n.Get("statusSignInCancelled"));
		}
		catch (UserSettingsPatchException ex)
		{
			// The package changed upstream: the text a user setting replaces is gone (#791).
			System.Diagnostics.Trace.WriteLine($"[UserSettings] {ex.Message}");
			FailProgress(ex.Find is null
				? string.Format(L10n.Get("statusUserSettingsFileMissing"), ex.PackageFile, ex.File)
				: string.Format(L10n.Get("statusUserSettingsFindMissing"), ex.PackageFile, ex.Find, ex.File));
		}
		catch (ReplaceDeclinedException declined)
		{
			// The user kept the other app that has this native package's id (#1028): nothing changed.
			FailProgress(string.Format(L10n.Get("replaceDeclined"), declined.Collision.OccupantName, declined.Collision.PackageName));
		}
		catch (RemovalDeclinedException)
		{
			// The user kept the installed copy (#825): the TV is as it was, say so without "failed".
			FailProgress(string.Format(L10n.Get("removeDeclined"), appName));
		}
		catch (SamsungAccountEmailMissingException)
		{
			// The Samsung account has no email, so the distributor CSR has nothing to put in its
			// emailAddress field, this used to surface as a bare NullReferenceException (issue #606).
			// Only the user can fix it, on their Samsung account page, so offer to open it.
			SetStatus(L10n.Get("statusSamsungAccountNoEmail"));
			await CloseProgressAsync();
			await Navigation.PushModalAsync(new AccountEmailSheetPage());
		}
		catch (Exception ex)
		{
			System.Diagnostics.Trace.WriteLine($"[installer] Install failed: {ex}");
			FailProgress(string.Format(L10n.Get("statusInstallFailed"), ex.Message));
			// Re-read the TV so the card says what is wrong now (a relay just switched off, a Host PC
			// IP changed since the scan), then keep it amber with the failure as its line.
			_installFailed = true;
			_failedTvIp = _tv.Ip;
			try { await _tv.RefreshSelectedAsync(); } catch (Exception refresh) { System.Diagnostics.Trace.WriteLine($"[installer] Re-read after the failure failed: {refresh.Message}"); }
			MainThread.BeginInvokeOnMainThread(UpdateTvCard);
		}
		finally
		{
			DeviceDisplay.Current.KeepScreenOn = false;
			// Clean up the staged package unless the user opted to keep it. For a custom install
			// this is the cache copy, never the user's original file.
			if (wgtPath is not null && !MobileSettings.KeepWgtFile)
			{
				try { File.Delete(wgtPath); } catch { /* best-effort */ }
			}

			_busy = false;
			_tv.IsLocked = false;
			// A failed install leaves the sheet up with the reason and Close; it stops listening here.
			_progress = null;
			UpdateTvCard();
		}
	}

	// Update all (#1067): saved values for a package that asks for some, still valid, so no sheet is needed.
	private static bool SavedValuesComplete(Asset asset)
	{
		if (asset.UserSettings is not { Fields.Count: > 0 } spec)
			return true;
		var saved = UserSettingsStore.Get(MobileSettings.AppUserSettingsJson, asset.FileName)?.Values;
		return saved is not null && spec.Fields.All(f => UserSettingsStore.Validate(f, saved.TryGetValue(f.Key, out var v) ? v : null) is null);
	}

	/// <summary>
	/// Update all (#1067): the apps one after the other through <see cref="InstallAsync"/>, the same
	/// pipeline as a single Update, on the selected TV. Cancel on a progress sheet stops the run after
	/// that app. A package that gains root is left for its own Update (it needs its confirmation).
	/// Ends with one alert that says what was updated and why anything was not.
	/// </summary>
	// One install under the package's own id, for On the TV's "Move to its own package id" (#1276).
	// Run as a queue of one, so it answers whether it went through instead of ending on its own sheet.
	private async Task<(bool Installed, string? Why)> InstallUnderOwnIdAsync(GitHubRelease release, Asset asset)
	{
		// A queue leaves out the question a root package asks first; such an app is moved from its catalog sheet.
		if (_busy || _tv.Selected is null || release.IsRoot)
			return (false, null);
		var run = new BatchRun { Index = 0, Count = 1 };
		_batch = run;
		try
		{
			await InstallAsync(release, asset, null, ownPackageId: true);
		}
		finally
		{
			_batch = null;
		}
		return (run.Succeeded, run.Failure);
	}

	private async Task<IReadOnlyList<UpdateAllOutcome>> UpdateAllAsync(IReadOnlyList<(GitHubRelease Release, Asset Asset)> items, bool restore = false)
	{
		var outcomes = new List<UpdateAllOutcome>();
		if (_busy || _tv.Selected is null)
			return outcomes;
		var stop = false;
		for (var i = 0; i < items.Count; i++)
		{
			var (release, asset) = items[i];
			if (stop)
			{
				outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.NotStarted, null));
				continue;
			}
			if (release.IsRoot)
			{
				outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Skipped, L10n.Get(restore ? "lblRestoreBlockedRoot" : "lblUpdateAllSkippedRoot")));
				continue;
			}
			var run = new BatchRun { Index = i, Count = items.Count, Restore = restore };
			_batch = run;
			try
			{
				await InstallAsync(release, asset, null);
			}
			finally
			{
				_batch = null;
			}
			stop = run.Stop;
			outcomes.Add(run.Succeeded
				? new UpdateAllOutcome(release.Name, UpdateAllState.Updated, asset.PackageVersion)
				: run.Failure is { } why
					? new UpdateAllOutcome(release.Name, UpdateAllState.Failed, why)
					: new UpdateAllOutcome(release.Name, UpdateAllState.Skipped, L10n.Get("statusInstallCancelled")));
		}

		var updated = outcomes.Count(o => o.State == UpdateAllState.Updated);
		var failed = outcomes.Count(o => o.State == UpdateAllState.Failed);
		var title = failed == 0
			? string.Format(L10n.Get(restore ? "lblRestoreDone" : "lblUpdateAllDone"), updated)
			: string.Format(L10n.Get(restore ? "lblRestoreDoneFailed" : "lblUpdateAllDoneFailed"), updated, failed);
		var lines = outcomes.Where(o => o.State != UpdateAllState.Updated).Select(o => o.State == UpdateAllState.NotStarted
			? string.Format(L10n.Get(restore ? "lblRestoreNotStarted" : "lblUpdateAllNotStarted"), o.Name)
			: $"{o.Name}: {o.Detail}");
		var body = string.Join("\n", lines);
		if (!restore && _tv.Selected is { } tv)
			CatalogStore.SetUpdates(tv.Ip, outcomes.Count(o => o.State != UpdateAllState.Updated));
		await DisplayAlert(title, body.Length == 0 ? title : body, L10n.Get("btn_Close"));
		return outcomes;
	}

	// The row under the TV card (#1067): how many apps had an update when On the TV last read this TV.
	private void ShowUpdatesRow()
	{
		var count = _tv.Selected is { } tv && CatalogStore.UpdatesByTv.TryGetValue(tv.Ip, out var n) ? n : 0;
		UpdatesRow.IsVisible = count > 0 && !_busy;
		UpdatesRowLabel.Text = count == 1 ? L10n.Get("lblUpdateAllOneTv") : string.Format(L10n.Get("lblUpdateAllManyTv"), count);
	}

	private async void OnUpdatesRowTapped(object? sender, TappedEventArgs e) => await Shell.Current.GoToAsync("//apps");

	// The row under the TV card on 13 May: how old the app is today, until its cross is tapped.
	private void ShowBirthdayRow()
	{
		var age = Birthday.AgeToday();
		BirthdayRow.IsVisible = age is not null && MobileSettings.BirthdayDismissedYear != DateTime.Now.Year;
		if (age is { } years)
			BirthdayRowLabel.Text = string.Format(L10n.Get("lblBirthdayTitle"), years);
	}

	private void OnBirthdayDismissTapped(object? sender, TappedEventArgs e)
	{
		MobileSettings.BirthdayDismissedYear = DateTime.Now.Year;
		BirthdayRow.IsVisible = false;
	}

	// A repository listed from its last verified copy (#1018): nothing is downloaded from it.
	private async Task<bool> InstallAllowedAsync(GitHubRelease release)
	{
		if (SignedRepositories.InstallBlocked(release, L10n.Get) is not { } blocked)
			return true;
		SetStatus(blocked);
		await DisplayAlert(release.Name, blocked, L10n.Get("lblOk"));
		return false;
	}

	// A signed repository's file that does not hash to the digest it signed for (#1018): the file
	// is deleted and nothing is installed. Null when the file is fine or not from a repository.
	private static string? DigestProblem(GitHubRelease release, Asset asset, string path)
	{
		var problem = SignedRepositories.DigestProblem(release, asset, path, L10n.Get);
		if (problem is null)
			return null;
		System.Diagnostics.Trace.WriteLine($"[installer] {problem}");
		try { File.Delete(path); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[installer] Could not delete {path}: {ex.Message}"); }
		return problem;
	}

	/// <summary>
	/// The way in without the developer connection (#979): the package, customized as an install
	/// would (the values asked before install included) but not signed, goes to TV-Store's upload
	/// page on the TV. TV-Store comes to the front and asks there; the install happens when Install
	/// is pressed on the TV, so the sheet closes on "waiting on the TV", not on "installed".
	/// </summary>
	private async Task SendToTvStoreAsync(GitHubRelease? release, Asset? asset, string? customPath, string tvIp, bool usb = false)
	{
		var custom = customPath is not null;
		if (!custom && !await InstallAllowedAsync(release!))
			return;

		// A package that gains root: what that means for this TV, before anything else.
		if (!custom && release!.IsRoot && !await DisplayAlert(
				string.Format(L10n.Get("lblRootConfirmTitle"), release.Name),
				string.Format(L10n.Get("lblRootConfirmBody"), release.Name),
				L10n.Get("lblRootConfirmYes"), L10n.Get("lblCancel")))
		{
			SetStatus(L10n.Get("statusInstallCancelled"));
			return;
		}

		// A community package that needs the user's own values (#791): the sheet first.
		if (!custom && !await CollectUserSettingsAsync(release!, asset!))
			return;

		var appName = custom ? Path.GetFileNameWithoutExtension(customPath!) : release!.Name;

		_busy = true;
		_installFailed = false;
		_tv.IsLocked = true;
		UpdateTvCard();
		var cancel = new CancellationTokenSource();
		_progress = new InstallProgressPage(appName, custom ? null : release!.Category, _tv.DisplayName, false);
		_progress.CancelRequested += (_, _) => cancel.Cancel();
		await Navigation.PushModalAsync(_progress);
		DeviceDisplay.Current.KeepScreenOn = true;
		string? wgtPath = null;
		bool downloading = false;
		try
		{
			SetStep(InstallStep.Download);
			downloading = !custom;
			wgtPath = custom ? customPath! : await _installer.DownloadAsync(asset!.DownloadUrl, SetStatus, cancel.Token);
			downloading = false;
			cancel.Token.ThrowIfCancellationRequested();
			if (!custom && DigestProblem(release!, asset!, wgtPath) is { } digest)
			{
				wgtPath = null;
				FailProgress(digest);
				return;
			}

			// Core reports en.json keys; sentences here.
			Action<string> report = line => SetStatus(ProgressText.Localize(line, L10n.Get));
			await _installer.CustomizeAsync(tvIp, wgtPath, report);
			SetStep(InstallStep.Install);
			if (usb)
			{
				// TV-Store installs it on the drive by itself; this waits for how that went.
				var usbResult = await TvStoreUsbInstall.RunAsync(tvIp, wgtPath, appName, L10n.Get, report, cancel.Token);
				if (usbResult.Failed)
				{
					FailProgress(usbResult.Body);
					return;
				}
				SetStatus("✓ " + usbResult.Title);
				await CloseProgressAsync();
				await DisplayAlert(usbResult.Title, usbResult.Body, L10n.Get("lblOk"));
				return;
			}
			var sent = await TvStoreHandoff.SendAsync(tvIp, wgtPath, report, cancel.Token);
			var body = string.Format(L10n.Get(sent.TvStoreOpened ? "tvStoreSentBody" : "tvStoreSentBodyClosed"), sent.Upload.Name);
			SetStatus("✓ " + body);
			await CloseProgressAsync();
			await DisplayAlert(L10n.Get("tvStoreSentTitle"), body, L10n.Get("lblOk"));
		}
		catch (OperationCanceledException) when (cancel.IsCancellationRequested)
		{
			SetStatus(L10n.Get("statusInstallCancelled"));
			await CloseProgressAsync();
		}
		catch (Exception ex) when (downloading && NetworkFailure.LocalizationKey(ex) is { } networkKey)
		{
			System.Diagnostics.Trace.WriteLine($"[installer] Download failed: {ex}");
			FailProgress($"{L10n.Get("DownloadFailed")} {L10n.Get(networkKey)}");
		}
		catch (UserSettingsPatchException ex)
		{
			System.Diagnostics.Trace.WriteLine($"[UserSettings] {ex.Message}");
			FailProgress(ex.Find is null
				? string.Format(L10n.Get("statusUserSettingsFileMissing"), ex.PackageFile, ex.File)
				: string.Format(L10n.Get("statusUserSettingsFindMissing"), ex.PackageFile, ex.Find, ex.File));
		}
		catch (Exception ex)
		{
			System.Diagnostics.Trace.WriteLine($"[installer] Hand-off to TV-Store failed: {ex}");
			FailProgress(string.Format(L10n.Get("lblToolboxTvStoreFailed"), ex.Message));
		}
		finally
		{
			DeviceDisplay.Current.KeepScreenOn = false;
			if (wgtPath is not null && !MobileSettings.KeepWgtFile)
			{
				try { File.Delete(wgtPath); } catch { /* best-effort */ }
			}
			_busy = false;
			_tv.IsLocked = false;
			_progress = null;
			UpdateTvCard();
		}
	}

	// The step the install reached, on the progress sheet (any thread).
	private void SetStep(InstallStep step) => SetStep(step, null);

	private void SetStep(InstallStep step, int? percent)
	{
		var sheet = _progress;
		if (sheet is not null)
			MainThread.BeginInvokeOnMainThread(() => sheet.SetStep(step, percent));
	}

	// A failure: the status line, and the sheet turns the current step red with the reason.
	// The remove-and-reinstall recovery erases the installed app's data on the TV, so it asks first
	// (#825). Shown from the progress sheet, the topmost page while an install runs.
	private Task<bool> ConfirmRemoveAsync(string appName) =>
		MainThread.InvokeOnMainThreadAsync(() =>
		{
			Page host = _progress ?? (Page)this;
			return host.DisplayAlert(
				string.Format(L10n.Get("confirmRemoveTitle"), appName),
				string.Format(L10n.Get("confirmRemove"), appName),
				L10n.Get("keyRemoveAndInstall"),
				L10n.Get("lblCancel"));
		});

	// A native package's id belongs to another app on the TV (#1028): replacing it erases that app,
	// so the user decides. Shown from the progress sheet, like the question above.
	private Task<bool> ConfirmReplaceAsync(PackageIdCollision collision) =>
		MainThread.InvokeOnMainThreadAsync(() =>
		{
			Page host = _progress ?? (Page)this;
			return host.DisplayAlert(
				string.Format(L10n.Get("confirmReplaceOtherTitle"), collision.OccupantName),
				string.Format(L10n.Get("confirmReplaceOther"), collision.OccupantName, collision.PackageName),
				L10n.Get("btnReplace"),
				L10n.Get("lblCancel"));
		});

	// "Installed as a separate app (…), because … already uses this id." when that is what happened (#1028).
	private static string? SeparateAppNote(PackageIdRename? rename) =>
		rename?.CollidedWith is { } other ? string.Format(L10n.Get("installedAsSeparateApp"), rename.NewId, other) : null;

	private void FailProgress(string message)
	{
		System.Diagnostics.Trace.WriteLine($"[installer] {message}");
		var sheet = _progress;
		if (_batch is { } run)
		{
			// Update all goes on to the next app: the reason waits for the summary, the sheet goes.
			run.Failure = message;
			_progress = null;
			if (sheet is not null)
				MainThread.BeginInvokeOnMainThread(async () => await sheet.CloseAsync());
			return;
		}
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_status = message;
			UpdateTvCard();
			sheet?.Fail(message);
		});
	}

	private async Task CloseProgressAsync()
	{
		var sheet = _progress;
		_progress = null;
		if (sheet is not null)
			await MainThread.InvokeOnMainThreadAsync(sheet.CloseAsync);
	}

	// The IPs this phone answers on, what the guards compare the TV's Developer-Mode IP against:
	// every LAN-side interface the scanner knows (Wi-Fi and the phone's own hotspot, #920), plus
	// the socket-derived seed where that enumeration yields nothing. Empty when offline: the
	// guards then skip the IP checks rather than guess.
	private List<string> LocalIps()
	{
		try
		{
			return _networkService.GetRelevantLocalIPs().Select(ip => ip.ToString()).ToList();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Trace.WriteLine($"[installer] Couldn't enumerate local IPs: {ex.Message}");
			return new List<string>();
		}
	}

	private void SetStatus(string message)
	{
		// Mirror every status line to the debug log (timestamped) so the log is a full transcript of
		// the scan/download/cert/install flow, not just the on-screen label.
		System.Diagnostics.Trace.WriteLine($"[installer] {message}");
		var sheet = _progress;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_status = message;
			UpdateTvCard();
			sheet?.Report(message);
		});
	}

	/// <summary>
	/// The TV card (Core's <see cref="TvCardStates"/>, via <see cref="TvSelection"/>) and the top bar
	/// for the selected TV, with this page's state on top: the LED pulses while an install runs and
	/// the status line is the card's message. Main thread only.
	/// </summary>
	private void UpdateTvCard()
	{
		ShowUpdatesRow();
		ShowBirthdayRow();
		var state = _tv.CardState();
		TopBar.ShowTv(_tv.HasTv || _tv.IsScanning ? state : state with { Name = L10n.Get("lblNoTvFound") });
		TopBar.TvCount = _tv.Tvs.Count;
		var noTv = !_tv.HasTv && !_tv.IsScanning;
		if (noTv)
		{
			var blocked = _tv.LocalNetworkBlocked;
			TopBar.Subtitle = L10n.Get(blocked ? "lblNoTvBlockedSubtitle" : "lblNoTvFoundHint");
			TopBar.Status = TopBarStatus.Warn;
			NoTvTitle.Text = L10n.Get(blocked ? "lblNoTvBlockedTitle" : "lblNoTvYetTitle");
			NoTvHint.Text = L10n.Get(blocked ? "lblNoTvBlockedHint" : "lblNoTvYetHint");
			NoTvAddBtn.IsVisible = !blocked;
			NoTvSettingsBtn.IsVisible = blocked;
		}
		TvCard.IsVisible = !noTv;
		NoTvCard.IsVisible = noTv;
		if (_busy)
			TopBar.Status = TopBarStatus.Busy;

		// The last install on this TV failed (a refused connection, most often): amber with the
		// failure as the line, until the TV changes or the next install starts.
		var failed = !_busy && _installFailed && state.IsDevice;
		// The TV in use refuses this phone (#1079, mockup C): the card says why in its own words. The
		// scan's line ("2 not ready: select one to see why") used to take this place, and the reason
		// sat in the top bar, cut off. Now the reason is on the card and the count is in the top bar.
		var ownProblem = !_busy && !failed && state.IsDevice && state.Problem != DevModeProblem.None;
		ShowOtherTv(ownProblem);
		if (ownProblem && _tv.Tvs.Count > 1)
		{
			var ips = LocalIps();
			var attention = _tv.Tvs.Count(t => t.Device is { } d && DevModeGuide.Diagnose(d, ips) != DevModeProblem.None);
			TopBar.Subtitle = string.Format(L10n.Get("lblTvsNeedAttention"), _tv.Tvs.Count, attention);
		}
		TvCard.State = state with
		{
			Led = _busy ? TvLed.Busy : failed && state.Led == TvLed.Ok ? TvLed.Warn : state.Led,
			Message = ownProblem || string.IsNullOrWhiteSpace(_status) ? state.Message : _status,
			Actions = _busy ? Array.Empty<TvCardAction>() : state.Actions,
		};
		TvCard.RouteText = TvCardStates.RouteText(TvCard.State, L10n.Get);
		SyncTvCardActions(TvCard.State.Actions);
	}

	// The row under the card: the first other TV that takes installs, while the one in use does not.
	private int _otherTv = -1;

	private void ShowOtherTv(bool ownProblem)
	{
		_otherTv = -1;
		if (ownProblem)
		{
			var ips = LocalIps();
			for (var i = 0; i < _tv.Tvs.Count && _otherTv < 0; i++)
			{
				var tv = _tv.Tvs[i];
				if (i == _tv.SelectedIndex || tv.Device is not { } device)
					continue;
				var (led, _) = TvCardStates.RowStatus(device, ips, NetworkInfo.LocalIpFor(tv.Ip), L10n.Get);
				if (led == TvLed.Ok)
				{
					_otherTv = i;
					var name = string.IsNullOrWhiteSpace(device.DeviceName) ? tv.Ip : device.DeviceName;
					OtherTvLabel.Text = string.Format(L10n.Get("lblOtherTvReady"), name);
				}
			}
		}
		OtherTvRow.IsVisible = _otherTv >= 0;
	}

	private void OnOtherTvRowTapped(object? sender, TappedEventArgs e)
	{
		if (!_busy && _otherTv >= 0 && _otherTv < _tv.Tvs.Count)
			_tv.Select(_otherTv);
	}

	// The chips under the status line (TvCardStates.ActionsFor): rebuilt only when the set changes.
	private IReadOnlyList<TvCardAction> _shownActions = Array.Empty<TvCardAction>();

	private void SyncTvCardActions(IReadOnlyList<TvCardAction> actions)
	{
		if (_shownActions.SequenceEqual(actions) && (TvCard.Actions is not null) == (actions.Count > 0))
			return;
		_shownActions = actions;
		if (actions.Count == 0)
		{
			TvCard.Actions = null;
			return;
		}
		var row = new HorizontalStackLayout { Spacing = 0 };
		foreach (var action in actions)
		{
			var button = new Button { Text = L10n.Get(TvCardStates.ActionLabelKey(action)), Style = (Style)Application.Current!.Resources["ChipButton"] };
			var captured = action;
			button.Clicked += async (_, _) => await RunTvCardActionAsync(captured);
			row.Add(button);
		}
		TvCard.Actions = row;
	}

	// A chip on the card: the guide for a Developer Mode problem or the relay, a re-read of the TV
	// for "Check again" and "I restarted it" (the debug port is probed again only when the scan saw
	// it closed, which is the restart case).
	private async Task RunTvCardActionAsync(TvCardAction action)
	{
		if (_busy || !_tv.HasTv)
			return;
		switch (action)
		{
			case TvCardAction.FixDeveloperMode:
			case TvCardAction.TurnOnRelay:
				OnTvCardTapped(this, EventArgs.Empty);
				break;
			case TvCardAction.CheckAgain:
			case TvCardAction.Restarted:
				_installFailed = false;
				await _tv.RecheckSelectedAsync();
				break;
		}
	}
}
