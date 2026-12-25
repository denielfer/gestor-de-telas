using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using TelaPortatil;

internal static class PerformanceChecks
{
    internal static void Run(Action<string, bool> check)
    {
        int evaluated = 0;
        InputTrace.Write($"disabled diagnostic {++evaluated}");
        check("diagnóstico desligado não avalia argumentos", evaluated == 0);
        InputTrace.Start();
        try { InputTrace.Write($"enabled diagnostic {++evaluated}"); }
        finally { InputTrace.Stop(); }
        string tracePath = System.IO.Path.Combine(AppContext.BaseDirectory, "input-diagnostics.log");
        check("diagnóstico ativo grava argumentos e descarrega ao encerrar", evaluated == 1 &&
            System.IO.File.ReadAllText(tracePath).Contains("enabled diagnostic 1"));
        InputTrace.Write($"stopped diagnostic {++evaluated}");
        check("diagnóstico encerrado volta a ignorar argumentos", evaluated == 1);

        string[] pieces = ["ab", " ", "\r\n", "\r", "\n", "\t", "\0", "\uFFFC", "\u200B", "\uFEFF", "\u00A0", "\u2028", "\u2029",
            "á", "a\u0301", "\u0600a", "👩🏽‍💻", "🇧🇷", "🇵", "क्‍ष", "각", "\u0301"];
        var random = new Random(42);
        bool same = true;
        for (int sample = 0; sample < 2000 && same; sample++)
        {
            var text = new StringBuilder();
            for (int i = random.Next(1, 400); i > 0; i--) text.Append(pieces[random.Next(pieces.Length)]);
            string input = text.ToString();
            same = PreviewReader.Clean(input) == LegacyClean(input) &&
                PreviewReader.Tail(input) == LegacyTail(input) &&
                PreviewReader.ValueTail(input) == LegacyTail(LegacyClean(input));
        }
        check("recorte otimizado preserva resultado em 2000 combinações Unicode", same);
        string[] edges = [new string('a', 500) + "a" + new string('\u0301', 500),
            new string('\u0600', 500) + "abc", string.Concat(Enumerable.Repeat("🇧", 200)),
            new string('a', 500) + new string('\uFFFC', 1000) + "\r\n",
            new string('\n', 1000), new string('\u200B', 1000),
            new string('a', 500) + "\r\n" + new string('b', 160)];
        check("recorte mantém grafemas extensos, flags e limites CRLF", edges.All(text =>
            PreviewReader.ValueTail(text) == LegacyTail(LegacyClean(text))));
        string large = new('a', 1_000_000);
        for (int i = 0; i < 20; i++) PreviewReader.ValueTail(large);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) PreviewReader.ValueTail(large);
        check("campo ASCII de 1 milhão não aloca cópias do documento", GC.GetAllocatedBytesForCurrentThread() - before < 20 * 4096);

        var gesture = new RawTouchGesture();
        gesture.Update(1, true, 0, 0, 1000);
        for (int i = 0; i < 20; i++) gesture.Update(1, true, 0, 0, 1001 + i);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) gesture.Update(1, true, i % 2, 0, 1100 + i);
        check("movimentos de contato ativo não alocam", GC.GetAllocatedBytesForCurrentThread() == before);

        const ulong touch = 0xFF515780;
        PointerObservation Event(int message, int x = 10) => new(message, x, 10, touch, 1000);
        var queue = new PointerEventQueue();
        check("primeiro evento agenda drenagem", queue.Enqueue(Event(InputMessages.LeftDown)));
        bool singleDrain = true;
        for (int i = 0; i < 100; i++) singleDrain &= !queue.Enqueue(Event(InputMessages.MouseMove, i == 50 ? 100 : 10));
        singleDrain &= !queue.Enqueue(Event(InputMessages.LeftUp));
        check("rajada agenda somente uma drenagem", singleDrain);
        var promoted = new PromotedTouchGesture();
        int taps = 0, received = 0;
        while (queue.TryTake(out var item)) { if (promoted.Observe(item) != null) taps++; received++; }
        check("fila preserva excursão e retorno do arrasto", taps == 0 && received == 102);
        check("fila vazia permite novo agendamento", !queue.CompleteBatch() && queue.Enqueue(Event(InputMessages.LeftDown)));
        queue.Clear();

        queue = new PointerEventQueue(4);
        promoted.Clear(); promoted.Observe(Event(InputMessages.LeftDown));
        for (int i = 0; i < 4; i++) queue.Enqueue(Event(InputMessages.MouseMove, 100));
        queue.Enqueue(Event(InputMessages.LeftUp));
        check("overflow envia cancelamento antes da soltura", queue.TryTake(out var cancel) && cancel.Message == InputMessages.CancelObservation);
        promoted.Observe(cancel);
        taps = 0;
        while (queue.TryTake(out var item)) if (promoted.Observe(item) != null) taps++;
        check("overflow nunca converte arrasto perdido em toque", taps == 0);
        queue.CompleteBatch();
        queue.Enqueue(Event(InputMessages.LeftDown)); queue.Enqueue(Event(InputMessages.LeftUp));
        while (queue.TryTake(out var item)) if (promoted.Observe(item) != null) taps++;
        check("novo toque funciona após overflow", taps == 1);
        queue.Clear();
        check("limpar fila descarta pendências", !queue.TryTake(out _) && queue.Enqueue(Event(InputMessages.LeftDown)));

        int keyStateCalls = 0, foregroundCalls = 0;
        var idleInterceptor = new AltTabInterceptor(
            _ => { keyStateCalls++; return false; },
            () => { foregroundCalls++; return 1; });
        foreach (int vk in new[] { AltTabInterceptor.VkSpace, AltTabInterceptor.VkReturn, AltTabInterceptor.VkEscape, AltTabInterceptor.VkRight, 0x31 })
        {
            idleInterceptor.ProcessKey(InputMessages.KeyDown, vk);
            idleInterceptor.ProcessKey(InputMessages.KeyUp, vk);
        }
        check("interceptor ocioso não consulta GetAsyncKeyState nem foreground", keyStateCalls == 0 && foregroundCalls == 0);

        var dict = SwipeDictionary.Default;
        var expectedTopA = new List<(string Word, string Folded, double LogFreq)>();
        using (var stream = typeof(SwipeDictionary).Assembly.GetManifestResourceStream("palavras-pt-br.txt")!)
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            while (reader.ReadLine() is { } line)
            {
                int space = line.IndexOf(' ');
                if (space <= 0 || !double.TryParse(line.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out double count) || count < 1)
                    continue;
                string word = line[..space];
                if (SwipeDictionary.KeyPath(word).Length < 2) continue;
                var sb = new StringBuilder(word.Length);
                foreach (char ch in word.ToLowerInvariant()) sb.Append(ch.ToString().Normalize(NormalizationForm.FormD)[0]);
                string folded = sb.ToString();
                if (folded.StartsWith("a", StringComparison.Ordinal) && word != "a")
                    expectedTopA.Add((word, folded, Math.Log(count)));
            }
        }
        string[] expectedCompletions = expectedTopA
            .OrderBy(item => item.Folded, StringComparer.Ordinal)
            .OrderByDescending(item => item.LogFreq)
            .Take(SwipeDictionary.MaxOptions)
            .Select(item => item.Word)
            .ToArray();
        var actualCompletions = dict.Completions("a");
        for (int i = 0; i < 10; i++) dict.Completions("a");
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) dict.Completions("a");
        long completionsAlloc = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        check("sugestões de prefixo mantêm ranking e alocam pouco",
            actualCompletions.SequenceEqual(expectedCompletions) && completionsAlloc < 4096);

        var swipeLayout = BuildSwipeLayout();
        var coisasTrace = SwipeRecognizer.Analyze(BuildSwipeStroke("coisas", swipeLayout), swipeLayout);
        var coracaoTrace = SwipeRecognizer.Analyze(BuildSwipeStroke("coracao", swipeLayout), swipeLayout);
        for (int i = 0; i < 5; i++) { dict.Options(coisasTrace); dict.Options(coracaoTrace); }
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) { dict.Options(coisasTrace); dict.Options(coracaoTrace); }
        long optionsAlloc = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        check("reconhecimento de swipe mantém acerto e aloca pouco",
            dict.Options(coisasTrace).FirstOrDefault() == "coisas" &&
            dict.Options(coracaoTrace).FirstOrDefault() == "coração" &&
            optionsAlloc < 32768);

        string appLogDir = Path.Combine(Path.GetTempPath(), "TelaPortatil-perf-log-" + Environment.ProcessId);
        Directory.CreateDirectory(appLogDir);
        try
        {
            bool logOk = true;
            for (int cycle = 0; cycle < 3; cycle++)
            {
                AppLog.Start(appLogDir);
                AppLog.Write($"ciclo-{cycle}");
                AppLog.Stop();
            }
            string logText = File.ReadAllText(Path.Combine(appLogDir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log"));
            for (int cycle = 0; cycle < 3; cycle++) logOk &= logText.Contains($"ciclo-{cycle}");
            check("log sob demanda grava corretamente em ciclos repetidos", logOk && !AppLog.Enabled);
        }
        finally
        {
            AppLog.Stop();
            if (Directory.Exists(appLogDir)) Directory.Delete(appLogDir, recursive: true);
        }
    }

    private static SwipeKey[] BuildSwipeLayout()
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

    private static List<SwipeSample> BuildSwipeStroke(string path, SwipeKey[] layout)
    {
        Point Center(char letter)
        {
            Rect r = layout.First(k => k.Letter == letter.ToString()).Bounds;
            return new(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }
        var samples = new List<SwipeSample>();
        long time = 0;
        Point current = Center(path[0]);
        samples.Add(new(current.X, current.Y, time));
        foreach (char step in path.Skip(1))
        {
            Point next = Center(step);
            int count = Math.Max(1, (int)((next - current).Length / 8));
            for (int i = 1; i <= count; i++)
            {
                time += 8;
                samples.Add(new(current.X + (next.X - current.X) * i / count, current.Y + (next.Y - current.Y) * i / count, time));
            }
            current = next;
        }
        return samples;
    }

    private static string LegacyClean(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char character in text.Replace("\r\n", "\n").Replace('\r', '\n'))
        {
            if (character is '\uFFFC' or '\u200B' or '\uFEFF') continue;
            if (char.IsControl(character) && character is not ('\n' or '\t')) continue;
            result.Append(character switch { '\u00A0' => ' ', '\u2028' or '\u2029' => '\n', _ => character });
        }
        return result.ToString().TrimEnd('\n');
    }
    private static string LegacyTail(string text)
    {
        if (text.Length <= 160) return text;
        int[] elements = StringInfo.ParseCombiningCharacters(text);
        int index = Array.BinarySearch(elements, text.Length - 160);
        if (index < 0) index = ~index;
        return index < elements.Length ? "…" + text[elements[index]..] : "…";
    }
}
