using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TelaPortatil;

internal readonly record struct SwipeKey(string Letter, Rect Bounds);
internal readonly record struct SwipeSample(double X, double Y, long Time);
/// <summary>AnchorWord holds only the letters the movement marks; it is what gets typed if no word fits.</summary>
internal sealed record SwipeTrace(string AnchorWord, IReadOnlyList<string> Paused, IReadOnlyList<SwipeSample> Samples, IReadOnlyList<SwipeKey> Keys);

/// <summary>Reads a stroke without vocabulary: the letters are where it starts, turns, pauses and ends.
/// Letters crossed in a straight line are skipped on purpose, unless the finger pauses on them.</summary>
internal static class SwipeRecognizer
{
    // Distances are fractions of a key width, so they hold at any keyboard scale.
    private const double TurnDegrees = 40, WindowKeys = .35, StepKeys = .07, DwellRadiusKeys = .12, HitMarginKeys = .05;
    internal const long DwellMilliseconds = 200;

    internal static string Letters(IReadOnlyList<SwipeSample> samples, IReadOnlyList<SwipeKey> keys) => Analyze(samples, keys).AnchorWord;

    internal static SwipeTrace Analyze(IReadOnlyList<SwipeSample> samples, IReadOnlyList<SwipeKey> keys)
    {
        if (samples.Count < 2 || keys.Count == 0) return new("", [], samples.ToArray(), keys);
        double keyWidth = keys.Min(k => k.Bounds.Width), step = keyWidth * StepKeys;
        var arcs = new double[samples.Count];
        for (int i = 1; i < samples.Count; i++) arcs[i] = arcs[i - 1] + Distance(samples[i - 1], samples[i]);
        var (xs, ys) = Resample(samples, arcs, step);

        var anchors = new List<(double Arc, double X, double Y, bool Pause)> { (0, samples[0].X, samples[0].Y, false) };
        AddTurns(xs, ys, step, anchors);
        AddPauses(samples, arcs, keyWidth, anchors);
        anchors.Add((arcs[^1], samples[^1].X, samples[^1].Y, false));

        var word = new StringBuilder();
        var paused = new List<string>();
        string? previous = null;
        foreach (var anchor in anchors.OrderBy(a => a.Arc)) // OrderBy is stable: start stays first and end last.
        {
            string? letter = Hit(keys, anchor.X, anchor.Y, keyWidth * HitMarginKeys);
            if (letter == null) continue;
            if (anchor.Pause) paused.Add(letter);
            if (letter != previous) { word.Append(letter); previous = letter; }
        }
        return new(word.Length >= 2 ? word.ToString() : "", paused, samples.ToArray(), keys);
    }

    internal static string? Hit(IReadOnlyList<SwipeKey> keys, double x, double y, double margin = 0)
    {
        string? best = null;
        double bestDistance = double.MaxValue;
        foreach (var key in keys)
        {
            Rect r = key.Bounds;
            if (x < r.Left - margin || x > r.Right + margin || y < r.Top - margin || y > r.Bottom + margin) continue;
            double dx = x - (r.Left + r.Width / 2), dy = y - (r.Top + r.Height / 2), distance = dx * dx + dy * dy;
            if (distance < bestDistance) { bestDistance = distance; best = key.Letter; }
        }
        return best;
    }

    // Uniform spacing makes angles and crossings independent of finger speed and report rate.
    private static (double[] Xs, double[] Ys) Resample(IReadOnlyList<SwipeSample> samples, double[] arcs, double step)
    {
        int count = (int)(arcs[^1] / step) + 1;
        var xs = new double[count]; var ys = new double[count];
        for (int i = 0, segment = 0; i < count; i++)
        {
            double arc = i * step;
            while (segment < arcs.Length - 2 && arcs[segment + 1] < arc) segment++;
            double length = arcs[segment + 1] - arcs[segment], t = length > 0 ? (arc - arcs[segment]) / length : 0;
            xs[i] = samples[segment].X + (samples[segment + 1].X - samples[segment].X) * t;
            ys[i] = samples[segment].Y + (samples[segment + 1].Y - samples[segment].Y) * t;
        }
        return (xs, ys);
    }

    private static void AddTurns(double[] xs, double[] ys, double step, List<(double, double, double, bool)> anchors)
    {
        int count = xs.Length, window = Math.Max(1, (int)Math.Round(WindowKeys / StepKeys));
        if (count <= window * 2) return;
        // Each run of sharp angles is one turn; its peak is where the finger actually changed direction.
        int peak = -1; double peakAngle = 0;
        for (int i = window; i <= count - window; i++)
        {
            double angle = i < count - window ? Angle(xs[i] - xs[i - window], ys[i] - ys[i - window], xs[i + window] - xs[i], ys[i + window] - ys[i]) : 0;
            if (angle >= TurnDegrees) { if (angle > peakAngle) { peakAngle = angle; peak = i; } continue; }
            if (peak >= 0) anchors.Add((peak * step, xs[peak], ys[peak], false));
            peak = -1; peakAngle = 0;
        }
    }

    private static void AddPauses(IReadOnlyList<SwipeSample> samples, double[] arcs, double keyWidth, List<(double, double, double, bool)> anchors)
    {
        double radius = keyWidth * DwellRadiusKeys;
        for (int i = 0; i < samples.Count;)
        {
            int next = i + 1;
            while (next < samples.Count && Distance(samples[i], samples[next]) <= radius) next++;
            // A still finger reports nothing, so the wait may show up only in the first sample that leaves.
            long end = samples[Math.Min(next, samples.Count - 1)].Time;
            if (end - samples[i].Time >= DwellMilliseconds) anchors.Add((arcs[i], samples[i].X, samples[i].Y, true));
            i = next;
        }
    }

    private static double Distance(SwipeSample a, SwipeSample b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static double Angle(double ax, double ay, double bx, double by)
    {
        double lengths = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
        return lengths == 0 ? 0 : Math.Acos(Math.Clamp((ax * bx + ay * by) / lengths, -1, 1)) * 180 / Math.PI;
    }
}

/// <summary>Spacing and alternatives for swiped words.</summary>
internal sealed class SwipeEditor
{
    private bool needsSpace;
    private nint target;
    internal string Prepare(string word, nint currentTarget, bool fieldEmpty) =>
        (needsSpace && currentTarget == target && !fieldEmpty ? " " : "") + word;
    internal void Typed(string text, nint currentTarget)
    {
        needsSpace = text.Length > 0 && !char.IsWhiteSpace(text[^1]);
        target = currentTarget;
    }
    internal void Reset() => needsSpace = false;

    /// <summary>The same stroke cannot show a repeated letter. Portuguese doubles only r and s between vowels.</summary>
    internal static string[] Variants(string word)
    {
        var variants = new List<string>();
        for (int i = 1; i < word.Length - 1 && variants.Count < 3; i++)
            if ("rsRS".Contains(word[i]) && IsVowel(word[i - 1]) && IsVowel(word[i + 1]))
                variants.Add(word.Insert(i, word[i].ToString()));
        return variants.ToArray();
    }
    private static bool IsVowel(char c) => "aeiouAEIOU".Contains(c);
}

/// <summary>The line behind the finger: older stretches get thinner and fainter until they disappear.</summary>
internal sealed class SwipeTrail : FrameworkElement
{
    private const long Lifetime = 450;
    private const int Shades = 8;
    private readonly List<(Point Position, long Time)> points = new();
    private readonly Pen[] pens = new Pen[Shades];
    private readonly Func<long> clock;
    private readonly DispatcherTimer timer;
    internal int Count => points.Count;

    internal SwipeTrail(Color color, Func<long> clock)
    {
        this.clock = clock;
        IsHitTestVisible = false;
        for (int i = 0; i < Shades; i++)
        {
            double strength = (i + 1.0) / Shades;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(210 * strength), color.R, color.G, color.B));
            brush.Freeze();
            pens[i] = new Pen(brush, 2 + 6 * strength) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pens[i].Freeze();
        }
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => Tick();
    }
    internal void Add(Point position)
    {
        if (points.Count > 0 && (points[^1].Position - position).LengthSquared < 9) return;
        points.Add((position, clock()));
        timer.Start();
        InvalidateVisual();
    }
    internal void Tick()
    {
        long now = clock();
        points.RemoveAll(point => now - point.Time >= Lifetime);
        if (points.Count == 0) timer.Stop();
        InvalidateVisual();
    }
    internal void Clear() { points.Clear(); timer.Stop(); InvalidateVisual(); }
    protected override void OnRender(DrawingContext context)
    {
        long now = clock();
        int Shade(int i) => Math.Clamp((int)((1 - (double)(now - points[i].Time) / Lifetime) * Shades), 0, Shades - 1);
        // One continuous line per shade: separate segments would overlap and show as beads.
        for (int start = 1; start < points.Count;)
        {
            int shade = Shade(start), end = start;
            while (end + 1 < points.Count && Shade(end + 1) == shade) end++;
            var line = new StreamGeometry();
            using (var draw = line.Open())
            {
                draw.BeginFigure(points[start - 1].Position, false, false);
                for (int i = start; i <= end; i++) draw.LineTo(points[i].Position, true, true);
            }
            line.Freeze();
            context.DrawGeometry(null, pens[shade], line);
            start = end + 1;
        }
    }
}

/// <summary>Watches touches on the keys. A key keeps a tap or hold; once the finger travels far enough the
/// stroke takes the capture from the key, which cancels the key without typing it.</summary>
internal sealed class SwipeTyping
{
    private const double StartKeys = .6;
    private const int MaxSamples = 4000;
    private readonly FrameworkElement surface;
    private readonly Func<IReadOnlyList<SwipeKey>> keys;
    private readonly Func<bool> blocked;
    private readonly Action<SwipeTrace> commit;
    private readonly Func<long> clock;
    private readonly Func<nint> foreground;
    private readonly SwipeTrail trail;
    private readonly Panel traceLayer;
    private readonly List<SwipeSample> samples = new();
    private IReadOnlyList<SwipeKey> current = [];
    private TouchDevice? contact;
    private bool active;
    private nint target;
    internal bool IsActive => active;
    internal int TracePoints => trail.Count;
    internal void TickTrail() => trail.Tick();

    internal SwipeTyping(FrameworkElement surface, Panel traceLayer, Func<IReadOnlyList<SwipeKey>> keys, Func<bool> blocked,
        Action<SwipeTrace> commit, Func<long>? clock = null, Func<nint>? foreground = null)
    {
        this.surface = surface; this.keys = keys; this.blocked = blocked; this.commit = commit;
        this.clock = clock ?? (() => Environment.TickCount64);
        this.foreground = foreground ?? Native.GetForegroundWindow;
        this.traceLayer = traceLayer;
        trail = new SwipeTrail(((SolidColorBrush)surface.FindResource("Accent")).Color, this.clock);
        traceLayer.Children.Add(trail);
        surface.PreviewTouchDown += Down;
        surface.PreviewTouchMove += Move;
        surface.PreviewTouchUp += Up;
        // This event bubbles: taking the capture from a key also raises it here, for the key.
        surface.LostTouchCapture += (_, e) => { if (e.OriginalSource == surface && e.TouchDevice == contact) Cancel(); };
        surface.IsVisibleChanged += (_, _) => { if (!surface.IsVisible) Cancel(); };
    }

    private void Down(object? sender, TouchEventArgs e)
    {
        // A second finger cannot type over a stroke in progress, nor start another one.
        if (active) { e.Handled = true; return; }
        if (contact != null || blocked()) return;
        current = keys();
        Point p = e.GetTouchPoint(surface).Position;
        if (SwipeRecognizer.Hit(current, p.X, p.Y) == null) return;
        contact = e.TouchDevice; target = foreground();
        samples.Clear(); samples.Add(new(p.X, p.Y, clock()));
    }
    private void Move(object? sender, TouchEventArgs e)
    {
        if (e.TouchDevice != contact) return;
        Point p = e.GetTouchPoint(surface).Position;
        samples.Add(new(p.X, p.Y, clock()));
        if (samples.Count > MaxSamples) { Cancel(); return; }
        if (active) { e.Handled = true; AddTrace(p); return; }
        if (blocked()) { Cancel(); return; }
        double dx = p.X - samples[0].X, dy = p.Y - samples[0].Y, start = current.Min(k => k.Bounds.Width) * StartKeys;
        if (dx * dx + dy * dy < start * start) return;
        if (foreground() != target || !surface.CaptureTouch(e.TouchDevice)) { Cancel(); return; }
        active = true; e.Handled = true;
        foreach (var sample in samples) AddTrace(new(sample.X, sample.Y));
    }
    private void Up(object? sender, TouchEventArgs e)
    {
        if (e.TouchDevice != contact) return;
        if (!active) { Cancel(); return; } // Still a tap: the key handles this release.
        e.Handled = true;
        Point p = e.GetTouchPoint(surface).Position;
        samples.Add(new(p.X, p.Y, clock()));
        var result = SwipeRecognizer.Analyze(samples, current);
        bool sameWindow = foreground() == target;
        Release(); // The line keeps fading on its own after the finger lifts.
        if (result.AnchorWord.Length > 0 && sameWindow) commit(result);
    }
    private void AddTrace(Point p) => trail.Add(surface.TranslatePoint(p, traceLayer));
    internal void Cancel() { Release(); trail.Clear(); }
    private void Release()
    {
        var previous = contact; contact = null; active = false;
        samples.Clear();
        if (previous?.Captured == surface) surface.ReleaseTouchCapture(previous);
    }
}
