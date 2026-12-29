using System.Drawing;
using System.Windows.Forms;

namespace ThermoBook.Tests;

public class ConfirmDialogTests
{
    [Fact]
    public void ConfirmDialog_aviso_destrutivo_usa_tema_AMOLED_e_foco_seguro_em_Cancelar()
    {
        using var dialog = new ConfirmDialog(
            "Remover os apps selecionados permanentemente?",
            title: "ThermoBook",
            confirmText: "Remover",
            cancelText: "Cancelar",
            tone: ConfirmTone.Warning,
            defaultToCancel: true,
            hasOwner: true);

        Assert.Equal("ThermoBook", dialog.Text);
        Assert.Equal(Theme.Bg, dialog.BackColor);
        Assert.Equal(Theme.Fg, dialog.ForeColor);
        Assert.Equal("Atenção", dialog.BadgeLabel.Text);
        Assert.Equal(Theme.TempWarm, dialog.BadgeLabel.ForeColor);
        Assert.Equal("Remover os apps selecionados permanentemente?", dialog.MessageLabel.Text);
        Assert.Equal(FormStartPosition.CenterParent, dialog.StartPosition);
        Assert.False(dialog.ShowInTaskbar);
        Assert.False(dialog.MaximizeBox);
        Assert.False(dialog.MinimizeBox);

        // Ação destrutiva: foco, Enter e Esc ficam em Cancelar
        Assert.Same(dialog.CancelDialogButton, dialog.AcceptButton);
        Assert.Same(dialog.CancelDialogButton, dialog.CancelButton);
        Assert.Same(dialog.CancelDialogButton, dialog.DefaultFocusButton);
        Assert.Equal(0, dialog.CancelDialogButton.TabIndex);
        Assert.Equal(1, dialog.ConfirmButton.TabIndex);
        Assert.Equal(DialogResult.Cancel, dialog.CancelDialogButton.DialogResult);
        Assert.Equal(DialogResult.OK, dialog.ConfirmButton.DialogResult);

        dialog.Show();
        Assert.Same(dialog.CancelDialogButton, dialog.ActiveControl);
    }

    [Fact]
    public void ConfirmDialog_pergunta_destaca_confirmar_e_centraliza_sem_dono()
    {
        var workArea = new Rectangle(100, 50, 1280, 720);
        using var dialog = new ConfirmDialog(
            "Instalar a nova versão agora?",
            title: "Atualizar ThermoBook",
            confirmText: "Instalar",
            cancelText: "Cancelar",
            tone: ConfirmTone.Question,
            defaultToCancel: false,
            hasOwner: false,
            targetWorkingArea: workArea);

        Assert.Equal("Confirmação", dialog.BadgeLabel.Text);
        Assert.Equal(Theme.Accent, dialog.BadgeLabel.ForeColor);
        Assert.Equal(Theme.Accent, dialog.ConfirmButton.BackColor);
        Assert.Same(dialog.ConfirmButton, dialog.AcceptButton);
        Assert.Same(dialog.CancelDialogButton, dialog.CancelButton);
        Assert.Same(dialog.ConfirmButton, dialog.DefaultFocusButton);
        Assert.Equal(FormStartPosition.Manual, dialog.StartPosition);

        dialog.Show();
        Assert.Same(dialog.ConfirmButton, dialog.ActiveControl);
        Assert.Equal(CustomBackgroundDialog.ComputeCenteredLocation(dialog.Size, workArea), dialog.Location);
    }

    [Fact]
    public void ConfirmDialog_RescaleDpi_escala_largura_da_mensagem_e_fonte_do_selo_sem_vazar()
    {
        using var dialog = new ConfirmDialog(
            "Mensagem longa para verificar quebra de linha e reescala em monitores de alto DPI.",
            defaultToCancel: true);

        int width96 = dialog.MessageLabel.MaximumSize.Width;
        float badgeSize96 = dialog.BadgeLabel.Font.Size;

        dialog.RescaleDpi(96, 144);

        Assert.Equal(Theme.Scale(ConfirmDialog.MessageLogicalMaxWidth, 144), dialog.MessageLabel.MaximumSize.Width);
        Assert.True(dialog.MessageLabel.MaximumSize.Width > width96);
        Assert.True(dialog.BadgeLabel.Font.Size > badgeSize96);
        Assert.Same(dialog.BadgeFont, dialog.BadgeLabel.Font);
        Assert.True(dialog.BadgeLabel.Font.Height > 0);
    }

    [Fact]
    public void Theme_UiSemiboldFont_e_MainForm_usam_tipografia_unificada()
    {
        using var uiFont = Theme.UiFont(9.5f);
        using var semiFont = Theme.UiSemiboldFont(10f);

        Assert.True(uiFont.Height > 0);
        Assert.True(semiFont.Height > 0);

        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        Assert.Equal(uiFont.FontFamily.Name, form.Font.FontFamily.Name);
        Assert.Equal(9.5f, form.Font.Size);
    }
}
