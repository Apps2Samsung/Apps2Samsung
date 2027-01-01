using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Apps2Samsung.Extensions;
using Apps2Samsung.Helpers;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Styles;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// The Settings section in the main window (#755): the update card and five rows on the left,
    /// the chosen page on the right. Installing, Language, Backup and diagnostics and Advanced are
    /// views over the one <see cref="AppSettingsViewModel"/>; App customization lists the per-app
    /// sections (<see cref="IAppSettingsProvider"/>) and App icons, and opening one of those gives
    /// it the full width with a way back.
    /// </summary>
    public partial class SettingsViewModel : ViewModelBase, IDisposable
    {
        public enum Page { Installing, AppCustomization, Plugins, Language, Backup, Advanced }

        private readonly ILocalizationService _localizationService;
        private readonly IDialogService _dialogService;

        public AppSettingsViewModel Application { get; }
        public AppIconsViewModel AppIcons { get; }
        public PluginsViewModel Plugins { get; }

        /// <summary>The rows on the left, in two groups.</summary>
        public ObservableCollection<SettingsRow> MainRows { get; } = new();
        public ObservableCollection<SettingsRow> MoreRows { get; } = new();

        /// <summary>Contribute (#820): rows that open a page in the browser instead of a settings page.</summary>
        public ObservableCollection<SettingsLinkRow> ContributeRows { get; } = new();

        /// <summary>App customization: one row per app with settings, and App icons for all of them.</summary>
        public ObservableCollection<SettingsAppRow> AppRows { get; } = new();
        public SettingsAppRow AppIconsRow { get; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsInstallingPage), nameof(IsAppCustomizationPage), nameof(IsLanguagePage),
            nameof(IsBackupPage), nameof(IsAdvancedPage), nameof(IsPluginsPage), nameof(PageTitle))]
        private Page selectedPage = Page.Installing;

        /// <summary>A per-app page or App icons, opened from App customization; null = none.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPushedPage))]
        private SettingsAppRow? pushedPage;

        public bool HasPushedPage => PushedPage is not null;
        public bool IsInstallingPage => SelectedPage == Page.Installing;
        public bool IsAppCustomizationPage => SelectedPage == Page.AppCustomization;
        public bool IsPluginsPage => SelectedPage == Page.Plugins;
        public bool IsLanguagePage => SelectedPage == Page.Language;
        public bool IsBackupPage => SelectedPage == Page.Backup;
        public bool IsAdvancedPage => SelectedPage == Page.Advanced;
        public string PageTitle => MainRows.Concat(MoreRows).FirstOrDefault(r => r.Page == SelectedPage)?.Label ?? string.Empty;

        // The update card: the version, what the last manual check found, Check and the Beta toggle.
        // The check itself (and its dialogs) lives with the main window, which sets the delegate.
        // The version gets its own wrapping line: a test build's is long (3.0.0-beta.787+b2a6ca8).
        public string VersionText => $"{L("lblVersion")} {Apps2Samsung.Diagnostics.BuildInfo.WithMarker(AppSettings.Default.AppVersion)}";

        [ObservableProperty]
        private string updateStatus = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
        private bool isCheckingForUpdates;

        public Func<Task<string>>? CheckForUpdatesHandler { get; set; }

        // Installing > Prepare the certificate now: the selected TV lives with the main window,
        // which sets the delegate (the same way as the update check).
        public Func<Task>? PrepareCertificateHandler { get; set; }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(PrepareCertificateCommand))]
        [NotifyPropertyChangedFor(nameof(PrepareCertificateText))]
        private bool isPreparingCertificate;

        /// <summary>The button: what it does, or what it is doing while the TV is read.</summary>
        public string PrepareCertificateText => L(IsPreparingCertificate ? "statusReadingTvDuid" : "lblPrepareCertificateNow");

        public string LblSigning => L("lblSigning");
        public string LblEveryInstall => L("lblEveryInstall");
        public string LblPerApp => L("lblPerApp");
        public string LblAllApps => L("lblAllApps");
        public string LblAppCustomizationHint => L("hintAppCustomization");
        public string LblBetaUpdates => L("lblBetaUpdates");
        public string LblCheckForUpdates => L("UpdateCheckNow");

        public SettingsViewModel(
            AppSettingsViewModel application,
            AppIconsViewModel appIcons,
            PluginsViewModel plugins,
            IEnumerable<IAppSettingsProvider> providers,
            ILocalizationService localizationService,
            IDialogService dialogService)
        {
            Application = application;
            AppIcons = appIcons;
            Plugins = plugins;
            _localizationService = localizationService;
            _dialogService = dialogService;

            MainRows.Add(new SettingsRow(Page.Installing, "lblSettingsInstalling", "summarySettingsInstalling", "Accent",
                "M12 3v12M7 10l5 5 5-5M4 19h16"));
            MainRows.Add(new SettingsRow(Page.AppCustomization, "lblAppCustomization", "summaryAppCustomization", "TileMedia",
                "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z"));
            MainRows.Add(new SettingsRow(Page.Plugins, "lblPlugins", "summaryPlugins", "TileIptv",
                "M9 3v4M15 3v4M6 7h12v5a6 6 0 0 1-12 0zM12 18v3"));
            MainRows.Add(new SettingsRow(Page.Language, "lblLanguage", null, "TileGames",
                "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18M3 12h18M12 3c3.5 3.5 3.5 14.5 0 18M12 3c-3.5 3.5-3.5 14.5 0 18"));
            MoreRows.Add(new SettingsRow(Page.Backup, "lblBackupAndDiagnostics", "summaryBackupAndDiagnostics", "TileTools",
                "M4 8h16v12H4zM3 4h18v4H3zM10 12h4"));
            MoreRows.Add(new SettingsRow(Page.Advanced, "lblAdvanced", "summaryAdvanced", "TileOther",
                "M8 7l-5 5 5 5M16 7l5 5-5 5"));

            ContributeRows.Add(new SettingsLinkRow("lblContributeCode", "hintContributeCode", "TileOther",
                "M8 7l-5 5 5 5M16 7l5 5-5 5M14 4l-4 16", Constants.Links.SourceCode));
            ContributeRows.Add(new SettingsLinkRow("lblContributeTranslate", "hintContributeTranslate", "TileGames",
                "M4 5h8M8 3v2M6 5c0 4 3 7 6 8M10 5c0 4-3 7-6 8M13 20l3.5-9 3.5 9M14.2 17h4.6", Constants.Links.Translate));
            ContributeRows.Add(new SettingsLinkRow("lblContributeApp", "hintContributeApp", "TileTools",
                "M4 4h16v16H4zM12 8v8M8 12h8", Constants.Links.ContributeApp));
            ContributeRows.Add(new SettingsLinkRow("lblContributeDiscord", "hintContributeDiscord", "TileMedia",
                "M4 5h16v11H10l-4 4v-4H4z", Constants.Links.Discord));
            ContributeRows.Add(new SettingsLinkRow("lblContributeReddit", "hintContributeReddit", "TileIptv",
                "M12 4a8 7 0 1 0 0 14a8 7 0 1 0 0-14M9 10.5v.1M15 10.5v.1M9 13.5c2 1.5 4 1.5 6 0", Constants.Links.Reddit));
            ContributeRows.Add(new SettingsLinkRow("lblContributeDonate", "hintContributeDonate", "Bad",
                "M12 20C5 15 3 11 3 8.5a4.5 4.5 0 0 1 9-1.5a4.5 4.5 0 0 1 9 1.5C21 11 19 15 12 20z", Constants.Links.Donate));

            foreach (var provider in providers.OrderBy(p => p.SortOrder))
                AppRows.Add(new SettingsAppRow(() => provider.DisplayName, provider.CreateSettingsViewModel()));
            AppIconsRow = new SettingsAppRow(() => AppIcons.LblAppIcons, appIcons);

            RefreshRows();
            // The amber dot on Backup when a certificate is in no backup (#1068).
            var backupRow = MoreRows.First(r => r.Page == Page.Backup);
            backupRow.NeedsAttention = Application.CertificatesNeedBackup;
            Application.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AppSettingsViewModel.CertificatesNeedBackup))
                    backupRow.NeedsAttention = Application.CertificatesNeedBackup;
                if (e.PropertyName is nameof(AppSettingsViewModel.SelectedLanguage))
                    RefreshRows();
            };
            _localizationService.LanguageChanged += OnLanguageChanged;
        }

        private string L(string key) => _localizationService.GetString(key);

        [RelayCommand]
        private void SelectPage(SettingsRow? row)
        {
            if (row is null)
                return;
            PushedPage = null;
            SelectedPage = row.Page;
            if (row.Page == Page.Backup)
                Application.RefreshCertificateBackups(); // a backup deleted by hand shows at once (#1068)
                Application.RefreshSavedTvs();
        }

        [RelayCommand]
        private void OpenApp(SettingsAppRow? row) => PushedPage = row;

        [RelayCommand]
        private void OpenLink(string? url)
        {
            if (string.IsNullOrEmpty(url))
                return;
            // Add an app opens the form first; it sends the user on to GitHub itself.
            if (url == Constants.Links.ContributeApp)
            {
                _ = _dialogService.ShowContributeAppAsync();
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to open URL '{url}': {ex}");
            }
        }

        [RelayCommand]
        private void CloseApp() => PushedPage = null;

        [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
        private async Task CheckForUpdates()
        {
            if (CheckForUpdatesHandler is null)
                return;
            IsCheckingForUpdates = true;
            UpdateStatus = "UpdateChecking".Localized();
            try
            {
                UpdateStatus = await CheckForUpdatesHandler();
            }
            finally
            {
                IsCheckingForUpdates = false;
            }
        }

        private bool CanCheckForUpdates() => !IsCheckingForUpdates;

        [RelayCommand(CanExecute = nameof(CanPrepareCertificate))]
        private async Task PrepareCertificate()
        {
            if (PrepareCertificateHandler is null)
                return;
            IsPreparingCertificate = true;
            try
            {
                await PrepareCertificateHandler();
            }
            finally
            {
                IsPreparingCertificate = false;
                Application.RefreshCertificateStatus();
            }
        }

        private bool CanPrepareCertificate() => !IsPreparingCertificate;

        /// <summary>Backup and diagnostics > View debug log.</summary>
        [RelayCommand]
        private Task ViewLog() => _dialogService.ShowLogViewerAsync();

        partial void OnSelectedPageChanged(Page value)
        {
            // The page shows the files as they are now, not as the catalog load left them.
            if (value == Page.Plugins)
                _ = Plugins.RefreshAsync(fresh: true);
            foreach (var row in MainRows.Concat(MoreRows))
                row.IsSelected = row.Page == value;
        }

        private void RefreshRows()
        {
            foreach (var row in MainRows.Concat(MoreRows))
            {
                row.Label = L(row.LabelKey);
                row.Summary = row.Page == Page.Language
                    ? Application.SelectedLanguage?.Name ?? string.Empty
                    : row.SummaryKey is null ? string.Empty : L(row.SummaryKey);
                row.IsSelected = row.Page == SelectedPage;
            }
            foreach (var row in ContributeRows)
            {
                row.Label = L(row.LabelKey);
                row.Summary = L(row.SummaryKey);
            }
            foreach (var row in AppRows)
                row.RefreshDisplayName();
            AppIconsRow.RefreshDisplayName();
            OnPropertyChanged(nameof(PageTitle));
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            RefreshRows();
            OnPropertyChanged(nameof(LblSigning));
            OnPropertyChanged(nameof(LblEveryInstall));
            OnPropertyChanged(nameof(LblPerApp));
            OnPropertyChanged(nameof(LblAllApps));
            OnPropertyChanged(nameof(LblAppCustomizationHint));
            OnPropertyChanged(nameof(LblBetaUpdates));
            OnPropertyChanged(nameof(LblCheckForUpdates));
            OnPropertyChanged(nameof(PrepareCertificateText));
        }

        public void Dispose()
        {
            _localizationService.LanguageChanged -= OnLanguageChanged;
        }
    }

    /// <summary>A row in the Settings list: a coloured icon tile, the page name and a one-line summary.</summary>
    public partial class SettingsRow : ObservableObject
    {
        public SettingsViewModel.Page Page { get; }
        public string LabelKey { get; }
        public string? SummaryKey { get; }
        /// <summary>The tile's colour token.</summary>
        public string TileToken { get; }
        /// <summary>The icon as path data on a 24 × 24 grid, stroked.</summary>
        public string IconData { get; }
        public IBrush TileBrush => DesignTheme.Brush(TileToken);

        [ObservableProperty]
        private string label = string.Empty;

        [ObservableProperty]
        private string summary = string.Empty;

        [ObservableProperty]
        private bool isSelected;

        /// <summary>An amber dot after the name: something on that page needs the user (#1068).</summary>
        [ObservableProperty]
        private bool needsAttention;

        public SettingsRow(SettingsViewModel.Page page, string labelKey, string? summaryKey, string tileToken, string iconData)
        {
            Page = page;
            LabelKey = labelKey;
            SummaryKey = summaryKey;
            TileToken = tileToken;
            IconData = iconData;
        }
    }

    /// <summary>A Contribute row in the Settings list: the look of a <see cref="SettingsRow"/>, but it opens <see cref="Url"/>.</summary>
    public partial class SettingsLinkRow : ObservableObject
    {
        public string LabelKey { get; }
        public string SummaryKey { get; }
        public string TileToken { get; }
        public string IconData { get; }
        public string Url { get; }
        public IBrush TileBrush => DesignTheme.Brush(TileToken);

        [ObservableProperty]
        private string label = string.Empty;

        [ObservableProperty]
        private string summary = string.Empty;

        public SettingsLinkRow(string labelKey, string summaryKey, string tileToken, string iconData, string url)
        {
            LabelKey = labelKey;
            SummaryKey = summaryKey;
            TileToken = tileToken;
            IconData = iconData;
            Url = url;
        }
    }

    /// <summary>A per-app settings page (or App icons) under App customization; the view model is
    /// shown through <c>ViewLocator</c>. The name is re-read when the UI language changes.</summary>
    public sealed class SettingsAppRow : ObservableObject
    {
        private readonly Func<string> _displayNameFactory;

        public ViewModelBase Content { get; }
        public string DisplayName => _displayNameFactory();
        public string Letter => string.IsNullOrEmpty(DisplayName) ? "?" : DisplayName[..1].ToUpperInvariant();

        public SettingsAppRow(Func<string> displayNameFactory, ViewModelBase content)
        {
            _displayNameFactory = displayNameFactory;
            Content = content;
        }

        public void RefreshDisplayName()
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Letter));
        }
    }
}
