using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>Handles unified mouse and touch drag-and-drop from window cards onto screen map tiles.</summary>
internal sealed class WindowDragDropController
{
    internal const double MouseDragThreshold = 6;
    internal const double TouchMoveTolerance = 10;
    internal const long HoldDelayMs = 240;

    private static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached(
        "Attached", typeof(bool), typeof(WindowDragDropController), new PropertyMetadata(false));

    private sealed class PendingMouse(FrameworkElement card, object item, (string Title, string Subtitle) labels, Point start, bool canDrag)
    {
        internal readonly FrameworkElement Card = card;
        internal readonly object Item = item;
        internal readonly (string Title, string Subtitle) Labels = labels;
        internal readonly bool CanDrag = canDrag;
        internal readonly Point Start = start;
    }

    private sealed class PendingTouchHold(FrameworkElement card, object item, (string Title, string Subtitle) labels, TouchDevice device, Point start, long startedAt)
    {
        internal readonly FrameworkElement Card = card;
        internal readonly object Item = item;
        internal readonly (string Title, string Subtitle) Labels = labels;
        internal readonly TouchDevice Device = device;
        internal readonly Point Start = start;
        internal readonly long StartedAt = startedAt;
        internal Point Current = start;
    }

    private sealed class ActiveDrag(FrameworkElement card, object item, bool isTouch, TouchDevice? touchDevice)
    {
        internal readonly FrameworkElement Card = card;
        internal readonly object Item = item;
        internal readonly bool IsTouch = isTouch;
        internal readonly TouchDevice? TouchDevice = touchDevice;
        internal DisplayInfo? Target;
        internal object? ExtraTarget;
        internal bool HasTargetBadge;
    }

    private readonly FrameworkElement host;
    private readonly Func<Point, DisplayInfo?> hitTestDisplay;
    private readonly Action<DisplayInfo?> setHoveredDisplay;
    private readonly Action<bool> setDragActive;
    private readonly Action<object, DisplayInfo> onDrop;
    private readonly Action<object>? onItemClick;
    private readonly Border ghost;
    private readonly TranslateTransform ghostTransform;
    private readonly TextBlock ghostTitle;
    private readonly TextBlock ghostSubtitle;
    private readonly Border ghostTargetBadge;
    private readonly TextBlock ghostTargetText;
    private readonly Func<DisplayInfo, string> formatTarget;
    private readonly Func<long> clock;
    private readonly Func<bool> isLeftMousePressed;
    private readonly Func<MouseEventArgs, Point> readMousePosition;
    private readonly Func<bool> captureMouse;
    private readonly Action releaseMouse;
    private readonly DispatcherTimer holdTimer;

    private PendingMouse? pendingMouse;
    private PendingTouchHold? pendingTouch;
    private ActiveDrag? activeDrag;

    private static readonly SolidColorBrush AccentBrush = Frozen(157, 229, 203);
    private static readonly SolidColorBrush DarkInkBrush = Frozen(16, 43, 35);
    private static readonly SolidColorBrush SurfaceBrush = Frozen(38, 59, 77);
    private static readonly SolidColorBrush MutedBrush = Frozen(189, 205, 217);

    internal bool IsDragging => activeDrag != null;

    /// <summary>Colors of the ghost's target badge; each window can match its own palette.</summary>
    internal Brush TargetBadgeBrush { get; init; } = AccentBrush;
    internal Brush TargetTextBrush { get; init; } = DarkInkBrush;
    internal Brush IdleBadgeBrush { get; init; } = SurfaceBrush;
    internal Brush IdleTextBrush { get; init; } = MutedBrush;

    /// <summary>
    /// Optional drop targets besides screens (the Win+Tab virtual desktops). Hit-tested before the screens; the
    /// target object must implement value equality so hovering the same target is not reported again.
    /// </summary>
    internal Func<Point, object?>? HitTestExtra { get; init; }
    internal Action<object?>? SetHoveredExtra { get; init; }
    internal Action<object, object>? DropOnExtra { get; init; }
    internal Func<object, string>? FormatExtra { get; init; }
    internal string IdleTargetText { get; init; } = "Arraste até uma tela";

    internal WindowDragDropController(
        FrameworkElement host,
        ScrollViewer? scroller,
        Func<Point, DisplayInfo?> hitTestDisplay,
        Action<DisplayInfo?> setHoveredDisplay,
        Action<bool> setDragActive,
        Action<object, DisplayInfo> onDrop,
        Border ghost,
        TranslateTransform ghostTransform,
        TextBlock ghostTitle,
        TextBlock ghostSubtitle,
        Border ghostTargetBadge,
        TextBlock ghostTargetText,
        Func<DisplayInfo, string> formatTarget,
        Func<long>? clock = null,
        Func<bool>? isLeftMousePressed = null,
        Func<MouseEventArgs, Point>? readMousePosition = null,
        Func<bool>? captureMouse = null,
        Action? releaseMouse = null,
        Action<object>? onItemClick = null)
    {
        this.host = host;
        this.hitTestDisplay = hitTestDisplay;
        this.setHoveredDisplay = setHoveredDisplay;
        this.setDragActive = setDragActive;
        this.onDrop = onDrop;
        this.onItemClick = onItemClick;
        this.ghost = ghost;
        this.ghostTransform = ghostTransform;
        this.ghostTitle = ghostTitle;
        this.ghostSubtitle = ghostSubtitle;
        this.ghostTargetBadge = ghostTargetBadge;
        this.ghostTargetText = ghostTargetText;
        this.formatTarget = formatTarget;
        this.clock = clock ?? (() => Environment.TickCount64);
        this.isLeftMousePressed = isLeftMousePressed ?? (() => Mouse.LeftButton == MouseButtonState.Pressed);
        this.readMousePosition = readMousePosition ?? (e => e.GetPosition(host));
        this.captureMouse = captureMouse ?? (() => host.CaptureMouse());
        this.releaseMouse = releaseMouse ?? (() => { if (host.IsMouseCaptured) host.ReleaseMouseCapture(); });

        holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        holdTimer.Tick += (_, _) => Tick();

        host.PreviewMouseMove += HostMouseMove;
        host.PreviewMouseLeftButtonUp += HostMouseUp;
        host.LostMouseCapture += (_, _) => { if (pendingMouse != null || activeDrag is { IsTouch: false }) Cancel(); };

        host.PreviewTouchMove += HostTouchMove;
        host.PreviewTouchUp += HostTouchUp;
        host.LostTouchCapture += (_, e) => { if (activeDrag is { IsTouch: true } d && e.TouchDevice == d.TouchDevice) Cancel(); };

        host.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (activeDrag != null || pendingMouse != null || pendingTouch != null))
            {
                Cancel();
                e.Handled = true;
            }
        };
        host.IsVisibleChanged += (_, _) => { if (!host.IsVisible) Cancel(); };
        host.Unloaded += (_, _) => Cancel();

        if (scroller != null)
            scroller.ManipulationStarting += (_, _) => CancelPendingTouch();
    }

    internal void AttachItem(
        FrameworkElement card,
        FrameworkElement? dragHandle,
        Func<object?> getItem,
        Func<(string Title, string Subtitle)> getLabels, bool canDrag = true)
    {
        if ((bool)card.GetValue(AttachedProperty)) return;
        card.SetValue(AttachedProperty, true);

        if (dragHandle != null)
        {
            dragHandle.PreviewTouchDown += (_, e) =>
            {
                if (!canDrag || activeDrag != null || pendingMouse != null || pendingTouch != null) return;
                var item = getItem();
                if (item == null) return;
                e.Handled = true;
                if (!host.CaptureTouch(e.TouchDevice)) return;
                var pos = e.GetTouchPoint(host).Position;
                BeginDrag(card, item, getLabels(), pos, isTouch: true, e.TouchDevice);
            };
        }

        card.PreviewTouchDown += (_, e) =>
        {
            if (activeDrag != null || pendingMouse != null || pendingTouch != null) return;
            var source = e.OriginalSource as DependencyObject;
            if (IsInsideInteractiveControl(source, card) || (dragHandle != null && IsInsideElement(source, dragHandle, card))) return;
            var item = getItem();
            if (item == null) return;
            var pos = e.GetTouchPoint(host).Position;
            pendingTouch = new PendingTouchHold(card, item, getLabels(), e.TouchDevice, pos, clock());
            if (canDrag) holdTimer.Start();
        };

        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
            if (activeDrag != null || pendingMouse != null || pendingTouch != null) return;
            if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject, card)) return;
            var item = getItem();
            if (item == null) return;
            if (!captureMouse()) return;
            pendingMouse = new PendingMouse(card, item, getLabels(), readMousePosition(e), canDrag);
            e.Handled = true;
        };
    }

    internal void Tick()
    {
        if (pendingTouch == null)
        {
            holdTimer.Stop();
            return;
        }
        if (clock() - pendingTouch.StartedAt < HoldDelayMs) return;
        holdTimer.Stop();
        var hold = pendingTouch;
        pendingTouch = null;
        if (!host.CaptureTouch(hold.Device)) return;
        BeginDrag(hold.Card, hold.Item, hold.Labels, hold.Current, isTouch: true, hold.Device);
    }

    internal void Cancel()
    {
        CancelPendingTouch();
        pendingMouse = null;
        var drag = activeDrag;
        activeDrag = null;
        if (drag != null)
        {
            drag.Card.Opacity = 1;
            setHoveredDisplay(null);
            SetHoveredExtra?.Invoke(null);
            setDragActive(false);
            ghost.Visibility = Visibility.Collapsed;
            if (drag.TouchDevice?.Captured == host) host.ReleaseTouchCapture(drag.TouchDevice);
        }
        releaseMouse();
    }

    private void CancelPendingTouch()
    {
        holdTimer.Stop();
        pendingTouch = null;
    }

    private void HostMouseMove(object sender, MouseEventArgs e)
    {
        if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
        if (pendingMouse != null)
        {
            if (!isLeftMousePressed()) { Cancel(); return; }
            var pos = readMousePosition(e);
            if (Math.Abs(pos.X - pendingMouse.Start.X) > MouseDragThreshold ||
                Math.Abs(pos.Y - pendingMouse.Start.Y) > MouseDragThreshold)
            {
                var pending = pendingMouse;
                pendingMouse = null;
                if (!pending.CanDrag)
                {
                    Cancel();
                    e.Handled = true;
                    return;
                }
                BeginDrag(pending.Card, pending.Item, pending.Labels, pos, isTouch: false, touchDevice: null);
                e.Handled = true;
            }
            return;
        }
        if (activeDrag is { IsTouch: false })
        {
            if (!isLeftMousePressed()) { Cancel(); return; }
            UpdateDrag(readMousePosition(e));
            e.Handled = true;
        }
    }

    private void HostMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e)) return;
        if (pendingMouse != null)
        {
            var pending = pendingMouse;
            var pos = readMousePosition(e);
            Cancel();
            if (onItemClick != null && IsInsideCard(pos, pending.Card))
                onItemClick(pending.Item);
            return;
        }
        if (activeDrag is { IsTouch: false })
        {
            CompleteDrag(readMousePosition(e));
            e.Handled = true;
        }
    }

    private void HostTouchMove(object? sender, TouchEventArgs e)
    {
        if (pendingTouch != null && e.TouchDevice == pendingTouch.Device)
        {
            var pos = e.GetTouchPoint(host).Position;
            pendingTouch.Current = pos;
            if (Math.Abs(pos.X - pendingTouch.Start.X) > TouchMoveTolerance ||
                Math.Abs(pos.Y - pendingTouch.Start.Y) > TouchMoveTolerance)
                CancelPendingTouch();
            return;
        }
        if (activeDrag is { IsTouch: true } d && e.TouchDevice == d.TouchDevice)
        {
            e.Handled = true;
            UpdateDrag(e.GetTouchPoint(host).Position);
        }
    }

    private void HostTouchUp(object? sender, TouchEventArgs e)
    {
        if (pendingTouch != null && e.TouchDevice == pendingTouch.Device)
        {
            var hold = pendingTouch;
            var pos = e.GetTouchPoint(host).Position;
            bool tapped = onItemClick != null &&
                          Math.Abs(pos.X - hold.Start.X) <= TouchMoveTolerance &&
                          Math.Abs(pos.Y - hold.Start.Y) <= TouchMoveTolerance &&
                          IsInsideCard(pos, hold.Card);
            CancelPendingTouch();
            if (tapped)
            {
                e.Handled = true;
                onItemClick!(hold.Item);
            }
            return;
        }
        if (activeDrag is { IsTouch: true } d && e.TouchDevice == d.TouchDevice)
        {
            e.Handled = true;
            CompleteDrag(e.GetTouchPoint(host).Position);
        }
    }

    private bool IsInsideCard(Point pointInHost, FrameworkElement card)
    {
        if (!host.IsAncestorOf(card) || card.ActualWidth < 1 || card.ActualHeight < 1) return false;
        Point p = host.TranslatePoint(pointInHost, card);
        return p.X >= 0 && p.Y >= 0 && p.X <= card.ActualWidth && p.Y <= card.ActualHeight;
    }

    private void BeginDrag(FrameworkElement card, object item, (string Title, string Subtitle) labels, Point pointerInHost, bool isTouch, TouchDevice? touchDevice)
    {
        activeDrag = new ActiveDrag(card, item, isTouch, touchDevice);
        card.Opacity = 0.45;
        ghostTitle.Text = labels.Title;
        ghostSubtitle.Text = labels.Subtitle;
        ghost.Visibility = Visibility.Visible;
        setDragActive(true);
        UpdateDrag(pointerInHost);
    }

    private void UpdateDrag(Point pointerInHost)
    {
        if (activeDrag == null) return;
        var extra = HitTestExtra?.Invoke(pointerInHost);
        var target = extra == null ? hitTestDisplay(pointerInHost) : null;
        if (!activeDrag.HasTargetBadge || activeDrag.Target?.Id != target?.Id || !Equals(activeDrag.ExtraTarget, extra))
        {
            activeDrag.HasTargetBadge = true;
            activeDrag.Target = target;
            activeDrag.ExtraTarget = extra;
            setHoveredDisplay(target);
            SetHoveredExtra?.Invoke(extra);

            string? label = extra != null ? FormatExtra?.Invoke(extra) : target != null ? formatTarget(target) : null;
            if (label != null)
            {
                ghostTargetBadge.Background = TargetBadgeBrush;
                ghostTargetText.Foreground = TargetTextBrush;
                ghostTargetText.Text = "→ Soltar em " + label;
            }
            else
            {
                ghostTargetBadge.Background = IdleBadgeBrush;
                ghostTargetText.Foreground = IdleTextBrush;
                ghostTargetText.Text = IdleTargetText;
            }
        }

        UpdateGhostPosition(pointerInHost, activeDrag.IsTouch);
    }

    private void CompleteDrag(Point pointerInHost)
    {
        if (activeDrag == null) return;
        var item = activeDrag.Item;
        var extra = HitTestExtra?.Invoke(pointerInHost);
        var target = extra == null ? hitTestDisplay(pointerInHost) : null;
        Cancel();
        if (extra != null) DropOnExtra?.Invoke(item, extra);
        else if (target != null) onDrop(item, target);
    }

    private void UpdateGhostPosition(Point pointerInHost, bool isTouch)
    {
        if (ghost.ActualWidth < 1 || ghost.ActualHeight < 1)
            ghost.Measure(new Size(340, 200));

        double gw = ghost.ActualWidth >= 1 ? ghost.ActualWidth : ghost.DesiredSize.Width;
        double gh = ghost.ActualHeight >= 1 ? ghost.ActualHeight : ghost.DesiredSize.Height;
        double hostW = host.ActualWidth >= 1 ? host.ActualWidth : 340;
        double hostH = host.ActualHeight >= 1 ? host.ActualHeight : 200;
        double maxX = Math.Max(8, hostW - gw - 8);
        double maxY = Math.Max(8, hostH - gh - 8);

        double x, y;
        if (isTouch)
        {
            x = Math.Clamp(pointerInHost.X - gw / 2, 8, maxX);
            y = pointerInHost.Y + 28 <= maxY ? pointerInHost.Y + 28 : Math.Clamp(pointerInHost.Y - gh - 24, 8, maxY);
        }
        else
        {
            x = Math.Clamp(pointerInHost.X + 14, 8, maxX);
            y = Math.Clamp(pointerInHost.Y + 14, 8, maxY);
        }

        ghostTransform.X = x;
        ghostTransform.Y = y;
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source, DependencyObject stopAt)
    {
        for (var current = source; current != null && current != stopAt;)
        {
            if (current is ButtonBase or TextBoxBase or ComboBox or ScrollBar) return true;
            current = ParentOf(current);
        }
        return false;
    }

    private static bool IsInsideElement(DependencyObject? source, DependencyObject target, DependencyObject stopAt)
    {
        for (var current = source; current != null && current != stopAt;)
        {
            if (ReferenceEquals(current, target)) return true;
            current = ParentOf(current);
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject current) =>
        current is Visual or Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
