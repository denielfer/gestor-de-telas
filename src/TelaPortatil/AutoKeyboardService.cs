using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace TelaPortatil;

public sealed record FocusedField(string Id, Rect Bounds, nint Window);

/// <summary>Observes focus and pointer clicks. Never moves the cursor, suppresses input,
/// reads field contents, or changes focus. UI Automation lives on a separate MTA thread.</summary>
public sealed class AutoKeyboardService : IDisposable
{
    private sealed record Request(long Revision, Point? Selection, TouchSelection? Touch);
    private readonly BlockingCollection<Request> requests = new(1);
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer settleTimer;
    private Request? pendingRequest;
    private readonly Action<FocusedField?, Point?> onFocus;
    private readonly TouchActivationGate touchGate = new();
    private readonly Action<string> onError;
    private readonly PromotedTouchGesture promotedTouch = new();
    private FocusObserver? focusObserver;
    private MouseObserver? mouseObserver;
    private RawTouchInput? rawTouch;
    private bool trackFocus;
    internal bool Observing => mouseObserver != null || rawTouch != null || focusObserver != null;
    private volatile bool disposed, enabled;
    private long revision;

    public AutoKeyboardService(Dispatcher dispatcher, Action<FocusedField?, Point?> onFocus, Action<string> onError)
    {
        this.dispatcher = dispatcher; this.onFocus = onFocus; this.onError = onError;
        settleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        { Interval = TimeSpan.FromMilliseconds(160) };
        settleTimer.Tick += (_, _) =>
        {
            settleTimer.Stop();
            var request = pendingRequest; pendingRequest = null;
            if (request != null) Enqueue(request);
        };
        var worker = new Thread(Work) { IsBackground = true, Name = "TelaPortatil.TextFocus" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public void SetEnabled(bool value)
    {
        dispatcher.VerifyAccess();
        if (disposed || enabled == value) return;
        enabled = value;
        CancelPendingTouch();
        if (!value) { StopObserving(); return; }
        try
        {
            rawTouch = new RawTouchInput(ObserveTouch, CancelPendingTouch) { Enabled = true };
            focusObserver = new FocusObserver(NotifyFocusChanged);
            mouseObserver = new MouseObserver(dispatcher, ObserveClick);
            InputTrace.Write($"auto observers enabled raw={rawTouch.Registered} hookThread={mouseObserver.ThreadId}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            enabled = false; StopObserving();
            onError("A detecção automática não está disponível. Use o botão Abrir teclado.");
        }
    }

    public void SetKeyboardVisible(bool value) { trackFocus = value; if (!value) CancelPendingTouch(); }
    internal void NotifyFocusChanged() => Schedule(null, true);
    internal long ScheduledInspections { get; private set; }

    private void StopObserving()
    {
        mouseObserver?.Dispose(); mouseObserver = null;
        focusObserver?.Dispose(); focusObserver = null;
        rawTouch?.Dispose(); rawTouch = null;
        promotedTouch.Clear();
        InputTrace.Write("auto observers stopped");
    }

    public void CancelPendingTouch()
    {
        settleTimer.Stop(); pendingRequest = null;
        touchGate.Clear();
        promotedTouch.Clear();
        Interlocked.Increment(ref revision);
    }

    private void ObserveTouch(int x, int y)
    {
        if (!enabled || disposed) return;
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(new() { X = x, Y = y }), out uint pid);
        if (pid == Environment.ProcessId) return;
        touchGate.RecordTouch(x, y, Environment.TickCount64);
        Schedule(new Point(x, y), true);
    }

    private void ObserveClick(PointerObservation input)
    {
        if (!enabled || disposed) return;
        bool isTouch = TouchActivationGate.IsTouch(input.ExtraInfo);
        if (!isTouch)
        {
            CancelPendingTouch(); rawTouch?.CancelActiveGestures();
            if (input.Message == InputMessages.LeftUp) Schedule(null, true);
            return;
        }
        // HID owns drag/multitouch classification on supported devices. Never resurrect
        // a rejected HID gesture through the promoted mouse compatibility path.
        if (rawTouch?.HandlesPoint(input.X, input.Y) == true) { promotedTouch.Clear(); return; }
        var tap = promotedTouch.Observe(input);
        if (tap == null || Environment.TickCount64 - input.Timestamp > TouchActivationGate.ValidForMilliseconds) return;
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(new() { X = tap.Value.X, Y = tap.Value.Y }), out uint pid);
        if (pid == Environment.ProcessId) return;
        touchGate.RecordTouch(tap.Value.X, tap.Value.Y, input.Timestamp);
        Schedule(new Point(tap.Value.X, tap.Value.Y), true);
    }
    private void Schedule(Point? selection, bool settle)
    {
        if (disposed || !enabled) return;
        // Focus often arrives after TouchUp. Carry the recent touch into that inspection,
        // without letting focus notifications alone authorize an automatic keyboard.
        var touch = touchGate.Read(Environment.TickCount64);
        if (touch == null && !trackFocus) return;
        ScheduledInspections++;
        // A focus event can arrive while a browser is still replacing its focused
        // accessibility element. It must not bypass the tap's settling delay.
        settle |= touch != null;
        var request = new Request(Interlocked.Increment(ref revision),
            selection ?? (touch == null ? null : new Point(touch.X, touch.Y)), touch);
        InputTrace.Write($"request revision={request.Revision} selection={request.Selection != null} touch={touch != null} settle={settle}");
        if (settle)
        {
            pendingRequest = request;
            settleTimer.Stop(); settleTimer.Start();
        }
        else Enqueue(request);
    }
    private void Enqueue(Request request)
    {
        if (disposed || request.Revision != Interlocked.Read(ref revision)) return;
        try
        {
            if (!requests.TryAdd(request)) { requests.TryTake(out _); requests.TryAdd(request); }
        }
        catch (InvalidOperationException) { } // Shutdown raced with an event.
    }
    private void Work()
    {
        try
        {
            foreach (var request in requests.GetConsumingEnumerable())
            {
                if (disposed || !enabled || request.Revision != Interlocked.Read(ref revision)) continue;
                try
                {
                    nint foreground = Native.GetForegroundWindow();
                    if (!Desktop.IsExternal(foreground)) { InputTrace.Write("skip own/desktop foreground"); continue; }
                    Native.GetWindowThreadProcessId(foreground, out uint pid);
                    var element = AutomationElement.FocusedElement;
                    // Diagnostic messages must never query the external provider.
                    InputTrace.Write($"inspect revision={request.Revision} focused={element != null}");
                    FocusedField? result = null;
                    if (element != null && element.Current.ProcessId == pid && IsEditable(element))
                    {
                        Rect bounds = element.Current.BoundingRectangle;
                        if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 &&
                            (request.Selection == null || bounds.Contains(request.Selection.Value)))
                            result = new(pid + ":" + string.Join(".", element.GetRuntimeId()), bounds, foreground);
                    }
                    // Never deliver a stale answer after the user has switched applications.
                    dispatcher.BeginInvoke(() =>
                    {
                        if (!disposed && enabled && request.Revision == Interlocked.Read(ref revision) &&
                            Native.GetForegroundWindow() == foreground)
                        {
                            Point? touchPoint = null;
                            if (result != null && request.Touch != null && touchGate.Consume(request.Touch, Environment.TickCount64))
                                touchPoint = new Point(request.Touch.X, request.Touch.Y);
                            InputTrace.Write($"deliver revision={request.Revision} field={result != null} touch={touchPoint.HasValue}");
                            onFocus(result, touchPoint);
                        }
                    });
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException)
                { InputTrace.Write("provider exception=" + ex.GetType().Name); }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            dispatcher.BeginInvoke(() => { if (!disposed) onError("A detecção automática não está disponível. Use o botão Abrir teclado."); });
        }
        finally
        {
            requests.Dispose();
        }
    }

    public static bool IsEditable(AutomationElement element)
    {
        var info = element.Current;
        if (!info.IsEnabled || info.IsOffscreen || !info.HasKeyboardFocus) return false;
        var type = info.ControlType;
        // Web contenteditable controls may be exposed as Group or Custom. Trust their
        // editability patterns instead of requiring a native Edit control type.
        if ((type == ControlType.Edit || type == ControlType.ComboBox) &&
            element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            return !((ValuePattern)value).Current.IsReadOnly;
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out var text))
        {
            object readOnly = ((TextPattern)text).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            if (readOnly is bool flag) return !flag;
        }
        // Some password/edit providers deliberately expose no value or text pattern.
        return type == ControlType.Edit;
    }
    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true; enabled = false;
        settleTimer.Stop(); pendingRequest = null;
        Interlocked.Increment(ref revision);
        StopObserving();
        try { requests.CompleteAdding(); } catch (ObjectDisposedException) { }
        // A slow provider must never prevent the main window from closing.
    }
}
