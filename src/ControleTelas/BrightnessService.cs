using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace ControleTelas;

/// <summary>Brightness as the monitor reports it over DDC/CI (VCP 0x10).</summary>
internal readonly record struct BrightnessReading(uint Current, uint Max);

/// <summary>
/// What the user chose for one monitor: <see cref="Level"/> is the slider (0–100) and
/// <see cref="Cap"/> the share of the monitor's own range that 100 on the slider means.
/// With Cap 50, the slider still goes 0–100 but the monitor never receives more than 50.
/// </summary>
internal sealed record BrightnessSetting(int Level, int Cap)
{
    internal BrightnessSetting Normalized() => new(Math.Clamp(Level, 0, 100), Math.Clamp(Cap, BrightnessScale.MinimumCap, 100));
}

internal sealed record BrightnessState(BrightnessSetting Setting, uint Max);

internal interface IBrightnessDevice
{
    BrightnessReading? Read(string gdiName);
    bool Write(string gdiName, uint value);
}

internal static class BrightnessScale
{
    internal const int MinimumCap = 10;
    internal static readonly int[] Caps = [100, 90, 80, 70, 60, 50, 40, 30, 20, 10];

    internal static uint ToMonitor(BrightnessSetting setting, uint max)
    {
        var s = setting.Normalized();
        return (uint)Math.Round(s.Level * s.Cap / 10000.0 * max, MidpointRounding.AwayFromZero);
    }

    internal static uint Ceiling(int cap, uint max) => ToMonitor(new BrightnessSetting(100, cap), max);

    internal static int FromMonitor(uint value, int cap, uint max)
    {
        var ceiling = Ceiling(cap, max);
        return ceiling == 0 ? 0 : (int)Math.Round(Math.Min(value, ceiling) * 100.0 / ceiling, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Combines what was saved with what the monitor reports now. Once a level was chosen
    /// in the app it is the reference: any other value (the monitor's own after waking
    /// from sleep, after reconnecting, or changed in its menu) is written back.
    /// Without a saved choice, the monitor's value is shown and nothing is written.
    /// <paramref name="force"/> writes the saved level even when the monitor already
    /// reports it: after standby a monitor may keep answering the old value over DDC/CI
    /// while the panel came back at its own brightness.
    /// </summary>
    internal static (BrightnessSetting Setting, uint? Write) Reconcile(BrightnessSetting? stored, uint current, uint max, bool force = false)
    {
        if (stored is null) return (new BrightnessSetting(FromMonitor(current, 100, max), 100), null);
        var saved = stored.Normalized();
        var target = ToMonitor(saved, max);
        return (saved, target == current && !force ? null : target);
    }
}

/// <summary>Per-monitor brightness choices, keyed by the monitor's device path.</summary>
internal sealed class BrightnessStore(string file)
{
    private Dictionary<string, BrightnessSetting>? data;
    internal static string DefaultPath => Path.Combine(SnapshotStore.DataDirectory, "brilho.json");

    private Dictionary<string, BrightnessSetting> Data => data ??= LoadFile();

    internal bool IsEmpty => Data.Count == 0;
    internal BrightnessSetting? Get(string devicePath) => Data.GetValueOrDefault(devicePath);

    internal void Set(string devicePath, BrightnessSetting setting)
    {
        setting = setting.Normalized();
        if (Data.TryGetValue(devicePath, out var old) && old == setting) return;
        Data[devicePath] = setting;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Data));
        File.Move(file + ".tmp", file, true);
    }

    private Dictionary<string, BrightnessSetting> LoadFile()
    {
        var result = new Dictionary<string, BrightnessSetting>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(file)) return result;
            var saved = JsonSerializer.Deserialize<Dictionary<string, BrightnessSetting>>(File.ReadAllText(file));
            foreach (var (key, value) in saved ?? [])
                if (!string.IsNullOrWhiteSpace(key) && value is not null) result[key] = value.Normalized();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return result;
    }
}

internal sealed class BrightnessService(IBrightnessDevice device, BrightnessStore store)
{
    private static BrightnessService? shared;
    internal static BrightnessService Shared
    {
        get => shared ??= new BrightnessService(new DdcBrightnessDevice(), new BrightnessStore(BrightnessStore.DefaultPath));
        set => shared = value;
    }

    // DDC/CI is a slow serial bus: one command at a time, from any thread.
    private readonly object gate = new();

    internal bool HasSettings { get { lock (gate) return !store.IsEmpty; } }

    /// <summary>Diagnostics sink; the host app points it at its log.</summary>
    internal static Action<string>? Log { get; set; }

    /// <summary>Reads the monitor and re-applies the saved level. Null when it does not answer DDC/CI.</summary>
    internal BrightnessState? Load(string gdiName, string devicePath, string reason = "lista", bool force = false)
    {
        lock (gate)
        {
            var stored = string.IsNullOrEmpty(devicePath) ? null : store.Get(devicePath);
            var reading = device.Read(gdiName);
            if (reading is not { Max: > 0 } r)
            {
                if (stored is not null) Log?.Invoke($"brilho ({reason}): {gdiName} não respondeu ao DDC/CI");
                return null;
            }
            var (setting, write) = BrightnessScale.Reconcile(stored, r.Current, r.Max, force);
            if (write is uint value)
            {
                var ok = device.Write(gdiName, value);
                var what = value == r.Current ? $"lido {r.Current}/{r.Max}, reenviado {value}" : $"estava em {r.Current}/{r.Max}, reaplicado {value}";
                Log?.Invoke($"brilho ({reason}): {gdiName} {what} (nível {setting.Level}, teto {setting.Cap}){(ok ? "" : " — FALHOU")}");
            }
            return new BrightnessState(setting, r.Max);
        }
    }

    internal bool Apply(string gdiName, string devicePath, BrightnessSetting setting, uint max)
    {
        lock (gate)
        {
            setting = setting.Normalized();
            if (!string.IsNullOrEmpty(devicePath)) store.Set(devicePath, setting);
            var ok = device.Write(gdiName, BrightnessScale.ToMonitor(setting, max));
            Log?.Invoke($"brilho (escolhido): {gdiName} nível {setting.Level}, teto {setting.Cap} → {BrightnessScale.ToMonitor(setting, max)}/{max}{(ok ? "" : " — FALHOU")}");
            return ok;
        }
    }

    /// <summary>
    /// Re-applies saved levels, e.g. after waking from sleep, unlocking or reconnecting a
    /// monitor. Always writes (see <see cref="BrightnessScale.Reconcile"/>), so each run
    /// leaves a line in the log. Returns how many monitors with a saved level answered.
    /// </summary>
    internal int Enforce(IEnumerable<MonitorInfo> monitors, string reason = "telas mudaram")
    {
        var count = 0;
        foreach (var monitor in monitors)
        {
            bool saved;
            lock (gate) saved = !string.IsNullOrEmpty(monitor.DevicePath) && store.Get(monitor.DevicePath) is not null;
            if (saved && Load(monitor.GdiName, monitor.DevicePath, reason, force: true) is not null) count++;
        }
        return count;
    }
}

/// <summary>Monitor brightness and picture settings over DDC/CI (dxva2), found by GDI name such as DISPLAY1.</summary>
internal sealed class DdcBrightnessDevice : IBrightnessDevice, IPictureDevice
{
    // One command at a time on the slow serial bus, whichever service is asking.
    private static readonly object Bus = new();
    private const int Attempts = 3, PictureReadAttempts = 6;

    public BrightnessReading? Read(string gdiName) => Read(gdiName, PictureControl.Brightness, Attempts);
    public BrightnessReading? Read(string gdiName, PictureControl control) => Read(gdiName, control, PictureReadAttempts);
    public bool Write(string gdiName, uint value) => Write(gdiName, PictureControl.Brightness, value);

    private static BrightnessReading? Read(string gdiName, PictureControl control, int attempts) => WithMonitor(gdiName, handle =>
    {
        for (var i = 0; i < attempts; i++)
        {
            if (GetVCPFeatureAndVCPFeatureReply(handle, (byte)control, out _, out var current, out var max))
                return (BrightnessReading?)new BrightnessReading(current, max);
            Thread.Sleep(60);
        }
        return (BrightnessReading?)null;
    });

    public bool Write(string gdiName, PictureControl control, uint value) => WithMonitor(gdiName, handle =>
    {
        for (var i = 0; i < Attempts; i++)
        {
            if (SetVCPFeature(handle, (byte)control, value)) { Thread.Sleep(50); return true; }
            Thread.Sleep(60);
        }
        return false;
    });

    private static T? WithMonitor<T>(string gdiName, Func<IntPtr, T> action)
    {
        var device = @"\\.\" + gdiName;
        var monitor = IntPtr.Zero;
        MonitorEnum callback = (h, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(h, ref info) && string.Equals(info.Device, device, StringComparison.OrdinalIgnoreCase))
            { monitor = h; return false; }
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        if (monitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0) return default;
        var physical = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical)) return default;
        // A physical monitor handle may legitimately be 0.
        try { lock (Bus) return action(physical[0].Handle); }
        finally { DestroyPhysicalMonitors(count, physical); }
    }

    private delegate bool MonitorEnum(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnum callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}

/// <summary>
/// Window messages after which monitors may come back with their own brightness:
/// screens changed, the PC woke from sleep, a display was switched back on, or the
/// session was unlocked (the lock screen turns displays off on its own timer).
/// </summary>
internal static class BrightnessTriggers
{
    internal const int DisplayChange = 0x007E, PowerBroadcast = 0x0218, SessionChange = 0x02B1;
    private const int ResumeSuspend = 0x0007, ResumeAutomatic = 0x0012, PowerSettingChange = 0x8013;
    private const int ConsoleConnect = 0x1, SessionUnlock = 0x8;
    internal static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    /// <summary>
    /// Delays after a trigger at which the saved levels are sent again. The first is almost
    /// immediate: a woken monitor shows its own brightness until the level is re-sent; the
    /// later ones cover monitors that answer or reset late.
    /// </summary>
    internal static readonly TimeSpan[] Attempts = [TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    internal static string? Reason(int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == DisplayChange) return "telas mudaram";
        if (message == SessionChange)
            return (int)wParam.ToInt64() switch { SessionUnlock => "desbloqueou", ConsoleConnect => "sessão voltou", _ => null };
        if (message != PowerBroadcast) return null;
        var kind = (int)wParam.ToInt64();
        if (kind is ResumeSuspend or ResumeAutomatic) return "voltou da suspensão";
        if (kind != PowerSettingChange || lParam == IntPtr.Zero) return null;
        var setting = Marshal.PtrToStructure<PowerSetting>(lParam);
        // Data: 0 = display off, 1 = on, 2 = dimmed.
        return setting.Id == ConsoleDisplayState && setting.Length >= 4 && setting.Data == 1 ? "tela ligou" : null;
    }

    /// <summary>Subscribes the window to display on/off and session lock notifications.</summary>
    internal static IntPtr Register(IntPtr window)
    {
        var id = ConsoleDisplayState;
        var sessionOk = WTSRegisterSessionNotification(window, 0);
        var sessionError = sessionOk ? 0 : Marshal.GetLastWin32Error();
        var registration = RegisterPowerSettingNotification(window, ref id, 0);
        if (!sessionOk) BrightnessService.Log?.Invoke($"brilho: aviso de desbloqueio indisponível (erro {sessionError})");
        if (registration == IntPtr.Zero) BrightnessService.Log?.Invoke($"brilho: aviso de tela ligada indisponível (erro {Marshal.GetLastWin32Error()})");
        return registration;
    }

    internal static void Unregister(IntPtr window, IntPtr registration)
    {
        if (registration != IntPtr.Zero) UnregisterPowerSettingNotification(registration);
        if (window != IntPtr.Zero) WTSUnRegisterSessionNotification(window);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PowerSetting
    {
        public Guid Id;
        public uint Length;
        public uint Data;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
    [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr registration);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(IntPtr window, int flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}
