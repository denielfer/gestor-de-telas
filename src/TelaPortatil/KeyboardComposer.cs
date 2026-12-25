using System.Text;

namespace TelaPortatil;

public sealed class KeyboardComposer
{
    public bool Shift { get; private set; }
    public bool Caps { get; private set; }
    public string? Accent { get; private set; }
    public bool Upper => Shift ^ Caps;
    public void ToggleShift() => Shift = !Shift;
    public void ToggleCaps() => Caps = !Caps;
    public void SetAccent(string accent) => Accent = accent;
    public bool CancelAccent() { bool had = Accent != null; Accent = null; return had; }
    public void Reset() { Shift = Caps = false; Accent = null; }
    public string Type(string value)
    {
        string result = Upper ? value.ToUpperInvariant() : value;
        Shift = false;
        if (Accent == null) return result;
        string accent = Accent;
        Accent = null;
        if (value == " ") return accent;
        string combining = accent switch { "´" => "\u0301", "`" => "\u0300", "^" => "\u0302", "~" => "\u0303", _ => "" };
        string composed = (result + combining).Normalize(NormalizationForm.FormC);
        return composed.Length == 1 ? composed : accent + result;
    }
}

