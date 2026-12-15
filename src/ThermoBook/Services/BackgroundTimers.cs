using System.Diagnostics;

namespace ThermoBook.Services;

/// <summary>Política de ativação e guarda de reentrância dos timers em segundo plano do <see cref="TrayApp"/>.</summary>
internal static class BackgroundTimers
{
    public const int ProcessPollPeriodMs = 5000;
    public const int HistoryRecordPeriodMs = 1000;
    public const int ShutdownDrainTimeoutMs = 1000;

    public static bool ShouldPollProcesses(Settings settings) =>
        settings.Auto is { Enabled: true, Programs.Count: > 0 };

    public static bool ShouldRecordHistory(Settings settings) => settings.History;

    /// <summary>Calcula (dueTime, period) para um <see cref="System.Threading.Timer"/>; pausado usa <see cref="Timeout.Infinite"/>.</summary>
    public static (int DueTime, int Period) Schedule(bool enabled, int dueTimeWhenEnabled, int periodWhenEnabled) =>
        enabled ? (dueTimeWhenEnabled, periodWhenEnabled) : (Timeout.Infinite, Timeout.Infinite);

    /// <summary>Aplica pausa ou retomada no timer somente quando o estado muda.</summary>
    public static bool Apply(System.Threading.Timer timer, ref bool active, bool enabled, int dueTimeWhenEnabled, int periodWhenEnabled)
    {
        if (enabled == active) return false;
        active = enabled;
        var (due, period) = Schedule(enabled, dueTimeWhenEnabled, periodWhenEnabled);
        timer.Change(due, period);
        return true;
    }

    /// <summary>Executa <paramref name="action"/> se nenhuma execução anterior estiver em andamento; chamadas sobrepostas são descartadas.</summary>
    public static bool TryRunExclusive(ref int busy, Action action)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
        try
        {
            action();
            return true;
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }

    /// <summary>
    /// Encerra timers e <see cref="RegisteredWaitHandle"/>s em paralelo e aguarda o término dos callbacks ativos
    /// dentro de um orçamento total limitado (compatível com thread STA do WinForms).
    /// </summary>
    public static bool DrainAll(
        IEnumerable<System.Threading.Timer?> timers,
        IEnumerable<RegisteredWaitHandle?> waitHandles,
        int totalTimeoutMs = ShutdownDrainTimeoutMs)
    {
        var pending = new List<ManualResetEvent>();

        foreach (var timer in timers)
        {
            if (timer is null) continue;
            var done = new ManualResetEvent(false);
            if (timer.Dispose(done)) pending.Add(done);
            else done.Dispose();
        }

        foreach (var handle in waitHandles)
        {
            if (handle is null) continue;
            var done = new ManualResetEvent(false);
            if (handle.Unregister(done)) pending.Add(done);
            else done.Dispose();
        }

        var sw = Stopwatch.StartNew();
        bool allDrained = true;
        foreach (var done in pending)
        {
            int remaining = (int)Math.Max(0, totalTimeoutMs - sw.ElapsedMilliseconds);
            if (done.WaitOne(remaining))
            {
                done.Dispose();
            }
            else
            {
                // Se o callback ainda roda após o limite, não descartamos o evento para evitar ObjectDisposedException na thread pool.
                allDrained = false;
            }
        }

        return allDrained;
    }
}
