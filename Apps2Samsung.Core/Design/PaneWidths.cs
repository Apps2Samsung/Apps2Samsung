using System;

namespace Apps2Samsung.Design
{
    /// <summary>
    /// The widths of the desktop window's panes (#1334): the sidebar, the Settings list and the
    /// Settings page, with a divider that can be dragged between each pair. The numbers live here
    /// so the limits, the defaults and the smallest window can be checked against each other.
    /// </summary>
    public static class PaneWidths
    {
        /// <summary>The strip between two panes that takes the drag.</summary>
        public const double Divider = 6;

        /// <summary>The sidebar's width until the user drags it (#1123).</summary>
        public const double SidebarDefault = 232;
        public const double SidebarMin = 200;
        public const double SidebarMax = 360;

        /// <summary>The Settings list's width until the user drags it.</summary>
        public const double SettingsListDefault = 264;
        public const double SettingsListMin = 200;
        public const double SettingsListMax = 420;

        /// <summary>What the Settings page keeps, whatever the two panes before it take. It is the
        /// width the page has at the smallest window with both panes at their default.</summary>
        public const double SettingsPageMin = 272;

        /// <summary>What the part right of the sidebar keeps: the Settings list at its narrowest,
        /// its divider and the page.</summary>
        public const double ContentMin = SettingsListMin + Divider + SettingsPageMin;

        /// <summary>The narrowest window in which every pane still has its minimum.</summary>
        public const double SmallestWindow = SidebarMin + Divider + ContentMin;

        /// <summary>
        /// The width a pane gets: the one the user chose (or <paramref name="fallback"/> without a
        /// choice, or with one that cannot be a width), held between its limits and, in a narrow
        /// window, below what leaves <paramref name="restMin"/> for the rest. The minimum wins when
        /// the window is too small for both.
        /// </summary>
        /// <param name="available">The width pane, divider and rest share; zero or less while
        /// nothing has been laid out yet, and then only the pane's own limits count.</param>
        public static double Fit(double? wanted, double fallback, double min, double max, double available, double restMin)
        {
            var width = wanted is { } w && !double.IsNaN(w) && !double.IsInfinity(w) && w > 0 ? w : fallback;
            var cap = max;
            if (available > 0)
                cap = Math.Min(max, available - Divider - restMin);
            cap = Math.Max(min, cap);
            return Math.Min(Math.Max(width, min), cap);
        }
    }
}
