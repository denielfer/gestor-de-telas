using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace TelaPortatil;

public enum AltTabCommandKind
{
    StepForward,
    StepBackward,
    MoveLeft,
    MoveRight,
    MoveUp,
    MoveDown,
    MoveToScreen,
    Commit,
    Cancel,
    Expire
}

/// <summary>Which shortcut a switcher session belongs to: Alt+Tab shows the recent apps, Win+Tab the screens and desktops.</summary>
public enum SwitcherMode
{
    Recent,
    Screens
}

public readonly record struct AltTabCommand(
    AltTabCommandKind Kind, int ScreenNumber = 0, long SessionId = 0,
    bool StartsSession = false, nint Foreground = 0, (int X, int Y)? CursorAtPress = null,
    SwitcherMode Mode = SwitcherMode.Recent);

/// <summary>Tracks switcher sessions and owns each intercepted press until its matching key-up.</summary>
public sealed class AltTabInterceptor
{
    internal const int VkTab = 0x09;
    internal const int VkReturn = 0x0D;
    internal const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12;
    internal const int VkEscape = 0x1B, VkSpace = 0x20;
    internal const int VkLeft = 0x25, VkUp = 0x26, VkRight = 0x27, VkDown = 0x28;
    internal const int VkLWin = 0x5B, VkRWin = 0x5C;
    internal const int VkLShift = 0xA0, VkRShift = 0xA1;
    internal const int VkLControl = 0xA2, VkRControl = 0xA3;
    internal const int VkLMenu = 0xA4, VkRMenu = 0xA5;
    internal const int LlkhfAltDown = 0x20;

    private const long NativePress = -1;
    private static long nextSession;
    private readonly object sync = new();
    private readonly Func<int, bool> isKeyDownAsync;
    private readonly Func<nint> getForeground;
    private readonly long[] pressOwners = new long[128];
    private bool enabled = true, pinned;
    private bool recentEnabled = true, screensEnabled = true;
    private SwitcherMode activeMode;
    private long activeSession, latestSession;
    private nint switcherWindow, movementWindow, fallbackForeground;

    public AltTabInterceptor(Func<int, bool>? isKeyDownAsync = null, Func<nint>? getForeground = null)
    {
        this.isKeyDownAsync = isKeyDownAsync ?? (vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);
        this.getForeground = getForeground ?? Native.GetForegroundWindow;
    }

    public bool IsActive { get { lock (sync) return activeSession != 0; } }

    /// <summary>Which shortcuts are replaced: Alt+Tab (recent apps) and Win+Tab (screens and desktops).</summary>
    public void SetModes(bool recent, bool screens)
    {
        lock (sync)
        {
            recentEnabled = recent;
            screensEnabled = screens;
        }
    }

    public void SetEnabled(bool value)
    {
        lock (sync)
        {
            enabled = value;
            if (!value) EndSessionLocked();
        }
    }

    internal long StartPinned(nint handle, SwitcherMode mode = SwitcherMode.Recent)
    {
        lock (sync)
        {
            if (!enabled) return 0;
            switcherWindow = handle;
            movementWindow = 0;
            fallbackForeground = 0;
            pinned = true;
            return StartSessionLocked(mode);
        }
    }

    internal void EndSession(long session)
    {
        lock (sync)
        {
            if (activeSession == session) EndSessionLocked();
        }
    }

    internal void SetWindow(long session, nint handle, nint unactivatedForeground = 0)
    {
        lock (sync)
        {
            if (session != 0 && activeSession == session)
            {
                switcherWindow = handle;
                fallbackForeground = unactivatedForeground != handle ? unactivatedForeground : 0;
            }
        }
    }

    internal void SetMovementWindow(long session, nint handle)
    {
        lock (sync)
        {
            if (session != 0 && activeSession == session) movementWindow = handle;
        }
    }

    internal void SetPinned(long session)
    {
        lock (sync)
        {
            if (session != 0 && activeSession == session) pinned = true;
        }
    }

    /// <summary>Ends a keyboard session whose modifier (Alt or Win) was released without the hook seeing it.</summary>
    internal bool TryEndReleasedModifier(long session)
    {
        lock (sync)
        {
            if (session == 0 || activeSession != session || pinned || IsModifierDown(activeMode) || !HasSwitcherFocus()) return false;
            EndSessionLocked();
            return true;
        }
    }

    internal long ExpireSessions()
    {
        lock (sync)
        {
            EndSessionLocked();
            return latestSession;
        }
    }

    public (bool Suppress, AltTabCommand? Command) ProcessKey(int message, int vkCode, bool allowCommands = true, int flags = 0)
    {
        bool isDown = message is InputMessages.KeyDown or InputMessages.SysKeyDown;
        bool isUp = message is InputMessages.KeyUp or InputMessages.SysKeyUp;
        if (!isDown && !isUp) return (false, null);

        lock (sync)
        {
            if (isUp)
            {
                // The modifier's own up always reaches Windows; for Win, the menu-mask key sent at the start keeps
                // that release from opening Start.
                if (activeSession != 0 && enabled && allowCommands && !pinned &&
                    IsModifierKey(activeMode, vkCode) && !IsModifierDown(activeMode, releasedKey: vkCode))
                    return (false, CompleteLocked(HasSwitcherFocus() ? AltTabCommandKind.Commit : AltTabCommandKind.Cancel));

                if ((uint)vkCode >= pressOwners.Length) return (false, null);
                bool suppress = pressOwners[vkCode] > 0;
                pressOwners[vkCode] = 0;
                return (suppress, null);
            }

            var kind = CommandForKey(vkCode);
            if (kind == null) return (false, null);
            long owner = pressOwners[vkCode];
            if (activeSession == 0 && vkCode != VkTab && owner <= 0)
            {
                // The down reaches Windows: mark it native so a session opened while it is held never takes its up.
                pressOwners[vkCode] = NativePress;
                return (false, null);
            }
            if (owner == NativePress)
            {
                // For a native press the async bit tracks the real key, since the hook let its down reach Windows.
                if (isKeyDownAsync(vkCode))
                    return !HasSwitcherFocus() ? (false, CompleteLocked(AltTabCommandKind.Cancel)) : (false, null);
                pressOwners[vkCode] = owner = 0;
            }
            bool llkAltDown = (flags & LlkhfAltDown) != 0;
            if (!HasSwitcherFocus())
            {
                // If an earlier session lost focus without closing, a fresh Alt+Tab/Win+Tab replaces it instead of leaking Tab to Windows.
                if (vkCode == VkTab && owner <= 0 && enabled && allowCommands &&
                    ReadChordState(forcedMode: null, llkAltDown) is { ModifierDown: true, Reserved: false, ModeEnabled: true })
                {
                    EndSessionLocked();
                }
                else
                {
                    if (owner == 0) pressOwners[vkCode] = NativePress;
                    return (owner > 0, CompleteLocked(AltTabCommandKind.Cancel));
                }
            }
            if (!enabled || !allowCommands)
            {
                if (owner == 0) pressOwners[vkCode] = NativePress;
                return (owner > 0, null);
            }

            // The event being processed is not yet reflected by GetAsyncKeyState. These queries
            // only inspect modifiers other than the current key.
            var (mode, modifierDown, reserved, modeEnabled) =
                ReadChordState(activeSession != 0 ? activeMode : null, llkAltDown);
            if (owner > 0 && (owner != activeSession || reserved || (!pinned && !modifierDown)))
                return (true, null);

            if (reserved || (!modifierDown && !pinned) || (activeSession == 0 && !modeEnabled))
            {
                pressOwners[vkCode] = NativePress;
                if (activeSession != 0 && vkCode == VkTab)
                    return (false, CompleteLocked(AltTabCommandKind.Cancel));
                return (false, null);
            }

            bool starts = activeSession == 0;
            if (starts && vkCode != VkTab)
            {
                pressOwners[vkCode] = NativePress;
                return (false, null);
            }

            nint foreground = 0;
            if (starts)
            {
                StartSessionLocked(mode);
                foreground = getForeground();
            }

            pressOwners[vkCode] = activeSession;
            if (kind is AltTabCommandKind.Commit or AltTabCommandKind.Cancel)
                return (true, CompleteLocked(kind.Value));

            if (vkCode == VkTab && (isKeyDownAsync(VkLShift) || isKeyDownAsync(VkRShift) || isKeyDownAsync(VkShift)))
                kind = AltTabCommandKind.StepBackward;

            return (true, new(kind.Value, ScreenDigit(vkCode), activeSession, starts, foreground, Mode: activeMode));
        }
    }

    internal void ForwardPress(int key)
    {
        lock (sync)
        {
            if ((uint)key < pressOwners.Length) pressOwners[key] = NativePress;
        }
    }

    private (SwitcherMode Mode, bool ModifierDown, bool Reserved, bool ModeEnabled) ReadChordState(
        SwitcherMode? forcedMode, bool llkAltDown)
    {
        bool ctrlDown = isKeyDownAsync(VkLControl) || isKeyDownAsync(VkRControl) || isKeyDownAsync(VkControl);
        bool altDown = IsAltDown() || llkAltDown;
        bool winDown = IsWinDown();
        // A new session takes its mode from the modifier held with Tab; Alt+Win+Tab and Ctrl+... stay with Windows.
        var mode = forcedMode ?? (winDown ? SwitcherMode.Screens : SwitcherMode.Recent);
        bool modifierDown = mode == SwitcherMode.Screens ? winDown : altDown;
        bool reserved = ctrlDown || (mode == SwitcherMode.Screens ? altDown : winDown);
        bool modeEnabled = mode == SwitcherMode.Screens ? screensEnabled : recentEnabled;
        return (mode, modifierDown, reserved, modeEnabled);
    }

    private bool HasSwitcherFocus()
    {
        if (switcherWindow == 0) return true;
        nint foreground = getForeground();
        if (foreground == switcherWindow || (movementWindow != 0 && foreground == movementWindow)) return true;
        return !pinned && fallbackForeground != 0 && foreground == fallbackForeground;
    }

    private long StartSessionLocked(SwitcherMode mode)
    {
        activeMode = mode;
        latestSession = Interlocked.Increment(ref nextSession);
        return activeSession = latestSession;
    }

    private void EndSessionLocked()
    {
        activeSession = 0;
        switcherWindow = 0;
        movementWindow = 0;
        fallbackForeground = 0;
        pinned = false;
    }

    private AltTabCommand CompleteLocked(AltTabCommandKind kind)
    {
        var command = new AltTabCommand(kind, SessionId: activeSession, Mode: activeMode);
        EndSessionLocked();
        return command;
    }

    private bool IsAltDown(int releasedKey = 0) =>
        releasedKey != VkMenu &&
        ((releasedKey != VkLMenu && isKeyDownAsync(VkLMenu)) ||
         (releasedKey != VkRMenu && isKeyDownAsync(VkRMenu)) ||
         (releasedKey == 0 && isKeyDownAsync(VkMenu)));

    private bool IsWinDown(int releasedKey = 0) =>
        (releasedKey != VkLWin && isKeyDownAsync(VkLWin)) ||
        (releasedKey != VkRWin && isKeyDownAsync(VkRWin));

    private bool IsModifierDown(SwitcherMode mode, int releasedKey = 0) =>
        mode == SwitcherMode.Screens ? IsWinDown(releasedKey) : IsAltDown(releasedKey);

    private static bool IsModifierKey(SwitcherMode mode, int vkCode) =>
        mode == SwitcherMode.Screens ? vkCode is VkLWin or VkRWin : IsAltKey(vkCode);

    private static bool IsAltKey(int vkCode) => vkCode is VkLMenu or VkRMenu or VkMenu;

    private static AltTabCommandKind? CommandForKey(int vkCode) => vkCode switch
    {
        VkTab => AltTabCommandKind.StepForward,
        VkEscape => AltTabCommandKind.Cancel,
        VkReturn or VkSpace => AltTabCommandKind.Commit,
        VkLeft => AltTabCommandKind.MoveLeft,
        VkUp => AltTabCommandKind.MoveUp,
        VkRight => AltTabCommandKind.MoveRight,
        VkDown => AltTabCommandKind.MoveDown,
        >= 0x31 and <= 0x39 or >= 0x61 and <= 0x69 => AltTabCommandKind.MoveToScreen,
        _ => null
    };

    private static int ScreenDigit(int vkCode) => vkCode switch
    {
        >= 0x31 and <= 0x39 => vkCode - 0x30,
        >= 0x61 and <= 0x69 => vkCode - 0x60,
        _ => 0
    };
}

/// <summary>Dedicated low-level keyboard hook thread that intercepts Alt+Tab and Win+Tab cleanly without blocking the OS input queue.</summary>
internal sealed class AltTabHook : IDisposable
{
    private readonly Native.KeyboardHookProc callback;
    private readonly Dispatcher target;
    private readonly Action<AltTabCommand> onCommand;
    private readonly AltTabInterceptor interceptor = new();
    private readonly Thread thread;
    // Pings the UI dispatcher directly (WM_* message, not WM_TIMER) so background timer coalescing never looks like a freeze.
    private readonly Timer? pingTimer;
    private readonly Action markResponsive;
    private const long DispatcherResponseLimitMs = 1250;
    private const long PingIntervalMs = 350;
    private long pendingPingSince, expiredThrough, preferWindowsUntil;
    private int consecutiveUnansweredPings;
    private Dispatcher pump = null!;
    private nint hook;
    private volatile bool disposed;

    internal bool Installed => hook != 0;
    internal AltTabInterceptor State => interceptor;
    internal void DeferToWindows() =>
        Volatile.Write(ref preferWindowsUntil, Environment.TickCount64 + DispatcherResponseLimitMs);

    internal bool IsAvailable(long now)
    {
        long pending = Volatile.Read(ref pendingPingSince);
        bool uiFrozen = pending != 0 && now - pending >= DispatcherResponseLimitMs &&
            Volatile.Read(ref consecutiveUnansweredPings) >= 2;
        return !target.HasShutdownStarted && now >= Volatile.Read(ref preferWindowsUntil) && !uiFrozen;
    }

    internal System.Threading.Tasks.Task ProbeAsync() => pump.InvokeAsync(() => { }).Task;

    internal AltTabHook(Dispatcher target, Action<AltTabCommand> onCommand)
    {
        this.target = target;
        this.onCommand = onCommand;
        callback = Receive;
        markResponsive = () =>
        {
            Volatile.Write(ref pendingPingSince, 0);
            Volatile.Write(ref consecutiveUnansweredPings, 0);
        };
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            pump = Dispatcher.CurrentDispatcher;
            hook = Native.SetWindowsHookExW(InputMessages.LowLevelKeyboardHook, callback, Native.GetModuleHandle(null), 0);
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "TelaPortatil.AltTabHook" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        ready.Wait();
        if (hook == 0) { Dispose(); throw new Win32Exception("Não foi possível instalar a substituição do Alt+Tab."); }
        pingTimer = new Timer(PingTick, null, PingIntervalMs, PingIntervalMs);
    }

    private void PingTick(object? _)
    {
        if (disposed || target.HasShutdownStarted) return;
        long pending = Volatile.Read(ref pendingPingSince);
        if (pending != 0)
        {
            if (Environment.TickCount64 - pending >= PingIntervalMs)
                Interlocked.Increment(ref consecutiveUnansweredPings);
            return;
        }
        Volatile.Write(ref consecutiveUnansweredPings, 0);
        if (Interlocked.CompareExchange(ref pendingPingSince, Environment.TickCount64, 0) != 0) return;
        try
        {
            var operation = target.BeginInvoke(DispatcherPriority.Normal, markResponsive);
            if (operation.Status == DispatcherOperationStatus.Aborted)
                Volatile.Write(ref pendingPingSince, 0);
        }
        catch (InvalidOperationException)
        {
            Volatile.Write(ref pendingPingSince, 0);
        }
    }

    private nint Receive(int code, nint message, nint data)
    {
        if (code >= 0 && !disposed)
        {
            // Shortcuts this app injects (desktop switching) pass straight through.
            if ((nuint)Marshal.ReadIntPtr(data, 16) == VirtualDesktops.InjectedMarker)
                return Native.CallNextHookEx(0, code, message, data);
            long now = Environment.TickCount64;
            int vkCode = Marshal.ReadInt32(data, 0);
            int flags = Marshal.ReadInt32(data, 8);
            bool available = IsAvailable(now);
            if (!available)
            {
                long pending = Volatile.Read(ref pendingPingSince);
                InputTrace.Write($"alttab hook unavailable: pending={(pending != 0 ? now - pending : 0)} ms, missed={Volatile.Read(ref consecutiveUnansweredPings)}, deferred={now < Volatile.Read(ref preferWindowsUntil)}");
                long cutoff = interceptor.ExpireSessions();
                if (AdvanceExpiry(cutoff)) Queue(new(AltTabCommandKind.Expire, SessionId: cutoff));
            }

            var (suppress, command) = interceptor.ProcessKey((int)message, vkCode, available, flags);
            if (command is { } cmd)
            {
                if (cmd.Kind == AltTabCommandKind.MoveToScreen && Native.GetCursorPos(out var cursor))
                    cmd = cmd with { CursorAtPress = (cursor.X, cursor.Y) };
                if (cmd.StartsSession && cmd.Mode == SwitcherMode.Screens) MaskWinKey();
                if (!Queue(cmd))
                {
                    interceptor.SetEnabled(false);
                    interceptor.ForwardPress(vkCode);
                    suppress = false;
                }
            }
            if (suppress) return 1;
        }
        return Native.CallNextHookEx(0, code, message, data);
    }

    /// <summary>
    /// Windows opens Start when the Win key goes down and up with no other key in between, and the hook swallowed the
    /// Tab. An unassigned key (0xE8, the same "menu mask" AutoHotkey uses) pressed now counts as that other key.
    /// </summary>
    private static void MaskWinKey()
    {
        var inputs = new[] { VirtualDesktops.Key(MenuMaskKey, 0), VirtualDesktops.Key(MenuMaskKey, 2) };
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>());
    }

    internal const int MenuMaskKey = 0xE8;

    private bool AdvanceExpiry(long cutoff)
    {
        long previous;
        do
        {
            previous = Volatile.Read(ref expiredThrough);
            if (cutoff <= previous) return false;
        } while (Interlocked.CompareExchange(ref expiredThrough, cutoff, previous) != previous);
        return true;
    }

    private bool Queue(AltTabCommand command)
    {
        if (target.HasShutdownStarted) return false;
        long queuedAt = Environment.TickCount64;
        try
        {
            var pending = target.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                markResponsive();
                if (disposed) return;
                if (command.Kind == AltTabCommandKind.Expire)
                {
                    onCommand(command);
                    return;
                }
                if (command.SessionId <= Volatile.Read(ref expiredThrough)) return;
                if (Environment.TickCount64 - queuedAt >= DispatcherResponseLimitMs)
                {
                    AppLog.Write($"alttab command {command.Kind} waited {Environment.TickCount64 - queuedAt} ms, expiring");
                    interceptor.EndSession(command.SessionId);
                    if (AdvanceExpiry(command.SessionId))
                        onCommand(new(AltTabCommandKind.Expire, SessionId: command.SessionId));
                    return;
                }
                onCommand(command);
            });
            return pending.Status != DispatcherOperationStatus.Aborted;
        }
        catch (InvalidOperationException) { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pingTimer?.Dispose();
        interceptor.SetEnabled(false);
        if (hook != 0) { Native.UnhookWindowsHookEx(hook); hook = 0; }
        pump?.BeginInvokeShutdown(DispatcherPriority.Send);
    }
}
