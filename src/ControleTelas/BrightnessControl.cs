using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ControleTelas;

/// <summary>
/// Brightness line of one monitor row: a 0–100 slider whose 100 is the chosen ceiling
/// (Teto) of the monitor's own range. Changes go to the monitor at once, over DDC/CI.
/// </summary>
internal sealed class BrightnessControl : StackPanel
{
    private static readonly Brush Muted = Frozen(Color.FromRgb(145, 162, 186));
    private readonly MonitorInfo monitor;
    private readonly BrightnessService service;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Grid controls = new() { Visibility = Visibility.Collapsed };
    private BrightnessSetting? setting, written;
    private uint max;
    private bool loading;
    private Task? flushing;

    internal Slider Level { get; } = new() { Style = (Style)((ResourceDictionary)Application.LoadComponent(
        new Uri("/ControleTelas;component/LevelSlider.xaml", UriKind.Relative)))["LevelSlider"] };
    internal ComboBox Cap { get; } = new() { MinWidth = 84, ItemStringFormat = "{0}%", VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Value { get; } = new() { Width = 120, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 18, 0) };
    internal TextBlock Status { get; } = new() { FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Text = "Brilho: lendo o monitor…", Margin = new Thickness(0, 4, 0, 0) };
    internal BrightnessSetting? Setting => setting;

    internal BrightnessControl(MonitorInfo monitor, BrightnessService service)
    {
        this.monitor = monitor;
        this.service = service;
        Margin = new Thickness(30, 12, 0, 0);
        Cap.ItemsSource = BrightnessScale.Caps;
        Cap.ToolTip = "Quanto do brilho do monitor o 100% do controle representa. Com 50%, o controle vai de 0 a 100 e o monitor de 0 a 50.";
        Level.ToolTip = "Brilho desta tela, enviado na hora ao monitor pelo cabo (DDC/CI).";
        // The slider gives way first when the window is narrow.
        foreach (var part in new FrameworkElement[] { Label("BRILHO"), Level, Value, Label("TETO"), Cap })
        {
            Grid.SetColumn(part, controls.ColumnDefinitions.Count);
            controls.ColumnDefinitions.Add(part == Level ? new ColumnDefinition { MinWidth = 100, MaxWidth = 230 } : new ColumnDefinition { Width = GridLength.Auto });
            controls.Children.Add(part);
        }
        Children.Add(controls);
        Children.Add(Status);
        Level.ValueChanged += (_, _) => Changed();
        Cap.SelectionChanged += (_, _) => Changed();
        debounce.Tick += (_, _) => { debounce.Stop(); _ = FlushAsync(); };
        Unloaded += (_, _) => { if (debounce.IsEnabled) { debounce.Stop(); _ = FlushAsync(); } };
    }

    internal async Task LoadAsync()
    {
        BrightnessState? state;
        try { state = await Task.Run(() => service.Load(monitor.GdiName, monitor.DevicePath)); }
        catch (Exception ex) { Status.Text = "Brilho: não deu para ler o monitor (" + ex.Message + ")."; return; }
        if (state is null)
        {
            Status.Text = "Brilho: esta tela não respondeu ao controle pelo PC (DDC/CI). Use o menu do próprio monitor ou clique em Atualizar para tentar de novo.";
            return;
        }
        max = state.Max; setting = written = state.Setting;
        loading = true;
        try { Level.Value = setting.Level; Cap.SelectedItem = Nearest(setting.Cap); }
        finally { loading = false; }
        Status.Visibility = Visibility.Collapsed;
        controls.Visibility = Visibility.Visible;
        ShowValue();
    }

    private void Changed()
    {
        if (loading || setting is null || Cap.SelectedItem is not int cap) return;
        setting = new BrightnessSetting((int)Math.Round(Level.Value), cap);
        ShowValue();
        debounce.Stop(); debounce.Start();
    }

    /// <summary>Sends the latest choice; a drag in progress coalesces into one write after the current one.</summary>
    internal Task FlushAsync()
    {
        debounce.Stop();
        if (flushing is not null) return flushing;
        if (setting is null || setting == written) return Task.CompletedTask;
        return flushing = WriteLatestAsync();
    }

    private async Task WriteLatestAsync()
    {
        try
        {
            while (setting is not null && setting != written)
            {
                var next = setting;
                bool ok;
                try { ok = await Task.Run(() => service.Apply(monitor.GdiName, monitor.DevicePath, next, max)); }
                catch (Exception) { ok = false; }
                if (!ok)
                {
                    Status.Text = "Brilho: o monitor não respondeu. Mexa no controle para tentar de novo.";
                    Status.Visibility = Visibility.Visible;
                    return;
                }
                written = next;
                Status.Visibility = Visibility.Collapsed;
            }
        }
        finally { flushing = null; }
    }

    private void ShowValue()
    {
        if (setting is null) return;
        Value.Text = $"{setting.Level}%  ·  monitor {BrightnessScale.ToMonitor(setting, max)}";
    }

    private static int Nearest(int cap)
    {
        var best = BrightnessScale.Caps[0];
        foreach (var option in BrightnessScale.Caps) if (Math.Abs(option - cap) < Math.Abs(best - cap)) best = option;
        return best;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
    };

    private static Brush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
}
