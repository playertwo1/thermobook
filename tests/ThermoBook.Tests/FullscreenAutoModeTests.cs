using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class FullscreenAutoModeTests
{
    [Fact]
    public void AutoMode_TargetDecision_respeita_prioridade_e_retorna_tela_cheia()
    {
        var customProfiles = new List<CustomPowerProfile>
        {
            new("Jogos", Turbo: 2, CpuMax: 100),
        };
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            Programs: [new("vlc", "Frio")],
            OnFullscreen: "Jogos");

        // 1. Proteção térmica tem prioridade máxima mesmo em tela cheia e com programa aberto
        var thermal = AutoMode.TargetDecision(rules, onAc: true, hot: true, AutoMode.NormalizeSet(["vlc"]), customProfiles, fullscreenApp: true);
        Assert.Equal("Frio", thermal.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ThermalProtection, thermal.Trigger);
        Assert.Equal("proteção térmica", thermal.FormatReason());

        // 2. Regra explícita de programa vence tela cheia
        var process = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.NormalizeSet(["vlc.exe"]), customProfiles, fullscreenApp: true);
        Assert.Equal("Frio", process.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ProcessRule, process.Trigger);
        Assert.Equal("vlc", process.FormatReason());

        // 3. Tela cheia vence padrão na tomada e na bateria (incluindo perfil personalizado)
        var fullscreen = AutoMode.TargetDecision(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: true);
        Assert.Equal("Jogos", fullscreen.Mode?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, fullscreen.Trigger);
        Assert.Equal("tela cheia", fullscreen.FormatReason());

        // 4. Fora de tela cheia, cai para tomada/bateria
        var ac = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false);
        Assert.Equal("Equilibrado", ac.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, ac.Trigger);

        var battery = AutoMode.TargetDecision(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: false);
        Assert.Equal("Economia", battery.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, battery.Trigger);

        // 5. OnFullscreen vazio ou inválido ignora a regra de tela cheia e cai para o padrão
        var disabledFullscreen = rules with { OnFullscreen = null };
        var fallbackFromNull = AutoMode.TargetDecision(disabledFullscreen, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: true);
        Assert.Equal("Equilibrado", fallbackFromNull.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, fallbackFromNull.Trigger);

        var unknownFullscreen = rules with { OnFullscreen = "PerfilInexistente" };
        var fallbackFromUnknown = AutoMode.TargetDecision(unknownFullscreen, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles, fullscreenApp: true);
        Assert.Equal("Economia", fallbackFromUnknown.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, fallbackFromUnknown.Trigger);
    }

    [Fact]
    public void AutoMode_DecideWithReason_entra_e_sai_de_tela_cheia_preservando_troca_manual()
    {
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            OnFullscreen: "Alto");

        var auto = new AutoMode();

        // Estado inicial na tomada
        var initial = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, fullscreenApp: false);
        Assert.Equal("Equilibrado", initial.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, initial.Trigger);

        // Entra em tela cheia -> aplica Alto com motivo "tela cheia"
        var entered = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, fullscreenApp: true);
        Assert.Equal("Alto", entered.Mode?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, entered.Trigger);
        Assert.Equal("tela cheia", entered.FormatReason());

        // Continua em tela cheia -> não reaplica (respeita troca manual enquanto o alvo não muda)
        var steady = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, fullscreenApp: true);
        Assert.Null(steady.Mode);
        Assert.Equal("Alto", auto.Wanted?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, auto.WantedDecision.Trigger);

        // Sai de tela cheia -> restaura padrão na tomada
        var exited = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, fullscreenApp: false);
        Assert.Equal("Equilibrado", exited.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, exited.Trigger);
    }

    [Fact]
    public void UiTickScheduler_ShouldCheckFullscreen_desacoplado_de_ShowPill()
    {
        var scheduler = new UiTickScheduler(initialTickMs: 1000);

        // Pílula desligada e regra de tela cheia desligada: nunca consulta FullscreenGuard
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 10_000, fullscreenAutoEnabled: false));

        // Pílula desligada, mas regra de tela cheia ligada: consulta na cadência de 2000 ms
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 2999, fullscreenAutoEnabled: true));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 3000, fullscreenAutoEnabled: true));
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 4999, fullscreenAutoEnabled: true));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 5000, fullscreenAutoEnabled: true));

        // Política ShouldPollFullscreenAuto exige Auto.Enabled == true e OnFullscreen não vazio
        Assert.False(BackgroundTimers.ShouldPollFullscreenAuto(new Settings(ShowPill: false, Auto: null)));
        Assert.False(BackgroundTimers.ShouldPollFullscreenAuto(new Settings(ShowPill: false, Auto: new AutoRules(Enabled: false, OnFullscreen: "Alto"))));
        Assert.False(BackgroundTimers.ShouldPollFullscreenAuto(new Settings(ShowPill: false, Auto: new AutoRules(Enabled: true, OnFullscreen: null))));
        Assert.False(BackgroundTimers.ShouldPollFullscreenAuto(new Settings(ShowPill: false, Auto: new AutoRules(Enabled: true, OnFullscreen: "   "))));
        Assert.True(BackgroundTimers.ShouldPollFullscreenAuto(new Settings(ShowPill: false, Auto: new AutoRules(Enabled: true, OnFullscreen: "Alto"))));
    }

    [Fact]
    public void SettingsStore_carrega_settings_antigo_e_higieniza_OnFullscreen_no_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-fullscreen-tests", Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(dir, "settings.json");
        var backupPath = Path.Combine(dir, "backup.json");
        try
        {
            Directory.CreateDirectory(dir);

            // settings.json legado sem OnFullscreen carrega com OnFullscreen == null
            File.WriteAllText(settingsPath, """{ "Auto": { "Enabled": true, "OnBattery": "Economia", "OnAc": "Equilibrado" } }""");
            var legacy = new SettingsStore(settingsPath).Load();
            Assert.NotNull(legacy.Auto);
            Assert.True(legacy.Auto!.Enabled);
            Assert.Null(legacy.Auto.OnFullscreen);

            // SanitizePortableSettings preserva modo válido (normalizando maiúsculas/minúsculas) e limpa desconhecido
            var validPortable = new PortableSettings(
                CustomProfiles: [new("Jogos", Turbo: 2, CpuMax: 100)],
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnFullscreen: "jogos"));
            var sanitizedValid = SettingsStore.SanitizePortableSettings(validPortable);
            Assert.Equal("Jogos", sanitizedValid.Auto?.OnFullscreen);

            var invalidPortable = new PortableSettings(
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnFullscreen: "ModoFantasma"));
            var sanitizedInvalid = SettingsStore.SanitizePortableSettings(invalidPortable);
            Assert.Null(sanitizedInvalid.Auto?.OnFullscreen);

            // Round-trip de backup portável preserva OnFullscreen
            var source = new Settings(
                ShowPill: false,
                CustomProfiles: [new("Jogos", Turbo: 2, CpuMax: 100)],
                Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnFullscreen: "Jogos"));
            SettingsStore.ExportPortable(backupPath, source, "0.4.2");
            Assert.True(SettingsStore.TryImportPortableFile(backupPath, new Settings(), out var imported, out var error), error);
            Assert.Equal("Jogos", imported.Auto?.OnFullscreen);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PowerService_renomear_impacto_confirmacao_e_excluir_atualizam_OnFullscreen()
    {
        var initial = new Settings(
            CustomProfiles: [new("Jogos", Turbo: 2, CpuMax: 100)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnFullscreen: "jogos"));

        // Impacto detecta OnFullscreen e formata confirmação
        var impact = PowerService.GetCustomProfileAutoImpact(initial, "Jogos");
        Assert.True(impact.HasAny);
        Assert.False(impact.OnBattery);
        Assert.False(impact.OnAc);
        Assert.True(impact.OnFullscreen);
        Assert.Empty(impact.Programs);

        string confirmation = PowerService.FormatDeleteCustomProfileConfirmation("Jogos", impact);
        Assert.Contains("Em tela cheia", confirmation);

        // Renomear atualiza OnFullscreen
        var (renamed, _, error) = PowerService.SaveCustomProfile(initial, "Games", turbo: 2, cpuMax: 100, replaceName: "Jogos");
        Assert.Null(error);
        Assert.Equal("Games", renamed.Auto?.OnFullscreen);

        // Excluir limpa OnFullscreen
        var (deleted, removed) = PowerService.DeleteCustomProfile(renamed, "Games");
        Assert.True(removed);
        Assert.Null(deleted.Auto?.OnFullscreen);
    }

    [Fact]
    public void SettingsPage_exibe_seletor_Em_tela_cheia_popula_perfis_e_persiste_selecao()
    {
        var current = new Settings(
            CustomProfiles: [new("Jogos", Turbo: 2, CpuMax: 100)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", OnFullscreen: null));

        using var page = new SettingsPage(
            edit =>
            {
                current = edit(current);
                return null;
            },
            _ => { });

        page.Show(current, startup: false);

        // Rótulo "Em tela cheia:", nome acessível e perfil personalizado populado
        Assert.Equal("Modo em tela cheia", page.OnFullscreen.AccessibleName);
        Assert.Contains(page.WrapRows.SelectMany(r => r.Controls.OfType<Label>()), l => l.Text == "Em tela cheia:");
        Assert.Contains("Jogos", page.OnFullscreen.Items.Cast<string>());
        Assert.Equal("(nenhum)", page.OnFullscreen.SelectedItem);

        // Selecionar perfil persiste em Settings.Auto.OnFullscreen
        page.OnFullscreen.SelectedItem = "Jogos";
        Assert.Equal("Jogos", current.Auto?.OnFullscreen);

        // Selecionar "(nenhum)" limpa Settings.Auto.OnFullscreen
        page.OnFullscreen.SelectedItem = "(nenhum)";
        Assert.Null(current.Auto?.OnFullscreen);

        // Após excluir o perfil personalizado, volta para "(nenhum)"
        current = current with { Auto = current.Auto! with { OnFullscreen = "Jogos" } };
        page.Show(current, startup: false);
        Assert.Equal("Jogos", page.OnFullscreen.SelectedItem);

        var (afterDelete, _) = PowerService.DeleteCustomProfile(current, "Jogos");
        page.Show(afterDelete, startup: false);
        Assert.DoesNotContain("Jogos", page.OnFullscreen.Items.Cast<string>());
        Assert.Equal("(nenhum)", page.OnFullscreen.SelectedItem);
    }
}
