using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Xml.Linq;

namespace TelaPortatil;

/// <summary>
/// Manages optional administrator elevation (so the keyboard hook and window operations work over elevated windows
/// such as Task Manager without UIPI blocks) and cross-integrity single-instance IPC for the user's session.
/// </summary>
internal static class Elevation
{
    internal const string InteractiveTaskName = "TelaPortatil_Interactive";
    internal const string TrayTaskName = "TelaPortatil_Tray";
    private const string InteractiveArgs = "--elevated-relaunch";
    private const string TrayArgs = "--tray --elevated-relaunch";

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static Mutex? CreateSingleInstanceMutex(string name, out bool createdNew)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                var security = new MutexSecurity();
                security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
                return MutexAcl.Create(initiallyOwned: true, name, out createdNew, security);
            }
            return new Mutex(initiallyOwned: true, name, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            createdNew = false;
            return null;
        }
    }

    internal static EventWaitHandle CreateUserEvent(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } user)
        {
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            return EventWaitHandleAcl.Create(initialState: false, EventResetMode.AutoReset, name, out _, security);
        }
        return new EventWaitHandle(false, EventResetMode.AutoReset, name);
    }

    internal static bool TrySignalEvent(string name)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name);
            return handle.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool IsInstanceRunning(string mutexName)
    {
        try
        {
            if (Mutex.TryOpenExisting(mutexName, out var existing))
            {
                existing.Dispose();
                return true;
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    internal static void EnsureOnDemandTasks(string? processPath)
    {
        if (!IsAdministrator() || string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath)) return;
        string fullPath = Path.GetFullPath(processPath);
        string? userSid;
        using (var identity = WindowsIdentity.GetCurrent())
            userSid = identity.User?.Value;
        if (string.IsNullOrEmpty(userSid)) return;

        EnsureTask(InteractiveTaskName, fullPath, InteractiveArgs, userSid);
        EnsureTask(TrayTaskName, fullPath, TrayArgs, userSid);
    }

    internal static void RemoveOnDemandTasks()
    {
        DeleteTask(InteractiveTaskName);
        DeleteTask(TrayTaskName);
    }

    internal static bool TryRelaunchElevated(string[] args, string mutexName)
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath)) return false;
        string fullPath = Path.GetFullPath(processPath);

        bool isPlain = args.Length == 0;
        bool isTray = args.Length == 1 && string.Equals(args[0], "--tray", StringComparison.OrdinalIgnoreCase);
        if (isPlain || isTray)
        {
            string taskName = isTray ? TrayTaskName : InteractiveTaskName;
            string expectedArgs = isTray ? TrayArgs : InteractiveArgs;
            if (TaskMatches(taskName, fullPath, expectedArgs) && RunSchtasks($"/Run /TN \"{taskName}\"", out _) == 0)
            {
                long deadline = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < deadline)
                {
                    if (IsInstanceRunning(mutexName)) return true;
                    Thread.Sleep(50);
                }
            }
        }

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory
            };
            foreach (string arg in args)
                start.ArgumentList.Add(arg);
            if (!args.Contains("--elevated-relaunch", StringComparer.OrdinalIgnoreCase))
                start.ArgumentList.Add("--elevated-relaunch");
            using var launched = Process.Start(start);
            return launched != null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static void EnsureTask(string taskName, string fullPath, string arguments, string userSid)
    {
        if (TaskMatches(taskName, fullPath, arguments)) return;
        string workingDir = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;
        string xml = BuildTaskXml(userSid, fullPath, arguments, workingDir);
        string tempXml = Path.Combine(Path.GetTempPath(), $"telaportatil-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, System.Text.Encoding.Unicode);
            RunSchtasks($"/Create /F /TN \"{taskName}\" /XML \"{tempXml}\"", out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void DeleteTask(string taskName)
    {
        try { RunSchtasks($"/Delete /F /TN \"{taskName}\"", out _); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
    }

    private static bool TaskMatches(string taskName, string expectedCommand, string expectedArgs)
    {
        if (RunSchtasks($"/Query /TN \"{taskName}\" /XML", out string xml) != 0 || string.IsNullOrWhiteSpace(xml))
            return false;
        try
        {
            var doc = XDocument.Parse(xml);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var exec = doc.Descendants(ns + "Exec").FirstOrDefault();
            string? command = exec?.Element(ns + "Command")?.Value?.Trim();
            string? arguments = exec?.Element(ns + "Arguments")?.Value?.Trim();
            string? runLevel = doc.Descendants(ns + "RunLevel").FirstOrDefault()?.Value?.Trim();
            if (string.IsNullOrEmpty(command)) return false;
            return string.Equals(Path.GetFullPath(command), expectedCommand, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(arguments ?? "", expectedArgs, StringComparison.Ordinal) &&
                   string.Equals(runLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string BuildTaskXml(string userSid, string command, string arguments, string workingDir) =>
        $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(userSid)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings>
              <StopOnIdleEnd>false</StopOnIdleEnd>
              <RestartOnIdle>false</RestartOnIdle>
            </IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <WakeToRun>false</WakeToRun>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(command)}</Command>
              <Arguments>{SecurityElement.Escape(arguments)}</Arguments>
              <WorkingDirectory>{SecurityElement.Escape(workingDir)}</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;

    private static int RunSchtasks(string arguments, out string stdout)
    {
        stdout = "";
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process == null) return -1;
            stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(); } catch { }
                return -1;
            }
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return -1;
        }
    }
}
