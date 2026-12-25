using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TelaPortatil;

/// <summary>
/// Draws the README images off screen with the app's own controls. Screens, windows, icons and thumbnails are all
/// made up here, so nothing from the machine that runs it shows up in them.
/// </summary>
internal static class ReadmeImages
{
    private const double Scale = 1.5;

    private enum Scene { Browser, Sheet, Notes, Photos, Music, Mail }

    // Invented handles: no process owns them, so the app finds no real icon or thumbnail for these windows.
    private static readonly (string Title, string App, Scene Scene, string Screen)[] Samples =
    [
        ("Receita de bolo de cenoura", "Navegador", Scene.Browser, "a"),
        ("Orçamento da casa", "Planilha", Scene.Sheet, "a"),
        ("Lista de compras", "Notas", Scene.Notes, "c"),
        ("Fotos da viagem", "Fotos", Scene.Photos, "b"),
        ("Caixa de entrada", "E-mail", Scene.Mail, "b"),
        ("Músicas para estudar", "Música", Scene.Music, "c"),
    ];

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        DisplayInfo[] displays =
        [
            new(1, "a", @"\\.\DISPLAY1", "Monitor A", new(0, 0, 2560, 1440), new(0, 0, 2560, 1400), true, 1),
            new(2, "c", @"\\.\DISPLAY2", "Tela de toque", new(-1920, 360, 1920, 1080), new(-1920, 360, 1920, 1040), false, 1),
            new(3, "b", @"\\.\DISPLAY3", "Monitor B", new(2560, 180, 1920, 1080), new(2560, 180, 1920, 1040), false, 1),
        ];
        var windows = Samples.Select((sample, i) =>
            new DesktopWindow(unchecked((nint)0x7FFF0000) + i, 0, sample.Title, sample.App, false, sample.Screen)).ToList();
        SaveSwitcher(app, displays, windows, folder);
        // The tab has a narrower map: the touch screen goes below the main one there.
        displays[1] = displays[1] with { Bounds = new(320, 1440, 1920, 1080), Work = new(320, 1440, 1920, 1040) };
        SavePortableTab(app, displays, windows, folder);
        SaveKeyboard(app, folder);
        app.Shutdown();
        Console.WriteLine("Imagens do README geradas.");
        return 0;
    }

    private static void SaveSwitcher(App app, DisplayInfo[] displays, List<DesktopWindow> windows, string folder)
    {
        const int width = 1360, height = 780, recentHeight = 900;
        var switcher = new AltTabWindow(app);
        var desktops = new[]
        {
            new VirtualDesktopInfo(Guid.NewGuid(), 1, "Casa", true),
            new VirtualDesktopInfo(Guid.NewGuid(), 2, "Estudos", false),
        };
        var elsewhere = new[]
        {
            new DesktopWindow(unchecked((nint)0x7FFF0100), 0, "Capítulo 3", "Leitor", false, "a", DesktopId: desktops[1].Id),
            new DesktopWindow(unchecked((nint)0x7FFF0101), 0, "Resumo", "Notas", false, "b", DesktopId: desktops[1].Id),
        };
        switcher.LoadPreviewForTest(displays, windows, SwitcherMode.Screens, desktops, elsewhere);
        var content = (FrameworkElement)switcher.Content; switcher.Content = null;
        var root = new Border { Background = new LinearGradientBrush(Color.FromRgb(28, 30, 36), Color.FromRgb(18, 19, 24), 90), Child = content };
        using var source = Host(app, root, width, recentHeight);

        Layout(root, width, height);
        FillCards((Canvas)switcher.FindName("ScreensCanvas"));
        FillDesktops((StackPanel)switcher.FindName("DesktopsHost"));
        Layout(root, width, height);
        Save(root, new Rect(0, 0, width, height), Path.Combine(folder, "win-tab.png"));

        switcher.LoadPreviewForTest(displays, windows, SwitcherMode.Recent);
        Layout(root, width, recentHeight);
        FillCards((Panel)switcher.FindName("TopRowHost"));
        Layout(root, width, recentHeight);
        var recent = (Border)switcher.FindName("RecentSection");
        var area = new Rect(recent.TranslatePoint(default, root), recent.RenderSize);
        area.Inflate(16, 16);
        area.Intersect(new Rect(0, 0, width, recentHeight));
        Save(root, area, Path.Combine(folder, "alt-tab.png"));
        switcher.Close();
    }

    private static void SavePortableTab(App app, DisplayInfo[] displays, List<DesktopWindow> windows, string folder)
    {
        const int width = 1000, height = 660;
        // No window handle is created: the monitor panel only starts reading screens and hotkeys once there is one.
        var window = new MainWindow(app);
        window.LoadPreviewForTest(displays, displays[1], windows, showDock: true);
        ((CheckBox)window.FindName("WinTabToggle")).IsChecked = true;
        ((System.Windows.Shapes.Ellipse)window.FindName("StatusDot")).Fill = new SolidColorBrush(Color.FromRgb(0x6E, 0xD6, 0x9A));
        ((TextBlock)window.FindName("DisplayStatus")).Text = "Entrada por toque detectada.";
        var list = (ItemsControl)window.FindName("WindowList");
        foreach (WindowListItem item in list.ItemsSource) item.Icon = Icon(SceneOf(item.Window));
        var content = (FrameworkElement)window.Content; window.Content = null;
        var root = new Border { Background = (Brush)app.FindResource("Page"), Child = content };
        using var source = Host(app, root, width, height);
        Layout(root, width, height);
        foreach (var box in Descendants<Border>(list).Where(border => border.Name == "Thumbnail"))
            box.Child = Thumbnail(SceneOf(((WindowListItem)box.DataContext).Window), 4);
        Layout(root, width, height);
        Save(root, new Rect(0, 0, width, height), Path.Combine(folder, "tela-portatil.png"));
    }

    /// <summary>The keyboard halfway through a swiped word, with the finger still down so nothing is typed anywhere.</summary>
    private static void SaveKeyboard(App app, string folder)
    {
        const int width = 1100, height = 430;
        const string word = "pronto";
        var keyboard = new KeyboardWindow(app) { SwipeObserver = _ => { } };
        keyboard.ApplyPreview(new(PreviewState.Text, "Chego às oito. O jantar já está"));
        var content = (FrameworkElement)keyboard.Content; keyboard.Content = null;
        var root = new Border { Background = (Brush)app.FindResource("Page"), Child = content };
        using var source = Host(app, root, width, height);
        Layout(root, width, height);
        keyboard.SetTypedWordForPreview(word[..^1]);
        root.UpdateLayout();
        var keys = Descendants<Button>(root).ToArray();
        var stops = word.Select(letter => keys.First(key => Equals(key.Content, letter.ToString())))
            .Select(key => key.TranslatePoint(new Point(key.ActualWidth / 2, key.ActualHeight / 2), root)).ToArray();
        var first = keys.First(key => Equals(key.Content, word[..1]));
        using (var finger = new TouchInputChecks.Finger(601, source, root))
        {
            finger.Send(first, UIElement.PreviewTouchDownEvent, root.TranslatePoint(stops[0], first));
            for (int i = 1; i < stops.Length; i++)
                for (int step = 1; step <= 10; step++)
                {
                    var target = finger.Captured as UIElement ?? first;
                    var point = stops[i - 1] + (stops[i] - stops[i - 1]) * (step / 10.0);
                    finger.Send(target, UIElement.PreviewTouchMoveEvent, root.TranslatePoint(point, target));
                    System.Threading.Thread.Sleep(2);
                }
            root.UpdateLayout();
            Save(root, new Rect(0, 0, width, height), Path.Combine(folder, "teclado.png"));
        }
        keyboard.Close();
    }

    private static HwndSource Host(App app, Border root, int width, int height)
    {
        // Never shown: WS_POPUP without WS_VISIBLE.
        var source = new HwndSource(new HwndSourceParameters("README image") { Width = width, Height = height, WindowStyle = unchecked((int)0x80000000) }) { RootVisual = root };
        TextElement.SetForeground(root, (Brush)app.FindResource("Text"));
        TextElement.SetFontFamily(root, new FontFamily("Segoe UI"));
        return source;
    }

    private static void Layout(FrameworkElement root, int width, int height)
    {
        root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout(); root.UpdateLayout(); // centering settles in a second pass
    }

    private static void Save(Visual root, Rect area, string path)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area, Stretch = Stretch.Fill }, null, new Rect(area.Size));
        var bitmap = new RenderTargetBitmap((int)Math.Round(area.Width * Scale), (int)Math.Round(area.Height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }

    private static Scene SceneOf(DesktopWindow window) => Samples.First(sample => sample.Title == window.Title).Scene;

    /// <summary>Puts a drawn icon and thumbnail in each window card, where the app would show the live ones.</summary>
    private static void FillCards(DependencyObject host)
    {
        foreach (var card in Descendants<Border>(host).Where(border => border.ReadLocalValue(FrameworkElement.DataContextProperty) is DesktopWindow && border.Child is StackPanel).ToArray())
        {
            var stack = (StackPanel)card.Child;
            if (stack.Children.Count < 2 || stack.Children[0] is not Grid header || stack.Children[1] is not Border box) continue;
            var scene = SceneOf((DesktopWindow)card.DataContext);
            var icon = header.Children.OfType<Image>().First();
            icon.Source = Icon(scene); icon.Visibility = Visibility.Visible;
            box.Child = Thumbnail(scene, box.CornerRadius.TopLeft);
        }
    }

    private static void FillDesktops(StackPanel host)
    {
        var scenes = new[] { (Color.FromRgb(0x24, 0x4B, 0x7A), Color.FromRgb(0x7A, 0xB8, 0xD8)), (Color.FromRgb(0x4A, 0x2F, 0x6B), Color.FromRgb(0xD9, 0x8C, 0x7A)) };
        var images = Descendants<Image>(host).Where(image => image.Stretch == Stretch.UniformToFill).ToArray();
        for (int i = 0; i < images.Length && i < scenes.Length; i++)
        {
            var (top, bottom) = scenes[i];
            images[i].Source = Draw(dc =>
            {
                dc.DrawRectangle(new LinearGradientBrush(top, bottom, 90), null, new Rect(0, 0, 320, 180));
                dc.DrawEllipse(Fill(0xFF, 0xE9, 0xC4), null, new Point(232, 70), 18, 18);
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(130, 14, 22, 40)), null, Geometry.Parse("M0,140 L70,84 130,132 190,96 260,146 320,112 320,180 0,180Z"));
            });
        }
    }

    private static UIElement Thumbnail(Scene scene, double radius) => new Border
    {
        CornerRadius = new CornerRadius(radius),
        Background = new ImageBrush(Picture(scene)) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top, AlignmentX = AlignmentX.Left }
    };

    private static ImageSource Draw(Action<DrawingContext> paint)
    {
        var group = new DrawingGroup();
        using (var context = group.Open()) paint(context);
        var image = new DrawingImage(group); image.Freeze();
        return image;
    }

    private static SolidColorBrush Fill(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private static Color Accent(Scene scene) => scene switch
    {
        Scene.Browser => Color.FromRgb(0x4C, 0x8D, 0xF6),
        Scene.Sheet => Color.FromRgb(0x2F, 0xA3, 0x6B),
        Scene.Notes => Color.FromRgb(0xF2, 0xB8, 0x3B),
        Scene.Photos => Color.FromRgb(0xB1, 0x6C, 0xE8),
        Scene.Music => Color.FromRgb(0xE8, 0x5D, 0x75),
        Scene.Mail => Color.FromRgb(0x2C, 0xA5, 0xC4),
        _ => Color.FromRgb(0x8A, 0x94, 0xA6)
    };

    private static ImageSource Icon(Scene scene) => Draw(dc =>
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Accent(scene)), null, new Rect(0, 0, 32, 32), 8, 8);
        var pen = new Pen(Brushes.White, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        string shape = scene switch
        {
            Scene.Browser => "M16,7 A9,9 0 1 1 15.9,7Z M7,16 H25 M16,7 C10,12 10,20 16,25 M16,7 C22,12 22,20 16,25",
            Scene.Sheet => "M8,9 H24 V23 H8Z M8,14 H24 M14,9 V23",
            Scene.Notes => "M9,10 H23 M9,16 H23 M9,22 H17",
            Scene.Photos => "M7,23 L13,14 17,19 20,16 25,23Z M21,10 L21.1,10",
            Scene.Music => "M12,22 V10 L22,8 V20 M12,22 A2,2 0 1 1 11.9,20 M22,20 A2,2 0 1 1 21.9,18",
            Scene.Mail => "M7,10 H25 V22 H7Z M7,11 L16,18 25,11",
            _ => "M9,9 H23 V23 H9Z"
        };
        dc.DrawGeometry(null, pen, Geometry.Parse(shape));
    });

    /// <summary>A simple 16:10 drawing of each invented program.</summary>
    private static ImageSource Picture(Scene scene) => Draw(dc =>
    {
        bool dark = scene is Scene.Music or Scene.Photos;
        var page = dark ? Fill(0x1B, 0x1D, 0x26) : Fill(0xF7, 0xF8, 0xFA);
        var bar = dark ? Fill(0x26, 0x29, 0x35) : Fill(0xE6, 0xE9, 0xEF);
        var line = dark ? Fill(0x4A, 0x4F, 0x60) : Fill(0xC9, 0xCF, 0xDA);
        var ink = dark ? Fill(0xEC, 0xEE, 0xF4) : Fill(0x2A, 0x30, 0x3C);
        var accent = new SolidColorBrush(Accent(scene));
        dc.DrawRectangle(page, null, new Rect(0, 0, 432, 270));
        dc.DrawRectangle(bar, null, new Rect(0, 0, 432, 24));
        void Bar(double x, double y, double w, double h, Brush brush) => dc.DrawRoundedRectangle(brush, null, new Rect(x, y, w, h), 3, 3);
        void Words(string text, double x, double y, double size, Brush brush) => dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), size, brush, 1.5), new Point(x, y));
        switch (scene)
        {
            case Scene.Browser:
                Bar(70, 6, 270, 12, Brushes.White); Bar(10, 7, 10, 10, line); Bar(26, 7, 10, 10, line);
                Words("Bolo de cenoura", 28, 38, 22, ink);
                for (int i = 0; i < 7; i++) Bar(28, 78 + i * 20, i % 3 == 2 ? 130 : 190, 8, line);
                dc.DrawRoundedRectangle(Fill(0xFB, 0xDF, 0xB8), null, new Rect(238, 44, 174, 190), 8, 8);
                dc.PushTransform(new TranslateTransform(-37, 0));
                dc.DrawGeometry(Fill(0xE0, 0x8A, 0x2E), null, Geometry.Parse("M300,170 L300,136 Q362,104 424,136 L424,170Z"));
                dc.DrawGeometry(Fill(0x5A, 0x34, 0x22), null, Geometry.Parse("M296,140 Q362,98 428,140 Q414,152 402,142 Q388,158 372,142 Q356,156 342,142 Q326,156 314,142 Q304,150 296,140Z"));
                Bar(290, 172, 144, 8, Brushes.White);
                dc.Pop();
                break;
            case Scene.Sheet:
                Words("Orçamento", 16, 32, 17, ink);
                dc.DrawRectangle(accent, null, new Rect(16, 62, 400, 20));
                for (int row = 0; row < 9; row++)
                {
                    if (row % 2 == 1) dc.DrawRectangle(Fill(0xEC, 0xF6, 0xF0), null, new Rect(16, 82 + row * 20, 400, 20));
                    Bar(24, 88 + row * 20, 70 + row * 13 % 50, 7, line);
                    for (int column = 0; column < 3; column++) Bar(180 + column * 80, 88 + row * 20, 34 + (row + column) * 11 % 26, 7, line);
                }
                break;
            case Scene.Notes:
                Words("Lista de compras", 28, 38, 22, ink);
                string[] items = ["Cenoura", "Farinha de trigo", "Ovos", "Chocolate em pó", "Leite"];
                for (int i = 0; i < items.Length; i++)
                {
                    dc.DrawRoundedRectangle(i < 2 ? accent : null, new Pen(accent, 2), new Rect(30, 80 + i * 34, 17, 17), 4, 4);
                    Words(items[i], 60, 77 + i * 34, 16, i < 2 ? line : ink);
                }
                break;
            case Scene.Photos:
                (byte, byte, byte)[] tones = [(0x3C, 0x7D, 0xA8), (0xD9, 0x8B, 0x5F), (0x5C, 0x8F, 0x62), (0x8C, 0x6B, 0xB1), (0xC9, 0x5D, 0x63), (0x4E, 0x9A, 0x9B)];
                for (int i = 0; i < 6; i++)
                {
                    double x = 13 + i % 3 * 138, y = 36 + i / 3 * 114;
                    var (r, g, b) = tones[i];
                    dc.PushClip(new RectangleGeometry(new Rect(x, y, 130, 106), 5, 5));
                    dc.DrawRectangle(Fill(r, g, b), null, new Rect(x, y, 130, 106));
                    dc.DrawEllipse(Fill(0xFF, 0xF0, 0xCF), null, new Point(x + 100 - i * 9, y + 28), 11, 11);
                    dc.PushTransform(new TranslateTransform(x, y));
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(110, 10, 16, 30)), null, Geometry.Parse("M0,88 L38,52 70,80 104,46 146,86 146,106 0,106Z"));
                    dc.Pop(); dc.Pop();
                }
                break;
            case Scene.Music:
                dc.DrawRoundedRectangle(new LinearGradientBrush(Accent(scene), Color.FromRgb(0x5B, 0x3A, 0x8E), 45), null, new Rect(28, 48, 150, 150), 8, 8);
                dc.DrawEllipse(null, new Pen(Brushes.White, 5), new Point(103, 123), 34, 34);
                Words("Foco total", 204, 56, 24, ink);
                for (int i = 0; i < 5; i++) { Bar(204, 104 + i * 22, 150 - i * 14, 7, line); Bar(380, 104 + i * 22, 28, 7, line); }
                Bar(28, 232, 380, 5, line); Bar(28, 232, 190, 5, accent);
                break;
            default:
                dc.DrawRectangle(bar, null, new Rect(0, 24, 110, 246));
                for (int i = 0; i < 5; i++) Bar(14, 44 + i * 24, 72 - i * 6, 8, i == 0 ? accent : line);
                for (int i = 0; i < 6; i++)
                {
                    dc.DrawEllipse(i % 2 == 0 ? accent : line, null, new Point(136, 52 + i * 38), 11, 11);
                    Bar(158, 42 + i * 38, 120 + i * 17 % 60, 8, i < 2 ? ink : line); Bar(158, 56 + i * 38, 240 - i * 13 % 70, 6, line);
                }
                break;
        }
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
