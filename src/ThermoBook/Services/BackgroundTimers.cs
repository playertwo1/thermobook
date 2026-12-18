using System.Diagnostics;

namespace ThermoBook.Services;

/// <summary>Política de ativação e guarda de reentrância dos timers em segundo plano do <see cref="TrayApp"/>.</summary>
internal static class BackgroundTimers
{
    public const int ProcessPollPeriodMs = 5000;
    public const int ShutdownDrainTimeoutMs = 1000;

    public static bool ShouldPollProcesses(Settings settings, SystemActivityMode activityMode = SystemActivityMode.Active) =>
        activityMode != SystemActivityMode.Suspended
        && settings.Auto is { Enabled: true, Programs.Count: > 0 };

    /// <summary>Calcula (dueTime, period) para um <see cref="System.Threading.Timer"/>; pausado usa <see cref="Timeout.Infinite"/>.</summary>
    public static (int DueTime, int Period) Schedule(bool enabled, int dueTimeWhenEnabled, int periodWhenEnabled) =>
        enabled ? (dueTimeWhenEnabled, periodWhenEnabled) : (Timeout.Infinite, Timeout.Infinite);

    /// <summary>Calcula o atraso em ms para um timer de disparo único até <paramref name="untilUtc"/>; null retorna <see cref="Timeout.Infinite"/>.</summary>
    public static int ExpiryDueTimeMs(DateTime? untilUtc, DateTime nowUtc)
    {
        var remaining = BackgroundMode.Remaining(untilUtc, nowUtc);
        if (remaining is not { } rem) return Timeout.Infinite;
        if (rem <= TimeSpan.Zero) return 0;
        double ms = Math.Ceiling(rem.TotalMilliseconds);
        return ms >= int.MaxValue ? int.MaxValue : (int)ms;
    }

    /// <summary>Aplica pausa ou retomada no timer somente quando o estado muda.</summary>
    public static bool Apply(System.Threading.Timer timer, ref bool active, bool enabled, int dueTimeWhenEnabled, int periodWhenEnabled)
    {
        if (enabled == active) return false;
        active = enabled;
        var (due, period) = Schedule(enabled, dueTimeWhenEnabled, periodWhenEnabled);
        timer.Change(due, period);
        return true;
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

/// <summary>
/// Agenda verificações periódicas do timer da interface por tempo decorrido (em vez de contagem de ticks),
/// permitindo alternar o intervalo entre 1000 ms (visível) e 2000 ms (oculto) sem alterar a cadência.
/// </summary>
internal sealed class UiTickScheduler(long initialTickMs)
{
    public const int PowerRefreshIntervalMs = 5000;
    public const int FullscreenCheckIntervalMs = 2000;

    private long _lastPowerRefreshMs = initialTickMs;
    private long _lastFullscreenCheckMs = initialTickMs;

    public bool ShouldRefreshPower(bool isAnyUiVisible, long nowMs)
    {
        if (!isAnyUiVisible) return false;
        if (nowMs - _lastPowerRefreshMs < PowerRefreshIntervalMs) return false;
        _lastPowerRefreshMs = nowMs;
        return true;
    }

    public void MarkPowerRefreshed(long nowMs) => _lastPowerRefreshMs = nowMs;

    public bool ShouldCheckFullscreen(bool showPill, long nowMs)
    {
        if (!showPill) return false;
        if (nowMs - _lastFullscreenCheckMs < FullscreenCheckIntervalMs) return false;
        _lastFullscreenCheckMs = nowMs;
        return true;
    }

    public void MarkFullscreenChecked(long nowMs) => _lastFullscreenCheckMs = nowMs;
}
