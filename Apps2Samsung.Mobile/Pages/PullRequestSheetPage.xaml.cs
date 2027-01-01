using Apps2Samsung.Catalog;
using Apps2Samsung.Mobile.Localization;

namespace Apps2Samsung.Mobile.Pages;

/// <summary>
/// The build of a pull request, before anything is fetched (#1192): repository, pull request,
/// author and build, with the warning that it is unreviewed code and replaces the app on the TV.
/// The answer is true when the user wants it installed.
/// </summary>
public partial class PullRequestSheetPage : ContentPage
{
	private readonly TaskCompletionSource<bool> _result = new();

	public PullRequestSheetPage(PullRequestBuild build, PullRequestArtifact artifact)
	{
		InitializeComponent();

		AddRow("lblPrBuildRepository", build.PullRequest.Repo, first: true);
		AddRow("lblPrBuildPullRequest", $"#{build.PullRequest.Number} {build.Title}".Trim());
		AddRow("lblPrBuildAuthor", build.Author ?? "?");
		AddRow("lblPrBuildCommit", build.BuiltAt is { } at ? $"{build.ShortSha}, {at.LocalDateTime:g}" : build.ShortSha ?? "?");
		AddRow("lblPrBuildFileName", artifact.Name);
		Warning.Text = L10n.Get(build.State == "merged" ? "lblPrBuildWarningMerged" : "lblPrBuildWarning");
	}

	/// <summary>Opens the sheet and waits for its answer.</summary>
	public static async Task<bool> AskAsync(INavigation navigation, PullRequestBuild build, PullRequestArtifact artifact)
	{
		var sheet = new PullRequestSheetPage(build, artifact);
		await navigation.PushModalAsync(sheet);
		return await sheet._result.Task;
	}

	private void AddRow(string labelKey, string value, bool first = false)
	{
		if (!first)
			Rows.Add(new BoxView { HeightRequest = 1, Margin = new Thickness(14, 0, 0, 0), Color = Apps2Samsung.Mobile.Resources.Styles.DesignTheme.ColorOf("Hair") });
		var row = new Grid
		{
			ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
			ColumnSpacing = 12, Padding = new Thickness(14, 12),
		};
		row.Add(new Label
		{
			Text = L10n.Get(labelKey), FontSize = 15,
			TextColor = Apps2Samsung.Mobile.Resources.Styles.DesignTheme.ColorOf("Muted"),
		}, 0, 0);
		row.Add(new Label
		{
			Text = value, FontSize = 15, HorizontalTextAlignment = TextAlignment.End,
			LineBreakMode = LineBreakMode.WordWrap,
		}, 1, 0);
		Rows.Add(row);
	}

	private async void OnInstallClicked(object? sender, EventArgs e)
	{
		_result.TrySetResult(true);
		await Navigation.PopModalAsync();
	}

	private async void OnCancelClicked(object? sender, EventArgs e)
	{
		_result.TrySetResult(false);
		await Navigation.PopModalAsync();
	}

	// Swiped away or closed with the back button: the same as Cancel.
	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_result.TrySetResult(false);
	}
}
