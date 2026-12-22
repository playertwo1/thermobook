using System.Drawing;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class CustomProfileUiAndDeleteTests
{
    [Fact]
    public void PowerService_GetCustomProfileAutoImpact_detecta_bateria_tomada_e_programas()
    {
        Assert.False(PowerService.GetCustomProfileAutoImpact(null, "Programação").HasAny);
        Assert.False(PowerService.GetCustomProfileAutoImpact(new Settings(), "Programação").HasAny);
        Assert.False(PowerService.GetCustomProfileAutoImpact(new Settings(Auto: AutoRules.Default), "   ").HasAny);

        var settings = new Settings(
            Auto: new AutoRules(
                Enabled: false,
                OnBattery: "programação",
                OnAc: "PROGRAMAÇÃO",
                Programs:
                [
                    new("code", "Programação"),
                    new("ffmpeg", "Frio"),
                    new("msbuild", "programação"),
                ]));

        var impact = PowerService.GetCustomProfileAutoImpact(settings, "  Programação  ");
        Assert.True(impact.HasAny);
        Assert.True(impact.OnBattery);
        Assert.True(impact.OnAc);
        Assert.Equal(["code", "msbuild"], impact.Programs);

        var unrelated = PowerService.GetCustomProfileAutoImpact(settings, "Outro");
        Assert.False(unrelated.HasAny);
        Assert.False(unrelated.OnBattery);
        Assert.False(unrelated.OnAc);
        Assert.Empty(unrelated.Programs);
    }

    [Fact]
    public void PowerService_FormatDeleteCustomProfileConfirmation_lista_perfil_e_regras_afetadas()
    {
        var noImpact = new CustomProfileAutoImpact(false, false, []);
        string simple = PowerService.FormatDeleteCustomProfileConfirmation("Reunião", noImpact);
        Assert.Contains("\"Reunião\"", simple);
        Assert.DoesNotContain("modo automático", simple, StringComparison.OrdinalIgnoreCase);

        var withImpact = new CustomProfileAutoImpact(true, true, ["code", "msbuild"]);
        string detailed = PowerService.FormatDeleteCustomProfileConfirmation("Programação", withImpact);
        Assert.Contains("\"Programação\"", detailed);
        Assert.Contains("Na bateria", detailed);
        Assert.Contains("Na tomada", detailed);
        Assert.Contains("Programa: code", detailed);
        Assert.Contains("Programa: msbuild", detailed);
    }

    [Fact]
    public void MainForm_ComputeCustomDescriptionMaxWidth_usa_larguras_e_margens_reais()
    {
        int w96 = MainForm.ComputeCustomDescriptionMaxWidth(
            viewportWidth: 1000,
            paddingHorizontal: 24,
            customTableMarginHorizontal: 8,
            selectColWidth: 138,
            descMarginHorizontal: 16,
            editColWidth: 80,
            deleteColWidth: 84);
        Assert.Equal(1000 - 24 - 8 - 138 - 16 - 80 - 84, w96);

        int w192 = MainForm.ComputeCustomDescriptionMaxWidth(
            viewportWidth: 1000,
            paddingHorizontal: 48,
            customTableMarginHorizontal: 16,
            selectColWidth: 456,
            descMarginHorizontal: 32,
            editColWidth: 160,
            deleteColWidth: 168);
        Assert.Equal(120, w192);
    }

    [Fact]
    public void MainForm_SetCustomProfiles_descarta_todos_os_controles_da_linha_anterior()
    {
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            saveCustomProfile: (_, _, _, _) => null,
            deleteCustomProfile: _ => { });

        form.SetCustomProfiles(
        [
            new CustomPowerProfile("Programação", 3, 80),
            new CustomPowerProfile("Reunião", 0, 65),
        ]);

        var firstControls = form.CustomProfilesTable.Controls.Cast<Control>().ToArray();
        Assert.Equal(8, firstControls.Length);
        Assert.Equal(2, form.CustomProfileRows.Count);

        form.SetCustomProfiles([new CustomPowerProfile("Jogos", 2, 95)]);

        Assert.All(firstControls, c => Assert.True(c.IsDisposed));
        var secondControls = form.CustomProfilesTable.Controls.Cast<Control>().ToArray();
        Assert.Equal(4, secondControls.Length);

        form.SetCustomProfiles(null);
        Assert.All(secondControls, c => Assert.True(c.IsDisposed));
        Assert.Empty(form.CustomProfilesTable.Controls);
    }

    [Fact]
    public void MainForm_SetCustomProfiles_e_RescaleDpi_escalam_botoes_aplicam_reticencias_e_tooltip_completo()
    {
        const string longName = "Perfil muito longo para teste 32";
        Assert.Equal(PowerService.MaxCustomProfileNameLength, longName.Length);

        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            saveCustomProfile: (_, _, _, _) => null,
            deleteCustomProfile: _ => { });

        form.SetCustomProfiles(
        [
            new CustomPowerProfile("Jogos", 2, 95),
            new CustomPowerProfile(longName, 3, 80),
        ]);

        var longRow = form.CustomProfileRows.Single(r => r.Mode.Name == longName);
        Assert.True(longRow.SelectButton.AutoEllipsis);
        Assert.InRange(longRow.SelectButton.Width, 130, 220);
        Assert.True(longRow.EditButton.Width >= 72);
        Assert.True(longRow.DeleteButton.Width >= 76);
        string? tip = form.GetToolTip(longRow.SelectButton);
        Assert.NotNull(tip);
        Assert.Contains(longName, tip);
        Assert.Contains(longRow.Mode.Description, tip);

        // 150% DPI
        form.RescaleDpi(96, 144);
        Assert.InRange(longRow.SelectButton.Width, Theme.Scale(130, 144), Theme.Scale(220, 144));
        Assert.True(longRow.SelectButton.Height >= Theme.Scale(34, 144));
        Assert.True(longRow.EditButton.Width >= Theme.Scale(72, 144));
        Assert.True(longRow.EditButton.Height >= Theme.Scale(30, 144));
        Assert.True(longRow.DeleteButton.Width >= Theme.Scale(76, 144));
        Assert.True(longRow.DeleteButton.Height >= Theme.Scale(30, 144));
        Assert.Equal(new Padding(Theme.Scale(4, 144), Theme.Scale(3, 144), Theme.Scale(4, 144), Theme.Scale(3, 144)), longRow.SelectButton.Margin);
        Assert.Equal(new Padding(Theme.Scale(8, 144), 0, Theme.Scale(8, 144), 0), longRow.DescriptionLabel.Margin);

        // 200% DPI e reconstrução em 200%
        form.RescaleDpi(144, 192);
        Assert.InRange(longRow.SelectButton.Width, Theme.Scale(130, 192), Theme.Scale(220, 192));
        Assert.True(longRow.SelectButton.Height >= Theme.Scale(34, 192));
        Assert.True(longRow.EditButton.Width >= Theme.Scale(72, 192));
        Assert.True(longRow.DeleteButton.Width >= Theme.Scale(76, 192));

        form.SetCustomProfiles([new CustomPowerProfile(longName, 3, 80)]);
        var rebuiltRow = Assert.Single(form.CustomProfileRows);
        Assert.InRange(rebuiltRow.SelectButton.Width, Theme.Scale(130, 192), Theme.Scale(220, 192));
        Assert.True(rebuiltRow.SelectButton.Height >= Theme.Scale(34, 192));
        Assert.True(rebuiltRow.EditButton.Width >= Theme.Scale(72, 192));
        Assert.True(rebuiltRow.DeleteButton.Width >= Theme.Scale(76, 192));
    }

    [Fact]
    public void MainForm_excluir_perfil_pede_confirmacao_com_regras_afetadas_e_respeita_cancelamento()
    {
        var deleted = new List<string>();
        var prompts = new List<string>();
        bool confirmResult = false;
        var impact = new CustomProfileAutoImpact(OnBattery: true, OnAc: true, Programs: ["code"]);

        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            saveCustomProfile: (_, _, _, _) => null,
            deleteCustomProfile: name => deleted.Add(name),
            getCustomProfileAutoImpact: _ => impact,
            confirm: text => { prompts.Add(text); return confirmResult; });

        form.SetCustomProfiles([new CustomPowerProfile("Programação", 3, 80)]);
        // PerformClick só funciona com o botão visível.
        form.Show();
        form.ShowTab(PanelTab.Modes);
        var row = Assert.Single(form.CustomProfileRows);

        // Cancelar não exclui
        row.DeleteButton.PerformClick();
        Assert.Single(prompts);
        Assert.Contains("\"Programação\"", prompts[0]);
        Assert.Contains("Na bateria", prompts[0]);
        Assert.Contains("Na tomada", prompts[0]);
        Assert.Contains("Programa: code", prompts[0]);
        Assert.Empty(deleted);

        // Confirmar executa a exclusão
        confirmResult = true;
        row.DeleteButton.PerformClick();
        Assert.Equal(2, prompts.Count);
        Assert.Equal(["Programação"], deleted);
    }

    [Fact]
    public void QuickPanel_escala_botoes_e_limita_largura_com_nome_de_32_caracteres_e_tooltip_completo()
    {
        const string longName = "Perfil muito longo para teste 32";
        Assert.Equal(PowerService.MaxCustomProfileNameLength, longName.Length);

        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        panel.SetCustomProfiles([new CustomPowerProfile(longName, 3, 80)]);

        Assert.Equal(280, panel.MinimumSize.Width);
        Assert.Equal(360, panel.MaximumSize.Width);

        var customEntry = panel.ModeButtons.Single(kv => kv.Key.Name == longName);
        var btn = customEntry.Value;
        Assert.True(btn.AutoEllipsis);
        Assert.Equal(84, btn.MinimumSize.Width);
        Assert.Equal(108, btn.MaximumSize.Width);
        Assert.True(btn.MinimumSize.Height >= 36);
        Assert.Equal(btn.MinimumSize.Height, btn.MaximumSize.Height);

        string? tip = panel.GetToolTip(btn);
        Assert.NotNull(tip);
        Assert.Contains(longName, tip);
        Assert.Contains(customEntry.Key.Description, tip);

        panel.SetShortcuts(null, "Ctrl+Alt+M", null);
        string? shortcutTip = panel.GetToolTip(btn);
        Assert.NotNull(shortcutTip);
        Assert.Contains(longName, shortcutTip);
        Assert.Contains(customEntry.Key.Description, shortcutTip);
        Assert.Contains("Ctrl+Alt+M", shortcutTip);

        // 150% DPI
        panel.RescaleDpi(96, 144);
        Assert.Equal(Theme.Scale(280, 144), panel.MinimumSize.Width);
        Assert.Equal(Theme.Scale(360, 144), panel.MaximumSize.Width);
        Assert.Equal(Theme.Scale(84, 144), btn.MinimumSize.Width);
        Assert.Equal(Theme.Scale(108, 144), btn.MaximumSize.Width);
        Assert.True(btn.MinimumSize.Height >= Theme.Scale(36, 144));
        Assert.Equal(new Padding(Theme.Scale(2, 144)), btn.Margin);
        Assert.Equal(new Padding(Theme.Scale(4, 144)), btn.Padding);

        // 200% DPI e reconstrução em 200%
        panel.RescaleDpi(144, 192);
        panel.SetCustomProfiles([new CustomPowerProfile(longName, 3, 80)]);
        var rebuiltBtn = panel.ModeButtons.Single(kv => kv.Key.Name == longName).Value;
        Assert.Equal(Theme.Scale(280, 192), panel.MinimumSize.Width);
        Assert.Equal(Theme.Scale(360, 192), panel.MaximumSize.Width);
        Assert.Equal(Theme.Scale(84, 192), rebuiltBtn.MinimumSize.Width);
        Assert.Equal(Theme.Scale(108, 192), rebuiltBtn.MaximumSize.Width);
        Assert.True(rebuiltBtn.MinimumSize.Height >= Theme.Scale(36, 192));
        Assert.Equal(new Padding(Theme.Scale(2, 192)), rebuiltBtn.Margin);
        Assert.Equal(new Padding(Theme.Scale(4, 192)), rebuiltBtn.Padding);
        Assert.True(rebuiltBtn.AutoEllipsis);
    }
}
