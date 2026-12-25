using TelaPortatil;

internal static class PreviewChecks
{
    private sealed class Source : IPreviewSource
    {
        public bool IsPassword { get; set; }
        public bool IsEditable { get; set; } = true;
        internal string? Value { get; set; } = "";
        internal int Reads { get; private set; }
        public string? ReadText() { Reads++; return Value; }
    }
    internal static void Run(Action<string, bool> check)
    {
        var source = new Source { IsPassword = true, Value = "conteúdo protegido de teste" };
        check("prévia nunca lê conteúdo de senha", PreviewReader.Read(source).State == PreviewState.Protected && source.Reads == 0);
        source.IsPassword = false; source.IsEditable = false;
        check("prévia não lê controles sem edição", PreviewReader.Read(source).State == PreviewState.NoField && source.Reads == 0);
        source.IsEditable = true; source.Value = "";
        check("prévia distingue campo vazio", PreviewReader.Read(source).State == PreviewState.Empty);
        source.Value = "\uFFFC\u200B\n";
        check("marcadores invisíveis não tornam editor vazio em texto", PreviewReader.Read(source).State == PreviewState.Empty);
        source.Value = "Olá, ação!";
        check("prévia reflete texto real com acentos", PreviewReader.Read(source).Text == "Olá, ação!");
        source.Value = "Olá";
        check("prévia reflete apagar e substituir texto", PreviewReader.Read(source).Text == "Olá");
        source.Value = "Texto colado\nsegunda linha";
        check("prévia reflete colagem e múltiplas linhas", PreviewReader.Read(source).Text == source.Value);
        source.IsPassword = true;
        int reads = source.Reads;
        check("trocar para senha descarta prévia anterior sem ler senha", PreviewReader.Read(source) == new FieldPreview(PreviewState.Protected) && source.Reads == reads);
        source.IsPassword = false; source.Value = null;
        check("aplicativo sem leitura mostra indisponibilidade", PreviewReader.Read(source).State == PreviewState.Unavailable);
        string longText = new string('a', 500) + " fim atualizado";
        string tail = PreviewReader.Tail(longText);
        check("prévia longa mantém o final atualizado", tail.StartsWith('…') && tail.EndsWith(" fim atualizado") && tail.Length <= 161);
        string emoji = string.Concat(Enumerable.Repeat("👩🏽‍💻", 200));
        check("corte da prévia preserva emoji composto", PreviewReader.Tail(emoji) == "…" + string.Concat(Enumerable.Repeat("👩🏽‍💻", 22)));
        var work = new PixelRect(-1920, -100, 1920, 1040);
        check("arrasto mantém barra acessível na tela", Placement.KeepInside(new(-2500, -600, 1100, 450), work) == new PixelRect(-1920, -100, 1100, 450));
        check("arrasto limita bordas inferiores", Placement.KeepInside(new(900, 900, 1100, 450), work) == new PixelRect(-1100, 490, 1100, 450));
    }
}
