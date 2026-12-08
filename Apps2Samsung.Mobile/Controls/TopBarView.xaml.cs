using Apps2Samsung.Design;
using Apps2Samsung.Mobile.Localization;
using Apps2Samsung.Mobile.Resources.Styles;

namespace Apps2Samsung.Mobile.Controls;

/// <summary>What the top bar's status dot says.</summary>
public enum TopBarStatus { None, Ok, Warn, Bad, Busy }

/// <summary>The button on the right of the top bar.</summary>
public enum TopBarAction { None, More, Power, Glyph }

/// <summary>
/// The top bar (#755, option C). A page sets <see cref="Title"/>, <see cref="Subtitle"/> and
/// <see cref="Status"/>; <see cref="TvTitle"/> shows the title as the TV pill with the status dot in
/// it, and once <see cref="TvCount"/> is above one the pill gets its ▾ and opens the Switch TV sheet
/// (<see cref="TitleTapped"/>). With a single TV there is nothing to switch to, so no ▾ and no tap. <see cref="BackText"/> turns the left side into Back (popping the
/// page unless <see cref="BackTapped"/> is handled), <see cref="ShowLogo"/> puts the app logo there.
/// </summary>
public partial class TopBarView : ContentView
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(
		nameof(Title), typeof(string), typeof(TopBarView), string.Empty, propertyChanged: Rerender);
	public static readonly BindableProperty SubtitleProperty = BindableProperty.Create(
		nameof(Subtitle), typeof(string), typeof(TopBarView), string.Empty, propertyChanged: Rerender);
	public static readonly BindableProperty StatusProperty = BindableProperty.Create(
		nameof(Status), typeof(TopBarStatus), typeof(TopBarView), TopBarStatus.None, propertyChanged: Rerender);
	public static readonly BindableProperty TvTitleProperty = BindableProperty.Create(
		nameof(TvTitle), typeof(bool), typeof(TopBarView), false, propertyChanged: Rerender);
	public static readonly BindableProperty TvCountProperty = BindableProperty.Create(
		nameof(TvCount), typeof(int), typeof(TopBarView), 0, propertyChanged: Rerender);
	public static readonly BindableProperty ShowLogoProperty = BindableProperty.Create(
		nameof(ShowLogo), typeof(bool), typeof(TopBarView), false, propertyChanged: Rerender);
	public static readonly BindableProperty BackTextProperty = BindableProperty.Create(
		nameof(BackText), typeof(string), typeof(TopBarView), string.Empty, propertyChanged: Rerender);
	public static readonly BindableProperty GlyphProperty = BindableProperty.Create(
		nameof(Glyph), typeof(string), typeof(TopBarView), string.Empty, propertyChanged: Rerender);
	public static readonly BindableProperty ActionProperty = BindableProperty.Create(
		nameof(Action), typeof(TopBarAction), typeof(TopBarView), TopBarAction.None, propertyChanged: Rerender);

	public TopBarView()
	{
		InitializeComponent();
		if (DesignTheme.SystemLook)
			UseMaterialTopBar();
		Render();
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
	public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
	public TopBarStatus Status { get => (TopBarStatus)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
	public bool TvTitle { get => (bool)GetValue(TvTitleProperty); set => SetValue(TvTitleProperty, value); }
	/// <summary>How many TVs the scan found; above one the TV pill switches between them.</summary>
	public int TvCount { get => (int)GetValue(TvCountProperty); set => SetValue(TvCountProperty, value); }
	private bool CanSwitch => TvTitle && TvCount > 1;
	public bool ShowLogo { get => (bool)GetValue(ShowLogoProperty); set => SetValue(ShowLogoProperty, value); }
	public string BackText { get => (string)GetValue(BackTextProperty); set => SetValue(BackTextProperty, value); }
	public TopBarAction Action { get => (TopBarAction)GetValue(ActionProperty); set => SetValue(ActionProperty, value); }
	public static readonly BindableProperty GlyphDescriptionProperty = BindableProperty.Create(
		nameof(GlyphDescription), typeof(string), typeof(TopBarView), string.Empty, propertyChanged: Rerender);

	/// <summary>What the glyph button does, for a screen reader: a ⟳ or 📤 alone has no name (#1127).</summary>
	public string GlyphDescription { get => (string)GetValue(GlyphDescriptionProperty); set => SetValue(GlyphDescriptionProperty, value); }

	/// <summary>The text of the button on the right when <see cref="Action"/> is Glyph (⟳, 📤).</summary>
	public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

	/// <summary>The TV pill was tapped while there is another TV to switch to: open the Switch TV sheet.</summary>
	public event EventHandler? TitleTapped;
	public event EventHandler? MoreTapped;
	public event EventHandler? PowerTapped;
	public event EventHandler? GlyphTapped;
	/// <summary>Back was tapped. Without a handler the page is popped.</summary>
	public event EventHandler? BackTapped;

	/// <summary>Shows the TV the way the TV card does: its name, the status line and the LED colour.</summary>
	public void ShowTv(TvCardState state)
	{
		Title = state.Name;
		Subtitle = state.Message;
		Status = state.Led switch
		{
			TvLed.Ok => TopBarStatus.Ok,
			TvLed.Warn => TopBarStatus.Warn,
			TvLed.Bad => TopBarStatus.Bad,
			TvLed.Busy => TopBarStatus.Busy,
			_ => TopBarStatus.None,
		};
	}

	// System look ("Use system theme" on Android): a Material 3 top app bar, the back arrow without a label and the page title on the
	// left, instead of the iOS "‹ Settings" with a centred title. The TV pill stays centred.
	private void UseMaterialTopBar()
	{
		BackGlyph.Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter()
			.ConvertFromInvariantString("M20,12 L4,12 M11,5 L4,12 L11,19")!;
		BackGlyph.WidthRequest = BackGlyph.HeightRequest = 24;
		BackGlyph.Aspect = Stretch.Uniform;
		BackGlyph.StrokeThickness = 2;
		BackGlyph.SetDynamicResource(Microsoft.Maui.Controls.Shapes.Shape.StrokeProperty, "InkBrush");
		BackLabel.IsVisible = false;
		BackButton.Padding = new Thickness(8, 12, 12, 12);
		TitleLabel.HorizontalTextAlignment = TextAlignment.Start;
		TitleLabel.HorizontalOptions = LayoutOptions.Start;
		// The column holding the title is centred too; let it fill, the TV pill centres itself.
		if (TitleLabel.Parent is View titleColumn)
			titleColumn.HorizontalOptions = LayoutOptions.Fill;
		TitleLabel.Margin = new Thickness(8, 0, 0, 0);
		TitleLabel.FontSize = 22;
		TitleLabel.FontAttributes = FontAttributes.None;
	}

	private static void Rerender(BindableObject bindable, object oldValue, object newValue) => ((TopBarView)bindable).Render();

	private void Render()
	{
		// XAML sets properties before InitializeComponent has run on some paths; nothing to draw yet.
		if (TitleLabel is null)
			return;

		var hasBack = !string.IsNullOrEmpty(BackText);
		BackButton.IsVisible = hasBack;
		BackLabel.Text = BackText;
		Logo.IsVisible = ShowLogo && !hasBack;

		// A page title is plain text; the TV sits in the pill, which carries the status itself so the
		// line under it is just text.
		TitleLabel.IsVisible = !TvTitle;
		TitleLabel.Text = Title;
		TvPill.IsVisible = TvTitle;
		PillLabel.Text = Title;
		PickerChevron.IsVisible = CanSwitch;

		var busy = Status == TopBarStatus.Busy;
		var dot = Status is TopBarStatus.Ok or TopBarStatus.Warn or TopBarStatus.Bad;
		var dotBrush = dot
			? new SolidColorBrush(DesignTheme.ColorOf(Status switch
			{
				TopBarStatus.Ok => "Ok",
				TopBarStatus.Warn => "Warn",
				_ => "Bad",
			}))
			: null;
		PillSpinner.IsVisible = PillSpinner.IsRunning = TvTitle && busy;
		PillDot.IsVisible = TvTitle && dot;
		SubSpinner.IsVisible = SubSpinner.IsRunning = !TvTitle && busy;
		SubDot.IsVisible = !TvTitle && dot;
		if (dotBrush is not null)
			PillDot.Fill = SubDot.Fill = dotBrush;

		SubLabel.Text = CanSwitch && !busy
			? $"{Subtitle} · {string.Format(L10n.Get("lblTvsFoundTapToSwitch"), TvCount)}"
			: Subtitle;
		SubRow.IsVisible = !string.IsNullOrEmpty(SubLabel.Text);

		MoreButton.IsVisible = Action == TopBarAction.More;
		PowerButton.IsVisible = Action == TopBarAction.Power;
		GlyphButton.IsVisible = Action == TopBarAction.Glyph;
		GlyphButton.Text = Glyph;
		if (!string.IsNullOrEmpty(GlyphDescription))
			SemanticProperties.SetDescription(GlyphButton, GlyphDescription);
	}

	private void OnTitleTapped(object? sender, TappedEventArgs e)
	{
		if (CanSwitch)
			TitleTapped?.Invoke(this, EventArgs.Empty);
	}

	private void OnMoreTapped(object? sender, TappedEventArgs e) => MoreTapped?.Invoke(this, EventArgs.Empty);

	private void OnPowerTapped(object? sender, TappedEventArgs e) => PowerTapped?.Invoke(this, EventArgs.Empty);

	private void OnGlyphClicked(object? sender, EventArgs e) => GlyphTapped?.Invoke(this, EventArgs.Empty);

	private async void OnBackTapped(object? sender, TappedEventArgs e)
	{
		if (BackTapped is not null)
		{
			BackTapped.Invoke(this, EventArgs.Empty);
			return;
		}
		if (Navigation.NavigationStack.Count > 1)
			await Navigation.PopAsync();
	}
}
