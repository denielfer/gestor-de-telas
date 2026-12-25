using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TelaPortatil;

/// <summary>Records real finger strokes for a fixed word list, on the real keyboard, to tune recognition with.
/// Only the prompted words are saved, and strokes are never typed anywhere.</summary>
internal static class SwipeRecorder
{
    private static readonly string[] Words =
    [
        "casa", "certo", "caro", "carro", "pato", "quero", "você", "não", "tela", "teclado",
        "agora", "muito", "tempo", "para", "mais", "trabalho", "pessoa", "isso", "gente", "porque",
        "depois", "coração", "amigo", "cidade", "obrigado", "hoje", "bom", "dia", "fazer", "ontem"
    ];

    internal static int Run(string path)
    {
        var app = new App { SkipStartup = true, ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.InitializeComponent();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, "");
        var displays = Desktop.Displays();
        var display = displays.FirstOrDefault(d => !d.Primary) ?? displays[0];

        int index = 0, hits = 0;
        var word = new TextBlock { FontSize = 54, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        var result = new TextBlock { FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
        var again = new TouchButton { Content = "↩ Refazer a anterior", Focusable = false, Margin = new Thickness(6), Padding = new Thickness(18, 10, 18, 10), FontSize = 18 };
        var skip = new TouchButton { Content = "Pular", Focusable = false, Margin = new Thickness(6), Padding = new Thickness(18, 10, 18, 10), FontSize = 18 };
        var finish = new TouchButton { Content = "Encerrar", Focusable = false, Margin = new Thickness(6), Padding = new Thickness(18, 10, 18, 10), FontSize = 18 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(again); buttons.Children.Add(skip); buttons.Children.Add(finish);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(word); stack.Children.Add(result); stack.Children.Add(buttons);
        var prompt = new Window { Title = "Gravador de traços", Content = stack, Topmost = true, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        prompt.Style = (Style)prompt.FindResource(typeof(Window));
        word.Foreground = result.Foreground = (Brush)prompt.FindResource("Text");

        void Show()
        {
            word.Text = index < Words.Length ? Words[index] : "Terminou. Obrigado!";
            again.IsEnabled = index > 0; skip.IsEnabled = index < Words.Length;
        }
        var keyboard = new KeyboardWindow(app)
        {
            SwipeObserver = trace =>
            {
                if (index >= Words.Length) return;
                var options = SwipeDictionary.Default.Options(trace);
                string target = Words[index];
                bool hit = options.Count > 0 && options[0] == target;
                if (hit) hits++;
                File.AppendAllText(path, JsonSerializer.Serialize(new
                {
                    word = target,
                    options,
                    samples = trace.Samples.Select(s => new[] { Math.Round(s.X, 1), Math.Round(s.Y, 1), s.Time }),
                    keys = trace.Keys.Select(k => new { letter = k.Letter, x = k.Bounds.X, y = k.Bounds.Y, w = k.Bounds.Width, h = k.Bounds.Height })
                }) + "\n");
                result.Text = $"{target}: {(hit ? "acertei" : "errei")} · entendi: {(options.Count > 0 ? string.Join(", ", options) : "nada")}";
                index++; Show();
            }
        };
        again.Click += (_, _) => { if (index > 0) { index--; result.Text = "Desenhe de novo; vale a última tentativa."; Show(); } };
        skip.Click += (_, _) => { if (index < Words.Length) { index++; Show(); } };
        finish.Click += (_, _) => prompt.Close();
        prompt.Closed += (_, _) => { keyboard.Close(); app.Dispatcher.InvokeShutdown(); };

        Show();
        keyboard.Show(); keyboard.Place(display);
        prompt.Show();
        var home = Placement.Keyboard(display.Work, display.Scale);
        Native.SetWindowPos(new WindowInteropHelper(prompt).Handle, (nint)(-1), home.X, display.Work.Y + 8, home.Width, Math.Max(120, home.Y - display.Work.Y - 16), 0x0010);
        prompt.Activate();
        Dispatcher.Run();
        return 0;
    }
}
