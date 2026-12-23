using System.Drawing;
using System.Windows.Forms;
using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class ClamshellUiPropagationTests
{
    private static Snapshot SampleSnapshot() => new(
        CpuUse: 25, CpuGHz: 2.4, CpuPerf: 95,
        Gpu: 10, Gpu3D: 10, GpuVideo: 0, GpuMem: 0,
        RamUsed: 8L << 30, RamTotal: 16L << 30,
        DiskActive: 5, DiskRead: 0, DiskWrite: 0, CFree: 100L << 30,
        Temps: [55]);

    [Fact]
    public void ModeStore_propaga_e_deduplica_transicoes_de_Clamshell()
    {
        var store = new ModeStore();
        var mode = PowerService.ModeByName("Equilibrado");
        int changes = 0;
        ModeState last = default;
        store.Changed += s => { changes++; last = s; };

        Assert.True(store.Set(new ModeState(mode, 2, 100, Background: false, Clamshell: false)));
        Assert.False(last.Clamshell);
        Assert.Equal(1, changes);

        // Estado idêntico não dispara evento redundante.
        Assert.False(store.Set(new ModeState(mode, 2, 100, Background: false, Clamshell: false)));
        Assert.Equal(1, changes);

        // Ativar clamshell dispara evento.
        Assert.True(store.Set(new ModeState(mode, 2, 100, Background: false, Clamshell: true)));
        Assert.True(last.Clamshell);
        Assert.Equal(2, changes);

        // Repetir clamshell ativo não dispara novamente.
        Assert.False(store.Set(new ModeState(mode, 2, 100, Background: false, Clamshell: true)));
        Assert.Equal(2, changes);

        // Desativar clamshell dispara evento.
        Assert.True(store.Set(new ModeState(mode, 2, 100, Background: false, Clamshell: false)));
        Assert.False(last.Clamshell);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void PillForm_RowName_anuncia_tampa_fechada_distintamente_de_segundo_plano()
    {
        var mode = PowerService.ModeByName("Frio");
        var state = new PillState(55, 20, 10, 50, 5);

        string none = PillForm.RowName(PillLayout.Mode, state, mode, background: false, clamshell: false);
        Assert.DoesNotContain("segundo plano", none);
        Assert.DoesNotContain("tampa fechada", none);

        string clamshellOnly = PillForm.RowName(PillLayout.Mode, state, mode, background: false, clamshell: true);
        Assert.DoesNotContain("segundo plano", clamshellOnly);
        Assert.Contains("modo tampa fechada automático ativo", clamshellOnly);

        string both = PillForm.RowName(PillLayout.Mode, state, mode, background: true, clamshell: true);
        Assert.Contains("segundo plano ligado", both);
        Assert.Contains("modo tampa fechada automático ativo", both);
    }

    [Fact]
    public void FlyoutText_Lines_e_PillFlyout_NeedsRefresh_refletem_estado_clamshell()
    {
        var snap = SampleSnapshot();
        var mode = PowerService.ModeByName("Equilibrado");

        var withoutClamshell = FlyoutText.Lines(snap, mode, background: false, clamshell: false);
        Assert.DoesNotContain(withoutClamshell, l => l.Text.Contains("Tampa fechada", StringComparison.Ordinal));

        var withClamshell = FlyoutText.Lines(snap, mode, background: false, clamshell: true);
        Assert.Contains(withClamshell, l => l.Text == "Tampa fechada: ativa (automático)");
        Assert.Contains(withClamshell, l => l.Text == "Segundo plano: desligado");

        var withBoth = FlyoutText.Lines(snap, mode, background: true, clamshell: true);
        Assert.Contains(withBoth, l => l.Text == "Segundo plano: ligado");
        Assert.Contains(withBoth, l => l.Text == "Tampa fechada: ativa (automático)");

        var top = TopApps.Empty;
        Assert.False(PillFlyout.NeedsRefresh(
            hasRendered: true, snap, snap, null, null, top, top, mode, mode,
            background: false, renderedBackground: false, auto: false, renderedAuto: false,
            clamshell: false, renderedClamshell: false));
        Assert.True(PillFlyout.NeedsRefresh(
            hasRendered: true, snap, snap, null, null, top, top, mode, mode,
            background: false, renderedBackground: false, auto: false, renderedAuto: false,
            clamshell: true, renderedClamshell: false));
    }

    [Fact]
    public void TrayApp_PrepareTrayText_inclui_clamshell_respeita_limite_127_e_dispara_urgencia()
    {
        var snap = SampleSnapshot();
        string? shownStatus = null;
        var tipState = default(TrayApp.TrayTooltipThrottleState);
        long nowMs = 10_000;

        var first = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState, clamshell: false);
        Assert.True(first.TipChanged);
        Assert.DoesNotContain("Tampa fechada", first.Tip);
        Assert.True(first.Tip.Length <= 127);

        // Mudança de clamshell dentro do intervalo de 5 s deve atualizar o tooltip imediatamente (urgente).
        nowMs += 500;
        var activated = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState, clamshell: true);
        Assert.True(activated.TipChanged);
        Assert.Contains("Tampa fechada", activated.Tip);
        Assert.True(activated.Tip.Length <= 127);

        // Desativação remove o sufixo imediatamente.
        nowMs += 500;
        var deactivated = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState, clamshell: false);
        Assert.True(deactivated.TipChanged);
        Assert.DoesNotContain("Tampa fechada", deactivated.Tip);
    }

    [Fact]
    public void QuickPanel_SetState_exibe_e_oculta_selo_clamshell_somente_leitura()
    {
        using var quick = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        quick.Location = new Point(-3000, -3000);
        quick.Show();
        Application.DoEvents();
        var mode = PowerService.ModeByName("Frio");

        Assert.False(quick.ClamshellBadgeVisible);

        quick.SetState(mode, background: false, clamshell: true);
        Assert.True(quick.ClamshellBadgeVisible);
        Assert.Contains("Tampa fechada", quick.ClamshellBadge.Text);
        Assert.Equal(quick.ClamshellBadge.Text, quick.ClamshellBadge.AccessibleName);
        Assert.False(string.IsNullOrWhiteSpace(quick.GetToolTip(quick.ClamshellBadge)));

        quick.SetState(mode, background: true, clamshell: true);
        Assert.True(quick.ClamshellBadgeVisible);

        quick.SetState(mode, background: true, clamshell: false);
        Assert.False(quick.ClamshellBadgeVisible);
    }

    [Fact]
    public void MainForm_ShowPower_exibe_selo_clamshell_na_aba_Modos_junto_com_auto_e_segundo_plano()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        form.Show();
        form.ShowTab(PanelTab.Modes);
        var mode = PowerService.ModeByName("Equilibrado");

        Assert.False(form.ClamshellBadgeVisible);

        form.ShowPower(2, 100, mode, syncControls: false, auto: true, background: true, clamshell: true);
        Assert.True(form.AutoModeBadgeVisible);
        Assert.True(form.BackgroundBadgeVisible);
        Assert.True(form.ClamshellBadgeVisible);
        Assert.Contains("Tampa fechada", form.ClamshellBadgeText);
        Assert.Equal(form.ClamshellBadgeText, form.ClamshellBadge.AccessibleName);
        Assert.False(string.IsNullOrWhiteSpace(form.GetToolTip(form.ClamshellBadge)));

        form.ShowPower(2, 100, mode, syncControls: false, auto: false, background: true, clamshell: false);
        Assert.False(form.ClamshellBadgeVisible);
        Assert.True(form.BackgroundBadgeVisible);
    }

    [Fact]
    public void SettingsPage_nota_de_ModeOsd_menciona_modo_tampa_fechada_automatico()
    {
        using var page = new SettingsPage(_ => null, _ => { });
        var labels = page.ListPanel.Controls.OfType<Label>().Select(l => l.Text).ToList();
        Assert.Contains(labels, text => text.Contains("tampa fechada", StringComparison.OrdinalIgnoreCase)
            && text.Contains("aviso na tela", StringComparison.OrdinalIgnoreCase));
    }
}
