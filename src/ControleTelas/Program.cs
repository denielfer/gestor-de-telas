using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ControleTelas;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--watchdog")
            return DisplayGuard.Run(args);
        if (args.Length is 2 or 3 && args[0] == "--render-settings-preview")
        {
            RenderPreview(new Window { Width = 1000, Height = 860, Background = Brushes.Black,
                Content = new DisplaySettingsView(args.Length == 3 ? args[2] : null) }, args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--diagnose-settings")
        {
            try
            {
                var editor = SettingsSession.Read();
                var snapshot = editor.Snapshot;
                var edits = editor.Monitors;
                var unchanged = DisplayPreferences.Build(snapshot, edits);
                DisplayService.Validate(unchanged.Snapshot);
                var checks = edits.Select(edit =>
                {
                    var previous = edit.Mode;
                    var alternative = edit.Modes.FirstOrDefault(m => m.Width == previous.Width && m.Height == previous.Height && !DisplayPreferences.SameRate(m, previous)) ??
                        edit.Modes.FirstOrDefault(m => m.Width != previous.Width || m.Height != previous.Height);
                    var result = "Sem outro modo";
                    if (alternative is not null)
                    {
                        try
                        {
                            edit.Mode = alternative;
                            DisplayService.Validate(DisplayPreferences.Build(snapshot, edits).Snapshot);
                            result = "OK";
                        }
                        catch (Exception ex) { result = ex.Message; }
                        finally { edit.Mode = previous; }
                    }
                    return new { edit.Monitor.Name, edit.Monitor.GdiName, modeCount = edit.Modes.Length,
                        current = previous, alternative, validation = result, hdr = edit.Hdr };
                }).ToArray();
                object ValidateEdit(string name, Action change)
                {
                    var saved = edits.Select(e => (e.Mode, e.Rotation, e.X, e.Y, e.Primary)).ToArray();
                    try
                    {
                        change();
                        DisplayService.Validate(DisplayPreferences.Build(snapshot, edits).Snapshot);
                        return new { name, validation = "OK" };
                    }
                    catch (Exception ex) { return new { name, validation = ex.Message }; }
                    finally
                    {
                        for (var i = 0; i < edits.Length; i++)
                            (edits[i].Mode, edits[i].Rotation, edits[i].X, edits[i].Y, edits[i].Primary) = saved[i];
                    }
                }
                void Arrange()
                {
                    var x = 0;
                    foreach (var edit in edits.OrderByDescending(e => e.Primary))
                    { edit.X = x; edit.Y = 0; x += (int)edit.DesktopWidth; }
                }
                var advancedChecks = new[]
                {
                    ValidateEdit("posição em linha", Arrange),
                    ValidateEdit("resolução alternativa", () =>
                    {
                        var edit = edits[0];
                        edit.Mode = edit.Modes.Where(m => m.Width <= edit.Mode.Width && m.Height <= edit.Mode.Height &&
                            (m.Width != edit.Mode.Width || m.Height != edit.Mode.Height))
                            .OrderByDescending(m => m.Width * (ulong)m.Height).ThenBy(m => Math.Abs(m.Hertz - edit.Mode.Hertz)).First();
                        Arrange();
                    }),
                    ValidateEdit("orientação retrato", () => { edits[0].Rotation = 2; Arrange(); }),
                    ValidateEdit("tela principal", () =>
                    {
                        var next = edits.FirstOrDefault(e => !e.Primary) ?? edits[0];
                        foreach (var edit in edits) edit.Primary = edit == next;
                    })
                };
                var rotationChecks = edits.Select(edit =>
                {
                    var saved = edits.Select(e => (e.Rotation, e.X, e.Y)).ToArray();
                    try
                    {
                        edit.Rotation = 2; Arrange();
                        var plan = DisplayPreferences.Build(snapshot, edits).Snapshot;
                        DisplayService.Validate(plan);
                        return new { edit.Monitor.Name, validation = "OK" };
                    }
                    catch (Exception ex) { return new { edit.Monitor.Name, validation = ex.Message }; }
                    finally
                    {
                        for (var i = 0; i < edits.Length; i++) (edits[i].Rotation, edits[i].X, edits[i].Y) = saved[i];
                    }
                }).ToArray();
                var hdrSessionValidation = "Sem monitor HDR ativo que permita alterações";
                var hdrMonitor = edits.FirstOrDefault(e => e.Hdr.CanChange);
                if (hdrMonitor is not null)
                {
                    var previous = hdrMonitor.HdrEnabled;
                    try
                    {
                        hdrMonitor.HdrEnabled = !previous;
                        var live = SettingsSession.Read();
                        var merged = SettingsSession.Rebase(snapshot, edits, live);
                        var hdrPlan = DisplayPreferences.Build(live.Snapshot, merged);
                        DisplayService.Validate(hdrPlan.Snapshot);
                        hdrSessionValidation = "OK — pedido de HDR atualizado e validado; nenhuma alteração aplicada";
                    }
                    catch (Exception ex) { hdrSessionValidation = ex.Message; }
                    finally { hdrMonitor.HdrEnabled = previous; }
                }
                File.WriteAllText(args[1], JsonSerializer.Serialize(new { unchangedValid = true, checks, advancedChecks, rotationChecks, hdrSessionValidation }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[1], ex.ToString()); return 1; }
        }
        if (args.Length == 1 && args[0] is "--enable-startup" or "--disable-startup")
        {
            StartupRegistration.SetEnabled(args[0] == "--enable-startup");
            Console.WriteLine(StartupRegistration.IsEnabled ? StartupRegistration.Command : "Inicialização desativada.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--render-tray-preview")
        {
            var preview = new MainWindow(true);
            using var menu = preview.CreateTrayPreview();
            menu.Size = menu.GetPreferredSize(System.Drawing.Size.Empty);
            menu.CreateControl();
            using var bitmap = new System.Drawing.Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, menu.Size));
            bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--render-preview")
        {
            RenderPreview(new MainWindow(true), args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--diagnose")
        {
            try
            {
                var snapshot = DisplayService.Query();
                var monitors = DisplayService.Describe(snapshot);
                // Driver validation only; this mode never calls SDC_APPLY.
                DisplayService.Validate(snapshot);
                var connected = DisplayService.Query(NativeDisplay.AllPaths);
                DisplayService.EnsureConnected(snapshot, connected);
                var catalogFile = File.Exists(SnapshotStore.CatalogPath) ? SnapshotStore.CatalogPath : SnapshotStore.BackupPath;
                var seed = File.Exists(catalogFile) ? SnapshotStore.Load(catalogFile) : null;
                if (seed is not null && seed.Monitors.Length == 0)
                    seed = DisplayService.WithDescriptions(seed, DisplayService.DescribeSaved(seed));
                var catalog = DisplayService.Discover(seed, snapshot, connected);
                var monitorStates = MonitorCatalog.States(catalog, snapshot, connected);
                var activateAllValidation = "OK";
                try
                {
                    DisplayService.Validate(MonitorCatalog.Select(catalog, snapshot,
                        monitorStates.Where(s => s.Connected).Select(s => s.Info.Key).ToHashSet(), connected));
                }
                catch (Exception ex) { activateAllValidation = ex.Message; }
                var reactivate = monitorStates.Where(state => !state.Active && state.Connected).Select(state =>
                {
                    try
                    {
                        var selection = snapshot.Paths.Select(p => p.Key).Append(state.Info.Key).ToHashSet();
                        DisplayService.Validate(MonitorCatalog.Select(catalog, snapshot, selection, connected));
                        return new { enabled = state.Info.GdiName, state.Info.Output, validation = "OK" };
                    }
                    catch (Exception ex) { return new { enabled = state.Info.GdiName, state.Info.Output, validation = ex.Message }; }
                }).ToArray();
                var withoutSavedLayout = DisplayService.Discover(null, snapshot, connected);
                var detectedByGpu = MonitorCatalog.States(withoutSavedLayout, snapshot, connected);
                var activateDetected = detectedByGpu.Where(state => !state.Active && state.Connected).Select(state =>
                {
                    try
                    {
                        var selection = snapshot.Paths.Select(p => p.Key).Append(state.Info.Key).ToHashSet();
                        DisplayService.Validate(MonitorCatalog.Select(withoutSavedLayout, snapshot, selection, connected));
                        return new { enabled = state.Info.GdiName, validation = "OK" };
                    }
                    catch (Exception ex) { return new { enabled = state.Info.GdiName, validation = ex.Message }; }
                }).ToArray();
                var without = monitors.Where(_ => monitors.Length > 1).Select(monitor =>
                {
                    try
                    {
                        var selection = snapshot.Paths.Where(p => p.Key != monitor.Key).Select(p => p.Key).ToHashSet();
                        DisplayService.Validate(DisplayService.Keep(snapshot, selection));
                        return new { disabled = monitor.GdiName, monitor.Width, monitor.Height, validation = "OK" };
                    }
                    catch (Exception ex) { return new { disabled = monitor.GdiName, monitor.Width, monitor.Height, validation = ex.Message }; }
                }).ToArray();
                var restoreValidation = "Sem backup";
                if (File.Exists(SnapshotStore.BackupPath))
                {
                    try
                    {
                        var saved = DisplayService.PrepareRestore(DisplayService.Relink(SnapshotStore.Load(SnapshotStore.BackupPath), connected), snapshot);
                        DisplayService.EnsureConnected(saved, connected, catalog.Monitors);
                        DisplayService.Validate(saved);
                        restoreValidation = "OK";
                    }
                    catch (Exception ex) { restoreValidation = ex.Message; }
                }
                File.WriteAllText(args[1], JsonSerializer.Serialize(new { monitors, validation = "OK", paths = snapshot.Paths.Length,
                    restoreIdentities = "OK", without, restoreValidation, startupEnabled = StartupRegistration.IsEnabled,
                    monitorStates, reactivate, detectedByGpu, activateDetected, activateAllValidation },
                    new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[1], ex.ToString()); return 1; }
        }
        using var single = new Mutex(true, @"Local\ControleTelas.Main", out var first);
        if (!first)
        {
            if (!args.Contains("--tray"))
            {
                try { using var show = EventWaitHandle.OpenExisting(@"Local\ControleTelas.Show"); show.Set(); }
                catch (WaitHandleCannotBeOpenedException)
                { MessageBox.Show("O Controle de Telas já está aberto. Use o ícone perto do relógio para abrir a janela.", "Controle de Telas"); }
            }
            return 0;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.Message, "Controle de Telas", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        var window = new MainWindow();
        app.MainWindow = window;
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ControleTelas.Show");
        var activation = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.BeginInvoke(window.ShowWindow), null, Timeout.Infinite, false);
        window.Start(args.Contains("--tray"));
        try { app.Run(); }
        finally { activation.Unregister(null); }
        return 0;
    }

    internal static ProcessStartInfo SelfStart()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executável não encontrado.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(StartupRegistration.HostAssemblyPath);
        return info;
    }

    private static void RenderPreview(Window preview, string file)
    {
        var width = (int)preview.Width; var height = (int)preview.Height;
        var content = (FrameworkElement)preview.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(preview.Background, null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new VisualBrush(content), null,
                new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(file); encoder.Save(output);
    }
}
