using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Apps2Samsung.Catalog;
using Apps2Samsung.Models;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// The app sheet (#755): preview, description (#835), category line, the version or variant
    /// to install, and the Install button for the selected TV. Built by the main view model with everything it needs,
    /// so the window only shows and hands back the chosen asset.
    /// </summary>
    public partial class AppDetailViewModel : ObservableObject
    {
        private readonly HttpClient _http;
        // The screenshot for the selected file: a grouped app can fold forks with their own (VariantDetails).
        private readonly Func<Asset?, string?> _previewFor;
        private string? _previewUrl;
        // Set once the window is up: from then on a new selection reloads the icon and the preview.
        private bool _loaded;
        private readonly CatalogIcons? _icons;

        /// <summary>The tile before the name: the letter on the category colour, or the app's icon from the catalog (#1000).</summary>
        public string Letter { get; }
        public Avalonia.Media.IBrush TileBrush { get; }
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasIcon))]
        private Bitmap? icon;
        public bool HasIcon => Icon is not null;

        public GitHubRelease Release { get; }
        public string Name => Release.Name;
        /// <summary>What the app is, from the catalog (#835); the paragraph is hidden when the catalog has none.</summary>
        /// <remarks>Of the selected file, like the developer, the source link, the icon and the preview: the files of a grouped app can be different forks.</remarks>
        public string Description => VariantDetails.Description(Release, SelectedAsset);
        public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
        /// <summary>The list row's info line: the category, and the variant count for a grouped app.</summary>
        public string Subline { get; }
        /// <summary>"by owner" and the repository link under the description (#820); hidden without a repository.</summary>
        public string AuthorText => HasAuthor ? string.Format(_localize("lblByAuthor"), Author) : string.Empty;
        /// <summary>"All apps by owner": the tooltip on the name; a click closes the sheet with <see cref="SearchAuthorRequested"/> set (#888).</summary>
        public string AuthorTip => HasAuthor ? string.Format(_localize("lblAppsByAuthor"), Author) : string.Empty;
        /// <summary>The developer of the selected file; the main window searches for this name.</summary>
        public string? Author => VariantDetails.Author(Release, SelectedAsset);
        public bool HasAuthor => !string.IsNullOrEmpty(Author);
        /// <summary>The user clicked the developer's name: the main window searches the catalog for them.</summary>
        public bool SearchAuthorRequested { get; set; }
        public Uri? SourceUri => Uri.TryCreate(VariantDetails.SourceUrl(Release, SelectedAsset), UriKind.Absolute, out var source) ? source : null;
        public bool HasSource => SourceUri is not null;
        public string SourceCodeText { get; }
        public bool RequiresPartner => Release.RequiresPartner;
        /// <summary>The 18+ badge by the title (#850); the sheet only opens for such an app once the user opted in.</summary>
        public bool IsAdult => Release.IsAdult;
        /// <summary>The "own source" badge by the title: the entry comes from a source the user added (UserSources).</summary>
        public bool IsUserSource => Release.IsUserSource;
        /// <summary>The root badge by the title: the package gains root on the TV, and the install asks first.</summary>
        public bool IsRoot => Release.IsRoot;
        /// <summary>The neutral "closed source" badge by the title (#1016): the source is not in the linked repository.</summary>
        public bool IsClosedSource => Release.IsClosedSource;
        /// <summary>The "self-updating" badge by the title, and the line under the description that says only the catalogue's version is scanned (#1016).</summary>
        public bool IsSelfUpdating => Release.IsSelfUpdating;
        /// <summary>The neutral pricing badge by the title (#1223): "paid" or "freemium", never both; none for a free app.</summary>
        public bool IsPaid => Release.IsPaid;
        public bool IsFreemium => Release.IsFreemium;
        public string VersionsTitle { get; }
        public string Published { get; }
        public ObservableCollection<Asset> Assets { get; }
        public string InstallText { get; }
        /// <summary>The TV is ready and the selected build runs on it (TV-Store#47).</summary>
        public bool CanInstall => _tvCanInstall && !SelectedNeedsNewer && Release.Source.CanInstall;
        private readonly bool _tvCanInstall;
        private readonly Version? _tvVersion;
        private readonly string _tvLabel;
        private bool SelectedNeedsNewer => SelectedAsset is { } a && TizenRequirement.NeedsNewer(a, _tvVersion);
        /// <summary>"Tizen 6.0 or newer" by the title for the selected build, "Needs Tizen 6.0" when this TV is too old; empty when the catalog does not say.</summary>
        public string TizenBadgeText => SelectedAsset is { } a && a.HasRequiredVersion
            ? string.Format(_localize(SelectedNeedsNewer ? "lblNeedsTizenBadge" : "lblTizenOrNewer"), a.RequiredVersion)
            : string.Empty;
        public bool HasTizenBadgeWarn => SelectedNeedsNewer;
        public bool HasTizenBadgeMute => !SelectedNeedsNewer && TizenBadgeText.Length > 0;
        /// <summary>Why Install is off: the selected build asks for a newer Tizen than the selected TV runs.</summary>
        public string TizenHint => SelectedNeedsNewer && SelectedAsset is { } a
            ? string.Format(_localize("hintNeedsTizen"), Release.Name, a.RequiredVersion, _tvLabel, _tvVersion)
            : string.Empty;
        public bool HasTizenHint => TizenHint.Length > 0;
        // ---- where it comes from (#1018) ----

        /// <summary>The source line under the subline: nothing for the official catalog.</summary>
        public Apps2Samsung.Catalog.SourceLine Source { get; }
        public bool HasSourceLine => Source.IsVisible;
        public bool IsRepositoryLine => Source.Kind == Apps2Samsung.Catalog.SourceLineKind.Repository;
        public bool IsUnverifiedLine => Source.Kind == Apps2Samsung.Catalog.SourceLineKind.Unverified;
        /// <summary>A repository that could not be checked now: listed from its last verified copy, Install off.</summary>
        public bool IsBlocked => !Release.Source.CanInstall;
        public string BlockedText { get; }

        /// <summary>Another source offering an app of this name; picking it closes the sheet and opens that one.</summary>
        public sealed record OtherSource(GitHubRelease Release, string Name);
        public System.Collections.Generic.IReadOnlyList<OtherSource> AlsoOffered { get; }
        public bool HasAlsoOffered => AlsoOffered.Count > 0;
        public string AlsoOfferedTitle { get; }
        public string SourcesUpdateHint { get; }
        /// <summary>Set when the user picked another source: the main window opens its sheet.</summary>
        public GitHubRelease? SwitchTo { get; set; }

        // ---- install links (#1066) ----

        /// <summary>The sheet was opened by an install link: a line at the top says so.</summary>
        public bool FromLink { get; }
        public string FromLinkText { get; }
        /// <summary>"Copy install link": the app by its catalog name, the https form a README can use.</summary>
        public string InstallLinkUrl => new InstallLink(InstallLinkKind.Install, App: Release.Name).ToWebUrl();
        /// <summary>The same, pinned to the selected file; offered when the app has more than one.</summary>
        public string VersionLinkUrl => SelectedAsset is { } a
            ? new InstallLink(InstallLinkKind.Install, App: Release.Name, File: a.FileName).ToWebUrl()
            : InstallLinkUrl;
        public bool HasVersionLink => Assets.Count > 1;
        public string CopyLinkText { get; }
        public string CopyVersionLinkText => string.Format(_localize("lblCopyVersionLink"), SelectedAsset?.VariantLabel ?? string.Empty);
        public string MoreText { get; }
        /// <summary>"Link copied" and the link, under the title for a few seconds.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasCopiedLink))]
        private string copiedLink = string.Empty;
        public bool HasCopiedLink => CopiedLink.Length > 0;
        public string LinkCopiedText { get; }

        public string PartnerNeededTitle { get; }
        public string PartnerNeededBody { get; }

        [ObservableProperty]
        private Asset? selectedAsset;

        private readonly Action<string, bool> _setFavorite;

        [ObservableProperty]
        private bool isFavorite;

        public string FavoriteText => IsFavorite ? _localize("lblRemoveFavorite") : _localize("lblAddFavorite");
        public string FavoriteGlyph => IsFavorite ? "★" : "☆";
        private readonly Func<string, string> _localize;

        partial void OnIsFavoriteChanged(bool value)
        {
            OnPropertyChanged(nameof(FavoriteText));
            OnPropertyChanged(nameof(FavoriteGlyph));
        }

        [RelayCommand]
        private void ToggleFavorite()
        {
            IsFavorite = !IsFavorite;
            _setFavorite(Release.Name, IsFavorite);
        }

        [ObservableProperty]
        private Bitmap? preview;

        /// <summary>
        /// "Show all versions" beside the Version title, for an app with a version history (Jellyfin):
        /// the stored preference (ShowAllJellyfinVersions), applied to the catalog when the sheet closes.
        /// </summary>
        public bool CanShowAllVersions { get; }
        public string ShowAllVersionsText { get; }

        [ObservableProperty]
        private bool showAllVersions;

        partial void OnShowAllVersionsChanged(bool value)
        {
            if (Helpers.AppSettings.Default.ShowAllJellyfinVersions == value)
                return;
            Helpers.AppSettings.Default.ShowAllJellyfinVersions = value;
            Helpers.AppSettings.Default.Save();
        }

        public bool HasPreview => Preview is not null;

        /// <summary>"Install under a new package id" (#839): for a TV that has this package's own id blocked.</summary>
        [ObservableProperty]
        private bool newPackageId;
        public string NewPackageIdText { get; }
        public string NewPackageIdHint { get; }

        /// <summary>
        /// "Back to its own package id" (#839): forget the rename remembered for the TV and install
        /// under the package's own id. Offered only when this app was renamed on some TV; the sheet
        /// has no DUID to tell which.
        /// </summary>
        [ObservableProperty]
        private bool ownPackageId;
        public bool HasPackageIdRename { get; }
        public string OwnPackageIdText { get; }
        public string OwnPackageIdHint { get; }

        /// <param name="previewFor">The preview image for the selected file of <paramref name="release"/>, or null.</param>
        public AppDetailViewModel(GitHubRelease release, Func<Asset?, string?> previewFor, string subline,
            string? tvName, bool tvReady, HttpClient http, Func<string, string> localize,
            bool isFavorite = false, Action<string, bool>? setFavorite = null, bool canShowAllVersions = false,
            Version? tvVersion = null, Avalonia.Media.IBrush? tileBrush = null, CatalogIcons? icons = null,
            System.Collections.Generic.IReadOnlyList<GitHubRelease>? otherSources = null,
            string? linkFile = null, bool fromLink = false)
        {
            Source = Apps2Samsung.Catalog.CatalogSourceLabels.Line(release.Source, localize);
            BlockedText = Apps2Samsung.Catalog.Repositories.SignedRepositories.InstallBlocked(release, localize) ?? string.Empty;
            AlsoOffered = (otherSources ?? System.Array.Empty<GitHubRelease>())
                .Select(r => new OtherSource(r, Apps2Samsung.Catalog.CatalogSourceLabels.Name(r.Source, localize)))
                .ToList();
            AlsoOfferedTitle = localize("lblAlsoOfferedBy");
            SourcesUpdateHint = localize("hintSourcesUpdate");
            _tvVersion = tvVersion;
            _icons = icons;
            Letter = Apps2Samsung.Design.AppTiles.Letter(release.Name);
            TileBrush = tileBrush ?? Avalonia.Media.Brushes.Transparent;
            _tvLabel = tvName ?? string.Empty;
            CanShowAllVersions = canShowAllVersions;
            ShowAllVersions = Helpers.AppSettings.Default.ShowAllJellyfinVersions;
            ShowAllVersionsText = localize("lblShowAllJellyfinVersions");
            Release = release;
            _localize = localize;
            _setFavorite = setFavorite ?? ((_, _) => { });
            IsFavorite = isFavorite;
            _previewFor = previewFor;
            _http = http;
            Subline = subline;
            SourceCodeText = localize("lblSourceCode");
            VersionsTitle = localize(release.HasVariants ? "lblVariant" : "lblVersion");
            Published = DateTime.TryParse(release.PublishedAt, out var date) ? date.ToShortDateString() : string.Empty;
            // With Show beta versions on (#1191), a file's beta is listed right under it. The stable
            // file stays the selected one; the beta is a deliberate click.
            var listed = new System.Collections.Generic.List<Asset>();
            foreach (var asset in release.Assets)
            {
                listed.Add(asset);
                if (Helpers.AppSettings.Default.ShowBetaVersions && asset.Beta is not null)
                {
                    var beta = BetaVersions.Pick(asset, beta: true);
                    beta.BetaRowLabel = string.Format(localize("lblBetaLabel"), BetaVersions.Label(asset));
                    listed.Add(beta);
                }
            }
            Assets = new ObservableCollection<Asset>(listed);
            BetaHint = localize("hintBetaVersion");
            // Land on a build this TV runs when the default is too new for it (TV-Store#47).
            var stable = Assets.Where(a => !a.IsBeta).ToList();
            SelectedAsset = TizenRequirement.FirstFitting(stable, stable.FirstOrDefault(a => a.IsDefault) ?? stable.FirstOrDefault(), tvVersion);
            // The file an install link names (#1066) is the one selected, even where the TV may be too old for it: the sheet then says so.
            if (linkFile is not null && stable.FirstOrDefault(a => string.Equals(a.FileName, linkFile, StringComparison.OrdinalIgnoreCase)) is { } linked)
                SelectedAsset = linked;
            // An icon already on disk shows at once; a new one lands with the preview (LoadPreviewAsync).
            var cachedIcon = icons?.PathForAsync(release, SelectedAsset);
            Icon = cachedIcon is { IsCompletedSuccessfully: true } ? Helpers.CatalogIconBitmaps.For(cachedIcon.Result) : null;
            FromLink = fromLink;
            FromLinkText = localize("lblOpenedFromLink");
            CopyLinkText = localize("lblCopyInstallLink");
            MoreText = localize("lblMore");
            LinkCopiedText = localize("lblLinkCopied");
            _tvCanInstall = tvReady && !string.IsNullOrEmpty(tvName);
            InstallText = string.IsNullOrEmpty(tvName) ? localize("lblChooseTvFirst") : string.Format(localize("lblInstallOn"), tvName);
            PartnerNeededTitle = localize("lblPartnerNeededTitle");
            NewPackageIdText = localize("lblNewPackageId");
            NewPackageIdHint = localize("lblNewPackageIdHint");
            OwnPackageIdText = localize("lblOwnPackageId");
            OwnPackageIdHint = localize("lblOwnPackageIdHint");
            HasPackageIdRename = release.Assets.Any(a =>
                Apps2Samsung.Packaging.PackageIdRenameStore.IsRenamedAnywhere(Helpers.AppSettings.Default.PackageIdRenamesJson, a.PackageId));
            PartnerNeededBody = localize("lblPartnerNeededBody");
        }

        partial void OnPreviewChanged(Bitmap? value) => OnPropertyChanged(nameof(HasPreview));

        /// <summary>What a beta is, shown while one is selected (#1191).</summary>
        public string BetaHint { get; }
        public bool IsBetaSelected => SelectedAsset is { IsBeta: true };

        partial void OnSelectedAssetChanged(Asset? value)
        {
            OnPropertyChanged(nameof(IsBetaSelected));
            OnPropertyChanged(nameof(CanInstall));
            OnPropertyChanged(nameof(TizenBadgeText));
            OnPropertyChanged(nameof(HasTizenBadgeWarn));
            OnPropertyChanged(nameof(HasTizenBadgeMute));
            OnPropertyChanged(nameof(TizenHint));
            OnPropertyChanged(nameof(HasTizenHint));
            OnPropertyChanged(nameof(VersionLinkUrl));
            OnPropertyChanged(nameof(CopyVersionLinkText));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(HasDescription));
            OnPropertyChanged(nameof(Author));
            OnPropertyChanged(nameof(HasAuthor));
            OnPropertyChanged(nameof(AuthorText));
            OnPropertyChanged(nameof(AuthorTip));
            OnPropertyChanged(nameof(SourceUri));
            OnPropertyChanged(nameof(HasSource));
            if (_loaded)
                _ = LoadPreviewAsync();
        }

        // One or the other: a fresh id and the package's own id exclude each other.
        partial void OnNewPackageIdChanged(bool value) { if (value) OwnPackageId = false; }
        partial void OnOwnPackageIdChanged(bool value) { if (value) NewPackageId = false; }

        /// <summary>Loads the icon and the preview after the window is up, so the sheet opens at once.</summary>
        /// <remarks>Runs again when another file is selected: both belong to the selected file. A slower earlier load never overwrites a later one.</remarks>
        public async Task LoadPreviewAsync()
        {
            _loaded = true;
            var asset = SelectedAsset;
            if (_icons is not null)
            {
                var icon = Helpers.CatalogIconBitmaps.For(await _icons.PathForAsync(Release, asset));
                if (!ReferenceEquals(asset, SelectedAsset))
                    return;
                Icon = icon;
            }

            var url = _previewFor(asset);
            if (string.Equals(url, _previewUrl, StringComparison.Ordinal))
                return;
            _previewUrl = url;
            Preview = null;
            if (string.IsNullOrWhiteSpace(url))
                return;
            try
            {
                var bytes = await _http.GetByteArrayAsync(url);
                if (!string.Equals(url, _previewUrl, StringComparison.Ordinal))
                    return;
                await using var stream = new MemoryStream(bytes);
                Preview = new Bitmap(stream);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Preview '{url}' failed: {ex.Message}");
            }
        }
    }
}
