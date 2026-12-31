using System.Drawing;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class AppLoggerTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "thermobook-log-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void FormatEntry_nao_grava_o_nome_da_conta_presente_em_caminhos()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ex = new IOException($"Acesso negado a '{Path.Combine(profile, "AppData", "x.csv")}'.");

        string linha = AppLogger.FormatEntry(DateTime.UnixEpoch, "ERRO", "Teste", $"Falha em {profile}", ex);

        Assert.DoesNotContain(profile, linha, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", linha, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_persiste_em_utf8_entre_instancias_e_ReadTail_retorna_ultimas_linhas()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var t1 = new DateTime(2026, 12, 30, 10, 0, 1, 250);
            var t2 = new DateTime(2026, 12, 30, 10, 0, 2, 500);

            var logger1 = new AppLogger(logPath, maxLines: 2000, now: () => t1);
            logger1.Info("TrayApp", "ThermoBook iniciado com acentuação: Eficiência.");
            logger1.Error("SensorService", "Falha WMI", new InvalidOperationException("detalhe técnico\nsegunda linha"));

            // Simula reinício do aplicativo com nova instância apontando para o mesmo log.txt.
            var logger2 = new AppLogger(logPath, maxLines: 2000, now: () => t2);
            logger2.Warn("Energia", "Plano alterado externamente.");

            string[] all = File.ReadAllLines(logPath, Encoding.UTF8);
            Assert.Equal(3, all.Length);
            Assert.Contains("2026-12-30 10:00:01.250 [INFO] [TrayApp] ThermoBook iniciado com acentuação: Eficiência.", all[0], StringComparison.Ordinal);
            Assert.Contains("[ERRO] [SensorService] Falha WMI (InvalidOperationException: detalhe técnico)", all[1], StringComparison.Ordinal);
            Assert.DoesNotContain("segunda linha", all[1], StringComparison.Ordinal);
            Assert.Contains("2026-12-30 10:00:02.500 [AVISO] [Energia] Plano alterado externamente.", all[2], StringComparison.Ordinal);

            var tail = logger2.ReadTail(2);
            Assert.Equal(2, tail.Count);
            Assert.Equal(all[1], tail[0]);
            Assert.Equal(all[2], tail[1]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_limita_arquivo_ao_teto_de_2000_linhas_mantendo_entradas_mais_recentes()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var logger = new AppLogger(logPath, maxLines: AppLogger.DefaultMaxLines);
            for (int i = 1; i <= 2050; i++)
                logger.Info("Teste", string.Create(CultureInfo.InvariantCulture, $"entrada-{i}"));

            string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
            Assert.Equal(AppLogger.DefaultMaxLines, lines.Length);
            Assert.Contains("entrada-51", lines[0], StringComparison.Ordinal);
            Assert.Contains("entrada-2050", lines[^1], StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_e_seguro_para_concorrencia_entre_multiplas_threads()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var logger = new AppLogger(logPath, maxLines: 500);
            Parallel.For(0, 120, i =>
                logger.Info("Paralelo", string.Create(CultureInfo.InvariantCulture, $"msg-{i}")));

            string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
            Assert.Equal(120, lines.Length);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_e_ReadTail_nao_lancam_excecao_quando_caminho_e_invalido_ou_ausente()
    {
        string dir = TempDir();
        try
        {
            var missing = new AppLogger(Path.Combine(dir, "inexistente.txt"));
            Assert.Empty(missing.ReadTail());

            // Cria um diretório no lugar do arquivo de log para provocar IOException/UnauthorizedAccessException.
            string dirAsFile = Path.Combine(dir, "log.txt");
            Directory.CreateDirectory(dirAsFile);
            var blocked = new AppLogger(dirAsFile);

            var exWrite = Record.Exception(() => blocked.Error("Teste", "Não deve falhar"));
            var exRead = Record.Exception(() => blocked.ReadTail());
            Assert.Null(exWrite);
            Assert.Null(exRead);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class SensorErrorLoggingTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "thermobook-sensor-log-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void SensorErrorLogThrottle_registra_transicao_suprime_repeticoes_e_registra_recuperacao()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
            var logger = new AppLogger(logPath, maxLines: 100, now: () => now);
            var throttle = new SensorErrorLogThrottle(logger, repeatInterval: TimeSpan.FromMinutes(5));

            // Sem erro inicial: nada gravado.
            throttle.Report(null, now);
            Assert.False(File.Exists(logPath));

            // Primeiro erro: registra imediatamente.
            throttle.Report("Falha de comunicação WMI ao ler temperatura.", now);
            Assert.Single(File.ReadAllLines(logPath));

            // Repetições idênticas dentro de 5 min: suprimidas.
            now = now.AddSeconds(2);
            throttle.Report("Falha de comunicação WMI ao ler temperatura.", now);
            now = now.AddSeconds(2);
            throttle.Report("Falha de comunicação WMI ao ler temperatura.", now);
            Assert.Single(File.ReadAllLines(logPath));

            // Após 5 min: registra lembrete com contagem de repetições suprimidas.
            now = now.AddMinutes(5);
            throttle.Report("Falha de comunicação WMI ao ler temperatura.", now);
            string[] afterInterval = File.ReadAllLines(logPath);
            Assert.Equal(2, afterInterval.Length);
            Assert.Contains("2 repetições suprimidas", afterInterval[1], StringComparison.Ordinal);

            // Recuperação: registra entrada INFO.
            now = now.AddSeconds(2);
            throttle.Report(null, now);
            string[] afterRecovery = File.ReadAllLines(logPath);
            Assert.Equal(3, afterRecovery.Length);
            Assert.Contains("[INFO] [SensorService] Leitura de sensores recuperada.", afterRecovery[2], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SensorService_persiste_erro_WMI_simulado_com_supressao_e_recuperacao()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var logger = new AppLogger(logPath, maxLines: 200);
            int calls = 0;
            using var recoveredEvent = new ManualResetEventSlim(false);
            var clock = new DateTime(2026, 12, 30, 14, 0, 0, DateTimeKind.Utc);
            var sample = new Snapshot(10, 2.5, 100, 5, 5, 0, 1e9, 8e9, 16e9, 2, 0, 0, 100e9, [55]);

            using var service = new SensorService(
                readSnapshot: (_, _) =>
                {
                    int n = Interlocked.Increment(ref calls);
                    if (n <= 3)
                        throw new COMException("Falha WMI simulada");
                    return sample;
                },
                initialDemand: SensorDemand.ActiveCadence,
                onSnapshot: _ => recoveredEvent.Set(),
                utcNow: () => clock,
                logger: logger,
                errorLogRepeatInterval: TimeSpan.FromMinutes(5));

            // Acorda rapidamente para gerar 3 falhas seguidas e depois a recuperação.
            for (int i = 0; i < 30 && !recoveredEvent.IsSet; i++)
            {
                service.Wake();
                recoveredEvent.Wait(150);
            }

            Assert.True(recoveredEvent.IsSet, "SensorService não recuperou no tempo esperado.");

            string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
            Assert.Equal(2, lines.Length);
            Assert.Contains("[ERRO] [SensorService] Falha de comunicação WMI ao ler sensores.", lines[0], StringComparison.Ordinal);
            Assert.Contains("[INFO] [SensorService] Leitura de sensores recuperada", lines[1], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class DiagnosticReportTests
{
    private static readonly PowerMode Equilibrado = PowerService.ModeByName("Equilibrado")!;

    private static (uint, uint)? ExpectedRow(PowerMode m, Guid setting) =>
        setting == PowerService.ProcThrottleMin ? (m.CpuMinAc, m.CpuMinDc)
        : setting == PowerService.ProcThrottleMax ? (m.CpuMax, m.CpuMax)
        : setting == PowerService.PerfBoostMode ? (m.Turbo, m.Turbo)
        : setting == PowerService.PerfEpp ? (m.Epp, m.Epp)
        : setting == PowerService.CpMinCores ? (m.CoresMinAc, m.CoresMinDc)
        : setting == PowerService.DiskIdle ? (m.DiskIdleSeconds, m.DiskIdleSeconds)
        : null;

    [Fact]
    public void Build_gera_relatorio_de_sensores_e_energia_identico_ao_cli_e_inclui_logs_quando_solicitado()
    {
        var snapshot = new Snapshot(
            CpuUse: 24,
            CpuGHz: 2.85,
            CpuPerf: 112,
            Gpu: 15,
            Gpu3D: 12,
            GpuVideo: 3,
            GpuMem: 1.5e9,
            RamUsed: 8e9,
            RamTotal: 16e9,
            DiskActive: 4,
            DiskRead: 12.5e6,
            DiskWrite: 3.2e6,
            CFree: 120e9,
            Temps: [52, 58],
            GpuTemp: 61,
            Battery: new BatteryTelemetry(HasBattery: true, Percent: 85, Plugged: true, Charging: false, SecondsLeft: -1));

        var rows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => ExpectedRow(Equilibrado, setting));
        var data = new DiagnosticData(
            AppVersion: "0.4.0",
            Snapshot: snapshot,
            GpuTemp: 61,
            SensorError: null,
            Turbo: Equilibrado.Turbo,
            Limit: Equilibrado.CpuMax,
            CurrentMode: Equilibrado,
            ComparedMode: Equilibrado,
            PowerRows: rows,
            Overlay: Equilibrado.Overlay,
            RecentLogs: ["2026-12-30 10:00:00.000 [INFO] [TrayApp] ThermoBook iniciado."]);

        string cliReport = DiagnosticReport.Build(data, includeLogs: false);
        Assert.Contains("ThermoBook 0.4.0 - diagnostico", cliReport, StringComparison.Ordinal);
        Assert.Contains("Temperaturas: 52 / 58 C (max 58 C)", cliReport, StringComparison.Ordinal);
        Assert.Contains("(turbo)", cliReport, StringComparison.Ordinal);
        Assert.Contains("temperatura 61 C", cliReport, StringComparison.Ordinal);
        Assert.Contains("Modo comparado: Equilibrado", cliReport, StringComparison.Ordinal);
        Assert.DoesNotContain("Logs recentes", cliReport, StringComparison.Ordinal);

        string uiReport = DiagnosticReport.Build(data, includeLogs: true);
        Assert.StartsWith(cliReport, uiReport, StringComparison.Ordinal);
        Assert.Contains("Logs recentes (%AppData%\\ThermoBook\\log.txt):", uiReport, StringComparison.Ordinal);
        Assert.Contains("ThermoBook iniciado.", uiReport, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_lida_com_snapshot_nulo_valores_sob_demanda_e_plano_personalizado()
    {
        var noSnapshot = new DiagnosticData(
            AppVersion: "0.4.0",
            Snapshot: null,
            GpuTemp: null,
            SensorError: "Falha WMI",
            Turbo: 1,
            Limit: 90,
            CurrentMode: null,
            ComparedMode: null,
            PowerRows: null,
            Overlay: null,
            RecentLogs: []);

        string report = DiagnosticReport.Build(noSnapshot, includeLogs: true);
        Assert.Contains("Sensores: leitura ainda indisponivel.", report, StringComparison.Ordinal);
        Assert.Contains("Ultimo erro de sensores: Falha WMI", report, StringComparison.Ordinal);
        Assert.Contains("modo Personalizado", report, StringComparison.Ordinal);
        Assert.Contains("Sem modo para comparar (plano personalizado e nenhum modo salvo).", report, StringComparison.Ordinal);
        Assert.Contains("Nenhum log registrado ainda.", report, StringComparison.Ordinal);
    }

    [Fact]
    public void SummarizeAlignment_resume_alinhamento_divergencias_overlay_e_sem_modo()
    {
        var none = DiagnosticReport.SummarizeAlignment(null, null, null);
        Assert.False(none.HasComparison);
        Assert.Empty(none.Drifts);
        Assert.False(none.CanReapply);
        Assert.Contains("sem modo salvo", none.Text, StringComparison.Ordinal);

        var alignedRows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => ExpectedRow(Equilibrado, setting));
        var aligned = DiagnosticReport.SummarizeAlignment(Equilibrado, alignedRows, Equilibrado.Overlay);
        Assert.True(aligned.HasComparison);
        Assert.True(aligned.IsAligned);
        Assert.Equal(0, aligned.DiffCount);
        Assert.Empty(aligned.Drifts);
        Assert.False(aligned.CanReapply);
        Assert.Contains("alinhado com o modo Equilibrado", aligned.Text, StringComparison.Ordinal);

        var oneDiff = DiagnosticReport.SummarizeAlignment(Equilibrado, alignedRows, PowerService.OverlayMaxPerformance);
        Assert.True(oneDiff.HasComparison);
        Assert.False(oneDiff.IsAligned);
        Assert.Equal(1, oneDiff.DiffCount);
        Assert.True(oneDiff.CanReapply);
        Assert.Contains("1 divergência", oneDiff.Text, StringComparison.Ordinal);
        var overlayDrift = Assert.Single(oneDiff.Drifts);
        Assert.Equal("Overlay", overlayDrift.Name);
        Assert.Equal("máximo desempenho", overlayDrift.Actual);
        Assert.Equal("equilibrado", overlayDrift.Expected);
        Assert.True(overlayDrift.IsOverlay);

        var driftedRows = PowerDiagnostics.Rows(Equilibrado, (_, setting) =>
            setting == PowerService.PerfBoostMode ? (0u, 0u) : ExpectedRow(Equilibrado, setting));
        var twoDiffs = DiagnosticReport.SummarizeAlignment(Equilibrado, driftedRows, PowerService.OverlayMaxPerformance);
        Assert.Equal(2, twoDiffs.DiffCount);
        Assert.Contains("2 divergências", twoDiffs.Text, StringComparison.Ordinal);
        Assert.Equal(2, twoDiffs.Drifts.Count);
        Assert.Equal(new PowerDriftItem("Turbo Boost", "0/0", "1/1", IsOverlay: false), twoDiffs.Drifts[0]);
        Assert.Equal(new PowerDriftItem("Overlay", "máximo desempenho", "equilibrado", IsOverlay: true), twoDiffs.Drifts[1]);
    }

    [Fact]
    public void SummarizeAlignment_em_perfil_personalizado_habilita_reaplicacao_apenas_quando_turbo_ou_cpu_max_divergem()
    {
        var customMode = PowerService.ToPowerMode(new CustomPowerProfile("Silencioso Pro", Turbo: 0, CpuMax: 80));

        var secondaryOnlyRows = PowerDiagnostics.Rows(customMode, (_, setting) =>
            setting == PowerService.DiskIdle ? (600u, 600u) : ExpectedRow(customMode, setting));
        var secondaryOnly = DiagnosticReport.SummarizeAlignment(customMode, secondaryOnlyRows, PowerService.OverlayBestPerformance);
        Assert.True(secondaryOnly.IsCustomMode);
        Assert.Equal(2, secondaryOnly.DiffCount);
        Assert.False(secondaryOnly.CanReapply);

        var turboDriftRows = PowerDiagnostics.Rows(customMode, (_, setting) =>
            setting == PowerService.PerfBoostMode ? (2u, 2u) : ExpectedRow(customMode, setting));
        var turboDrift = DiagnosticReport.SummarizeAlignment(customMode, turboDriftRows, customMode.Overlay);
        Assert.True(turboDrift.IsCustomMode);
        Assert.Equal(1, turboDrift.DiffCount);
        Assert.True(turboDrift.CanReapply);
        Assert.Equal(new PowerDriftItem("Turbo Boost", "2/2", "0/0", IsOverlay: false), Assert.Single(turboDrift.Drifts));
    }

    [Fact]
    public void ReapplyDiagnosticsModeCore_forca_aplicacao_atualiza_estado_e_trata_falhas_e_divergencias_residuais()
    {
        PowerMode? applied = null;
        int powerRefreshes = 0;
        int diagRefreshes = 0;
        var alignedSummary = new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: true,
            DiffCount: 0,
            ModeName: Equilibrado.Name,
            Text: "Plano de energia alinhado com o modo Equilibrado.",
            DriftItems: []);

        var ok = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => Equilibrado,
            applyMode: mode => applied = mode,
            refreshPowerState: () => powerRefreshes++,
            refreshDiagnostics: () => { diagRefreshes++; return alignedSummary; });

        Assert.True(ok.Success);
        Assert.Equal(Equilibrado, applied);
        Assert.Equal(1, powerRefreshes);
        Assert.Equal(1, diagRefreshes);
        Assert.Contains("Equilibrado", ok.Message, StringComparison.Ordinal);

        string? loggedMessage = null;
        var failed = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => Equilibrado,
            applyMode: _ => throw new InvalidOperationException("acesso negado"),
            refreshPowerState: () => powerRefreshes++,
            refreshDiagnostics: () => { diagRefreshes++; return alignedSummary; },
            logError: (msg, _) => loggedMessage = msg);

        Assert.False(failed.Success);
        Assert.Contains("acesso negado", failed.Message, StringComparison.Ordinal);
        Assert.NotNull(loggedMessage);
        Assert.Equal(2, powerRefreshes);
        Assert.Equal(2, diagRefreshes);

        var overlayRemainingSummary = new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: false,
            DiffCount: 1,
            ModeName: Equilibrado.Name,
            Text: "1 divergência no plano de energia em relação ao modo Equilibrado.",
            DriftItems: [new PowerDriftItem("Overlay", "melhor desempenho", "equilibrado", IsOverlay: true)]);

        var overlayBlocked = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => Equilibrado,
            applyMode: _ => { },
            refreshPowerState: () => { },
            refreshDiagnostics: () => overlayRemainingSummary);

        Assert.False(overlayBlocked.Success);
        Assert.Contains("overlay", overlayBlocked.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Equilibrado", overlayBlocked.Message, StringComparison.Ordinal);

        var noMode = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => null,
            applyMode: _ => throw new InvalidOperationException("não deve aplicar"),
            refreshPowerState: () => { },
            refreshDiagnostics: () => DiagnosticReport.SummarizeAlignment(null, null, null));
        Assert.False(noMode.Success);
        Assert.Contains("modo salvo", noMode.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteToFile_salva_relatorio_em_utf8_sem_arquivos_temporarios()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-diag-export", Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "diagnostico.txt");
        try
        {
            DiagnosticReport.WriteToFile(file, "ThermoBook — diagnóstico OK");
            Assert.True(File.Exists(file));
            Assert.Equal("ThermoBook — diagnóstico OK", File.ReadAllText(file, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class RuntimeErrorLoggingIntegrationTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "thermobook-runtime-log-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task HistoryWriter_registra_erros_de_gravacao_e_poda_no_AppLogger()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var logger = new AppLogger(logPath, maxLines: 100);
            using var writer = new HistoryWriter(
                Path.Combine(dir, "historico"),
                writeDay: (_, _) => throw new IOException("Disco protegido contra gravação"),
                pruneDay: _ => throw new UnauthorizedAccessException("Sem permissão para poda"),
                logger: logger);

            writer.SchedulePrune(new DateTime(2026, 12, 30));
            writer.Add(new DateTime(2026, 12, 30, 10, 0, 0), new HistorySample(55, 20, 10, double.NaN, 50, "Equilibrado"));
            writer.Add(new DateTime(2026, 12, 30, 10, 1, 0), new HistorySample(56, 21, 11, double.NaN, 51, "Equilibrado"));

            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

            var tail = logger.ReadTail(20);
            Assert.Contains(tail, l => l.Contains("[HistoryWriter]", StringComparison.Ordinal) && l.Contains("Sem permissão para poda", StringComparison.Ordinal));
            Assert.Contains(tail, l => l.Contains("[HistoryWriter]", StringComparison.Ordinal) && l.Contains("Disco protegido contra gravação", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task IpcCommandServer_registra_erro_do_manipulador_no_AppLogger()
    {
        string dir = TempDir();
        string logPath = Path.Combine(dir, "log.txt");
        string pipeName = $"ThermoBook.Test.{Guid.NewGuid():N}";
        try
        {
            var logger = new AppLogger(logPath, maxLines: 100);
            using var server = new IpcCommandServer(
                (_, _) => throw new InvalidOperationException("Falha simulada no comando IPC"),
                pipeName: pipeName,
                logger: logger);

            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000);
            using (var sw = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                await sw.WriteLineAsync(IpcProtocol.SerializeRequest(new IpcRequest("status")));

            using var sr = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            string? raw = await sr.ReadLineAsync();
            Assert.NotNull(raw);
            var response = IpcProtocol.DeserializeResponse(raw!);
            Assert.NotNull(response);
            Assert.False(response!.Ok);

            var tail = logger.ReadTail(20);
            Assert.Contains(tail, l => l.Contains("[IpcCommandServer]", StringComparison.Ordinal) && l.Contains("Falha simulada no comando IPC", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class SettingsPageDiagnosticsTests
{
    [Fact]
    public void Secao_diagnostico_exibe_resumo_copia_exporta_e_abre_pasta_com_feedback_inline()
    {
        string? copied = null;
        string? exportedPath = null;
        bool folderOpened = false;

        using var page = new SettingsPage(
            change: _ => null,
            setStartup: _ => { },
            buildDiagnosticsReport: () => "ThermoBook 0.4.0 - diagnostico\nModo comparado: Eficiência",
            exportDiagnostics: path =>
            {
                exportedPath = path;
                return new DiagnosticsActionResult(true, $"Relatório salvo em {Path.GetFileName(path)}.");
            },
            openLogsFolder: () =>
            {
                folderOpened = true;
                return new DiagnosticsActionResult(true, "Pasta de logs aberta no Explorador de Arquivos.");
            },
            pickDiagnosticsExportPath: () => @"C:\Temp\diagnostico.txt",
            copyToClipboard: text => copied = text);

        Assert.Equal("Copiar diagnóstico", page.CopyDiagnostics.Text);
        Assert.Equal("Exportar relatório...", page.ExportDiagnostics.Text);
        Assert.Equal("Abrir pasta de logs", page.OpenLogsFolder.Text);

        page.ShowDiagnosticsSummary(new PowerAlignmentSummary(true, true, 0, "Eficiência", "Plano de energia alinhado com o modo Eficiência."));
        Assert.Equal("Plano de energia alinhado com o modo Eficiência.", page.DiagnosticsSummary.Text);
        Assert.Equal(Theme.TempOk, page.DiagnosticsSummary.ForeColor);

        page.ShowDiagnosticsSummary(new PowerAlignmentSummary(true, false, 2, "Eficiência", "2 divergências no plano de energia em relação ao modo Eficiência."));
        Assert.Equal(Theme.TempWarm, page.DiagnosticsSummary.ForeColor);

        page.CopyDiagnosticsClick();
        Assert.Contains("Modo comparado: Eficiência", copied);
        Assert.True(page.DiagnosticsStatus.Visible);
        Assert.Equal("Diagnóstico copiado para a área de transferência.", page.DiagnosticsStatus.Text);

        page.ExportDiagnosticsClick();
        Assert.Equal(@"C:\Temp\diagnostico.txt", exportedPath);
        Assert.Equal("Relatório salvo em diagnostico.txt.", page.DiagnosticsStatus.Text);

        page.OpenLogsFolderClick();
        Assert.True(folderOpened);
        Assert.Equal("Pasta de logs aberta no Explorador de Arquivos.", page.DiagnosticsStatus.Text);

        Assert.DoesNotContain("%AppData%", page.DiagnosticsNote.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("80 linhas", page.DiagnosticsNote.Text, StringComparison.Ordinal);
        Assert.Contains("2.000 linhas", page.DiagnosticsNote.Text, StringComparison.Ordinal);
        Assert.True(page.SectionJumpButtons.ContainsKey(SettingsPage.SettingsSection.Diagnostics));
        Assert.Equal("Diagnóstico", page.SectionJumpButtons[SettingsPage.SettingsSection.Diagnostics].Text);
    }

    [Fact]
    public void Cartao_de_divergencias_exibe_linhas_reaplica_e_oculta_quando_alinhado_ou_sem_comparacao()
    {
        bool reapplied = false;
        SettingsPage? pageRef = null;

        var alignedSummary = new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: true,
            DiffCount: 0,
            ModeName: "Equilibrado",
            Text: "Plano de energia alinhado com o modo Equilibrado.",
            DriftItems: []);

        var driftedSummary = new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: false,
            DiffCount: 2,
            ModeName: "Equilibrado",
            Text: "2 divergências no plano de energia em relação ao modo Equilibrado.",
            DriftItems:
            [
                new PowerDriftItem("Turbo Boost", "2/2", "1/1", IsOverlay: false),
                new PowerDriftItem("Overlay", "melhor desempenho", "equilibrado", IsOverlay: true),
            ]);

        using var page = new SettingsPage(
            change: _ => null,
            setStartup: _ => { },
            reapplyDiagnosticsMode: () =>
            {
                reapplied = true;
                pageRef!.ShowDiagnosticsSummary(alignedSummary);
                return new DiagnosticsActionResult(true, "Modo Equilibrado reaplicado com sucesso.");
            });
        pageRef = page;

        // Estado sem comparação: cartão e botão ocultos.
        page.ShowDiagnosticsSummary(DiagnosticReport.SummarizeAlignment(null, null, null));
        Assert.False(page.DiagnosticsDriftCard.Visible);
        Assert.False(page.ReapplyDiagnosticsMode.Visible);

        // Estado alinhado: cartão e botão ocultos.
        page.ShowDiagnosticsSummary(alignedSummary);
        Assert.False(page.DiagnosticsDriftCard.Visible);
        Assert.False(page.ReapplyDiagnosticsMode.Visible);

        // Estado com divergências: cartão visível com tabela e botão acentuado.
        page.ShowDiagnosticsSummary(driftedSummary);
        Assert.True(page.DiagnosticsDriftCard.Visible);
        Assert.True(page.DiagnosticsDriftTable.Visible);
        Assert.True(page.ReapplyDiagnosticsMode.Visible);
        Assert.Equal("Reaplicar modo Equilibrado", page.ReapplyDiagnosticsMode.Text);
        Assert.Equal(Theme.Accent, page.ReapplyDiagnosticsMode.BackColor);
        Assert.Equal(Color.Black, page.ReapplyDiagnosticsMode.ForeColor);
        Assert.Equal("Turbo Boost", page.DiagnosticsDriftTable.GetControlFromPosition(0, 1)?.Text);
        Assert.Equal("2/2", page.DiagnosticsDriftTable.GetControlFromPosition(1, 1)?.Text);
        Assert.Equal("1/1", page.DiagnosticsDriftTable.GetControlFromPosition(2, 1)?.Text);
        Assert.Equal("Overlay", page.DiagnosticsDriftTable.GetControlFromPosition(0, 2)?.Text);
        Assert.Equal("melhor desempenho", page.DiagnosticsDriftTable.GetControlFromPosition(1, 2)?.Text);
        Assert.Equal("equilibrado", page.DiagnosticsDriftTable.GetControlFromPosition(2, 2)?.Text);

        // Clique em reaplicar atualiza o resumo, oculta o cartão e mostra confirmação.
        page.ReapplyDiagnosticsModeClick();
        Assert.True(reapplied);
        Assert.False(page.DiagnosticsDriftCard.Visible);
        Assert.Equal(Theme.TempOk, page.DiagnosticsSummary.ForeColor);
        Assert.True(page.DiagnosticsStatus.Visible);
        Assert.Equal("Modo Equilibrado reaplicado com sucesso.", page.DiagnosticsStatus.Text);
        Assert.Equal(Theme.TempOk, page.DiagnosticsStatus.ForeColor);

        // Perfil personalizado com divergência apenas em configuração secundária: oculta botão e exibe nota explicativa.
        var customSecondaryOnly = new PowerAlignmentSummary(
            HasComparison: true,
            IsAligned: false,
            DiffCount: 1,
            ModeName: "Meu Perfil",
            Text: "1 divergência no plano de energia em relação ao modo Meu Perfil.",
            DriftItems: [new PowerDriftItem("Overlay", "melhor desempenho", "equilibrado", IsOverlay: true)],
            IsCustomMode: true);
        page.ShowDiagnosticsSummary(customSecondaryOnly);
        Assert.True(page.DiagnosticsDriftCard.Visible);
        Assert.False(page.ReapplyDiagnosticsMode.Visible);
        Assert.True(page.DiagnosticsDriftNote.Visible);
        Assert.Contains("Turbo Boost e CPU máxima", page.DiagnosticsDriftNote.Text, StringComparison.Ordinal);
    }
}
