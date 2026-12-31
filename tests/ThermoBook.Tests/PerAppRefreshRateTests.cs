using System.Text.Json;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class PerAppRefreshRateTests
{
    [Fact]
    public void ProgramRule_desserializa_json_legado_com_RefreshRate_nulo()
    {
        const string legacyJson = """
            {
              "Auto": {
                "Enabled": true,
                "Programs": [
                  { "Process": "ffmpeg", "Mode": "Frio" },
                  { "Process": "obs64", "Mode": null, "KeepAwake": true, "KeepScreenOn": true }
                ]
              }
            }
            """;

        var loaded = JsonSerializer.Deserialize<Settings>(legacyJson);
        Assert.NotNull(loaded?.Auto?.Programs);
        Assert.Equal(2, loaded.Auto.Programs.Count);
        Assert.Null(loaded.Auto.Programs[0].RefreshRate);
        Assert.Null(loaded.Auto.Programs[1].RefreshRate);
    }

    [Fact]
    public void AutoMode_TryParseRefreshRate_e_NormalizeRefreshRate_validam_presets_e_Hz_concretos()
    {
        Assert.Equal("Low", AutoMode.NormalizeRefreshRate("Low"));
        Assert.Equal("Low", AutoMode.NormalizeRefreshRate(" baixa "));
        Assert.Equal("Low", AutoMode.NormalizeRefreshRate("Baixa (60 Hz)"));
        Assert.Equal("High", AutoMode.NormalizeRefreshRate("High"));
        Assert.Equal("High", AutoMode.NormalizeRefreshRate("Máxima"));
        Assert.Equal("High", AutoMode.NormalizeRefreshRate("alta"));
        Assert.Equal("144", AutoMode.NormalizeRefreshRate("144"));
        Assert.Equal("144", AutoMode.NormalizeRefreshRate("144 Hz"));
        Assert.Equal("60", AutoMode.NormalizeRefreshRate("60Hz"));
        Assert.Equal("24", AutoMode.NormalizeRefreshRate("24"));

        // Valores inválidos são rejeitados com segurança.
        Assert.Null(AutoMode.NormalizeRefreshRate(null));
        Assert.Null(AutoMode.NormalizeRefreshRate(""));
        Assert.Null(AutoMode.NormalizeRefreshRate("   "));
        Assert.Null(AutoMode.NormalizeRefreshRate("0"));
        Assert.Null(AutoMode.NormalizeRefreshRate("1"));
        Assert.Null(AutoMode.NormalizeRefreshRate("-60"));
        Assert.Null(AutoMode.NormalizeRefreshRate("15"));
        Assert.Null(AutoMode.NormalizeRefreshRate("5000"));
        Assert.Null(AutoMode.NormalizeRefreshRate("abc"));
        Assert.Null(AutoMode.NormalizeRefreshRate("144.5"));
    }

    [Fact]
    public void AutoMode_ResolveRefreshRate_suporta_presets_Hz_exato_fallback_mais_proximo_e_painel_unico()
    {
        var panel = DisplayService.SelectRates(60, [60, 120, 165]);
        var single = DisplayService.SelectRates(60, [60]);

        Assert.Equal(60, AutoMode.ResolveRefreshRate(RefreshRatePreference.Low, panel));
        Assert.Equal(165, AutoMode.ResolveRefreshRate(RefreshRatePreference.High, panel));
        Assert.Equal(120, AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(120), panel));
        // 144 Hz não suportado em [60, 120, 165]: escolhe a taxa suportada mais próxima (165 está a 21, 120 está a 24 -> 165).
        Assert.Equal(165, AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(144), panel));
        // 75 Hz em [60, 120, 165]: mais próxima é 60 Hz.
        Assert.Equal(60, AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(75), panel));
        // Empate exato (90 Hz entre 60 e 120): desempate determinístico para a maior taxa (120).
        Assert.Equal(120, AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(90), panel));

        // Painel de taxa única ou nulo devolve null.
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRatePreference.High, single));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(144), single));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRatePreference.FromHz(144), null));
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_respeita_prioridade_de_programas_e_fallback_para_energia_global()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs:
            [
                new ProgramRule("game.exe", null, RefreshRate: "144"),
                new ProgramRule("vlc.exe", null, RefreshRate: "Low"),
                new ProgramRule("ffmpeg", "Frio"), // sem taxa de atualização: ignorado para Hz
            ]);
        const string topo = "DISPLAY1|1920x1080|60,144";

        // 1. Sem programas abertos na bateria -> cai para Low (global ligado).
        Assert.Equal(RefreshRatePreference.Low, auto.DecideRefreshRate(true, onAc: false, rules, AutoMode.EmptyProcessSet, topo));
        Assert.Null(auto.DecideRefreshRate(true, onAc: false, rules, AutoMode.EmptyProcessSet, topo));

        // 2. VLC + Game abertos juntos na bateria -> Game tem prioridade maior (144 Hz).
        var ambos = AutoMode.NormalizeSet(["vlc.exe", "game.exe", "ffmpeg.exe"]);
        Assert.Equal(RefreshRatePreference.FromHz(144), auto.DecideRefreshRate(true, onAc: false, rules, ambos, topo));
        // Override manual preservado enquanto nada muda.
        Assert.Null(auto.DecideRefreshRate(true, onAc: false, rules, ambos, topo));

        // 3. Game fecha, VLC continua aberto na tomada -> cai para regra do VLC (Low), vencendo tomada (High).
        var soVlc = AutoMode.NormalizeSet(["vlc"]);
        Assert.Equal(RefreshRatePreference.Low, auto.DecideRefreshRate(true, onAc: true, rules, soVlc, topo));
        Assert.Null(auto.DecideRefreshRate(true, onAc: true, rules, soVlc, topo));

        // 4. VLC fecha na tomada -> volta para fallback global da tomada (High).
        Assert.Equal(RefreshRatePreference.High, auto.DecideRefreshRate(true, onAc: true, rules, AutoMode.EmptyProcessSet, topo));
        Assert.Equal(RefreshRateTarget.High, auto.WantedRefreshRate);
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_com_global_desligado_captura_e_restaura_Hz_previo()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs:
            [
                new ProgramRule("game.exe", null, RefreshRate: "High"),
                new ProgramRule("editor.exe", null, RefreshRate: "120"),
            ]);
        const string topo = "DISPLAY1|1920x1080|60,120,144";

        // Sem app aberto e global desligado -> nenhuma ação.
        Assert.Null(auto.DecideRefreshRate(false, onAc: false, rules, AutoMode.EmptyProcessSet, topo, currentHz: 60));
        Assert.False(auto.HasActiveRefreshRate);

        // Editor abre estando em 60 Hz -> captura 60 Hz e aplica 120 Hz.
        var editor = AutoMode.NormalizeSet(["editor"]);
        Assert.Equal(RefreshRatePreference.FromHz(120), auto.DecideRefreshRate(false, onAc: false, rules, editor, topo, currentHz: 60));
        Assert.True(auto.HasActiveRefreshRate);
        // Próximo tick sem mudança preserva eventual override manual.
        Assert.Null(auto.DecideRefreshRate(false, onAc: false, rules, editor, topo, currentHz: 144));

        // Game (prioridade maior) abre enquanto editor roda -> troca para High sem sobrescrever baseline 60 Hz.
        var ambos = AutoMode.NormalizeSet(["editor", "game"]);
        Assert.Equal(RefreshRatePreference.High, auto.DecideRefreshRate(false, onAc: false, rules, ambos, topo, currentHz: 120));

        // Game fecha, editor continua -> volta para 120 Hz.
        Assert.Equal(RefreshRatePreference.FromHz(120), auto.DecideRefreshRate(false, onAc: false, rules, editor, topo, currentHz: 144));

        // Editor fecha -> restaura uma única vez o baseline capturado (60 Hz) e limpa estado ativo.
        Assert.Equal(RefreshRatePreference.FromHz(60), auto.DecideRefreshRate(false, onAc: false, rules, AutoMode.EmptyProcessSet, topo, currentHz: 120));
        Assert.False(auto.HasActiveRefreshRate);
        Assert.Null(auto.WantedRefreshRatePreference);

        // Ticks seguintes sem app não repetem restauração.
        Assert.Null(auto.DecideRefreshRate(false, onAc: false, rules, AutoMode.EmptyProcessSet, topo, currentHz: 60));
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_reavalia_ao_mudar_topologia_com_regra_de_programa()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs: [new ProgramRule("game.exe", null, RefreshRate: "144")]);
        var running = AutoMode.NormalizeSet(["game"]);
        const string topoInterno = "DISPLAY1|1920x1080|60,144";
        const string topoExterno = "DISPLAY2|2560x1440|60,120";

        Assert.Equal(RefreshRatePreference.FromHz(144), auto.DecideRefreshRate(false, onAc: true, rules, running, topoInterno, currentHz: 60));
        Assert.Null(auto.DecideRefreshRate(false, onAc: true, rules, running, topoInterno, currentHz: 144));

        // Ao conectar monitor externo, reemite o alvo para aplicar o mais próximo (120 Hz) na nova topologia.
        Assert.Equal(RefreshRatePreference.FromHz(144), auto.DecideRefreshRate(false, onAc: true, rules, running, topoExterno, currentHz: 60));
        Assert.Null(auto.DecideRefreshRate(false, onAc: true, rules, running, topoExterno, currentHz: 120));
    }

    [Fact]
    public void SyncDisplayStateCore_aplica_regra_por_programa_com_global_desligado_e_restaura_ao_fechar()
    {
        var auto = new AutoMode();
        var rules = new AutoRules(
            Enabled: true,
            Programs: [new ProgramRule("game.exe", null, RefreshRate: "144")]);
        string topo = DisplayService.BuildTopologyKey(@"\\.\DISPLAY1|INT", 1920, 1080, [60, 144]);
        var atual = DisplayService.SelectRates(60, [60, 144])!.Value with { TopologyKey = topo };

        List<int> aplicadas = [];
        List<(RefreshRateInfo? Info, bool AutoActive)> views = [];

        RefreshRateChangeResult Aplicar(int hz)
        {
            aplicadas.Add(hz);
            atual = atual with { CurrentHz = hz };
            return new RefreshRateChangeResult(true, true, hz);
        }

        // 1. Jogo inicia com global AutoRefreshRate desligado -> muda de 60 para 144 Hz e mostra selo automático.
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: false, onAc: false, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)),
            autoRules: rules,
            runningProcesses: AutoMode.NormalizeSet(["game"]));
        Assert.Equal([144], aplicadas);
        Assert.Equal((144, true), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 2. Override manual para 60 Hz enquanto o jogo roda -> preserva 60 Hz e limpa selo automático.
        atual = atual with { CurrentHz = 60 };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: false, onAc: false, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)),
            autoRules: rules,
            runningProcesses: AutoMode.NormalizeSet(["game"]));
        Assert.Equal([144], aplicadas);
        Assert.Equal((60, false), (views[^1].Info?.CurrentHz, views[^1].AutoActive));

        // 3. Jogo fecha -> restaura baseline 60 Hz e selo fica desligado.
        atual = atual with { CurrentHz = 144 };
        TrayApp.SyncDisplayStateCore(
            canRun: true, autoEnabled: false, onAc: false, auto,
            queryPrimary: () => atual, setRefreshRate: Aplicar,
            updateViews: (info, isAuto) => views.Add((info, isAuto)),
            autoRules: rules,
            runningProcesses: AutoMode.EmptyProcessSet);
        Assert.Equal([144, 60], aplicadas);
        Assert.Equal((60, false), (views[^1].Info?.CurrentHz, views[^1].AutoActive));
    }

    [Fact]
    public void BackgroundTimers_ShouldPollProcesses_ativa_para_regra_somente_de_taxa_de_atualizacao()
    {
        var onlyRefresh = new Settings(
            Auto: new AutoRules(
                Enabled: true,
                Programs: [new ProgramRule("vlc.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "Low")]));

        Assert.True(BackgroundTimers.ShouldPollProcesses(onlyRefresh));
        Assert.False(BackgroundTimers.ShouldPollProcesses(onlyRefresh, SystemActivityMode.Suspended));

        var autoDisabled = onlyRefresh with { Auto = onlyRefresh.Auto! with { Enabled = false } };
        Assert.False(BackgroundTimers.ShouldPollProcesses(autoDisabled));

        var invalidRefresh = new Settings(
            Auto: new AutoRules(
                Enabled: true,
                Programs: [new ProgramRule("vlc.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "99999")]));
        Assert.False(BackgroundTimers.ShouldPollProcesses(invalidRefresh));
    }

    [Fact]
    public void SettingsStore_exporta_importa_e_higieniza_RefreshRate_em_regras_de_programa()
    {
        var source = new Settings(
            Auto: new AutoRules(
                Enabled: true,
                Programs:
                [
                    new ProgramRule("game.exe", "Alto", KeepAwake: false, KeepScreenOn: false, RefreshRate: "High"),
                    new ProgramRule("vlc.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "60"),
                    new ProgramRule("cinema.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "144 Hz"),
                ]));

        string json = SettingsStore.SerializePortableBackup(source, "1.14.0", DateTime.UtcNow);
        Assert.True(SettingsStore.TryParsePortableBackup(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.NotNull(parsed);

        var clean = SettingsStore.SanitizePortableSettings(parsed.Settings);
        Assert.NotNull(clean.Auto?.Programs);
        Assert.Equal(3, clean.Auto.Programs.Count);
        Assert.Equal(new ProgramRule("game.exe", "Alto", false, false, "High"), clean.Auto.Programs[0]);
        Assert.Equal(new ProgramRule("vlc.exe", null, false, false, "60"), clean.Auto.Programs[1]);
        Assert.Equal(new ProgramRule("cinema.exe", null, false, false, "144"), clean.Auto.Programs[2]);

        // Rejeita valores inválidos em Hz: mantém regra se houver modo, descarta se só tinha Hz inválido.
        var dirty = new PortableSettings(
            Auto: new AutoRules(
                Enabled: true,
                Programs:
                [
                    new ProgramRule("bad-only.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "-10"),
                    new ProgramRule("bad-with-mode.exe", "Frio", KeepAwake: false, KeepScreenOn: false, RefreshRate: "abc"),
                    new ProgramRule("ok-low.exe", null, KeepAwake: false, KeepScreenOn: false, RefreshRate: "baixa"),
                ]));

        var sanitized = SettingsStore.SanitizePortableSettings(dirty);
        Assert.NotNull(sanitized.Auto?.Programs);
        Assert.Equal(2, sanitized.Auto.Programs.Count);
        Assert.Equal(new ProgramRule("bad-with-mode.exe", "Frio", false, false, null), sanitized.Auto.Programs[0]);
        Assert.Equal(new ProgramRule("ok-low.exe", null, false, false, "Low"), sanitized.Auto.Programs[1]);
    }

    [Fact]
    public void PowerService_DeleteCustomProfile_preserva_regra_com_RefreshRate_limpando_apenas_Mode()
    {
        var settings = new Settings(
            CustomProfiles: [new CustomPowerProfile("Jogos", 2, 100)],
            Auto: new AutoRules(
                Enabled: true,
                Programs:
                [
                    new ProgramRule("game.exe", "Jogos", KeepAwake: false, KeepScreenOn: false, RefreshRate: "144"),
                    new ProgramRule("drop.exe", "Jogos", KeepAwake: false, KeepScreenOn: false, RefreshRate: null),
                    new ProgramRule("keep.exe", "Frio", KeepAwake: false, KeepScreenOn: false, RefreshRate: "Low"),
                ]));

        var impact = PowerService.GetCustomProfileAutoImpact(settings, "Jogos");
        Assert.True(impact.HasAny);
        Assert.Equal(["drop.exe"], impact.Programs);
        Assert.Equal(["game.exe"], impact.PreservedRefreshPrograms);

        string prompt = PowerService.FormatDeleteCustomProfileConfirmation("Jogos", impact);
        Assert.Contains("taxa de atualização será preservada", prompt, StringComparison.OrdinalIgnoreCase);

        var (deleted, removed) = PowerService.DeleteCustomProfile(settings, "Jogos");
        Assert.True(removed);
        Assert.NotNull(deleted.Auto?.Programs);
        Assert.Equal(2, deleted.Auto.Programs.Count);
        Assert.Equal(new ProgramRule("game.exe", null, false, false, "144"), deleted.Auto.Programs[0]);
        Assert.Equal(new ProgramRule("keep.exe", "Frio", false, false, "Low"), deleted.Auto.Programs[1]);
    }

    [Fact]
    public void SettingsPage_FormatProgramRule_formata_regras_com_taxa_isolada_e_combinada()
    {
        Assert.Equal("ffmpeg → Frio", SettingsPage.FormatProgramRule(new ProgramRule("ffmpeg", "Frio")));
        Assert.Equal("vlc.exe → taxa baixa", SettingsPage.FormatProgramRule(new ProgramRule("vlc.exe", null, RefreshRate: "Low")));
        Assert.Equal("game.exe → taxa máxima", SettingsPage.FormatProgramRule(new ProgramRule("game.exe", null, RefreshRate: "High")));
        Assert.Equal("game.exe → 144 Hz", SettingsPage.FormatProgramRule(new ProgramRule("game.exe", null, RefreshRate: "144")));
        Assert.Equal(
            "game.exe → Alto · 144 Hz · manter acordado (tela ligada)",
            SettingsPage.FormatProgramRule(new ProgramRule("game.exe", "Alto", KeepAwake: true, KeepScreenOn: true, RefreshRate: "144")));
    }
}
