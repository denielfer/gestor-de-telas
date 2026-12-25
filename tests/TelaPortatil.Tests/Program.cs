using TelaPortatil;
using System.IO;
using System.Windows;
using System.Windows.Controls;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--integration-checks") return IntegrationChecks.Run(args[1]);
        if (args.Length == 2 && args[0] == "--readme-images") return ReadmeImages.Run(args[1]);
        if (args.Length == 2 && args[0] == "--readme-panel-images") return ReadmePanelImages.Run(args[1]);
        if (args.Length == 2 && args[0] == "--move-probe") return LiveMoveProbe.Run(args[1]);
        if (args.Length == 2 && args[0] == "--watch-live") return LiveWatchCheck.Run(args[1]);
        if (args.Length == 2 && args[0] == "--move-live") return LiveMoveCheck.Run(args[1]);
        if (args.Length == 1 && args[0] == "--desktops-live") return LiveDesktopsCheck.Run();
        if (args.Length == 1 && args[0] == "--drop-live") return LiveDropFollowCheck.Run();
        if (args.Length is >= 1 and <= 3 && args[0] == "--switch-live") { LiveSwitchCheck.Direct = args.Contains("direto"); return LiveSwitchCheck.Run(args.Length >= 2 && int.TryParse(args[1], out int rounds) ? rounds : 6); }
        if (args.Length is 2 or 3 && args[0] == "--alt-tab-live") return LiveAltTabCapture.Run(args[1], args.Length == 3 ? args[2] : null);
        if (args.Length == 2 && args[0] == "--keyboard-alternatives-preview") return KeyboardSnapshot.Render(args[1], showAlternatives: true);
        if (args.Length is 2 or 3 && args[0] == "--keyboard-preview") return KeyboardSnapshot.Render(args[1], args.Length == 3 ? args[2] : null);
        if (args.Length == 2 && args[0] == "--swipe-recorder") return SwipeRecorder.Run(args[1]);
        if (args.Length == 3 && args[0] == "--keyboard-suggestions-preview") return KeyboardSnapshot.Render(args[1], suggestionsFor: args[2]);
        if (args.Contains("--editor"))
        {
            var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 24, Margin = new Thickness(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var layout = new Grid();
            layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
            layout.Children.Add(editor);
            System.Windows.Automation.AutomationProperties.SetName(editor, "Campo de teste editável");
            var leave = new Button { Content = "Sair do campo de texto", Margin = new Thickness(24), Height = 48 };
            Grid.SetRow(leave, 1); layout.Children.Add(leave);
            var window = new Window { Title = "Gestor de Telas — campo de teste", Width = 680, Height = 400, Content = layout };
            // Lets the live checks that open this window still bring their own switcher to the front (ASFW_ANY).
            window.Loaded += (_, _) => leave.Focus();
            // Lets the live checks that open this window still bring their own switcher to the front (ASFW_ANY);
            // only the foreground process may grant that, so it is done each time this window is activated.
            window.Activated += (_, _) => Native.AllowSetForegroundWindow(unchecked((uint)-1));
            return new Application().Run(window);
        }
        int passed = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception("FALHOU: " + name); Console.WriteLine("OK " + name); passed++; }
        var automatic = new AutoKeyboardPolicy();
        Check("mouse em campo editável não abre teclado", automatic.Evaluate("campo-a") == AutoKeyboardAction.None);
        Check("toque em campo editável abre teclado", automatic.Evaluate("campo-a", true) == AutoKeyboardAction.Show);
        Check("foco repetido não reabre", automatic.Evaluate("campo-a") == AutoKeyboardAction.None);
        automatic.ManualVisibility(false);
        Check("ocultar é respeitado", automatic.Evaluate("campo-a") == AutoKeyboardAction.None);
        Check("novo toque no mesmo campo reabre", automatic.Evaluate("campo-a", true) == AutoKeyboardAction.Show);
        Check("sair do campo oculta teclado automático", automatic.Evaluate(null) == AutoKeyboardAction.Hide);
        Check("botão não abre teclado", automatic.Evaluate(null) == AutoKeyboardAction.None);
        automatic.Evaluate("campo-a", true); automatic.ManualVisibility(false);
        Check("mouse em outro campo não reabre após ocultar", automatic.Evaluate("campo-b") == AutoKeyboardAction.None);
        Check("toque em outro campo reabre após ocultar", automatic.Evaluate("campo-b", true) == AutoKeyboardAction.Show);
        automatic.ManualVisibility(true);
        Check("teclado aberto manualmente permanece", automatic.Evaluate(null) == AutoKeyboardAction.None);
        automatic.Reset();
        Check("foco sem toque após reconectar não abre", automatic.Evaluate("campo-b") == AutoKeyboardAction.None);
        Check("toque após reconectar abre", automatic.Evaluate("campo-b", true) == AutoKeyboardAction.Show);
        Check("assinatura de mouse não é toque", !TouchActivationGate.IsTouch(0));
        Check("caneta não é toque", !TouchActivationGate.IsTouch(0xFF515700));
        Check("toque é identificado pelo Windows", TouchActivationGate.IsTouch(0xFF515780));
        Check("ID variável de contato mantém origem touch", TouchActivationGate.IsTouch(0xFF5157B2));
        Check("assinatura expandida para 64 bits", TouchActivationGate.IsTouch(0xFFFFFFFFFF515780));
        Check("metadados desconhecidos não abrem teclado", !TouchActivationGate.IsTouch(0x12345680));
        var gate = new TouchActivationGate();
        gate.Record(0xFF515780, 100, 200, 1000);
        var selection = gate.Read(1160)!;
        Check("foco atrasado conserva toque e coordenadas", selection == new TouchSelection(100, 200, 1000));
        Check("toque é usado uma única vez", gate.Consume(selection, 1200) && !gate.Consume(selection, 1201));
        gate.Record(0xFF515780, 100, 200, 2000);
        Check("toque antigo não autoriza novo foco", gate.Read(3201) == null);
        gate.Record(0xFF515780, 100, 200, 4000);
        gate.Record(0, 100, 200, 4100);
        Check("mouse cancela toque pendente", gate.Read(4200) == null);
        gate.Record(0xFF515780, 100, 200, 5000); gate.Clear();
        Check("ocultar ou desabilitar cancela toque pendente", gate.Read(5100) == null);
        var touch = new TouchGesture();
        Check("contato inicial", touch.Begin(1, 30, 20));
        touch.Move(1, 35, 24);
        Check("pequena oscilação do dedo permite toque", touch.End(1, true));
        Check("um contato não dispara duas vezes", !touch.End(1, true));
        touch.Begin(2, 20, 20); touch.Move(2, 20, 60);
        Check("arrasto fornece deslocamento para rolagem", touch.Dragged && touch.DeltaY == 40);
        touch.Move(2, 20, 20);
        Check("arrasto que volta ao início não clica", !touch.End(2, true));
        touch.Begin(3, 20, 20);
        Check("soltar fora cancela", !touch.End(3, false));
        touch.Begin(4, 20, 20);
        Check("segundo dedo não rouba contato", !touch.Begin(5, 20, 20) && !touch.End(5, true));
        Check("primeiro dedo continua válido", touch.End(4, true));
        touch.Begin(6, 20, 20); touch.Cancel();
        Check("perda de captura cancela clique", !touch.End(6, true));
        touch.Begin(7, 20, 20); touch.Move(7, 40, 20);
        Check("arrasto horizontal não clica", !touch.End(7, true));
        var keyboard = new KeyboardComposer();
        Check("ç independente do layout físico", keyboard.Type("ç") == "ç");
        keyboard.ToggleShift(); Check("shift de uma tecla", keyboard.Type("a") == "A" && keyboard.Type("b") == "b");
        keyboard.ToggleCaps(); keyboard.ToggleShift(); Check("caps + shift", keyboard.Type("c") == "c" && keyboard.Type("d") == "D");
        keyboard.Reset();
        foreach (var item in new[] { ("´", "a", "á"), ("~", "o", "õ"), ("^", "e", "ê"), ("`", "a", "à"), ("~", " ", "~"), ("´", "x", "´x") })
        { keyboard.SetAccent(item.Item1); Check("composição " + item.Item3, keyboard.Type(item.Item2) == item.Item3); }
        keyboard.SetAccent("~"); Check("backspace cancela acento", keyboard.CancelAccent() && keyboard.Type("a") == "a");
        keyboard.SetAccent("´"); keyboard.ToggleShift(); Check("acento maiúsculo", keyboard.Type("a") == "Á");
        keyboard.Reset(); Check("ocultar limpa modificadores", !keyboard.Upper && keyboard.Accent == null);
        var work = new PixelRect(-1920, -100, 1920, 1040);
        var centered = Placement.Center(new(4000, 300, 2500, 1600), work);
        Check("janela grande em monitor de coordenada negativa", centered == work);
        Check("centralização", Placement.Center(new(0, 0, 800, 600), work) == new PixelRect(-1360, 120, 800, 600));
        Check("mover de 200% para 100% mantém tamanho lógico",
            Placement.MoveBetweenScreens(new(0, 0, 2400, 1800), 2, 1, work) == new PixelRect(-1560, -30, 1200, 900));
        Check("mover de 100% para 200% limita só depois de escalar",
            Placement.MoveBetweenScreens(new(0, 0, 1200, 900), 1, 2, new(0, 0, 3000, 1900)) == new PixelRect(300, 50, 2400, 1800));
        Check("janela alta na escala menor é limitada à área útil",
            Placement.MoveBetweenScreens(new(0, 0, 2800, 2200), 2, 1, work) == new PixelRect(-1660, -100, 1400, 1040));
        Check("pouso pré-escala para escala menor dobra o tamanho na posição final",
            Placement.BeforeRescale(new(-1800, 60, 1000, 700), 2, 1) == new PixelRect(-1800, 60, 2000, 1400));
        Check("pouso pré-escala para escala maior reduz o tamanho",
            Placement.BeforeRescale(new(500, 100, 2000, 1400), 1, 2) == new PixelRect(500, 100, 1000, 700));
        Check("pouso sem mudança de escala é o próprio alvo",
            Placement.BeforeRescale(new(10, 20, 300, 200), 1.5, 1.5) == new PixelRect(10, 20, 300, 200));
        AppLogChecks.Run(Check);
        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            var position = Placement.Keyboard(work, scale);
            Check("teclado dentro da área útil DPI " + scale, position.X >= work.X && position.Y >= work.Y && position.Right <= work.Right && position.Bottom <= work.Bottom);
        }
        var portrait = new PixelRect(0, 0, 600, 1000);
        Check("teclado em retrato", Placement.Keyboard(portrait, 2).Width < portrait.Width);
        string temporary = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid());
        try
        {
            var store = new SettingsStore(temporary);
            Check("primeira execução", store.Load() == new Preferences());
            Check("administrador vem desligado por padrão", !store.Load().RunAsAdmin);
            store.Save(new("display-ficticio", false)); Check("persistência", store.Load() == new Preferences("display-ficticio", false));
            store.Save(new("outra-tela", true)); Check("substituição atômica", store.Load().DisplayId == "outra-tela");
            File.WriteAllText(Path.Combine(temporary, "settings.json"), "invalid"); Check("recuperação de configuração inválida", store.Load() == new Preferences());
            File.WriteAllText(Path.Combine(temporary, "settings.json"), "{\"DisplayId\":\"teste\",\"ShowDock\":false}");
            var legacy = store.Load();
            Check("configuração anterior habilita teclado automático e substituição Alt+Tab", legacy.AutoKeyboard && legacy.ReplaceAltTab);
            Check("configuração sem a opção de administrador fica desligada", !legacy.RunAsAdmin);
            store.Save(new("outra-tela", RunAsAdmin: true));
            Check("opção de administrador já ligada continua ligada", store.Load().RunAsAdmin);
            store.Save(new("outra-tela", true, true, false));
            Check("preferência de desabilitar Alt+Tab persiste", !store.Load().ReplaceAltTab);
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
        Check("enumeração de monitores", Desktop.Displays().Count > 0);
        Check("exclusão das próprias janelas", Desktop.Windows().All(w => w.ProcessId != Environment.ProcessId));
        ObservationChecks.Run(Check);
        TouchInputChecks.Run(Check);
        RawTouchChecks.Run(Check);
        PreviewChecks.Run(Check);
        PreviewRangeChecks.Run(Check);
        PerformanceChecks.Run(Check);
        DragDropChecks.Run(Check);
        AltTabChecks.Run(Check);
        Console.WriteLine($"{passed} verificações passaram.");
        return 0;
    }
}
