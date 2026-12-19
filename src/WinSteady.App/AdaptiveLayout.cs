using System.Windows;
using System.Windows.Controls;

namespace WinSteady.App;

// Reflows complete controls when the available width changes, without recreating them or losing focus.
internal sealed class AdaptiveLayout : Panel
{
    internal double MinimumColumn { get; init; } = 280;
    internal double Gap { get; init; } = 14;
    internal int MaximumColumns { get; init; } = 2;
    internal double FirstColumnRatio { get; init; } = 0.5;

    int Columns(double width)
    {
        int count = Math.Max(1, Math.Min(Math.Min(MaximumColumns, InternalChildren.Count),
            (int)Math.Floor((width + Gap) / (MinimumColumn + Gap))));
        return count == 2 && (width - Gap) * Math.Min(FirstColumnRatio, 1 - FirstColumnRatio) < MinimumColumn ? 1 : count;
    }

    double ColumnWidth(double width, int columns, int column)
    {
        if (columns == 2 && FirstColumnRatio != 0.5)
            return (width - Gap) * (column == 0 ? FirstColumnRatio : 1 - FirstColumnRatio);
        return (width - (columns - 1) * Gap) / columns;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : MinimumColumn * MaximumColumns + Gap * (MaximumColumns - 1);
        return new Size(width, Layout(width, arrange: false));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, arrange: true);
        return finalSize;
    }

    double Layout(double width, bool arrange)
    {
        int columns = Columns(width);
        double top = 0;
        for (int first = 0; first < InternalChildren.Count; first += columns)
        {
            int count = Math.Min(columns, InternalChildren.Count - first);
            double height = 0;
            for (int column = 0; column < count; column++)
            {
                var child = InternalChildren[first + column];
                if (!arrange) child.Measure(new Size(ColumnWidth(width, columns, column), double.PositiveInfinity));
                height = Math.Max(height, child.DesiredSize.Height);
            }
            if (arrange)
            {
                double left = 0;
                for (int column = 0; column < count; column++)
                {
                    double cell = ColumnWidth(width, columns, column);
                    InternalChildren[first + column].Arrange(new Rect(left, top, cell, height));
                    left += cell + Gap;
                }
            }
            top += height + Gap;
        }
        return Math.Max(0, top - Gap);
    }
}

// Let labels wrap around the editor's actual width, then move the whole editor below the label when space runs out.
internal sealed class DetailRow : Panel
{
    internal double MinimumLabelWidth { get; init; } = 144;
    internal bool AlignStackedStart { get; init; }
    const double HorizontalGap = 12;
    const double VerticalGap = 5;

    bool Stacked(double width) => width < MinimumLabelWidth + HorizontalGap + InternalChildren[1].DesiredSize.Width;

    protected override Size MeasureOverride(Size availableSize)
    {
        var label = InternalChildren[0];
        var editor = InternalChildren[1];
        editor.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        bool stack = Stacked(availableSize.Width);
        label.Measure(new Size(stack ? availableSize.Width : availableSize.Width - HorizontalGap - editor.DesiredSize.Width, double.PositiveInfinity));
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : label.DesiredSize.Width + HorizontalGap + editor.DesiredSize.Width;
        double height = stack ? label.DesiredSize.Height + VerticalGap + editor.DesiredSize.Height
            : Math.Max(label.DesiredSize.Height, editor.DesiredSize.Height);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var label = InternalChildren[0];
        var editor = InternalChildren[1];
        double editorWidth = Math.Min(finalSize.Width, editor.DesiredSize.Width);
        double right = finalSize.Width - editorWidth;
        if (Stacked(finalSize.Width))
        {
            label.Arrange(new Rect(0, 0, finalSize.Width, label.DesiredSize.Height));
            editor.Arrange(new Rect(AlignStackedStart ? 0 : right, label.DesiredSize.Height + VerticalGap, editorWidth, editor.DesiredSize.Height));
        }
        else
        {
            label.Arrange(new Rect(0, (finalSize.Height - label.DesiredSize.Height) / 2, right - HorizontalGap, label.DesiredSize.Height));
            editor.Arrange(new Rect(right, (finalSize.Height - editor.DesiredSize.Height) / 2, editorWidth, editor.DesiredSize.Height));
        }
        return finalSize;
    }
}
