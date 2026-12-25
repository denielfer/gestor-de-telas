using System.Windows.Automation.Text;
using TelaPortatil;

internal static class PreviewRangeChecks
{
    // Model the browser provider's document-wide movement. GetText deliberately fails
    // if production code attempts to read outside the editable field, even by one char.
    private sealed class Document(string fieldText, bool coarseUnits = false)
    {
        private const string Before = "Histórico da conversa\nAvaliar resposta\nLer em voz alta\uFFFC\n";
        private const string After = "\n\uFFFC Adicionar arquivos\nSolicitar aprovação\nEnviar";
        internal readonly string Page = Before + fieldText + After;
        internal readonly int First = Before.Length, Last = Before.Length + fieldText.Length;
        internal readonly bool CoarseUnits = coarseUnits;
        internal int Reads;
        internal Range Field => new(this, First, Last);
        internal Range Caret(int offset) => new(this, First + offset, First + offset);
    }
    private sealed class Range(Document document, int start, int end) : IPreviewTextRange
    {
        private int first = start, last = end;
        public IPreviewTextRange Clone() => new Range(document, first, last);
        private int Endpoint(TextPatternRangeEndpoint endpoint) => endpoint == TextPatternRangeEndpoint.Start ? first : last;
        public int Compare(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint) =>
            Endpoint(endpoint).CompareTo(((Range)other).Endpoint(otherEndpoint));
        public void SetEndpoint(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint) =>
            Set(endpoint, ((Range)other).Endpoint(otherEndpoint));
        private void Set(TextPatternRangeEndpoint endpoint, int value)
        {
            if (endpoint == TextPatternRangeEndpoint.Start) { first = value; if (last < first) last = first; }
            else { last = value; if (first > last) first = last; }
        }
        public void MoveCharacters(TextPatternRangeEndpoint endpoint, int count) =>
            Set(endpoint, document.CoarseUnits ? (count < 0 ? 0 : document.Page.Length) : Math.Clamp(Endpoint(endpoint) + count, 0, document.Page.Length));
        public string GetText(int maximum)
        {
            if (first < document.First || last > document.Last) throw new Exception("Tentativa de ler conteúdo fora do campo editável.");
            document.Reads++;
            return document.Page.Substring(first, Math.Min(maximum, last - first));
        }
    }
    internal static void Run(Action<string, bool> check)
    {
        var one = new Document("v");
        check("prévia de v não lê botões e histórico da página", PreviewTextContext.Read(one.Field, one.Caret(1)) == "v" && one.Reads == 1);
        var empty = new Document("");
        check("editor vazio não puxa conteúdo vizinho", PreviewTextContext.Read(empty.Field, empty.Caret(0)) == "");
        var coarse = new Document("texto", true);
        check("expansão do provedor para página inteira é limitada ao campo", PreviewTextContext.Read(coarse.Field, coarse.Caret(5)) == "texto");
        var multiline = new Document("primeira linha\nsegunda linha");
        check("prévia mantém linhas reais do editor", PreviewTextContext.Read(multiline.Field, multiline.Caret(27)) == "primeira linha\nsegunda linha");
        var stale = new Document("campo atual");
        var outside = new Range(stale, 0, 10);
        check("seleção antiga fora do campo é ignorada", PreviewTextContext.Read(stale.Field, outside) == "campo atual");
        check("campo sem seleção usa somente seu próprio texto", PreviewTextContext.Read(stale.Field, null) == "campo atual");
        var longField = new Document(new string('a', 200) + "CURSOR" + new string('b', 100));
        string? middle = PreviewTextContext.Read(longField.Field, longField.Caret(206));
        check("texto longo continua mostrando contexto do cursor", middle != null && middle.StartsWith('…') && middle.EndsWith('…') && middle.Contains("CURSOR"));
        check("objetos embutidos não viram símbolos OBJ", PreviewReader.Clean("olá\uFFFC\u200B\uFEFF") == "olá");
        check("linhas não são substituídas por marcadores de interface", PreviewReader.Clean("linha 1\r\nlinha 2\r\n") == "linha 1\nlinha 2");
        check("limpeza mantém emojis unidos e acentuação", PreviewReader.Clean("👩🏽‍💻 ação") == "👩🏽‍💻 ação");
    }
}
