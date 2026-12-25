using System.Windows.Automation.Text;

namespace TelaPortatil;

internal interface IPreviewTextRange
{
    IPreviewTextRange Clone();
    int Compare(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint);
    void SetEndpoint(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint);
    void MoveCharacters(TextPatternRangeEndpoint endpoint, int count);
    string GetText(int maximum);
}

internal sealed class AutomationPreviewRange(TextPatternRange range) : IPreviewTextRange
{
    private readonly TextPatternRange nativeRange = range;
    public IPreviewTextRange Clone() => new AutomationPreviewRange(nativeRange.Clone());
    public int Compare(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint) =>
        nativeRange.CompareEndpoints(endpoint, ((AutomationPreviewRange)other).nativeRange, otherEndpoint);
    public void SetEndpoint(TextPatternRangeEndpoint endpoint, IPreviewTextRange other, TextPatternRangeEndpoint otherEndpoint) =>
        nativeRange.MoveEndpointByRange(endpoint, ((AutomationPreviewRange)other).nativeRange, otherEndpoint);
    public void MoveCharacters(TextPatternRangeEndpoint endpoint, int count) => nativeRange.MoveEndpointByUnit(endpoint, TextUnit.Character, count);
    public string GetText(int maximum) => nativeRange.GetText(maximum);
}

internal static class PreviewTextContext
{
    internal static string? Read(IPreviewTextRange field, IPreviewTextRange? selection)
    {
        const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
        // Browser selections can belong to the whole document or a previously focused field.
        // A selection outside this field must never authorize reading that other content.
        var range = selection != null && Inside(selection, field) ? selection.Clone() : field.Clone();
        range.SetEndpoint(start, range, end);
        range.MoveCharacters(start, -PreviewReader.ContextCharacters);
        range.MoveCharacters(end, 50);

        // Some browser providers move across the entire page, even when their original
        // DocumentRange is just a contenteditable field. Clamp before any GetText call.
        if (range.Compare(start, field, start) < 0) range.SetEndpoint(start, field, start);
        if (range.Compare(end, field, end) > 0) range.SetEndpoint(end, field, end);
        if (!Inside(range, field)) return null;

        bool before = range.Compare(start, field, start) > 0;
        bool after = range.Compare(end, field, end) < 0;
        string text = range.GetText((PreviewReader.ContextCharacters + 50) * 2);
        return (before ? "…" : "") + text + (after ? "…" : "");
    }
    private static bool Inside(IPreviewTextRange range, IPreviewTextRange field) =>
        range.Compare(TextPatternRangeEndpoint.Start, field, TextPatternRangeEndpoint.Start) >= 0 &&
        range.Compare(TextPatternRangeEndpoint.End, field, TextPatternRangeEndpoint.End) <= 0;
}
