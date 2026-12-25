using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TelaPortatil;

/// <summary>Compares a stroke with the path each word would draw over the keys, then weighs how common the word is.
/// This is the open method described for AnySoftKeyboard and FlorisBoard (prune, shape, location, frequency).</summary>
internal sealed class SwipeDictionary
{
    internal const int MaxOptions = 5;
    private const int Points = 64, ClosestKeys = 2;
    // Spreads of the distances, in the scoring's own units; larger means more forgiving.
    private const double ShapeSpread = .07, LocationSpread = .4, LengthToleranceRadii = 8.42;
    private readonly record struct Entry(string Word, string Path, double LogFrequency);
    private readonly Dictionary<(char First, char Last), List<Entry>> entries = new();
    private readonly List<(string Folded, string Word, double LogFrequency)> sorted = new();
    private static readonly Lazy<SwipeDictionary> Bundled = new(() =>
    {
        using var stream = typeof(SwipeDictionary).Assembly.GetManifestResourceStream("palavras-pt-br.txt")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return FromLines(ReadLines(reader));
    });
    internal static SwipeDictionary Default => Bundled.Value;
    private static IEnumerable<string> ReadLines(TextReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>Each line is "word count", as in the bundled list.</summary>
    internal static SwipeDictionary FromLines(IEnumerable<string> lines)
    {
        var result = new SwipeDictionary();
        foreach (string line in lines)
        {
            int space = line.IndexOf(' ');
            if (space <= 0 || !double.TryParse(line.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out double count) || count < 1) continue;
            string word = line[..space], path = KeyPath(word);
            if (path.Length < 2) continue;
            double logFrequency = Math.Log(count);
            result.sorted.Add((Fold(word), word, logFrequency));
            result.AddPath(word, path, logFrequency);
            // People draw ç through the c key as often as through its own key at the far end of the row.
            if (path.Contains('ç')) result.AddPath(word, KeyPath(path.Replace('ç', 'c')), logFrequency);
        }
        result.sorted.Sort((a, b) => string.CompareOrdinal(a.Folded, b.Folded));
        return result;
    }

    private void AddPath(string word, string path, double logFrequency)
    {
        var key = (path[0], path[^1]);
        if (!entries.TryGetValue(key, out var list)) entries[key] = list = new();
        list.Add(new(word, path, logFrequency));
    }

    private static char StripAccent(char c, bool keepCedilla)
    {
        if (c <= '\x7F') return c;
        if (c == 'ç' && keepCedilla) return 'ç';
        return c switch
        {
            'á' or 'à' or 'â' or 'ã' or 'ä' or 'å' => 'a',
            'Á' or 'À' or 'Â' or 'Ã' or 'Ä' or 'Å' => 'A',
            'é' or 'è' or 'ê' or 'ë' => 'e',
            'É' or 'È' or 'Ê' or 'Ë' => 'E',
            'í' or 'ì' or 'î' or 'ï' => 'i',
            'Í' or 'Ì' or 'Î' or 'Ï' => 'I',
            'ó' or 'ò' or 'ô' or 'õ' or 'ö' => 'o',
            'Ó' or 'Ò' or 'Ô' or 'Õ' or 'Ö' => 'O',
            'ú' or 'ù' or 'û' or 'ü' => 'u',
            'Ú' or 'Ù' or 'Û' or 'Ü' => 'U',
            'ç' => 'c',
            'Ç' => 'C',
            'ñ' => 'n',
            'Ñ' => 'N',
            'ý' or 'ÿ' => 'y',
            'Ý' => 'Y',
            _ => c.ToString().Normalize(NormalizationForm.FormD)[0]
        };
    }

    /// <summary>Lowercase without accents, so "nao" and "acao" find "não" and "ação" while typing.</summary>
    private static string Fold(string word)
    {
        bool plainAsciiLower = true;
        for (int i = 0; i < word.Length; i++)
        {
            char c = word[i];
            if (c < 'a' || c > 'z') { plainAsciiLower = false; break; }
        }
        if (plainAsciiLower) return word;
        Span<char> buffer = word.Length <= 128 ? stackalloc char[word.Length] : new char[word.Length];
        for (int i = 0; i < word.Length; i++)
            buffer[i] = StripAccent(char.ToLowerInvariant(word[i]), keepCedilla: false);
        return new string(buffer);
    }

    /// <summary>The most common words that continue what was typed, or correct its accents.</summary>
    internal IReadOnlyList<string> Completions(string typed, int max = MaxOptions)
    {
        if (typed.Length == 0 || max <= 0) return [];
        string prefix = Fold(typed);
        bool hasUpper = false;
        for (int i = 0; i < typed.Length; i++)
            if (char.IsUpper(typed[i])) { hasUpper = true; break; }
        string exact = hasUpper ? typed.ToLowerInvariant() : typed;
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (string.CompareOrdinal(sorted[middle].Folded, prefix) < 0) low = middle + 1; else high = middle;
        }
        var topWords = new string[max];
        Span<double> topFreqs = max <= 16 ? stackalloc double[max] : new double[max];
        int count = 0;
        for (int i = low; i < sorted.Count && sorted[i].Folded.StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            var item = sorted[i];
            if (item.Word == exact) continue;
            double freq = item.LogFrequency;
            if (count == max && freq <= topFreqs[count - 1]) continue;
            int pos = count < max ? count++ : count - 1;
            while (pos > 0 && freq > topFreqs[pos - 1])
            {
                topWords[pos] = topWords[pos - 1];
                topFreqs[pos] = topFreqs[pos - 1];
                pos--;
            }
            topWords[pos] = item.Word;
            topFreqs[pos] = freq;
        }
        if (count == 0) return [];
        if (count == max) return topWords;
        Array.Resize(ref topWords, count);
        return topWords;
    }

    /// <summary>The keys a word goes through: accents share the base key, ç has its own, repeats do not move.</summary>
    internal static string KeyPath(string word)
    {
        if (word.Length == 0) return "";
        Span<char> path = word.Length <= 128 ? stackalloc char[word.Length] : new char[word.Length];
        int count = 0;
        for (int i = 0; i < word.Length; i++)
        {
            char letter = StripAccent(word[i], keepCedilla: true);
            if (count == 0 || path[count - 1] != letter) path[count++] = letter;
        }
        return new string(path[..count]);
    }

    internal IReadOnlyList<string> Options(SwipeTrace trace)
    {
        var keys = trace.Keys;
        int sampleCount = trace.Samples.Count;
        if (sampleCount < 2 || keys.Count == 0) return [];

        Span<double> centerX = stackalloc double[256];
        Span<double> centerY = stackalloc double[256];
        Span<bool> hasCenter = stackalloc bool[256];
        Span<char> keyChars = keys.Count <= 64 ? stackalloc char[keys.Count] : new char[keys.Count];
        int keyCharCount = 0;
        double radius = double.MaxValue;
        for (int i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            char ch = key.Letter[0];
            if (ch < 256)
            {
                if (!hasCenter[ch])
                {
                    hasCenter[ch] = true;
                    keyChars[keyCharCount++] = ch;
                }
                centerX[ch] = key.Bounds.Left + key.Bounds.Width / 2;
                centerY[ch] = key.Bounds.Top + key.Bounds.Height / 2;
            }
            double dim = Math.Min(key.Bounds.Width, key.Bounds.Height);
            if (dim < radius) radius = dim;
        }

        int scratchSize = Math.Max(32, sampleCount);
        double[] rawPool = ArrayPool<double>.Shared.Rent(scratchSize * 3);
        double[] workPool = ArrayPool<double>.Shared.Rent(Points * 8 + 64);
        try
        {
            Span<double> rawX = rawPool.AsSpan(0, scratchSize);
            Span<double> rawY = rawPool.AsSpan(scratchSize, scratchSize);
            Span<double> segLengths = rawPool.AsSpan(scratchSize * 2, scratchSize);
            for (int i = 0; i < sampleCount; i++)
            {
                var sample = trace.Samples[i];
                rawX[i] = sample.X;
                rawY[i] = sample.Y;
            }

            Span<double> strokeX = workPool.AsSpan(0, Points);
            Span<double> strokeY = workPool.AsSpan(Points, Points);
            Span<double> strokeShapeX = workPool.AsSpan(Points * 2, Points);
            Span<double> strokeShapeY = workPool.AsSpan(Points * 3, Points);
            Span<double> candX = workPool.AsSpan(Points * 4, Points);
            Span<double> candY = workPool.AsSpan(Points * 5, Points);
            Span<double> candShapeX = workPool.AsSpan(Points * 6, Points);
            Span<double> candShapeY = workPool.AsSpan(Points * 7, Points);
            Span<double> pathX = workPool.AsSpan(Points * 8, 32);
            Span<double> pathY = workPool.AsSpan(Points * 8 + 32, 32);

            double strokeLength = Resample(rawX, rawY, sampleCount, segLengths, strokeX, strokeY);
            NormalizeInto(strokeX, strokeY, strokeShapeX, strokeShapeY);

            Span<char> starts = stackalloc char[2];
            Span<char> ends = stackalloc char[2];
            int startCount = FindClosest(keyChars[..keyCharCount], centerX, centerY, rawX[0], rawY[0], starts);
            int endCount = FindClosest(keyChars[..keyCharCount], centerX, centerY, rawX[sampleCount - 1], rawY[sampleCount - 1], ends);

            double maxLengthDiff = LengthToleranceRadii * radius;
            double invShapeVar = 1.0 / (2 * ShapeSpread * ShapeSpread);
            double invLocVar = 1.0 / (2 * LocationSpread * LocationSpread);
            var allWords = new string[MaxOptions];
            Span<double> allScores = stackalloc double[MaxOptions];
            int allCount = 0;
            string[]? pausedWords = trace.Paused.Count > 0 ? new string[MaxOptions] : null;
            Span<double> pausedScores = stackalloc double[MaxOptions];
            int pausedCount = 0;

            for (int si = 0; si < startCount; si++)
            {
                char first = starts[si];
                for (int ei = 0; ei < endCount; ei++)
                {
                    char last = ends[ei];
                    if (!entries.TryGetValue((first, last), out var list)) continue;
                    for (int li = 0; li < list.Count; li++)
                    {
                        var entry = list[li];
                        string entryPath = entry.Path;
                        if (entryPath.Length > 32) continue;
                        bool allKeysPresent = true;
                        for (int pi = 0; pi < entryPath.Length; pi++)
                        {
                            char c = entryPath[pi];
                            if (c >= 256 || !hasCenter[c]) { allKeysPresent = false; break; }
                            pathX[pi] = centerX[c];
                            pathY[pi] = centerY[c];
                        }
                        if (!allKeysPresent) continue;

                        double length = Resample(pathX, pathY, entryPath.Length, segLengths, candX, candY);
                        if (Math.Abs(length - strokeLength) > maxLengthDiff) continue;
                        double location = MeanDistance(strokeX, strokeY, candX, candY) / radius;
                        NormalizeInto(candX, candY, candShapeX, candShapeY);
                        double shapeDistance = MeanDistance(strokeShapeX, strokeShapeY, candShapeX, candShapeY);
                        double score = entry.LogFrequency
                            - shapeDistance * shapeDistance * invShapeVar
                            - location * location * invLocVar;
                        bool paused = pausedWords != null && ContainsInOrder(entryPath, trace.Paused);
                        if (paused)
                            InsertTopCandidate(pausedWords!, pausedScores, ref pausedCount, entry.Word, score);
                        InsertTopCandidate(allWords, allScores, ref allCount, entry.Word, score);
                    }
                }
            }

            // A pause is deliberate: it decides whenever some word honors it.
            if (pausedCount > 0)
            {
                if (pausedCount < MaxOptions) Array.Resize(ref pausedWords!, pausedCount);
                return pausedWords!;
            }
            if (allCount == 0) return [];
            if (allCount < MaxOptions) Array.Resize(ref allWords, allCount);
            return allWords;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rawPool);
            ArrayPool<double>.Shared.Return(workPool);
        }
    }

    private static void InsertTopCandidate(
        string[] topWords, Span<double> topScores, ref int topCount, string word, double score)
    {
        int existing = -1;
        for (int j = 0; j < topCount; j++)
        {
            if (topWords[j] == word) { existing = j; break; }
        }
        if (existing >= 0)
        {
            if (score <= topScores[existing]) return;
            for (int j = existing; j < topCount - 1; j++)
            {
                topWords[j] = topWords[j + 1];
                topScores[j] = topScores[j + 1];
            }
            topCount--;
        }
        else if (topCount == topWords.Length && score <= topScores[topCount - 1])
        {
            return;
        }

        int pos = topCount < topWords.Length ? topCount++ : topCount - 1;
        while (pos > 0 && score > topScores[pos - 1])
        {
            topWords[pos] = topWords[pos - 1];
            topScores[pos] = topScores[pos - 1];
            pos--;
        }
        topWords[pos] = word;
        topScores[pos] = score;
    }

    private static bool ContainsInOrder(string path, IReadOnlyList<string> letters)
    {
        int from = 0;
        for (int i = 0; i < letters.Count; i++)
        {
            int found = path.IndexOf(letters[i][0], from);
            if (found < 0) return false;
            from = found; // A pause on a turn may repeat a letter that the path holds once.
        }
        return true;
    }

    private static int FindClosest(
        ReadOnlySpan<char> keyChars, ReadOnlySpan<double> centerX, ReadOnlySpan<double> centerY,
        double px, double py, Span<char> output)
    {
        char c0 = '\0', c1 = '\0';
        double d0 = double.MaxValue, d1 = double.MaxValue;
        for (int i = 0; i < keyChars.Length; i++)
        {
            char c = keyChars[i];
            double dx = centerX[c] - px, dy = centerY[c] - py;
            double d = dx * dx + dy * dy;
            if (d < d0)
            {
                d1 = d0; c1 = c0;
                d0 = d; c0 = c;
            }
            else if (d < d1)
            {
                d1 = d; c1 = c;
            }
        }
        int count = Math.Min(ClosestKeys, keyChars.Length);
        if (count >= 1) output[0] = c0;
        if (count >= 2) output[1] = c1;
        return count;
    }

    /// <summary>Evenly spaced points along a path, so paths can be compared point by point. Returns its length.</summary>
    private static double Resample(
        ReadOnlySpan<double> px, ReadOnlySpan<double> py, int count,
        Span<double> segLengths, Span<double> xs, Span<double> ys)
    {
        double total = 0;
        for (int i = 1; i < count; i++)
        {
            double dx = px[i] - px[i - 1], dy = py[i] - py[i - 1];
            double seg = Math.Sqrt(dx * dx + dy * dy);
            segLengths[i - 1] = seg;
            total += seg;
        }
        double walked = 0;
        int segment = 0;
        for (int i = 0; i < xs.Length; i++)
        {
            double target = total * i / (xs.Length - 1);
            while (segment < count - 2 && walked + segLengths[segment] < target)
                walked += segLengths[segment++];
            double length = count > 1 ? segLengths[segment] : 0;
            double t = length > 0 ? Math.Clamp((target - walked) / length, 0, 1) : 0;
            int next = Math.Min(segment + 1, count - 1);
            xs[i] = px[segment] + (px[next] - px[segment]) * t;
            ys[i] = py[segment] + (py[next] - py[segment]) * t;
        }
        return total;
    }

    /// <summary>Centered, longest side 1: the drawing without its size or position.</summary>
    private static void NormalizeInto(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, Span<double> outX, Span<double> outY)
    {
        double left = xs[0], right = xs[0], top = ys[0], bottom = ys[0];
        for (int i = 1; i < xs.Length; i++)
        {
            double vx = xs[i], vy = ys[i];
            if (vx < left) left = vx; else if (vx > right) right = vx;
            if (vy < top) top = vy; else if (vy > bottom) bottom = vy;
        }
        double side = Math.Max(Math.Max(right - left, bottom - top), 1e-6);
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        for (int i = 0; i < xs.Length; i++)
        {
            outX[i] = (xs[i] - cx) / side;
            outY[i] = (ys[i] - cy) / side;
        }
    }

    private static double MeanDistance(ReadOnlySpan<double> ax, ReadOnlySpan<double> ay, ReadOnlySpan<double> bx, ReadOnlySpan<double> by)
    {
        double sum = 0;
        for (int i = 0; i < ax.Length; i++)
        {
            double dx = ax[i] - bx[i], dy = ay[i] - by[i];
            sum += Math.Sqrt(dx * dx + dy * dy);
        }
        return sum / ax.Length;
    }

    /// <summary>Gives an alternative the capitalization the typed word got from Shift or Caps.</summary>
    internal static string MatchCase(string option, string typed)
    {
        if (typed.Length == 0 || !char.IsUpper(typed[0])) return option;
        return typed.Length > 1 && typed.All(char.IsUpper) ? option.ToUpperInvariant() : char.ToUpperInvariant(option[0]) + option[1..];
    }
}
