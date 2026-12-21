using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public partial class MainFormTests
{
    [Fact]
    public async Task Modo_24h_mostra_carregamento_e_descarta_leitura_obsoleta_ao_voltar_ao_vivo()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        using var form = PainelComHistorico(_ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            return [new(agora.AddMinutes(-5), 52, 22, 8, 41)];
        });
        try
        {
            form.Show();
            form.SetDayMode(true);
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

            Assert.Equal(DayViewState.Loading, form.DayState);
            Assert.True(form.BannerVisible);
            Assert.Equal(MonitorBannerKind.Info, form.BannerKind);
            Assert.Contains("Carregando", form.BannerText);
            Assert.Equal("Carregando histórico de 24 h...", form.TempChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.CpuChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.GpuChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.RamChartMessage);
            Assert.True(form.DiskLiveBadgeVisible);
            Assert.True(form.BatteryLiveBadgeVisible);

            // Volta ao vivo antes de a leitura terminar: resultado antigo deve ser descartado.
            form.SetDayMode(false);
            release.Set();
            await form.LastDayLoadTask.WaitAsync(TimeSpan.FromSeconds(5));
            Application.DoEvents();

            Assert.False(form.DayMode);
            Assert.Equal(DayViewState.Idle, form.DayState);
            Assert.False(form.BannerVisible);
            Assert.False(form.DiskLiveBadgeVisible);
            Assert.False(form.BatteryLiveBadgeVisible);
            Assert.Null(form.TempChartMessage);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// Espera a leitura de 24 h terminar e bombeia a fila de mensagens desta thread (a do formulário) até o resultado
    /// postado via BeginInvoke ser aplicado. Um único DoEvents após um await podia rodar em outra thread ou antes do post.
    /// </summary>
    private static void AguardarLeituraDoDia(MainForm form, Func<bool> aplicado)
    {
        Assert.True(form.LastDayLoadTask.Wait(TimeSpan.FromSeconds(5)));
        var limite = DateTime.UtcNow.AddSeconds(5);
        while (!aplicado() && DateTime.UtcNow < limite)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Modo_24h_exibe_erro_com_tentar_novamente_quando_leitura_lanca_excecao()
    {
        int tentativas = 0;
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        using var form = new MainForm(
            _ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(),
            readHistoryResult: _ =>
            {
                if (Interlocked.Increment(ref tentativas) == 1)
                    throw new IOException("arquivo bloqueado pelo Excel");
                return new HistoryReadResult([new(agora.AddMinutes(-5), 58, 25, 10, 44)], []);
            });
        form.Show();

        form.SetDayMode(true);
        AguardarLeituraDoDia(form, () => form.DayState == DayViewState.Error);

        Assert.Equal(DayViewState.Error, form.DayState);
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("arquivo bloqueado pelo Excel", form.BannerText);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Equal("Não foi possível ler o histórico de 24 h", form.TempChartMessage);

        FindButton(form, "Tentar novamente").PerformClick();
        AguardarLeituraDoDia(form, () => form.DayState == DayViewState.Loaded);

        Assert.Equal(2, tentativas);
        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.False(form.BannerVisible);
        Assert.Null(form.TempChartMessage);
    }

    [Fact]
    public void Modo_24h_trata_erros_totais_e_parciais_do_HistoryReadResult()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetDayMode(true);

        form.ApplyDay(new HistoryReadResult([], [new HistoryReadError(@"C:\hist\2026-11-18.csv", "Acesso negado")]), agora);
        Assert.Equal(DayViewState.Error, form.DayState);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("2026-11-18.csv", form.BannerText);
        Assert.Contains("Acesso negado", form.BannerText);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Equal("Não foi possível ler o histórico de 24 h", form.TempChartMessage);

        form.ApplyDay(new HistoryReadResult(
            [new(agora.AddMinutes(-5), 55, 20, 10, 40)],
            [new HistoryReadError(@"C:\hist\2026-11-18.csv", "Em uso")]), agora);
        Assert.Equal(DayViewState.PartialError, form.DayState);
        Assert.Equal(MonitorBannerKind.Warning, form.BannerKind);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Null(form.TempChartMessage);
    }

    [Fact]
    public void Modo_24h_com_temperatura_toda_NaN_exibe_estado_vazio_enquanto_outras_metricas_desenham()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetDayMode(true);
        form.ApplyDay([
            new(agora.AddMinutes(-10), double.NaN, 20, 10, 40),
            new(agora.AddMinutes(-5), double.NaN, 30, 15, 45),
        ], agora);

        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.Equal("Sem histórico nas últimas 24 h", form.TempChartMessage);
        Assert.Null(form.CpuChartMessage);
        Assert.Null(form.GpuChartMessage);
        Assert.Null(form.RamChartMessage);
        Assert.Contains("sem histórico disponível", form.TempGraph.AccessibilityObject.Description);
    }

    [Fact]
    public void Modo_24h_exibe_selo_ao_vivo_em_Disco_e_Bateria_com_acessibilidade_correspondente()
    {
        using var form = PainelComHistorico(_ => []);
        form.Show();
        form.Push(new Snapshot(30, 2.5, 100, 10, 10, 0, 1e9, 10e9, 32e9, 18, 1e6, 2e6, 300e9, [55]));

        Assert.False(form.DiskLiveBadgeVisible);
        Assert.False(form.BatteryLiveBadgeVisible);

        form.SetDayMode(true);
        Assert.True(form.DiskLiveBadgeVisible);
        Assert.True(form.BatteryLiveBadgeVisible);
        Assert.Equal("Ao vivo (1 min)", form.DiskLiveBadgeText);
        Assert.Equal("Ao vivo (1 min)", form.BatteryLiveBadgeText);
        Assert.Contains("ao vivo (último minuto, sem histórico de 24 h)", form.DiskGraph.AccessibilityObject.Name);
        Assert.Contains("ao vivo (último minuto, sem histórico de 24 h)", form.BatteryGraph.AccessibilityObject.Name);

        form.SetDayMode(false);
        Assert.False(form.DiskLiveBadgeVisible);
        Assert.False(form.BatteryLiveBadgeVisible);
        Assert.Contains("último minuto", form.DiskGraph.AccessibilityObject.Name);
        Assert.DoesNotContain("sem histórico de 24 h", form.DiskGraph.AccessibilityObject.Name);
    }

    [Fact]
    public void Historico_desligado_exibe_banner_em_24h_com_botao_para_Configuracoes_e_colapsa_ao_vivo()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetHistoryEnabled(false);

        Assert.False(form.BannerVisible); // ao vivo sem erro: banner colapsado

        form.SetDayMode(true);
        form.ApplyDay([new(agora.AddMinutes(-5), 54, 22, 9, 41)], agora);

        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.Null(form.TempChartMessage); // dados anteriores ainda renderizam
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Info, form.BannerKind);
        Assert.Contains("desligada", form.BannerText);
        Assert.True(form.BannerSettingsVisible);

        FindButton(form, "Abrir Configurações").PerformClick();
        Assert.Equal(PanelTab.Settings, form.Tab);
    }

    [Fact]
    public void Status_de_gravacao_do_historico_aparece_no_banner_e_na_barra_e_limpa_ao_recuperar()
    {
        using var form = PainelComHistorico(_ => []);
        form.Show();

        form.SetHistoryWriteStatus(new HistoryWriteStatus("Arquivo aberto no Excel", PendingRows: 1440, DroppedRows: 12));
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Warning, form.BannerKind);
        Assert.Contains("1440", form.BannerText);
        Assert.Contains("12", form.BannerText);
        Assert.Contains("Arquivo aberto no Excel", form.BannerText);
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("falha ao gravar histórico", form.StatusText);
        Assert.Equal("Arquivo aberto no Excel", form.StatusToolTip);

        form.SetHistoryWriteStatus(HistoryWriteStatus.Healthy);
        Assert.False(form.BannerVisible);
        Assert.Equal(Theme.Muted, form.StatusColor);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));
    }

    [Fact]
    public void Falha_ao_abrir_pasta_do_historico_nao_lanca_e_exibe_erro_acionavel()
    {
        int chamadas = 0;
        using var form = PainelComHistorico(_ => [], () =>
        {
            if (Interlocked.Increment(ref chamadas) == 1)
                throw new UnauthorizedAccessException("Acesso negado à pasta");
        });
        form.Show();

        var botao = FindButton(form, "Abrir pasta do histórico");
        botao.PerformClick();

        Assert.Equal(1, chamadas);
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("Acesso negado à pasta", form.BannerText);
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("erro ao abrir pasta do histórico", form.StatusText);

        botao.PerformClick();
        Assert.Equal(2, chamadas);
        Assert.False(form.BannerVisible);
        Assert.Equal(Theme.Muted, form.StatusColor);
    }
}

public partial class HistoryWriterTests
{
    [Fact]
    public void ReadLast24h_reporta_erro_quando_arquivo_esta_bloqueado_e_preserva_outro_dia()
    {
        var agora = new DateTime(2026, 11, 19, 0, 30, 0);
        _w.Add(agora.AddHours(-2), S(52, 15, 5, 40)); // dia 18
        _w.Add(agora, S(61, 25, 10, 45));             // dia 19
        _w.Flush();

        using var bloqueio = new FileStream(_w.PathFor(agora), FileMode.Open, FileAccess.Read, FileShare.None);
        var result = HistoryReader.ReadLast24h(_dir, agora);

        Assert.True(result.HasErrors);
        var err = Assert.Single(result.Errors);
        Assert.Equal(_w.PathFor(agora), err.Path);
        Assert.False(string.IsNullOrWhiteSpace(err.Message));
        var point = Assert.Single(result.Points);
        Assert.Equal(52.0, point.Temp);
    }

    [Fact]
    public async Task WriteStatusChanged_reporta_falha_descarte_acima_de_1440_e_limpa_apos_sucesso()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        var events = new List<HistoryWriteStatus>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, _) =>
            {
                if (Volatile.Read(ref shouldFail))
                    throw new IOException("arquivo travado");
            });

        writer.WriteStatusChanged += s => { lock (events) events.Add(s); };

        var start = new DateTime(2026, 11, 18, 0, 0, 0);
        for (int i = 0; i <= 1450; i++)
            writer.Add(start.AddMinutes(i), S(45, 10));

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var failedStatus = writer.WriteStatus;
        Assert.True(failedStatus.HasError);
        Assert.Equal("arquivo travado", failedStatus.LastError);
        Assert.Equal(HistoryWriter.MaxPendingRows, failedStatus.PendingRows);
        Assert.True(failedStatus.DroppedRows > 0);

        Volatile.Write(ref shouldFail, false);
        writer.Flush();

        Assert.Equal(HistoryWriteStatus.Healthy, writer.WriteStatus);
        lock (events)
        {
            Assert.Contains(events, e => e.HasError && e.DroppedRows > 0);
            Assert.Equal(HistoryWriteStatus.Healthy, events[^1]);
        }
    }
}
