using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class AlertRecoveryAndErrorBannerTests
{
    private static Snapshot SampleSnapshot(double temp = 55, double cpu = 20, double gpu = 10, double ram = 50) =>
        new(cpu, 2.4, 95, gpu, gpu, 0, 0, ram, 100, 10, 0, 0, 100e9, [temp]);

    [Fact]
    public void PrepareGpuOverheatBalloon_acionavel_quando_turbo_ligado_e_informativo_quando_desligado()
    {
        var (kindOn, textOn) = TrayApp.PrepareGpuOverheatBalloon(87, 30, turboOn: true);
        Assert.Equal(TrayBalloonKind.GpuOverheatAlert, kindOn);
        Assert.Contains("87 °C", textOn);
        Assert.Contains("30 s", textOn);
        Assert.Contains("perfil Frio", textOn);

        var (kindOff, textOff) = TrayApp.PrepareGpuOverheatBalloon(87, 30, turboOn: false);
        Assert.Equal(TrayBalloonKind.None, kindOff);
        Assert.DoesNotContain("Clique aqui", textOff);
    }

    [Fact]
    public void PrepareHighRamBalloon_sempre_acionavel_para_abrir_Monitor()
    {
        var (kind, text) = TrayApp.PrepareHighRamBalloon(92, 45);
        Assert.Equal(TrayBalloonKind.HighRamAlert, kind);
        Assert.Contains("92%", text);
        Assert.Contains("45 s", text);
        Assert.Contains("Monitor", text);
    }

    [Fact]
    public void PrepareLowBatteryBalloon_acionavel_quando_nao_esta_em_Economia()
    {
        var (kind, text) = TrayApp.PrepareLowBatteryBalloon(18, 30, alreadyEconomy: false);
        Assert.Equal(TrayBalloonKind.LowBatteryAlert, kind);
        Assert.Contains("18%", text);
        Assert.Contains("perfil Economia", text);

        var (kindEcon, textEcon) = TrayApp.PrepareLowBatteryBalloon(18, 30, alreadyEconomy: true);
        Assert.Equal(TrayBalloonKind.None, kindEcon);
        Assert.DoesNotContain("Clique aqui", textEcon);
    }

    [Fact]
    public void ResolveBalloonClickAction_mapeia_todos_os_tipos_de_balao()
    {
        (TrayBalloonKind Kind, TrayBalloonAction Expected)[] cases =
        [
            (TrayBalloonKind.OverheatAlert, TrayBalloonAction.ApplyCold),
            (TrayBalloonKind.GpuOverheatAlert, TrayBalloonAction.ApplyCold),
            (TrayBalloonKind.HighRamAlert, TrayBalloonAction.OpenMonitor),
            (TrayBalloonKind.LowBatteryAlert, TrayBalloonAction.ApplyEconomy),
            (TrayBalloonKind.RuntimeError, TrayBalloonAction.OpenPanel),
            (TrayBalloonKind.UpdateAvailable, TrayBalloonAction.InstallUpdate),
            (TrayBalloonKind.BackgroundPreExpiry, TrayBalloonAction.ExtendBackground),
            (TrayBalloonKind.BackgroundExpired, TrayBalloonAction.EnableBackground),
            (TrayBalloonKind.None, TrayBalloonAction.None),
        ];
        foreach (var (kind, expected) in cases)
            Assert.Equal(expected, TrayApp.ResolveBalloonClickAction(kind));
    }

    [Fact]
    public void MainForm_RuntimeErrorBanner_exibe_executa_acoes_copia_detalhes_e_dispensa()
    {
        int retries = 0;
        string? copied = null;
        int dismissed = 0;

        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            copyToClipboard: text => copied = text);
        form.Show();
        form.RuntimeErrorDismissed += () => dismissed++;

        Assert.False(form.RuntimeErrorBannerVisible);

        var error = new RuntimeErrorState(
            "Não consegui aplicar o modo Frio.",
            "Tente novamente ou confira o plano de energia.",
            "Win32 error 5: acesso negado",
            RetryAction: () => retries++,
            ShowOpenSettings: true);

        form.ShowRuntimeError(error);
        Assert.True(form.RuntimeErrorBannerVisible);
        Assert.Contains("Não consegui aplicar o modo Frio.", form.RuntimeErrorHeadlineText);
        Assert.True(form.RuntimeErrorRetryButton.Visible);
        Assert.True(form.RuntimeErrorSettingsButton.Visible);
        Assert.True(form.RuntimeErrorCopyButton.Visible);
        Assert.True(form.RuntimeErrorDismissButton.Visible);

        form.RuntimeErrorRetryButton.PerformClick();
        Assert.Equal(1, retries);

        form.RuntimeErrorCopyButton.PerformClick();
        Assert.NotNull(copied);
        Assert.Contains("Win32 error 5", copied);

        form.RuntimeErrorSettingsButton.PerformClick();
        Assert.True(form.IsSettingsVisible);

        form.RuntimeErrorDismissButton.PerformClick();
        Assert.False(form.RuntimeErrorBannerVisible);
        Assert.Equal(1, dismissed);
    }

    [Fact]
    public void TrayStatus_e_tooltip_refletem_erro_de_execucao_ativo_e_limpam_ao_dispensar()
    {
        var snap = SampleSnapshot();
        var (statusErr, tipErr) = TrayApp.FormatTrayStatus(
            snap, "Equilibrado", sensorError: null, clamshell: false, runtimeError: "Falha ao salvar configurações.");
        Assert.Contains("Aviso no painel", statusErr);
        Assert.Contains("Falha ao salvar configurações.", tipErr);
        Assert.True(tipErr.Length <= 127);

        string? shownStatus = null;
        TrayApp.TrayTooltipThrottleState tipState = default;
        var (_, _, changed1, _) = TrayApp.PrepareTrayText(
            snap, "Equilibrado", null, force: false, nowMs: 1000,
            ref shownStatus, ref tipState, runtimeError: null);
        Assert.True(changed1);

        // Erro de execução força atualização imediata mesmo dentro do intervalo mínimo de throttle.
        var (_, _, changed2, tip2) = TrayApp.PrepareTrayText(
            snap, "Equilibrado", null, force: false, nowMs: 1500,
            ref shownStatus, ref tipState, runtimeError: "Falha de energia");
        Assert.True(changed2);
        Assert.Contains("Falha de energia", tip2);

        // Limpar erro também atualiza imediatamente.
        var (_, _, changed3, tip3) = TrayApp.PrepareTrayText(
            snap, "Equilibrado", null, force: false, nowMs: 2000,
            ref shownStatus, ref tipState, runtimeError: null);
        Assert.True(changed3);
        Assert.DoesNotContain("Falha de energia", tip3);
    }
}
