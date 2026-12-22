using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class ModesTabDailyActionsTests
{
    [Fact]
    public void MainForm_FormatBackground_formata_botao_e_badge_em_todos_os_estados()
    {
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        var until = now.AddMinutes(45);

        Assert.Equal("Modo segundo plano", MainForm.FormatBackgroundButtonText(false, until, now));
        Assert.Equal("Modo segundo plano: ligado", MainForm.FormatBackgroundButtonText(true, null, now));
        Assert.Equal("Modo segundo plano: 45 min", MainForm.FormatBackgroundButtonText(true, until, now));
        Assert.Equal("Modo segundo plano: 0 min", MainForm.FormatBackgroundButtonText(true, now.AddMinutes(-1), now));

        Assert.Equal("", MainForm.FormatBackgroundBadgeText(false, until, now));
        Assert.Equal("Segundo plano ativo", MainForm.FormatBackgroundBadgeText(true, null, now));
        Assert.Equal("Segundo plano · 45 min", MainForm.FormatBackgroundBadgeText(true, until, now));
    }

    [Fact]
    public void MainForm_ShowPower_controla_indicador_Modo_automatico_e_ShowPowerError_o_oculta()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();
        form.ShowTab(PanelTab.Modes);
        var frio = PowerService.ModeByName("Frio")!;

        Assert.False(form.AutoModeBadgeVisible);
        Assert.Equal("Modo automático", form.AutoModeBadgeText);
        Assert.False(string.IsNullOrWhiteSpace(form.AutoModeBadge.AccessibleName));
        Assert.False(string.IsNullOrWhiteSpace(form.AutoModeBadge.AccessibleDescription));
        Assert.False(string.IsNullOrWhiteSpace(form.GetToolTip(form.AutoModeBadge)));

        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true, auto: true);
        Assert.True(form.AutoModeBadgeVisible);

        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false, auto: false);
        Assert.False(form.AutoModeBadgeVisible);

        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false, auto: true);
        Assert.True(form.AutoModeBadgeVisible);

        form.ShowPowerError("Falha ao ler plano ativo");
        Assert.False(form.AutoModeBadgeVisible);
    }

    [Fact]
    public void MainForm_acoes_diarias_disparam_segundo_plano_com_menu_com_estado_extensoes_e_desligar_e_desligam_a_tela()
    {
        List<TimeSpan?> enabledDurations = [];
        List<TimeSpan> extendedDurations = [];
        int disabledCount = 0;
        int displayOffCount = 0;
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            enableBackground: d => enabledDurations.Add(d),
            disableBackground: () => disabledCount++,
            turnOffDisplay: () => displayOffCount++,
            extendBackground: extra => extendedDurations.Add(extra));
        form.Show();
        form.ShowTab(PanelTab.Modes);

        // Botões têm metadados de acessibilidade e tooltips definidos.
        Assert.Equal("Modo segundo plano", form.BackgroundButton.Text);
        Assert.Equal(Theme.Raised, form.BackgroundButton.BackColor);
        Assert.False(string.IsNullOrWhiteSpace(form.BackgroundButton.AccessibleName));
        Assert.Contains("desligado", form.BackgroundButton.AccessibleDescription, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("desligado", form.GetToolTip(form.BackgroundButton), StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Desligar a tela", form.DisplayOffButton.Text);
        Assert.Equal("Desligar a tela", form.DisplayOffButton.AccessibleName);
        Assert.False(string.IsNullOrWhiteSpace(form.DisplayOffButton.AccessibleDescription));
        Assert.False(string.IsNullOrWhiteSpace(form.GetToolTip(form.DisplayOffButton)));

        // Menu inativo corresponde a BackgroundMode.Presets (sem item "Desligado").
        Assert.Equal(BackgroundMode.Presets.Length, form.BackgroundMenu.Items.Count);
        for (int i = 0; i < BackgroundMode.Presets.Length; i++)
            Assert.Equal(BackgroundMode.Presets[i].Label, form.BackgroundMenu.Items[i].Text);

        // Clique quando inativo abre o menu e aciona enableBackground com a duração escolhida.
        form.BackgroundButton.PerformClick();
        Application.DoEvents();
        Assert.True(form.BackgroundMenu.Visible);
        Assert.Equal(0, disabledCount);

        ((ToolStripMenuItem)form.BackgroundMenu.Items[1]).PerformClick(); // "1 hora"
        Application.DoEvents();
        Assert.Equal([TimeSpan.FromHours(1)], enabledDurations);
        form.BackgroundMenu.Close();

        // Quando ativo com prazo futuro, destaca o botão, mostra contagem regressiva, tooltip com horário local
        // e clique abre o menu com estado, extensões e Desligar sem desligar direto.
        var now = DateTime.UtcNow;
        var until = now.AddMinutes(30);
        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true, auto: false, background: true, backgroundUntilUtc: until, nowUtc: now);
        Assert.Equal(Theme.Accent, form.BackgroundButton.BackColor);
        Assert.Equal("Modo segundo plano: 30 min", form.BackgroundButton.Text);
        Assert.Equal("Modo segundo plano: 30 min, selecionado", form.BackgroundButton.AccessibleName);
        Assert.True(form.BackgroundBadgeVisible);
        Assert.Equal("Segundo plano · 30 min", form.BackgroundBadgeText);

        string expectedEnd = BackgroundMode.FormatLocalEndTime(until);
        Assert.Contains(expectedEnd, form.GetToolTip(form.BackgroundButton));
        Assert.Contains(expectedEnd, form.BackgroundButton.AccessibleDescription);
        Assert.Contains("estender", form.GetToolTip(form.BackgroundButton), StringComparison.OrdinalIgnoreCase);

        form.BackgroundButton.PerformClick();
        Application.DoEvents();
        Assert.Equal(0, disabledCount);
        Assert.True(form.BackgroundMenu.Visible);

        var items = form.BackgroundMenu.Items.OfType<ToolStripMenuItem>().ToList();
        Assert.False(items[0].Enabled);
        Assert.True(items[0].Checked);
        Assert.Contains(expectedEnd, items[0].Text);

        var plus30 = items.Single(i => i.Text == "+30 min");
        var plus1h = items.Single(i => i.Text == "+1 hora");
        var off = items.Single(i => i.Text == "Desligar");

        plus30.PerformClick();
        plus1h.PerformClick();
        Assert.Equal([TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)], extendedDurations);
        Assert.Equal(0, disabledCount);

        off.PerformClick();
        form.BackgroundMenu.Close();
        Application.DoEvents();
        Assert.Equal(1, disabledCount);

        // Voltar ao estado inativo restaura o botão e o tooltip inativo.
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false, auto: false, background: false);
        Assert.Equal("Modo segundo plano", form.BackgroundButton.Text);
        Assert.Equal(Theme.Raised, form.BackgroundButton.BackColor);
        Assert.False(form.BackgroundBadgeVisible);
        Assert.Contains("desligado", form.GetToolTip(form.BackgroundButton), StringComparison.OrdinalIgnoreCase);

        // Clique em Desligar a tela aciona turnOffDisplay.
        form.DisplayOffButton.PerformClick();
        Assert.Equal(1, displayOffCount);
    }

    [Fact]
    public void MainForm_RefreshBackgroundCountdown_atualiza_contagem_e_tooltip_sem_resetar_selecao_manual_de_turbo_e_limite()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();
        form.ShowTab(PanelTab.Modes);

        var now = new DateTime(2026, 12, 21, 16, 0, 0, DateTimeKind.Utc);
        var until = now.AddMinutes(60);
        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true, auto: false, background: true, backgroundUntilUtc: until, nowUtc: now);

        // Usuário ajusta manualmente turbo e limite da CPU antes do tick.
        form.TurboCombo.SelectedIndex = 2;
        form.LimitTrackBar.Value = 75;

        form.RefreshBackgroundCountdown(now.AddMinutes(15));
        string expectedEnd = BackgroundMode.FormatLocalEndTime(until);
        Assert.Equal("Modo segundo plano: 45 min", form.BackgroundButton.Text);
        Assert.Equal("Segundo plano · 45 min", form.BackgroundBadgeText);
        Assert.Contains(expectedEnd, form.GetToolTip(form.BackgroundButton));
        Assert.Contains("45 min", form.GetToolTip(form.BackgroundButton));
        Assert.Contains(expectedEnd, form.BackgroundButton.AccessibleDescription);
        Assert.Contains("45 min", form.BackgroundButton.AccessibleDescription);
        var statusItem = Assert.IsType<ToolStripMenuItem>(form.BackgroundMenu.Items[0]);
        Assert.Contains(expectedEnd, statusItem.Text);
        Assert.Contains("45 min", statusItem.Text);
        Assert.Equal(2, form.TurboCombo.SelectedIndex);
        Assert.Equal(75, form.LimitTrackBar.Value);
    }

    [Fact]
    public void MainForm_sem_extendBackground_encaminha_extensao_para_enableBackground()
    {
        List<TimeSpan?> enabledDurations = [];
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            enableBackground: d => enabledDurations.Add(d));
        form.Show();
        form.ShowTab(PanelTab.Modes);

        var now = DateTime.UtcNow;
        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true, auto: false, background: true, backgroundUntilUtc: now.AddMinutes(30), nowUtc: now);

        var plus30 = form.BackgroundMenu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "+30 min");
        plus30.PerformClick();
        Assert.Equal([TimeSpan.FromMinutes(30)], enabledDurations);
    }

    [Fact]
    public void MainForm_aba_Modos_envolve_barra_de_status_e_acoes_diarias_no_tamanho_minimo_e_no_RescaleDpi()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Size = form.MinimumSize; // 820x600
        form.Show();
        form.ShowTab(PanelTab.Modes);

        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true, auto: true, background: true,
            backgroundUntilUtc: DateTime.UtcNow.AddHours(1));
        Application.DoEvents();

        Assert.True(form.ModesStatusFlow.WrapContents);
        Assert.True(form.ModesActionsFlow.WrapContents);
        Assert.True(form.ModesStatusFlow.MaximumSize.Width > 0);
        Assert.True(form.ModesActionsFlow.MaximumSize.Width > 0);
        Assert.True(form.ModesStatusFlow.MaximumSize.Width <= form.ClientSize.Width);
        Assert.True(form.ModesActionsFlow.MaximumSize.Width <= form.ClientSize.Width);

        form.RescaleDpi(96, 144);
        Assert.True(form.ModesStatusFlow.MaximumSize.Width > 0);
        Assert.True(form.ModesActionsFlow.MaximumSize.Width > 0);
    }
}
