using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TelaPortatil;

/// <summary>
/// Checks the post-move watch on a real window: moves a throwaway Edge window, then resizes it once from another
/// process (no user drag) and once through the Windows sizing loop (as a user resize would), and verifies that the
/// log tells the two apart. Sends keys only to the Edge window through its message queue; the mouse is not touched.
/// </summary>
internal static class LiveWatchCheck
{
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        string logs = Path.Combine(folder, "logs");
        string profile = Path.Combine(folder, "edge-profile");
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        AppLog.Start(logs);
        var displays = Desktop.Displays();
        var target = displays.FirstOrDefault(d => !d.Primary) ?? displays[0];
        using var edge = Process.Start(new ProcessStartInfo(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --inprivate about:blank") { UseShellExecute = false })!;
        int exit = 1;
        try
        {
            nint hwnd = LiveMoveCheck.WaitForWindow(edge.Id);
            if (hwnd == 0) { Console.WriteLine("A janela do Edge não apareceu."); return 3; }
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            var window = new DesktopWindow(hwnd, pid, "", "msedge", false);
            var frame = new DispatcherFrame();
            app.Dispatcher.BeginInvoke(async () =>
            {
                await Desktop.MoveAsync(window, target, maximize: false);
                await Task.Delay(800);
                Native.GetWindowRect(hwnd, out var r);
                var p = r.Pixels;
                // Another process resizes the window: what an application changing its own bounds looks like.
                using (var other = Process.Start(new ProcessStartInfo("powershell", "-NoProfile -Command \"" +
                    "Add-Type -Name U -Namespace W -MemberDefinition '[DllImport(\\\"user32.dll\\\")] public static extern bool SetWindowPos(System.IntPtr h, System.IntPtr a, int x, int y, int cx, int cy, uint f);';" +
                    $"[W.U]::SetWindowPos([System.IntPtr]{hwnd}, [System.IntPtr]::Zero, {p.X}, {p.Y - 30}, {p.Width}, {p.Height + 30}, 0x14) | Out-Null\"")
                    { UseShellExecute = false, CreateNoWindow = true })!)
                    await other.WaitForExitAsync();
                await Task.Delay(1000);
                // The Windows sizing loop, driven by keys posted to the window: what a user resize looks like.
                PostMessageW(hwnd, 0x0112, 0xF000, 0); // WM_SYSCOMMAND SC_SIZE
                await Task.Delay(300);
                for (int i = 0; i < 6; i++) { PostMessageW(hwnd, 0x0100, 0x28, 0); await Task.Delay(60); } // VK_DOWN
                PostMessageW(hwnd, 0x0100, 0x0D, 0); // VK_RETURN
                await Task.Delay(1200);
                frame.Continue = false;
            });
            Dispatcher.PushFrame(frame);
            WindowWatch.StopAll();
            AppLog.Stop();
            string log = string.Join("", Directory.GetFiles(logs).Select(File.ReadAllText));
            Console.Write(log);
            bool unattended = log.Contains("vigia: mudou SEM arrasto");
            bool user = log.Contains("vigia: USUÁRIO redimensionou");
            Console.WriteLine($"{(unattended ? "OK" : "FALHOU")} mudança feita por outro processo registrada como sem arrasto");
            Console.WriteLine($"{(user ? "OK" : "FALHOU")} redimensionamento pelo laço do Windows registrado como do usuário");
            exit = unattended && user ? 0 : 1;
        }
        finally
        {
            try { edge.Kill(entireProcessTree: true); edge.WaitForExit(5000); } catch (InvalidOperationException) { }
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return exit;
    }
}
