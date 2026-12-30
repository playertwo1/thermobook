using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class SettingsUxTests
{
    private static SettingsPage CreatePage(List<Settings> saved) =>
        new(
            edit =>
            {
                var current = saved.Count > 0 ? saved[^1] : new Settings();
                var next = edit(current);
                saved.Add(next);
                return null;
            },
            _ => { });

    [Fact]
    public void SectionJumpBar_contem_as_seis_secoes_incluindo_Diagnostico_e_atualiza_destaque()
    {
        List<Settings> saved = [];
        using var page = CreatePage(saved);
        page.Show(new Settings(), startup: false);

        var expected = new (SettingsPage.SettingsSection Section, string Label)[]
        {
            (SettingsPage.SettingsSection.Pill, "Pílula"),
            (SettingsPage.SettingsSection.Hotkeys, "Atalhos"),
            (SettingsPage.SettingsSection.Alerts, "Alertas"),
            (SettingsPage.SettingsSection.AutoMode, "Automático"),
            (SettingsPage.SettingsSection.System, "Sistema"),
            (SettingsPage.SettingsSection.Diagnostics, "Diagnóstico"),
        };
        foreach (var (section, label) in expected)
        {
            Assert.True(page.SectionJumpButtons.TryGetValue(section, out var btn), $"Botão de salto '{label}' ausente.");
            Assert.Equal(label, btn.Text);
        }

        page.JumpToSection(SettingsPage.SettingsSection.Diagnostics);
        Assert.Equal(SettingsPage.SettingsSection.Diagnostics, page.ActiveSection);
        Assert.Equal(Theme.Accent, page.SectionJumpButtons[SettingsPage.SettingsSection.Diagnostics].BackColor);
    }

    [Fact]
    public void Opacidade_da_pilula_destaca_preset_ativo_e_limpa_em_valor_personalizado()
    {
        List<Settings> saved = [];
        using var page = CreatePage(saved);

        page.Show(new Settings { PillOpacityPercent = 80 }, startup: false);
        Assert.Equal(Theme.Accent, page.PillOpacityPresetButtons[80].BackColor);
        Assert.NotEqual(Theme.Accent, page.PillOpacityPresetButtons[100].BackColor);

        page.PillOpacity.Value = 73;
        Assert.All(page.PillOpacityPresetButtons.Values, btn => Assert.NotEqual(Theme.Accent, btn.BackColor));
    }

    [Fact]
    public void Atalhos_opcionais_iniciam_recolhidos_alternam_e_expandem_automaticamente_em_conflito()
    {
        List<Settings> saved = [];
        using var page = CreatePage(saved);

        page.Show(new Settings { TogglePillHotkey = "Ctrl+Alt+P" }, startup: false);
        Assert.False(page.OptionalHotkeysExpanded);
        Assert.Contains("1/10 configurados", page.OptionalHotkeysToggle.Text);

        page.OptionalHotkeysToggle.PerformClick();
        Assert.True(page.OptionalHotkeysExpanded);
        Assert.Contains("Ocultar", page.OptionalHotkeysToggle.Text);

        page.OptionalHotkeysToggle.PerformClick();
        Assert.False(page.OptionalHotkeysExpanded);

        // Conflito em um atalho opcional deve expandir automaticamente para o usuário ver o erro.
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.TogglePill] = HotkeySlotState.Conflict("Conflito simulado"),
        };
        page.Show(new Settings { TogglePillHotkey = "Ctrl+Alt+P" }, startup: false, hotkeyStates: states);
        Assert.True(page.OptionalHotkeysExpanded);
    }

    [Fact]
    public void Agenda_impede_desmarcar_ultimo_dia_e_avisa_quando_inicio_igual_ao_fim()
    {
        List<Settings> saved = [];
        using var page = CreatePage(saved);

        var auto = new AutoRules
        {
            Enabled = true,
            OnSchedule = "Frio",
            ScheduleStart = "22:00",
            ScheduleEnd = "07:00",
            ScheduleDays = [DayOfWeek.Monday],
        };
        page.Show(new Settings { Auto = auto }, startup: false);

        // Tentar desmarcar o único dia selecionado mantém o dia marcado e exibe aviso inline.
        page.ScheduleDayChecks[DayOfWeek.Monday].Checked = false;
        Assert.True(page.ScheduleDayChecks[DayOfWeek.Monday].Checked);
        Assert.True(page.ScheduleStatus.Visible);
        Assert.Contains("Pelo menos um dia", page.ScheduleStatus.Text);

        // Definir início == fim exibe aviso inline de validação.
        page.ScheduleEndHour.Value = 22;
        page.ScheduleEndMinute.Value = 0;
        Assert.True(page.ScheduleStatus.Visible);
        Assert.Contains("Horário de início e fim iguais", page.ScheduleStatus.Text);
    }

    [Fact]
    public void Adaptador_de_rede_lista_Automatico_e_persiste_escolha()
    {
        List<Settings> saved = [];
        using var page = CreatePage(saved);

        page.Show(new Settings(), startup: false);
        page.UpdateNetworkAdapters(["Wi-Fi", "Ethernet"]);

        Assert.Equal("Automático", page.NetworkAdapter.SelectedItem);
        page.NetworkAdapter.SelectedItem = "Wi-Fi";
        Assert.Equal("Wi-Fi", saved[^1].NetworkAdapter);

        page.NetworkAdapter.SelectedItem = "Automático";
        Assert.Null(saved[^1].NetworkAdapter);
    }
}
