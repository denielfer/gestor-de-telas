using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace ControleTelas;

[StructLayout(LayoutKind.Sequential)]
internal struct DxgiMode
{
    public uint Width, Height;
    public Rational Refresh;
    public uint Format, Scanline, Scaling;
}
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DxgiOutputDescription
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    public int Left, Top, Right, Bottom, Attached;
    public uint Rotation;
    public IntPtr Monitor;
}

internal sealed record VideoMode(uint Width, uint Height, uint Numerator, uint Denominator, uint Scanline = 1)
{
    public double Hertz => Denominator == 0 ? 0 : (double)Numerator / Denominator;
    public string RateLabel => $"{Hertz:0.###} Hz";
    public Rational Rate => new() { Numerator = Numerator, Denominator = Denominator };
}

internal static class DisplayModes
{
    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Enumerate(IntPtr self, uint index, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DescribeOutput(IntPtr self, out DxgiOutputDescription description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ListModes(IntPtr self, uint format, uint flags, ref uint count, IntPtr data);
    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    internal static Dictionary<string, VideoMode[]> Query()
    {
        var result = new Dictionary<string, VideoMode[]>(StringComparer.OrdinalIgnoreCase);
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out var factory));
        try
        {
            var enumerateAdapters = Method<Enumerate>(factory, 12);
            for (uint adapterIndex = 0; ; adapterIndex++)
            {
                var error = enumerateAdapters(factory, adapterIndex, out var adapter);
                if (error == unchecked((int)0x887A0002)) break;
                Marshal.ThrowExceptionForHR(error);
                try
                {
                    var enumerateOutputs = Method<Enumerate>(adapter, 7);
                    for (uint outputIndex = 0; ; outputIndex++)
                    {
                        error = enumerateOutputs(adapter, outputIndex, out var output);
                        if (error == unchecked((int)0x887A0002)) break;
                        Marshal.ThrowExceptionForHR(error);
                        try
                        {
                            Marshal.ThrowExceptionForHR(Method<DescribeOutput>(output, 7)(output, out var description));
                            if (description.Attached == 0) continue;
                            var modes = ReadModes(output);
                            result[description.DeviceName.Replace(@"\\.\", "")] = modes;
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result;
    }

    private static VideoMode[] ReadModes(IntPtr output)
    {
        var modes = new List<VideoMode>();
        var enumerate = Method<ListModes>(output, 8);
        foreach (var format in new uint[] { 28, 24 }) // RGBA8 and RGB10A2
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                uint count = 0;
                if (enumerate(output, format, 0, ref count, IntPtr.Zero) < 0 || count == 0) break;
                if (count > 100000) throw new InvalidOperationException("O driver retornou uma quantidade inválida de modos de vídeo.");
                var stride = Marshal.SizeOf<DxgiMode>();
                var buffer = Marshal.AllocHGlobal(checked((int)count * stride));
                try
                {
                    var error = enumerate(output, format, 0, ref count, buffer);
                    if (error == unchecked((int)0x887A0003)) continue; // MORE_DATA: topology changed.
                    if (error < 0) break;
                    int offset = 0;
                    for (var i = 0; i < count; i++, offset += stride)
                    {
                        uint width = (uint)Marshal.ReadInt32(buffer, offset);
                        uint height = (uint)Marshal.ReadInt32(buffer, offset + 4);
                        uint numerator = (uint)Marshal.ReadInt32(buffer, offset + 8);
                        uint denominator = (uint)Marshal.ReadInt32(buffer, offset + 12);
                        uint scanline = (uint)Marshal.ReadInt32(buffer, offset + 20);
                        if (width > 0 && height > 0 && numerator > 0 && denominator > 0 && scanline <= 1)
                            modes.Add(new(width, height, numerator, denominator, scanline));
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        return modes.DistinctBy(m => (m.Width, m.Height, Math.Round(m.Hertz, 5))).OrderByDescending(m => m.Width * (ulong)m.Height)
            .ThenByDescending(m => m.Hertz).ToArray();
    }
}
