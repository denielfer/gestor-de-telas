using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ControleTelas;

public partial class DisplayPanel : UserControl, IDisposable
{
    private DisplaySnapshot? current;
    private DisplaySnapshot? known;
    private bool previewMode;
    private readonly Dictionary<string, CheckBox> selections = new();
    private MonitorState[] displayedMonitors = [];
    private Window? host;
    private Action? showHost, exitHost;
    private DisplaySettingsView? settingsView;
    public bool CanExit => !Busy;
    // The panel and the embedded editor share one page: an operation in either blocks the other.
    private bool Busy => busy || settingsView?.IsBusy == true;
    public event Action? OperationStateChanged;
    internal event Action? ContentRefreshed;
    private static readonly SolidColorBrush ActiveHeadingBrush = FrozenBrush(235, 240, 247);
    private static readonly SolidColorBrush InactiveHeadingBrush = FrozenBrush(145, 162, 186);
    private static readonly SolidColorBrush SubtleTextBrush = FrozenBrush(166, 179, 198);
    private static readonly SolidColorBrush RowBackgroundBrush = FrozenBrush(27, 37, 52);
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer displayChangeTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    // A waking or reconnected monitor answers DDC/CI only after it settles, and some
    // reset their brightness late: check again at each of BrightnessTriggers.Attempts.
    private readonly DispatcherTimer brightnessTimer = new();
    private int brightnessAttempt;
    private string brightnessReason = "início";
    private IntPtr displayStateRegistration;
    internal BrightnessService Brightness { get; set; } = BrightnessService.Shared;
    private const uint NoRepeat = 0x4000;
    private readonly HotkeyRegistry hotkeys;
    private readonly HotkeyEditor[] hotkeyEditors;
    private readonly List<BrightnessControl> brightnessRows = new();
    private MonitorMenuWindow? monitorMenu;
    // Screens settle for a moment after a change; check each monitor's mode once they did.
    private readonly DispatcherTimer modeTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private string modeReason = "início";
    private bool modeCheckRunning, modeCheckAgain;
    internal ModeMemory Modes { get; set; } = ModeMemory.Shared;
    private bool busy, exitRequested, updatingStartup, updatingSelections, updatingModeMemory;
    private HwndSource? source;
    private IntPtr handle;

    public DisplayPanel() : this(false) { }

    internal DisplayPanel(bool preview)
    {
        previewMode = preview;
        InitializeComponent();
        hotkeys = new HotkeyRegistry(HotkeyStore.Shared,
            (action, hotkey) => NativeDisplay.RegisterHotKey(handle, (int)action, hotkey.Modifiers | NoRepeat, hotkey.Key),
            action => NativeDisplay.UnregisterHotKey(handle, (int)action));
        hotkeyEditors = [new(HotkeyAction.Restore, "Restaurar layout original", hotkeys),
            new(HotkeyAction.MonitorMenu, "Menu do monitor onde está o mouse", hotkeys)];
        foreach (var editor in hotkeyEditors)
        {
            editor.Changed += UpdateHotkeys;
            Shortcuts.Children.Add(editor);
        }
        UpdateStartupCheck();
        UpdateModeMemoryCheck();
        if (preview) { Refresh(); return; }
        IsVisibleChanged += (_, _) =>
        {
            UpdateRefreshActivity();
            if (IsVisible && !previewMode && !exitRequested && !Busy && (current is null || settingsView is null))
                Refresh(preserveSelection: current is not null, loadEditor: true);
            else
                QueueDisplayRefresh();
        };
        refreshTimer.Tick += (_, _) => { if (IsVisible && !Busy) Refresh(true); };
        displayChangeTimer.Tick += (_, _) => { displayChangeTimer.Stop(); if (IsVisible && !Busy) Refresh(true); };
        brightnessTimer.Tick += (_, _) => BrightnessTick();
        modeTimer.Tick += (_, _) => ModeTick();
    }

    public void AttachHost(Window window, Action show, Action exit)
    {
        if (host is not null) throw new InvalidOperationException("O painel já tem uma janela.");
        host = window; showHost = show; exitHost = exit;
        host.Activated += HostActivated;
        host.SourceInitialized += HostInitialized;
        host.Closed += HostClosed;
        if (new WindowInteropHelper(host).Handle != IntPtr.Zero) InitializeMessages();
    }

    private void HostActivated(object? sender, EventArgs e) => QueueDisplayRefresh();
    private void HostInitialized(object? sender, EventArgs e) => InitializeMessages();
    private void HostClosed(object? sender, EventArgs e) => Dispose();
    private void InitializeMessages()
    {
        if (source is not null || host is null) return;
        handle = new WindowInteropHelper(host).Handle;
        source = HwndSource.FromHwnd(handle);
        source.AddHook(WindowMessage);
        hotkeys.Start();
        UpdateHotkeys();
        if (!previewMode) displayStateRegistration = BrightnessTriggers.Register(handle);
        QueueBrightnessEnforcement("início");
        QueueModeCheck("início");
    }

    private void UpdateHotkeys() { foreach (var editor in hotkeyEditors) editor.Update(); }

    private void QueueModeCheck(string reason)
    {
        modeTimer.Stop();
        if (previewMode || exitRequested) return;
        modeReason = reason;
        modeTimer.Start();
    }

    /// <summary>
    /// Remembers each monitor's mode and restores it when the monitor comes back on a
    /// connection Windows does not know (see <see cref="ModeMemory"/>), also from the tray.
    /// </summary>
    private void ModeTick()
    {
        modeTimer.Stop();
        if (exitRequested) return;
        // Never during a change made here: it is learned once confirmed or reverted.
        if (Busy) { modeTimer.Start(); return; }
        if (modeCheckRunning) { modeCheckAgain = true; return; }
        modeCheckRunning = true;
        var service = Modes; var reason = modeReason;
        _ = Task.Run(() =>
        {
            try { service.Check(reason); }
            catch (Exception ex) { ModeMemory.Log?.Invoke($"modo ({reason}): leitura das telas falhou: {ex.Message}"); }
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            modeCheckRunning = false;
            if (modeCheckAgain) { modeCheckAgain = false; QueueModeCheck(reason); }
        }), TaskScheduler.Default);
    }

    private void QueueBrightnessEnforcement(string reason)
    {
        brightnessTimer.Stop();
        if (previewMode || exitRequested) return;
        brightnessReason = reason; brightnessAttempt = 0;
        brightnessTimer.Interval = BrightnessTriggers.Attempts[0];
        brightnessTimer.Start();
    }

    private void BrightnessTick()
    {
        brightnessTimer.Stop();
        EnforceBrightness(brightnessReason);
        if (++brightnessAttempt >= BrightnessTriggers.Attempts.Length) return;
        brightnessTimer.Interval = BrightnessTriggers.Attempts[brightnessAttempt] - BrightnessTriggers.Attempts[brightnessAttempt - 1];
        brightnessTimer.Start();
    }

    /// <summary>
    /// Re-applies saved brightness levels when screens change, after sleep and when a
    /// display turns back on, even with the window hidden in the tray.
    /// </summary>
    private void EnforceBrightness(string reason)
    {
        var service = Brightness;
        if (!service.HasSettings) return;
        _ = Task.Run(() =>
        {
            try { service.Enforce(DisplayService.Describe(DisplayService.Query()), reason); }
            catch (Exception ex) { BrightnessService.Log?.Invoke($"brilho ({reason}): leitura das telas falhou: {ex.Message}"); }
        });
    }

    public void Dispose()
    {
        exitRequested = true;
        hotkeys.Stop();
        monitorMenu?.Close();
        source?.RemoveHook(WindowMessage); source = null;
        refreshTimer.Stop(); displayChangeTimer.Stop(); brightnessTimer.Stop(); modeTimer.Stop();
        BrightnessTriggers.Unregister(handle, displayStateRegistration); displayStateRegistration = IntPtr.Zero;
        if (host is not null)
        {
            host.Activated -= HostActivated;
            host.SourceInitialized -= HostInitialized;
            host.Closed -= HostClosed;
            host = null;
        }
    }

    public void PopulateTray(Forms.ContextMenuStrip menu)
    {
        if (!Busy) Refresh(preserveSelection: true, loadEditor: IsVisible);
        BuildTrayMenu(menu);
    }

    private void QueueDisplayRefresh()
    {
        displayChangeTimer.Stop();
        if (IsVisible && !previewMode && !exitRequested) displayChangeTimer.Start();
    }

    private void UpdateRefreshActivity()
    {
        // Hidden windows do no automatic driver reads, including display notifications.
        // Opening the window or its tray menu obtains a fresh snapshot on demand.
        refreshTimer.Stop();
        if (IsVisible && !previewMode && !exitRequested) refreshTimer.Start();
        else displayChangeTimer.Stop();
    }

    private void BuildTrayMenu(Forms.ContextMenuStrip menu)
    {
        foreach (Forms.ToolStripItem item in menu.Items.Cast<Forms.ToolStripItem>().ToArray()) item.Dispose();
        menu.Items.Clear();
        menu.Items.Add("Abrir Controle de Telas", null, (_, _) => ShowWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Telas — clique para ativar ou desativar") { Enabled = false });
        if (current is not null)
        {
            var activeKeys = displayedMonitors.Where(s => s.Active).Select(s => s.Info.Key).ToHashSet();
            var connectedKeys = displayedMonitors.Where(s => s.Connected).Select(s => s.Info.Key).ToHashSet();
            foreach (var state in displayedMonitors)
            {
                var monitor = state.Info;
                var action = state.Active ? "Desativar" : "Ativar";
                var item = new Forms.ToolStripMenuItem($"{action} {monitor.GdiName} · {monitor.Name} · {monitor.Output} · {monitor.Hertz:0.##} Hz" +
                    (state.Connected ? "" : " (desconectada)"))
                { Checked = state.Active, Enabled = !Busy && state.Connected && MonitorSelection.CanDeselect(monitor.Key, activeKeys, connectedKeys) };
                if (state.Active && !item.Enabled && !Busy && state.Connected) item.ToolTipText = MonitorSelection.MinimumMessage;
                item.Click += (_, _) => ToggleFromTray(monitor.Key);
                menu.Items.Add(item);
            }
        }
        var restore = menu.Items.Add("Restaurar layout original", null, (_, _) => RestoreClick(this, new RoutedEventArgs()));
        restore.Enabled = !Busy && File.Exists(SnapshotStore.BackupPath);
        var settings = menu.Items.Add("Ajustar resolução, Hz, HDR e posição", null, (_, _) => OpenSettings());
        settings.Enabled = !Busy && current?.Paths.Length > 0;
        // After the tray menu is gone, so it does not take the focus back.
        var picture = menu.Items.Add("Menu do monitor" + (hotkeys.Working(HotkeyAction.MonitorMenu) is { } shortcut ? $" ({shortcut})" : ""), null, (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ToggleMonitorMenu));
        picture.Enabled = !Busy;
        menu.Items.Add("Atualizar telas", null, (_, _) => { if (!Busy) Refresh(true); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        var startup = new Forms.ToolStripMenuItem("Iniciar com o Windows") { Checked = StartupRegistration.IsEnabled };
        startup.Click += (_, _) => SetStartup(!StartupRegistration.IsEnabled);
        menu.Items.Add(startup);
        var remember = new Forms.ToolStripMenuItem("Lembrar resolução e Hz de cada monitor") { Checked = Modes.Enabled,
            ToolTipText = "Ao reconectar um monitor em outra porta ou com outras telas, volta à resolução e Hz que ele usava." };
        remember.Click += (_, _) => SetModeMemory(!Modes.Enabled);
        menu.Items.Add(remember);
        menu.Items.Add(new Forms.ToolStripSeparator());
        var quit = menu.Items.Add("Sair", null, (_, _) => RequestExit());
        quit.Enabled = CanExit;
    }

    internal Forms.ContextMenuStrip CreateTrayPreview()
    {
        var menu = new Forms.ContextMenuStrip();
        BuildTrayMenu(menu);
        return menu;
    }

    private void ToggleFromTray(string key)
    {
        if (Busy) return;
        ShowWindow();
        Refresh();
        if (selections.TryGetValue(key, out var check))
        {
            var state = displayedMonitors.Single(m => m.Info.Key == key);
            var selected = SelectedKeys();
            if (state.Active && !MonitorSelection.CanDeselect(key, selected, ConnectedKeys()))
            { StatusText.Text = MonitorSelection.MinimumMessage; return; }
            check.IsChecked = !state.Active;
            ApplyClick(this, new RoutedEventArgs());
        }
    }

    internal void RequestExit()
    {
        if (!CanExit) return;
        exitRequested = true;
        exitHost?.Invoke();
    }

    private void UpdateStartupCheck()
    {
        updatingStartup = true;
        try { StartupCheck.IsChecked = StartupRegistration.IsEnabled; }
        finally { updatingStartup = false; }
    }
    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        if (!updatingStartup) SetStartup(StartupCheck.IsChecked == true);
    }
    private void SetStartup(bool enabled)
    {
        try
        {
            StartupRegistration.SetEnabled(enabled);
            StatusText.Text = enabled ? "Inicialização com o Windows ativada. O aplicativo abrirá na bandeja." : "Inicialização com o Windows desativada.";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { UpdateStartupCheck(); }
    }

    private void UpdateModeMemoryCheck()
    {
        updatingModeMemory = true;
        try { ModeMemoryCheck.IsChecked = Modes.Enabled; }
        finally { updatingModeMemory = false; }
    }
    private void ModeMemoryChanged(object sender, RoutedEventArgs e)
    {
        if (!updatingModeMemory) SetModeMemory(ModeMemoryCheck.IsChecked == true);
    }
    private void SetModeMemory(bool enabled)
    {
        try
        {
            Modes.Enabled = enabled;
            StatusText.Text = enabled
                ? "Cada monitor volta à resolução e Hz que usava, mesmo em outra porta ou com outras telas."
                : "Resolução e Hz por monitor desativados. O Windows decide o modo de cada nova conexão.";
            if (enabled) QueueModeCheck("ativado");
        }
        catch (Exception ex) { ShowError(ex); }
        finally { UpdateModeMemoryCheck(); }
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is 0x007E or 0x0219 or 0x001A) QueueDisplayRefresh();
        if (BrightnessTriggers.Reason(message, wParam, lParam) is string reason) QueueBrightnessEnforcement(reason);
        if (message == BrightnessTriggers.DisplayChange) QueueModeCheck("telas mudaram");
        if (message == BrightnessTriggers.DisplayChange) monitorMenu?.CheckDisplay(); // its place and monitor may be gone
        if (message == 0x0312 && wParam.ToInt32() == (int)HotkeyAction.Restore)
        {
            handled = true;
            if (!Busy) RestoreClick(this, new RoutedEventArgs());
        }
        if (message == 0x0312 && wParam.ToInt32() == (int)HotkeyAction.MonitorMenu)
        {
            handled = true;
            ToggleMonitorMenu();
        }
        return IntPtr.Zero;
    }

    private void MonitorMenuClick(object sender, RoutedEventArgs e) => ToggleMonitorMenu();

    /// <summary>Opens the picture menu over the monitor under the mouse, or closes it.</summary>
    private async void ToggleMonitorMenu()
    {
        if (monitorMenu is not null) { monitorMenu.Close(); return; }
        if (Busy || previewMode || exitRequested) return;
        try
        {
            var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
            var monitor = DisplayService.Describe(DisplayService.Query())
                .FirstOrDefault(m => string.Equals(@"\\.\" + m.GdiName, screen.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (monitor is null) return;
            var menu = monitorMenu = new MonitorMenuWindow(monitor, PictureService.Shared, new WindowsHdrDevice(), screen.WorkingArea);
            menu.Closed += async (_, _) =>
            {
                monitorMenu = null;
                // The brightness rows of the list were read before these changes.
                await menu.FlushAsync();
                if (!exitRequested) foreach (var row in brightnessRows.ToArray()) _ = row.LoadAsync();
            };
            menu.Show();
            menu.Activate();
            await menu.LoadAsync();
        }
        catch (Exception ex) { BrightnessService.Log?.Invoke("menu do monitor: " + ex.Message); StatusText.Text = ex.Message; }
    }

    internal void ShowWindow() => showHost?.Invoke();
    private void TrayClick(object sender, RoutedEventArgs e) => host?.Hide();
    private void RefreshClick(object sender, RoutedEventArgs e) { if (!Busy) Refresh(); }
    /// <param name="keepEdits">Keep pending adjustments in the editor when the displays changed.
    /// False after the panel itself changed the layout, so the editor shows what is live.</param>
    private void Refresh(bool preserveSelection = false, bool keepEdits = true, bool loadEditor = true)
    {
        preserveSelection = preserveSelection && current is not null;
        displayChangeTimer.Stop();
        refreshTimer.Stop();
        try
        {
            var previous = selections.ToDictionary(p => p.Key, p => p.Value.IsChecked == true);
            current = HdrService.Capture(DisplayService.Query());
            if (known is null)
            {
                var file = File.Exists(SnapshotStore.CatalogPath) ? SnapshotStore.CatalogPath : SnapshotStore.BackupPath;
                if (File.Exists(file))
                {
                    known = SnapshotStore.Load(file);
                    if (known.Monitors.Length == 0)
                        known = DisplayService.WithDescriptions(known, DisplayService.DescribeSaved(known));
                }
            }
            var connected = DisplayService.Query(NativeDisplay.AllPaths);
            var remembered = DisplayService.Discover(known, current, connected);
            if (!previewMode && (known is null || !MonitorCatalog.Equivalent(known, remembered)))
                SnapshotStore.Save(SnapshotStore.CatalogPath, remembered);
            known = remembered;
            var monitors = MonitorCatalog.States(known, current, connected);
            if (preserveSelection && monitors.SequenceEqual(displayedMonitors))
            {
                if (loadEditor && settingsView is null) LoadEditor(keepEdits);
                RestoreButton.IsEnabled = !Busy && File.Exists(SnapshotStore.BackupPath);
                UpdateSelectionSafeguards();
                UpdateStartupCheck();
                ContentRefreshed?.Invoke();
                return;
            }
            ShowMonitors(monitors, preserveSelection ? previous : null, showBrightness: !previewMode);
            UpdateSelectionSafeguards();
            RestoreButton.IsEnabled = !Busy && File.Exists(SnapshotStore.BackupPath);
            if (loadEditor || settingsView is not null) LoadEditor(keepEdits);
            if (!preserveSelection) ShowSummary();
            UpdateStartupCheck();
            ContentRefreshed?.Invoke();
        }
        catch (Exception ex)
        {
            ApplyButton.IsEnabled = false;
            if (preserveSelection) StatusText.Text = ex.Message;
            else ShowError(ex);
        }
        finally
        {
            UpdateRefreshActivity();
        }
    }

    /// <param name="previous">Selection to keep where the monitor's state did not change; null to show what is active.</param>
    private void ShowMonitors(MonitorState[] monitors, Dictionary<string, bool>? previous, bool showBrightness)
    {
        var previousStates = displayedMonitors;
        displayedMonitors = monitors;
        selections.Clear();
        MonitorList.Children.Clear();
        brightnessRows.Clear();
        foreach (var state in monitors)
        {
            var monitor = state.Info;
            var content = new StackPanel();
            var status = !state.Connected ? "Desconectada" : state.Active ? "Ativa" : "Desativada";
            var heading = new TextBlock { Text = $"{monitor.GdiName}  ·  {monitor.Name}  ·  {status}", FontWeight = FontWeights.SemiBold,
                Foreground = state.Active ? ActiveHeadingBrush : InactiveHeadingBrush };
            content.Children.Add(heading);
            var badge = monitor.Width >= 3840 && monitor.Height >= 2160 ? "  ·  4K" : "";
            content.Children.Add(new TextBlock { Text = (state.Active ? "" : "Configuração salva: ") +
                $"{monitor.Width} × {monitor.Height}  ·  {monitor.Hertz:0.##} Hz{badge}" +
                (string.IsNullOrEmpty(monitor.Output) ? "" : $"  ·  {monitor.Output}") +
                (state.Active && monitor.Primary ? "  ·  Principal" : ""), FontSize = 13, Foreground = SubtleTextBrush, Margin = new Thickness(0, 6, 0, 0) });
            var oldState = previousStates.FirstOrDefault(s => s.Info.Key == monitor.Key);
            var check = new CheckBox { Content = content,
                IsChecked = previous is not null && oldState?.Active == state.Active && oldState.Connected == state.Connected &&
                    previous.TryGetValue(monitor.Key, out var enabled) ? enabled : state.Active,
                IsEnabled = state.Connected,
                ToolTip = !state.Connected ? "Reconecte o monitor para ativá-lo." : state.Active ?
                    "Desmarque e aplique para desativar." : "Marque e aplique para reativar esta tela.",
                Padding = new Thickness(12, 0, 0, 0) };
            selections.Add(monitor.Key, check);
            check.Checked += SelectionChanged;
            check.Unchecked += SelectionChanged;
            ToolTipService.SetShowOnDisabled(check, true);
            var configure = new Button { Content = "Ajustar", IsEnabled = state.Active,
                ToolTip = state.Active ? "Mostrar esta tela nos ajustes abaixo: resolução, Hz, HDR, orientação e posição." :
                    "Ative esta tela para ajustar seus modos de vídeo.",
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            ToolTipService.SetShowOnDisabled(configure, true);
            configure.Click += (_, _) => OpenSettings(monitor.Key);
            var rowContent = new Grid();
            rowContent.ColumnDefinitions.Add(new ColumnDefinition());
            rowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rowContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rowContent.Children.Add(check); Grid.SetColumn(configure, 1); rowContent.Children.Add(configure);
            if (state.Active && state.Connected && showBrightness)
            {
                // Outside the check box, so dragging the slider never toggles the screen.
                var brightness = new BrightnessControl(monitor, Brightness);
                Grid.SetRow(brightness, 1); Grid.SetColumnSpan(brightness, 2);
                rowContent.Children.Add(brightness);
                brightnessRows.Add(brightness);
                _ = brightness.LoadAsync();
            }
            var row = new Border { Background = RowBackgroundBrush, CornerRadius = new CornerRadius(9),
                Padding = new Thickness(20), Margin = new Thickness(0, 0, 0, 10), Child = rowContent };
            MonitorList.Children.Add(row);
        }
    }

    private void ShowSummary() =>
        StatusText.Text = $"{displayedMonitors.Count(m => m.Active)} tela(s) ativa(s), {displayedMonitors.Count(m => !m.Active && m.Connected)} desativada(s). " + (RestoreButton.IsEnabled ?
            "Layout original salvo e disponível para restauração." : "O layout original será salvo antes da primeira alteração.");

    /// <summary>Shows the given monitors in place of the driver's; from then on nothing is read from Windows.</summary>
    internal void LoadPreviewForTest(MonitorState[] monitors, EditorState editor)
    {
        previewMode = true;
        UpdateRefreshActivity();
        current = editor.Snapshot;
        ShowMonitors(monitors, null, showBrightness: true);
        UpdateSelectionSafeguards();
        RestoreButton.IsEnabled = true;
        ShowEditor(new DisplaySettingsView(editor));
        ShowSummary();
        ContentRefreshed?.Invoke();
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (Busy || current is null || known is null) return;
        var selected = SelectedKeys();
        try { MonitorSelection.EnsureNotEmpty(selected, ConnectedKeys()); }
        catch (InvalidOperationException ex) { StatusText.Text = ex.Message; return; }
        if (selected.SetEquals(current.Paths.Select(p => p.Key)))
        { StatusText.Text = "Marque para ativar ou desmarque para desativar uma tela e clique em Aplicar seleção."; return; }
        DisplayGuard? guard = null;
        var wasApplied = false;
        SetBusy(true);
        try
        {
            // Refresh the snapshot immediately before mutating; reject a stale selection.
            var before = HdrService.Capture(DisplayService.Query());
            if (!DisplayService.SameTopology(before, current))
                throw new InvalidOperationException("A configuração das telas mudou. Atualize a lista antes de aplicar.");
            var next = MonitorCatalog.Select(known, before, selected, DisplayService.Query(NativeDisplay.AllPaths));
            DisplayService.Validate(next);
            // Never overwrite the baseline while any of its displays remain disabled.
            if (!File.Exists(SnapshotStore.BackupPath) || DisplayService.SameTopology(before,
                DisplayService.Relink(SnapshotStore.Load(SnapshotStore.BackupPath), DisplayService.Query(NativeDisplay.AllPaths))))
                SnapshotStore.Save(SnapshotStore.BackupPath, before);
            guard = new DisplayGuard(before);
            DisplayService.Apply(next);
            wasApplied = true;
            MoveToActiveScreen();
            guard.BeginConfirmation();
            var accepted = new ConfirmWindow { Owner = host }.ShowDialog() == true;
            if (!accepted || !guard.Confirm())
            {
                await guard.RevertAsync();
                StatusText.Text = "Alteração revertida. O layout anterior foi restaurado.";
            }
            else StatusText.Text = "Seleção aplicada. Marque uma tela desativada e aplique para reativá-la.";
        }
        catch (Exception ex)
        {
            if (guard is not null)
            {
                try { await guard.RevertAsync(); }
                catch (Exception rollback) { ex = new InvalidOperationException(ex.Message + "\n\nRestauração: " + rollback.Message); }
            }
            ShowError(ex);
        }
        finally
        {
            guard?.Dispose();
            SetBusy(false);
            var status = StatusText.Text;
            Refresh(keepEdits: false);
            StatusText.Text = status;
            if (wasApplied) MoveToActiveScreen();
        }
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        ShowWindow();
        if (!File.Exists(SnapshotStore.BackupPath)) { StatusText.Text = "Nenhum layout original salvo. Aplique uma seleção primeiro."; return; }
        DisplayGuard? guard = null;
        SetBusy(true);
        try
        {
            var before = HdrService.Capture(DisplayService.Query());
            var connected = DisplayService.Query(NativeDisplay.AllPaths);
            var saved = DisplayService.PrepareRestore(DisplayService.Relink(SnapshotStore.Load(SnapshotStore.BackupPath), connected), before);
            DisplayService.EnsureConnected(saved, connected, known?.Monitors);
            DisplayService.Validate(saved);
            guard = new DisplayGuard(before);
            DisplayService.Apply(saved);
            MoveToActiveScreen();
            guard.BeginConfirmation();
            if (new ConfirmWindow { Owner = host }.ShowDialog() == true && guard.Confirm())
                StatusText.Text = "Layout original restaurado.";
            else
            {
                await guard.RevertAsync();
                StatusText.Text = "Restauração cancelada. Voltamos ao layout anterior.";
            }
        }
        catch (Exception ex)
        {
            if (guard is not null)
            {
                try { await guard.RevertAsync(); }
                catch (Exception rollback) { ex = new InvalidOperationException(ex.Message + "\n\nRestauração: " + rollback.Message); }
            }
            ShowError(ex);
        }
        finally
        {
            guard?.Dispose();
            SetBusy(false);
            var status = StatusText.Text;
            Refresh(keepEdits: false);
            StatusText.Text = status;
        }
    }

    /// <summary>Shows the adjustments section of the page, optionally with one monitor selected.</summary>
    private void OpenSettings(string? key = null)
    {
        ShowWindow();
        if (Busy) return;
        if (settingsView is null) { if (current is null) Refresh(); else { LoadEditor(keepEdits: true); ContentRefreshed?.Invoke(); } }
        if (settingsView is null) return;
        if (key is not null) settingsView.SelectMonitor(key);
        // The tab hosting the panel may only have become visible now; scroll after layout.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SettingsSection.BringIntoView());
    }

    private void LoadEditor(bool keepEdits)
    {
        if (settingsView?.IsBusy == true) return;
        if (current is null || current.Paths.Length == 0)
        {
            CloseEditor("Ative uma tela para ajustar resolução, Hz, HDR e posição.");
            return;
        }
        if (settingsView is not null) { settingsView.Reload(keepEdits); return; }
        try
        {
            ShowEditor(new DisplaySettingsView { EnsureVisible = MoveToActiveScreen });
        }
        catch (Exception ex) { CloseEditor(ex.Message); }
    }

    private void ShowEditor(DisplaySettingsView editor)
    {
        editor.Applied += SettingsApplied;
        editor.BusyChanged += SettingsBusyChanged;
        settingsView = editor;
        SettingsHost.Content = editor;
        SettingsPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void CloseEditor(string message)
    {
        if (settingsView is not null)
        {
            settingsView.Applied -= SettingsApplied;
            settingsView.BusyChanged -= SettingsBusyChanged;
            settingsView = null;
        }
        SettingsHost.Content = null;
        SettingsPlaceholder.Text = message;
        SettingsPlaceholder.Visibility = Visibility.Visible;
    }

    private void SettingsBusyChanged() => UpdateControls();

    private void SettingsApplied()
    {
        Refresh();
        StatusText.Text = "Ajustes de resolução, frequência, HDR e posição confirmados e salvos.";
    }

    private void SetBusy(bool value)
    {
        busy = value;
        UpdateControls();
    }

    private void UpdateControls()
    {
        UpdateSelectionSafeguards();
        RestoreButton.IsEnabled = !Busy && File.Exists(SnapshotStore.BackupPath);
        RefreshButton.IsEnabled = !Busy;
        MonitorList.IsEnabled = !Busy;
        // Only the panel's own operations disable the editor: while the editor is busy
        // its confirmation buttons must stay usable.
        SettingsHost.IsEnabled = !busy;
        OperationStateChanged?.Invoke();
    }

    private HashSet<string> SelectedKeys() => selections.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToHashSet();
    private HashSet<string> ConnectedKeys() => displayedMonitors.Where(s => s.Connected).Select(s => s.Info.Key).ToHashSet();

    private void SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (updatingSelections) return;
        UpdateSelectionSafeguards();
    }

    private void UpdateSelectionSafeguards()
    {
        var connected = ConnectedKeys();
        var selected = SelectedKeys();
        // Also recover safely when a pending selection disappears due to unplugging
        // a monitor or a programmatic change, without applying a display change.
        if (!selected.Any(connected.Contains))
        {
            var fallback = displayedMonitors.FirstOrDefault(s => s.Active && s.Connected) ??
                displayedMonitors.FirstOrDefault(s => s.Connected);
            if (fallback is not null && selections.TryGetValue(fallback.Info.Key, out var check))
            {
                updatingSelections = true;
                try { check.IsChecked = true; selected.Add(fallback.Info.Key); }
                finally { updatingSelections = false; }
                StatusText.Text = MonitorSelection.MinimumMessage;
            }
        }
        foreach (var state in displayedMonitors)
        {
            if (!selections.TryGetValue(state.Info.Key, out var check)) continue;
            var canDeselect = MonitorSelection.CanDeselect(state.Info.Key, selected, connected);
            check.IsEnabled = !Busy && state.Connected && canDeselect;
            check.ToolTip = !state.Connected ? "Reconecte o monitor para ativá-lo." : !canDeselect ?
                "Mantenha uma tela marcada. Marque outra antes de desmarcar esta." :
                state.Active ? "Desmarque e aplique para desativar." : "Marque e aplique para reativar esta tela.";
        }
        ApplyButton.IsEnabled = !Busy && selected.Any(connected.Contains);
    }
    private void MoveToActiveScreen()
    {
        // WPF's work area is in device-independent pixels for the primary display.
        var area = SystemParameters.WorkArea;
        ShowWindow();
        if (host is null) return;
        host.Left = area.Left + Math.Max(0, (area.Width - host.ActualWidth) / 2);
        host.Top = area.Top + Math.Max(0, (area.Height - host.ActualHeight) / 2);
    }
    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MessageBox.Show(host!, ex.Message, "Controle de Telas", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
