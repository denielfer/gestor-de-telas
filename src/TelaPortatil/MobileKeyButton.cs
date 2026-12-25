using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

internal static class KeyAlternatives
{
    // The middle alternative is selected initially; prioritize Portuguese accents.
    internal static string[] For(string value) => value switch
    {
        "a" => ["à", "â", "á", "ã", "ä"], "e" => ["è", "ê", "é", "ë"],
        "i" => ["ì", "î", "í", "ï"], "o" => ["ò", "ô", "ó", "õ", "ö"],
        "u" => ["ù", "û", "ú", "ü"], "c" => ["ç"], "n" => ["ñ"],
        "s" => ["ß"], "y" => ["ý", "ÿ"],
        "1" => ["¹", "!"], "2" => ["²", "@"], "3" => ["³", "#"],
        "4" => ["€", "$"], "5" => ["‰", "%"], "6" => ["ˆ", "^"],
        "7" => ["§", "&"], "8" => ["×", "*"], "9" => ["[", "("], "0" => ["]", ")"],
        "." => ["…", ":", ".", "?", "!"], "," => [";", ","],
        "$" => ["€", "£", "$", "¥"], "-" => ["—", "–", "_"],
        "?" => ["¿"], "!" => ["¡"], "'" => ["‘", "’"], "\"" => ["“", "”"],
        "/" => ["\\", "÷"], _ => []
    };
}

/// <summary>Drawn inside the keyboard, so showing alternatives cannot activate another window.</summary>
internal sealed class KeyAlternativesPicker
{
    private static readonly Brush SelectedTextBrush = CreateSelectedTextBrush();
    private readonly Canvas layer;
    private readonly Brush accentBrush, surfaceBrush, textBrush;
    private readonly List<Border> cells = new();
    private readonly Border bubble;
    private Action? cancel;
    private string[] values = [];
    private double left, top, bottom, cellWidth;
    private Point origin;
    private bool moved;
    internal int SelectedIndex { get; private set; } = -1;
    internal string? Selected => SelectedIndex >= 0 ? values[SelectedIndex] : null;
    internal bool IsOpen => cancel != null;

    private static Brush CreateSelectedTextBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(16, 43, 35));
        brush.Freeze();
        return brush;
    }

    internal KeyAlternativesPicker(Canvas layer)
    {
        this.layer = layer;
        layer.IsHitTestVisible = false;
        accentBrush = (Brush)layer.FindResource("Accent");
        surfaceBrush = (Brush)layer.FindResource("ControlSurface");
        textBrush = (Brush)layer.FindResource("Text");
        bubble = new Border { Background = (Brush)layer.FindResource("Panel"),
            BorderBrush = accentBrush, BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Visibility = Visibility.Collapsed };
        layer.Children.Add(bubble);
    }
    internal void Show(FrameworkElement key, string[] options, Point start, Action onCancel)
    {
        Cancel();
        cancel = onCancel; values = (string[])options.Clone(); moved = false;
        origin = key.TranslatePoint(start, layer);
        SelectedIndex = values.Length / 2;
        cellWidth = Math.Min(52, Math.Max(1, (layer.ActualWidth - 24) / values.Length));
        double width = cellWidth * values.Length + 16;
        Point keyTop = key.TranslatePoint(new Point(), layer);
        Point keyBottom = key.TranslatePoint(new Point(key.ActualWidth, key.ActualHeight), layer);
        left = Math.Clamp((keyTop.X + keyBottom.X) / 2 - 8 - (SelectedIndex + .5) * cellWidth,
            4, Math.Max(4, layer.ActualWidth - width - 4));
        // At screen edges keep the default option directly above the original key.
        int aligned = Math.Clamp((int)(((keyTop.X + keyBottom.X) / 2 - left - 8) / cellWidth), 0, values.Length - 1);
        (values[SelectedIndex], values[aligned]) = (values[aligned], values[SelectedIndex]);
        SelectedIndex = aligned;
        top = Math.Max(4, keyTop.Y - 76);
        bottom = keyBottom.Y + 24;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        cells.Clear();
        foreach (string value in values)
        {
            var cell = new Border { Width = cellWidth, Height = 52, CornerRadius = new CornerRadius(7),
                Child = new TextBlock { Text = value, FontSize = 25, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            cells.Add(cell); row.Children.Add(cell);
        }
        bubble.Child = row; bubble.Width = width;
        Canvas.SetLeft(bubble, left); Canvas.SetTop(bubble, top);
        bubble.Visibility = Visibility.Visible; Paint();
    }
    internal void Move(FrameworkElement key, Point point)
    {
        int previous = SelectedIndex;
        Point p = key.TranslatePoint(point, layer);
        moved |= Math.Abs(p.X - origin.X) > 8 || Math.Abs(p.Y - origin.Y) > 8;
        if (p.Y < top - 24 || p.Y > bottom || p.X < left - 24 || p.X > left + bubble.Width + 24)
            SelectedIndex = -1;
        else if (moved) SelectedIndex = Math.Clamp((int)((p.X - left - 8) / cellWidth), 0, values.Length - 1);
        if (SelectedIndex != previous) Paint();
    }
    private void Paint()
    {
        for (int i = 0; i < cells.Count; i++)
        {
            bool selected = i == SelectedIndex;
            cells[i].Background = selected ? accentBrush : surfaceBrush;
            ((TextBlock)cells[i].Child).Foreground = selected ? SelectedTextBrush : textBrush;
        }
    }
    internal void Hide() { cancel = null; bubble.Visibility = Visibility.Collapsed; SelectedIndex = -1; }
    internal void Cancel() { var previous = cancel; Hide(); previous?.Invoke(); }
}

/// <summary>A short press types the base key; holding selects a variant without typing the base first.</summary>
internal sealed class MobileKeyButton : Button
{
    private readonly KeyAlternativesPicker picker;
    private readonly Func<string[]> alternatives;
    private readonly Action<string> commit;
    private readonly Func<long> clock;
    private readonly Func<nint> foreground;
    private readonly DispatcherTimer timer;
    private TouchDevice? finger;
    private bool mouse, active, expanded;
    private Point point;
    private long deadline;
    private nint target;
    internal const int HoldDelay = 450;

    internal MobileKeyButton(KeyAlternativesPicker picker, Func<string[]> alternatives, Action<string> commit,
        Func<long>? clock = null, Func<nint>? foreground = null)
    {
        this.picker = picker; this.alternatives = alternatives; this.commit = commit;
        this.clock = clock ?? (() => Environment.TickCount64);
        this.foreground = foreground ?? Native.GetForegroundWindow;
        Style = (Style)FindResource(typeof(Button)); Focusable = false; IsTabStop = false;
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) => Tick();
        Stylus.SetIsPressAndHoldEnabled(this, false); Stylus.SetIsFlicksEnabled(this, false);
        PreviewTouchDown += (_, e) =>
        {
            e.Handled = true;
            if (active || !IsEnabled) return;
            picker.Cancel(); finger = e.TouchDevice;
            if (!CaptureTouch(finger)) { Cancel(); return; }
            Start(e.GetTouchPoint(this).Position);
        };
        PreviewTouchMove += (_, e) => { e.Handled = true; if (e.TouchDevice == finger) Move(e.GetTouchPoint(this).Position); };
        PreviewTouchUp += (_, e) => { e.Handled = true; if (e.TouchDevice == finger) Finish(e.GetTouchPoint(this).Position); };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (TouchInput.IsPromotedTouch(e) || active || !IsEnabled) return;
            picker.Cancel(); mouse = CaptureMouse();
            if (mouse) Start(e.GetPosition(this));
        };
        PreviewMouseMove += (_, e) => { if (mouse) { if (e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition(this)); else Cancel(); } };
        PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Left) { e.Handled = true; if (mouse) Finish(e.GetPosition(this)); } };
        LostTouchCapture += (_, e) => { if (e.TouchDevice == finger) Cancel(); };
        LostMouseCapture += (_, _) => { if (mouse) Cancel(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) Cancel(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) Cancel(); };
        Unloaded += (_, _) => Cancel();
    }
    private bool Inside(Point p) => p.X >= 0 && p.Y >= 0 && p.X < ActualWidth && p.Y < ActualHeight;
    private void Start(Point p)
    {
        active = true; point = p; target = foreground(); deadline = clock() + HoldDelay;
        TouchInput.SetIsPressed(this, true); timer.Start();
    }
    internal void Tick()
    {
        if (!active) return;
        if (foreground() != target) { Cancel(); return; }
        if (expanded || clock() < deadline || !Inside(point)) return;
        var options = alternatives();
        if (options.Length == 0) return;
        picker.Show(this, options, point, Cancel); expanded = true;
    }
    private void Move(Point p)
    {
        point = p;
        if (expanded) picker.Move(this, p);
        TouchInput.SetIsPressed(this, expanded ? picker.Selected != null : Inside(p));
    }
    private void Finish(Point p)
    {
        if (!active) return;
        // Check the clock on release as well, if input arrived ahead of the timer tick.
        Tick(); if (!active) return;
        Move(p);
        bool tap = !expanded && Inside(p) && IsEnabled;
        string? selected = expanded ? picker.Selected : null;
        Cancel();
        if (selected != null) commit(selected);
        else if (tap) OnClick();
    }
    internal void Cancel()
    {
        timer.Stop(); active = false; mouse = false;
        var previous = finger; finger = null;
        if (expanded) picker.Hide(); expanded = false;
        TouchInput.SetIsPressed(this, false);
        if (previous?.Captured == this) ReleaseTouchCapture(previous);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
}
