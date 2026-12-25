using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>A press fires immediately, then repeats until that contact ends.
/// Handles touch directly so promoted mouse input cannot cause a second delete.</summary>
internal sealed class TouchRepeatButton : Button
{
    private const int Delay = 450, Interval = 65;
    private readonly DispatcherTimer timer;
    private readonly Func<long> now;
    private readonly Func<nint> foreground;
    private TouchDevice? finger;
    private bool mouse, active;
    private long nextRepeat;
    private nint target;

    internal TouchRepeatButton(Func<long>? clock = null, Func<nint>? foregroundWindow = null)
    {
        now = clock ?? (() => Environment.TickCount64);
        foreground = foregroundWindow ?? Native.GetForegroundWindow;
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Delay) };
        timer.Tick += (_, _) => Repeat();
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        PreviewTouchDown += (_, e) =>
        {
            e.Handled = true;
            if (active || !IsEnabled) return;
            finger = e.TouchDevice;
            if (!CaptureTouch(finger)) { CancelRepeat(); return; }
            Start();
        };
        PreviewTouchMove += (_, e) =>
        {
            e.Handled = true;
            if (e.TouchDevice == finger && !Inside(e.GetTouchPoint(this).Position)) CancelRepeat();
        };
        PreviewTouchUp += (_, e) =>
        {
            e.Handled = true;
            if (e.TouchDevice == finger) CancelRepeat();
        };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (TouchInput.IsPromotedTouch(e) || active || !IsEnabled) return;
            mouse = CaptureMouse();
            if (mouse) Start();
        };
        PreviewMouseMove += (_, e) =>
        {
            if (mouse && (!Inside(e.GetPosition(this)) || e.LeftButton != MouseButtonState.Pressed)) CancelRepeat();
        };
        PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (mouse) CancelRepeat();
        };
        MouseLeave += (_, _) => { if (mouse) CancelRepeat(); };
        LostMouseCapture += (_, _) => { if (mouse) CancelRepeat(); };
        LostTouchCapture += (_, e) => { if (e.TouchDevice == finger) CancelRepeat(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) CancelRepeat(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelRepeat(); };
        Unloaded += (_, _) => CancelRepeat();
    }
    private bool Inside(Point point) => point.X >= 0 && point.Y >= 0 && point.X < ActualWidth && point.Y < ActualHeight;
    private void Start()
    {
        active = true;
        TouchInput.SetIsPressed(this, true);
        nextRepeat = now() + Delay;
        timer.Interval = TimeSpan.FromMilliseconds(Delay); timer.Start();
        OnClick();
        // A manual keyboard may restore its destination on the first keypress.
        target = foreground();
    }
    internal void Repeat()
    {
        if (!active) return;
        if (!IsEnabled || !IsVisible || foreground() != target ||
            (finger != null && finger.Captured != this) ||
            (mouse && (!IsMouseCaptured || Mouse.LeftButton != MouseButtonState.Pressed)))
        { CancelRepeat(); return; }
        timer.Interval = TimeSpan.FromMilliseconds(Interval);
        long time = now();
        if (time < nextRepeat) return;
        nextRepeat = time + Interval; // Never catch up with a burst after a stalled UI.
        OnClick();
    }
    internal void CancelRepeat()
    {
        timer.Stop(); active = false; mouse = false;
        var previous = finger; finger = null;
        TouchInput.SetIsPressed(this, false);
        if (previous?.Captured == this) ReleaseTouchCapture(previous);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
}
