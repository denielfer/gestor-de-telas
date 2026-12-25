using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace TelaPortatil;

/// <summary>
/// Sizes of the Alt+Tab cards, taken from the Windows 11 switcher (measured at 100%): thumbnails 240 tall, as wide as
/// the window's shape, 14 apart, wrapping into centered rows. With many windows the thumbnails shrink until the rows
/// fit, down to a floor where the list scrolls instead.
/// </summary>
internal static class RecentLayout
{
    internal const double MaxThumbHeight = 240;
    internal const double MinThumbHeight = 120;
    internal const double CardPadding = 6;
    internal const double HeaderHeight = 34;
    internal const double Gap = 14;
    internal const double MinAspect = 0.6, MaxAspect = 2.6, DefaultAspect = 1.6;

    internal static double ClampAspect(double? aspect) =>
        aspect is double a && double.IsFinite(a) && a > 0 ? Math.Clamp(a, MinAspect, MaxAspect) : DefaultAspect;

    internal static double CardWidth(double aspect, double thumbHeight) => ClampAspect(aspect) * thumbHeight + CardPadding * 2;

    internal static double CardHeight(double thumbHeight) => thumbHeight + HeaderHeight + CardPadding * 2;

    /// <summary>Largest thumbnail height (in 8 px steps) whose wrapped rows fit the space; the floor when none does.</summary>
    internal static double ThumbHeight(IReadOnlyList<double> aspects, double maxWidth, double maxHeight)
    {
        for (double height = MaxThumbHeight; height > MinThumbHeight; height -= 8)
        {
            int rows = Rows(aspects, height, maxWidth);
            // Each card carries Gap / 2 margin on every side, so a row is CardHeight + Gap tall.
            if (rows * (CardHeight(height) + Gap) <= maxHeight) return height;
        }
        return MinThumbHeight;
    }

    internal static int Rows(IReadOnlyList<double> aspects, double thumbHeight, double maxWidth)
    {
        int rows = aspects.Count == 0 ? 0 : 1;
        double used = 0;
        foreach (double aspect in aspects)
        {
            double width = CardWidth(aspect, thumbHeight) + Gap;
            if (used > 0 && used + width > maxWidth)
            {
                rows++;
                used = 0;
            }
            used += width;
        }
        return Math.Max(rows, 1);
    }
}

/// <summary>Wraps children into rows like a WrapPanel, but centers each row, as the Windows Alt+Tab does.</summary>
public sealed class CenteredWrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        double rowWidth = 0, rowHeight = 0, width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (rowWidth > 0 && rowWidth + size.Width > maxWidth)
            {
                width = Math.Max(width, rowWidth);
                height += rowHeight;
                rowWidth = rowHeight = 0;
            }
            rowWidth += size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        return new Size(Math.Max(width, rowWidth), height + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var row = new List<UIElement>();
        double rowWidth = 0, rowHeight = 0, y = 0;
        void Flush()
        {
            double x = Math.Max(0, (finalSize.Width - rowWidth) / 2);
            foreach (var child in row)
            {
                child.Arrange(new Rect(x, y, child.DesiredSize.Width, rowHeight));
                x += child.DesiredSize.Width;
            }
            y += rowHeight;
            row.Clear();
            rowWidth = rowHeight = 0;
        }
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            if (row.Count > 0 && rowWidth + size.Width > finalSize.Width) Flush();
            row.Add(child);
            rowWidth += size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        if (row.Count > 0) Flush();
        return finalSize;
    }
}
