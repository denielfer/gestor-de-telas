using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using TelaPortatil;

internal static class KeyboardSnapshot
{
    internal static int Render(string path, string? sample = null, bool showAlternatives = false, string? suggestionsFor = null)
    {
        var app = new App(); app.InitializeComponent();
        var keyboard = new KeyboardWindow(app);
        keyboard.RefreshTarget();
        keyboard.ApplyPreview(new(PreviewState.Text, sample ?? "Olá! Agora posso mover o teclado e acompanhar o que estou digitando no campo, mesmo quando ele fica atrás do teclado."));
        var view = (FrameworkElement)keyboard.Content;
        keyboard.Content = null;
        var root = new Border { Background = (Brush)app.FindResource("Page"), Child = view };
        using var source = new HwndSource(new HwndSourceParameters("Keyboard visual check")
        { Width = 1100, Height = 450, WindowStyle = unchecked((int)0x80000000) });
        source.RootVisual = root;
        TextElement.SetForeground(root, (Brush)app.FindResource("Text"));
        TextElement.SetFontFamily(root, new FontFamily("Segoe UI"));
        root.Measure(new Size(1100, 450)); root.Arrange(new Rect(0, 0, 1100, 450)); root.UpdateLayout();
        TouchInputChecks.Finger? heldFinger = null;
        if (showAlternatives)
        {
            var key = FindKey(root)!;
            heldFinger = new TouchInputChecks.Finger(501, source, root);
            heldFinger.Send(key, UIElement.PreviewTouchDownEvent, new Point(key.ActualWidth / 2, key.ActualHeight / 2));
            System.Threading.Thread.Sleep(MobileKeyButton.HoldDelay + 20);
            key.Tick(); root.UpdateLayout();
            // Keep the held state through rendering; don't release into the target application.
        }
        TouchInputChecks.Finger? drawing = null;
        if (suggestionsFor != null)
        {
            keyboard.SwipeObserver = _ => { }; // Never let this preview type into another application.
            keyboard.SetTypedWordForPreview(suggestionsFor);
            root.UpdateLayout();
            var key = FindKey(root)!;
            drawing = new TouchInputChecks.Finger(502, source, root);
            Point Target(UIElement element, double x, double y) => root.TranslatePoint(new Point(x, y), element);
            UIElement Current() => drawing.Captured as UIElement ?? key;
            var start = key.TranslatePoint(new Point(key.ActualWidth / 2, key.ActualHeight / 2), root);
            drawing.Send(key, UIElement.PreviewTouchDownEvent, new Point(key.ActualWidth / 2, key.ActualHeight / 2));
            for (int i = 1; i <= 60; i++)
            {
                var target = Current();
                drawing.Send(target, UIElement.PreviewTouchMoveEvent, Target(target, start.X + i * 12, start.Y - 40 * Math.Sin(i / 12.0)));
                System.Threading.Thread.Sleep(8);
            }
            root.UpdateLayout();
        }
        var image = new RenderTargetBitmap(1100, 450, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        heldFinger?.Dispose(); drawing?.Dispose();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var output = File.Create(path)) encoder.Save(output);
        keyboard.Close(); app.Shutdown();
        Console.WriteLine("Prévia visual gerada.");
        return 0;
    }
    private static MobileKeyButton? FindKey(DependencyObject node)
    {
        if (node is MobileKeyButton key && Equals(key.Content, "a")) return key;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindKey(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }
}
