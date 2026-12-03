using Microsoft.Maui.Handlers;

namespace Apps2Samsung.Mobile;

/// <summary>
/// Fits the app's forms to the native Material 3 controls (UseMaterial3) on Android. The controls
/// take their colours from the theme (Resources/values/styles.xml); two things in the pages'
/// own field styling don't fit them, and are adjusted here, in one place, instead of in every page.
/// iOS doesn't change.
/// </summary>
internal static class NativeControls
{
    public static void Configure()
    {
        // The pages put each field in a rounded, filled Border of their own (a local "Field" style
        // or inline). A Material one-line field (Entry, SearchBar) draws its own outline, so that's
        // a box in a box: a Border that only wraps one goes plain.
        BorderHandler.Mapper.AppendToMapping("NativeField", (_, view) =>
        {
            if (view is Border { Content: Entry or SearchBar } border)
            {
                border.Stroke = null;
                border.StrokeThickness = 0;
                border.StrokeShape = new Microsoft.Maui.Controls.Shapes.Rectangle(); // no rounded clip on the field's outline
                border.Background = null;
                border.BackgroundColor = null;
                border.Padding = new Thickness(0);
            }
        });

        // A Material Editor or Picker is a plain text box with an underline, not an outlined
        // field, so it stays in the app's own box; only the underline inside that box goes.
        // MAUI's Material 3 handlers are internal and build on the shared view mapper, so the
        // change goes there.
        ViewHandler.ViewMapper.AppendToMapping("NoUnderline", (handler, view) =>
        {
            if (view is IEditor or IPicker && handler.PlatformView is Android.Widget.EditText text)
                text.Background = null;
        });
    }
}
