using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace TelaPortatil;

/// <summary>
/// Always-on execution log, one file per day in %LOCALAPPDATA%\TelaPortatil\logs, kept for <see cref="KeepDays"/> days,
/// so past runs can be checked after the fact. Writing never blocks the caller: entries are queued and a timer appends
/// them once a second. Records what the app did (screens, window moves, switcher sessions, errors) and never window
/// titles or typed text. <see cref="InputTrace"/> stays the opt-in, high-volume input trace.
/// </summary>
internal static class AppLog
{
    internal const int KeepDays = 14;
    internal const long MaxBytesPerDay = 8L * 1024 * 1024;
    private const int MaxQueued = 5000;

    private static readonly ConcurrentQueue<string> entries = new();
    private static readonly object flushSync = new();
    private static readonly object timerSync = new();
    private static Timer? timer;
    private static string? folder;
    private static string? fullDay;
    private static int dropped;
    private static int flushScheduled;

    internal static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelaPortatil", "logs");

    internal static string? Folder => Volatile.Read(ref folder);
    internal static bool Enabled => Folder != null;

    internal static void Start(string? directory = null)
    {
        lock (flushSync)
        {
            if (folder != null) return;
            string target = directory ?? DefaultFolder;
            try
            {
                Directory.CreateDirectory(target);
                DeleteOld(target, DateTime.Now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            Volatile.Write(ref folder, target);
            lock (timerSync)
            {
                Volatile.Write(ref flushScheduled, 0);
                timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    internal static void Write(string message)
    {
        InputTrace.Write(message);
        if (!Enabled) return;
        if (entries.Count >= MaxQueued) { Interlocked.Increment(ref dropped); return; }
        entries.Enqueue(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
            $" [{Environment.ProcessId}:{Environment.CurrentManagedThreadId}] " + message);
        if (Interlocked.CompareExchange(ref flushScheduled, 1, 0) == 0)
        {
            lock (timerSync)
            {
                if (timer != null && Enabled) timer.Change(1000, Timeout.Infinite);
                else Volatile.Write(ref flushScheduled, 0);
            }
        }
    }

    internal static void Error(string context, Exception ex) =>
        Write($"ERRO {context}: {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");

    internal static string Describe(PixelRect r) => $"{r.X},{r.Y} {r.Width}x{r.Height}";

    internal static string Describe(DisplayInfo d) =>
        $"{d.Name} ({d.ShortDevice}) {d.Scale.ToString("0.##", CultureInfo.InvariantCulture)}x tela={Describe(d.Bounds)} útil={Describe(d.Work)}{(d.Primary ? " principal" : "")}";

    internal static void Displays(string reason, IReadOnlyList<DisplayInfo> displays)
    {
        if (!Enabled) return;
        Write($"telas ({reason}): {displays.Count}");
        foreach (var d in displays) Write("  " + Describe(d));
    }

    internal static void Flush()
    {
        lock (flushSync)
        {
            Volatile.Write(ref flushScheduled, 0);
            if (folder == null || entries.IsEmpty) return;
            DateTime now = DateTime.Now;
            string day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string file = Path.Combine(folder, day + ".log");
            try
            {
                long length = File.Exists(file) ? new FileInfo(file).Length : 0;
                if (length >= MaxBytesPerDay)
                {
                    while (entries.TryDequeue(out _)) { }
                    if (fullDay != day)
                    {
                        fullDay = day;
                        File.AppendAllText(file, $"{now:HH:mm:ss} limite diário de {MaxBytesPerDay / 1024 / 1024} MB atingido; o restante do dia não é gravado{Environment.NewLine}");
                    }
                    return;
                }
                using var writer = new StreamWriter(file, append: true);
                int lost = Interlocked.Exchange(ref dropped, 0);
                if (lost > 0) writer.WriteLine($"{lost} entrada(s) descartada(s): fila cheia");
                while (entries.TryDequeue(out var entry)) writer.WriteLine(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (!entries.IsEmpty && Interlocked.CompareExchange(ref flushScheduled, 1, 0) == 0)
            {
                lock (timerSync)
                {
                    if (timer != null && folder != null) timer.Change(1000, Timeout.Infinite);
                    else Volatile.Write(ref flushScheduled, 0);
                }
            }
        }
    }

    internal static void Stop()
    {
        lock (timerSync)
        {
            timer?.Dispose(); timer = null;
            Volatile.Write(ref flushScheduled, 0);
        }
        Flush();
        lock (flushSync)
        {
            Volatile.Write(ref folder, null);
        }
    }

    internal static void DeleteOld(string directory, DateTime now)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.log").ToArray())
        {
            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) continue;
            if ((now.Date - date).TotalDays >= KeepDays)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
