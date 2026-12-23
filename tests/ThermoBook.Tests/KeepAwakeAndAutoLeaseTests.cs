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

        // Quando manual já está ativo, o coordenador não assume o lease nem desliga depois
        var manualActive = coord.Reconcile(
            backgroundCurrentlyOn: true,
            new KeepAwakeDecision(true, true, "obs64"));
        Assert.Equal(BackgroundLeaseAction.None, manualActive);
        Assert.False(coord.IsAutoLeaseActive);

        // Sem manual ativo, o processo adquire o lease automático
        var activate = coord.Reconcile(
            backgroundCurrentlyOn: false,
            new KeepAwakeDecision(true, true, "obs64"));
        Assert.Equal(BackgroundLeaseAction.ActivateAutoLease, activate);
        Assert.True(coord.IsAutoLeaseActive);
        Assert.True(coord.AutoKeepScreenOn);
        Assert.Equal("obs64", coord.AutoProcessName);

        // Enquanto continua rodando com o mesmo estado, nenhuma ação
        var steady = coord.Reconcile(
            backgroundCurrentlyOn: true,
            new KeepAwakeDecision(true, true, "obs64"));
        Assert.Equal(BackgroundLeaseAction.None, steady);

        // Mudança apenas em KeepScreenOn atualiza metadados sem reativar
        var update = coord.Reconcile(
            backgroundCurrentlyOn: true,
            new KeepAwakeDecision(true, false, "ffmpeg"));
        Assert.Equal(BackgroundLeaseAction.None, update);
        Assert.False(coord.AutoKeepScreenOn);
        Assert.Equal("ffmpeg", coord.AutoProcessName);

        // Quando processo encerra, libera o lease
        var release = coord.Reconcile(
            backgroundCurrentlyOn: true,
            default);
        Assert.Equal(BackgroundLeaseAction.ReleaseAutoLease, release);
        Assert.False(coord.IsAutoLeaseActive);
        Assert.Null(coord.AutoProcessName);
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
        var rule = Assert.Single(loaded.Auto!.Programs!);
        Assert.Equal("game", rule.Process);
        Assert.Equal("Máximo", rule.Mode);
        Assert.False(rule.KeepAwake);
        Assert.False(rule.KeepScreenOn);
    }
}
