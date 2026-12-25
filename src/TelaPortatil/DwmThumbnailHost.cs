using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TelaPortatil;

internal readonly record struct DwmThumbnailPlacement(bool Visible, Native.DwmRect Destination, Native.DwmRect Source);

/// <summary>Pure math for fitting a DWM window thumbnail inside its host box and clipping to a scroll viewport.</summary>
internal static class DwmThumbnailLayout
{
    public static DwmThumbnailPlacement FitAndClip(
        int sourceWidth,
        int sourceHeight,
        Native.DwmRect targetRect,
        Native.DwmRect viewportRect)
    {
        int tw = targetRect.Right - targetRect.Left;
        int th = targetRect.Bottom - targetRect.Top;
        if (sourceWidth <= 0 || sourceHeight <= 0 || tw <= 0 || th <= 0)
            return new(false, default, default);

        double scale = Math.Min((double)tw / sourceWidth, (double)th / sourceHeight);
        int fitW = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int fitH = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        int destLeft = targetRect.Left + (tw - fitW) / 2;
        int destTop = targetRect.Top + (th - fitH) / 2;
        int destRight = destLeft + fitW;
        int destBottom = destTop + fitH;

        int clipLeft = Math.Max(destLeft, viewportRect.Left);
        int clipTop = Math.Max(destTop, viewportRect.Top);
        int clipRight = Math.Min(destRight, viewportRect.Right);
        int clipBottom = Math.Min(destBottom, viewportRect.Bottom);
        if (clipRight <= clipLeft || clipBottom <= clipTop)
            return new(false, default, default);

        int srcLeft = Math.Clamp((int)Math.Round((clipLeft - destLeft) * (double)sourceWidth / fitW), 0, sourceWidth);
        int srcTop = Math.Clamp((int)Math.Round((clipTop - destTop) * (double)sourceHeight / fitH), 0, sourceHeight);
        int srcRight = Math.Clamp((int)Math.Round((clipRight - destLeft) * (double)sourceWidth / fitW), 0, sourceWidth);
        int srcBottom = Math.Clamp((int)Math.Round((clipBottom - destTop) * (double)sourceHeight / fitH), 0, sourceHeight);
        if (srcRight <= srcLeft || srcBottom <= srcTop)
            return new(false, default, default);

        return new(
            true,
            new Native.DwmRect { Left = clipLeft, Top = clipTop, Right = clipRight, Bottom = clipBottom },
            new Native.DwmRect { Left = srcLeft, Top = srcTop, Right = srcRight, Bottom = srcBottom });
    }
}

/// <summary>Manages live DWM thumbnails projected onto WPF placeholder elements inside a destination Window.</summary>
internal sealed class DwmThumbnailHost : IDisposable
{
    private sealed class Entry
    {
        internal required nint SourceHwnd;
        internal required nint ThumbnailId;
        internal required FrameworkElement Host;
        internal required FrameworkElement Fallback;
        internal required FrameworkElement Viewport;
        internal required Native.Size SourceSize;
        internal DwmThumbnailPlacement? LastPlacement;
    }

    private const uint FlagRectDestination = 0x01;
    private const uint FlagRectSource = 0x02;
    private const uint FlagOpacity = 0x04;
    private const uint FlagVisible = 0x08;
    private const uint FlagSourceClientAreaOnly = 0x10;

    private readonly Window owner;
    private readonly FrameworkElement defaultViewport;
    private readonly List<Entry> entries = new();
    private readonly Dictionary<FrameworkElement, (bool Valid, Native.DwmRect Rect)> viewportCache = new();
    private readonly Dictionary<nint, bool> validWindows = new();
    private nint hiddenSourceHwnd;
    private bool allHidden;

    internal int Count => entries.Count;

    internal DwmThumbnailHost(Window owner, FrameworkElement defaultViewport)
    {
        this.owner = owner;
        this.defaultViewport = defaultViewport;
    }

    internal bool TryRegister(nint sourceHwnd, FrameworkElement hostElement, FrameworkElement fallback, FrameworkElement? customViewport = null)
    {
        nint destHwnd = new WindowInteropHelper(owner).Handle;
        if (destHwnd == 0 || sourceHwnd == 0 || sourceHwnd == destHwnd) return false;
        if (Native.DwmRegisterThumbnail(destHwnd, sourceHwnd, out nint thumbId) != 0 || thumbId == 0)
            return false;

        if (Native.DwmQueryThumbnailSourceSize(thumbId, out var size) != 0 || size.Width <= 0 || size.Height <= 0)
        {
            Native.DwmUnregisterThumbnail(thumbId);
            return false;
        }

        entries.Add(new Entry
        {
            SourceHwnd = sourceHwnd,
            ThumbnailId = thumbId,
            Host = hostElement,
            Fallback = fallback,
            Viewport = customViewport ?? defaultViewport,
            SourceSize = size
        });
        return true;
    }

    internal void SetAllHidden(bool hidden)
    {
        if (allHidden == hidden) return;
        allHidden = hidden;
        UpdatePositions();
    }

    internal void Unregister(FrameworkElement host)
    {
        int index = entries.FindIndex(entry => ReferenceEquals(entry.Host, host));
        if (index >= 0) RemoveThumbnailAt(index);
    }

    internal void SetHiddenSource(nint sourceHwnd)
    {
        if (hiddenSourceHwnd == sourceHwnd) return;
        hiddenSourceHwnd = sourceHwnd;
        UpdatePositions();
    }

    internal void UpdatePositions()
    {
        if (entries.Count == 0) return;
        var source = PresentationSource.FromVisual(owner);
        if (source?.CompositionTarget == null) return;
        Matrix toDevice = source.CompositionTarget.TransformToDevice;

        viewportCache.Clear();
        validWindows.Clear();

        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!validWindows.TryGetValue(entry.SourceHwnd, out bool isWindow))
            {
                isWindow = Native.IsWindow(entry.SourceHwnd);
                validWindows[entry.SourceHwnd] = isWindow;
            }
            if (!isWindow)
            {
                RemoveThumbnailAt(i);
                continue;
            }
            if (!viewportCache.TryGetValue(entry.Viewport, out var vp))
            {
                Native.DwmRect vpRect = default;
                bool valid = entry.Viewport.IsVisible && TryClientRect(entry.Viewport, toDevice, out vpRect);
                vp = (valid, vpRect);
                viewportCache[entry.Viewport] = vp;
            }

            bool hide = allHidden || !vp.Valid || entry.SourceHwnd == hiddenSourceHwnd || !entry.Host.IsVisible;
            DwmThumbnailPlacement placement = hide || !TryClientRect(entry.Host, toDevice, out var hostRect)
                ? new(false, default, default)
                : DwmThumbnailLayout.FitAndClip(entry.SourceSize.Width, entry.SourceSize.Height, hostRect, vp.Rect);

            if (entry.LastPlacement is { } prev && prev == placement)
                continue;
            var props = placement.Visible
                ? new Native.DwmThumbnailProperties
                {
                    Flags = FlagRectDestination | FlagRectSource | FlagOpacity | FlagVisible | FlagSourceClientAreaOnly,
                    Destination = placement.Destination,
                    Source = placement.Source,
                    Opacity = 255,
                    Visible = true,
                    SourceClientAreaOnly = false
                }
                : new Native.DwmThumbnailProperties
                {
                    Flags = FlagVisible,
                    Visible = false
                };

            if (Native.DwmUpdateThumbnailProperties(entry.ThumbnailId, ref props) != 0)
            {
                RemoveThumbnailAt(i);
                continue;
            }

            entry.LastPlacement = placement;
            entry.Fallback.Visibility = placement.Visible ? Visibility.Hidden : Visibility.Visible;
        }
    }

    private void RemoveThumbnailAt(int index)
    {
        var entry = entries[index];
        entries.RemoveAt(index);
        Native.DwmUnregisterThumbnail(entry.ThumbnailId);
        entry.Fallback.Visibility = Visibility.Visible;
    }

    private bool TryClientRect(FrameworkElement element, Matrix toDevice, out Native.DwmRect rect)
    {
        rect = default;
        if (element.ActualWidth < 1 || element.ActualHeight < 1 || !owner.IsAncestorOf(element))
            return false;
        var transform = element.TransformToAncestor(owner);
        Point topLeft = transform.Transform(new Point(0, 0));
        Point bottomRight = transform.Transform(new Point(element.ActualWidth, element.ActualHeight));
        Point dTopLeft = toDevice.Transform(topLeft);
        Point dBottomRight = toDevice.Transform(bottomRight);
        rect = new Native.DwmRect
        {
            Left = (int)Math.Round(dTopLeft.X),
            Top = (int)Math.Round(dTopLeft.Y),
            Right = (int)Math.Round(dBottomRight.X),
            Bottom = (int)Math.Round(dBottomRight.Y)
        };
        return true;
    }

    internal void Clear()
    {
        hiddenSourceHwnd = 0;
        allHidden = false;
        viewportCache.Clear();
        validWindows.Clear();
        for (int i = entries.Count - 1; i >= 0; i--)
            RemoveThumbnailAt(i);
    }

    public void Dispose() => Clear();
}
