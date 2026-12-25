using System.Text.Json;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class KeepAwakeAndAutoLeaseTests
{
    [Fact]
    public void KeepAwakeLock_adquire_e_libera_sem_chamadas_redundantes()
    {
        var calls = new List<uint>();
        var lockSvc = new KeepAwakeLock(flags =>
        {
            calls.Add(flags);
            return KeepAwakeLock.ES_CONTINUOUS;
        });

        Assert.False(lockSvc.IsHoldingDisplayLock);
        Assert.True(lockSvc.Sync(false));
        Assert.Empty(calls);

        Assert.True(lockSvc.Sync(true));
        Assert.True(lockSvc.IsHoldingDisplayLock);
        Assert.Single(calls, KeepAwakeLock.ES_CONTINUOUS | KeepAwakeLock.ES_DISPLAY_REQUIRED);

        // Segunda chamada idempotente não aciona P/Invoke novamente
        Assert.True(lockSvc.Sync(true));
        Assert.Single(calls);

        lockSvc.Release();
        Assert.False(lockSvc.IsHoldingDisplayLock);
        Assert.Equal(2, calls.Count);
        Assert.Equal(KeepAwakeLock.ES_CONTINUOUS, calls[1]);

        // Release idempotente quando já solto
        lockSvc.Release();
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public void KeepAwakeLock_falha_no_Win32_preserva_estado_anterior()
    {
        var lockSvc = new KeepAwakeLock(_ => 0);

        Assert.False(lockSvc.Sync(true));
        Assert.False(lockSvc.IsHoldingDisplayLock);
    }

    [Fact]
    public void ResolveClockTargetUtc_calcula_mesmo_dia_e_vira_meia_noite()
    {
        var tz = TimeZoneInfo.Utc;
        var nowUtc = new DateTime(2026, 6, 15, 22, 30, 0, DateTimeKind.Utc);

        var sameDay = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(23, 15), nowUtc, tz);
        Assert.Equal(new DateTime(2026, 6, 15, 23, 15, 0, DateTimeKind.Utc), sameDay);

        // Horário anterior ao atual deve rolar para o dia seguinte
        var nextDay = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(2, 0), nowUtc, tz);
        Assert.Equal(new DateTime(2026, 6, 16, 2, 0, 0, DateTimeKind.Utc), nextDay);

        // Horário igual ao atual também rola para amanhã
        var exactNow = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(22, 30), nowUtc, tz);
        Assert.Equal(new DateTime(2026, 6, 16, 22, 30, 0, DateTimeKind.Utc), exactNow);
    }

    [Fact]
    public void ResolveClockTargetUtc_avanca_lacuna_de_horario_de_verao_no_mesmo_dia_e_na_virada()
    {
        var dstZone = CreateStandardDstZone();

        // Mesmo dia: 01:30 local (06:30 UTC) antes da lacuna 02:00..02:59 -> 02:30 avança para 03:00 local (07:00 UTC)
        var beforeGapUtc = new DateTime(2026, 3, 8, 6, 30, 0, DateTimeKind.Utc);
        var sameDayGap = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(2, 30), beforeGapUtc, dstZone);
        Assert.Equal(new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc), sameDayGap);
        Assert.Equal("03:00", BackgroundMode.FormatLocalEndTime(sameDayGap, dstZone));

        // Mesmo dia já em 03:00 local (07:00 UTC): 02:30 ajustado (03:00) não é futuro, então rola para amanhã 02:30 (UTC-4 = 06:30 UTC)
        var atGapEndUtc = new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc);
        var rolledAfterGap = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(2, 30), atGapEndUtc, dstZone);
        Assert.Equal(new DateTime(2026, 3, 9, 6, 30, 0, DateTimeKind.Utc), rolledAfterGap);
        Assert.Equal("02:30", BackgroundMode.FormatLocalEndTime(rolledAfterGap, dstZone));

        // Virada de dia entrando na lacuna: 2026-03-07 22:30 local (2026-03-08 03:30 UTC) -> alvo 02:30 do dia seguinte avança para 03:00
        var eveBeforeGapUtc = new DateTime(2026, 3, 8, 3, 30, 0, DateTimeKind.Utc);
        var nextDayGap = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(2, 30), eveBeforeGapUtc, dstZone);
        Assert.Equal(new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc), nextDayGap);
        Assert.Equal("03:00", BackgroundMode.FormatLocalEndTime(nextDayGap, dstZone));
    }

    [Fact]
    public void ResolveClockTargetUtc_trata_deslocamento_nao_padrao_de_30_minutos()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 10, day: 4);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 4, day: 5);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromMinutes(30),
            start,
            end);
        var halfHourDst = TimeZoneInfo.CreateCustomTimeZone(
            "Test-DST-30m",
            TimeSpan.FromHours(10).Add(TimeSpan.FromMinutes(30)),
            "Test DST 30m",
            "Test Standard 30m",
            "Test Daylight 30m",
            [rule]);

        // 2026-10-04 01:30 local (+10:30 = 2026-10-03 15:00 UTC); lacuna 02:00..02:29 -> 02:15 avança para 02:30 (+11:00 = 15:30 UTC)
        var beforeGapUtc = new DateTime(2026, 10, 3, 15, 0, 0, DateTimeKind.Utc);
        var resolved = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(2, 15), beforeGapUtc, halfHourDst);
        Assert.Equal(new DateTime(2026, 10, 3, 15, 30, 0, DateTimeKind.Utc), resolved);
        Assert.Equal("02:30", BackgroundMode.FormatLocalEndTime(resolved, halfHourDst));
    }

    [Fact]
    public void ResolveClockTargetUtc_resolve_hora_ambigua_no_fim_do_horario_de_verao()
    {
        var dstZone = CreateStandardDstZone();

        // Antes da primeira ocorrência de 01:30 (00:30 EDT = 04:30 UTC) -> escolhe a primeira ocorrência (01:30 EDT = 05:30 UTC)
        var beforeOverlapUtc = new DateTime(2026, 11, 1, 4, 30, 0, DateTimeKind.Utc);
        var firstOccurrence = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(1, 30), beforeOverlapUtc, dstZone);
        Assert.Equal(new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc), firstOccurrence);
        Assert.Equal("01:30", BackgroundMode.FormatLocalEndTime(firstOccurrence, dstZone));

        // Após a primeira ocorrência (01:45 EDT = 05:45 UTC) -> escolhe a segunda ocorrência do mesmo dia (01:30 EST = 06:30 UTC), sem pular para amanhã
        var betweenOccurrencesUtc = new DateTime(2026, 11, 1, 5, 45, 0, DateTimeKind.Utc);
        var secondOccurrence = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(1, 30), betweenOccurrencesUtc, dstZone);
        Assert.Equal(new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc), secondOccurrence);
        Assert.Equal("01:30", BackgroundMode.FormatLocalEndTime(secondOccurrence, dstZone));

        // Exatamente na primeira ocorrência (01:30 EDT = 05:30 UTC) -> escolhe a segunda ocorrência do mesmo dia (06:30 UTC)
        var atFirstOccurrenceUtc = new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc);
        var fromFirstToSecond = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(1, 30), atFirstOccurrenceUtc, dstZone);
        Assert.Equal(new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc), fromFirstToSecond);

        // Na segunda ocorrência (01:30 EST = 06:30 UTC) -> ambas de hoje passaram, então rola para amanhã (2026-11-02 01:30 EST = 06:30 UTC)
        var atSecondOccurrenceUtc = new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc);
        var rolledNextDay = BackgroundMode.ResolveClockTargetUtc(new TimeOnly(1, 30), atSecondOccurrenceUtc, dstZone);
        Assert.Equal(new DateTime(2026, 11, 2, 6, 30, 0, DateTimeKind.Utc), rolledNextDay);
        Assert.Equal("01:30", BackgroundMode.FormatLocalEndTime(rolledNextDay, dstZone));
    }

    private static TimeZoneInfo CreateStandardDstZone()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 3, day: 8);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 11, day: 1);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromHours(1),
            start,
            end);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Test-DST-1h",
            TimeSpan.FromHours(-5),
            "Test DST 1h",
            "Test Standard",
            "Test Daylight",
            [rule]);
    }

    [Fact]
    public void BuildMenuEntries_inclui_horario_personalizado_e_manter_tela_quando_habilitados()
    {
        var now = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        var entries = BackgroundMode.BuildMenuEntries(
            isOn: true,
            untilUtc: now.AddMinutes(45),
            nowUtc: now,
            includeCustomTimer: true,
            includeKeepScreenOn: true,
            keepScreenOn: true);

        Assert.Contains(entries, e => e.Kind == BackgroundMenuItemKind.CustomTimer);
        var keepEntry = Assert.Single(entries, e => e.Kind == BackgroundMenuItemKind.KeepScreenOn);
        Assert.True(keepEntry.Checked);
    }

    [Fact]
    public void FormatToolTip_exibe_tela_ligada_e_processo_automatico()
    {
        var now = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        string tipAuto = BackgroundMode.FormatToolTip(
            isOn: true,
            untilUtc: null,
            nowUtc: now,
            timeZone: TimeZoneInfo.Utc,
            keepScreenOn: true,
            isAutoProcessLease: true,
            autoProcessName: "obs64");

        Assert.Contains("automático: obs64", tipAuto, StringComparison.Ordinal);
        Assert.Contains("tela ligada", tipAuto, StringComparison.Ordinal);

        string tipManual = BackgroundMode.FormatToolTip(
            isOn: true,
            untilUtc: now.AddMinutes(30),
            nowUtc: now,
            timeZone: TimeZoneInfo.Utc,
            keepScreenOn: true);

        Assert.Contains("30 min", tipManual, StringComparison.Ordinal);
        Assert.Contains("tela ligada", tipManual, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoMode_EvaluateKeepAwake_escolhe_regra_ativa_e_combina_KeepScreenOn()
    {
        var rules = new AutoRules(
            Enabled: true,
            Programs:
            [
                new ProgramRule("chrome", "Frio", KeepAwake: false, KeepScreenOn: false),
                new ProgramRule("ffmpeg.exe", null, KeepAwake: true, KeepScreenOn: false),
                new ProgramRule("obs64", "Máximo", KeepAwake: true, KeepScreenOn: true),
            ]);

        var none = AutoMode.EvaluateKeepAwake(rules, new HashSet<string>(["chrome", "notepad"], StringComparer.OrdinalIgnoreCase));
        Assert.False(none.KeepAwake);
        Assert.False(none.KeepScreenOn);
        Assert.Null(none.ProcessName);

        var awakeOnly = AutoMode.EvaluateKeepAwake(rules, new HashSet<string>(["ffmpeg"], StringComparer.OrdinalIgnoreCase));
        Assert.True(awakeOnly.KeepAwake);
        Assert.False(awakeOnly.KeepScreenOn);
        Assert.Equal("ffmpeg.exe", awakeOnly.ProcessName);

        var both = AutoMode.EvaluateKeepAwake(rules, new HashSet<string>(["ffmpeg", "obs64"], StringComparer.OrdinalIgnoreCase));
        Assert.True(both.KeepAwake);
        Assert.True(both.KeepScreenOn);
        Assert.Equal("ffmpeg.exe", both.ProcessName);
    }

    [Fact]
    public void BackgroundLeaseCoordinator_ativa_e_libera_lease_sem_sobrescrever_segundo_plano_manual()
    {
        var coord = new BackgroundLeaseCoordinator();
        var obsDecision = new KeepAwakeDecision(true, true, "obs64");

        // Quando manual já está ativo, o coordenador não assume o lease nem desliga depois
        var manualActive = coord.Reconcile(
            backgroundCurrentlyOn: true,
            obsDecision);
        Assert.Equal(BackgroundLeaseAction.None, manualActive);
        Assert.False(coord.IsAutoLeaseActive);

        // Sem manual ativo, o processo solicita ativação sem mutar o estado antes da confirmação
        var activate = coord.Reconcile(
            backgroundCurrentlyOn: false,
            obsDecision);
        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, activate);
        Assert.False(coord.IsAutoLeaseActive);
        Assert.False(coord.AutoKeepScreenOn);
        Assert.Null(coord.AutoProcessName);

        coord.CommitAutoLeaseActivated(obsDecision);
        Assert.True(coord.IsAutoLeaseActive);
        Assert.True(coord.AutoKeepScreenOn);
        Assert.Equal("obs64", coord.AutoProcessName);

        // Enquanto continua rodando com o mesmo estado, nenhuma ação
        var steady = coord.Reconcile(
            backgroundCurrentlyOn: true,
            obsDecision);
        Assert.Equal(BackgroundLeaseAction.None, steady);

        // Mudança apenas em KeepScreenOn atualiza metadados sem reativar
        var update = coord.Reconcile(
            backgroundCurrentlyOn: true,
            new KeepAwakeDecision(true, false, "ffmpeg"));
        Assert.Equal(BackgroundLeaseAction.None, update);
        Assert.False(coord.AutoKeepScreenOn);
        Assert.Equal("ffmpeg", coord.AutoProcessName);

        // Quando processo encerra, solicita liberação sem limpar estado antes da confirmação
        var release = coord.Reconcile(
            backgroundCurrentlyOn: true,
            default);
        Assert.Equal(BackgroundLeaseAction.ReleaseAutoLease, release);
        Assert.True(coord.IsAutoLeaseActive);
        Assert.Equal("ffmpeg", coord.AutoProcessName);

        coord.CommitAutoLeaseReleased();
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
        Assert.False(coord.AutoKeepScreenOn);
    }

    [Fact]
    public void BackgroundLeaseCoordinator_falha_na_ativacao_permanece_inativo_e_tenta_novamente()
    {
        var coord = new BackgroundLeaseCoordinator();
        var decision = new KeepAwakeDecision(true, true, "obs64");

        // Primeira tentativa falha (sem chamar CommitAutoLeaseActivated): estado continua inativo
        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, coord.Reconcile(backgroundCurrentlyOn: false, decision));
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
        Assert.False(coord.AutoKeepScreenOn);

        // Ciclo seguinte volta a solicitar ativação até a gravação no plano suceder
        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, coord.Reconcile(backgroundCurrentlyOn: false, decision));
        coord.CommitAutoLeaseActivated(decision);
        Assert.True(coord.IsAutoLeaseActive);
        Assert.Equal("obs64", coord.AutoProcessName);
        Assert.True(coord.AutoKeepScreenOn);
    }

    [Fact]
    public void BackgroundLeaseCoordinator_falha_na_liberacao_mantem_lease_ativo_e_tenta_novamente()
    {
        var coord = new BackgroundLeaseCoordinator();
        var decision = new KeepAwakeDecision(true, true, "obs64");

        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, coord.Reconcile(backgroundCurrentlyOn: false, decision));
        coord.CommitAutoLeaseActivated(decision);

        // Processo encerra, mas DisableBackground falha (sem CommitAutoLeaseReleased)
        Assert.Equal(BackgroundLeaseAction.ReleaseAutoLease, coord.Reconcile(backgroundCurrentlyOn: true, default));
        Assert.True(coord.IsAutoLeaseActive);
        Assert.Equal("obs64", coord.AutoProcessName);
        Assert.True(coord.AutoKeepScreenOn);

        // Ciclo seguinte NÃO interpreta como sessão manual; volta a tentar liberar o lease
        Assert.Equal(BackgroundLeaseAction.ReleaseAutoLease, coord.Reconcile(backgroundCurrentlyOn: true, default));
        coord.CommitAutoLeaseReleased();
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
        Assert.False(coord.AutoKeepScreenOn);
    }

    [Fact]
    public void BackgroundLeaseCoordinator_falha_ao_desligar_manualmente_preserva_lease_e_recupera_no_proximo_ciclo()
    {
        var coord = new BackgroundLeaseCoordinator();
        var decision = new KeepAwakeDecision(true, false, "ffmpeg");

        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, coord.Reconcile(backgroundCurrentlyOn: false, decision));
        coord.CommitAutoLeaseActivated(decision);

        // Simula falha em SetBackground(enable: false): DisableBackground falha, logo NotifySessionStopped não é chamado
        // e o plano de energia continua ligado (backgroundCurrentlyOn: true).
        Assert.True(coord.IsAutoLeaseActive);

        // Quando o processo encerra, o coordenador ainda sabe que é auto-lease e consegue liberar normalmente
        Assert.Equal(BackgroundLeaseAction.ReleaseAutoLease, coord.Reconcile(backgroundCurrentlyOn: true, default));
        coord.CommitAutoLeaseReleased();
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
    }

    [Fact]
    public void BackgroundLeaseCoordinator_limpa_lease_obsoleto_imediatamente_quando_segundo_plano_ja_esta_desligado()
    {
        var coord = new BackgroundLeaseCoordinator();
        var decision = new KeepAwakeDecision(true, true, "obs64");

        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, coord.Reconcile(backgroundCurrentlyOn: false, decision));
        coord.CommitAutoLeaseActivated(decision);

        // Sem escrita de plano necessária (backgroundCurrentlyOn já é false), Reconcile limpa imediatamente
        Assert.Equal(BackgroundLeaseAction.None, coord.Reconcile(backgroundCurrentlyOn: false, default));
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
        Assert.False(coord.AutoKeepScreenOn);
    }

    [Fact]
    public void BackgroundTimers_ShouldPollProcesses_ativa_para_regra_somente_KeepAwake()
    {
        var s = new Settings(Auto: new AutoRules(Enabled: true, Programs: [new ProgramRule("ffmpeg", null, KeepAwake: true)]));
        Assert.True(BackgroundTimers.ShouldPollProcesses(s));

        var disabled = new Settings(Auto: new AutoRules(Enabled: true, Programs: [new ProgramRule("ffmpeg", null, KeepAwake: false)]));
        Assert.False(BackgroundTimers.ShouldPollProcesses(disabled));
    }

    [Fact]
    public void Settings_desserializa_json_antigo_sem_campos_novos_com_padroes_seguros()
    {
        const string legacyJson = """
        {
          "Profile": "Frio",
          "Auto": {
            "Enabled": true,
            "Programs": [
              { "Process": "game", "Mode": "Máximo" }
            ]
          }
        }
        """;

        var loaded = JsonSerializer.Deserialize<Settings>(legacyJson);
        Assert.NotNull(loaded);
        Assert.False(loaded.BackgroundKeepScreenOn);
        Assert.False(loaded.BackgroundIsAutoLease);
        var rule = Assert.Single(loaded.Auto!.Programs!);
        Assert.Equal("game", rule.Process);
        Assert.Equal("Máximo", rule.Mode);
        Assert.False(rule.KeepAwake);
        Assert.False(rule.KeepScreenOn);
    }

    [Fact]
    public void BackgroundMode_persiste_BackgroundIsAutoLease_e_limpa_ao_desligar()
    {
        var plan = Guid.NewGuid();
        var saved = new List<Settings>();
        var settings = BackgroundMode.Enable(
            new Settings(),
            plan,
            read: (_, _, _) => (1u, 2u),
            write: (_, _, _, _, _) => true,
            save: s => saved.Add(s),
            duration: null,
            isAutoLease: true);

        Assert.True(BackgroundMode.IsOn(settings));
        Assert.True(settings.BackgroundIsAutoLease);

        // Restaura no encerramento quando é auto-lease
        int writes = 0;
        var afterExit = TrayApp.RestoreAutoLeaseOnExitCore(
            settings,
            isAutoLeaseActive: true,
            writePlan: (_, _, _, _, _) => { writes++; return true; },
            save: s => saved.Add(s));

        Assert.False(BackgroundMode.IsOn(afterExit));
        Assert.False(afterExit.BackgroundIsAutoLease);
        Assert.True(writes > 0);
    }

    [Fact]
    public void RestoreAutoLeaseOnExitCore_e_ReconcileStartupBackgroundCore_preservam_sessao_manual_e_limpam_lease_orfao()
    {
        var plan = Guid.NewGuid();
        var manual = BackgroundMode.Enable(
            new Settings(),
            plan,
            read: (_, _, _) => (1u, 2u),
            write: (_, _, _, _, _) => true,
            save: _ => { },
            duration: null,
            isAutoLease: false);

        Assert.False(manual.BackgroundIsAutoLease);

        // Sessão manual não é desligada ao encerrar
        int exitWrites = 0;
        var manualAfterExit = TrayApp.RestoreAutoLeaseOnExitCore(
            manual,
            isAutoLeaseActive: false,
            writePlan: (_, _, _, _, _) => { exitWrites++; return true; },
            save: _ => { });
        Assert.True(BackgroundMode.IsOn(manualAfterExit));
        Assert.Equal(0, exitWrites);

        // Inicialização reaplica sessão manual e limpa auto-lease órfão
        int expired = 0, disabledAuto = 0, reapplied = 0;
        TrayApp.ReconcileStartupBackgroundCore(manual, () => expired++, () => disabledAuto++, () => reapplied++);
        Assert.Equal((0, 0, 1), (expired, disabledAuto, reapplied));

        var staleAuto = manual with { BackgroundIsAutoLease = true };
        TrayApp.ReconcileStartupBackgroundCore(staleAuto, () => expired++, () => disabledAuto++, () => reapplied++);
        Assert.Equal((0, 1, 1), (expired, disabledAuto, reapplied));
    }

    [Fact]
    public void ShouldResetDisplayLockOnActivityChange_retorna_true_apenas_em_Active()
    {
        Assert.True(TrayApp.ShouldResetDisplayLockOnActivityChange(SystemActivityMode.Active));
        Assert.False(TrayApp.ShouldResetDisplayLockOnActivityChange(SystemActivityMode.Idle));
        Assert.False(TrayApp.ShouldResetDisplayLockOnActivityChange(SystemActivityMode.Suspended));
    }

    [Fact]
    public void AutoLease_persiste_marcador_ao_ligar_preserva_em_troca_de_plano_e_limpa_ao_desligar()
    {
        var p1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var p2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var sys = new FakePowerSystem(
            (p1, PowerService.LidAction, 1, 2),
            (p1, PowerService.StandbyIdle, 900, 300),
            (p1, PowerService.HibernateIdle, 3600, 1800),
            (p2, PowerService.LidAction, 3, 2),
            (p2, PowerService.StandbyIdle, 600, 120),
            (p2, PowerService.HibernateIdle, 1800, 900));

        var s = BackgroundMode.Enable(new Settings(), p1, sys.Read, sys.Write, sys.Save, duration: null, isAutoLease: true);
        Assert.True(BackgroundMode.IsOn(s));
        Assert.True(BackgroundMode.IsAutoLease(s));
        Assert.True(s.BackgroundIsAutoLease);
        Assert.Null(s.BackgroundUntilUtc);
        Assert.Equal((0u, 0u), sys.Values[(p1, PowerService.LidAction)]);
        Assert.Equal((0u, 0u), sys.Values[(p1, PowerService.StandbyIdle)]);

        // Reaplicar em outro plano de energia preserva o marcador BackgroundIsAutoLease
        s = BackgroundMode.EnableUntil(s, p2, sys.Read, sys.Write, sys.Save, s.BackgroundUntilUtc, isAutoLease: s.BackgroundIsAutoLease);
        Assert.True(BackgroundMode.IsAutoLease(s));
        Assert.True(s.BackgroundIsAutoLease);
        Assert.Equal(2, s.BackgroundPlans!.Count);
        Assert.Equal((0u, 0u), sys.Values[(p2, PowerService.LidAction)]);

        // Desligar restaura todos os planos e limpa BackgroundIsAutoLease
        s = BackgroundMode.Disable(s, sys.Write, sys.Save);
        Assert.False(BackgroundMode.IsOn(s));
        Assert.False(BackgroundMode.IsAutoLease(s));
        Assert.False(s.BackgroundIsAutoLease);
        Assert.Null(s.BackgroundPlans);
        Assert.Equal((1u, 2u), sys.Values[(p1, PowerService.LidAction)]);
        Assert.Equal((900u, 300u), sys.Values[(p1, PowerService.StandbyIdle)]);
        Assert.Equal((3600u, 1800u), sys.Values[(p1, PowerService.HibernateIdle)]);
        Assert.Equal((3u, 2u), sys.Values[(p2, PowerService.LidAction)]);
        Assert.Equal((600u, 120u), sys.Values[(p2, PowerService.StandbyIdle)]);
        Assert.Equal((1800u, 900u), sys.Values[(p2, PowerService.HibernateIdle)]);
    }

    [Fact]
    public void AutoLease_tomada_manual_indefinida_limpa_marcador_sem_sobrescrever_snapshot()
    {
        var p1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var sys = new FakePowerSystem(
            (p1, PowerService.LidAction, 1, 2),
            (p1, PowerService.StandbyIdle, 900, 300),
            (p1, PowerService.HibernateIdle, 3600, 1800));

        var auto = BackgroundMode.Enable(new Settings(), p1, sys.Read, sys.Write, sys.Save, duration: null, isAutoLease: true);
        Assert.True(BackgroundMode.IsAutoLease(auto));
        Assert.Single(sys.Saves);

        // Usuário assume manualmente em modo indefinido (isAutoLease: false, duration: null)
        var manual = BackgroundMode.Enable(auto, p1, sys.Read, sys.Write, sys.Save, duration: null);
        Assert.True(BackgroundMode.IsOn(manual));
        Assert.False(BackgroundMode.IsAutoLease(manual));
        Assert.False(manual.BackgroundIsAutoLease);
        Assert.Null(manual.BackgroundUntilUtc);
        Assert.Equal(2, sys.Saves.Count);
        Assert.False(sys.Saves[1].BackgroundIsAutoLease);
        Assert.Equal(new PairValue(1, 2), manual.BackgroundPlans![p1.ToString()]["lid"]);

        // Desligar continua restaurando os valores originais anteriores ao auto-lease
        var off = BackgroundMode.Disable(manual, sys.Write, sys.Save);
        Assert.False(BackgroundMode.IsOn(off));
        Assert.Equal((1u, 2u), sys.Values[(p1, PowerService.LidAction)]);
        Assert.Equal((900u, 300u), sys.Values[(p1, PowerService.StandbyIdle)]);
        Assert.Equal((3600u, 1800u), sys.Values[(p1, PowerService.HibernateIdle)]);
    }

    [Fact]
    public void Settings_json_legado_com_BackgroundPlans_desserializa_como_sessao_manual()
    {
        const string legacyActiveJson = """
        {
          "BackgroundPlans": {
            "11111111-1111-1111-1111-111111111111": {
              "lid": { "Ac": 1, "Dc": 2 },
              "standby": { "Ac": 900, "Dc": 300 },
              "hibernate": { "Ac": 3600, "Dc": 1800 }
            }
          }
        }
        """;

        var loaded = JsonSerializer.Deserialize<Settings>(legacyActiveJson);
        Assert.NotNull(loaded);
        Assert.True(BackgroundMode.IsOn(loaded));
        Assert.False(loaded.BackgroundIsAutoLease);
        Assert.False(BackgroundMode.IsAutoLease(loaded));

        // IsAutoLease também deve ser falso se BackgroundPlans for nulo mesmo com a flag true
        var orphanFlag = new Settings(BackgroundPlans: null, BackgroundIsAutoLease: true);
        Assert.False(BackgroundMode.IsOn(orphanFlag));
        Assert.False(BackgroundMode.IsAutoLease(orphanFlag));
    }

    [Fact]
    public void Recuperacao_apos_queda_limpa_autoLease_e_preserva_sessao_manual()
    {
        var p1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var tempDir = Path.Combine(Path.GetTempPath(), $"thermobook-autolease-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SettingsStore(Path.Combine(tempDir, "settings.json"));
            var sys = new FakePowerSystem(
                (p1, PowerService.LidAction, 1, 2),
                (p1, PowerService.StandbyIdle, 900, 300),
                (p1, PowerService.HibernateIdle, 3600, 1800));

            // 1) Auto-lease gravado em disco e encerramento inesperado (sem Disable na saída)
            BackgroundMode.Enable(new Settings(), p1, sys.Read, sys.Write, store.Save, duration: null, isAutoLease: true);
            var reloadedAuto = store.Load();
            Assert.True(BackgroundMode.IsAutoLease(reloadedAuto));

            // Recuperação na inicialização desliga o auto-lease obsoleto
            var afterRecovery = BackgroundMode.IsAutoLease(reloadedAuto)
                ? BackgroundMode.Disable(reloadedAuto, sys.Write, store.Save)
                : reloadedAuto;
            Assert.False(BackgroundMode.IsOn(afterRecovery));
            Assert.False(afterRecovery.BackgroundIsAutoLease);
            Assert.Equal((1u, 2u), sys.Values[(p1, PowerService.LidAction)]);
            Assert.Equal((900u, 300u), sys.Values[(p1, PowerService.StandbyIdle)]);

            // Novo coordenador após reinício consegue readquirir imediatamente se o processo ainda estiver aberto
            var freshCoord = new BackgroundLeaseCoordinator();
            var reacquire = freshCoord.Reconcile(BackgroundMode.IsOn(afterRecovery), new KeepAwakeDecision(true, false, "ffmpeg"));
            Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, reacquire);

            // 2) Sessão manual gravada em disco sobrevive ao reinício
            BackgroundMode.Enable(afterRecovery, p1, sys.Read, sys.Write, store.Save, duration: null, isAutoLease: false);
            var reloadedManual = store.Load();
            Assert.True(BackgroundMode.IsOn(reloadedManual));
            Assert.False(BackgroundMode.IsAutoLease(reloadedManual));

            var reappliedManual = BackgroundMode.EnableUntil(reloadedManual, p1, sys.Read, sys.Write, store.Save, reloadedManual.BackgroundUntilUtc, isAutoLease: reloadedManual.BackgroundIsAutoLease);
            Assert.True(BackgroundMode.IsOn(reappliedManual));
            Assert.False(reappliedManual.BackgroundIsAutoLease);
            Assert.Equal((0u, 0u), sys.Values[(p1, PowerService.LidAction)]);

            // Coordenador novo preserva a sessão manual sem liberar quando não há processo
            var coordAfterManualRestart = new BackgroundLeaseCoordinator();
            Assert.Equal(BackgroundLeaseAction.None, coordAfterManualRestart.Reconcile(BackgroundMode.IsOn(reappliedManual), default));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Saida_com_autoLease_antes_de_clamshell_restaura_tampa_ac_corretamente()
    {
        var p1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var sys = new FakePowerSystem(
            (p1, PowerService.LidAction, 1, 2),
            (p1, PowerService.StandbyIdle, 900, 300),
            (p1, PowerService.HibernateIdle, 3600, 1800));

        // Clamshell ativa primeiro (salva AC=1, grava AC=0), depois auto-lease ativa no mesmo plano
        var clamshellOn = ClamshellMode.Activate(new Settings(AutoClamshell: true), p1, sys.ReadAc, sys.WriteAc, sys.Save);
        var bothOn = BackgroundMode.Enable(clamshellOn.Settings, p1, sys.Read, sys.Write, sys.Save, duration: null, isAutoLease: true);
        Assert.True(ClamshellMode.IsActive(bothOn));
        Assert.True(BackgroundMode.IsAutoLease(bothOn));
        Assert.Equal((0u, 0u), sys.Values[(p1, PowerService.LidAction)]);

        // Na saída: RestoreAutoLeaseOnExit roda antes de RestoreClamshellOnExit
        var afterAutoDisable = BackgroundMode.Disable(bothOn, sys.Write, sys.Save);
        Assert.False(BackgroundMode.IsOn(afterAutoDisable));
        Assert.False(afterAutoDisable.BackgroundIsAutoLease);
        Assert.True(ClamshellMode.IsActive(afterAutoDisable));
        Assert.Equal((0u, 2u), sys.Values[(p1, PowerService.LidAction)]); // AC preservado em 0 até o clamshell restaurar

        var afterClamshellExit = ClamshellMode.Deactivate(afterAutoDisable, sys.WriteAc, sys.Save);
        Assert.False(ClamshellMode.IsActive(afterClamshellExit.Settings));
        Assert.Equal((1u, 2u), sys.Values[(p1, PowerService.LidAction)]);
        Assert.Equal((900u, 300u), sys.Values[(p1, PowerService.StandbyIdle)]);
        Assert.Equal((3600u, 1800u), sys.Values[(p1, PowerService.HibernateIdle)]);
    }

    private sealed class FakePowerSystem
    {
        public readonly Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)> Values = new();
        public readonly List<Settings> Saves = new();

        public FakePowerSystem(params (Guid Plan, Guid Setting, uint Ac, uint Dc)[] initial)
        {
            foreach (var (plan, setting, ac, dc) in initial)
                Values[(plan, setting)] = (ac, dc);
        }

        public (uint Ac, uint Dc)? Read(Guid plan, Guid sub, Guid setting) =>
            Values.TryGetValue((plan, setting), out var v) ? v : null;

        public bool Write(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (!Values.ContainsKey((plan, setting))) return false;
            Values[(plan, setting)] = (ac, dc);
            return true;
        }

        public uint? ReadAc(Guid plan, Guid sub, Guid setting) =>
            Values.TryGetValue((plan, setting), out var v) ? v.Ac : null;

        public bool WriteAc(Guid plan, Guid sub, Guid setting, uint ac)
        {
            if (!Values.TryGetValue((plan, setting), out var v)) return false;
            Values[(plan, setting)] = (ac, v.Dc);
            return true;
        }

        public void Save(Settings s) => Saves.Add(s);
    }
}
