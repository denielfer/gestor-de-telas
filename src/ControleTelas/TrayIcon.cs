using System.Drawing;
using System.Drawing.Drawing2D;

namespace ControleTelas;

internal static class TrayIcon
{
    internal static Icon Create()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var fill = new SolidBrush(Color.FromArgb(57, 123, 217));
            using var outline = new Pen(Color.White, 2);
            graphics.FillRectangle(fill, 3, 5, 26, 18);
            graphics.DrawRectangle(outline, 3, 5, 26, 18);
            graphics.DrawLine(outline, 16, 24, 16, 27);
            graphics.DrawLine(outline, 10, 28, 22, 28);
            using var dot = new SolidBrush(Color.FromArgb(100, 245, 170));
            graphics.FillEllipse(dot, 22, 18, 9, 9);
        }
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { NativeDisplay.DestroyIcon(handle); }
    }
}
