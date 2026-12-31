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
            int expectedCount = AppLogger.ComputeTrimTarget(AppLogger.DefaultMaxLines) + 49; // poda 1x na linha 2001 para 1500, depois +49
            Assert.Equal(expectedCount, lines.Length);
            Assert.True(lines.Length <= AppLogger.DefaultMaxLines);
            Assert.Equal(1, logger.TrimCount);
            Assert.Contains("entrada-502", lines[0], StringComparison.Ordinal);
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
        Assert.Contains("sem modo salvo", none.Text, StringComparison.Ordinal);

        var alignedRows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => ExpectedRow(Equilibrado, setting));
        var aligned = DiagnosticReport.SummarizeAlignment(Equilibrado, alignedRows, Equilibrado.Overlay);
        Assert.True(aligned.HasComparison);
        Assert.True(aligned.IsAligned);
        Assert.Equal(0, aligned.DiffCount);
        Assert.Contains("alinhado com o modo Equilibrado", aligned.Text, StringComparison.Ordinal);

        var oneDiff = DiagnosticReport.SummarizeAlignment(Equilibrado, alignedRows, PowerService.OverlayMaxPerformance);
        Assert.True(oneDiff.HasComparison);
        Assert.False(oneDiff.IsAligned);
        Assert.Equal(1, oneDiff.DiffCount);
        Assert.Contains("1 divergência", oneDiff.Text, StringComparison.Ordinal);

        var driftedRows = PowerDiagnostics.Rows(Equilibrado, (_, setting) =>
            setting == PowerService.PerfBoostMode ? (0u, 0u) : ExpectedRow(Equilibrado, setting));
        var twoDiffs = DiagnosticReport.SummarizeAlignment(Equilibrado, driftedRows, PowerService.OverlayMaxPerformance);
        Assert.Equal(2, twoDiffs.DiffCount);
        Assert.Contains("2 divergências", twoDiffs.Text, StringComparison.Ordinal);
        Assert.NotNull(twoDiffs.DriftItems);
        Assert.Equal(2, twoDiffs.DriftItems!.Count);
        Assert.True(twoDiffs.CanReapply);
        Assert.Contains(twoDiffs.DriftItems, item => item.IsOverlay);
    }

    [Fact]
    public void SummarizeAlignment_aplica_guardrail_para_perfil_personalizado_e_ReapplyDiagnosticsModeCore_forca_reaplicacao()
    {
        var customMode = PowerService.ToPowerMode(new CustomPowerProfile("MeuPerfil", Turbo: 2, CpuMax: 85));

        // Apenas Turbo divergente (campo gravável em perfil personalizado) -> CanReapply = true
        var writableDriftRows = PowerDiagnostics.Rows(customMode, (_, setting) =>
            setting == PowerService.PerfBoostMode ? (0u, 0u) : ExpectedRow(customMode, setting));
        var writableSummary = DiagnosticReport.SummarizeAlignment(customMode, writableDriftRows, customMode.Overlay);
        Assert.False(writableSummary.IsAligned);
        Assert.True(writableSummary.CanReapply);
        Assert.Single(writableSummary.DriftItems!);

        // Apenas campo não gravável por perfil personalizado (ex.: EPP) -> CanReapply = false com explicação
        var nonWritableDriftRows = PowerDiagnostics.Rows(customMode, (_, setting) =>
            setting == PowerService.PerfEpp ? (99u, 99u) : ExpectedRow(customMode, setting));
        var nonWritableSummary = DiagnosticReport.SummarizeAlignment(customMode, nonWritableDriftRows, customMode.Overlay);
        Assert.False(nonWritableSummary.IsAligned);
        Assert.False(nonWritableSummary.CanReapply);
        Assert.False(string.IsNullOrWhiteSpace(nonWritableSummary.ReapplyNote));

        // ReapplyDiagnosticsModeCore sempre chama applyMode e reporta alinhamento pós-reaplicação
        int applyCalls = 0;
        var alignedResult = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => Equilibrado,
            applyMode: _ => applyCalls++,
            readSummary: () => new PowerAlignmentSummary(true, true, 0, Equilibrado.Name, "Alinhado"));
        Assert.Equal(1, applyCalls);
        Assert.True(alignedResult.Success);
        Assert.Contains("alinhado", alignedResult.Message, StringComparison.OrdinalIgnoreCase);

        // Quando só o overlay permanece divergente, explica a recusa do Windows
        var overlayRejected = TrayApp.ReapplyDiagnosticsModeCore(
            resolveComparedMode: () => Equilibrado,
            applyMode: _ => { },
            readSummary: () => new PowerAlignmentSummary(
                HasComparison: true,
                IsAligned: false,
                DiffCount: 1,
                ModeName: Equilibrado.Name,
                Text: "1 divergência",
                DriftItems: [new PowerDriftItem("Overlay de energia", "Alto desempenho", "Equilibrado", IsOverlay: true)],
                CanReapply: true));
        Assert.False(overlayRejected.Success);
        Assert.Contains("overlay", overlayRejected.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppLogger_aplica_histerese_na_poda_e_recria_diretorio_apos_remocao()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-log-hysteresis", Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(dir, "log.txt");
        try
        {
            var logger = new AppLogger(logPath, maxLines: 20);
            for (int i = 1; i <= 20; i++)
                logger.Info("Teste", $"Linha {i}");
            Assert.Equal(0, logger.TrimCount);
            Assert.Equal(20, File.ReadAllLines(logPath).Length);

            // 21ª linha dispara uma única poda para 75% (15 linhas)
            logger.Info("Teste", "Linha 21");
            Assert.Equal(1, logger.TrimCount);
            var afterTrim = File.ReadAllLines(logPath);
            Assert.Equal(15, afterTrim.Length);
            Assert.Contains("Linha 21", afterTrim[^1], StringComparison.Ordinal);

            // Próximas 5 linhas (até 20) não disparam nova poda
            for (int i = 22; i <= 26; i++)
                logger.Info("Teste", $"Linha {i}");
            Assert.Equal(1, logger.TrimCount);
            Assert.Equal(20, File.ReadAllLines(logPath).Length);

            // 27ª linha dispara a segunda poda
            logger.Info("Teste", "Linha 27");
            Assert.Equal(2, logger.TrimCount);
            Assert.Equal(15, File.ReadAllLines(logPath).Length);

            // Se o diretório for removido externamente, a próxima escrita recria a pasta
            Directory.Delete(dir, recursive: true);
            logger.Info("Teste", "Recuperado");
            Assert.True(File.Exists(logPath));
            Assert.Contains(logger.ReadTail(5), l => l.Contains("Recuperado", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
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
    }
}
