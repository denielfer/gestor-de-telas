using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TelaPortatil;

internal enum GlassKind
{
    /// <summary>No blur: the window keeps an opaque tint (Windows 10 or the DWM refused).</summary>
    None,
    /// <summary>Plain DWM blur of whatever is behind the window; the tint comes from WPF.</summary>
    Blur,
    /// <summary>Windows 11 system acrylic (DWMSBT_TRANSIENTWINDOW); the system adds its own gray tint.</summary>
    SystemAcrylic
}

/// <summary>Turns a borderless WPF window into frosted glass: the desktop behind it shows through blurred.</summary>
internal static class GlassBackdrop
{
    private const uint UseImmersiveDarkMode = 20;
    private const uint WindowCornerPreference = 33;
    private const uint BorderColor = 34;
    private const uint SystemBackdropType = 38;
    private const int CornerDoNotRound = 1;
    private const int ColorNone = unchecked((int)0xFFFFFFFE);
    private const int BackdropTransientWindow = 3;
    private const int AccentPolicyAttribute = 19;
    private const int AccentEnableBlurBehind = 3;

    internal static GlassKind Apply(Window window, GlassKind preferred)
    {
        nint handle = new WindowInteropHelper(window).EnsureHandle();
        if (preferred == GlassKind.None || HwndSource.FromHwnd(handle) is not { CompositionTarget: { } target })
            return GlassKind.None;

        int dark = 1, round = CornerDoNotRound, border = ColorNone;
        Native.DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
        Native.DwmSetWindowAttribute(handle, WindowCornerPreference, ref round, sizeof(int));
        Native.DwmSetWindowAttribute(handle, BorderColor, ref border, sizeof(int));

        // Plain blur looks closest to Apple's glass; the system acrylic (grayer, more opaque) is the fallback.
        GlassKind applied = preferred == GlassKind.Blur && TryBlurBehind(handle) ? GlassKind.Blur
            : TrySystemAcrylic(handle) ? GlassKind.SystemAcrylic
            : GlassKind.None;
        if (applied == GlassKind.None) return GlassKind.None;

        // WPF must render with alpha over the extended frame, or the blur stays hidden behind an opaque surface.
        var margins = new Native.Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        if (Native.DwmExtendFrameIntoClientArea(handle, ref margins) != 0) return GlassKind.None;
        target.BackgroundColor = Colors.Transparent;
        return applied;
    }

    private static bool TrySystemAcrylic(nint handle)
    {
        if (Environment.OSVersion.Version.Build < 22621) return false;
        int backdrop = BackdropTransientWindow;
        return Native.DwmSetWindowAttribute(handle, SystemBackdropType, ref backdrop, sizeof(int)) == 0;
    }

    private static bool TryBlurBehind(nint handle)
    {
        var accent = new Native.AccentPolicy { State = AccentEnableBlurBehind };
        int size = Marshal.SizeOf<Native.AccentPolicy>();
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, buffer, false);
            var data = new Native.WindowCompositionData { Attribute = AccentPolicyAttribute, Data = buffer, Size = size };
            return Native.SetWindowCompositionAttribute(handle, ref data);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
