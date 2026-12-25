using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TelaPortatil;

internal static class ObservationChecks
{
    [DllImport("user32.dll")] private static extern uint GetRegisteredRawInputDevices(
        [Out] TouchNative.Registration[]? devices, ref uint count, uint size);
    private static bool HasTouchRegistration()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<TouchNative.Registration>();
        if (GetRegisteredRawInputDevices(null, ref count, size) == uint.MaxValue) throw new Exception("Falha ao ler registros Raw Input");
        if (count == 0) return false;
        var registrations = new TouchNative.Registration[count];
        if (GetRegisteredRawInputDevices(registrations, ref count, size) == uint.MaxValue) throw new Exception("Falha ao ler registros Raw Input");
        return registrations.Any(r => r.Page == 0x0D && r.Usage == 0x04);
    }
    private sealed class FocusSubscription(Action removed) : IDisposable
    {
        public void Dispose() => removed();
    }
    private sealed class Backend : IPreviewBackend
    {
        internal int Reads, Clears, Disposals;
        internal Action Changed = null!;
        internal readonly ManualResetEventSlim Entered = new();
        internal readonly ManualResetEventSlim Release = new(true);
        public FieldPreview Read()
        {
            Interlocked.Increment(ref Reads); Entered.Set(); Release.Wait();
            return new(PreviewState.Text, "texto de teste");
        }
        public void Clear() => Interlocked.Increment(ref Clears);
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    internal static void Run(Action<string, bool> check)
    {
        const ulong touch = 0xFF515780;
        check("roda vertical e horizontal não enfileiram trabalho", !MouseObserver.Relevant(0x020A, touch) && !MouseObserver.Relevant(0x020E, touch));
        check("movimento de mouse físico não enfileira trabalho", !MouseObserver.Relevant(0x0200, 0));
        check("movimento promovido preserva classificação de arrasto", MouseObserver.Relevant(0x0200, touch));
        var gesture = new PromotedTouchGesture();
        PointerObservation Event(int message, int x, int y, long time, ulong origin = touch) => new(message, x, y, origin, time);
        gesture.Observe(Event(0x0201, 10, 10, 1000));
        check("toque legado simples abre na soltura", gesture.Observe(Event(0x0202, 12, 12, 1100)) == (12, 12));
        check("soltura legada repetida não duplica toque", gesture.Observe(Event(0x0202, 12, 12, 1110)) == null);
        gesture.Observe(Event(0x0201, 10, 10, 2000));
        gesture.Observe(Event(0x0200, 10, 60, 2020));
        check("arrasto legado que retorna não abre", gesture.Observe(Event(0x0202, 10, 10, 2100)) == null);
        gesture.Observe(Event(0x0201, 10, 10, 3000));
        check("soltura legada distante sem move não abre", gesture.Observe(Event(0x0202, 10, 60, 3100)) == null);
        gesture.Observe(Event(0x0201, 10, 10, 4000));
        check("toque legado longo não abre", gesture.Observe(Event(0x0202, 10, 10, 5101)) == null);
        gesture.Observe(Event(0x0201, 10, 10, 6000));
        gesture.Observe(Event(0x0201, 10, 10, 6020, 0));
        check("mouse físico cancela toque legado", gesture.Observe(Event(0x0202, 10, 10, 6100)) == null);
        gesture.Observe(Event(0x0201, 10, 10, 7000)); gesture.Clear();
        check("desativar invalida gesto legado", gesture.Observe(Event(0x0202, 10, 10, 7100)) == null);

        var dispatcher = Dispatcher.CurrentDispatcher;
        using (var observer = new MouseObserver(dispatcher, _ => throw new Exception("Entrada inesperada no teste")))
        {
            check("hook instalado em thread dedicada", observer.Installed && observer.ThreadId != Environment.CurrentManagedThreadId);
            // Deliberately do not pump this UI dispatcher: the input pump must still respond.
            check("thread de entrada progride sem bombear a interface", observer.ProbeAsync().Wait(1000));
            observer.Dispose(); observer.Dispose();
            check("dispose remove hook imediatamente", !observer.Installed);
        }
        using (var automatic = new AutoKeyboardService(dispatcher, (_, _) => { }, error => throw new Exception(error)))
        {
            check("automático criado desativado não instala observadores", !automatic.Observing);
            automatic.NotifyFocusChanged();
            check("automático desativado ignora foco", automatic.ScheduledInspections == 0);
            for (int i = 0; i < 3; i++)
            {
                automatic.SetEnabled(true);
                check("ativar instala observadores ciclo " + i, automatic.Observing);
                check("Windows confirma registro Raw Input ciclo " + i, HasTouchRegistration());
                automatic.NotifyFocusChanged();
                check("foco sem toque com teclado oculto não consulta UIA ciclo " + i, automatic.ScheduledInspections == 0);
                automatic.SetEnabled(false);
                check("desativar libera observadores ciclo " + i, !automatic.Observing);
                check("Windows confirma remoção de Raw Input ciclo " + i, !HasTouchRegistration());
            }
            automatic.Dispose(); automatic.SetEnabled(true);
            check("serviço descartado não reinstala observadores", !automatic.Observing);
        }

        var backend = new Backend();
        int subscriptions = 0, updates = 0;
        Action focusChanged = null!;
        using var preview = new TextPreviewService(dispatcher, _ => updates++, changed =>
        { backend.Changed = changed; return backend; }, changed =>
        {
            focusChanged = changed; subscriptions++;
            return new FocusSubscription(() => subscriptions--);
        });
        Thread.Sleep(150);
        check("prévia oculta não lê nem observa foco", backend.Reads == 0 && subscriptions == 0);
        preview.SetEnabled(true);
        Wait(() => backend.Reads == 1);
        Pump();
        check("mostrar prévia lê uma vez e observa foco", backend.Reads == 1 && subscriptions == 1);
        Thread.Sleep(650); Pump();
        check("prévia ociosa não consulta a cada 200 ms", backend.Reads == 1 && updates == 1);
        for (int i = 0; i < 50; i++) preview.Refresh();
        Wait(() => backend.Reads >= 2);
        Thread.Sleep(150);
        check("rajada de teclas é agrupada em uma leitura", backend.Reads == 2);
        backend.Changed(); Wait(() => backend.Reads == 3);
        check("alteração externa do campo atualiza prévia", backend.Reads == 3);
        focusChanged(); Wait(() => backend.Reads == 4);
        check("mudança de foco reconcilia assinatura e prévia", backend.Clears >= 2);

        backend.Entered.Reset(); backend.Release.Reset(); preview.Refresh();
        check("provedor lento entrou em leitura", backend.Entered.Wait(2000));
        var elapsed = Stopwatch.StartNew(); preview.SetEnabled(false);
        check("ocultar não espera provedor lento e remove foco", elapsed.ElapsedMilliseconds < 500 && subscriptions == 0);
        Pump(); int before = updates, clears = backend.Clears;
        backend.Release.Set(); Wait(() => backend.Clears > clears); Pump();
        check("resposta atrasada após ocultar é descartada", updates == before);
        int reads = backend.Reads;
        preview.Refresh(); backend.Changed(); focusChanged();
        Thread.Sleep(200);
        check("eventos atrasados com prévia oculta não consultam", backend.Reads == reads);
        preview.SetEnabled(true); Wait(() => backend.Reads > reads);
        check("reabrir prévia restaura observação uma vez", subscriptions == 1);
        preview.Dispose(); preview.Dispose();
        Wait(() => backend.Disposals == 1); Pump();
        check("dispose libera backend e foco", subscriptions == 0 && backend.Disposals == 1);
    }
    private static void Wait(Func<bool> ready)
    {
        if (!SpinWait.SpinUntil(ready, 3000)) throw new Exception("Tempo esgotado aguardando worker de prévia");
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }
}
