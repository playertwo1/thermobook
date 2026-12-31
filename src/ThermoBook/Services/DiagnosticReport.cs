using System.Globalization;
using System.Text;

namespace ThermoBook.Services;

/// <summary>Um parâmetro do plano de energia que divergiu do valor esperado pelo modo comparado.</summary>
internal sealed record PowerDriftItem(
    string Name,
    string Actual,
    string Expected,
    bool IsOverlay = false);

/// <summary>Resumo compacto do alinhamento do plano de energia ativo com o modo comparado.</summary>
internal sealed record PowerAlignmentSummary(
    bool HasComparison,
    bool IsAligned,
    int DiffCount,
    string? ModeName,
    string Text,
    IReadOnlyList<PowerDriftItem>? DriftItems = null,
    bool CanReapply = false,
    string? ReapplyNote = null);

/// <summary>Dados coletados para montar o relatório de diagnóstico (CLI e aba Configurações).</summary>
internal sealed record DiagnosticData(
    string AppVersion,
    Snapshot? Snapshot,
    double? GpuTemp,
    string? SensorError,
    uint Turbo,
    uint Limit,
    PowerMode? CurrentMode,
    PowerMode? ComparedMode,
    IReadOnlyList<DiagRow>? PowerRows,
    Guid? Overlay,
    IReadOnlyList<string>? RecentLogs = null);

/// <summary>Construtor compartilhado do relatório de diagnóstico usado por <c>--diagnostico</c> e pela aba Configurações.</summary>
internal static class DiagnosticReport
{
    /// <summary>Resume o alinhamento entre as linhas de <see cref="PowerDiagnostics.Rows"/> e o overlay atual.</summary>
    public static PowerAlignmentSummary SummarizeAlignment(
        PowerMode? comparedMode,
        IReadOnlyList<DiagRow>? rows,
        Guid? overlay)
    {
        if (comparedMode is null || rows is null)
        {
            return new PowerAlignmentSummary(
                HasComparison: false,
                IsAligned: false,
                DiffCount: 0,
                ModeName: null,
                Text: "Plano personalizado sem modo salvo para comparar.",
                DriftItems: [],
                CanReapply: false);
        }

        var driftItems = new List<PowerDriftItem>();
        foreach (var row in rows)
        {
            if (row.Ok == false)
            {
                string actual = row.Actual is { } a ? $"{a.Ac}/{a.Dc}" : "-";
                string expected = $"{row.Expected.Ac}/{row.Expected.Dc}";
                driftItems.Add(new PowerDriftItem(row.Name, actual, expected, IsOverlay: false));
            }
        }

        if (overlay is { } activeOverlay && activeOverlay != comparedMode.Overlay)
        {
            driftItems.Add(new PowerDriftItem(
                "Overlay",
                PowerDiagnostics.OverlayName(activeOverlay),
                PowerDiagnostics.OverlayName(comparedMode.Overlay),
                IsOverlay: true));
        }

        int diffs = driftItems.Count;
        if (diffs == 0)
        {
            return new PowerAlignmentSummary(
                HasComparison: true,
                IsAligned: true,
                DiffCount: 0,
                ModeName: comparedMode.Name,
                Text: $"Plano de energia alinhado com o modo {comparedMode.Name}.",
                DriftItems: [],
                CanReapply: false);
        }

        bool canReapply = true;
        string? reapplyNote = null;
        if (comparedMode.IsCustom)
        {
            bool hasWritableDrift = driftItems.Any(item =>
                !item.IsOverlay
                && (string.Equals(item.Name, "Turbo Boost", StringComparison.Ordinal)
                    || string.Equals(item.Name, "CPU máxima (%)", StringComparison.Ordinal)));
            canReapply = hasWritableDrift;
            if (!hasWritableDrift)
            {
                reapplyNote = "Perfis personalizados gravam apenas Turbo Boost e CPU máxima; os demais parâmetros seguem o plano base do Windows.";
            }
            else if (driftItems.Any(item =>
                item.IsOverlay
                || (!string.Equals(item.Name, "Turbo Boost", StringComparison.Ordinal)
                    && !string.Equals(item.Name, "CPU máxima (%)", StringComparison.Ordinal))))
            {
                reapplyNote = "Perfis personalizados reaplicam apenas Turbo Boost e CPU máxima.";
            }
        }

        string text = diffs == 1
            ? $"1 divergência no plano de energia em relação ao modo {comparedMode.Name}."
            : string.Create(CultureInfo.InvariantCulture, $"{diffs} divergências no plano de energia em relação ao modo {comparedMode.Name}.");

        return new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: false,
            DiffCount: diffs,
            ModeName: comparedMode.Name,
            Text: text,
            DriftItems: driftItems,
            CanReapply: canReapply,
            ReapplyNote: reapplyNote);
    }

    /// <summary>Formata o relatório completo de sensores, tabela de energia e (opcionalmente) logs recentes.</summary>
    public static string Build(DiagnosticData data, bool includeLogs = false)
    {
        var sb = new StringBuilder();
        var culture = CultureInfo.CurrentCulture;
        string version = string.IsNullOrWhiteSpace(data.AppVersion) ? "0.0.0" : data.AppVersion.Trim();

        sb.AppendLine(culture, $"ThermoBook {version} - diagnostico");

        if (data.Snapshot is { } s)
        {
            double? gpuTemp = data.GpuTemp ?? s.GpuTemp;
            string tempsText = s.TempMax is { } tMax
                ? string.Create(culture, $"{string.Join(" / ", s.Temps)} C (max {tMax:N0} C)")
                : "indisponivel";
            string gpuMemText = double.IsFinite(s.GpuMem)
                ? string.Create(culture, $"{s.GpuMem / 1e9:N2} GB")
                : "sob demanda";
            string gpuTempText = gpuTemp is { } g
                ? string.Create(culture, $"{g:N0} C")
                : "indisponivel (sem NVIDIA)";
            string ramText = s.RamPercent is { } ramPct
                ? string.Create(culture, $"{FormatBytes(s.RamUsed, culture)} / {FormatBytes(s.RamTotal, culture)} ({ramPct:N0}%)")
                : "indisponivel";
            string diskText = double.IsFinite(s.DiskActive) && double.IsFinite(s.DiskRead) && double.IsFinite(s.DiskWrite)
                ? string.Create(culture, $"{s.DiskActive:N0}% | ler {s.DiskRead / 1e6:N1} MB/s | gravar {s.DiskWrite / 1e6:N1} MB/s | C: livre {s.CFree / 1e9:N0} GB")
                : string.Create(culture, $"sob demanda | C: livre {s.CFree / 1e9:N0} GB");
            string batteryText = s.Battery is { HasBattery: true } bat
                ? string.Create(culture, $"{(double.IsFinite(bat.Percent) ? string.Create(culture, $"{bat.Percent:N0}%") : "--")} | {BatteryFormatter.FormatMonitorDetail(bat)}")
                : "sem bateria";

            sb.AppendLine(culture, $"Temperaturas: {tempsText}");
            sb.AppendLine(culture, $"CPU: {s.CpuUse:N0}% | {s.CpuGHz:N2} GHz | {s.CpuPerf:N0}% da base{(s.InTurbo ? " (turbo)" : "")}");
            sb.AppendLine(culture, $"GPU: {s.Gpu:N0}% | 3D {s.Gpu3D:N0}% | video {s.GpuVideo:N0}% | mem {gpuMemText} | temperatura {gpuTempText}");
            sb.AppendLine(culture, $"RAM: {ramText}");
            sb.AppendLine(culture, $"Disco: {diskText}");
            sb.AppendLine(culture, $"Bateria: {batteryText}");
        }
        else
        {
            sb.AppendLine("Sensores: leitura ainda indisponivel.");
        }

        if (!string.IsNullOrWhiteSpace(data.SensorError))
            sb.AppendLine(culture, $"Ultimo erro de sensores: {data.SensorError.Trim()}");

        sb.AppendLine(culture, $"Energia: turbo {data.Turbo} ({PowerService.TurboNames.GetValueOrDefault(data.Turbo, "?")}), limite {data.Limit}% -> modo {data.CurrentMode?.Name ?? "Personalizado"}");
        sb.AppendLine();

        if (data.ComparedMode is null || data.PowerRows is null || data.Overlay is null)
        {
            sb.Append("Sem modo para comparar (plano personalizado e nenhum modo salvo).");
        }
        else
        {
            sb.Append(PowerDiagnostics.Format(data.ComparedMode, data.PowerRows, data.Overlay.Value));
        }

        if (includeLogs)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("Logs recentes (%AppData%\\ThermoBook\\log.txt):");
            if (data.RecentLogs is { Count: > 0 } logs)
            {
                for (int i = 0; i < logs.Count; i++)
                {
                    if (i > 0) sb.AppendLine();
                    sb.Append(logs[i]);
                }
            }
            else
            {
                sb.Append("Nenhum log registrado ainda.");
            }
        }

        return sb.ToString();
    }

    /// <summary>Grava o relatório de diagnóstico em UTF-8 usando gravação atômica.</summary>
    public static void WriteToFile(string path, string content) =>
        SettingsStore.WriteAtomic(path, content);

    private static string FormatBytes(double b, CultureInfo culture) => !double.IsFinite(b) ? "–" : b switch
    {
        >= 1 << 30 => string.Create(culture, $"{b / (1 << 30):N1} GB"),
        >= 1 << 20 => string.Create(culture, $"{b / (1 << 20):N1} MB"),
        _ => string.Create(culture, $"{b / 1024:N0} KB"),
    };
}
