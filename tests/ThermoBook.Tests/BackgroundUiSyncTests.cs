using System.Windows.Forms;
using ThermoBook;

namespace ThermoBook.Tests;

public sealed class BackgroundUiSyncTests
{
    [Fact]
    public void BackgroundUiState_Normalize_zera_prazo_e_lease_quando_inativo()
    {
        var until = new DateTime(2026, 5, 10, 18, 0, 0, DateTimeKind.Utc);

        var inactive = BackgroundUiState.Normalize(false, until, keepScreenOn: true, isAutoLease: true, autoProcessName: "ffmpeg");
        Assert.False(inactive.IsActive);
        Assert.Null(inactive.UntilUtc);
        Assert.True(inactive.KeepScreenOn);
        Assert.False(inactive.IsAutoLease);
        Assert.Null(inactive.AutoProcessName);

        var manualActive = BackgroundUiState.Normalize(true, until, keepScreenOn: false, isAutoLease: false, autoProcessName: "ffmpeg");
        Assert.True(manualActive.IsActive);
        Assert.Equal(until, manualActive.UntilUtc);
        Assert.False(manualActive.IsAutoLease);
        Assert.Null(manualActive.AutoProcessName);

        var autoActive = BackgroundUiState.Normalize(true, null, keepScreenOn: true, isAutoLease: true, autoProcessName: "obs64");
        Assert.True(autoActive.IsActive);
        Assert.True(autoActive.IsAutoLease);
        Assert.Equal("obs64", autoActive.AutoProcessName);
    }

    [Fact]
    public void FormatButtonText_e_FormatBadgeText_suportam_SingleLine_e_CompactTwoLine()
    {
        var now = new DateTime(2026, 5, 10, 15, 0, 0, DateTimeKind.Utc);
        var until = now.AddMinutes(45);

        Assert.Equal("Modo segundo plano", BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.SingleLine, false, null, now));
        Assert.Equal("Segundo\nplano desligado", BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.CompactTwoLine, false, null, now));

        Assert.Equal(
            "Modo segundo plano: automático · tela ligada",
            BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.SingleLine, true, null, now, keepScreenOn: true, isAutoProcessLease: true));
        Assert.Equal(
            "Segundo plano\nautomático · tela",
            BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.CompactTwoLine, true, null, now, keepScreenOn: true, isAutoProcessLease: true));

        Assert.Contains("45 min", BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.SingleLine, true, until, now));
        Assert.Contains("45 min", BackgroundUiSync.FormatButtonText(BackgroundUiLayoutStyle.CompactTwoLine, true, until, now));

        Assert.Equal("", BackgroundUiSync.FormatBadgeText(false, null, now));
        Assert.Equal(
            "Segundo plano · automático (ffmpeg) · tela ligada",
            BackgroundUiSync.FormatBadgeText(true, null, now, keepScreenOn: true, isAutoProcessLease: true, autoProcessName: "ffmpeg"));
    }

    [Fact]
    public void BackgroundUiSync_Apply_e_RefreshCountdown_fazem_throttling_de_tooltip_e_atualizam_selo()
    {
        using var button = Theme.Button("Modo segundo plano", 180);
        using var tip = new ToolTip();
        using var badge = new Label();
        var sync = new BackgroundUiSync(button, tip, BackgroundUiLayoutStyle.SingleLine, badge: badge);

        var now = new DateTime(2026, 5, 10, 15, 0, 0, DateTimeKind.Utc);
        var until = now.AddMinutes(30);

        sync.Apply(new BackgroundUiState(true, until, KeepScreenOn: false, IsAutoLease: false, AutoProcessName: null), now);
        Assert.True(badge.Visible);
        Assert.Contains("30 min", button.Text);
        Assert.Contains("30 min", badge.Text);
        int tipsAfterApply = sync.ToolTipUpdateCount;
        Assert.Equal(1, tipsAfterApply);

        // Mesmo minuto: tooltip não deve ser regravado
        sync.RefreshCountdown(now.AddSeconds(10));
        Assert.Equal(tipsAfterApply, sync.ToolTipUpdateCount);

        // Minuto seguinte: texto, selo e tooltip atualizam
        sync.RefreshCountdown(now.AddMinutes(2));
        Assert.Contains("28 min", button.Text);
        Assert.Contains("28 min", badge.Text);
        Assert.True(sync.ToolTipUpdateCount > tipsAfterApply);

        // Desligar oculta o selo e limpa estado
        sync.Apply(new BackgroundUiState(false, null, KeepScreenOn: false, IsAutoLease: false, AutoProcessName: null), now.AddMinutes(3));
        Assert.False(badge.Visible);
        Assert.Equal("Modo segundo plano", button.Text);
    }
}
