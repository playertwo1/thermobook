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
}
