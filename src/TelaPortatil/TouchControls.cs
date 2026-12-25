using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TelaPortatil;

/// <summary>Direct touch handling, independent of touch-to-mouse promotion.</summary>
public sealed class TouchInput
{
    public static readonly DependencyProperty IsPressedProperty = DependencyProperty.RegisterAttached(
        "IsPressed", typeof(bool), typeof(TouchInput), new FrameworkPropertyMetadata(false));
    public static bool GetIsPressed(DependencyObject element) => (bool)element.GetValue(IsPressedProperty);
    public static void SetIsPressed(DependencyObject element, bool value) => element.SetValue(IsPressedProperty, value);

    private readonly FrameworkElement owner;
    private readonly Action tap;
    private readonly bool cancelOnDrag;
    private readonly TouchGesture gesture = new();
    private TouchDevice? contact;
    private ScrollViewer? scroller;
    private double initialOffset;

    public TouchInput(FrameworkElement owner, Action tap, bool cancelOnDrag = true)
    {
        this.owner = owner; this.tap = tap;
        this.cancelOnDrag = cancelOnDrag;
        Stylus.SetIsPressAndHoldEnabled(owner, false);
        Stylus.SetIsFlicksEnabled(owner, false);
        owner.PreviewTouchDown += Down;
        owner.PreviewTouchMove += Move;
        owner.PreviewTouchUp += Up;
        owner.LostTouchCapture += (_, e) => { if (e.TouchDevice == contact) Cancel(); };
        owner.Unloaded += (_, _) => Cancel();
        owner.IsEnabledChanged += (_, _) => { if (!owner.IsEnabled) Cancel(); };
        owner.IsVisibleChanged += (_, _) => { if (!owner.IsVisible) Cancel(); };
        // Touch has already been handled above. A promoted mouse event must not tap a second time.
        owner.PreviewMouseDown += SuppressPromotedMouse;
        owner.PreviewMouseUp += SuppressPromotedMouse;
    }

    private static void SuppressPromotedMouse(object sender, MouseButtonEventArgs e)
    {
        if (IsPromotedTouch(e)) e.Handled = true;
    }
    /// <summary>With WM_POINTER support on, WPF delivers promoted mouse input with a null StylusDevice,
    /// so the message's extra info is what identifies it. Call this while handling the mouse event.</summary>
    internal static bool IsPromotedTouch(MouseEventArgs e) => IsPromotedTouch(e.StylusDevice, (ulong)Native.GetMessageExtraInfo());
    internal static bool IsPromotedTouch(StylusDevice? stylus, ulong extraInfo) =>
        stylus?.TabletDevice.Type == TabletDeviceType.Touch || TouchActivationGate.IsTouch(extraInfo);
    private void Down(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (!owner.IsEnabled || contact != null) return;
        scroller = cancelOnDrag ? FindScroller(owner) : null;
        Point point = e.GetTouchPoint(scroller ?? (IInputElement)owner).Position;
        if (!gesture.Begin(e.TouchDevice.Id, point.X, point.Y)) return;
        contact = e.TouchDevice;
        initialOffset = scroller?.VerticalOffset ?? 0;
        if (!owner.CaptureTouch(contact)) { Cancel(); return; }
        SetIsPressed(owner, true);
    }
    private void Move(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (e.TouchDevice != contact) return;
        Point point = e.GetTouchPoint(scroller ?? (IInputElement)owner).Position;
        if (cancelOnDrag) gesture.Move(e.TouchDevice.Id, point.X, point.Y);
        SetIsPressed(owner, !gesture.Dragged && Inside(e));
        // A drag that begins on a button still scrolls the surrounding list; it never invokes it.
        if (gesture.Dragged && scroller != null) scroller.ScrollToVerticalOffset(initialOffset - gesture.DeltaY);
    }
    private void Up(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (e.TouchDevice != contact) return;
        Point point = e.GetTouchPoint(scroller ?? (IInputElement)owner).Position;
        if (cancelOnDrag) gesture.Move(e.TouchDevice.Id, point.X, point.Y);
        bool invoke = gesture.End(e.TouchDevice.Id, Inside(e) && owner.IsEnabled);
        Cancel(); // Release capture before an action hides or rebuilds this control.
        if (invoke) tap();
    }
    private bool Inside(TouchEventArgs e)
    {
        Point p = e.GetTouchPoint(owner).Position;
        return p.X >= 0 && p.Y >= 0 && p.X < owner.ActualWidth && p.Y < owner.ActualHeight;
    }
    private void Cancel()
    {
        var previous = contact; contact = null;
        gesture.Cancel(); SetIsPressed(owner, false);
        if (previous?.Captured == owner) owner.ReleaseTouchCapture(previous);
    }
    private static ScrollViewer? FindScroller(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer viewer) return viewer;
        return null;
    }
}

public class TouchButton : Button
{
    public TouchButton() : this(cancelOnDrag: true) { }
    // Keyboard keys commit on release inside the original key, regardless of travel.
    internal TouchButton(bool cancelOnDrag) => _ = new TouchInput(this, OnClick, cancelOnDrag);
}
public class TouchCheckBox : CheckBox
{
    public TouchCheckBox() => _ = new TouchInput(this, OnClick);
}
public class TouchToggleButton : ToggleButton
{
    public TouchToggleButton() => _ = new TouchInput(this, OnClick);
}
public class TouchComboBox : ComboBox
{
    protected override DependencyObject GetContainerForItemOverride() => new TouchComboBoxItem();
    protected override bool IsItemItsOwnContainerOverride(object item) => item is TouchComboBoxItem;
}
public class TouchComboBoxItem : ComboBoxItem
{
    public TouchComboBoxItem() => _ = new TouchInput(this, () =>
    {
        if (ItemsControl.ItemsControlFromItemContainer(this) is ComboBox combo)
        {
            combo.SetCurrentValue(ComboBox.SelectedItemProperty, combo.ItemContainerGenerator.ItemFromContainer(this));
            combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
        }
    });
}
