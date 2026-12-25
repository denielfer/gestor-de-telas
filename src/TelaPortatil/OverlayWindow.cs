using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

public class OverlayWindow : Window
{
    protected nint Handle => new WindowInteropHelper(this).Handle;
    public OverlayWindow()
    {
        Style = (Style)FindResource(typeof(Window));
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Focusable = false;
        SourceInitialized += (_, _) =>
        {
            nint style = Native.GetWindowLongPtrW(Handle, -20);
            Native.SetWindowLongPtrW(Handle, -20, (nint)(style.ToInt64() | 0x08000000 | 0x80));
            HwndSource.FromHwnd(Handle)?.AddHook(Hook);
        };
    }
    private nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x21) { handled = true; return 3; } // WM_MOUSEACTIVATE / MA_NOACTIVATE
        if (msg == 0x024B) { handled = true; return 3; } // WM_POINTERACTIVATE / PA_NOACTIVATE
        return 0;
    }
    protected void Position(PixelRect rect) => Native.SetWindowPos(Handle, (nint)(-1), rect.X, rect.Y, rect.Width, rect.Height, 0x0010);
    protected Button ActionButton(string label, Action action, bool repeat = false, bool keyboardKey = false, Button? control = null)
    {
        Button button = control ?? (repeat ? new TouchRepeatButton() : new TouchButton(cancelOnDrag: !keyboardKey));
        button.Content = label; button.Focusable = false; button.IsTabStop = false;
        button.Margin = new Thickness(3); button.Padding = new Thickness(12, 8, 12, 8);
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => action();
        return button;
    }
}

public sealed class DockWindow : OverlayWindow
{
    public bool IsPositioned { get; private set; }
    public DockWindow(App app)
    {
        Title = "Gestor de Telas — atalhos";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
        row.Children.Add(ActionButton("▦  Janelas", app.OpenPanel));
        // The dock is for touch on the portable screen, where moving windows is the point: open the screens view.
        row.Children.Add(ActionButton("⇄  Telas", () => app.OpenSwitcher(fromPortableDock: true, SwitcherMode.Screens)));
        row.Children.Add(ActionButton("⌨  Teclado", app.ToggleKeyboard));
        row.Children.Add(ActionButton("×", () => app.Save(app.Preferences with { ShowDock = false })));
        Content = row;
    }
    public void Place(DisplayInfo display)
    {
        int width = Math.Min((int)(405 * display.Scale), display.Work.Width);
        int height = (int)(68 * display.Scale);
        Position(new(display.Work.Right - width - 12, display.Work.Y + 12, width, height));
        IsPositioned = true;
    }
}

public sealed class IdentifyWindow : OverlayWindow
{
    private readonly DisplayInfo display;
    private readonly DispatcherTimer timer;
    public IdentifyWindow(int number, DisplayInfo display)
    {
        this.display = display; Title = "Identificar tela";
        var stack = new StackPanel { Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = number.ToString(), FontSize = 72, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = display.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        Content = stack;
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        Closed += (_, _) => timer.Stop();
    }
    public void ShowAtDisplay()
    {
        Show();
        int width = (int)(360 * display.Scale), height = (int)(200 * display.Scale);
        Position(new(display.Work.X + (display.Work.Width - width) / 2, display.Work.Y + (display.Work.Height - height) / 2, width, height));
        timer.Start();
    }
}
