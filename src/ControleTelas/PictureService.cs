using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ControleTelas;

/// <summary>Picture settings a monitor accepts from the PC; each value is its DDC/CI (VCP) code.</summary>
internal enum PictureControl : byte { Brightness = 0x10, Contrast = 0x12, Red = 0x16, Green = 0x18, Blue = 0x1A }

internal interface IPictureDevice
{
    BrightnessReading? Read(string gdiName, PictureControl control);
    bool Write(string gdiName, PictureControl control, uint value);
}

/// <summary>One setting as shown in the menu: 0–100, over the monitor's own range (and, for brightness, the ceiling chosen in the list).</summary>
internal sealed record PictureLevel(int Level, uint Max, int Cap = 100);

/// <summary>Picture profiles saved by the user, per monitor, in perfis-de-imagem.json.</summary>
internal sealed class PictureProfileStore(string file)
{
    internal static readonly string[] Names = ["Jogo", "Leitura", "Noite"];
    internal static string DefaultPath => Path.Combine(SnapshotStore.DataDirectory, "perfis-de-imagem.json");

    // Monitor identity → profile name → setting → 0–100.
    private Dictionary<string, Dictionary<string, Dictionary<PictureControl, int>>>? data;
    private Dictionary<string, Dictionary<string, Dictionary<PictureControl, int>>> Data => data ??= LoadFile();

    internal IReadOnlyDictionary<PictureControl, int>? Get(string monitor, string name) =>
        Data.GetValueOrDefault(monitor)?.GetValueOrDefault(name);

    internal void Set(string monitor, string name, IReadOnlyDictionary<PictureControl, int> levels)
    {
        if (!Data.TryGetValue(monitor, out var profiles)) Data[monitor] = profiles = new();
        profiles[name] = Clamp(levels);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
    }

    private static Dictionary<PictureControl, int> Clamp(IEnumerable<KeyValuePair<PictureControl, int>> levels) =>
        levels.Where(p => Enum.IsDefined(p.Key)).ToDictionary(p => p.Key, p => Math.Clamp(p.Value, 0, 100));

    private Dictionary<string, Dictionary<string, Dictionary<PictureControl, int>>> LoadFile()
    {
        var result = new Dictionary<string, Dictionary<string, Dictionary<PictureControl, int>>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(file)) return result;
            var saved = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<PictureControl, int>>>>(File.ReadAllText(file));
            foreach (var (monitor, profiles) in saved ?? [])
                if (profiles is not null)
                    result[monitor] = profiles.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => Clamp(p.Value));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return result;
    }
}

/// <summary>
/// Reads and writes the picture settings of a monitor. Brightness goes through
/// <see cref="BrightnessService"/>, so its saved level and ceiling stay the reference;
/// the others are kept by the monitor itself and are never re-applied on their own.
/// </summary>
internal sealed class PictureService(IPictureDevice device, BrightnessService brightness, PictureProfileStore profiles, Func<string, byte[]?> readEdid)
{
    private static PictureService? shared;
    internal static PictureService Shared
    {
        get => shared ??= new PictureService(new DdcBrightnessDevice(), BrightnessService.Shared, new PictureProfileStore(PictureProfileStore.DefaultPath), MonitorIdentity.ReadEdid);
        set => shared = value;
    }

    /// <summary>The settings this monitor answers; empty when it does not talk DDC/CI.</summary>
    internal IReadOnlyDictionary<PictureControl, PictureLevel> Load(MonitorInfo monitor)
    {
        var result = new Dictionary<PictureControl, PictureLevel>();
        ReadInto(PictureControl.Brightness);
        ReadInto(PictureControl.Contrast);
        if (result.Count == 0) { ReadInto(PictureControl.Brightness); ReadInto(PictureControl.Contrast); }
        if (result.Count == 0) return result; // silent monitor: do not wait for the rest
        ReadInto(PictureControl.Red); ReadInto(PictureControl.Green); ReadInto(PictureControl.Blue);
        // Some monitors skip several answers in a row. One that talks at all has these two: ask again.
        for (var i = 0; i < 3; i++) { ReadInto(PictureControl.Brightness); ReadInto(PictureControl.Contrast); }
        return result;

        void ReadInto(PictureControl control)
        {
            if (result.ContainsKey(control)) return;
            if (control == PictureControl.Brightness)
            {
                if (brightness.Load(monitor.GdiName, monitor.DevicePath, "menu") is { } light)
                    result[control] = new(light.Setting.Level, light.Max, light.Setting.Cap);
            }
            else if (device.Read(monitor.GdiName, control) is { Max: > 0 } reading)
                result[control] = new(BrightnessScale.FromMonitor(reading.Current, 100, reading.Max), reading.Max);
        }
    }

    internal bool Apply(MonitorInfo monitor, PictureControl control, PictureLevel level)
    {
        var setting = new BrightnessSetting(level.Level, level.Cap);
        if (control == PictureControl.Brightness) return brightness.Apply(monitor.GdiName, monitor.DevicePath, setting, level.Max);
        var value = BrightnessScale.ToMonitor(setting, level.Max);
        var ok = device.Write(monitor.GdiName, control, value);
        BrightnessService.Log?.Invoke($"imagem ({control}): {monitor.GdiName} → {value}/{level.Max}{(ok ? "" : " — FALHOU")}");
        return ok;
    }

    internal IReadOnlyDictionary<PictureControl, int>? Profile(MonitorInfo monitor, string name) => profiles.Get(Identity(monitor), name);
    internal void SaveProfile(MonitorInfo monitor, string name, IReadOnlyDictionary<PictureControl, int> levels) => profiles.Set(Identity(monitor), name, levels);

    // Without the port, so the profiles follow the monitor to another output.
    private string Identity(MonitorInfo monitor) => MonitorIdentity.Key(monitor.DevicePath, readEdid) ?? monitor.DevicePath;
}

/// <summary>
/// The settings of one monitor while its menu is open. Choices are sent one at a time in
/// the background, and a drag only sends the latest value. Use from a single (UI) thread.
/// </summary>
internal sealed class PictureSession(MonitorInfo monitor, PictureService service)
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(80);
    private readonly Dictionary<PictureControl, PictureLevel> written = new();
    private readonly Dictionary<PictureControl, int> chosen = new();
    private Dictionary<PictureControl, int> opened = new();
    private readonly HashSet<PictureControl> pending = new();
    private Task? sending;

    /// <summary>Raised after each write: true when the monitor accepted it.</summary>
    internal event Action<bool>? Sent;
    internal IReadOnlyDictionary<PictureControl, int> Levels => chosen;
    /// <summary>The values found when the menu opened, for Undo.</summary>
    internal IReadOnlyDictionary<PictureControl, int> Opened => opened;

    internal async Task LoadAsync()
    {
        foreach (var (control, level) in await Task.Run(() => service.Load(monitor)))
        {
            written[control] = level;
            chosen[control] = level.Level;
        }
        opened = new(chosen);
    }

    /// <summary>
    /// Reads the monitor again, e.g. after HDR changed its picture mode. Returns the settings
    /// whose value is not the one shown; what the user moved meanwhile is left alone.
    /// </summary>
    internal async Task<IReadOnlyDictionary<PictureControl, int>> ReloadAsync()
    {
        var before = new Dictionary<PictureControl, int>(chosen);
        var changed = new Dictionary<PictureControl, int>();
        foreach (var (control, level) in await Task.Run(() => service.Load(monitor)))
        {
            if (sending is not null || !before.TryGetValue(control, out var shown) || chosen[control] != shown) continue;
            written[control] = level;
            chosen[control] = level.Level;
            if (level.Level != shown) changed[control] = level.Level;
        }
        return changed;
    }

    internal void Set(PictureControl control, int level)
    {
        if (!written.ContainsKey(control)) return;
        chosen[control] = Math.Clamp(level, 0, 100);
        pending.Add(control);
        sending ??= SendAsync();
    }

    internal Task FlushAsync() => sending ?? Task.CompletedTask;

    private async Task SendAsync()
    {
        try
        {
            while (pending.Count > 0)
            {
                await Task.Delay(Pause);
                var control = pending.Min();
                pending.Remove(control);
                var next = written[control] with { Level = chosen[control] };
                if (next == written[control]) continue;
                bool ok;
                try { ok = await Task.Run(() => service.Apply(monitor, control, next)); }
                catch (Exception ex)
                {
                    BrightnessService.Log?.Invoke($"imagem ({control}): {ex.Message}");
                    ok = false;
                }
                if (ok) written[control] = next;
                Sent?.Invoke(ok);
            }
        }
        finally { sending = null; }
    }

    internal IReadOnlyDictionary<PictureControl, int>? Profile(string name) => service.Profile(monitor, name);
    internal void SaveProfile(string name) => service.SaveProfile(monitor, name, chosen);
}
