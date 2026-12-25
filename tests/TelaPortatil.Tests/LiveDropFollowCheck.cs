using System.Diagnostics;
using System.IO;
using TelaPortatil;

/// <summary>
/// Live check of what dropping a window on a screen of another desktop in Win+Tab does once the switcher closes: the
/// window goes there and the user goes along, with the window focused on the chosen screen. Uses a window of another process (this runner in
/// <c>--editor</c> mode), switches the user's desktop and comes back at the end. Run with <c>--drop-live</c>.
/// </summary>
internal static class LiveDropFollowCheck
{
    internal static int Run()
    {
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        // The switcher explains itself in the app log; keep this run's lines apart from the user's real log.
        string logFolder = Path.Combine(Path.GetTempPath(), "TelaPortatil-drop-live");
        if (Directory.Exists(logFolder)) Directory.Delete(logFolder, recursive: true);
        AppLog.Start(logFolder);
        int exit = 1;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { exit = await RunAsync(app); }
            catch (Exception ex) { Console.WriteLine("FALHOU: " + ex); }
            finally { app.Shutdown(); }
        });
        app.Run();
        AppLog.Flush();
        foreach (var file in Directory.GetFiles(logFolder, "*.log"))
            foreach (var line in File.ReadLines(file).Where(line => line.Contains("alttab") || line.Contains("áreas")))
                Console.WriteLine("  log: " + line[(line.IndexOf(']') + 2)..]);
        return exit;
    }

    private static async Task<int> RunAsync(App app)
    {
        var desktops = app.Desktops;
        var list = desktops.List();
        if (list.Count < 2) { Console.WriteLine("Precisa de pelo menos duas áreas."); return 1; }
        var origin = list.First(d => d.IsCurrent);
        var target = list.First(d => !d.IsCurrent);
        var displays = Desktop.Displays();

        using var editor = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"\"{typeof(LiveDropFollowCheck).Assembly.Location}\" --editor")
        {
            UseShellExecute = false
        }) ?? throw new Exception("Não deu para abrir a janela de teste.");
        try
        {
            nint hwnd = 0;
            for (int i = 0; i < 100 && hwnd == 0; i++)
            {
                await Task.Delay(100);
                editor.Refresh();
                hwnd = editor.MainWindowHandle;
            }
            if (hwnd == 0) throw new Exception("A janela de teste não apareceu.");
            await Task.Delay(300);
            var window = new DesktopWindow(hwnd, (uint)editor.Id, "Gestor de Telas — campo de teste", "teste", false, Desktop.FindDisplay(hwnd, displays)?.Id);
            var screen = displays.FirstOrDefault(d => d.Id != window.DisplayId) ?? displays[0];

            // The same steps the drop runs after closing the switcher. A test cannot open the switcher in front while the
            // user works in another app (Windows refuses it the focus), so the window itself is left out here.
            await desktops.MoveWindowAsync(hwnd, target.Id);
            await Desktop.MoveAsync(window, screen, maximize: false);
            await desktops.SwitchToAsync(target.Id, hwnd);
            await Task.Delay(800);

            var now = desktops.List().First(d => d.IsCurrent);
            bool followed = now.Id == target.Id;
            bool moved = desktops.DesktopOf(hwnd) == target.Id;
            bool focused = Native.GetForegroundWindow() == hwnd;
            bool onScreen = Desktop.FindDisplay(hwnd, displays)?.Id == screen.Id;
            Console.WriteLine($"{(followed ? "OK" : "FALHOU")}: foi junto para a nº {target.Number} (está na nº {now.Number})");
            Console.WriteLine($"{(moved ? "OK" : "FALHOU")}: a janela está na nº {target.Number}");
            Console.WriteLine($"{(focused ? "OK" : "FALHOU")}: a janela ficou em foco");
            Console.WriteLine($"{(onScreen ? "OK" : "FALHOU")}: a janela está na tela escolhida ({screen.Name})");
            await desktops.SwitchToAsync(origin.Id);
            await Task.Delay(500);
            return followed && moved && focused && onScreen ? 0 : 1;
        }
        finally
        {
            editor.Kill();
        }
    }
}
