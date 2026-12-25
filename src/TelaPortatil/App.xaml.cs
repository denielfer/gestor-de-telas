using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace TelaPortatil;

public partial class App : Application
{
    private Mutex? mutex;
    private EventWaitHandle? activationEvent, exitEvent;
    private RegisteredWaitHandle? activationWait, exitWait;
    private Forms.NotifyIcon? tray;
    private Icon? trayIcon;
    private DispatcherTimer? timer;
    private long lastDisplayCheck;
    private int refreshingDisplays;
    private FocusObserver? foregroundObserver;
    private AutoKeyboardService? autoKeyboard;
    private AltTabHook? altTabHook;
    private KeyboardWindow? keyboard;
    private readonly AutoKeyboardPolicy autoPolicy = new();
    public SettingsStore Store { get; } = new();
    public Preferences Preferences { get; private set; } = new();
    public KeyboardSender Sender { get; } = new();
    public MainWindow Panel { get; private set; } = null!;
    public KeyboardWindow Keyboard => keyboard ??= CreateKeyboard();
    public DockWindow Dock { get; private set; } = null!;
    public AltTabWindow Switcher { get; private set; } = null!;
    public DisplayInfo? SelectedDisplay { get; private set; }
    public bool Exiting { get; private set; }

    /// <summary>For tools that only borrow the app's resources and windows, without its panel, tray or observers.</summary>
    internal bool SkipStartup { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SkipStartup) return;
        ControleTelas.StartupRegistration.HostAssemblyPath = typeof(App).Assembly.Location;
        ControleTelas.BrightnessService.Log = AppLog.Write;
        ControleTelas.ModeMemory.Log = AppLog.Write;
        ControleTelas.DisplaySettingsView.Log = AppLog.Write;
        if (e.Args.Length == 3 && e.Args[0] == "--watchdog")
        {
            Shutdown(ControleTelas.DisplayGuard.Run(e.Args));
            return;
        }
        string mutexName = @"Local\TelaPortatil-" + Environment.UserName;
        string showEventName = @"Local\TelaPortatil.Show-" + Environment.UserName;
        string exitEventName = @"Local\TelaPortatil.Exit-" + Environment.UserName;
        if (e.Args.Contains("--exit"))
        {
            if (Elevation.TrySignalEvent(exitEventName))
            {
                long deadline = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < deadline && Elevation.IsInstanceRunning(mutexName))
                    Thread.Sleep(50);
            }
            Shutdown(0);
            return;
        }
        if (e.Args.Contains("--trace-input")) InputTrace.Start();
        mutex = Elevation.CreateSingleInstanceMutex(mutexName, out bool created);
        if (!created)
        {
            if (!e.Args.Contains("--tray") && !Elevation.TrySignalEvent(showEventName))
                MessageBox.Show("O app já está aberto. Use o ícone perto do relógio.", "Gestor de Telas");
            Shutdown(); return;
        }
        Preferences = Store.Load();
        bool unelevatedFallback = false;
        if (Preferences.RunAsAdmin && !Elevation.IsAdministrator() &&
            !e.Args.Contains("--no-elevate") && !e.Args.Contains("--elevated-relaunch"))
        {
            ReleaseSingleInstanceMutex();
            if (Elevation.TryRelaunchElevated(e.Args, mutexName))
            {
                Shutdown();
                return;
            }
            mutex = Elevation.CreateSingleInstanceMutex(mutexName, out created);
            if (!created)
            {
                Shutdown();
                return;
            }
            unelevatedFallback = true;
        }
        AppLog.Start();
        AppLog.Write($"início v{typeof(App).Assembly.GetName().Version} pid={Environment.ProcessId} admin={Elevation.IsAdministrator()} exe={Environment.ProcessPath} args=[{string.Join(" ", e.Args)}] build={System.IO.File.GetLastWriteTime(typeof(App).Assembly.Location):yyyy-MM-dd HH:mm:ss}");
        if (Elevation.IsAdministrator() && Preferences.RunAsAdmin)
            _ = System.Threading.Tasks.Task.Run(() => Elevation.EnsureOnDemandTasks(Environment.ProcessPath));
        DispatcherUnhandledException += (_, ex) => AppLog.Error("interface", ex.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => { if (ex.ExceptionObject is Exception error) AppLog.Error("processo", error); AppLog.Flush(); };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, ex) => AppLog.Error("tarefa não observada", ex.Exception);
        var initialDisplays = Desktop.Displays();
        AppLog.Displays("início", initialDisplays);
        Sender.ObserveForeground();
        Panel = new MainWindow(this);
        MainWindow = Panel;
        Dock = new DockWindow(this);
        Switcher = new AltTabWindow(this);
        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, opening) =>
        {
            Panel.PopulateTray(menu);
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("Abrir Gestor de Telas", null, (_, _) => Dispatcher.Invoke(OpenPanel)));
            menu.Items.Insert(1, new Forms.ToolStripMenuItem("Alternar janelas (Alt+Tab)", null, (_, _) => Dispatcher.Invoke(() => OpenSwitcher(false, SwitcherMode.Recent))));
            menu.Items.Insert(2, new Forms.ToolStripMenuItem("Telas e áreas de trabalho (Win+Tab)", null, (_, _) => Dispatcher.Invoke(() => OpenSwitcher(false, SwitcherMode.Screens))));
            menu.Items.Insert(3, new Forms.ToolStripMenuItem("Mostrar / ocultar teclado", null, (_, _) => Dispatcher.Invoke(ToggleKeyboard)));
            menu.Items.Insert(4, new Forms.ToolStripMenuItem("Ocultar / mostrar faixa", null, (_, _) => Dispatcher.Invoke(() => Save(Preferences with { ShowDock = !Preferences.ShowDock }))));
            menu.Items.Insert(5, new Forms.ToolStripMenuItem("Substituir Alt+Tab", null, (_, _) => Dispatcher.Invoke(() => Save(Preferences with { ReplaceAltTab = !Preferences.ReplaceAltTab }))) { Checked = Preferences.ReplaceAltTab });
            menu.Items.Insert(6, new Forms.ToolStripMenuItem("Substituir Win+Tab", null, (_, _) => Dispatcher.Invoke(() => Save(Preferences with { ReplaceWinTab = !Preferences.ReplaceWinTab }))) { Checked = Preferences.ReplaceWinTab });
            menu.Items.Insert(7, new Forms.ToolStripMenuItem("Executar como administrador", null, (_, _) => Dispatcher.Invoke(ToggleRunAsAdmin)) { Checked = Preferences.RunAsAdmin });
            menu.Items.Insert(8, new Forms.ToolStripSeparator());
            opening.Cancel = false;
        };
        trayIcon = CreateIcon();
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Gestor de Telas", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenPanel);
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        try { foregroundObserver = new FocusObserver(RefreshForeground, foregroundOnly: true); }
        catch (System.ComponentModel.Win32Exception) { } // Keep the original polling fallback.
        timer = new DispatcherTimer();
        UpdateRefreshInterval();
        timer.Tick += (_, _) =>
        {
            RefreshForeground();
            // Reconcile missed dock/reconnect notifications without polling windows while hidden.
            long now = Environment.TickCount64;
            if (now - lastDisplayCheck >= 4800) { lastDisplayCheck = now; RefreshDisplaysAsync(); }
        };
        timer.Start();
        Panel.RefreshDisplays(initialDisplays);
        activationEvent = Elevation.CreateUserEvent(showEventName);
        activationWait = ThreadPool.RegisterWaitForSingleObject(activationEvent, (_, _) => Dispatcher.BeginInvoke(OpenPanel), null, Timeout.Infinite, false);
        exitEvent = Elevation.CreateUserEvent(exitEventName);
        exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => Dispatcher.BeginInvoke(() => { Exiting = true; Shutdown(); }), null, Timeout.Infinite, false);
        new System.Windows.Interop.WindowInteropHelper(Panel).EnsureHandle();
        if (!e.Args.Contains("--tray")) Panel.Show();
        if (unelevatedFallback)
        {
            AppLog.Write("elevação recusada ou indisponível; executando sem privilégios de administrador");
            Panel.Status("Sem permissão de administrador: janelas elevadas (como Gerenciador de Tarefas) usarão o Alt+Tab do Windows.");
        }
        ConfigureAutoKeyboard();
        ConfigureAltTab();
        if (Preferences.ReplaceAltTab || Preferences.ReplaceWinTab)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Switcher.WarmUp());
    }
    private KeyboardWindow CreateKeyboard()
    {
        var created = new KeyboardWindow(this);
        created.IsVisibleChanged += (_, _) =>
        {
            autoKeyboard?.SetKeyboardVisible(created.IsVisible);
            UpdateRefreshInterval();
        };
        return created;
    }
    private static Icon CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        using var fill = new SolidBrush(Color.FromArgb(16, 24, 32));
        using var pen = new Pen(Color.FromArgb(157, 229, 203), 3);
        graphics.FillRectangle(fill, 3, 5, 26, 19);
        graphics.DrawRectangle(pen, 3, 5, 26, 19);
        graphics.DrawLine(pen, 16, 24, 16, 28);
        graphics.DrawLine(pen, 10, 29, 22, 29);
        nint handle = bitmap.GetHicon();
        try { using var original = Icon.FromHandle(handle); return (Icon)original.Clone(); }
        finally { Native.DestroyIcon(handle); }
    }
    private void DisplayChanged(object? sender, EventArgs e)
    {
        Desktop.InvalidateDisplaysCache();
        RefreshDisplaysAsync(logChange: true);
    }
    private void RefreshDisplaysAsync(bool logChange = false)
    {
        if (Exiting) return;
        if (!logChange && Interlocked.CompareExchange(ref refreshingDisplays, 1, 0) != 0) return;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var displays = Desktop.Displays();
                if (logChange) AppLog.Displays("configuração de telas mudou", displays);
                if (!Exiting) Dispatcher.BeginInvoke(() => { if (!Exiting) Panel.RefreshDisplays(displays); });
            }
            finally
            {
                if (!logChange) Volatile.Write(ref refreshingDisplays, 0);
            }
        });
    }
    private void RefreshForeground()
    {
        if (Exiting) return;
        Sender.ObserveForeground();
        Switcher.ObserveForeground();
        if (keyboard is { IsVisible: true }) keyboard.RefreshTarget();
    }
    private void UpdateRefreshInterval()
    {
        if (timer != null)
            timer.Interval = TimeSpan.FromMilliseconds(foregroundObserver == null ? 400 : keyboard is { IsVisible: true } ? 1000 : 4800);
    }
    public void Save(Preferences preferences)
    {
        try
        {
            Store.Save(preferences); Preferences = preferences; Panel.RefreshDisplays();
            ConfigureAutoKeyboard();
            ConfigureAltTab();
            if (!preferences.AutoKeyboard && autoPolicy.Evaluate(null) == AutoKeyboardAction.Hide) keyboard?.Hide();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Panel.Status("Não foi possível salvar as preferências: " + ex.Message); }
    }
    private void ConfigureAutoKeyboard()
    {
        if (Preferences.AutoKeyboard)
        {
            autoKeyboard ??= new AutoKeyboardService(Dispatcher, OnTextFocus, Panel.Status);
            autoKeyboard.SetKeyboardVisible(keyboard is { IsVisible: true });
            autoKeyboard.SetEnabled(true);
        }
        else autoKeyboard?.SetEnabled(false);
    }
    internal bool IsAltTabHookActive => altTabHook?.State.IsActive == true;
    internal long StartPinnedAltTab(nint handle, SwitcherMode mode) => altTabHook?.State.StartPinned(handle, mode) ?? 0;
    internal void EndAltTab(long session) => altTabHook?.State.EndSession(session);
    internal void SetAltTabHookWindow(long session, nint handle, nint unactivatedForeground = 0) =>
        altTabHook?.State.SetWindow(session, handle, unactivatedForeground);
    internal void SetAltTabMovementWindow(long session, nint handle) => altTabHook?.State.SetMovementWindow(session, handle);
    internal void DeferAltTabToWindows() => altTabHook?.DeferToWindows();
    internal void PinAltTab(long session) => altTabHook?.State.SetPinned(session);
    internal bool TryEndReleasedModifier(long session) => altTabHook?.State.TryEndReleasedModifier(session) == true;

    /// <summary>Virtual desktops for the Win+Tab switcher; one instance keeps the probed Windows interfaces.</summary>
    internal VirtualDesktops Desktops { get; } = new();

    public void OpenSwitcher(bool fromPortableDock = false, SwitcherMode mode = SwitcherMode.Recent) =>
        Switcher?.Open(fromPortableDock ? SelectedDisplay : null, mode);

    private void ConfigureAltTab()
    {
        if (Preferences.ReplaceAltTab || Preferences.ReplaceWinTab)
        {
            if (altTabHook != null)
            {
                altTabHook.State.SetModes(Preferences.ReplaceAltTab, Preferences.ReplaceWinTab);
                altTabHook.State.SetEnabled(true);
                return;
            }
            try
            {
                altTabHook = new AltTabHook(Dispatcher, cmd => Switcher.HandleCommand(cmd));
                altTabHook.State.SetModes(Preferences.ReplaceAltTab, Preferences.ReplaceWinTab);
            }
            catch (System.ComponentModel.Win32Exception ex) { Panel?.Status("Não foi possível ativar a substituição do Alt+Tab: " + ex.Message); }
        }
        else if (altTabHook != null)
        {
            Switcher.CancelHookSession();
            altTabHook.Dispose();
            altTabHook = null;
        }
    }
    public void SetDisplay(DisplayInfo? display)
    {
        bool changed = SelectedDisplay != display;
        SelectedDisplay = display;
        if (Dock is null) return;
        if (display == null) { autoPolicy.Reset(); keyboard?.Hide(); Dock.Hide(); return; }
        if (Preferences.ShowDock)
        {
            if (!Dock.IsVisible) Dock.Show();
            if (changed || !Dock.IsPositioned) Dock.Place(display);
        }
        else Dock.Hide();
        if (changed && keyboard is { IsVisible: true }) keyboard.Place(display);
    }
    public void OpenPanel()
    {
        Panel.SelectSection(false);
        Panel.Show(); Panel.WindowState = WindowState.Normal;
        if (SelectedDisplay != null) Panel.PlaceOnDisplay(SelectedDisplay);
        Panel.Activate(); Panel.RefreshWindows();
    }
    public void OpenDisplayControls()
    {
        Panel.OpenDisplayControls();
    }
    public void ToggleKeyboard()
    {
        if (keyboard is { IsVisible: true }) { HideKeyboard(); return; }
        if (SelectedDisplay == null) { OpenPanel(); Panel.Status("Escolha a tela que receberá o teclado e a faixa de atalhos."); return; }
        autoPolicy.ManualVisibility(true);
        autoKeyboard?.CancelPendingTouch();
        ShowKeyboard();
    }
    public void HideKeyboard() { autoKeyboard?.CancelPendingTouch(); autoPolicy.ManualVisibility(false); keyboard?.Hide(); }
    private void ShowKeyboard()
    {
        if (SelectedDisplay == null) return;
        Sender.ObserveForeground();
        Keyboard.Show(); Keyboard.Place(SelectedDisplay); Keyboard.RefreshTarget();
    }
    private void OnTextFocus(FocusedField? field, System.Windows.Point? touchPoint)
    {
        if (!Preferences.AutoKeyboard || SelectedDisplay == null) return;
        var bounds = SelectedDisplay.Bounds;
        var screen = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        // Use the field's center so text fields on the other monitor do not summon this keyboard.
        bool here = field != null && screen.Contains(new System.Windows.Point(field.Bounds.Left + field.Bounds.Width / 2, field.Bounds.Top + field.Bounds.Height / 2));
        bool touchedHere = touchPoint.HasValue && screen.Contains(touchPoint.Value);
        var action = autoPolicy.Evaluate(here ? field!.Id : null, touchedHere);
        InputTrace.Write($"decision field={field != null} fieldHere={here} touch={touchPoint.HasValue} touchedHere={touchedHere} action={action}");
        if (action == AutoKeyboardAction.Show) ShowKeyboard();
        else if (action == AutoKeyboardAction.Hide) keyboard?.Hide();
    }
    public void ExitApp() { if (Panel is not null && !Panel.CanExit) return; Exiting = true; Shutdown(); }
    private void ReleaseSingleInstanceMutex()
    {
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); }
        catch (ApplicationException) { }
        mutex.Dispose();
        mutex = null;
    }
    private void ToggleRunAsAdmin()
    {
        bool next = !Preferences.RunAsAdmin;
        Save(Preferences with { RunAsAdmin = next });
        if (!next)
        {
            _ = System.Threading.Tasks.Task.Run(Elevation.RemoveOnDemandTasks);
            Panel.Status("Execução como administrador desativada. Reinicie o aplicativo se desejar voltar ao modo padrão.");
            return;
        }
        if (Elevation.IsAdministrator())
        {
            _ = System.Threading.Tasks.Task.Run(() => Elevation.EnsureOnDemandTasks(Environment.ProcessPath));
            return;
        }
        string mutexName = @"Local\TelaPortatil-" + Environment.UserName;
        string[] relaunchArgs = Panel.IsVisible ? [] : ["--tray"];
        ReleaseSingleInstanceMutex();
        if (Elevation.TryRelaunchElevated(relaunchArgs, mutexName))
        {
            Exiting = true;
            Shutdown();
            return;
        }
        mutex = Elevation.CreateSingleInstanceMutex(mutexName, out bool reacquired);
        if (!reacquired)
        {
            Exiting = true;
            Shutdown();
            return;
        }
        Panel.Status("Não foi possível elevar agora; janelas de administrador usarão o Alt+Tab do Windows.");
    }
    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        timer?.Stop();
        foregroundObserver?.Dispose();
        autoKeyboard?.Dispose();
        altTabHook?.Dispose();
        InputTrace.Stop();
        WindowWatch.StopAll();
        AppLog.Write($"saída código={e.ApplicationExitCode}");
        AppLog.Stop();
        activationWait?.Unregister(null); activationEvent?.Dispose();
        exitWait?.Unregister(null); exitEvent?.Dispose();
        tray?.ContextMenuStrip?.Dispose(); tray?.Dispose(); trayIcon?.Dispose();
        ReleaseSingleInstanceMutex();
        base.OnExit(e);
    }
}
