using System;

namespace TelaPortatil;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

public static class Placement
{
    public static PixelRect Center(PixelRect source, PixelRect work)
    {
        int width = Math.Clamp(source.Width, Math.Min(320, work.Width), work.Width);
        int height = Math.Clamp(source.Height, Math.Min(200, work.Height), work.Height);
        return new(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
    }

    /// <summary>
    /// Where a window moved between screens should end up: the same logical size (physical pixels converted from the
    /// source scale to the target scale), limited to the target work area and centered in it.
    /// </summary>
    public static PixelRect MoveBetweenScreens(PixelRect source, double sourceScale, double targetScale, PixelRect work)
    {
        double ratio = sourceScale > 0 && targetScale > 0 ? targetScale / sourceScale : 1;
        return Center(source with
        {
            Width = (int)Math.Round(source.Width * ratio),
            Height = (int)Math.Round(source.Height * ratio)
        }, work);
    }

    /// <summary>
    /// The rectangle to hand a window that is about to cross into a screen with another scale: the final position with
    /// the size it has before the application rescales it for the new DPI, so the rescale lands exactly on the target.
    /// </summary>
    public static PixelRect BeforeRescale(PixelRect target, double sourceScale, double targetScale)
    {
        double ratio = sourceScale > 0 && targetScale > 0 ? targetScale / sourceScale : 1;
        return target with
        {
            Width = (int)Math.Round(target.Width / ratio),
            Height = (int)Math.Round(target.Height / ratio)
        };
    }

    public static PixelRect Keyboard(PixelRect work, double scale)
    {
        int margin = Math.Min(12, work.Width / 20);
        int width = Math.Min(work.Width - margin * 2, (int)(1100 * scale));
        int height = Math.Min((int)(450 * scale), (int)(work.Height * .55));
        return new(work.X + (work.Width - width) / 2, work.Bottom - height - margin, width, height);
    }
    public static PixelRect KeepInside(PixelRect rect, PixelRect work) => rect with
    {
        X = Math.Clamp(rect.X, work.X, Math.Max(work.X, work.Right - rect.Width)),
        Y = Math.Clamp(rect.Y, work.Y, Math.Max(work.Y, work.Bottom - rect.Height))
    };
}

