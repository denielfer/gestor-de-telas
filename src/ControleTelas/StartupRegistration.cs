using System;
using System.IO;
using Microsoft.Win32;

namespace ControleTelas;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ControleTelas";
    internal static string HostAssemblyPath { get; set; } = typeof(Program).Assembly.Location;
    internal static string ExecutablePath => Path.ChangeExtension(HostAssemblyPath, ".exe");
    internal static string CommandFor(string executable) => $"\"{Path.GetFullPath(executable)}\" --tray";
    internal static string Command => CommandFor(ExecutablePath);
    internal static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }
    internal static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled)
        {
            if (!File.Exists(ExecutablePath)) throw new FileNotFoundException("Executável de inicialização não encontrado.", ExecutablePath);
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        else key.DeleteValue(ValueName, false);
    }
}
