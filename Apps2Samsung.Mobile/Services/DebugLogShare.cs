using Microsoft.Maui.ApplicationModel.DataTransfer;
using Apps2Samsung.Mobile.Localization;

namespace Apps2Samsung.Mobile.Services;

/// <summary>
/// Hands the current session's debug log to the OS share sheet. The file lives in private app
/// storage (FileSystem.AppDataDirectory/Logs) with no way to reach it otherwise, so this is how a
/// user gets logs off the phone when reporting an issue. Saving is set up in MauiProgram via FileLog.
/// Offered under Settings and on a failed install.
/// </summary>
public static class DebugLogShare
{
	public static async Task ShareAsync(Page page)
	{
		var logPath = Apps2Samsung.Diagnostics.FileLog.CurrentLogFile;
		if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath))
		{
			await page.DisplayAlert(L10n.Get("lblDebugLog"), L10n.Get("statusNoLogFile"), L10n.Get("btn_Close"));
			return;
		}

		try
		{
			await Share.Default.RequestAsync(new ShareFileRequest
			{
				Title = L10n.Get("lblDebugLog"),
				File = new ShareFile(logPath),
			});
		}
		catch (Exception ex)
		{
			await page.DisplayAlert(L10n.Get("lblDebugLog"), string.Format(L10n.Get("statusLogShareFailed"), ex.Message), L10n.Get("btn_Close"));
		}
	}
}
