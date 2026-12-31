using ThermoBook.Services;

namespace ThermoBook.Tests;

public class PerAppRefreshRateTests
{
    private static readonly RefreshRateInfo Display120 = new(
        CurrentHz: 120,
        LowHz: 60,
        HighHz: 120,
        SupportedRates: [60, 90, 120],
        TopologyKey: @"\\.\DISPLAY1:2880x1800");

    private static IReadOnlySet<string> Running(params string[] names) =>
        new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void DecideRefreshRate_prioriza_regra_por_programa_e_respeita_ordem_da_lista()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs:
            [
                new("game.exe", Mode: "Alto", RefreshRate: "120"),
                new("code.exe", Mode: "Frio", RefreshRate: "60"),
            ]);

        // Na bateria (global pediria 60 Hz), game.exe vence e pede 120 Hz
        var d1 = auto.DecideRefreshRate(globalEnabled: true, rules, onAc: false, Running("game", "code"), Display120.TopologyKey);
        Assert.NotNull(d1);
        Assert.Equal("120", d1.Value.TargetSpec);
        Assert.True(d1.Value.IsProgramRule);

        // Mesma combinação não pede troca de novo (preserva troca manual)
        Assert.Null(auto.DecideRefreshRate(globalEnabled: true, rules, onAc: false, Running("game", "code"), Display120.TopologyKey));

        // Fechando game.exe, code.exe assume e pede 60 Hz
        var d2 = auto.DecideRefreshRate(globalEnabled: true, rules, onAc: false, Running("code"), Display120.TopologyKey);
        Assert.NotNull(d2);
        Assert.Equal("60", d2.Value.TargetSpec);

        // Fechando code.exe na tomada, volta para a regra global (High)
        var d3 = auto.DecideRefreshRate(globalEnabled: true, rules, onAc: true, Running(), Display120.TopologyKey);
        Assert.NotNull(d3);
        Assert.Equal(AutoMode.RefreshRateHighSpec, d3.Value.TargetSpec);
        Assert.False(d3.Value.IsProgramRule);
    }

    [Fact]
    public void DecideRefreshRate_com_global_desligado_captura_e_restaura_taxa_anterior_ao_fechar_programa()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs: [new("movie.exe", Mode: null, RefreshRate: "Low")]);

        // Sem programa aberto e global desligado -> nenhuma troca
        Assert.Null(auto.DecideRefreshRate(globalEnabled: false, rules, onAc: true, Running(), Display120.TopologyKey, currentHz: 120));

        // Programa abre -> captura 120 Hz e aplica Low
        var enter = auto.DecideRefreshRate(globalEnabled: false, rules, onAc: true, Running("movie"), Display120.TopologyKey, currentHz: 120);
        Assert.NotNull(enter);
        Assert.Equal(AutoMode.RefreshRateLowSpec, enter.Value.TargetSpec);
        Assert.True(enter.Value.IsProgramRule);

        // Programa fecha -> restaura 120 Hz capturados
        var restore = auto.DecideRefreshRate(globalEnabled: false, rules, onAc: true, Running(), Display120.TopologyKey, currentHz: 60);
        Assert.NotNull(restore);
        Assert.Equal("120", restore.Value.TargetSpec);
        Assert.True(restore.Value.IsRestore);

        // Próxima avaliação sem programa não repete restauração
        Assert.Null(auto.DecideRefreshRate(globalEnabled: false, rules, onAc: true, Running(), Display120.TopologyKey, currentHz: 120));
    }

    [Fact]
    public void ResolveRefreshRate_resolve_presets_valor_exato_e_mais_proximo_suportado()
    {
        Assert.Equal(60, AutoMode.ResolveRefreshRate(AutoMode.RefreshRateLowSpec, Display120));
        Assert.Equal(120, AutoMode.ResolveRefreshRate(AutoMode.RefreshRateHighSpec, Display120));
        Assert.Equal(90, AutoMode.ResolveRefreshRate("90", Display120));
        Assert.Equal(120, AutoMode.ResolveRefreshRate("144", Display120)); // mais próximo de 144 em [60, 90, 120]
        Assert.Equal(90, AutoMode.ResolveRefreshRate("85", Display120));   // mais próximo de 85 em [60, 90, 120]
        Assert.Null(AutoMode.ResolveRefreshRate(null, Display120));
    }

    [Fact]
    public void BackgroundTimers_e_DeleteCustomProfile_e_Backup_suportam_regra_somente_de_taxa()
    {
        var refreshOnlyRule = new ProgramRule("valorant.exe", Mode: null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "High");
        var settingsWithRule = new Settings(Auto: new AutoRules(Enabled: true, Programs: [refreshOnlyRule]));
        Assert.True(BackgroundTimers.ShouldPollProcesses(settingsWithRule));

        // Excluir perfil personalizado mantém a regra de programa se ela ainda tiver RefreshRate válido
        var customSettings = new Settings(
            CustomProfiles: [new CustomPowerProfile("Jogo", 4, 100)],
            Auto: new AutoRules(
                Enabled: true,
                Programs: [new ProgramRule("valorant.exe", Mode: "Jogo", RefreshRate: "High")]));
        var (afterDelete, removed) = PowerService.DeleteCustomProfile(customSettings, "Jogo");
        Assert.True(removed);
        var keptRule = Assert.Single(afterDelete.Auto!.Programs!);
        Assert.Null(keptRule.Mode);
        Assert.Equal(AutoMode.RefreshRateHighSpec, keptRule.RefreshRate);

        // Backup portável preserva e normaliza RefreshRate
        string json = SettingsStore.SerializePortableBackup(settingsWithRule, "1.0.0");
        Assert.True(SettingsStore.TryParsePortableBackup(json, out var parsed, out var err));
        Assert.Null(err);
        var merged = SettingsStore.MergePortableSettings(new Settings(), parsed!.Settings);
        var restoredRule = Assert.Single(merged.Auto!.Programs!);
        Assert.Equal(AutoMode.RefreshRateHighSpec, restoredRule.RefreshRate);
    }

    [Fact]
    public void SyncDisplayStateCore_aplica_regra_por_programa_mesmo_com_global_desligado()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs: [new ProgramRule("game", Mode: null, RefreshRate: "90")]);
        int? appliedHz = null;
        bool? reportedAuto = null;

        TrayApp.SyncDisplayStateCore(
            canRun: true,
            autoEnabled: false,
            onAc: true,
            auto: auto,
            queryPrimary: () => appliedHz is int hz ? Display120 with { CurrentHz = hz } : Display120,
            setRefreshRate: hz => { appliedHz = hz; return new RefreshRateChangeResult(Succeeded: true, Changed: true, AppliedHz: hz); },
            updateViews: (_, isAuto) => reportedAuto = isAuto,
            autoRules: rules,
            running: Running("game"));

        Assert.Equal(90, appliedHz);
        Assert.True(reportedAuto);
    }
}
