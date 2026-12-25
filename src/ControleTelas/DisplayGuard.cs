using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ControleTelas;

// A separate process restores the layout if the UI stops responding or exits.
internal sealed class DisplayGuard : IDisposable
{
    internal const int TimeoutSeconds = 30;
    private readonly string file;
    private readonly EventWaitHandle ready, keep, revert, done, applied;
    private readonly Mutex gate;
    private readonly string name;
    private Process? process;
    private bool released;

    internal DisplayGuard(DisplaySnapshot original)
    {
        name = @"Local\ControleTelas." + Guid.NewGuid().ToString("N");
        ready = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".ready");
        keep = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".keep");
        revert = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".revert");
        done = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".done");
        applied = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".applied");
        gate = new Mutex(false, name + ".gate");
        file = Path.Combine(SnapshotStore.DataDirectory, "pending-" + Guid.NewGuid().ToString("N") + ".json");
        SnapshotStore.Save(file, original);
        try
        {
            var info = Program.SelfStart();
            foreach (var arg in new[] { "--watchdog", file, name }) info.ArgumentList.Add(arg);
            process = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível iniciar a reversão automática.");
            if (!ready.WaitOne(TimeSpan.FromSeconds(5)))
                throw new InvalidOperationException("A reversão automática não respondeu. Nenhuma alteração foi iniciada.");
        }
        catch { keep.Set(); Dispose(); throw; }
    }

    internal bool Confirm()
    {
        Lock(gate);
        try
        {
            if (done.WaitOne(0)) return false;
            keep.Set();
            released = true;
            return true;
        }
        finally { gate.ReleaseMutex(); }
    }

    internal void BeginConfirmation() => applied.Set();

    internal async Task RevertAsync()
    {
        revert.Set();
        var finished = await Task.Run(() => done.WaitOne(TimeSpan.FromSeconds(20)));
        released = true;
        if (!finished) throw new InvalidOperationException("A restauração ainda está em andamento. Aguarde antes de alterar as telas novamente.");
        if (File.Exists(file + ".error")) throw new InvalidOperationException(File.ReadAllText(file + ".error"));
    }

    private static void Lock(Mutex mutex)
    {
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { /* Acquired after the UI exited. */ }
    }

    internal static int Run(string[] args)
    {
        var snapshotFile = args[1];
        var prefix = args[2];
        try
        {
            using var ready = EventWaitHandle.OpenExisting(prefix + ".ready");
            using var keep = EventWaitHandle.OpenExisting(prefix + ".keep");
            using var revert = EventWaitHandle.OpenExisting(prefix + ".revert");
            using var done = EventWaitHandle.OpenExisting(prefix + ".done");
            using var applied = EventWaitHandle.OpenExisting(prefix + ".applied");
            using var gate = Mutex.OpenExisting(prefix + ".gate");
            var snapshot = SnapshotStore.Load(snapshotFile);
            ready.Set();
            // Protect the driver call, then give the confirmation its own full
            // window even if switching HDR or resolution took several seconds.
            if (WaitHandle.WaitAny([keep, revert, applied], TimeSpan.FromSeconds(TimeoutSeconds)) == 2)
                WaitHandle.WaitAny([keep, revert], TimeSpan.FromSeconds(TimeoutSeconds));
            Lock(gate);
            try
            {
                if (!keep.WaitOne(0))
                {
                    try { DisplayService.Restore(snapshot); }
                    catch (Exception ex) { File.WriteAllText(snapshotFile + ".error", ex.Message); }
                }
                done.Set();
            }
            finally { gate.ReleaseMutex(); }
            // Keep the pending snapshot when rollback failed, for manual recovery.
            if (!File.Exists(snapshotFile + ".error")) File.Delete(snapshotFile);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(snapshotFile + ".error", ex.ToString());
            return 1;
        }
    }

    public void Dispose()
    {
        if (!released) revert.Set();
        process?.Dispose();
        ready.Dispose(); keep.Dispose(); revert.Dispose(); done.Dispose(); applied.Dispose(); gate.Dispose();
    }
}
