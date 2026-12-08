using System;
using Avalonia;
using Avalonia.Controls;

namespace Apps2Samsung.Views.Controls
{
    /// <summary>
    /// Lays its children out in equal-width columns, left to right, where every row is only as tall
    /// as its own tallest child. A <c>UniformGrid</c> gives every cell the height of the tallest
    /// child of the whole grid, so one expanded catalog group pushed all the others far apart (#1222).
    /// </summary>
    public sealed class RowGridPanel : Panel
    {
        public static readonly StyledProperty<int> ColumnsProperty =
            AvaloniaProperty.Register<RowGridPanel, int>(nameof(Columns), 1);

        static RowGridPanel()
        {
            AffectsMeasure<RowGridPanel>(ColumnsProperty);
        }

        /// <summary>How many children sit side by side; anything below one counts as one.</summary>
        public int Columns
        {
            get => GetValue(ColumnsProperty);
            set => SetValue(ColumnsProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var columns = Math.Max(1, Columns);
            var bounded = !double.IsInfinity(availableSize.Width);
            var cell = new Size(bounded ? availableSize.Width / columns : double.PositiveInfinity, double.PositiveInfinity);

            double widest = 0, height = 0, rowHeight = 0;
            var column = 0;
            foreach (var child in Children)
            {
                if (!child.IsVisible)
                    continue;
                child.Measure(cell);
                widest = Math.Max(widest, child.DesiredSize.Width);
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                if (++column == columns)
                {
                    height += rowHeight;
                    rowHeight = 0;
                    column = 0;
                }
            }
            height += rowHeight;
            return new Size(bounded ? availableSize.Width : widest * columns, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var columns = Math.Max(1, Columns);
            var width = finalSize.Width / columns;
            var visible = new System.Collections.Generic.List<Control>(Children.Count);
            foreach (var child in Children)
            {
                if (child.IsVisible)
                    visible.Add(child);
            }

            double y = 0;
            for (var start = 0; start < visible.Count; start += columns)
            {
                var end = Math.Min(start + columns, visible.Count);
                double rowHeight = 0;
                for (var i = start; i < end; i++)
                    rowHeight = Math.Max(rowHeight, visible[i].DesiredSize.Height);
                for (var i = start; i < end; i++)
                    visible[i].Arrange(new Rect((i - start) * width, y, width, rowHeight));
                y += rowHeight;
            }
            return new Size(finalSize.Width, Math.Max(y, finalSize.Height));
        }
    }
}
