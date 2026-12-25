using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>Renders interactive monitor drop targets on a Canvas and tracks drag-hover/drop feedback.</summary>
internal sealed class ScreenDropMap
{
    private sealed class TileVisual
    {
        internal required DisplayInfo Display;
        internal int Number;
        internal ScreenTileLayout Layout = null!;
        internal required Border Card;
        internal required Border NumberBadge;
        internal required TextBlock NumberText;
        internal required TextBlock NameText;
        internal required Border RoleBadge;
        internal required TextBlock RoleText;
        internal required TextBlock DetailsText;
        internal required Border DropOverlay;
        internal required TextBlock DropOverlayText;
        internal required Border FlashBadge;
    }

    private readonly Canvas canvas;
    private readonly List<TileVisual> tiles = new();
    private readonly List<ScreenTileLayout> layouts = new();
    private readonly DispatcherTimer flashTimer;
    private IReadOnlyList<DisplayInfo> displays = Array.Empty<DisplayInfo>();
    private DisplayInfo? selectedPortable;
    private DisplayInfo? hoveredDisplay;
    private string? flashedDisplayId;
    private IReadOnlyDictionary<string, int> windowCounts = new Dictionary<string, int>();
    private IReadOnlyDictionary<string, string>? tooltips;

    private static readonly SolidColorBrush TileBg = Frozen(37, 39, 48);
    private static readonly SolidColorBrush TilePortableBg = Frozen(33, 47, 66);
    private static readonly SolidColorBrush TileHoverBg = Frozen(32, 65, 104);
    private static readonly SolidColorBrush TileBorder = Frozen(90, 95, 108);
    private static readonly SolidColorBrush TilePortableBorder = Frozen(95, 145, 206);
    private static readonly SolidColorBrush TileAccent = Frozen(120, 185, 255);
    private static readonly SolidColorBrush BadgeBg = Frozen(66, 69, 81);
    private static readonly SolidColorBrush SelectionBg = Frozen(38, 97, 168);
    private static readonly SolidColorBrush RoleBg = Frozen(43, 65, 93);
    private static readonly SolidColorBrush RoleTextBrush = Frozen(195, 224, 255);
    private static readonly SolidColorBrush TextBrush = Frozen(245, 245, 247);
    private static readonly SolidColorBrush MutedBrush = Frozen(198, 199, 211);

    internal event Action<DisplayInfo, int>? TileTapped;

    internal ScreenDropMap(Canvas canvas)
    {
        this.canvas = canvas;
        canvas.SizeChanged += (_, _) => Relayout();
        flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        flashTimer.Tick += (_, _) =>
        {
            flashTimer.Stop();
            flashedDisplayId = null;
            RefreshVisualStates();
        };
        canvas.Unloaded += (_, _) => flashTimer.Stop();
    }

    internal IReadOnlyList<ScreenTileLayout> CurrentLayouts => layouts;

    internal void Update(
        IReadOnlyList<DisplayInfo> displays,
        DisplayInfo? selectedPortable,
        IReadOnlyDictionary<string, int> windowCounts,
        IReadOnlyDictionary<string, string>? tooltips = null)
    {
        bool structureChanged = !SameDisplays(this.displays, displays);
        this.displays = displays;
        this.selectedPortable = selectedPortable;
        this.windowCounts = windowCounts;
        this.tooltips = tooltips;
        if (structureChanged)
        {
            RebuildTiles();
            Relayout();
        }
        else
        {
            RefreshVisualStates();
        }
    }

    private static bool SameDisplays(IReadOnlyList<DisplayInfo> current, IReadOnlyList<DisplayInfo> next)
    {
        if (current.Count != next.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i] != next[i])
                return false;
        }
        return true;
    }

    internal void UpdateWindowCounts(IReadOnlyDictionary<string, int> windowCounts, IReadOnlyDictionary<string, string>? tooltips = null)
    {
        this.windowCounts = windowCounts;
        this.tooltips = tooltips;
        RefreshVisualStates();
    }

    internal DisplayInfo? HitTest(Point pointInCanvas) =>
        ScreenMapLayout.HitTest(layouts, pointInCanvas.X, pointInCanvas.Y)?.Display;

    internal void SetHovered(DisplayInfo? display)
    {
        if (hoveredDisplay?.Id == display?.Id) return;
        hoveredDisplay = display;
        RefreshVisualStates();
    }

    internal void FlashDropped(DisplayInfo display)
    {
        flashedDisplayId = display.Id;
        flashTimer.Stop();
        flashTimer.Start();
        RefreshVisualStates();
    }

    internal int NumberOf(DisplayInfo display)
    {
        for (int i = 0; i < displays.Count; i++)
            if (displays[i].Id == display.Id) return i + 1;
        return 0;
    }

    private void RebuildTiles()
    {
        canvas.Children.Clear();
        tiles.Clear();
        for (int i = 0; i < displays.Count; i++)
        {
            var display = displays[i];
            int number = i + 1;
            var tile = CreateTile(display, number);
            tiles.Add(tile);
            canvas.Children.Add(tile.Card);
        }
    }

    internal void Relayout()
    {
        layouts.Clear();
        if (tiles.Count == 0 || canvas.ActualWidth < 20 || canvas.ActualHeight < 20) return;
        var computed = ScreenMapLayout.Compute(displays, canvas.ActualWidth, canvas.ActualHeight);
        layouts.AddRange(computed);
        for (int i = 0; i < Math.Min(tiles.Count, layouts.Count); i++)
        {
            var tile = tiles[i];
            var layout = layouts[i];
            tile.Layout = layout;
            tile.Card.Width = layout.Width;
            tile.Card.Height = layout.Height;
            tile.Card.Padding = layout.Compact ? new Thickness(8, 5, 8, 5) : new Thickness(11, 7, 11, 7);
            bool stackedHeader = layout.Height >= 66;
            Grid.SetRow(tile.NameText, stackedHeader ? 1 : 0);
            Grid.SetColumn(tile.NameText, stackedHeader ? 0 : 1);
            Grid.SetColumnSpan(tile.NameText, stackedHeader ? 3 : 1);
            tile.NameText.Margin = stackedHeader ? new Thickness(0, 2, 0, 0) : new Thickness(0);
            tile.NameText.FontSize = layout.Compact ? 12 : 13;
            tile.DetailsText.FontSize = layout.Compact ? 11 : 12;
            Canvas.SetLeft(tile.Card, layout.X);
            Canvas.SetTop(tile.Card, layout.Y);
        }
        RefreshVisualStates();
    }

    private void RefreshVisualStates()
    {
        foreach (var tile in tiles)
        {
            bool isPortable = selectedPortable != null && tile.Display.Id == selectedPortable.Id;
            bool isHovered = hoveredDisplay != null && tile.Display.Id == hoveredDisplay.Id;
            bool isFlashed = flashedDisplayId != null && tile.Display.Id == flashedDisplayId;
            int count = windowCounts.TryGetValue(tile.Display.Id, out var c) ? c : 0;

            tile.Card.Background = isHovered ? TileHoverBg : isPortable ? TilePortableBg : TileBg;
            tile.Card.BorderBrush = isHovered || isFlashed ? TileAccent : isPortable ? TilePortableBorder : TileBorder;
            tile.Card.BorderThickness = new Thickness(isHovered ? 2 : 1);

            tile.NumberBadge.Background = isHovered || isPortable ? SelectionBg : BadgeBg;
            tile.NumberText.Foreground = TextBrush;

            bool wideEnoughForRole = tile.Layout == null ||
                (tile.Layout.Height >= 66 ? tile.Layout.Width >= 108 : tile.Layout.Width >= 158);
            if (isPortable && wideEnoughForRole)
            {
                tile.RoleBadge.Visibility = Visibility.Visible;
                tile.RoleBadge.Background = RoleBg;
                tile.RoleText.Foreground = RoleTextBrush;
                tile.RoleText.Text = "Portátil";
            }
            else if (tile.Display.Primary && wideEnoughForRole)
            {
                tile.RoleBadge.Visibility = Visibility.Visible;
                tile.RoleBadge.Background = RoleBg;
                tile.RoleText.Foreground = RoleTextBrush;
                tile.RoleText.Text = "Principal";
            }
            else
            {
                tile.RoleBadge.Visibility = Visibility.Collapsed;
            }

            bool tallTile = tile.Layout != null && tile.Layout.Height >= 86;
            // On one line "2560×1080 · 7 janelas" needs ~150 DIP; narrower tiles keep only the count (resolution stays in the tooltip).
            bool showResolution = tile.Layout == null ||
                (tile.Layout.Width >= (tallTile ? 105 : 150) && tile.Layout.Height >= 54);
            tile.DetailsText.Text = showResolution
                ? tallTile
                    ? $"{tile.Display.Bounds.Width}×{tile.Display.Bounds.Height}\n{ScreenMapLayout.FormatWindowCount(count)}"
                    : $"{tile.Display.Bounds.Width}×{tile.Display.Bounds.Height} · {ScreenMapLayout.FormatWindowCount(count)}"
                : ScreenMapLayout.FormatWindowCount(count);
            tile.DetailsText.Visibility = isHovered ? Visibility.Collapsed : Visibility.Visible;

            tile.DropOverlay.Visibility = isHovered ? Visibility.Visible : Visibility.Collapsed;
            tile.FlashBadge.Visibility = !isHovered && isFlashed ? Visibility.Visible : Visibility.Collapsed;

            string baseTip = $"{tile.Display.Label}\n{ScreenMapLayout.FormatWindowCount(count)}";
            if (tooltips != null && tooltips.TryGetValue(tile.Display.Id, out var extra) && !string.IsNullOrWhiteSpace(extra))
                baseTip += "\n" + extra;
            tile.Card.ToolTip = baseTip + (isPortable ? "\nTela portátil" : "\nClique para definir como tela portátil");
            AutomationProperties.SetName(tile.Card, $"Tela {tile.Number}, {tile.Display.Name}" + (isPortable ? ", portátil" : ""));
        }
    }

    private TileVisual CreateTile(DisplayInfo display, int number)
    {
        var numberText = new TextBlock
        {
            Text = number.ToString(),
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Foreground = TextBrush
        };
        var numberBadge = new Border
        {
            Background = BadgeBg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = numberText
        };
        var nameText = new TextBlock
        {
            Text = display.Name,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13.5,
            Foreground = TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var roleText = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeights.Bold
        };
        var roleBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = roleText
        };

        var header = new Grid();
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(numberBadge, 0);
        Grid.SetColumn(nameText, 1);
        Grid.SetColumn(roleBadge, 2);
        header.Children.Add(numberBadge);
        header.Children.Add(nameText);
        header.Children.Add(roleBadge);

        var detailsText = new TextBlock
        {
            Foreground = MutedBrush,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        var dropOverlayText = new TextBlock
        {
            Text = $"Soltar na Tela {number}",
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Foreground = TextBrush
        };
        var dropOverlay = new Border
        {
            Background = SelectionBg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 3, 9, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = dropOverlayText
        };

        var flashBadge = new Border
        {
            Background = RoleBg,
            BorderBrush = TileAccent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "✓ Movida",
                FontWeight = FontWeights.Bold,
                FontSize = 11,
                Foreground = TileAccent
            }
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        Grid.SetRow(detailsText, 1);
        Grid.SetRow(dropOverlay, 1);
        Grid.SetRow(flashBadge, 1);
        layout.Children.Add(header);
        layout.Children.Add(detailsText);
        layout.Children.Add(dropOverlay);
        layout.Children.Add(flashBadge);

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 8),
            Cursor = Cursors.Hand,
            Focusable = true,
            ClipToBounds = true,
            Child = layout
        };

        _ = new TouchInput(card, () => TileTapped?.Invoke(display, number));
        card.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            TileTapped?.Invoke(display, number);
            e.Handled = true;
        };
        bool mousePressed = false;
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
            mousePressed = true;
        };
        card.MouseLeave += (_, _) => mousePressed = false;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!mousePressed || e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
            mousePressed = false;
            TileTapped?.Invoke(display, number);
        };

        return new TileVisual
        {
            Display = display,
            Number = number,
            Card = card,
            NumberBadge = numberBadge,
            NumberText = numberText,
            NameText = nameText,
            RoleBadge = roleBadge,
            RoleText = roleText,
            DetailsText = detailsText,
            DropOverlay = dropOverlay,
            DropOverlayText = dropOverlayText,
            FlashBadge = flashBadge
        };
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
