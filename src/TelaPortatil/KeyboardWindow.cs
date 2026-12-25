using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TelaPortatil;

public sealed class KeyboardWindow : OverlayWindow
{
    private readonly App app;
    private readonly KeyboardComposer composer = new();
    private readonly TextBlock target = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock preview = new() { FontSize = 19, TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 48, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly WindowDrag drag;
    private readonly KeyAlternativesPicker alternativesPicker;
    private readonly SwipeTyping swipe;
    private readonly SwipeEditor swipeEditor = new();
    private string typedWord = "";
    private nint typedTarget;
    /// <summary>When set, strokes go here instead of being typed. The stroke recorder uses it.</summary>
    internal Action<SwipeTrace>? SwipeObserver { get; set; }
    private readonly Border swipeOptions;
    private readonly UniformGrid swipeOptionRow = new() { Rows = 1 };
    private readonly Button[] optionButtons = new Button[SwipeDictionary.MaxOptions];
    private readonly Action?[] optionActions = new Action?[SwipeDictionary.MaxOptions];
    private bool hasSwipeOptions;
    private TextPreviewService? previewService;
    private DisplayInfo? display;
    private PixelRect? position;
    private bool moved;
    private readonly Grid keys = new();
    private readonly List<(Button Button, string Value)> letters = new();
    private Button? shiftButton, capsButton;
    private readonly Dictionary<string, Button> accentButtons = new();
    private bool symbols;
    private (bool Shift, bool Caps, string? Accent)? paintedState;
    private FieldPreview? paintedPreview;
    private readonly Brush selectedForeground = CreateSelectedForeground();
    private static Brush CreateSelectedForeground()
    {
        var brush = new SolidColorBrush(Color.FromRgb(17, 44, 37));
        brush.Freeze(); return brush;
    }
    public KeyboardWindow(App app)
    {
        this.app = app; Title = "Gestor de Telas — teclado";
        target.Foreground = (Brush)FindResource("Muted");
        var content = new Grid { Margin = new Thickness(12, 6, 12, 8) };
        content.RowDefinitions.Add(new() { Height = new GridLength(48) });
        content.RowDefinitions.Add(new() { Height = new GridLength(88) });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new() { Height = new GridLength(22) });
        var header = new Grid();
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var grip = new Border { Background = Brushes.Transparent, Padding = new Thickness(6, 2, 16, 2), ToolTip = "Arraste para mover o teclado" };
        var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(new TextBlock { Text = "⠿  PORTUGUÊS  ·  ARRASTE PARA MOVER", Foreground = (Brush)FindResource("Accent"), FontWeight = FontWeights.Bold, FontSize = 11, Margin = new Thickness(0, 0, 0, 3) });
        heading.Children.Add(target); grip.Child = heading; header.Children.Add(grip);
        System.Windows.Automation.AutomationProperties.SetName(grip, "Arrastar teclado");
        drag = new WindowDrag(grip, () => Native.GetWindowRect(Handle, out var rect) ? rect.Pixels : null, MoveKeyboard);
        var close = ActionButton("Ocultar  ▾", app.HideKeyboard); close.MinHeight = 40; close.Padding = new Thickness(12, 6, 12, 6);
        Grid.SetColumn(close, 1); header.Children.Add(close);
        content.Children.Add(header);
        var previewBox = new Border { Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Outline"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(3, 4, 3, 6) };
        var previewContent = new StackPanel();
        previewContent.Children.Add(new TextBlock { Text = "PRÉVIA DO CAMPO", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(0, 0, 0, 2) });
        previewContent.Children.Add(preview); previewBox.Child = previewContent;
        System.Windows.Automation.AutomationProperties.SetName(previewBox, "Prévia do campo de texto ativo");
        Grid.SetRow(previewBox, 1); content.Children.Add(previewBox);
        // Covers the title only while there are suggestions: the preview stays readable and the keys never shift.
        for (int i = 0; i < optionButtons.Length; i++)
        {
            int slot = i;
            var button = ActionButton("", () =>
            {
                if (optionActions[slot] is { } action) RunKeyAction(action);
            }, keyboardKey: true);
            button.FontSize = 19; button.MinHeight = 0; button.Padding = new Thickness(6, 2, 6, 2);
            button.Visibility = Visibility.Collapsed;
            optionButtons[i] = button;
            swipeOptionRow.Children.Add(button);
        }
        swipeOptions = new Border { Background = (Brush)FindResource("Page"), Child = swipeOptionRow, Visibility = Visibility.Collapsed };
        header.Children.Add(swipeOptions);
        Grid.SetRow(keys, 2); content.Children.Add(keys);
        Grid.SetRow(status, 3); content.Children.Add(status);
        var alternativesLayer = new Canvas();
        Grid.SetRowSpan(alternativesLayer, 4); Panel.SetZIndex(alternativesLayer, 20);
        content.Children.Add(alternativesLayer);
        alternativesPicker = new KeyAlternativesPicker(alternativesLayer);
        swipe = new SwipeTyping(keys, alternativesLayer, SwipeKeys, () => alternativesPicker.IsOpen, CommitSwipe);
        // A Viewbox preserves touch-key proportions on portrait displays and high DPI.
        var view = new Viewbox { Stretch = Stretch.Uniform, Child = content };
        content.Width = 1040; content.Height = 440;
        Content = view;
        BuildKeys();
        ApplyPreview(new(PreviewState.NoField));
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                previewService ??= new TextPreviewService(Dispatcher, ApplyPreview);
                previewService.SetEnabled(true);
                // Loaded ahead of time so the first swipe does not pause to read the word list.
                _ = System.Threading.Tasks.Task.Run(() => SwipeDictionary.Default);
            }
            else
            {
                drag.Cancel(); previewService?.SetEnabled(false);
                ApplyPreview(new(PreviewState.NoField)); composer.Reset(); UpdateLabels();
                swipeEditor.Reset(); typedWord = ""; HideSwipeOptions();
            }
        };
        Closed += (_, _) => previewService?.Dispose();
    }
    public void Place(DisplayInfo display)
    {
        var home = Placement.Keyboard(display.Work, display.Scale);
        if (moved && this.display?.Id == display.Id && position is { } saved)
            home = Placement.KeepInside(home with { X = saved.X, Y = saved.Y }, display.Work);
        else moved = false;
        this.display = display; position = home; Position(home);
    }
    private void MoveKeyboard(PixelRect rect)
    {
        alternativesPicker.Cancel();
        if (display == null) return;
        var clamped = Placement.KeepInside(rect, display.Work);
        moved = true; position = clamped; Position(clamped);
    }
    internal void ApplyPreview(FieldPreview value)
    {
        if (paintedPreview == value) return;
        paintedPreview = value;
        preview.Foreground = (Brush)FindResource(value.State == PreviewState.Text ? "Text" : "Muted");
        preview.Text = value.State switch
        {
            PreviewState.Text => value.Text.Replace("\t", "  "),
            PreviewState.Empty => "Campo vazio · comece a digitar",
            PreviewState.Protected => "Campo de senha · prévia oculta",
            PreviewState.Unavailable => "Este aplicativo não disponibiliza uma prévia do campo",
            _ => "Toque em um campo de texto para ver a prévia"
        };
    }
    public void RefreshTarget() => target.Text = app.Sender.TargetTitle;
    private void BuildKeys()
    {
        paintedState = null;
        alternativesPicker.Cancel(); swipe.Cancel();
        keys.Children.Clear(); keys.RowDefinitions.Clear(); letters.Clear(); accentButtons.Clear();
        for (int i = 0; i < 5; i++) keys.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        AddRow(0, "1 2 3 4 5 6 7 8 9 0".Split(' '), ("⌫", () => { if (!composer.CancelAccent()) Press(0x08); UpdateLabels(); }), repeat: true);
        AddRow(1, (symbols ? "! @ # $ % & * ( ) /" : "q w e r t y u i o p").Split(' '), ("Tab", () => Press(0x09)));
        AddRow(2, (symbols ? "- _ + = [ ] { } \\ |" : "a s d f g h j k l ç").Split(' '), ("Enter", () => Press(0x0D)));
        var row3 = NewRow(3);
        shiftButton = AddKey(row3, "⇧", () => { composer.ToggleShift(); UpdateLabels(); }, 1.4);
        foreach (string value in (symbols ? ": ; \" ' < > ?" : "z x c v b n m").Split(' ')) AddLetter(row3, value);
        foreach (string accent in new[] { "´", "~", "^", "`" })
            accentButtons[accent] = AddKey(row3, accent, () => { composer.SetAccent(accent); UpdateLabels(); });
        var bottom = NewRow(4);
        AddKey(bottom, symbols ? "ABC" : "?123", () => { symbols = !symbols; BuildKeys(); }, 1.3);
        capsButton = AddKey(bottom, "Caps", () => { composer.ToggleCaps(); UpdateLabels(); }, 1.2);
        AddLetter(bottom, ",");
        AddKey(bottom, "espaço", () => Type(" "), 4.5);
        AddLetter(bottom, ".");
        AddKey(bottom, "←", () => Press(0x25));
        AddKey(bottom, "→", () => Press(0x27));
        AddKey(bottom, "Colar", () => Press(0x56, true), 1.3);
        UpdateLabels();
    }
    private Grid NewRow(int index)
    {
        var row = new Grid(); Grid.SetRow(row, index); keys.Children.Add(row); return row;
    }
    private void AddRow(int index, string[] values, (string Label, Action Action) tail, bool repeat = false)
    {
        var row = NewRow(index);
        foreach (string value in values) AddLetter(row, value);
        var button = AddKey(row, tail.Label, tail.Action, 1.55, repeat);
        if (repeat)
        {
            button.ToolTip = "Apagar · segure para continuar apagando";
            System.Windows.Automation.AutomationProperties.SetName(button, "Apagar; segure para repetir");
        }
    }
    private void AddLetter(Grid row, string value)
    {
        Button? mobile = null;
        if (KeyAlternatives.For(value).Length > 0)
        {
            mobile = new MobileKeyButton(alternativesPicker,
                () => KeyAlternatives.For(value).Select(v => composer.Upper ? v.ToUpperInvariant() : v).ToArray(),
                selected => RunKeyAction(() => { composer.CancelAccent(); Type(selected); }));
            mobile.ToolTip = "Segure para ver alternativas · arraste e solte para escolher";
        }
        var button = AddKey(row, value, () => Type(value), control: mobile); letters.Add((button, value));
    }
    private Button AddKey(Grid row, string label, Action action, double weight = 1, bool repeat = false, Button? control = null)
    {
        int column = row.ColumnDefinitions.Count;
        row.ColumnDefinitions.Add(new() { Width = new GridLength(weight, GridUnitType.Star) });
        Button? button = null;
        button = ActionButton(label, () => RunKeyAction(action, button), repeat, keyboardKey: true, control: control);
        button.FontSize = 20; button.MinHeight = 0;
        Grid.SetColumn(button, column); row.Children.Add(button); return button;
    }
    private void RunKeyAction(Action action, Button? button = null)
    {
        HideSwipeOptions();
        try { action(); if (!hasSwipeOptions) ShowCompletions(); previewService?.Refresh(); status.Text = composer.Accent == null ? "" : $"Acento {composer.Accent} selecionado · toque na letra"; }
        catch (InvalidOperationException ex)
        {
            if (button is TouchRepeatButton repeating) repeating.CancelRepeat();
            status.Text = ex.Message;
        }
    }
    private void Type(string value)
    {
        string text = composer.Type(value);
        app.Sender.Text(text);
        swipeEditor.Typed(value, app.Sender.LastTarget);
        if (app.Sender.LastTarget != typedTarget || !text.All(char.IsLetter)) typedWord = "";
        if (text.All(char.IsLetter)) typedWord += text;
        typedTarget = app.Sender.LastTarget;
        UpdateLabels();
    }
    private void Press(ushort key, bool ctrl = false)
    {
        swipeEditor.Reset();
        app.Sender.Press(key, ctrl);
        typedWord = key == 0x08 && typedWord.Length > 0 ? typedWord[..^1] : "";
    }
    /// <summary>Suggestions for the word being typed key by key.</summary>
    internal void ShowCompletions()
    {
        if (typedWord.Length == 0) return;
        FillOptions(SwipeDictionary.Default.Completions(typedWord).Select(SwipeOption));
    }
    private (string Label, Action Action) SwipeOption(string option)
    {
        string label = SwipeDictionary.MatchCase(option, typedWord);
        return (label, () =>
        {
            // The caret may have moved by a touch in the field; erasing then would hit other text.
            if (paintedPreview is { State: PreviewState.Text } field && !field.Text.Contains(typedWord, StringComparison.OrdinalIgnoreCase))
            {
                typedWord = "";
                throw new InvalidOperationException("O cursor mudou de lugar. Continue digitando a palavra.");
            }
            app.Sender.Replace(typedWord.Length, label + " ");
            swipeEditor.Typed(" ", app.Sender.LastTarget);
            typedWord = "";
        });
    }
    internal void SetTypedWordForPreview(string word) { typedWord = word; ShowCompletions(); }
    private IReadOnlyList<SwipeKey> SwipeKeys()
    {
        var result = new List<SwipeKey>(letters.Count);
        foreach (var (button, value) in letters)
            if (char.IsLetter(value[0]))
                result.Add(new(value, new Rect(button.TranslatePoint(new Point(), keys), new Size(button.ActualWidth, button.ActualHeight))));
        return result;
    }
    private void CommitSwipe(SwipeTrace trace) => RunKeyAction(() =>
    {
        if (SwipeObserver != null) { SwipeObserver(trace); return; }
        typedWord = "";
        var found = SwipeDictionary.Default.Options(trace);
        // Letter by letter, so Shift only raises the first one and a pending accent lands on it.
        string word = string.Concat((found.Count > 0 ? found[0] : trace.AnchorWord).Select(letter => composer.Type(letter.ToString())));
        app.Sender.ObserveForeground();
        app.Sender.Text(swipeEditor.Prepare(word, app.Sender.LastTarget, paintedPreview?.State == PreviewState.Empty));
        swipeEditor.Typed(word, app.Sender.LastTarget);
        UpdateLabels();
        var options = new List<string> { word };
        if (found.Count > 0) options.AddRange(found.Skip(1).Select(option => SwipeDictionary.MatchCase(option, word)));
        else options.AddRange(SwipeEditor.Variants(word));
        ShowSwipeOptions(options, word);
    });
    private void ShowSwipeOptions(IReadOnlyList<string> options, string typed) => FillOptions(options.Where(option => option != typed)
        .Select<string, (string, Action)>(option => (option, () =>
        {
            app.Sender.Replace(typed.Length, option);
            swipeEditor.Typed(option, app.Sender.LastTarget);
            ShowSwipeOptions(options, option);
        })));
    private void FillOptions(IEnumerable<(string Label, Action Action)> options)
    {
        int count = 0;
        foreach (var (label, action) in options)
        {
            if (count >= optionButtons.Length) break;
            var button = optionButtons[count];
            if (!Equals(button.Content, label))
            {
                button.Content = label;
                System.Windows.Automation.AutomationProperties.SetName(button, label);
            }
            optionActions[count] = action;
            if (button.Visibility != Visibility.Visible) button.Visibility = Visibility.Visible;
            count++;
        }
        for (int i = count; i < optionButtons.Length; i++)
        {
            optionActions[i] = null;
            if (optionButtons[i].Visibility != Visibility.Collapsed) optionButtons[i].Visibility = Visibility.Collapsed;
        }
        hasSwipeOptions = count > 0;
        swipeOptions.Visibility = hasSwipeOptions ? Visibility.Visible : Visibility.Collapsed;
    }
    private void HideSwipeOptions()
    {
        if (!hasSwipeOptions && swipeOptions.Visibility == Visibility.Collapsed) return;
        hasSwipeOptions = false;
        swipeOptions.Visibility = Visibility.Collapsed;
        for (int i = 0; i < optionButtons.Length; i++)
        {
            optionActions[i] = null;
            if (optionButtons[i].Visibility != Visibility.Collapsed) optionButtons[i].Visibility = Visibility.Collapsed;
        }
    }
    private void UpdateLabels()
    {
        alternativesPicker.Cancel();
        status.Text = "";
        var state = (composer.Shift, composer.Caps, composer.Accent);
        if (paintedState == state) return;
        if (paintedState == null || (paintedState.Value.Shift ^ paintedState.Value.Caps) != composer.Upper)
            foreach (var (button, value) in letters) button.Content = composer.Upper ? value.ToUpperInvariant() : value;
        paintedState = state;
        Brush normal = (Brush)FindResource("ControlSurface");
        Brush active = (Brush)FindResource("Accent");
        void Highlight(Button? button, bool on)
        {
            if (button == null) return;
            button.Background = on ? active : normal;
            button.Foreground = on ? selectedForeground : Brushes.White;
        }
        Highlight(shiftButton, composer.Shift); Highlight(capsButton, composer.Caps);
        foreach (var item in accentButtons) Highlight(item.Value, composer.Accent == item.Key);
        status.Text = "";
    }
}
