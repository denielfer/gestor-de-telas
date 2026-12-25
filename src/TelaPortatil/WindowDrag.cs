using System;
using System.Windows;
using System.Windows.Input;

namespace TelaPortatil;

/// <summary>Moves a no-activate window without changing the focused text field.</summary>
internal sealed class WindowDrag
{
    private readonly FrameworkElement handle;
    private readonly Func<PixelRect?> getBounds;
    private readonly Action<PixelRect> move;
    private TouchDevice? finger;
    private bool mouse;
    private Point origin;
    private PixelRect? initial;

    internal WindowDrag(FrameworkElement handle, Func<PixelRect?> getBounds, Action<PixelRect> move)
    {
        this.handle = handle; this.getBounds = getBounds; this.move = move;
        handle.Cursor = Cursors.SizeAll;
        Stylus.SetIsPressAndHoldEnabled(handle, false);
        Stylus.SetIsFlicksEnabled(handle, false);
        handle.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (e.StylusDevice != null || TouchInput.IsPromotedTouch(e) || finger != null || mouse) return;
            if (!Begin(handle.PointToScreen(e.GetPosition(handle)))) return;
            mouse = handle.CaptureMouse();
            if (!mouse) initial = null;
        };
        handle.PreviewMouseMove += (_, e) =>
        {
            if (!mouse) return;
            e.Handled = true;
            if (e.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }
            Move(handle.PointToScreen(e.GetPosition(handle)));
        };
        handle.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (!mouse) return;
            Move(handle.PointToScreen(e.GetPosition(handle))); Cancel();
        };
        handle.PreviewTouchDown += (_, e) =>
        {
            e.Handled = true;
            if (finger != null || mouse || !Begin(handle.PointToScreen(e.GetTouchPoint(handle).Position))) return;
            finger = e.TouchDevice;
            if (!handle.CaptureTouch(finger)) Cancel();
        };
        handle.PreviewTouchMove += (_, e) =>
        {
            e.Handled = true;
            if (e.TouchDevice == finger) Move(handle.PointToScreen(e.GetTouchPoint(handle).Position));
        };
        handle.PreviewTouchUp += (_, e) =>
        {
            e.Handled = true;
            if (e.TouchDevice != finger) return;
            Move(handle.PointToScreen(e.GetTouchPoint(handle).Position)); Cancel();
        };
        handle.LostMouseCapture += (_, _) => { if (mouse) Cancel(); };
        handle.LostTouchCapture += (_, e) => { if (e.TouchDevice == finger) Cancel(); };
        handle.Unloaded += (_, _) => Cancel();
    }
    private bool Begin(Point point)
    {
        initial = getBounds(); origin = point;
        return initial.HasValue;
    }
    private void Move(Point point)
    {
        if (initial is not { } start) return;
        move(start with { X = start.X + (int)Math.Round(point.X - origin.X), Y = start.Y + (int)Math.Round(point.Y - origin.Y) });
    }
    internal void Cancel()
    {
        var previous = finger; finger = null; mouse = false; initial = null;
        if (previous?.Captured == handle) handle.ReleaseTouchCapture(previous);
        if (handle.IsMouseCaptured) handle.ReleaseMouseCapture();
    }
}
