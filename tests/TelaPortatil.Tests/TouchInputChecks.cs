using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using TelaPortatil;

internal static class TouchInputChecks
{
    public static void Run(Action<string, bool> check)
    {
        // A hidden presentation source exercises WPF routing/capture without moving the mouse
        // or injecting input into the user's applications. This is not a hardware touch test.
        var app = new App(); app.InitializeComponent();
        using var source = new HwndSource(new HwndSourceParameters("Touch input checks")
        { Width = 400, Height = 300, WindowStyle = unchecked((int)0x80000000) });
        var root = new Grid { Width = 400, Height = 300 };
        source.RootVisual = root;

        var button = new TouchButton { Content = "Testar", Width = 150, Height = 60, Focusable = false };
        root.Children.Add(button); Layout(root);
        int clicks = 0; button.Click += (_, _) => clicks++;
        using (var finger = new Finger(101, source, root))
        {
            finger.Send(button, UIElement.PreviewTouchDownEvent, new Point(40, 30));
            check("botão captura toque e mostra pressionado", finger.Captured == button && TouchInput.GetIsPressed(button));
            finger.Send(button, UIElement.PreviewTouchUpEvent, new Point(40, 30));
            check("toque direto dispara Click uma vez", clicks == 1 && finger.Captured == null && !TouchInput.GetIsPressed(button));
            finger.Send(button, UIElement.PreviewTouchUpEvent, new Point(40, 30));
            check("TouchUp repetido não repete ação", clicks == 1);
            finger.Send(button, UIElement.PreviewTouchDownEvent, new Point(40, 30));
            finger.Capture(null);
            finger.Send(button, UIElement.PreviewTouchUpEvent, new Point(40, 30));
            check("perda real de captura não dispara Click", clicks == 1);
            finger.Send(button, UIElement.PreviewTouchDownEvent, new Point(40, 30));
            finger.Send(button, UIElement.PreviewTouchUpEvent, new Point(200, 30));
            check("soltar fora do botão não dispara Click", clicks == 1);
        }
        root.Children.Clear();
        var toggle = new TouchCheckBox { Content = "Opção", Width = 180, Height = 60 };
        root.Children.Add(toggle); Layout(root);
        int changes = 0; toggle.Click += (_, _) => changes++;
        using (var finger = new Finger(102, source, root))
        {
            finger.Send(toggle, UIElement.PreviewTouchDownEvent, new Point(30, 30));
            finger.Send(toggle, UIElement.PreviewTouchUpEvent, new Point(30, 30));
            check("checkbox alterna e dispara seu handler", toggle.IsChecked == true && changes == 1);
        }
        root.Children.Clear();
        var stack = new StackPanel();
        var scroller = new ScrollViewer { Width = 250, Height = 120, Content = stack };
        var scrollButton = new TouchButton { Height = 80, Content = "Arrastar" };
        stack.Children.Add(scrollButton); stack.Children.Add(new Border { Height = 500 });
        root.Children.Add(scroller); Layout(root);
        int dragClicks = 0; scrollButton.Click += (_, _) => dragClicks++;
        using (var finger = new Finger(103, source, root))
        {
            finger.Send(scrollButton, UIElement.PreviewTouchDownEvent, new Point(40, 50));
            finger.Send(scrollButton, UIElement.PreviewTouchMoveEvent, new Point(40, 15));
            Layout(root);
            finger.Send(scrollButton, UIElement.PreviewTouchUpEvent, new Point(40, 15));
            check("arrastar sobre botão rola a lista sem clicar", scroller.VerticalOffset > 0 && dragClicks == 0);
        }
        root.Children.Clear();
        var grip = new Border { Width = 300, Height = 50, Background = System.Windows.Media.Brushes.Transparent };
        root.Children.Add(grip); Layout(root);
        PixelRect? moved = null;
        var drag = new WindowDrag(grip, () => new PixelRect(100, 200, 600, 300), rect => moved = rect);
        nint foreground = Native.GetForegroundWindow();
        using (var finger = new Finger(104, source, root))
        {
            finger.Send(grip, UIElement.PreviewTouchDownEvent, new Point(40, 20));
            check("barra captura dedo para arrastar", finger.Captured == grip);
            finger.Send(grip, UIElement.PreviewTouchMoveEvent, new Point(100, 45));
            var delta = source.CompositionTarget.TransformToDevice.Transform(new Vector(60, 25));
            check("arrasto acompanha deslocamento respeitando escala da tela", moved == new PixelRect(100 + (int)Math.Round(delta.X), 200 + (int)Math.Round(delta.Y), 600, 300));
            finger.Send(grip, UIElement.PreviewTouchUpEvent, new Point(100, 45));
            check("soltar barra encerra captura", finger.Captured == null);
            moved = null;
            finger.Send(grip, UIElement.PreviewTouchMoveEvent, new Point(150, 45));
            check("mover dedo após soltar não arrasta", moved == null);
            finger.Send(grip, UIElement.PreviewTouchDownEvent, new Point(40, 20));
            finger.Capture(null);
            finger.Send(grip, UIElement.PreviewTouchMoveEvent, new Point(120, 45));
            check("perda de captura encerra arrasto", moved == null);
            check("arrasto não troca a janela em foco", Native.GetForegroundWindow() == foreground);
        }
        root.Children.Clear();
        CheckKeyboardKey(root, source, check);
        root.Children.Clear();
        CheckMobileKey(root, source, check);
        root.Children.Clear();
        CheckRepeat(root, source, check);
        root.Children.Clear();
        SwipeChecks.Run(root, source, check);
        app.Shutdown();
    }
    private static void CheckMobileKey(Grid root, HwndSource source, Action<string, bool> check)
    {
        check("mouse promovido sem StylusDevice é reconhecido como toque", TouchInput.IsPromotedTouch(null, 0xFF5157AEUL));
        check("mouse físico sem assinatura continua sendo mouse", !TouchInput.IsPromotedTouch(null, 0UL));
        check("caneta promovida não é confundida com toque", !TouchInput.IsPromotedTouch(null, 0xFF515700UL));
        long time = 0; nint foreground = 1;
        var layer = new Canvas();
        root.Children.Add(layer);
        var picker = new KeyAlternativesPicker(layer);
        var typed = new List<string>();
        var key = new MobileKeyButton(picker, () => KeyAlternatives.For("a"), typed.Add, () => time, () => foreground)
            { Content = "a", Width = 80, Height = 60 };
        key.Click += (_, _) => typed.Add("a");
        root.Children.Insert(0, key); Layout(root);
        using var finger = new Finger(109, source, root);
        void Down() => finger.Send(key, UIElement.PreviewTouchDownEvent, new Point(40, 30));
        void Move(double x, double y = 30) => finger.Send(key, UIElement.PreviewTouchMoveEvent, new Point(x, y));
        void Up(double x = 40, double y = 30) => finger.Send(key, UIElement.PreviewTouchUpEvent, new Point(x, y));
        void Hold() { Down(); time += MobileKeyButton.HoldDelay; key.Tick(); }
        Down(); time += 449; key.Tick();
        check("alternativas aguardam tempo de pressionamento", !picker.IsOpen && typed.Count == 0);
        Up(); check("toque curto digita somente letra base", typed.SequenceEqual(new[] { "a" }));
        Hold();
        check("segurar abre alternativas com á selecionado sem digitar", picker.IsOpen && picker.Selected == "á" && typed.Count == 1);
        Up(); Up();
        check("soltar sem arrastar confirma alternativa uma vez", typed.SequenceEqual(new[] { "a", "á" }) && !picker.IsOpen);
        Hold(); Move(100);
        check("arrastar horizontalmente seleciona ã", picker.Selected == "ã");
        Up(100); check("arrastar confirma alternativa sem letra base extra", typed.Last() == "ã" && typed.Count == 3);
        Hold(); Move(100, -60); Up(100, -60);
        check("arrastar até faixa acima da tecla confirma alternativa", typed.Last() == "ã" && typed.Count == 4);
        Hold(); Move(-200); Up(-200);
        check("arrastar para longe cancela alternativa", typed.Count == 4 && !picker.IsOpen);
        Hold(); finger.Capture(null); Up();
        check("perda de captura fecha alternativas sem digitar", typed.Count == 4 && !picker.IsOpen);
        Hold(); foreground = 2; key.Tick(); Up();
        check("trocar aplicativo durante gesto cancela alternativas", typed.Count == 4 && !picker.IsOpen);
        Hold(); key.Visibility = Visibility.Hidden; Up();
        check("ocultar tecla fecha alternativas", typed.Count == 4 && !picker.IsOpen);
        key.Visibility = Visibility.Visible; Layout(root);
        Down(); Move(55); Up(55);
        check("toque móvel mantém tolerância dentro da tecla", typed.Count == 5 && typed.Last() == "a");
        Down(); time += 450; Up();
        check("soltura após prazo funciona mesmo antes do timer", typed.Count == 6 && typed.Last() == "á");
        Hold();
        using (var second = new Finger(110, source, root))
        {
            second.Send(key, UIElement.PreviewTouchDownEvent, new Point(50, 30));
            second.Send(key, UIElement.PreviewTouchUpEvent, new Point(50, 30));
            check("segundo dedo não confirma alternativa do primeiro", typed.Count == 6 && picker.IsOpen);
        }
        Up(); check("primeiro dedo confirma alternativa após segundo dedo", typed.Count == 7);
        var composer = new KeyboardComposer(); composer.ToggleShift();
        check("alternativa respeita Shift e consome maiúscula temporária", composer.Type("á") == "Á" && !composer.Shift);
        composer.ToggleCaps(); check("alternativa respeita Caps", composer.Type("ç") == "Ç" && composer.Caps);
        Hold(); picker.Cancel(); Up();
        check("reconstruir layout cancela alternativas pendentes", typed.Count == 7 && !picker.IsOpen);
        key.HorizontalAlignment = HorizontalAlignment.Left; Layout(root);
        Hold(); Move(40, -60);
        check("na borda esquerda alternativa padrão permanece acima da tecla", picker.Selected == "á");
        Up(40, -60);
        key.HorizontalAlignment = HorizontalAlignment.Right; Layout(root);
        Hold(); Move(40, -60);
        check("na borda direita alternativa padrão permanece acima da tecla", picker.Selected == "á");
        Up(40, -60);
        check("alternativas das bordas confirmam sem letras extras", typed.Count == 9 && typed.TakeLast(2).All(v => v == "á"));
    }
    private static void CheckKeyboardKey(Grid root, HwndSource source, Action<string, bool> check)
    {
        // Exercise the key inside a scaled Viewbox, as in the actual keyboard.
        var key = new TouchButton(cancelOnDrag: false) { Width = 80, Height = 60, Focusable = false };
        root.Children.Add(new Viewbox { Width = 40, Height = 30, Child = key }); Layout(root);
        int clicks = 0; key.Click += (_, _) => clicks++;
        using var finger = new Finger(107, source, root);
        void Down() => finger.Send(key, UIElement.PreviewTouchDownEvent, new Point(30, 30));
        void Move(double x, double y) => finger.Send(key, UIElement.PreviewTouchMoveEvent, new Point(x, y));
        void Up(double x = 30, double y = 30) => finger.Send(key, UIElement.PreviewTouchUpEvent, new Point(x, y));
        Down(); Move(43, 30);
        check("tecla reduzida continua pressionada após movimento interno", TouchInput.GetIsPressed(key) && clicks == 0);
        Up(43, 30);
        check("movimento de 13 unidades dentro da tecla digita uma vez", clicks == 1 && finger.Captured == null);
        Up(); check("soltura repetida da tecla não duplica letra", clicks == 1);
        Down(); Move(55, 30); Move(30, 30); Up();
        check("movimento interno e retorno ao centro preservam letra", clicks == 2);
        Down(); Up(30, 43);
        check("movimento detectado apenas ao soltar preserva letra", clicks == 3);
        Down(); Move(90, 30);
        check("sair da tecla remove indicação de pressionado", !TouchInput.GetIsPressed(key));
        Up(90, 30); check("soltar fora da tecla cancela letra", clicks == 3);
        Down(); Move(90, 30); Move(30, 30); Up();
        check("voltar para tecla original permite confirmar ao soltar", clicks == 4);
        Down(); finger.Capture(null); Up();
        check("perder captura da tecla cancela letra", clicks == 4);
        Down(); key.IsEnabled = false; Up(); key.IsEnabled = true;
        check("desabilitar tecla cancela contato", clicks == 4 && finger.Captured == null);
        Down(); key.Visibility = Visibility.Hidden; Up();
        check("ocultar tecla cancela contato", clicks == 4 && finger.Captured == null);
        key.Visibility = Visibility.Visible; Layout(root);
        Down();
        using (var second = new Finger(108, source, root))
        {
            second.Send(key, UIElement.PreviewTouchDownEvent, new Point(40, 30));
            second.Send(key, UIElement.PreviewTouchUpEvent, new Point(40, 30));
            check("segundo dedo na mesma tecla não duplica nem solta primeiro", clicks == 4 && finger.Captured == key);
        }
        Up(); check("primeiro dedo ainda confirma uma única letra", clicks == 5);
    }
    private static void CheckRepeat(Grid root, HwndSource source, Action<string, bool> check)
    {
        // Deterministic clock and foreground: no waits or input into the user's apps.
        long time = 0;
        nint window = 1;
        var button = new TouchRepeatButton(() => time, () => window)
        { Content = "Apagar", Width = 150, Height = 60, Focusable = false };
        root.Children.Add(button); Layout(root);
        int clicks = 0; button.Click += (_, _) => clicks++;
        using var finger = new Finger(105, source, root);
        void Down() => finger.Send(button, UIElement.PreviewTouchDownEvent, new Point(40, 30));
        void Up() => finger.Send(button, UIElement.PreviewTouchUpEvent, new Point(40, 30));

        Down();
        check("apagar responde ao encostar o dedo", clicks == 1 && TouchInput.GetIsPressed(button));
        time = 449; button.Repeat();
        check("apagar aguarda antes de repetir", clicks == 1);
        time = 450; button.Repeat();
        time = 515; button.Repeat();
        check("segurar apagar repete após atraso inicial", clicks == 3);
        time = 5000; button.Repeat();
        check("atraso da interface não acumula exclusões", clicks == 4);
        Up(); time += 1000; button.Repeat();
        check("soltar interrompe exclusões sem clique extra", clicks == 4 && finger.Captured == null && !TouchInput.GetIsPressed(button));

        Down(); Up();
        check("toque curto apaga exatamente uma vez", clicks == 5);
        Down();
        finger.Send(button, UIElement.PreviewTouchMoveEvent, new Point(200, 30));
        time += 1000; button.Repeat(); Up();
        check("sair da tecla encerra repetição", clicks == 6 && finger.Captured == null);
        Down(); finger.Capture(null); time += 1000; button.Repeat(); Up();
        check("perder captura encerra repetição", clicks == 7);

        Down();
        using (var second = new Finger(106, source, root))
        {
            second.Send(button, UIElement.PreviewTouchDownEvent, new Point(50, 30));
            second.Send(button, UIElement.PreviewTouchUpEvent, new Point(50, 30));
            time += 450; button.Repeat();
            check("segundo dedo não duplica nem interrompe o primeiro", clicks == 9 && finger.Captured == button);
        }
        Up();

        Down(); button.IsEnabled = false; time += 1000; button.Repeat();
        check("desabilitar tecla cancela repetição", clicks == 10 && finger.Captured == null);
        button.IsEnabled = true;
        Down(); button.Visibility = Visibility.Hidden; time += 1000; button.Repeat();
        check("ocultar teclado cancela repetição", clicks == 11 && finger.Captured == null);
        button.Visibility = Visibility.Visible; Layout(root);
        Down(); window = 2; time += 1000; button.Repeat();
        check("trocar de aplicativo cancela apagar repetido", clicks == 12 && finger.Captured == null);

        Down(); root.Children.Clear(); time += 1000; button.Repeat();
        check("remover tecla encerra repetição", clicks == 13);
    }
    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(400, 300)); root.Arrange(new Rect(0, 0, 400, 300)); root.UpdateLayout();
    }
    internal sealed class Finger : TouchDevice, IDisposable
    {
        private readonly UIElement root;
        private Point position;
        private TouchAction action;
        public Finger(int id, PresentationSource source, UIElement root) : base(id)
        { this.root = root; SetActiveSource(source); Activate(); }
        public void Send(UIElement target, RoutedEvent routedEvent, Point relativePosition)
        {
            position = target.TranslatePoint(relativePosition, root);
            action = routedEvent == UIElement.PreviewTouchDownEvent ? TouchAction.Down : routedEvent == UIElement.PreviewTouchUpEvent ? TouchAction.Up : TouchAction.Move;
            target.RaiseEvent(new TouchEventArgs(this, Environment.TickCount) { RoutedEvent = routedEvent });
        }
        public override TouchPoint GetTouchPoint(IInputElement? relativeTo)
        {
            Point point = relativeTo is UIElement element ? root.TranslatePoint(position, element) : position;
            return new TouchPoint(this, point, new Rect(point, new Size(4, 4)), action);
        }
        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo) => new() { GetTouchPoint(relativeTo) };
        public void Dispose() => Deactivate();
    }
}
