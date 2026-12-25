using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TelaPortatil;

public sealed record DisplayInfo(nint Handle, string Id, string Device, string Name, PixelRect Bounds, PixelRect Work, bool Primary, double Scale)
{
    public string ShortDevice => Device.Replace(@"\\.\", "");
    public string Label => string.IsNullOrEmpty(ShortDevice) || string.Equals(ShortDevice, Name, StringComparison.OrdinalIgnoreCase)
        ? $"{Name} · {Bounds.Width} × {Bounds.Height}{(Primary ? " · principal" : "")}"
        : $"{ShortDevice} · {Name} · {Bounds.Width} × {Bounds.Height}{(Primary ? " · principal" : "")}";
    public override string ToString() => Label;
}

/// <param name="DesktopId">Set only for windows listed from another virtual desktop.</param>
public sealed record DesktopWindow(nint Handle, uint ProcessId, string Title, string AppName, bool Minimized, string? DisplayId = null, bool CanMove = true,
    Guid? DesktopId = null);

public static class Desktop
{
    private readonly record struct RawMonitor(nint Handle, string Device, PixelRect Bounds, PixelRect Work, uint Flags, uint Dpi);
    private static readonly object displaysSync = new();
    private static RawMonitor[]? cachedRawMonitors;
    private static IReadOnlyList<DisplayInfo>? cachedDisplays;

    internal static void InvalidateDisplaysCache()
    {
        lock (displaysSync)
        {
            cachedRawMonitors = null;
            cachedDisplays = null;
        }
    }

    public static IReadOnlyList<DisplayInfo> Displays()
    {
        var raw = new List<RawMonitor>();
        Native.EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>(), Device = "" };
            if (!Native.GetMonitorInfo(monitor, ref info)) return true;
            Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _);
            raw.Add(new(monitor, info.Device, info.Monitor.Pixels, info.Work.Pixels, info.Flags, dpi));
            return true;
        }, 0);

        lock (displaysSync)
        {
            if (cachedRawMonitors != null && cachedDisplays != null &&
                raw.Count == cachedRawMonitors.Length &&
                SameRawMonitors(raw, cachedRawMonitors))
                return cachedDisplays;
        }

        var friendlyByGdi = FriendlyNamesByGdi();
        var result = new List<DisplayInfo>(raw.Count);
        foreach (var item in raw)
        {
            var device = new Native.DisplayDevice { Size = Marshal.SizeOf<Native.DisplayDevice>() };
            bool found = Native.EnumDisplayDevices(item.Device, 0, ref device, 1);
            string shortGdi = item.Device.Replace(@"\\.\", "");
            string? friendly = friendlyByGdi.TryGetValue(item.Device, out var fn) && !string.IsNullOrWhiteSpace(fn) ? fn : null;
            string? fallback = found && !string.IsNullOrWhiteSpace(device.Description) && !string.Equals(device.Description, "Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
                ? device.Description
                : null;
            string displayName = friendly ?? fallback ?? shortGdi;
            if (string.IsNullOrWhiteSpace(displayName)) displayName = "Monitor";
            result.Add(new(item.Handle, found && !string.IsNullOrEmpty(device.Id) ? device.Id : item.Device,
                item.Device, displayName, item.Bounds, item.Work, (item.Flags & 1) != 0, item.Dpi > 0 ? item.Dpi / 96.0 : 1));
        }
        var ordered = result.OrderByDescending(d => d.Primary).ThenBy(d => d.Bounds.X).ToArray();
        lock (displaysSync)
        {
            cachedRawMonitors = raw.ToArray();
            cachedDisplays = ordered;
        }
        return ordered;
    }

    private static bool SameRawMonitors(List<RawMonitor> current, RawMonitor[] previous)
    {
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i] != previous[i]) return false;
        }
        return true;
    }

    private static Dictionary<string, string> FriendlyNamesByGdi()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const uint qdcOnlyActivePaths = 2;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (Native.GetDisplayConfigBufferSizes(qdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
                return names;
            var paths = new Native.DisplayPath[pathCount];
            var modes = new Native.DisplayConfigMode[modeCount];
            int err = Native.QueryDisplayConfig(qdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (err == 122) continue;
            if (err != 0) return names;
            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var src = new Native.SourceName
                {
                    Header = new Native.DeviceHeader
                    {
                        Type = 1,
                        Size = (uint)Marshal.SizeOf<Native.SourceName>(),
                        Adapter = path.Source.Adapter,
                        Id = path.Source.Id
                    }
                };
                if (Native.GetSourceName(ref src) != 0 || string.IsNullOrWhiteSpace(src.GdiName)) continue;
                var tgt = new Native.TargetName
                {
                    Header = new Native.DeviceHeader
                    {
                        Type = 2,
                        Size = (uint)Marshal.SizeOf<Native.TargetName>(),
                        Adapter = path.Target.Adapter,
                        Id = path.Target.Id
                    }
                };
                if (Native.GetTargetName(ref tgt) == 0 && !string.IsNullOrWhiteSpace(tgt.FriendlyName))
                    names.TryAdd(src.GdiName, tgt.FriendlyName);
            }
            return names;
        }
        return names;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    internal static bool TryProcessPath(uint pid, char[] buffer, out int length)
    {
        length = 0;
        if (pid == 0 || buffer.Length == 0) return false;
        nint process = Native.OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == 0) return false;
        try
        {
            uint size = (uint)buffer.Length;
            if (!Native.QueryFullProcessImageNameW(process, 0, buffer, ref size) || size == 0) return false;
            length = (int)size;
            return true;
        }
        finally
        {
            Native.CloseHandle(process);
        }
    }

    internal static string ProcessName(uint pid, char[]? buffer = null)
    {
        if (pid == 0) return "Aplicativo";
        buffer ??= new char[512];
        if (TryProcessPath(pid, buffer, out int length))
        {
            ReadOnlySpan<char> span = buffer.AsSpan(0, length);
            int slash = span.LastIndexOf('\\');
            if (slash >= 0) span = span[(slash + 1)..];
            int dot = span.LastIndexOf('.');
            if (dot > 0) span = span[..dot];
            if (span.Length > 0) return new string(span);
        }
        try { using var process = Process.GetProcessById((int)pid); return process.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return "Aplicativo"; }
    }

    public static string Title(nint hwnd) => ReadTitle(hwnd, new StringBuilder(1024));

    private static string ReadTitle(nint hwnd, StringBuilder buffer)
    {
        buffer.Clear();
        int length = Native.GetWindowText(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : "";
    }

    public static bool IsExternal(nint hwnd) => IsExternal(hwnd, null, out _);

    private static bool IsExternal(nint hwnd, StringBuilder? classBuffer, out uint pid)
    {
        pid = 0;
        if (hwnd == 0 || !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd)) return false;
        Native.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == Environment.ProcessId) return false;
        classBuffer ??= new StringBuilder(256);
        classBuffer.Clear();
        int length = Native.GetClassName(hwnd, classBuffer, classBuffer.Capacity);
        if (length <= 0) return true;
        return !Equals(classBuffer, "Shell_TrayWnd") &&
               !Equals(classBuffer, "Shell_SecondaryTrayWnd") &&
               !Equals(classBuffer, "Progman") &&
               !Equals(classBuffer, "WorkerW");
    }

    private static bool Equals(StringBuilder buffer, ReadOnlySpan<char> value)
    {
        if (buffer.Length != value.Length) return false;
        for (int i = 0; i < value.Length; i++)
            if (buffer[i] != value[i]) return false;
        return true;
    }

    public static IReadOnlyList<DesktopWindow> Windows() => Windows(Displays());

    public static IReadOnlyList<DesktopWindow> Windows(IReadOnlyList<DisplayInfo> displays) => EnumerateWindows(displays, 0);

    internal static IReadOnlyList<DesktopWindow> SwitcherWindows(IReadOnlyList<DisplayInfo> displays, nint panel) =>
        EnumerateWindows(displays, panel);

    /// <summary>
    /// Windows on other virtual desktops: Explorer cloaks them (DWM_CLOAKED_SHELL) instead of hiding them, so they are
    /// the cloaked candidates whose desktop is known. Each gets its <see cref="DesktopWindow.DesktopId"/>.
    /// </summary>
    internal static IReadOnlyList<DesktopWindow> WindowsOnOtherDesktops(
        IReadOnlyList<DisplayInfo> displays, nint panel, Func<nint, Guid?> desktopOf, Guid current)
    {
        var found = new Dictionary<nint, Guid>();
        var windows = EnumerateWindows(displays, panel, (hwnd, cloaked) =>
        {
            if (cloaked != DwmCloakedShell || desktopOf(hwnd) is not { } desktop || desktop == current) return false;
            found[hwnd] = desktop;
            return true;
        });
        return windows.Select(window => window with { DesktopId = found[window.Handle] }).ToArray();
    }

    private const int DwmCloakedShell = 2;

    /// <param name="accept">Decides on cloaked windows (hwnd, DWMWA_CLOAKED value); without it they are skipped.</param>
    private static IReadOnlyList<DesktopWindow> EnumerateWindows(IReadOnlyList<DisplayInfo> displays, nint panel, Func<nint, int, bool>? accept = null)
    {
        var windows = new List<DesktopWindow>();
        var classBuffer = new StringBuilder(256);
        var titleBuffer = new StringBuilder(1024);
        var pathBuffer = new char[512];
        var processNames = new Dictionary<uint, string>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || !Native.IsWindowVisible(hwnd)) return true;
            if (Native.GetWindow(hwnd, 4) != 0 || (Native.GetWindowLongPtrW(hwnd, -20).ToInt64() & 0x80) != 0) return true;
            bool isPanel = hwnd == panel;
            uint pid;
            if (isPanel) Native.GetWindowThreadProcessId(hwnd, out pid);
            else if (!IsExternal(hwnd, classBuffer, out pid)) return true;
            if (Native.DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) != 0) cloaked = 0;
            if (accept == null ? cloaked != 0 : !accept(hwnd, cloaked)) return true;
            string title = ReadTitle(hwnd, titleBuffer);
            if (string.IsNullOrWhiteSpace(title)) return true;
            if (!processNames.TryGetValue(pid, out string? app))
            {
                app = ProcessName(pid, pathBuffer);
                processNames[pid] = app;
            }
            string? displayId = FindDisplay(hwnd, displays)?.Id;
            windows.Add(new(hwnd, pid, title, app, Native.IsIconic(hwnd), displayId, CanMove: !isPanel));
            return true;
        }, 0);
        return windows;
    }

    /// <summary>
    /// Width / height of the window as the user sees it (its restored size when minimized), so an Alt+Tab card can
    /// take the window's shape; null when the handle is not a window.
    /// </summary>
    internal static double? WindowAspect(nint hwnd)
    {
        Native.Rect rect;
        if (Native.IsIconic(hwnd))
        {
            var placement = new Native.WindowPlacement { Length = Marshal.SizeOf<Native.WindowPlacement>() };
            if (!Native.GetWindowPlacement(hwnd, ref placement)) return null;
            rect = placement.Normal;
        }
        else if (!Native.GetWindowRect(hwnd, out rect)) return null;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        return width > 0 && height > 0 ? (double)width / height : null;
    }

    public static DisplayInfo? FindDisplay(nint hwnd, IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count == 0) return null;
        nint monitor = Native.MonitorFromWindow(hwnd, 2);
        if (monitor != 0)
        {
            var matched = displays.FirstOrDefault(d => d.Handle == monitor);
            if (matched != null) return matched;
        }
        if (Native.GetWindowRect(hwnd, out var rect))
        {
            var r = rect.Pixels;
            int cx = r.X + r.Width / 2;
            int cy = r.Y + r.Height / 2;
            return displays.FirstOrDefault(d => cx >= d.Bounds.X && cx < d.Bounds.Right && cy >= d.Bounds.Y && cy < d.Bounds.Bottom);
        }
        return null;
    }

    public static DisplayInfo? DisplayAtCursor(IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count == 0) return null;
        if (Native.GetCursorPos(out var pt))
        {
            nint monitor = Native.MonitorFromPoint(pt, 2);
            var matched = displays.FirstOrDefault(d => d.Handle == monitor);
            if (matched != null) return matched;
        }
        return displays.FirstOrDefault(d => d.Primary) ?? displays[0];
    }

    private const int ShowWithoutActivation = 4, MaximizeWindow = 3;
    private const uint AsyncPosition = 0x4000, NoActivate = 0x0010, NoZOrder = 0x0004;
    private static readonly TimeSpan WindowResponseLimit = TimeSpan.FromMilliseconds(650);
    private static readonly ConcurrentDictionary<nint, byte> MovingWindows = new();
    private static int moveCounter;

    internal static nint RootOwner(nint hwnd) =>
        hwnd != 0 && Native.GetAncestor(hwnd, 3) is var owner && owner != 0 ? owner : hwnd;

    /// <summary>
    /// Windows only lets the process that sent the latest input bring a window to the front. The Alt+Tab keys
    /// are swallowed by our hook, so that input still belongs to the app the user was in. Unlocks foreground
    /// lock, allows this process to set foreground, and injects a harmless mask key (which also clears any
    /// Alt-activated menu loop), falling back to an empty mouse input.
    /// </summary>
    internal static bool ClaimForegroundRight()
    {
        Native.LockSetForegroundWindow(2); // LSFW_UNLOCK
        Native.AllowSetForegroundWindow(unchecked((uint)Environment.ProcessId));
        var maskInputs = new[]
        {
            VirtualDesktops.Key(AltTabHook.MenuMaskKey, 0),
            VirtualDesktops.Key(AltTabHook.MenuMaskKey, 2)
        };
        if (Native.SendInput((uint)maskInputs.Length, maskInputs, Marshal.SizeOf<Native.Input>()) == maskInputs.Length)
            return true;
        var input = new[] { new Native.Input { Type = 0 } }; // INPUT_MOUSE fallback
        return Native.SendInput(1, input, Marshal.SizeOf<Native.Input>()) == 1;
    }

    internal static bool TryFocusWindow(nint hwnd, bool allowPending = false)
    {
        if (hwnd == 0) return false;
        if (IsForeground(hwnd)) return true;

        bool setOk = Native.SetForegroundWindow(hwnd);
        if (IsForeground(hwnd)) return true;

        ClaimForegroundRight();
        Native.BringWindowToTop(hwnd);
        setOk |= Native.SetForegroundWindow(hwnd);
        if (IsForeground(hwnd)) return true;

        nint current = Native.GetForegroundWindow();
        uint currentThread = current != 0 ? Native.GetWindowThreadProcessId(current, out _) : 0;
        uint thisThread = Native.GetCurrentThreadId();
        if (current != 0 && currentThread != 0 && currentThread != thisThread &&
            Native.SendMessageTimeoutW(current, 0, 0, 0, 0x0002 /* SMTO_ABORTIFHUNG */, 40, out _) != 0 &&
            Native.AttachThreadInput(thisThread, currentThread, true))
        {
            try
            {
                ClaimForegroundRight();
                Native.BringWindowToTop(hwnd);
                setOk |= Native.SetForegroundWindow(hwnd);
            }
            finally
            {
                Native.AttachThreadInput(thisThread, currentThread, false);
            }
        }
        return IsForeground(hwnd) || (allowPending && setOk);
    }

    internal static Task ActivateAsync(DesktopWindow window, nint panel, nint origin,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ActivateWindowAsync(window, panel, origin, cancellationToken), cancellationToken);

    internal static async Task<bool> RequestCloseAsync(DesktopWindow window, nint panel, CancellationToken cancellationToken)
    {
        const uint CloseMessage = 0x0010; // WM_CLOSE
        cancellationToken.ThrowIfCancellationRequested();
        CheckWindow(window, panel);
        // Allow the target to show a save or confirmation prompt in front of the switcher.
        Native.AllowSetForegroundWindow(window.ProcessId);
        if (!Native.PostMessageW(window.Handle, CloseMessage, 0, 0))
            throw new InvalidOperationException("O Windows não permitiu fechar esta janela.");

        long started = Environment.TickCount64;
        while (Native.IsWindowVisible(window.Handle) &&
               Native.GetWindowThreadProcessId(window.Handle, out uint process) != 0 && process == window.ProcessId)
        {
            if (Environment.TickCount64 - started >= WindowResponseLimit.TotalMilliseconds) return false;
            await Task.Delay(30, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private static async Task ActivateWindowAsync(DesktopWindow window, nint panel, nint origin,
        CancellationToken cancellationToken)
    {
        CheckActivationContext();
        CheckWindow(window, panel);
        CheckResponsive(window.Handle);
        CheckActivationContext();

        if (Native.IsIconic(window.Handle))
        {
            await ChangeShowStateAsync(window, ShowWithoutActivation, () => !Native.IsIconic(window.Handle),
                "A janela não saiu do estado minimizado.", panel, cancellationToken).ConfigureAwait(false);
        }

        CheckActivationContext();
        CheckWindow(window, panel);
        if (!IsForeground(window.Handle))
        {
            bool allowed = Native.SetForegroundWindow(window.Handle);
            if (!allowed && !IsForeground(window.Handle))
            {
                ClaimForegroundRight();
                allowed = Native.SetForegroundWindow(window.Handle);
            }
            if (!allowed && !IsForeground(window.Handle))
                allowed = TryFocusWindow(window.Handle, allowPending: true);
            if (!allowed && !IsForeground(window.Handle))
                throw new InvalidOperationException("O Windows não permitiu focar esta janela.");
        }

        await WaitForWindowAsync(window, () => IsForeground(window.Handle),
            "O Windows não confirmou o foco desta janela.", panel, cancellationToken).ConfigureAwait(false);

        void CheckActivationContext()
        {
            cancellationToken.ThrowIfCancellationRequested();
            nint foreground = Native.GetForegroundWindow();
            if (origin != 0 && foreground != origin && RootOwner(foreground) != RootOwner(origin) && !IsForeground(window.Handle))
                throw new OperationCanceledException();
        }
    }

    private static bool IsForeground(nint hwnd)
    {
        nint foreground = Native.GetForegroundWindow();
        return foreground != 0 && (foreground == hwnd || Native.GetAncestor(foreground, 3) == hwnd);
    }

    private static void CheckWindow(DesktopWindow window, nint panel = 0)
    {
        Native.GetWindowThreadProcessId(window.Handle, out uint process);
        bool eligible = window.CanMove ? IsExternal(window.Handle)
            : panel != 0 && panel == window.Handle && Native.IsWindowVisible(panel);
        if (!eligible || process != window.ProcessId)
            throw new InvalidOperationException("Essa janela já foi fechada. Atualize a lista.");
    }

    private static void CheckResponsive(nint handle)
    {
        const uint Block = 0x0001, AbortIfHung = 0x0002, ErrorOnExit = 0x0020;
        if (Native.SendMessageTimeoutW(handle, 0, 0, 0, Block | AbortIfHung | ErrorOnExit, 100, out _) == 0)
            throw new InvalidOperationException("A janela não respondeu. Tente novamente quando o aplicativo voltar a responder.");
    }

    private static Task ChangeShowStateAsync(DesktopWindow window, int showCommand, Func<bool> completed, string failure,
        nint panel = 0, CancellationToken cancellationToken = default)
    {
        if (!Native.ShowWindowAsync(window.Handle, showCommand))
            throw new InvalidOperationException(failure);
        return WaitForWindowAsync(window, completed, failure, panel, cancellationToken);
    }

    private static async Task WaitForWindowAsync(DesktopWindow window, Func<bool> completed, string failure,
        nint panel = 0, CancellationToken cancellationToken = default)
    {
        long started = Environment.TickCount64;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckWindow(window, panel);
            if (completed()) return;
            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
        } while (Environment.TickCount64 - started < WindowResponseLimit.TotalMilliseconds);
        throw new InvalidOperationException(failure);
    }

    private const int MaxIconCache = 128;
    private static readonly nint[] IconTypes = [2 /* ICON_SMALL2 */, 0 /* ICON_SMALL */, 1 /* ICON_BIG */];
    private static readonly Dictionary<string, ImageSource?> ProcessIconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(nint Hwnd, uint Pid, nint HIcon), ImageSource> WindowHIconCache = new();

    public static ImageSource? WindowIcon(nint hwnd, uint pid)
    {
        if (pid == 0) return null;
        nint hIcon = 0;
        if (hwnd != 0)
        {
            if (Native.GetWindowThreadProcessId(hwnd, out uint currentProcess) == 0 || currentProcess != pid) return null;
            const uint wmGetIcon = 0x007F;
            foreach (nint iconType in IconTypes)
            {
                if (Native.SendMessageTimeoutW(hwnd, wmGetIcon, iconType, 0, 2 /* SMTO_ABORTIFHUNG */, 35, out hIcon) != 0 && hIcon != 0)
                    break;
                hIcon = 0;
            }
            if (hIcon == 0) hIcon = Native.GetClassLongPtrW(hwnd, -34 /* GCLP_HICONSM */);
            if (hIcon == 0) hIcon = Native.GetClassLongPtrW(hwnd, -14 /* GCLP_HICON */);
        }
        if (hIcon != 0)
        {
            var key = (hwnd, pid, hIcon);
            lock (WindowHIconCache)
            {
                if (WindowHIconCache.TryGetValue(key, out var cached)) return cached;
            }
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                source.Freeze();
                lock (WindowHIconCache)
                {
                    if (WindowHIconCache.Count >= MaxIconCache) WindowHIconCache.Clear();
                    WindowHIconCache[key] = source;
                }
                return source;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException) { }
        }

        try
        {
            char[] pathBuffer = new char[512];
            string? path = TryProcessPath(pid, pathBuffer, out int pathLength)
                ? new string(pathBuffer, 0, pathLength)
                : GetMainModulePath(pid);
            if (string.IsNullOrEmpty(path)) return null;
            lock (ProcessIconCache)
            {
                if (ProcessIconCache.TryGetValue(path, out var cached)) return cached;
            }
            ImageSource? extracted = null;
            using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
            {
                if (icon != null)
                {
                    extracted = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    extracted.Freeze();
                }
            }
            lock (ProcessIconCache)
            {
                if (ProcessIconCache.Count >= 64) ProcessIconCache.Clear();
                ProcessIconCache[path] = extracted;
            }
            return extracted;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException or COMException)
        {
            return null;
        }
    }

    private static string? GetMainModulePath(uint pid)
    {
        using var process = Process.GetProcessById((int)pid);
        return process.MainModule?.FileName;
    }

    internal static Task<DisplayInfo> MoveAsync(DesktopWindow window, DisplayInfo display, bool maximize) =>
        Task.Run(() => MoveWindowAsync(window, display, maximize));

    private static async Task<DisplayInfo> MoveWindowAsync(DesktopWindow window, DisplayInfo requested, bool maximize)
    {
        int id = Interlocked.Increment(ref moveCounter);
        string tag = $"mover#{id} app={window.AppName} hwnd={window.Handle:X}";
        long started = Environment.TickCount64;
        string Elapsed() => $"{Environment.TickCount64 - started} ms";
        if (!MovingWindows.TryAdd(window.Handle, 0))
        {
            AppLog.Write($"{tag} recusado: já existe uma movimentação em andamento");
            throw new InvalidOperationException("Já existe uma movimentação em andamento para esta janela.");
        }

        try
        {
            CheckWindow(window);
            CheckResponsive(window.Handle);
            var displays = Displays();
            var display = displays.FirstOrDefault(candidate => candidate.Id == requested.Id)
                ?? throw new InvalidOperationException("A tela escolhida foi desconectada.");
            var sourceDisplay = FindDisplay(window.Handle, displays);
            bool wasMaximized = Native.IsZoomed(window.Handle);
            bool wasMinimized = Native.IsIconic(window.Handle);
            if (wasMinimized)
            {
                await ChangeShowStateAsync(window, ShowWithoutActivation, () => !Native.IsIconic(window.Handle),
                    "A janela não saiu do estado minimizado.").ConfigureAwait(false);
                wasMaximized |= Native.IsZoomed(window.Handle);
            }
            if (Native.IsZoomed(window.Handle))
            {
                await ChangeShowStateAsync(window, ShowWithoutActivation, () => !Native.IsZoomed(window.Handle),
                    "A janela não saiu do estado maximizado.").ConfigureAwait(false);
            }

            // A restore can wait for another application. Resolve the monitor again before using its coordinates.
            if (wasMinimized || wasMaximized)
            {
                displays = Displays();
                display = displays.FirstOrDefault(candidate => candidate.Id == requested.Id)
                    ?? throw new InvalidOperationException("A tela escolhida foi desconectada.");
                sourceDisplay = FindDisplay(window.Handle, displays);
            }

            PixelRect original = ReadWindowRect(window.Handle);
            double sourceScale = sourceDisplay?.Scale ?? display.Scale;
            PixelRect target = Placement.MoveBetweenScreens(original, sourceScale, display.Scale, display.Work);
            AppLog.Write($"{tag} de [{(sourceDisplay == null ? "?" : AppLog.Describe(sourceDisplay))}] para [{AppLog.Describe(display)}] " +
                $"janela={AppLog.Describe(original)} dpi={Native.GetDpiForWindow(window.Handle)} minimizada={wasMinimized} maximizada={wasMaximized} " +
                $"maximizar={maximize} alvo={AppLog.Describe(target)}");
            if (Math.Abs(sourceScale - display.Scale) > 0.01 && sourceDisplay?.Handle != display.Handle)
            {
                // Crossing to a screen with another scale makes Windows send WM_DPICHANGED, and the application
                // rescales whatever rectangle it was given, keeping its top-left corner (Chromium/Electron apply the
                // suggested rect). Handing it the final size gets it scaled twice (the "flattened" window), and a
                // second call racing with the DPI change leaves the application with inconsistent bounds. So hand it
                // the final position with the pre-rescale size, let it finish its DPI change, and only then correct
                // whatever is left on the same screen. Windows picks the new DPI from the screen holding most of the
                // rectangle; if the pre-rescale size spills mostly elsewhere, land inside the target instead (the
                // window then shows a wrong size for a moment, but still ends right).
                PixelRect landing = Placement.BeforeRescale(target, sourceScale, display.Scale);
                bool preScaled = MonitorFromRect(landing) == display.Handle;
                if (!preScaled) landing = Placement.Center(original, display.Work);
                AppLog.Write($"{tag} fase 1 ({(preScaled ? "pouso pré-escala" : "pouso dentro da tela")}) {AppLog.Describe(landing)}");
                await PositionWindowAsync(window, display, landing, original).ConfigureAwait(false);
                PixelRect afterLanding = ReadWindowRect(window.Handle);
                await WaitForStableRectAsync(window).ConfigureAwait(false);
                CheckResponsive(window.Handle);
                original = ReadWindowRect(window.Handle);
                AppLog.Write($"{tag} fase 1 pousou {AppLog.Describe(afterLanding)}, estabilizou {AppLog.Describe(original)} dpi={Native.GetDpiForWindow(window.Handle)} em {Elapsed()}");
            }
            await PositionWindowAsync(window, display, target, original).ConfigureAwait(false);
            PixelRect placed = ReadWindowRect(window.Handle);
            AppLog.Write($"{tag} {(placed == target ? "ok" : "DIFERENTE do alvo")}: {AppLog.Describe(placed)} dpi={Native.GetDpiForWindow(window.Handle)} em {Elapsed()}");

            if (maximize || wasMaximized)
            {
                await ChangeShowStateAsync(window, MaximizeWindow,
                    () => Native.IsZoomed(window.Handle) && Native.MonitorFromWindow(window.Handle, 2) == display.Handle,
                    "A janela foi movida, mas o Windows não confirmou a maximização.").ConfigureAwait(false);
                placed = ReadWindowRect(window.Handle);
                AppLog.Write($"{tag} maximizada {AppLog.Describe(placed)}");
            }
            else
            {
                _ = WatchAfterMoveAsync(window.Handle, placed, tag);
            }
            if (AppLog.Enabled)
                WindowWatch.Start(window.Handle, placed, tag);
            return display;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            AppLog.Write($"{tag} falhou em {Elapsed()}: {ex.Message}");
            throw;
        }
        finally
        {
            MovingWindows.TryRemove(window.Handle, out _);
        }
    }

    private static Task PositionWindowAsync(DesktopWindow window, DisplayInfo display, PixelRect target, PixelRect original)
    {
        if (target == original && Native.MonitorFromWindow(window.Handle, 2) == display.Handle)
            return Task.CompletedTask;

        if (!Native.SetWindowPos(window.Handle, 0, target.X, target.Y, target.Width, target.Height, AsyncPosition | NoActivate | NoZOrder))
            throw new InvalidOperationException("O aplicativo não permitiu mover a janela. Ele pode estar executando como administrador.");

        return WaitForWindowAsync(window,
            () => Native.MonitorFromWindow(window.Handle, 2) == display.Handle && ReadWindowRect(window.Handle) != original,
            "O aplicativo não confirmou a movimentação da janela.");
    }

    /// <summary>
    /// Some applications adjust their own bounds a moment after a DPI change (or restore saved bounds). Log whether the
    /// window still has the size we left it with, so a later resize shows up in the log instead of going unnoticed.
    /// </summary>
    private static async Task WatchAfterMoveAsync(nint hwnd, PixelRect placed, string tag)
    {
        await Task.Delay(1500).ConfigureAwait(false);
        if (!Native.IsWindow(hwnd) || !Native.GetWindowRect(hwnd, out var rect)) return;
        var now = rect.Pixels;
        AppLog.Write(now == placed
            ? $"{tag} estável após 1,5 s"
            : $"{tag} MUDOU após 1,5 s: {AppLog.Describe(placed)} -> {AppLog.Describe(now)} dpi={Native.GetDpiForWindow(hwnd)}");
    }

    /// <summary>Waits until the window stops resizing itself (e.g. while it handles WM_DPICHANGED).</summary>
    private static async Task WaitForStableRectAsync(DesktopWindow window)
    {
        const int StableReads = 4;
        PixelRect last = ReadWindowRect(window.Handle);
        int stable = 0;
        long started = Environment.TickCount64;
        while (stable < StableReads && Environment.TickCount64 - started < WindowResponseLimit.TotalMilliseconds)
        {
            await Task.Delay(30).ConfigureAwait(false);
            CheckWindow(window);
            PixelRect current = ReadWindowRect(window.Handle);
            stable = current == last ? stable + 1 : 0;
            last = current;
        }
    }

    private static nint MonitorFromRect(PixelRect r)
    {
        var rect = new Native.Rect { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom };
        return Native.MonitorFromRect(ref rect, 0);
    }

    private static PixelRect ReadWindowRect(nint hwnd) =>
        Native.GetWindowRect(hwnd, out var rect) ? rect.Pixels :
            throw new InvalidOperationException("Não foi possível ler a posição da janela.");
}

public sealed class KeyboardSender
{
    public nint LastTarget { get; private set; }
    private uint lastProcess;
    public void ObserveForeground()
    {
        nint hwnd = Native.GetForegroundWindow();
        if (!Desktop.IsExternal(hwnd)) return;
        LastTarget = hwnd;
        Native.GetWindowThreadProcessId(hwnd, out lastProcess);
    }
    public string TargetTitle => LastTarget == 0 ? "Toque em um campo de texto para digitar" : Desktop.Title(LastTarget);

    public void Text(string text) => Replace(0, text);
    /// <summary>Sent as one batch, so nothing typed elsewhere can land between erasing and typing.</summary>
    public void Replace(int backspaces, string text)
    {
        var inputs = new List<Native.Input>();
        for (int i = 0; i < backspaces; i++)
        {
            inputs.Add(Key(0x08, 0, 0));
            inputs.Add(Key(0x08, 0, 2));
        }
        foreach (char character in text)
        {
            inputs.Add(Key(0, character, 4));
            inputs.Add(Key(0, character, 4 | 2));
        }
        Send(inputs.ToArray());
    }
    public void Press(ushort key, bool ctrl = false)
    {
        uint flags = key is >= 0x21 and <= 0x2E ? 1u : 0u;
        var inputs = new List<Native.Input>();
        if (ctrl) inputs.Add(Key(0x11, 0, 0));
        inputs.Add(Key(key, 0, flags)); inputs.Add(Key(key, 0, flags | 2));
        if (ctrl) inputs.Add(Key(0x11, 0, 2));
        Send(inputs.ToArray());
    }
    private static Native.Input Key(ushort vk, ushort scan, uint flags) => new()
    { Type = 1, Data = new Native.InputUnion { Keyboard = new Native.KeyboardInput { Vk = vk, Scan = scan, Flags = flags } } };

    private void Send(Native.Input[] inputs)
    {
        ObserveForeground();
        Native.GetWindowThreadProcessId(LastTarget, out uint pid);
        if (!Desktop.IsExternal(LastTarget) || pid != lastProcess) throw new InvalidOperationException("Toque primeiro no campo em que deseja digitar.");
        foreach (int modifier in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
            if ((Native.GetAsyncKeyState(modifier) & 0x8000) != 0) throw new InvalidOperationException("Solte as teclas do teclado físico e tente novamente.");
        if (Native.GetForegroundWindow() != LastTarget && !Native.SetForegroundWindow(LastTarget))
            throw new InvalidOperationException("Toque no campo de texto novamente para continuar.");
        if (Native.GetForegroundWindow() != LastTarget) throw new InvalidOperationException("O aplicativo de destino não recebeu o foco.");
        if (Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>()) != inputs.Length)
            throw new InvalidOperationException("O Windows bloqueou a digitação. Campos protegidos e aplicativos como administrador podem não aceitar este teclado.");
    }
}
