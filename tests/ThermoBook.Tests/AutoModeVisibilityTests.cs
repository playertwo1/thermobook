using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class AutoModeVisibilityTests
{
    [Fact]
    public void AutoMode_DecideWithReason_retorna_motivo_por_prioridade_e_ResolveState_detecta_substituicao()
    {
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Economia",
            OnAc: "Equilibrado",
            Programs: [new("ffmpeg", "Alto")]);

        var auto = new AutoMode();

        // 1. Proteção térmica tem prioridade máxima
        var thermal = auto.DecideWithReason(rules, onAc: true, hot: true, running: AutoMode.NormalizeSet(["ffmpeg"]));
        Assert.Equal("Frio", thermal.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ThermalProtection, thermal.Trigger);
        Assert.Equal("proteção térmica", thermal.FormatReason());

        // 2. Regra de programa vence padrão na tomada/bateria
        var proc = auto.DecideWithReason(rules, onAc: true, hot: false, running: AutoMode.NormalizeSet(["ffmpeg.exe"]));
        Assert.Equal("Alto", proc.Mode?.Name);
        Assert.Equal(AutoModeTrigger.ProcessRule, proc.Trigger);
        Assert.Equal("ffmpeg", proc.FormatReason());

        // 3. Padrão na tomada quando nenhum programa bate
        var ac = auto.DecideWithReason(rules, onAc: true, hot: false, running: AutoMode.EmptyProcessSet);
        Assert.Equal("Equilibrado", ac.Mode?.Name);
        Assert.Equal(AutoModeTrigger.AcDefault, ac.Trigger);
        Assert.Equal("na tomada", ac.FormatReason());

        // 4. Padrão na bateria
        var bat = auto.DecideWithReason(rules, onAc: false, hot: false, running: AutoMode.EmptyProcessSet);
        Assert.Equal("Economia", bat.Mode?.Name);
        Assert.Equal(AutoModeTrigger.BatteryDefault, bat.Trigger);
        Assert.Equal("na bateria", bat.FormatReason());

        // ResolveState: desativado, ativo e substituído manualmente
        var economia = PowerService.ModeByName("Economia")!;
        var maximo = PowerService.ModeByName("Máximo")!;
        Assert.Equal(AutoModeState.Disabled, AutoMode.ResolveState(false, economia, economia));
        Assert.Equal(AutoModeState.Disabled, AutoMode.ResolveState(true, economia, null));
        Assert.Equal(AutoModeState.Active, AutoMode.ResolveState(true, economia, economia));
        Assert.Equal(AutoModeState.Overridden, AutoMode.ResolveState(true, maximo, economia));
    }

    [Fact]
    public void AutoMode_ResolveEffectiveState_trata_estados_explicitos_e_fallback_legado()
    {
        Assert.Equal(AutoModeState.Disabled, AutoMode.ResolveEffectiveState(AutoModeState.Disabled, auto: false));
        Assert.Equal(AutoModeState.Active, AutoMode.ResolveEffectiveState(AutoModeState.Disabled, auto: true));
        Assert.Equal(AutoModeState.Active, AutoMode.ResolveEffectiveState(AutoModeState.Active, auto: false));
        Assert.Equal(AutoModeState.Active, AutoMode.ResolveEffectiveState(AutoModeState.Active, auto: true));
        Assert.Equal(AutoModeState.Overridden, AutoMode.ResolveEffectiveState(AutoModeState.Overridden, auto: false));
        Assert.Equal(AutoModeState.Overridden, AutoMode.ResolveEffectiveState(AutoModeState.Overridden, auto: true));
    }

    [Fact]
    public void AutoMode_FormatSuffix_formata_desativado_legado_ativo_e_substituido_com_separador_e_rotulo()
    {
        // Desativado
        Assert.Equal("", AutoMode.FormatSuffix(AutoModeState.Disabled, auto: false, autoReason: null, " · ", "Auto (pausado)"));
        Assert.Equal("", AutoMode.FormatSuffix(AutoModeState.Disabled, auto: false, autoReason: "na tomada", " · ", "Auto (pausado)"));

        // Fallback legado (auto: true com AutoState.Disabled)
        Assert.Equal(" · automático", AutoMode.FormatSuffix(AutoModeState.Disabled, auto: true, autoReason: null, " · ", "Auto (pausado)"));
        Assert.Equal(", automático", AutoMode.FormatSuffix(AutoModeState.Disabled, auto: true, autoReason: "   ", ", ", "automático substituído"));
        Assert.Equal(" · automático (ffmpeg)", AutoMode.FormatSuffix(AutoModeState.Disabled, auto: true, autoReason: "ffmpeg", " · ", "automático substituído"));

        // Ativo sem motivo e com motivo
        Assert.Equal(" · automático", AutoMode.FormatSuffix(AutoModeState.Active, auto: true, autoReason: null, " · ", "Auto (pausado)"));
        Assert.Equal(", automático", AutoMode.FormatSuffix(AutoModeState.Active, auto: false, autoReason: " ", ", ", "automático substituído"));
        Assert.Equal(" · automático (proteção térmica)", AutoMode.FormatSuffix(AutoModeState.Active, auto: true, autoReason: "proteção térmica", " · ", "Auto (pausado)"));
        Assert.Equal(", automático (na bateria)", AutoMode.FormatSuffix(AutoModeState.Active, auto: true, autoReason: "na bateria", ", ", "automático substituído"));

        // Substituído com separadores e rótulos personalizados
        Assert.Equal(" · Auto (pausado)", AutoMode.FormatSuffix(AutoModeState.Overridden, auto: false, autoReason: "na bateria", " · ", "Auto (pausado)"));
        Assert.Equal(", automático substituído", AutoMode.FormatSuffix(AutoModeState.Overridden, auto: false, autoReason: "na tomada", ", ", "automático substituído"));
        Assert.Equal(" · automático substituído", AutoMode.FormatSuffix(AutoModeState.Overridden, auto: true, autoReason: null, " · ", "automático substituído"));
    }

    [Fact]
    public void FormatProfileLabel_preserva_fallback_legado_quando_AutoState_eh_Disabled()
    {
        var frio = PowerService.ModeByName("Frio")!;
        var legacyTrayState = new ModeState(frio, frio.Turbo, frio.CpuMax, Background: false, Auto: true);
        Assert.Equal("Frio · automático", TrayApp.FormatProfileLabel(legacyTrayState));
        var disabledTrayState = new ModeState(frio, frio.Turbo, frio.CpuMax, Background: false, Auto: false);
        Assert.Equal("Frio", TrayApp.FormatProfileLabel(disabledTrayState));
    }

    [Fact]
    public void FormatProfileLabel_FlyoutText_e_QuickPanelCaption_exibem_motivo_e_estado_pausado()
    {
        var frio = PowerService.ModeByName("Frio")!;
        var maximo = PowerService.ModeByName("Máximo")!;

        // TrayApp.FormatProfileLabel
        var activeState = new ModeState(frio, frio.Turbo, frio.CpuMax, Background: false, Auto: true,
            AutoState: AutoModeState.Active, AutoReason: "ffmpeg", AutoWantedMode: frio);
        Assert.Equal("Frio · automático (ffmpeg)", TrayApp.FormatProfileLabel(activeState));

        var overriddenState = new ModeState(maximo, maximo.Turbo, maximo.CpuMax, Background: false, Auto: false,
            AutoState: AutoModeState.Overridden, AutoReason: "na bateria", AutoWantedMode: frio);
        Assert.Equal("Máximo · automático substituído", TrayApp.FormatProfileLabel(overriddenState));

        // FlyoutText.Lines
        var snap = new Snapshot(20, 2.5, 80, 10, 10, 0, 0, 4096, 16384, 5, 0, 0, 100, [65]);
        var activeLines = FlyoutText.Lines(snap, frio, background: false, auto: true, autoState: AutoModeState.Active, autoReason: "proteção térmica");
        Assert.Contains(activeLines, l => l.Text == "Modo: Frio · automático (proteção térmica)");

        var pausedLines = FlyoutText.Lines(snap, maximo, background: false, auto: false, autoState: AutoModeState.Overridden, autoReason: "na bateria");
        Assert.Contains(pausedLines, l => l.Text == "Modo: Máximo · Auto (pausado)");

        // QuickPanel.FormatModeCaption
        Assert.Equal("Modo de energia · automático (na tomada)",
            QuickPanel.FormatModeCaption(frio, auto: true, cycleModeShortcut: null, AutoModeState.Active, "na tomada"));
        Assert.Equal("Modo de energia · Auto (pausado)",
            QuickPanel.FormatModeCaption(maximo, auto: false, cycleModeShortcut: null, AutoModeState.Overridden, "na bateria"));
    }

    [Fact]
    public void MainForm_e_QuickPanel_mostram_botao_Retomar_automatico_apenas_em_Overridden()
    {
        var frio = PowerService.ModeByName("Frio")!;
        var maximo = PowerService.ModeByName("Máximo")!;
        int resumed = 0;

        using var quick = new QuickPanel(
            _ => { },
            () => { },
            () => { },
            () => { },
            () => { },
            resumeAutoMode: () => resumed++);
        quick.Show();

        quick.SetState(frio, background: false, auto: true, autoState: AutoModeState.Active, autoReason: "na tomada", autoWantedMode: frio);
        Assert.False(quick.ResumeAutoVisible);

        quick.SetState(maximo, background: false, auto: false, autoState: AutoModeState.Overridden, autoReason: "na tomada", autoWantedMode: frio);
        Assert.True(quick.ResumeAutoVisible);
        Assert.Contains("Frio", quick.ResumeAutoButton.Text);
        quick.ResumeAutoButton.PerformClick();
        Assert.Equal(1, resumed);

        using var main = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            tools: new ToolsPage(new([]), _ => { }),
            settings: new SettingsPage(_ => null, _ => { }),
            resumeAutoMode: () => resumed++);
        main.Show();
        main.ShowTab(PanelTab.Modes);

        main.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false, auto: true,
            autoState: AutoModeState.Active, autoReason: "ffmpeg", autoWantedMode: frio);
        Assert.True(main.AutoModeBadgeVisible);
        Assert.Contains("ffmpeg", main.AutoModeBadgeText);
        Assert.False(main.ResumeAutoButton.Visible);

        main.ShowPower(maximo.Turbo, maximo.CpuMax, maximo, syncControls: false, auto: false,
            autoState: AutoModeState.Overridden, autoReason: "ffmpeg", autoWantedMode: frio);
        Assert.True(main.AutoModeBadgeVisible);
        Assert.Contains("pausado", main.AutoModeBadgeText, StringComparison.OrdinalIgnoreCase);
        Assert.True(main.ResumeAutoButton.Visible);
        main.ResumeAutoButton.PerformClick();
        Assert.Equal(2, resumed);
    }
}
