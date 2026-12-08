using Android.Graphics;
using Apps2Samsung.Mobile.Resources.Styles;
using Microsoft.Maui;
using Font = Microsoft.Maui.Font;

namespace Apps2Samsung.Mobile;

/// <summary>
/// Draws the app's text in the phone's own font (Roboto, Google Sans, One UI's font...) instead of
/// the bundled Open Sans. The pages and styles name "OpenSansRegular" / "OpenSansSemibold" in many
/// places (XAML and code); this maps those two names to the system sans-serif and its medium
/// weight, which is what Material 3 uses for labels and buttons. Every other font goes to MAUI's
/// own manager unchanged. Only with "Use system theme" on (<see cref="DesignTheme.SystemLook"/>);
/// off, every font goes to MAUI's manager.
/// </summary>
internal sealed class SystemFontManager : IFontManager
{
    private readonly IFontManager _inner;
    private readonly Dictionary<(string, FontWeight, FontSlant), Typeface> _cache = new();

    public SystemFontManager(IFontManager inner) => _inner = inner;

    public Typeface DefaultTypeface => _inner.DefaultTypeface;

    public double DefaultFontSize => _inner.DefaultFontSize;

    public FontSize GetFontSize(Font font, float defaultFontSize = 0) => _inner.GetFontSize(font, defaultFontSize);

    public Typeface? GetTypeface(Font font)
    {
        if (!DesignTheme.SystemLook)
            return _inner.GetTypeface(font);

        var family = font.Family switch
        {
            "OpenSansRegular" or "OpenSans" => "sans-serif",
            "OpenSansSemibold" => "sans-serif-medium",
            _ => null,
        };
        if (family is null)
            return _inner.GetTypeface(font);

        var key = (family, font.Weight, font.Slant);
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            var style = font.Weight >= FontWeight.Bold
                ? (font.Slant == FontSlant.Default ? TypefaceStyle.Bold : TypefaceStyle.BoldItalic)
                : (font.Slant == FontSlant.Default ? TypefaceStyle.Normal : TypefaceStyle.Italic);
            var typeface = Typeface.Create(family, style) ?? _inner.DefaultTypeface;
            _cache[key] = typeface;
            return typeface;
        }
    }
}
