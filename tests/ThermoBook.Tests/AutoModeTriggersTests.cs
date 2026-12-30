using System.Windows.Forms;
using Microsoft.Win32;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class AutoModeTriggersTests
{
    [Fact]
    public void AutoMode_TargetDecision_respeita_precedencia_completa_com_bloqueio_inatividade_e_agendamento()
    {
        var customProfiles = new List<CustomPowerProfile>
        {
            new("Silencio", Turbo: 0, CpuMax: 60),
            new("Noite", Turbo: 0, CpuMax: 75),
        };
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            Programs: [new("ffmpeg", "Frio")],
            OnFullscreen: "Alto",
            OnExternalDisplay: "Eficiência",
            OnSessionLock: "Silencio",
            OnIdle: "Economia",
            IdleMinutes: 15,
            OnSchedule: "Noite",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00",
            ScheduleDays: null);

        var nightTime = new DateTime(2026, 12, 28, 23, 0, 0); // segunda-feira 23:00
        var dayTime = new DateTime(2026, 12, 28, 14, 0, 0);   // segunda-feira 14:00
        var idle15 = TimeSpan.FromMinutes(15);

        // 1. Proteção térmica vence tudo
        var thermal = AutoMode.TargetDecision(rules, onAc: true, hot: true, AutoMode.NormalizeSet(["ffmpeg"]), customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: true, userIdleDuration: idle15, localNow: nightTime);
        Assert.Equal("Frio", thermal.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ThermalProtection, thermal.Trigger);

        // 2. Regra de programa vence bloqueio, inatividade, tela cheia, monitor externo e agendamento
        var process = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.NormalizeSet(["ffmpeg.exe"]), customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: true, userIdleDuration: idle15, localNow: nightTime);
        Assert.Equal("Frio", process.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ProcessRule, process.Trigger);

        // 3. Bloqueio de sessão vence inatividade, tela cheia, monitor externo e agendamento
        var locked = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: true, userIdleDuration: idle15, localNow: nightTime);
        Assert.Equal("Silencio", locked.Mode?.Name);
        Assert.Equal(AutoModeTrigger.SessionLock, locked.Trigger);
        Assert.Equal("sessão bloqueada", locked.FormatReason());

        // 4. Inatividade vence tela cheia, monitor externo e agendamento
        var idle = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: false, userIdleDuration: idle15, localNow: nightTime);
        Assert.Equal("Economia", idle.Mode?.Name);
        Assert.Equal(AutoModeTrigger.UserIdle, idle.Trigger);
        Assert.Equal("inatividade", idle.FormatReason());

        // Inatividade abaixo do limite não dispara
        var almostIdle = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: false, userIdleDuration: TimeSpan.FromMinutes(14.9), localNow: nightTime);
        Assert.Equal("Alto", almostIdle.Mode?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, almostIdle.Trigger);

        // 5. Tela cheia vence monitor externo e agendamento
        var fullscreen = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: true, hasExternalDisplay: true, sessionLocked: false, userIdleDuration: TimeSpan.Zero, localNow: nightTime);
        Assert.Equal("Alto", fullscreen.Mode?.Name);
        Assert.Equal(AutoModeTrigger.FullscreenApp, fullscreen.Trigger);

        // 6. Monitor externo vence agendamento
        var external = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: false, hasExternalDisplay: true, sessionLocked: false, userIdleDuration: TimeSpan.Zero, localNow: nightTime);
        Assert.Equal("Eficiência", external.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ExternalDisplay, external.Trigger);

        // 7. Horário agendado vence padrão na tomada e na bateria
        var scheduled = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: false, hasExternalDisplay: false, sessionLocked: false, userIdleDuration: TimeSpan.Zero, localNow: nightTime);
        Assert.Equal("Noite", scheduled.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ScheduledWindow, scheduled.Trigger);
        Assert.Equal("horário agendado", scheduled.FormatReason());

        // 8. Fora do horário agendado, cai para tomada/bateria
        var ac = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: false, hasExternalDisplay: false, sessionLocked: false, userIdleDuration: TimeSpan.Zero, localNow: dayTime);
        Assert.Equal("Equilibrado", ac.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, ac.Trigger);

        var battery = AutoMode.TargetDecision(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles,
            fullscreenApp: false, hasExternalDisplay: false, sessionLocked: false, userIdleDuration: TimeSpan.Zero, localNow: dayTime);
        Assert.Equal("Economia", battery.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, battery.Trigger);
    }

    [Fact]
    public void AutoMode_DecideWithReason_preserva_troca_manual_ate_o_alvo_mudar()
    {
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            OnSessionLock: "Economia",
            OnIdle: "Frio",
            IdleMinutes: 5,
            OnSchedule: "Eficiência",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00");

        var auto = new AutoMode();
        var day = new DateTime(2026, 12, 28, 15, 0, 0);

        // Inicial na tomada
        var initial = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, localNow: day);
        Assert.Equal("Equilibrado", initial.Mode?.Name);

        // Bloqueia sessão -> Economia
        var locked = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, sessionLocked: true, localNow: day);
        Assert.Equal("Economia", locked.Mode?.Name);
        Assert.Equal(AutoModeTrigger.SessionLock, locked.Trigger);

        // Continua bloqueado -> não reaplica (respeita override manual)
        var stillLocked = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, sessionLocked: true, localNow: day);
        Assert.Null(stillLocked.Mode);
        Assert.Equal("Economia", auto.Wanted?.Name);

        // Desbloqueia -> volta para Equilibrado
        var unlocked = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, sessionLocked: false, localNow: day);
        Assert.Equal("Equilibrado", unlocked.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, unlocked.Trigger);

        // Fica inativo por 5 min -> Frio
        var idle = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet,
            userIdleDuration: TimeSpan.FromMinutes(5), localNow: day);
        Assert.Equal("Frio", idle.Mode?.Name);
        Assert.Equal(AutoModeTrigger.UserIdle, idle.Trigger);

        // Volta a mexer -> restaura Equilibrado
        var resumed = auto.DecideWithReason(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet,
            userIdleDuration: TimeSpan.Zero, localNow: day);
        Assert.Equal("Equilibrado", resumed.Mode?.Name);
    }

    [Fact]
    public void AutoMode_IsWithinSchedule_trata_janelas_diurnas_noturnas_e_dias_da_semana()
    {
        // Janela noturna de segunda a sexta (22:00 às 07:00)
        var weekdays = new List<DayOfWeek>
        {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
        };
        var overnight = new AutoRules(
            Enabled: true,
            OnSchedule: "Economia",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00",
            ScheduleDays: weekdays);

        // Sexta 21:59 -> fora; Sexta 22:00 -> dentro; Sexta 23:30 -> dentro
        Assert.False(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 25, 21, 59, 0))); // sexta
        Assert.True(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 25, 22, 0, 0)));   // sexta
        Assert.True(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 25, 23, 30, 0)));  // sexta

        // Sábado 02:00 -> dentro (continuação da janela de sexta); Sábado 07:00 -> fora (limite exclusivo)
        Assert.True(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 26, 2, 0, 0)));    // sábado
        Assert.False(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 26, 7, 0, 0)));   // sábado

        // Sábado 23:00 -> fora (sábado não selecionado); Domingo 02:00 -> fora; Segunda 02:00 -> fora (domingo não selecionado)
        Assert.False(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 26, 23, 0, 0)));  // sábado
        Assert.False(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 27, 2, 0, 0)));   // domingo
        Assert.False(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 28, 2, 0, 0)));   // segunda

        // Segunda 22:00 -> dentro
        Assert.True(AutoMode.IsWithinSchedule(overnight, new DateTime(2026, 12, 28, 22, 0, 0)));   // segunda

        // Janela diurna (09:00 às 18:00)
        var daytime = overnight with { ScheduleStart = "09:00", ScheduleEnd = "18:00" };
        Assert.False(AutoMode.IsWithinSchedule(daytime, new DateTime(2026, 12, 28, 8, 59, 0)));
        Assert.True(AutoMode.IsWithinSchedule(daytime, new DateTime(2026, 12, 28, 9, 0, 0)));
        Assert.True(AutoMode.IsWithinSchedule(daytime, new DateTime(2026, 12, 28, 17, 59, 0)));
        Assert.False(AutoMode.IsWithinSchedule(daytime, new DateTime(2026, 12, 28, 18, 0, 0)));

        // Início == fim, horário inválido ou lista vazia de dias nunca casam
        Assert.False(AutoMode.IsWithinSchedule(overnight with { ScheduleStart = "22:00", ScheduleEnd = "22:00" }, new DateTime(2026, 12, 28, 22, 0, 0)));
        Assert.False(AutoMode.IsWithinSchedule(overnight with { ScheduleStart = "99:99" }, new DateTime(2026, 12, 28, 23, 0, 0)));
        Assert.False(AutoMode.IsWithinSchedule(overnight with { ScheduleDays = [] }, new DateTime(2026, 12, 28, 23, 0, 0)));
    }

    [Fact]
    public void AutoMode_ClampIdleMinutes_limita_faixa_segura()
    {
        Assert.Equal(AutoMode.MinIdleMinutes, AutoMode.ClampIdleMinutes(-5));
        Assert.Equal(AutoMode.MinIdleMinutes, AutoMode.ClampIdleMinutes(0));
        Assert.Equal(15, AutoMode.ClampIdleMinutes(15));
        Assert.Equal(AutoMode.MaxIdleMinutes, AutoMode.ClampIdleMinutes(121));
        Assert.Equal(AutoMode.MaxIdleMinutes, AutoMode.ClampIdleMinutes(999));

        var rules = new AutoRules(Enabled: true, OnAc: "Equilibrado", OnIdle: "Economia", IdleMinutes: 0);
        var belowMin = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet,
            userIdleDuration: TimeSpan.FromSeconds(30));
        Assert.Equal(AutoModeTrigger.AcDefault, belowMin.Trigger);

        var atMin = AutoMode.TargetDecision(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet,
            userIdleDuration: TimeSpan.FromMinutes(1));
        Assert.Equal(AutoModeTrigger.UserIdle, atMin.Trigger);
    }

    [Fact]
    public void UserInactivityReader_ComputeIdleDuration_trata_wraparound_de_32_bits()
    {
        Assert.Equal(TimeSpan.Zero, UserInactivityReader.ComputeIdleDuration(10_000u, 10_000u));
        Assert.Equal(TimeSpan.FromMilliseconds(5_000), UserInactivityReader.ComputeIdleDuration(15_000u, 10_000u));
        // Wraparound de uint.MaxValue (0xFFFFFFFF -> 0x00000000)
        Assert.Equal(TimeSpan.FromMilliseconds(512), UserInactivityReader.ComputeIdleDuration(0x00000100u, 0xFFFFFF00u));
        Assert.Equal(TimeSpan.FromMilliseconds(1), UserInactivityReader.ComputeIdleDuration(0u, uint.MaxValue));
    }

    [Fact]
    public void BackgroundTimers_ShouldPollUserIdleAuto_so_ativa_quando_modo_automatico_e_inatividade_estao_configurados()
    {
        Assert.False(BackgroundTimers.ShouldPollUserIdleAuto(new Settings(Auto: null)));
        Assert.False(BackgroundTimers.ShouldPollUserIdleAuto(new Settings(Auto: new AutoRules(Enabled: false, OnIdle: "Economia"))));
        Assert.False(BackgroundTimers.ShouldPollUserIdleAuto(new Settings(Auto: new AutoRules(Enabled: true, OnIdle: null))));
        Assert.False(BackgroundTimers.ShouldPollUserIdleAuto(new Settings(Auto: new AutoRules(Enabled: true, OnIdle: "   "))));
        Assert.True(BackgroundTimers.ShouldPollUserIdleAuto(new Settings(Auto: new AutoRules(Enabled: true, OnIdle: "Economia"))));
    }

    [Fact]
    public void SystemActivityMonitor_notifica_onSessionLockChanged_inclusive_com_tela_desligada()
    {
        var modeTransitions = new List<(SystemActivityMode Prev, SystemActivityMode Curr)>();
        var lockEvents = new List<bool>();
        using var monitor = new SystemActivityMonitor(
            onPlanChanged: () => { },
            onModeChanged: (prev, curr) => modeTransitions.Add((prev, curr)),
            getActivePlan: () => Guid.Empty,
            createWindow: false,
            onPowerStatusChanged: null,
            onSessionLockChanged: locked => lockEvents.Add(locked));

        // Tela desliga -> Active -> Idle
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 0);
        Assert.Single(modeTransitions);
        Assert.Empty(lockEvents);

        // Sessão bloqueia com a tela já desligada -> Mode continua Idle, mas onSessionLockChanged dispara imediatamente
        monitor.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        Assert.True(monitor.SessionLocked);
        Assert.Single(modeTransitions);
        Assert.Equal([true], lockEvents);

        // Sessão desbloqueia com a tela ainda desligada -> onSessionLockChanged dispara imediatamente
        monitor.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
        Assert.False(monitor.SessionLocked);
        Assert.Equal([true, false], lockEvents);
    }

    [Fact]
    public void SettingsStore_carrega_settings_legado_e_higieniza_novos_gatilhos_no_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-autotrigger-tests", Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(dir, "settings.json");
        var backupPath = Path.Combine(dir, "backup.json");
        try
        {
            Directory.CreateDirectory(dir);

            // settings.json antigo sem os novos campos carrega com todos desabilitados por padrão
            File.WriteAllText(settingsPath, """{ "Auto": { "Enabled": true, "OnBattery": "Economia", "OnAc": "Equilibrado" } }""");
            var legacy = new SettingsStore(settingsPath).Load();
            Assert.NotNull(legacy.Auto);
            Assert.Null(legacy.Auto!.OnSessionLock);
            Assert.Null(legacy.Auto.OnIdle);
            Assert.Equal(AutoMode.DefaultIdleMinutes, legacy.Auto.IdleMinutes);
            Assert.Null(legacy.Auto.OnSchedule);
            Assert.Equal(AutoMode.DefaultScheduleStart, legacy.Auto.ScheduleStart);
            Assert.Equal(AutoMode.DefaultScheduleEnd, legacy.Auto.ScheduleEnd);
            Assert.Null(legacy.Auto.ScheduleDays);

            // SanitizePortableSettings normaliza valores válidos e higieniza desconhecidos/inválidos
            var validPortable = new PortableSettings(
                CustomProfiles: [new("Noite", Turbo: 0, CpuMax: 70)],
                Auto: new AutoRules(
                    Enabled: true,
                    OnBattery: "Economia",
                    OnAc: "Equilibrado",
                    OnSessionLock: "noite",
                    OnIdle: "economia",
                    IdleMinutes: 45,
                    OnSchedule: "noite",
                    ScheduleStart: "7:05",
                    ScheduleEnd: "23:30",
                    ScheduleDays: [DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Friday]));
            var sanitizedValid = SettingsStore.SanitizePortableSettings(validPortable);
            Assert.Equal("Noite", sanitizedValid.Auto?.OnSessionLock);
            Assert.Equal("Economia", sanitizedValid.Auto?.OnIdle);
            Assert.Equal(45, sanitizedValid.Auto?.IdleMinutes);
            Assert.Equal("Noite", sanitizedValid.Auto?.OnSchedule);
            Assert.Equal("07:05", sanitizedValid.Auto?.ScheduleStart);
            Assert.Equal("23:30", sanitizedValid.Auto?.ScheduleEnd);
            Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], sanitizedValid.Auto?.ScheduleDays);

            var invalidPortable = new PortableSettings(
                Auto: new AutoRules(
                    Enabled: true,
                    OnSessionLock: "Inexistente",
                    OnIdle: "Fantasma",
                    IdleMinutes: 999,
                    OnSchedule: "Desconhecido",
                    ScheduleStart: "25:99",
                    ScheduleEnd: "abc",
                    ScheduleDays: [(DayOfWeek)99, DayOfWeek.Wednesday]));
            var sanitizedInvalid = SettingsStore.SanitizePortableSettings(invalidPortable);
            Assert.Null(sanitizedInvalid.Auto?.OnSessionLock);
            Assert.Null(sanitizedInvalid.Auto?.OnIdle);
            Assert.Equal(AutoMode.MaxIdleMinutes, sanitizedInvalid.Auto?.IdleMinutes);
            Assert.Null(sanitizedInvalid.Auto?.OnSchedule);
            Assert.Equal(AutoMode.DefaultScheduleStart, sanitizedInvalid.Auto?.ScheduleStart);
            Assert.Equal(AutoMode.DefaultScheduleEnd, sanitizedInvalid.Auto?.ScheduleEnd);
            Assert.Equal([DayOfWeek.Wednesday], sanitizedInvalid.Auto?.ScheduleDays);

            // Round-trip de backup portável preserva todos os novos campos
            var source = new Settings(
                CustomProfiles: [new("Noite", Turbo: 0, CpuMax: 70)],
                Auto: new AutoRules(
                    Enabled: true,
                    OnBattery: "Economia",
                    OnAc: "Equilibrado",
                    OnSessionLock: "Noite",
                    OnIdle: "Economia",
                    IdleMinutes: 20,
                    OnSchedule: "Noite",
                    ScheduleStart: "22:30",
                    ScheduleEnd: "06:45",
                    ScheduleDays: [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]));
            SettingsStore.ExportPortable(backupPath, source, "0.8.0");
            Assert.True(SettingsStore.TryImportPortableFile(backupPath, new Settings(), out var imported, out var error), error);
            Assert.Equal("Noite", imported.Auto?.OnSessionLock);
            Assert.Equal("Economia", imported.Auto?.OnIdle);
            Assert.Equal(20, imported.Auto?.IdleMinutes);
            Assert.Equal("Noite", imported.Auto?.OnSchedule);
            Assert.Equal("22:30", imported.Auto?.ScheduleStart);
            Assert.Equal("06:45", imported.Auto?.ScheduleEnd);
            Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday], imported.Auto?.ScheduleDays);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PowerService_renomear_impacto_confirmacao_e_excluir_atualizam_bloqueio_inatividade_e_agendamento()
    {
        var initial = new Settings(
            CustomProfiles: [new("Noite", Turbo: 0, CpuMax: 70)],
            Auto: new AutoRules(
                Enabled: true,
                OnBattery: "Economia",
                OnAc: "Equilibrado",
                OnSessionLock: "noite",
                OnIdle: "NOITE",
                OnSchedule: "Noite"));

        var impact = PowerService.GetCustomProfileAutoImpact(initial, "Noite");
        Assert.True(impact.HasAny);
        Assert.True(impact.OnSessionLock);
        Assert.True(impact.OnIdle);
        Assert.True(impact.OnSchedule);

        string confirmation = PowerService.FormatDeleteCustomProfileConfirmation("Noite", impact);
        Assert.Contains("Ao bloquear a sessão", confirmation);
        Assert.Contains("Após inatividade", confirmation);
        Assert.Contains("Em horário agendado", confirmation);

        var (renamed, _, error) = PowerService.SaveCustomProfile(initial, "SilenciosoPlus", turbo: 0, cpuMax: 70, replaceName: "Noite");
        Assert.Null(error);
        Assert.Equal("SilenciosoPlus", renamed.Auto?.OnSessionLock);
        Assert.Equal("SilenciosoPlus", renamed.Auto?.OnIdle);
        Assert.Equal("SilenciosoPlus", renamed.Auto?.OnSchedule);

        var (deleted, removed) = PowerService.DeleteCustomProfile(renamed, "SilenciosoPlus");
        Assert.True(removed);
        Assert.Null(deleted.Auto?.OnSessionLock);
        Assert.Null(deleted.Auto?.OnIdle);
        Assert.Null(deleted.Auto?.OnSchedule);
    }

    [Fact]
    public void SettingsPage_exibe_controles_acessiveis_e_persiste_bloqueio_inatividade_e_agendamento()
    {
        var current = new Settings(
            CustomProfiles: [new("Noite", Turbo: 0, CpuMax: 70)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado"));

        using var page = new SettingsPage(
            edit =>
            {
                current = edit(current);
                return null;
            },
            _ => { });

        page.Show(current, startup: false);

        // Nomes acessíveis em português
        Assert.Equal("Modo ao bloquear a sessão", page.OnSessionLock.AccessibleName);
        Assert.Equal("Modo após inatividade", page.OnIdle.AccessibleName);
        Assert.Equal("Tempo de inatividade em minutos", page.IdleMinutes.AccessibleName);
        Assert.Equal("Modo no horário agendado", page.OnSchedule.AccessibleName);
        Assert.Equal("Hora de início do horário agendado", page.ScheduleStartHour.AccessibleName);
        Assert.Equal("Minuto de início do horário agendado", page.ScheduleStartMinute.AccessibleName);
        Assert.Equal("Hora de fim do horário agendado", page.ScheduleEndHour.AccessibleName);
        Assert.Equal("Minuto de fim do horário agendado", page.ScheduleEndMinute.AccessibleName);
        Assert.Equal(7, page.ScheduleDayChecks.Count);
        Assert.All(page.ScheduleDayChecks.Values, cb => Assert.False(string.IsNullOrWhiteSpace(cb.AccessibleName)));

        // Seletores populam perfis personalizados e persistem
        Assert.Contains("Noite", page.OnSessionLock.Items.Cast<string>());
        Assert.Contains("Noite", page.OnIdle.Items.Cast<string>());
        Assert.Contains("Noite", page.OnSchedule.Items.Cast<string>());

        Assert.False(page.IdleMinutes.Enabled);
        Assert.False(page.ScheduleStartHour.Enabled);
        Assert.False(page.ScheduleStartMinute.Enabled);
        Assert.False(page.ScheduleEndHour.Enabled);
        Assert.False(page.ScheduleEndMinute.Enabled);
        Assert.All(page.ScheduleDayChecks.Values, cb => Assert.False(cb.Enabled));

        page.OnSessionLock.SelectedItem = "Noite";
        Assert.Equal("Noite", current.Auto?.OnSessionLock);

        page.OnIdle.SelectedItem = "Economia";
        Assert.Equal("Economia", current.Auto?.OnIdle);
        Assert.True(page.IdleMinutes.Enabled);

        page.IdleMinutes.Value = 25;
        page.FlushNumericDebounceForTest();
        Assert.Equal(25, current.Auto?.IdleMinutes);

        page.OnSchedule.SelectedItem = "Noite";
        Assert.Equal("Noite", current.Auto?.OnSchedule);
        Assert.True(page.ScheduleStartHour.Enabled);
        Assert.True(page.ScheduleStartMinute.Enabled);
        Assert.True(page.ScheduleEndHour.Enabled);
        Assert.True(page.ScheduleEndMinute.Enabled);
        Assert.All(page.ScheduleDayChecks.Values, cb => Assert.True(cb.Enabled));

        page.ScheduleStartHour.Value = 21;
        page.ScheduleStartMinute.Value = 30;
        page.ScheduleEndHour.Value = 6;
        page.ScheduleEndMinute.Value = 15;
        page.FlushNumericDebounceForTest();
        Assert.Equal("21:30", current.Auto?.ScheduleStart);
        Assert.Equal("06:15", current.Auto?.ScheduleEnd);

        // Desmarcar domingo persiste lista parcial; remarcar restaura null (todos os dias)
        page.ScheduleDayChecks[DayOfWeek.Sunday].Checked = false;
        Assert.NotNull(current.Auto?.ScheduleDays);
        Assert.DoesNotContain(DayOfWeek.Sunday, current.Auto!.ScheduleDays!);
        Assert.Equal(6, current.Auto.ScheduleDays!.Count);

        page.ScheduleDayChecks[DayOfWeek.Sunday].Checked = true;
        Assert.Null(current.Auto?.ScheduleDays);
    }
}
