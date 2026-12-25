using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ControleTelas;

internal sealed record MonitorInfo(string Key, string DevicePath, string Name, string GdiName,
    uint Width, uint Height, int X, int Y, double Hertz, bool Primary, string Output = "");

internal sealed class DisplaySnapshot
{
    public DisplayPath[] Paths { get; init; } = [];
    public DisplayMode[] Modes { get; init; } = [];
    public Dictionary<string, string> Identities { get; init; } = new();
    public uint AwarenessFlags { get; init; }
    public MonitorInfo[] Monitors { get; init; } = [];
    public Dictionary<string, bool> HdrStates { get; init; } = new();
    public bool AllowDriverChanges { get; init; }
    // Catalog only: the screen the user keeps as primary. It survives while that
    // screen is disabled, so reactivating it restores it as the desktop origin.
    public string? PreferredPrimary { get; init; }
    // Metadata belongs to this driver read only; never persist or reuse it across queries.
    internal Dictionary<string, TargetName> TargetNames { get; init; } = new();
}

internal static class DisplayService
{
    internal static DisplaySnapshot Query(uint flags = NativeDisplay.ActiveOnly)
    {
        // Preserve physical/virtual refresh information on Windows 11 without
        // opting into the unrelated packed virtual-mode indices.
        var awareness = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? NativeDisplay.SetRefreshAware : 0u;
        if (awareness != 0) flags |= NativeDisplay.QueryRefreshAware;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            Check(NativeDisplay.GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount), "Enumerar telas");
            var paths = new DisplayPath[pathCount];
            var modes = new DisplayMode[modeCount];
            var error = (flags & NativeDisplay.DatabaseCurrent) != 0
                ? NativeDisplay.QueryDisplayConfigDatabase(flags, ref pathCount, paths, ref modeCount, modes, out _)
                : NativeDisplay.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (error == 122) continue; // A display changed between size and query.
            Check(error, "Ler configuração das telas");
            Array.Resize(ref paths, (int)pathCount);
            Array.Resize(ref modes, (int)modeCount);
            var names = paths.Where(p => p.Target.Available != 0 || (p.Flags & 1) != 0)
                .DistinctBy(p => p.Key).ToDictionary(p => p.Key, GetName);
            return new DisplaySnapshot { Paths = paths, Modes = modes, AwarenessFlags = awareness,
                TargetNames = names, Identities = names.ToDictionary(p => p.Key, p => p.Value.DevicePath) };
        }
        throw new InvalidOperationException("As telas estão mudando de configuração. Aguarde e tente atualizar.");
    }

    internal static TargetName GetName(DisplayPath path)
    {
        var name = new TargetName { Header = new DeviceHeader { Type = 2,
            Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = path.Target.Adapter, Id = path.Target.Id } };
        Check(NativeDisplay.GetTargetName(ref name), "Identificar monitor");
        return name;
    }

    internal static TargetName GetName(DisplaySnapshot snapshot, DisplayPath path) =>
        snapshot.TargetNames.TryGetValue(path.Key, out var name) ? name : GetName(path);

    internal static MonitorInfo[] Describe(DisplaySnapshot snapshot) => snapshot.Paths.Select(path =>
    {
        var target = GetName(snapshot, path);
        var source = new SourceName { Header = new DeviceHeader { Type = 1,
            Size = (uint)Marshal.SizeOf<SourceName>(), Adapter = path.Source.Adapter, Id = path.Source.Id } };
        Check(NativeDisplay.GetSourceName(ref source), "Identificar saída de vídeo");
        var mode = SourceMode(snapshot, path);
        var hz = RefreshRate(snapshot, path);
        return new MonitorInfo(path.Key, target.DevicePath,
            string.IsNullOrWhiteSpace(target.FriendlyName) ? "Monitor" : target.FriendlyName,
            source.GdiName.Replace(@"\\.\", ""), mode.Width, mode.Height, mode.X, mode.Y, hz,
            mode.X == 0 && mode.Y == 0, OutputName(target));
    }).ToArray();

    internal static MonitorInfo[] DescribeSaved(DisplaySnapshot snapshot) => snapshot.Paths.Select(path =>
    {
        try { return Describe(new DisplaySnapshot { Paths = [path], Modes = snapshot.Modes, TargetNames = snapshot.TargetNames }).Single(); }
        catch (Win32Exception)
        {
            var mode = SourceMode(snapshot, path);
            var name = "Monitor";
            try { name = GetName(snapshot, path).FriendlyName; } catch (Win32Exception) { }
            return new MonitorInfo(path.Key, snapshot.Identities.GetValueOrDefault(path.Key, ""), name,
                $"Tela {path.Target.Id}", mode.Width, mode.Height, mode.X, mode.Y, RefreshRate(snapshot, path), false);
        }
    }).ToArray();

    internal static DisplaySnapshot WithDescriptions(DisplaySnapshot snapshot, MonitorInfo[] monitors) =>
        new() { Paths = snapshot.Paths, Modes = snapshot.Modes, Identities = snapshot.Identities,
            AwarenessFlags = snapshot.AwarenessFlags, Monitors = monitors, HdrStates = snapshot.HdrStates,
            AllowDriverChanges = snapshot.AllowDriverChanges, TargetNames = snapshot.TargetNames, PreferredPrimary = snapshot.PreferredPrimary };

    internal static string OutputName(TargetName target)
    {
        var kind = target.Technology switch
        {
            0 => "VGA", 4 => "DVI", 5 => "HDMI", 6 => "LVDS", 10 => "DisplayPort", 11 => "eDP",
            15 => "Miracast", 16 => "Saída indireta", 0x80000000 => "Tela interna", _ => "Saída de vídeo"
        };
        return target.Connector == 0 ? kind : $"{kind} {target.Connector}";
    }

    internal static DisplaySnapshot Discover(DisplaySnapshot? known, DisplaySnapshot current, DisplaySnapshot connected)
    {
        var catalog = MonitorCatalog.Remember(known, current, Describe(current));
        // Output identifiers can change after a GPU restart. Avoid showing the
        // same physical monitor twice when its device path is still identical.
        var obsolete = catalog.Paths.Where(path => connected.Identities.Any(pair => pair.Key != path.Key &&
            !string.IsNullOrEmpty(pair.Value) && catalog.Identities.TryGetValue(path.Key, out var old) &&
            string.Equals(old, pair.Value, StringComparison.OrdinalIgnoreCase))).Select(p => p.Key).ToHashSet();
        if (obsolete.Count != 0)
            catalog = new DisplaySnapshot { Paths = catalog.Paths.Where(p => !obsolete.Contains(p.Key)).ToArray(), Modes = catalog.Modes,
                Identities = catalog.Identities.Where(p => !obsolete.Contains(p.Key)).ToDictionary(),
                Monitors = catalog.Monitors.Where(m => !obsolete.Contains(m.Key)).ToArray(), AwarenessFlags = catalog.AwarenessFlags,
                HdrStates = catalog.HdrStates.Where(p => !obsolete.Contains(p.Key)).ToDictionary(),
                PreferredPrimary = catalog.PreferredPrimary is { } primary && !obsolete.Contains(primary) ? primary : null };
        foreach (var group in connected.Paths.Where(p => p.Target.Available != 0).GroupBy(p => p.Key))
        {
            if (catalog.Identities.TryGetValue(group.Key, out var savedIdentity) &&
                connected.Identities.TryGetValue(group.Key, out var identity) &&
                string.Equals(savedIdentity, identity, StringComparison.OrdinalIgnoreCase)) continue;
            var route = group.FirstOrDefault(path => !current.Paths.Any(active =>
                active.Source.Adapter.Equals(path.Source.Adapter) && active.Source.Id == path.Source.Id));
            if (route.Target.Available == 0) route = group.First();
            var name = GetName(connected, route);
            var preferred = new PreferredMode { Header = new DeviceHeader { Type = 3, Size = (uint)Marshal.SizeOf<PreferredMode>(),
                Adapter = route.Target.Adapter, Id = route.Target.Id } };
            Check(NativeDisplay.GetPreferredMode(ref preferred), "Consultar modo da saída de vídeo desativada");
            var right = catalog.Paths.Select(p => SourceMode(catalog, p)).Select(m => m.X + (int)m.Width).DefaultIfEmpty(0).Max();
            var source = new DisplayMode { Type = 1, Adapter = route.Source.Adapter, Id = route.Source.Id,
                Width = preferred.Width, Height = preferred.Height, PixelFormat = 4, X = right, Y = 0 };
            var target = new DisplayMode { Type = 2, Adapter = route.Target.Adapter, Id = route.Target.Id,
                Raw0 = preferred.Raw0, Raw1 = preferred.Raw1, Raw2 = preferred.Raw2,
                Raw3 = preferred.Raw3, Raw4 = preferred.Raw4, Raw5 = preferred.Raw5 };
            route.Source.ModeIndex = 0; route.Target.ModeIndex = 1;
            route.Target.Rotation = 1; route.Target.Scaling = 1;
            route.Target.Refresh = target.VerticalSync;
            route.Target.ScanLineOrdering = (uint)(target.Raw5 >> 32);
            route.Flags = 1;
            var inactive = new DisplaySnapshot { Paths = [route], Modes = [source, target],
                Identities = new() { [route.Key] = name.DevicePath }, TargetNames = new() { [route.Key] = name },
                AwarenessFlags = current.AwarenessFlags };
            catalog = MonitorCatalog.Remember(catalog, inactive, DescribeSaved(inactive));
        }
        return catalog;
    }

    internal static double RefreshRate(DisplaySnapshot snapshot, DisplayPath path)
    {
        // The path rate can be a virtual desktop rate. Show the physical signal
        // timing, as in Advanced display, rather than a legacy or virtual 60 Hz.
        if (path.Target.ModeIndex < snapshot.Modes.Length)
        {
            var mode = snapshot.Modes[path.Target.ModeIndex];
            if (mode.Type == 2 && mode.Id == path.Target.Id && mode.Adapter.Equals(path.Target.Adapter) &&
                mode.VerticalSync.Numerator > 0 && mode.VerticalSync.Denominator > 0)
                return (double)mode.VerticalSync.Numerator / mode.VerticalSync.Denominator;
        }
        return path.Target.Refresh.Denominator == 0 ? 0 :
            (double)path.Target.Refresh.Numerator / path.Target.Refresh.Denominator;
    }

    /// <summary>
    /// Windows gives each display adapter a new id when the PC restarts or the driver reloads, so a
    /// layout saved before that points at outputs that no longer exist. The device path of a screen
    /// (model and output) does survive: use it to find the adapter's current id and rewrite the layout.
    /// Returns the same layout when nothing changed or when the match is not certain.
    /// </summary>
    internal static DisplaySnapshot Relink(DisplaySnapshot saved, DisplaySnapshot connected)
    {
        var adapters = new Dictionary<Luid, Luid>();
        foreach (var path in saved.Paths)
        {
            if (!saved.Identities.TryGetValue(path.Key, out var identity) || string.IsNullOrEmpty(identity)) continue;
            var live = connected.Paths.FirstOrDefault(p => p.Target.Available != 0 && p.Target.Id == path.Target.Id &&
                connected.Identities.TryGetValue(p.Key, out var other) && string.Equals(identity, other, StringComparison.OrdinalIgnoreCase));
            if (live.Target.Available == 0) continue;
            if (adapters.TryGetValue(path.Target.Adapter, out var found) && !found.Equals(live.Target.Adapter)) return saved;
            adapters[path.Target.Adapter] = live.Target.Adapter;
        }
        if (adapters.All(p => p.Key.Equals(p.Value)) || adapters.Values.Distinct().Count() != adapters.Count) return saved;
        Luid Current(Luid adapter) => adapters.GetValueOrDefault(adapter, adapter);
        var paths = (DisplayPath[])saved.Paths.Clone();
        var modes = (DisplayMode[])saved.Modes.Clone();
        var keys = new Dictionary<string, string>();
        for (var i = 0; i < paths.Length; i++)
        {
            var old = paths[i].Key;
            paths[i].Source.Adapter = Current(paths[i].Source.Adapter);
            paths[i].Target.Adapter = Current(paths[i].Target.Adapter);
            keys[old] = paths[i].Key;
        }
        for (var i = 0; i < modes.Length; i++) modes[i].Adapter = Current(modes[i].Adapter);
        string Key(string key) => keys.GetValueOrDefault(key, key);
        return new DisplaySnapshot { Paths = paths, Modes = modes, AwarenessFlags = saved.AwarenessFlags, AllowDriverChanges = saved.AllowDriverChanges,
            Identities = saved.Identities.Where(p => keys.ContainsKey(p.Key)).ToDictionary(p => Key(p.Key), p => p.Value),
            HdrStates = saved.HdrStates.Where(p => keys.ContainsKey(p.Key)).ToDictionary(p => Key(p.Key), p => p.Value),
            Monitors = saved.Monitors.Select(m => m with { Key = Key(m.Key) }).ToArray(),
            PreferredPrimary = saved.PreferredPrimary is { } primary ? Key(primary) : null };
    }

    // Restore saved monitor positions, retaining newer signal timings for screens
    // which remained active (e.g. the user changed the gaming monitor to 240 Hz).
    // Rollback snapshots deliberately do NOT pass through this merge.
    internal static DisplaySnapshot PrepareRestore(DisplaySnapshot saved, DisplaySnapshot current)
    {
        var paths = (DisplayPath[])saved.Paths.Clone();
        var modes = (DisplayMode[])saved.Modes.Clone();
        for (var i = 0; i < paths.Length; i++)
        {
            var oldPath = paths[i];
            var live = current.Paths.FirstOrDefault(p => p.Key == oldPath.Key);
            if (live.Flags == 0 || !saved.Identities.TryGetValue(oldPath.Key, out var identity) ||
                !current.Identities.TryGetValue(oldPath.Key, out var liveIdentity) ||
                !string.Equals(identity, liveIdentity, StringComparison.OrdinalIgnoreCase)) continue;
            var savedSource = SourceMode(saved, oldPath);
            var liveSource = SourceMode(current, live);
            if (savedSource.Width != liveSource.Width || savedSource.Height != liveSource.Height ||
                oldPath.Target.Rotation != live.Target.Rotation) continue;
            if (oldPath.Target.ModeIndex >= modes.Length || live.Target.ModeIndex >= current.Modes.Length) continue;
            var target = current.Modes[live.Target.ModeIndex];
            if (target.Type != 2 || target.Id != oldPath.Target.Id || !target.Adapter.Equals(oldPath.Target.Adapter)) continue;
            modes[oldPath.Target.ModeIndex] = target;
            paths[i].Target.Refresh = live.Target.Refresh;
            paths[i].Target.ScanLineOrdering = live.Target.ScanLineOrdering;
            paths[i].Flags = (paths[i].Flags & ~0x10u) | (live.Flags & 0x10u);
        }
        return new DisplaySnapshot { Paths = paths, Modes = modes, Identities = new(saved.Identities),
            AwarenessFlags = saved.AwarenessFlags | current.AwarenessFlags,
            HdrStates = saved.HdrStates.Concat(current.HdrStates).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value) };
    }

    internal static DisplayMode SourceMode(DisplaySnapshot snapshot, DisplayPath path)
    {
        if (path.Source.ModeIndex >= snapshot.Modes.Length)
            throw new InvalidOperationException("O driver não informou o modo de uma tela ativa.");
        var mode = snapshot.Modes[path.Source.ModeIndex];
        if (mode.Type != 1 || mode.Id != path.Source.Id || !mode.Adapter.Equals(path.Source.Adapter))
            throw new InvalidOperationException("O driver retornou uma configuração de tela inconsistente.");
        return mode;
    }

    // Keep exact timing/rotation and compact referenced modes. No driver-selected changes.
    // `primary`, when kept, becomes the desktop origin; otherwise the current origin stays.
    internal static DisplaySnapshot Keep(DisplaySnapshot original, ISet<string> keys, string? primary = null)
    {
        if (keys.Count == 0) throw new InvalidOperationException("Mantenha pelo menos uma tela ativa.");
        if (keys.Any(key => !original.Paths.Any(p => p.Key == key)))
            throw new InvalidOperationException("Uma tela selecionada não está mais ativa. Atualize a lista.");
        var paths = original.Paths.Where(p => keys.Contains(p.Key)).ToArray();
        var sourceModes = paths.Select(p => SourceMode(original, p)).ToArray();
        var origin = paths.Where(p => p.Key == primary).Select(p => SourceMode(original, p)).FirstOrDefault();
        if (origin.Width == 0) origin = sourceModes.FirstOrDefault(m => m.X == 0 && m.Y == 0);
        if (origin.Width == 0) origin = sourceModes[0];
        var remap = new Dictionary<uint, uint>();
        var modes = new List<DisplayMode>();
        uint Copy(uint oldIndex)
        {
            if (oldIndex == uint.MaxValue) return oldIndex;
            if (oldIndex >= original.Modes.Length) throw new InvalidOperationException("Índice de modo inválido.");
            if (remap.TryGetValue(oldIndex, out var mapped)) return mapped;
            var mode = original.Modes[oldIndex];
            if (mode.Type == 1) { mode.X -= origin.X; mode.Y -= origin.Y; }
            var index = (uint)modes.Count;
            modes.Add(mode);
            remap.Add(oldIndex, index);
            return index;
        }
        for (var i = 0; i < paths.Length; i++)
        {
            paths[i].Source.ModeIndex = Copy(paths[i].Source.ModeIndex);
            paths[i].Target.ModeIndex = Copy(paths[i].Target.ModeIndex);
        }
        return new DisplaySnapshot { Paths = paths, Modes = modes.ToArray(), AwarenessFlags = original.AwarenessFlags,
            Identities = paths.ToDictionary(p => p.Key, p => original.Identities[p.Key]),
            HdrStates = original.HdrStates.Where(p => keys.Contains(p.Key)).ToDictionary(), AllowDriverChanges = original.AllowDriverChanges };
    }

    // Without SAVE_TO_DATABASE Windows treats the layout as temporary and can
    // restore its previous database entry after suspend, reconnect or logon.
    // Rollback goes through Apply too, so rejected layouts are removed from the
    // database as well as from the currently visible desktop.
    internal static uint ConfigurationFlags(DisplaySnapshot snapshot, bool validateOnly) =>
        NativeDisplay.UseSupplied | snapshot.AwarenessFlags |
        (snapshot.AllowDriverChanges ? NativeDisplay.AllowChanges : 0u) |
        (validateOnly ? NativeDisplay.Validate : NativeDisplay.Apply | NativeDisplay.SaveToDatabase);

    internal static void Validate(DisplaySnapshot snapshot)
    {
        if (!snapshot.Paths.Any(p => (p.Flags & 1) != 0 && p.Target.Available != 0))
            throw new InvalidOperationException(MonitorSelection.MinimumMessage);
        Check(NativeDisplay.SetDisplayConfig((uint)snapshot.Paths.Length, snapshot.Paths,
            (uint)snapshot.Modes.Length, snapshot.Modes, ConfigurationFlags(snapshot, validateOnly: true)),
            "Validar layout (sem alterar as telas)");
    }

    internal static void Apply(DisplaySnapshot snapshot)
    {
        // Re-check physical connections at the final write as well as in the UI.
        EnsureConnected(snapshot, Query(NativeDisplay.AllPaths));
        Validate(snapshot);
        Check(NativeDisplay.SetDisplayConfig((uint)snapshot.Paths.Length, snapshot.Paths,
            (uint)snapshot.Modes.Length, snapshot.Modes, ConfigurationFlags(snapshot, validateOnly: false)), "Aplicar e salvar layout no Windows");
        HdrService.Apply(snapshot);
    }

    internal static void Restore(DisplaySnapshot snapshot)
    {
        var connected = Query(NativeDisplay.AllPaths);
        EnsureConnected(snapshot, connected);
        Apply(snapshot);
    }

    /// <summary>Refuses a layout whose screens are not all on the outputs it was saved with, saying which ones and why.</summary>
    /// <param name="known">Descriptions of screens seen before, to name the ones missing now.</param>
    internal static void EnsureConnected(DisplaySnapshot saved, DisplaySnapshot connected, MonitorInfo[]? known = null)
    {
        static bool Same(string? left, string? right) => !string.IsNullOrEmpty(left) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        var available = connected.Paths.Where(p => p.Target.Available != 0).Select(p => p.Key).Distinct()
            .ToDictionary(key => key, key => connected.Identities.GetValueOrDefault(key, ""));
        var missing = new List<string>();
        var renumbered = false;
        foreach (var path in saved.Paths)
        {
            var identity = saved.Identities.GetValueOrDefault(path.Key, "");
            if (Same(identity, available.GetValueOrDefault(path.Key))) continue;
            // Same screen and output under another adapter id that Relink could not match with certainty.
            if (available.Values.Any(live => Same(identity, live))) { renumbered = true; continue; }
            var model = MonitorIdentity.HardwareId(identity);
            var info = known?.FirstOrDefault(m => Same(m.DevicePath, identity)) ?? saved.Monitors.FirstOrDefault(m => m.Key == path.Key);
            var label = info is null ? model ?? $"Tela {path.Target.Id}"
                : $"{info.Name} ({info.Width} × {info.Height}{(string.IsNullOrEmpty(info.Output) ? "" : ", " + info.Output)})";
            var moved = model is not null && available.Values.Any(live => MonitorIdentity.HardwareId(live) == model &&
                !saved.Identities.Values.Any(other => Same(other, live)));
            missing.Add("•  " + label + (moved ? " — está ligada em outra saída" : ""));
        }
        if (missing.Count == 0 && !renumbered) return;
        const string changed = "o Windows mudou a identificação das saídas de vídeo desde que este layout foi salvo, " +
            "e o app não conseguiu religar as telas. Arrume as telas nos ajustes e clique em Aplicar ajustes.";
        var message = missing.Count == 0 ? "As telas estão conectadas, mas " + changed
            : (saved.Paths.Length == 1 ? "A tela deste layout não está conectada:"
                : $"Este layout usa {saved.Paths.Length} telas, e {missing.Count} não {(missing.Count == 1 ? "está conectada" : "estão conectadas")}:") +
              "\n\n" + string.Join("\n", missing) + "\n\n" +
              (renumbered ? "Reconectar não basta: " + changed : "Reconecte na mesma saída e tente de novo.");
        throw new InvalidOperationException(message);
    }

    internal static bool SameTopology(DisplaySnapshot left, DisplaySnapshot right) =>
        left.Paths.Select(p => p.Key).ToHashSet().SetEquals(right.Paths.Select(p => p.Key)) &&
        left.Identities.Count == right.Identities.Count && left.Identities.All(p =>
            right.Identities.TryGetValue(p.Key, out var value) && string.Equals(value, p.Value, StringComparison.OrdinalIgnoreCase));

    private static void Check(int code, string operation)
    {
        if (code != 0) throw new Win32Exception(code, $"{operation}: {new Win32Exception(code).Message} (código {code}).");
    }
}

internal sealed record SnapshotFile(int Version, string Paths, string Modes, Dictionary<string, string> Identities,
    uint AwarenessFlags = 0, MonitorInfo[]? Monitors = null, Dictionary<string, bool>? HdrStates = null, bool AllowDriverChanges = false,
    string? PreferredPrimary = null);
internal static class SnapshotStore
{
    internal static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ControleTelas");
    internal static string BackupPath => Path.Combine(DataDirectory, "layout-original.json");
    internal static string CatalogPath => Path.Combine(DataDirectory, "telas-conhecidas.json");
    internal static void Save(string file, DisplaySnapshot snapshot)
    {
        var data = new SnapshotFile(1, Convert.ToBase64String(MemoryMarshal.AsBytes(snapshot.Paths.AsSpan())),
            Convert.ToBase64String(MemoryMarshal.AsBytes(snapshot.Modes.AsSpan())), snapshot.Identities, snapshot.AwarenessFlags, snapshot.Monitors, snapshot.HdrStates, snapshot.AllowDriverChanges,
            snapshot.PreferredPrimary);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(data));
        File.Move(file + ".tmp", file, true);
    }
    internal static DisplaySnapshot Load(string file)
    {
        var data = JsonSerializer.Deserialize<SnapshotFile>(File.ReadAllText(file)) ?? throw new InvalidDataException("Backup vazio.");
        if (data.Version != 1) throw new InvalidDataException("Versão de backup incompatível.");
        var paths = Convert.FromBase64String(data.Paths);
        var modes = Convert.FromBase64String(data.Modes);
        if (paths.Length == 0 || paths.Length % Marshal.SizeOf<DisplayPath>() != 0 || modes.Length % Marshal.SizeOf<DisplayMode>() != 0)
            throw new InvalidDataException("Backup de telas inválido.");
        return new DisplaySnapshot { Paths = MemoryMarshal.Cast<byte, DisplayPath>(paths).ToArray(),
            Modes = MemoryMarshal.Cast<byte, DisplayMode>(modes).ToArray(), Identities = data.Identities,
            AwarenessFlags = data.AwarenessFlags, Monitors = data.Monitors ?? [], HdrStates = data.HdrStates ?? new(), AllowDriverChanges = data.AllowDriverChanges,
            PreferredPrimary = data.PreferredPrimary };
    }
}
