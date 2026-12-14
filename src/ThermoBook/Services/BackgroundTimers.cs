namespace ThermoBook.Services;

/// <summary>Política de ativação e guarda de reentrância dos timers em segundo plano do <see cref="TrayApp"/>.</summary>
internal static class BackgroundTimers
{
    public const int ProcessPollPeriodMs = 5000;
    public const int HistoryRecordPeriodMs = 1000;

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
}
