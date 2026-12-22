using System.Drawing;
using System.Windows.Forms;
using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class HotkeyUxTests
{
    [Theory]
    [InlineData("D", "modificador")]
    [InlineData("Ctrl+", "tecla principal")]
    [InlineData("Ctrl+Alt+Shift+Win", "tecla principal")]
    [InlineData("Banana+D", "Modificador desconhecido")]
    [InlineData("Ctrl+Foo", "Tecla não suportada")]
    [InlineData("Ctrl+F25", "Tecla não suportada")]
    public void TryParse_retorna_motivo_especifico_de_erro(string input, string expectedSubstring)
    {
        Assert.False(HotkeyService.TryParse(input, out _, out _, out string? error));
        Assert.NotNull(error);
        Assert.Contains(expectedSubstring, error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Atalho inválido.", error);
    }

    [Theory]
    [InlineData("shift+alt+ctrl+d", "Ctrl+Alt+Shift+D")]
    [InlineData(" win + f12 ", "Win+F12")]
    [InlineData("control+5", "Ctrl+5")]
    public void TryFormat_normaliza_ordem_caixa_e_espacos(string raw, string expected)
    {
        Assert.True(HotkeyService.TryFormat(raw, out string normalized, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(Keys.D, Keys.Control | Keys.Alt | Keys.Shift, false, "Ctrl+Alt+Shift+D")]
    [InlineData(Keys.D5, Keys.Shift, false, "Shift+5")]
    [InlineData(Keys.F12, Keys.None, true, "Win+F12")]
    [InlineData(Keys.F24, Keys.Control | Keys.Alt, true, "Ctrl+Alt+Win+F24")]
    public void TryFromKeyEvent_formata_combinacoes_validas(Keys key, Keys mods, bool win, string expected)
    {
        Assert.True(HotkeyService.TryFromKeyEvent(key, mods, win, out string formatted, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void TryFromKeyEvent_rejeita_sem_modificador_e_tecla_nao_suportada_com_motivo()
    {
        Assert.False(HotkeyService.TryFromKeyEvent(Keys.K, Keys.None, false, out _, out string? noModErr));
        Assert.Contains("modificador", noModErr!, StringComparison.OrdinalIgnoreCase);

        Assert.False(HotkeyService.TryFromKeyEvent(Keys.Space, Keys.Control, false, out _, out string? unsupportedErr));
        Assert.Contains("Tecla não suportada", unsupportedErr!, StringComparison.OrdinalIgnoreCase);

        Assert.True(HotkeyService.IsModifierKey(Keys.ControlKey));
        Assert.True(HotkeyService.IsModifierKey(Keys.Menu));
        Assert.True(HotkeyService.IsModifierKey(Keys.ShiftKey));
        Assert.True(HotkeyService.IsModifierKey(Keys.LWin));
    }

    [Fact]
    public void PillForm_ModeColor_distingue_Alto_e_Maximo_sem_usar_cores_de_alerta_termico()
    {
        var alto = PillForm.ModeColor("Alto");
        var maximo = PillForm.ModeColor("Máximo");
        Assert.NotEqual(alto, maximo);

        var allColors = PowerService.Modes.Select(m => PillForm.ModeColor(m.Name)).ToList();
        Assert.Equal(PowerService.Modes.Length, allColors.Distinct().Count());
        Assert.DoesNotContain(Theme.TempHot, allColors);
        Assert.DoesNotContain(Theme.TempWarm, allColors);
    }

    [Fact]
    public void ModeHudForm_ComputeLocation_centraliza_na_base_e_limita_na_area_util()
    {
        var area = new Rectangle(100, 50, 1920, 1040);
        var hudSize = new Size(300, 72);
        var loc100 = ModeHudForm.ComputeLocation(hudSize, area, 1f);
        Assert.Equal(new Point(910, 970), loc100);
        Assert.True(area.Contains(new Rectangle(loc100, hudSize)));

        var loc150 = ModeHudForm.ComputeLocation(new Size(450, 108), area, 1.5f);
        Assert.True(area.Contains(new Rectangle(loc150, new Size(450, 108))));

        var tinyArea = new Rectangle(0, 0, 240, 80);
        var clamped = ModeHudForm.ComputeLocation(new Size(300, 100), tinyArea, 1f);
        Assert.Equal(new Point(0, 0), clamped);
    }

    [Fact]
    public void RegisterInitialHotkeys_persiste_estados_por_slot_inclusive_conflito_e_invalido()
    {
        var settings = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "K", QuickPanelHotkey: "");
        string? err = TrayApp.RegisterInitialHotkeys(
            settings,
            (action, _) => action != TrayApp.HotkeyAction.DisplayOff,
            out var states);

        Assert.NotNull(err);
        Assert.Equal(HotkeyRegistrationStatus.Conflict, states[TrayApp.HotkeyAction.DisplayOff].Status);
        Assert.Contains("Ctrl+Alt+D", states[TrayApp.HotkeyAction.DisplayOff].Message!);
        Assert.Equal(HotkeyRegistrationStatus.Invalid, states[TrayApp.HotkeyAction.CycleMode].Status);
        Assert.Contains("modificador", states[TrayApp.HotkeyAction.CycleMode].Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HotkeyRegistrationStatus.Disabled, states[TrayApp.HotkeyAction.QuickPanel].Status);
    }

    [Fact]
    public void ReconcileHotkeys_preserva_conflito_inicial_em_edicoes_nao_relacionadas_e_limpa_ao_resolver()
    {
        var initial = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "Ctrl+Alt+P");
        HashSet<TrayApp.HotkeyAction> live = [TrayApp.HotkeyAction.CycleMode, TrayApp.HotkeyAction.QuickPanel];
        TrayApp.RegisterInitialHotkeys(initial, (action, _) => live.Contains(action), out var states);
        Assert.Equal(HotkeyRegistrationStatus.Conflict, states[TrayApp.HotkeyAction.DisplayOff].Status);

        // Mudança não relacionada preserva o estado de conflito do slot DisplayOff.
        var (unrelated, unrelatedErr) = TrayApp.ReconcileHotkeys(
            initial,
            initial with { AlertCelsius = 88 },
            (_, _) => true,
            isRegistered: live.Contains,
            retryAction: null,
            slotStates: states);
        Assert.Null(unrelatedErr);
        Assert.Equal("Ctrl+Alt+D", unrelated.Hotkey);
        Assert.Equal(HotkeyRegistrationStatus.Conflict, states[TrayApp.HotkeyAction.DisplayOff].Status);

        // Limpar o slot muda o estado para Disabled.
        var (cleared, clearErr) = TrayApp.ReconcileHotkeys(
            unrelated,
            unrelated with { Hotkey = "" },
            (_, _) => true,
            isRegistered: live.Contains,
            retryAction: TrayApp.HotkeyAction.DisplayOff,
            slotStates: states);
        Assert.Null(clearErr);
        Assert.Equal("", cleared.Hotkey);
        Assert.Equal(HotkeyRegistrationStatus.Disabled, states[TrayApp.HotkeyAction.DisplayOff].Status);
    }

    [Fact]
    public void ActiveShortcutText_oculta_atalhos_desativados_em_conflito_ou_invalidos()
    {
        var settings = new Settings(Hotkey: "ctrl+alt+d", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "");
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Conflict("já em uso"),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Disabled(),
        };

        Assert.Equal("Ctrl+Alt+D", TrayApp.ActiveShortcutText(settings, TrayApp.HotkeyAction.DisplayOff, states));
        Assert.Null(TrayApp.ActiveShortcutText(settings, TrayApp.HotkeyAction.CycleMode, states));
        Assert.Null(TrayApp.ActiveShortcutText(settings, TrayApp.HotkeyAction.QuickPanel, states));
    }

    [Fact]
    public void ApplyTrayShortcutHints_e_QuickPanel_SetShortcuts_exibem_e_ocultam_atalhos_ativos()
    {
        var displayOff = new ToolStripMenuItem("Desligar a tela");
        var quickPanel = new ToolStripMenuItem("Painel rápido");
        var profiles = PowerService.Modes.ToDictionary(m => m, m => new ToolStripMenuItem(m.Name));

        TrayApp.ApplyTrayShortcutHints(displayOff, quickPanel, profiles, "Ctrl+Alt+Shift+D", "Ctrl+Alt+Shift+M", "Ctrl+Alt+Shift+P");
        Assert.Equal("Ctrl+Alt+Shift+D", displayOff.ShortcutKeyDisplayString);
        Assert.Contains("Ctrl+Alt+Shift+D", displayOff.ToolTipText);
        Assert.Equal("Ctrl+Alt+Shift+P", quickPanel.ShortcutKeyDisplayString);
        Assert.Contains("Ctrl+Alt+Shift+P", quickPanel.ToolTipText);
        Assert.All(profiles.Values, item => Assert.Contains("Ctrl+Alt+Shift+M", item.ToolTipText));

        TrayApp.ApplyTrayShortcutHints(displayOff, quickPanel, profiles, null, null, null);
        Assert.Equal("", displayOff.ShortcutKeyDisplayString);
        Assert.DoesNotContain("Atalho:", displayOff.ToolTipText);
        Assert.Equal("", quickPanel.ShortcutKeyDisplayString);
        Assert.All(profiles.Values, item => Assert.DoesNotContain("Alternar modo:", item.ToolTipText));

        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        panel.SetState(PowerService.Modes[0], background: false); // modo conhecido: sem o sufixo "Personalizado" no cabeçalho
        panel.SetShortcuts("Ctrl+Alt+Shift+D", "Ctrl+Alt+Shift+M", "Ctrl+Alt+Shift+P");
        Assert.Contains("Ctrl+Alt+Shift+M", panel.ModeCaptionLabel.Text);
        Assert.Contains("Ctrl+Alt+Shift+D", panel.GetToolTip(panel.ScreenButton));
        Assert.Contains("Ctrl+Alt+Shift+P", panel.GetToolTip(panel));

        panel.SetShortcuts(null, null, null);
        Assert.Equal("Modo de energia", panel.ModeCaptionLabel.Text);
        Assert.DoesNotContain("Atalho:", panel.GetToolTip(panel.ScreenButton));
        Assert.Equal("", panel.GetToolTip(panel));
    }

    [Fact]
    public void SettingsPage_captura_teclas_usa_WrapRows_e_tem_Limpar_Padrao_e_conflitos_persistentes()
    {
        Settings atual = new();
        SettingsPage? pagina = null;
        pagina = new SettingsPage(
            edit =>
            {
                atual = edit(atual);
                pagina!.Show(atual, startup: false);
                return null;
            },
            _ => { });
        pagina.Show(atual, startup: false);

        // Todas as linhas de atalho usam WrapRow (WrapContents == true).
        Assert.Contains(pagina.WrapRows, r => r.Controls.Contains(pagina.Hotkey) && r.Controls.Contains(pagina.HotkeyClear) && r.Controls.Contains(pagina.HotkeyReset));
        Assert.Contains(pagina.WrapRows, r => r.Controls.Contains(pagina.CycleModeHotkey) && r.Controls.Contains(pagina.CycleModeHotkeyClear) && r.Controls.Contains(pagina.CycleModeHotkeyReset));
        Assert.Contains(pagina.WrapRows, r => r.Controls.Contains(pagina.QuickPanelHotkey) && r.Controls.Contains(pagina.QuickPanelHotkeyClear) && r.Controls.Contains(pagina.QuickPanelHotkeyReset));
        Assert.False(string.IsNullOrWhiteSpace(pagina.Hotkey.AccessibleDescription));

        // Tab e Shift+Tab não são engolidos pela captura.
        Assert.False(pagina.Hotkey.HandleKeyCapture(Keys.Tab, Keys.None));
        Assert.False(pagina.Hotkey.HandleKeyCapture(Keys.Tab, Keys.Shift));

        // Captura direta de combinação válida aplica no formato canônico.
        Assert.True(pagina.Hotkey.HandleKeyCapture(Keys.K, Keys.Control | Keys.Alt));
        Assert.Equal("Ctrl+Alt+K", atual.Hotkey);
        Assert.Equal("Ctrl+Alt+K", pagina.Hotkey.Text);

        // Limpar desliga e Padrão restaura o padrão do slot.
        pagina.ClearHotkey();
        Assert.Equal("", atual.Hotkey);
        Assert.Equal("Atalho desligado.", pagina.HotkeyStatus.Text);

        pagina.ResetHotkey();
        Assert.Equal(HotkeyService.Default, atual.Hotkey);
        Assert.Equal("Atalho registrado.", pagina.HotkeyStatus.Text);

        // Conflito persistente de inicialização permanece visível após Show.
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Conflict("Não consegui registrar Ctrl+Alt+Shift+M (já em uso por outro programa)."),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Active(),
        };
        pagina.Show(atual, startup: false, states);
        Assert.True(pagina.CycleModeHotkeyStatus.Visible);
        Assert.Contains("já em uso", pagina.CycleModeHotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.CycleModeHotkeyStatus.ForeColor);

        pagina.Dispose();
    }

    [Fact]
    public void HotkeyWindow_SetCaptureSuspended_reporta_falhas_e_sincroniza_conflito_na_UI()
    {
        var osActive = new Dictionary<int, string>();
        bool blockDisplayOffResume = false;

        using var window = new TrayApp.HotkeyWindow(
            new Dictionary<TrayApp.HotkeyAction, Action>(),
            osRegister: (_, id, text) =>
            {
                if (blockDisplayOffResume && id == (int)TrayApp.HotkeyAction.DisplayOff)
                    return false;
                osActive[id] = text!;
                return true;
            },
            osUnregister: (_, id) => osActive.Remove(id));

        Assert.True(window.Register(TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+D"));
        Assert.True(window.Register(TrayApp.HotkeyAction.CycleMode, "Ctrl+Alt+M"));
        Assert.True(window.IsRegistered(TrayApp.HotkeyAction.DisplayOff));
        Assert.True(window.IsRegistered(TrayApp.HotkeyAction.CycleMode));

        var suspendFailed = window.SetCaptureSuspended(true);
        Assert.Empty(suspendFailed);
        Assert.Empty(osActive);

        // Outro programa toma Ctrl+Alt+D enquanto a captura estava ativa.
        blockDisplayOffResume = true;
        var resumeFailed = window.SetCaptureSuspended(false);

        var failure = Assert.Single(resumeFailed);
        Assert.Equal(TrayApp.HotkeyAction.DisplayOff, failure.Action);
        Assert.Equal("Ctrl+Alt+D", failure.Text);
        Assert.False(window.IsRegistered(TrayApp.HotkeyAction.DisplayOff));
        Assert.True(window.IsRegistered(TrayApp.HotkeyAction.CycleMode));

        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Disabled(),
        };

        Assert.False(TrayApp.ApplyCaptureResumeFailures([], states));
        Assert.True(TrayApp.ApplyCaptureResumeFailures(resumeFailed, states));
        Assert.Equal(HotkeyRegistrationStatus.Conflict, states[TrayApp.HotkeyAction.DisplayOff].Status);
        Assert.Contains("Ctrl+Alt+D", states[TrayApp.HotkeyAction.DisplayOff].Message!);
        Assert.Equal(HotkeyRegistrationStatus.Active, states[TrayApp.HotkeyAction.CycleMode].Status);

        var settings = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "");
        Assert.Null(TrayApp.ActiveShortcutText(settings, TrayApp.HotkeyAction.DisplayOff, states));
        Assert.Equal("Ctrl+Alt+M", TrayApp.ActiveShortcutText(settings, TrayApp.HotkeyAction.CycleMode, states));

        using var pagina = new SettingsPage(_ => null, _ => { });
        pagina.Show(settings, startup: false, states);
        Assert.True(pagina.HotkeyStatus.Visible);
        Assert.Contains("Ctrl+Alt+D", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
    }

    [Fact]
    public void SettingsPage_ApplyHotkeyBinding_exibe_erro_e_reverte_campo_quando_salvar_falha()
    {
        var persisted = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "");
        var live = new Dictionary<TrayApp.HotkeyAction, string>
        {
            [TrayApp.HotkeyAction.DisplayOff] = "Ctrl+Alt+D",
            [TrayApp.HotkeyAction.CycleMode] = "Ctrl+Alt+M",
        };
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Disabled(),
        };
        bool Register(TrayApp.HotkeyAction a, string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) { live.Remove(a); return true; }
            live[a] = t;
            return true;
        }

        SettingsPage? pagina = null;
        pagina = new SettingsPage(
            _ => null,
            _ => { },
            applyHotkey: (action, edit) => TrayApp.ChangeSettingsCore(
                persisted, edit, Register, live.ContainsKey, states,
                installing: false, null, UpdateUiState.Idle(),
                trySave: _ => false,
                commitRuntime: (_, _, _, _) => { },
                applyPostSave: (_, _) => { },
                syncViews: () => pagina!.Show(persisted, startup: false, states),
                retryHotkey: action));
        pagina.Show(persisted, startup: false, states);

        pagina.Hotkey.Text = "Ctrl+Alt+K";
        pagina.ApplyHotkey();

        Assert.Equal("Ctrl+Alt+D", pagina.Hotkey.Text);
        Assert.Equal("Ctrl+Alt+D", live[TrayApp.HotkeyAction.DisplayOff]);
        Assert.True(pagina.HotkeyStatus.Visible);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
        Assert.DoesNotContain("Atalho registrado", pagina.HotkeyStatus.Text);

        pagina.Dispose();
    }

    [Fact]
    public void ChangeSettingsCore_em_falha_ao_salvar_marca_conflito_se_outro_app_tomou_atalho_anterior()
    {
        var previous = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "");
        var live = new Dictionary<TrayApp.HotkeyAction, string>
        {
            [TrayApp.HotkeyAction.DisplayOff] = "Ctrl+Alt+D",
            [TrayApp.HotkeyAction.CycleMode] = "Ctrl+Alt+M",
        };
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Disabled(),
        };
        bool stolen = false;
        bool Register(TrayApp.HotkeyAction a, string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) { live.Remove(a); return true; }
            if (stolen && t == "Ctrl+Alt+D") return false;
            live[a] = t;
            return true;
        }

        string? err = TrayApp.ChangeSettingsCore(
            previous,
            s => s with { Hotkey = "Ctrl+Alt+K" },
            Register, live.ContainsKey, states,
            installing: false, null, UpdateUiState.Idle(),
            trySave: _ => { stolen = true; return false; },
            commitRuntime: (_, _, _, _) => Assert.Fail("não deve commitar"),
            applyPostSave: (_, _) => Assert.Fail("não deve rodar pós-save"),
            syncViews: () => { });

        Assert.NotNull(err);
        Assert.False(live.ContainsKey(TrayApp.HotkeyAction.DisplayOff));
        Assert.Equal(HotkeyRegistrationStatus.Conflict, states[TrayApp.HotkeyAction.DisplayOff].Status);
        Assert.Null(TrayApp.ActiveShortcutText(previous, TrayApp.HotkeyAction.DisplayOff, states));
        Assert.Equal(HotkeyRegistrationStatus.Active, states[TrayApp.HotkeyAction.CycleMode].Status);
    }
}
