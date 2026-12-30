using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Mobile.Controls;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Resources.Styles;
using Apps2Samsung.Mobile.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;

namespace Apps2Samsung.Mobile.Pages;

/// <summary>
/// The Settings hub (#755): the update card and Beta toggle, then a row per area that pushes its own
/// page. The pages themselves hold the settings; this one only summarises them.
/// </summary>
public partial class SettingsPage : ContentPage
{
	private bool _loaded;

	public SettingsPage()
	{
		InitializeComponent();
		AppVersionLabel.Text = $"{L10n.Get("lblVersion")} {Apps2Samsung.Diagnostics.BuildInfo.WithMarker(AppInfo.Current.VersionString)}";
		// Shows the app version (ApplicationDisplayVersion), so it stays in sync with the build.
		VersionLabel.Text = $"v{Apps2Samsung.Diagnostics.BuildInfo.WithMarker(AppInfo.Current.VersionString)}";
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		// Load current values without firing the change handlers; a sub-page may have changed them.
		_loaded = false;
		BetaUpdatesSwitch.IsToggled = MobileSettings.IncludeBetaUpdates;
		SystemThemeSwitch.IsToggled = MobileSettings.UseSystemTheme;
		InstallingSummary.Text = CertificateName(MobileSettings.CertificatePreference);
		LanguageSummary.Text = L10n.GetDisplayName(L10n.CurrentLanguage);
		ShowUpdateState();
		try { BackupDot.IsVisible = Apps2Samsung.Certificate.CertificateBackups.Status() is { Profiles.Count: > 0, AllBackedUp: false }; }
		catch { BackupDot.IsVisible = false; }
		_loaded = true;
	}

	/// <summary>The certificate choice as the Installing page's switch names it, with "Tizen" in
	/// front when the Tizen certificate is chosen (#988).</summary>
	internal static string CertificateName(string preference)
	{
		var level = preference == MobileSettings.CertificatePreferenceAuto ? L10n.Get("lblCertificateAutomatic") : preference;
		return MobileSettings.UsesTizenCertificate ? $"{L10n.Get("lblCertificateTizen")} \u00b7 {level}" : level;
	}

	// Where the app stands, from the last update check that got an answer (the quiet one at startup
	// or a manual one): up to date, a newer version, or not checked yet.
	private void ShowUpdateState()
	{
		var result = IPlatformApplication.Current?.Services.GetService<UpdateFlow>()?.LastResult;
		string? dot = null;
		if (result is null)
			UpdateStateLabel.Text = L10n.Get("lblUpdateNotChecked");
		else if (result.IsUpdateAvailable)
		{
			UpdateStateLabel.Text = string.Format(L10n.Get("lblUpdateAvailableShort"), result.LatestVersion);
			dot = "Warn";
		}
		else
		{
			UpdateStateLabel.Text = L10n.Get("lblUpToDate");
			dot = "Ok";
		}
		UpdateDot.IsVisible = dot is not null;
		if (dot is not null)
			UpdateDot.Fill = new SolidColorBrush(DesignTheme.ColorOf(dot));
	}

	// The manual update check: every outcome is reported, and a skipped version is offered again.
	private async void OnCheckUpdatesClicked(object? sender, EventArgs e)
	{
		CheckUpdatesBtn.IsEnabled = false;
		UpdateStateLabel.Text = L10n.Get("UpdateChecking");
		try
		{
			var updates = IPlatformApplication.Current!.Services.GetRequiredService<UpdateFlow>();
			await updates.RunAsync(this, manual: true);
		}
		finally
		{
			CheckUpdatesBtn.IsEnabled = true;
			ShowUpdateState();
		}
	}

	private void OnBetaToggled(object? sender, ToggledEventArgs e)
	{
		if (_loaded)
			MobileSettings.IncludeBetaUpdates = e.Value;
	}

	// Rebuilds the app in the chosen look (DesignTheme recreates the window).
	private void OnSystemThemeToggled(object? sender, ToggledEventArgs e)
	{
		if (_loaded)
			DesignTheme.SetSystemLook(e.Value);
	}

	private async void OnInstallingTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsInstallPage());

	private async void OnAppsTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsAppsPage());

	private async void OnPluginsTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsPluginsPage());
	private async void OnLanguageTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsLanguagePage());

	private async void OnBackupTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsBackupPage());

	private async void OnAdvancedTapped(object? sender, TappedEventArgs e) => await Navigation.PushAsync(new SettingsAdvancedPage());

	// The Contribute rows (#820): the row's CommandParameter names the page. Add an app opens
	// the form first; it sends the user on to GitHub itself.
	private async void OnLinkTapped(object? sender, TappedEventArgs e)
	{
		if (e.Parameter is "app")
		{
			await Navigation.PushModalAsync(new ContributeAppSheetPage());
			return;
		}
		var url = e.Parameter switch
		{
			"code" => Constants.Links.SourceCode,
			"translate" => Constants.Links.Translate,
			"discord" => Constants.Links.Discord,
			"reddit" => Constants.Links.Reddit,
			"donate" => Constants.Links.Donate,
			_ => null,
		};
		if (url is not null)
			await LinkOpener.OpenAsync(url);
	}
}
