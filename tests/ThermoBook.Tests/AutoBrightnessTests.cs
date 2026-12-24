using ThermoBook.Services;

namespace ThermoBook.Tests;

public class AutoBrightnessTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void DecideBrightness_desligado_nao_emite_e_limpa_estado()
    {
        var auto = new AutoMode();

        Assert.Null(auto.WantedBrightness);
        Assert.Null(auto.DecideBrightness(enabled: false, onAc: true, batteryPercent: 40, acPercent: 80));
        Assert.Null(auto.WantedBrightness);
        Assert.False(auto.ResetBrightness());
    }

    [Fact]
    public void DecideBrightness_aplica_ao_ligar_trocar_energia_ou_editar_alvo_ativo_e_preserva_override_manual()
    {
        var auto = new AutoMode();

        // 1. Transição desligado -> ligado na tomada emite alvo AC.
        Assert.Equal(80, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 40, acPercent: 80));
        Assert.Equal(80, auto.WantedBrightness);

        // 2. Mesma fonte e mesmo alvo: não sobrescreve ajuste manual do usuário.
        Assert.Null(auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 40, acPercent: 80));

        // 3. Alterar o alvo inativo (bateria enquanto está na tomada) não dispara escrita.
        Assert.Null(auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 30, acPercent: 80));

        // 4. Alterar o alvo ativo (tomada enquanto está na tomada) emite o novo alvo.
        Assert.Equal(90, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 30, acPercent: 90));
        Assert.Equal(90, auto.WantedBrightness);

        // 5. Desconectar da tomada -> bateria emite alvo da bateria uma única vez.
        Assert.Equal(30, auto.DecideBrightness(enabled: true, onAc: false, batteryPercent: 30, acPercent: 90));
        Assert.Equal(30, auto.WantedBrightness);
        Assert.Null(auto.DecideBrightness(enabled: true, onAc: false, batteryPercent: 30, acPercent: 90));

        // 6. Reconectar na tomada emite alvo AC.
        Assert.Equal(90, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 30, acPercent: 90));
    }

    [Fact]
    public void DecideBrightness_mesmo_percentual_em_bateria_e_tomada_reaplica_ao_trocar_fonte()
    {
        var auto = new AutoMode();

        Assert.Equal(50, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 50, acPercent: 50));
        Assert.Null(auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 50, acPercent: 50));

        // Usuário pode ter mudado o brilho à mão na tomada; ao ir para bateria, reaplica.
        Assert.Equal(50, auto.DecideBrightness(enabled: true, onAc: false, batteryPercent: 50, acPercent: 50));
        Assert.Null(auto.DecideBrightness(enabled: true, onAc: false, batteryPercent: 50, acPercent: 50));
    }

    [Fact]
    public void DecideBrightness_desligar_ou_ResetBrightness_faz_reaplicar_ao_religar()
    {
        var auto = new AutoMode();

        Assert.Equal(80, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 40, acPercent: 80));
        Assert.Null(auto.DecideBrightness(enabled: false, onAc: true, batteryPercent: 40, acPercent: 80));
        Assert.Null(auto.WantedBrightness);

        // Religa na mesma fonte -> reaplica.
        Assert.Equal(80, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 40, acPercent: 80));
        Assert.True(auto.ResetBrightness());
        Assert.False(auto.ResetBrightness());
        Assert.Null(auto.WantedBrightness);

        // Após reset (ex.: retomada da suspensão), reaplica na mesma fonte.
        Assert.Equal(80, auto.DecideBrightness(enabled: true, onAc: true, batteryPercent: 40, acPercent: 80));
    }

    [Theory]
    [InlineData(-25, 0)]
    [InlineData(0, 0)]
    [InlineData(42, 42)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void DisplayService_ClampBrightness_e_DecideBrightness_limitam_entre_0_e_100(int raw, int expected)
    {
        Assert.Equal(expected, DisplayService.ClampBrightness(raw));

        var auto = new AutoMode();
        Assert.Equal(expected, auto.DecideBrightness(enabled: true, onAc: false, batteryPercent: raw, acPercent: 80));
    }

    [Fact]
    public void DisplayService_ParseBrightnessInfo_trata_lista_vazia_ou_nula_como_nao_suportado()
    {
        Assert.Null(DisplayService.ParseBrightnessInfo(50, null));
        Assert.Null(DisplayService.ParseBrightnessInfo(50, []));
        Assert.Null(DisplayService.ParseBrightnessInfo(50, [150, 200]));

        var parsed = DisplayService.ParseBrightnessInfo(120, [100, 0, 50, 50, 255]);
        Assert.NotNull(parsed);
        Assert.True(parsed.Value.IsSupported);
        Assert.Equal(100, parsed.Value.CurrentPercent);
        Assert.Equal([0, 50, 100], parsed.Value.SupportedLevels);
    }

    [Fact]
    public void DisplayService_ResolveSupportedLevel_escolhe_nivel_mais_proximo()
    {
        int[] steps = [0, 10, 20, 40, 60, 80, 100];
        Assert.Equal(40, DisplayService.ResolveSupportedLevel(42, steps));
        Assert.Equal(60, DisplayService.ResolveSupportedLevel(55, steps));
        Assert.Equal(0, DisplayService.ResolveSupportedLevel(-10, steps));
        Assert.Equal(100, DisplayService.ResolveSupportedLevel(140, steps));
        Assert.Equal(73, DisplayService.ResolveSupportedLevel(73, []));
    }

    [Fact]
    public void DisplayService_ApplyBrightnessCore_aplica_evita_escrita_redundante_e_trata_falhas()
    {
        var panel = new BrightnessInfo(70, [0, 20, 40, 60, 80, 100]);
        List<byte> written = [];

        // 1. Aplica com clamping e arredondamento para o nível suportado mais próximo.
        var r1 = DisplayService.ApplyBrightnessCore(
            targetPercent: 42,
            queryBrightness: () => panel,
            setWmiBrightness: level => { written.Add(level); return true; });
        Assert.True(r1.Succeeded);
        Assert.True(r1.Changed);
        Assert.True(r1.Supported);
        Assert.Equal(40, r1.AppliedPercent);
        Assert.Equal([(byte)40], written);

        // 2. Já está no nível alvo: evita escrita WMI redundante.
        var r2 = DisplayService.ApplyBrightnessCore(
            targetPercent: 70,
            queryBrightness: () => new BrightnessInfo(70, [0, 70, 100]),
            setWmiBrightness: level => { written.Add(level); return true; });
        Assert.True(r2.Succeeded);
        Assert.False(r2.Changed);
        Assert.True(r2.Supported);
        Assert.Equal(70, r2.AppliedPercent);
        Assert.Single(written);

        // 3. Hardware sem suporte WMI: no-op seguro sem erro.
        var r3 = DisplayService.ApplyBrightnessCore(
            targetPercent: 80,
            queryBrightness: () => null,
            setWmiBrightness: level => { written.Add(level); return true; });
        Assert.False(r3.Succeeded);
        Assert.False(r3.Changed);
        Assert.False(r3.Supported);
        Assert.Null(r3.Error);
        Assert.Single(written);

        // 4. Falha na invocação WMI devolve erro em português sem lançar exceção.
        var r4 = DisplayService.ApplyBrightnessCore(
            targetPercent: 80,
            queryBrightness: () => panel,
            setWmiBrightness: _ => false);
        Assert.False(r4.Succeeded);
        Assert.False(r4.Changed);
        Assert.True(r4.Supported);
        Assert.Equal(70, r4.AppliedPercent);
        Assert.NotNull(r4.Error);
    }

    [Fact]
    public void SettingsStore_salva_e_carrega_AutoBrightness_com_padroes_e_retrocompatibilidade()
    {
        var defaults = new Settings();
        Assert.False(defaults.AutoBrightness);
        Assert.Equal(40, defaults.AutoBrightnessBattery);
        Assert.Equal(80, defaults.AutoBrightnessAc);

        var path = TempFile();
        var store = new SettingsStore(path);
        store.Save(new Settings(AutoBrightness: true, AutoBrightnessBattery: 25, AutoBrightnessAc: 95));
        var loaded = store.Load();
        Assert.True(loaded.AutoBrightness);
        Assert.Equal(25, loaded.AutoBrightnessBattery);
        Assert.Equal(95, loaded.AutoBrightnessAc);

        // JSON legado sem campos de brilho preserva os padrões.
        var legacyPath = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, """{ "Profile": "Equilibrado", "AutoRefreshRate": true }""");
        var legacy = new SettingsStore(legacyPath).Load();
        Assert.False(legacy.AutoBrightness);
        Assert.Equal(40, legacy.AutoBrightnessBattery);
        Assert.Equal(80, legacy.AutoBrightnessAc);
    }

    [Fact]
    public void DisplayService_FormatBrightnessStatus_descreve_suporte_indisponivel_e_valores_em_portugues()
    {
        string inicial = DisplayService.FormatBrightnessStatus(null, 40, 80, probed: false);
        Assert.Contains("40%", inicial);
        Assert.Contains("80%", inicial);
        Assert.Contains("WMI", inicial);

        string semSuporte = DisplayService.FormatBrightnessStatus(null, 40, 80, probed: true);
        Assert.Contains("não expõe controle de brilho via WMI", semSuporte);

        string suportado = DisplayService.FormatBrightnessStatus(new BrightnessInfo(65, [0, 50, 65, 100]), 35, 85, probed: true);
        Assert.Contains("65%", suportado);
        Assert.Contains("35%", suportado);
        Assert.Contains("85%", suportado);
    }

    [Fact]
    public void TrayApp_EvaluateAutoBrightnessCore_e_SyncDisplayStateCore_integram_brilho_sem_duplicar()
    {
        var auto = new AutoMode();
        List<int> applied = [];

        void SyncBrightness(bool canRun, bool enabled, bool onAc, int bat, int ac)
        {
            if (TrayApp.EvaluateAutoBrightnessCore(canRun, enabled, onAc, bat, ac, auto) is { } pct)
                applied.Add(pct);
        }

        // Inativo não dispara escrita.
        SyncBrightness(canRun: false, enabled: true, onAc: true, bat: 40, ac: 80);
        Assert.Empty(applied);

        // SyncDisplayStateCore invoca syncBrightness mesmo quando queryPrimary retorna null.
        TrayApp.SyncDisplayStateCore(
            canRun: true,
            autoEnabled: false,
            onAc: true,
            auto,
            queryPrimary: () => null,
            setRefreshRate: hz => new RefreshRateChangeResult(true, false, hz),
            updateViews: (_, _) => { },
            syncBrightness: () => SyncBrightness(canRun: true, enabled: true, onAc: true, bat: 40, ac: 80));
        Assert.Equal([80], applied);

        // Segunda chamada na mesma fonte não reescreve.
        SyncBrightness(canRun: true, enabled: true, onAc: true, bat: 40, ac: 80);
        Assert.Equal([80], applied);

        // Troca para bateria escreve alvo da bateria.
        SyncBrightness(canRun: true, enabled: true, onAc: false, bat: 40, ac: 80);
        Assert.Equal([80, 40], applied);

        // Desligar reseta o estado interno; religar reaplica.
        SyncBrightness(canRun: true, enabled: false, onAc: false, bat: 40, ac: 80);
        Assert.Null(auto.WantedBrightness);
        SyncBrightness(canRun: true, enabled: true, onAc: false, bat: 40, ac: 80);
        Assert.Equal([80, 40, 40], applied);
    }

    [Fact]
    public async Task BrightnessWorkQueue_escrita_seguida_de_refresh_executa_escrita_e_atualiza_status_uma_vez()
    {
        using var blockerEntered = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        int currentBrightness = 80;
        int queryCalls = 0;
        List<int> writes = [];
        List<BrightnessInfo?> statuses = [];

        var queue = new BrightnessWorkQueue(
            setBrightness: target =>
            {
                writes.Add(target);
                currentBrightness = target;
                return new BrightnessChangeResult(true, true, target);
            },
            queryBrightness: () =>
            {
                int call = Interlocked.Increment(ref queryCalls);
                if (call == 1)
                {
                    blockerEntered.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return new BrightnessInfo(currentBrightness, [0, 40, 80, 100]);
            },
            showStatus: info => statuses.Add(info),
            isExiting: () => false);

        Task blocker = queue.RefreshStatusAsync();
        Assert.True(blockerEntered.Wait(TimeSpan.FromSeconds(5)));

        // Enquanto a fila está ocupada, entra uma escrita automática e logo depois abrir Configurações pede refresh.
        Task writeTask = queue.EnqueueWrite(40);
        Task refreshTask = queue.RefreshStatusAsync();

        releaseBlocker.Set();
        await Task.WhenAll(blocker, writeTask, refreshTask);

        // A escrita não pode ser cancelada pelo refresh, e apenas o refresh final consulta e atualiza a interface.
        Assert.Equal([40], writes);
        Assert.Equal(2, queryCalls); // 1 bloqueador inicial + 1 refresh final (escrita pula consulta redundante)
        BrightnessInfo? shown = Assert.Single(statuses);
        Assert.NotNull(shown);
        Assert.Equal(40, shown.Value.CurrentPercent);
    }

    [Fact]
    public async Task BrightnessWorkQueue_escrita_em_painel_nao_suportado_seguida_de_refresh_reporta_indisponivel_uma_vez()
    {
        using var blockerEntered = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        int queryCalls = 0;
        List<int> writes = [];
        List<BrightnessInfo?> statuses = [];

        var queue = new BrightnessWorkQueue(
            setBrightness: target =>
            {
                writes.Add(target);
                return new BrightnessChangeResult(false, false, 0, Supported: false);
            },
            queryBrightness: () =>
            {
                int call = Interlocked.Increment(ref queryCalls);
                if (call == 1)
                {
                    blockerEntered.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return null;
            },
            showStatus: info => statuses.Add(info),
            isExiting: () => false);

        Task blocker = queue.RefreshStatusAsync();
        Assert.True(blockerEntered.Wait(TimeSpan.FromSeconds(5)));

        Task writeTask = queue.EnqueueWrite(40);
        Task refreshTask = queue.RefreshStatusAsync();

        releaseBlocker.Set();
        await Task.WhenAll(blocker, writeTask, refreshTask);

        Assert.Equal([40], writes);
        Assert.Equal(2, queryCalls);
        BrightnessInfo? shown = Assert.Single(statuses);
        Assert.Null(shown);
    }

    [Fact]
    public async Task BrightnessWorkQueue_escritas_rapidas_coalescem_e_cancelam_escrita_anterior()
    {
        using var blockerEntered = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        int currentBrightness = 50;
        int queryCalls = 0;
        List<int> writes = [];
        List<BrightnessInfo?> statuses = [];

        var queue = new BrightnessWorkQueue(
            setBrightness: target =>
            {
                writes.Add(target);
                currentBrightness = target;
                return new BrightnessChangeResult(true, true, target);
            },
            queryBrightness: () =>
            {
                int call = Interlocked.Increment(ref queryCalls);
                if (call == 1)
                {
                    blockerEntered.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return new BrightnessInfo(currentBrightness, [0, 40, 80, 100]);
            },
            showStatus: info => statuses.Add(info),
            isExiting: () => false);

        Task blocker = queue.RefreshStatusAsync();
        Assert.True(blockerEntered.Wait(TimeSpan.FromSeconds(5)));

        Task firstWrite = queue.EnqueueWrite(40);
        Task secondWrite = queue.EnqueueWrite(80);

        releaseBlocker.Set();
        await Task.WhenAll(blocker, firstWrite, secondWrite);

        Assert.Equal([80], writes);
        Assert.Equal(2, queryCalls);
        BrightnessInfo? shown = Assert.Single(statuses);
        Assert.NotNull(shown);
        Assert.Equal(80, shown.Value.CurrentPercent);
    }

    [Fact]
    public async Task BrightnessWorkQueue_refresh_seguido_de_escrita_cancela_consulta_antiga_e_aplica_escrita()
    {
        using var blockerEntered = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        int currentBrightness = 40;
        int queryCalls = 0;
        List<int> writes = [];
        List<BrightnessInfo?> statuses = [];

        var queue = new BrightnessWorkQueue(
            setBrightness: target =>
            {
                writes.Add(target);
                currentBrightness = target;
                return new BrightnessChangeResult(true, true, target);
            },
            queryBrightness: () =>
            {
                int call = Interlocked.Increment(ref queryCalls);
                if (call == 1)
                {
                    blockerEntered.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return new BrightnessInfo(currentBrightness, [0, 40, 80, 100]);
            },
            showStatus: info => statuses.Add(info),
            isExiting: () => false);

        Task blocker = queue.RefreshStatusAsync();
        Assert.True(blockerEntered.Wait(TimeSpan.FromSeconds(5)));

        Task queuedRefresh = queue.RefreshStatusAsync();
        Task writeTask = queue.EnqueueWrite(80);

        releaseBlocker.Set();
        await Task.WhenAll(blocker, queuedRefresh, writeTask);

        // O refresh antigo é cancelado antes de consultar WMI; só a escrita executa e atualiza a interface.
        Assert.Equal([80], writes);
        Assert.Equal(2, queryCalls); // 1 bloqueador inicial + 1 pós-escrita
        BrightnessInfo? shown = Assert.Single(statuses);
        Assert.NotNull(shown);
        Assert.Equal(80, shown.Value.CurrentPercent);
    }

    [Fact]
    public async Task BrightnessWorkQueue_encerramento_cancela_escritas_consultas_e_posts_pendentes()
    {
        using var blockerEntered = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        int exiting = 0;
        int queryCalls = 0;
        List<int> writes = [];
        List<BrightnessInfo?> statuses = [];

        var queue = new BrightnessWorkQueue(
            setBrightness: target =>
            {
                writes.Add(target);
                return new BrightnessChangeResult(true, true, target);
            },
            queryBrightness: () =>
            {
                int call = Interlocked.Increment(ref queryCalls);
                if (call == 1)
                {
                    blockerEntered.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return new BrightnessInfo(70, [0, 70, 100]);
            },
            showStatus: info => statuses.Add(info),
            isExiting: () => Volatile.Read(ref exiting) != 0);

        Task blocker = queue.RefreshStatusAsync();
        Assert.True(blockerEntered.Wait(TimeSpan.FromSeconds(5)));

        Task writeTask = queue.EnqueueWrite(60);
        Task refreshTask = queue.RefreshStatusAsync();
        Volatile.Write(ref exiting, 1);

        releaseBlocker.Set();
        await Task.WhenAll(blocker, writeTask, refreshTask);

        Assert.Empty(writes);
        Assert.Equal(1, queryCalls); // só o bloqueador que já estava em andamento antes do encerramento
        Assert.Empty(statuses);

        // Também ignora callback já postado na fila da interface quando IsExiting vira true antes de executar.
        Volatile.Write(ref exiting, 0);
        List<Action> uiPosts = [];
        var deferredQueue = new BrightnessWorkQueue(
            setBrightness: target => new BrightnessChangeResult(true, true, target),
            queryBrightness: () => new BrightnessInfo(65, [0, 65, 100]),
            showStatus: info => statuses.Add(info),
            isExiting: () => Volatile.Read(ref exiting) != 0,
            postToUi: uiPosts.Add);

        await deferredQueue.RefreshStatusAsync();
        Action posted = Assert.Single(uiPosts);
        Volatile.Write(ref exiting, 1);
        posted();
        Assert.Empty(statuses);
    }
}
