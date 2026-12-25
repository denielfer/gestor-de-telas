using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ControleTelas;

/// <summary>
/// One line of the shortcut list: click the field and press the new combination, or clear it
/// to have no shortcut. The shortcuts are released while one is typed, and the new one only
/// starts to work after its key is up, so choosing it never runs its action.
/// </summary>
internal sealed class HotkeyEditor : StackPanel
{
    private const string Hint = "Pressione o novo atalho. Esc cancela; Backspace deixa sem atalho.";
    private const double LabelWidth = 250;
    private readonly HotkeyAction action;
    private readonly HotkeyRegistry registry;
    private readonly Button input = new() { MinWidth = 190, Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button clear = new() { Content = "Limpar", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0) };
    private readonly TextBlock note = new() { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(145, 162, 186)),
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(LabelWidth, 4, 0, 0) };
    private bool capturing;
    private Hotkey? pressed;

    /// <summary>Raised after typing ends or a shortcut changes, since both lines depend on it.</summary>
    internal event Action? Changed;
    internal Button Input => input;
    internal Button Clear => clear;
    internal string Note => note.Text;

    internal HotkeyEditor(HotkeyAction action, string label, HotkeyRegistry registry)
    {
        this.action = action; this.registry = registry;
        Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(input, "Atalho: " + label);
        AutomationProperties.SetName(clear, "Deixar sem atalho: " + label);
        clear.ToolTip = "Deixa esta ação sem atalho.";
        Children.Add(new WrapPanel { Children =
        {
            new TextBlock { Text = label, Width = LabelWidth, VerticalAlignment = VerticalAlignment.Center }, input, clear
        } });
        Children.Add(note);
        input.Click += (_, _) => { if (!capturing) Begin(); };
        clear.Click += (_, _) => { End(); Choose(null); };
        input.PreviewKeyDown += (_, e) => { if (capturing) e.Handled = e.IsRepeat || Press(Pressed(e), Held()); };
        input.PreviewKeyUp += (_, e) => { if (capturing) { e.Handled = true; Release(Pressed(e), Held()); } };
        input.LostKeyboardFocus += (_, _) => End();
        Unloaded += (_, _) => End();
        Update();
    }

    private static Key Pressed(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key
    };

    // WPF leaves the Windows key out of Keyboard.Modifiers.
    private static ModifierKeys Held() => Keyboard.Modifiers |
        (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin) ? ModifierKeys.Windows : ModifierKeys.None);

    internal void Update()
    {
        if (capturing) return;
        var hotkey = registry.Get(action);
        input.Content = hotkey?.ToString() ?? "Nenhum";
        input.ToolTip = "Clique e pressione outra combinação.";
        clear.IsEnabled = hotkey is not null;
        ShowNote(registry.Taken(action) ? "Em uso pelo Windows ou por outro programa. Escolha outro atalho." : "");
    }

    private void ShowNote(string text)
    {
        note.Text = text;
        note.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Begin()
    {
        registry.Suspend();
        capturing = true; pressed = null;
        input.Content = "Pressione…"; input.ToolTip = null;
        ShowNote(Hint);
        input.Focus();
    }

    /// <summary>Back to the current shortcut, which works again.</summary>
    private void End()
    {
        if (!capturing) return;
        capturing = false; pressed = null;
        registry.Resume();
        Changed?.Invoke();
        Update();
    }

    private void Choose(Hotkey? hotkey)
    {
        var problem = registry.Set(action, hotkey);
        Changed?.Invoke();
        Update();
        if (problem is not null) ShowNote(problem);
    }

    /// <returns>False to let the key do its usual work.</returns>
    internal bool Press(Key key, ModifierKeys modifiers)
    {
        // The Modifiers values of WPF are the ones of RegisterHotKey.
        var held = (uint)modifiers;
        if (held == 0)
        {
            if (key == Key.Tab) return false; // moves on, and losing the focus ends the capture
            if (key == Key.Escape) { End(); return true; }
            if (key is Key.Back or Key.Delete) { End(); Choose(null); return true; }
        }
        pressed = null;
        if (IsModifier(key)) { input.Content = Hotkey.ModifierText(held) + "…"; return true; }
        var hotkey = new Hotkey(held, (uint)KeyInterop.VirtualKeyFromKey(key));
        input.Content = hotkey.ToString();
        if (hotkey.Problem() is { } problem) ShowNote(problem);
        else { pressed = hotkey; ShowNote(Hint); }
        return true;
    }

    internal void Release(Key key, ModifierKeys modifiers)
    {
        if (pressed is { } hotkey)
        {
            if (hotkey.Key != (uint)KeyInterop.VirtualKeyFromKey(key)) return;
            End();
            Choose(hotkey);
        }
        else if (IsModifier(key)) input.Content = modifiers == ModifierKeys.None ? "Pressione…" : Hotkey.ModifierText((uint)modifiers) + "…";
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;
}
