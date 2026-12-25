using System;
using System.Runtime.InteropServices;

namespace ControleTelas;

// CCD structures use the Windows SDK layout, including the 48-byte mode union.
// Query without virtual-mode flags: mode indices are ordinary uint indices.
[StructLayout(LayoutKind.Sequential)]
internal struct Luid : IEquatable<Luid>
{
    public uint Low;
    public int High;
    public readonly bool Equals(Luid other) => Low == other.Low && High == other.High;
    public override readonly bool Equals(object? obj) => obj is Luid id && Equals(id);
    public override readonly int GetHashCode() => HashCode.Combine(Low, High);
    public override readonly string ToString() => $"{High:X8}{Low:X8}";
}
[StructLayout(LayoutKind.Sequential)]
internal struct Rational { public uint Numerator, Denominator; }
[StructLayout(LayoutKind.Sequential)]
internal struct PathSource { public Luid Adapter; public uint Id, ModeIndex, Status; }
[StructLayout(LayoutKind.Sequential)]
internal struct PathTarget
{
    public Luid Adapter;
    public uint Id, ModeIndex, Technology, Rotation, Scaling;
    public Rational Refresh;
    public uint ScanLineOrdering;
    public int Available;
    public uint Status;
}
[StructLayout(LayoutKind.Sequential)]
internal struct DisplayPath
{
    public PathSource Source;
    public PathTarget Target;
    public uint Flags;
    public readonly string Key => $"{Target.Adapter}:{Target.Id}";
}
[StructLayout(LayoutKind.Explicit, Size = 64)]
internal struct DisplayMode
{
    [FieldOffset(0)] public uint Type;
    [FieldOffset(4)] public uint Id;
    [FieldOffset(8)] public Luid Adapter;
    [FieldOffset(16)] public ulong Raw0;
    [FieldOffset(24)] public ulong Raw1;
    [FieldOffset(32)] public ulong Raw2;
    [FieldOffset(40)] public ulong Raw3;
    [FieldOffset(48)] public ulong Raw4;
    [FieldOffset(56)] public ulong Raw5;
    [FieldOffset(16)] public uint Width;
    [FieldOffset(20)] public uint Height;
    [FieldOffset(24)] public uint PixelFormat;
    [FieldOffset(28)] public int X;
    [FieldOffset(32)] public int Y;
    [FieldOffset(32)] public Rational VerticalSync;
}
[StructLayout(LayoutKind.Sequential)]
internal struct DeviceHeader { public uint Type, Size; public Luid Adapter; public uint Id; }
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct TargetName
{
    public DeviceHeader Header;
    public uint Flags, Technology;
    public ushort Manufacturer, Product;
    public uint Connector;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
}
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct SourceName
{
    public DeviceHeader Header;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
}
[StructLayout(LayoutKind.Explicit, Size = 80)]
internal struct PreferredMode
{
    [FieldOffset(0)] public DeviceHeader Header;
    [FieldOffset(20)] public uint Width;
    [FieldOffset(24)] public uint Height;
    [FieldOffset(32)] public ulong Raw0;
    [FieldOffset(40)] public ulong Raw1;
    [FieldOffset(48)] public ulong Raw2;
    [FieldOffset(56)] public ulong Raw3;
    [FieldOffset(64)] public ulong Raw4;
    [FieldOffset(72)] public ulong Raw5;
}
[StructLayout(LayoutKind.Sequential)]
internal struct AdvancedColorInfo
{
    public DeviceHeader Header;
    public uint Flags, Encoding, BitsPerChannel;
}
[StructLayout(LayoutKind.Sequential)]
internal struct AdvancedColorInfo2
{
    public DeviceHeader Header;
    public uint Flags, Encoding, BitsPerChannel, ActiveColorMode;
}
[StructLayout(LayoutKind.Sequential)]
internal struct ColorState { public DeviceHeader Header; public uint Flags; }
internal static class NativeDisplay
{
    // DatabaseCurrent: the layout Windows saved for the screens connected now. Temporary
    // modes (a game in exclusive full screen) are not in it.
    internal const uint ActiveOnly = 2, AllPaths = 1, DatabaseCurrent = 4;
    internal const uint UseSupplied = 0x20, Validate = 0x40, Apply = 0x80;
    internal const uint SaveToDatabase = 0x200, AllowChanges = 0x400;
    internal const uint QueryRefreshAware = 0x40, SetRefreshAware = 0x20000;
    [DllImport("user32.dll")]
    internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    internal static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] DisplayPath[] pathArray,
        ref uint modes, [Out] DisplayMode[] modeArray, IntPtr topology);
    // QDC_DATABASE_CURRENT requires the topology output; the other flags require it to be null.
    [DllImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    internal static extern int QueryDisplayConfigDatabase(uint flags, ref uint paths, [Out] DisplayPath[] pathArray,
        ref uint modes, [Out] DisplayMode[] modeArray, out uint topology);
    [DllImport("user32.dll")]
    internal static extern int SetDisplayConfig(uint paths, [In] DisplayPath[] pathArray,
        uint modes, [In] DisplayMode[] modeArray, uint flags);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", CharSet = CharSet.Unicode)]
    internal static extern int GetTargetName(ref TargetName packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", CharSet = CharSet.Unicode)]
    internal static extern int GetSourceName(ref SourceName packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetPreferredMode(ref PreferredMode packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetColorInfo(ref AdvancedColorInfo packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetColorInfo2(ref AdvancedColorInfo2 packet);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")]
    internal static extern int SetColorState(ref ColorState packet);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(IntPtr icon);
}
