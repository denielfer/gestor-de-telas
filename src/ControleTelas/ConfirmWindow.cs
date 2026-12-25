using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ControleTelas;

internal sealed class ConfirmWindow : Window
{
    internal ConfirmWindow()
    {
        Title = "Manter configuração?";
        Width = 460; Height = 230; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(24, 35, 50));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        ShowInTaskbar = false;
        Topmost = true;
        var stack = new StackPanel { Margin = new Thickness(25) };
        stack.Children.Add(new TextBlock { Text = "As telas estão corretas?", FontSize = 22, FontWeight = FontWeights.SemiBold });
        var countdown = new TextBlock { Margin = new Thickness(0, 16, 0, 20), FontSize = 14, TextWrapping = TextWrapping.Wrap };
        stack.Children.Add(countdown);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var keep = new Button { Content = "Manter configuração", Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 10, 0) };
        var cancel = new Button { Content = "Reverter", Padding = new Thickness(14, 10, 14, 10), IsCancel = true };
        keep.Click += (_, _) => DialogResult = true;
        cancel.Click += (_, _) => DialogResult = false;
        actions.Children.Add(keep); actions.Children.Add(cancel); stack.Children.Add(actions); Content = stack;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        void Tick()
        {
            var seconds = Math.Max(0, (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds));
            countdown.Text = $"O layout anterior será restaurado em {seconds} segundos.";
            if (seconds == 0) DialogResult = false;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { Tick(); timer.Start(); cancel.Focus(); };
        Closed += (_, _) => timer.Stop();
    }
}
