using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class AccessibilityAndNavigationTests
{
    private static void SendCmdKey(Form form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [Fact]
    public void SettingsPage_todos_os_campos_tem_AccessibleName_em_portugues()
    {
        using var page = new SettingsPage(_ => null, _ => { });
        Control[] inputs =
        [
            page.Hotkey,
            page.AlertCelsius,
            page.AlertSeconds,
            page.GpuAlertCelsius,
            page.RamAlertPercent,
            page.LowBatteryAlertPercent,
            page.OnBattery,
            page.OnAc,
            page.Programs,
            page.ProgramName,
            page.ProgramMode,
        ];
        Assert.All(inputs, c => Assert.False(string.IsNullOrWhiteSpace(c.AccessibleName)));
        Assert.Equal("Atalho para desligar a tela", page.Hotkey.AccessibleName);
        Assert.Equal("Temperatura limite do alerta de CPU em graus Celsius", page.AlertCelsius.AccessibleName);
        Assert.Equal("Confirmar alertas após quantos segundos seguidos (CPU, GPU, RAM e bateria)", page.AlertSeconds.AccessibleName);
        Assert.Equal("Temperatura limite do alerta de GPU em graus Celsius", page.GpuAlertCelsius.AccessibleName);
        Assert.Equal("Limite de alerta de uso de RAM em porcentagem", page.RamAlertPercent.AccessibleName);
        Assert.Equal("Limite de alerta de bateria baixa em porcentagem", page.LowBatteryAlertPercent.AccessibleName);
        Assert.Equal("Modo na bateria", page.OnBattery.AccessibleName);
        Assert.Equal("Modo na tomada", page.OnAc.AccessibleName);
        Assert.Equal("Regras por programa", page.Programs.AccessibleName);
        Assert.Equal("Nome do programa", page.ProgramName.AccessibleName);
        Assert.Equal("Modo para o programa", page.ProgramMode.AccessibleName);
    }

    [Fact]
    public void ToolsPage_controles_de_agendamento_tem_AccessibleName_em_portugues()
    {
        using var page = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);
        Control[] inputs = [page.ScheduleKind, page.ScheduleDay, page.ScheduleHour, page.ScheduleMinute];
        Assert.All(inputs, c => Assert.False(string.IsNullOrWhiteSpace(c.AccessibleName)));
        Assert.Equal("Frequência da limpeza automática", page.ScheduleKind.AccessibleName);
        Assert.Equal("Dia da limpeza automática", page.ScheduleDay.AccessibleName);
        Assert.Equal("Hora da limpeza automática", page.ScheduleHour.AccessibleName);
        Assert.Equal("Minuto da limpeza automática", page.ScheduleMinute.AccessibleName);
    }

    [Fact]
    public void Theme_FocusBorderColor_usa_Accent_quando_neutro_e_Fg_quando_destacado()
    {
        using var b = Theme.Button("Teste");
        Assert.Equal(Theme.Accent, Theme.FocusBorderColor(b));

        Theme.Highlight(b, true);
        Assert.Equal(Theme.Accent, b.BackColor);
        Assert.Equal(Theme.Fg, Theme.FocusBorderColor(b));

        Theme.Highlight(b, false);
        Assert.Equal(Theme.Raised, b.BackColor);
        Assert.Equal(Theme.Accent, Theme.FocusBorderColor(b));
    }

    [Fact]
    public void Theme_Combo_aplica_estilo_escuro_largura_e_itens()
    {
        using var empty = Theme.Combo(110);
        Assert.Equal(ComboBoxStyle.DropDownList, empty.DropDownStyle);
        Assert.Equal(110, empty.Width);
        Assert.Equal(Theme.Raised, empty.BackColor);
        Assert.Equal(Theme.Fg, empty.ForeColor);
        Assert.Equal(FlatStyle.Flat, empty.FlatStyle);
        Assert.Equal(new Padding(4, 6, 4, 3), empty.Margin);
        Assert.Empty(empty.Items);

        using var withItems = Theme.Combo(130, "Desligada", "Toda semana");
        Assert.Equal(130, withItems.Width);
        Assert.Equal(["Desligada", "Toda semana"], withItems.Items.Cast<string>().ToArray());
    }

    [Fact]
    public void Theme_Number_aplica_limites_largura_padrao_e_largura_customizada()
    {
        using var def = Theme.Number(60, 105);
        Assert.Equal(60, def.Minimum);
        Assert.Equal(105, def.Maximum);
        Assert.Equal(64, def.Width);
        Assert.Equal(Theme.Raised, def.BackColor);
        Assert.Equal(Theme.Fg, def.ForeColor);
        Assert.Equal(BorderStyle.FixedSingle, def.BorderStyle);
        Assert.Equal(new Padding(4, 6, 4, 3), def.Margin);

        using var narrow = Theme.Number(0, 59, width: 52);
        Assert.Equal(0, narrow.Minimum);
        Assert.Equal(59, narrow.Maximum);
        Assert.Equal(52, narrow.Width);
    }

    [Fact]
    public void Theme_Check_Caption_e_Row_aplicam_padroes_e_estado_marcado()
    {
        using var uncheckedBox = Theme.Check("Desmarcado");
        Assert.Equal("Desmarcado", uncheckedBox.Text);
        Assert.True(uncheckedBox.AutoSize);
        Assert.False(uncheckedBox.Checked);
        Assert.Equal(new Padding(12, 2, 3, 2), uncheckedBox.Margin);

        using var checkedBox = Theme.Check("Marcado", @checked: true);
        Assert.True(checkedBox.Checked);

        var caption = Theme.Caption("Rótulo");
        Assert.Equal("Rótulo", caption.Text);
        Assert.True(caption.AutoSize);
        Assert.Equal(Theme.Fg, caption.ForeColor);
        Assert.Equal(new Padding(4, 9, 4, 0), caption.Margin);

        var childCheck = Theme.Check("Item");
        using var row = Theme.Row(caption, childCheck);
        Assert.True(row.AutoSize);
        Assert.False(row.WrapContents);
        Assert.Equal(new Padding(8, 0, 0, 0), row.Margin);
        Assert.Equal(2, row.Controls.Count);
        Assert.Same(caption, row.Controls[0]);
        Assert.Same(childCheck, row.Controls[1]);
    }

    [Fact]
    public void Theme_UiFont_preserva_tamanho_estilo_unidade_e_familia_esperada()
    {
        using var pt = Theme.UiFont(9.75f);
        Assert.Equal(9.75f, pt.Size);
        Assert.Equal(FontStyle.Regular, pt.Style);
        Assert.Equal(GraphicsUnit.Point, pt.Unit);
        Assert.Contains(pt.Name, new[] { "Segoe UI Variable", "Segoe UI" });

        using var px = Theme.UiFont(13f, FontStyle.Bold, GraphicsUnit.Pixel);
        Assert.Equal(13f, px.Size);
        Assert.Equal(FontStyle.Bold, px.Style);
        Assert.Equal(GraphicsUnit.Pixel, px.Unit);
        Assert.Contains(px.Name, new[] { "Segoe UI Variable", "Segoe UI" });
    }

    [Theory]
    [InlineData(0, 0, Keys.Right, 0, 1)]
    [InlineData(0, 2, Keys.Right, 0, 2)]
    [InlineData(0, 0, Keys.Left, 0, 0)]
    [InlineData(0, 1, Keys.Down, 1, 1)]
    [InlineData(1, 2, Keys.Down, 2, 2)]
    [InlineData(2, 2, Keys.Down, 3, 0)]
    [InlineData(3, 0, Keys.Down, 3, 0)]
    [InlineData(3, 0, Keys.Left, 3, 0)]
    [InlineData(3, 0, Keys.Right, 3, 0)]
    [InlineData(3, 0, Keys.Up, 2, 0)]
    [InlineData(0, 1, Keys.Up, 0, 1)]
    public void QuickPanel_NavigateGrid_move_dentro_das_linhas_sem_sair_do_painel(int r, int c, Keys key, int er, int ec)
    {
        int[] rows = [3, 3, 3, 1];
        Assert.Equal((er, ec), QuickPanel.NavigateGrid(r, c, rows, key));
    }

    [Fact]
    public void QuickPanel_FocusActiveMode_e_setas_navegam_entre_todas_as_linhas()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        panel.Location = new Point(-3000, -3000);
        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, false);
        panel.Show();
        panel.FocusActiveMode();
        Assert.Equal("Frio", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Right);
        Assert.Equal("Eficiência", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Máximo", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Ferramentas", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Abrir painel completo", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Up);
        Assert.StartsWith("Segundo", panel.ActiveControl?.Text);

        // Quando Personalizado (null), FocusActiveMode cai no primeiro modo ("Economia").
        panel.SetState(null, false);
        panel.FocusActiveMode();
        Assert.Equal("Economia", panel.ActiveControl?.Text);
    }

    [Theory]
    [InlineData(0, Keys.Right, 1)]
    [InlineData(3, Keys.Right, 0)]
    [InlineData(0, Keys.Left, 3)]
    [InlineData(2, Keys.Home, 0)]
    [InlineData(0, Keys.End, 3)]
    public void MainForm_NextTabIndex_calcula_proxima_aba(int cur, Keys key, int expected) =>
        Assert.Equal(expected, MainForm.NextTabIndex(cur, 4, key));

    [Fact]
    public void MainForm_setas_Home_e_End_trocam_de_aba_quando_foco_esta_na_faixa_de_abas()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        form.Show();
        Assert.Equal(PanelTab.Monitor, form.Tab);

        SendCmdKey(form, Keys.Right);
        Assert.Equal(PanelTab.Modes, form.Tab);
        Assert.Equal("Modos", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.End);
        Assert.Equal(PanelTab.Settings, form.Tab);
        Assert.Equal("Configurações", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.Home);
        Assert.Equal(PanelTab.Monitor, form.Tab);
        Assert.Equal("Monitor", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.Left);
        Assert.Equal(PanelTab.Settings, form.Tab);
        Assert.Equal("Configurações", form.ActiveControl?.Text);
    }

    [Fact]
    public void MainForm_IsMonitorVisible_e_MonitorVisibilityChanged_acompanham_aba_visibilidade_e_minimizacao()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        int changes = 0;
        form.MonitorVisibilityChanged += () => changes++;

        Assert.False(form.IsMonitorVisible);
        Assert.Equal(SensorDemand.None, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));

        form.Show();
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(1, changes);
        Assert.Equal(SensorDemand.All, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));

        foreach (var hiddenTab in new[] { PanelTab.Modes, PanelTab.Tools, PanelTab.Settings })
        {
            form.ShowTab(hiddenTab);
            Assert.False(form.IsMonitorVisible);
            Assert.Equal(SensorDemand.None, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));
        }
        Assert.Equal(2, changes); // só disparou uma vez ao sair da aba Monitor

        form.ShowTab(PanelTab.Monitor);
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(3, changes);

        form.WindowState = FormWindowState.Minimized;
        Assert.False(form.IsMonitorVisible);
        Assert.Equal(4, changes);

        form.WindowState = FormWindowState.Normal;
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(5, changes);

        form.Hide();
        Assert.False(form.IsMonitorVisible);
        Assert.Equal(6, changes);
    }

    [Fact]
    public void MainForm_FormatGraphSummary_formata_ao_vivo_e_24h()
    {
        Assert.Contains("aguardando leituras", MainForm.FormatGraphSummary("Temperatura", " °C", [], null));
        string live = MainForm.FormatGraphSummary("Temperatura", " °C", [50, 62, 58], null);
        Assert.Contains("atual 58 °C", live);
        Assert.Contains("mínimo 50 °C", live);
        Assert.Contains("máximo 62 °C", live);

        var t0 = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.Contains("sem histórico disponível", MainForm.FormatGraphSummary("Processador", "%", [], []));
        string day = MainForm.FormatGraphSummary("Processador", "%", [], [(t0.AddMinutes(-10), 15), (t0, 80)]);
        Assert.Contains("últimas 24 horas", day);
        Assert.Contains("mínimo 15%", day);
        Assert.Contains("máximo 80%", day);
    }

    [Fact]
    public void MainForm_Card_e_Graph_atualizam_acessibilidade_sem_invalidacoes_extras()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();
        int before = form.TotalGraphInvalidations;

        var s = new Snapshot(42, 3.1, 110, 15, 15, 0, 2e9, 16e9, 32e9, 20, 1e6, 2e6, 300e9, [73, 70]);
        form.Push(s);

        Assert.Equal(before + 7, form.TotalGraphInvalidations);
        Assert.Equal("Temperatura: 73 °C", form.TempCard.AccessibleName);
        Assert.Contains("73°", form.TempCard.AccessibleDescription);
        Assert.Equal(AccessibleRole.Graphic, form.TempGraph.AccessibilityObject.Role);
        Assert.Contains("73 °C", form.TempGraph.AccessibilityObject.Description);
        Assert.Contains("atual 73 °C", form.TempGraph.AccessibilityObject.Name);
        Assert.Equal("Processador: 42%", form.CpuCard.AccessibleName);
        Assert.Contains("42%", form.CpuGraph.AccessibilityObject.Value);

        int beforeDay = form.TotalGraphInvalidations;
        form.SetDayMode(true);
        Assert.Equal(beforeDay + 4, form.TotalGraphInvalidations); // 4 cartões de histórico entram em estado de carregamento
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(now.AddMinutes(-5), 55, 25, 10, 40), new(now, 68, 60, 12, 45)], now);
        Assert.Equal(beforeDay + 8, form.TotalGraphInvalidations);
        Assert.Contains("últimas 24 horas", form.TempGraph.AccessibilityObject.Name);
        Assert.Contains("mínimo 55 °C", form.TempGraph.AccessibilityObject.Description);
        Assert.Contains("máximo 68 °C", form.TempGraph.AccessibilityObject.Description);
    }

    [Fact]
    public void MainForm_DayMode_Push_so_invalida_graficos_ao_vivo_e_temperatura_ao_mudar_faixa()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        form.Push(new Snapshot(40, 3.0, 105, 12, 12, 0, 2e9, 16e9, 32e9, 15, 1e6, 2e6, 300e9, [65, 62]));
        form.SetDayMode(true);
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(now.AddMinutes(-5), 55, 25, 10, 40), new(now, 68, 60, 12, 45)], now);

        string? dayTempAccessibleName = form.TempGraph.AccessibilityObject.Name;
        string? dayCpuAccessibleName = form.CpuGraph.AccessibilityObject.Name;

        // Mesma faixa de cor da temperatura (< 75 °C): só Disco, Bateria e Rede (ao vivo) invalidam.
        int beforeSameColor = form.TotalGraphInvalidations;
        form.Push(new Snapshot(45, 3.1, 108, 18, 18, 0, 2e9, 17e9, 32e9, 25, 1e6, 2e6, 300e9, [70, 66]));
        Assert.Equal(beforeSameColor + 3, form.TotalGraphInvalidations);
        Assert.Equal("70 °C", form.TempValueText);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);
        Assert.Equal(dayCpuAccessibleName, form.CpuGraph.AccessibilityObject.Name);

        // Cruzou 75 °C (TempOk -> TempWarm): Disco, Bateria, Rede e Temperatura invalidam, preservando resumo de 24 h.
        int beforeWarm = form.TotalGraphInvalidations;
        form.Push(new Snapshot(55, 3.4, 115, 30, 30, 0, 2e9, 18e9, 32e9, 30, 1e6, 2e6, 300e9, [78, 74]));
        Assert.Equal(beforeWarm + 4, form.TotalGraphInvalidations);
        Assert.Equal(Theme.TempWarm, form.TempCardMeta.Color);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);

        // Cruzou 90 °C (TempWarm -> TempHot): invalida Temperatura junto dos 3 cartões ao vivo.
        int beforeHot = form.TotalGraphInvalidations;
        form.Push(new Snapshot(80, 3.6, 120, 50, 50, 0, 2e9, 20e9, 32e9, 35, 1e6, 2e6, 300e9, [92, 88]));
        Assert.Equal(beforeHot + 4, form.TotalGraphInvalidations);
        Assert.Equal(Theme.TempHot, form.TempCardMeta.Color);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);

        // Permaneceu acima de 90 °C (TempHot -> TempHot): volta a invalidar apenas Disco, Bateria e Rede.
        int beforeStillHot = form.TotalGraphInvalidations;
        form.Push(new Snapshot(82, 3.6, 120, 52, 52, 0, 2e9, 20e9, 32e9, 36, 1e6, 2e6, 300e9, [94, 90]));
        Assert.Equal(beforeStillHot + 3, form.TotalGraphInvalidations);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);
    }

    [Fact]
    public void TrayApp_PrepareTrayText_pula_escritas_quando_texto_nao_muda_e_respeita_limite_de_127()
    {
        static Snapshot Snap(double temp, double cpu, double gpu, double ramPercent) =>
            new(cpu, 2.4, 100, gpu, gpu, 0, 0, ramPercent, 100, 0, 0, 0, 100e9, [temp]);

        string? shownStatus = null;
        string? shownTip = null;

        var first = TrayApp.PrepareTrayText(Snap(65, 20.1, 10.2, 45.3), "Equilibrado", sensorError: null, ref shownStatus, ref shownTip);
        Assert.True(first.StatusChanged);
        Assert.True(first.TipChanged);
        Assert.Equal("65 °C · CPU 20% · GPU 10% · RAM 45%", first.Summary);
        Assert.Equal("ThermoBook - 65 °C\nCPU 20% · GPU 10% · RAM 45%\nPerfil: Equilibrado", first.Tip);

        // Valores que arredondam para o mesmo texto não devem disparar escrita.
        var unchanged = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), "Equilibrado", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(unchanged.StatusChanged);
        Assert.False(unchanged.TipChanged);

        // Mudança apenas no rótulo do perfil atualiza só o tooltip da bandeja.
        var profileChanged = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), "Frio · automático", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(profileChanged.StatusChanged);
        Assert.True(profileChanged.TipChanged);
        Assert.Contains("Perfil: Frio · automático", profileChanged.Tip);

        // Tooltip maior que 127 caracteres é cortado antes da comparação.
        string longProfile = new('A', 140);
        var clipped = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), longProfile, sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(clipped.StatusChanged);
        Assert.True(clipped.TipChanged);
        Assert.Equal(127, clipped.Tip.Length);

        var clippedAgain = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), longProfile + "BBB", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(clippedAgain.StatusChanged);
        Assert.False(clippedAgain.TipChanged);
    }

    [Fact]
    public void FlyoutForm_expoe_linhas_na_arvore_de_acessibilidade_sem_roubar_foco()
    {
        using var form = new FlyoutForm();
        _ = form.Handle;
        var snap = new Snapshot(12, 2.1, 90, 2, 5, 1, 0, 2e9, 8e9, 3, 1e6, 2e6, 500e9, [54.0]);
        var lines = FlyoutText.Lines(snap, PowerService.ModeByName("Frio"), background: true);
        form.SetLines(lines, 1f);

        var ao = form.AccessibilityObject;
        Assert.Equal(lines.Count, ao.GetChildCount());
        for (int i = 0; i < lines.Count; i++)
        {
            var child = ao.GetChild(i);
            Assert.NotNull(child);
            Assert.Equal(lines[i].Text, child!.Name);
            Assert.Equal(AccessibleRole.StaticText, child.Role);
            Assert.Same(ao, child.Parent);
            Assert.True(child.Bounds.Width > 0 && child.Bounds.Height > 0);
        }
        Assert.All(lines, l => Assert.Contains(l.Text, ao.Name));
        Assert.Null(ao.GetChild(-1));
        Assert.Null(ao.GetChild(lines.Count));
    }

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T match) yield return match;
            foreach (var inner in Descendants<T>(c)) yield return inner;
        }
    }

    [Fact]
    public void Theme_Highlight_atualiza_AccessibleName_sem_perder_AccessibleDescription()
    {
        using var b = Theme.Button("Frio");
        b.AccessibleDescription = "Menos calor e ventoinha mais calma.";

        Theme.Highlight(b, true);
        Assert.Equal("Frio, selecionado", b.AccessibleName);
        Assert.Equal("Menos calor e ventoinha mais calma.", b.AccessibleDescription);

        // Idempotente: chamar novamente não duplica o sufixo.
        Theme.Highlight(b, true);
        Assert.Equal("Frio, selecionado", b.AccessibleName);

        Theme.Highlight(b, false);
        Assert.Equal("Frio", b.AccessibleName);
        Assert.Equal("Menos calor e ventoinha mais calma.", b.AccessibleDescription);
    }

    [Fact]
    public void MainForm_controles_avancados_e_botoes_ativos_expoem_acessibilidade()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);

        var turbo = Assert.Single(Descendants<ComboBox>(form));
        var limit = Assert.Single(Descendants<TrackBar>(form));
        Assert.False(string.IsNullOrWhiteSpace(turbo.AccessibleName));
        Assert.False(string.IsNullOrWhiteSpace(limit.AccessibleName));
        Assert.Equal("Turbo Boost", turbo.AccessibleName);
        Assert.Equal("Limite da CPU em porcentagem", limit.AccessibleName);

        var live = Descendants<Button>(form).Single(b => b.Text == "Ao vivo");
        var day = Descendants<Button>(form).Single(b => b.Text == "24 h");
        Assert.Equal("Ao vivo, selecionado", live.AccessibleName);
        Assert.Equal("24 h", day.AccessibleName);

        form.SetDayMode(true);
        Assert.Equal("Ao vivo", live.AccessibleName);
        Assert.Equal("24 h, selecionado", day.AccessibleName);

        form.SetDayMode(false);
        Assert.Equal("Ao vivo, selecionado", live.AccessibleName);
        Assert.Equal("24 h", day.AccessibleName);

        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(m == frio ? $"{m.Name}, selecionado" : m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }

        form.ShowPower(1, 85, current: null, syncControls: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }
    }

    [Fact]
    public void QuickPanel_expoe_nome_da_janela_descricoes_e_estado_selecionado()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        Assert.False(string.IsNullOrWhiteSpace(panel.Text));
        Assert.Equal(panel.Text, panel.AccessibleName);

        var buttons = Descendants<Button>(panel).ToList();
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }

        var background = buttons.Single(b => b.Text.StartsWith("Segundo"));
        var tools = buttons.Single(b => b.Text == "Ferramentas");
        Assert.Equal("Tampa fechada e inatividade não suspendem o PC.", background.AccessibleDescription);
        Assert.Equal("Limpeza e otimização (abre o painel completo na aba Ferramentas)", tools.AccessibleDescription);

        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, background: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m == frio ? $"{m.Name}, selecionado" : m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }
        Assert.Equal("Segundo plano ligado, selecionado", background.AccessibleName);
        Assert.Equal("Tampa fechada e inatividade não suspendem o PC.", background.AccessibleDescription);

        panel.SetState(null, background: false);
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m.Name, btn.AccessibleName);
        }
        Assert.Equal("Segundo plano desligado", background.AccessibleName);
    }

    [Fact]
    public void MainForm_Card_header_usa_TableLayoutPanel_com_AutoEllipsis_e_tooltip_no_titulo()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);

        var headers = form.AllCardHeaders;
        Assert.Equal(7, headers.Length);
        foreach (var (header, titleLabel, fullTitle) in headers)
        {
            Assert.Equal(1, header.RowCount);
            Assert.Equal(3, header.ColumnCount);
            Assert.Equal(SizeType.Percent, header.ColumnStyles[0].SizeType);
            Assert.Equal(SizeType.AutoSize, header.ColumnStyles[1].SizeType);
            Assert.Equal(SizeType.AutoSize, header.ColumnStyles[2].SizeType);
            Assert.False(titleLabel.AutoSize);
            Assert.True(titleLabel.AutoEllipsis);
            Assert.Equal(fullTitle, form.GetToolTip(titleLabel));
        }
    }

    [Fact]
    public void MainForm_Graph_permite_TabStop_navegacao_por_teclado_e_atualiza_GraphAccessible()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        Assert.Equal(7, form.AllGraphs.Length);
        Assert.All(form.AllGraphs, g => Assert.True(g.TabStop));

        // Modo ao vivo: navega pelas amostras com Home, Right, End, Left e limpa com Escape.
        form.Push(new Snapshot(20, 2.5, 80, 10, 10, 0, 1e9, 8e9, 16e9, 10, 0, 0, 100e9, [55]));
        form.Push(new Snapshot(35, 3.0, 95, 20, 20, 0, 1e9, 8e9, 16e9, 15, 0, 0, 100e9, [68]));
        form.Push(new Snapshot(50, 3.2, 100, 30, 30, 0, 1e9, 8e9, 16e9, 20, 0, 0, 100e9, [74]));

        Assert.True(form.HandleTempGraphKey(Keys.Home));
        Assert.Contains("leitura selecionada: 55 °C", form.TempGraph.AccessibilityObject.Name);
        Assert.Contains("leitura selecionada: 55 °C", form.TempGraph.AccessibilityObject.Description);

        Assert.True(form.HandleTempGraphKey(Keys.Right));
        Assert.Contains("leitura selecionada: 68 °C", form.TempGraph.AccessibilityObject.Name);

        Assert.True(form.HandleTempGraphKey(Keys.End));
        Assert.Contains("leitura selecionada: 74 °C", form.TempGraph.AccessibilityObject.Name);

        Assert.True(form.HandleTempGraphKey(Keys.Left));
        Assert.Contains("leitura selecionada: 68 °C", form.TempGraph.AccessibilityObject.Name);

        Assert.True(form.HandleTempGraphKey(Keys.Escape));
        Assert.Null(form.TempHoverSample);
        Assert.DoesNotContain("leitura selecionada:", form.TempGraph.AccessibilityObject.Name);

        // Modo 24 h: amostra do dia anterior anuncia "ontem HH:mm" em GraphAccessible.
        form.SetDayMode(true);
        var now = new DateTime(2026, 4, 18, 14, 30, 0);
        form.ApplyDay([
            new HistoryPoint(new DateTime(2026, 4, 17, 22, 15, 0), 78, 40, 20, 50),
            new HistoryPoint(new DateTime(2026, 4, 18, 11, 45, 0), 62, 25, 10, 45),
        ], now);

        Assert.True(form.HandleTempGraphKey(Keys.Home));
        Assert.Contains("leitura selecionada: 78 °C · ontem 22:15", form.TempGraph.AccessibilityObject.Name);
        Assert.Contains("leitura selecionada: 78 °C · ontem 22:15", form.TempGraph.AccessibilityObject.Description);

        Assert.True(form.HandleTempGraphKey(Keys.Right));
        Assert.Contains("leitura selecionada: 62 °C · 11:45", form.TempGraph.AccessibilityObject.Name);

        Assert.True(form.HandleTempGraphKey(Keys.Escape));
        Assert.DoesNotContain("leitura selecionada:", form.TempGraph.AccessibilityObject.Name);
    }
}

public class ThemeTests
{
    [Fact]
    public void Theme_tokens_seguem_paleta_exata_do_DESIGN_md()
    {
        Assert.Equal(Color.Black, Theme.Bg);
        Assert.Equal(Color.FromArgb(0x14, 0x14, 0x14), Theme.Raised);
        Assert.Equal(Color.FromArgb(0x24, 0x24, 0x24), Theme.Border);
        Assert.Equal(Color.FromArgb(0xF4, 0xF4, 0xF6), Theme.Fg);
        Assert.Equal(Color.FromArgb(0xA9, 0xAB, 0xB5), Theme.Muted);
        Assert.Equal(Color.FromArgb(0x40, 0x9C, 0xFF), Theme.Accent);
        Assert.Equal(Color.FromArgb(0x5A, 0xD2, 0x78), Theme.TempOk);
        Assert.Equal(Color.FromArgb(0xFF, 0xA5, 0x3C), Theme.TempWarm);
        Assert.Equal(Color.FromArgb(0xFF, 0x55, 0x55), Theme.TempHot);
        Assert.Equal(Color.FromArgb(0x40, 0x9C, 0xFF), Theme.Cpu);
        Assert.Equal(Color.FromArgb(0xB4, 0x82, 0xFF), Theme.Gpu);
        Assert.Equal(Color.FromArgb(0x3C, 0xC8, 0xC8), Theme.Ram);
        Assert.Equal(Color.FromArgb(0xF0, 0xC8, 0x3C), Theme.Disk);

        Assert.Equal(Theme.TempOk, TrayIconRenderer.TempColor(60));
        Assert.Equal(Theme.TempWarm, TrayIconRenderer.TempColor(80));
        Assert.Equal(Theme.TempHot, TrayIconRenderer.TempColor(95));
    }

    [Fact]
    public void Theme_Scale_escala_pixels_logicos_com_piso_de_96_DPI()
    {
        Assert.Equal(330, Theme.Scale(330, 0));
        Assert.Equal(330, Theme.Scale(330, 72));
        Assert.Equal(330, Theme.Scale(330, 96));
        Assert.Equal(413, Theme.Scale(330, 120));
        Assert.Equal(495, Theme.Scale(330, 144));
        Assert.Equal(660, Theme.Scale(330, 192));

        Assert.Equal(420, Theme.Scale(420, 96));
        Assert.Equal(525, Theme.Scale(420, 120));
        Assert.Equal(630, Theme.Scale(420, 144));
        Assert.Equal(840, Theme.Scale(420, 192));
        Assert.Equal(0, Theme.Scale(0, 192));
    }

    [Fact]
    public void Theme_StyleMenu_aplica_renderizador_e_cores_AMOLED()
    {
        using var menu = new ContextMenuStrip();
        Theme.StyleMenu(menu);

        Assert.IsType<Theme.DarkMenuRenderer>(menu.Renderer);
        Assert.Equal(Theme.Bg, menu.BackColor);
        Assert.Equal(Theme.Fg, menu.ForeColor);

        var table = new Theme.DarkMenuColorTable();
        Assert.False(table.UseSystemColors);
        Assert.Equal(Theme.Bg, table.ToolStripDropDownBackground);
        Assert.Equal(Theme.Bg, table.ImageMarginGradientBegin);
        Assert.Equal(Theme.Bg, table.ImageMarginGradientEnd);
        Assert.Equal(Theme.Border, table.MenuBorder);
        Assert.Equal(Theme.Border, table.SeparatorDark);
        Assert.Equal(Theme.Bg, table.SeparatorLight);
        Assert.Equal(Theme.Raised, table.MenuItemSelected);
    }

    private sealed class FakeMenuItem : ToolStripMenuItem
    {
        private readonly bool _selected;
        public FakeMenuItem(string text, bool selected, bool enabled = true) : base(text)
        {
            _selected = selected;
            Enabled = enabled;
            Size = new Size(120, 24);
        }
        public override bool Selected => _selected;
    }

    [Fact]
    public void DarkMenuRenderer_desenha_borda_de_foco_Accent_de_2px_com_preenchimento_Raised()
    {
        var renderer = new Theme.DarkMenuRenderer();

        using (var bmp = new Bitmap(120, 24))
        using (var g = Graphics.FromImage(bmp))
        using (var item = new FakeMenuItem("Frio", selected: true, enabled: true))
        {
            g.Clear(Theme.Bg);
            renderer.DrawMenuItemBackground(new ToolStripItemRenderEventArgs(g, item));

            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 0).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 1).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(2, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(3, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(117, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 22).ToArgb());
            Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(60, 12).ToArgb());
            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(0, 12).ToArgb());
        }

        foreach (var (selected, enabled) in new[] { (false, true), (true, false) })
        {
            using var bmp = new Bitmap(120, 24);
            using var g = Graphics.FromImage(bmp);
            using var item = new FakeMenuItem("Frio", selected, enabled);
            g.Clear(Theme.Bg);
            renderer.DrawMenuItemBackground(new ToolStripItemRenderEventArgs(g, item));

            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(60, 0).ToArgb());
            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(60, 12).ToArgb());
        }
    }

    [Fact]
    public void Theme_Button_retorna_DarkButton_e_pinta_desabilitado_em_Muted_sobre_Raised()
    {
        using var b = Theme.Button("Baixando 64%...", 160);
        Assert.IsType<Theme.DarkButton>(b);
        Assert.Equal(Theme.Muted, Theme.DarkButton.DisabledForeColor);
        Assert.Equal(Theme.Raised, Theme.DarkButton.DisabledBackColor);
        Assert.Equal(Theme.Raised, b.BackColor);
        Assert.Equal(Theme.Fg, b.ForeColor);
        Assert.Equal(Theme.Border, b.FlatAppearance.MouseOverBackColor);

        b.Enabled = false;
        using var bmp = new Bitmap(b.Width, b.Height);
        b.DrawToBitmap(bmp, new Rectangle(0, 0, b.Width, b.Height));

        Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
        Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(b.Width - 1, b.Height - 1).ToArgb());

        bool encontrouTextoMuted = false;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                var px = bmp.GetPixel(x, y);
                // Garante que não há sombra gravada (#0D0D0D) do WinForms abaixo de Theme.Raised (#141414).
                Assert.True(px.R >= Theme.Raised.R && px.G >= Theme.Raised.G && px.B >= Theme.Raised.B,
                    $"Pixel ({x},{y}) mais escuro que Theme.Raised: {px}");
                // Texto em Theme.Muted (#A9ABB5) produz pixels bem acima do realce gravado (#282828).
                if (px.R >= 120 && px.G >= 120 && px.B >= 120)
                    encontrouTextoMuted = true;
            }
        }

        Assert.True(encontrouTextoMuted);

        // Ao reabilitar, preserva destaque e cor da borda de foco.
        b.Enabled = true;
        Theme.Highlight(b, true);
        Assert.Equal(Theme.Accent, b.BackColor);
        Assert.Equal(Color.Black, b.ForeColor);
        Assert.Equal(Theme.Fg, Theme.FocusBorderColor(b));
    }

    [Fact]
    public void Theme_Header_com_DpiFontSet_reutiliza_fonte_por_formulario_e_preserva_estilo_apos_descarte()
    {
        using var fontsA = new Theme.DpiFontSet();
        using var fontsB = new Theme.DpiFontSet();
        using var first = Theme.Header("Seção 1", fontsA);
        using var second = Theme.Header("Seção 2", fontsA);
        using var other = Theme.Header("Outra", fontsB);

        Assert.Same(first.Font, second.Font);
        Assert.NotSame(first.Font, other.Font);
        Assert.Equal("Seção 1", first.Text);
        Assert.Equal("Seção 2", second.Text);
        Assert.True(first.AutoSize);
        using var expectedFont = Theme.UiSemiboldFont(11f);
        Assert.Equal(expectedFont.FontFamily.Name, first.Font.FontFamily.Name);
        Assert.Equal(11f, first.Font.Size);
        Assert.Equal(Theme.Fg, first.ForeColor);
        Assert.Equal(new Padding(0, 10, 0, 4), first.Margin);

        first.Dispose();

        Assert.Equal(expectedFont.FontFamily.Name, second.Font.FontFamily.Name);
        Assert.Equal(11f, second.Font.Size);
        Assert.True(second.Font.Height > 0);

        using var third = Theme.Header("Seção 3", fontsA);
        Assert.Same(second.Font, third.Font);
    }

    [Fact]
    public void DpiFontSet_ScaleFactor_retorna_fator_valido_e_ignora_dpi_igual()
    {
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(96, 96));
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(0, 144));
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(96, 0));
        Assert.Equal(1.5f, Theme.DpiFontSet.ScaleFactor(96, 144), precision: 4);
        Assert.Equal(2f / 3f, Theme.DpiFontSet.ScaleFactor(144, 96), precision: 4);
    }

    [Fact]
    public void DpiFontSet_Rescale_atualiza_controles_antes_de_descartar_fonte_anterior()
    {
        using var fonts = new Theme.DpiFontSet();
        using var header = Theme.Header("Seção", fonts);
        var initialFont = header.Font;

        Assert.False(fonts.Rescale(96, 96));
        Assert.Same(initialFont, header.Font);

        Assert.True(fonts.Rescale(96, 144));
        Assert.NotSame(initialFont, header.Font);
        Assert.Equal(16.5f, header.Font.Size, precision: 2);
        Assert.True(header.Font.Height > 0);
        Assert.Throws<ArgumentException>(() => initialFont.Height);
    }

    [Fact]
    public void MainForm_RescaleDpi_reescala_aba_ativa_cartoes_graficos_e_cabecalhos_das_paginas()
    {
        using var tools = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);
        using var settings = new SettingsPage(_ => null, _ => { });
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, tools, settings, _ => []);

        var initialTabFont = form.ActiveTabFont;
        var initialModesHeader = form.ModesHeaderFont;
        var initialToolsHeader = tools.HeaderFont;
        var initialToolsSubHeader = tools.SubHeaderFont;
        var initialSettingsHeader = settings.HeaderFont;
        float initialTabSize = initialTabFont.Size;
        float initialModesHeaderSize = initialModesHeader.Size;
        float initialToolsHeaderSize = initialToolsHeader.Size;
        float initialToolsSubHeaderSize = initialToolsSubHeader.Size;
        float initialSettingsHeaderSize = initialSettingsHeader.Size;
        var initialCardSizes = form.AllCardFonts.Select(c => (c.Value.Size, c.Title.Size, c.Day.Size)).ToArray();
        int invalidationsBefore = form.TotalGraphInvalidations;

        Assert.NotSame(initialModesHeader, initialToolsHeader);
        Assert.NotSame(initialModesHeader, initialSettingsHeader);
        Assert.NotSame(initialToolsHeader, initialSettingsHeader);

        // Mesmo DPI não troca nem descarta fontes em uso.
        form.RescaleDpi(96, 96);
        Assert.Same(initialTabFont, form.ActiveTabFont);
        Assert.Same(initialModesHeader, form.ModesHeaderFont);
        Assert.Equal(invalidationsBefore, form.TotalGraphInvalidations);

        // Transição 96 -> 144 DPI (1.5x)
        form.RescaleDpi(96, 144);

        Assert.NotSame(initialTabFont, form.ActiveTabFont);
        Assert.Equal(initialTabSize * 1.5f, form.ActiveTabFont.Size, precision: 2);

        form.ShowTab(PanelTab.Modes);
        Assert.Equal(initialTabSize * 1.5f, form.ActiveTabFont.Size, precision: 2);

        Assert.Equal(initialModesHeaderSize * 1.5f, form.ModesHeaderFont.Size, precision: 2);
        Assert.Equal(initialToolsHeaderSize * 1.5f, tools.HeaderFont.Size, precision: 2);
        Assert.Equal(initialToolsSubHeaderSize * 1.5f, tools.SubHeaderFont.Size, precision: 2);
        Assert.Equal(initialSettingsHeaderSize * 1.5f, settings.HeaderFont.Size, precision: 2);

        var scaledCards = form.AllCardFonts;
        Assert.Equal(7, scaledCards.Length);
        for (int i = 0; i < scaledCards.Length; i++)
        {
            Assert.Equal(initialCardSizes[i].Item1 * 1.5f, scaledCards[i].Value.Size, precision: 2);
            Assert.Equal(initialCardSizes[i].Item2 * 1.5f, scaledCards[i].Title.Size, precision: 2);
            Assert.Equal(initialCardSizes[i].Item3 * 1.5f, scaledCards[i].Day.Size, precision: 2);
        }

        Assert.Equal(invalidationsBefore + 7, form.TotalGraphInvalidations);
    }

    [Fact]
    public void MainForm_cartoes_do_Monitor_usam_tokens_do_DESIGN_md_e_titulo_GPU_neutro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());

        Assert.Equal(("Temperatura", Theme.TempOk), form.TempCardMeta);
        Assert.Equal(("Processador", Theme.Cpu), form.CpuCardMeta);
        Assert.Equal(("GPU", Theme.Gpu), form.GpuCardMeta);
        Assert.Equal(("Memória RAM", Theme.Ram), form.RamCardMeta);
        Assert.Equal(("Disco (SSD)", Theme.Disk), form.DiskCardMeta);
        Assert.Equal(("Bateria", Theme.Fg), form.BatteryCardMeta);
    }

    [Fact]
    public void ToolsPage_esconde_controles_de_agendamento_quando_Desligada_e_exibe_quando_ativa()
    {
        using var page = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);

        Assert.Equal(0, page.ScheduleKind.SelectedIndex);
        Assert.False(page.ScheduleDay.Enabled);
        Assert.False(page.ScheduleHour.Enabled);
        Assert.False(page.ScheduleMinute.Enabled);
        Assert.False(page.ScheduleDay.Visible);
        Assert.False(page.ScheduleHour.Visible);
        Assert.False(page.ScheduleMinute.Visible);

        page.ScheduleKind.SelectedIndex = 1;
        Assert.True(page.ScheduleDay.Enabled);
        Assert.True(page.ScheduleHour.Enabled);
        Assert.True(page.ScheduleMinute.Enabled);
        Assert.True(page.ScheduleDay.Visible);
        Assert.True(page.ScheduleHour.Visible);
        Assert.True(page.ScheduleMinute.Visible);

        page.ScheduleKind.SelectedIndex = 0;
        Assert.False(page.ScheduleDay.Enabled);
        Assert.False(page.ScheduleDay.Visible);
        Assert.False(page.ScheduleHour.Visible);
        Assert.False(page.ScheduleMinute.Visible);
    }

    [Fact]
    public void Program_nao_ativa_SetColorMode_global_para_preservar_bordas_de_foco()
    {
        var fonte = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ThermoBook", "Program.cs"));
        Assert.DoesNotContain("SetColorMode", fonte);
    }
}

public class WinFormsLifecycleTests
{
    private static void PaintControl(Control control)
    {
        int w = Math.Max(1, control.Width);
        int h = Math.Max(1, control.Height);
        using var bmp = new Bitmap(w, h);
        control.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
    }

    [Fact]
    public void FloatingForm_subclasses_redimensionam_e_descartam_sem_erro()
    {
        using (var pill = new PillForm())
        {
            _ = pill.Handle;
            pill.PillOrientation = Orientation.Horizontal;
            pill.PillOrientation = Orientation.Vertical;
            pill.Size = new Size(pill.Width + 10, pill.Height + 10);
            Assert.Null(pill.Region); // a forma vem da transparência por pixel, não de recorte
            pill.Dispose();
            pill.Dispose(); // Dispose repetido deve ser seguro
        }

        using (var flyout = new FlyoutForm())
        {
            _ = flyout.Handle;
            flyout.ClientSize = new Size(160, 80);
            flyout.ClientSize = new Size(220, 120);
            Assert.Null(flyout.Region);
            flyout.Dispose();
            flyout.Dispose();
        }

        using (var quick = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { }))
        {
            _ = quick.Handle;
            quick.Size = new Size(300, 220);
            quick.Size = new Size(340, 260);
            Assert.NotNull(quick.Region);
            quick.Dispose();
            quick.Dispose();
        }
    }

    [Fact]
    public void FlyoutForm_troca_escala_repinta_e_descarta_sem_erro()
    {
        var snap = new Snapshot(25, 2.4, 95, 10, 12, 2, 1e9, 8e9, 16e9, 5, 1e6, 2e6, 200e9, [62.0, 78.0]);
        var lines = FlyoutText.Lines(snap, PowerService.ModeByName("Frio"), background: true);

        using var form = new FlyoutForm();
        _ = form.Handle;
        foreach (float scale in new[] { 1.0f, 1.5f, 2.0f, 1.25f, 1.0f })
        {
            form.SetLines(lines, scale);
            Assert.NotNull(form.Font);
            PaintControl(form);
        }
        form.Dispose();
    }

    [Fact]
    public void PillForm_repinta_com_estados_modos_e_orientacoes_e_descarta_sem_erro()
    {
        using var pill = new PillForm();
        _ = pill.Handle;

        PaintControl(pill); // estado inicial nulo

        var modes = new PowerMode?[] { null, PowerService.ModeByName("Economia"), PowerService.ModeByName("Frio"), PowerService.ModeByName("Máximo") };
        double[] temps = [52.0, 80.0, 94.0];

        for (int i = 0; i < temps.Length; i++)
        {
            pill.SetMode(modes[i], background: i % 2 == 1, auto: i == 1);
            pill.Push(new Snapshot(30 + i * 20, 2.8, 100, 15 + i * 10, 10, 5, 1e9, 8e9, 16e9, 10 + i * 20, 1e6, 2e6, 200e9, [temps[i]]));
            PaintControl(pill);
        }

        pill.PillOrientation = Orientation.Horizontal;
        pill.SetMode(modes[^1], background: true);
        PaintControl(pill);

        pill.PillOrientation = Orientation.Vertical;
        PaintControl(pill);

        pill.Dispose();
    }

    [Fact]
    public void MainForm_repinta_graficos_ao_vivo_e_24h_e_descarta_sem_erro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        // Ao vivo: pelo menos 2 leituras para desenhar a linha e variações de cor da temperatura.
        double[] temps = [55.0, 78.0, 93.0];
        for (int i = 0; i < temps.Length; i++)
        {
            form.Push(new Snapshot(20 + i * 25, 2.9, 105, 10 + i * 15, 10, 2, 1e9, 8e9, 16e9, 15 + i * 10, 1e6, 2e6, 200e9, [temps[i]]));
            PaintControl(form.TempGraph);
            PaintControl(form.CpuGraph);
        }

        // Modo 24 h: primeiro sem pontos, depois com série populada.
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.SetDayMode(true);
        form.ApplyDay([], now);
        PaintControl(form.TempGraph);

        form.ApplyDay([new(now.AddMinutes(-15), 54, 20, 10, 40), new(now.AddMinutes(-5), 76, 45, 15, 42), new(now, 91, 70, 20, 45)], now);
        PaintControl(form.TempGraph);
        PaintControl(form.CpuGraph);

        // Volta ao vivo e troca de aba antes de descartar.
        form.SetDayMode(false);
        form.ShowTab(PanelTab.Modes);
        form.ShowTab(PanelTab.Monitor);
        PaintControl(form.TempGraph);

        form.Dispose();
    }
}

public class UiDispatchTests
{
    [Fact]
    public void Post_ignora_quando_shouldSkip_retorna_true_antes_do_despacho()
    {
        using var control = new Control();
        _ = control.Handle;
        int checks = 0;
        bool ran = false;

        control.Post(() => ran = true, () => { checks++; return true; });
        Application.DoEvents();

        Assert.False(ran);
        Assert.Equal(1, checks);
    }

    [Fact]
    public void Post_ignora_quando_controle_nao_tem_handle_criado()
    {
        using var control = new Control();
        bool ran = false;

        Assert.False(control.IsHandleCreated);
        control.Post(() => ran = true);
        Application.DoEvents();

        Assert.False(ran);
        Assert.False(control.IsHandleCreated);
    }

    [Fact]
    public void Post_ignora_quando_controle_foi_descartado()
    {
        var control = new Control();
        _ = control.Handle;
        control.Dispose();
        bool ran = false;

        Assert.True(control.IsDisposed);
        control.Post(() => ran = true);
        Application.DoEvents();

        Assert.False(ran);
    }

    [Fact]
    public void Post_ignora_no_callback_quando_shouldSkip_muda_para_true_apos_enfileirar()
    {
        using var control = new Control();
        _ = control.Handle;
        bool skip = false;
        int checks = 0;
        bool ran = false;

        control.Post(() => ran = true, () => { checks++; return skip; });
        Assert.Equal(1, checks);
        Assert.False(ran);

        skip = true;
        Application.DoEvents();

        Assert.Equal(2, checks);
        Assert.False(ran);
    }

    [Fact]
    public void Post_executa_acao_em_fluxo_normal()
    {
        using var control = new Control();
        _ = control.Handle;
        bool ran = false;
        int checks = 0;
        bool ranWithPredicate = false;

        control.Post(() => ran = true);
        control.Post(() => ranWithPredicate = true, () => { checks++; return false; });
        Application.DoEvents();

        Assert.True(ran);
        Assert.True(ranWithPredicate);
        Assert.Equal(2, checks);
    }
}
