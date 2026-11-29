using System.Diagnostics;
using Apps2Samsung.Catalog;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Pages;

namespace Apps2Samsung.Mobile.Services;

/// <summary>
/// Installing the build of a pull request on the phone (#1192): looked up on GitHub, shown with
/// its warning, fetched (GitHub asks for a sign-in there), and handed to the same install a
/// picked .wgt or .tpk gets. The same rules as the desktop app, through Core's <see cref="PullRequestBuilds"/>.
/// </summary>
public static class PullRequestBuildFlow
{
	/// <summary>Settings > Advanced: asks for the pull request's address, then as a link would.</summary>
	public static async Task AskAndRunAsync(Page page)
	{
		var text = await page.DisplayPromptAsync(L10n.Get("lblPrInputTitle"), L10n.Get("lblPrInputBody"),
			L10n.Get("lblPrInputFind"), L10n.Get("lblCancel"), "https://github.com/owner/app/pull/12", keyboard: Keyboard.Url);
		if (string.IsNullOrWhiteSpace(text))
			return;
		PullRequestRef? pr = null;
		if (InstallLink.TryParse(text, out var link) && link?.Kind == InstallLinkKind.PullRequest)
			pr = link.PullRequest;
		else
			PullRequestRef.TryParse(text, out pr);
		if (pr is null)
		{
			await page.DisplayAlert(L10n.Get("lblPrBuildTitle"), L10n.Get("lblPrInputBad"), L10n.Get("lblLinkClose"));
			return;
		}
		await RunAsync(pr, page);
	}

	public static async Task RunAsync(PullRequestRef pr, Page page)
	{
		var http = IPlatformApplication.Current?.Services.GetService<HttpClient>() ?? new HttpClient();
		var builds = new PullRequestBuilds(http, () => MobileSettings.GitHubToken);

		var build = await builds.FindAsync(pr);
		if (build.Status != PullRequestBuildStatus.Found)
		{
			var key = build.Status switch
			{
				PullRequestBuildStatus.NotFound => "lblPrBuildNotFound",
				PullRequestBuildStatus.Building => "lblPrBuildBuilding",
				PullRequestBuildStatus.NoBuild => "lblPrBuildNone",
				PullRequestBuildStatus.Expired => "lblPrBuildExpired",
				PullRequestBuildStatus.RateLimited => "lblPrBuildRateLimited",
				PullRequestBuildStatus.SignInRefused => "lblPrBuildTokenRefused",
				_ => "lblPrBuildFailed",
			};
			// The pull request's own page shows its checks, which is where "no build" is answered.
			if (await page.DisplayAlert(L10n.Get("lblPrBuildTitle"), string.Format(L10n.Get(key), pr.Display),
					L10n.Get("lblPrBuildOpenGitHub"), L10n.Get("lblLinkClose")))
				await OpenAsync(pr.WebUrl);
			return;
		}

		// More than one file in the build: which one. The one whose name says "TV package" is first.
		var artifact = build.Artifacts[0];
		if (build.Artifacts.Count > 1)
		{
			var names = build.Artifacts.Select(a => a.Name).ToArray();
			var picked = await page.DisplayActionSheet(L10n.Get("lblPrBuildFile"), L10n.Get("lblCancel"), null, names);
			var index = picked is null ? -1 : Array.IndexOf(names, picked);
			if (index < 0)
				return;
			artifact = build.Artifacts[index];
		}

		if (!await PullRequestSheetPage.AskAsync(page.Navigation, build, artifact))
			return;

		var folder = Path.Combine(FileSystem.CacheDirectory, "pull-request");
		try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.WriteLine($"[pr-build] {ex.Message}"); }

		PullRequestDownload download;
		while (true)
		{
			download = await builds.DownloadAsync(pr, artifact, folder);
			if (download.Status != PullRequestDownloadStatus.SignInNeeded)
				break;
			// GitHub hands build files to signed-in users only: ask once, keep it where Settings > Advanced shows it.
			var token = await page.DisplayPromptAsync(L10n.Get("lblGitHubSignInTitle"), L10n.Get("lblGitHubSignInBody"),
				L10n.Get("lblGitHubSignInSave"), L10n.Get("lblCancel"), "ghp_xxxxxxxxxxxxxxxxx");
			if (string.IsNullOrWhiteSpace(token))
				return;
			await MobileSettings.SetGitHubTokenAsync(token);
		}

		if (download.Status != PullRequestDownloadStatus.Ok)
		{
			var message = download.Status switch
			{
				PullRequestDownloadStatus.Expired => string.Format(L10n.Get("lblPrBuildExpired"), pr.Display),
				PullRequestDownloadStatus.NoPackage => string.Format(L10n.Get("lblPrBuildNoPackage"), artifact.Name),
				_ => string.Format(L10n.Get("lblPrBuildDownloadFailed"), artifact.Name),
			};
			await page.DisplayAlert(L10n.Get("lblPrBuildTitle"), message, L10n.Get("lblLinkClose"));
			return;
		}

		// Several packages in one download: which one.
		var package = download.Packages[0];
		if (download.Packages.Count > 1)
		{
			var names = download.Packages.Select(p => Path.GetFileName(p)!).ToArray();
			var picked = await page.DisplayActionSheet(L10n.Get("lblPrBuildFile"), L10n.Get("lblCancel"), null, names);
			var index = picked is null ? -1 : Array.IndexOf(names, picked);
			if (index < 0)
				return;
			package = download.Packages[index];
		}
		await CatalogStore.InstallFileOnInstallTabAsync(package);
	}

	private static async Task OpenAsync(string url)
	{
		try { await Launcher.Default.OpenAsync(url); }
		catch (Exception ex) { Trace.WriteLine($"[pr-build] could not open {url}: {ex.Message}"); }
	}
}
