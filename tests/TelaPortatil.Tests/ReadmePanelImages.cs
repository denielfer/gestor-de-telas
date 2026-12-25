using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ControleTelas;
using TelaPortatil;

/// <summary>README images of the monitor panel, with made-up monitors. No window is shown and no screen is read or changed.</summary>
internal static class ReadmePanelImages
{
    private const double Scale = 2;
    private const double PageWidth = 1000;

    private static readonly MonitorInfo MonitorA = new("a", "monitor-a", "Monitor A", "DISPLAY1", 2560, 1440, 0, 0, 165, true, "DisplayPort");
    private static readonly MonitorInfo MonitorB = new("b", "monitor-b", "Monitor B", "DISPLAY2", 1920, 1080, 2560, 360, 60, false, "HDMI");
    private static readonly MonitorInfo Portable = new("c", "tela-portatil", "Tela portátil", "DISPLAY3", 1920, 1080, 4480, 360, 60, false, "HDMI");
    private static readonly HdrInfo HdrOn = new(true, true, true, true, true, 10, "HDR ativado");
    private static readonly HdrInfo NoHdr = new(false, false, false, false, true, 8, "HDR não suportado nesta tela.");

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        string data = Path.Combine(AppContext.BaseDirectory, "readme-data-" + Guid.NewGuid());
        try
        {
            // Everything the panel would load from the user's preferences comes from an empty folder instead.
            HotkeyStore.Shared = new HotkeyStore(Path.Combine(data, "atalhos.json"));
            ModeMemory.Shared = new ModeMemory(new ModeMemoryStore(Path.Combine(data, "modos.json")), () => [], (_, _) => { });
            var device = new FakeMonitors();
            var levels = new BrightnessStore(Path.Combine(data, "brilho.json"));
            levels.Set(MonitorA.DevicePath, new(70, 80));
            levels.Set(MonitorB.DevicePath, new(55, 100));
            BrightnessService.Shared = new BrightnessService(device, levels);
            var picture = new PictureService(device, BrightnessService.Shared, new PictureProfileStore(Path.Combine(data, "perfis.json")), _ => null);

            var app = new App { SkipStartup = true }; app.InitializeComponent();
            RenderPanel(app, Path.Combine(folder, "controle-telas.png"));
            RenderMenu(picture, Path.Combine(folder, "menu-monitor.png"));
            return 0;
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, true); }
    }

    private static void RenderPanel(App app, string file)
    {
        var window = new TelaPortatil.MainWindow(app);
        var panel = (DisplayPanel)window.FindName("DisplayControls");
        panel.LoadPreviewForTest([new(MonitorA, true, true), new(MonitorB, true, true), new(Portable, false, true)],
            new EditorState(new DisplaySnapshot(),
            [
                new() { Monitor = MonitorA, Mode = Mode(2560, 1440, 165), Hdr = HdrOn, HdrEnabled = true, Primary = true,
                    Modes = [Mode(2560, 1440, 165), Mode(2560, 1440, 120), Mode(2560, 1440, 60), Mode(1920, 1080, 120), Mode(1920, 1080, 60), Mode(1280, 720, 60)] },
                new() { Monitor = MonitorB, Mode = Mode(1920, 1080, 60), Hdr = NoHdr, X = MonitorB.X, Y = MonitorB.Y,
                    Modes = [Mode(1920, 1080, 60), Mode(1280, 720, 60)] }
            ]));
        window.SelectSection(true);
        var content = (FrameworkElement)window.Content;
        // Tall enough for the whole page, which scrolls in the real window.
        Arrange(content, new Size(PageWidth, 2000));
        var rows = ((Panel)panel.FindName("MonitorList")).Children.OfType<Border>()
            .SelectMany(row => ((Grid)row.Child).Children.OfType<BrightnessControl>()).ToArray();
        Pump(() => rows.All(row => row.Setting is not null));
        Arrange(content, new Size(PageWidth, 2000));
        // Up to the end of the adjustments; the page footer is left out.
        var section = (FrameworkElement)panel.FindName("SettingsSection");
        double height = Math.Ceiling(section.TranslatePoint(new Point(0, section.ActualHeight), content).Y + 22);
        Save(new CroppedBitmap(Render(content, new Size(PageWidth, 2000)), new Int32Rect(0, 0, (int)(PageWidth * Scale), (int)(height * Scale))), file);
        panel.Dispose();
    }

    private static void RenderMenu(PictureService picture, string file)
    {
        picture.SaveProfile(MonitorA, "Jogo", Picture(85, 80));
        picture.SaveProfile(MonitorA, "Leitura", Picture(45, 60));
        picture.SaveProfile(MonitorA, "Noite", Picture(20, 50));
        var menu = new MonitorMenuWindow(MonitorA, picture, new FakeHdr(), new System.Drawing.Rectangle(0, 0, 2560, 1400));
        var loading = menu.LoadAsync();
        Pump(() => loading.IsCompleted);
        loading.GetAwaiter().GetResult();
        var card = (FrameworkElement)menu.Content;
        card.Measure(new Size(menu.Width, double.PositiveInfinity));
        var size = new Size(menu.Width, Math.Ceiling(card.DesiredSize.Height));
        Arrange(card, size);

        // The card is translucent and sits over the screen: a plain backdrop stands for it.
        const double margin = 32;
        var area = new Rect(0, 0, size.Width + margin * 2, size.Height + margin * 2);
        var composed = new DrawingVisual();
        using (var drawing = composed.RenderOpen())
        {
            drawing.DrawRectangle(new LinearGradientBrush(Color.FromRgb(46, 78, 122), Color.FromRgb(64, 48, 104), 45), null, area);
            drawing.DrawImage(Render(card, size), new Rect(new Point(margin, margin), size));
        }
        Save(Render(composed, area.Size), file);
    }

    private static VideoMode Mode(uint width, uint height, uint hertz) => new(width, height, hertz, 1);

    private static Dictionary<PictureControl, int> Picture(int brightness, int contrast) => new()
    {
        [PictureControl.Brightness] = brightness, [PictureControl.Contrast] = contrast,
        [PictureControl.Red] = 100, [PictureControl.Green] = 100, [PictureControl.Blue] = 100
    };

    private static void Arrange(FrameworkElement element, Size size)
    {
        element.Measure(size); element.Arrange(new Rect(size)); element.UpdateLayout();
    }

    private static RenderTargetBitmap Render(Visual visual, Size size)
    {
        var bitmap = new RenderTargetBitmap((int)(size.Width * Scale), (int)(size.Height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string file)
    {
        // Unfiltered rows compress flat interface images to almost half of what PngBitmapEncoder does.
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight, stride = width * 3;
        var pixels = new byte[stride * height];
        new FormatConvertedBitmap(bitmap, PixelFormats.Rgb24, null, 0).CopyPixels(pixels, stride, 0);
        using var data = new MemoryStream();
        using (var compressed = new ZLibStream(data, CompressionLevel.SmallestSize, leaveOpen: true))
            for (int y = 0; y < height; y++) { compressed.WriteByte(0); compressed.Write(pixels, y * stride, stride); }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 2; // 8 bits per channel, RGB
        using var output = File.Create(file);
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "IDAT", data.ToArray());
        WriteChunk(output, "IEND", []);
        Console.WriteLine($"{Path.GetFileName(file)}: {width} x {height}, {output.Length / 1024} KB");
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
        uint crc = uint.MaxValue;
        foreach (byte value in body)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length); output.Write(number);
        output.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); output.Write(number);
    }

    private static void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("A prévia não terminou de carregar.");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
    }

    private sealed class FakeHdr : IHdrDevice
    {
        public HdrInfo? Read(MonitorInfo monitor) => HdrOn;
        public void Write(MonitorInfo monitor, bool enabled) { }
    }

    private sealed class FakeMonitors : IBrightnessDevice, IPictureDevice
    {
        public BrightnessReading? Read(string gdiName) => new(50, 100);
        public bool Write(string gdiName, uint value) => true;
        public BrightnessReading? Read(string gdiName, PictureControl control) => new(control switch
        {
            PictureControl.Contrast => 75, PictureControl.Green => 96, PictureControl.Blue => 90, _ => 100
        }, 100);
        public bool Write(string gdiName, PictureControl control, uint value) => true;
    }
}
