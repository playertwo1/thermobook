namespace ThermoBook.Services;

/// <summary>Direção da comparação de limite para alertas de métricas.</summary>
internal enum ThresholdDirection
{
    /// <summary>Dispara quando o valor fica acima do limite (ex.: temperatura de CPU/GPU, uso de RAM).</summary>
    Above,
    /// <summary>Dispara quando o valor fica igual ou abaixo do limite (ex.: bateria baixa).</summary>
    Below,
}

/// <summary>Limites ativos por métrica usados para coloração de aviso na bandeja, pílula, flyout e monitor.</summary>
internal readonly record struct MetricThresholds(
    double CpuAlertCelsius = SettingsStore.DefaultAlertCelsius,
    double? GpuAlertCelsius = null,
    int? RamAlertPercent = null,
    int? LowBatteryAlertPercent = null)
{
    public MetricThresholds() : this(SettingsStore.DefaultAlertCelsius) { }

    public static MetricThresholds Default { get; } = new(SettingsStore.DefaultAlertCelsius);

    public static MetricThresholds From(Settings settings) => new(
        double.IsFinite(settings.AlertCelsius) ? settings.AlertCelsius : SettingsStore.DefaultAlertCelsius,
        settings.GpuAlertCelsius is { } g && double.IsFinite(g) ? g : null,
        settings.RamAlertPercent,
        settings.LowBatteryAlertPercent);
}

/// <summary>
/// Avisa uma vez quando uma métrica viola o limite configurado por um tempo seguido.
/// Só rearma após cruzar a margem de histerese (padrão: 5 unidades), para não repetir o aviso a cada oscilação.
/// </summary>
internal sealed class TempAlert(
    double limit,
    TimeSpan duration,
    double hysteresis = 5,
    ThresholdDirection direction = ThresholdDirection.Above)
{
    private DateTime? _since;
    private bool _fired;

    /// <summary>Avisou e ainda não voltou além da margem de histerese (no alerta de CPU, o modo automático segura o Frio enquanto isso).</summary>
    public bool Active => _fired;

    /// <returns>true no momento em que o aviso deve ser mostrado.</returns>
    public bool Check(double value, DateTime now, bool suppressed = false)
    {
        if (!double.IsFinite(value))
        {
            _since = null;
            return false;
        }

        if (suppressed)
        {
            _since = null;
            if (IsRearmed(value)) _fired = false;
            return false;
        }

        bool breached = direction == ThresholdDirection.Above
            ? value > limit
            : value <= limit;

        if (!breached)
        {
            _since = null;
            if (IsRearmed(value)) _fired = false;
            return false;
        }

        _since ??= now;
        if (_fired || now - _since < duration) return false;
        return _fired = true;
    }

    private bool IsRearmed(double value) => direction == ThresholdDirection.Above
        ? value < limit - hysteresis
        : value > limit + hysteresis;
}
