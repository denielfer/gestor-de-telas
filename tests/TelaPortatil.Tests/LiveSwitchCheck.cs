using System.Reflection;
using System.Windows.Threading;
using TelaPortatil;

/// <summary>
/// Live check of switching desktops from the Win+Tab switcher, the way a click on a desktop card does it: opens the
/// switcher, asks for the other desktop, waits, and checks that Windows stayed there (desktop and focused window).
/// Alternates a few times and ends on the desktop it started from. Switches the user's desktop while it runs.
/// Run with <c>--switch-live [rodadas]</c>.
/// </summary>
internal static class LiveSwitchCheck
{
    /// <summary>Calls the desktop service directly, without opening and closing the switcher around it.</summary>
    internal static bool Direct;

    internal static int Run(int rounds)
    {
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        int exit = 1;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { exit = await RunAsync(app, rounds); }
            catch (Exception ex) { Console.WriteLine("FALHOU: " + ex); }
            finally { app.Shutdown(); }
        });
        app.Run();
        return exit;
    }

    private static async Task<int> RunAsync(App app, int rounds)
    {
        var desktops = app.Desktops;
        var start = desktops.List();
        if (start.Count < 2) { Console.WriteLine("Precisa de pelo menos duas áreas."); return 1; }
        Guid origin = start.First(d => d.IsCurrent).Id;
        var switcher = new AltTabWindow(app);
        var switchTo = typeof(AltTabWindow).GetMethod("SwitchToDesktopAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var display = Desktop.Displays().First(d => d.Primary);
        int failures = 0;
        for (int round = 1; round <= rounds; round++)
        {
            var list = desktops.List();
            // Odd rounds leave the starting desktop, even rounds come back to it.
            var target = round % 2 == 1 ? list.First(d => !d.IsCurrent) : list.FirstOrDefault(d => d.Id == origin && !d.IsCurrent) ?? list.First(d => !d.IsCurrent);
            long started = Environment.TickCount64;
            if (Direct)
            {
                await desktops.SwitchToAsync(target.Id);
            }
            else
            {
                switcher.Open(display, SwitcherMode.Screens);
                await Task.Delay(500);
                started = Environment.TickCount64;
                await (Task)switchTo.Invoke(switcher, [target])!;
            }
            await Task.Delay(1500);
            Guid now = desktops.List().First(d => d.IsCurrent).Id;
            Guid? focus = desktops.DesktopOf(Native.GetForegroundWindow());
            bool ok = now == target.Id && (focus == null || focus == target.Id);
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FALHOU")}: rodada {round} pediu nº {target.Number}, ficou na nº {desktops.List().First(d => d.IsCurrent).Number}" +
                              $", foco na nº {(focus is { } f ? desktops.List().FirstOrDefault(d => d.Id == f)?.Number.ToString() ?? "?" : "-")} ({Environment.TickCount64 - started} ms)");
        }
        if (desktops.List().First(d => d.IsCurrent).Id != origin)
        {
            await desktops.SwitchToAsync(origin);
            await Task.Delay(800);
        }
        switcher.Close();
        return failures == 0 ? 0 : 1;
    }
}
