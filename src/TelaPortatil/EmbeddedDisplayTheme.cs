using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ControleTelas;

namespace TelaPortatil;

/// <summary>Applies the host's theme to the monitor panel supplied by ControleTelas.</summary>
internal static class EmbeddedDisplayTheme
{
    internal static void Apply(DisplayPanel panel, FrameworkElement host)
    {
        var button = (Style)host.FindResource("EmbeddedGlassButton");
        var check = (Style)host.FindResource("GlassCheck");
        var surface = (Brush)host.FindResource("GlassSurface");
        var edge = (Brush)host.FindResource("GlassEdge");
        var text = (Brush)host.FindResource("GlassText");
        var muted = (Brush)host.FindResource("GlassMuted");
        var blue = (Brush)host.FindResource("GlassBlue");
        var picker = new Style(typeof(ComboBox), (Style)host.FindResource(typeof(ComboBox)));
        picker.Setters.Add(new Setter(ItemsControl.ItemContainerStyleProperty, host.FindResource("GlassPickerItem")));

        panel.Background = Brushes.Transparent;
        panel.Foreground = text;
        panel.Resources[typeof(Button)] = button;
        panel.Resources[typeof(CheckBox)] = check;
        // The brightness ceiling picker in each monitor row.
        panel.Resources[typeof(ComboBox)] = picker;
        if (panel.FindName("ApplyButton") is Button apply) apply.Background = blue;
        foreach (var name in new[] { "StartupCheck", "ModeMemoryCheck" })
            if (panel.FindName(name) is CheckBox toggle) toggle.Style = (Style)host.FindResource("GlassSwitch");

        if (panel.FindName("Overview") is FrameworkElement overview) overview.Margin = new Thickness(22, 18, 22, 14);
        if (panel.FindName("PageEyebrow") is TextBlock eyebrow) eyebrow.Visibility = Visibility.Collapsed;
        if (panel.FindName("PageTitle") is TextBlock title)
        {
            title.Text = "Controle de telas";
            title.FontSize = 27;
            title.Margin = new Thickness(0, 0, 0, 4);
        }
        if (panel.FindName("PageSubtitle") is TextBlock subtitle)
        {
            subtitle.Text = "Ative, desative e ajuste os monitores nesta página.";
            subtitle.Foreground = muted;
        }
        if (panel.FindName("Instructions") is Border instruction && instruction.Child is TextBlock hint)
        {
            ApplySurface(instruction);
            hint.Text = "Marque as telas que deseja usar. Após aplicar, confirme em até 20 segundos para manter a alteração.";
            hint.Foreground = muted;
            hint.FontSize = 12;
            hint.LineHeight = 18;
            instruction.Margin = new Thickness(0, 15, 0, 12);
            instruction.Padding = new Thickness(13, 9, 13, 9);
        }
        foreach (var divider in new[] { "SettingsSection", "PageFooter" })
            if (panel.FindName(divider) is Border section) section.BorderBrush = edge;

        var monitors = panel.FindName("MonitorList") as Panel;
        var settings = panel.FindName("SettingsHost") as ContentControl;
        DisplaySettingsView? themedEditor = null;
        void ApplyDynamicTheme()
        {
            if (monitors != null)
            {
                foreach (var child in monitors.Children)
                {
                    if (child is not Border row || ReferenceEquals(row.Background, surface)) continue;
                    ApplySurface(row);
                    row.Padding = new Thickness(12, 8, 12, 8);
                    row.Margin = new Thickness(0, 0, 0, 6);
                    // Under the monitor's name, past the check box of this theme.
                    if (row.Child is Panel content)
                        foreach (var brightness in content.Children.OfType<BrightnessControl>()) brightness.Margin = new Thickness(23, 8, 0, 0);
                }
            }

            if (ReferenceEquals(settings?.Content, themedEditor)) return;
            themedEditor = settings?.Content as DisplaySettingsView;
            if (themedEditor == null) return;
            themedEditor.Background = Brushes.Transparent;
            themedEditor.Foreground = text;
            themedEditor.Resources[typeof(Button)] = button;
            themedEditor.Resources[typeof(ComboBox)] = picker;
            // The position fields look like the pickers next to them.
            if (themedEditor.Resources[typeof(TextBox)] is Style plain)
            {
                var field = new Style(typeof(TextBox), plain);
                foreach (var setter in ((Style)host.FindResource(typeof(ComboBox))).Setters.OfType<Setter>()
                    .Where(s => s.Property == Control.BackgroundProperty || s.Property == Control.BorderBrushProperty || s.Property == Control.ForegroundProperty))
                    field.Setters.Add(new Setter(setter.Property, setter.Value));
                themedEditor.Resources[typeof(TextBox)] = field;
            }
            if (themedEditor.FindName("Map") is Canvas { Parent: Grid { Parent: Border mapSurface } }) ApplySurface(mapSurface);
            if (themedEditor.FindName("SaveButton") is Button save) save.Background = blue;
            if (themedEditor.FindName("KeepButton") is Button keep) keep.Background = blue;
        }
        // The display control repopulates its monitor rows and creates its editor after reading the displays.
        panel.ContentRefreshed += ApplyDynamicTheme;
        ApplyDynamicTheme();

        void ApplySurface(Border border)
        {
            border.Background = surface;
            border.BorderBrush = edge;
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(14);
        }
    }
}
