using Apps2Samsung.Extensions;
using Apps2Samsung.Helpers;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Plugins;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// Settings > Plugins (TV-Store#206): the plugins of the catalog and the ones added by address,
    /// each with its switch. A plugin of the catalog is on until turned off; an added one is off
    /// until turned on, after a question. The catalog draws a card and a space for every plugin that
    /// is on. A plugin's own code never runs here: only on the TV, in TV-Store.
    /// </summary>
    public partial class PluginsViewModel : ViewModelBase
    {
        private readonly HttpClient _http;
        private readonly IDialogService _dialogService;

        public PluginsViewModel(HttpClient http, IDialogService dialogService)
        {
            _http = http;
            _dialogService = dialogService;
        }

        /// <summary>Every plugin known here, as last loaded. The catalog reads its spaces from this.</summary>
        public IReadOnlyList<StorePluginEntry> Entries { get; private set; } = Array.Empty<StorePluginEntry>();

        /// <summary>A switch, an addition or a removal: the catalog draws itself again.</summary>
        public event Action? Changed;

        public ObservableCollection<PluginRow> Rows { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasNoPlugins))]
        private bool hasPlugins;
        public bool HasNoPlugins => !HasPlugins;

        [ObservableProperty]
        private string address = string.Empty;

        [ObservableProperty]
        private string status = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(AddCommand))]
        private bool isBusy;

        private static StorePluginSettings Settings => StorePluginSettings.Parse(AppSettings.Default.PluginsJson);

        private static void Save(StorePluginSettings settings)
        {
            AppSettings.Default.PluginsJson = settings.ToJson();
            AppSettings.Default.Save();
        }

        /// <summary>Reads every plugin's file (kept for ten minutes) and fills the rows. Never throws.</summary>
        public async Task RefreshAsync(bool fresh = false)
        {
            try
            {
                Entries = await StorePlugins.LoadAsync(_http, Settings, fresh);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[plugins] could not be loaded: {ex.Message}");
                Entries = Array.Empty<StorePluginEntry>();
            }
            Rows.Clear();
            foreach (var entry in Entries)
                Rows.Add(new PluginRow(entry, this));
            HasPlugins = Rows.Count > 0;
        }

        /// <summary>The row's switch. An added plugin is turned on only after a yes.</summary>
        internal async Task SwitchAsync(PluginRow row, bool on)
        {
            var entry = row.Entry;
            if (on && entry.Origin == StorePluginOrigin.User)
            {
                var yes = await _dialogService.ShowConfirmationAsync(
                    string.Format("lblPluginTurnOnTitle".Localized(), entry.Name),
                    "lblPluginNotLookedAt".Localized() + (entry.Plugin?.HasScript == true ? " " + "lblPluginCodeTvOnly".Localized() : string.Empty),
                    "lblPluginTurnOn".Localized(), "keyNo".Localized());
                if (!yes)
                {
                    row.SetQuietly(false);
                    return;
                }
            }
            var settings = Settings;
            settings.Set(entry.Id, on);
            Save(settings);
            await RefreshAsync();
            Changed?.Invoke();
        }

        private bool CanAdd() => !IsBusy;

        /// <summary>Add by address: the file is read and checked, shown, and kept turned off.</summary>
        [RelayCommand(CanExecute = nameof(CanAdd))]
        private async Task Add()
        {
            var url = StorePluginFile.HttpsUrl(Address);
            if (url.Length == 0)
            {
                Status = "lblPluginNeedsHttps".Localized();
                return;
            }
            IsBusy = true;
            try
            {
                Status = "lblPluginReading".Localized();
                var (plugin, error) = await StorePlugins.ReadAsync(_http, url, fresh: true);
                if (plugin is null)
                {
                    Status = string.Format("lblPluginNotAPlugin".Localized(), error);
                    return;
                }
                if (StorePlugins.Listed.Any(p => p.Id == plugin.Id))
                {
                    Status = string.Format("lblPluginInCatalog".Localized(), plugin.Name);
                    return;
                }
                var settings = Settings;
                try { settings.Add(plugin, url); }
                catch (InvalidOperationException ex)
                {
                    Status = ex.Message;
                    return;
                }
                Save(settings);
                Address = string.Empty;
                Status = string.Format("lblPluginAdded".Localized(), plugin.Name);
                await RefreshAsync();
                Changed?.Invoke();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task Remove(PluginRow? row)
        {
            if (row is null || !row.CanRemove)
                return;
            var settings = Settings;
            if (!settings.Remove(row.Entry.Id))
                return;
            Save(settings);
            Status = string.Format("lblPluginRemoved".Localized(), row.Name);
            await RefreshAsync();
            Changed?.Invoke();
        }

        /// <summary>A plugin's colour as a brush; the store's own when the text is no colour.</summary>
        public static IBrush Brush(StorePlugin? plugin, string key)
        {
            var value = plugin is not null && plugin.Colors.TryGetValue(key, out var own) ? own : StorePluginFile.DefaultColors[key];
            return Color.TryParse(value, out var color) ? new SolidColorBrush(color) : Brushes.Gray;
        }
    }

    /// <summary>One plugin on Settings > Plugins.</summary>
    public partial class PluginRow : ObservableObject
    {
        private readonly PluginsViewModel _owner;
        private bool _quiet;

        public PluginRow(StorePluginEntry entry, PluginsViewModel owner)
        {
            Entry = entry;
            _owner = owner;
            isOn = entry.On;
        }

        public StorePluginEntry Entry { get; }
        public string Name => Entry.Name;
        public string Mark => Entry.Plugin?.Mark is { Length: > 0 } mark ? mark : Entry.Name[..1].ToUpperInvariant();
        public IBrush MarkGround => PluginsViewModel.Brush(Entry.Plugin, "markGround");
        public IBrush MarkInk => PluginsViewModel.Brush(Entry.Plugin, "accent");

        /// <summary>Who made it and where it comes from: "by X · from the catalog".</summary>
        public string Line
        {
            get
            {
                var from = (Entry.Origin == StorePluginOrigin.Catalog ? "lblPluginFromCatalog" : "lblPluginAddedByYou").Localized();
                return Entry.Plugin?.By is { Length: > 0 } by ? string.Format("lblPluginBy".Localized(), by) + " · " + from : from;
            }
        }

        public string Tagline => Entry.Plugin?.Tagline ?? string.Empty;
        public bool HasTagline => Tagline.Length > 0;
        public bool HasCode => Entry.Plugin?.HasScript == true;
        public string Error => Entry.Error is null ? string.Empty : string.Format("lblPluginNotLoading".Localized(), Entry.Error);
        public bool HasError => Entry.Error is not null;
        public string Url => Entry.Url;
        public bool CanRemove => Entry.Origin == StorePluginOrigin.User;
        /// <summary>A plugin whose file does not load has nothing to turn on.</summary>
        public bool CanSwitch => Entry.Plugin is not null;

        [ObservableProperty]
        private bool isOn;

        /// <summary>Puts the switch back without asking again (the answer was no).</summary>
        internal void SetQuietly(bool on)
        {
            _quiet = true;
            IsOn = on;
            _quiet = false;
        }

        partial void OnIsOnChanged(bool value)
        {
            if (!_quiet)
                _ = _owner.SwitchAsync(this, value);
        }
    }
}
