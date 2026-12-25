using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

public sealed record WindowListItem(
    DesktopWindow Window,
    string Details,
    bool IsOnPortable,
    ImageSource? Icon) : INotifyPropertyChanged
{
    private ImageSource? icon = Icon;
    private bool isSelected;

    public string Title => Window.Title;
    public string BringLabel => IsOnPortable ? $"{Title} já está na tela portátil" : $"Trazer {Title} para a tela portátil";
    public ImageSource? Icon
    {
        get => icon;
        internal set
        {
            if (ReferenceEquals(icon, value)) return;
            icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }
    public bool IsSelected
    {
        get => isSelected;
        internal set
        {
            if (isSelected == value) return;
            isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window
{
    private sealed record DisplayChoice(DisplayInfo Display, int Number)
    {
        public string Label => $"Tela {Number} · {Display.Name} · {Display.Bounds.Width} × {Display.Bounds.Height}";
    }

    private const int PreferredWidth = 1000;
    private const int PreferredHeight = 660;
    private const uint UseImmersiveDarkMode = 20;
    private const uint LegacyImmersiveDarkMode = 19;
    private static readonly SolidColorBrush StatusOkBrush = Frozen(164, 222, 196);
    private static readonly SolidColorBrush StatusWarnBrush = Frozen(239, 210, 167);

    private readonly App app;
    private readonly ScreenDropMap screenDropMap;
    private readonly WindowDragDropController dragDrop;
    private readonly DwmThumbnailHost thumbnails;
    private readonly Brush accentBrush;
    private readonly Dictionary<(nint Handle, uint ProcessId), ImageSource?> iconCache = new();
    private readonly List<(nint Handle, FrameworkElement Host, FrameworkElement Fallback)> loadedThumbnails = new();
    private CancellationTokenSource? iconLoadCts;
    private bool thumbnailUpdateScheduled;
    private WindowListItem? selectedItem;
    private IReadOnlyList<DisplayInfo> currentDisplays = Array.Empty<DisplayInfo>();
    private IReadOnlyList<DesktopWindow> currentWindows = Array.Empty<DesktopWindow>();
    private bool updating;
    private bool bringingWindow;
    private string displayFingerprint = "";

    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        Width = PreferredWidth;
        Height = PreferredHeight;
        accentBrush = (Brush)FindResource("GlassAccent");
        screenDropMap = new ScreenDropMap(ScreenMapCanvas);
        screenDropMap.TileTapped += (display, _) => SelectPortableDisplay(display);

        thumbnails = new DwmThumbnailHost(this, WindowScroller);
        WindowScroller.ScrollChanged += (_, _) =>
        {
            if (WindowScroller.IsVisible && IsVisible && WindowState != WindowState.Minimized)
                thumbnails.UpdatePositions();
        };
        WindowScroller.SizeChanged += (_, _) =>
        {
            if (WindowScroller.IsVisible && IsVisible && WindowState != WindowState.Minimized)
                ScheduleThumbnailUpdate();
        };
        IsVisibleChanged += (_, _) => UpdateThumbnailVisibility();
        StateChanged += (_, _) => UpdateThumbnailVisibility();
        Closed += (_, _) =>
        {
            iconLoadCts?.Cancel();
            iconLoadCts?.Dispose();
            iconLoadCts = null;
            loadedThumbnails.Clear();
            thumbnails.Dispose();
        };

        dragDrop = new WindowDragDropController(
            PortableTabRoot,
            WindowScroller,
            HitTestDisplay,
            screenDropMap.SetHovered,
            SetDragActive,
            DropWindowOnDisplay,
            DragGhost,
            DragGhostTransform,
            DragGhostTitle,
            DragGhostSubtitle,
            DragGhostTargetBadge,
            DragGhostTargetText,
            display =>
            {
                int number = screenDropMap.NumberOf(display);
                return number > 0 ? $"Tela {number} · {display.Name}" : display.Name;
            },
            onItemClick: item => SelectWindowItem((WindowListItem)item))
        {
            TargetBadgeBrush = (Brush)FindResource("GlassBlue"),
            TargetTextBrush = Brushes.White
        };

        DisplayControls.AttachHost(this, OpenDisplayControls, app.ExitApp);
        EmbeddedDisplayTheme.Apply(DisplayControls, this);
        DisplayControls.OperationStateChanged += () => ((TabItem)Sections.Items[0]).IsEnabled = DisplayControls.CanExit;
        Closing += OnClosing;
        // Rebuilding the list on activation removes the very button receiving the first tap.
        Loaded += (_, _) =>
        {
            if (currentDisplays.Count == 0) RefreshDisplays();
            RefreshWindows();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int enabled = 1;
        nint handle = new WindowInteropHelper(this).Handle;
        if (Native.DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            Native.DwmSetWindowAttribute(handle, LegacyImmersiveDarkMode, ref enabled, sizeof(int));
    }

    public void Status(string text) => StatusText.Text = text;
    public bool CanExit => DisplayControls.CanExit;
    public void SelectSection(bool displays) => Sections.SelectedIndex = displays || !CanExit ? 1 : 0;

    public void OpenDisplayControls()
    {
        SelectSection(true); Show(); WindowState = WindowState.Normal; Activate();
    }

    public void PopulateTray(System.Windows.Forms.ContextMenuStrip menu) => DisplayControls.PopulateTray(menu);

    public void RefreshDisplays() => RefreshDisplays(null);

    public void RefreshDisplays(IReadOnlyList<DisplayInfo>? preloaded)
    {
        var displays = preloaded ?? Desktop.Displays();
        int digitizer = Native.GetSystemMetrics(94);
        string fingerprint = string.Join(";", displays.Select(d => d.ToString() + d.Id + d.Work + d.Scale)) + app.Preferences + digitizer;
        if (fingerprint == displayFingerprint) return;
        displayFingerprint = fingerprint;
        currentDisplays = displays;
        updating = true;
        var selected = displays.FirstOrDefault(d => d.Id == app.Preferences.DisplayId);
        UpdateDisplayPicker(displays, selected);
        DockToggle.IsChecked = app.Preferences.ShowDock;
        AutoKeyboardToggle.IsChecked = app.Preferences.AutoKeyboard;
        AltTabToggle.IsChecked = app.Preferences.ReplaceAltTab;
        WinTabToggle.IsChecked = app.Preferences.ReplaceWinTab;
        updating = false;
        app.SetDisplay(selected);
        bool touch = (digitizer & 0x80) != 0 && (digitizer & 0x03) != 0;
        StatusDot.Fill = selected == null
            ? (app.Preferences.DisplayId == null ? (Brush)FindResource("GlassMuted") : StatusWarnBrush)
            : (touch ? StatusOkBrush : StatusWarnBrush);
        DisplayStatus.Text = selected == null
            ? app.Preferences.DisplayId == null ? "Escolha a tela que receberá o toque e o teclado." : "A tela portátil está desconectada. Os atalhos voltarão quando ela for reconhecida."
            : touch ? "Entrada por toque detectada." : "Toque não detectado. Confira o cabo USB.";
        MapCountText.Text = displays.Count == 1 ? "1 conectado" : $"{displays.Count} conectados";
        RebuildWindowItemsAndMap(selected);
    }

    public void RefreshWindows()
    {
        dragDrop.Cancel();
        if (currentDisplays.Count == 0) currentDisplays = Desktop.Displays();
        currentWindows = Desktop.Windows(currentDisplays);
        RebuildWindowItemsAndMap(app.SelectedDisplay);
    }

    internal void LoadPreviewForTest(IReadOnlyList<DisplayInfo> displays, DisplayInfo? selected, IReadOnlyList<DesktopWindow> windows, bool showDock = false)
    {
        currentDisplays = displays;
        currentWindows = windows;
        updating = true;
        UpdateDisplayPicker(displays, selected);
        DockToggle.IsChecked = showDock;
        AutoKeyboardToggle.IsChecked = true;
        AltTabToggle.IsChecked = true;
        updating = false;
        StatusDot.Fill = selected != null ? StatusWarnBrush : (Brush)FindResource("GlassMuted");
        DisplayStatus.Text = selected != null
            ? "Toque não detectado. Confira o cabo USB."
            : "Escolha a tela que receberá o toque e o teclado.";
        MapCountText.Text = displays.Count == 1 ? "1 conectado" : $"{displays.Count} conectados";
        RebuildWindowItemsAndMap(selected, syncIcons: true);
    }

    public void PlaceOnDisplay(DisplayInfo display)
    {
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        int width = Math.Min((int)(PreferredWidth * display.Scale), display.Work.Width);
        int height = Math.Min((int)(PreferredHeight * display.Scale), display.Work.Height);
        int x = display.Work.X + (display.Work.Width - width) / 2;
        int y = display.Work.Y + (display.Work.Height - height) / 2;
        Native.SetWindowPos(handle, 0, x, y, width, height, 0x0004 | 0x0010);
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : display.Scale;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : display.Scale;
        Width = width / sx;
        Height = height / sy;
        Left = x / sx;
        Top = y / sy;
        Native.SetWindowPos(handle, 0, x, y, width, height, 0x0004 | 0x0010);
    }

    private void RebuildWindowItemsAndMap(DisplayInfo? portable, bool syncIcons = false)
    {
        iconLoadCts?.Cancel();
        iconLoadCts?.Dispose();
        iconLoadCts = null;
        loadedThumbnails.Clear();
        thumbnails.Clear();

        var counts = new Dictionary<string, int>();
        var previewLines = new Dictionary<string, List<string>>();
        var items = new List<WindowListItem>(currentWindows.Count);

        foreach (var w in currentWindows)
        {
            int index = -1;
            DisplayInfo? display = null;
            if (w.DisplayId != null)
            {
                for (int i = 0; i < currentDisplays.Count; i++)
                {
                    if (currentDisplays[i].Id == w.DisplayId)
                    {
                        display = currentDisplays[i];
                        index = i + 1;
                        break;
                    }
                }
            }

            if (display != null)
            {
                counts[display.Id] = counts.TryGetValue(display.Id, out int c) ? c + 1 : 1;
                if (!previewLines.TryGetValue(display.Id, out var list))
                {
                    list = new List<string>();
                    previewLines[display.Id] = list;
                }
                if (list.Count < 6) list.Add("• " + w.Title);
                else if (list.Count == 6) list.Add("• ...");
            }

            bool isPortable = display != null && portable != null && display.Id == portable.Id;
            string location = display != null ? $"Tela {index}" : "Outra área";
            string details = $"{w.AppName} · {(w.Minimized ? "Minimizada · " : "")}{location}";
            var icon = syncIcons ? Desktop.WindowIcon(w.Handle, w.ProcessId) : iconCache.GetValueOrDefault((w.Handle, w.ProcessId));
            items.Add(new WindowListItem(w, details, isPortable, icon));
        }

        if (!syncIcons)
        {
            var liveKeys = new HashSet<(nint Handle, uint ProcessId)>(items.Count);
            foreach (var item in items) liveKeys.Add((item.Window.Handle, item.Window.ProcessId));
            foreach (var staleKey in iconCache.Keys.Where(k => !liveKeys.Contains(k)).ToArray())
                iconCache.Remove(staleKey);
        }

        var tooltips = new Dictionary<string, string>(previewLines.Count);
        foreach (var pair in previewLines) tooltips[pair.Key] = string.Join("\n", pair.Value);

        screenDropMap.Update(currentDisplays, portable, counts, tooltips);
        var previous = selectedItem?.Window;
        selectedItem = items.FirstOrDefault(item => previous != null && item.Window.Handle == previous.Handle &&
            item.Window.ProcessId == previous.ProcessId && (previous.Handle != 0 || item.Window.Title == previous.Title)) ?? items.FirstOrDefault();
        if (selectedItem != null) selectedItem.IsSelected = true;
        WindowList.ItemsSource = items;
        WindowCountText.Text = items.Count == 1 ? "1 janela" : $"{items.Count} janelas";
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!syncIcons && items.Count > 0)
        {
            var cts = new CancellationTokenSource();
            iconLoadCts = cts;
            _ = LoadWindowIconsAsync(items, cts.Token);
        }
    }

    private async Task LoadWindowIconsAsync(List<WindowListItem> items, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(4);
        var tasks = new List<Task>();
        foreach (var item in items)
        {
            var key = (item.Window.Handle, item.Window.ProcessId);
            if (key.Handle == 0 && key.ProcessId == 0) continue;
            if (iconCache.TryGetValue(key, out var cached) && cached != null) continue;
            tasks.Add(LoadWindowIconAsync(item, key, gate, cancellationToken));
        }
        if (tasks.Count > 0) await Task.WhenAll(tasks);
    }

    private async Task LoadWindowIconAsync(
        WindowListItem item, (nint Handle, uint ProcessId) key, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        bool entered = false;
        try
        {
            await gate.WaitAsync(cancellationToken);
            entered = true;
            var icon = await Task.Run(() => Desktop.WindowIcon(key.Handle, key.ProcessId), cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            if (icon == null && iconCache.TryGetValue(key, out var previous) && previous != null) return;
            iconCache[key] = icon;
            if (icon != null) item.Icon = icon;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (entered) gate.Release();
        }
    }

    private DisplayInfo? HitTestDisplay(Point pointInHost)
    {
        if (!PortableTabRoot.IsAncestorOf(ScreenMapCanvas)) return null;
        var pointInMap = PortableTabRoot.TranslatePoint(pointInHost, ScreenMapCanvas);
        return screenDropMap.HitTest(pointInMap);
    }

    private void SetDragActive(bool active)
    {
        if (active) ScreenMapBorder.BorderBrush = accentBrush;
        else ScreenMapBorder.ClearValue(Border.BorderBrushProperty);
        MapHintText.Text = active ? "Solte sobre uma tela" : "Mapa de monitores";
        UpdateThumbnailVisibility();
    }

    private void WindowCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border card || card.DataContext is not WindowListItem item) return;
        var handle = (card.Child as Grid)?.Children.OfType<Border>().FirstOrDefault(border => border.Name == "DragHandle");
        if (handle != null)
            dragDrop.AttachItem(card, handle, () => card.DataContext, () =>
                card.DataContext is WindowListItem row ? (row.Title, row.Window.AppName) : ("", ""), item.Window.CanMove);
    }

    private void ThumbnailLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Grid { DataContext: WindowListItem item } preview || item.Window.Minimized ||
            preview.Children[0] is not FrameworkElement fallback) return;
        if (!loadedThumbnails.Any(entry => ReferenceEquals(entry.Host, preview)))
            loadedThumbnails.Add((item.Window.Handle, preview, fallback));
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        var viewport = WindowScroller.Template?.FindName("PART_ScrollContentPresenter", WindowScroller) as FrameworkElement;
        if (thumbnails.TryRegister(item.Window.Handle, preview, fallback, viewport)) ScheduleThumbnailUpdate();
    }

    private void ThumbnailUnloaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        for (int i = loadedThumbnails.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(loadedThumbnails[i].Host, element))
                loadedThumbnails.RemoveAt(i);
        }
        thumbnails.Unregister(element);
    }

    private void ScheduleThumbnailUpdate()
    {
        if (thumbnailUpdateScheduled) return;
        thumbnailUpdateScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            thumbnailUpdateScheduled = false;
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            thumbnails.UpdatePositions();
        });
    }

    private void UpdateThumbnailVisibility()
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            thumbnails.Clear();
            return;
        }
        if (thumbnails.Count == 0 && loadedThumbnails.Count > 0)
        {
            var viewport = WindowScroller.Template?.FindName("PART_ScrollContentPresenter", WindowScroller) as FrameworkElement;
            foreach (var entry in loadedThumbnails)
                thumbnails.TryRegister(entry.Handle, entry.Host, entry.Fallback, viewport);
        }
        thumbnails.SetAllHidden(dragDrop.IsDragging);
        if (!dragDrop.IsDragging) ScheduleThumbnailUpdate();
    }

    private void WindowCardKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Border { IsKeyboardFocused: true, DataContext: WindowListItem item } ||
            e.Key is not (Key.Space or Key.Enter)) return;
        SelectWindowItem(item);
        e.Handled = true;
    }

    private void SelectWindowItem(WindowListItem item)
    {
        if (ReferenceEquals(item, selectedItem)) return;
        if (selectedItem != null) selectedItem.IsSelected = false;
        selectedItem = item;
        item.IsSelected = true;
    }

    private async void DropWindowOnDisplay(object rawItem, DisplayInfo target)
    {
        if (rawItem is not WindowListItem item) return;
        SelectWindowItem(item);
        try
        {
            var display = await Desktop.MoveAsync(item.Window, target, MaximizeToggle.IsChecked == true);
            if (app.Exiting) return;
            if (IsVisible && Native.GetForegroundWindow() == item.Window.Handle) Activate();
            RefreshDisplays();
            screenDropMap.FlashDropped(display);
            int number = screenDropMap.NumberOf(display);
            string label = number > 0 ? $"Tela {number} ({display.Name})" : display.Name;
            Status($"\"{item.Title}\" movida para {label}.");
        }
        catch (InvalidOperationException ex)
        {
            if (app.Exiting) return;
            Status(ex.Message);
        }
        // Rebuild after this drag completes without cancelling another drag already in progress.
        if (dragDrop.IsDragging) return;
        double offset = WindowScroller.VerticalOffset;
        RefreshWindows();
        WindowScroller.UpdateLayout();
        WindowScroller.ScrollToVerticalOffset(offset);
    }

    private void DisplaySelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && DisplayPicker.SelectedItem is DisplayChoice choice)
            SelectPortableDisplay(choice.Display);
    }

    private void UpdateDisplayPicker(IReadOnlyList<DisplayInfo> displays, DisplayInfo? selected)
    {
        var choices = displays.Select((display, index) => new DisplayChoice(display, index + 1)).ToArray();
        DisplayPicker.ItemsSource = choices;
        DisplayPicker.SelectedItem = choices.FirstOrDefault(choice => choice.Display.Id == selected?.Id);
    }

    private void SelectPortableDisplay(DisplayInfo display)
    {
        if (app.Preferences.DisplayId != display.Id)
            app.Save(app.Preferences with { DisplayId = display.Id });
    }

    private void ToggleDock(object sender, RoutedEventArgs e) => app.Save(app.Preferences with { ShowDock = DockToggle.IsChecked == true });
    private void ToggleAutoKeyboard(object sender, RoutedEventArgs e) => app.Save(app.Preferences with { AutoKeyboard = AutoKeyboardToggle.IsChecked == true });
    private void ToggleAltTab(object sender, RoutedEventArgs e) => app.Save(app.Preferences with { ReplaceAltTab = AltTabToggle.IsChecked == true });
    private void ToggleWinTab(object sender, RoutedEventArgs e) => app.Save(app.Preferences with { ReplaceWinTab = WinTabToggle.IsChecked == true });
    private void OpenKeyboard(object sender, RoutedEventArgs e) => app.ToggleKeyboard();
    private void RefreshList(object sender, RoutedEventArgs e) { RefreshDisplays(); RefreshWindows(); }

    private async void BringWindow(object sender, RoutedEventArgs e)
    {
        if (app.SelectedDisplay is not { } target)
        {
            Status("Escolha a tela portátil ou arraste a janela até um monitor.");
            return;
        }
        if (sender is not Button { Tag: DesktopWindow window } || bringingWindow) return;
        bringingWindow = true;
        try
        {
            await Desktop.MoveAsync(window, target, MaximizeToggle.IsChecked == true);
            if (app.Exiting) return;
            Status("Janela trazida para a tela escolhida.");
            if (IsVisible && (IsActive || Native.GetForegroundWindow() == window.Handle))
            {
                await Desktop.ActivateAsync(window, 0, Native.GetForegroundWindow());
                if (!app.Exiting)
                {
                    app.Sender.ObserveForeground();
                    Hide();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException ex)
        {
            if (!app.Exiting)
            {
                Status(ex.Message);
                RefreshWindows();
            }
        }
        finally
        {
            bringingWindow = false;
        }
    }

    private void ConfigureTouch(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "O assistente do Windows vai pedir que você identifique a tela touch.\n\nPressione Enter para pular uma tela sem toque. Toque na tela portátil quando a mensagem aparecer nela. Conecte antes o cabo de vídeo e o USB do touch.\n\nAbrir o assistente?", "Associar toque à tela", MessageBoxButton.OKCancel, MessageBoxImage.Information);
        if (answer != MessageBoxResult.OK) return;
        try { Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "MultiDigiMon.exe"), "-touch") { UseShellExecute = true }); }
        catch (Win32Exception) { Status("Não foi possível abrir o assistente. Acesse Painel de Controle → Configurações do Tablet PC → Configurar."); }
    }

    private void Identify(object sender, RoutedEventArgs e)
    {
        int number = 0;
        foreach (var display in Desktop.Displays()) new IdentifyWindow(++number, display).ShowAtDisplay();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!CanExit) { e.Cancel = true; return; }
        if (!app.Exiting) { e.Cancel = true; Hide(); }
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
