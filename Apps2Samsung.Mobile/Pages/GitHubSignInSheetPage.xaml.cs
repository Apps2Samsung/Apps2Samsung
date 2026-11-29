using System.Diagnostics;
using Apps2Samsung.Catalog;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Services;

namespace Apps2Samsung.Mobile.Pages;

/// <summary>What the sign-in sheet ended with: a token, or the wish to paste one instead; neither when cancelled.</summary>
public sealed record GitHubSignInAnswer(string? Token, bool UseToken);

/// <summary>
/// Sign in with GitHub on the phone (#1192), through Core's <see cref="GitHubDeviceFlow"/>: the
/// sheet shows a short code, opens github.com where the user signs in as always and enters it, and
/// waits for GitHub to hand over a token. No password passes through the app.
/// </summary>
public partial class GitHubSignInSheetPage : ContentPage
{
	private readonly TaskCompletionSource<GitHubSignInAnswer> _result = new();
	private readonly CancellationTokenSource _cancel = new();
	private readonly GitHubDeviceFlow _flow;
	private string? _page;

	public GitHubSignInSheetPage(GitHubDeviceFlow flow)
	{
		InitializeComponent();
		_flow = flow;
	}

	/// <summary>
	/// Asks for a GitHub sign-in and stores the token where Settings > Advanced shows it. Without
	/// the OAuth App's client id, or when the user prefers it, a prompt takes a token instead.
	/// True when a token was stored.
	/// </summary>
	public static async Task<bool> AskAsync(Page page)
	{
		var http = IPlatformApplication.Current?.Services.GetService<HttpClient>() ?? new HttpClient();
		var flow = new GitHubDeviceFlow(http);
		string? token = null;
		var useToken = !flow.IsConfigured;
		if (flow.IsConfigured)
		{
			var sheet = new GitHubSignInSheetPage(flow);
			await page.Navigation.PushModalAsync(sheet);
			var answer = await sheet._result.Task;
			token = answer.Token;
			useToken = answer.UseToken;
		}
		if (useToken)
			token = await page.DisplayPromptAsync(L10n.Get("lblGitHubSignInTitle"), L10n.Get("lblGitHubSignInBody"),
				L10n.Get("lblGitHubSignInSave"), L10n.Get("lblCancel"), "ghp_xxxxxxxxxxxxxxxxx");
		if (string.IsNullOrWhiteSpace(token))
			return false;
		await MobileSettings.SetGitHubTokenAsync(token);
		return true;
	}

	private async void OnSignInClicked(object? sender, EventArgs e)
	{
		// A second tap, with the code already on screen: GitHub's page again.
		if (_page is not null)
		{
			await OpenPageAsync();
			return;
		}
		SignInBtn.IsEnabled = false;
		Status.IsVisible = false;
		try
		{
			var device = await _flow.StartAsync(_cancel.Token);
			if (device is null)
			{
				Status.Text = L10n.Get("lblGitHubDeviceFailed");
				Status.IsVisible = true;
				SignInBtn.IsEnabled = true;
				return;
			}
			Code.Text = device.UserCode;
			CodeBox.IsVisible = true;
			Body.Text = L10n.Get("lblGitHubDeviceEnter");
			Status.Text = L10n.Get("lblGitHubDeviceWaiting");
			Status.IsVisible = true;
			_page = device.VerificationUri;
			SignInBtn.Text = L10n.Get("lblGitHubDeviceOpen");
			SignInBtn.IsEnabled = true;
			await OpenPageAsync();

			var result = await _flow.WaitAsync(device, _cancel.Token);
			if (result.Status == GitHubSignInStatus.Ok)
			{
				await CloseAsync(new GitHubSignInAnswer(result.Token, false));
				return;
			}
			// Declined or run out: the same sheet, ready for another try.
			_page = null;
			CodeBox.IsVisible = false;
			Body.Text = L10n.Get("lblGitHubDeviceBody");
			SignInBtn.Text = L10n.Get("lblGitHubDeviceSignIn");
			Status.Text = L10n.Get(result.Status switch
			{
				GitHubSignInStatus.Denied => "lblGitHubDeviceDenied",
				GitHubSignInStatus.Expired => "lblGitHubDeviceExpired",
				_ => "lblGitHubDeviceFailed",
			});
		}
		catch (OperationCanceledException)
		{
			// The sheet was closed while waiting.
		}
		catch (Exception ex)
		{
			Trace.WriteLine($"[github-sign-in] {ex}");
		}
	}

	private async Task OpenPageAsync()
	{
		if (_page is null)
			return;
		try { await Launcher.Default.OpenAsync(_page); }
		catch (Exception ex) { Trace.WriteLine($"[github-sign-in] could not open {_page}: {ex.Message}"); }
	}

	private async void OnCopyClicked(object? sender, EventArgs e)
	{
		try { await Clipboard.Default.SetTextAsync(Code.Text ?? string.Empty); }
		catch (Exception ex) { Trace.WriteLine($"[github-sign-in] clipboard: {ex.Message}"); }
	}

	private async void OnUseTokenClicked(object? sender, EventArgs e) => await CloseAsync(new GitHubSignInAnswer(null, true));

	private async void OnCancelClicked(object? sender, EventArgs e) => await CloseAsync(new GitHubSignInAnswer(null, false));

	private async Task CloseAsync(GitHubSignInAnswer answer)
	{
		if (!_result.TrySetResult(answer))
			return;
		_cancel.Cancel();
		await Navigation.PopModalAsync();
	}

	// The back button: the same as Cancel.
	protected override bool OnBackButtonPressed()
	{
		_ = CloseAsync(new GitHubSignInAnswer(null, false));
		return true;
	}

	// Dismissed some other way: the same as Cancel. Going to GitHub's page in the browser also makes
	// the sheet disappear for a while, but leaves it on the stack: then the wait goes on.
	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		Dispatcher.Dispatch(() =>
		{
			if (Navigation.ModalStack.Contains(this))
				return;
			if (_result.TrySetResult(new GitHubSignInAnswer(null, false)))
				_cancel.Cancel();
		});
	}
}
