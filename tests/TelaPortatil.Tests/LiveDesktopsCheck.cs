using System.Diagnostics;
using TelaPortatil;

/// <summary>
/// Live check of the virtual desktop service on this machine, without switching the user's desktop: reads the list,
/// sends a window of another process (this runner in <c>--editor</c> mode; the app never moves its own windows) to
/// another desktop and screen and back, and creates and removes an extra desktop at the end of the list.
/// Run with <c>--desktops-live</c>.
/// </summary>
internal static class LiveDesktopsCheck
{
    internal static int Run()
    {
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        int exit = 1;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { exit = await RunAsync(app); }
            catch (Exception ex) { Console.WriteLine("FALHOU: " + ex); }
            finally { app.Shutdown(); }
        });
        app.Run();
        return exit;
    }

    private static async Task<int> RunAsync(App app)
    {
        var desktops = app.Desktops;
        var list = desktops.List();
        var current = list.First(d => d.IsCurrent);
        Console.WriteLine($"áreas: {list.Count}, atual = nº {current.Number}, interface interna: {desktops.UsesInternalApi}");
        var displays = Desktop.Displays();
        var others = Desktop.WindowsOnOtherDesktops(displays, 0, desktops.DesktopOf, current.Id);
        Console.WriteLine($"janelas em outras áreas: {others.Count}");

        using var editor = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"\"{typeof(LiveDesktopsCheck).Assembly.Location}\" --editor")
        {
            UseShellExecute = false
        }) ?? throw new Exception("Não deu para abrir a janela de teste.");
        nint hwnd = 0;
        for (int i = 0; i < 100 && hwnd == 0; i++)
        {
            await Task.Delay(100);
            editor.Refresh();
            hwnd = editor.MainWindowHandle;
        }
        if (hwnd == 0) throw new Exception("A janela de teste não apareceu.");
        await Task.Delay(300);
        try
        {
            return await MoveAndBackAsync(desktops, displays, list, current, hwnd, (uint)editor.Id);
        }
        finally
        {
            editor.Kill();
        }
    }

    private static async Task<int> MoveAndBackAsync(VirtualDesktops desktops, IReadOnlyList<DisplayInfo> displays,
        IReadOnlyList<VirtualDesktopInfo> list, VirtualDesktopInfo current, nint hwnd, uint processId)
    {
        if (desktops.DesktopOf(hwnd) != current.Id) throw new Exception("A janela de teste não nasceu na área atual.");

        bool created = false;
        Guid target;
        if (list.Count > 1) target = list.First(d => !d.IsCurrent).Id;
        else
        {
            target = await desktops.CreateAsync() ?? throw new Exception("Não deu para criar uma área de teste.");
            created = true;
        }

        await desktops.MoveWindowAsync(hwnd, target);
        bool moved = desktops.DesktopOf(hwnd) == target && desktops.List().First(d => d.IsCurrent).Id == current.Id;
        Console.WriteLine($"{(moved ? "OK" : "FALHOU")}: janela foi para outra área sem trocar a área atual");
        await Task.Delay(200);
        bool listed = Desktop.WindowsOnOtherDesktops(displays, 0, desktops.DesktopOf, current.Id)
            .Any(window => window.Handle == hwnd && window.DesktopId == target);
        Console.WriteLine($"{(listed ? "OK" : "FALHOU")}: a janela aparece na lista da outra área (prévia ao arrastar)");
        moved &= listed;

        bool screenOk = true;
        if (displays.Count > 1)
        {
            var info = new DesktopWindow(hwnd, processId, "Gestor de Telas — campo de teste", "teste", false, Desktop.FindDisplay(hwnd, displays)?.Id);
            var other = displays.First(d => d.Id != info.DisplayId);
            await Desktop.MoveAsync(info, other, maximize: false);
            screenOk = Desktop.FindDisplay(hwnd, displays)?.Id == other.Id && desktops.DesktopOf(hwnd) == target;
            Console.WriteLine($"{(screenOk ? "OK" : "FALHOU")}: na outra área, a janela também mudou de tela");
        }

        await desktops.MoveWindowAsync(hwnd, current.Id);
        bool back = desktops.DesktopOf(hwnd) == current.Id;
        Console.WriteLine($"{(back ? "OK" : "FALHOU")}: janela voltou para a área atual");

        int before = desktops.List().Count;
        var extra = created ? target : await desktops.CreateAsync();
        bool grew = extra != null && desktops.List().Count == (created ? before : before + 1);
        if (extra != null) await desktops.RemoveAsync(extra.Value);
        var after = desktops.List();
        bool cleaned = after.All(d => d.Id != extra) && after.First(d => d.IsCurrent).Id == current.Id;
        Console.WriteLine($"{(grew && cleaned ? "OK" : "FALHOU")}: área extra criada e fechada sem sair da atual");

        return moved && screenOk && back && grew && cleaned ? 0 : 1;
    }
}
