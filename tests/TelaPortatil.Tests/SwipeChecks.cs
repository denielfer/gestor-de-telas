using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using TelaPortatil;

/// <summary>Deterministic strokes over the real key proportions. This is not a hardware touch test.</summary>
internal static class SwipeChecks
{
    private static readonly SwipeKey[] Layout = BuildLayout();
    private static SwipeKey[] BuildLayout()
    {
        var keys = new List<SwipeKey>();
        const double row1 = 1016 / 11.55, row3 = 1016 / 12.4, height = 60;
        void Row(string letters, double left, double width, double top)
        {
            for (int i = 0; i < letters.Length; i++)
                keys.Add(new(letters[i].ToString(), new Rect(left + i * width, top, width, height)));
        }
        Row("qwertyuiop", 0, row1, 60); Row("asdfghjklç", 0, row1, 120); Row("zxcvbnm", 1.4 * row3, row3, 180);
        return keys.ToArray();
    }
    private static Point Center(char letter)
    {
        Rect r = Layout.First(k => k.Letter == letter.ToString()).Bounds;
        return new(r.Left + r.Width / 2, r.Top + r.Height / 2);
    }
    /// <summary>A steady stroke between key centers; an uppercase letter means a pause on that key.</summary>
    private static List<SwipeSample> Stroke(string path)
    {
        var samples = new List<SwipeSample>();
        long time = 0;
        Point current = Center(char.ToLowerInvariant(path[0]));
        samples.Add(new(current.X, current.Y, time));
        foreach (char step in path.Skip(1))
        {
            Point next = Center(char.ToLowerInvariant(step));
            int count = Math.Max(1, (int)((next - current).Length / 8));
            for (int i = 1; i <= count; i++)
            {
                time += 8;
                samples.Add(new(current.X + (next.X - current.X) * i / count, current.Y + (next.Y - current.Y) * i / count, time));
            }
            current = next;
            if (char.IsUpper(step)) { time += SwipeRecognizer.DwellMilliseconds + 20; samples.Add(new(current.X + 1, current.Y, time)); }
        }
        return samples;
    }
    private static string Read(string path) => SwipeRecognizer.Letters(Stroke(path), Layout);

    public static void Run(Grid root, HwndSource source, Action<string, bool> check)
    {
        check("traço com curvas em todas as letras lê casa", Read("casa") == "casa");
        check("voltar na mesma fileira conta como curva", Read("quer") == "quer");
        check("continuar em linha reta depois da volta ignora a letra", Read("quero") == "queo");
        check("ida e volta entre duas teclas preserva letra repetida", Read("sala") == "sala");
        check("letra cruzada em linha reta é ignorada", Read("certo") == "ceo");
        check("pausa registra letra em linha reta", Read("ceRTo") == "certo");
        check("mudança de direção pequena demais não vira letra", Read("pato") == "pao");
        check("pausa recupera letra da curva suave", Read("paTo") == "pato");
        check("letra dupla não aparece no traço", Read("carra") == "cara");
        check("curva suave entre fileiras perde a letra", Read("caro") == "cao");
        var trembling = Enumerable.Range(0, 67).Select(i => new SwipeSample(44 + i * 12, 90 + (i % 2 == 0 ? 2 : -2), i * 8L)).ToList();
        check("tremor do dedo não cria letra", SwipeRecognizer.Letters(trembling, Layout) == "qp");
        check("traço na mesma tecla não digita", SwipeRecognizer.Letters(new SwipeSample[] { new(44, 90, 0), new(50, 92, 400), new(44, 90, 800) }, Layout) == "");
        check("traço fora das letras não digita", SwipeRecognizer.Letters(new SwipeSample[] { new(44, 10, 0), new(300, 10, 80) }, Layout) == "");

        check("r entre vogais sugere letra dupla", SwipeEditor.Variants("caro").SequenceEqual(new[] { "carro" }));
        check("s entre vogais preserva maiúscula", SwipeEditor.Variants("Casa").SequenceEqual(new[] { "Cassa" }));
        check("palavra sem r ou s não tem variantes", SwipeEditor.Variants("pato").Length == 0);
        var editor = new SwipeEditor();
        check("primeira palavra sai sem espaço", editor.Prepare("casa", 1, false) == "casa");
        editor.Typed("casa", 1);
        check("palavra seguinte recebe espaço", editor.Prepare("verde", 1, false) == " verde");
        check("campo vazio dispensa espaço", editor.Prepare("verde", 1, true) == "verde");
        check("outra janela dispensa espaço", editor.Prepare("verde", 2, false) == "verde");
        editor.Typed(" ", 1);
        check("espaço já digitado não duplica", editor.Prepare("verde", 1, false) == "verde");
        editor.Typed("a", 1); editor.Reset();
        check("Enter ou apagar dispensam espaço", editor.Prepare("verde", 1, false) == "verde");

        CheckWords(check);
        CheckGesture(root, source, check);
    }

    private static IReadOnlyList<string> Words(string path, params string[] lines) =>
        SwipeDictionary.FromLines(lines).Options(SwipeRecognizer.Analyze(Stroke(path), Layout));
    private static string First(string path) => SwipeDictionary.Default.Options(SwipeRecognizer.Analyze(Stroke(path), Layout)).FirstOrDefault() ?? "";
    private static void CheckWords(Action<string, bool> check)
    {
        check("caminho da palavra usa a tecla base do acento", SwipeDictionary.KeyPath("ação") == "açao" && SwipeDictionary.KeyPath("você") == "voce");
        check("letra repetida não move o caminho", SwipeDictionary.KeyPath("carro") == "caro");
        check("traço parecido vence traço diferente", Words("certo", "certo 100", "curto 100")[0] == "certo");
        check("ç desenhado pela tecla c acha a palavra", Words("coracao", "coração 10", "coroar 1")[0] == "coração");
        check("ç desenhado pela própria tecla acha a palavra", Words("açao", "ação 10")[0] == "ação");
        check("palavra com os dois caminhos aparece uma vez", Words("açao", "ação 10").Count == 1);
        check("mesmo traço: palavra mais comum vem primeiro", Words("caro", "caro 10", "carro 1000").SequenceEqual(new[] { "carro", "caro" }));
        check("mesmo traço: a menos comum fica na faixa", Words("carro", "caro 1000", "carro 10").SequenceEqual(new[] { "caro", "carro" }));
        check("pausa elimina palavra que não tem a letra", Words("ceRTo", "ceo 1000", "certo 10")[0] == "certo");
        check("palavra precisa estar perto do início e do fim", Words("casa", "banana 1000").Count == 0);
        check("faixa respeita o limite de opções", Words("casa", "casa 9", "cassa 8", "cada 7", "cafa 6", "caga 5", "caha 4", "caxa 3").Count == SwipeDictionary.MaxOptions);
        check("linha inválida da lista é ignorada", Words("casa", "casa", "casa x", "casa -1").Count == 0);
        check("lista embutida carrega", SwipeDictionary.Default.Options(SwipeRecognizer.Analyze(Stroke("casa"), Layout)).Count > 0);
        foreach (string word in new[] { "casa", "certo", "carro", "você", "não", "agora", "obrigado", "pessoa" })
        {
            string path = SwipeDictionary.KeyPath(word);
            check("lista embutida acerta " + word, First(path) == word);
        }
        var small = SwipeDictionary.FromLines(new[] { "casa 10", "caso 50", "carro 5", "você 9", "não 99", "ação 7", "cabo 1", "cama 1", "cana 1", "capa 1", "cara 1" });
        check("sugere as mais comuns com o começo digitado", small.Completions("car").SequenceEqual(new[] { "carro", "cara" }));
        check("sugestão sem acento digitado acha com acento", small.Completions("voce").SequenceEqual(new[] { "você" }) && small.Completions("na").SequenceEqual(new[] { "não" }));
        check("ç digitado como c acha a palavra", small.Completions("aca").SequenceEqual(new[] { "ação" }));
        check("palavra completa não sugere ela mesma", !small.Completions("casa").Contains("casa"));
        check("maiúscula digitada encontra a palavra", small.Completions("Ca")[0] == "caso");
        check("sugestões respeitam o limite", small.Completions("ca").Count == SwipeDictionary.MaxOptions);
        check("nada digitado não sugere", small.Completions("").Count == 0);
        check("começo inexistente não sugere", small.Completions("xyz").Count == 0);
        check("alternativa acompanha Shift", SwipeDictionary.MatchCase("carro", "Caro") == "Carro");
        check("alternativa acompanha Caps", SwipeDictionary.MatchCase("carro", "CARO") == "CARRO");
        check("alternativa minúscula fica minúscula", SwipeDictionary.MatchCase("carro", "caro") == "carro");
    }

    private static void CheckGesture(Grid root, HwndSource source, Action<string, bool> check)
    {
        var surface = new Canvas { Width = 240, Height = 120, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var layer = new Canvas();
        root.Children.Add(surface); root.Children.Add(layer);
        int clicks = 0;
        Button Key(string letter, double x, double y)
        {
            var key = new TouchButton(cancelOnDrag: false) { Content = letter, Width = 80, Height = 60, Focusable = false };
            key.Click += (_, _) => clicks++;
            Canvas.SetLeft(key, x); Canvas.SetTop(key, y); surface.Children.Add(key);
            return key;
        }
        var a = Key("a", 0, 0); Key("b", 80, 0); Key("c", 160, 0);
        var keys = new[] { new SwipeKey("a", new Rect(0, 0, 80, 60)), new SwipeKey("b", new Rect(80, 0, 80, 60)), new SwipeKey("c", new Rect(160, 0, 80, 60)) };
        root.Measure(new Size(400, 300)); root.Arrange(new Rect(0, 0, 400, 300)); root.UpdateLayout();
        long time = 0; nint foreground = 1; bool blocked = false;
        var typed = new List<string>();
        var swipe = new SwipeTyping(surface, layer, () => keys, () => blocked, result => typed.Add(result.AnchorWord), () => time, () => foreground);
        using var finger = new TouchInputChecks.Finger(120, source, root);
        void Down() => finger.Send(a, UIElement.PreviewTouchDownEvent, new Point(40, 30));
        void Move(double x) { time += 16; finger.Send(finger.Captured as UIElement ?? a, UIElement.PreviewTouchMoveEvent, new Point(x, 30)); }
        void Up(double x) { time += 16; finger.Send(finger.Captured as UIElement ?? a, UIElement.PreviewTouchUpEvent, new Point(x, 30)); }
        void Slide(double from, double to) { double d = to > from ? 10 : -10; for (double x = from + d; d > 0 ? x <= to : x >= to; x += d) Move(x); }

        Down(); Up(40);
        check("toque curto continua digitando pela tecla", clicks == 1 && typed.Count == 0);
        Down(); Move(70); Up(70);
        check("escorregão dentro da tecla continua sendo toque", clicks == 2 && typed.Count == 0 && !swipe.IsActive);
        Down(); Slide(40, 200);
        check("deslizar tira a captura da tecla", swipe.IsActive && finger.Captured == surface && !TouchInput.GetIsPressed(a) && swipe.TracePoints > 0);
        Slide(200, 120); Up(120);
        check("soltar digita o traço sem letra da tecla", typed.SequenceEqual(new[] { "acb" }) && clicks == 2);
        check("soltar libera captura e deixa a linha sumindo", !swipe.IsActive && finger.Captured == null && swipe.TracePoints > 0);
        int before = swipe.TracePoints;
        time += 200; Move(150); swipe.TickTrail();
        check("linha não cresce depois de soltar", swipe.TracePoints <= before);
        time += 1000; swipe.TickTrail();
        check("linha some sozinha com o tempo", swipe.TracePoints == 0);
        Down(); Slide(40, 120); finger.Capture(null);
        check("perder captura cancela o traço", !swipe.IsActive && swipe.TracePoints == 0);
        Up(120);
        check("cancelado não digita", typed.Count == 1 && clicks == 2);
        Down(); Slide(40, 120); foreground = 2; Up(120);
        check("trocar de janela não digita o traço", typed.Count == 1); foreground = 1;
        Down(); Slide(40, 120); Slide(120, 40); Up(40);
        check("voltar à tecla inicial digita ida e volta", typed.Count == 2 && typed[1] == "aba");
        Down(); blocked = true; Slide(40, 120); blocked = false; Up(120);
        check("alternativas abertas têm prioridade sobre o traço", typed.Count == 2 && !swipe.IsActive);
        Down(); Slide(40, 120);
        using (var second = new TouchInputChecks.Finger(121, source, root))
        {
            second.Send(a, UIElement.PreviewTouchDownEvent, new Point(40, 30));
            second.Send(a, UIElement.PreviewTouchUpEvent, new Point(40, 30));
            check("segundo dedo não digita durante o traço", clicks == 2 && swipe.IsActive);
        }
        Up(120);
        time += 1000; swipe.TickTrail();
        Down(); Slide(40, 200); int drawn = swipe.TracePoints;
        time += 440; Slide(200, 180); swipe.TickTrail();
        check("trecho antigo some enquanto o dedo desenha", swipe.IsActive && swipe.TracePoints > 0 && swipe.TracePoints < drawn);
        swipe.Cancel();
        check("cancelar apaga a linha na hora", swipe.TracePoints == 0);
    }
}
