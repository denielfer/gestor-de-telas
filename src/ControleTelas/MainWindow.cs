using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace ControleTelas;

// Standalone shell. Gestor de Telas hosts DisplayPanel directly.
public sealed class MainWindow : Window
{
    private readonly DisplayPanel panel;
    private readonly Forms.NotifyIcon? tray;
    private bool exiting;

    public MainWindow() : this(false) { }
    internal MainWindow(bool preview)
    {
        Title = "Controle de Telas"; Width = 960; Height = 790; MinWidth = 760; MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(16, 21, 30));
        panel = new DisplayPanel(preview); Content = panel;
        if (preview) return;
        panel.AttachHost(this, ShowWindow, RequestExit);
        tray = new Forms.NotifyIcon { Icon = TrayIcon.Create(), Text = Title, Visible = true };
        Icon = Imaging.CreateBitmapSourceFromHIcon(tray.Icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Opening += (_, opening) => { panel.PopulateTray(tray.ContextMenuStrip); opening.Cancel = false; };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowWindow);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closing += (_, e) => { if (!panel.CanExit) e.Cancel = true; else if (!exiting) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => { tray.Visible = false; tray.Icon?.Dispose(); tray.ContextMenuStrip?.Dispose(); tray.Dispose(); };
    }
    internal void Start(bool inTray) { new WindowInteropHelper(this).EnsureHandle(); if (!inTray) ShowWindow(); }
    internal void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    internal void RequestExit() { if (!panel.CanExit) return; exiting = true; Close(); }
    internal Forms.ContextMenuStrip CreateTrayPreview() => panel.CreateTrayPreview();
}
