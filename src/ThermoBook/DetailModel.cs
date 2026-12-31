using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Um indicador dos detalhes: ícone, nome, barra de uso e um complemento curto. <paramref name="Percent"/> null mostra "–".</summary>
internal sealed record DetailRow(PillMetric Metric, string Name, int? Percent, string Extra, Color Color, bool Warning);

/// <summary>Linha "rótulo: valor" do fim dos detalhes.</summary>
internal sealed record DetailInfo(string Label, string Value, Color? Color = null);

/// <summary>Conteúdo visual dos detalhes da pílula. O mesmo texto continua em <see cref="FlyoutText.Lines"/> para o leitor de tela.</summary>
internal sealed record DetailModel(
    string Temp, Color TempColor, string Heat, string Zones,
    string Mode, Color ModeColor,
    IReadOnlyList<DetailRow> Rows, IReadOnlyList<DetailInfo> Infos)
{
    public static DetailModel From(Snapshot s, PowerMode? mode, bool background, string backgroundText, bool auto = false,
        TopApps? top = null, string? sensorError = null, bool clamshell = false,
        AutoModeState autoState = AutoModeState.Disabled, string? autoReason = null, MetricThresholds? thresholds = null)
    {
        var th = thresholds ?? MetricThresholds.Default;
        var st = PillState.From(s);

        DetailRow Row(PillMetric metric, int? percent, string extra)
        {
            Color color = PillForm.ColorFor(metric, st, th);
            return new(metric, PillMetrics.DisplayName(metric), percent, extra, color, color == Theme.TempWarm || color == Theme.TempHot);
        }

        string video = $"vídeo {FlyoutText.Pct(s.GpuVideo)}";
        var rows = new List<DetailRow>
        {
            Row(PillMetric.Cpu, st.Cpu, $"{s.CpuGHz:0.00} GHz{(s.InTurbo ? " turbo" : "")}"),
            Row(PillMetric.Gpu, st.Gpu, st.GpuTemp is { } gt ? $"{gt} °C · {video}" : video),
            Row(PillMetric.Ram, st.Ram, st.Ram is null ? "" : Usage(s.RamUsed, s.RamTotal)),
            Row(PillMetric.Disk, st.Disk, DiskExtra(s.DiskRead, s.DiskWrite, s.CFree)),
        };
        if (s.Battery is { HasBattery: true } bat)
        {
            string power = bat.PowerWatts is { } w && double.IsFinite(w) ? BatteryFormatter.FormatWatts(w) : bat.Plugged ? "na tomada" : "na bateria";
            rows.Add(Row(PillMetric.Battery, st.Battery, power));
        }

        var infos = new List<DetailInfo>();
        if (s.Network is { } net) // null = ainda não lida
            infos.Add(new("Rede", NetworkFormatter.FormatFlyoutLine(net)["Rede: ".Length..]));
        string suffix = AutoMode.FormatSuffix(autoState, auto, autoReason, "", "Auto (pausado)");
        if (suffix.Length > 0) infos.Add(new("Modo", $"{mode?.Name ?? "Personalizado"} · {suffix}"));
        foreach (var line in FlyoutText.AppLines(top))
        {
            int cut = line.Text.IndexOf(':', StringComparison.Ordinal);
            infos.Add(new(line.Text[..cut], line.Text[(cut + 1)..].Trim()));
        }
        infos.Add(new("2º plano", background ? backgroundText : "desligado"));
        if (clamshell) infos.Add(new("Tampa", "fechada: ativa (automático)"));
        if (!string.IsNullOrWhiteSpace(sensorError)) infos.Add(new("Sensores", $"erro na leitura ({sensorError.Trim()})", Theme.TempWarm));

        bool hasTemp = s.TempMax is { } max && double.IsFinite(max);
        return new DetailModel(
            hasTemp ? $"{s.TempMax:0}°" : "–",
            hasTemp ? TrayIconRenderer.TempColor(s.TempMax!.Value, th.CpuAlertCelsius) : Theme.Muted,
            hasTemp ? Capitalize(FlyoutText.Heat(s.TempMax!.Value, th.CpuAlertCelsius)) : "Temperatura indisponível",
            s.Temps.Length > 1 ? string.Join(" · ", s.Temps.Select((t, i) => $"Zona {i + 1}: {t:0}°")) : "",
            mode?.Name ?? "Personalizado", PillForm.ModeColor(mode), rows, infos);
    }

    /// <summary>"9,1 de 14,9 GB": a unidade só aparece uma vez quando é a mesma nos dois lados.</summary>
    internal static string Usage(double used, double total)
    {
        string a = MainForm.Bytes(used), b = MainForm.Bytes(total);
        int cut = a.LastIndexOf(' ');
        return cut > 0 && b.EndsWith(a[cut..], StringComparison.Ordinal) ? $"{a[..cut]} de {b}" : $"{a} de {b}";
    }

    /// <summary>Complemento da linha de Disco: taxa combinada de leitura/gravação e/ou espaço livre em C:.</summary>
    internal static string DiskExtra(double diskRead, double diskWrite, double cFree)
    {
        bool hasRead = double.IsFinite(diskRead) && diskRead >= 0;
        bool hasWrite = double.IsFinite(diskWrite) && diskWrite >= 0;
        double totalRate = (hasRead ? diskRead : 0) + (hasWrite ? diskWrite : 0);
        bool hasRate = (hasRead || hasWrite) && totalRate >= 1024;
        bool hasFree = double.IsFinite(cFree) && cFree > 0;

        if (hasRate && hasFree) return $"{FlyoutText.Rate(totalRate)} · {FormatCompactSpace(cFree)}";
        if (hasRate) return FlyoutText.Rate(totalRate);
        if (hasFree) return $"{FormatCompactSpace(cFree)} livres";
        return "";
    }

    private static string FormatCompactSpace(double bytes) => bytes switch
    {
        >= 1024d * 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024 * 1024):0.#} TB",
        >= 10d * 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0} GB",
        >= 1024d * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
        >= 1024d * 1024 => $"{bytes / (1024d * 1024):0} MB",
        _ => $"{Math.Max(1, Math.Round(bytes / 1024d)):0} KB",
    };

    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
