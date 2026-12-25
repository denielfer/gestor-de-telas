using System.IO;
using System.Windows;
using System.Windows.Threading;
using TelaPortatil;

/// <summary>
/// Opens the real switcher on the primary screen for a moment and saves a screenshot of it. The glass blur and the
/// live thumbnails are drawn by DWM, so RenderTargetBitmap previews cannot show them; only a screen capture can.
/// </summary>
internal static class LiveAltTabCapture
{
    internal static int Run(string file, string? kind)
    {
        AltTabWindow.PreferredGlass = kind switch
        {
            "acrylic" => GlassKind.SystemAcrylic,
            "none" => GlassKind.None,
            _ => GlassKind.Blur
        };
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        var switcher = new AltTabWindow(app);
        var display = Desktop.Displays().First(d => d.Primary);
        int exit = 1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!switcher.IsVisible)
            {
                Console.WriteLine("A janela fechou antes da captura (o Windows não deu foco a ela).");
            }
            else
            {
                var b = display.Bounds;
                using var bitmap = new System.Drawing.Bitmap(b.Width, b.Height);
                using (var g = System.Drawing.Graphics.FromImage(bitmap))
                    g.CopyFromScreen(b.X, b.Y, 0, 0, new System.Drawing.Size(b.Width, b.Height));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
                bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"OK: vidro {switcher.Glass}, ativa {switcher.IsActive}, captura em {file}");
                exit = 0;
            }
            switcher.Close();
            app.Shutdown();
        };
        app.Dispatcher.BeginInvoke(() =>
        {
            switcher.Open(display);
            timer.Start();
        });
        app.Run();
        return exit;
    }
}
