using System;
using System.Collections.Generic;
using System.Linq;

namespace TelaPortatil;

public sealed record ScreenTileLayout(
    DisplayInfo Display,
    int Number,
    double X,
    double Y,
    double Width,
    double Height,
    bool Compact);

/// <summary>Computes touch-friendly monitor drop target geometry from connected displays.</summary>
public static class ScreenMapLayout
{
    public const double MinTileWidth = 96;
    public const double MinTileHeight = 56;
    private const double DefaultOuterPadding = 8;
    private const double DefaultTileGap = 6;

    public static IReadOnlyList<ScreenTileLayout> Compute(IReadOnlyList<DisplayInfo> displays, double canvasWidth, double canvasHeight) =>
        Compute(displays, canvasWidth, canvasHeight, MinTileWidth, MinTileHeight, DefaultTileGap, DefaultOuterPadding,
            orderFallbackByPosition: false, proportionalFallback: true);

    /// <param name="proportionalFallback">
    /// When the true-scale map would make a screen too small to touch, first try a row/column that keeps the
    /// real order and proportions (with the small screens floored to the minimum) before giving up and using
    /// equal-size tiles.
    /// </param>
    public static IReadOnlyList<ScreenTileLayout> Compute(
        IReadOnlyList<DisplayInfo> displays,
        double canvasWidth,
        double canvasHeight,
        double minTileWidth,
        double minTileHeight,
        double tileGap = DefaultTileGap,
        double outerPadding = DefaultOuterPadding,
        bool orderFallbackByPosition = false,
        bool proportionalFallback = false)
    {
        if (displays.Count == 0 || canvasWidth <= outerPadding * 2 || canvasHeight <= outerPadding * 2)
            return Array.Empty<ScreenTileLayout>();

        double usableWidth = canvasWidth - outerPadding * 2;
        double usableHeight = canvasHeight - outerPadding * 2;

        if (displays.Count == 1)
        {
            var single = displays[0];
            double w = Math.Max(1, single.Bounds.Width);
            double h = Math.Max(1, single.Bounds.Height);
            double scale = Math.Min(usableWidth / w, usableHeight / h);
            double tileW = Math.Clamp(w * scale, Math.Min(minTileWidth, usableWidth), usableWidth);
            double tileH = Math.Clamp(h * scale, Math.Min(minTileHeight, usableHeight), usableHeight);
            double x = (canvasWidth - tileW) / 2;
            double y = (canvasHeight - tileH) / 2;
            return new[] { new ScreenTileLayout(single, 1, x, y, tileW, tileH, IsCompact(tileW, tileH)) };
        }

        double minX = displays.Min(d => d.Bounds.X);
        double minY = displays.Min(d => d.Bounds.Y);
        double maxRight = displays.Max(d => (double)d.Bounds.Right);
        double maxBottom = displays.Max(d => (double)d.Bounds.Bottom);
        double totalWidth = Math.Max(1, maxRight - minX);
        double totalHeight = Math.Max(1, maxBottom - minY);

        double mapScale = Math.Min(usableWidth / totalWidth, usableHeight / totalHeight);
        double originX = (canvasWidth - totalWidth * mapScale) / 2 - minX * mapScale;
        double originY = (canvasHeight - totalHeight * mapScale) / 2 - minY * mapScale;
        double inset = tileGap / 2;

        var spatial = new ScreenTileLayout[displays.Count];
        bool spatialReadable = true;
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            double rawW = d.Bounds.Width * mapScale - tileGap;
            double rawH = d.Bounds.Height * mapScale - tileGap;
            if (rawW < minTileWidth || rawH < minTileHeight)
            {
                spatialReadable = false;
                break;
            }
            double x = originX + d.Bounds.X * mapScale + inset;
            double y = originY + d.Bounds.Y * mapScale + inset;
            spatial[i] = new ScreenTileLayout(d, i + 1, x, y, rawW, rawH, IsCompact(rawW, rawH));
        }

        if (spatialReadable && !HasOverlap(spatial))
            return spatial;

        if (proportionalFallback)
        {
            // Prefer the axis the monitors are actually laid out on; try the other one if it does not fit.
            bool preferRow = totalWidth >= totalHeight;
            var proportional =
                ComputeProportionalStrip(displays, horizontal: preferRow, canvasWidth, canvasHeight, minTileWidth, minTileHeight, tileGap, outerPadding) ??
                ComputeProportionalStrip(displays, horizontal: !preferRow, canvasWidth, canvasHeight, minTileWidth, minTileHeight, tileGap, outerPadding);
            if (proportional != null)
                return proportional;
        }

        var indexed = displays.Select((d, i) => (Display: d, Number: i + 1)).ToArray();
        if (orderFallbackByPosition)
            indexed = indexed.OrderBy(item => item.Display.Bounds.Y / 200).ThenBy(item => item.Display.Bounds.X).ToArray();

        // Fallback when extreme gaps or aspect ratios would shrink a screen below touchable size.
        return canvasWidth >= canvasHeight * 1.35
            ? ComputeEqualRow(indexed, canvasWidth, canvasHeight, tileGap, outerPadding)
            : ComputeEqualColumn(indexed, canvasWidth, canvasHeight, tileGap, outerPadding);
    }

    /// <summary>
    /// Lays the screens out in a single strip (a row when <paramref name="horizontal"/>), ordered by their real
    /// position and sharing one scale so sizes stay proportional; screens that would fall below the touch minimum
    /// are floored to it. Returns null when even the floored strip does not fit. Result order matches
    /// <paramref name="displays"/>.
    /// </summary>
    private static ScreenTileLayout[]? ComputeProportionalStrip(
        IReadOnlyList<DisplayInfo> displays,
        bool horizontal,
        double canvasWidth,
        double canvasHeight,
        double minTileWidth,
        double minTileHeight,
        double tileGap,
        double outerPadding)
    {
        int n = displays.Count;
        double mainAvail = (horizontal ? canvasWidth : canvasHeight) - outerPadding * 2 - tileGap * (n - 1);
        double crossAvail = (horizontal ? canvasHeight : canvasWidth) - outerPadding * 2;
        double minMain = horizontal ? minTileWidth : minTileHeight;
        double minCross = horizontal ? minTileHeight : minTileWidth;
        if (mainAvail < minMain * n || crossAvail < minCross)
            return null;

        double Main(DisplayInfo d) => Math.Max(1, horizontal ? d.Bounds.Width : d.Bounds.Height);
        double Cross(DisplayInfo d) => Math.Max(1, horizontal ? d.Bounds.Height : d.Bounds.Width);
        double MainPos(DisplayInfo d) => horizontal ? d.Bounds.X : d.Bounds.Y;
        double CrossPos(DisplayInfo d) => horizontal ? d.Bounds.Y : d.Bounds.X;

        // One shared scale: the strip fills the main axis and the largest screen fits the cross axis.
        // Screens pinned to the main-axis minimum hand the remaining space to the others.
        double maxCross = displays.Max(Cross);
        var pinned = new bool[n];
        double scale;
        while (true)
        {
            double freeMain = mainAvail, freeSum = 0;
            for (int i = 0; i < n; i++)
            {
                if (pinned[i]) freeMain -= minMain;
                else freeSum += Main(displays[i]);
            }
            scale = crossAvail / maxCross;
            if (freeSum > 0) scale = Math.Min(scale, freeMain / freeSum);

            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                if (pinned[i] || Main(displays[i]) * scale >= minMain) continue;
                pinned[i] = true;
                changed = true;
            }
            if (!changed) break;
        }

        var mainSize = new double[n];
        var crossSize = new double[n];
        for (int i = 0; i < n; i++)
        {
            mainSize[i] = Math.Max(minMain, Main(displays[i]) * scale);
            crossSize[i] = Math.Clamp(Cross(displays[i]) * scale, minCross, crossAvail);
        }

        // Keep the real alignment on the cross axis (e.g. top-aligned monitors) when it fits; otherwise center.
        double minCrossPos = displays.Min(CrossPos);
        var crossOffset = new double[n];
        bool alignedFits = true;
        for (int i = 0; i < n; i++)
        {
            crossOffset[i] = (CrossPos(displays[i]) - minCrossPos) * scale;
            if (crossOffset[i] + crossSize[i] > crossAvail) alignedFits = false;
        }
        double crossExtent = 0;
        for (int i = 0; i < n; i++)
        {
            if (!alignedFits) crossOffset[i] = 0;
            crossExtent = Math.Max(crossExtent, crossOffset[i] + crossSize[i]);
        }
        double crossStart = outerPadding + (crossAvail - crossExtent) / 2;

        var order = Enumerable.Range(0, n)
            .OrderBy(i => MainPos(displays[i]))
            .ThenBy(i => CrossPos(displays[i]))
            .ToArray();
        double mainCursor = outerPadding + (mainAvail - mainSize.Sum()) / 2;
        var result = new ScreenTileLayout[n];
        foreach (int i in order)
        {
            double cross = alignedFits
                ? crossStart + crossOffset[i]
                : crossStart + (crossExtent - crossSize[i]) / 2;
            double x = horizontal ? mainCursor : cross;
            double y = horizontal ? cross : mainCursor;
            double w = horizontal ? mainSize[i] : crossSize[i];
            double h = horizontal ? crossSize[i] : mainSize[i];
            result[i] = new ScreenTileLayout(displays[i], i + 1, x, y, w, h, IsCompact(w, h));
            mainCursor += mainSize[i] + tileGap;
        }
        return result;
    }

    private static ScreenTileLayout[] ComputeEqualRow((DisplayInfo Display, int Number)[] displays, double canvasWidth, double canvasHeight, double tileGap, double outerPadding)
    {
        double usableWidth = Math.Max(1, canvasWidth - outerPadding * 2 - tileGap * (displays.Length - 1));
        double tileW = Math.Max(24, usableWidth / displays.Length);
        double tileH = Math.Max(24, canvasHeight - outerPadding * 2);
        var result = new ScreenTileLayout[displays.Length];
        for (int i = 0; i < displays.Length; i++)
        {
            double x = outerPadding + i * (tileW + tileGap);
            result[i] = new ScreenTileLayout(displays[i].Display, displays[i].Number, x, outerPadding, tileW, tileH, IsCompact(tileW, tileH));
        }
        return result;
    }

    private static ScreenTileLayout[] ComputeEqualColumn((DisplayInfo Display, int Number)[] displays, double canvasWidth, double canvasHeight, double tileGap, double outerPadding)
    {
        double usableHeight = Math.Max(1, canvasHeight - outerPadding * 2 - tileGap * (displays.Length - 1));
        double tileW = Math.Max(24, canvasWidth - outerPadding * 2);
        double tileH = Math.Max(24, Math.Min(240, usableHeight / displays.Length));
        double totalH = displays.Length * tileH + (displays.Length - 1) * tileGap;
        double startY = Math.Max(outerPadding, (canvasHeight - totalH) / 2);
        var result = new ScreenTileLayout[displays.Length];
        for (int i = 0; i < displays.Length; i++)
        {
            double y = startY + i * (tileH + tileGap);
            result[i] = new ScreenTileLayout(displays[i].Display, displays[i].Number, outerPadding, y, tileW, tileH, IsCompact(tileW, tileH));
        }
        return result;
    }

    private static bool HasOverlap(ScreenTileLayout[] tiles)
    {
        for (int i = 0; i < tiles.Length; i++)
        {
            for (int j = i + 1; j < tiles.Length; j++)
            {
                var a = tiles[i];
                var b = tiles[j];
                bool overlaps = a.X < b.X + b.Width && a.X + a.Width > b.X &&
                                a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
                if (overlaps) return true;
            }
        }
        return false;
    }

    private static bool IsCompact(double width, double height) => width < 148 || height < 74;

    public static ScreenTileLayout? HitTest(IReadOnlyList<ScreenTileLayout> tiles, double x, double y)
    {
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            if (x >= t.X && x <= t.X + t.Width && y >= t.Y && y <= t.Y + t.Height)
                return t;
        }
        return null;
    }

    public static string FormatWindowCount(int count) => count switch
    {
        <= 0 => "Sem janelas",
        1 => "1 janela",
        _ => $"{count} janelas"
    };
}
