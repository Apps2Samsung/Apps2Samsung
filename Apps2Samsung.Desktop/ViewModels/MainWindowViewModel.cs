using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Apps2Samsung.Catalog;
using Apps2Samsung.Sdb;
using Apps2Samsung.Helpers;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Packaging;
using Apps2Samsung.Design;
using Apps2Samsung.Update;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Apps2Samsung.Styles;
using Apps2Samsung.Models;
using Apps2Samsung.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Apps2Samsung.Extensions;

namespace Apps2Samsung.ViewModels
{
    public partial class MainWindowViewModel : ViewModelBase, IDisposable
    {
        private readonly ITizenInstallerService _tizenInstaller;

        // Handed to the toolbox so a system app can be launched over the developer channel, which is
        // the only one that reaches a platform app (#641).
        private readonly ISdbEngine _sdbEngine;
        private readonly IDialogService _dialogService;

        // SSL warnings (#656) raised before the main window opened; shown by InitializeAsync.
        private readonly List<string> _pendingSslWarnings = new();
        private bool _windowOpened;
        private readonly INetworkService _networkService;
        private readonly ILocalizationService _localizationService;
        private readonly IThemeService _themeService;
        private readonly IUpdaterService _updaterService;
        private readonly IUpdateDialogService _updateDialogService;
        private readonly FileHelper _fileHelper;
        private readonly PackageHelper _packageHelper;
        private readonly SettingsViewModel _settingsViewModel;
        private readonly AddLatestRelease _addLatestRelease;
        private readonly DownloadStatsService _downloadStats;
        private readonly ProviderManifestService _providerManifestService;
        private CancellationTokenSource? _samsungLoginCts;
        private CancellationTokenSource? _initializationCts;

        [ObservableProperty]
        private ObservableCollection<GitHubRelease> releases = new ObservableCollection<GitHubRelease>();

        // Every entry the providers yielded; Releases is the slice of it the category filter lets through.
        private List<GitHubRelease> _allReleases = new();
        // Apps from a provider with a version history (Jellyfin): their sheet offers "Show all versions".
        private readonly HashSet<string> _multiVersionApps = new(StringComparer.OrdinalIgnoreCase);
        private GitHubRelease? _customEntry;
        // Set when the user's sources changed during a catalog load: one more load follows it.
        private bool _reloadReleasesWhenDone;

        [ObservableProperty]
        private ObservableCollection<CategoryOption> categories = new ObservableCollection<CategoryOption>();

        [ObservableProperty]
        private CategoryOption? selectedCategory;

        [ObservableProperty]
        private ObservableCollection<Asset> availableAssets = new ObservableCollection<Asset>();

        [ObservableProperty]
        private ObservableCollection<NetworkDevice> availableDevices = new ObservableCollection<NetworkDevice>();

        [ObservableProperty]
        private GitHubRelease? selectedRelease;

        [ObservableProperty]
        private Asset? selectedAsset;

        [ObservableProperty]
        private string customWgtPath = string.Empty;

        [ObservableProperty]
        private NetworkDevice? selectedDevice;

        [ObservableProperty]
        private bool isLoading;

        [ObservableProperty]
        private bool isLoadingDevices;

        [ObservableProperty]
        private string statusBar = string.Empty;

        /// <summary>The TV's install percentage (0-100), shown as the bar under the status line.</summary>
        [ObservableProperty]
        private int installProgress;

        /// <summary>
        /// The bar is only on screen while the TV is reporting: the steps before (download, signing,
        /// push) report no percentage, and the bar is hidden again once the install returns.
        /// </summary>
        [ObservableProperty]
        private bool isInstallProgressVisible;

        [ObservableProperty]
        private bool isSamsungLoginActive;

        [ObservableProperty]
        private bool darkMode;

        [ObservableProperty]
        private string vpnWarning = string.Empty;
        /// <summary>What the TV card shows: built in <see cref="UpdateTvCard"/> from the selected
        /// TV, the scan / install state and the status line, so the card and the status never
        /// disagree.</summary>
        [ObservableProperty]
        private TvCardState tvCard = new(string.Empty, string.Empty, TvLed.Off, string.Empty);

        /// <summary>The sidebar's status dot: the TV card's LED in the page's own colours.</summary>
        public IBrush TvLedBrush => DesignTheme.Brush(TvCard.Led switch
        {
            TvLed.Ok => "Ok",
            TvLed.Warn => "Warn",
            TvLed.Bad => "Bad",
            TvLed.Busy => "Accent",
            _ => "Muted",
        });

        partial void OnTvCardChanged(TvCardState value) => OnPropertyChanged(nameof(TvLedBrush));

        // The sections (#755): Install, On the TV, Remote and Settings live in the main window behind
        // a sidebar. The two TV-bound sections get a view model for the selected TV when first shown,
        // dropped when another TV is picked.
        public enum Section { Install, OnTheTv, TvStore, Remote, Settings }
        [ObservableProperty]
        private Section selectedSection = Section.Install;
        public bool IsInstallSection => SelectedSection == Section.Install;
        public bool IsOnTheTvSection => SelectedSection == Section.OnTheTv;
        public bool IsTvStoreSection => SelectedSection == Section.TvStore;
        public bool IsRemoteSection => SelectedSection == Section.Remote;
        public bool IsSettingsSection => SelectedSection == Section.Settings;
        public SettingsViewModel Settings => _settingsViewModel;
        [ObservableProperty]
        private InstalledAppsViewModel? installedAppsVm;
        [ObservableProperty]
        private RemoteViewModel? remoteVm;
        [ObservableProperty]
        private TvStoreViewModel? tvStoreVm;
        public bool HasSelectedTv => SelectedDevice is { } d && !string.IsNullOrWhiteSpace(d.IpAddress) && d.IpAddress != L("lblOther");
        private string SelectedTvLabel => SelectedDevice is null ? string.Empty
            : string.IsNullOrWhiteSpace(SelectedDevice.DisplayText) ? SelectedDevice.IpAddress : SelectedDevice.DisplayText;
        public string LblInstall => L("lblInstall");
        public string LblOnTheTv => L("lblOnTheTv");
        public string LblTvStoreTab => L("lblToolboxTvStore");
        public string LblRemoteTab => L("lblRemote");
        public string LblSettingsTab => L("lblSettingsTab");
        public string LblSelectTvFirst => L("lblSelectTvFirst");

        partial void OnSelectedSectionChanged(Section value)
        {
            OnPropertyChanged(nameof(IsInstallSection));
            OnPropertyChanged(nameof(IsOnTheTvSection));
            OnPropertyChanged(nameof(IsTvStoreSection));
            OnPropertyChanged(nameof(IsRemoteSection));
            OnPropertyChanged(nameof(IsSettingsSection));
        }

        [RelayCommand]
        private async Task ShowSectionAsync(string? name)
        {
            switch (name)
            {
                case nameof(Section.OnTheTv): await ShowInstalledAppsAsync(); break;
                case nameof(Section.TvStore): await ShowTvStoreAsync(); break;
                case nameof(Section.Remote): await ShowRemoteAsync(); break;
                case nameof(Section.Settings): SelectedSection = Section.Settings; break;
                default: SelectedSection = Section.Install; break;
            }
        }

        /// <summary>Another TV: the TV-bound sections start over the next time they are shown.</summary>
        private void DropTvSections()
        {
            InstalledAppsVm?.Dispose();
            InstalledAppsVm = null;
            TvStoreVm = null;
            var remote = RemoteVm;
            RemoteVm = null;
            if (remote is not null)
                _ = remote.DisposeAsync();
        }

        // The catalog (#755): a search field, category chips with counts, and the grouped list of
        // apps; tapping a row opens the app sheet (AppDetailWindow), which hands back the asset to
        // install. Releases / SelectedRelease / SelectedAsset stay the install pipeline's inputs;
        // the list is a view over them.
        private readonly HttpClient _httpClient;
        // The catalog's app icons (#1000), cached next to the manifest cache.
        private readonly CatalogIcons _catalogIcons;
        private ProviderManifest? _manifest;
        [ObservableProperty]
        private string searchText = string.Empty;
        public ObservableCollection<CatalogGroupView> CatalogGroupsView { get; } = new();
        // The category "Show all" opened as a page of its own; null on the grouped catalog.
        private string? _openCategoryId;
        private CatalogSort _categorySort;
        private static readonly HashSet<string> NoExpandedCategories = new();

        /// <summary>True while one category fills the Install screen: its header shows, the TV card
        /// and the other groups do not.</summary>
        public bool IsCategoryOpen => _openCategoryId is not null;

        // Plugins (TV-Store#206): a plugin that is on stands in the Hubs row as a card, and its
        // category opens as a space of its own, in its maker's words and colours. Its apps are
        // behind the card, not among the groups. The list and the switches are Settings > Plugins.
        private PluginsViewModel Plugins => _settingsViewModel.Plugins;
        public ObservableCollection<PluginCard> PluginCards { get; } = new();
        public bool HasPluginCards => PluginCards.Count > 0;

        /// <summary>The plugin whose space is open; null on the groups and on an ordinary category.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsSpaceOpen), nameof(LblCloseCategory))]
        private PluginCard? openSpace;
        public bool IsSpaceOpen => OpenSpace is not null;
        /// <summary>The way back from a category's page: "Show less", or out of a plugin's space.</summary>
        public string LblCloseCategory => L(IsSpaceOpen ? "lblPluginBack" : "lblShowLess");

        /// <summary>A plugin as the catalog draws it: the card in the Hubs row and the head of its space.</summary>
        public sealed record PluginCard(Apps2Samsung.Plugins.StorePlugin Plugin, int Apps, string CountText, string RuntimeText)
        {
            public string Name => Plugin.Name;
            public string Mark => Plugin.Mark.Length > 0 ? Plugin.Mark : Plugin.Name[..1].ToUpperInvariant();
            public string Line => Plugin.Tagline.Length > 0 ? Plugin.Tagline + " · " + CountText : CountText;
            public string Badge => Plugin.Badge;
            public bool HasBadge => Plugin.Badge.Length > 0;
            public string Description => Plugin.Description;
            public bool HasDescription => Plugin.Description.Length > 0;
            public bool HasRuntime => RuntimeText.Length > 0;
            public bool HasCode => Plugin.HasScript;
            public IBrush Ground => PluginsViewModel.Brush(Plugin, "ground");
            public IBrush Panel => PluginsViewModel.Brush(Plugin, "panel");
            public IBrush PanelFocus => PluginsViewModel.Brush(Plugin, "panelFocus");
            public IBrush Accent => PluginsViewModel.Brush(Plugin, "accent");
            public IBrush Ink => PluginsViewModel.Brush(Plugin, "text");
            public IBrush Body => PluginsViewModel.Brush(Plugin, "body");
            public IBrush Muted => PluginsViewModel.Brush(Plugin, "muted");
            public IBrush MarkGround => PluginsViewModel.Brush(Plugin, "markGround");
        }

        private PluginCard CardFor(Apps2Samsung.Plugins.StorePlugin plugin, int apps) => new(plugin, apps,
            string.Format(L("lblPluginApps"), apps),
            plugin.Runtime is { } runtime ? string.Format(L("lblPluginNeedsRuntime"), runtime.Name) : string.Empty);

        /// <summary>A card in the Hubs row: opens the plugin's space.</summary>
        [RelayCommand]
        private void EnterSpace(PluginCard? card)
        {
            if (card is not null)
                ShowCategory(card.Plugin.Category);
        }
        [ObservableProperty]
        private string openCategoryTitle = string.Empty;
        [ObservableProperty]
        private string openCategoryCount = string.Empty;
        public string CategorySortHeader => string.Format(L("lblSortBy"), L(_categorySort switch
        {
            CatalogSort.Downloads => "lblMostDownloaded",
            CatalogSort.Newest => "lblRecentlyAdded",
            _ => "lblSortName",
        }));
        public bool IsCategorySortName => _categorySort == CatalogSort.Name;
        public bool IsCategorySortDownloads => _categorySort == CatalogSort.Downloads;
        public bool IsCategorySortNewest => _categorySort == CatalogSort.Newest;

        private void OnCategoryChanged()
        {
            OnPropertyChanged(nameof(IsCategoryOpen));
            OnPropertyChanged(nameof(LblSearchApps));
            OnPropertyChanged(nameof(CatalogColumns));
            OnPropertyChanged(nameof(CatalogRowColumns));
            OnCategorySortChanged();
        }

        private void OnCategorySortChanged()
        {
            OnPropertyChanged(nameof(CategorySortHeader));
            OnPropertyChanged(nameof(IsCategorySortName));
            OnPropertyChanged(nameof(IsCategorySortDownloads));
            OnPropertyChanged(nameof(IsCategorySortNewest));
        }

        // Opening and closing a category empties the search field without a second rebuild.
        private bool _skipSearchRebuild;

        private void ShowCategory(string? id)
        {
            _openCategoryId = id;
            if (id is not null)
                _categorySort = CatalogGroups.DefaultSort(id);
            _searchPause?.Cancel();
            _skipSearchRebuild = true;
            SearchText = string.Empty;
            _skipSearchRebuild = false;
            OnCategoryChanged();
            RebuildCatalogRows(fromSearch: true);
        }

        /// <summary>The category page's "Show less" button: back to the groups.</summary>
        [RelayCommand]
        private void CloseCategory() => ShowCategory(null);

        /// <summary>The category page's Sort entries; the order lasts until the page closes.</summary>
        [RelayCommand]
        private void SortCategory(string order)
        {
            if (!Enum.TryParse<CatalogSort>(order, out var picked) || picked == _categorySort)
                return;
            _categorySort = picked;
            OnCategorySortChanged();
            RebuildCatalogRows(fromSearch: true);
        }
        // The apps the user starred (#755 favorites): a group of their own at the top of the list.
        private readonly HashSet<string> _favorites = new(
            (AppSettings.Default.FavoriteApps ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

        // One app, not every app of its name (#1252): CatalogFavorites keeps the name with the repository.
        private void SetFavorite(GitHubRelease release, bool isFavorite)
        {
            CatalogFavorites.Set(_favorites, release, isFavorite, _allReleases);
            AppSettings.Default.FavoriteApps = string.Join(";", _favorites);
            AppSettings.Default.Save();
            RebuildCatalogRows();
        }
        [ObservableProperty]
        private bool isCatalogEmpty;
        [ObservableProperty]
        private string catalogFoot = string.Empty;

        // The notice above the app list when the catalog could not be reached (#1267): what is on
        // screen instead (the saved copy, or nothing), with "Try again" next to it.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasCatalogNotice))]
        private string catalogNotice = string.Empty;
        public bool HasCatalogNotice => !string.IsNullOrEmpty(CatalogNotice);

        private void ShowCatalogNotice(bool nothingLoaded)
        {
            if (_catalogSavedAt is { } at)
                CatalogNotice = string.Format(L("lblCatalogNotReachedSaved"),
                    at.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture));
            else
                CatalogNotice = nothingLoaded ? L("lblCatalogNotReachedNone") : string.Empty;
        }

        // Apps the official catalog stopped distributing (#1033): never listed, only named under a
        // search for them (S2) and flagged on the TV's installed apps.
        private List<CommunityCatalogRemoved> _removedApps = new();

        /// <summary>One line per removed app the search names: its name and why it is gone (#1033).</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasRemovedSearchLines))]
        private IReadOnlyList<string> removedSearchLines = Array.Empty<string>();

        public bool HasRemovedSearchLines => RemovedSearchLines.Count > 0;
        public string LblRemovedSearchFooter => L(RemovedApps.SearchFooterKey);
        public string CustomFileSubline => string.IsNullOrEmpty(CustomWgtPath)
            ? L("lblInstallOwnFile")
            : string.Join(", ", CustomWgtPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Path.GetFileName));
        public string LblYourOwnPackage => L("lblYourOwnPackage");
        public string LblSearchApps => IsCategoryOpen
            ? string.Format(L("lblSearchInCategory"), OpenCategoryTitle)
            : L("lblSearchApps");
        public string LblNoAppMatches => L("lblNoAppMatches");

        // The catalog is rebuilt once typing pauses: a rebuild lays out every matching row, and one
        // letter matches most of the catalog, so rebuilding per keystroke froze the field while typing.
        private CancellationTokenSource? _searchPause;
        private static readonly TimeSpan SearchPause = TimeSpan.FromMilliseconds(250);

        partial void OnSearchTextChanged(string value)
        {
            if (!_skipSearchRebuild)
                _ = SearchAfterPauseAsync(value);
        }

        private async Task SearchAfterPauseAsync(string value)
        {
            _searchPause?.Cancel();
            var pause = _searchPause = new CancellationTokenSource();
            // Clearing the field shows the groups again at once.
            if (!string.IsNullOrWhiteSpace(value))
            {
                try { await Task.Delay(SearchPause, pause.Token); }
                catch (TaskCanceledException) { return; }
            }
            if (pause.IsCancellationRequested)
                return;
            OnPropertyChanged(nameof(CatalogColumns));
            OnPropertyChanged(nameof(CatalogRowColumns));
            RebuildCatalogRows(fromSearch: true);
        }

        /// <summary>The groups sit two across, one on a narrow window and three on a wide one (#1125);
        /// a search is one flat list, so it gets the full width, and so does an open category.</summary>
        public int CatalogColumns => IsCategoryOpen || !string.IsNullOrWhiteSpace(SearchText) ? 1 : ColumnsForWidth;

        /// <summary>The apps inside a group: one under the other, except on a category's page, where
        /// they fill the width the groups would have taken.</summary>
        public int CatalogRowColumns => IsCategoryOpen ? ColumnsForWidth : 1;

        private int ColumnsForWidth => WindowWidth < CatalogOneColumnBelow ? 1
            : WindowWidth >= CatalogThreeColumnsFrom ? 3 : 2;

        /// <summary>Below this window width two groups side by side cut most app names.</summary>
        private const double CatalogOneColumnBelow = 860;
        /// <summary>From this window width a third group fits beside the other two.</summary>
        private const double CatalogThreeColumnsFrom = 1500;

        private double _windowWidth = CatalogOneColumnBelow;
        /// <summary>The main window's width, kept up to date by the window itself.</summary>
        public double WindowWidth
        {
            get => _windowWidth;
            set
            {
                if (Math.Abs(_windowWidth - value) < 0.5)
                    return;
                var before = ColumnsForWidth;
                _windowWidth = value;
                if (ColumnsForWidth != before)
                {
                    OnPropertyChanged(nameof(CatalogColumns));
                    OnPropertyChanged(nameof(CatalogRowColumns));
                }
            }
        }

        /// <summary>A catalog group as the list shows it: title, count, its rows and the
        /// "Show all" action. On a category's page the page header says the title instead.</summary>
        public sealed record CatalogGroupView(CatalogGroup Group, IReadOnlyList<CatalogRow> Rows, string ToggleText, bool HasHeader = true)
        {
            public string Title => Group.Title;
            public string Count => Group.Count.ToString();
            public bool CanToggle => Group.CanToggle;
            public bool IsEmpty => Rows.Count == 0;
        }

        /// <summary>A list row: the release, its letter tile (or the app's icon once it is loaded, #1000) and the one-line subline.</summary>
        /// <param name="NeedsTizen">"Needs Tizen X" when the selected TV runs none of the app's builds (TV-Store#47); null otherwise.</param>
        /// <param name="Source">Where the app comes from (#1018): no line for the official catalog.</param>
        public sealed record CatalogRow(GitHubRelease Release, string Letter, IBrush TileBrush, string Subline, string? NeedsTizen = null,
            Apps2Samsung.Catalog.SourceLine? Source = null)
            : System.ComponentModel.INotifyPropertyChanged
        {
            /// <summary>The tags at the start of the grey line (#1041 follow-up, Core <c>CatalogTags</c>).</summary>
            public IReadOnlyList<Apps2Samsung.Design.CatalogTag> Tags { get; init; } = Array.Empty<Apps2Samsung.Design.CatalogTag>();
            /// <summary>Added by a catalog that arrived while the app was open (#1157).</summary>
            public bool IsNew { get; init; }
            public bool HasSourceLine => Source?.IsVisible == true;
            public bool IsRepositoryLine => Source?.Kind == Apps2Samsung.Catalog.SourceLineKind.Repository;
            public bool IsUnverifiedLine => Source?.Kind == Apps2Samsung.Catalog.SourceLineKind.Unverified;
            public bool IsBlockedLine => Source?.Kind == Apps2Samsung.Catalog.SourceLineKind.Blocked;
            /// <summary>A repository that could not be checked: listed dimmed, not installable.</summary>
            public double RowOpacity => IsBlockedLine ? 0.6 : 1.0;
            private Bitmap? _icon;

            public string Name => Release.Name;
            /// <summary>The 18+ badge next to the name (#850); only ever true with the setting on.</summary>
            public bool IsAdult => Release.IsAdult;
            public bool IsRoot => Release.IsRoot;
            /// <summary>The neutral "closed source" and the "self-updating" badges next to the name (#1016).</summary>
            public bool IsClosedSource => Release.IsClosedSource;
            public bool IsSelfUpdating => Release.IsSelfUpdating;
            /// <summary>The "own source" badge: the entry comes from a source the user added (UserSources).</summary>
            public bool IsUserSource => Release.IsUserSource;
            public bool HasNeedsTizen => NeedsTizen is not null;

            /// <summary>The app's icon from the catalog, set once it is on disk; the letter tile shows until then and when there is none.</summary>
            public Bitmap? Icon
            {
                get => _icon;
                set
                {
                    if (ReferenceEquals(_icon, value))
                        return;
                    _icon = value;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Icon)));
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasIcon)));
                }
            }
            public bool HasIcon => _icon is not null;

            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        }

        /// <summary>"Show all" on a group: the category opens as a page of its own.</summary>
        [RelayCommand]
        private void ToggleGroup(CatalogGroupView? group)
        {
            if (group is not null)
                ShowCategory(group.Group.CategoryId);
        }

        private CatalogRow RowFor(GitHubRelease release)
        {
            var category = AppCategories.DisplayName(release.Category, L);
            var subline = release.HasVariants
                ? $"{category} · {string.Format(L("lblVariantsCount"), release.Assets.Count)}"
                : category;
            if (release.Downloads > 0)
                subline += $" · {string.Format(L("lblDownloadsCount"), DownloadStatsService.Compact(release.Downloads))}";
            // The selected TV runs none of the app's builds (TV-Store#47): badge it like TV-Store does.
            var needsTizen = TizenRequirement.NoneFits(release, SelectedTvVersion)
                ? string.Format(L("lblNeedsTizenBadge"), TizenRequirement.Lowest(release.Assets))
                : null;
            var row = new CatalogRow(release, AppTiles.Letter(release.Name),
                DesignTheme.TileBrush(release.Category, release.Name), subline, needsTizen,
                Apps2Samsung.Catalog.CatalogSourceLabels.Line(release.Source, L))
            {
                Tags = Apps2Samsung.Design.CatalogTags.For(release, SelectedTvVersion, L, AppSettings.Default.ShowBetaVersions),
                // New: brought by a catalog while the app was open (#1157), or added in the last 14 days (#1226).
                IsNew = _catalogNews.IsNew(release) || CatalogAdded.IsRecent(release, CatalogAdded.Today),
            };
            // The icon arrives when it is on disk (a cached one at once); the letter tile holds the place.
            _ = LoadRowIconAsync(row);
            return row;
        }

        private async Task LoadRowIconAsync(CatalogRow row)
        {
            var asset = CatalogIcons.IconAssetOf(row.Release);
            if (asset is null)
                return;
            var path = await _catalogIcons.PathForAsync(asset);
            var bitmap = CatalogIconBitmaps.For(path);
            if (bitmap is not null)
                await Dispatcher.UIThread.InvokeAsync(() => row.Icon = bitmap);
        }

        // The catalog as short groups per category (Core's CatalogGroups), or one flat result
        // group while searching.
        // The rows of the last rebuild by release, reused while only the search changes: a new row
        // starts its own icon load and the list builds new controls for it.
        private readonly Dictionary<GitHubRelease, CatalogRow> _rowCache = new(ReferenceEqualityComparer.Instance);

        private CatalogRow CachedRowFor(GitHubRelease release)
        {
            if (!_rowCache.TryGetValue(release, out var row))
                _rowCache[release] = row = RowFor(release);
            return row;
        }

        private void RebuildCatalogRows(bool fromSearch = false)
        {
            // Anything but the search (a new catalog, another TV, a setting) may change a row.
            if (!fromSearch)
                _rowCache.Clear();
            CatalogGroupsView.Clear();
            var all = VisibleReleases.Where(r => r != CustomEntry).ToList();
            var category = _openCategoryId is { } openId
                ? CatalogGroups.Category(all, openId, SearchText, _categorySort, L)
                : null;
            // The open category left the catalog (a refresh, a setting): back to the groups.
            if (category is null && _openCategoryId is not null)
            {
                _openCategoryId = null;
                OnCategoryChanged();
            }
            // A plugin's apps stand behind its card, not among the groups; a search finds them all.
            var spaces = Apps2Samsung.Plugins.StorePlugins.Spaces(Plugins.Entries);
            var behind = spaces.Select(s => s.Plugin!.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var searching = !string.IsNullOrWhiteSpace(SearchText);
            var grouped = searching || behind.Count == 0 ? all : all.Where(r => !behind.Contains(AppCategories.Clean(r.Category))).ToList();
            var groups = category is not null
                ? new[] { category }
                : CatalogGroups.Build(grouped, SearchText, NoExpandedCategories, L, _favorites);
            PluginCards.Clear();
            PluginCard? space = null;
            foreach (var entry in spaces)
            {
                var apps = all.Count(r => string.Equals(AppCategories.Clean(r.Category), entry.Plugin!.Category, StringComparison.OrdinalIgnoreCase));
                if (apps == 0)
                    continue;
                var card = CardFor(entry.Plugin!, apps);
                if (category is null && !searching)
                    PluginCards.Add(card);
                else if (category is not null && string.Equals(_openCategoryId, entry.Plugin!.Category, StringComparison.OrdinalIgnoreCase))
                    space = card;
            }
            OnPropertyChanged(nameof(HasPluginCards));
            OpenSpace = space;
            var any = PluginCards.Count > 0;
            foreach (var group in groups)
            {
                var rows = group.Rows.Select(CachedRowFor).ToList();
                any |= rows.Count > 0;
                CatalogGroupsView.Add(new CatalogGroupView(group, rows, L("lblShowAll"), HasHeader: category is null));
            }
            if (category is not null)
            {
                OpenCategoryTitle = space is null ? category.Title : space.Plugin.Heading.Length > 0 ? space.Plugin.Heading : space.Name;
                OpenCategoryCount = category.Count.ToString();
                OnPropertyChanged(nameof(LblSearchApps));
            }
            IsCatalogEmpty = !any && !IsLoading;
            CatalogFoot = string.Format(L("lblCatalogFoot"), all.Count);
            // A catalog in a newer format than this build knows: said under the list.
            if (CatalogSchema.Notice(L) is { } newer)
                CatalogFoot += " " + newer;
            RemovedSearchLines = RemovedApps.Search(SearchText, _removedApps).Select(r => RemovedApps.SearchLine(r, L)).ToList();
        }

        /// <summary>More than one TV found: the sidebar's TV gets its ▾ and switches between them.</summary>
        public bool CanSwitchTv =>
            AvailableDevices.Count(d => !string.IsNullOrWhiteSpace(d.IpAddress) && d.IpAddress != L("lblOther")) > 1;

        /// <summary>The ⋯ menu's Add TV by IP: a TV the scan didn't find.</summary>
        [RelayCommand]
        private Task AddTvByIpAsync() => PromptForManualIpAsync();

        /// <summary>The TV picker from the sidebar's TV (only with more than one TV): pick a found TV, enter an IP, or rescan.</summary>
        [RelayCommand]
        private async Task ChangeTvAsync()
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return;
            var found = AvailableDevices.Where(d => !string.IsNullOrWhiteSpace(d.IpAddress) && d.IpAddress != L("lblOther")).ToList();
            var result = await new Views.TvPickerWindow(found, SelectedDevice, L, _localIps, d => _packageHelper.PreferredLocalIp(d.IpAddress)).ShowDialog<Views.TvPickerResult?>(desktop.MainWindow);
            if (result is null)
                return;
            if (result.Rescan)
                await LoadDevicesAsync();
            else if (result.Manual)
                await PromptForManualIpAsync();
            else if (result.Device is not null)
                SelectedDevice = result.Device;
        }

        /// <summary>Opens the app sheet (description, category line, versions); installs the asset it hands back.</summary>
        [RelayCommand]
        private Task OpenAppAsync(CatalogRow? row) => OpenAppCoreAsync(row, linkFile: null, fromLink: false);

        /// <param name="linkFile">The file an install link names (#1066), selected in the sheet.</param>
        /// <param name="fromLink">The sheet says it was opened by a link.</param>
        private async Task OpenAppCoreAsync(CatalogRow? row, string? linkFile, bool fromLink)
        {
            if (row is null || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return;
            var device = SelectedDevice;
            var hasTv = device is not null && !string.IsNullOrWhiteSpace(device.IpAddress) && device.IpAddress != L("lblOther");
            var tvName = !hasTv ? null : string.IsNullOrWhiteSpace(device!.DeviceName) ? device.IpAddress : device.DeviceName;
            var starred = row.Release;
            var sheet = new AppDetailViewModel(
                row.Release,
                asset => CatalogPreviews.For(_manifest, row.Release, asset),
                row.Subline,
                tvName,
                IsSelectedDeviceReady,
                _httpClient,
                L,
                CatalogFavorites.IsFavorite(_favorites, starred, _allReleases),
                (_, on) => SetFavorite(starred, on),
                _multiVersionApps.Contains(row.Release.Name),
                SelectedTvVersion,
                row.TileBrush,
                _catalogIcons,
                OtherSourcesOf(row.Release),
                linkFile,
                fromLink);
            var showAllBefore = AppSettings.Default.ShowAllJellyfinVersions;
            var asset = await new Views.AppDetailWindow(sheet).ShowDialog<Asset?>(desktop.MainWindow);
            if (asset is not null)
            {
                CustomWgtPath = string.Empty;
                SelectedRelease = row.Release;
                SelectedAsset = asset;
                // The sheet's "Install under a new package id" and "Back to its own package id" (#839)
                // hold for this install only; a rename made earlier for this TV applies by itself.
                AppSettings.Default.InstallUnderNewPackageId = sheet.NewPackageId;
                AppSettings.Default.InstallUnderOwnPackageId = sheet.OwnPackageId;
                try
                {
                    if (DownloadAndInstallCommand.CanExecute(null))
                        await DownloadAndInstallAsync();
                }
                finally
                {
                    AppSettings.Default.InstallUnderNewPackageId = false;
                    AppSettings.Default.InstallUnderOwnPackageId = false;
                }
            }
            // "Show all versions" changed in the sheet: the catalog follows once it is closed.
            if (AppSettings.Default.ShowAllJellyfinVersions != showAllBefore)
                await LoadReleasesAsync();
            // The developer's name clicked: the search box takes it, the list shows their apps (#888).
            if (sheet.SearchAuthorRequested && !string.IsNullOrEmpty(sheet.Author))
                SearchText = sheet.Author;
            // Another source of the same app picked in the sheet (#1018): its own sheet.
            if (sheet.SwitchTo is { } other)
                await OpenAppAsync(RowFor(other));
        }

        /// <summary>The newest entry of each other source listing an app of this name (#1018); never merged by name.</summary>
        private List<GitHubRelease> OtherSourcesOf(GitHubRelease release) =>
            VisibleReleases
                .Where(r => string.Equals(r.Name, release.Name, StringComparison.OrdinalIgnoreCase) && r.Source.Key != release.Source.Key)
                .GroupBy(r => r.Source.Key)
                .Select(g => g.First())
                .ToList();

        /// <summary>The "Your own package" row: pick a .wgt / .tpk, then install it on the selected TV.</summary>
        [RelayCommand]
        private async Task InstallOwnFileAsync()
        {
            await BrowseWgtAsync();
            if (string.IsNullOrEmpty(CustomWgtPath))
                return;
            SelectedRelease = CustomEntry;
            if (DownloadAndInstallCommand.CanExecute(null))
                await DownloadAndInstallAsync();
            else
                SetStatus(IsSelectedDeviceReady ? "Ready" : "NoDevicesFound");
        }

        // The row under the TV card on 13 May: how old the app is today, until its cross is clicked.
        public bool HasBirthday => Birthday.AgeToday() is not null
            && AppSettings.Default.BirthdayDismissedYear != DateTime.Now.Year;
        public string BirthdayTitle => string.Format(L("lblBirthdayTitle"), Birthday.AgeToday() ?? 0);

        [RelayCommand]
        private void DismissBirthday()
        {
            AppSettings.Default.BirthdayDismissedYear = DateTime.Now.Year;
            AppSettings.Default.Save();
            OnPropertyChanged(nameof(HasBirthday));
        }

        public bool HasVpnWarning => !string.IsNullOrEmpty(VpnWarning);

        partial void OnVpnWarningChanged(string value) => OnPropertyChanged(nameof(HasVpnWarning));

        private void RefreshVpnWarning()
        {
            var adapter = _networkService.GetActiveVpnAdapterName();
            VpnWarning = string.IsNullOrEmpty(adapter)
                ? string.Empty
                : string.Format(L("vpnDetectedWarning"), adapter);
        }

        private string _currentStatusKey = string.Empty;

        // A newer catalog while the app is open (#1157): the watcher says when the server has one,
        // the news is what it brought (the "New" labels stay for the session), and pending means
        // one arrived while the user was in the middle of something.
        private readonly CatalogWatcher _catalogWatcher;
        private CatalogChanges _catalogNews = CatalogChanges.None;
        private CatalogChanges _lastCatalogChanges = CatalogChanges.None;
        private bool _catalogRefreshPending;
        // Set while the list on screen is the copy saved on disk (SavedCatalogCopy): when it was saved.
        private DateTimeOffset? _catalogSavedAt;
        private bool _quietLoading;

        /// <summary>
        /// Install percentage sink for a run: shows the bar and puts the number in the status line.
        /// Synchronous on purpose (see <see cref="SyncProgress{T}"/>) so values arrive in the TV's order;
        /// the dispatcher post keeps that order on the UI thread.
        /// </summary>
        private IProgress<int> InstallProgressSink => new SyncProgress<int>(percent => Dispatcher.UIThread.Post(() =>
        {
            InstallProgress = percent;
            IsInstallProgressVisible = true;
            StatusBar = string.Format(L("InstallingPackageProgress"), percent);
        }));

        private void ResetInstallProgress()
        {
            IsInstallProgressVisible = false;
            InstallProgress = 0;
        }

        private string? _downloadedPackagePath;
        private string L(string key) => _localizationService.GetString(key);

        public bool EnableDevicesInput => !IsLoadingDevices;
        public string LblRelease => _localizationService.GetString("lblApp");
        public string LblCategory => _localizationService.GetString("lblCategory");
        // A folded community app offers variants (forks, per-Tizen builds), everything else versions.
        public string LblVersion => _localizationService.GetString(SelectedRelease?.HasVariants == true ? "lblVariant" : "lblVersion");
        public string LblSelectTv => _localizationService.GetString("lblSelectTv");
        public string DownloadAndInstall => _localizationService.GetString("DownloadAndInstall");
        public string lblCustomWgt => _localizationService.GetString("lblCustomWgt");
        public string SelectWGT => _localizationService.GetString("SelectWGT");
        public static string FooterText =>
            $"{Apps2Samsung.Diagnostics.BuildInfo.WithMarker(AppSettings.Default.AppVersion)} " +
            $"- Copyright (c) {DateTime.Now.Year} - GPL-3.0 License - Patrick Stel";
        // The sidebar footer: the version, and the licence line (LicenseFooter) under it.
        public static string VersionText => $"Apps2Samsung {AppSettings.Default.AppVersion}";
        // A beta's commit and date (#1295) on a line of its own: the sidebar is too narrow for both.
        public static string BuildText => Apps2Samsung.Diagnostics.BuildInfo.Marker;
        public static bool HasBuildText => BuildText.Length > 0;

        private readonly Apps2Samsung.Catalog.Repositories.SignedRepositories _repositories;

        public MainWindowViewModel(
            ITizenInstallerService tizenInstaller,
            ISdbEngine sdbEngine,
            IDialogService dialogService,
            INetworkService networkService,
            ILocalizationService localizationService,
            IThemeService themeService,
            IUpdaterService updaterService,
            IUpdateDialogService updateDialogService,
            HttpClient httpClient,
            PackageHelper packageHelper,
            FileHelper fileHelper,
            SettingsViewModel settingsViewModel,
            ResolvedCatalogService resolvedCatalog,
            DownloadStatsService downloadStats,
            Apps2Samsung.Catalog.Repositories.SignedRepositories repositories
        )
        {
            _repositories = repositories;
            _tizenInstaller = tizenInstaller;
            _sdbEngine = sdbEngine;
            AvailableDevices.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanSwitchTv));
            _dialogService = dialogService;
            _networkService = networkService;
            _packageHelper = packageHelper;
            // A failed install turns the card amber (TvCardStates): re-rendered when the helper records or clears one.
            _packageHelper.InstallFailureChanged += () => Dispatcher.UIThread.Post(UpdateTvCard);
            _localizationService = localizationService;
            _themeService = themeService;
            _updaterService = updaterService;
            _updateDialogService = updateDialogService;
            _fileHelper = fileHelper;
            _settingsViewModel = settingsViewModel;
            // A plugin switched, added or removed in Settings: the catalog draws itself again.
            _settingsViewModel.Plugins.Changed += () => Dispatcher.UIThread.Post(ApplyCategoryFilter);
            _settingsViewModel.Application.NetworkCardChoiceChanged += () =>
            {
                RefreshPreferredLocalIp();
                UpdateTvCard();
            };
            SubscribeToNetworkChanges();
            // Settings > Check: the same check as at startup, but it always speaks.
            _settingsViewModel.CheckForUpdatesHandler = () => CheckForUpdatesAsync(manual: true);
            // Settings > Installing > Prepare the certificate now: for the selected TV.
            _settingsViewModel.PrepareCertificateHandler = PrepareCertificateAsync;
            _settingsViewModel.Application.InstallFromPullRequestHandler = InstallFromPullRequestAsync;
            // Settings > Backup > Saved TVs > Restore (#1069): the sheet opens in On the TV, against the selected TV.
            _settingsViewModel.Application.RestoreProfile = async profile =>
            {
                if (!HasSelectedTv)
                {
                    await _dialogService.ShowErrorAsync(L("statusSavedTvNoTv"));
                    return;
                }
                await ShowInstalledAppsAsync();
                if (InstalledAppsVm is { } onTv)
                    await onTv.RestoreProfileWhenLoadedAsync(profile);
            };
            // The catalog ⋯ > Show adult (18+) apps (#850): the list follows at once.
            _settingsViewModel.Application.ShowAdultAppsChanged += () =>
            {
                RebuildCategories();
                ApplyCategoryFilter();
            };
            // The catalog ⋯ > Show root apps: the same.
            _settingsViewModel.Application.ShowRootAppsChanged += () =>
            {
                RebuildCategories();
                ApplyCategoryFilter();
            };
            // The catalog ⋯ > Show beta versions (#1191): the rows gain or lose their Beta tag.
            _settingsViewModel.Application.ShowBetaVersionsChanged += () =>
            {
                RebuildCategories();
                ApplyCategoryFilter();
            };
            // Settings > Advanced > Skip Developer Mode checks (#1026): Install and the card follow it.
            _settingsViewModel.Application.SkipDevModeChecksChanged += () =>
            {
                RefreshCanExecuteChanged();
                UpdateTvCard();
            };
            // The catalog ⋯ > Show closed-source apps (#1016): the same.
            _settingsViewModel.Application.ShowClosedSourceAppsChanged += () =>
            {
                RebuildCategories();
                ApplyCategoryFilter();
            };
            // A source of the user's own added or removed: the catalog is read again with it (after
            // the load in progress, when there is one).
            _settingsViewModel.Application.UserSourcesChanged += () =>
            {
                if (IsLoading)
                    _reloadReleasesWhenDone = true;
                else
                    _ = LoadReleasesAsync();
            };
            // Install links (#1066) from a browser or another tool, this start's own included.
            Apps2Samsung.Services.InstallLinkRelay.Subscribe(link => Dispatcher.UIThread.Post(() => _ = OpenInstallLinkAsync(link)));
            _httpClient = httpClient;
            _catalogIcons = new CatalogIcons(httpClient, Path.Combine(ProviderManifestService.CacheDirectory, "catalog-icons"));

            // Snapshot-first: the pre-resolved catalog serves the manifest's providers; the GitHub
            // API is only asked for what it lacks.
            _addLatestRelease = new AddLatestRelease(httpClient, snapshot: resolvedCatalog);
            _catalogWatcher = new CatalogWatcher(resolvedCatalog);
            _downloadStats = downloadStats;
            _providerManifestService = new ProviderManifestService(httpClient);

            // A server certificate that failed validation (#656): tell the user, once per host, the
            // way the other warnings are shown. Fired from the HTTP stack, so hop to the UI thread;
            // and the dialog needs the main window, so anything raised before it opened waits in
            // _pendingSslWarnings until InitializeAsync (which the window's Opened event calls).
            GitHubAuthHandler.CertificateValidationIssue += (host, errors) =>
                Dispatcher.UIThread.Post(() =>
                {
                    var message = string.Format("statusSslWarning".Localized(), host, errors);
                    if (_windowOpened)
                        _ = _dialogService.ShowMessageAsync(L("lblSslWarningTitle"), message);
                    else
                        _pendingSslWarnings.Add(message);
                });

            _localizationService.LanguageChanged += OnLanguageChanged;
            _themeService.ThemeChanged += OnThemeChanged;

            // Initialize dark mode state from settings
            DarkMode = AppSettings.Default.DarkMode;
        }


        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            RefreshLocalizedProperties();
            RefreshVpnWarning();

            if (!string.IsNullOrEmpty(_currentStatusKey))
                StatusBar = L(_currentStatusKey);
        }

        private void OnThemeChanged(object? sender, bool isDarkMode)
        {
            DarkMode = isDarkMode;
        }

        partial void OnDarkModeChanged(bool value)
        {
            _themeService.SetTheme(value);
        }
        private void SetStatus(string key)
        {
            _currentStatusKey = key;
            StatusBar = L(key);
        }

        private void RefreshLocalizedProperties()
        {
            OnPropertyChanged(nameof(BirthdayTitle));
            UpdateTvCard();
            OnPropertyChanged(nameof(LblInstall));
            OnPropertyChanged(nameof(LblOnTheTv));
            OnPropertyChanged(nameof(LblTvStoreTab));
            OnPropertyChanged(nameof(LblRemoteTab));
            OnPropertyChanged(nameof(LblSettingsTab));
            OnPropertyChanged(nameof(LblSelectTvFirst));
            OnPropertyChanged(nameof(CustomFileSubline));
            OnPropertyChanged(nameof(LblYourOwnPackage));
            OnPropertyChanged(nameof(LblSearchApps));
            OnPropertyChanged(nameof(LblNoAppMatches));
            RebuildCatalogRows();
            OnPropertyChanged(nameof(LblRelease));
            OnPropertyChanged(nameof(LblVersion));
            OnPropertyChanged(nameof(LblCategory));
            RebuildCategories();
            OnPropertyChanged(nameof(LblSelectTv));
            OnPropertyChanged(nameof(DownloadAndInstall));
            OnPropertyChanged(nameof(FooterText));
            OnPropertyChanged(nameof(StatusBar));
            OnPropertyChanged(nameof(lblCustomWgt));
            OnPropertyChanged(nameof(SelectWGT));
        }

        partial void OnSelectedCategoryChanged(CategoryOption? value) => ApplyCategoryFilter();

        partial void OnSelectedReleaseChanged(GitHubRelease? value)
        {
            OnPropertyChanged(nameof(LblVersion));
            AvailableAssets = value != null
                ? new ObservableCollection<Asset>(value.Assets)
                : new ObservableCollection<Asset>();

            SelectedAsset =
                AvailableAssets.FirstOrDefault(a => a.IsDefault)
                ?? AvailableAssets.FirstOrDefault();

            RefreshCanExecuteChanged();
        }

        partial void OnSelectedAssetChanged(Asset? value)
        {
            RefreshCanExecuteChanged();
        }

        partial void OnCustomWgtPathChanged(string value)
        {
            AppSettings.Default.CustomWgtPath = value;
            AppSettings.Default.Save();
            OnPropertyChanged(nameof(CustomFileSubline));

            DownloadAndInstallCommand?.NotifyCanExecuteChanged();
            DownloadCommand?.NotifyCanExecuteChanged();
        }

        /// <summary>The selected TV's Tizen version, once a capability report or a probe said it; null until then.</summary>
        private Version? SelectedTvVersion =>
            SelectedDevice is { } d && d.IpAddress != L("lblOther") ? TizenVersionCache.TryGet(d.IpAddress) : null;

        // One capability round-trip when a ready TV is selected (TV-Store#47): the catalog can then
        // say which apps this set is too old for. The rows are rebuilt when the answer comes in.
        private async Task ProbeTizenVersionAsync(string ip)
        {
            if (TizenVersionCache.TryGet(ip) is not null)
                return;
            await TizenVersionCache.ProbeAsync(_sdbEngine, ip);
            if (TizenVersionCache.TryGet(ip) is not null && SelectedDevice?.IpAddress == ip)
                await Dispatcher.UIThread.InvokeAsync(() => RebuildCatalogRows());
        }

        partial void OnSelectedDeviceChanged(NetworkDevice? value)
        {
            _packageHelper.ClearInstallFailure();
            // Read once per TV, not on every status line: the guide's Diagnose compares against them.
            // Before the status line below, which names this machine's address toward this TV.
            _localIps = _packageHelper.LocalIps();
            RefreshPreferredLocalIp();
            if (value?.IpAddress == L("lblOther"))
                _ = PromptForManualIpAsync();
            else if (value != null && !value.DebugPortOpen && !string.IsNullOrWhiteSpace(value.IpAddress))
                SetStatus(DeviceNotReadyStatusKey(value)); // detected TV, but not installable yet
            else if (value != null && !string.IsNullOrWhiteSpace(value.IpAddress))
                _ = ProbeTizenVersionAsync(value.IpAddress);
            RebuildCatalogRows();

            RefreshCanExecuteChanged();
            AppSettings.Default.TvIp = value?.IpAddress ?? string.Empty;
            AppSettings.Default.Save();
            UpdateTvCard();
            OnPropertyChanged(nameof(HasSelectedTv));
            DropTvSections();
            if (SelectedSection == Section.OnTheTv) _ = ShowInstalledAppsAsync();
            else if (SelectedSection == Section.TvStore) _ = ShowTvStoreAsync();
            else if (SelectedSection == Section.Remote) _ = ShowRemoteAsync();
        }

        partial void OnStatusBarChanged(string value) => UpdateTvCard();
        partial void OnInstallProgressChanged(int value) => UpdateTvCard();
        partial void OnIsInstallProgressVisibleChanged(bool value) => UpdateTvCard();
        /// <summary>
        /// The TV card (Core's <see cref="TvCardStates"/>) for the selected TV, with this head's
        /// state on top: the LED pulses while anything runs, the status line is the card's message,
        /// and the TV's install percentage is its bar.
        /// </summary>
        private void UpdateTvCard()
        {
            var localIp = _preferredLocalIp;
            var device = SelectedDevice;
            TvCardState state;
            if (IsLoadingDevices)
                state = TvCardStates.Scanning(L);
            else if (device is null || string.IsNullOrWhiteSpace(device.IpAddress) || device.IpAddress == L("lblOther"))
                state = TvCardStates.NoTv(L, localIp);
            else
                state = TvCardStates.WithDevModeChecksSkipped(
                    TvCardStates.ForDevice(device, _localIps, localIp, L), AppSettings.Default.SkipDevModeChecks, L);

            var busy = IsLoadingDevices || IsLoading || IsInstallProgressVisible || IsSamsungLoginActive;
            // The status bar is the card's line while something runs or just happened. At rest, a TV
            // the guide calls not ready keeps its own verdict: "Ready for use..." from the scan would
            // otherwise sit on an amber LED.
            var idle = _currentStatusKey is "Ready" || _currentStatusKey.StartsWith("DevNotReady", StringComparison.Ordinal);
            var message = string.IsNullOrWhiteSpace(StatusBar) || (!busy && idle && state.Led == TvLed.Warn)
                ? state.Message
                : StatusBar;
            // The last install on this TV failed (a refused connection, most often): amber, with the
            // failure as the line, until the TV or the list changes or the next install starts.
            var failed = !busy && _packageHelper.LastInstallFailure is not null && state.IsDevice;
            TvCard = state with
            {
                Led = busy ? TvLed.Busy : failed && state.Led == TvLed.Ok ? TvLed.Warn : state.Led,
                Message = message,
                Progress = IsInstallProgressVisible ? InstallProgress : null,
                Actions = busy ? Array.Empty<TvCardAction>() : state.Actions,
            };
            TvCardRouteText = TvCardStates.RouteText(TvCard, L);
            SyncTvCardActions(TvCard.Actions);
            OpenTvGuideCommand.NotifyCanExecuteChanged();
        }

        private string? _preferredLocalIp;

        private void RefreshPreferredLocalIp()
        {
            _preferredLocalIp = _packageHelper.PreferredLocalIp(SelectedDevice?.IpAddress);
            // What Core is given as this machine's address (the Jellyfin dev-logs shim): the same one.
            AppSettings.Default.LocalIp = _preferredLocalIp ?? string.Empty;
            RefreshLocalIpHint();
        }

        // Settings, Advanced: the line under the network card choice.
        private void RefreshLocalIpHint()
        {
            var settings = _settingsViewModel?.Application;
            if (settings is null)
                return;
            var device = SelectedDevice;
            var tvIp = device is null || device.IpAddress == L("lblOther") ? null : device.IpAddress;
            var picked = AppSettings.Default.LocalIpPicked == true;
            var pickedIp = AppSettings.Default.PickedLocalIp;
            var onPickedNetwork = string.IsNullOrEmpty(tvIp) || string.IsNullOrEmpty(pickedIp)
                || !_networkService.IsDifferentSubnet(pickedIp, tvIp);
            var (text, warn) = Apps2Samsung.Services.NetworkCardHint.Describe(new(
                picked, AppSettings.Default.SavedNetworkInterfaceName, pickedIp, tvIp, device?.DeviceName,
                _preferredLocalIp, settings.CardNameOf(_preferredLocalIp), onPickedNetwork), L);
            settings.LocalIpHint = text;
            settings.LocalIpHintWarn = warn;
        }

        /// <summary>The route pill on the card: "via TV-Store relay" / "relay off"; empty for a direct TV.</summary>
        [ObservableProperty]
        private string tvCardRouteText = string.Empty;

        /// <summary>One chip on the TV card's screen (<see cref="TvCardAction"/>, labelled through the catalog).</summary>
        public sealed record TvCardActionItem(TvCardAction Action, string Label);

        /// <summary>The chips under the card's status line while the TV isn't ready; empty when it is, or while something runs.</summary>
        public ObservableCollection<TvCardActionItem> TvCardActions { get; } = new();
        public bool HasTvCardActions => TvCardActions.Count > 0;

        // Rebuilt only when the set changes, so a status-line tick doesn't re-create the buttons.
        private void SyncTvCardActions(IReadOnlyList<TvCardAction> actions)
        {
            if (TvCardActions.Select(a => a.Action).SequenceEqual(actions)
                && TvCardActions.All(a => a.Label == L(TvCardStates.ActionLabelKey(a.Action))))
                return;
            TvCardActions.Clear();
            foreach (var action in actions)
                TvCardActions.Add(new TvCardActionItem(action, L(TvCardStates.ActionLabelKey(action))));
            OnPropertyChanged(nameof(HasTvCardActions));
        }

        /// <summary>
        /// A chip on the card: the guide for a Developer Mode problem or the relay, a re-read of the
        /// TV for "Check again" and "I restarted it" (the debug port is probed again only when the
        /// scan saw it closed, which is the restart case).
        /// </summary>
        [RelayCommand]
        private async Task RunTvCardActionAsync(TvCardActionItem? item)
        {
            if (item is null || SelectedDevice is not { } device)
                return;
            switch (item.Action)
            {
                case TvCardAction.FixDeveloperMode:
                case TvCardAction.TurnOnRelay:
                    if (OpenTvGuideCommand.CanExecute(null))
                        await OpenTvGuideAsync();
                    break;
                case TvCardAction.CheckAgain:
                case TvCardAction.Restarted:
                    _localIps = _packageHelper.LocalIps();
                    RefreshPreferredLocalIp();
                    await _packageHelper.RefreshDeviceAsync(device);
                    _packageHelper.ClearInstallFailure();
                    SetStatus(IsSelectedDeviceReady ? "Ready" : DeviceNotReadyStatusKey(device));
                    RefreshCanExecuteChanged();
                    UpdateTvCard();
                    break;
            }
        }

        private IReadOnlyCollection<string> _localIps = Array.Empty<string>();

        // ---- The local side of the readiness verdict (#922) ----
        // Everything "this machine" is compared against is re-read on every scan and when the OS
        // reports an address change (a Mac waking up tears the Wi-Fi interface down and brings it
        // back; the addresses read at startup then describe an interface that no longer exists, and
        // the TV stays "not ready" until a relaunch re-reads them).

        private CancellationTokenSource? _networkChangeDebounce;

        private void SubscribeToNetworkChanges()
        {
            try
            {
                NetworkChange.NetworkAddressChanged += OnNetworkChanged;
                NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
            }
            catch (Exception ex)
            {
                // Not every platform raises these; the per-scan refresh still covers it.
                Trace.WriteLine($"[Network] Address change notifications unavailable: {ex.Message}");
            }
        }

        // Interfaces flap several times while one re-associates; wait for them to settle, then
        // re-read the local side and re-probe the TVs we know about. Quiet: no "no TV found, retry?"
        // dialog from a rescan nobody asked for.
        private void OnNetworkChanged(object? sender, EventArgs e)
        {
            _networkChangeDebounce?.Cancel();
            var cts = new CancellationTokenSource();
            _networkChangeDebounce = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (!_windowOpened || IsLoadingDevices || IsLoading || IsInstallProgressVisible || IsSamsungLoginActive)
                        return;
                    Trace.WriteLine("[Network] Address change: re-reading the local side and rescanning.");
                    await LoadDevicesAsync(quiet: true);
                });
            });
        }

        // Re-read the configured local IP (Settings' network card list) and the interface addresses
        // before a scan, so the verdicts of this scan are computed against the machine as it is now.
        private async Task RefreshLocalSideAsync()
        {
            await _settingsViewModel.Application.RefreshNetworkInterfacesAsync();
            _localIps = _packageHelper.LocalIps();
            RefreshPreferredLocalIp();
            UpdateTvCard();
        }

        // The SDB engine reuses one connection per TV; after a sleep that connection follows a route
        // that is gone. Drop them so the next install connects fresh along the current route.
        private async Task ForgetSdbConnectionsAsync(IEnumerable<string> tvIps)
        {
            foreach (var ip in tvIps)
            {
                try { await _sdbEngine.DisconnectAsync(ip); }
                catch (Exception ex) { Trace.WriteLine($"[Network] Could not drop the SDB connection to {ip}: {ex.Message}"); }
            }
        }

        private void TraceScanDiagnostics()
        {
            try
            {
                Trace.WriteLine(ScanDiagnostics.Describe(
                    _preferredLocalIp,
                    _networkService.GetLocalIPAddress(),
                    _localIps,
                    AvailableDevices.Where(d => d.IpAddress != L("lblOther"))));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[Scan] diagnostics failed: {ex.Message}");
            }
        }

        /// <summary>The card is clickable while the TV isn't ready and nothing runs on it.</summary>
        private bool CanOpenTvGuide() =>
            HasSelectedTv &&
            !IsLoadingDevices && !IsInstallProgressVisible && !IsSamsungLoginActive &&
            DevModeGuide.Diagnose(SelectedDevice, _localIps) != DevModeProblem.None;

        /// <summary>
        /// Clicking the TV card (#755): the Developer Mode guide for a TV that isn't ready. The guide
        /// re-reads the TV while it is open, so the card and Install follow when it closes.
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanOpenTvGuide))]
        private async Task OpenTvGuideAsync()
        {
            if (SelectedDevice is not { } device)
                return;
            await _packageHelper.ShowDevModeGuideAsync(device, _localIps);
            SetStatus(IsSelectedDeviceReady ? "Ready" : DeviceNotReadyStatusKey(device));
            RefreshCanExecuteChanged();
            UpdateTvCard();
        }

        /// <summary>
        /// The values a community package asks for before it installs (#791): the form, prefilled
        /// with what was given last time, then stored for the patcher and for the next update.
        /// False when the user cancelled. A package whose catalog entry stopped asking forgets
        /// what was stored, so the patcher stays out of it.
        /// </summary>
        private async Task<bool> CollectUserSettingsAsync(GitHubRelease release, Asset? asset)
        {
            if (asset is null)
                return true;
            var settings = AppSettings.Default;
            if (asset.UserSettings is not { } spec)
            {
                var cleared = UserSettingsStore.Remove(settings.AppUserSettingsJson, asset.FileName);
                if (cleared != settings.AppUserSettingsJson)
                {
                    settings.AppUserSettingsJson = cleared;
                    settings.Save();
                }
                return true;
            }

            var current = UserSettingsStore.Get(settings.AppUserSettingsJson, asset.FileName)?.Values
                ?? new Dictionary<string, string>();
            var values = await _dialogService.ShowUserSettingsAsync(release.Name, spec, current);
            if (values is null)
            {
                SetStatus("statusInstallCancelled");
                return false;
            }
            settings.AppUserSettingsJson = UserSettingsStore.Set(settings.AppUserSettingsJson, asset.FileName, spec, values);
            settings.Save();
            return true;
        }

        /// <summary>
        /// Settings > Installing > Prepare the certificate now (#755): the install's certificate
        /// for the selected TV, made now so the first install doesn't stop for a Samsung sign-in.
        /// A TV that isn't ready can't be read: the guide opens instead.
        /// </summary>
        private async Task PrepareCertificateAsync()
        {
            if (!HasSelectedTv)
            {
                await _dialogService.ShowMessageAsync(L("lblStepCertificate"), L("statusSelectTvFirst"));
                return;
            }
            if (!IsSelectedDeviceReady)
            {
                if (OpenTvGuideCommand.CanExecute(null))
                    await OpenTvGuideAsync();
                if (!IsSelectedDeviceReady)
                    return;
            }

            var outcome = await _tizenInstaller.PrepareCertificateAsync(SelectedDevice!.IpAddress);
            if (outcome == CertificatePreparation.Failed)
                return;
            var key = outcome == CertificatePreparation.Created ? "statusCertificatePrepared" : "statusCertificateAlreadyReady";
            await _dialogService.ShowMessageAsync(L("lblStepCertificate"), string.Format(L(key), SelectedTvLabel));
        }

        partial void OnIsLoadingChanged(bool value)
        {
            RefreshCanExecuteChanged();
            UpdateTvCard();
            IsCatalogEmpty = !CatalogGroupsView.Any(g => !g.IsEmpty) && !value;
        }

        partial void OnIsLoadingDevicesChanged(bool value)
        {
            OnPropertyChanged(nameof(EnableDevicesInput));
            UpdateTvCard();
            RefreshCanExecuteChanged();
        }

        private void RefreshCanExecuteChanged()
        {
            RefreshCommand.NotifyCanExecuteChanged();
            RefreshDevicesCommand.NotifyCanExecuteChanged();
            DownloadCommand.NotifyCanExecuteChanged();
            InstallCommand.NotifyCanExecuteChanged();
            DownloadAndInstallCommand.NotifyCanExecuteChanged();
            CancelSamsungLoginCommand.NotifyCanExecuteChanged();
        }

        public async Task InitializeAsync()
        {
            _windowOpened = true;
            foreach (var message in _pendingSslWarnings)
                await _dialogService.ShowMessageAsync(L("lblSslWarningTitle"), message);
            _pendingSslWarnings.Clear();

            // Create a new CTS for initialization that can be cancelled when update dialog shows
            _initializationCts?.Cancel();
            _initializationCts?.Dispose();
            _initializationCts = new CancellationTokenSource();
            var token = _initializationCts.Token;

            try
            {
                // Check for updates first (non-blocking, runs in background)
                _ = CheckForUpdatesAsync();

                // Evaluate the VPN/tunnel warning up front, independent of the (slow) network
                // scan, so the banner appears immediately on startup.
                RefreshVpnWarning();

                // A leftover Tizen SDK "sdb" server can hold the TV's single debug connection, which
                // makes our own connect fail; clear those before scanning.
                ProcessHelper.KillSdbServers();

                // The catalog and the TV scan side by side (#1267): a catalog that cannot connect
                // took minutes to give up, and the scan waited behind it all that time.
                var catalog = LoadReleasesAsync(token);
                SetStatus("ScanningNetwork");
                await Task.WhenAll(catalog, LoadDevicesAsync(token));
                token.ThrowIfCancellationRequested();
                CustomWgtPath = AppSettings.Default.CustomWgtPath ?? "";
            }
            catch (OperationCanceledException)
            {
                // Initialization was cancelled (likely due to update dialog)
                Trace.WriteLine("Initialization cancelled");
            }
            catch (Exception ex)
            {
                SetStatus("InitializationFailed");
                await _dialogService.ShowErrorAsync($"{L("InitializationFailed")} {ex}");
            }
        }

        /// <summary>
        /// The update check. At startup (<paramref name="manual"/> false) it stays quiet unless there is
        /// a build the user hasn't skipped; from Settings it always runs, ignores a skipped version and
        /// returns what it found for the update card.
        /// </summary>
        private async Task<string> CheckForUpdatesAsync(bool manual = false)
        {
            // Skip if update check is disabled
            if (!manual && !AppSettings.Default.CheckForUpdatesOnStartup)
                return string.Empty;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Constants.Updater.UpdateCheckTimeoutSeconds));
                var updateResult = await _updaterService.CheckForUpdateAsync(cts.Token);

                if (!updateResult.IsSuccess)
                    return L("UpdateCheckFailed");
                if (!updateResult.IsUpdateAvailable)
                    return string.Format(L("UpdateUpToDate"), AppSettings.Default.AppVersion);

                // Skip if user previously skipped this version
                if (!manual && updateResult.LatestVersion == AppSettings.Default.SkippedUpdateVersion)
                    return string.Empty;

                // Cancel initialization tasks (network scan, release loading) before showing dialog
                // This prevents the UI from freezing while background tasks continue
                if (!manual)
                    _initializationCts?.Cancel();

                // Show update dialog on UI thread
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var choice = await _updateDialogService.ShowUpdateAvailableDialogAsync(updateResult);

                    switch (choice)
                    {
                        case UpdateDialogChoice.Manual:
                            _updaterService.OpenReleasesPage();
                            // Resume initialization after user sees the releases page
                            if (!manual) _ = ResumeInitializationAsync();
                            break;

                        case UpdateDialogChoice.Automatic:
                            await PerformAutomaticUpdateAsync(updateResult);
                            // No resume needed - app will restart
                            break;

                        case UpdateDialogChoice.Skip:
                            AppSettings.Default.SkippedUpdateVersion = updateResult.LatestVersion;
                            AppSettings.Default.Save();
                            // Resume initialization after user skips
                            if (!manual) _ = ResumeInitializationAsync();
                            break;

                        case UpdateDialogChoice.Cancel:
                        default:
                            // Resume initialization after user cancels
                            if (!manual) _ = ResumeInitializationAsync();
                            break;
                    }
                });

                // Update last check time
                AppSettings.Default.LastUpdateCheck = DateTime.UtcNow;
                AppSettings.Default.Save();
                return string.Format(L("UpdateSheetAvailable"), updateResult.LatestVersion);
            }
            catch (OperationCanceledException)
            {
                // Timeout - silently ignore
                Trace.WriteLine("Update check timed out");
                return L("UpdateCheckFailed");
            }
            catch (Exception ex)
            {
                // Don't show errors for update check failures - it's not critical
                Trace.WriteLine($"Update check failed: {ex}");
                return L("UpdateCheckFailed");
            }
        }

        private async Task PerformAutomaticUpdateAsync(Models.UpdateCheckResult updateResult)
        {
            // Installer/package-manager managed installs must update via their own channel.
            if (!updateResult.SupportsAutomaticUpdate || !_updaterService.IsAutomaticUpdateSupported())
            {
                _updaterService.OpenReleasesPage();
                return;
            }

            if (string.IsNullOrEmpty(updateResult.DownloadUrl))
            {
                await _updateDialogService.ShowUpdateErrorAsync(L("UpdateError"));
                return;
            }

            try
            {
                // Download update: the status line carries the bytes ("12.3 MB of 87.3 MB"), the
                // card's bar the percentage.
                IsInstallProgressVisible = true;
                var progress = new Progress<DownloadProgress>(p =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        InstallProgress = p.Percent;
                        StatusBar = $"{L("UpdateDownloading")} {p.Text}";
                    });
                });

                StatusBar = L("UpdateDownloading");
                var downloadedPath = await _updaterService.DownloadUpdateAsync(updateResult.DownloadUrl, progress);

                // Apply: no dialog to confirm in between, the status line says what happens.
                StatusBar = L("UpdateInstalling");
                InstallProgress = 100;
                var success = await _updaterService.ApplyUpdateAsync(downloadedPath);

                if (success)
                {
                    // The update script waits for this process to end before it swaps the files
                    // and restarts the app. Shutdown closes the windows; the hard exit after it
                    // makes sure a lingering background thread (the in-process sdb server, a
                    // socket) can't keep the process, and so the script, waiting forever.
                    if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        desktop.Shutdown();
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1500);
                        Environment.Exit(0);
                    });
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Automatic update failed: {ex}");
                ResetInstallProgress();
                await _updateDialogService.ShowUpdateErrorAsync(ex.Message);
            }
        }

        private async Task ResumeInitializationAsync()
        {
            // Create a new CTS for the resumed initialization
            _initializationCts?.Dispose();
            _initializationCts = new CancellationTokenSource();
            var token = _initializationCts.Token;

            try
            {
                // Only load releases and devices if they haven't been loaded yet.
                // Note: Releases always contains the "Custom WGT / TPK" entry, so we
                // check for *real* provider releases, not just any entry.
                // Side by side, as at startup (#1267).
                var catalog = HasRealReleases ? Task.CompletedTask : LoadReleasesAsync(token);
                var scan = Task.CompletedTask;
                if (!AvailableDevices.Any(d => d.IpAddress != L("lblOther")))
                {
                    SetStatus("ScanningNetwork");
                    scan = LoadDevicesAsync(token);
                }
                await Task.WhenAll(catalog, scan);
                token.ThrowIfCancellationRequested();

                CustomWgtPath = AppSettings.Default.CustomWgtPath ?? "";
            }
            catch (OperationCanceledException)
            {
                Trace.WriteLine("Resumed initialization cancelled");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Resumed initialization failed: {ex}");
            }
        }

        [RelayCommand(CanExecute = nameof(CanRefresh))]
        private async Task RefreshAsync()
        {
            await LoadReleasesAsync();
        }

        [RelayCommand(CanExecute = nameof(CanRefreshDevices))]
        private async Task RefreshDevicesAsync()
        {
            await LoadDevicesAsync();
        }

        [RelayCommand(CanExecute = nameof(CanDownload))]
        private async Task DownloadAsync()
        {
            if (SelectedRelease != null)
            {
                await _packageHelper.DownloadReleaseAsync(
                    SelectedRelease,
                    SelectedAsset);
            }
        }

        [RelayCommand(CanExecute = nameof(CanInstall))]
        private async Task InstallAsync()
        {
            _samsungLoginCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            if (SelectedDevice != null)
            {
                await _packageHelper.InstallPackageAsync(
                    _downloadedPackagePath,
                    SelectedDevice,
                    _samsungLoginCts.Token);
            }
        }

        [RelayCommand(CanExecute = nameof(CanDownload))]
        private async Task DownloadAndInstallAsync()
        {
            _samsungLoginCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            ResetInstallProgress();

            // Auto-request Partner signing when the selected package's manifest declares
            // cert_level: partner (silent bump; the global toggle still forces Partner too).
            AppSettings.Default.RequiresPartnerSigning = SelectedRelease?.RequiresPartner ?? false;

            if ((SelectedRelease != null && SelectedDevice != null) || (!string.IsNullOrEmpty(AppSettings.Default.CustomWgtPath)))
            {
                var customPaths = AppSettings.Default.CustomWgtPath?.Split(';', StringSplitOptions.RemoveEmptyEntries);

                if (customPaths?.Length > 0)
                {
                    try
                    {
                        await _packageHelper.InstallCustomPackagesAsync(
                            customPaths,
                            SelectedDevice,
                            _samsungLoginCts.Token,
                            progress => Dispatcher.UIThread.Post(() => StatusBar = progress),
                            onSamsungLoginStarted: OnSamsungLoginStarted,
                            installProgress: InstallProgressSink);
                    }
                    finally
                    {
                        ResetInstallProgress();
                        IsSamsungLoginActive = false;
                        _samsungLoginCts.Dispose();
                        _samsungLoginCts = null;
                    }

                    foreach (var customPath in customPaths)
                        if (!AppSettings.Default.KeepWGTFile)
                            _packageHelper.CleanupDownloadedPackage(customPath);

                    CustomWgtPath = string.Empty;
                }
                else
                {

                    if(SelectedRelease == null || SelectedDevice == null)
                        return;

                    // A package that gains root: what that means for this TV, before anything else.
                    if (SelectedRelease.IsRoot && !await _dialogService.ShowConfirmationAsync(
                            string.Format(L("lblRootConfirmTitle"), SelectedRelease.Name),
                            string.Format(L("lblRootConfirmBody"), SelectedRelease.Name),
                            L("lblRootConfirmYes"), L("lblCancel")))
                    {
                        SetStatus("statusInstallCancelled");
                        return;
                    }

                    // A community package that needs the user's own values (#791): the form first.
                    if (!await CollectUserSettingsAsync(SelectedRelease, SelectedAsset ?? SelectedRelease.Assets.FirstOrDefault()))
                        return;

                    var rootRelease = SelectedRelease.IsRoot ? SelectedRelease : null;

                    string? downloadPath = await _packageHelper.DownloadReleaseAsync(
                        SelectedRelease,
                        SelectedAsset,
                        message => Dispatcher.UIThread.Post(() => StatusBar = message));

                    if (!string.IsNullOrEmpty(downloadPath))
                    {
                        var installed = false;
                        try
                        {
                            installed = await _packageHelper.InstallPackageAsync(
                                downloadPath,
                                SelectedDevice,
                                _samsungLoginCts.Token,
                                message => Dispatcher.UIThread.Post(() => StatusBar = message),
                                onSamsungLoginStarted: OnSamsungLoginStarted,
                                installProgress: InstallProgressSink,
                                catalogKey: Apps2Samsung.Install.PackageIdCollisions.CatalogKey(
                                    SelectedRelease, SelectedAsset ?? SelectedRelease.Assets.FirstOrDefault()),
                                recordedInstallUtc: Apps2Samsung.Catalog.InstalledAppUpdates.RecordedInstallOf(
                                    SelectedRelease, SelectedAsset ?? SelectedRelease.Assets.FirstOrDefault(),
                                    AppSettings.Default.InstalledVariantsJson, SelectedDevice.IpAddress));
                        }
                        finally
                        {
                            ResetInstallProgress();
                            IsSamsungLoginActive = false;
                            _samsungLoginCts.Dispose();
                            _samsungLoginCts = null;
                        }

                        if (!AppSettings.Default.KeepWGTFile)
                            _packageHelper.CleanupDownloadedPackage(downloadPath);

                        // Which file this TV got (#975): On the TV compares with it, and its Update installs it again.
                        if (installed && SelectedAsset is not null)
                            RememberInstalledVariant(SelectedDevice.IpAddress, SelectedRelease, SelectedAsset);

                        // The step only the user can take, now that the package is on the TV.
                        if (installed && rootRelease is not null)
                            await _dialogService.ShowMessageAsync(
                                string.Format(L("lblRootAfterInstallTitle"), rootRelease.Name),
                                L("lblRootAfterInstallBody"));
                    }
                }
            }
        }

        [RelayCommand]
        private async Task ShowBuildInfoAsync()
        {
            try
            {
                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;

                var buildInfoWindow = new Views.BuildInfoWindow();

                // Show as modal dialog centered on MainWindow
                await buildInfoWindow.ShowDialog(desktop.MainWindow);
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("catalogTitle"), ex));
            }
        }

        [RelayCommand]
        private async Task ShowInstalledAppsAsync()
        {
            // The "On the TV" section. Its view model is built for the selected TV the first time
            // the section is shown and dropped when another TV is picked (OnSelectedDeviceChanged).
            SelectedSection = Section.OnTheTv;
            if (InstalledAppsVm is not null || !HasSelectedTv)
                return;
            try
            {
                var vm = new InstalledAppsViewModel(_tizenInstaller, _dialogService, SelectedDevice!.IpAddress, SelectedTvLabel,
                    // Every app the catalog shows, not the category in view: with "Tools" picked, an
                    // installed streaming app would have no catalog entry to be compared with.
                    catalog: () => VisibleReleases,
                    removed: () => _removedApps,
                    update: UpdateFromCatalogAsync,
                    refreshCatalog: () => LoadReleasesAsync(),
                    icons: _catalogIcons);
                vm.OnRequestClose += () => SelectedSection = Section.Install;
                vm.UseUpdateAll((items, onItem, stop) => UpdateAllFromCatalogAsync(items, onItem, stop));
                vm.UseMove(MoveToOwnIdAsync);
                // Restore a TV (#1069) is the same queue; an app that is not on the TV installs the way an update does.
                vm.UseRestore(UpdateAllFromCatalogAsync, (release, asset) => CollectUserSettingsAsync(release, asset));
                InstalledAppsVm = vm;
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("lblInstalledApps"), ex));
            }
        }
        /// <summary>
        /// Writes down which of an app's files a TV got (#975, Core <c>InstalledVariantStore</c>): an
        /// app with several variants ships them under one id and version, so the TV's own list cannot
        /// tell them apart. Keyed by the catalog's app id, the id the On the TV section matches on.
        /// </summary>
        private static void RememberInstalledVariant(string tvIp, GitHubRelease release, Asset asset)
        {
            if (string.IsNullOrWhiteSpace(asset.AppId))
                return;
            AppSettings.Default.InstalledVariantsJson = Apps2Samsung.Packaging.InstalledVariantStore.Set(
                AppSettings.Default.InstalledVariantsJson,
                new Apps2Samsung.Packaging.InstalledVariantRecord
                {
                    TvIp = tvIp,
                    AppId = asset.AppId,
                    CatalogApp = release.Name,
                    Variant = asset.Variant,
                    PackageFile = asset.FileName,
                    InstalledAtUtc = DateTimeOffset.UtcNow,
                    Source = release.Source.Key,
                    WebVersion = string.IsNullOrWhiteSpace(asset.WebVersion) ? null : asset.WebVersion,
                    // What JellyfinPackagePatcher goes by: a Jellyfin package and a server to put in it.
                    Configured = asset.FileName.Contains(Constants.AppIdentifiers.JellyfinAppName, StringComparison.OrdinalIgnoreCase) &&
                                 !string.IsNullOrEmpty(AppSettings.Default.JellyfinFullUrl),
                });
            AppSettings.Default.Save();
        }

        // "Update" on an installed app (#820): the catalog entry it came from, installed the same
        // way the app sheet does it. SelectedRelease first: changing it resets the asset.
        /// <summary>
        /// Update all (#1067): the apps one after the other, the way a single Update installs them
        /// (same certificate, same variant, the saved values for a package that asks for some), but
        /// with no Installation complete window and no error dialog in between: each failure is kept
        /// for the summary and the run goes on. Questions that need the user (Developer Mode, removing
        /// a copy, values not saved yet) still ask. A package that gains root is left for its own Update.
        /// </summary>
        private async Task<IReadOnlyList<UpdateAllOutcome>> UpdateAllFromCatalogAsync(
            IReadOnlyList<(GitHubRelease Release, Asset Asset)> items, Action<int, string> onItem, Func<bool> stopRequested,
            Action<int, UpdateAllOutcome>? onOutcome = null)
        {
            var results = new List<UpdateAllOutcome>();
            var device = SelectedDevice;
            if (device is null)
                return results;
            var outcomes = new OutcomeSink(results, onOutcome);

            for (var i = 0; i < items.Count; i++)
            {
                outcomes.Index = i;
                var (release, asset) = items[i];
                if (stopRequested())
                {
                    outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.NotStarted, null));
                    continue;
                }
                onItem(i, release.Name);

                if (release.IsRoot)
                {
                    outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Skipped, L("lblUpdateAllSkippedRoot")));
                    continue;
                }
                // Saved values that still pass are reused without the form; otherwise the form, as for a single Update.
                if (asset.UserSettings is { Fields.Count: > 0 } spec)
                {
                    var saved = UserSettingsStore.Get(AppSettings.Default.AppUserSettingsJson, asset.FileName)?.Values;
                    var complete = saved is not null && spec.Fields.All(f => UserSettingsStore.Validate(f, saved.TryGetValue(f.Key, out var v) ? v : null) is null);
                    if (!complete && !await CollectUserSettingsAsync(release, asset))
                    {
                        outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Skipped, L("statusInstallCancelled")));
                        continue;
                    }
                }

                string? failure = null;
                AppSettings.Default.RequiresPartnerSigning = release.RequiresPartner;
                var path = await _packageHelper.DownloadReleaseAsync(release, asset,
                    message => Dispatcher.UIThread.Post(() => StatusBar = message), reportFailure: m => failure = m);
                if (string.IsNullOrEmpty(path))
                {
                    outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Failed, failure ?? L("DownloadFailed")));
                    continue;
                }

                var installed = false;
                _samsungLoginCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                ResetInstallProgress();
                try
                {
                    installed = await _packageHelper.InstallPackageAsync(path, device, _samsungLoginCts.Token,
                        message => Dispatcher.UIThread.Post(() => StatusBar = message),
                        onSamsungLoginStarted: OnSamsungLoginStarted,
                        installProgress: InstallProgressSink,
                        catalogKey: Apps2Samsung.Install.PackageIdCollisions.CatalogKey(release, asset),
                        reportFailure: m => failure = m,
                        recordedInstallUtc: Apps2Samsung.Catalog.InstalledAppUpdates.RecordedInstallOf(
                            release, asset, AppSettings.Default.InstalledVariantsJson, device.IpAddress));
                }
                finally
                {
                    ResetInstallProgress();
                    IsSamsungLoginActive = false;
                    _samsungLoginCts.Dispose();
                    _samsungLoginCts = null;
                }
                if (!AppSettings.Default.KeepWGTFile)
                    _packageHelper.CleanupDownloadedPackage(path);

                if (installed)
                {
                    RememberInstalledVariant(device.IpAddress, release, asset);
                    outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Updated, asset.PackageVersion));
                }
                else
                {
                    outcomes.Add(new UpdateAllOutcome(release.Name, UpdateAllState.Failed, failure ?? L("statusInstallCancelled")));
                }
            }
            return results;
        }

        // Keeps each outcome and tells the caller as it lands (the restore marks its rows with it).
        private sealed class OutcomeSink(List<UpdateAllOutcome> results, Action<int, UpdateAllOutcome>? onOutcome)
        {
            public int Index { get; set; }
            public void Add(UpdateAllOutcome outcome)
            {
                results.Add(outcome);
                onOutcome?.Invoke(Index, outcome);
            }
        }

        private async Task UpdateFromCatalogAsync(GitHubRelease release, Asset asset)
        {
            SelectedSection = Section.Install;
            CustomWgtPath = string.Empty;
            SelectedRelease = release;
            SelectedAsset = asset;
            if (DownloadAndInstallCommand.CanExecute(null))
                await DownloadAndInstallAsync();
        }

        /// <summary>
        /// "Move to its own package id" from On the TV (#1276, Core <c>OwnIdMove</c>): the catalog file
        /// is installed under the id its package declares, and only once the TV lists it there is the
        /// old copy removed. A failed install leaves the TV and the remembered rename as they were.
        /// </summary>
        private async Task MoveToOwnIdAsync(Apps2Samsung.Install.OwnIdMove.Plan plan, string appName)
        {
            if (SelectedDevice is not { } device || string.IsNullOrWhiteSpace(device.IpAddress))
                return;

            var renamesBefore = AppSettings.Default.PackageIdRenamesJson;
            AppSettings.Default.InstallUnderOwnPackageId = true;
            try
            {
                await UpdateFromCatalogAsync(plan.Release, plan.Asset);
            }
            finally
            {
                AppSettings.Default.InstallUnderOwnPackageId = false;
            }

            IReadOnlyList<InstalledApp>? onTv = null;
            try
            {
                onTv = await _tizenInstaller.GetInstalledAppsAsync(device.IpAddress);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[OwnIdMove] The TV's list could not be read after the install: {ex.Message}");
            }

            if (!Apps2Samsung.Install.OwnIdMove.Landed(plan, onTv))
            {
                // Not there under its own id: the old copy stays, and so does what says which app it is.
                Trace.WriteLine($"[OwnIdMove] {plan.OwnAppId} is not on the TV after the install; {plan.OldAppId} is left where it is.");
                AppSettings.Default.PackageIdRenamesJson = renamesBefore;
                AppSettings.Default.Save();
                // A failed install has said why on this line; only the unread list is news.
                if (onTv is null)
                    StatusBar = string.Format(L("statusOwnIdMoveUnchecked"), appName);
                else
                    Trace.WriteLine("[OwnIdMove] " + string.Format(L("statusOwnIdMoveNotInstalled"), appName));
                return;
            }

            try
            {
                var verdict = await _tizenInstaller.UninstallAndCheckAsync(device.IpAddress, plan.OldAppId);
                Trace.WriteLine($"[OwnIdMove] {plan.OwnAppId} is on the TV; the old copy {plan.OldAppId}: {verdict.Outcome} {verdict.Reply}");
                StatusBar = verdict.Outcome == Apps2Samsung.Sdb.UninstallOutcome.Kept
                    ? string.Format(L("statusOwnIdMoveOldKept"), appName, plan.OldAppId)
                    : string.Format(L("statusOwnIdMoved"), appName);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[OwnIdMove] Removing the old copy {plan.OldAppId} failed: {ex.Message}");
                StatusBar = string.Format(L("statusOwnIdMoveOldKept"), appName, plan.OldAppId);
            }
        }

        [RelayCommand]
        private async Task ShowDeviceInfoAsync()
        {
            try
            {
                if (SelectedDevice is null ||
                    string.IsNullOrWhiteSpace(SelectedDevice.IpAddress) ||
                    SelectedDevice.IpAddress == L("lblOther"))
                {
                    await _dialogService.ShowMessageAsync(L("lblTvInformation"), L("lblSelectTvFirst"));
                    return;
                }

                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;

                var label = string.IsNullOrWhiteSpace(SelectedDevice.DisplayText)
                    ? SelectedDevice.IpAddress
                    : SelectedDevice.DisplayText;
                var localIp = _packageHelper.PreferredLocalIp(SelectedDevice.IpAddress);
                var vm = new DeviceInfoViewModel(_tizenInstaller, SelectedDevice.IpAddress, label, SelectedDevice.DebugPortOpen, localIp);
                var window = new Views.DeviceInfoWindow(vm);
                await window.ShowDialog(desktop.MainWindow);
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("lblTvInformation"), ex));
            }
        }

        /// <summary>
        /// Opens the remote for the selected TV. Unlike the installer views this needs no Developer
        /// Mode or debug port, only a TV on the network, so it is offered for any selected TV.
        /// </summary>
        [RelayCommand]
        private async Task ShowRemoteAsync()
        {
            // The "Remote" section; same lifetime as the installed-apps one. The remote needs only
            // a TV on the network, so a not-ready TV is fine here.
            SelectedSection = Section.Remote;
            if (RemoteVm is not null || !HasSelectedTv)
                return;
            try
            {
                // The scan knows the TV's MAC while it is awake; keep it so the remote can wake the
                // set later, when it answers nothing at all.
                if (!string.IsNullOrWhiteSpace(SelectedDevice!.MacAddress))
                    Helpers.Core.RemoteStore.SetMac(SelectedDevice.IpAddress, SelectedDevice.MacAddress!);
                var vm = new RemoteViewModel(SelectedDevice.IpAddress, SelectedTvLabel);
                vm.OnRequestClose += () => SelectedSection = Section.Install;
                RemoteVm = vm;
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("lblRemote"), ex));
            }
        }
        /// <summary>
        /// Opens the TV toolbox (#635): launching an app by id and sending a documented service-menu
        /// combination. Like the remote it rides the remote channel, so it needs no Developer Mode and
        /// is offered for any TV on the network, including one the installer itself couldn't use.
        /// </summary>
        [RelayCommand]
        private async Task ShowTvToolboxAsync()
        {
            try
            {
                if (SelectedDevice is null ||
                    string.IsNullOrWhiteSpace(SelectedDevice.IpAddress) ||
                    SelectedDevice.IpAddress == L("lblOther"))
                {
                    await _dialogService.ShowMessageAsync(L("lblToolbox"), L("lblRemoteSelectTvFirst"));
                    return;
                }

                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;

                var label = string.IsNullOrWhiteSpace(SelectedDevice.DisplayText)
                    ? SelectedDevice.IpAddress
                    : SelectedDevice.DisplayText;

                // The scan knows the TV's MAC while it is awake; keep it so a sleeping set can still
                // be woken later (same store the remote uses).
                if (!string.IsNullOrWhiteSpace(SelectedDevice.MacAddress))
                    Helpers.Core.RemoteStore.SetMac(SelectedDevice.IpAddress, SelectedDevice.MacAddress!);

                // The toolbox's debug agent is a .wgt like any other: the normal pipeline (certificate,
                // resign, push) puts it on the TV when the set doesn't have it yet (#34).
                var tvIp = SelectedDevice.IpAddress;
                Func<string, Action<string>, Task<bool>> installWgt = async (wgtPath, report) =>
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                    var result = await _tizenInstaller.InstallPackageAsync(wgtPath, tvIp, timeout.Token, message => report(message));
                    return result.Success;
                };

                var signingProfile = SigningProfileFor(tvIp);
                var packageHooks = PackageHooksFor(desktop);

                var vm = new TvToolboxViewModel(tvIp, label, _sdbEngine, installWgt, signingProfile, packageHooks);
                var window = new Views.TvToolboxWindow(vm);
                vm.Confirm = (title, question) => _dialogService.ShowConfirmationAsync(
                    title, question, "lblUninstall".Localized(), "lblCancel".Localized(), destructive: true, owner: window);
                // An app the TV's list left out, removed in the toolbox: offered again from the catalog,
                // because a fresh install is what puts it back in the TV's own list.
                Apps2Samsung.Catalog.CatalogMatch? reinstall = null;
                vm.OfferReinstall = async (app, removal) =>
                {
                    var match = Apps2Samsung.Agent.UnlistedApps.CatalogEntry(app, VisibleReleases, _removedApps,
                        AppSettings.Default.PackageIdRenamesJson, AppSettings.Default.InstalledVariantsJson, tvIp,
                        AppSettings.Default.ShowBetaVersions);
                    if (match is null)
                        return false;
                    var (title, body) = Apps2Samsung.Agent.UnlistedApps.ReinstallQuestionKeys(removal);
                    if (!await _dialogService.ShowConfirmationAsync(
                            string.Format(title.Localized(), app.DisplayName),
                            string.Format(body.Localized(), match.Release.Name),
                            "lblInstall".Localized(), "lblLater".Localized(), owner: window))
                        return false;
                    reinstall = match;
                    return true;
                };
                await window.ShowDialog(desktop.MainWindow);
                if (reinstall is { } again)
                    await UpdateFromCatalogAsync(again.Release, Apps2Samsung.Catalog.BetaVersions.UpdateAsset(again));
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("lblToolbox"), ex));
            }
        }

        // Arm TV-Store (#844) hands over the profile an install would sign with: made or
        // extended here first (the certificate sheet when a sign-in is needed), then read back
        // from the store for the TV's DUID.
        // Sign a package… (#979) asks the same, Partner when the package needs it, and falls
        // back to the first manual DUID from Settings when the TV cannot be read over SDB (a
        // Host PC IP that points elsewhere), as the CLI's --duids does.
        // Null comes with its reason reported: the DUID that could not be read, or no certificate.
        // The callers leave that message standing; they used to write "no certificate" over both.
        private Func<bool, Action<string>, Task<Apps2Samsung.Install.SigningProfile?>> SigningProfileFor(string tvIp) => async (requirePartner, report) =>
        {
            Apps2Samsung.Install.SigningProfile? NoCertificate()
            {
                report(L("lblToolboxTvStoreNoCertificate"));
                return null;
            }
            // A Tizen certificate (#988) names no TV: no DUID to read, the profile is the
            // one on disk (made now when missing). Unless its sheet switched to Samsung.
            if (Apps2Samsung.Certificate.CertificateKind.IsTizen(AppSettings.Default.CertificateKind))
            {
                using var tizenTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (await _tizenInstaller.PrepareCertificateAsync(tvIp, tizenTimeout.Token, requirePartner) == CertificatePreparation.Failed)
                    return NoCertificate();
                if (Apps2Samsung.Certificate.CertificateKind.IsTizen(AppSettings.Default.CertificateKind))
                {
                    var tizen = await Apps2Samsung.Certificate.TizenProfileStore.EnsureAsync(AppSettings.CertificatePath,
                        Apps2Samsung.Certificate.CertificateKind.TizenLevel(AppSettings.Default.CertificatePreference, AppSettings.Default.RequiresPartnerSigning || requirePartner));
                    return new Apps2Samsung.Install.SigningProfile(tizen.AuthorP12, tizen.DistributorP12, tizen.Password, tizen.ProfileDir);
                }
            }
            var preferred = requirePartner ? Apps2Samsung.Interfaces.CertificatePrivilegeLevel.Partner : (Apps2Samsung.Interfaces.CertificatePrivilegeLevel?)null;
            report(L("lblToolboxTvStoreReadingDuid"));
            string duid;
            try
            {
                duid = await Apps2Samsung.Sdb.TizenDuidReader.ReadAsync(_sdbEngine, tvIp, progress: report);
            }
            catch (Exception ex)
            {
                // No developer connection: a profile that already lists the manual DUID (made
                // from Settings, where the manual DUIDs go into the certificate) is what there is.
                Trace.WriteLine($"[toolbox] DUID over SDB failed, trying the manual DUIDs: {ex.Message}");
                var manual = AppSettings.Default.ManualDuids
                    .Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                if (manual is null)
                {
                    report(L("lblToolboxPackageNoDuid"));
                    return null;
                }
                return Apps2Samsung.Certificate.SigningCertificatePem.FindProfileCovering(AppSettings.CertificatePath, manual, preferred) ?? NoCertificate();
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            if (await _tizenInstaller.PrepareCertificateAsync(tvIp, timeout.Token, requirePartner) == CertificatePreparation.Failed)
                return NoCertificate();
            return Apps2Samsung.Certificate.SigningCertificatePem.FindProfileCovering(AppSettings.CertificatePath, duid, preferred) ?? NoCertificate();
        };

        // The package pickers (the main window's storage provider) and the install's customization
        // step (#979), for the toolbox's Sign a package and the TV-Store section's Send a package.
        private TvToolboxPackageHooks? PackageHooksFor(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var storage = desktop.MainWindow?.StorageProvider;
            return storage is null ? null : new TvToolboxPackageHooks(
                PickPackage: async () =>
                {
                    var picked = await _fileHelper.BrowseWgtFilesAsync(storage);
                    return picked?.Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                },
                PickSavePath: async suggested =>
                {
                    var ext = Path.GetExtension(suggested).TrimStart('.');
                    var target = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                    {
                        Title = L("lblSignedPackage"),
                        SuggestedFileName = suggested,
                        DefaultExtension = ext,
                        FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType(ext.ToUpperInvariant()) { Patterns = new[] { "*." + ext } } },
                    });
                    return target?.Path.LocalPath;
                },
                Customize: (ip, path) => _tizenInstaller.CustomizeAsync(ip, path));
        }

        /// <summary>
        /// The TV-Store section (#1041): the catalog on the TV, out of the toolbox. Same lifetime as
        /// the On the TV and Remote sections: built for the selected TV when first shown.
        /// </summary>
        [RelayCommand]
        private async Task ShowTvStoreAsync()
        {
            SelectedSection = Section.TvStore;
            if (TvStoreVm is not null || !HasSelectedTv)
                return;
            try
            {
                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;
                var tvIp = SelectedDevice!.IpAddress;
                // No (or an old) TV-Store on the set: its sheet in the catalog, where installs run (#888).
                // Only offered while the catalog lists it.
                var tvStoreEntry = TvStore.TvStorePackage.FindInCatalog(_allReleases);
                Action? showTvStoreInCatalog = tvStoreEntry is null ? null : () => _ = OpenAppAsync(RowFor(tvStoreEntry));
                TvStoreVm = new TvStoreViewModel(tvIp, SelectedTvLabel, _sdbEngine, SigningProfileFor(tvIp), PackageHooksFor(desktop), showTvStoreInCatalog);
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusOpenFailed".Localized(), L("lblToolboxTvStore"), ex));
            }
        }

        [RelayCommand]
        private async Task BrowseWgtAsync()
        {
            var mainWindow = Avalonia.Application.Current?.ApplicationLifetime is
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow : null;

            if (mainWindow?.StorageProvider != null)
            {
                var result = await _fileHelper.BrowseWgtFilesAsync(mainWindow.StorageProvider);
                if (!string.IsNullOrEmpty(result))
                    CustomWgtPath = result;
            }
        }
        [RelayCommand(CanExecute = nameof(IsSamsungLoginActive))]
        private void CancelSamsungLogin()
        {
            _samsungLoginCts?.Cancel();
        }

        private bool CanRefresh() => !IsLoading;
        private bool CanRefreshDevices() => !IsLoadingDevices;

        // A real TV that is actually installable: has an IP, isn't the "Other" placeholder,
        // and its Tizen debug port (26101) is reachable. TVs detected only via the REST API
        // (Developer Mode not fully active) are not installable.
        // Settings > Advanced > Skip Developer Mode checks (#1026) drops the port requirement, so a
        // tester can install and see where it really fails.
        private bool IsSelectedDeviceReady =>
            SelectedDevice != null &&
            !string.IsNullOrWhiteSpace(SelectedDevice.IpAddress) &&
            SelectedDevice.IpAddress != L("lblOther") &&
            (SelectedDevice.DebugPortOpen || AppSettings.Default.SkipDevModeChecks);

        private bool CanDownload()
        {
            if (!string.IsNullOrEmpty(AppSettings.Default.CustomWgtPath))
            {
                // Your own file needs no catalog (#1267): a catalog that is still loading, or that
                // cannot connect, does not hold its install back.
                var files = AppSettings.Default.CustomWgtPath.Split(';', StringSplitOptions.RemoveEmptyEntries);
                return files.All(File.Exists) &&
                       IsSelectedDeviceReady;
            }

            return !IsLoading &&
                   SelectedRelease != null &&
                   SelectedAsset != null &&
                   IsSelectedDeviceReady;
        }


        private bool CanInstall()
        {
            // If custom wgt path is set, allow install without _downloadedPackagePath
            if (!string.IsNullOrEmpty(AppSettings.Default.CustomWgtPath))
            {
                var files = AppSettings.Default.CustomWgtPath.Split(';');
                return files.All(File.Exists) &&
                       IsSelectedDeviceReady;
            }

            // Otherwise fallback to _downloadedPackagePath logic
            return !string.IsNullOrEmpty(_downloadedPackagePath) &&
                   File.Exists(_downloadedPackagePath) &&
                   IsSelectedDeviceReady;
        }

        // Actionable status-bar message for a TV that was detected but isn't installable yet
        // (debug port closed). The classification is shared with the mobile head (Core).
        // Compared with the address this machine has toward that TV, the one its card and guide name.
        private string DeviceNotReadyStatusKey(NetworkDevice device) =>
            TizenDeviceReadiness.MessageKey(
                TizenDeviceReadiness.WhyNotReady(device, ReferenceEquals(device, SelectedDevice)
                    ? _preferredLocalIp
                    : _packageHelper.PreferredLocalIp(device.IpAddress)));


        // True once the release list holds something other than the always-present
        // "Custom WGT / TPK" entry, i.e. providers actually loaded.
        private bool HasRealReleases =>
            Releases.Any(r => r.Name != Constants.AppIdentifiers.CustomWgtFile);

        /// <summary>
        /// Safety net: reload the release list if it never populated (e.g. the
        /// initial load was cancelled by the update check or a re-init race).
        /// Runs uncancellable so a pending init cancel can't kill it again.
        /// </summary>
        public async Task EnsureReleasesLoadedAsync()
        {
            if (IsLoading || HasRealReleases)
                return;

            await LoadReleasesAsync();
        }

        /// <summary>
        /// Asked on a timer and when the window comes back to the front (#1157): when the server has
        /// a newer catalog, the list is rebuilt from it without the loading placeholder, and the
        /// status line says what it brought. While the user is in the middle of something (another
        /// window on top, an install or a sign-in running, a search typed) it waits for the next ask.
        /// </summary>
        public async Task CheckForNewerCatalogAsync(bool windowActive)
        {
            if (!HasRealReleases || IsLoading || _quietLoading)
                return;
            if (!_catalogRefreshPending && !await _catalogWatcher.HasNewerAsync())
                return;

            bool busy = !windowActive || IsLoadingDevices || IsInstallProgressVisible || IsSamsungLoginActive
                        || !string.IsNullOrEmpty(SearchText);
            if (busy)
            {
                _catalogRefreshPending = true;
                return;
            }

            _catalogRefreshPending = false;
            _lastCatalogChanges = CatalogChanges.None;
            try
            {
                await LoadReleasesAsync(quiet: true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            ShowCatalogNews(sayWhenNothing: false);
        }

        /// <summary>
        /// "Refresh the catalog" in the menu (#1162): the same refresh, now, past the ten minutes a
        /// download is otherwise reused for, and it says so when nothing changed.
        /// </summary>
        [RelayCommand]
        private async Task RefreshCatalogAsync()
        {
            if (IsLoading || _quietLoading)
                return;
            _catalogWatcher.Invalidate();
            _catalogRefreshPending = false;
            _lastCatalogChanges = CatalogChanges.None;
            try
            {
                // Before there is a list this is the first load, with its placeholder.
                await LoadReleasesAsync(quiet: HasRealReleases);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            ShowCatalogNews(sayWhenNothing: true);
        }

        private void ShowCatalogNews(bool sayWhenNothing)
        {
            if (_lastCatalogChanges.Any)
            {
                Trace.WriteLine($"[Catalog] A newer catalog was shown: {_lastCatalogChanges.NewApps.Count} new app(s), {_lastCatalogChanges.NewVersions} new version(s).");
                // Not a key: the counts are in the text, so a language switch keeps this line as it is.
                _currentStatusKey = string.Empty;
                StatusBar = _lastCatalogChanges.Describe(L);
                // "Update available" on the On the TV section was worked out with the older catalog
                // (#820): while that section is not the one on screen it starts over the next time it
                // is shown. On screen it stays as it is; its own Refresh is right there.
                if (InstalledAppsVm is not null && SelectedSection != Section.OnTheTv)
                {
                    InstalledAppsVm.Dispose();
                    InstalledAppsVm = null;
                }
            }
            else if (sayWhenNothing)
            {
                // A refresh that ended on the saved copy is not "up to date": it could not look.
                if (SavedCatalogCopy.Notice(_catalogSavedAt, L) is { } savedCopy)
                {
                    _currentStatusKey = string.Empty;
                    StatusBar = savedCopy;
                }
                else
                {
                    SetStatus("statusCatalogUpToDate");
                }
            }
        }

        private async Task LoadReleasesAsync(CancellationToken cancellationToken = default, bool quiet = false)
        {
            // Guard against concurrent loads (init vs. the recovery/refresh paths).
            if (IsLoading || _quietLoading)
                return;

            // A quiet load (#1157) swaps the list without the loading placeholder.
            if (quiet)
                _quietLoading = true;
            else
                IsLoading = true;
            try
            {
                var list = new List<GitHubRelease>();
                var removed = new List<CommunityCatalogRemoved>();
                var savedAt = new List<DateTimeOffset?>();
                _multiVersionApps.Clear();
                // Every load, a Refresh included, tries each host again (#1267).
                _addLatestRelease.StartLoad();
                // Fetched alongside the providers; never fails, at worst there are no counts.
                var stats = _downloadStats.GetAsync(cancellationToken);
                var manifest = await _providerManifestService.GetAsync();
                _manifest = manifest;
                // The manifest's providers, then the sources the user added themselves (UserSources):
                // a developer's own repository, nightly or feed, listed without waiting for the community packages.
                // Signed repositories (#1018) come along, checked against the keys the user approved.
                var providers = await Apps2Samsung.Catalog.UserSources.ResolveAsync(
                    _httpClient, manifest.Providers, Apps2Samsung.Catalog.UserSources.Parse(AppSettings.Default.UserSourcesJson), cancellationToken,
                    _repositories, load => Trace.WriteLine($"[Repositories] {load.Source.Url}: {load.State} {load.Message}"));
                foreach (var provider in providers)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(provider.Url))
                        continue;

                    // Multi-version providers (Jellyfin history) collapse to just
                    // the latest release unless the user opted into the full list.
                    var take = provider.Take;
                    if (take > 1 && !AppSettings.Default.ShowAllJellyfinVersions)
                        take = 1;

                    var fetched = await _addLatestRelease.GetProviderReleasesAsync(provider, take);
                    var release = fetched.Releases;
                    if (release.Count == 0)
                        continue;
                    savedAt.Add(fetched.SavedAt);

                    // Apps declaring cert_level: partner auto-request Partner signing at install.
                    bool requiresPartner = string.Equals(provider.CertLevel, "partner", StringComparison.OrdinalIgnoreCase);

                    if (provider.ExpandAssets)
                    {
                        // The community bundle: one entry per file, or one per app when the
                        // release's catalog.json groups files (forks, per-Tizen builds) into
                        // variants. Without a catalog this is the flat list it always was.
                        var catalog = fetched.Catalog
                            ?? await _addLatestRelease.GetCommunityCatalogAsync(release[0].CatalogUrl);
                        var apps = CommunityAppList.Expand(release, catalog, requiresPartner);
                        if (RemovedApps.IsOfficial(provider))
                        {
                            removed.AddRange(CommunityAppList.Removed(catalog));
                            // The official catalog decides the categories, their order and tile colours (#1054).
                            AppCategories.Use(catalog);
                            CatalogPreviews.Use(catalog);
                            CatalogSchema.Use(catalog);
                            Apps2Samsung.Plugins.StorePlugins.Use(catalog);
                        }
                        DownloadStatsService.Stamp(apps, provider, await stats);
                        list.AddRange(apps);
                    }
                    else
                    {
                        var category = AppCategories.Clean(provider.Category);
                        foreach (var r in release)
                        {
                            r.RequiresPartner = requiresPartner;
                            r.Category = category;
                            r.IsUserSource = provider.IsUserSource;
                            SourceRepo.StampFromApiUrl(r, provider.Url);
                            r.Description = provider.BuildInfo?.Description?.Trim() ?? string.Empty;
                            if (provider.Take > 1)
                                _multiVersionApps.Add(r.Name);
                        }
                        DownloadStatsService.Stamp(release, provider, await stats);
                        list.AddRange(release);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                // Show every app alphabetically (A-Z, 0-9) regardless of manifest/fetch order.
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                if (quiet)
                {
                    // Nothing came back (offline by now): the list on screen is worth more than an empty one.
                    if (list.Count == 0)
                        return;
                    _lastCatalogChanges = CatalogChanges.Between(_allReleases, list);
                    _catalogNews = _lastCatalogChanges.After(_catalogNews);
                }
                _allReleases = list;
                _removedApps = removed;
                _catalogSavedAt = SavedCatalogCopy.Oldest(savedAt);
                if (_catalogSavedAt is { } saved)
                    Trace.WriteLine($"[Catalog] Showing the copy saved on disk, generated {saved:u}: the catalog could not be reached.");
                ShowCatalogNotice(nothingLoaded: list.Count == 0 && providers.Count > 0);
                // The catalog just named its plugins: read their files before the list is drawn.
                await Plugins.RefreshAsync();
                RebuildCategories();
                ApplyCategoryFilter();
                _catalogWatcher.MarkShown();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                // A refresh nobody asked for does not get to open an error dialog.
                if (!quiet)
                    await _dialogService.ShowErrorAsync($"{L(Constants.LocalizationKeys.FailedLoadingReleases)} {ex}");
            }
            finally
            {
                // Always add the custom WGT / TPK option, regardless of GitHub failures
                if (!Releases.Contains(CustomEntry))
                    Releases.Add(CustomEntry);
                IsLoading = false;
                _quietLoading = false;
            }
            if (_reloadReleasesWhenDone)
            {
                _reloadReleasesWhenDone = false;
                await LoadReleasesAsync(cancellationToken);
            }
        }

        // Everything loaded minus the adult-only entries while the setting is off (#850), and the
        // root ones while "Show root apps" is off: what the category dropdown, the counts, the
        // grouped list and the search are built from. With "Show closed-source apps" off a grouped
        // app shows only its open-source variants (#1016).
        // The apps of a catalog plugin that is turned off are out as well (TV-Store#206).
        private List<GitHubRelease> VisibleReleases =>
            Apps2Samsung.Plugins.StorePlugins.Visible(
                CommunityAppList.Visible(_allReleases, AppSettings.Default.ShowAdultApps, AppSettings.Default.ShowRootApps,
                    AppSettings.Default.ShowClosedSourceApps),
                Apps2Samsung.Plugins.StorePlugins.HiddenCategories(Plugins.Entries)).ToList();

        // The synthetic "Custom WGT / TPK" row: one instance, so the selection survives a re-filter.
        private GitHubRelease CustomEntry => _customEntry ??= new GitHubRelease
        {
            Name = Constants.AppIdentifiers.CustomWgtFile,
            TagName = string.Empty,
            PublishedAt = string.Empty,
            Url = string.Empty,
            Assets = new List<Asset>()
        };

        // The category dropdown: "All categories" plus every category that has at least one app,
        // each with its count. Keeps the current choice when that category still exists.
        private void RebuildCategories()
        {
            var keep = SelectedCategory?.Id ?? AppCategories.All;
            Categories.Clear();
            foreach (var (id, count) in CommunityAppList.Counts(VisibleReleases))
                Categories.Add(new CategoryOption(id, AppCategories.DisplayName(id, L), count));
            SelectedCategory = Categories.FirstOrDefault(c => c.Id == keep) ?? Categories.FirstOrDefault();
        }

        // Releases = the apps in the chosen category, plus the custom-file row that is never filtered
        // away. The selected app stays selected while its category is in view.
        private void ApplyCategoryFilter()
        {
            var keep = SelectedRelease;
            var id = SelectedCategory?.Id ?? AppCategories.All;

            Releases.Clear();
            foreach (var r in CommunityAppList.Filter(VisibleReleases, id))
                Releases.Add(r);
            Releases.Add(CustomEntry);

            SelectedRelease = keep != null && Releases.Contains(keep) ? keep : null;
            RebuildCatalogRows();
        }

        private async Task LoadDevicesAsync(CancellationToken cancellationToken = default, bool virtualScan = false, bool quiet = false)
        {
            _packageHelper.ClearInstallFailure();
            IsLoadingDevices = true;
            var knownIps = AvailableDevices
                .Select(d => d.IpAddress)
                .Where(ip => !string.IsNullOrWhiteSpace(ip) && ip != L("lblOther"))
                .ToList();
            AvailableDevices.Clear();
            RefreshVpnWarning();

            try
            {
                string? selectedIp = SelectedDevice?.IpAddress;

                // This machine's side first, as it is now, not as it was at startup (#922).
                await RefreshLocalSideAsync();
                await ForgetSdbConnectionsAsync(knownIps);
                cancellationToken.ThrowIfCancellationRequested();

                // Scan + Developer-Mode enrichment, shared with the mobile head (Core).
                var devices = await TizenDeveloperInfo.ScanAsync(_networkService, cancellationToken, virtualScan);
                foreach (var device in devices)
                    AvailableDevices.Add(device);
                TraceScanDiagnostics();

                if (AvailableDevices.Count == 0)
                {
                    if (!virtualScan && !quiet)
                    {
                        SetStatus("NoDevicesFoundRetry");
                        var rescan = await _dialogService.ShowConfirmationAsync(
                            L("NoDevicesFound"),
                            L("RetySearchMsg"),
                            L("keyYes"),
                            L("keyNo"));

                        if (rescan)
                            await LoadDevicesAsync(cancellationToken, true);
                        else
                        {
                            SetStatus("NoDevicesFound");
                            return;
                        }
                    }
                    else
                    {
                        SetStatus("NoDevicesFound");
                    }
                }
                else
                {
                    // "Ready" only if something is actually installable; otherwise guide the user
                    // on the first detected-but-not-ready TV (debug port closed).
                    var firstNotReady = AvailableDevices.FirstOrDefault(d => !d.DebugPortOpen);
                    if (AvailableDevices.Any(d => d.DebugPortOpen) || firstNotReady == null)
                        SetStatus("Ready");
                    else
                        SetStatus(DeviceNotReadyStatusKey(firstNotReady));
                }

                if (AvailableDevices.Any())
                {
                    if (SelectedDevice == null)
                        SelectedDevice = AvailableDevices.FirstOrDefault(d => d.DebugPortOpen) ?? AvailableDevices[0];
                    else if (!string.IsNullOrEmpty(selectedIp))
                    {
                        var previousDevice = AvailableDevices.FirstOrDefault(it => it.IpAddress == selectedIp);
                        if (previousDevice != null)
                            SelectedDevice = previousDevice;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw; // Re-throw to be handled by caller
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync(string.Format("statusLoadDevicesFailed".Localized(), ex));
            }
            finally
            {
                if (!AvailableDevices.Any(d => d.IpAddress == L("lblOther")))
                {
                    AvailableDevices.Add(new NetworkDevice
                    {
                        IpAddress = L("lblOther"),
                        Manufacturer = null,
                        DeviceName = L("IpNotListed")
                    });
                }

                IsLoadingDevices = false;
                // The verdict on the card is recomputed from the freshly read local side even when
                // the selection did not change (same TV found again).
                UpdateTvCard();
            }
        }
        private async Task PromptForManualIpAsync()
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return;

            var dialog = new IpInputDialog();


            string? ip = await dialog.ShowDialogAsync(desktop.MainWindow);

            if (string.IsNullOrWhiteSpace(ip))
            {
                SelectedDevice = AvailableDevices.FirstOrDefault(d => d.IpAddress != "Other");
                return;
            }

            var device = await _networkService.ValidateManualTizenAddress(ip);
            if (device == null)
            {
                SelectedDevice = AvailableDevices.FirstOrDefault(d => d.IpAddress != "Other");
                await _dialogService.ShowErrorAsync(L("InvalidDeviceIp"));
                return;
            }

            var samsungDevice = await TizenDeveloperInfo.ReadAsync(device);

            if (samsungDevice != null)
            {
                AppSettings.Default.UserCustomIP = samsungDevice.IpAddress;
                AppSettings.Default.Save();

                SelectedDevice = samsungDevice;

                if (!AvailableDevices.Any(d => d.IpAddress == device.IpAddress))
                    AvailableDevices.Add(samsungDevice);
            }
            else
            {
                SelectedDevice = AvailableDevices.FirstOrDefault(d => d.IpAddress != "Other");
                await _dialogService.ShowErrorAsync(L("InvalidDeviceIp"));
            }
        }
        partial void OnIsSamsungLoginActiveChanged(bool value)
        {
            CancelSamsungLoginCommand.NotifyCanExecuteChanged();
            UpdateTvCard();
        }
        private void OnSamsungLoginStarted()
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsSamsungLoginActive = true;
            });
        }
        private void DisposeSamsungCts()
        {
            _samsungLoginCts?.Cancel();
            _samsungLoginCts?.Dispose();
            _samsungLoginCts = null;
        }
        public void Dispose()
        {
            DisposeSamsungCts();
            DisposeInitializationCts();
            _localizationService.LanguageChanged -= OnLanguageChanged;
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        private void DisposeInitializationCts()
        {
            _initializationCts?.Cancel();
            _initializationCts?.Dispose();
            _initializationCts = null;
        }

    }
}
