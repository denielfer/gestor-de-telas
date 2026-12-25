using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ControleTelas;

// Retain the visual tree between edits. Dragging changes only a render transform,
// without rebuilding labels, brushes, event handlers or the canvas layout.
internal sealed class DisplayMap(Canvas canvas, Action<MonitorAdjustment, MouseButtonEventArgs> select)
{
    private sealed record Tile(Border Border, TextBlock Details, TranslateTransform Position);
    private readonly Dictionary<MonitorAdjustment, Tile> tiles = new();
    private IReadOnlyList<MonitorAdjustment>? models;
    private static readonly SolidColorBrush SelectedBackground = FrozenBrush(47, 103, 177);
    private static readonly SolidColorBrush Background = FrozenBrush(39, 57, 81);
    private static readonly SolidColorBrush SelectedBorder = FrozenBrush(134, 193, 255);
    private static readonly SolidColorBrush Border = FrozenBrush(80, 104, 135);

    internal void Update(IReadOnlyList<MonitorAdjustment> edits, MonitorAdjustment? selected,
        double scale, double originX, double originY)
    {
        if (!ReferenceEquals(models, edits))
        {
            canvas.Children.Clear();
            tiles.Clear();
            models = edits;
        }
        foreach (var edit in edits)
        {
            if (!tiles.TryGetValue(edit, out var tile))
            {
                var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                label.Children.Add(new TextBlock { Text = edit.Monitor.GdiName, FontWeight = FontWeights.SemiBold,
                    FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center });
                var details = new TextBlock { FontSize = 11, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                label.Children.Add(details);
                var position = new TranslateTransform();
                var border = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5),
                    Child = label, Cursor = Cursors.SizeAll, ClipToBounds = true, RenderTransform = position };
                border.MouseLeftButtonDown += (_, e) => select(edit, e);
                tile = new(border, details, position);
                tiles.Add(edit, tile);
                canvas.Children.Add(border);
            }
            tile.Border.Width = Math.Max(26, edit.DesktopWidth * scale);
            tile.Border.Height = Math.Max(24, edit.DesktopHeight * scale);
            tile.Border.Background = edit == selected ? SelectedBackground : Background;
            tile.Border.BorderBrush = edit == selected ? SelectedBorder : Border;
            tile.Details.Text = $"{edit.DesktopWidth} × {edit.DesktopHeight}" + (edit.Primary ? " · Principal" : "");
            Move(edit, originX + edit.X * scale, originY + edit.Y * scale);
        }
    }

    internal void Move(MonitorAdjustment edit, double x, double y)
    {
        if (!tiles.TryGetValue(edit, out var tile)) return;
        tile.Position.X = x;
        tile.Position.Y = y;
    }

    private static SolidColorBrush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
