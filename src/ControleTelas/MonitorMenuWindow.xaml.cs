using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace ControleTelas;

/// <summary>
/// The monitor's own settings drawn over the screen, in place of its built-in menu:
/// brightness, contrast, colors and saved profiles, sent over DDC/CI as they change, and
/// HDR, which is switched in Windows.
/// </summary>
public partial class MonitorMenuWindow : Window
{
    private const int BottomMargin = 48;
    private static readonly (PictureControl Control, string Label, Color Fill)[] Settings =
    [
        (PictureControl.Brightness, "Brilho", Color.FromRgb(120, 185, 255)),
        (PictureControl.Contrast, "Contraste", Color.FromRgb(120, 185, 255)),
        (PictureControl.Red, "Vermelho", Color.FromRgb(255, 107, 107)),
        (PictureControl.Green, "Verde", Color.FromRgb(94, 210, 130)),
        (PictureControl.Blue, "Azul", Color.FromRgb(92, 140, 255))
    ];

    private readonly PictureSession session;
    private readonly Drawing.Rectangle area;
    private readonly Dictionary<PictureControl, Slider> sliders = new();
    private readonly Dictionary<string, (Button Apply, TextBlock Summary, Button Save)> profiles = new();
    private readonly MonitorInfo monitor;
    private readonly IHdrDevice hdrDevice;
    private readonly string details;
    private CheckBox? hdrSwitch;
    private bool hdrOpened, hdrOn;
    private Task? hdrChange;
    private string? replacing;
    private bool closing;

    /// <param name="workArea">Work area of the monitor, in physical pixels.</param>
    internal MonitorMenuWindow(MonitorInfo monitor, PictureService service, IHdrDevice hdr, Drawing.Rectangle workArea)
    {
        this.monitor = monitor;
        hdrDevice = hdr;
        session = new PictureSession(monitor, service);
        area = workArea;
        details = $"{monitor.Width} × {monitor.Height}  ·  {monitor.Hertz:0.##} Hz";
        InitializeComponent();
        Heading.Text = monitor.Name;
        foreach (var name in PictureProfileStore.Names) AddProfile(name);
        session.Sent += ShowResult;
        // On the target monitor before showing, so WPF measures with that monitor's scale.
        SourceInitialized += (_, _) => Move(area.Left, area.Top);
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        PreviewKeyDown += MenuKeyDown;
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) => { if (!closing) Close(); };
    }

    internal IReadOnlyDictionary<PictureControl, Slider> Sliders => sliders;

    /// <summary>Null when Windows did not say anything about HDR on this monitor.</summary>
    internal CheckBox? HdrSwitch => hdrSwitch;
    /// <summary>How long the monitor may take to answer again after HDR changed its signal.</summary>
    internal TimeSpan HdrSettle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Completes when every choice made here has reached the monitor.</summary>
    internal async Task FlushAsync()
    {
        if (hdrChange is { } change) await change;
        await session.FlushAsync();
    }

    internal async Task LoadAsync()
    {
        try { await session.LoadAsync(); }
        catch (Exception ex) { Status.Text = "Não deu para ler o monitor: " + ex.Message; return; }
        var hdr = await Task.Run(ReadHdr);
        // HDR belongs to Windows, so it is offered even when the monitor does not answer.
        if (session.Levels.Count == 0)
        {
            Status.Text = "Esta tela não respondeu ao controle pelo PC (DDC/CI). Feche e abra o menu para tentar de novo, ou use os botões do monitor.";
            if (hdr is not { Supported: true }) return;
            ProfilesTitle.Visibility = Profiles.Visibility = Visibility.Collapsed;
            AddHdr(hdr);
            Controls.Visibility = Visibility.Visible;
            hdrSwitch!.Focus();
            return;
        }
        foreach (var (control, label, fill) in Settings)
            if (session.Levels.TryGetValue(control, out var level)) AddRow(control, label, fill, level);
        if (hdr is not null) AddHdr(hdr);
        foreach (var name in PictureProfileStore.Names) ShowProfile(name);
        Status.Text = details;
        Controls.Visibility = Visibility.Visible;
        sliders.Values.First().Focus();
    }

    private void AddRow(PictureControl control, string label, Color fill, int level)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var slider = new Slider { Style = (Style)FindResource("LevelSlider"), Foreground = new SolidColorBrush(fill), Value = level };
        AutomationProperties.SetName(slider, label);
        var value = new TextBlock { Text = level.ToString(), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(slider, 1); row.Children.Add(slider);
        Grid.SetColumn(value, 2); row.Children.Add(value);
        slider.ValueChanged += (_, e) =>
        {
            var chosen = (int)Math.Round(e.NewValue);
            value.Text = chosen.ToString();
            session.Set(control, chosen);
            ShowUndo();
        };
        sliders[control] = slider;
        Rows.Children.Add(row);
    }

    private HdrInfo? ReadHdr()
    {
        try { return hdrDevice.Read(monitor); }
        catch (Exception ex) { BrightnessService.Log?.Invoke($"HDR: {monitor.GdiName}: {ex.Message}"); return null; }
    }

    private void AddHdr(HdrInfo hdr)
    {
        hdrOpened = hdrOn = hdr.Enabled;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        hdrSwitch = new CheckBox { Style = (Style)FindResource("MenuSwitch"), IsChecked = hdr.Enabled, IsEnabled = hdr.CanChange,
            Content = new TextBlock { Text = HdrText(hdr), Foreground = new SolidColorBrush(Color.FromRgb(198, 199, 211)), FontSize = 13 } };
        AutomationProperties.SetName(hdrSwitch, "HDR");
        row.Children.Add(new TextBlock { Text = "HDR", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(hdrSwitch, 1); row.Children.Add(hdrSwitch);
        // Changes made while one is running are picked up when it ends.
        hdrSwitch.Checked += (_, _) => hdrChange ??= ChangeHdrAsync();
        hdrSwitch.Unchecked += (_, _) => hdrChange ??= ChangeHdrAsync();
        Rows.Children.Add(row);
    }

    private static string HdrText(HdrInfo hdr) => !hdr.Supported ? "Não suportado nesta tela" : !hdr.CanChange ? "Bloqueado pelo Windows neste modo" :
        !hdr.Enabled ? "Desligado" : hdr.Active ? "Ligado" : "Ligado, mas inativo no modo atual";

    private async Task ChangeHdrAsync()
    {
        var label = (TextBlock)hdrSwitch!.Content;
        await Task.Yield(); // hdrChange is set before the end can clear it
        try
        {
            while (hdrSwitch.IsChecked == true != hdrOn)
            {
                var wanted = !hdrOn;
                label.Text = wanted ? "Ligando…" : "Desligando…";
                string? error = null;
                try { await Task.Run(() => hdrDevice.Write(monitor, wanted)); }
                catch (Exception ex) { error = ex.Message; }
                BrightnessService.Log?.Invoke($"HDR: {monitor.GdiName} → {(wanted ? "ligado" : "desligado")}{(error is null ? "" : " — FALHOU: " + error)}");
                var now = await Task.Run(ReadHdr);
                hdrOn = now?.Enabled ?? (error is null ? wanted : !wanted);
                label.Text = now is null ? hdrOn ? "Ligado" : "Desligado" : HdrText(now);
                if (hdrOn != wanted)
                {
                    Status.Text = "O HDR não mudou: " + (error ?? "o Windows manteve o estado anterior.");
                    hdrSwitch.IsChecked = hdrOn;
                    break;
                }
                if (sliders.Count > 0) Status.Text = details;
                ShowUndo();
                await RefreshLevelsAsync();
            }
        }
        finally { hdrChange = null; ShowUndo(); }
    }

    // Many monitors keep another set of picture values for HDR.
    private async Task RefreshLevelsAsync()
    {
        if (sliders.Count == 0) return;
        await Task.Delay(HdrSettle);
        try { Choose(await session.ReloadAsync()); }
        catch (Exception ex) { BrightnessService.Log?.Invoke($"menu do monitor: {ex.Message}"); }
    }

    private void ShowUndo() => UndoButton.IsEnabled = hdrOn != hdrOpened || session.Levels.Any(p => session.Opened[p.Key] != p.Value);

    /// <summary>After a display change (HDR causes one too): stays while the monitor is still where the menu was opened.</summary>
    internal void CheckDisplay()
    {
        try
        {
            if (DisplayService.Describe(DisplayService.Query()).Any(SamePlace)) { Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place); return; }
        }
        catch (Exception ex) { BrightnessService.Log?.Invoke($"menu do monitor: {ex.Message}"); }
        if (!closing) Close();
    }

    internal bool SamePlace(MonitorInfo now) => now.Key == monitor.Key && now.GdiName == monitor.GdiName &&
        (now.X, now.Y, now.Width, now.Height) == (monitor.X, monitor.Y, monitor.Width, monitor.Height);

    private void AddProfile(string name)
    {
        var summary = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(198, 199, 211)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var apply = new Button { Style = (Style)FindResource("MenuButton"), Padding = new Thickness(8, 9, 8, 9),
            Content = new StackPanel { Children = { new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, summary } } };
        AutomationProperties.SetName(apply, "Usar perfil " + name);
        ToolTipService.SetShowOnDisabled(apply, true);
        var save = new Button { Style = (Style)FindResource("LinkButton"), HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(save, "Salvar ajuste atual no perfil " + name);
        apply.Click += (_, _) => UseProfile(name);
        save.Click += (_, _) => SaveProfile(name);
        profiles[name] = (apply, summary, save);
        Profiles.Children.Add(new StackPanel { Margin = new Thickness(4, 0, 4, 0), Children = { apply, save } });
    }

    private void ShowProfile(string name)
    {
        var (apply, summary, save) = profiles[name];
        var saved = session.Profile(name);
        apply.IsEnabled = saved is not null;
        apply.ToolTip = saved is null ? "Ajuste a imagem e clique em Salvar aqui." : null;
        summary.Text = saved is null ? "vazio" : string.Join("  ·  ", new[] { ("brilho", PictureControl.Brightness), ("contr.", PictureControl.Contrast) }
            .Where(p => saved.ContainsKey(p.Item2)).Select(p => $"{p.Item1} {saved[p.Item2]}"));
        save.Content = replacing == name ? "Substituir?" : "Salvar aqui";
    }

    internal void UseProfile(string name)
    {
        if (session.Profile(name) is { } levels) Choose(levels);
    }

    /// <summary>An empty profile is saved at once; replacing a saved one takes a second click.</summary>
    internal void SaveProfile(string name)
    {
        var confirmed = session.Profile(name) is null || replacing == name;
        replacing = confirmed ? null : name;
        if (confirmed)
        {
            try { session.SaveProfile(name); Status.Text = $"Ajuste atual salvo em {name}."; }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Status.Text = "O perfil não foi salvo: " + ex.Message; }
        }
        foreach (var other in PictureProfileStore.Names) ShowProfile(other);
    }

    private void Choose(IReadOnlyDictionary<PictureControl, int> levels)
    {
        foreach (var (control, level) in levels)
            if (sliders.TryGetValue(control, out var slider)) slider.Value = level;
    }

    private void ShowResult(bool ok) => Status.Text = ok ? details : "O monitor não respondeu. Mexa no controle para tentar de novo.";

    private async void UndoClick(object sender, RoutedEventArgs e)
    {
        // HDR first: the picture values that follow belong to the mode it goes back to.
        if (hdrSwitch is not null)
        {
            hdrSwitch.IsChecked = hdrOpened;
            if (hdrChange is { } change) await change;
        }
        Choose(session.Opened);
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    // Like a monitor's menu: up and down pick a setting, left and right change it.
    private void MenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        if (e.Key is Key.Left or Key.Right && hdrSwitch is { IsKeyboardFocused: true }) { e.Handled = true; hdrSwitch.IsChecked = e.Key == Key.Right; return; }
        if (e.Key is not (Key.Up or Key.Down) || Keyboard.FocusedElement is not UIElement focused) return;
        e.Handled = true;
        focused.MoveFocus(new TraversalRequest(e.Key == Key.Up ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
    }

    private void Place()
    {
        if (closing || ActualHeight == 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        Move(area.Left + (area.Width - width) / 2, Math.Max(area.Top, area.Bottom - height - (int)(BottomMargin * dpi.DpiScaleY)));
    }

    private void Move(int x, int y) => SetWindowPos(new WindowInteropHelper(this).Handle, -1, x, y, 0, 0, 0x0011); // no size, no activation

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
