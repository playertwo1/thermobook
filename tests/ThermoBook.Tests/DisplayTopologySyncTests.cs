using ThermoBook.Services;

namespace ThermoBook.Tests;

public class DisplayTopologySyncTests
{
    [Fact]
    public void DisplayDeviceW_tem_tamanho_exato_da_Win32()
    {
        Assert.Equal(840, System.Runtime.InteropServices.Marshal.SizeOf<DisplayService.DisplayDeviceW>());
    }

    [Fact]
    public void BuildTopologyKey_ignora_taxa_atual_e_detecta_troca_de_dispositivo_resolucao_ou_taxas()
    {
        string idInterno = DisplayService.FormatPrimaryDeviceIdentity(@"\\.\DISPLAY1", @"MONITOR\SDC4154\{id}\0001");
        string idExterno = DisplayService.FormatPrimaryDeviceIdentity(@"\\.\DISPLAY2", @"MONITOR\DEL419A\{id}\0002");

        Assert.Equal(@"\\.\DISPLAY1|MONITOR\SDC4154\{id}\0001", idInterno);
        Assert.Equal("primary", DisplayService.FormatPrimaryDeviceIdentity(null, "  "));

        // Mesma topologia com taxas desordenadas ou duplicadas produz a mesma chave.
        string k1 = DisplayService.BuildTopologyKey(idInterno, 1920, 1080, [120, 60, 120, 1]);
        string k2 = DisplayService.BuildTopologyKey(idInterno, 1920, 1080, [60, 120]);
        Assert.Equal(k1, k2);

        // Trocar dispositivo, resolução ou taxas suportadas muda a chave.
        Assert.NotEqual(k1, DisplayService.BuildTopologyKey(idExterno, 1920, 1080, [60, 120]));
        Assert.NotEqual(k1, DisplayService.BuildTopologyKey(idInterno, 2560, 1440, [60, 120]));
        Assert.NotEqual(k1, DisplayService.BuildTopologyKey(idInterno, 1920, 1080, [60, 144]));
    }

    [Fact]
    public void SyncDisplayStateCore_aplica_taxa_ao_trocar_monitor_preserva_override_manual_e_atualiza_views()
    {
        var auto = new AutoMode();
        string topoInterno = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        string topoExterno = DisplayService.BuildTopologyKey(@"\\.\DISPLAY2|EXT", 2560, 1440, [60, 144]);
        string topoUnico = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT60", 1920, 1080, [60]);

        var atual = DisplayService.SelectRates(120, [60, 120])!.Value with { TopologyKey = topoInterno };
        List<int> aplicadas = [];
        List<(RefreshRateInfo? Info, bool AutoActive)> views = [];

        RefreshRateChangeResult Aplicar(int hz)
        {
            aplicadas.Add(hz);
            atual = atual with { CurrentHz = hz };
            return new RefreshRateChangeResult(true, true, hz);
        }

        // 1. Estado inicial na tomada no monitor interno.
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120], aplicadas);
        Assert.Equal((120, true), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 2. Conectou monitor externo (começando em 60 Hz) ainda na tomada: troca automaticamente para 144 Hz.
        atual = DisplayService.SelectRates(60, [60, 144])!.Value with { TopologyKey = topoExterno };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120, 144], aplicadas);
        Assert.Equal((144, true), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 3. Evento de eco gerado pelo próprio SetRefreshRate(144): não entra em laço e não chama SetRefreshRate.
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120, 144], aplicadas);
        Assert.Equal((144, true), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 4. Troca manual para 60 Hz nas Configurações do Windows no mesmo monitor: atualiza views e limpa selo sem reverter.
        atual = atual with { CurrentHz = 60 };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120, 144], aplicadas);
        Assert.Equal((60, false), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 5. Desconectou para tela interna de taxa única (60 Hz): não chama SetRefreshRate e atualiza views.
        atual = DisplayService.SelectRates(60, [60])!.Value with { TopologyKey = topoUnico };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120, 144], aplicadas);
        Assert.False(views[^1].Info!.Value.CanToggle);
        Assert.False(views[^1].AutoActive);

        // 6. Com troca automática desligada, ainda empurra estado atualizado para as views sem alterar taxa.
        atual = DisplayService.SelectRates(60, [60, 144])!.Value with { TopologyKey = topoExterno };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: false, onAc: true, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal([120, 144], aplicadas);
        Assert.Equal((60, false), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 7. Quando canRun é false (encerrando, painel descartado ou inativo), ignora completamente.
        int consultas = 0;
        int viewsAntes = views.Count;
        TrayApp.SyncDisplayStateCore(
            canRun: false, autoEnabled: true, onAc: true, auto,
            queryPrimary: () => { consultas++; return atual; }, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)));
        Assert.Equal(0, consultas);
        Assert.Equal(viewsAntes, views.Count);
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_reavalia_ao_mudar_topologia_e_preserva_override_na_mesma_topologia()
    {
        var auto = new AutoMode();
        string topoInterno = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        string topoExterno = DisplayService.BuildTopologyKey(@"\\.\DISPLAY2|EXT", 2560, 1440, [60, 144]);

        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true, topologyKey: topoInterno));
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true, topologyKey: topoInterno));
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true, topologyKey: topoExterno));
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true, topologyKey: topoExterno));
        Assert.Equal(RefreshRateTarget.Low, auto.DecideRefreshRate(enabled: true, onAc: false, topologyKey: topoExterno));
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: false, topologyKey: topoExterno));
        Assert.Equal(RefreshRateTarget.Low, auto.DecideRefreshRate(enabled: true, onAc: false, topologyKey: topoInterno));
        Assert.True(auto.ResetRefreshRate());
        Assert.Equal(RefreshRateTarget.Low, auto.DecideRefreshRate(enabled: true, onAc: false, topologyKey: topoInterno));
    }

    [Fact]
    public void DisplaySyncDebouncer_aglutina_rajadas_respeita_guarda_e_bloqueia_apos_dispose()
    {
        bool ativo = true;
        int execucoes = 0;
        using var debouncer = new DisplaySyncDebouncer(() => execucoes++, () => ativo, delayMs: 250);

        debouncer.Schedule();
        debouncer.Schedule();
        debouncer.Schedule();
        Assert.True(debouncer.IsPending);
        Assert.Equal(0, execucoes);

        debouncer.FlushForTest();
        Assert.False(debouncer.IsPending);
        Assert.Equal(1, execucoes);

        debouncer.Schedule();
        debouncer.Cancel();
        Assert.False(debouncer.IsPending);

        ativo = false;
        debouncer.Schedule();
        Assert.False(debouncer.IsPending);
        debouncer.FlushForTest();
        Assert.Equal(1, execucoes);

        ativo = true;
        debouncer.Schedule();
        debouncer.Dispose();
        Assert.False(debouncer.IsPending);
        debouncer.Schedule();
        debouncer.FlushForTest();
        Assert.Equal(1, execucoes);
    }

    [Fact]
    public void Rajada_tela_e_energia_aglutina_em_uma_varredura_e_bloqueia_CCD_com_clamshell_desligado()
    {
        var cache = new DisplayStateCache();
        var auto = new AutoMode();
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY2|EXT", 2560, 1440, [60, 144]);
        var atual = DisplayService.SelectRates(144, [60, 144])!.Value with { TopologyKey = topo };

        int consultasPrimary = 0;
        int consultasExternal = 0;
        int reconciliacoes = 0;
        int atualizacoesMenu = 0;
        int statusConfiguracoes = 0;

        using var debouncer = new DisplaySyncDebouncer(
            onElapsed: () => TrayApp.HandleDisplayOrPowerEventCore(
                canSyncDisplay: true,
                cache,
                evaluateClamshell: () => TrayApp.EvaluateClamshellCore(
                    autoClamshell: false,
                    clamshellActive: false,
                    settingsVisible: false,
                    onAc: true,
                    cache,
                    hasExternalDisplay: () => { consultasExternal++; return true; },
                    reconcile: _ => reconciliacoes++,
                    updateClamshellViews: (ac, ext) => TrayApp.UpdateClamshellViewsCore(
                        settingsVisible: false,
                        onAc: ac,
                        hasExternal: ext,
                        cache,
                        hasExternalDisplay: () => { consultasExternal++; return true; },
                        updateMenuText: () => atualizacoesMenu++,
                        showSettingsStatus: (_, _) => statusConfiguracoes++)),
                syncDisplayState: () => TrayApp.SyncDisplayStateCore(
                    canRun: true,
                    autoEnabled: true,
                    onAc: true,
                    auto,
                    queryPrimary: () => cache.GetOrQueryPrimary(() => { consultasPrimary++; return atual; }, forceRefresh: true),
                    setRefreshRate: hz => new RefreshRateChangeResult(Succeeded: true, Changed: false, AppliedHz: hz),
                    updateViews: (_, _) => { },
                    onTopologyObserved: cache.ObserveTopology)),
            canRun: () => true);

        // Simula dock USB-C disparando DisplaySettingsChanged e PowerModeChanged em rajada.
        cache.Invalidate();
        debouncer.Schedule();
        debouncer.Schedule();
        debouncer.Schedule();
        debouncer.FlushForTest();

        Assert.Equal(1, consultasPrimary);
        Assert.Equal(0, consultasExternal);
        Assert.Equal(0, reconciliacoes);
        Assert.Equal(1, atualizacoesMenu);
        Assert.Equal(0, statusConfiguracoes);
    }

    [Fact]
    public void Evento_tela_ou_energia_enquanto_inativo_avalia_clamshell_mas_pula_sync_de_tela()
    {
        var cache = new DisplayStateCache();
        int consultasPrimary = 0;
        int consultasExternal = 0;
        int reconciliacoes = 0;

        TrayApp.HandleDisplayOrPowerEventCore(
            canSyncDisplay: false,
            cache,
            evaluateClamshell: () => TrayApp.EvaluateClamshellCore(
                autoClamshell: true,
                clamshellActive: false,
                settingsVisible: false,
                onAc: true,
                cache,
                hasExternalDisplay: () => { consultasExternal++; return true; },
                reconcile: ext => { Assert.True(ext); reconciliacoes++; },
                updateClamshellViews: (_, _) => { }),
            syncDisplayState: () => consultasPrimary++);

        Assert.Equal(1, consultasExternal);
        Assert.Equal(1, reconciliacoes);
        Assert.Equal(0, consultasPrimary);
    }

    [Fact]
    public void Partida_com_painel_e_aberturas_subsequentes_reutilizam_cache_sem_varreduras_duplicadas()
    {
        var cache = new DisplayStateCache();
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        var atual = DisplayService.SelectRates(120, [60, 120])!.Value with { TopologyKey = topo };

        int consultasPrimary = 0;
        int consultasExternal = 0;
        int viewsAtualizadas = 0;
        int menuAtualizado = 0;
        int statusSettings = 0;

        RefreshRateInfo? QueryPrimary() { consultasPrimary++; return atual; }
        bool HasExternal() { consultasExternal++; return false; }

        void UpdateClamshell(bool settingsVisible, bool? hasExternal = null) => TrayApp.UpdateClamshellViewsCore(
            settingsVisible,
            onAc: true,
            hasExternal,
            cache,
            HasExternal,
            updateMenuText: () => menuAtualizado++,
            showSettingsStatus: (_, _) => statusSettings++);

        // 1. Partida (AutoClamshell desligado, painel ainda oculto): EvaluateClamshell -> RefreshDisplayState -> ShowPanel(Monitor).
        TrayApp.EvaluateClamshellCore(
            autoClamshell: false,
            clamshellActive: false,
            settingsVisible: false,
            onAc: true,
            cache,
            HasExternal,
            reconcile: _ => Assert.Fail("Não deve conciliar com clamshell desligado."),
            updateClamshellViews: (_, ext) => UpdateClamshell(settingsVisible: false, ext));
        TrayApp.RefreshDisplayStateCore(cache, QueryPrimary, _ => viewsAtualizadas++, () => UpdateClamshell(settingsVisible: false));
        TrayApp.RefreshDisplayStateCore(cache, QueryPrimary, _ => viewsAtualizadas++, () => UpdateClamshell(settingsVisible: false));

        // 2. Abertura do painel rápido (não precisa de status de clamshell).
        TrayApp.RefreshDisplayStateCore(cache, QueryPrimary, _ => viewsAtualizadas++, updateClamshellViews: null);

        Assert.Equal(1, consultasPrimary);
        Assert.Equal(0, consultasExternal);
        Assert.Equal(3, viewsAtualizadas);
        Assert.Equal(0, statusSettings);

        // 3. Troca para a aba Configurações: consulta monitor externo sob demanda uma única vez e guarda no cache.
        UpdateClamshell(settingsVisible: true);
        Assert.Equal(1, consultasExternal);
        Assert.Equal(1, statusSettings);

        // 4. Reabrir a aba Configurações com cache válido não repete a varredura CCD.
        UpdateClamshell(settingsVisible: true);
        Assert.Equal(1, consultasExternal);
        Assert.Equal(2, statusSettings);
        Assert.True(menuAtualizado >= 4);
    }

    [Fact]
    public void SyncDisplayStateCore_e_ToggleRefreshRateCore_so_reconsultam_quando_taxa_muda()
    {
        var cache = new DisplayStateCache();
        var auto = new AutoMode();
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        var atual = DisplayService.SelectRates(120, [60, 120])!.Value with { TopologyKey = topo };

        int consultasPrimary = 0;
        RefreshRateInfo? QueryPrimary() { consultasPrimary++; return atual; }

        // SyncDisplayStateCore quando SetRefreshRate retorna Changed = false não repete QueryPrimary.
        TrayApp.SyncDisplayStateCore(
            canRun: true,
            autoEnabled: true,
            onAc: true,
            auto,
            queryPrimary: () => cache.GetOrQueryPrimary(QueryPrimary, forceRefresh: true),
            setRefreshRate: hz => new RefreshRateChangeResult(Succeeded: true, Changed: false, AppliedHz: hz),
            updateViews: (_, _) => { },
            onTopologyObserved: cache.ObserveTopology);
        Assert.Equal(1, consultasPrimary);

        // ToggleRefreshRateCore usa cache (0 consultas antes) e, com Changed = false, 0 consultas depois.
        RefreshRateInfo? ultimoView = null;
        TrayApp.ToggleRefreshRateCore(
            cache,
            QueryPrimary,
            setRefreshRate: hz => new RefreshRateChangeResult(Succeeded: false, Changed: false, AppliedHz: hz, Error: "falha"),
            updateDisplayViews: info => ultimoView = info);
        Assert.Equal(1, consultasPrimary);
        Assert.Equal(120, ultimoView?.CurrentHz);

        // Quando Changed = true, reconsulta uma única vez para atualizar cache e views.
        TrayApp.ToggleRefreshRateCore(
            cache,
            QueryPrimary,
            setRefreshRate: hz =>
            {
                atual = atual with { CurrentHz = hz };
                return new RefreshRateChangeResult(Succeeded: true, Changed: true, AppliedHz: hz);
            },
            updateDisplayViews: info => ultimoView = info);
        Assert.Equal(2, consultasPrimary);
        Assert.Equal(60, ultimoView?.CurrentHz);
        Assert.Equal(60, cache.Primary?.CurrentHz);
    }

    [Fact]
    public void DisplayStateCache_limpa_snapshot_anterior_quando_QueryPrimary_retorna_null()
    {
        var cache = new DisplayStateCache();
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        var snapshot120 = DisplayService.SelectRates(120, [60, 120])!.Value with { TopologyKey = topo };
        var snapshot60 = snapshot120 with { CurrentHz = 60 };

        int chamadas = 0;
        Assert.Equal(120, cache.GetOrQueryPrimary(() => { chamadas++; return snapshot120; })?.CurrentHz);
        Assert.Equal(1, chamadas);

        // Falha transitória (driver reiniciando) devolve null e não mantém snapshot antigo em cache.
        Assert.Null(cache.GetOrQueryPrimary(() => { chamadas++; return null; }, forceRefresh: true));
        Assert.Null(cache.Primary);
        Assert.Equal(2, chamadas);

        // Próxima abertura de painel tenta novamente em vez de devolver valor antigo.
        Assert.Equal(60, cache.GetOrQueryPrimary(() => { chamadas++; return snapshot60; })?.CurrentHz);
        Assert.Equal(3, chamadas);
    }

    [Fact]
    public void ToggleRefreshIpcCore_e_SetRefreshIpcCore_usam_cache_e_forcam_uma_unica_reconsulta_quando_muda()
    {
        var cache = new DisplayStateCache();
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 120]);
        var atual = DisplayService.SelectRates(120, [60, 120])!.Value with { TopologyKey = topo };

        int consultas = 0;
        RefreshRateInfo? QueryPrimary() { consultas++; return atual; }
        RefreshRateInfo? ultimaView = null;

        // Preenche o cache uma vez
        cache.GetOrQueryPrimary(QueryPrimary);
        Assert.Equal(1, consultas);

        // Toggle com sucesso e Changed = true: usa cache antes (0) e reconsulta uma única vez depois (+1)
        var (ok1, _, data1) = TrayApp.ToggleRefreshIpcCore(
            cache,
            QueryPrimary,
            setRefreshRate: hz =>
            {
                atual = atual with { CurrentHz = hz };
                return new RefreshRateChangeResult(Succeeded: true, Changed: true, AppliedHz: hz);
            },
            updateDisplayViews: info => ultimaView = info);

        Assert.True(ok1);
        Assert.Equal(2, consultas);
        Assert.Equal(60, data1?.CurrentHz);
        Assert.Equal(60, ultimaView?.CurrentHz);
        Assert.Equal(60, cache.Primary?.CurrentHz);

        // SetRefresh para taxa não suportada: rejeita usando cache (0 consultas extras)
        var (okUnsupported, msgUnsupported, dataUnsupported) = TrayApp.SetRefreshIpcCore(
            144,
            cache,
            QueryPrimary,
            setRefreshRate: _ => throw new InvalidOperationException("Não deveria chamar SetRefreshRate"),
            updateDisplayViews: _ => throw new InvalidOperationException("Não deveria atualizar views"));
        Assert.False(okUnsupported);
        Assert.Contains("144 Hz", msgUnsupported);
        Assert.Equal(60, dataUnsupported?.CurrentHz);
        Assert.Equal(2, consultas);

        // SetRefresh no-op (Changed = false): 0 consultas extras
        var (okNoop, _, dataNoop) = TrayApp.SetRefreshIpcCore(
            60,
            cache,
            QueryPrimary,
            setRefreshRate: hz => new RefreshRateChangeResult(Succeeded: true, Changed: false, AppliedHz: hz),
            updateDisplayViews: info => ultimaView = info);
        Assert.True(okNoop);
        Assert.Equal(2, consultas);
        Assert.Equal(60, dataNoop?.CurrentHz);

        // SetRefresh com mudança (Changed = true): 1 consulta extra
        var (okChanged, _, dataChanged) = TrayApp.SetRefreshIpcCore(
            120,
            cache,
            QueryPrimary,
            setRefreshRate: hz =>
            {
                atual = atual with { CurrentHz = hz };
                return new RefreshRateChangeResult(Succeeded: true, Changed: true, AppliedHz: hz);
            },
            updateDisplayViews: info => ultimaView = info);
        Assert.True(okChanged);
        Assert.Equal(3, consultas);
        Assert.Equal(120, dataChanged?.CurrentHz);
        Assert.Equal(120, ultimaView?.CurrentHz);
    }
}
