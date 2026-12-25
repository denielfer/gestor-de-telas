using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ControleTelas;

/// <summary>What a global shortcut does; the value is its RegisterHotKey id.</summary>
internal enum HotkeyAction { Restore = 1, MonitorMenu = 2 }

/// <summary>A global shortcut: RegisterHotKey modifiers and a virtual key.</summary>
internal sealed record Hotkey(uint Modifiers, uint Key)
{
    internal const uint Alt = 1, Control = 2, Shift = 4, Win = 8;
    private const uint F1 = 0x70, F4 = 0x73, F24 = 0x87;

    internal static string ModifierText(uint modifiers) => string.Concat(
        new[] { (Control, "Ctrl + "), (Alt, "Alt + "), (Shift, "Shift + "), (Win, "Win + ") }
            .Where(p => (modifiers & p.Item1) != 0).Select(p => p.Item2));

    public override string ToString() => ModifierText(Modifiers) + KeyText(Key);

    /// <summary>Why this combination is not accepted, or null. It is taken from every program, so it must not be one used for typing or editing.</summary>
    internal string? Problem()
    {
        if (Key is 0 or > 0xFE || (Modifiers & ~15u) != 0) return "Combinação inválida.";
        if (Key == 0x09) return "Tab fica reservado para trocar de janela.";
        if (Modifiers == Alt && Key == F4) return "Alt + F4 fecha janelas no Windows.";
        if (Key is >= F1 and <= F24) return null;
        return uint.PopCount(Modifiers) >= 2 ? null : "Use pelo menos dois entre Ctrl, Alt, Shift e Win, ou uma tecla F1–F24.";
    }

    private static string KeyText(uint key) => key switch
    {
        >= F1 and <= F24 => $"F{key - F1 + 1}",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
        >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
        0x6A => "Num *", 0x6B => "Num +", 0x6D => "Num -", 0x6E => "Num ,", 0x6F => "Num /",
        0x08 => "Backspace", 0x0D => "Enter", 0x13 => "Pause", 0x14 => "Caps Lock", 0x20 => "Espaço",
        0x21 => "Page Up", 0x22 => "Page Down", 0x23 => "End", 0x24 => "Home",
        0x25 => "Seta esquerda", 0x26 => "Seta para cima", 0x27 => "Seta direita", 0x28 => "Seta para baixo",
        0x2D => "Insert", 0x2E => "Delete", 0x90 => "Num Lock", 0x91 => "Scroll Lock",
        _ => (MapVirtualKey(key, 2) & 0x7FFF) is var c and > 32 ? char.ToUpperInvariant((char)c).ToString() : $"Tecla {key}"
    };

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static extern uint MapVirtualKey(uint code, uint type);
}

/// <summary>The shortcuts chosen by the user, in atalhos.json. An action missing there has its default; null means no shortcut.</summary>
internal sealed class HotkeyStore(string file)
{
    private static HotkeyStore? shared;
    internal static HotkeyStore Shared { get => shared ??= new(DefaultPath); set => shared = value; }
    internal static string DefaultPath => Path.Combine(SnapshotStore.DataDirectory, "atalhos.json");
    internal static Hotkey Default(HotkeyAction action) =>
        new(Hotkey.Control | Hotkey.Alt, action == HotkeyAction.Restore ? 0x79u : 0x78u); // F10, F9

    private Dictionary<HotkeyAction, Hotkey?>? data;
    private Dictionary<HotkeyAction, Hotkey?> Data => data ??= LoadFile();

    internal Hotkey? Get(HotkeyAction action) => Data.TryGetValue(action, out var chosen) ? chosen : Default(action);

    internal void Set(HotkeyAction action, Hotkey? hotkey)
    {
        var next = new Dictionary<HotkeyAction, Hotkey?>(Data) { [action] = hotkey };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
        data = next;
    }

    private Dictionary<HotkeyAction, Hotkey?> LoadFile()
    {
        try
        {
            if (File.Exists(file))
                return (JsonSerializer.Deserialize<Dictionary<HotkeyAction, Hotkey?>>(File.ReadAllText(file)) ?? [])
                    .Where(p => Enum.IsDefined(p.Key) && p.Value?.Problem() is null).ToDictionary();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }
}

/// <summary>Keeps the chosen shortcuts registered in Windows while the app is open.</summary>
internal sealed class HotkeyRegistry(HotkeyStore store, Func<HotkeyAction, Hotkey, bool> register, Action<HotkeyAction> unregister)
{
    private static readonly HotkeyAction[] Actions = Enum.GetValues<HotkeyAction>();
    private readonly HashSet<HotkeyAction> registered = new();
    private bool running, suspended;

    internal Hotkey? Get(HotkeyAction action) => store.Get(action);
    /// <summary>The shortcut that works now: null when there is none or another program has it.</summary>
    internal Hotkey? Working(HotkeyAction action) => registered.Contains(action) ? store.Get(action) : null;
    /// <summary>True when the chosen shortcut belongs to another program.</summary>
    internal bool Taken(HotkeyAction action) => running && !suspended && store.Get(action) is not null && !registered.Contains(action);

    internal void Start() { running = true; RegisterAll(); }
    internal void Stop() { running = false; UnregisterAll(); }

    /// <summary>Releases every shortcut while a new one is typed: Windows would take the keys and run the action.</summary>
    internal void Suspend() { suspended = true; UnregisterAll(); }
    internal void Resume() { suspended = false; if (running) RegisterAll(); }

    private void RegisterAll() { foreach (var action in Actions) Register(action, store.Get(action)); }
    private void UnregisterAll() { foreach (var action in Actions) Unregister(action); }

    /// <summary>Changes a shortcut, or removes it with null. Returns why it was refused; the previous one then stays.</summary>
    internal string? Set(HotkeyAction action, Hotkey? hotkey)
    {
        if (hotkey?.Problem() is { } problem) return problem;
        if (hotkey is not null && Actions.Any(other => other != action && store.Get(other) == hotkey))
            return $"{hotkey} já é o outro atalho desta lista.";
        var previous = store.Get(action);
        if (hotkey == previous && !Taken(action)) return null;
        Unregister(action);
        if (running && hotkey is not null && !Register(action, hotkey))
        {
            Register(action, previous);
            return $"{hotkey} está em uso pelo Windows ou por outro programa.";
        }
        try { store.Set(action, hotkey); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unregister(action);
            if (running) Register(action, previous);
            return "O atalho não foi salvo: " + ex.Message;
        }
    }

    private bool Register(HotkeyAction action, Hotkey? hotkey)
    {
        if (hotkey is null || !register(action, hotkey)) return false;
        registered.Add(action);
        return true;
    }

    private void Unregister(HotkeyAction action)
    {
        if (registered.Remove(action)) unregister(action);
    }
}
