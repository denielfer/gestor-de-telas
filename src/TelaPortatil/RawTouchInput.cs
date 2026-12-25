using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TelaPortatil;

/// <summary>Observes only touchscreen HID reports, including touches handled natively by browsers.
/// INPUTSINK does not suppress, redirect, inject or promote input in the foreground application.</summary>
internal sealed class RawTouchInput : IDisposable
{
    private static readonly int HeaderDeviceOffset =
        (int)Marshal.OffsetOf<TouchNative.Header>(nameof(TouchNative.Header.Device));
    private readonly HwndSource source;
    private readonly Dictionary<nint, TouchDeviceReader?> devices = new();
    private readonly Dictionary<nint, RawTouchGesture> gestures = new();
    private readonly Action<int, int> onTap;
    private readonly Action onContact;
    private nint buffer;
    private int bufferCapacity;
    private bool disposed;
    private bool enabled;
    internal bool Registered { get; }
    internal bool Enabled
    {
        get => enabled;
        set { enabled = value; gestures.Clear(); }
    }
    internal bool HandlesPoint(int x, int y)
    {
        if (!enabled) return false;
        foreach (var pair in devices)
        {
            if (pair.Value == null || !TryGetDeviceGeometry(pair.Key, out var geometry)) continue;
            var display = geometry.Display;
            if (x >= display.X && x < display.Right && y >= display.Y && y < display.Bottom) return true;
        }
        return false;
    }
    internal void CancelActiveGestures()
    {
        foreach (var gesture in gestures.Values) gesture.CancelActive();
    }
    internal RawTouchInput(Action<int, int> onTap, Action onContact)
    {
        this.onTap = onTap; this.onContact = onContact;
        source = new HwndSource(new HwndSourceParameters("TelaPortatil.TouchObserver")
        { ParentWindow = new nint(-3), Width = 0, Height = 0, WindowStyle = 0 });
        source.AddHook(Hook);
        Registered = TouchNative.RegisterRawInputDevices(
            [new() { Page = 0x0D, Usage = 0x04, Flags = InputMessages.InputSink | InputMessages.DeviceNotify, Target = source.Handle }],
            1, (uint)Marshal.SizeOf<TouchNative.Registration>()); // INPUTSINK | DEVNOTIFY
        InputTrace.Write($"raw touch registered={Registered} error={Marshal.GetLastWin32Error()}");
    }
    /// <summary>Read on every report, never cached: remapping the touch to another monitor (MultiDigiMon) changes it
    /// without any display-settings event, and the calls are cheap compared with the HID decode.</summary>
    private static bool TryGetDeviceGeometry(nint device, out (PixelRect Display, uint Rotation) geometry)
    {
        if (!TouchNative.GetPointerDeviceRects(device, out _, out var display) ||
            !TouchNative.GetPointerDevice(device, out var info))
        {
            geometry = default;
            return false;
        }
        geometry = (display.Pixels, info.Rotation);
        return true;
    }
    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == InputMessages.RawDeviceChange) // WM_INPUT_DEVICE_CHANGE: invalidate descriptors on reconnect.
        {
            if (devices.Remove(lParam, out var device)) device?.Dispose();
            gestures.Remove(lParam);
        }
        else if (message == InputMessages.RawInput && enabled) Read(lParam);
        // DefWindowProc must still receive WM_INPUT for cleanup.
        return 0;
    }
    private void Read(nint input)
    {
        uint size = 0, headerSize = (uint)Marshal.SizeOf<TouchNative.Header>();
        if (TouchNative.GetRawInputData(input, InputMessages.RawInputData, 0, ref size, headerSize) == uint.MaxValue ||
            size < headerSize + 8 || size > 65536) return;
        if (bufferCapacity < size)
        {
            nint replacement = Marshal.AllocHGlobal((int)size);
            if (buffer != 0) Marshal.FreeHGlobal(buffer);
            buffer = replacement; bufferCapacity = (int)size;
        }
        if (TouchNative.GetRawInputData(input, InputMessages.RawInputData, buffer, ref size, headerSize) != size) return;
        uint type = (uint)Marshal.ReadInt32(buffer, 0);
        if (type != 2) return;
        nint deviceHandle = Marshal.ReadIntPtr(buffer, HeaderDeviceOffset);
        uint length = (uint)Marshal.ReadInt32(buffer, (int)headerSize);
        uint count = (uint)Marshal.ReadInt32(buffer, (int)headerSize + 4);
        if (length == 0 || count == 0 || (ulong)length * count > size - headerSize - 8) return;
        if (!devices.TryGetValue(deviceHandle, out var device))
        {
            device = TouchDeviceReader.Create(deviceHandle);
            devices[deviceHandle] = device;
            InputTrace.Write($"raw device readable={device != null}");
        }
        if (device == null || !TryGetDeviceGeometry(deviceHandle, out var geometry)) return;
        if (!gestures.TryGetValue(deviceHandle, out var gesture))
            gestures[deviceHandle] = gesture = new();
        if (length != device.ReportLength) return;
        var report = device.ReportBuffer;
        for (int i = 0; i < count; i++)
        {
            Marshal.Copy(buffer + (int)headerSize + 8 + i * (int)length, report, 0, report.Length);
            int decoded = device.Decode(report, geometry.Display, geometry.Rotation, device.ContactBuffer);
            for (int contactIndex = 0; contactIndex < decoded; contactIndex++)
            {
                var contact = device.ContactBuffer[contactIndex];
                if (contact.Down && !gesture.HasContact(contact.Id)) onContact();
                var tap = gesture.Update(contact.Id, contact.Down, contact.X, contact.Y, Environment.TickCount64);
                if (tap.HasValue)
                {
                    InputTrace.Write("raw touchscreen tap");
                    onTap(tap.Value.X, tap.Value.Y);
                }
            }
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        enabled = false;
        if (Registered) TouchNative.RegisterRawInputDevices(
            [new() { Page = 0x0D, Usage = 0x04, Flags = InputMessages.RemoveDevice }], 1,
            (uint)Marshal.SizeOf<TouchNative.Registration>());
        source.RemoveHook(Hook); source.Dispose();
        foreach (var device in devices.Values) device?.Dispose();
        devices.Clear(); gestures.Clear();
        if (buffer != 0) { Marshal.FreeHGlobal(buffer); buffer = 0; bufferCapacity = 0; }
    }
}

internal readonly record struct RawTouchContact(int Id, bool Down, int X, int Y);

/// <summary>Uses HID capabilities, not device-specific byte offsets or hardware identifiers.</summary>
internal sealed class TouchDeviceReader : IDisposable
{
    internal sealed record ContactCaps(TouchNative.ValueCap X, TouchNative.ValueCap Y, ushort TipLink, ushort? IdLink);
    private nint data;
    internal IReadOnlyList<ContactCaps> Contacts { get; }
    internal ushort ReportLength { get; }
    internal byte[] ReportBuffer { get; }
    internal RawTouchContact[] ContactBuffer { get; }
    internal nint PreparsedData => data;
    private readonly ushort[] usages = new ushort[64];
    private TouchDeviceReader(nint data, ushort length, List<ContactCaps> contacts)
    {
        this.data = data; ReportLength = length; Contacts = contacts;
        ReportBuffer = new byte[length]; ContactBuffer = new RawTouchContact[contacts.Count];
    }
    internal static TouchDeviceReader? Create(nint handle)
    {
        uint size = 0;
        if (TouchNative.GetRawInputDeviceInfoW(handle, 0x20000005, 0, ref size) == uint.MaxValue ||
            size == 0 || size > 65536) return null;
        nint data = Marshal.AllocHGlobal((int)size);
        try
        {
            if (TouchNative.GetRawInputDeviceInfoW(handle, 0x20000005, data, ref size) == uint.MaxValue ||
                TouchNative.HidP_GetCaps(data, out var caps) != TouchNative.Success || caps.ReportLength == 0 || caps.Page != 0x0D || caps.Usage != 0x04)
                return null;
            var values = new TouchNative.ValueCap[caps.Values];
            var buttons = new TouchNative.ButtonCap[caps.Buttons];
            if (TouchNative.HidP_GetValueCaps(0, values, ref caps.Values, data) != TouchNative.Success ||
                TouchNative.HidP_GetButtonCaps(0, buttons, ref caps.Buttons, data) != TouchNative.Success) return null;
            var contacts = new List<ContactCaps>();
            foreach (var x in values.Where(v => v.Contains(1, 0x30) && v.IsAbsolute != 0 && v.Maximum > v.Minimum))
            {
                var y = values.FirstOrDefault(v => v.Report == x.Report && v.Link == x.Link && v.Contains(1, 0x31));
                var tip = buttons.FirstOrDefault(v => v.Report == x.Report && v.Link == x.Link && v.Contains(0x0D, 0x42));
                if (y.Maximum <= y.Minimum || !tip.Contains(0x0D, 0x42)) continue;
                var id = values.FirstOrDefault(v => v.Report == x.Report && v.Link == x.Link && v.Contains(0x0D, 0x51));
                contacts.Add(new(x, y, tip.Link, id.Contains(0x0D, 0x51) ? id.Link : null));
            }
            if (contacts.Count == 0) return null;
            var reader = new TouchDeviceReader(data, caps.ReportLength, contacts);
            data = 0; // Transfer ownership.
            return reader;
        }
        finally { if (data != 0) Marshal.FreeHGlobal(data); }
    }
    internal int Decode(byte[] report, PixelRect display, uint rotation, Span<RawTouchContact> output)
    {
        if (report.Length != ReportLength || display.Width <= 0 || display.Height <= 0) return 0;
        if (output.Length < Contacts.Count) throw new ArgumentException("Insufficient contact buffer.", nameof(output));
        int decoded = 0;
        for (int index = 0; index < Contacts.Count; index++)
        {
            var contact = Contacts[index];
            if (report[0] != contact.X.Report) continue;
            uint count = (uint)usages.Length;
            if (TouchNative.HidP_GetUsages(0, 0x0D, contact.TipLink, usages, ref count, data, report, (uint)report.Length) != TouchNative.Success)
                continue;
            bool down = Array.IndexOf(usages, (ushort)0x42, 0, (int)count) >= 0;
            if (!Read(contact.X.Link, 1, 0x30, out uint x) || !Read(contact.Y.Link, 1, 0x31, out uint y)) continue;
            int id = contact.X.Link;
            if (contact.IdLink.HasValue)
            {
                if (!Read(contact.IdLink.Value, 0x0D, 0x51, out uint contactId)) continue;
                // Some devices leave inactive slots zeroed; the collection keeps those
                // slots from incorrectly releasing another slot with contact ID zero.
                id = (contact.X.Link << 16) | (int)(contactId & 0xFFFF);
            }
            var point = TouchCoordinates.Map(x, y, contact.X.Minimum, contact.X.Maximum,
                contact.Y.Minimum, contact.Y.Maximum, display, rotation);
            output[decoded++] = new(id, down, point.X, point.Y);
        }
        return decoded;
        bool Read(ushort link, ushort page, ushort usage, out uint value) =>
            TouchNative.HidP_GetUsageValue(0, page, link, usage, out value, data, report, (uint)report.Length) == TouchNative.Success;
    }
    public void Dispose() { if (data != 0) { Marshal.FreeHGlobal(data); data = 0; } }
}
