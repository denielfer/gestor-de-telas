using System;
using System.Runtime.InteropServices;

namespace TelaPortatil;

internal static class TouchNative
{
    internal const int Success = 0x110000;
    [StructLayout(LayoutKind.Sequential)] internal struct Registration
    { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [StructLayout(LayoutKind.Sequential)] internal struct Header
    { internal uint Type, Size; internal nint Device, Param; }
    [StructLayout(LayoutKind.Sequential)] internal struct DeviceEntry
    { internal nint Device; internal uint Type; }
    [StructLayout(LayoutKind.Explicit, Size = 64)] internal struct Caps
    {
        [FieldOffset(0)] internal ushort Usage;
        [FieldOffset(2)] internal ushort Page;
        [FieldOffset(4)] internal ushort ReportLength;
        [FieldOffset(46)] internal ushort Buttons;
        [FieldOffset(48)] internal ushort Values;
    }
    [StructLayout(LayoutKind.Explicit, Size = 72)] internal struct ValueCap
    {
        [FieldOffset(0)] internal ushort Page;
        [FieldOffset(2)] internal byte Report;
        [FieldOffset(6)] internal ushort Link;
        [FieldOffset(12)] internal byte IsRange;
        [FieldOffset(15)] internal byte IsAbsolute;
        [FieldOffset(40)] internal int Minimum;
        [FieldOffset(44)] internal int Maximum;
        [FieldOffset(56)] internal ushort Usage;
        [FieldOffset(58)] internal ushort UsageMax;
        internal readonly bool Contains(ushort page, ushort usage) => Page == page &&
            (IsRange == 0 ? Usage == usage : usage >= Usage && usage <= UsageMax);
    }
    [StructLayout(LayoutKind.Explicit, Size = 72)] internal struct ButtonCap
    {
        [FieldOffset(0)] internal ushort Page;
        [FieldOffset(2)] internal byte Report;
        [FieldOffset(6)] internal ushort Link;
        [FieldOffset(12)] internal byte IsRange;
        [FieldOffset(56)] internal ushort Usage;
        [FieldOffset(58)] internal ushort UsageMax;
        internal readonly bool Contains(ushort page, ushort usage) => Page == page &&
            (IsRange == 0 ? Usage == usage : usage >= Usage && usage <= UsageMax);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct PointerDevice
    {
        internal uint Rotation;
        internal nint Device;
        internal uint Type;
        internal nint Monitor;
        internal uint StartingCursor;
        internal ushort MaxContacts;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 520)] internal string Product;
    }

    [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputData(nint input, uint command, nint data, ref uint size, uint headerSize);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputDeviceInfoW(nint device, uint command, nint data, ref uint size);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputDeviceList([Out] DeviceEntry[]? devices, ref uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetPointerDeviceRects(nint device, out Native.Rect physical, out Native.Rect display);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetPointerDevice(nint device, out PointerDevice info);
    [DllImport("hid.dll")] internal static extern int HidP_GetCaps(nint data, out Caps caps);
    [DllImport("hid.dll")] internal static extern int HidP_GetValueCaps(int type, [Out] ValueCap[] caps, ref ushort count, nint data);
    [DllImport("hid.dll")] internal static extern int HidP_GetButtonCaps(int type, [Out] ButtonCap[] caps, ref ushort count, nint data);
    [DllImport("hid.dll")] internal static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, nint data, byte[] report, uint length);
    [DllImport("hid.dll")] internal static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint count, nint data, byte[] report, uint length);
}
