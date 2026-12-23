using System.Drawing;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class BackgroundExpiryAlertsTests
{
    private static readonly Guid P1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid P2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Lid = PowerService.LidAction;
    private static readonly Guid Standby = PowerService.StandbyIdle;
    private static readonly Guid Hibernate = PowerService.HibernateIdle;

    private static readonly TimeZoneInfo UtcMinus3 = TimeZoneInfo.CreateCustomTimeZone(
        "BRT-Test", TimeSpan.FromHours(-3), "BRT", "BRT");

    private sealed class FakePower
    {
        public Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)> Values { get; } = [];
        public List<Settings> Saves { get; } = [];

        public (uint Ac, uint Dc)? Read(Guid plan, Guid sub, Guid setting) =>
            Values.TryGetValue((plan, setting), out var v) ? v : null;

        public bool Write(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            Values[(plan, setting)] = (ac, dc);
            return true;
        }

        public void Save(Settings s) => Saves.Add(s);
    }

    private static FakePower CreatePower()
    {
        var power = new FakePower();
        power.Values[(P1, Lid)] = (1, 2);
        power.Values[(P1, Standby)] = (900, 300);
        power.Values[(P1, Hibernate)] = (3600, 1800);
        power.Values[(P2, Lid)] = (4, 4);
        power.Values[(P2, Standby)] = (120, 60);
        power.Values[(P2, Hibernate)] = (1800, 900);
        return power;
    }

    [Fact]
    public void Extend_soma_tempo_ao_prazo_ativo_sem_sobrescrever_snapshot()
    {
        var power = CreatePower();
        var t0 = new DateTime(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
        var t1 = t0.AddMinutes(25);

        var enabled = BackgroundMode.Enable(new Settings(), P1, power.Read, power.Write, power.Save, TimeSpan.FromMinutes(30), t0);
        Assert.Equal(t0.AddMinutes(30), enabled.BackgroundUntilUtc);

        var extended = BackgroundMode.Extend(enabled, P1, power.Read, power.Write, power.Save, TimeSpan.FromMinutes(30), t1);
        Assert.Equal(t0.AddMinutes(60), extended.BackgroundUntilUtc);
        Assert.Equal(new PairValue(1, 2), extended.BackgroundPlans![P1.ToString()]["lid"]);
        Assert.Equal(new PairValue(900, 300), extended.BackgroundPlans[P1.ToString()]["standby"]);
        Assert.Equal(new PairValue(3600, 1800), extended.BackgroundPlans[P1.ToString()]["hibernate"]);

        var extendedAgain = BackgroundMode.Extend(extended, P1, power.Read, power.Write, power.Save, TimeSpan.FromHours(1), t1.AddMinutes(5));
        Assert.Equal(t0.AddMinutes(120), extendedAgain.BackgroundUntilUtc);
        Assert.Equal(new PairValue(1, 2), extendedAgain.BackgroundPlans![P1.ToString()]["lid"]);

        BackgroundMode.Disable(extendedAgain, power.Write, power.Save);
        Assert.Equal((1u, 2u), power.Values[(P1, Lid)]);
        Assert.Equal((900u, 300u), power.Values[(P1, Standby)]);
        Assert.Equal((3600u, 1800u), power.Values[(P1, Hibernate)]);
    }

    [Fact]
    public void Extend_em_prazo_ja_vencido_ou_desligado_soma_a_partir_de_agora_e_rejeita_nao_positivo()
    {
        var power = CreatePower();
        var t0 = new DateTime(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

        var enabled = BackgroundMode.Enable(new Settings(), P1, power.Read, power.Write, power.Save, TimeSpan.FromMinutes(30), t0);
        var afterExpiry = t0.AddMinutes(40);
        var extended = BackgroundMode.Extend(enabled, P1, power.Read, power.Write, power.Save, TimeSpan.FromMinutes(30), afterExpiry);
        Assert.Equal(afterExpiry.AddMinutes(30), extended.BackgroundUntilUtc);
        Assert.Equal(new PairValue(1, 2), extended.BackgroundPlans![P1.ToString()]["lid"]);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BackgroundMode.Extend(enabled, P1, power.Read, power.Write, power.Save, TimeSpan.Zero, t0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BackgroundMode.Extend(enabled, P1, power.Read, power.Write, power.Save, TimeSpan.FromMinutes(-5), t0));
    }

    [Fact]
    public void FormatLocalEndTime_converte_para_fuso_informado()
    {
        var untilUtc = new DateTime(2026, 12, 21, 18, 30, 0, DateTimeKind.Utc);
        Assert.Equal("15:30", BackgroundMode.FormatLocalEndTime(untilUtc, UtcMinus3));
    }

    [Fact]
    public void BuildMenuEntries_reflete_estado_inativo_temporizado_e_indefinido()
    {
        var nowUtc = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var untilUtc = nowUtc.AddMinutes(30); // 15:30 em UTC-3

        // Inativo no QuickPanel: apenas os 4 presets, começando por 30 min.
        var quickOff = BackgroundMode.BuildMenuEntries(isOn: false, untilUtc: null, nowUtc, includeOffWhenInactive: false, UtcMinus3);
        Assert.Equal(4, quickOff.Count);
        Assert.Equal("30 min", quickOff[0].Text);
        Assert.All(quickOff, e => Assert.False(e.Checked));

        // Inativo na bandeja: Desligado marcado + separador + 4 presets.
        var trayOff = BackgroundMode.BuildMenuEntries(isOn: false, untilUtc: null, nowUtc, includeOffWhenInactive: true, UtcMinus3);
        Assert.Equal("Desligado", trayOff[0].Text);
        Assert.True(trayOff[0].Checked);
        Assert.Equal(BackgroundMenuItemKind.Separator, trayOff[1].Kind);
        Assert.Equal("30 min", trayOff[2].Text);

        // Ativo temporizado: linha de status somente leitura marcada, +30 min, +1 hora, presets, Desligar.
        var timed = BackgroundMode.BuildMenuEntries(isOn: true, untilUtc, nowUtc, includeOffWhenInactive: true, UtcMinus3);
        Assert.Equal(BackgroundMenuItemKind.Status, timed[0].Kind);
        Assert.False(timed[0].Enabled);
        Assert.True(timed[0].Checked);
        Assert.Contains("15:30", timed[0].Text);
        Assert.Contains("30 min", timed[0].Text);
        Assert.Contains(timed, e => e.Kind == BackgroundMenuItemKind.Extend && e.Text == "+30 min" && e.Duration == TimeSpan.FromMinutes(30));
        Assert.Contains(timed, e => e.Kind == BackgroundMenuItemKind.Extend && e.Text == "+1 hora" && e.Duration == TimeSpan.FromHours(1));
        Assert.Contains(timed, e => e.Kind == BackgroundMenuItemKind.Off && e.Text == "Desligar" && !e.Checked);
        Assert.DoesNotContain(timed, e => e.Kind == BackgroundMenuItemKind.Preset && e.Checked);

        // Ativo indefinido: status Indefinido, sem extensões relativas, preset Indefinido marcado, Desligar presente.
        var indef = BackgroundMode.BuildMenuEntries(isOn: true, untilUtc: null, nowUtc, includeOffWhenInactive: false, UtcMinus3);
        Assert.Equal("Ativo · Indefinido", indef[0].Text);
        Assert.False(indef[0].Enabled);
        Assert.False(indef[0].Checked);
        Assert.DoesNotContain(indef, e => e.Kind == BackgroundMenuItemKind.Extend);
        Assert.Single(indef, e => e.Kind == BackgroundMenuItemKind.Preset && e.Text == "Indefinido" && e.Checked);
        Assert.Contains(indef, e => e.Kind == BackgroundMenuItemKind.Off && e.Text == "Desligar");
    }

    [Fact]
    public void BackgroundAlertTracker_agenda_e_dispara_pre_expiracao_uma_vez_e_reseta_ao_estender()
    {
        var tracker = new BackgroundAlertTracker();
        var t0 = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var until1 = t0.AddMinutes(30); // > 5 min

        // Agenda para 5 min antes (25 min a partir de t0).
        Assert.Equal(25 * 60 * 1000, tracker.NextDueTimeMs(isOn: true, until1, t0));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, until1, t0.AddMinutes(24)));

        // Aos 5 min restantes, dispara uma única vez.
        Assert.True(tracker.ShouldNotifyPreExpiry(isOn: true, until1, t0.AddMinutes(25)));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, until1, t0.AddMinutes(25).AddSeconds(1)));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, until1, t0.AddMinutes(28)));

        // Depois do aviso, próximo timer aponta para a expiração (2 min restantes).
        Assert.Equal(2 * 60 * 1000, tracker.NextDueTimeMs(isOn: true, until1, t0.AddMinutes(28)));

        // Ao estender o prazo (+30 min), o estado reinicia e novo aviso é agendado para o novo prazo - 5 min.
        var until2 = until1.AddMinutes(30);
        Assert.Equal(27 * 60 * 1000, tracker.NextDueTimeMs(isOn: true, until2, t0.AddMinutes(28)));
        Assert.True(tracker.ShouldNotifyPreExpiry(isOn: true, until2, until2.AddMinutes(-5)));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, until2, until2.AddMinutes(-4)));
    }

    [Fact]
    public void BackgroundAlertTracker_nao_dispara_pre_expiracao_para_sessao_de_5_min_ou_menos_e_deduplica_expiracao()
    {
        var tracker = new BackgroundAlertTracker();
        var t0 = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var shortUntil = t0.AddMinutes(5);

        Assert.Equal(5 * 60 * 1000, tracker.NextDueTimeMs(isOn: true, shortUntil, t0));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, shortUntil, t0));
        Assert.False(tracker.ShouldNotifyPreExpiry(isOn: true, shortUntil, t0.AddMinutes(3)));

        // Expiração só notifica uma vez por prazo encerrado.
        Assert.True(tracker.TryMarkExpiredNotified(shortUntil));
        Assert.False(tracker.TryMarkExpiredNotified(shortUntil));
        Assert.False(tracker.TryMarkExpiredNotified(null));
    }

    [Fact]
    public void Baloes_de_segundo_plano_formatam_copy_em_ptBR_e_consomem_clique_uma_vez()
    {
        var nowUtc = new DateTime(2026, 12, 21, 18, 25, 0, DateTimeKind.Utc);
        var untilUtc = nowUtc.AddMinutes(5); // 15:30 em UTC-3

        var pre = TrayApp.PrepareBackgroundPreExpiryBalloon(untilUtc, nowUtc, UtcMinus3);
        Assert.Equal(TrayBalloonKind.BackgroundPreExpiry, pre.Kind);
        Assert.Contains("5 min", pre.Text);
        Assert.Contains("15:30", pre.Text);
        Assert.Contains("30 min", pre.Text);

        var exp = TrayApp.PrepareBackgroundExpiredBalloon();
        Assert.Equal(TrayBalloonKind.BackgroundExpired, exp.Kind);
        Assert.Contains("30 min", exp.Text);

        var active = pre.Kind;
        Assert.Equal(TrayBalloonKind.BackgroundPreExpiry, TrayApp.ConsumeBalloonClick(ref active));
        Assert.Equal(TrayBalloonKind.None, active);

        active = exp.Kind;
        Assert.Equal(TrayBalloonKind.BackgroundExpired, TrayApp.ConsumeBalloonClick(ref active));
        Assert.Equal(TrayBalloonKind.None, active);
    }

    [Fact]
    public void FormatBackgroundToolTip_mostra_estado_horario_local_e_dica_de_menu()
    {
        var nowUtc = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var untilUtc = nowUtc.AddMinutes(45); // 15:45 em UTC-3

        string offTip = QuickPanel.FormatBackgroundToolTip(background: false, backgroundUntilUtc: null, nowUtc, UtcMinus3);
        Assert.Contains("desligado", offTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Clique", offTip);

        string indefTip = QuickPanel.FormatBackgroundToolTip(background: true, backgroundUntilUtc: null, nowUtc, UtcMinus3);
        Assert.Contains("indefinido", indefTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Clique", indefTip);

        string timedTip = QuickPanel.FormatBackgroundToolTip(background: true, untilUtc, nowUtc, UtcMinus3);
        Assert.Contains("15:45", timedTip);
        Assert.Contains("45 min", timedTip);
        Assert.Contains("estender", timedTip, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void QuickPanel_ativo_abre_menu_com_estado_extensoes_e_desligar_em_vez_de_desligar_direto()
    {
        var enabledDurations = new List<TimeSpan?>();
        var extendedDurations = new List<TimeSpan>();
        int disabledCalls = 0;

        using var panel = new QuickPanel(
            _ => { },
            enabledDurations.Add,
            () => disabledCalls++,
            () => { },
            () => { },
            () => { },
            extendBackground: extendedDurations.Add);
        panel.Location = new Point(-3000, -3000);
        panel.Show();
        Application.DoEvents();

        var nowUtc = DateTime.UtcNow;
        var untilUtc = nowUtc.AddMinutes(40);
        panel.SetState(PowerService.Modes[0], background: true, backgroundUntilUtc: untilUtc, nowUtc: nowUtc);

        // Clicar no botão ativo abre o menu sem desligar imediatamente.
        panel.BackgroundButton.PerformClick();
        Application.DoEvents();
        Assert.Equal(0, disabledCalls);

        var menu = Assert.IsType<ContextMenuStrip>(panel.BackgroundMenu);
        var items = menu.Items.OfType<ToolStripMenuItem>().ToList();
        Assert.False(items[0].Enabled);
        Assert.True(items[0].Checked);
        Assert.Contains(BackgroundMode.FormatLocalEndTime(untilUtc), items[0].Text);

        var plus30 = items.Single(i => i.Text == "+30 min");
        var plus1h = items.Single(i => i.Text == "+1 hora");
        var off = items.Single(i => i.Text == "Desligar");

        plus30.PerformClick();
        plus1h.PerformClick();
        off.PerformClick();
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.Equal([TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)], extendedDurations);
        Assert.Equal(1, disabledCalls);
        Assert.Empty(enabledDurations);

        // Tooltip e AccessibleDescription refletem o estado ativo e horário local.
        string expectedEnd = BackgroundMode.FormatLocalEndTime(untilUtc);
        Assert.Contains(expectedEnd, panel.GetToolTip(panel.BackgroundButton));
        Assert.Contains(expectedEnd, panel.BackgroundButton.AccessibleDescription);
    }

    [Fact]
    public void BackgroundMenuItems_Sync_reaproveita_layout_em_60_ticks_no_mesmo_minuto_e_atualiza_nas_viradas()
    {
        var t0 = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var until = t0.AddMinutes(45); // 15:45 em UTC-3
        var utcMinus2 = TimeZoneInfo.CreateCustomTimeZone("BRT2-Test", TimeSpan.FromHours(-2), "BRT2", "BRT2");

        Assert.Equal("Ativo até 15:45 (45 min)", BackgroundMode.FormatMenuStatusText(until, t0, UtcMinus3));

        using var menu = new ContextMenuStrip();
        using var sync = new BackgroundMenuItems(
            menu.Items,
            onEnable: _ => { },
            onExtend: _ => { },
            onDisable: () => { },
            includeOffWhenInactive: true);

        // Layout inicial temporizado constrói o menu 1 vez.
        sync.Sync(isOn: true, until, t0, UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        var statusItem = Assert.IsType<ToolStripMenuItem>(menu.Items[0]);
        Assert.Equal("Ativo até 15:45 (45 min)", statusItem.Text);

        // 60 ticks no mesmo minuto (incluindo t0 e t0+1s..t0+59s) não chamam BuildMenuEntries novamente.
        for (int sec = 0; sec < 60; sec++)
            sync.Sync(isOn: true, until, t0.AddSeconds(sec), UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 15:45 (45 min)", statusItem.Text);

        // Viradas de minuto atualizam apenas o texto do item de status sem reconstruir o menu.
        sync.Sync(isOn: true, until, t0.AddMinutes(1), UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 15:45 (44 min)", statusItem.Text);

        sync.Sync(isOn: true, until, until.AddMinutes(-1), UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 15:45 (1 min)", statusItem.Text);

        sync.Sync(isOn: true, until, until.AddSeconds(-20), UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 15:45 (< 1 min)", statusItem.Text);

        sync.Sync(isOn: true, until, until, UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 15:45 (0 min)", statusItem.Text);

        // Extensão de prazo e troca de fuso atualizam o status sem reconstruir o layout temporizado.
        var extendedUntil = until.AddMinutes(30); // 16:15 em UTC-3
        sync.Sync(isOn: true, extendedUntil, t0.AddMinutes(1), UtcMinus3);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 16:15 (1h 14m)", statusItem.Text);

        sync.Sync(isOn: true, extendedUntil, t0.AddMinutes(1), utcMinus2);
        Assert.Equal(1, sync.MenuBuildCount);
        Assert.Equal("Ativo até 17:15 (1h 14m)", statusItem.Text);

        // Troca de layout (temporizado -> indefinido -> inativo) reconstrói uma vez por estado e ignora repetições.
        sync.Sync(isOn: true, untilUtc: null, t0, UtcMinus3);
        sync.Sync(isOn: true, untilUtc: null, t0.AddSeconds(30), UtcMinus3);
        Assert.Equal(2, sync.MenuBuildCount);
        Assert.Equal("Ativo · Indefinido", statusItem.Text);

        sync.Sync(isOn: false, untilUtc: null, t0, UtcMinus3);
        sync.Sync(isOn: false, untilUtc: null, t0.AddSeconds(30), UtcMinus3);
        Assert.Equal(3, sync.MenuBuildCount);
        Assert.Equal("Desligado", Assert.IsType<ToolStripMenuItem>(menu.Items[0]).Text);
    }

    [Fact]
    public void QuickPanel_RefreshBackgroundCountdown_deduplica_tooltip_e_menu_no_mesmo_minuto()
    {
        using var panel = new QuickPanel(
            _ => { },
            enableBackground: _ => { },
            disableBackground: () => { },
            turnOffDisplay: () => { },
            openFull: () => { },
            openTools: () => { });
        panel.Location = new Point(-3000, -3000);
        panel.Show();
        Application.DoEvents();

        var t0 = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
        var until = t0.AddMinutes(45);
        panel.SetState(PowerService.Modes[0], background: true, backgroundUntilUtc: until, nowUtc: t0);

        int tipUpdatesAfterEnable = panel.BackgroundToolTipUpdateCount;
        int menuBuildsAfterEnable = panel.BackgroundMenuBuildCount;
        string expectedEnd = BackgroundMode.FormatLocalEndTime(until);
        var menu = Assert.IsType<ContextMenuStrip>(panel.BackgroundMenu);
        var statusItem = Assert.IsType<ToolStripMenuItem>(menu.Items[0]);

        for (int sec = 1; sec < 60; sec++)
            panel.RefreshBackgroundCountdown(t0.AddSeconds(sec));

        Assert.Equal(tipUpdatesAfterEnable, panel.BackgroundToolTipUpdateCount);
        Assert.Equal(menuBuildsAfterEnable, panel.BackgroundMenuBuildCount);
        Assert.Equal("Segundo plano\n45 min", panel.BackgroundButton.Text);
        Assert.Contains("45 min", panel.GetToolTip(panel.BackgroundButton));
        Assert.Equal($"Ativo até {expectedEnd} (45 min)", statusItem.Text);

        // Virada de minuto atualiza tooltip, botão e status do menu sem reconstruir o layout.
        panel.RefreshBackgroundCountdown(t0.AddMinutes(1));
        Assert.Equal(tipUpdatesAfterEnable + 1, panel.BackgroundToolTipUpdateCount);
        Assert.Equal(menuBuildsAfterEnable, panel.BackgroundMenuBuildCount);
        Assert.Equal("Segundo plano\n44 min", panel.BackgroundButton.Text);
        Assert.Contains("44 min", panel.GetToolTip(panel.BackgroundButton));
        Assert.Contains("44 min", panel.BackgroundButton.AccessibleDescription);
        Assert.Equal($"Ativo até {expectedEnd} (44 min)", statusItem.Text);

        // Mudança para indefinido atualiza tooltip e reconstrói menu.
        panel.SetState(PowerService.Modes[0], background: true, backgroundUntilUtc: null, nowUtc: t0.AddMinutes(1));
        Assert.Equal(tipUpdatesAfterEnable + 2, panel.BackgroundToolTipUpdateCount);
        Assert.Equal(menuBuildsAfterEnable + 1, panel.BackgroundMenuBuildCount);
        Assert.Contains("indefinido", panel.GetToolTip(panel.BackgroundButton), StringComparison.OrdinalIgnoreCase);
    }
}
