using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>
/// The Win+Tab virtual desktops: a strip below the screen map to switch, create and close desktops, and drop targets
/// for window cards. Holding a dragged card over another desktop shows that desktop's windows in the map, so the card
/// can be dropped on a specific screen there; dropping it on the desktop itself keeps the window's screen.
/// </summary>
public partial class AltTabWindow
{
    // Windows 11 Task View proportions: a 16:9 preview of the desktop's wallpaper with its name above it.
    private const double DesktopPreviewWidth = 208, DesktopPreviewHeight = 117;
    private static readonly TimeSpan DesktopPreviewDelay = TimeSpan.FromMilliseconds(450);
    private static readonly Dictionary<string, Task<ImageSource?>> Wallpapers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drop target for the "new desktop" card.</summary>
    private sealed record NewDesktopDrop
    {
        internal static readonly NewDesktopDrop Instance = new();
    }

    private sealed class DesktopCard
    {
        internal required VirtualDesktopInfo? Desktop;
        internal required Border CardBorder;
        internal required Border Preview;
        internal required TextBlock Subtitle;
        internal required Border SubtitleBadge;
        internal object DropTarget => (object?)Desktop ?? NewDesktopDrop.Instance;
    }

    private IReadOnlyList<VirtualDesktopInfo>? testDesktops;
    private IReadOnlyList<DesktopWindow>? testOtherDesktopWindows;
    private IReadOnlyList<VirtualDesktopInfo> desktops = Array.Empty<VirtualDesktopInfo>();
    private readonly List<DesktopCard> desktopCards = new();
    private string desktopsSignature = "";
    private Dictionary<Guid, int> otherDesktopCounts = new();
    private Guid? viewedDesktop;
    private readonly AltTabGridModel viewModel = new();
    private object? hoveredDesktopTarget;
    private DesktopCard? pressedDesktopCard;
    private DispatcherTimer? previewTimer;
    private bool desktopBusy;

    private Guid CurrentDesktopId => desktops.FirstOrDefault(d => d.IsCurrent)?.Id ?? Guid.Empty;

    /// <summary>The desktop whose windows the map shows: another one only while a dragged card rests on it.</summary>
    internal Guid? ViewedDesktop => viewedDesktop;

    private IReadOnlyList<AltTabScreenGroup> MapGroups => viewedDesktop == null ? model.Groups : viewModel.Groups;

    private IReadOnlyList<VirtualDesktopInfo> ReadDesktops()
    {
        if (testDesktops != null) return testDesktops;
        try { return app.Desktops.List(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Write($"áreas: não deu para ler a lista ({ex.Message})");
            return VirtualDesktopRegistry.Build(Array.Empty<Guid>(), null, _ => null);
        }
    }

    private IReadOnlyList<DesktopWindow> ReadOtherDesktopWindows() =>
        testOtherDesktopWindows ?? Desktop.WindowsOnOtherDesktops(currentDisplays, PanelHandle, app.Desktops.DesktopOf, CurrentDesktopId);

    /// <summary>Rebuilds the strip when the desktops changed; otherwise only refreshes counts and highlight.</summary>
    private void RebuildDesktops()
    {
        desktops = ReadDesktops();
        string signature = string.Join("|", desktops.Select(d => $"{d.Id}:{d.Name}:{d.IsCurrent}"));
        if (signature != desktopsSignature || DesktopsHost.Children.Count != desktopCards.Count)
        {
            desktopsSignature = signature;
            desktopCards.Clear();
            DesktopsHost.Children.Clear();
            foreach (var desktop in desktops) AddDesktopCard(desktop);
            AddDesktopCard(null);
        }
        DesktopsCount.Text = desktops.Count == 1 ? "1 área" : $"{desktops.Count} áreas";
        UpdateDesktopCards();
    }

    private void AddDesktopCard(VirtualDesktopInfo? desktop)
    {
        var title = new TextBlock
        {
            Text = desktop?.Name ?? "Nova área de trabalho",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        };
        var header = new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);

        var previewContent = new Grid();
        var subtitle = new TextBlock { FontSize = 11, Foreground = TextBrush };
        var badge = new Border
        {
            Background = Frozen(0xB0, 12, 14, 19),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 3),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = subtitle
        };
        if (desktop == null)
        {
            previewContent.Children.Add(new TextBlock
            {
                Text = "+",
                FontSize = 40,
                FontWeight = FontWeights.Light,
                Foreground = MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }
        else
        {
            var wallpaper = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            previewContent.Children.Add(wallpaper);
            previewContent.Children.Add(badge);
            _ = LoadWallpaperAsync(wallpaper, desktop.Id);
        }
        var preview = new Border
        {
            Width = DesktopPreviewWidth,
            Height = DesktopPreviewHeight,
            CornerRadius = new CornerRadius(8),
            Background = ThumbBg,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = previewContent
        };

        var card = new DesktopCard
        {
            Desktop = desktop,
            Preview = preview,
            Subtitle = subtitle,
            SubtitleBadge = badge,
            CardBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8, 6, 8, 8),
                Margin = new Thickness(6, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { header, preview } }
            }
        };
        AutomationProperties.SetName(card.CardBorder, desktop?.Name ?? "Nova área de trabalho");
        if (desktop == null) card.CardBorder.ToolTip = "Clique para criar, ou solte um aplicativo aqui para criar com ele";

        if (desktop != null && desktops.Count > 1)
        {
            string closeLabel = $"Fechar {desktop.Name}";
            var close = new TouchButton { Style = (Style)SwitcherRoot.FindResource("GlassCardCloseButton"), ToolTip = closeLabel };
            AutomationProperties.SetName(close, closeLabel);
            Grid.SetColumn(close, 1);
            header.Children.Add(close);
            close.Click += (_, _) => _ = RemoveDesktopAsync(desktop);
        }

        card.CardBorder.MouseEnter += (_, _) => UpdateDesktopCards();
        card.CardBorder.MouseLeave += (_, _) => UpdateDesktopCards();
        card.CardBorder.MouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e) || dragDrop.IsDragging) return;
            pressedDesktopCard = card;
        };
        card.CardBorder.MouseLeftButtonUp += (_, e) =>
        {
            if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
            bool pressedHere = pressedDesktopCard == card;
            pressedDesktopCard = null;
            if (pressedHere && !dragDrop.IsDragging) ActivateDesktopCard(card);
        };
        card.CardBorder.TouchDown += (_, _) => { if (!dragDrop.IsDragging) pressedDesktopCard = card; };
        card.CardBorder.TouchUp += (_, e) =>
        {
            bool pressedHere = pressedDesktopCard == card;
            pressedDesktopCard = null;
            if (pressedHere && !dragDrop.IsDragging)
            {
                e.Handled = true;
                ActivateDesktopCard(card);
            }
        };

        desktopCards.Add(card);
        DesktopsHost.Children.Add(card.CardBorder);
    }

    /// <summary>Decodes the desktop's wallpaper at preview size off the UI thread, once per file.</summary>
    private async Task LoadWallpaperAsync(Image target, Guid desktop)
    {
        if (testDesktops != null) return;
        string? path = VirtualDesktopRegistry.WallpaperOf(desktop);
        if (path == null) return;
        if (!Wallpapers.TryGetValue(path, out var loading))
        {
            loading = Task.Run<ImageSource?>(() =>
            {
                try
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.UriSource = new Uri(path);
                    image.DecodePixelWidth = (int)(DesktopPreviewWidth * 2);
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return null;
                }
            });
            Wallpapers[path] = loading;
        }
        target.Source = await loading;
    }

    private void ActivateDesktopCard(DesktopCard card)
    {
        if (card.Desktop is { } desktop) _ = SwitchToDesktopAsync(desktop);
        else _ = CreateDesktopAsync();
    }

    private void UpdateDesktopCards()
    {
        Guid shown = viewedDesktop ?? CurrentDesktopId;
        foreach (var card in desktopCards)
        {
            bool dropHover = hoveredDesktopTarget != null && Equals(hoveredDesktopTarget, card.DropTarget);
            bool isShown = card.Desktop?.Id == shown;
            bool mouseOver = card.CardBorder.IsMouseOver && !dragDrop.IsDragging;
            // The whole item lights up on hover/drop; the preview's ring marks the desktop the map is showing.
            card.CardBorder.Background = dropHover ? ScreenBoxHoverBg : mouseOver ? CardHoverBg : Brushes.Transparent;
            card.Preview.BorderBrush = dropHover || isShown ? AccentBrush : mouseOver ? CardHoverBorder : CardBorderBrush;
            card.Preview.BorderThickness = new Thickness(dropHover || isShown ? 3 : 1);
            if (card.Desktop is { } desktop)
            {
                int count = desktop.IsCurrent ? model.RecentWindows.Count : otherDesktopCounts.GetValueOrDefault(desktop.Id, -1);
                card.Subtitle.Text = count < 0 ? "" : ScreenMapLayout.FormatWindowCount(count);
                card.SubtitleBadge.Visibility = count < 0 ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        ScreensTitleRun.Text = viewedDesktop == null
            ? "Telas"
            : $"Telas · {desktops.FirstOrDefault(d => d.Id == viewedDesktop)?.Name ?? "outra área de trabalho"}";
    }

    /// <summary>Counts the windows on the other desktops; runs after the switcher is on screen.</summary>
    private void LoadDesktopWindowCounts()
    {
        if (mode != SwitcherMode.Screens || desktops.Count <= 1) return;
        try
        {
            otherDesktopCounts = ReadOtherDesktopWindows()
                .Where(window => window.DesktopId != null)
                .GroupBy(window => window.DesktopId!.Value)
                .ToDictionary(group => group.Key, group => group.Count());
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            AppLog.Write($"áreas: contagem de janelas falhou ({ex.Message})");
        }
        UpdateDesktopCards();
    }

    private object? HitTestDesktop(Point pointInHost)
    {
        if (mode != SwitcherMode.Screens || !DesktopsSection.IsVisible) return null;
        foreach (var card in desktopCards)
        {
            var border = card.CardBorder;
            if (!SwitcherRoot.IsAncestorOf(border) || border.ActualWidth < 1) continue;
            Point local = SwitcherRoot.TranslatePoint(pointInHost, border);
            if (local.X >= 0 && local.Y >= 0 && local.X <= border.ActualWidth && local.Y <= border.ActualHeight)
                return card.DropTarget;
        }
        return null;
    }

    private void SetHoveredDesktop(object? target)
    {
        if (Equals(hoveredDesktopTarget, target)) return;
        hoveredDesktopTarget = target;
        UpdateDesktopCards();
        previewTimer?.Stop();
        if (target is VirtualDesktopInfo desktop && desktop.Id != (viewedDesktop ?? CurrentDesktopId))
        {
            previewTimer ??= CreatePreviewTimer();
            previewTimer.Start();
        }
    }

    private DispatcherTimer CreatePreviewTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = DesktopPreviewDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (dragDrop.IsDragging && hoveredDesktopTarget is VirtualDesktopInfo desktop) ViewDesktop(desktop.Id);
        };
        return timer;
    }

    private string FormatDesktopTarget(object target) => target switch
    {
        VirtualDesktopInfo desktop => desktop.Name,
        _ => "uma nova área de trabalho"
    };

    /// <summary>Shows another desktop's windows in the map (or the current desktop's again) without ending the drag.</summary>
    internal void ViewDesktop(Guid desktopId)
    {
        Guid? next = desktopId == CurrentDesktopId ? null : desktopId;
        if (next == viewedDesktop) return;
        viewedDesktop = next;
        viewModel.Clear();
        if (next is { } id)
        {
            try
            {
                var windows = ReadOtherDesktopWindows().Where(window => window.DesktopId == id).ToArray();
                viewModel.Load(currentDisplays, windows, selectPrevious: false);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                AppLog.Write($"áreas: não deu para listar as janelas da área ({ex.Message})");
                viewModel.Load(currentDisplays, Array.Empty<DesktopWindow>(), selectPrevious: false);
            }
        }
        AppLog.Write($"áreas: mapa mostrando {(next == null ? "a área atual" : FormatDesktopTarget(desktops.FirstOrDefault(d => d.Id == next) ?? (object)NewDesktopDrop.Instance))}");
        RebuildContent();
        if (IsVisible)
        {
            UpdateLayout();
            LayoutScreenBoxes();
            RegisterAllThumbnails(); // still hidden while the drag ghost is up
        }
    }

    private void ResetDesktopViewAfterDrag()
    {
        previewTimer?.Stop();
        if (viewedDesktop == null) return;
        // After the drop handler, which still needs to know which desktop the map was showing.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!dragDrop.IsDragging && viewedDesktop != null) ViewDesktop(CurrentDesktopId);
        });
    }

    private void DropOnDesktop(object item, object target)
    {
        if (item is not DesktopWindow window) return;
        switch (target)
        {
            case VirtualDesktopInfo desktop when desktop.Id == CurrentDesktopId:
                HintText.Text = "Essa janela já está nesta área de trabalho.";
                break;
            case VirtualDesktopInfo desktop:
                _ = MoveWindowToDesktopAsync(window, desktop.Id, display: null);
                break;
            case NewDesktopDrop:
                _ = MoveWindowToNewDesktopAsync(window);
                break;
        }
    }

    private async Task MoveWindowToNewDesktopAsync(DesktopWindow window)
    {
        if (await CreateDesktopAsync() is { } created)
            await MoveWindowToDesktopAsync(window, created, display: null);
    }

    /// <summary>
    /// Sends a window to another desktop, optionally onto a given screen there. Dropped on the desktop's card, the user
    /// stays where they are (as in Task View); dropped on one of that desktop's screens (<paramref name="follow"/>), the
    /// user goes along to that desktop with the window focused. With the stable fallback the desktop switches briefly,
    /// which would hide this switcher anyway, so it closes first.
    /// </summary>
    internal async Task MoveWindowToDesktopAsync(DesktopWindow window, Guid desktopId, DisplayInfo? display, bool follow = false)
    {
        if (!window.CanMove || desktopBusy || closingWindow || committing || movingWindow != 0 || viewLifetime is not { } session) return;
        string name = desktops.FirstOrDefault(d => d.Id == desktopId)?.Name ?? "outra área de trabalho";
        bool stable = !app.Desktops.UsesInternalApi;
        PinSession();
        AppLog.Write($"áreas: mover app={window.AppName} hwnd={window.Handle:X} para {name}{(display != null ? $" tela {NumberOf(display)}" : "")}{(follow ? " e ir junto" : "")}{(stable ? " (caminho estável)" : "")}");
        if (stable || follow) CloseSwitcher();
        else
        {
            desktopBusy = true;
            movingWindow = window.Handle;
            UpdateCardVisuals(scrollSelectedIntoView: false, rebuildQuickBar: true);
            HintText.Text = $"Levando {window.AppName} para {name}…";
        }

        string status;
        bool failed = false;
        try
        {
            await app.Desktops.MoveWindowAsync(window.Handle, desktopId);
            if (display != null && display.Id != window.DisplayId)
                await Desktop.MoveAsync(window, display, maximize: false);
            status = display != null ? $"{window.AppName} foi para {name}, tela {NumberOf(display)}." : $"{window.AppName} foi para {name}.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            failed = true;
            status = ex is COMException ? "O Windows recusou mover a janela para outra área de trabalho." : ex.Message;
            AppLog.Write($"áreas: mover falhou: {ex.Message}");
        }

        if (follow && !failed)
        {
            try { await app.Desktops.SwitchToAsync(desktopId, window.Handle); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                AppLog.Write($"áreas: trocar depois de mover falhou: {ex.Message}");
                app.Panel?.Status($"{window.AppName} foi para {name}, mas não deu para trocar de área.");
            }
            return;
        }
        if (stable || follow || viewLifetime != session)
        {
            if (failed) app.Panel?.Status(status);
            return;
        }
        desktopBusy = false;
        movingWindow = 0;
        RefreshSwitcherWindows(session, status);
    }

    private async Task SwitchToDesktopAsync(VirtualDesktopInfo desktop)
    {
        if (desktopBusy || closingWindow || committing || movingWindow != 0) return;
        AppLog.Write($"áreas: trocar para {desktop.Name}");
        CloseSwitcher();
        if (desktop.IsCurrent) return;
        try { await app.Desktops.SwitchToAsync(desktop.Id); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            AppLog.Write($"áreas: trocar falhou: {ex.Message}");
            app.Panel?.Status("Não foi possível trocar de área de trabalho.");
        }
    }

    private async Task<Guid?> CreateDesktopAsync()
    {
        if (desktopBusy || closingWindow || committing || movingWindow != 0 || viewLifetime is not { } session) return null;
        PinSession();
        bool stable = !app.Desktops.UsesInternalApi;
        if (stable) CloseSwitcher();
        desktopBusy = !stable;
        Guid? created = null;
        try { created = await app.Desktops.CreateAsync(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { AppLog.Write($"áreas: criar falhou: {ex.Message}"); }
        desktopBusy = false;
        AppLog.Write($"áreas: criada {(created?.ToString() ?? "nenhuma")}");
        if (stable || viewLifetime != session) return created;
        RebuildDesktops();
        LoadDesktopWindowCounts();
        HintText.Text = created != null
            ? $"{desktops.FirstOrDefault(d => d.Id == created)?.Name ?? "Área de trabalho"} criada."
            : "O Windows não criou a área de trabalho.";
        return created;
    }

    private async Task RemoveDesktopAsync(VirtualDesktopInfo desktop)
    {
        if (desktopBusy || closingWindow || committing || movingWindow != 0 || viewLifetime is not { } session) return;
        PinSession();
        bool stable = !app.Desktops.UsesInternalApi;
        if (stable) CloseSwitcher();
        desktopBusy = !stable;
        AppLog.Write($"áreas: fechar {desktop.Name}");
        string status = $"{desktop.Name} fechada; as janelas dela foram para a área ao lado.";
        try { await app.Desktops.RemoveAsync(desktop.Id); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            AppLog.Write($"áreas: fechar falhou: {ex.Message}");
            status = "O Windows não fechou a área de trabalho.";
        }
        desktopBusy = false;
        if (stable || viewLifetime != session) return;
        // Its windows may have come to this desktop.
        RefreshSwitcherWindows(session, status);
        LoadDesktopWindowCounts();
    }

    /// <summary>Keeps the switcher open after the modifier is released: the user is working in it with the mouse.</summary>
    private void PinSession()
    {
        stickyMode = true;
        altWatchTimer.Stop();
        app.PinAltTab(hookSession);
    }

    private void ResetDesktopState()
    {
        previewTimer?.Stop();
        viewedDesktop = null;
        viewModel.Clear();
        hoveredDesktopTarget = null;
        pressedDesktopCard = null;
        desktopBusy = false;
        otherDesktopCounts = new();
    }
}
