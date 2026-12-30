using System.Globalization;
using System.Text;

namespace ThermoBook.Services;

/// <summary>
/// Construtor compartilhado de relatórios de diagnóstico (sensores, plano de energia e cauda do log)
/// usado tanto por <c>--diagnostico</c> na CLI quanto pela seção <c>Diagnóstico e logs</c> nas Configurações.
/// </summary>
internal static class DiagnosticReportBuilder
{
    internal const int DefaultLogTailLines = 80;

    /// <summary>Monta o relatório de linha de comando compatível com <c>ThermoBook.exe --diagnostico</c>.</summary>
    public static string BuildCliReport(
        Snapshot s,
        double? gpuTemp,
        uint turbo,
        uint limit,
        PowerMode? current,
        PowerMode? comparedMode,
        IReadOnlyList<DiagRow>? rows,
        Guid overlay,
        string appVersion)
    {
        var sb = new StringBuilder();
        var culture = CultureInfo.CurrentCulture;
        sb.AppendLine();
        sb.AppendLine(culture, $"ThermoBook {appVersion} - diagnostico");
        sb.AppendLine(culture, $"Temperaturas: {(s.TempMax is { } tMax ? $"{string.Join(" / ", s.Temps)} C (max {tMax:N0} C)" : "indisponivel")}");
        sb.AppendLine(culture, $"CPU: {s.CpuUse:N0}% | {s.CpuGHz:N2} GHz | {s.CpuPerf:N0}% da base{(s.InTurbo ? " (turbo)" : "")}");
        sb.AppendLine(culture, $"GPU: {s.Gpu:N0}% | 3D {s.Gpu3D:N0}% | video {s.GpuVideo:N0}% | mem {s.GpuMem / 1e9:N2} GB | temperatura {(gpuTemp is { } g ? $"{g:N0} C" : "indisponivel (sem NVIDIA)")}");
        sb.AppendLine(culture, $"RAM: {(s.RamPercent is { } ramPct ? $"{MainForm.Bytes(s.RamUsed)} / {MainForm.Bytes(s.RamTotal)} ({ramPct:N0}%)" : "indisponivel")}");
        sb.AppendLine(culture, $"Disco: {s.DiskActive:N0}% | ler {s.DiskRead / 1e6:N1} MB/s | gravar {s.DiskWrite / 1e6:N1} MB/s | C: livre {s.CFree / 1e9:N0} GB");
        sb.AppendLine(culture, $"Bateria: {(s.Battery is { HasBattery: true } bat ? $"{(double.IsFinite(bat.Percent) ? $"{bat.Percent:N0}%" : "--")} | {MainForm.BatteryText(bat)}" : "sem bateria")}");
        if (s.Network is { } net)
            sb.AppendLine(NetworkFormatter.FormatDiagnosticLine(net));
        sb.AppendLine(culture, $"Energia: turbo {turbo} ({PowerService.TurboNames.GetValueOrDefault(turbo, "?")}), limite {limit}% -> modo {current?.Name ?? "Personalizado"}");
        sb.AppendLine();
        if (comparedMode is null || rows is null)
            sb.Append("Sem modo para comparar (plano personalizado e nenhum modo salvo).");
        else
            sb.Append(PowerDiagnostics.Format(comparedMode, rows, overlay));
        return sb.ToString();
    }

    /// <summary>Monta o relatório completo em pt-BR para copiar ou exportar a partir da aba Configurações.</summary>
    public static string BuildSupportReport(
        Snapshot? s,
        double? gpuTemp,
        uint turbo,
        uint limit,
        PowerMode? current,
        PowerMode? comparedMode,
        IReadOnlyList<DiagRow>? rows,
        Guid overlay,
        string appVersion,
        IReadOnlyList<string>? recentLogLines = null,
        DateTime? generatedAt = null)
    {
        var sb = new StringBuilder();
        var culture = CultureInfo.CurrentCulture;
        DateTime at = generatedAt ?? DateTime.Now;
        sb.AppendLine(CultureInfo.InvariantCulture, $"ThermoBook {appVersion} — Relatório de diagnóstico ({at:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine(new string('-', 64));

        if (s is not null)
        {
            double? effectiveGpuTemp = gpuTemp ?? s.GpuTemp;
            sb.AppendLine(culture, $"Temperaturas: {(s.TempMax is { } tMax ? $"{string.Join(" / ", s.Temps)} °C (máx. {tMax:N0} °C)" : "indisponível")}");
            sb.AppendLine(culture, $"CPU: {s.CpuUse:N0}% | {s.CpuGHz:N2} GHz | {s.CpuPerf:N0}% da base{(s.InTurbo ? " (turbo)" : "")}");
            sb.AppendLine(culture, $"GPU: {s.Gpu:N0}% | 3D {s.Gpu3D:N0}% | vídeo {s.GpuVideo:N0}% | mem {s.GpuMem / 1e9:N2} GB | temperatura {(effectiveGpuTemp is { } g ? $"{g:N0} °C" : "indisponível (sem NVIDIA)")}");
            sb.AppendLine(culture, $"RAM: {(s.RamPercent is { } ramPct ? $"{MainForm.Bytes(s.RamUsed)} / {MainForm.Bytes(s.RamTotal)} ({ramPct:N0}%)" : "indisponível")}");
            sb.AppendLine(culture, $"Disco: {s.DiskActive:N0}% | ler {s.DiskRead / 1e6:N1} MB/s | gravar {s.DiskWrite / 1e6:N1} MB/s | C: livre {s.CFree / 1e9:N0} GB");
            sb.AppendLine(culture, $"Bateria: {(s.Battery is { HasBattery: true } bat ? $"{(double.IsFinite(bat.Percent) ? $"{bat.Percent:N0}%" : "--")} | {MainForm.BatteryText(bat)}" : "sem bateria")}");
            if (s.Network is { } net)
                sb.AppendLine(NetworkFormatter.FormatDiagnosticLine(net));
        }
        else
        {
            sb.AppendLine("Sensores: ainda sem leitura disponível.");
        }

        sb.AppendLine(culture, $"Energia: turbo {turbo} ({PowerService.TurboNames.GetValueOrDefault(turbo, "?")}), limite {limit}% → modo {current?.Name ?? "Personalizado"}");
        sb.AppendLine();

        if (comparedMode is null || rows is null)
            sb.AppendLine("Plano de energia: sem modo para comparar (plano personalizado e nenhum modo salvo).");
        else
            sb.AppendLine(PowerDiagnostics.Format(comparedMode, rows, overlay));

        sb.AppendLine();
        sb.AppendLine("Logs recentes (log.txt):");
        if (recentLogLines is { Count: > 0 })
        {
            foreach (string line in recentLogLines)
                sb.AppendLine(line);
        }
        else
        {
            sb.AppendLine("(nenhum registro recente em log.txt)");
        }

        return sb.ToString();
    }

    /// <summary>Resumo compacto em pt-BR do alinhamento do plano de energia para exibir na aba Configurações.</summary>
    public static string SummarizePowerAlignment(PowerMode? comparedMode, IReadOnlyList<DiagRow>? rows, Guid overlay)
    {
        if (comparedMode is null || rows is null)
            return "Plano personalizado (nenhum modo salvo para comparar).";

        int checkedCount = 0;
        int okCount = 0;
        int mismatchCount = 0;
        foreach (var row in rows)
        {
            if (row.Ok is null) continue;
            checkedCount++;
            if (row.Ok.Value) okCount++;
            else mismatchCount++;
        }

        bool overlayOk = overlay == comparedMode.Overlay;
        if (!overlayOk) mismatchCount++;

        if (mismatchCount == 0)
            return $"Plano alinhado ao modo {comparedMode.Name} ({okCount}/{checkedCount} itens e overlay ok).";

        string noun = mismatchCount == 1 ? "divergência encontrada" : "divergências encontradas";
        return $"Plano comparado ao modo {comparedMode.Name}: {mismatchCount} {noun} ({okCount}/{checkedCount} itens ok{(overlayOk ? "" : ", overlay diferente")}).";
    }
}
