using System.Diagnostics;
using System.IO;
using TelaPortatil;

/// <summary>
/// Moves a real Chromium window (Edge with a throwaway profile) between screens with different scales, using the
/// same Desktop.MoveAsync the switcher uses, and checks that the window keeps its logical size. Needs two screens
/// with different scale factors; saves a screenshot of the window after each move into the given folder.
/// </summary>
internal static class LiveMoveCheck
{
    private const string EdgePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";

    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var displays = Desktop.Displays();
        var source = displays.First(d => d.Primary);
        var target = displays.FirstOrDefault(d => Math.Abs(d.Scale - source.Scale) > 0.01);
        if (target == null)
        {
            Console.WriteLine("Precisa de duas telas com escalas diferentes.");
            return 2;
        }
        Console.WriteLine($"origem {source.Name} {source.Scale:0.##}x work {source.Work} · destino {target.Name} {target.Scale:0.##}x work {target.Work}");

        string profile = Path.Combine(folder, "edge-profile");
        using var edge = Process.Start(new ProcessStartInfo(EdgePath,
            $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --inprivate about:blank") { UseShellExecute = false })!;
        int failures = 0;
        try
        {
            nint hwnd = WaitForWindow(edge.Id);
            if (hwnd == 0) { Console.WriteLine("A janela do Edge não apareceu."); return 3; }
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            var window = new DesktopWindow(hwnd, pid, Desktop.Title(hwnd), "msedge", false);

            foreach (var (logicalWidth, logicalHeight) in new[] { (1200, 900), (1000, 1000), (1400, 1200) })
            {
                Place(hwnd, source, logicalWidth, logicalHeight);
                Report("antes", hwnd);
                Desktop.MoveAsync(window, target, maximize: false).GetAwaiter().GetResult();
                Thread.Sleep(1200);
                var there = Report("depois", hwnd);
                Capture(hwnd, Path.Combine(folder, $"move-{logicalWidth}x{logicalHeight}-destino.png"));
                int expectW = Math.Min((int)Math.Round(logicalWidth * target.Scale), target.Work.Width);
                int expectH = Math.Min((int)Math.Round(logicalHeight * target.Scale), target.Work.Height);
                bool ok = Near(there.Width, expectW) && Near(there.Height, expectH) && Native.GetDpiForWindow(hwnd) == (uint)Math.Round(target.Scale * 96);
                Console.WriteLine($"{(ok ? "OK" : "FALHOU")} {logicalWidth}x{logicalHeight} lógico → esperado {expectW}x{expectH} no destino");
                if (!ok) failures++;

                Desktop.MoveAsync(window, source, maximize: false).GetAwaiter().GetResult();
                Thread.Sleep(1200);
                var back = Report("volta", hwnd);
                int backW = Math.Min((int)Math.Round(there.Width / target.Scale * source.Scale), source.Work.Width);
                int backH = Math.Min((int)Math.Round(there.Height / target.Scale * source.Scale), source.Work.Height);
                bool okBack = Near(back.Width, backW) && Near(back.Height, backH);
                Console.WriteLine($"{(okBack ? "OK" : "FALHOU")} volta → esperado {backW}x{backH}");
                if (!okBack) failures++;
            }
        }
        finally
        {
            try { edge.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            edge.WaitForExit(5000);
            try { Directory.Delete(profile, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }

    private static bool Near(int actual, int expected) => Math.Abs(actual - expected) <= 4;

    private static void Place(nint hwnd, DisplayInfo display, int logicalWidth, int logicalHeight)
    {
        int w = (int)Math.Round(logicalWidth * display.Scale), h = (int)Math.Round(logicalHeight * display.Scale);
        var r = Placement.Center(new PixelRect(0, 0, w, h), display.Work);
        Native.SetWindowPos(hwnd, 0, r.X, r.Y, r.Width, r.Height, 0x0004 | 0x0010);
        Thread.Sleep(800);
    }

    private static PixelRect Report(string label, nint hwnd)
    {
        Native.GetWindowRect(hwnd, out var rect);
        var r = rect.Pixels;
        Console.WriteLine($"  {label,-7} {r.X},{r.Y} {r.Width}x{r.Height} dpi {Native.GetDpiForWindow(hwnd)}");
        return r;
    }

    private static void Capture(nint hwnd, string file)
    {
        Native.GetWindowRect(hwnd, out var rect);
        var r = rect.Pixels;
        using var bitmap = new System.Drawing.Bitmap(r.Width, r.Height);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
            g.CopyFromScreen(r.X, r.Y, 0, 0, new System.Drawing.Size(r.Width, r.Height));
        bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

    internal static nint WaitForWindow(int rootPid)
    {
        long started = Environment.TickCount64;
        while (Environment.TickCount64 - started < 15000)
        {
            nint found = 0;
            Native.EnumWindows((hwnd, _) =>
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                var name = new System.Text.StringBuilder(64);
                Native.GetClassName(hwnd, name, name.Capacity);
                if (name.ToString() != "Chrome_WidgetWin_1" || string.IsNullOrEmpty(Desktop.Title(hwnd))) return true;
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == rootPid) { found = hwnd; return false; }
                return true;
            }, 0);
            if (found != 0) { Thread.Sleep(1500); return found; }
            Thread.Sleep(200);
        }
        return 0;
    }
}
