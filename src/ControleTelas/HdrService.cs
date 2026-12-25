using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;

namespace ControleTelas;

internal sealed record HdrInfo(bool Supported, bool Enabled, bool Active, bool CanChange, bool ModernApi, uint BitsPerChannel, string Status);

/// <summary>HDR of one monitor, as the menu uses it.</summary>
internal interface IHdrDevice
{
    HdrInfo? Read(MonitorInfo monitor);
    /// <summary>Throws when Windows or the driver refuses the change.</summary>
    void Write(MonitorInfo monitor, bool enabled);
}

internal sealed class WindowsHdrDevice : IHdrDevice
{
    public HdrInfo? Read(MonitorInfo monitor) => Find(monitor) is { } path ? HdrService.Get(path) : null;

    public void Write(MonitorInfo monitor, bool enabled) =>
        HdrService.Set(Find(monitor) ?? throw new InvalidOperationException("A tela não está mais ativa."), enabled);

    private static DisplayPath? Find(MonitorInfo monitor)
    {
        foreach (var path in DisplayService.Query().Paths) if (path.Key == monitor.Key) return path;
        return null;
    }
}

internal static class HdrService
{
    private static DeviceHeader Header(DisplayPath path, uint type, uint size) =>
        new() { Type = type, Size = size, Adapter = path.Target.Adapter, Id = path.Target.Id };

    internal static HdrInfo Get(DisplayPath path)
    {
        var modern = new AdvancedColorInfo2 { Header = Header(path, 15, (uint)Marshal.SizeOf<AdvancedColorInfo2>()) };
        if (NativeDisplay.GetColorInfo2(ref modern) == 0)
            return DecodeModern(modern.Flags, modern.ActiveColorMode, modern.BitsPerChannel);
        var legacy = new AdvancedColorInfo { Header = Header(path, 9, (uint)Marshal.SizeOf<AdvancedColorInfo>()) };
        var error = NativeDisplay.GetColorInfo(ref legacy);
        if (error != 0) return new(false, false, false, false, false, 0, "HDR indisponível neste driver/modo.");
        var supported = (legacy.Flags & 1) != 0 && (legacy.Flags & 4) == 0;
        var enabled = supported && (legacy.Flags & 2) != 0;
        var allowed = supported && (legacy.Flags & 8) == 0;
        return new(supported, enabled, enabled, allowed, false, legacy.BitsPerChannel,
            !supported ? "HDR não suportado nesta tela." : !allowed ? "HDR bloqueado pelo Windows neste modo." : enabled ? "HDR ativado" : "HDR desativado");
    }

    internal static HdrInfo DecodeModern(uint flags, uint mode, uint bits)
    {
        var supported = (flags & 16) != 0;
        var enabled = (flags & 32) != 0;
        var allowed = supported && (flags & 8) == 0;
        return new(supported, enabled, mode == 2, allowed, true, bits,
            !supported ? "HDR não suportado nesta tela." : !allowed ? "HDR bloqueado pelo Windows neste modo." :
            enabled && mode != 2 ? "HDR habilitado, mas inativo no modo atual." : mode == 2 ? "HDR ativado" : "HDR desativado");
    }

    internal static void Set(DisplayPath path, bool enabled)
    {
        var state = Get(path);
        if (state.Enabled == enabled) return;
        if (!state.CanChange) throw new InvalidOperationException(state.Status);
        var packet = new ColorState { Header = Header(path, state.ModernApi ? 16u : 10u, (uint)Marshal.SizeOf<ColorState>()), Flags = enabled ? 1u : 0u };
        var error = NativeDisplay.SetColorState(ref packet);
        if (error != 0) throw new Win32Exception(error, $"Não foi possível alterar o HDR: {new Win32Exception(error).Message}");
        if (Get(path).Enabled != enabled) throw new InvalidOperationException("O driver não confirmou o estado de HDR solicitado.");
    }

    internal static DisplaySnapshot Capture(DisplaySnapshot snapshot)
    {
        var states = snapshot.Paths.Select(path => (path.Key, State: Get(path))).Where(p => p.State.Supported)
            .ToDictionary(p => p.Key, p => p.State.Enabled);
        return new DisplaySnapshot { Paths = snapshot.Paths, Modes = snapshot.Modes, Identities = snapshot.Identities,
            AwarenessFlags = snapshot.AwarenessFlags, Monitors = snapshot.Monitors, HdrStates = states,
            AllowDriverChanges = snapshot.AllowDriverChanges, TargetNames = snapshot.TargetNames };
    }

    internal static void Apply(DisplaySnapshot snapshot)
    {
        foreach (var path in snapshot.Paths)
            if (snapshot.HdrStates.TryGetValue(path.Key, out var enabled)) Set(path, enabled);
    }
}
