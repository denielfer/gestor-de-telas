using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ControleTelas;

internal sealed record ResolutionOption(uint Width, uint Height, string Label);

public partial class DisplaySettingsView : UserControl
{
    private DisplaySnapshot original;
    private MonitorAdjustment[] edits;
    private bool loading, busy;
    private MonitorAdjustment? selected, dragging;
    private Point dragStart;
    private int dragX, dragY;
    private double scale = 1, originX, originY;
    private readonly DisplayMap mapVisuals;
    private TaskCompletionSource<bool>? confirmation;
    internal bool IsBusy => busy;
    /// <summary>Diagnostics sink; the host app points it at its log.</summary>
    internal static Action<string>? Log { get; set; }
    internal event Action? Applied;
    internal event Action? BusyChanged;
    internal Action? EnsureVisible { get; set; }

    internal string? SelectedKey => selected?.Monitor.Key;

    internal DisplaySettingsView(string? key = null) : this(SettingsSession.Read(), key) { }

    internal DisplaySettingsView(EditorState state, string? key = null)
    {
        InitializeComponent();
        mapVisuals = new DisplayMap(Map, SelectOnMap);
        original = state.Snapshot;
        edits = state.Monitors;
        if (edits.Length == 0) throw new InvalidOperationException("Nenhuma tela ativa disponível para configurar.");
        loading = true;
        RotationPicker.ItemsSource = new[] { "Paisagem", "Retrato (90°)", "Paisagem invertida", "Retrato (270°)" };
        DockSide.ItemsSource = new[] { "À direita", "À esquerda", "Acima", "Abaixo" }; DockSide.SelectedIndex = 0;
        MonitorPicker.ItemsSource = edits;
        MonitorPicker.SelectedItem = edits.FirstOrDefault(e => e.Monitor.Key == key) ?? edits.First(e => e.Primary);
        selected = (MonitorAdjustment)MonitorPicker.SelectedItem;
        loading = false;
        ShowSelected();
        Loaded += (_, _) => DrawMap();
        Unloaded += (_, _) => confirmation?.TrySetResult(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && confirmation is not null)
            { confirmation.TrySetResult(false); e.Handled = true; }
        };
    }

    /// <summary>Selects a monitor in the editor, as the per-row buttons of the panel do.</summary>
    internal bool SelectMonitor(string key)
    {
        if (busy || !CommitPosition()) return false;
        var edit = edits.FirstOrDefault(e => e.Monitor.Key == key);
        if (edit is null) return false;
        selected = edit;
        loading = true; MonitorPicker.SelectedItem = edit; loading = false;
        ShowSelected();
        return true;
    }

    private void DiscardClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (Reload(keepEdits: false)) SettingsStatus.Text = "Ajustes descartados. Os controles mostram a configuração atual das telas.";
    }
    private void KeepClick(object sender, RoutedEventArgs e) => confirmation?.TrySetResult(true);
    private void RevertClick(object sender, RoutedEventArgs e) => confirmation?.TrySetResult(false);

    internal async Task<bool> ConfirmAsync(TimeSpan? duration = null)
    {
        if (confirmation is not null) throw new InvalidOperationException("Já existe uma confirmação pendente.");
        confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deadline = DateTime.UtcNow + (duration ?? TimeSpan.FromSeconds(20));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        void Tick()
        {
            var seconds = Math.Max(0, (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds));
            ConfirmationCountdown.Text = $"O layout anterior será restaurado em {seconds} segundos.";
            if (seconds == 0) confirmation?.TrySetResult(false);
        }
        timer.Tick += (_, _) => Tick();
        ConfirmationOverlay.Visibility = Visibility.Visible;
        // The editor lives inside a scrolling page: bring the question on screen.
        ConfirmationCard.BringIntoView();
        RevertButton.Focus(); Tick(); timer.Start();
        try { return await confirmation.Task; }
        finally
        {
            timer.Stop(); confirmation = null;
            ConfirmationOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowSelected()
    {
        if (selected is null) return;
        loading = true;
        try
        {
            var choices = selected.Modes.Select(m => (m.Width, m.Height)).Distinct().OrderByDescending(m => m.Width * (ulong)m.Height)
                .Select(m => new ResolutionOption(m.Width, m.Height, selected.Rotation is 2 or 4 ? $"{m.Height} × {m.Width}" : $"{m.Width} × {m.Height}")).ToArray();
            ResolutionPicker.ItemsSource = choices;
            ResolutionPicker.SelectedItem = choices.Single(c => c.Width == selected.Mode.Width && c.Height == selected.Mode.Height);
            FillRates();
            RotationPicker.SelectedIndex = (int)selected.Rotation - 1;
            PositionX.Text = selected.X.ToString(CultureInfo.InvariantCulture); PositionY.Text = selected.Y.ToString(CultureInfo.InvariantCulture);
            HdrToggle.IsChecked = selected.HdrEnabled; HdrToggle.IsEnabled = selected.Hdr.CanChange;
            UpdateHdrStatus();
            PrimaryButton.Content = selected.Primary ? "Tela principal" : "Definir como principal";
            PrimaryButton.IsEnabled = !selected.Primary;
            var anchors = edits.Where(e => e != selected).ToArray();
            AnchorPicker.ItemsSource = anchors; AnchorPicker.SelectedIndex = anchors.Length > 0 ? 0 : -1;
            DockButton.IsEnabled = anchors.Length > 0;
            MonitorDetails.Text = $"{selected.Monitor.GdiName} · {selected.Monitor.Output} · {selected.Modes.Length} modos anunciados pelo driver. " +
                "Para configurar uma tela desativada, ative-a primeiro na lista de telas.";
        }
        finally { loading = false; }
        DrawMap();
    }

    private void FillRates()
    {
        if (selected is null) return;
        var rates = selected.Modes.Where(m => m.Width == selected.Mode.Width && m.Height == selected.Mode.Height)
            .OrderByDescending(m => m.Hertz).ToArray();
        RatePicker.ItemsSource = rates;
        RatePicker.SelectedItem = rates.First(m => DisplayPreferences.SameRate(m, selected.Mode));
    }

    private bool CommitPosition()
    {
        if (selected is null) return true;
        if (!int.TryParse(PositionX.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(PositionY.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) || Math.Abs((long)x) > 100000 || Math.Abs((long)y) > 100000)
        { SettingsStatus.Text = "Informe posições X e Y inteiras entre -100000 e 100000."; return false; }
        selected.X = x; selected.Y = y;
        return true;
    }

    private void MonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (!CommitPosition())
        {
            loading = true; MonitorPicker.SelectedItem = selected; loading = false; return;
        }
        selected = MonitorPicker.SelectedItem as MonitorAdjustment;
        ShowSelected();
    }
    private void ResolutionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || selected is null || ResolutionPicker.SelectedItem is not ResolutionOption resolution) return;
        selected.Mode = selected.Modes.Where(m => m.Width == resolution.Width && m.Height == resolution.Height)
            .OrderBy(m => Math.Abs(m.Hertz - selected.Mode.Hertz)).First();
        loading = true; FillRates(); loading = false;
        DrawMap();
    }
    private void RateChanged(object sender, SelectionChangedEventArgs e)
    { if (!loading && selected is not null && RatePicker.SelectedItem is VideoMode mode) selected.Mode = mode; }
    private void RotationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || selected is null || RotationPicker.SelectedIndex < 0) return;
        selected.Rotation = (uint)RotationPicker.SelectedIndex + 1;
        ShowSelected();
    }
    private void HdrChanged(object sender, RoutedEventArgs e)
    {
        if (!loading && selected is not null)
        { selected.HdrEnabled = HdrToggle.IsChecked == true; UpdateHdrStatus(); }
    }
    private void UpdateHdrStatus()
    {
        if (selected is null) return;
        HdrStatus.Text = (selected.HdrEnabled != selected.Hdr.Enabled ?
            selected.HdrEnabled ? "HDR será ativado ao aplicar." : "HDR será desativado ao aplicar." : selected.Hdr.Status) +
            (selected.Hdr.BitsPerChannel > 0 ? $" · {selected.Hdr.BitsPerChannel} bits/canal" : "");
    }
    private void PositionClick(object sender, RoutedEventArgs e)
    { if (CommitPosition()) { NormalizeOrigin(); ShowSelected(); } }
    private void PrimaryClick(object sender, RoutedEventArgs e)
    {
        if (selected is null || !CommitPosition()) return;
        foreach (var edit in edits) edit.Primary = edit == selected;
        NormalizeOrigin(); ShowSelected();
    }
    private void NormalizeOrigin()
    {
        var primary = edits.Single(e => e.Primary);
        var x = primary.X; var y = primary.Y;
        foreach (var edit in edits) { edit.X -= x; edit.Y -= y; }
    }
    private void DockClick(object sender, RoutedEventArgs e)
    {
        if (selected is null || AnchorPicker.SelectedItem is not MonitorAdjustment anchor || !CommitPosition()) return;
        (selected.X, selected.Y) = DockSide.SelectedIndex switch
        {
            0 => (anchor.X + (int)anchor.DesktopWidth, anchor.Y),
            1 => (anchor.X - (int)selected.DesktopWidth, anchor.Y),
            2 => (anchor.X, anchor.Y - (int)selected.DesktopHeight),
            _ => (anchor.X, anchor.Y + (int)anchor.DesktopHeight)
        };
        NormalizeOrigin(); ShowSelected();
    }
    private void ArrangeClick(object sender, RoutedEventArgs e)
    {
        var x = 0;
        foreach (var edit in edits.OrderByDescending(e => e.Primary))
        { edit.X = x; edit.Y = 0; x += (int)edit.DesktopWidth; }
        ShowSelected();
    }

    private void MapSizeChanged(object sender, SizeChangedEventArgs e) { if (edits is not null) DrawMap(); }
    private void DrawMap()
    {
        if (edits is null || Map.ActualWidth < 10 || Map.ActualHeight < 10) return;
        if (dragging is null)
        {
            var minX = edits.Min(e => e.X); var minY = edits.Min(e => e.Y);
            var width = edits.Max(e => e.X + (double)e.DesktopWidth) - minX;
            var height = edits.Max(e => e.Y + (double)e.DesktopHeight) - minY;
            scale = Math.Min((Map.ActualWidth - 48) / Math.Max(1, width), (Map.ActualHeight - 38) / Math.Max(1, height));
            originX = (Map.ActualWidth - width * scale) / 2 - minX * scale;
            originY = (Map.ActualHeight - height * scale) / 2 - minY * scale;
        }
        mapVisuals.Update(edits, selected, scale, originX, originY);
    }
    private void SelectOnMap(MonitorAdjustment edit, MouseButtonEventArgs e)
    {
        if (busy || !CommitPosition()) return;
        selected = edit;
        loading = true; MonitorPicker.SelectedItem = edit; loading = false;
        ShowSelected();
        if (Map.CaptureMouse())
        {
            dragging = edit; dragStart = e.GetPosition(Map); dragX = edit.X; dragY = edit.Y;
        }
        e.Handled = true;
    }
    private void MapMouseMove(object sender, MouseEventArgs e)
    {
        if (dragging is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Map);
        dragging.X = dragX + (int)Math.Round((point.X - dragStart.X) / scale);
        dragging.Y = dragY + (int)Math.Round((point.Y - dragStart.Y) / scale);
        PositionX.Text = dragging.X.ToString(CultureInfo.InvariantCulture); PositionY.Text = dragging.Y.ToString(CultureInfo.InvariantCulture);
        mapVisuals.Move(dragging, originX + dragging.X * scale, originY + dragging.Y * scale);
    }
    private void MapMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (dragging is null) return;
        var moving = dragging;
        (moving.X, moving.Y) = LayoutGeometry.Snap(Rectangle(moving), edits.Where(other => other != moving).Select(Rectangle).ToArray());
        dragging = null; Map.ReleaseMouseCapture(); NormalizeOrigin(); ShowSelected();
    }
    private static ScreenRectangle Rectangle(MonitorAdjustment edit) => new(edit.Monitor.Key, edit.X, edit.Y, edit.DesktopWidth, edit.DesktopHeight);

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (busy || !CommitPosition()) return;
        DisplayGuard? guard = null;
        SetBusy(true);
        try
        {
            var live = SettingsSession.Read();
            var effective = SettingsSession.Rebase(original, edits, live);
            var before = live.Snapshot;
            var plan = DisplayPreferences.Build(before, effective);
            if (!plan.DisplayChanged && !plan.HdrChanged)
            {
                // A layout left active by an older version may still be only
                // temporary. Applying unchanged settings must save it too.
                DisplayService.Apply(before);
                ReplaceEditor(live, effective);
                SettingsStatus.Text = "Os ajustes já estavam ativos e foram salvos no Windows.";
                return;
            }
            DisplayService.Validate(plan.Snapshot);
            guard = new DisplayGuard(before);
            if (plan.DisplayChanged) DisplayService.Apply(plan.Snapshot);
            else HdrService.Apply(plan.Snapshot);
            await DisplayPreferences.VerifySettledAsync(effective);
            EnsureVisible?.Invoke();
            guard.BeginConfirmation();
            if (await ConfirmAsync() && guard.Confirm())
            {
                SetBusy(false);
                Reload(keepEdits: false);
                SettingsStatus.Text = "Ajustes de resolução, frequência, HDR e posição confirmados e salvos.";
                Applied?.Invoke();
            }
            else
            {
                await guard.RevertAsync();
                var reverted = SettingsSession.Read();
                ReplaceEditor(reverted, reverted.Monitors);
                SettingsStatus.Text = "Alteração revertida. O layout anterior foi restaurado.";
            }
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            if (guard is not null)
            {
                try { await guard.RevertAsync(); }
                catch (Exception rollback) { message += "\n\nRestauração: " + rollback.Message; }
                Log?.Invoke($"ajustes de tela: falha ao aplicar, layout revertido — {message.ReplaceLineEndings(" ")}");
                // The rollback changed the screens: drop the draft so the map shows what is live,
                // instead of the layout that was just undone.
                try { var reverted = SettingsSession.Read(); ReplaceEditor(reverted, reverted.Monitors); }
                catch (Exception reread) { message += "\n\nReleitura: " + reread.Message; }
            }
            SettingsStatus.Text = message;
        }
        finally { guard?.Dispose(); SetBusy(false); }
    }
    private void SetBusy(bool value)
    {
        busy = value; ControlsPanel.IsEnabled = !value; Map.IsEnabled = !value;
        SaveButton.IsEnabled = !value; CancelButton.IsEnabled = !value; ArrangeButton.IsEnabled = !value;
        BusyChanged?.Invoke();
    }

    /// <summary>
    /// Reads the current displays again. With <paramref name="keepEdits"/>, pending adjustments
    /// that still fit the new configuration are preserved; otherwise the editor shows what is live.
    /// </summary>
    internal bool Reload(bool keepEdits)
    {
        if (busy) return false;
        if (keepEdits) CommitPosition();
        try
        {
            var live = SettingsSession.Read();
            if (live.Monitors.Length == 0) throw new InvalidOperationException("Nenhuma tela ativa disponível para configurar.");
            MonitorAdjustment[] effective;
            try { effective = keepEdits ? SettingsSession.Rebase(original, edits, live, refreshing: true) : live.Monitors; }
            catch (Exception)
            {
                effective = live.Monitors;
                SettingsStatus.Text = "As telas mudaram e os ajustes pendentes não cabiam mais. O editor mostra a configuração atual.";
            }
            ReplaceEditor(live, effective);
            return true;
        }
        catch (Exception ex) { SettingsStatus.Text = ex.Message; return false; }
    }

    private void ReplaceEditor(EditorState live, MonitorAdjustment[] effective)
    {
        var key = selected?.Monitor.DevicePath;
        original = live.Snapshot; edits = effective;
        loading = true;
        try
        {
            MonitorPicker.ItemsSource = edits;
            selected = edits.FirstOrDefault(e => string.Equals(e.Monitor.DevicePath, key, StringComparison.OrdinalIgnoreCase)) ?? edits.First(e => e.Primary);
            MonitorPicker.SelectedItem = selected;
        }
        finally { loading = false; }
        ShowSelected();
    }
    internal static bool SameConfiguration(DisplaySnapshot a, DisplaySnapshot b)
    {
        if (!SettingsSession.SameDisplayConfiguration(a, b)) return false;
        return a.HdrStates.Count == b.HdrStates.Count && a.HdrStates.All(p => b.HdrStates.TryGetValue(p.Key, out var enabled) && enabled == p.Value);
    }
}
