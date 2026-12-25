using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TelaPortatil;

/// <summary>One Windows virtual desktop, in the order the Windows Task View shows them.</summary>
public sealed record VirtualDesktopInfo(Guid Id, int Number, string Name, bool IsCurrent);

/// <summary>Reads the virtual desktop list from the registry Explorer keeps (stable since Windows 10).</summary>
internal static class VirtualDesktopRegistry
{
    internal const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    /// <summary>VirtualDesktopIDs is the desktops' GUIDs back to back, 16 bytes each, in Task View order.</summary>
    internal static IReadOnlyList<Guid> ParseIds(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 16) return Array.Empty<Guid>();
        var ids = new List<Guid>(bytes.Length / 16);
        for (int offset = 0; offset + 16 <= bytes.Length; offset += 16)
            ids.Add(new Guid(bytes.AsSpan(offset, 16)));
        return ids;
    }

    internal static Guid? ParseId(byte[]? bytes) => bytes is { Length: 16 } ? new Guid(bytes) : null;

    internal static string DefaultName(int number) => $"Área de trabalho {number}";

    /// <summary>
    /// Builds the list. Windows writes the ID list only once a second desktop has existed, so an empty list still
    /// means one desktop (the current one).
    /// </summary>
    internal static IReadOnlyList<VirtualDesktopInfo> Build(IReadOnlyList<Guid> ids, Guid? current, Func<Guid, string?> nameOf)
    {
        if (ids.Count == 0)
            return new[] { new VirtualDesktopInfo(current ?? Guid.Empty, 1, DefaultName(1), true) };
        var result = new VirtualDesktopInfo[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            string? name = nameOf(ids[i]);
            result[i] = new VirtualDesktopInfo(ids[i], i + 1, string.IsNullOrWhiteSpace(name) ? DefaultName(i + 1) : name.Trim(),
                current == null ? i == 0 : ids[i] == current);
        }
        return result;
    }

    internal static IReadOnlyList<VirtualDesktopInfo> Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        var ids = ParseIds(key?.GetValue("VirtualDesktopIDs") as byte[]);
        var current = ParseId(key?.GetValue("CurrentVirtualDesktop") as byte[]);
        return Build(ids, current, NameOf);
    }

    /// <summary>The wallpaper file of a desktop (each desktop can have its own), else the main desktop wallpaper.</summary>
    internal static string? WallpaperOf(Guid id)
    {
        using var desktop = Registry.CurrentUser.OpenSubKey(KeyPath + @"\Desktops\" + id.ToString("B").ToUpperInvariant());
        if (desktop?.GetValue("Wallpaper") is string own && System.IO.File.Exists(own)) return own;
        var path = new System.Text.StringBuilder(520);
        return Native.SystemParametersInfoW(0x73, (uint)path.Capacity, path, 0) && System.IO.File.Exists(path.ToString()) ? path.ToString() : null; // SPI_GETDESKWALLPAPER
    }

    /// <summary>The name the user gave the desktop in Task View, or null for the default "Área de trabalho N".</summary>
    internal static string? NameOf(Guid id)
    {
        using var desktop = Registry.CurrentUser.OpenSubKey(KeyPath + @"\Desktops\" + id.ToString("B").ToUpperInvariant());
        return desktop?.GetValue("Name") as string;
    }
}

/// <summary>
/// Lists, switches, creates and removes Windows virtual desktops and moves windows between them.
/// <para>
/// Windows has no public way to move another app's window to another desktop, so this prefers Explorer's internal
/// interface for that, asked for by the exact interface ID this code was written against. When a Windows update
/// changes the interface, that request is refused (it never calls into a mismatched layout) and everything falls
/// back to stable mechanisms: the registry, the public IVirtualDesktopManager and the Ctrl+Win shortcuts. Moving then
/// hides the window, switches to the target desktop, shows it there (Windows places a re-shown window on the current
/// desktop) and switches back.
/// </para>
/// </summary>
internal sealed class VirtualDesktops
{
    /// <summary>Marks input this class injects so the keyboard hook lets it through untouched.</summary>
    internal const nuint InjectedMarker = 0x54504B31; // "TPK1"

    private IVirtualDesktopManager? manager;
    private Internal? internalApi;
    private long internalProbedAt; // 0 = never probed (TickCount64 is always positive)
    // A refusal can be momentary (Explorer mid-switch, registry not yet written); probe again after a while.
    private const long InternalRetryMs = 30_000;

    /// <summary>True when Explorer's internal interface answered and matched the registry; moves do not flash then.</summary>
    internal bool UsesInternalApi => GetInternal() != null;

    internal IReadOnlyList<VirtualDesktopInfo> List()
    {
        var api = GetInternal();
        if (api == null) return VirtualDesktopRegistry.Read();
        try
        {
            // Explorer's own list is current immediately after a create/remove; the registry can trail it briefly.
            return VirtualDesktopRegistry.Build(api.DesktopIds(), api.CurrentId(), VirtualDesktopRegistry.NameOf);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            DropInternal(ex);
            return VirtualDesktopRegistry.Read();
        }
    }

    /// <summary>The desktop a top-level window belongs to (public API), or null for windows on every desktop or errors.</summary>
    internal Guid? DesktopOf(nint hwnd)
    {
        var m = GetManager();
        if (m == null) return null;
        try { return m.GetWindowDesktopId(hwnd, out Guid id) == 0 && id != Guid.Empty ? id : null; }
        catch (COMException) { manager = null; return null; }
    }

    /// <summary>
    /// Switches desktops and, like Task View, gives the focus to the target desktop's most recent window. Without that
    /// the focus stays on a window of the old desktop, and the next activation of it (the switcher hiding, for one)
    /// makes Windows jump right back. Checks the result and tries once more if Windows went back anyway.
    /// </summary>
    /// <param name="focus">A window on the target desktop to focus instead of its most recent one (restored if minimized).</param>
    internal async Task SwitchToAsync(Guid target, nint focus = 0, CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            await SwitchOnceAsync(target, cancellationToken);
            await WaitForAsync(() => CurrentId() == target ? true : (bool?)null, cancellationToken, TimeSpan.FromMilliseconds(800));
            FocusOn(target, focus);
            await Task.Delay(250, cancellationToken);
            if (CurrentId() == target) return;
            AppLog.Write($"áreas: o Windows voltou para a área anterior (tentativa {attempt})");
        }
    }

    private async Task SwitchOnceAsync(Guid target, CancellationToken cancellationToken)
    {
        var api = GetInternal();
        if (api != null)
        {
            try { api.Switch(target); return; }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { DropInternal(ex); }
        }
        await SwitchByKeyboardAsync(target, cancellationToken);
    }

    /// <summary>The current desktop, from Explorer when possible; the registry value can lag behind a switch.</summary>
    private Guid? CurrentId()
    {
        if (GetInternal() is { } api)
        {
            try { return api.CurrentId(); }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { DropInternal(ex); }
        }
        return VirtualDesktopRegistry.Read().FirstOrDefault(d => d.IsCurrent)?.Id;
    }

    /// <summary>Focuses the given window, else the most recent restored window on the target desktop, else the taskbar.</summary>
    private void FocusOn(Guid target, nint preferred = 0)
    {
        if (preferred != 0 && Native.IsWindow(preferred) && DesktopOf(preferred) == target)
        {
            if (Native.IsIconic(preferred)) Native.ShowWindowAsync(preferred, 9); // SW_RESTORE
            Desktop.ClaimForegroundRight();
            Native.SetForegroundWindow(preferred);
            return;
        }
        nint hwnd = 0;
        // Z-order, so the first match is the one used last; windows of the current desktop are the uncloaked ones.
        foreach (var window in Desktop.SwitcherWindows(Desktop.Displays(), 0))
        {
            if (window.Minimized || DesktopOf(window.Handle) != target) continue;
            hwnd = window.Handle;
            break;
        }
        if (hwnd == 0) hwnd = Native.FindWindowW("Shell_TrayWnd", null);
        if (hwnd == 0) return;
        Desktop.ClaimForegroundRight();
        Native.SetForegroundWindow(hwnd);
    }

    /// <summary>Creates a desktop at the end of the list and returns its ID; stays on the current desktop.</summary>
    internal async Task<Guid?> CreateAsync(CancellationToken cancellationToken = default)
    {
        var api = GetInternal();
        if (api != null)
        {
            try { return api.Create(); }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { DropInternal(ex); }
        }
        // Ctrl+Win+D creates a desktop and switches to it; come back to where the user was.
        var before = VirtualDesktopRegistry.Read();
        Guid original = before.First(d => d.IsCurrent).Id;
        SendShortcut(0x44); // D
        var created = await WaitForAsync(() => VirtualDesktopRegistry.Read() is var now && now.Count > before.Count ? now[^1].Id : (Guid?)null, cancellationToken);
        if (created != null) await SwitchByKeyboardAsync(original, cancellationToken);
        return created;
    }

    /// <summary>Removes a desktop; its windows go to the neighboring desktop, as when closing it in Task View.</summary>
    internal async Task RemoveAsync(Guid target, CancellationToken cancellationToken = default)
    {
        var desktops = List();
        if (desktops.Count <= 1 || desktops.All(d => d.Id != target)) return;
        var api = GetInternal();
        if (api != null)
        {
            try { api.Remove(target, Neighbor(desktops, target)); return; }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { DropInternal(ex); }
        }
        Guid original = desktops.First(d => d.IsCurrent).Id;
        if (original != target) await SwitchByKeyboardAsync(target, cancellationToken);
        SendShortcut(0x73); // F4: Ctrl+Win+F4 closes the current desktop
        await WaitForAsync(() => VirtualDesktopRegistry.Read().All(d => d.Id != target) ? true : (bool?)null, cancellationToken);
        if (original != target) await SwitchByKeyboardAsync(original, cancellationToken);
    }

    /// <summary>Moves a window to another desktop without leaving the current one (after a brief switch when falling back).</summary>
    internal async Task MoveWindowAsync(nint hwnd, Guid target, CancellationToken cancellationToken = default)
    {
        if (DesktopOf(hwnd) == target) return;
        var api = GetInternal();
        if (api != null)
        {
            try
            {
                if (api.MoveWindow(hwnd, target)) return;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { DropInternal(ex); }
        }
        // The public call only works for this process's own windows; try it before the visible fallback.
        if (GetManager() is { } m)
        {
            try
            {
                if (m.MoveWindowToDesktop(hwnd, ref target) == 0 && DesktopOf(hwnd) == target) return;
            }
            catch (COMException) { manager = null; }
        }
        await MoveBySwitchingAsync(hwnd, target, cancellationToken);
        if (DesktopOf(hwnd) != target)
            throw new InvalidOperationException("O Windows não deixou mover essa janela para outra área de trabalho.");
    }

    private async Task MoveBySwitchingAsync(nint hwnd, Guid target, CancellationToken cancellationToken)
    {
        var desktops = VirtualDesktopRegistry.Read();
        Guid original = desktops.First(d => d.IsCurrent).Id;
        bool wasMinimized = Native.IsIconic(hwnd);
        AppLog.Write($"áreas: movendo hwnd={hwnd:X} pelo caminho estável (esconder, trocar, mostrar)");
        Native.ShowWindowAsync(hwnd, 0); // SW_HIDE
        try
        {
            await SwitchByKeyboardAsync(target, cancellationToken);
        }
        finally
        {
            // Shown on whatever desktop is current now; on failure that is the original one, so the window is not lost.
            Native.ShowWindowAsync(hwnd, wasMinimized ? 7 : 8); // SW_SHOWMINNOACTIVE / SW_SHOWNA
        }
        await WaitForAsync(() => DesktopOf(hwnd) == target ? true : (bool?)null, cancellationToken, TimeSpan.FromMilliseconds(800));
        await SwitchByKeyboardAsync(original, cancellationToken);
    }

    private async Task SwitchByKeyboardAsync(Guid target, CancellationToken cancellationToken)
    {
        var desktops = VirtualDesktopRegistry.Read();
        int from = desktops.ToList().FindIndex(d => d.IsCurrent);
        int to = desktops.ToList().FindIndex(d => d.Id == target);
        if (from < 0 || to < 0 || from == to) return;
        int arrow = to > from ? 0x27 : 0x25; // Right / Left
        for (int step = 0; step < Math.Abs(to - from); step++) SendShortcut(arrow, extended: true);
        await WaitForAsync(() => VirtualDesktopRegistry.Read().FirstOrDefault(d => d.IsCurrent)?.Id == target ? true : (bool?)null, cancellationToken);
    }

    private static Guid Neighbor(IReadOnlyList<VirtualDesktopInfo> desktops, Guid target)
    {
        int index = desktops.ToList().FindIndex(d => d.Id == target);
        return desktops[index > 0 ? index - 1 : index + 1].Id;
    }

    private static async Task<T?> WaitForAsync<T>(Func<T?> probe, CancellationToken cancellationToken, TimeSpan? limit = null) where T : struct
    {
        long deadline = Environment.TickCount64 + (long)(limit ?? TimeSpan.FromSeconds(2)).TotalMilliseconds;
        while (true)
        {
            var value = probe();
            if (value != null || Environment.TickCount64 >= deadline) return value;
            await Task.Delay(40, cancellationToken);
        }
    }

    /// <summary>Ctrl+Win+key. The Win key is left alone when the user is already holding it (a Win+Tab session).</summary>
    private static void SendShortcut(int vk, bool extended = false)
    {
        bool winHeld = (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;
        var inputs = new List<Native.Input> { Key(0xA2, 0) };
        if (!winHeld) inputs.Add(Key(0x5B, 1));
        inputs.Add(Key(vk, extended ? 1u : 0u));
        inputs.Add(Key(vk, (extended ? 1u : 0u) | 2));
        if (!winHeld) inputs.Add(Key(0x5B, 1 | 2));
        inputs.Add(Key(0xA2, 2));
        Native.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Native.Input>());
    }

    internal static Native.Input Key(int vk, uint flags) => new()
    {
        Type = 1,
        Data = new Native.InputUnion { Keyboard = new Native.KeyboardInput { Vk = (ushort)vk, Flags = flags, ExtraInfo = InjectedMarker } }
    };

    private IVirtualDesktopManager? GetManager()
    {
        if (manager != null) return manager;
        try { manager = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidVirtualDesktopManager)!)!; }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { manager = null; }
        return manager;
    }

    private Internal? GetInternal()
    {
        long now = Environment.TickCount64;
        if (internalApi != null || (internalProbedAt != 0 && now - internalProbedAt < InternalRetryMs)) return internalApi;
        internalProbedAt = now;
        internalApi = Internal.TryCreate();
        AppLog.Write(internalApi != null
            ? "áreas: interface interna do Windows disponível (mover sem trocar de área)"
            : "áreas: interface interna indisponível nesta versão do Windows; usando atalhos e registro");
        return internalApi;
    }

    /// <summary>A failed call (Explorer restarted, or the interface changed) is retried once from scratch next time.</summary>
    private void DropInternal(Exception ex)
    {
        AppLog.Write($"áreas: interface interna falhou ({ex.GetType().Name} 0x{ex.HResult:X8}); refazendo na próxima vez");
        internalApi = null;
        internalProbedAt = 0;
    }

    private static readonly Guid ClsidVirtualDesktopManager = new("AA509086-5CA9-4C25-8F95-589D3C07B48A");

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, out int onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
    }

    /// <summary>
    /// Explorer's internal virtual desktop interfaces, Windows 11 24H2 layout. QueryService with these exact IDs fails
    /// on any build whose layout differs, which is what keeps a mismatched vtable from ever being called.
    /// GUIDs and names as documented in https://github.com/MScholtes/VirtualDesktop (MIT).
    /// </summary>
    private sealed class Internal
    {
        private static readonly Guid ClsidImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
        private static readonly Guid ClsidManagerInternal = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        private readonly IVirtualDesktopManagerInternal manager;
        private readonly IApplicationViewCollection views;

        private Internal(IVirtualDesktopManagerInternal manager, IApplicationViewCollection views)
        {
            this.manager = manager;
            this.views = views;
        }

        internal static Internal? TryCreate()
        {
            try
            {
                var shell = (IServiceProvider10)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidImmersiveShell)!)!;
                Guid service = ClsidManagerInternal, iid = typeof(IVirtualDesktopManagerInternal).GUID;
                if (shell.QueryService(ref service, ref iid, out object? managerObject) != 0 || managerObject is not IVirtualDesktopManagerInternal m)
                    return null;
                Guid viewsIid = typeof(IApplicationViewCollection).GUID;
                if (shell.QueryService(ref viewsIid, ref viewsIid, out object? viewsObject) != 0 || viewsObject is not IApplicationViewCollection v)
                    return null;
                var api = new Internal(m, v);
                return api.Matches(VirtualDesktopRegistry.Read()) ? api : null;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Read-only cross-check against the registry before anything that changes state is ever called.</summary>
        private bool Matches(IReadOnlyList<VirtualDesktopInfo> registry)
        {
            if (manager.GetCount(out int count) != 0 || count < 1) return false;
            Guid current = CurrentId();
            var ids = DesktopIds();
            if (ids.Count != count || !ids.Contains(current)) return false;
            if (manager.FindDesktop(ref current, out var found) != 0 || found.GetId() != current) return false;
            var registryCurrent = registry.FirstOrDefault(d => d.IsCurrent)?.Id;
            return registry.Count <= 1 || registryCurrent == null || registryCurrent == current;
        }

        internal Guid CurrentId() => manager.GetCurrentDesktop().GetId();

        internal IReadOnlyList<Guid> DesktopIds()
        {
            var array = manager.GetDesktops();
            array.GetCount(out int count);
            var ids = new List<Guid>(count);
            Guid iid = typeof(IVirtualDesktop).GUID;
            for (int i = 0; i < count; i++)
            {
                array.GetAt(i, ref iid, out object item);
                ids.Add(((IVirtualDesktop)item).GetId());
            }
            return ids;
        }

        private IVirtualDesktop Find(Guid id)
        {
            int hr = manager.FindDesktop(ref id, out var desktop);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            return desktop;
        }

        internal void Switch(Guid id) => manager.SwitchDesktop(Find(id));

        internal Guid Create() => manager.CreateDesktop().GetId();

        internal void Remove(Guid id, Guid fallback) => manager.RemoveDesktop(Find(id), Find(fallback));

        /// <summary>False when the window has no shell view (some tool and owned windows); the caller then falls back.</summary>
        internal bool MoveWindow(nint hwnd, Guid target)
        {
            if (views.GetViewForHwnd(hwnd, out nint view) != 0 || view == 0) return false;
            try
            {
                manager.MoveViewToDesktop(view, Find(target));
                return true;
            }
            finally { Marshal.Release(view); }
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider10
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);
        }

        [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            void GetCount(out int count);
            void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);
        }

        [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktop
        {
            [PreserveSig] int IsViewVisible(nint view, out int visible); // slot only; never called
            Guid GetId();
        }

        [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationViewCollection
        {
            [PreserveSig] int GetViews(out nint array);
            [PreserveSig] int GetViewsByZOrder(out nint array);
            [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out nint array);
            [PreserveSig] int GetViewForHwnd(nint hwnd, out nint view);
        }

        [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManagerInternal
        {
            [PreserveSig] int GetCount(out int count);
            void MoveViewToDesktop(nint view, IVirtualDesktop desktop);
            [PreserveSig] int CanViewMoveDesktops(nint view, out int canMove); // slot only; never called
            IVirtualDesktop GetCurrentDesktop();
            IObjectArray GetDesktops();
            [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop);
            void SwitchDesktop(IVirtualDesktop desktop);
            void SwitchDesktopAndMoveForegroundView(IVirtualDesktop desktop); // slot only; never called
            IVirtualDesktop CreateDesktop();
            void MoveDesktop(IVirtualDesktop desktop, int index); // slot only; never called
            void RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);
            [PreserveSig] int FindDesktop(ref Guid id, out IVirtualDesktop desktop);
        }
    }
}
