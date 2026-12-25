using System;
using System.IO;
using System.Text.Json;

namespace TelaPortatil;

/// <param name="ReplaceAltTab">Alt+Tab opens the recent apps switcher.</param>
/// <param name="ReplaceWinTab">Win+Tab opens the screens and virtual desktops switcher.</param>
/// <param name="RunAsAdmin">Runs elevated so global hooks and window controls work over administrator windows. Off by default.</param>
public sealed record Preferences(string? DisplayId = null, bool ShowDock = true, bool AutoKeyboard = true, bool ReplaceAltTab = true,
    bool ReplaceWinTab = true, bool RunAsAdmin = false);

public sealed class SettingsStore
{
    private readonly string path;
    public SettingsStore(string? directory = null) => path = Path.Combine(directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelaPortatil"), "settings.json");
    public Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public void Save(Preferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }
}
