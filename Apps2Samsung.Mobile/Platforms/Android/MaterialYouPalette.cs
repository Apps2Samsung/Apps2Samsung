using System.Runtime.Versioning;

namespace Apps2Samsung.Mobile;

/// <summary>
/// The phone's Material You palette (Android 12+) mapped onto the design-token names, so every
/// <c>{DynamicResource AccentColor}</c> in the pages follows the user's wallpaper colours instead of
/// the app's own grey and teal. Only the neutral and accent tokens are replaced; status colours
/// (Ok / Warn / Bad), the remote's glass look and the category tiles keep their meaning-bearing values.
/// Android 11 and older have no system palette and keep the tokens.
/// </summary>
[SupportedOSPlatform("android31.0")]
internal static class MaterialYouPalette
{
    // Material 3 colour roles expressed as tonal-palette entries: accent1 = primary,
    // accent2 = secondary, neutral1 = neutral, neutral2 = neutral variant. The suffix is the
    // system resource step (10 = tone 99, 50 = tone 95, 100 = tone 90 ... 900 = tone 10).
    private static readonly (string Token, int Light, int Dark)[] Roles =
    {
        ("Bg",            Android.Resource.Color.SystemNeutral110,  Android.Resource.Color.SystemNeutral1900),
        ("Surface",       Android.Resource.Color.SystemNeutral150,  Android.Resource.Color.SystemNeutral1800),
        ("Surface2",      Android.Resource.Color.SystemNeutral250,  Android.Resource.Color.SystemNeutral2800),
        ("Ink",           Android.Resource.Color.SystemNeutral1900, Android.Resource.Color.SystemNeutral1100),
        ("Muted",         Android.Resource.Color.SystemNeutral2700, Android.Resource.Color.SystemNeutral2200),
        ("Hair",          Android.Resource.Color.SystemNeutral2200, Android.Resource.Color.SystemNeutral2700),
        ("Fill",          Android.Resource.Color.SystemNeutral2100, Android.Resource.Color.SystemNeutral2700),
        ("Accent",        Android.Resource.Color.SystemAccent1600,  Android.Resource.Color.SystemAccent1200),
        ("AccentHover",   Android.Resource.Color.SystemAccent1700,  Android.Resource.Color.SystemAccent1100),
        ("AccentSoft",    Android.Resource.Color.SystemAccent2100,  Android.Resource.Color.SystemAccent2700),
        ("OnAccent",      Android.Resource.Color.SystemAccent10,    Android.Resource.Color.SystemAccent1800),
        ("LedBusy",       Android.Resource.Color.SystemAccent1300,  Android.Resource.Color.SystemAccent1300),
    };

    /// <summary>The token colours to use instead of the design tokens (Android 12+ only).</summary>
    public static IEnumerable<(string Token, Color Color)> Colors(bool dark)
    {
        if (Platform.AppContext is not { } context)
            yield break;

        foreach (var (token, light, darkRes) in Roles)
        {
            var argb = context.Resources!.GetColor(dark ? darkRes : light, context.Theme);
            yield return (token, FromAndroid(argb));
        }

        // Secondary text on the accent: the on-accent colour at 75 %, as the token defines it.
        var onAccent = context.Resources!.GetColor(
            dark ? Android.Resource.Color.SystemAccent1800 : Android.Resource.Color.SystemAccent10, context.Theme);
        yield return ("OnAccentMuted", FromAndroid(onAccent).WithAlpha(0.75f));
    }

    private static Color FromAndroid(int argb)
    {
        var c = new Android.Graphics.Color(argb);
        return Color.FromRgba(c.R, c.G, c.B, c.A);
    }
}
