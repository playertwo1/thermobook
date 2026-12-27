using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class ExternalDisplayAutoModeTests
{
    [Fact]
    public void AutoMode_TargetDecision_respeita_prioridade_e_retorna_monitor_externo()
    {
        var customProfiles = new List<CustomPowerProfile>
        {
            new("Mesa", Turbo: 2, CpuMax: 100),
        };
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            Programs: [new("vlc", "Frio")],
            OnFullscreen: "Alto",
            OnExternalDisplay: "Mesa");

        // 1. Proteção térmica tem prioridade máxima mesmo com monitor externo, tela cheia e programa aberto
        var thermal = AutoMode.TargetDecision(rules, onAc: true, hot: true, AutoMode.NormalizeSet(["vlc"]), customProfiles, fullscreenApp: true, hasExternalDisplay: true);
        Assert.Equal("Frio", thermal.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ThermalProtection, thermal.Trigger);
        Assert.Equal("proteção térmica", thermal.FormatReason());

        // 2. Regra explícita de programa vence tela cheia e monitor externo
        var process = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.NormalizeSet(["vlc.exe"]), customProfiles, fullscreenApp: true, hasExternalDisplay: true);
        Assert.Equal("Frio", process.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ProcessRule, process.Trigger);
        Assert.Equal("vlc", process.FormatReason());

        // 3. Tela cheia vence monitor externo
        var fullscreen = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: true, hasExternalDisplay: true);
        Assert.Equal("Alto", fullscreen.Mode?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, fullscreen.Trigger);
        Assert.Equal("tela cheia", fullscreen.FormatReason());

        // 4. Monitor externo vence padrão na tomada e na bateria (incluindo perfil personalizado)
        var externalOnBattery = AutoMode.TargetDecision(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false, hasExternalDisplay: true);
        Assert.Equal("Mesa", externalOnBattery.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ExternalDisplay, externalOnBattery.Trigger);
        Assert.Equal("monitor externo", externalOnBattery.FormatReason());

        // 5. Sem monitor externo, cai para tomada/bateria
        var ac = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false, hasExternalDisplay: false);
        Assert.Equal("Equilibrado", ac.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, ac.Trigger);

        var battery = AutoMode.TargetDecision(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false, hasExternalDisplay: false);
        Assert.Equal("Economia", battery.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, battery.Trigger);

        // 6. OnExternalDisplay vazio ou inválido cai para tomada/bateria
        var disabledExternal = rules with { OnExternalDisplay = null };
        var fallbackFromNull = AutoMode.TargetDecision(disabledExternal, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false, hasExternalDisplay: true);
        Assert.Equal("Equilibrado", fallbackFromNull.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, fallbackFromNull.Trigger);

        var unknownExternal = rules with { OnExternalDisplay = "PerfilInexistente" };
        var fallbackFromUnknown = AutoMode.TargetDecision(unknownExternal, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false, hasExternalDisplay: true);
        Assert.Equal("Economia", fallbackFromUnknown.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, fallbackFromUnknown.Trigger);
    }

    [Fact]
    public void AutoMode_DecideWithReason_conecta_e_desconecta_monitor_externo_preservando_troca_manual()
    {
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            OnExternalDisplay: "Alto");

        var auto = new AutoMode();

        // Estado inicial sem monitor externo na tomada
        var initial = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, hasExternalDisplay: false);
        Assert.Equal("Equilibrado", initial.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, initial.Trigger);

        // Conecta monitor externo -> aplica Alto com motivo "monitor externo"
        var connected = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, hasExternalDisplay: true);
        Assert.Equal("Alto", connected.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ExternalDisplay, connected.Trigger);
        Assert.Equal("monitor externo", connected.FormatReason());

        // Continua conectado -> não reaplica (preserva troca manual enquanto o alvo não muda)
        var steady = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, hasExternalDisplay: true);
        Assert.Null(steady.Mode);
        Assert.Equal("Alto", auto.Wanted?.Name);
        Assert.Equal(AutoModeTrigger.ExternalDisplay, auto.WantedDecision.Trigger);

        // Desconecta monitor externo -> restaura padrão na bateria
        var disconnected = auto.DecideWithReason(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, hasExternalDisplay: false);
        Assert.Equal("Economia", disconnected.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, disconnected.Trigger);
    }

    [Fact]
    public void HandleDisplayOrPowerEventCore_invalida_cache_e_reavalia_modo_automatico()
    {
        var cache = new DisplayStateCache();
        _ = cache.GetOrQueryExternalDisplay(() => false, required: true);
        Assert.Equal(false, cache.HasExternalDisplay);

        int autoModeRuns = 0;
        int externalQueries = 0;
        bool? observedExternal = null;

        TrayApp.HandleDisplayOrPowerEventCore(
            canSyncDisplay: false,
            cache,
            evaluateClamshell: () => { },
            syncDisplayState: () => { },
            runAutoMode: () =>
            {
                autoModeRuns++;
                observedExternal = cache.GetOrQueryExternalDisplay(() => { externalQueries++; return true; }, required: true);
            });

        Assert.Equal(1, autoModeRuns);
        Assert.Equal(1, externalQueries);
        Assert.Equal(true, observedExternal);
        Assert.Equal(true, cache.HasExternalDisplay);
    }

    [Fact]
    public void SettingsStore_carrega_settings_antigo_e_higieniza_OnExternalDisplay_no_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-extdisplay-tests", Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(dir, "settings.json");
        var backupPath = Path.Combine(dir, "backup.json");
        try
        {
            Directory.CreateDirectory(dir);

            // settings.json legado sem OnExternalDisplay carrega com OnExternalDisplay == null
            File.WriteAllText(settingsPath, """{ "Auto": { "Enabled": true, "OnBattery": "Economia", "OnAc": "Equilibrado" } }""");
            var legacy = new SettingsStore(settingsPath).Load();
            Assert.NotNull(legacy.Auto);
            Assert.True(legacy.Auto!.Enabled);
            Assert.Null(legacy.Auto.OnExternalDisplay);

            // SanitizePortableSettings normaliza perfil válido e limpa desconhecido
            var validPortable = new PortableSettings(
                CustomProfiles: [new("Mesa", Turbo: 2, CpuMax: 100)],
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnExternalDisplay: "mesa"));
            var sanitizedValid = SettingsStore.SanitizePortableSettings(validPortable);
            Assert.Equal("Mesa", sanitizedValid.Auto?.OnExternalDisplay);

            var invalidPortable = new PortableSettings(
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnExternalDisplay: "ModoFantasma"));
            var sanitizedInvalid = SettingsStore.SanitizePortableSettings(invalidPortable);
            Assert.Null(sanitizedInvalid.Auto?.OnExternalDisplay);

            // Round-trip de backup portável preserva OnExternalDisplay
            var source = new Settings(
                CustomProfiles: [new("Mesa", Turbo: 2, CpuMax: 100)],
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnExternalDisplay: "Mesa"));
            SettingsStore.ExportPortable(backupPath, source, "0.7.1");
            Assert.True(SettingsStore.TryImportPortableFile(backupPath, new Settings(), out var imported, out var error), error);
            Assert.Equal("Mesa", imported.Auto?.OnExternalDisplay);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PowerService_renomear_impacto_confirmacao_e_excluir_atualizam_OnExternalDisplay()
    {
        var initial = new Settings(
            CustomProfiles: [new("Mesa", Turbo: 2, CpuMax: 100)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnExternalDisplay: "mesa"));

        // Impacto detecta OnExternalDisplay e formata confirmação
        var impact = PowerService.GetCustomProfileAutoImpact(initial, "Mesa");
        Assert.True(impact.HasAny);
        Assert.False(impact.OnBattery);
        Assert.False(impact.OnAc);
        Assert.False(impact.OnFullscreen);
        Assert.True(impact.OnExternalDisplay);
        Assert.Empty(impact.Programs);

        string confirmation = PowerService.FormatDeleteCustomProfileConfirmation("Mesa", impact);
        Assert.Contains("Em monitor externo", confirmation);

        // Renomear atualiza OnExternalDisplay
        var (renamed, _, error) = PowerService.SaveCustomProfile(initial, "Dock", turbo: 2, cpuMax: 100, replaceName: "Mesa");
        Assert.Null(error);
        Assert.Equal("Dock", renamed.Auto?.OnExternalDisplay);

        // Excluir limpa OnExternalDisplay
        var (deleted, removed) = PowerService.DeleteCustomProfile(renamed, "Dock");
        Assert.True(removed);
        Assert.Null(deleted.Auto?.OnExternalDisplay);
    }

    [Fact]
    public void SettingsPage_exibe_seletor_Em_monitor_externo_popula_perfis_e_persiste_selecao()
    {
        var current = new Settings(
            CustomProfiles: [new("Mesa", Turbo: 2, CpuMax: 100)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnExternalDisplay: null));

        using var page = new SettingsPage(
            edit =>
            {
                current = edit(current);
                return null;
            },
            _ => { });

        page.Show(current, startup: false);

        // Rótulo "Em monitor externo:", nome acessível e perfil personalizado populado
        Assert.Equal("Modo em monitor externo", page.OnExternalDisplay.AccessibleName);
        Assert.Contains(page.WrapRows.SelectMany(r => r.Controls.OfType<Label>()), l => l.Text == "Em monitor externo:");
        Assert.Contains("Mesa", page.OnExternalDisplay.Items.Cast<string>());
        Assert.Equal("(nenhum)", page.OnExternalDisplay.SelectedItem);

        // Selecionar perfil persiste em Settings.Auto.OnExternalDisplay
        page.OnExternalDisplay.SelectedItem = "Mesa";
        Assert.Equal("Mesa", current.Auto?.OnExternalDisplay);

        // Selecionar "(nenhum)" limpa Settings.Auto.OnExternalDisplay
        page.OnExternalDisplay.SelectedItem = "(nenhum)";
        Assert.Null(current.Auto?.OnExternalDisplay);

        // Após excluir o perfil personalizado, volta para "(nenhum)"
        current = current with { Auto = current.Auto! with { OnExternalDisplay = "Mesa" } };
        page.Show(current, startup: false);
        Assert.Equal("Mesa", page.OnExternalDisplay.SelectedItem);

        var (afterDelete, _) = PowerService.DeleteCustomProfile(current, "Mesa");
        page.Show(afterDelete, startup: false);
        Assert.DoesNotContain("Mesa", page.OnExternalDisplay.Items.Cast<string>());
        Assert.Equal("(nenhum)", page.OnExternalDisplay.SelectedItem);
    }
}
