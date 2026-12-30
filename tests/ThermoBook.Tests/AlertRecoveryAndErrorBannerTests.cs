using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class AlertRecoveryAndErrorBannerTests
{
    private static Snapshot Snap(double temp, double cpu, double gpu = 18, double ramUsedGb = 8, double ramTotalGb = 16) =>
        new(
            cpu, 2.4, 100, gpu, gpu, 0, 0, ramUsedGb * 1e9, ramTotalGb * 1e9, 0, 0, 0, 100e9, [temp],
            Battery: new BatteryTelemetry(true, 65, false, false, 7200));

    [Fact]
    public void PrepareGpuOverheatBalloon_define_tipo_acionavel_e_texto_conforme_turbo()
    {
        var (kindTurbo, textTurbo) = TrayApp.PrepareGpuOverheatBalloon(84.4, 30, turboOn: true);
        Assert.Equal(TrayBalloonKind.GpuOverheatAlert, kindTurbo);
        Assert.Contains("84 °C", textTurbo);
        Assert.Contains("30 s", textTurbo);
        Assert.Contains("Frio", textTurbo);

        var (kindNoTurbo, textNoTurbo) = TrayApp.PrepareGpuOverheatBalloon(86, 20, turboOn: false);
        Assert.Equal(TrayBalloonKind.GpuOverheatAlert, kindNoTurbo);
        Assert.Contains("86 °C", textNoTurbo);
        Assert.Contains("20 s", textNoTurbo);
        Assert.Contains("Monitor", textNoTurbo);
    }

    [Fact]
    public void PrepareHighRamBalloon_e_PrepareLowBatteryBalloon_retornam_tipos_acionaveis()
    {
        var (ramKind, ramText) = TrayApp.PrepareHighRamBalloon(91.2, 30);
        Assert.Equal(TrayBalloonKind.HighRamAlert, ramKind);
        Assert.Contains("91%", ramText);
        Assert.Contains("30 s", ramText);
        Assert.Contains("Monitor", ramText);

        var (batKind, batText) = TrayApp.PrepareLowBatteryBalloon(15, 25);
        Assert.Equal(TrayBalloonKind.LowBatteryAlert, batKind);
        Assert.Contains("15%", batText);
        Assert.Contains("25 s", batText);
        Assert.Contains("Economia", batText);
    }

    [Fact]
    public void PrepareRuntimeErrorBalloon_usa_resumo_em_portugues_sem_detalhes_tecnicos()
    {
        var error = new RuntimeErrorState(
            Summary: "Não foi possível aplicar o modo Frio.",
            Guidance: "Tente novamente.",
            TechnicalDetails: "System.UnauthorizedAccessException: Access denied at PowerService.Apply()");

        var (kind, title, text) = TrayApp.PrepareRuntimeErrorBalloon(error);
        Assert.Equal(TrayBalloonKind.RuntimeError, kind);
        Assert.Contains("ThermoBook", title);
        Assert.Contains("Não foi possível aplicar o modo Frio.", text);
        Assert.DoesNotContain("UnauthorizedAccessException", text);
    }

    [Fact]
    public void RouteBalloonClick_roteia_gpu_ram_bateria_e_erro_e_consome_balao()
    {
        int cold = 0, economy = 0, update = 0, extendBg = 0, enableBg = 0;
        List<PanelTab?> openedTabs = [];

        TrayBalloonKind active = TrayBalloonKind.GpuOverheatAlert;
        var routed = TrayApp.RouteBalloonClick(
            ref active,
            turboOn: true,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal(TrayBalloonKind.GpuOverheatAlert, routed);
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.Equal(1, cold);
        Assert.Empty(openedTabs);

        // Segundo clique não repete a ação.
        TrayApp.RouteBalloonClick(
            ref active,
            turboOn: true,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal(1, cold);

        // GPU sem turbo abre o Monitor.
        active = TrayBalloonKind.GpuOverheatAlert;
        TrayApp.RouteBalloonClick(
            ref active,
            turboOn: false,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal(1, cold);
        Assert.Equal([PanelTab.Monitor], openedTabs);

        // RAM alta abre o Monitor.
        active = TrayBalloonKind.HighRamAlert;
        TrayApp.RouteBalloonClick(
            ref active,
            turboOn: true,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal([PanelTab.Monitor, PanelTab.Monitor], openedTabs);

        // Bateria baixa aplica Economia.
        active = TrayBalloonKind.LowBatteryAlert;
        TrayApp.RouteBalloonClick(
            ref active,
            turboOn: true,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal(1, economy);

        // Erro em tempo de execução foca o MainForm sem forçar troca de aba.
        active = TrayBalloonKind.RuntimeError;
        TrayApp.RouteBalloonClick(
            ref active,
            turboOn: true,
            applyCold: () => cold++,
            applyEconomy: () => economy++,
            showPanel: tab => openedTabs.Add(tab),
            installUpdate: () => update++,
            extendBackground: () => extendBg++,
            enableBackground: () => enableBg++);
        Assert.Equal([PanelTab.Monitor, PanelTab.Monitor, null], openedTabs);
        Assert.Equal(0, update);
        Assert.Equal(0, extendBg);
        Assert.Equal(0, enableBg);
    }

    [Fact]
    public void RuntimeErrorState_transicoes_de_leitura_e_dispensa()
    {
        var hidden = RuntimeErrorState.Hidden;
        Assert.False(hidden.Visible);
        Assert.False(hidden.IsUnread);
        Assert.Same(hidden, hidden.MarkRead());
        Assert.Same(hidden, hidden.Dismiss());

        var active = new RuntimeErrorState(
            Summary: "Não foi possível salvar as configurações.",
            Guidance: "Verifique a pasta de dados.",
            TechnicalDetails: "Operação: SaveSettings\r\nDetalhes: IOException",
            RetryAction: () => { },
            TargetTab: PanelTab.Settings);

        Assert.True(active.Visible);
        Assert.True(active.IsUnread);
        Assert.True(active.HasGuidance);
        Assert.True(active.HasRetry);
        Assert.True(active.HasTargetTab);
        Assert.True(active.HasDetails);

        var read = active.MarkRead();
        Assert.True(read.Visible);
        Assert.False(read.IsUnread);
        Assert.Same(read, read.MarkRead());

        var dismissed = read.Dismiss();
        Assert.False(dismissed.Visible);
        Assert.False(dismissed.IsUnread);

        string clip = active.FormatClipboardDetails();
        Assert.Contains("Não foi possível salvar as configurações.", clip);
        Assert.Contains("Verifique a pasta de dados.", clip);
        Assert.Contains("IOException", clip);
    }

    [Fact]
    public void FormatTrayStatus_e_PrepareTrayText_refletem_erro_pendente_e_disparam_urgencia()
    {
        var snap = Snap(62, 24);
        var (statusOk, tipOk) = TrayApp.FormatTrayStatus(snap, "Equilibrado", null, clamshell: false, hasUnreadRuntimeError: false);
        Assert.DoesNotContain("Erro pendente", statusOk);
        Assert.DoesNotContain("erro pendente", tipOk);

        var (statusErr, tipErr) = TrayApp.FormatTrayStatus(snap, "Equilibrado", null, clamshell: false, hasUnreadRuntimeError: true);
        Assert.Contains("Erro pendente", statusErr);
        Assert.Contains("erro pendente", tipErr);
        Assert.True(tipErr.Length <= 127);

        string? shownStatus = null;
        var tipState = default(TrayApp.TrayTooltipThrottleState);
        var first = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs: 10_000, ref shownStatus, ref tipState, hasUnreadRuntimeError: false);
        Assert.True(first.TipChanged);

        // Dentro da janela de throttle (500 ms depois), erro pendente dispara atualização imediata.
        var withError = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs: 10_500, ref shownStatus, ref tipState, hasUnreadRuntimeError: true);
        Assert.True(withError.StatusChanged);
        Assert.True(withError.TipChanged);
        Assert.Contains("Erro pendente", withError.Summary);
        Assert.Contains("erro pendente", withError.Tip);

        // Limpar erro pendente também dispara atualização imediata.
        var cleared = TrayApp.PrepareTrayText(snap, "Equilibrado", null, force: false, nowMs: 10_800, ref shownStatus, ref tipState, hasUnreadRuntimeError: false);
        Assert.True(cleared.StatusChanged);
        Assert.True(cleared.TipChanged);
        Assert.DoesNotContain("Erro pendente", cleared.Summary);
    }

    [Fact]
    public void SettingsPage_exibe_duracao_compartilhada_em_linha_propria_e_cpu_apenas_com_temperatura()
    {
        using var page = new SettingsPage(_ => null, _ => { });
        page.Show(new Settings(), startup: false);

        var durationRow = Assert.IsAssignableFrom<Control>(page.AlertSeconds.Parent);
        var cpuRow = Assert.IsAssignableFrom<Control>(page.AlertCelsius.Parent);
        Assert.NotSame(durationRow, cpuRow);

        var durationTexts = durationRow.Controls.OfType<Label>().Select(l => l.Text).ToArray();
        Assert.Contains("Confirmar alertas após", durationTexts);
        Assert.Contains("segundos seguidos", durationTexts);
        Assert.Contains("CPU", page.AlertSeconds.AccessibleName);
        Assert.Contains("GPU", page.AlertSeconds.AccessibleName);
        Assert.Contains("RAM", page.AlertSeconds.AccessibleName);
        Assert.Contains("bateria", page.AlertSeconds.AccessibleName);

        Assert.Contains("CPU", page.AlertDurationNote.Text);
        Assert.Contains("GPU NVIDIA", page.AlertDurationNote.Text);
        Assert.Contains("RAM", page.AlertDurationNote.Text);
        Assert.Contains("bateria", page.AlertDurationNote.Text);

        Assert.DoesNotContain(page.AlertSeconds, cpuRow.Controls.Cast<Control>());
        var cpuTexts = cpuRow.Controls.OfType<Label>().Select(l => l.Text).ToArray();
        Assert.Contains("Avisar CPU acima de", cpuTexts);
        Assert.Contains("°C", cpuTexts);

        var gpuTexts = page.GpuAlertCelsius.Parent!.Controls.OfType<Label>().Select(l => l.Text).ToArray();
        Assert.Contains(gpuTexts, t => t.Contains("Frio", StringComparison.Ordinal));

        var ramTexts = page.RamAlertPercent.Parent!.Controls.OfType<Label>().Select(l => l.Text).ToArray();
        Assert.Contains(ramTexts, t => t.Contains("Monitor", StringComparison.Ordinal));

        var batTexts = page.LowBatteryAlertPercent.Parent!.Controls.OfType<Label>().Select(l => l.Text).ToArray();
        Assert.Contains(batTexts, t => t.Contains("Economia", StringComparison.Ordinal));
    }

    [Fact]
    public void MainForm_banner_de_erro_persiste_entre_abas_e_suporta_detalhes_copia_retry_e_dispensa()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        form.Show();

        Assert.False(form.RuntimeErrorBannerVisible);

        int retries = 0;
        int retriedEvents = 0;
        int dismissedEvents = 0;
        form.RuntimeErrorRetried += () => retriedEvents++;
        form.RuntimeErrorDismissed += () => dismissedEvents++;

        var state = new RuntimeErrorState(
            Summary: "Não foi possível aplicar o modo Frio.",
            Guidance: "Tente novamente ou verifique as Configurações.",
            TechnicalDetails: "Operação: ApplyMode(Frio)\r\nMensagem: Access denied",
            RetryAction: () => retries++,
            TargetTab: PanelTab.Settings);

        form.SetRuntimeError(state);
        Assert.True(form.RuntimeErrorBannerVisible);
        Assert.Equal(state.Summary, form.RuntimeErrorSummaryText);
        Assert.Equal(state.Guidance, form.RuntimeErrorGuidanceText);
        Assert.False(form.RuntimeErrorDetailsVisible);
        Assert.True(form.RuntimeErrorRetryButton.Visible);
        Assert.True(form.RuntimeErrorSettingsButton.Visible);
        Assert.True(form.RuntimeErrorToggleDetailsButton.Visible);
        Assert.True(form.RuntimeErrorCopyButton.Visible);
        Assert.True(form.RuntimeErrorDismissButton.Visible);

        // Permanece visível ao trocar de aba.
        form.ShowTab(PanelTab.Modes);
        Assert.True(form.RuntimeErrorBannerVisible);
        form.ShowTab(PanelTab.Tools);
        Assert.True(form.RuntimeErrorBannerVisible);

        // Expandir e recolher detalhes técnicos.
        form.ToggleRuntimeErrorDetails();
        Assert.True(form.RuntimeErrorDetailsVisible);
        Assert.Equal("Ocultar detalhes", form.RuntimeErrorToggleDetailsButton.Text);
        Assert.Contains("Access denied", form.RuntimeErrorDetailsText);
        form.ToggleRuntimeErrorDetails();
        Assert.False(form.RuntimeErrorDetailsVisible);
        Assert.Equal("Ver detalhes", form.RuntimeErrorToggleDetailsButton.Text);

        // Copiar detalhes.
        string? copied = null;
        Assert.True(form.CopyRuntimeErrorDetails(text => copied = text));
        Assert.NotNull(copied);
        Assert.Contains("Access denied", copied);
        Assert.Equal("Copiado", form.RuntimeErrorCopyButton.Text);

        // Abrir Configurações via botão do banner.
        form.RuntimeErrorSettingsButton.PerformClick();
        Assert.Equal(PanelTab.Settings, form.Tab);

        // Tentar novamente limpa o banner e executa o callback.
        form.TriggerRuntimeErrorRetry();
        Assert.Equal(1, retries);
        Assert.Equal(1, retriedEvents);
        Assert.False(form.RuntimeErrorBannerVisible);

        // Dispensar limpa o banner e dispara evento.
        form.SetRuntimeError(state);
        Assert.True(form.RuntimeErrorBannerVisible);
        form.DismissRuntimeError();
        Assert.False(form.RuntimeErrorBannerVisible);
        Assert.Equal(1, dismissedEvents);
    }
}
