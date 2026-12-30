using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class AppLoggerAndDiagnosticsTests
{
    private static string TempLogPath() =>
        Path.Combine(Path.GetTempPath(), $"thermobook-log-test-{Guid.NewGuid():N}", "log.txt");

    [Fact]
    public void AppLogger_grava_linhas_respeita_teto_rotativo_e_retorna_cauda()
    {
        string path = TempLogPath();
        try
        {
            var logger = new AppLogger(path, maxLines: 20);
            for (int i = 1; i <= 35; i++)
                logger.Info("Teste", $"Mensagem {i}");

            var tail = logger.ReadTail(50);
            Assert.True(tail.Count <= 20, $"Esperava no máximo 20 linhas, mas havia {tail.Count}.");
            Assert.Contains("Mensagem 35", tail[^1]);

            var last3 = logger.ReadTail(3);
            Assert.Equal(3, last3.Count);
            Assert.Contains("Mensagem 33", last3[0]);
            Assert.Contains("Mensagem 35", last3[2]);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppLogger_LogRateLimited_suprime_repeticao_dentro_do_intervalo_e_registra_mudanca()
    {
        string path = TempLogPath();
        try
        {
            DateTime now = new(2026, 6, 1, 10, 0, 0);
            var logger = new AppLogger(path, maxLines: 100, now: () => now);

            Assert.True(logger.LogRateLimited("WMI", "Falha A", TimeSpan.FromMinutes(5)));
            now = now.AddMinutes(1);
            Assert.False(logger.LogRateLimited("WMI", "Falha A", TimeSpan.FromMinutes(5)));
            Assert.True(logger.LogRateLimited("WMI", "Falha B", TimeSpan.FromMinutes(5)));

            now = now.AddMinutes(6);
            Assert.True(logger.LogRateLimited("WMI", "Falha B", TimeSpan.FromMinutes(5)));

            var lines = logger.ReadTail(20);
            Assert.Equal(3, lines.Count);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppLogger_LogStateTransition_registra_inicio_mudanca_e_recuperacao()
    {
        string path = TempLogPath();
        try
        {
            DateTime now = new(2026, 6, 1, 10, 0, 0);
            var logger = new AppLogger(path, maxLines: 100, now: () => now);

            // Sem erro inicial: nada gravado
            Assert.False(logger.LogStateTransition("Sensores", null));
            // Início do erro
            Assert.True(logger.LogStateTransition("Sensores", "WMI indisponível"));
            // Mesmo erro logo depois: suprimido
            now = now.AddSeconds(30);
            Assert.False(logger.LogStateTransition("Sensores", "WMI indisponível"));
            // Recuperação
            now = now.AddSeconds(30);
            Assert.True(logger.LogStateTransition("Sensores", null));
            // Permanece saudável: nada gravado
            Assert.False(logger.LogStateTransition("Sensores", null));

            var lines = logger.ReadTail(10);
            Assert.Equal(2, lines.Count);
            Assert.Contains("WMI indisponível", lines[0]);
            Assert.Contains("Leitura recuperada", lines[1]);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticReportBuilder_monta_relatorio_CLI_suporte_e_resumo_de_alinhamento()
    {
        var net = new NetworkTelemetry(true, 1024 * 1024 * 5, 1024 * 512, "Wi-Fi", ["Wi-Fi"]);
        var snap = new Snapshot(30, 2.8, 100, 15, 12, 3, 1.5e9, 8e9, 16e9, 10, 2e6, 1e6, 120e9, [58, 61], Network: net);
        var mode = PowerService.ModeByName("Equilibrado")!;
        var rows = new List<DiagRow>
        {
            new("Turbo", (2, 2), (2, 2)),
            new("Limite CPU", (100, 100), (100, 100)),
        };

        string cli = DiagnosticReportBuilder.BuildCliReport(snap, 48, 2, 100, mode, mode, rows, Guid.Empty, "1.2.3");
        Assert.Contains("ThermoBook 1.2.3 - diagnostico", cli);
        Assert.Contains("Rede:", cli);
        Assert.Contains("Wi-Fi", cli);

        string support = DiagnosticReportBuilder.BuildSupportReport(
            snap, 48, 2, 100, mode, mode, rows, Guid.Empty, "1.2.3",
            recentLogLines: ["2026-06-01 10:00:00 [INFO] [Sensores] Leitura recuperada."],
            generatedAt: new DateTime(2026, 6, 1, 10, 5, 0));
        Assert.Contains("Relatório de diagnóstico", support);
        Assert.Contains("Leitura recuperada.", support);

        string summaryOk = DiagnosticReportBuilder.SummarizePowerAlignment(mode, rows, Guid.Empty);
        Assert.Contains("Equilibrado", summaryOk);
        Assert.Contains("alinhado", summaryOk);

        string summaryNone = DiagnosticReportBuilder.SummarizePowerAlignment(null, null, Guid.Empty);
        Assert.Contains("personalizado", summaryNone);
    }

    [Fact]
    public void SettingsPage_secao_Diagnostico_copia_exporta_e_abre_pasta_de_logs()
    {
        string? copied = null;
        bool openedFolder = false;
        string exportPath = Path.Combine(Path.GetTempPath(), $"thermobook-diag-{Guid.NewGuid():N}.txt");
        try
        {
            using var page = new SettingsPage(
                _ => null,
                _ => { },
                buildDiagnosticsReport: () => "RELATORIO-TESTE-123",
                getDiagnosticsSummary: () => "Plano Equilibrado: 2/2 configurações alinhadas.",
                openLogsFolder: () => openedFolder = true,
                copyToClipboard: text => copied = text,
                pickDiagnosticsExportPath: () => exportPath);

            page.Show(new Settings(), startup: false);
            Assert.Contains("Equilibrado", page.DiagnosticsSummary.Text);

            page.CopyDiagnostics.PerformClick();
            Assert.Equal("RELATORIO-TESTE-123", copied);
            Assert.Contains("copiado", page.DiagnosticsStatus.Text, StringComparison.OrdinalIgnoreCase);

            page.ExportDiagnostics.PerformClick();
            Assert.True(File.Exists(exportPath));
            Assert.Equal("RELATORIO-TESTE-123", File.ReadAllText(exportPath));
            Assert.Contains("Relatório salvo em", page.DiagnosticsStatus.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Path.GetFileName(exportPath), page.DiagnosticsStatus.Text, StringComparison.OrdinalIgnoreCase);

            page.OpenLogsFolder.PerformClick();
            Assert.True(openedFolder);
        }
        finally
        {
            if (File.Exists(exportPath)) File.Delete(exportPath);
        }
    }
}
