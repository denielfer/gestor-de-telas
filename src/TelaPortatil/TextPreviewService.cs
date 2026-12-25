using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Threading;

namespace TelaPortatil;

internal enum PreviewState { NoField, Empty, Text, Protected, Unavailable }
internal sealed record FieldPreview(PreviewState State, string Text = "");
internal interface IPreviewBackend : IDisposable
{
    FieldPreview Read();
    void Clear();
}
internal interface IPreviewSource
{
    bool IsPassword { get; }
    bool IsEditable { get; }
    string? ReadText();
}
internal static class PreviewReader
{
    internal const int ContextCharacters = 160;
    internal static FieldPreview Read(IPreviewSource source)
    {
        // Do not query content patterns or values of protected fields.
        if (source.IsPassword) return new(PreviewState.Protected);
        if (!source.IsEditable) return new(PreviewState.NoField);
        string? text = source.ReadText();
        if (text == null) return new(PreviewState.Unavailable);
        text = Clean(text);
        return text.Length == 0 ? new(PreviewState.Empty) : new(PreviewState.Text, text);
    }
    internal static string Clean(string text)
    {
        // UIA embeds non-text objects as U+FFFC; empty web editors may also contain
        // zero-width fillers. Preserve real line breaks, emoji joiners and accents.
        StringBuilder? result = null;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            bool omit = character is '\uFFFC' or '\u200B' or '\uFEFF' ||
                (char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
            char normalized = character switch { '\u00A0' => ' ', '\r' or '\u2028' or '\u2029' => '\n', _ => character };
            if (omit || normalized != character)
                result ??= new StringBuilder(text.Length).Append(text.AsSpan(0, index));
            if (!omit) result?.Append(normalized);
            if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
        }
        // Already-normalized values (including the final preview) need no copy.
        if (result == null) return text.TrimEnd('\n');
        while (result.Length > 0 && result[^1] == '\n') result.Length--;
        return result.ToString();
    }
    internal static string Tail(string text)
    {
        // Bound the fallback value preview without splitting emoji or combining marks.
        if (text.Length <= ContextCharacters) return text;
        int minimum = text.Length - ContextCharacters, offset = 0;
        while (offset < minimum)
        {
            ReadOnlySpan<char> remaining = text.AsSpan(offset);
            // Printable ASCII is a run of single graphemes, except its last char
            // may join a following combining mark. Leave that char to StringInfo.
            int ascii = remaining.IndexOfAnyExceptInRange(' ', '~');
            if (ascii < 0) ascii = remaining.Length;
            if (ascii > 1)
                offset += Math.Min(ascii - 1, minimum - offset);
            else
                offset += StringInfo.GetNextTextElementLength(remaining);
        }
        return string.Concat("…".AsSpan(), text.AsSpan(offset));
    }

    internal static string ValueTail(string text)
    {
        if (text.Length <= ContextCharacters) return Clean(text);
        // Find a small suffix BEFORE normalizing. A newline, or a boundary between
        // two printable ASCII characters, is a safe Unicode grapheme restart.
        // Otherwise fall back to the full context (e.g. a long emoji/combining run).
        int kept = 0, end = 0, start = 0;
        for (int index = text.Length - 1; index >= 0; index--)
        {
            char character = text[index];
            if (character is '\uFFFC' or '\u200B' or '\uFEFF' ||
                (char.IsControl(character) && character is not ('\r' or '\n' or '\t'))) continue;
            if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n') continue;
            bool newline = character is '\r' or '\n' or '\u2028' or '\u2029';
            if (end == 0)
            {
                if (newline) continue;
                end = index + 1;
            }
            kept++;
            if (kept > ContextCharacters && (newline ||
                (character is >= ' ' and <= '~' && index > 0 && text[index - 1] is >= ' ' and <= '~')))
            { start = index; break; }
        }
        if (end == 0) return "";
        return Tail(Clean(start == 0 && end == text.Length ? text : text[start..end]));
    }
}

/// <summary>Reads only the currently focused editable field while the keyboard is visible.
/// All provider calls stay on an MTA worker; preview text is never logged or persisted.</summary>
internal sealed class TextPreviewService : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly Action<FieldPreview> update;
    private readonly AutoResetEvent wake = new(false);
    private readonly Func<Action, IPreviewBackend> createBackend;
    private readonly Func<Action, IDisposable> createFocusObserver;
    private IDisposable? focusObserver;
    private volatile bool enabled, disposed;
    private long revision;
    internal TextPreviewService(Dispatcher dispatcher, Action<FieldPreview> update)
        : this(dispatcher, update, changed => new AutomationPreviewBackend(changed), changed => new FocusObserver(changed)) { }

    internal TextPreviewService(Dispatcher dispatcher, Action<FieldPreview> update,
        Func<Action, IPreviewBackend> createBackend, Func<Action, IDisposable> createFocusObserver)
    {
        this.dispatcher = dispatcher; this.update = update;
        this.createBackend = createBackend; this.createFocusObserver = createFocusObserver;
        var worker = new Thread(Work) { IsBackground = true, Name = "TelaPortatil.TextPreview" };
        worker.SetApartmentState(ApartmentState.MTA); worker.Start();
    }
    internal void SetEnabled(bool value)
    {
        dispatcher.VerifyAccess();
        if (disposed || enabled == value) return;
        enabled = value;
        InputTrace.Write($"preview enabled={value}");
        if (value)
        {
            try { focusObserver = createFocusObserver(FocusChanged); }
            catch (System.ComponentModel.Win32Exception) { }
        }
        else { focusObserver?.Dispose(); focusObserver = null; }
        Interlocked.Increment(ref revision); Signal();
    }
    internal void Refresh() { if (!disposed && enabled) Signal(); }
    private void FocusChanged()
    {
        if (disposed || !enabled) return;
        long version = Interlocked.Increment(ref revision);
        Publish(new(PreviewState.NoField), version);
        Signal();
    }
    private void Signal() { try { wake.Set(); } catch (ObjectDisposedException) { } }
    private void Publish(FieldPreview preview, long version, nint window = 0)
    {
        if (disposed || dispatcher.HasShutdownStarted) return;
        try
        {
            dispatcher.BeginInvoke(() =>
            {
                if (!disposed && enabled && version == Interlocked.Read(ref revision) &&
                    (window == 0 || window == Native.GetForegroundWindow())) update(preview);
            });
        }
        catch (InvalidOperationException) { }
    }
    private void Work()
    {
        using var backend = createBackend(Refresh);
        long previousVersion = -1;
        try
        {
            while (!disposed)
            {
                wake.WaitOne();
                if (!enabled || disposed) { backend.Clear(); continue; }
                // Merge event bursts and let injected keys reach the target before reading.
                // This is a one-shot delay, never a polling timer.
                Thread.Sleep(80);
                wake.WaitOne(0); // Coalesce requests already covered by the upcoming read.
                if (!enabled || disposed) { backend.Clear(); continue; }
                long version = Interlocked.Read(ref revision);
                if (previousVersion != version) { backend.Clear(); previousVersion = version; }
                nint window = Native.GetForegroundWindow();
                FieldPreview result;
                InputTrace.Write("preview event-driven read");
                try { result = backend.Read(); }
                catch (Exception ex) when (ProviderFailure(ex)) { backend.Clear(); result = new(PreviewState.Unavailable); }
                Publish(result, version, window);
                // If disabled during a provider call, release subscriptions as soon as it returns.
                if (!enabled || disposed) backend.Clear();
            }
        }
        finally
        {
            // A provider can be slow; disposal never blocks the UI thread.
            wake.Dispose();
        }
    }
    private static bool ProviderFailure(Exception ex) => ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException or NotSupportedException;
    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true; enabled = false;
        focusObserver?.Dispose(); focusObserver = null;
        Interlocked.Increment(ref revision); Signal();
    }

    private sealed class AutomationPreviewBackend(Action changed) : IPreviewBackend
    {
        private AutomationElement? watched;
        private readonly AutomationEventHandler textChanged = (_, _) => changed();
        private readonly AutomationPropertyChangedEventHandler valueChanged = (_, _) => changed();
        private bool text, selection, value;

        public FieldPreview Read()
        {
            nint window = Native.GetForegroundWindow();
            if (!Desktop.IsExternal(window)) { Clear(); return new(PreviewState.NoField); }
            Native.GetWindowThreadProcessId(window, out uint pid);
            var element = AutomationElement.FocusedElement;
            if (element == null || element.Current.ProcessId != pid || !element.Current.HasKeyboardFocus)
            { Clear(); return new(PreviewState.NoField); }
            var result = PreviewReader.Read(new AutomationPreviewSource(element));
            if (result.State is PreviewState.Text or PreviewState.Empty or PreviewState.Unavailable) Watch(element);
            else Clear(); // No text subscriptions for passwords or noneditable controls.
            var current = AutomationElement.FocusedElement;
            if (current == null || !Automation.Compare(element, current)) { Clear(); return new(PreviewState.NoField); }
            return result;
        }

        private void Watch(AutomationElement element)
        {
            if (watched != null && Automation.Compare(watched, element)) return;
            Clear(); watched = element;
            // Register only on the active field, never on RootElement or the browser document.
            // Add/remove stay on this same MTA worker, including hide and shutdown.
            try { Automation.AddAutomationEventHandler(TextPattern.TextChangedEvent, element, TreeScope.Element, textChanged); text = true; }
            catch (Exception ex) when (ProviderFailure(ex)) { }
            try { Automation.AddAutomationEventHandler(TextPattern.TextSelectionChangedEvent, element, TreeScope.Element, textChanged); selection = true; }
            catch (Exception ex) when (ProviderFailure(ex)) { }
            try
            {
                Automation.AddAutomationPropertyChangedEventHandler(element, TreeScope.Element, valueChanged,
                    ValuePattern.ValueProperty, AutomationElement.IsPasswordProperty, AutomationElement.HasKeyboardFocusProperty);
                value = true;
            }
            catch (Exception ex) when (ProviderFailure(ex)) { }
        }

        public void Clear()
        {
            if (watched == null) return;
            if (text) try { Automation.RemoveAutomationEventHandler(TextPattern.TextChangedEvent, watched, textChanged); }
                catch (Exception ex) when (ProviderFailure(ex)) { }
            if (selection) try { Automation.RemoveAutomationEventHandler(TextPattern.TextSelectionChangedEvent, watched, textChanged); }
                catch (Exception ex) when (ProviderFailure(ex)) { }
            if (value) try { Automation.RemoveAutomationPropertyChangedEventHandler(watched, valueChanged); }
                catch (Exception ex) when (ProviderFailure(ex)) { }
            watched = null; text = selection = value = false;
        }
        public void Dispose() => Clear();
    }

    private sealed class AutomationPreviewSource(AutomationElement element) : IPreviewSource
    {
        public bool IsPassword => element.Current.IsPassword;
        public bool IsEditable => AutoKeyboardService.IsEditable(element);
        public string? ReadText()
        {
            // ValuePattern belongs to this exact field. An empty value is a valid result,
            // not a reason to fall back to text from the surrounding document.
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            {
                try { return PreviewReader.ValueTail(((ValuePattern)value).Current.Value); }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            }
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
            {
                try { return ReadContext((TextPattern)pattern); }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            }
            return null;
        }
        private string? ReadContext(TextPattern text)
        {
            var field = text.DocumentRange;
            if (!BelongsToField(field.GetEnclosingElement())) return null;
            TextPatternRange? selection = null;
            try
            {
                var selections = text.GetSelection();
                if (selections is { Length: > 0 }) selection = selections[0];
            }
            catch (InvalidOperationException) { }
            return PreviewTextContext.Read(new AutomationPreviewRange(field),
                selection == null ? null : new AutomationPreviewRange(selection));
        }
        private bool BelongsToField(AutomationElement? enclosing)
        {
            // Accept the field itself or an inner paragraph, never an enclosing page.
            for (int depth = 0; enclosing != null && depth < 16; depth++)
            {
                if (Automation.Compare(enclosing, element)) return true;
                enclosing = TreeWalker.RawViewWalker.GetParent(enclosing);
            }
            return false;
        }
    }
}
