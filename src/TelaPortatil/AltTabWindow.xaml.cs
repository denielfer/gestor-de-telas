using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

public partial class AltTabWindow : Window
{
    private const double TopCardWidth = 192;
    // Close to the Windows Alt+Tab proportions: a 4:3 box, so 16:9 windows fill the width and portrait ones get real height.
    private const double TopCardThumbHeight = 132;
    private const double ScreenCardMinWidth = 148;
    private const double ScreenCardMaxWidth = 192;
    private const double ScreenCardThumbHeight = 64;
    private const double CardPadding = 8;
    // Alt+Tab only switches; moving between screens and desktops lives in Win+Tab.
    private const string RecentKeyboardHint = "Tab / Setas: navegar · Solte Alt para focar · Esc para fechar";
    private const string RecentPinnedHint = "Clique para focar · Esc para fechar";
    private const string ScreensKeyboardHint = "Tab / Setas: navegar · Aponte e pressione 1–9 para mover · Solte Win para focar · Esc para fechar";
    private const string ScreensPinnedHint = "Clique para focar · Arraste para outra tela ou área de trabalho · Esc para fechar";
    private const string ScreensSingleKeyboardHint = "Tab / Setas: navegar · Solte Win para focar · Esc para fechar";

    private sealed class ScreenBoxVisual
    {
        internal required DisplayInfo Display;
        internal required int Number;
        internal required Border BoxBorder;
        internal required Border DropBadge;
        internal required ScrollViewer Scroller;
        internal required WrapPanel CardsPanel;
        internal required TextBlock CountText;
        internal required TextBlock EmptyHint;
        internal required string Signature;
        internal ScreenTileLayout? Layout;
    }

    /// <summary>
    /// Identifies a card whose visuals can be reused by a later session: keyed by window handle, process,
    /// strip/box placement. Title, screen badge and minimized label are updated in-place on cache hit so
    /// changing a browser tab title does not rebuild the WPF visual subtree.
    /// </summary>
    /// <remarks><c>CanDrag</c> is fixed when a card is built, so it is part of the key: going from one screen to two rebuilds the cards with dragging on.</remarks>
    private readonly record struct CardKey(nint Handle, uint ProcessId, bool IsTopStrip, string? BoxDisplayId, bool CanDrag);

    private sealed class CardVisual
    {
        internal required DesktopWindow Window;
        internal required Border CardBorder;
        internal required TextBlock TitleText;
        internal required Border ThumbBox;
        internal required FrameworkElement FallbackView;
        internal required TextBlock FallbackLabel;
        internal required Image HeaderIcon;
        internal required Image FallbackIcon;
        internal required FrameworkElement Viewport;
        internal required TouchButton CloseButton;
        internal Border? ScreenTag;
        internal TextBlock? ScreenTagText;
        internal int ScreenNumber;
        internal required bool IsTopStrip;
    }

    // Glass palette: translucent white layers over the blurred desktop, one blue accent for selection and drop targets.
    private static readonly Brush ScreenBoxBg = Frozen(0x0F, 255, 255, 255);
    private static readonly Brush ScreenBoxHoverBg = Frozen(0x38, 10, 132, 255);
    private static readonly Brush ScreenBoxBorder = Edge(0x3D, 0x14);
    private static readonly Brush CardBg = Frozen(0x17, 255, 255, 255);
    private static readonly Brush CardSelectedBg = Frozen(0x42, 10, 132, 255);
    private static readonly Brush CardHoverBg = Frozen(0x2B, 255, 255, 255);
    private static readonly Brush CardBorderBrush = Edge(0x40, 0x14);
    private static readonly Brush CardHoverBorder = Frozen(0xA6, 255, 255, 255);
    private static readonly Brush ThumbBg = Frozen(0x4D, 0, 0, 0);
    private static readonly Brush BadgeBg = Frozen(0x26, 255, 255, 255);
    private static readonly Brush AccentBrush = Frozen(0xFF, 10, 132, 255);
    private static readonly Brush AccentTextBrush = Frozen(0xFF, 120, 185, 255);
    private static readonly Brush OnAccentBrush = Frozen(0xFF, 255, 255, 255);
    private static readonly Brush TextBrush = Frozen(0xFF, 245, 245, 247);
    private static readonly Brush MutedBrush = Frozen(0xA6, 235, 235, 245);

    // Tint laid over the blur so white text stays readable even over a bright page behind the switcher.
    private static readonly Brush BlurTint = Vertical(Color.FromArgb(0x8C, 12, 14, 19), Color.FromArgb(0xA8, 8, 9, 13));
    private static readonly Brush AcrylicTint = Frozen(0x38, 8, 9, 13);
    private static readonly Brush OpaqueTint = Vertical(Color.FromRgb(28, 30, 36), Color.FromRgb(18, 19, 24));

    /// <summary>Which backdrop the switcher asks DWM for; tests switch it to compare the two.</summary>
    internal static GlassKind PreferredGlass { get; set; } = GlassKind.Blur;
    internal GlassKind Glass { get; private set; }

    private readonly App app;
    private readonly AltTabGridModel model = new();
    private readonly DwmThumbnailHost thumbnails;
    private readonly WindowDragDropController dragDrop;
    private readonly List<ScreenBoxVisual> screenBoxes = new();
    private readonly Dictionary<nint, List<CardVisual>> cardsByHandle = new();
    private readonly Dictionary<CardKey, CardVisual> cardCache = new();
    private readonly Dictionary<string, ScreenBoxVisual> boxCache = new();
    private readonly List<TouchButton> quickMoveButtons = new();
    private string quickMoveSignature = "";
    private readonly DispatcherTimer altWatchTimer;

    private IReadOnlyList<DisplayInfo> currentDisplays = Array.Empty<DisplayInfo>();
    private DisplayInfo? targetDisplay;
    private DisplayInfo? hoveredScreen;
    private nint hoveredHandle;
    private (int X, int Y)? cursorAtKeyboardSelection;
    private bool stickyMode;
    private readonly List<(nint Handle, uint ProcessId)> recentForeground = new();
    private readonly Dictionary<(nint Handle, uint ProcessId), ImageSource?> icons = new();
    private readonly HashSet<(nint Handle, uint ProcessId)> loadingIcons = new();
    private CancellationTokenSource? viewLifetime;
    private long hookSession, newestHookSession;
    private nint gestureForeground;
    private nint unactivatedForeground;
    private bool committing;
    private bool closingWindow;
    private nint movingWindow;
    private bool snappingDpi;
    private nint paintedSelectedHandle;
    private nint paintedHoveredHandle;
    private bool paintedControlsDisabled;
    private bool cardsVisualsDirty = true;
    private SwitcherMode mode = SwitcherMode.Recent;
    private DisplayInfo? sizingDisplay;
    private double recentThumbHeight = RecentLayout.MaxThumbHeight;
    private (SwitcherMode Mode, bool Single)? appliedLayout;

    /// <summary>Alt+Tab (recent apps in the middle) or Win+Tab (screen map and virtual desktops).</summary>
    internal SwitcherMode Mode => mode;

    /// <summary>Only one screen connected: no screen tags, no move-to-screen bar or digits.</summary>
    internal bool SingleScreen => currentDisplays.Count <= 1;

    public AltTabWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        thumbnails = new DwmThumbnailHost(this, SwitcherRoot);
        dragDrop = new WindowDragDropController(
            SwitcherRoot,
            null,
            HitTestScreenBox,
            SetHoveredScreen,
            OnDragStateChanged,
            DropCardOnScreen,
            DragGhost,
            DragGhostTransform,
            DragGhostTitle,
            DragGhostSubtitle,
            DragGhostTargetBadge,
            DragGhostTargetText,
            display =>
            {
                int number = NumberOf(display);
                return number > 0 ? $"Tela {number} · {display.Name}" : display.Name;
            },
            onItemClick: item =>
            {
                if (item is DesktopWindow win)
                {
                    model.Select(win.Handle);
                    CommitSelection();
                }
            })
        {
            TargetBadgeBrush = AccentBrush,
            TargetTextBrush = OnAccentBrush,
            IdleBadgeBrush = BadgeBg,
            IdleTextBrush = MutedBrush,
            HitTestExtra = HitTestDesktop,
            SetHoveredExtra = SetHoveredDesktop,
            DropOnExtra = DropOnDesktop,
            FormatExtra = FormatDesktopTarget,
            IdleTargetText = "Arraste até uma tela ou área de trabalho"
        };

        altWatchTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        altWatchTimer.Tick += (_, _) =>
        {
            if (!IsVisible || stickyMode || dragDrop.IsDragging) return;
            if (app.TryEndReleasedModifier(hookSession)) CommitSelection();
        };

        SizeChanged += (_, _) =>
        {
            LayoutScreenBoxes();
            thumbnails.UpdatePositions();
        };
        LayoutUpdated += (_, _) => { if (IsVisible && !dragDrop.IsDragging) thumbnails.UpdatePositions(); };
        Deactivated += (_, _) =>
        {
            if (viewLifetime is not { } session || committing || dragDrop.IsDragging || desktopBusy) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (viewLifetime != session || IsActive || committing || dragDrop.IsDragging || desktopBusy) return;
                if (movingWindow != 0 && Native.GetForegroundWindow() == movingWindow) return;
                AppLog.Write($"alttab close: deactivated, foreground={Native.GetForegroundWindow().ToString("X")}");
                CancelSwitcher();
            });
        };
        PreviewKeyDown += OnWindowKeyDown;
        Closing += OnClosing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        long started = Environment.TickCount64;
        Glass = GlassBackdrop.Apply(this, PreferredGlass);
        AppLog.Write($"alttab glass={Glass} in {Environment.TickCount64 - started} ms");
        SwitcherRoot.Background = Glass switch
        {
            GlassKind.Blur => BlurTint,
            GlassKind.SystemAcrylic => AcrylicTint,
            _ => OpaqueTint
        };
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!snappingDpi && targetDisplay != null && IsVisible)
        {
            SnapToDisplay(targetDisplay);
            UpdateLayout();
            LayoutScreenBoxes();
            thumbnails.UpdatePositions();
        }
    }

    internal void LoadPreviewForTest(IReadOnlyList<DisplayInfo> displays, IReadOnlyList<DesktopWindow> windows,
        SwitcherMode previewMode = SwitcherMode.Recent, IReadOnlyList<VirtualDesktopInfo>? desktops = null,
        IReadOnlyList<DesktopWindow>? otherDesktopWindows = null)
    {
        mode = previewMode;
        testDesktops = desktops;
        testOtherDesktopWindows = otherDesktopWindows;
        stickyMode = true;
        hoveredHandle = 0;
        currentDisplays = displays;
        model.Clear();
        model.Load(displays, windows, selectPrevious: true);
        RestoreHint();
        RebuildUi();
    }

    internal nint SelectedHandleForTest => model.SelectedHandle;

    private nint PanelHandle => app.Panel == null ? 0 : new WindowInteropHelper(app.Panel).Handle;

    internal void ObserveForeground()
    {
        nint foreground = Native.GetForegroundWindow();
        if (foreground == 0) return;
        nint owner = Native.GetAncestor(foreground, 3); // GA_ROOTOWNER
        if (owner != 0) foreground = owner;
        if (Native.GetWindowThreadProcessId(foreground, out uint processId) == 0) return;
        if (processId == Environment.ProcessId && foreground != PanelHandle) return;

        var key = (foreground, processId);
        if (recentForeground.Count > 0 && recentForeground[0] == key) return;
        recentForeground.Remove(key);
        recentForeground.Insert(0, key);
        if (recentForeground.Count > 128) recentForeground.RemoveAt(recentForeground.Count - 1);
    }

    private IReadOnlyList<DesktopWindow> ReadSwitcherWindows()
    {
        var windows = Desktop.SwitcherWindows(currentDisplays, PanelHandle);
        var order = recentForeground.Select((key, index) => (key, index)).ToDictionary(pair => pair.key, pair => pair.index);
        return windows.OrderBy(window => order.GetValueOrDefault((window.Handle, window.ProcessId), int.MaxValue)).ToArray();
    }

    /// <summary>
    /// Lays out and renders the switcher once, off-screen and without activation, so the first Alt+Tab after
    /// startup does not pay for JIT, templates and the glass window's first frame. The cards it builds
    /// stay cached for that first session.
    /// </summary>
    internal void WarmUp()
    {
        if (viewLifetime != null || IsVisible) return;
        long started = Environment.TickCount64;
        mode = SwitcherMode.Recent;
        currentDisplays = Desktop.Displays();
        var display = currentDisplays.FirstOrDefault(d => d.Primary) ?? currentDisplays.FirstOrDefault();
        if (display == null) return;
        model.Load(currentDisplays, ReadSwitcherWindows(), selectPrevious: false);
        sizingDisplay = display;
        RestoreHint();
        RebuildUi();
        SnapToDisplay(display);
        targetDisplay = null;
        ShowActivated = false;
        Left = -32000;
        Top = -32000;
        Show();
        UpdateLayout();
        LayoutScreenBoxes();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            ShowActivated = true;
            // A real Alt+Tab may have taken the window over in the meantime; it then owns showing and hiding.
            if (viewLifetime != null) return;
            Hide();
            model.Clear();
            // Probes Explorer's desktop interfaces now, so the first Win+Tab does not wait for it.
            if (app.Preferences.ReplaceWinTab) app.Desktops.List();
            AppLog.Write($"alttab aquecida em {Environment.TickCount64 - started} ms");
        });
    }

    internal void Open(DisplayInfo? preferredDisplay = null, SwitcherMode openMode = SwitcherMode.Recent)
    {
        if (viewLifetime != null) CloseSwitcher();
        viewLifetime = new();
        mode = openMode;
        stickyMode = true;
        currentDisplays = Desktop.Displays();
        model.Load(currentDisplays, ReadSwitcherWindows(), selectPrevious: false);
        ShowSession(preferredDisplay);
    }

    private void BeginKeyboardSession(AltTabCommand command)
    {
        if (command.SessionId <= newestHookSession) return;
        if (viewLifetime != null) CloseSwitcher();
        newestHookSession = hookSession = command.SessionId;
        gestureForeground = command.Foreground;
        mode = command.Mode;
        AppLog.Write($"alttab begin session={command.SessionId} mode={command.Mode} foreground={command.Foreground.ToString("X")}");
        var session = new CancellationTokenSource();
        viewLifetime = session;
        currentDisplays = Desktop.Displays();
        nint owner = Native.GetAncestor(command.Foreground, 3);
        model.BeginKeyboardSession(currentDisplays, ReadSwitcherWindows(), owner != 0 ? owner : command.Foreground,
            command.Kind == AltTabCommandKind.StepBackward ? -1 : 1);

        // Apply any key commands already in the dispatcher queue before showing the window.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (viewLifetime == session && !committing) ShowSession(null);
        });
    }

    private void ShowSession(DisplayInfo? preferredDisplay)
    {
        if (viewLifetime is not { } session) return;
        nint foreground = Native.GetForegroundWindow();
        if (!stickyMode && gestureForeground != 0 && foreground != gestureForeground &&
            Desktop.RootOwner(foreground) != Desktop.RootOwner(gestureForeground) && !app.IsAltTabHookActive)
        {
            AppLog.Write($"alttab close: foreground changed before showing ({gestureForeground.ToString("X")} -> {foreground.ToString("X")})");
            CancelSwitcher();
            return;
        }
        var hostDisplay = currentDisplays.FirstOrDefault(display => display.Id == preferredDisplay?.Id)
            ?? Desktop.DisplayAtCursor(currentDisplays)
            ?? currentDisplays.FirstOrDefault();

        long showStarted = Environment.TickCount64;
        sizingDisplay = hostDisplay;
        RestoreHint();
        RebuildUi();
        if (hostDisplay != null) SnapToDisplay(hostDisplay);
        Show();
        if (hostDisplay != null) SnapToDisplay(hostDisplay);
        UpdateLayout();
        LayoutScreenBoxes();
        Activate();
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle != 0 && Native.GetForegroundWindow() != handle)
        {
            AppLog.Write("alttab focus refused once; retrying with stronger foreground claim");
            Desktop.TryFocusWindow(handle);
        }
        if (handle != 0 && hostDisplay != null)
        {
            var b = hostDisplay.Bounds;
            Native.SetWindowPos(handle, (nint)(-1), b.X, b.Y, b.Width, b.Height, 0x0010);
        }
        nint activeForeground = Native.GetForegroundWindow();
        AppLog.Write($"alttab shown session={hookSession} in {Environment.TickCount64 - showStarted} ms, foreground={activeForeground.ToString("X")} self={handle.ToString("X")}");
        if (activeForeground == 0 && !stickyMode)
        {
            AppLog.Write("alttab close: no foreground window (secure desktop or lock screen)");
            CancelSwitcher();
            return;
        }

        unactivatedForeground = activeForeground != handle ? activeForeground : 0;
        if (hookSession != 0)
            app.SetAltTabHookWindow(hookSession, handle, unactivatedForeground);
        else if (stickyMode)
        {
            hookSession = app.StartPinnedAltTab(handle, mode);
            newestHookSession = Math.Max(newestHookSession, hookSession);
        }

        if (!stickyMode) altWatchTimer.Start();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (viewLifetime != session || !IsVisible) return;
            if (targetDisplay != null) SnapToDisplay(targetDisplay);
            if (!SwitcherRoot.IsMeasureValid || !SwitcherRoot.IsArrangeValid)
            {
                UpdateLayout();
                LayoutScreenBoxes();
            }
            if (!SwitcherRoot.IsMeasureValid || !SwitcherRoot.IsArrangeValid) UpdateLayout();
            RegisterAllThumbnails();
        });
        _ = LoadIconsAsync(session.Token);
        if (mode == SwitcherMode.Screens)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (viewLifetime == session) LoadDesktopWindowCounts(); });
    }

    internal void HandleCommand(AltTabCommand command)
    {
        if (command.Kind == AltTabCommandKind.Expire)
        {
            AppLog.Write($"alttab expire through={command.SessionId} current={hookSession}");
            newestHookSession = Math.Max(newestHookSession, command.SessionId);
            if (hookSession != 0 && hookSession <= command.SessionId) CloseSwitcher();
            return;
        }
        if (command.StartsSession)
        {
            BeginKeyboardSession(command);
            return;
        }
        if (command.SessionId != hookSession || viewLifetime == null || committing) return;

        switch (command.Kind)
        {
            case AltTabCommandKind.StepForward:
            case AltTabCommandKind.MoveRight:
                model.Step(1);
                break;
            case AltTabCommandKind.StepBackward:
            case AltTabCommandKind.MoveLeft:
                model.Step(-1);
                break;
            // Up/Down jump between screens, which only the Win+Tab map shows.
            case AltTabCommandKind.MoveUp:
                if (mode == SwitcherMode.Screens) model.MoveVertical(-1);
                break;
            case AltTabCommandKind.MoveDown:
                if (mode == SwitcherMode.Screens) model.MoveVertical(1);
                break;
            case AltTabCommandKind.MoveToScreen:
                MoveToScreenByNumber(command.ScreenNumber, command.CursorAtPress);
                return;
            case AltTabCommandKind.Commit:
                CommitSelection();
                return;
            case AltTabCommandKind.Cancel:
                AppLog.Write($"alttab close: cancel command, foreground={Native.GetForegroundWindow().ToString("X")}");
                CancelSwitcher();
                return;
        }

        UpdateKeyboardSelection();
    }

    internal void CancelHookSession()
    {
        if (hookSession != 0) CloseSwitcher();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (app.IsAltTabHookActive || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) != 0) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape: CancelSwitcher(); e.Handled = true; break;
            case Key.Enter: CommitSelection(); e.Handled = true; break;
            case Key.Left: model.Step(-1); UpdateKeyboardSelection(); e.Handled = true; break;
            case Key.Right: model.Step(1); UpdateKeyboardSelection(); e.Handled = true; break;
            case Key.Up: if (mode == SwitcherMode.Screens) model.MoveVertical(-1); UpdateKeyboardSelection(); e.Handled = true; break;
            case Key.Down: if (mode == SwitcherMode.Screens) model.MoveVertical(1); UpdateKeyboardSelection(); e.Handled = true; break;
            case >= Key.D1 and <= Key.D9:
                MoveToScreenByNumber(key - Key.D0);
                e.Handled = true;
                break;
            case >= Key.NumPad1 and <= Key.NumPad9:
                MoveToScreenByNumber(key - Key.NumPad0);
                e.Handled = true;
                break;
        }
    }

    private void SnapToDisplay(DisplayInfo display)
    {
        targetDisplay = display;
        if (snappingDpi) return;
        var b = display.Bounds;
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : display.Scale;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : display.Scale;
        if (Native.GetWindowRect(handle, out var currentRect) && currentRect.Pixels == b &&
            Math.Abs(Left - b.X / sx) < 0.5 && Math.Abs(Top - b.Y / sy) < 0.5 &&
            Math.Abs(Width - b.Width / sx) < 0.5 && Math.Abs(Height - b.Height / sy) < 0.5)
        {
            return;
        }
        snappingDpi = true;
        try
        {
            // Move onto the target monitor first so Windows synchronizes PerMonitorV2 DPI immediately.
            Native.SetWindowPos(handle, (nint)(-1), b.X, b.Y, b.Width, b.Height, 0x0010 | 0x0004);
            dpi = VisualTreeHelper.GetDpi(this);
            sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : display.Scale;
            sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : display.Scale;
            Left = b.X / sx;
            Top = b.Y / sy;
            Width = b.Width / sx;
            Height = b.Height / sy;
            Native.SetWindowPos(handle, (nint)(-1), b.X, b.Y, b.Width, b.Height, 0x0010);
        }
        finally
        {
            snappingDpi = false;
        }
    }

    private void RebuildUi()
    {
        dragDrop.Cancel();
        RebuildContent();
    }

    /// <summary>
    /// Builds only what the mode shows: the recent strip for Alt+Tab, the screen map and desktops for Win+Tab. Each
    /// window then has one card and one DWM thumbnail. Does not touch an ongoing drag, so the map can switch to
    /// another desktop's windows while a card is being dragged.
    /// </summary>
    private void RebuildContent()
    {
        thumbnails.Clear();
        cardsByHandle.Clear();
        screenBoxes.Clear();
        cardsVisualsDirty = true;
        var usedCards = new HashSet<CardKey>();
        var usedBoxes = new HashSet<string>();
        bool singleScreen = SingleScreen;
        ApplyModeLayout();

        var topCards = new List<UIElement>(mode == SwitcherMode.Recent ? model.RecentWindows.Count : 0);
        if (mode == SwitcherMode.Recent)
        {
            var aspects = model.RecentWindows.Select(win => RecentLayout.ClampAspect(Desktop.WindowAspect(win.Handle))).ToArray();
            var area = RecentArea();
            recentThumbHeight = RecentLayout.ThumbHeight(aspects, area.Width, area.Height);
            for (int i = 0; i < model.RecentWindows.Count; i++)
            {
                var win = model.RecentWindows[i];
                // "T1" on every card says nothing when there is only one screen.
                int screenNum = singleScreen ? 0 : model.NumberOf(win.DisplayId);
                var card = ReuseOrCreateCard(win, isTopStrip: true, screenNum, boxDisplayId: null, TopRowScroller, usedCards);
                SizeRecentCard(card, aspects[i]);
                topCards.Add(card.CardBorder);
            }
        }
        ReplaceChildren(TopRowHost.Children, topCards);

        TopRowCount.Text = model.RecentWindows.Count == 1 ? "1 aplicativo" : $"{model.RecentWindows.Count} aplicativos";
        EmptyState.Visibility = model.RecentWindows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TopRowScroller.Visibility = model.RecentWindows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var groups = mode == SwitcherMode.Screens ? MapGroups : Array.Empty<AltTabScreenGroup>();
        var boxBorders = new List<UIElement>(groups.Count);
        foreach (var group in groups)
        {
            var box = ReuseOrCreateScreenBox(group);
            usedBoxes.Add(group.Display.Id);
            var boxCards = new List<UIElement>(group.Windows.Count);
            foreach (var win in group.Windows)
                boxCards.Add(ReuseOrCreateCard(win, isTopStrip: false, screenNumber: 0, group.Display.Id, box.Scroller, usedCards).CardBorder);
            ReplaceChildren(box.CardsPanel.Children, boxCards);
            box.CountText.Text = $"{group.Display.Bounds.Width}×{group.Display.Bounds.Height} · {ScreenMapLayout.FormatWindowCount(group.Windows.Count)}";
            box.EmptyHint.Visibility = group.Windows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            screenBoxes.Add(box);
            boxBorders.Add(box.BoxBorder);
        }
        ReplaceChildren(ScreensCanvas.Children, boxBorders);

        // Drop visuals of windows and screens that are gone so the caches only hold what the last session showed.
        foreach (var key in cardCache.Keys.Where(key => !usedCards.Contains(key)).ToArray())
        {
            if (cardCache.Remove(key, out var stale)) Detach(stale.CardBorder);
        }
        foreach (var id in boxCache.Keys.Where(id => !usedBoxes.Contains(id)).ToArray())
            boxCache.Remove(id);
        var liveIcons = ShownWindows.Select(window => (window.Handle, window.ProcessId)).ToHashSet();
        foreach (var key in icons.Keys.Where(key => !liveIcons.Contains(key)).ToArray())
            icons.Remove(key);

        ScreensCountText.Text = currentDisplays.Count == 1 ? "1 tela" : $"{currentDisplays.Count} telas";
        if (mode == SwitcherMode.Screens) RebuildDesktops();

        LayoutScreenBoxes();
        RebuildQuickMoveBar();
        UpdateSelectionAndScroll();
    }

    /// <summary>
    /// Room for the recent apps on the screen the switcher opens on, in DIPs: the screen minus the outer margins, the
    /// title and hint, the section's own header and padding, and some air above and below like the Windows switcher.
    /// </summary>
    private Size RecentArea()
    {
        var display = sizingDisplay ?? targetDisplay;
        double width = display != null ? display.Bounds.Width / display.Scale : ActualWidth > 0 ? ActualWidth : 1440;
        double height = display != null ? display.Bounds.Height / display.Scale : ActualHeight > 0 ? ActualHeight : 900;
        return new Size(Math.Max(200, width - 64 - 34), Math.Max(200, height - 46 - 100 - 64 - 80));
    }

    private void SizeRecentCard(CardVisual card, double aspect)
    {
        double width = RecentLayout.CardWidth(aspect, recentThumbHeight);
        if (Differs(card.CardBorder.Width, width)) card.CardBorder.Width = width;
        if (Differs(card.ThumbBox.Height, recentThumbHeight)) card.ThumbBox.Height = recentThumbHeight;
    }

    /// <summary>Windows that have a card right now: the recent strip, or the map of the desktop being shown.</summary>
    private IEnumerable<DesktopWindow> ShownWindows =>
        mode == SwitcherMode.Recent ? model.RecentWindows : MapGroups.SelectMany(group => group.Windows);

    /// <summary>
    /// Alt+Tab: only the recent apps, in the middle of the screen. Win+Tab: the screen map with the virtual desktops
    /// below it, and the move-to-screen bar when there is more than one screen.
    /// </summary>
    private void ApplyModeLayout()
    {
        var layout = (mode, SingleScreen);
        if (appliedLayout == layout) return;
        appliedLayout = layout;
        bool recent = mode == SwitcherMode.Recent;
        ScreensSectionBorder.Visibility = recent ? Visibility.Collapsed : Visibility.Visible;
        DesktopsSection.Visibility = recent ? Visibility.Collapsed : Visibility.Visible;
        RecentSection.Visibility = recent ? Visibility.Visible : Visibility.Collapsed;
        QuickMoveSection.Visibility = recent || SingleScreen ? Visibility.Collapsed : Visibility.Visible;
        SwitcherTitle.Text = recent ? "Alternar janelas" : "Telas e áreas de trabalho";
        SwitcherShortcut.Text = recent ? "Alt + Tab" : "Win + Tab";
        Grid.SetRow(RecentSection, recent ? 1 : 2);
        RecentSection.VerticalAlignment = recent ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        RecentSection.HorizontalAlignment = recent ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        CenterRecentSectionOnScreen();
    }

    private void HeaderPanelSizeChanged(object sender, SizeChangedEventArgs e) => CenterRecentSectionOnScreen();

    /// <summary>
    /// The centered section sits in the row below the header, so on its own it would land a little below the middle of
    /// the screen. A bottom margin as tall as the header (plus the 2 px the outer margins differ by) moves it to the true middle.
    /// </summary>
    private void CenterRecentSectionOnScreen()
    {
        var margin = mode == SwitcherMode.Recent
            ? new Thickness(0, 0, 0, HeaderPanel.ActualHeight + HeaderPanel.Margin.Bottom + 2)
            : new Thickness(0);
        if (RecentSection.Margin != margin) RecentSection.Margin = margin;
    }

    private CardVisual ReuseOrCreateCard(
        DesktopWindow window, bool isTopStrip, int screenNumber, string? boxDisplayId, FrameworkElement viewport, HashSet<CardKey> used)
    {
        // Alt+Tab has nowhere to drop a card; in Win+Tab it can go to a screen or a desktop.
        bool canDrag = window.CanMove && mode == SwitcherMode.Screens;
        var key = new CardKey(window.Handle, window.ProcessId, isTopStrip, boxDisplayId, canDrag);
        // A repeated key (the enumeration listing a window twice) gets its own uncached card.
        bool firstUse = used.Add(key);
        if (!firstUse || !cardCache.TryGetValue(key, out var card) || !ReferenceEquals(card.Viewport, viewport))
        {
            card = CreateCard(window, isTopStrip, viewport, screenNumber, canDrag);
            if (firstUse)
            {
                if (cardCache.TryGetValue(key, out var previous)) Detach(previous.CardBorder);
                cardCache[key] = card;
            }
        }
        else
        {
            UpdateCardContent(card, window, screenNumber);
        }
        RegisterCardVisual(window.Handle, card);
        return card;
    }

    private void UpdateCardContent(CardVisual card, DesktopWindow window, int screenNumber)
    {
        if (card.Window != window)
        {
            var previous = card.Window;
            card.Window = window;
            card.CardBorder.DataContext = window;
            if (!string.Equals(previous.Title, window.Title, StringComparison.Ordinal))
            {
                card.TitleText.Text = window.Title;
                string closeLabel = $"Fechar {window.Title}";
                card.CloseButton.ToolTip = closeLabel;
                AutomationProperties.SetName(card.CloseButton, closeLabel);
            }
            if (previous.Minimized != window.Minimized || !string.Equals(previous.AppName, window.AppName, StringComparison.Ordinal))
                card.FallbackLabel.Text = FormatFallbackLabel(window);
        }
        if (card.IsTopStrip && card.ScreenNumber != screenNumber)
        {
            card.ScreenNumber = screenNumber;
            if (card.ScreenTag != null && card.ScreenTagText != null)
            {
                if (screenNumber > 0)
                {
                    card.ScreenTagText.Text = $"T{screenNumber}";
                    card.ScreenTag.Visibility = Visibility.Visible;
                }
                else
                {
                    card.ScreenTag.Visibility = Visibility.Collapsed;
                }
            }
        }
        if (card.HeaderIcon.Source == null && icons.TryGetValue((window.Handle, window.ProcessId), out var cachedIcon) && cachedIcon != null)
            SetIcon(card, cachedIcon);
    }

    private static string FormatFallbackLabel(DesktopWindow window) =>
        window.Minimized ? $"{window.AppName} · Min" : window.AppName;

    private ScreenBoxVisual ReuseOrCreateScreenBox(AltTabScreenGroup group)
    {
        string signature = ScreenBoxSignature(group);
        if (boxCache.TryGetValue(group.Display.Id, out var box) && box.Signature == signature)
        {
            box.Display = group.Display;
            box.Layout = null;
            box.BoxBorder.Background = ScreenBoxBg;
            box.BoxBorder.BorderBrush = ScreenBoxBorder;
            box.BoxBorder.BorderThickness = new Thickness(1);
            box.DropBadge.Visibility = Visibility.Collapsed;
            box.Scroller.ScrollToVerticalOffset(0);
            return box;
        }
        if (box != null) box.CardsPanel.Children.Clear();
        box = CreateScreenBox(group, signature);
        boxCache[group.Display.Id] = box;
        return box;
    }

    private string ScreenBoxSignature(AltTabScreenGroup group) =>
        $"{group.Number}|{group.Display.Name}|{group.Display.Primary}|{app.SelectedDisplay?.Id == group.Display.Id}";

    /// <summary>Sets a panel's children to <paramref name="items"/>, leaving it untouched when nothing changed.</summary>
    private static void ReplaceChildren(UIElementCollection children, List<UIElement> items)
    {
        if (children.Count == items.Count)
        {
            bool same = true;
            for (int i = 0; i < items.Count && same; i++) same = ReferenceEquals(children[i], items[i]);
            if (same) return;
        }
        children.Clear();
        foreach (var item in items)
        {
            Detach(item);
            children.Add(item);
        }
    }

    private static void Detach(UIElement element)
    {
        if (VisualTreeHelper.GetParent(element) is Panel parent) parent.Children.Remove(element);
    }

    private ScreenBoxVisual CreateScreenBox(AltTabScreenGroup group, string signature)
    {
        var numberBadge = new Border
        {
            Background = BadgeBg,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 1, 7, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = group.Number.ToString(),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = TextBrush
            }
        };

        var titleText = new TextBlock
        {
            Text = group.Display.Name,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Foreground = TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        bool isPortable = app.SelectedDisplay?.Id == group.Display.Id;
        string roleLabel = isPortable ? "Portátil" : group.Display.Primary ? "Principal" : "";
        var headerLeft = new Grid { VerticalAlignment = VerticalAlignment.Center };
        headerLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(numberBadge, 0);
        Grid.SetColumn(titleText, 1);
        headerLeft.Children.Add(numberBadge);
        headerLeft.Children.Add(titleText);

        if (!string.IsNullOrEmpty(roleLabel))
        {
            var rolePill = new Border
            {
                Background = isPortable ? AccentBrush : BadgeBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = roleLabel,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isPortable ? OnAccentBrush : MutedBrush
                }
            };
            Grid.SetColumn(rolePill, 2);
            headerLeft.Children.Add(rolePill);
        }

        var countText = new TextBlock
        {
            Text = $"{group.Display.Bounds.Width}×{group.Display.Bounds.Height} · {ScreenMapLayout.FormatWindowCount(group.Windows.Count)}",
            FontSize = 11.5,
            Foreground = MutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(countText, 3);
        headerLeft.Children.Add(countText);

        var dropBadge = new Border
        {
            Background = AccentBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = $"Soltar na Tela {group.Number}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = OnAccentBrush
            }
        };

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(dropBadge, 1);
        header.Children.Add(headerLeft);
        header.Children.Add(dropBadge);

        var cardsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Content = cardsPanel
        };
        scroller.ScrollChanged += AnyScrollerChanged;

        var emptyHint = new TextBlock
        {
            Text = "Sem aplicativos — arraste um card para cá",
            Foreground = MutedBrush,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Visibility = group.Windows.Count == 0 ? Visibility.Visible : Visibility.Collapsed
        };

        var bodyHost = new Grid();
        bodyHost.Children.Add(scroller);
        bodyHost.Children.Add(emptyHint);

        var boxGrid = new Grid();
        boxGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        boxGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        Grid.SetRow(bodyHost, 1);
        boxGrid.Children.Add(header);
        boxGrid.Children.Add(bodyHost);

        var border = new Border
        {
            Background = ScreenBoxBg,
            BorderBrush = ScreenBoxBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12, 10, 12, 10),
            ClipToBounds = true,
            Child = boxGrid
        };

        return new ScreenBoxVisual
        {
            Display = group.Display,
            Number = group.Number,
            BoxBorder = border,
            DropBadge = dropBadge,
            Scroller = scroller,
            CardsPanel = cardsPanel,
            CountText = countText,
            EmptyHint = emptyHint,
            Signature = signature
        };
    }

    private void ScreensCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutScreenBoxes();
        thumbnails.UpdatePositions();
    }

    private void LayoutScreenBoxes()
    {
        if (screenBoxes.Count == 0 || ScreensCanvas.ActualWidth < 40 || ScreensCanvas.ActualHeight < 40) return;
        var layouts = ScreenMapLayout.Compute(
            currentDisplays,
            ScreensCanvas.ActualWidth,
            ScreensCanvas.ActualHeight,
            minTileWidth: 200,
            minTileHeight: 130,
            tileGap: 10,
            outerPadding: 2,
            orderFallbackByPosition: true);

        foreach (var layout in layouts)
        {
            var box = screenBoxes.FirstOrDefault(b => b.Display.Id == layout.Display.Id);
            if (box == null) continue;
            box.Layout = layout;
            if (Differs(box.BoxBorder.Width, layout.Width)) box.BoxBorder.Width = layout.Width;
            if (Differs(box.BoxBorder.Height, layout.Height)) box.BoxBorder.Height = layout.Height;
            if (Differs(Canvas.GetLeft(box.BoxBorder), layout.X)) Canvas.SetLeft(box.BoxBorder, layout.X);
            if (Differs(Canvas.GetTop(box.BoxBorder), layout.Y)) Canvas.SetTop(box.BoxBorder, layout.Y);

            double innerW = Math.Max(140, layout.Width - 34);
            int cols = Math.Max(1, (int)(innerW / (ScreenCardMinWidth + 8)));
            double cardW = Math.Clamp((innerW - cols * 8) / cols, ScreenCardMinWidth, ScreenCardMaxWidth);
            foreach (var child in box.CardsPanel.Children.OfType<Border>())
                if (Differs(child.Width, cardW)) child.Width = cardW;
        }
    }

    /// <summary>
    /// True when a layout value must be written. An unset Width/Height/Canvas.Left is NaN, and NaN compares false
    /// with everything, so a plain <c>Math.Abs(a - b) &gt; 0.01</c> would never size a freshly built screen box: it then
    /// shrinks to its content and an empty screen collapses onto its neighbor.
    /// </summary>
    internal static bool Differs(double current, double target) => !(Math.Abs(current - target) <= 0.01);

    private CardVisual CreateCard(DesktopWindow window, bool isTopStrip, FrameworkElement viewport, int screenNumber, bool canDrag)
    {
        var iconImage = new Image
        {
            Width = isTopStrip ? 20 : 16,
            Height = isTopStrip ? 20 : 16,
            Margin = new Thickness(isTopStrip ? 4 : 0, 0, isTopStrip ? 8 : 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleText = new TextBlock
        {
            Text = window.Title,
            FontWeight = FontWeights.SemiBold,
            FontSize = isTopStrip ? 14 : 12,
            Foreground = TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var header = new Grid
        {
            Height = isTopStrip ? RecentLayout.HeaderHeight - 6 : 24,
            Margin = new Thickness(0, 0, 0, isTopStrip ? 6 : 5),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleText, 1);
        header.Children.Add(iconImage);
        header.Children.Add(titleText);

        Border? screenTag = null;
        TextBlock? screenTagText = null;
        if (isTopStrip)
        {
            screenTagText = new TextBlock
            {
                Text = screenNumber > 0 ? $"T{screenNumber}" : "",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            screenTag = new Border
            {
                Background = BadgeBg,
                CornerRadius = new CornerRadius(6),
                Height = 18,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = screenNumber > 0 ? Visibility.Visible : Visibility.Collapsed,
                Child = screenTagText
            };
            Grid.SetColumn(screenTag, 2);
            header.Children.Add(screenTag);
        }

        string closeLabel = $"Fechar {window.Title}";
        var closeButton = new TouchButton
        {
            Style = (Style)SwitcherRoot.FindResource("GlassCardCloseButton"),
            ToolTip = closeLabel
        };
        AutomationProperties.SetName(closeButton, closeLabel);
        Grid.SetColumn(closeButton, 3);
        header.Children.Add(closeButton);

        var fallbackStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6)
        };
        var fallbackIcon = new Image
        {
            Width = isTopStrip ? 26 : 22,
            Height = isTopStrip ? 26 : 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var fallbackLabel = new TextBlock
        {
            Text = FormatFallbackLabel(window),
            Foreground = MutedBrush,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        fallbackStack.Children.Add(fallbackIcon);
        fallbackStack.Children.Add(fallbackLabel);

        var thumbBox = new Border
        {
            Height = isTopStrip ? recentThumbHeight : ScreenCardThumbHeight,
            Background = ThumbBg,
            CornerRadius = new CornerRadius(isTopStrip ? 6 : 9),
            ClipToBounds = true,
            Child = fallbackStack
        };

        var cardStack = new StackPanel();
        cardStack.Children.Add(header);
        cardStack.Children.Add(thumbBox);

        var cardBorder = new Border
        {
            Width = isTopStrip ? RecentLayout.CardWidth(RecentLayout.DefaultAspect, recentThumbHeight) : ScreenCardMinWidth,
            Background = CardBg,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(isTopStrip ? 10 : 14),
            Padding = new Thickness(PaddingOf(isTopStrip)),
            Margin = isTopStrip ? new Thickness(RecentLayout.Gap / 2) : new Thickness(0, 0, 8, 8),
            Cursor = Cursors.Hand,
            DataContext = window,
            Child = cardStack
        };

        dragDrop.AttachItem(cardBorder, dragHandle: null, () => cardBorder.DataContext, () =>
            cardBorder.DataContext is DesktopWindow w ? (w.Title, w.AppName) : ("", ""), canDrag);
        // Hover only highlights the card; the selection changes on click (or keyboard), never by passing the mouse over it.
        cardBorder.MouseEnter += (_, _) =>
        {
            if (!dragDrop.IsDragging) SetHoveredWindow(window.Handle);
        };
        cardBorder.MouseLeave += (_, _) =>
        {
            if (hoveredHandle == window.Handle) SetHoveredWindow(0);
        };

        var card = new CardVisual
        {
            Window = window,
            CardBorder = cardBorder,
            TitleText = titleText,
            ThumbBox = thumbBox,
            FallbackView = fallbackStack,
            FallbackLabel = fallbackLabel,
            HeaderIcon = iconImage,
            FallbackIcon = fallbackIcon,
            Viewport = viewport,
            CloseButton = closeButton,
            ScreenTag = screenTag,
            ScreenTagText = screenTagText,
            ScreenNumber = screenNumber,
            IsTopStrip = isTopStrip
        };
        closeButton.Click += (_, _) => CloseCardWindow(card.Window);
        SetIcon(card, icons.GetValueOrDefault((window.Handle, window.ProcessId)));
        return card;
    }

    private static void SetIcon(CardVisual card, ImageSource? icon)
    {
        card.HeaderIcon.Source = card.FallbackIcon.Source = icon;
        card.HeaderIcon.Visibility = card.FallbackIcon.Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadIconsAsync(CancellationToken cancellationToken)
    {
        var pending = new List<DesktopWindow>();
        foreach (var window in ShownWindows)
        {
            var key = (window.Handle, window.ProcessId);
            if (!cardsByHandle.ContainsKey(window.Handle)) continue;
            if (icons.TryGetValue(key, out var existing) && existing != null) continue;
            if (loadingIcons.Add(key)) pending.Add(window);
        }
        if (pending.Count == 0) return;

        using var gate = new SemaphoreSlim(4);
        var tasks = new Task[pending.Count];
        for (int i = 0; i < pending.Count; i++)
            tasks[i] = LoadSingleIconAsync(pending[i], gate, cancellationToken);
        await Task.WhenAll(tasks);
    }

    private async Task LoadSingleIconAsync(DesktopWindow window, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        var key = (window.Handle, window.ProcessId);
        bool entered = false;
        try
        {
            await gate.WaitAsync(cancellationToken);
            entered = true;
            var icon = await Task.Run(() => Desktop.WindowIcon(window.Handle, window.ProcessId), cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            // A busy app may not answer this time; keep the icon it gave before instead of blanking the card.
            if (icon == null && icons.TryGetValue(key, out var previous) && previous != null) return;
            icons[key] = icon;
            if (!cardsByHandle.TryGetValue(window.Handle, out var cards)) return;
            foreach (var card in cards)
            {
                if (card.Window.ProcessId == window.ProcessId) SetIcon(card, icon);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (entered) gate.Release();
            if (!cancellationToken.IsCancellationRequested) loadingIcons.Remove(key);
        }
    }

    private void RegisterCardVisual(nint handle, CardVisual card)
    {
        if (!cardsByHandle.TryGetValue(handle, out var list))
        {
            list = new List<CardVisual>(2);
            cardsByHandle[handle] = list;
        }
        list.Add(card);
    }

    private void RegisterAllThumbnails()
    {
        if (!IsVisible) return;
        thumbnails.Clear();
        foreach (var list in cardsByHandle.Values)
        {
            foreach (var card in list)
            {
                thumbnails.TryRegister(card.Window.Handle, card.ThumbBox, card.FallbackView, card.Viewport);
            }
        }
        thumbnails.UpdatePositions();
    }

    /// <summary>
    /// Builds the per-screen move buttons only when the screens change; selection changes (every Tab press) just
    /// toggle which buttons are enabled.
    /// </summary>
    private void RebuildQuickMoveBar()
    {
        string signature = string.Join("\n", currentDisplays.Select(display => display.Id + "|" + display.Name));
        if (signature != quickMoveSignature || QuickMoveBar.Children.Count != quickMoveButtons.Count + 1)
        {
            quickMoveSignature = signature;
            quickMoveButtons.Clear();
            QuickMoveBar.Children.Clear();
            QuickMoveBar.Children.Add(new TextBlock
            {
                Text = "Mover selecionada:",
                Foreground = MutedBrush,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 4)
            });
            for (int i = 0; i < currentDisplays.Count; i++)
            {
                int index = i, num = i + 1;
                var btn = new TouchButton
                {
                    Content = $"{num} · {currentDisplays[i].Name}",
                    MinHeight = 38,
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 0, 8, 4),
                    ToolTip = $"Mover a janela para a tela {num} e dar foco a ela (ou pressione {num})"
                };
                btn.Click += (_, _) =>
                {
                    // Read the display at click time: its bounds may have changed since the button was built.
                    if (model.SelectedWindow is { } win && index < currentDisplays.Count)
                        MoveWindowInSwitcher(win, currentDisplays[index]);
                };
                quickMoveButtons.Add(btn);
                QuickMoveBar.Children.Add(btn);
            }
        }

        var selected = model.SelectedWindow;
        for (int i = 0; i < quickMoveButtons.Count; i++)
        {
            bool isCurrent = selected?.DisplayId == currentDisplays[i].Id;
            quickMoveButtons[i].IsEnabled = selected?.CanMove == true && !isCurrent && movingWindow == 0 && !closingWindow;
        }
    }

    private void SetHoveredWindow(nint handle)
    {
        if (hoveredHandle == handle) return;
        hoveredHandle = handle;
        UpdateCardVisuals(scrollSelectedIntoView: false, rebuildQuickBar: false);
    }

    private void UpdateSelectionAndScroll()
    {
        hoveredHandle = 0;
        UpdateCardVisuals(scrollSelectedIntoView: true, rebuildQuickBar: true);
    }

    private void UpdateKeyboardSelection()
    {
        // A stationary cursor over another card should not undo explicit keyboard navigation.
        cursorAtKeyboardSelection = Native.GetCursorPos(out var cursor) ? (cursor.X, cursor.Y) : null;
        if (IsVisible) UpdateSelectionAndScroll();
    }

    internal DesktopWindow? WindowAtSwitcherPoint(Point point)
    {
        for (var hit = SwitcherRoot.InputHitTest(point) as DependencyObject; hit != null && hit != SwitcherRoot;
             hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit))
        {
            if (hit is Border card && card.ReadLocalValue(DataContextProperty) is DesktopWindow window)
                return window;
        }
        return null;
    }

    private void MoveToScreenByNumber(int number, (int X, int Y)? cursorAtPress = null)
    {
        if (closingWindow || committing || movingWindow != 0 || dragDrop.IsDragging) return;
        // Alt+Tab does not move windows, and with one screen every window is already on it.
        if (mode == SwitcherMode.Recent || SingleScreen) return;
        if (model.DisplayForDigit(number) is not { } display)
        {
            HintText.Text = $"A tela {number} não está conectada.";
            return;
        }

        if (cursorAtPress == null && Native.GetCursorPos(out var cursor)) cursorAtPress = (cursor.X, cursor.Y);
        DesktopWindow? window = null;
        if (IsVisible && cursorAtPress is { } point && cursorAtPress != cursorAtKeyboardSelection)
            window = WindowAtSwitcherPoint(SwitcherRoot.PointFromScreen(new Point(point.X, point.Y)));
        window ??= model.SelectedWindow;
        if (window == null) return;
        if (window.CanMove && window.DisplayId != display.Id)
        {
            MoveWindowInSwitcher(window, display);
            return;
        }

        model.Select(window.Handle);
        if (IsVisible) UpdateCardVisuals(scrollSelectedIntoView: false, rebuildQuickBar: true);
        HintText.Text = window.CanMove ? $"A janela já está na tela {number}." : "Essa janela não pode ser movida pelo Alt+Tab.";
    }

    private void UpdateCardVisuals(bool scrollSelectedIntoView, bool rebuildQuickBar)
    {
        nint selectedHandle = model.SelectedWindow?.Handle ?? 0;
        bool controlsDisabled = closingWindow || movingWindow != 0 || committing;

        if (!cardsVisualsDirty && paintedControlsDisabled == controlsDisabled)
        {
            UpdateCardsForHandle(paintedSelectedHandle, selectedHandle, controlsDisabled, scrollSelectedIntoView);
            if (paintedHoveredHandle != paintedSelectedHandle)
                UpdateCardsForHandle(paintedHoveredHandle, selectedHandle, controlsDisabled, scrollSelectedIntoView);
            if (selectedHandle != paintedSelectedHandle && selectedHandle != paintedHoveredHandle)
                UpdateCardsForHandle(selectedHandle, selectedHandle, controlsDisabled, scrollSelectedIntoView);
            if (hoveredHandle != paintedSelectedHandle && hoveredHandle != paintedHoveredHandle && hoveredHandle != selectedHandle)
                UpdateCardsForHandle(hoveredHandle, selectedHandle, controlsDisabled, scrollSelectedIntoView);
        }
        else
        {
            foreach (var pair in cardsByHandle)
                ApplyCardState(pair.Key, pair.Value, selectedHandle, controlsDisabled, scrollSelectedIntoView);
            cardsVisualsDirty = false;
        }

        paintedSelectedHandle = selectedHandle;
        paintedHoveredHandle = hoveredHandle;
        paintedControlsDisabled = controlsDisabled;

        if (rebuildQuickBar) RebuildQuickMoveBar();
    }

    private void UpdateCardsForHandle(nint handle, nint selectedHandle, bool controlsDisabled, bool scrollSelectedIntoView)
    {
        if (handle != 0 && cardsByHandle.TryGetValue(handle, out var cards))
            ApplyCardState(handle, cards, selectedHandle, controlsDisabled, scrollSelectedIntoView);
    }

    private void ApplyCardState(nint handle, List<CardVisual> cards, nint selectedHandle, bool controlsDisabled, bool scrollSelectedIntoView)
    {
        bool isSelected = selectedHandle != 0 && handle == selectedHandle;
        bool isHovered = hoveredHandle != 0 && handle == hoveredHandle;
        // The ring grows inward so the card's content and its live thumbnail do not shift.
        bool ringed = isHovered || isSelected;
        var bg = isHovered ? CardHoverBg : isSelected ? CardSelectedBg : CardBg;
        var border = isHovered ? CardHoverBorder : isSelected ? AccentBrush : CardBorderBrush;
        var thickness = new Thickness(ringed ? 2 : 1);
        foreach (var card in cards)
        {
            var padding = new Thickness(ringed ? PaddingOf(card.IsTopStrip) - 1 : PaddingOf(card.IsTopStrip));
            if (card.CloseButton.IsEnabled == controlsDisabled) card.CloseButton.IsEnabled = !controlsDisabled;
            if (!ReferenceEquals(card.CardBorder.Background, bg)) card.CardBorder.Background = bg;
            if (!ReferenceEquals(card.CardBorder.BorderBrush, border)) card.CardBorder.BorderBrush = border;
            if (card.CardBorder.BorderThickness != thickness) card.CardBorder.BorderThickness = thickness;
            if (card.CardBorder.Padding != padding) card.CardBorder.Padding = padding;
            if (scrollSelectedIntoView && isSelected) card.CardBorder.BringIntoView();
        }
    }

    private static double PaddingOf(bool isTopStrip) => isTopStrip ? RecentLayout.CardPadding : CardPadding;

    private DisplayInfo? HitTestScreenBox(Point pointInHost)
    {
        foreach (var box in screenBoxes)
        {
            if (!SwitcherRoot.IsAncestorOf(box.BoxBorder) ||
                box.BoxBorder.ActualWidth < 1 || box.BoxBorder.ActualHeight < 1)
                continue;
            Point local = SwitcherRoot.TranslatePoint(pointInHost, box.BoxBorder);
            if (local.X >= 0 && local.Y >= 0 &&
                local.X <= box.BoxBorder.ActualWidth &&
                local.Y <= box.BoxBorder.ActualHeight)
                return box.Display;
        }
        return null;
    }

    private void SetHoveredScreen(DisplayInfo? display)
    {
        if (hoveredScreen?.Id == display?.Id) return;
        hoveredScreen = display;
        foreach (var box in screenBoxes)
        {
            bool hovered = display != null && box.Display.Id == display.Id;
            box.BoxBorder.Background = hovered ? ScreenBoxHoverBg : ScreenBoxBg;
            box.BoxBorder.BorderBrush = hovered ? AccentBrush : ScreenBoxBorder;
            box.BoxBorder.BorderThickness = new Thickness(hovered ? 2 : 1);
            box.DropBadge.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnDragStateChanged(bool active)
    {
        if (active)
        {
            stickyMode = true;
            altWatchTimer.Stop();
            app.PinAltTab(hookSession);
            // Hide DWM thumbnails while the WPF drag ghost glides so DWM does not render above the ghost.
            thumbnails.SetAllHidden(true);
            HintText.Text = "Solte sobre uma tela para mover e focar a janela.";
            HintText.Foreground = AccentTextBrush;
        }
        else
        {
            thumbnails.SetAllHidden(false);
            RestoreHint();
            ResetDesktopViewAfterDrag();
        }
        if (mode == SwitcherMode.Screens) UpdateDesktopCards();
    }

    private void RestoreHint()
    {
        HintText.Text = mode == SwitcherMode.Recent
            ? (stickyMode ? RecentPinnedHint : RecentKeyboardHint)
            : stickyMode ? ScreensPinnedHint : SingleScreen ? ScreensSingleKeyboardHint : ScreensKeyboardHint;
        HintText.Foreground = MutedBrush;
    }

    private void DropCardOnScreen(object rawItem, DisplayInfo display)
    {
        if (rawItem is not DesktopWindow window) return;
        // While a dragged card rested on another desktop the map showed that desktop: the screen is one of its screens.
        // Dropping on one of its screens takes the user to that desktop too, with the window focused.
        if (viewedDesktop is { } desktop) _ = MoveWindowToDesktopAsync(window, desktop, display, follow: true);
        else MoveWindowInSwitcher(window, display);
    }

    private async void CloseCardWindow(DesktopWindow window)
    {
        if (closingWindow || movingWindow != 0 || committing || dragDrop.IsDragging || viewLifetime is not { } session) return;

        stickyMode = true;
        altWatchTimer.Stop();
        app.PinAltTab(hookSession);
        closingWindow = true;
        UpdateCardVisuals(scrollSelectedIntoView: false, rebuildQuickBar: true);
        HintText.Text = "Aguardando o fechamento da janela…";

        string status;
        try
        {
            bool closed = await Desktop.RequestCloseAsync(window, PanelHandle, session.Token);
            status = closed ? "Janela fechada." : "A janela continua aberta. Responda no aplicativo se houver uma confirmação.";
        }
        catch (OperationCanceledException) { return; }
        catch (InvalidOperationException ex) { status = ex.Message; }

        if (viewLifetime != session) return;
        closingWindow = false;
        RefreshSwitcherWindows(session, status);
    }

    private async void MoveWindowInSwitcher(DesktopWindow window, DisplayInfo display)
    {
        if (!window.CanMove || closingWindow || committing || viewLifetime is not { } session) return;
        if (movingWindow != 0)
        {
            HintText.Text = "Aguarde a movimentação da janela.";
            return;
        }

        stickyMode = true;
        altWatchTimer.Stop();
        app.PinAltTab(hookSession);
        model.Select(window.Handle);
        movingWindow = window.Handle;
        app.SetAltTabMovementWindow(hookSession, movingWindow);
        if (IsVisible) UpdateSelectionAndScroll();
        string? failure = null;
        AppLog.Write($"alttab mover app={window.AppName} hwnd={window.Handle:X} para tela {NumberOf(display)} ({display.Name})");
        try { await Desktop.MoveAsync(window, display, maximize: false); }
        catch (InvalidOperationException ex) { failure = ex.Message; }
        if (viewLifetime != session) return;

        if (failure == null)
        {
            await ActivateAndCloseAsync(window, session);
            return;
        }

        if (IsVisible && !IsActive)
        {
            if (Native.GetForegroundWindow() == movingWindow) Activate();
            if (!IsActive)
            {
                CancelSwitcher();
                return;
            }
        }

        movingWindow = 0;
        app.SetAltTabMovementWindow(hookSession, 0);

        RefreshSwitcherWindows(session, failure);
    }

    private void RefreshSwitcherWindows(CancellationTokenSource session, string status)
    {
        currentDisplays = Desktop.Displays();
        model.Load(currentDisplays, ReadSwitcherWindows(), selectPrevious: false);
        if (!IsVisible) return;

        double topOffset = TopRowScroller.VerticalOffset;
        RebuildUi();
        UpdateLayout();
        TopRowScroller.ScrollToVerticalOffset(topOffset);
        RegisterAllThumbnails();
        HintText.Text = status;
        _ = LoadIconsAsync(session.Token);
        if (mode == SwitcherMode.Screens) LoadDesktopWindowCounts();
    }

    private int NumberOf(DisplayInfo display)
    {
        for (int i = 0; i < currentDisplays.Count; i++)
            if (currentDisplays[i].Id == display.Id) return i + 1;
        return 0;
    }

    private void CommitSelection()
    {
        if (committing || closingWindow || movingWindow != 0 || viewLifetime is not { } session) return;
        if (model.SelectedWindow is { } selected) _ = ActivateAndCloseAsync(selected, session);
        else CloseSwitcher();
    }

    private async Task ActivateAndCloseAsync(DesktopWindow selected, CancellationTokenSource session)
    {
        nint selfHandle = IsVisible ? new WindowInteropHelper(this).Handle : 0;
        nint origin = selfHandle != 0 && Native.GetForegroundWindow() == selfHandle
            ? selfHandle
            : (unactivatedForeground != 0 ? unactivatedForeground : gestureForeground);
        var cancellationToken = session.Token;
        committing = true;
        app.EndAltTab(hookSession);
        altWatchTimer.Stop();
        try
        {
            AppLog.Write($"alttab ativar app={selected.AppName} hwnd={selected.Handle:X} session={hookSession}");
            await Desktop.ActivateAsync(selected, PanelHandle, origin, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            AppLog.Write($"alttab ativada app={selected.AppName} foreground={Native.GetForegroundWindow():X}");
            if (viewLifetime == session) app.Sender.ObserveForeground();
        }
        catch (OperationCanceledException) { AppLog.Write($"alttab ativação cancelada app={selected.AppName}"); }
        catch (TimeoutException)
        {
            AppLog.Write($"alttab ativação sem resposta em 2 s app={selected.AppName}");
            if (viewLifetime == session && app.Panel != null)
                app.Panel.Status("O Windows não respondeu ao pedido de foco.");
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Write($"alttab ativação falhou app={selected.AppName}: {ex.Message}");
            if (viewLifetime == session && app.Panel != null) app.Panel.Status(ex.Message);
        }
        finally
        {
            if (viewLifetime == session) CloseSwitcher();
        }
    }

    private void CancelSwitcher() => CloseSwitcher();

    private void CloseSwitcher(bool hide = true)
    {
        viewLifetime?.Cancel();
        viewLifetime?.Dispose();
        viewLifetime = null;
        app.EndAltTab(hookSession);
        hookSession = 0;
        gestureForeground = 0;
        unactivatedForeground = 0;
        movingWindow = 0;
        committing = false;
        closingWindow = false;
        stickyMode = false;
        altWatchTimer.Stop();
        dragDrop.Cancel();
        thumbnails.Clear();
        model.Clear();
        // Icons stay cached for the next session (RebuildUi drops closed windows); they are refreshed in the background.
        loadingIcons.Clear();
        hoveredScreen = null;
        hoveredHandle = 0;
        paintedSelectedHandle = 0;
        paintedHoveredHandle = 0;
        paintedControlsDisabled = false;
        cardsVisualsDirty = true;
        cursorAtKeyboardSelection = null;
        targetDisplay = null;
        ResetDesktopState();
        if (hide && IsVisible) Hide();
    }

    private void AnyScrollerChanged(object sender, ScrollChangedEventArgs e) => thumbnails.UpdatePositions();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!app.Exiting)
        {
            e.Cancel = true;
            CloseSwitcher();
            return;
        }
        CloseSwitcher(hide: false);
        thumbnails.Dispose();
    }

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Vertical(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>White rim that is brighter along the top edge, like light on the edge of a glass sheet.</summary>
    private static LinearGradientBrush Edge(byte topAlpha, byte bottomAlpha) =>
        Vertical(Color.FromArgb(topAlpha, 255, 255, 255), Color.FromArgb(bottomAlpha, 255, 255, 255));
}
