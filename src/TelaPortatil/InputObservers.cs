using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace TelaPortatil;

/// <summary>Asynchronous focus notifications; no global UI Automation subscription.</summary>
internal sealed class FocusObserver : IDisposable
{
    private readonly Native.WinEventProc callback;
    private nint focus, foreground;
    internal FocusObserver(Action changed, bool foregroundOnly = false)
    {
        callback = (_, _, _, _, _, _, _) => changed();
        // OUTOFCONTEXT: Windows queues these notifications, outside the input chain.
        if (!foregroundOnly)
            focus = Native.SetWinEventHook(InputMessages.FocusEvent, InputMessages.FocusEvent, 0, callback, 0, 0, 0);
        foreground = Native.SetWinEventHook(InputMessages.ForegroundEvent, InputMessages.ForegroundEvent, 0, callback, 0, 0, 0);
        if ((!foregroundOnly && focus == 0) || foreground == 0)
        {
            Dispose();
            throw new Win32Exception("Não foi possível observar mudanças de foco.");
        }
    }
    public void Dispose()
    {
        if (focus != 0) { Native.UnhookWinEvent(focus); focus = 0; }
        if (foreground != 0) { Native.UnhookWinEvent(foreground); foreground = 0; }
    }
}

internal readonly record struct PointerObservation(int Message, int X, int Y, ulong ExtraInfo, long Timestamp);

/// <summary>The compatibility hook has its own message pump. Its callback only copies
/// relevant input and posts it; UI, HID parsing, logging and UIA never run on this thread.</summary>
internal sealed class MouseObserver : IDisposable
{
    private static readonly int MouseExtraInfoOffset =
        (int)Marshal.OffsetOf<Native.MouseHookData>(nameof(Native.MouseHookData.ExtraInfo));
    private readonly Native.MouseHookProc callback;
    private readonly Dispatcher target;
    private readonly Action<PointerObservation> observe;
    private readonly PointerEventQueue pending = new();
    private readonly Action drain;
    private readonly Thread thread;
    private Dispatcher pump = null!;
    private nint hook;
    private volatile bool disposed;
    internal int ThreadId { get; private set; }
    internal bool Installed => hook != 0;
    internal System.Threading.Tasks.Task ProbeAsync() => pump.InvokeAsync(() => { }).Task;

    internal MouseObserver(Dispatcher target, Action<PointerObservation> observe)
    {
        this.target = target; this.observe = observe;
        drain = Drain;
        callback = Receive;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            ThreadId = Environment.CurrentManagedThreadId;
            pump = Dispatcher.CurrentDispatcher;
            hook = Native.SetWindowsHookExW(InputMessages.LowLevelMouseHook, callback, Native.GetModuleHandle(null), 0);
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "TelaPortatil.MouseObserver" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        ready.Wait(); // Only hook installation; no provider/UI work on the pump.
        if (hook == 0) { Dispose(); throw new Win32Exception("Não foi possível observar o toque compatível."); }
    }

    internal static bool Relevant(int message, ulong extraInfo) =>
        message is InputMessages.LeftDown or InputMessages.LeftUp or InputMessages.RightDown or InputMessages.MiddleDown or InputMessages.XDown ||
        (message == InputMessages.MouseMove && TouchActivationGate.IsTouch(extraInfo));

    private nint Receive(int code, nint message, nint data)
    {
        // Wheel, horizontal wheel and all unneeded messages take the immediate path.
        if (code >= 0 && !disposed && message is >= InputMessages.MouseMove and <= InputMessages.XDown &&
            message != InputMessages.Wheel)
        {
            ulong extraInfo = (ulong)(nuint)Marshal.ReadIntPtr(data, MouseExtraInfoOffset);
            if (Relevant((int)message, extraInfo))
            {
                int x = Marshal.ReadInt32(data, 0);
                int y = Marshal.ReadInt32(data, 4);
                var item = new PointerObservation((int)message, x, y, extraInfo, Environment.TickCount64);
                if (pending.Enqueue(item)) PostDrain();
            }
        }
        return Native.CallNextHookEx(0, code, message, data);
    }

    private void PostDrain()
    {
        if (disposed || target.HasShutdownStarted) { pending.Clear(); return; }
        // Match focus-result delivery priority: a mouse cancellation already
        // queued must not be overtaken by a later automatic-keyboard result.
        try { target.BeginInvoke(DispatcherPriority.Normal, drain); }
        catch (InvalidOperationException) { pending.Clear(); }
    }
    private void Drain()
    {
        // Yield between batches so a burst cannot monopolize the UI dispatcher.
        for (int i = 0; i < 64 && !disposed && pending.TryTake(out var item); i++) observe(item);
        if (disposed) { pending.Clear(); return; }
        if (pending.CompleteBatch()) PostDrain();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pending.Clear();
        if (hook != 0) { Native.UnhookWindowsHookEx(hook); hook = 0; }
        pump.BeginInvokeShutdown(DispatcherPriority.Send);
        // No join: shutting down must never depend on the UI message queue.
    }
}

/// <summary>Fallback for legacy promoted touch. Native HID decisions take precedence.</summary>
internal sealed class PromotedTouchGesture
{
    private readonly RawTouchGesture gesture = new();
    private bool active;
    internal void Clear() { gesture.Clear(); active = false; }
    internal (int X, int Y)? Observe(PointerObservation input)
    {
        if (!TouchActivationGate.IsTouch(input.ExtraInfo)) { Clear(); return null; }
        if (input.Message == InputMessages.LeftDown) { Clear(); active = true; }
        if (!active) return null;
        if (input.Message is InputMessages.MouseMove or InputMessages.LeftDown)
            return gesture.Update(0, true, input.X, input.Y, input.Timestamp);
        if (input.Message != InputMessages.LeftUp) { Clear(); return null; }
        // MouseUp coordinates are valid (unlike zeroed HID release reports).
        gesture.Update(0, true, input.X, input.Y, input.Timestamp);
        active = false;
        return gesture.Update(0, false, input.X, input.Y, input.Timestamp);
    }
}
