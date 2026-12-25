using System.IO;
using TelaPortatil;

/// <summary>
/// Moves an existing window (first visible window whose process name matches) to another screen with a different
/// scale and back, printing every rectangle/DPI change it goes through, then puts it back where it was.
/// </summary>
internal static class LiveMoveProbe
{
    internal static int Run(string processName)
    {
        string logs = Path.Combine(Path.GetTempPath(), "TelaPortatil-probe-" + Environment.ProcessId);
        AppLog.Start(logs);
        var displays = Desktop.Displays();
        var window = Desktop.Windows(displays).FirstOrDefault(w =>
            string.Equals(w.AppName, processName, StringComparison.OrdinalIgnoreCase) && !w.Minimized);
        if (window == null) { Console.WriteLine("Janela não encontrada."); return 3; }
        var home = Desktop.FindDisplay(window.Handle, displays)!;
        var other = displays.FirstOrDefault(d => Math.Abs(d.Scale - home.Scale) > 0.01) ?? displays.First(d => d.Id != home.Id);
        Native.GetWindowRect(window.Handle, out var startRect);
        bool zoomed = Native.IsZoomed(window.Handle);
        Console.WriteLine($"janela '{window.Title}' em {home.Name} {home.Scale:0.##}x, maximizada {zoomed}; destino {other.Name} {other.Scale:0.##}x work {other.Work.Width}x{other.Work.Height}");
        try
        {
            Step("ida", window, other);
            Step("volta", window, home);
        }
        finally
        {
            if (!zoomed)
            {
                var r = startRect.Pixels;
                Native.SetWindowPos(window.Handle, 0, r.X, r.Y, r.Width, r.Height, 0x0004 | 0x0010);
            }
        }
        Thread.Sleep(1700);
        AppLog.Stop();
        Console.WriteLine("-- log gravado");
        foreach (string file in Directory.GetFiles(logs)) Console.Write(File.ReadAllText(file));
        Directory.Delete(logs, recursive: true);
        return 0;
    }

    private static void Step(string label, DesktopWindow window, DisplayInfo display)
    {
        Console.WriteLine($"-- {label} para {display.Name}");
        long started = Environment.TickCount64;
        var move = Desktop.MoveAsync(window, display, maximize: false);
        string last = "";
        while (Environment.TickCount64 - started < 2500)
        {
            Native.GetWindowRect(window.Handle, out var rect);
            var r = rect.Pixels;
            string now = $"{r.X},{r.Y} {r.Width}x{r.Height} dpi {Native.GetDpiForWindow(window.Handle)}{(move.IsCompleted ? " (move terminou)" : "")}";
            if (now != last) Console.WriteLine($"  {Environment.TickCount64 - started,5} ms  {now}");
            last = now;
            Thread.Sleep(20);
        }
        if (move.IsFaulted) Console.WriteLine("  erro: " + move.Exception!.GetBaseException().Message);
    }
}
