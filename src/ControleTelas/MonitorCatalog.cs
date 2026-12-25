using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace ControleTelas;

internal sealed record MonitorState(MonitorInfo Info, bool Active, bool Connected);

internal static class MonitorCatalog
{
    // The catalog retains inactive paths with their last modes. It is a record
    // of known displays, not itself a configuration to apply to Windows.
    internal static DisplaySnapshot Remember(DisplaySnapshot? known, DisplaySnapshot current, MonitorInfo[] liveInfo)
    {
        known ??= current;
        var live = current.Paths.ToDictionary(p => p.Key);
        var ordered = known.Paths.Select(p => p.Key).Concat(current.Paths.Select(p => p.Key)).Distinct().ToArray();
        var paths = new List<DisplayPath>();
        var modes = new List<DisplayMode>();
        var indices = new Dictionary<(bool Live, uint Index), uint>();
        var identities = new Dictionary<string, string>();
        var descriptions = new List<MonitorInfo>();
        var offsetX = 0; var offsetY = 0;
        foreach (var anchor in current.Paths)
        {
            var previous = known.Paths.FirstOrDefault(p => p.Key == anchor.Key);
            if (previous.Flags == 0 || !MatchesIdentity(known, current, anchor.Key)) continue;
            var oldMode = DisplayService.SourceMode(known, previous);
            var liveMode = DisplayService.SourceMode(current, anchor);
            offsetX = liveMode.X - oldMode.X; offsetY = liveMode.Y - oldMode.Y;
            break;
        }
        uint Copy(DisplaySnapshot snapshot, uint index, bool isLive)
        {
            if (index == uint.MaxValue) return index;
            if (index >= snapshot.Modes.Length) throw new InvalidOperationException("Modo de tela salvo inválido.");
            if (indices.TryGetValue((isLive, index), out var existing)) return existing;
            var mode = snapshot.Modes[index];
            if (!isLive && mode.Type == 1) { mode.X += offsetX; mode.Y += offsetY; }
            var mapped = (uint)modes.Count;
            modes.Add(mode); indices.Add((isLive, index), mapped);
            return mapped;
        }
        foreach (var key in ordered)
        {
            var isLive = live.TryGetValue(key, out var path);
            var snapshot = isLive ? current : known;
            if (!isLive) path = known.Paths.First(p => p.Key == key);
            var sourceMode = DisplayService.SourceMode(snapshot, path);
            var info = (isLive ? liveInfo : known.Monitors).FirstOrDefault(m => m.Key == key) ??
                new MonitorInfo(key, snapshot.Identities.GetValueOrDefault(key, ""), "Monitor", $"Tela {path.Target.Id}",
                    sourceMode.Width, sourceMode.Height, sourceMode.X, sourceMode.Y,
                    DisplayService.RefreshRate(snapshot, path), sourceMode.X == 0 && sourceMode.Y == 0);
            descriptions.Add(info);
            identities[key] = snapshot.Identities.GetValueOrDefault(key, "");
            path.Source.ModeIndex = Copy(snapshot, path.Source.ModeIndex, isLive);
            path.Target.ModeIndex = Copy(snapshot, path.Target.ModeIndex, isLive);
            paths.Add(path);
        }
        return new DisplaySnapshot { Paths = paths.ToArray(), Modes = modes.ToArray(), Identities = identities,
            AwarenessFlags = known.AwarenessFlags | current.AwarenessFlags, Monitors = descriptions.ToArray(),
            HdrStates = known.HdrStates.Concat(current.HdrStates).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value),
            PreferredPrimary = PreferredPrimary(known, current, ordered) };
    }

    // Disabling the primary screen forces Windows to move the origin elsewhere;
    // that is not a choice of a new primary, so keep remembering the disabled
    // one. While it is active, whichever screen is at the origin is the choice.
    private static string? PreferredPrimary(DisplaySnapshot known, DisplaySnapshot current, string[] keys)
    {
        var remembered = known.PreferredPrimary;
        var isKnown = remembered is not null && keys.Contains(remembered);
        if (isKnown && !current.Paths.Any(p => p.Key == remembered)) return remembered;
        var origin = current.Paths.FirstOrDefault(p =>
        {
            var mode = DisplayService.SourceMode(current, p);
            return mode.X == 0 && mode.Y == 0;
        });
        return origin.Flags != 0 ? origin.Key : isKnown ? remembered : null;
    }

    internal static MonitorState[] States(DisplaySnapshot known, DisplaySnapshot current, DisplaySnapshot connected) =>
        known.Monitors.Select(info => new MonitorState(info,
            current.Paths.Any(p => p.Key == info.Key) && MatchesIdentity(known, current, info.Key),
            connected.Paths.Any(p => p.Key == info.Key && p.Target.Available != 0) && MatchesIdentity(known, connected, info.Key))).ToArray();

    internal static DisplaySnapshot Select(DisplaySnapshot known, DisplaySnapshot current, ISet<string> selected, DisplaySnapshot connected)
    {
        if (selected.Count == 0) throw new InvalidOperationException("Mantenha pelo menos uma tela ativa.");
        var merged = Remember(known, current, current.Monitors);
        if (selected.Any(key => !merged.Paths.Any(p => p.Key == key)))
            throw new InvalidOperationException("Uma tela selecionada não está mais disponível. Atualize a lista.");
        var subset = new DisplaySnapshot { Paths = merged.Paths.Where(p => selected.Contains(p.Key)).ToArray(),
            Modes = merged.Modes, Identities = merged.Identities, AwarenessFlags = merged.AwarenessFlags, HdrStates = merged.HdrStates };
        DisplayService.EnsureConnected(subset, connected, merged.Monitors);

        var paths = new List<DisplayPath>();
        var modes = new List<DisplayMode>();
        var sources = new Dictionary<(Luid Adapter, uint Id), uint>();
        // Give active paths first choice of source IDs so that reactivating a
        // screen cannot move an already active screen to a different GPU source.
        foreach (var entry in subset.Paths.OrderByDescending(p => current.Paths.Any(live => live.Key == p.Key)))
        {
            var path = entry;
            var source = DisplayService.SourceMode(merged, path);
            var sourceKey = (path.Source.Adapter, path.Source.Id);
            if (sources.TryGetValue(sourceKey, out var shared) && !SameGeometry(source, modes[(int)shared]))
            {
                var route = connected.Paths.FirstOrDefault(p => p.Key == path.Key && p.Target.Available != 0 &&
                    !sources.ContainsKey((p.Source.Adapter, p.Source.Id)));
                if (route.Target.Available == 0)
                    throw new InvalidOperationException("O driver não ofereceu uma saída livre para reativar esta tela.");
                path.Source = route.Source;
                source.Adapter = path.Source.Adapter; source.Id = path.Source.Id;
                sourceKey = (path.Source.Adapter, path.Source.Id);
            }
            if (!sources.TryGetValue(sourceKey, out var sourceIndex))
            {
                sourceIndex = (uint)modes.Count; modes.Add(source); sources.Add(sourceKey, sourceIndex);
            }
            path.Source.ModeIndex = sourceIndex;
            if (path.Target.ModeIndex >= merged.Modes.Length)
                throw new InvalidOperationException("A configuração salva desta tela não possui um modo de sinal válido.");
            var target = merged.Modes[path.Target.ModeIndex];
            if (target.Type != 2 || target.Id != path.Target.Id || !target.Adapter.Equals(path.Target.Adapter))
                throw new InvalidOperationException("O modo de sinal salvo não corresponde à tela selecionada.");
            path.Target.ModeIndex = (uint)modes.Count; modes.Add(target);
            path.Flags |= 1; path.Target.Available = 1;
            paths.Add(path);
        }
        return DisplayService.Keep(new DisplaySnapshot { Paths = paths.ToArray(), Modes = modes.ToArray(),
            Identities = subset.Identities, AwarenessFlags = subset.AwarenessFlags, HdrStates = subset.HdrStates },
            selected, merged.PreferredPrimary);
    }

    private static bool SameGeometry(DisplayMode left, DisplayMode right) => left.Width == right.Width && left.Height == right.Height &&
        left.X == right.X && left.Y == right.Y && left.PixelFormat == right.PixelFormat;

    private static bool MatchesIdentity(DisplaySnapshot left, DisplaySnapshot right, string key) =>
        left.Identities.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) &&
        right.Identities.TryGetValue(key, out var other) && string.Equals(value, other, StringComparison.OrdinalIgnoreCase);

    internal static bool Equivalent(DisplaySnapshot left, DisplaySnapshot right) =>
        MemoryMarshal.AsBytes(left.Paths.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(right.Paths.AsSpan())) &&
        MemoryMarshal.AsBytes(left.Modes.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(right.Modes.AsSpan())) &&
        left.Monitors.SequenceEqual(right.Monitors) && left.AwarenessFlags == right.AwarenessFlags &&
        left.PreferredPrimary == right.PreferredPrimary &&
        left.HdrStates.Count == right.HdrStates.Count && left.HdrStates.All(pair => right.HdrStates.TryGetValue(pair.Key, out var enabled) && enabled == pair.Value) &&
        left.Identities.Count == right.Identities.Count && left.Identities.All(pair =>
            right.Identities.TryGetValue(pair.Key, out var value) && value == pair.Value);
}
