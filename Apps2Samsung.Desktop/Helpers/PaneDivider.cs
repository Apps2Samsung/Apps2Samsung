using Apps2Samsung.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using System;

namespace Apps2Samsung.Helpers
{
    /// <summary>
    /// A divider that can be dragged between a grid's first pane and the rest (#1334). The grid has
    /// three columns: the pane, the <see cref="GridSplitter"/> and the rest. The width the user
    /// chose is kept in the settings and comes back at the next start; a double click on the divider
    /// returns to the default. In a window too narrow for the chosen width the pane gives way and
    /// gets it back when the window grows.
    /// </summary>
    internal sealed class PaneDivider
    {
        private readonly Grid _grid;
        private readonly ColumnDefinition _pane;
        private readonly double _fallback, _min, _max, _restMin;
        private readonly Func<double?> _read;
        private readonly Action<double?> _write;
        private bool _fitting;

        /// <summary>Raised whenever the pane's width changed, by a drag or by fitting it.</summary>
        public event Action? WidthChanged;

        /// <summary>The pane's width right now.</summary>
        public double Width => _pane.Width.Value;

        private PaneDivider(Grid grid, GridSplitter splitter, double fallback, double min, double max, double restMin,
            Func<double?> read, Action<double?> write)
        {
            _grid = grid;
            _pane = grid.ColumnDefinitions[0];
            (_fallback, _min, _max, _restMin) = (fallback, min, max, restMin);
            (_read, _write) = (read, write);

            // The splitter itself holds a drag within these.
            _pane.MinWidth = min;
            _pane.MaxWidth = max;
            grid.ColumnDefinitions[2].MinWidth = restMin;

            _pane.PropertyChanged += (_, e) =>
            {
                if (e.Property != ColumnDefinition.WidthProperty)
                    return;
                if (!_fitting)
                    _write(Math.Round(_pane.Width.Value));
                WidthChanged?.Invoke();
            };
            grid.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.BoundsProperty)
                    Fit();
            };
            // The settings file is written when a drag ends, not at every pixel of it.
            splitter.DragCompleted += (_, _) => AppSettings.Default.Save();
            splitter.KeyUp += (_, e) =>
            {
                if (e.Key is Key.Left or Key.Right)
                    AppSettings.Default.Save();
            };
            splitter.DoubleTapped += (_, e) =>
            {
                _write(null);
                Fit();
                AppSettings.Default.Save();
                e.Handled = true;
            };
            Fit();
        }

        public static PaneDivider Attach(Grid grid, GridSplitter splitter, double fallback, double min, double max, double restMin,
            Func<double?> read, Action<double?> write)
            => new(grid, splitter, fallback, min, max, restMin, read, write);

        private void Fit()
        {
            var width = PaneWidths.Fit(_read(), _fallback, _min, _max, _grid.Bounds.Width, _restMin);
            if (Math.Abs(_pane.Width.Value - width) < 0.5)
                return;
            _fitting = true;
            try { _pane.Width = new GridLength(width); }
            finally { _fitting = false; }
        }
    }
}
