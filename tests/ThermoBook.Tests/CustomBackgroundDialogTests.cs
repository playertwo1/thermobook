using System.Drawing;
using System.Windows.Forms;
using ThermoBook;

namespace ThermoBook.Tests;

public sealed class CustomBackgroundDialogTests
{
    [Fact]
    public void CustomBackgroundDialog_usa_tema_escuro_e_alerta_em_duracao_zero()
    {
        var nowUtc = new DateTime(2026, 5, 10, 15, 0, 0, DateTimeKind.Utc);
        using var dialog = new CustomBackgroundDialog(nowUtc: nowUtc);

        Assert.Equal(Theme.Bg, dialog.BackColor);
        Assert.Equal(Theme.Fg, dialog.ForeColor);
        Assert.Equal(Theme.Raised, dialog.HoursInput.BackColor);
        Assert.Equal(Theme.Fg, dialog.HoursInput.ForeColor);
        Assert.Equal(Theme.Raised, dialog.MinutesInput.BackColor);
        Assert.Equal(Theme.Raised, dialog.ClockHourInput.BackColor);
        Assert.Equal(Theme.Raised, dialog.ClockMinuteInput.BackColor);
        Assert.Equal(FormStartPosition.CenterScreen, dialog.StartPosition);
        Assert.True(dialog.OkButton.Enabled);
        Assert.Equal(AccessibleRole.StaticText, dialog.PreviewLabel.AccessibleRole);

        // Duração 0h 0min ativa semântica de alerta e desabilita Ativar
        dialog.HoursInput.Value = 0;
        dialog.MinutesInput.Value = 0;

        Assert.False(dialog.OkButton.Enabled);
        Assert.Equal(Theme.TempHot, dialog.PreviewLabel.ForeColor);
        Assert.Equal(AccessibleRole.Alert, dialog.PreviewLabel.AccessibleRole);
        Assert.Contains("1 minuto", dialog.PreviewLabel.Text, StringComparison.OrdinalIgnoreCase);

        // Voltar para duração válida restaura cor e papel estático
        dialog.MinutesInput.Value = 15;
        Assert.True(dialog.OkButton.Enabled);
        Assert.Equal(Theme.Muted, dialog.PreviewLabel.ForeColor);
        Assert.Equal(AccessibleRole.StaticText, dialog.PreviewLabel.AccessibleRole);
    }

    [Fact]
    public void CustomBackgroundDialog_define_StartPosition_conforme_dono_ou_monitor_alvo()
    {
        using var withOwner = new CustomBackgroundDialog(hasOwner: true, targetWorkingArea: new Rectangle(1920, 0, 1920, 1040));
        Assert.Equal(FormStartPosition.CenterParent, withOwner.StartPosition);

        using var withArea = new CustomBackgroundDialog(hasOwner: false, targetWorkingArea: new Rectangle(1920, 0, 1920, 1040));
        Assert.Equal(FormStartPosition.Manual, withArea.StartPosition);
    }

    [Fact]
    public void ComputeCenteredLocation_centraliza_em_monitor_secundario_e_limita_nas_bordas()
    {
        var secondary = new Rectangle(1920, 100, 1920, 1040);
        var centered = CustomBackgroundDialog.ComputeCenteredLocation(new Size(320, 240), secondary);
        Assert.Equal(new Point(1920 + (1920 - 320) / 2, 100 + (1040 - 240) / 2), centered);

        // Se o diálogo for maior que a área útil, fixa no canto superior esquerdo da área
        var tiny = new Rectangle(-1280, 0, 200, 150);
        var clamped = CustomBackgroundDialog.ComputeCenteredLocation(new Size(350, 260), tiny);
        Assert.Equal(new Point(-1280, 0), clamped);
    }

    [Fact]
    public void CustomBackgroundDialog_reescala_DPI_e_libera_fonte_no_Dispose()
    {
        var dialog = new CustomBackgroundDialog();
        var font = dialog.BaseFont;
        dialog.RescaleDpi(96, 144);
        Assert.Equal(Theme.Scale(CustomBackgroundDialog.PreviewLogicalMaxWidth, 144), dialog.PreviewLabel.MaximumSize.Width);

        dialog.Dispose();
        Assert.Throws<ArgumentException>(() => _ = font.GetHeight());
    }
}
