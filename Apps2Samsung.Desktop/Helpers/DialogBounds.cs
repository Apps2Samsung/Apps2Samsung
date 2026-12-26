using System;
using Avalonia;
using Avalonia.Controls;

namespace Apps2Samsung.Helpers
{
    /// <summary>Keeps a sheet that sizes itself to its content inside the screen it is on (#1272).</summary>
    public static class DialogBounds
    {
        /// <summary>
        /// A sheet that grows after it opened (a preview that arrives late, a long description) grows
        /// downward from where it was centered, so its bottom could end below the screen: nothing to
        /// scroll, since the window itself had room, and the buttons out of reach. This caps the
        /// height at what the screen's working area holds and moves the window up when its bottom
        /// would pass the edge; the content's own scroll viewer takes the rest.
        /// </summary>
        public static void KeepOnScreen(this Window window)
        {
            var designMaxHeight = window.MaxHeight;
            void Fit()
            {
                var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
                if (screen is null || screen.Scaling <= 0)
                    return;
                var area = screen.WorkingArea;
                var scale = screen.Scaling;
                var chrome = Math.Max(0, (window.FrameSize?.Height ?? window.ClientSize.Height) - window.ClientSize.Height);

                var maxHeight = Math.Min(designMaxHeight, Math.Floor(area.Height / scale - chrome));
                if (maxHeight > 0 && Math.Abs(window.MaxHeight - maxHeight) > 0.5)
                    window.MaxHeight = maxHeight;

                var height = (int)Math.Ceiling((Math.Min(window.ClientSize.Height, maxHeight) + chrome) * scale);
                var top = Math.Max(area.Y, Math.Min(window.Position.Y, area.Bottom - height));
                if (top != window.Position.Y)
                    window.Position = new PixelPoint(window.Position.X, top);
            }

            window.Opened += (_, _) => Fit();
            window.SizeChanged += (_, _) => Fit();
        }
    }
}
