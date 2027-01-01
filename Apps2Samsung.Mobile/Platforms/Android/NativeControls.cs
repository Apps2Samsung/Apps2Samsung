using Apps2Samsung.Mobile.Resources.Styles;
using Microsoft.Maui.Handlers;

namespace Apps2Samsung.Mobile;

/// <summary>
/// Fits the app's forms to the native Material 3 controls (UseMaterial3) on Android. The controls
/// take their colours from the theme (Resources/values/styles.xml); two things in the pages'
/// own field styling don't fit them, and are adjusted here, in one place, instead of in every page.
/// iOS doesn't change. With "Use system theme" on, lists also take the Material 3 style
/// (<see cref="DesignTheme.SystemLook"/>).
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
            else if (view is Border { Content: Editor or Picker } box)
            {
                // A Material Editor or Picker is a plain text box with an underline, not an
                // outlined field, so it keeps the app's box, drawn like the one-line fields' outline
                // so a form's fields match.
                box.Background = null;
                box.BackgroundColor = null;
                box.StrokeThickness = 1;
                box.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 };
                box.SetDynamicResource(Border.StrokeProperty, "MutedBrush");
            }
        });

        // ...and the underline inside that box goes. A Picker on its own (no box) keeps its
        // underline, the only sign it can be tapped. MAUI's Material 3 handlers are internal and
        // build on the shared view mapper, so the change goes there.
        ViewHandler.ViewMapper.AppendToMapping("NoUnderline", (handler, view) =>
        {
            if (view is (IEditor or IPicker) and Element { Parent: Border }
                && handler.PlatformView is Android.Widget.EditText text)
                text.Background = null;
        });

        // System look: Material 3 lists don't draw a hairline between rows or an iOS disclosure
        // chevron (">") on a row that opens a page. Both are drawn the same way everywhere: a
        // 1-high BoxView, and a Path with the chevron's data, so hide those two shapes wherever
        // they are. Read when a view is built; switching the look recreates the activity.
        ShapeViewHandler.Mapper.AppendToMapping("NativeLists", (_, view) =>
        {
            if (!DesignTheme.SystemLook)
                return;
            if (view is BoxView { HeightRequest: 1 } divider)
                divider.IsVisible = false;
            else if (view is Microsoft.Maui.Controls.Shapes.Path { Data: Microsoft.Maui.Controls.Shapes.PathGeometry geometry } path
                     && IsChevron(geometry))
                path.IsVisible = false;
        });
    }

    // "M1,1 L7,6.5 L1,12", the row chevron every list uses.
    private static bool IsChevron(Microsoft.Maui.Controls.Shapes.PathGeometry geometry)
    {
        if (geometry.Figures.Count != 1)
            return false;
        var figure = geometry.Figures[0];
        var points = new List<Point> { figure.StartPoint };
        foreach (var segment in figure.Segments)
        {
            if (segment is Microsoft.Maui.Controls.Shapes.LineSegment line)
                points.Add(line.Point);
            else if (segment is Microsoft.Maui.Controls.Shapes.PolyLineSegment poly)
                points.AddRange(poly.Points);
            else
                return false;
        }
        return points.Count == 3 && points[0] == new Point(1, 1) && points[1] == new Point(7, 6.5) && points[2] == new Point(1, 12);
    }
}
