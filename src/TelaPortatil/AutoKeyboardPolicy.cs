namespace TelaPortatil;

public enum AutoKeyboardAction { None, Show, Hide }

public sealed class AutoKeyboardPolicy
{
    private bool automatic;
    private bool manual;
    public void ManualVisibility(bool visible)
    {
        manual = visible; automatic = false;
    }
    public AutoKeyboardAction Evaluate(string? field, bool fromTouch = false)
    {
        if (field == null)
        {
            bool hide = automatic; automatic = false;
            return hide ? AutoKeyboardAction.Hide : AutoKeyboardAction.None;
        }
        if (manual || !fromTouch || automatic) return AutoKeyboardAction.None;
        automatic = true;
        return AutoKeyboardAction.Show;
    }
    public void Reset() { automatic = manual = false; }
}

