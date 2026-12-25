using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ControleTelas;

/// <summary>A monitor's resolution (unrotated) and refresh rate, as last saved in Windows.</summary>
internal sealed record SavedMode(uint Width, uint Height, uint Numerator, uint Denominator, string Name = "")
{
    internal double Hertz => Denominator == 0 ? 0 : (double)Numerator / Denominator;
    internal bool Matches(VideoMode mode) => mode.Width == Width && mode.Height == Height &&
        DisplayPreferences.SameRate(mode, new VideoMode(Width, Height, Numerator, Denominator));
    internal static SavedMode From(VideoMode mode, string name) => new(mode.Width, mode.Height, mode.Numerator, mode.Denominator, name);
    internal string Label => $"{Width}×{Height} @ {Hertz:0.##} Hz";
}

/// <summary>One active screen: <see cref="Identity"/> names the physical monitor, <see cref="PathKey"/> the output it is on now.</summary>
internal sealed record ModeObservation(string Identity, string PathKey, string Name, VideoMode Mode);

internal sealed record ModePlan(IReadOnlyList<(ModeObservation Monitor, SavedMode Target)> Restore,
    IReadOnlyList<(string Identity, SavedMode Mode)> Learn);

/// <summary>
/// Names a monitor without the output it is plugged into: the PnP id from the EDID
/// (manufacturer + product, e.g. ABC1234) and, when the EDID has one, its serial number.
/// Windows' own display database is keyed by connection, so the same monitor on another
/// port, or next to a different main monitor, starts over at the driver's default mode.
/// </summary>
internal static class MonitorIdentity
{
    // \\?\DISPLAY#ABC1234#5&2f1d0c9a&0&UID4096#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
    private static string[]? Parts(string devicePath)
    {
        var parts = devicePath.Split('#');
        return parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[1]) && !string.IsNullOrWhiteSpace(parts[2]) ? parts : null;
    }

    internal static string? HardwareId(string devicePath) => Parts(devicePath)?[1].ToUpperInvariant();

    /// <summary>Device instance under HKLM\SYSTEM\CurrentControlSet\Enum, e.g. DISPLAY\ABC1234\5&amp;2f1d0c9a&amp;0&amp;UID4096.</summary>
    internal static string? InstancePath(string devicePath)
    {
        if (Parts(devicePath) is not { } parts) return null;
        var bus = parts[0][(parts[0].LastIndexOf('\\') + 1)..];
        return string.IsNullOrWhiteSpace(bus) ? null : $@"{bus}\{parts[1]}\{parts[2]}";
    }

    /// <summary>The serial-number text descriptor (tag 0xFF) or, failing that, the numeric serial of an EDID.</summary>
    internal static string? Serial(byte[]? edid)
    {
        if (edid is null || edid.Length < 128) return null;
        for (var offset = 54; offset <= 108; offset += 18)
        {
            if (edid[offset] != 0 || edid[offset + 1] != 0 || edid[offset + 3] != 0xFF) continue;
            var text = Encoding.ASCII.GetString(edid, offset + 5, 13).Split('\n')[0].Trim();
            if (text.Length > 0 && text.All(c => c is >= ' ' and < (char)0x7F)) return text;
        }
        var number = BitConverter.ToUInt32(edid, 12);
        return number == 0 ? null : number.ToString(CultureInfo.InvariantCulture);
    }

    internal static string? Key(string devicePath, Func<string, byte[]?> readEdid)
    {
        if (HardwareId(devicePath) is not { } id) return null;
        var serial = InstancePath(devicePath) is { } instance ? Serial(readEdid(instance)) : null;
        return serial is null ? id : $"{id}/{serial}";
    }

    internal static byte[]? ReadEdid(string instance)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}\Device Parameters");
            return key?.GetValue("EDID") as byte[];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }
}

/// <summary>The on/off switch and the last saved mode of each monitor, in modos-por-monitor.json.</summary>
internal sealed class ModeMemoryStore(string file)
{
    private sealed class Contents
    {
        public bool Enabled { get; set; } = true;
        public Dictionary<string, SavedMode> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private Contents? data;
    internal static string DefaultPath => Path.Combine(SnapshotStore.DataDirectory, "modos-por-monitor.json");
    private Contents Data => data ??= LoadFile();

    internal bool Enabled
    {
        get => Data.Enabled;
        set { if (Data.Enabled == value) return; Data.Enabled = value; Save(); }
    }

    internal IReadOnlyDictionary<string, SavedMode> Monitors => Data.Monitors;

    /// <summary>Saves the mode. False when it was already saved; <paramref name="previous"/> is null for a new monitor.</summary>
    internal bool Remember(string identity, SavedMode mode, out SavedMode? previous)
    {
        previous = Data.Monitors.GetValueOrDefault(identity);
        if (previous == mode) return false;
        Data.Monitors[identity] = mode;
        Save();
        return true;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
    }

    private Contents LoadFile()
    {
        var result = new Contents();
        try
        {
            if (!File.Exists(file)) return result;
            var saved = JsonSerializer.Deserialize<Contents>(File.ReadAllText(file));
            if (saved is null) return result;
            result.Enabled = saved.Enabled;
            foreach (var (key, mode) in saved.Monitors ?? [])
                if (!string.IsNullOrWhiteSpace(key) && mode is { Width: > 0, Height: > 0, Numerator: > 0, Denominator: > 0 })
                    result.Monitors[key] = mode;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return result;
    }
}

/// <summary>
/// Keeps each monitor's resolution and refresh rate across ports and screen combinations.
/// While a monitor stays connected, whatever mode is saved for it in Windows (from this
/// app, Windows Settings or the driver panel) is remembered. When it appears again on a
/// connection Windows does not know, it comes back in the driver's default mode; the
/// remembered mode is then applied and saved for that combination too.
/// </summary>
internal sealed class ModeMemory(ModeMemoryStore store, Func<ModeObservation[]> observe, Action<IReadOnlyList<(ModeObservation Monitor, SavedMode Target)>, string> restore)
{
    private static ModeMemory? shared;
    internal static ModeMemory Shared
    {
        get => shared ??= new ModeMemory(new ModeMemoryStore(ModeMemoryStore.DefaultPath), Observe, Restore);
        set => shared = value;
    }

    /// <summary>Diagnostics sink; the host app points it at its log.</summary>
    internal static Action<string>? Log { get; set; }

    private readonly object gate = new();
    // Monitors seen at the previous check and their saved mode then; null before the first check.
    private Dictionary<string, VideoMode>? previous;

    internal bool Enabled
    {
        get { lock (gate) return store.Enabled; }
        set { lock (gate) store.Enabled = value; }
    }

    /// <summary>
    /// Learns modes the user changed and returns the monitors that just appeared in a mode
    /// other than their remembered one. Two monitors with the same identity (identical
    /// models without a serial number) are ambiguous and left alone.
    /// </summary>
    internal static ModePlan Decide(IReadOnlyDictionary<string, VideoMode>? previous, IReadOnlyList<ModeObservation> current,
        IReadOnlyDictionary<string, SavedMode> saved, bool enabled)
    {
        var restore = new List<(ModeObservation, SavedMode)>();
        var learn = new List<(string, SavedMode)>();
        var unique = current.GroupBy(m => m.Identity, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).Select(g => g.Single());
        foreach (var monitor in unique)
        {
            VideoMode? before = null;
            var appeared = previous is null || !previous.TryGetValue(monitor.Identity, out before);
            if (!saved.TryGetValue(monitor.Identity, out var target))
                learn.Add((monitor.Identity, SavedMode.From(monitor.Mode, monitor.Name)));
            else if (appeared)
            {
                if (enabled && !target.Matches(monitor.Mode)) restore.Add((monitor, target));
            }
            else if (before is not null && !SameMode(before, monitor.Mode))
                learn.Add((monitor.Identity, SavedMode.From(monitor.Mode, monitor.Name)));
        }
        return new(restore, learn);
    }

    private static bool SameMode(VideoMode a, VideoMode b) => a.Width == b.Width && a.Height == b.Height && DisplayPreferences.SameRate(a, b);

    internal void Check(string reason)
    {
        lock (gate)
        {
            var observed = observe();
            var plan = Decide(previous, observed, store.Monitors, store.Enabled);
            foreach (var (identity, mode) in plan.Learn)
                if (store.Remember(identity, mode, out var old))
                    Log?.Invoke($"modo ({reason}): {mode.Name} [{identity}] " + (old is null ? $"registrado em {mode.Label}" : $"{old.Label} → {mode.Label}"));
            previous = observed.GroupBy(m => m.Identity, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Mode, StringComparer.OrdinalIgnoreCase);
            if (plan.Restore.Count > 0) restore(plan.Restore, reason);
        }
    }

    /// <summary>Active screens with the mode Windows saved for this combination of screens.</summary>
    internal static ModeObservation[] Observe()
    {
        DisplaySnapshot snapshot;
        try { snapshot = DisplayService.Query(NativeDisplay.DatabaseCurrent); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { snapshot = DisplayService.Query(); }
        var result = new List<ModeObservation>();
        foreach (var path in snapshot.Paths.Where(p => (p.Flags & 1) != 0))
        {
            try
            {
                var name = DisplayService.GetName(snapshot, path);
                if (MonitorIdentity.Key(name.DevicePath, MonitorIdentity.ReadEdid) is not { } identity) continue;
                result.Add(new(identity, path.Key, string.IsNullOrWhiteSpace(name.FriendlyName) ? "Monitor" : name.FriendlyName,
                    DisplayPreferences.CurrentMode(snapshot, path)));
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { Log?.Invoke($"modo: tela {path.Key} ignorada — {ex.Message}"); }
        }
        return result.ToArray();
    }

    /// <summary>
    /// Changes one screen's resolution and moves its neighbours so the layout keeps the same
    /// arrangement: screens beyond it shift by the change in size, and a screen left of or
    /// above the main one keeps the edge that touches the rest of the desktop.
    /// </summary>
    internal static void Resize(IReadOnlyList<MonitorAdjustment> edits, MonitorAdjustment changed, VideoMode mode)
    {
        var x = changed.X; var y = changed.Y;
        var width = (int)changed.DesktopWidth; var height = (int)changed.DesktopHeight;
        changed.Mode = mode;
        var dw = (int)changed.DesktopWidth - width; var dh = (int)changed.DesktopHeight - height;
        var primary = edits.Single(e => e.Primary);
        var left = !changed.Primary && x + width <= primary.X;
        var above = !changed.Primary && y + height <= primary.Y;
        foreach (var other in edits.Where(e => e != changed))
        {
            if (left) { if (other.X + (int)other.DesktopWidth <= x) other.X -= dw; }
            else if (other.X >= x + width) other.X += dw;
            if (above) { if (other.Y + (int)other.DesktopHeight <= y) other.Y -= dh; }
            else if (other.Y >= y + height) other.Y += dh;
        }
        if (left) changed.X -= dw;
        if (above) changed.Y -= dh;
    }

    /// <summary>Applies remembered modes, saved in the Windows display database like any other change.</summary>
    internal static void Restore(IReadOnlyList<(ModeObservation Monitor, SavedMode Target)> items, string reason)
    {
        try
        {
            if (Plan(items, reason) is not { } plan) return;
            DisplayService.Apply(plan.Snapshot);
            Log?.Invoke($"modo ({reason}): reaplicado {string.Join("; ", plan.Changes)}");
        }
        catch (Exception ex) { Log?.Invoke($"modo ({reason}): não foi possível reaplicar — {ex.Message}"); }
    }

    /// <summary>The layout that puts the remembered modes back, or null when nothing can or needs to change.</summary>
    internal static (DisplaySnapshot Snapshot, IReadOnlyList<string> Changes)? Plan(IReadOnlyList<(ModeObservation Monitor, SavedMode Target)> items, string reason)
    {
        var live = SettingsSession.Read();
        var edits = live.Monitors;
        var changed = new List<string>();
        foreach (var (monitor, target) in items)
        {
            var edit = edits.FirstOrDefault(e => e.Monitor.Key == monitor.PathKey);
            var mode = edit?.Modes.FirstOrDefault(target.Matches);
            if (edit is null || mode is null)
            {
                Log?.Invoke($"modo ({reason}): {monitor.Name} voltou em {SavedMode.From(monitor.Mode, "").Label}; {target.Label} não está disponível nesta conexão");
                continue;
            }
            if (target.Matches(edit.Mode)) continue;
            var from = SavedMode.From(edit.Mode, "").Label;
            Resize(edits, edit, mode);
            changed.Add($"{monitor.Name} {from} → {target.Label}");
        }
        if (changed.Count == 0) return null;
        return (DisplayPreferences.Build(live.Snapshot, edits).Snapshot, changed);
    }
}
