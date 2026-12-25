using System;
using System.Collections.Generic;
using System.Linq;

namespace ControleTelas;

internal sealed record EditorState(DisplaySnapshot Snapshot, MonitorAdjustment[] Monitors);

internal static class SettingsSession
{
    internal static EditorState Read()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var before = DisplayService.Query();
            var monitors = DisplayPreferences.Load(before);
            var after = DisplayService.Query();
            if (!SameDisplayConfiguration(before, after)) continue;
            // Use the same HDR readings for the UI baseline and rollback.
            // Two independent HDR queries can disagree while the driver settles.
            var snapshot = new DisplaySnapshot { Paths = after.Paths, Modes = after.Modes, Identities = after.Identities,
                AwarenessFlags = after.AwarenessFlags, Monitors = monitors.Select(m => m.Monitor).ToArray(),
                HdrStates = monitors.Where(m => m.Hdr.Supported).ToDictionary(m => m.Monitor.Key, m => m.Hdr.Enabled) };
            return new(snapshot, monitors);
        }
        throw new InvalidOperationException("O Windows ainda está reconfigurando as telas. Aguarde e clique em Atualizar, no topo da página.");
    }

    internal static MonitorAdjustment[] Rebase(DisplaySnapshot baseline, IReadOnlyList<MonitorAdjustment> draft,
        EditorState live, bool refreshing = false)
    {
        var sameTopology = DisplayService.SameTopology(baseline, live.Snapshot);
        if (!sameTopology && !refreshing)
            throw new InvalidOperationException("Uma tela foi conectada, desconectada ou desativada. Clique em Atualizar, no topo da página, para revisar o mapa.");
        var oldPrimary = baseline.Paths.FirstOrDefault(p =>
        {
            var mode = DisplayService.SourceMode(baseline, p);
            return mode.X == 0 && mode.Y == 0;
        }).Key;
        var desiredPrimary = draft.SingleOrDefault(e => e.Primary)?.Monitor.Key;
        var layoutEdited = desiredPrimary != oldPrimary || draft.Any(e =>
        {
            var path = baseline.Paths.Single(p => p.Key == e.Monitor.Key);
            var source = DisplayService.SourceMode(baseline, path);
            return e.X != source.X || e.Y != source.Y;
        });
        return live.Monitors.Select(current =>
        {
            var edit = draft.FirstOrDefault(e => !string.IsNullOrEmpty(e.Monitor.DevicePath) &&
                string.Equals(e.Monitor.DevicePath, current.Monitor.DevicePath, StringComparison.OrdinalIgnoreCase));
            var result = Clone(current);
            if (edit is null) return result;
            var path = baseline.Paths.Single(p => p.Key == edit.Monitor.Key);
            var oldMode = DisplayPreferences.CurrentMode(baseline, path);
            var resolutionEdited = edit.Mode.Width != oldMode.Width || edit.Mode.Height != oldMode.Height;
            var rateEdited = !DisplayPreferences.SameRate(edit.Mode, oldMode);
            if (resolutionEdited || rateEdited)
            {
                var width = resolutionEdited ? edit.Mode.Width : current.Mode.Width;
                var height = resolutionEdited ? edit.Mode.Height : current.Mode.Height;
                var rate = rateEdited ? edit.Mode : current.Mode;
                var supported = current.Modes.FirstOrDefault(m => m.Width == width && m.Height == height && DisplayPreferences.SameRate(m, rate));
                if (supported is null && !refreshing)
                    throw new InvalidOperationException($"{current.Monitor.Name}: o modo escolhido não está disponível no estado atual. Clique em Atualizar, no topo da página, e revise resolução e Hz.");
                if (supported is not null) result.Mode = supported;
            }
            if (edit.Rotation != path.Target.Rotation) result.Rotation = edit.Rotation;
            if (edit.HdrEnabled != edit.Hdr.Enabled && (!refreshing || current.Hdr.CanChange || current.Hdr.Enabled == edit.HdrEnabled))
                result.HdrEnabled = edit.HdrEnabled;
            if (sameTopology && layoutEdited)
            { result.X = edit.X; result.Y = edit.Y; result.Primary = edit.Primary; }
            return result;
        }).ToArray();
    }

    private static MonitorAdjustment Clone(MonitorAdjustment source) => new()
    {
        Monitor = source.Monitor, Modes = source.Modes, Hdr = source.Hdr, Mode = source.Mode,
        Rotation = source.Rotation, X = source.X, Y = source.Y, Primary = source.Primary, HdrEnabled = source.HdrEnabled
    };

    internal static bool SameDisplayConfiguration(DisplaySnapshot a, DisplaySnapshot b)
    {
        if (!DisplayService.SameTopology(a, b)) return false;
        foreach (var path in a.Paths)
        {
            var other = b.Paths.Single(p => p.Key == path.Key);
            var x = DisplayService.SourceMode(a, path); var y = DisplayService.SourceMode(b, other);
            if (x.Width != y.Width || x.Height != y.Height || x.X != y.X || x.Y != y.Y || path.Target.Rotation != other.Target.Rotation ||
                Math.Abs(DisplayService.RefreshRate(a, path) - DisplayService.RefreshRate(b, other)) > 0.01) return false;
        }
        return true;
    }
}
