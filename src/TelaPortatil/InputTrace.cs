using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace TelaPortatil;

internal static class InputTrace
{
    private static readonly ConcurrentQueue<string> entries = new();
    private static Timer? timer;
    private static string? path;
    private static readonly object sync = new();
    private static long started;
    private static int written;
    internal static bool Enabled => Volatile.Read(ref path) != null &&
        Environment.TickCount64 - Interlocked.Read(ref started) < 600000 && Volatile.Read(ref written) < 12000;
    internal static void Start()
    {
        path = Path.Combine(AppContext.BaseDirectory, "input-diagnostics.log");
        started = Environment.TickCount64; written = 0;
        try { File.WriteAllText(path, "Input diagnostics (no text contents)\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { path = null; return; }
        timer = new Timer(_ => Flush(), null, 1000, 1000);
    }
    internal static void Write(string message)
    {
        if (!Enabled) return;
        // Never wait for the file writer on the UI/input path. Diagnostics are
        // best effort; collection is bounded even during a slow disk write.
        if (Interlocked.Increment(ref written) <= 12000 && entries.Count < 1000)
            entries.Enqueue(Environment.TickCount64 + " " + message);
    }
    // The compiler skips interpolation arguments entirely while tracing is off.
    internal static void Write(ref TraceMessage message)
    {
        if (message.Active) Write(message.GetText());
    }

    [InterpolatedStringHandler]
    internal ref struct TraceMessage
    {
        private DefaultInterpolatedStringHandler builder;
        internal bool Active { get; }
        public TraceMessage(int literalLength, int formattedCount, out bool shouldAppend)
        {
            Active = shouldAppend = Enabled;
            builder = Active ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
        }
        public void AppendLiteral(string text) => builder.AppendLiteral(text);
        public void AppendFormatted<T>(T value) => builder.AppendFormatted(value);
        internal string GetText() => builder.ToStringAndClear();
    }
    private static void Flush()
    {
        lock (sync)
        {
            if (path == null) return;
            if (!Enabled) { timer?.Dispose(); timer = null; }
            if (entries.IsEmpty) return;
            try
            {
                using var writer = new StreamWriter(path, true);
                while (entries.TryDequeue(out var entry)) writer.WriteLine(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    internal static void Stop()
    {
        lock (sync)
        {
            timer?.Dispose(); timer = null;
            Flush(); path = null;
        }
    }
}
