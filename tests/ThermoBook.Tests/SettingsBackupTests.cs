using System.Text.Json;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class SettingsBackupTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "thermobook-backup-tests", Guid.NewGuid().ToString("N"));

    private static Settings RichSettings() => new(
        Profile: "MeuModo",
        AlertCelsius: 84,
        AlertSeconds: 45,
        AutoCool: true,
        Hotkey: "Ctrl+Alt+F9",
        BackgroundPlans: new() { ["plan-guid"] = new() { ["lid"] = new(0, 1) } },
        PillMonitor: "DISPLAY1:1920x1080",
        PillPositions: new() { ["DISPLAY1:1920x1080"] = new(100, 20, Horizontal: true) },
        ShowPill: false,
        TweakBackup: new() { ["hkcu-tweak"] = 1 },
        Auto: new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "MeuModo",
            Programs: [new("ffmpeg", "Frio", KeepAwake: true, KeepScreenOn: true)]),
        CleanupAuto: new CleanupSchedule(ScheduleFrequency.Weekly, 0, 3, 15),
        History: false,
        CheckUpdates: false,
        UpdateBeta: true,
        LastUpdateCheck: new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
        NotifiedVersion: "0.2.0",
        CycleModeHotkey: "Ctrl+Alt+M",
        QuickPanelHotkey: "Ctrl+Alt+P",
        BackgroundUntilUtc: new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc),
        ShowModeOsd: false,
        AutoRefreshRate: true,
        CustomProfiles: [new("MeuModo", Turbo: 2, CpuMax: 85)],
        AutoClamshell: true,
        ClamshellPlans: new() { ["plan-guid"] = 1u },
        BackgroundKeepScreenOn: true,
        BackgroundIsAutoLease: true,
        AutoBrightness: true,
        AutoBrightnessBattery: 35,
        AutoBrightnessAc: 85,
        PillLockPosition: true,
        PillClickThrough: true,
        PillOpacityPercent: 60,
        CycleModeBackwardHotkey: "Ctrl+Alt+Shift+B",
        TogglePillHotkey: "Ctrl+Alt+Shift+O",
        TogglePillClickThroughHotkey: "Ctrl+Alt+Shift+C",
        ToggleBackgroundHotkey: "Ctrl+Alt+Shift+K",
        ModeEconomiaHotkey: "Ctrl+Alt+Shift+1",
        ModeFrioHotkey: "Ctrl+Alt+Shift+2",
        ModeEficienciaHotkey: "Ctrl+Alt+Shift+3",
        ModeEquilibradoHotkey: "Ctrl+Alt+Shift+4",
        ModeAltoHotkey: "Ctrl+Alt+Shift+5",
        ModeMaximoHotkey: "Ctrl+Alt+Shift+6",
        GpuAlertCelsius: 82,
        RamAlertPercent: 88,
        LowBatteryAlertPercent: 18,
        SensorPollIntervalMs: 500);

    [Fact]
    public void ExportPortable_grava_todos_campos_portaveis_metadados_e_nenhum_snapshot_local()
    {
        var dir = TempDir();
        var exportPath = Path.Combine(dir, "backup.json");
        var exportedAt = new DateTime(2026, 12, 23, 22, 30, 0, DateTimeKind.Utc);
        try
        {
            SettingsStore.ExportPortable(exportPath, RichSettings(), "0.4.2+abc123", exportedAt);

            Assert.True(File.Exists(exportPath));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

            string json = File.ReadAllText(exportPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            Assert.Equal(SettingsStore.CurrentBackupSchemaVersion, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("0.4.2", root.GetProperty("appVersion").GetString());
            Assert.Equal(exportedAt, root.GetProperty("exportedAtUtc").GetDateTime().ToUniversalTime());

            var settingsEl = root.GetProperty("settings");
            string[] expectedPortableFields =
            [
                "Profile", "CustomProfiles", "Auto", "Hotkey", "CycleModeHotkey", "QuickPanelHotkey",
                "CycleModeBackwardHotkey", "TogglePillHotkey", "TogglePillClickThroughHotkey", "ToggleBackgroundHotkey",
                "ModeEconomiaHotkey", "ModeFrioHotkey", "ModeEficienciaHotkey", "ModeEquilibradoHotkey", "ModeAltoHotkey", "ModeMaximoHotkey",
                "ShowPill", "PillLockPosition", "PillClickThrough", "PillOpacityPercent", "ShowModeOsd", "AlertCelsius", "AlertSeconds", "AutoCool",
                "AutoRefreshRate", "AutoBrightness", "AutoBrightnessBattery", "AutoBrightnessAc",
                "AutoClamshell", "History", "CheckUpdates", "UpdateBeta",
                "BackgroundKeepScreenOn", "GpuAlertCelsius", "RamAlertPercent", "LowBatteryAlertPercent", "SensorPollIntervalMs",
            ];
            foreach (string field in expectedPortableFields)
                Assert.True(settingsEl.TryGetProperty(field, out _), $"Campo portável ausente: {field}");

            string[] excludedLocalFields =
            [
                "BackgroundPlans", "ClamshellPlans", "TweakBackup", "PillMonitor", "PillPositions",
                "CleanupAuto", "LastUpdateCheck", "NotifiedVersion", "BackgroundUntilUtc",
                "BackgroundIsAutoLease",
            ];
            foreach (string field in excludedLocalFields)
            {
                Assert.False(settingsEl.TryGetProperty(field, out _), $"Campo local vazou no backup: {field}");
                Assert.DoesNotContain(field, json, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportPortable_restaura_campos_portaveis_e_preserva_snapshots_locais()
    {
        var dir = TempDir();
        var exportPath = Path.Combine(dir, "backup.json");
        try
        {
            var source = RichSettings();
            SettingsStore.ExportPortable(exportPath, source, "0.4.2");

            var localMachine = new Settings(
                Profile: "Equilibrado",
                BackgroundPlans: new() { ["local-plan"] = new() { ["sleep"] = new(300, 600) } },
                ClamshellPlans: new() { ["local-plan"] = 2u },
                TweakBackup: new() { ["local-key"] = 42 },
                PillMonitor: "DISPLAY2:2560x1440",
                PillPositions: new() { ["DISPLAY2:2560x1440"] = new(2400, 400, Horizontal: false) },
                CleanupAuto: new CleanupSchedule(ScheduleFrequency.Monthly, 15, 2, 0),
                LastUpdateCheck: new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc),
                NotifiedVersion: "0.3.9",
                BackgroundUntilUtc: new DateTime(2026, 12, 25, 18, 0, 0, DateTimeKind.Utc),
                BackgroundIsAutoLease: true);

            bool ok = SettingsStore.TryImportPortableFile(exportPath, localMachine, out var merged, out var error);

            Assert.True(ok, error);
            Assert.Null(error);

            // Todos os campos portáveis foram importados
            Assert.Equal(source.Profile, merged.Profile);
            Assert.Equal(source.CustomProfiles, merged.CustomProfiles);
            Assert.Equal(source.Auto!.Enabled, merged.Auto!.Enabled);
            Assert.Equal(source.Auto.OnBattery, merged.Auto.OnBattery);
            Assert.Equal(source.Auto.OnAc, merged.Auto.OnAc);
            Assert.Equal(source.Auto.Programs, merged.Auto.Programs);
            Assert.Equal(source.Hotkey, merged.Hotkey);
            Assert.Equal(source.CycleModeHotkey, merged.CycleModeHotkey);
            Assert.Equal(source.QuickPanelHotkey, merged.QuickPanelHotkey);
            Assert.Equal(source.ShowPill, merged.ShowPill);
            Assert.Equal(source.PillLockPosition, merged.PillLockPosition);
            Assert.Equal(source.PillClickThrough, merged.PillClickThrough);
            Assert.Equal(source.ShowModeOsd, merged.ShowModeOsd);
            Assert.Equal(source.AlertCelsius, merged.AlertCelsius);
            Assert.Equal(source.AlertSeconds, merged.AlertSeconds);
            Assert.Equal(source.AutoCool, merged.AutoCool);
            Assert.Equal(source.AutoRefreshRate, merged.AutoRefreshRate);
            Assert.Equal(source.AutoBrightness, merged.AutoBrightness);
            Assert.Equal(source.AutoBrightnessBattery, merged.AutoBrightnessBattery);
            Assert.Equal(source.AutoBrightnessAc, merged.AutoBrightnessAc);
            Assert.Equal(source.AutoClamshell, merged.AutoClamshell);
            Assert.Equal(source.History, merged.History);
            Assert.Equal(source.CheckUpdates, merged.CheckUpdates);
            Assert.Equal(source.UpdateBeta, merged.UpdateBeta);
            Assert.Equal(source.BackgroundKeepScreenOn, merged.BackgroundKeepScreenOn);
            Assert.Equal(source.GpuAlertCelsius, merged.GpuAlertCelsius);
            Assert.Equal(source.RamAlertPercent, merged.RamAlertPercent);
            Assert.Equal(source.LowBatteryAlertPercent, merged.LowBatteryAlertPercent);
            Assert.Equal(source.SensorPollIntervalMs, merged.SensorPollIntervalMs);

            // Todos os campos locais da máquina foram preservados intactos
            Assert.Same(localMachine.BackgroundPlans, merged.BackgroundPlans);
            Assert.Same(localMachine.ClamshellPlans, merged.ClamshellPlans);
            Assert.Same(localMachine.TweakBackup, merged.TweakBackup);
            Assert.Equal(localMachine.PillMonitor, merged.PillMonitor);
            Assert.Same(localMachine.PillPositions, merged.PillPositions);
            Assert.Equal(localMachine.CleanupAuto, merged.CleanupAuto);
            Assert.Equal(localMachine.LastUpdateCheck, merged.LastUpdateCheck);
            Assert.Equal(localMachine.NotifiedVersion, merged.NotifiedVersion);
            Assert.Equal(localMachine.BackgroundUntilUtc, merged.BackgroundUntilUtc);
            Assert.Equal(localMachine.BackgroundIsAutoLease, merged.BackgroundIsAutoLease);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ json invalido")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{ "settings": {} }""")]
    [InlineData("""{ "schemaVersion": 0, "settings": {} }""")]
    [InlineData("""{ "schemaVersion": 99, "settings": {} }""")]
    [InlineData("""{ "schemaVersion": 1 }""")]
    [InlineData("""{ "schemaVersion": 1, "settings": null }""")]
    public void TryParsePortableBackup_rejeita_payloads_invalidos_e_versoes_futuras(string json)
    {
        bool ok = SettingsStore.TryParsePortableBackup(json, out var backup, out var error);
        Assert.False(ok);
        Assert.Null(backup);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void SanitizePortableSettings_normaliza_perfis_limita_alertas_e_remove_processos_em_branco()
    {
        var raw = new PortableSettings(
            Profile: "ModoDesconhecido",
            CustomProfiles:
            [
                new("  ", 2, 80),
                new("Frio", 2, 80), // nome reservado
                new(" Leitura ", 9, 20), // turbo > 4 e cpuMax < 50
                new("leitura", 1, 90), // duplicado
            ],
            Auto: new AutoRules(
                Enabled: true,
                OnBattery: "ModoInexistente",
                OnAc: "leitura",
                Programs:
                [
                    new("   ", "Frio"),
                    new("ffmpeg.exe", "Frio", KeepAwake: false, KeepScreenOn: true),
                    new("obs64", "Inexistente", KeepAwake: true, KeepScreenOn: true),
                    new("invalido", "Inexistente", KeepAwake: false, KeepScreenOn: false),
                ]),
            AlertCelsius: 200,
            AlertSeconds: 1,
            AutoBrightnessBattery: -10,
            AutoBrightnessAc: 150,
            GpuAlertCelsius: 150,
            RamAlertPercent: 120,
            LowBatteryAlertPercent: 2);

        var clean = SettingsStore.SanitizePortableSettings(raw);

        Assert.Null(clean.Profile);
        var profile = Assert.Single(clean.CustomProfiles!);
        Assert.Equal("Leitura", profile.Name);
        Assert.Equal(4u, profile.Turbo);
        Assert.Equal(50u, profile.CpuMax);

        Assert.Equal(105, clean.AlertCelsius);
        Assert.Equal(5, clean.AlertSeconds);
        Assert.Equal(0, clean.AutoBrightnessBattery);
        Assert.Equal(100, clean.AutoBrightnessAc);
        Assert.Equal(SettingsStore.MaxGpuAlertCelsius, clean.GpuAlertCelsius);
        Assert.Equal(SettingsStore.MaxRamAlertPercent, clean.RamAlertPercent);
        Assert.Equal(SettingsStore.MinLowBatteryAlertPercent, clean.LowBatteryAlertPercent);

        Assert.NotNull(clean.Auto);
        Assert.Null(clean.Auto!.OnBattery);
        Assert.Equal("Leitura", clean.Auto.OnAc);
        Assert.Equal(2, clean.Auto.Programs!.Count);
        Assert.Equal(new ProgramRule("ffmpeg.exe", "Frio", KeepAwake: false, KeepScreenOn: false), clean.Auto.Programs[0]);
        Assert.Equal(new ProgramRule("obs64", null, KeepAwake: true, KeepScreenOn: true), clean.Auto.Programs[1]);
    }

    [Fact]
    public void Load_cria_copia_bak_quando_settings_esta_corrompido_e_retorna_padroes()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            const string corruptPayload = "{ isto nao e json valido";
            File.WriteAllText(path, corruptPayload);

            var loaded = new SettingsStore(path).Load();

            Assert.Equal(new Settings(), loaded);
            var backups = Directory.GetFiles(dir, "settings.json.corrupt.*.bak");
            var backupFile = Assert.Single(backups);
            Assert.Equal(corruptPayload, File.ReadAllText(backupFile));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportSettingsCore_aplica_configuracoes_e_sinaliza_conflito_de_atalho_sem_perder_demais_campos()
    {
        var dir = TempDir();
        var exportPath = Path.Combine(dir, "backup.json");
        try
        {
            var exported = new Settings(
                Profile: "Frio",
                AlertCelsius: 82,
                AlertSeconds: 20,
                Hotkey: "Ctrl+Alt+F9",
                CycleModeHotkey: "Ctrl+Alt+M",
                QuickPanelHotkey: "Ctrl+Alt+P",
                CustomProfiles: [new("Leitura", 0, 65)]);
            SettingsStore.ExportPortable(exportPath, exported, "0.1.0");

            var current = new Settings(
                Hotkey: HotkeyService.Default,
                CycleModeHotkey: HotkeyService.DefaultCycleMode,
                QuickPanelHotkey: HotkeyService.DefaultQuickPanel,
                TweakBackup: new() { ["keep"] = 7 });
            var registered = new Dictionary<TrayApp.HotkeyAction, string>
            {
                [TrayApp.HotkeyAction.DisplayOff] = current.Hotkey,
                [TrayApp.HotkeyAction.CycleMode] = current.CycleModeHotkey,
                [TrayApp.HotkeyAction.QuickPanel] = current.QuickPanelHotkey,
            };
            var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>();

            var result = TrayApp.ImportSettingsCore(
                exportPath,
                () => current,
                edit =>
                {
                    bool committed = false;
                    string? err = TrayApp.ChangeSettingsCore(
                        previous: current,
                        edit: edit,
                        registerHotkey: (action, text) =>
                        {
                            if (string.IsNullOrWhiteSpace(text))
                            {
                                registered.Remove(action);
                                return true;
                            }
                            if (string.Equals(text, "Ctrl+Alt+F9", StringComparison.OrdinalIgnoreCase))
                                return false; // simula conflito com outro app
                            registered[action] = text;
                            return true;
                        },
                        isHotkeyRegistered: action => registered.ContainsKey(action),
                        hotkeyStates: states,
                        installing: false,
                        currentUpdate: null,
                        currentUpdateState: UpdateUiState.Idle(),
                        trySave: next =>
                        {
                            current = next;
                            committed = true;
                            return true;
                        },
                        commitRuntime: (_, _, _, _) => { },
                        applyPostSave: (_, _) => { },
                        syncViews: () => { });
                    return (committed, err);
                });

            Assert.True(result.Success);
            Assert.True(result.IsWarning);
            Assert.NotNull(result.HotkeyWarnings);
            Assert.True(result.HotkeyWarnings!.ContainsKey(TrayApp.HotkeyAction.DisplayOff));

            // Demais configurações foram aplicadas normalmente
            Assert.Equal("Frio", current.Profile);
            Assert.Equal(82, current.AlertCelsius);
            Assert.Equal(20, current.AlertSeconds);
            Assert.Equal("Ctrl+Alt+M", current.CycleModeHotkey);
            Assert.Equal("Ctrl+Alt+P", current.QuickPanelHotkey);
            Assert.Single(current.CustomProfiles!);
            // Atalho conflitante manteve o anterior e snapshot local permaneceu intacto
            Assert.Equal(HotkeyService.Default, current.Hotkey);
            Assert.Equal(7, current.TweakBackup!["keep"]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SettingsPage_secao_backup_mostra_status_inline_e_aviso_no_slot_de_atalho_em_conflito()
    {
        using var page = new SettingsPage(
            change: _ => null,
            setStartup: _ => { },
            exportSettings: path => new SettingsBackupResult(true, $"Exportado para {Path.GetFileName(path)}."),
            importSettings: _ => new SettingsImportResult(
                Success: true,
                Message: "Configurações importadas com aviso nos atalhos.",
                IsWarning: true,
                HotkeyWarnings: new Dictionary<TrayApp.HotkeyAction, string>
                {
                    [TrayApp.HotkeyAction.DisplayOff] = "Conflito em Ctrl+Alt+F9.",
                }),
            pickExportPath: () => @"C:\temp\backup.json",
            pickImportPath: () => @"C:\temp\backup.json");

        Assert.Equal("Exportar configurações", page.ExportSettings.AccessibleName);
        Assert.Equal("Importar configurações", page.ImportSettings.AccessibleName);
        Assert.False(page.BackupStatus.Visible);

        page.ExportSettingsClick();
        Assert.True(page.BackupStatus.Visible);
        Assert.Contains("backup.json", page.BackupStatus.Text);
        Assert.Equal(Theme.TempOk, page.BackupStatus.ForeColor);

        page.ImportSettingsClick();
        Assert.True(page.BackupStatus.Visible);
        Assert.Equal(Theme.TempWarm, page.BackupStatus.ForeColor);
        Assert.True(page.HotkeyStatus.Visible);
        Assert.Equal("Conflito em Ctrl+Alt+F9.", page.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, page.HotkeyStatus.ForeColor);
    }

    [Fact]
    public void SettingsPage_erro_de_importacao_mostra_mensagem_inline_em_vermelho()
    {
        using var page = new SettingsPage(
            change: _ => null,
            setStartup: _ => { },
            importSettings: _ => new SettingsImportResult(false, "Versão futura não suportada."),
            pickImportPath: () => @"C:\temp\future.json");

        page.ImportSettingsClick();
        Assert.True(page.BackupStatus.Visible);
        Assert.Equal("Versão futura não suportada.", page.BackupStatus.Text);
        Assert.Equal(Theme.TempHot, page.BackupStatus.ForeColor);
    }

    [Fact]
    public void PlanPostSavePowerReconciliation_detecta_mudanca_de_perfil_perfis_personalizados_e_manter_tela_ligada()
    {
        var baseSettings = new Settings(
            Profile: "Frio",
            CustomProfiles: [new("Leitura", 0, 65)],
            BackgroundKeepScreenOn: false);

        // Sem mudança nos campos relevantes -> nenhuma ação
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: false, SyncKeepAwakeLock: false),
            TrayApp.PlanPostSavePowerReconciliation(baseSettings, baseSettings with { AlertCelsius = 90 }));

        // Apenas diferença de maiúsculas/minúsculas no nome do perfil -> sem reaplicação
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: false, SyncKeepAwakeLock: false),
            TrayApp.PlanPostSavePowerReconciliation(baseSettings, baseSettings with { Profile = "frio" }));

        // Mudança de perfil -> reaplica perfil salvo
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: true, SyncKeepAwakeLock: false),
            TrayApp.PlanPostSavePowerReconciliation(baseSettings, baseSettings with { Profile = "Desempenho" }));

        // Mudança nos parâmetros do perfil personalizado ativo -> reaplica perfil salvo
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: true, SyncKeepAwakeLock: false),
            TrayApp.PlanPostSavePowerReconciliation(
                baseSettings with { Profile = "Leitura" },
                baseSettings with { Profile = "Leitura", CustomProfiles = [new("Leitura", 0, 55)] }));

        // Mudança apenas em BackgroundKeepScreenOn -> sincroniza bloqueio de tela
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: false, SyncKeepAwakeLock: true),
            TrayApp.PlanPostSavePowerReconciliation(baseSettings, baseSettings with { BackgroundKeepScreenOn = true }));

        // Modo automático ativo suprime reaplicação de perfil, mas ainda sincroniza bloqueio de tela
        var withAuto = baseSettings with
        {
            Profile = "Desempenho",
            BackgroundKeepScreenOn = true,
            Auto = AutoRules.Default with { Enabled = true },
        };
        Assert.Equal(
            new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: false, SyncKeepAwakeLock: true),
            TrayApp.PlanPostSavePowerReconciliation(baseSettings, withAuto));
    }

    [Fact]
    public void ImportSettingsCore_com_ChangeSettingsCore_reconcilia_perfil_e_bloqueio_de_tela_apos_salvar()
    {
        var dir = TempDir();
        var exportPath = Path.Combine(dir, "reconcile.json");
        try
        {
            var exported = new Settings(
                Profile: "Leitura",
                CustomProfiles: [new("Leitura", 0, 60)],
                BackgroundKeepScreenOn: true);
            SettingsStore.ExportPortable(exportPath, exported, "0.1.0");

            var current = new Settings(
                Profile: "Frio",
                CustomProfiles: [new("Leitura", 0, 70)],
                BackgroundKeepScreenOn: false);
            var registered = new Dictionary<TrayApp.HotkeyAction, string>
            {
                [TrayApp.HotkeyAction.DisplayOff] = current.Hotkey,
                [TrayApp.HotkeyAction.CycleMode] = current.CycleModeHotkey,
                [TrayApp.HotkeyAction.QuickPanel] = current.QuickPanelHotkey,
            };
            var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>();
            TrayApp.PostSavePowerReconciliation? postSavePlan = null;

            var result = TrayApp.ImportSettingsCore(
                exportPath,
                () => current,
                edit =>
                {
                    var previous = current;
                    bool committed = false;
                    string? err = TrayApp.ChangeSettingsCore(
                        previous: previous,
                        edit: edit,
                        registerHotkey: (action, text) =>
                        {
                            if (string.IsNullOrWhiteSpace(text)) registered.Remove(action);
                            else registered[action] = text;
                            return true;
                        },
                        isHotkeyRegistered: action => registered.ContainsKey(action),
                        hotkeyStates: states,
                        installing: false,
                        currentUpdate: null,
                        currentUpdateState: UpdateUiState.Idle(),
                        trySave: next =>
                        {
                            current = next;
                            committed = true;
                            return true;
                        },
                        commitRuntime: (_, _, _, _) => { },
                        applyPostSave: (saved, _) => postSavePlan = TrayApp.PlanPostSavePowerReconciliation(previous, saved),
                        syncViews: () => { });
                    return (committed, err);
                });

            Assert.True(result.Success);
            Assert.False(result.IsWarning);
            Assert.Equal(
                new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: true, SyncKeepAwakeLock: true),
                postSavePlan);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportSettingsCore_com_auto_ativo_nao_reaplica_perfil_e_falha_ao_salvar_nao_reconcilia()
    {
        var dir = TempDir();
        var exportPath = Path.Combine(dir, "auto-reconcile.json");
        try
        {
            var exported = new Settings(
                Profile: "Desempenho",
                Auto: AutoRules.Default with { Enabled = true },
                BackgroundKeepScreenOn: true);
            SettingsStore.ExportPortable(exportPath, exported, "0.1.0");

            var current = new Settings(
                Profile: "Frio",
                Auto: AutoRules.Default with { Enabled = false },
                BackgroundKeepScreenOn: false);
            var registered = new Dictionary<TrayApp.HotkeyAction, string>
            {
                [TrayApp.HotkeyAction.DisplayOff] = current.Hotkey,
                [TrayApp.HotkeyAction.CycleMode] = current.CycleModeHotkey,
                [TrayApp.HotkeyAction.QuickPanel] = current.QuickPanelHotkey,
            };
            var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>();
            TrayApp.PostSavePowerReconciliation? postSavePlan = null;

            // Falha ao salvar não deve chamar applyPostSave
            var failedResult = TrayApp.ImportSettingsCore(
                exportPath,
                () => current,
                edit =>
                {
                    var previous = current;
                    string? err = TrayApp.ChangeSettingsCore(
                        previous: previous,
                        edit: edit,
                        registerHotkey: (action, text) =>
                        {
                            if (string.IsNullOrWhiteSpace(text)) registered.Remove(action);
                            else registered[action] = text;
                            return true;
                        },
                        isHotkeyRegistered: action => registered.ContainsKey(action),
                        hotkeyStates: states,
                        installing: false,
                        currentUpdate: null,
                        currentUpdateState: UpdateUiState.Idle(),
                        trySave: _ => false,
                        commitRuntime: (_, _, _, _) => { },
                        applyPostSave: (saved, _) => postSavePlan = TrayApp.PlanPostSavePowerReconciliation(previous, saved),
                        syncViews: () => { });
                    return (false, err);
                });

            Assert.False(failedResult.Success);
            Assert.Null(postSavePlan);

            // Ao salvar com Auto ativo, suprime ReapplySavedProfile mas mantém SyncKeepAwakeLock
            var okResult = TrayApp.ImportSettingsCore(
                exportPath,
                () => current,
                edit =>
                {
                    var previous = current;
                    bool committed = false;
                    string? err = TrayApp.ChangeSettingsCore(
                        previous: previous,
                        edit: edit,
                        registerHotkey: (action, text) =>
                        {
                            if (string.IsNullOrWhiteSpace(text)) registered.Remove(action);
                            else registered[action] = text;
                            return true;
                        },
                        isHotkeyRegistered: action => registered.ContainsKey(action),
                        hotkeyStates: states,
                        installing: false,
                        currentUpdate: null,
                        currentUpdateState: UpdateUiState.Idle(),
                        trySave: next =>
                        {
                            current = next;
                            committed = true;
                            return true;
                        },
                        commitRuntime: (_, _, _, _) => { },
                        applyPostSave: (saved, _) => postSavePlan = TrayApp.PlanPostSavePowerReconciliation(previous, saved),
                        syncViews: () => { });
                    return (committed, err);
                });

            Assert.True(okResult.Success);
            Assert.Equal(
                new TrayApp.PostSavePowerReconciliation(ReapplySavedProfile: false, SyncKeepAwakeLock: true),
                postSavePlan);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_Load_e_PortableBackup_limitam_PillOpacityPercent_e_mantem_compatibilidade_v1()
    {
        var dir = TempDir();
        try
        {
            Directory.CreateDirectory(dir);
            string settingsPath = Path.Combine(dir, "settings.json");
            File.WriteAllText(settingsPath, """{"PillOpacityPercent": 15}""");
            var store = new SettingsStore(settingsPath);
            var loadedLow = store.Load();
            Assert.Equal(SettingsStore.MinPillOpacityPercent, loadedLow.PillOpacityPercent);
            Assert.Equal("", loadedLow.CycleModeBackwardHotkey);
            Assert.Equal("", loadedLow.TogglePillHotkey);
            Assert.Equal("", loadedLow.ModeEconomiaHotkey);

            File.WriteAllText(settingsPath, """{"PillOpacityPercent": 200}""");
            Assert.Equal(SettingsStore.MaxPillOpacityPercent, store.Load().PillOpacityPercent);

            // Backup v1 legado sem os 10 novos atalhos nem PillOpacityPercent usa padrões seguros.
            string legacyV1 = """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.3.0",
                  "exportedAtUtc": "2026-12-20T00:00:00Z",
                  "settings": {
                    "Profile": "Frio",
                    "Hotkey": "Ctrl+Alt+D"
                  }
                }
                """;
            Assert.True(SettingsStore.TryParsePortableBackup(legacyV1, out var parsed, out var err), err);
            var merged = SettingsStore.MergePortableSettings(new Settings(), parsed!.Settings);
            Assert.Equal(SettingsStore.MaxPillOpacityPercent, merged.PillOpacityPercent);
            Assert.Equal("", merged.CycleModeBackwardHotkey);
            Assert.Equal("", merged.TogglePillHotkey);
            Assert.Equal("", merged.TogglePillClickThroughHotkey);
            Assert.Equal("", merged.ToggleBackgroundHotkey);
            Assert.Equal("", merged.ModeEconomiaHotkey);
            Assert.Equal("", merged.ModeMaximoHotkey);

            // Sanitização faz trim nos novos atalhos e limita PillOpacityPercent.
            var sanitized = SettingsStore.SanitizePortableSettings(new PortableSettings(
                PillOpacityPercent: 10,
                TogglePillHotkey: "  Ctrl+Alt+Shift+O  ",
                ModeFrioHotkey: "  F17  "));
            Assert.Equal(SettingsStore.MinPillOpacityPercent, sanitized.PillOpacityPercent);
            Assert.Equal("Ctrl+Alt+Shift+O", sanitized.TogglePillHotkey);
            Assert.Equal("F17", sanitized.ModeFrioHotkey);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SensorPollIntervalMs_e_limitado_em_Load_ToPortable_e_SanitizePortableSettings_e_usa_padrao_em_arquivos_antigos()
    {
        var dir = TempDir();
        var settingsPath = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            var store = new SettingsStore(settingsPath);

            // Arquivo antigo sem SensorPollIntervalMs usa o padrão de 1000 ms.
            File.WriteAllText(settingsPath, """{"ShowPill": true}""");
            Assert.Equal(SettingsStore.DefaultSensorPollIntervalMs, store.Load().SensorPollIntervalMs);

            // Valores fora da faixa (200..30000 ms) são limitados ao carregar.
            File.WriteAllText(settingsPath, """{"SensorPollIntervalMs": 50}""");
            Assert.Equal(SettingsStore.MinSensorPollIntervalMs, store.Load().SensorPollIntervalMs);

            File.WriteAllText(settingsPath, """{"SensorPollIntervalMs": 90000}""");
            Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, store.Load().SensorPollIntervalMs);

            // ToPortable e SanitizePortableSettings também limitam valores fora da faixa.
            Assert.Equal(SettingsStore.MinSensorPollIntervalMs, SettingsStore.ToPortable(new Settings(SensorPollIntervalMs: 10)).SensorPollIntervalMs);
            Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, SettingsStore.ToPortable(new Settings(SensorPollIntervalMs: 45000)).SensorPollIntervalMs);
            Assert.Equal(SettingsStore.MinSensorPollIntervalMs, SettingsStore.SanitizePortableSettings(new PortableSettings(SensorPollIntervalMs: 0)).SensorPollIntervalMs);
            Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, SettingsStore.SanitizePortableSettings(new PortableSettings(SensorPollIntervalMs: 120000)).SensorPollIntervalMs);

            // Backup v1 legado sem SensorPollIntervalMs assume 1000 ms ao importar.
            string legacyV1 = """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.3.0",
                  "exportedAtUtc": "2026-12-20T00:00:00Z",
                  "settings": {
                    "Profile": "Frio"
                  }
                }
                """;
            Assert.True(SettingsStore.TryParsePortableBackup(legacyV1, out var parsed, out var err), err);
            var merged = SettingsStore.MergePortableSettings(new Settings(SensorPollIntervalMs: 500), parsed!.Settings);
            Assert.Equal(SettingsStore.DefaultSensorPollIntervalMs, merged.SensorPollIntervalMs);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
