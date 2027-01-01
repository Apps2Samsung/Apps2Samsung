using Apps2Samsung.Design;
using Apps2Samsung.Mobile.Services;

namespace Apps2Samsung.Mobile.Resources.Styles;

/// <summary>
/// Fills the application's resources from <see cref="DesignTokens"/> (Core), so the values live once
/// and this head can't drift from desktop. Every colour token becomes <c>{Name}Color</c> and
/// <c>{Name}Brush</c> for the theme in effect, and is written again when the OS theme flips, so
/// <c>{DynamicResource AccentColor}</c> in a page follows light / dark without an AppThemeBinding.
/// Radii, sizes and the type ramp are registered once as doubles.
/// <para>
/// Android has a second look, "Use system theme" (#1210, off by default): the phone's Material You
/// colours, its font and Material 3 shapes. Everything that differs between the two looks is a
/// resource written here (colours, sizes, styles), so the pages and Styles.xaml name one resource
/// and don't need to know which look is on.
/// </para>
/// </summary>
public static class DesignTheme
{
    private static bool _systemLook;

    /// <summary>Android with "Use system theme" on: the phone's colours, font and Material 3 look.</summary>
    public static bool SystemLook => _systemLook;

    /// <summary>Switches the system look on or off and saves it. The colours change at once; the
    /// font, the native control colours and the list and top-bar shapes are set when a view is
    /// built, so the activity is recreated to build them again.</summary>
    public static void SetSystemLook(bool on)
    {
        MobileSettings.UseSystemTheme = on;
        if (_systemLook == (on && OperatingSystem.IsAndroid()))
            return;
        _systemLook = on && OperatingSystem.IsAndroid();
        if (Application.Current is { } app)
            Fill(app);
#if ANDROID
        Platform.CurrentActivity?.Recreate();
#endif
    }

    public static void Apply(Application app)
    {
        _systemLook = OperatingSystem.IsAndroid() && MobileSettings.UseSystemTheme;

        foreach (var (name, value) in DesignTokens.Radius.All)
            app.Resources["Radius" + name] = value;
        foreach (var (name, value) in DesignTokens.Size.All)
            app.Resources["Size" + name] = value;
        foreach (var (name, value) in DesignTokens.Type.All)
            app.Resources["Font" + name] = value;

        Fill(app);
        app.RequestedThemeChanged += (_, _) => Fill(app);
    }

    // The theme the platform reported itself, ahead of app.RequestedTheme. iOS sets it from the
    // window scene (see Platforms/iOS/SceneDelegate.cs): MAUI reads the theme there from
    // UIScreen.MainScreen, which under the UIScene life cycle does not follow dark mode.
    private static AppTheme? _platformTheme;

    /// <summary>Called by a head that knows the theme better than <see cref="Application.RequestedTheme"/>;
    /// writes the colours again when it changed.</summary>
    public static void SetPlatformTheme(AppTheme theme)
    {
        if (theme == AppTheme.Unspecified || theme == _platformTheme)
            return;
        _platformTheme = theme;
        if (Application.Current is { } app)
            Fill(app);
    }

    private static void Fill(Application app)
    {
        var dark = (_platformTheme ?? app.RequestedTheme) == AppTheme.Dark;
        foreach (var (name, token) in DesignTokens.Colors.All)
        {
            var color = Microsoft.Maui.Graphics.Color.FromArgb(dark ? token.Dark : token.Light);
            app.Resources[name + "Color"] = color;
            app.Resources[name + "Brush"] = new SolidColorBrush(color);
        }
#if ANDROID
        // System look, Android 12+: the phone's Material You colours replace the app's own palette.
        if (_systemLook && OperatingSystem.IsAndroidVersionAtLeast(31))
            foreach (var (name, color) in MaterialYouPalette.Colors(dark))
            {
                app.Resources[name + "Color"] = color;
                app.Resources[name + "Brush"] = new SolidColorBrush(color);
            }
#endif
        var system = _systemLook;
        // Roles that follow Material 3 in the system look: section headers in the primary colour,
        // icon buttons (close,
        // favourite, reload) and quiet badges with no fill, a screen-filling list flush on the page.
        Alias(app, "GroupTitle", system ? "Accent" : "Muted");
        Alias(app, "IconButtonFill", system ? null : "Fill");
        Alias(app, "ListCard", system ? null : "Surface");
        // Switches: the app's ok-green with a white knob, or Material 3's primary track with an
        // on-primary knob (a white knob vanishes on the light primary of the dark palette).
        Alias(app, "SwitchOn", system ? "Accent" : "Ok");
        if (system)
        {
            Alias(app, "SwitchThumbOn", "OnAccent");
            Alias(app, "SwitchThumbOff", "Muted");
        }
        else
        {
            app.Resources["SwitchThumbOnColor"] = Colors.White;
            app.Resources["SwitchThumbOffColor"] = Colors.White;
        }

        // Sizes and shapes: Material 3 (system look) or the app's own.
        app.Resources["ButtonCornerRadius"] = system ? 22 : 6;
        app.Resources["LargeButtonCornerRadius"] = system ? 25 : 12;
        app.Resources["GroupTitleFontSize"] = system ? 14d : 15d;
        app.Resources["RowHintFontSize"] = system ? 14d : 12d;
        app.Resources["OptionTitleFontSize"] = system ? 16d : 13d;
        app.Resources["BadgeFontAttributes"] = system ? FontAttributes.None : FontAttributes.Bold;
        app.Resources["OptionRowMargin"] = system ? new Thickness(0, 4, 0, 0) : new Thickness(4, 4, 4, 0);
        app.Resources["ListCardMargin"] = system ? new Thickness(0, 4, 0, 0) : new Thickness(16, 4, 16, 0);
        app.Resources["SegmentHeight"] = system ? 40d : 36d;
        app.Resources["SegmentCornerRadius"] = system ? 0 : 7;
        app.Resources["SegmentSpacing"] = system ? 0d : 2d;
        if (app.Resources.TryGetValue(system ? "SegmentBarSystem" : "SegmentBarApp", out var segmentBar))
            app.Resources["SegmentBar"] = segmentBar;
    }

    private static void Alias(Application app, string name, string? token)
    {
        var color = token is not null && app.Resources.TryGetValue(token + "Color", out var value) && value is Color c
            ? c
            : Colors.Transparent;
        app.Resources[name + "Color"] = color;
        app.Resources[name + "Brush"] = new SolidColorBrush(color);
    }

    /// <summary>The fill of one segment of a segmented control: the chosen one on the surface colour,
    /// or in the system look (Material 3 segmented buttons) on the secondary container.</summary>
    public static Color SegmentFill(bool selected)
        => !selected ? Colors.Transparent : ColorOf(_systemLook ? "AccentSoft" : "Surface");

    /// <summary>The colour for a token in the theme in effect, for code that paints without a
    /// page to bind in. Resolved on every call so a theme switch is picked up.</summary>
    public static Color ColorOf(string token)
    {
        if (Application.Current?.Resources.TryGetValue(token + "Color", out var value) == true
            && value is Color color)
            return color;
        return Microsoft.Maui.Graphics.Color.FromArgb(DesignTokens.Colors.All[token].Light);
    }

    /// <summary>The letter tile's colour for an app: the catalog's category colour, else the built-in token (#1054).</summary>
    public static Color TileColor(string? category, string? name)
        => Microsoft.Maui.Graphics.Color.FromArgb(AppTiles.Color(category, name).Light);
}
