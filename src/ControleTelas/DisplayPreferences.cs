using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ControleTelas;

internal sealed class MonitorAdjustment
{
    public required MonitorInfo Monitor { get; init; }
    public string Label => $"{Monitor.GdiName} · {Monitor.Name}";
    internal VideoMode[] Modes { get; init; } = [];
    internal required HdrInfo Hdr { get; init; }
    internal required VideoMode Mode { get; set; }
    internal uint Rotation { get; set; } = 1;
    internal int X { get; set; }
    internal int Y { get; set; }
    internal bool Primary { get; set; }
    internal bool HdrEnabled { get; set; }
    internal uint DesktopWidth => Rotation is 2 or 4 ? Mode.Height : Mode.Width;
    internal uint DesktopHeight => Rotation is 2 or 4 ? Mode.Width : Mode.Height;
}

internal sealed record SettingsPlan(DisplaySnapshot Snapshot, bool DisplayChanged, bool HdrChanged);

internal static class DisplayPreferences
{
    internal static MonitorAdjustment[] Load(DisplaySnapshot snapshot)
    {
        var modes = DisplayModes.Query();
        var descriptions = DisplayService.Describe(snapshot);
        var pickedPrimary = false;
        return descriptions.Select(info =>
        {
            var path = snapshot.Paths.Single(p => p.Key == info.Key);
            var current = CurrentMode(snapshot, path);
            var supported = new[] { current }.Concat(modes.GetValueOrDefault(info.GdiName, []))
                .DistinctBy(m => (m.Width, m.Height, Math.Round(m.Hertz, 5))).ToArray();
            var hdr = HdrService.Get(path);
            var primary = info.Primary && !pickedPrimary;
            if (primary) pickedPrimary = true;
            return new MonitorAdjustment { Monitor = info, Modes = supported, Hdr = hdr, Mode = current,
                Rotation = path.Target.Rotation, X = info.X, Y = info.Y, Primary = primary, HdrEnabled = hdr.Enabled };
        }).ToArray();
    }

    internal static VideoMode CurrentMode(DisplaySnapshot snapshot, DisplayPath path)
    {
        var source = DisplayService.SourceMode(snapshot, path);
        var rotated = path.Target.Rotation is 2 or 4;
        var rate = path.Target.Refresh;
        if (path.Target.ModeIndex < snapshot.Modes.Length)
        {
            var target = snapshot.Modes[path.Target.ModeIndex];
            if (target.Type == 2 && target.VerticalSync.Numerator > 0 && target.VerticalSync.Denominator > 0) rate = target.VerticalSync;
        }
        return new(rotated ? source.Height : source.Width, rotated ? source.Width : source.Height,
            rate.Numerator, rate.Denominator, path.Target.ScanLineOrdering);
    }

    internal static bool SameRate(VideoMode left, VideoMode right) =>
        left.Denominator > 0 && right.Denominator > 0 &&
        (ulong)left.Numerator * right.Denominator == (ulong)right.Numerator * left.Denominator;

    internal static SettingsPlan Build(DisplaySnapshot original, IReadOnlyList<MonitorAdjustment> edits)
    {
        if (edits.Count != original.Paths.Length || edits.Select(e => e.Monitor.Key).Distinct().Count() != edits.Count ||
            edits.Any(e => !original.Paths.Any(p => p.Key == e.Monitor.Key)))
            throw new InvalidOperationException("A lista de telas mudou. Feche os ajustes e tente novamente.");
        if (edits.Count(e => e.Primary) != 1) throw new InvalidOperationException("Escolha uma tela principal.");
        foreach (var edit in edits)
        {
            if (edit.Rotation is < 1 or > 4 || edit.Mode.Width == 0 || edit.Mode.Height == 0 || edit.Mode.Denominator == 0 || edit.Mode.Numerator == 0)
                throw new InvalidOperationException("Resolução, orientação ou frequência inválida.");
            if (!edit.Modes.Any(m => m.Width == edit.Mode.Width && m.Height == edit.Mode.Height && SameRate(m, edit.Mode)))
                throw new InvalidOperationException($"O driver não anunciou esse modo para {edit.Monitor.Name}.");
            if (edit.HdrEnabled != edit.Hdr.Enabled && !edit.Hdr.CanChange)
                throw new InvalidOperationException($"{edit.Monitor.Name}: {edit.Hdr.Status}");
            if (Math.Abs((long)edit.X) > 100000 || Math.Abs((long)edit.Y) > 100000)
                throw new InvalidOperationException("A posição de cada tela deve estar entre -100000 e 100000 pixels.");
        }
        foreach (var group in original.Paths.GroupBy(p => (p.Source.Adapter, p.Source.Id)))
        {
            var clones = group.Select(p => edits.Single(e => e.Monitor.Key == p.Key)).ToArray();
            if (clones.Any(e => e.DesktopWidth != clones[0].DesktopWidth || e.DesktopHeight != clones[0].DesktopHeight ||
                e.X != clones[0].X || e.Y != clones[0].Y))
                throw new InvalidOperationException("Telas duplicadas precisam usar a mesma resolução e posição. Ajuste as duas ou use o modo Estender do Windows.");
        }
        var rectangles = original.Paths.GroupBy(p => (p.Source.Adapter, p.Source.Id)).Select(g =>
            edits.Single(e => e.Monitor.Key == g.First().Key)).Select(e => new ScreenRectangle(e.Monitor.Key, e.X, e.Y, e.DesktopWidth, e.DesktopHeight)).ToArray();
        LayoutGeometry.Validate(rectangles);
        var primary = edits.Single(e => e.Primary);
        var paths = (DisplayPath[])original.Paths.Clone();
        var modes = (DisplayMode[])original.Modes.Clone();
        var displayChanged = false;
        var hdrStates = new Dictionary<string, bool>();
        for (var i = 0; i < paths.Length; i++)
        {
            var path = paths[i];
            var edit = edits.Single(e => e.Monitor.Key == path.Key);
            var mode = DisplayService.SourceMode(original, path);
            var current = CurrentMode(original, path);
            var x = checked(edit.X - primary.X); var y = checked(edit.Y - primary.Y);
            var timingChanged = edit.Mode.Width != current.Width || edit.Mode.Height != current.Height || !SameRate(edit.Mode, current);
            var changeMode = timingChanged || edit.Rotation != path.Target.Rotation;
            displayChanged |= changeMode || mode.X != x || mode.Y != y;
            mode.Width = edit.DesktopWidth; mode.Height = edit.DesktopHeight; mode.X = x; mode.Y = y;
            modes[path.Source.ModeIndex] = mode;
            if (changeMode)
            {
                paths[i].Target.Rotation = edit.Rotation;
                if (timingChanged)
                {
                    paths[i].Target.ModeIndex = uint.MaxValue;
                    paths[i].Target.Refresh = edit.Mode.Rate;
                    paths[i].Target.ScanLineOrdering = edit.Mode.Scanline == 0 ? 1u : edit.Mode.Scanline;
                    paths[i].Flags &= ~0x10u; // Explicit fixed frequency instead of a DRR boost.
                }
            }
            if (edit.Hdr.Supported) hdrStates[path.Key] = edit.HdrEnabled;
        }
        var snapshot = DisplayService.Keep(new DisplaySnapshot { Paths = paths, Modes = modes, Identities = original.Identities,
            AwarenessFlags = original.AwarenessFlags, HdrStates = hdrStates,
            // Rotation requires the driver to recalculate internal mode details.
            // Verify() still rejects any change to the requested dimensions,
            // frequency, orientation or positions before offering confirmation.
            AllowDriverChanges = edits.Any(e => e.Rotation != original.Paths.Single(p => p.Key == e.Monitor.Key).Target.Rotation)
        }, paths.Select(p => p.Key).ToHashSet());
        return new(snapshot, displayChanged, edits.Any(e => e.HdrEnabled != e.Hdr.Enabled));
    }

    /// <summary>
    /// Verifies the applied layout, giving the driver a moment to settle: some screens
    /// (portable USB-C monitors) reconnect after a mode change and briefly report the old mode
    /// or no mode at all. Only a mismatch that persists is treated as a rejected change.
    /// </summary>
    internal static async Task VerifySettledAsync(IReadOnlyList<MonitorAdjustment> requested, TimeSpan? patience = null)
    {
        var deadline = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(3));
        while (true)
        {
            try { Verify(requested); return; }
            catch (Exception ex) when ((ex is InvalidOperationException or System.ComponentModel.Win32Exception) && DateTime.UtcNow < deadline)
            { await Task.Delay(250); }
        }
    }

    internal static void Verify(IReadOnlyList<MonitorAdjustment> requested)
    {
        var actual = DisplayService.Query();
        var primary = requested.Single(e => e.Primary);
        foreach (var edit in requested)
        {
            var path = actual.Paths.FirstOrDefault(p => p.Key == edit.Monitor.Key);
            if (path.Flags == 0) throw new InvalidOperationException("O driver desativou uma tela durante a alteração. O layout será revertido.");
            var source = DisplayService.SourceMode(actual, path);
            if (source.Width != edit.DesktopWidth || source.Height != edit.DesktopHeight || path.Target.Rotation != edit.Rotation ||
                source.X != edit.X - primary.X || source.Y != edit.Y - primary.Y ||
                Math.Abs(DisplayService.RefreshRate(actual, path) - edit.Mode.Hertz) > 0.01)
                throw new InvalidOperationException($"O driver não manteve os ajustes solicitados para {edit.Monitor.Name}. A alteração será revertida.");
            if (edit.Hdr.Supported)
            {
                var hdr = HdrService.Get(path);
                if (hdr.Enabled != edit.HdrEnabled || (edit.HdrEnabled && (edit.Hdr.Active || !edit.Hdr.Enabled) && !hdr.Active))
                    throw new InvalidOperationException("O estado de HDR não corresponde à configuração solicitada. A alteração será revertida.");
            }
        }
    }
}

internal sealed record ScreenRectangle(string Key, int X, int Y, uint Width, uint Height)
{
    internal long Right => X + (long)Width;
    internal long Bottom => Y + (long)Height;
}

internal static class LayoutGeometry
{
    // Windows itself accepts screens that meet only at a corner (it restores such layouts
    // on reconnect), so the map must accept them too: rejecting one blocked every later change.
    private static bool Adjacent(ScreenRectangle a, ScreenRectangle b) =>
        ((a.Right == b.X || b.Right == a.X) && Math.Max(a.Y, b.Y) <= Math.Min(a.Bottom, b.Bottom)) ||
        ((a.Bottom == b.Y || b.Bottom == a.Y) && Math.Max(a.X, b.X) <= Math.Min(a.Right, b.Right));

    internal static void Validate(IReadOnlyList<ScreenRectangle> rectangles)
    {
        if (rectangles.Count == 0) throw new InvalidOperationException(MonitorSelection.MinimumMessage);
        foreach (var a in rectangles)
            foreach (var b in rectangles.Where(b => string.CompareOrdinal(b.Key, a.Key) > 0))
                if (Math.Max(a.X, b.X) < Math.Min(a.Right, b.Right) && Math.Max(a.Y, b.Y) < Math.Min(a.Bottom, b.Bottom))
                    throw new InvalidOperationException("As telas estão sobrepostas no mapa. Separe-as ou use Organizar em linha.");
        var visited = new HashSet<string> { rectangles[0].Key };
        while (true)
        {
            var next = rectangles.Where(b => !visited.Contains(b.Key) && rectangles.Any(a => visited.Contains(a.Key) && Adjacent(a, b))).ToArray();
            if (next.Length == 0) break;
            foreach (var item in next) visited.Add(item.Key);
        }
        if (visited.Count != rectangles.Count)
            throw new InvalidOperationException("Encoste cada tela em outra pelo menos por uma borda. Use o mapa ou Organizar em linha.");
    }

    internal static (int X, int Y) Snap(ScreenRectangle moving, IReadOnlyList<ScreenRectangle> others)
    {
        if (others.Count == 0) return (0, 0);
        var candidates = others.SelectMany(other => new (int X, int Y)[]
        {
            (checked((int)other.Right), Math.Clamp(moving.Y, checked(other.Y - (int)moving.Height + 1), checked((int)other.Bottom - 1))),
            (checked(other.X - (int)moving.Width), Math.Clamp(moving.Y, checked(other.Y - (int)moving.Height + 1), checked((int)other.Bottom - 1))),
            (Math.Clamp(moving.X, checked(other.X - (int)moving.Width + 1), checked((int)other.Right - 1)), checked((int)other.Bottom)),
            (Math.Clamp(moving.X, checked(other.X - (int)moving.Width + 1), checked((int)other.Right - 1)), checked(other.Y - (int)moving.Height))
        });
        return candidates.OrderBy(p => Math.Pow(p.X - (double)moving.X, 2) + Math.Pow(p.Y - (double)moving.Y, 2)).First();
    }
}
