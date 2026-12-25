using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>
/// After a window is moved, follows it for a while and logs every later change of its bounds, telling apart a drag by
/// the user (Windows reports the start and end of the move/size loop) from a change made without one (the application
/// itself, a keyboard snap, another tool). Runs on its own dedicated message-loop thread so out-of-context WinEvent
/// bursts never contend with the WPF UI thread.
/// </summary>
internal sealed class WindowWatch : IDisposable
{
    private const uint MoveSizeStart = 0x000A, MoveSizeEnd = 0x000B, LocationChange = 0x800B;
    private const uint SkipOwnProcess = 0x0002;
    internal static readonly TimeSpan Duration = TimeSpan.FromMinutes(3);
    private static readonly object threadSync = new();
    private static readonly Dictionary<nint, WindowWatch> active = new();
    private static Thread? watchThread;
    private static Dispatcher? watchDispatcher;

    private readonly nint hwnd;
    private readonly string tag;
    private readonly Native.WinEventProc callback;
    private readonly nint moveSizeHook, locationHook;
    private readonly DispatcherTimer settle, expire;
    private PixelRect last;
    private PixelRect dragStart;
    private bool dragging;
    private int changes;
    private bool disposed;

    private static Dispatcher? EnsureDispatcher()
    {
        lock (threadSync)
        {
            if (watchDispatcher != null && !watchDispatcher.HasShutdownStarted && !watchDispatcher.HasShutdownFinished)
                return watchDispatcher;

            using var ready = new ManualResetEventSlim();
            Dispatcher? created = null;
            var thread = new Thread(() =>
            {
                created = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "TelaPortatil.WindowWatch" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            ready.Wait();
            watchThread = thread;
            watchDispatcher = created;
            return watchDispatcher;
        }
    }

    /// <summary>Starts following <paramref name="hwnd"/>, replacing an earlier watch of the same window.</summary>
    internal static void Start(nint hwnd, PixelRect placed, string tag)
    {
        var dispatcher = EnsureDispatcher();
        if (dispatcher == null) return;
        try
        {
            dispatcher.BeginInvoke(() =>
            {
                if (active.Remove(hwnd, out var previous)) previous.Dispose("novo movimento");
                if (!Native.IsWindow(hwnd)) return;
                active[hwnd] = new WindowWatch(hwnd, placed, tag, dispatcher);
            });
        }
        catch (InvalidOperationException) { }
    }

    internal static void StopAll()
    {
        Dispatcher? dispatcher;
        Thread? thread;
        lock (threadSync)
        {
            dispatcher = watchDispatcher;
            thread = watchThread;
            watchDispatcher = null;
            watchThread = null;
        }
        if (dispatcher == null) return;
        try
        {
            if (!dispatcher.HasShutdownStarted)
            {
                if (dispatcher.CheckAccess())
                {
                    DisposeAll();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                }
                else
                {
                    using var done = new ManualResetEventSlim();
                    dispatcher.BeginInvoke(() =>
                    {
                        try { DisposeAll(); }
                        finally
                        {
                            done.Set();
                            dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                        }
                    });
                    done.Wait(TimeSpan.FromSeconds(2));
                }
            }
        }
        catch (InvalidOperationException) { }
        if (thread != null && thread != Thread.CurrentThread && thread.IsAlive)
            thread.Join(TimeSpan.FromMilliseconds(500));
    }

    private static void DisposeAll()
    {
        foreach (var watch in new List<WindowWatch>(active.Values)) watch.Dispose("app encerrado");
    }

    private WindowWatch(nint hwnd, PixelRect placed, string tag, Dispatcher dispatcher)
    {
        this.hwnd = hwnd;
        this.tag = tag;
        last = placed;
        callback = OnEvent;
        uint thread = Native.GetWindowThreadProcessId(hwnd, out uint process);
        moveSizeHook = Native.SetWinEventHook(MoveSizeStart, MoveSizeEnd, 0, callback, process, thread, SkipOwnProcess);
        locationHook = Native.SetWinEventHook(LocationChange, LocationChange, 0, callback, process, thread, SkipOwnProcess);
        settle = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
        settle.Tick += (_, _) => { settle.Stop(); ReportUnattended(); };
        expire = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = Duration };
        expire.Tick += (_, _) => Dispose();
        expire.Start();
        if (moveSizeHook == 0 || locationHook == 0) AppLog.Write($"{tag} vigia: o Windows recusou o gancho de eventos");
    }

    private void OnEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window != hwnd || objectId != 0) return;
        if (!Native.IsWindow(hwnd)) { Dispose("janela fechada"); return; }
        if (!Native.GetWindowRect(hwnd, out var rect)) return;
        var now = rect.Pixels;
        switch (eventType)
        {
            case MoveSizeStart:
                settle.Stop();
                if (now != last) ReportUnattended();
                dragging = true;
                dragStart = now;
                break;
            case MoveSizeEnd:
                dragging = false;
                if (now != dragStart)
                {
                    changes++;
                    AppLog.Write($"{tag} vigia: USUÁRIO {(now.Width == dragStart.Width && now.Height == dragStart.Height ? "arrastou" : "redimensionou")} " +
                        $"{AppLog.Describe(dragStart)} -> {AppLog.Describe(now)} dpi={Native.GetDpiForWindow(hwnd)}");
                }
                last = now;
                break;
            case LocationChange when !dragging:
                // Coalesce: an application resizing itself usually sends a burst of changes.
                settle.Stop();
                settle.Start();
                break;
        }
    }

    private void ReportUnattended()
    {
        if (!Native.IsWindow(hwnd) || !Native.GetWindowRect(hwnd, out var rect)) return;
        var now = rect.Pixels;
        if (now == last) return;
        changes++;
        AppLog.Write($"{tag} vigia: mudou SEM arrasto {AppLog.Describe(last)} -> {AppLog.Describe(now)} " +
            $"dpi={Native.GetDpiForWindow(hwnd)} maximizada={Native.IsZoomed(hwnd)} minimizada={Native.IsIconic(hwnd)} foco={ForegroundApp()}");
        last = now;
    }

    private static string ForegroundApp()
    {
        nint foreground = Native.GetForegroundWindow();
        if (foreground == 0) return "nenhum";
        Native.GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == Environment.ProcessId) return "TelaPortatil";
        return Desktop.ProcessName(pid);
    }

    public void Dispose() => Dispose($"fim dos {Duration.TotalMinutes:0} min");

    private void Dispose(string? reason)
    {
        if (disposed) return;
        disposed = true;
        if (active.TryGetValue(hwnd, out var current) && current == this) active.Remove(hwnd);
        settle.Stop();
        expire.Stop();
        if (moveSizeHook != 0) Native.UnhookWinEvent(moveSizeHook);
        if (locationHook != 0) Native.UnhookWinEvent(locationHook);
        if (reason != null) AppLog.Write($"{tag} vigia encerrado ({reason}): {changes} mudança(s) depois do movimento");
    }
}
