using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class PowerModeTests
{
    [Theory]
    [InlineData("Silencioso", "Economia")]
    [InlineData("Normal", "Eficiência")]
    [InlineData("Frio", "Frio")]
    [InlineData("Máximo", "Máximo")]
    [InlineData(null, null)]
    public void ModeByName_migra_nomes_antigos(string? name, string? expected)
    {
        Assert.Equal(expected, PowerService.ModeByName(name)?.Name);
    }

    [Fact]
    public void Catalogo_tem_os_6_modos_na_ordem()
    {
        Assert.Equal(
            new[] { "Economia", "Frio", "Eficiência", "Equilibrado", "Alto", "Máximo" },
            PowerService.Modes.Select(m => m.Name));
    }

    [Fact]
    public void Cada_modo_tem_combinacao_propria_e_Match_devolve_ele_mesmo()
    {
        var keys = PowerService.Modes.Select(m => (m.Turbo, m.CpuMax, m.Epp)).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var m in PowerService.Modes)
            Assert.Same(m, PowerService.Match(m.Turbo, m.CpuMax, m.Epp));
    }

    [Fact]
    public void Combinacao_sem_modo_nao_casa()
    {
        Assert.Null(PowerService.Match(2, 100, null));
    }

    [Fact]
    public void Cada_modo_casa_tambem_com_a_CPU_minima()
    {
        foreach (var m in PowerService.Modes)
            Assert.Same(m, PowerService.Match(m.Turbo, m.CpuMax, m.Epp, m.CpuMinAc));
    }

    [Fact]
    public void Alto_nao_casa_quando_CPU_minima_e_5()
    {
        var alto = PowerService.ModeByName("Alto")!;
        Assert.Null(PowerService.Match(alto.Turbo, alto.CpuMax, alto.Epp, 5));
    }

    [Fact]
    public void EPP_diferente_vira_Personalizado()
    {
        Assert.Equal("Equilibrado", PowerService.Match(1, 100, 50, 5)?.Name);
        Assert.Null(PowerService.Match(1, 100, 51, 5));
    }
}

public partial class MainFormTests
{
    [Theory]
    [InlineData(512.0 * 1024, "512 KB")]
    [InlineData(1.5 * 1024 * 1024, "1,5 MB")]
    [InlineData(31.94 * 1024 * 1024 * 1024, "31,9 GB")]
    [InlineData(double.NaN, "–")]
    public void Formats_bytes(double bytes, string expected)
    {
        System.Globalization.CultureInfo.CurrentCulture = new("pt-BR");
        Assert.Equal(expected, MainForm.Bytes(bytes));
    }

    [Theory]
    [InlineData(true, true, -1, "Na tomada, carregando")]
    [InlineData(true, false, -1, "Na tomada")]
    [InlineData(false, false, 2 * 3600 + 5 * 60, "Na bateria, ~2h05 restantes")]
    [InlineData(false, false, -1, "Na bateria")]
    public void Battery_text(bool plugged, bool charging, int secondsLeft, string expected)
    {
        Assert.Equal(expected, MainForm.BatteryText(plugged, charging, secondsLeft));
    }

    [Theory]
    [InlineData(60, "ok")]
    [InlineData(75, "quente")]
    [InlineData(90, "quente demais")]
    public void Temp_state_uses_the_icon_thresholds(double celsius, string expected)
    {
        Assert.Equal(expected, MainForm.TempState(celsius));
    }

    [Fact]
    public void Builds_and_takes_more_than_a_minute_of_readings()
    {
        using var form = Painel();
        var s = new Snapshot(12, 2.1, 90, 5, 4, 1, 2e9, 8e9, 32e9, 3, 1e6, 2e6, 500e9, [55, 52]);
        for (int i = 0; i < 70; i++) form.Push(s);
        form.ShowPower(0, 100, current: null, syncControls: true);
        form.ShowPower(7, 42, current: null, syncControls: true); // valores fora da lista e da faixa do TrackBar não quebram
    }

    [Fact]
    public void Escondido_guarda_60_pontos_sem_tocar_labels_nem_invalidar_graficos_e_atualiza_ao_abrir()
    {
        using var form = Painel();
        int beforeInvalidations = form.TotalGraphInvalidations;
        string initialStatus = form.StatusText;

        for (int i = 1; i <= 65; i++)
        {
            var s = new Snapshot(i, 2.5, 100, 10, 8, 2, 1e9, 8e9, 32e9, 5, 1e6, 2e6, 400e9, [40 + i % 30]);
            form.Push(s);
        }

        // Enquanto escondido: ring buffer retém 60 pontos, zero mutação de texto e zero Invalidate nos gráficos.
        Assert.Equal(60, form.MinCardHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("--", form.CpuValueText);
        Assert.Equal(initialStatus, form.StatusText);
        Assert.Equal(beforeInvalidations, form.TotalGraphInvalidations);

        // Ao mostrar o painel: renderiza imediatamente a última leitura e invalida os 6 gráficos.
        form.Show();
        Assert.Equal("65%", form.CpuValueText);
        Assert.Equal("45 °C", form.TempValueText);
        Assert.NotEqual(initialStatus, form.StatusText);
        Assert.Equal(beforeInvalidations + 6, form.TotalGraphInvalidations);
    }

    [Fact]
    public void Fora_da_aba_Monitor_nao_atualiza_controles_e_atualiza_ao_voltar()
    {
        using var form = Painel();
        form.Show();
        form.ShowTab(PanelTab.Tools);

        int beforeInvalidations = form.TotalGraphInvalidations;
        var s = new Snapshot(42, 3.1, 110, 15, 15, 0, 2e9, 16e9, 32e9, 20, 1e6, 2e6, 300e9, [73, 70]);
        form.Push(s);

        Assert.Equal(1, form.MinCardHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("--", form.CpuValueText);
        Assert.Equal(beforeInvalidations, form.TotalGraphInvalidations);

        form.ShowTab(PanelTab.Monitor);
        Assert.Equal("73 °C", form.TempValueText);
        Assert.Equal("42%", form.CpuValueText);
        Assert.Equal(beforeInvalidations + 6, form.TotalGraphInvalidations);
    }

    [Fact]
    public void Push_ignora_mesma_referencia_de_Snapshot_sem_duplicar_pontos_nem_reler_bateria()
    {
        using var form = Painel();
        var s1 = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 8e9, 32e9, 5, 1e6, 2e6, 400e9, [55]);
        form.Push(s1);
        form.Push(s1);
        form.Push(s1);

        Assert.Equal(1, form.MinCardHistoryCount);
        Assert.Equal(1, form.PowerStatusReadCount);

        var s2 = s1 with { CpuUse = 30 };
        form.Push(s2);
        Assert.Equal(2, form.MinCardHistoryCount);
        Assert.Equal(2, form.PowerStatusReadCount);
    }

    [Fact]
    public void Leituras_ocultas_com_NaN_preservam_historico_de_disco_e_mostram_indisponivel_ao_abrir()
    {
        System.Globalization.CultureInfo.CurrentCulture = new("pt-BR");
        using var form = Painel();

        // Leituras visíveis gravam amostras reais no buffer do disco.
        for (int i = 1; i <= 3; i++)
            form.Push(new Snapshot(20 + i, 2.5, 100, 10, 8, 2, 2e9, 8e9, 32e9, 15 + i, 1e6, 2e6, 400e9, [50]));

        Assert.Equal(3, form.DiskHistoryCount);

        // Leituras em modo oculto emitem NaN nas métricas omitidas: o buffer de disco não cresce nem descarta amostras reais.
        for (int i = 0; i < 65; i++)
            form.Push(new Snapshot(30, 2.4, 95, 12, 10, 2, double.NaN, 8e9, 32e9, double.NaN, double.NaN, double.NaN, 400e9, [55]));

        Assert.Equal(3, form.DiskHistoryCount);

        form.Show();
        Assert.Equal("--", form.DiskValueText);
        Assert.Contains("Ler –", form.DiskDetailText);
        Assert.Contains("Gravar –", form.DiskDetailText);
        Assert.DoesNotContain("0 KB/s", form.DiskDetailText);
        Assert.DoesNotContain("NaN", form.DiskDetailText);
        Assert.Contains("Mem –", form.GpuDetailText);
        Assert.DoesNotContain("0 KB", form.GpuDetailText);
        Assert.DoesNotContain("NaN", form.GpuDetailText);
    }

    [Fact]
    public void Abrir_com_apenas_leituras_ocultas_mantem_disco_vazio_e_mostra_tracos()
    {
        using var form = Painel();
        form.Push(new Snapshot(30, 2.4, 95, 12, 10, 2, double.NaN, 8e9, 32e9, double.NaN, double.NaN, double.NaN, 400e9, [55]));

        Assert.Equal(0, form.DiskHistoryCount);

        form.Show();
        Assert.Equal("--", form.DiskValueText);
        Assert.Contains("Ler –", form.DiskDetailText);
        Assert.Contains("Gravar –", form.DiskDetailText);
        Assert.Contains("Mem –", form.GpuDetailText);
    }

    [Fact]
    public void Sensores_ausentes_mostram_tracos_em_cinza_e_nao_gravam_zero_no_grafico()
    {
        using var form = Painel();
        form.Show();

        var semSensores = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 0, 0, 5, 1e6, 2e6, 400e9, []);
        form.Push(semSensores);

        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal(0, form.RamHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("Sensor indisponível", form.TempDetailText);
        Assert.Equal(Theme.Muted, form.TempCardMeta.Color);
        Assert.Equal("--", form.RamValueText);
        Assert.Equal("Leitura indisponível", form.RamDetailText);
        Assert.Equal(Theme.Muted, form.RamCardMeta.Color);

        // Quando os sensores voltam, o cartão restaura a cor e volta a gravar pontos.
        var normal = semSensores with { Temps = [55], RamUsed = 16e9, RamTotal = 32e9 };
        form.Push(normal);

        Assert.Equal(1, form.TempHistoryCount);
        Assert.Equal(1, form.RamHistoryCount);
        Assert.Equal("55 °C", form.TempValueText);
        Assert.Equal(Theme.TempOk, form.TempCardMeta.Color);
        Assert.Equal("50%", form.RamValueText);
        Assert.Equal(Theme.Ram, form.RamCardMeta.Color);
    }

    [Fact]
    public void SetSensorError_mostra_aviso_em_ambar_com_tooltip_e_limpa_ao_recuperar()
    {
        using var form = Painel();
        form.Show();

        form.SetSensorError("Tempo esgotado ao ler temperatura via WMI.");
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Equal("Aviso: erro ao ler sensores (WMI)", form.StatusText);
        Assert.Equal("Tempo esgotado ao ler temperatura via WMI.", form.StatusToolTip);

        form.Push(new Snapshot(20, 2.4, 95, 5, 5, 0, 1e9, 8e9, 16e9, 3, 1e5, 2e5, 200e9, [50]));
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("Aviso: erro ao ler sensores (WMI)", form.StatusText);
        Assert.Contains("Última leitura", form.StatusText);

        form.SetSensorError(null);
        Assert.Equal(Theme.Muted, form.StatusColor);
        Assert.Contains("Atualizado", form.StatusText);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));
    }

    [Fact]
    public void Close_from_another_program_only_hides()
    {
        // Regressão: WM_CLOSE sem SC_CLOSE chega como TaskManagerClosing; o painel era descartado e o "abrir" seguinte derrubava o app.
        using var form = Painel();
        form.Show();
        SendMessage(form.Handle, 0x0010 /* WM_CLOSE */, 0, 0);
        Assert.False(form.IsDisposed);
        Assert.False(form.Visible);
    }

    // Ferramentas e Configurações entram como painéis vazios: nada de registro, UAC ou settings.json reais.
    private static MainForm Painel() => new(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());

    [Fact]
    public void Abre_no_Monitor_e_mostra_uma_aba_por_vez()
    {
        using var form = Painel();
        Assert.Equal(PanelTab.Monitor, form.Tab);
        form.Show();

        form.ShowTab(PanelTab.Tools);
        var host = form.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Fill);
        Assert.Single(host.Controls.Cast<Control>(), c => c.Visible);
        Assert.Equal(PanelTab.Tools, form.Tab);
    }

    [Fact]
    public void Ctrl_Tab_troca_de_aba_e_da_a_volta()
    {
        using var form = Painel();
        form.Show();
        SendKeysTo(form, Keys.Control | Keys.Shift | Keys.Tab);
        Assert.Equal(PanelTab.Settings, form.Tab);
        SendKeysTo(form, Keys.Control | Keys.Tab);
        Assert.Equal(PanelTab.Monitor, form.Tab);
    }

    // ---- gráfico de 24 h (16.2) ----

    private static MainForm PainelComHistorico(Func<DateTime, IReadOnlyList<HistoryPoint>> le, Action? abrir = null) =>
        new(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), le, abrir);

    [Fact]
    public void Abre_ao_vivo_e_alterna_para_24h_lendo_o_historico()
    {
        int leituras = 0;
        using var form = PainelComHistorico(_ => { leituras++; return []; });
        Assert.False(form.DayMode);
        Assert.Equal(0, leituras);
        form.SetDayMode(true);
        Assert.True(form.DayMode);
        form.SetDayMode(false);
        Assert.False(form.DayMode);
    }

    [Fact]
    public void Aplicar_o_dia_com_ou_sem_pontos_nao_quebra_e_ao_vivo_ignora()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40), new(agora, double.NaN, 11, double.NaN, 41)], agora); // ao vivo: ignora
        form.SetDayMode(true);
        form.Show();
        form.ApplyDay([], agora);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40), new(agora, double.NaN, 11, double.NaN, 41), new(agora.AddHours(-30), 1, 1, 1, 1)], agora);
    }

    [Fact]
    public void ApplyDay_apos_descarte_ignora_sem_erro()
    {
        var form = PainelComHistorico(_ => []);
        form.SetDayMode(true);
        form.Show();
        form.Dispose();

        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40)], agora);
        Assert.True(form.IsDisposed);
    }

    [Fact]
    public async Task LoadDay_com_descarte_durante_leitura_conclui_sem_erro()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var form = PainelComHistorico(_ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            return [new(agora.AddMinutes(-5), 50, 10, 5, 40)];
        });
        try
        {
            form.Show();
            form.SetDayMode(true);
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

            form.Dispose();
            release.Set();

            await form.LastDayLoadTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(form.IsDisposed);
        }
        finally
        {
            release.Set();
            form.Dispose();
        }
    }

    [Fact]
    public void Pasta_do_historico_abre_pelo_botao()
    {
        int abriu = 0;
        using var form = PainelComHistorico(_ => [], () => abriu++);
        form.Show(); // PerformClick só age em botão visível
        var botao = FindButton(form, "Abrir pasta do histórico");
        botao.PerformClick();
        Assert.Equal(1, abriu);
    }

    [Fact]
    public void ComputeModesWrapWidths_calcula_larguras_sem_estourar_viewport()
    {
        var (descMax, advMax) = MainForm.ComputeModesWrapWidths(
            viewportWidth: 800, paddingHorizontal: 24, tableMarginHorizontal: 8, buttonColWidth: 138, descMarginHorizontal: 11, advancedMarginHorizontal: 8);
        Assert.Equal(800 - 24 - 8 - 138 - 11, descMax);
        Assert.Equal(800 - 24 - 8, advMax);

        var (minDesc, minAdv) = MainForm.ComputeModesWrapWidths(100, 24, 8, 138, 11, 8);
        Assert.Equal(120, minDesc);
        Assert.Equal(120, minAdv);
    }

    [Fact]
    public void MainForm_usa_AutoSize_nos_rotulos_e_WrapContents_no_Avancado()
    {
        using var form = Painel();
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Modes);

        var status = form.Controls.OfType<Label>().Single(l => l.Dock == DockStyle.Bottom);
        Assert.True(status.AutoSize);

        var host = form.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Fill);
        var modes = host.Controls.OfType<FlowLayoutPanel>().Single(p => p.Visible);
        // A aba Modos agora tem outras linhas (salvar perfil personalizado): a do Avançado é a que tem o limite da CPU.
        var advanced = modes.Controls.OfType<FlowLayoutPanel>().Single(p => p.Controls.OfType<TrackBar>().Any());
        Assert.True(advanced.WrapContents);
        Assert.True(advanced.MaximumSize.Width > 0);

        // A primeira tabela é a dos modos embutidos; a segunda é a dos perfis personalizados.
        var table = modes.Controls.OfType<TableLayoutPanel>().First();
        var descriptions = table.Controls.OfType<Label>().ToList();
        Assert.Equal(PowerService.Modes.Length, descriptions.Count);
        Assert.All(descriptions, d => Assert.True(d.MaximumSize.Width > 0));
    }

    private static Button FindButton(Control root, string text) =>
        FindButtonOrNull(root, text) ?? throw new InvalidOperationException(text);

    private static Button? FindButtonOrNull(Control root, string text)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Button b && b.Text == text) return b;
            if (FindButtonOrNull(c, text) is { } inner) return inner;
        }
        return null;
    }

    private static void SendKeysTo(MainForm form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}

public class PowerServiceTests
{
    [Theory]
    [InlineData(2u, true)]
    [InlineData(0x57u, true)]
    [InlineData(5u, false)] // acesso negado não é "ausente"
    public void IsMissing_classifies_errors(uint err, bool expected) =>
        Assert.Equal(expected, PowerService.IsMissing(err));

    [Fact]
    public void Missing_setting_is_ignored_without_throwing()
    {
        var bogus = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Null(PowerService.Read(PowerService.SubProcessor, bogus));
        Assert.False(PowerService.Write(PowerService.SubProcessor, bogus, 1, 1));
    }

    [Fact]
    public void Write_then_Read_round_trips_and_restores()
    {
        var old = PowerService.Read(PowerService.SubProcessor, PowerService.ProcThrottleMax);
        if (old is null) return; // máquina sem a configuração
        try
        {
            Assert.True(PowerService.Write(PowerService.SubProcessor, PowerService.ProcThrottleMax, 77, 66));
            Assert.Equal((77u, 66u), PowerService.Read(PowerService.SubProcessor, PowerService.ProcThrottleMax));
        }
        finally { PowerService.Write(PowerService.SubProcessor, PowerService.ProcThrottleMax, old.Value.Ac, old.Value.Dc); }
    }

    public static IEnumerable<object[]> AllSettings() =>
    [
        [PowerService.SubProcessor, PowerService.ProcThrottleMin], [PowerService.SubProcessor, PowerService.ProcThrottleMax],
        [PowerService.SubProcessor, PowerService.PerfBoostMode], [PowerService.SubProcessor, PowerService.PerfEpp],
        [PowerService.SubProcessor, PowerService.CpMinCores], [PowerService.SubDisk, PowerService.DiskIdle],
    ];

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void Each_guid_reads_and_rewrites_same_value(Guid sub, Guid setting)
    {
        var v = PowerService.Read(sub, setting);
        if (v is null) return; // ausente neste hardware: ignorado
        Assert.True(PowerService.Write(sub, setting, v.Value.Ac, v.Value.Dc));
        Assert.Equal(v, PowerService.Read(sub, setting));
    }

    [Fact]
    public void ReadCurrentState_consulta_plano_ativo_uma_vez_e_le_so_AC()
    {
        var expectedScheme = Guid.NewGuid();
        foreach (var mode in PowerService.Modes)
        {
            int schemeCalls = 0;
            var readSettings = new List<(Guid Scheme, Guid Sub, Guid Setting)>();
            var values = new Dictionary<Guid, uint>
            {
                [PowerService.PerfBoostMode] = mode.Turbo,
                [PowerService.ProcThrottleMax] = mode.CpuMax,
                [PowerService.PerfEpp] = mode.Epp,
                [PowerService.ProcThrottleMin] = mode.CpuMinAc,
            };

            var state = PowerService.ReadCurrentState(
                activeScheme: () => { schemeCalls++; return expectedScheme; },
                readAc: (scheme, sub, setting) =>
                {
                    readSettings.Add((scheme, sub, setting));
                    return values.TryGetValue(setting, out var v) ? v : null;
                });

            Assert.Equal(1, schemeCalls);
            Assert.Equal(4, readSettings.Count);
            Assert.All(readSettings, r =>
            {
                Assert.Equal(expectedScheme, r.Scheme);
                Assert.Equal(PowerService.SubProcessor, r.Sub);
            });
            Assert.Equal(
                [PowerService.PerfBoostMode, PowerService.ProcThrottleMax, PowerService.PerfEpp, PowerService.ProcThrottleMin],
                readSettings.Select(r => r.Setting));
            Assert.Same(mode, state.Mode);
            Assert.Equal(PowerService.Match(state.Turbo, state.Limit, state.Epp, state.CpuMin), state.Mode);
        }

        // Quando todas as configurações estão ausentes, degrada para os mesmos padrões de GetTurbo/GetLimit/Match.
        var missing = PowerService.ReadCurrentState(() => expectedScheme, (_, _, _) => null);
        Assert.Equal(0u, missing.Turbo);
        Assert.Equal(100u, missing.Limit);
        Assert.Null(missing.Epp);
        Assert.Null(missing.CpuMin);
        Assert.Null(missing.Mode);
    }

    [Fact]
    public void Overlay_can_be_read() => _ = PowerService.GetOverlay();
}

public class PowerDiagnosticsTests
{
    private static readonly PowerMode Equilibrado = PowerService.ModeByName("Equilibrado")!;

    // Valor que o modo grava em cada configuração da tabela de diagnóstico.
    private static (uint, uint)? Esperado(PowerMode m, Guid setting)
    {
        var valores = new Dictionary<Guid, (uint, uint)>
        {
            [PowerService.ProcThrottleMin] = (m.CpuMinAc, m.CpuMinDc),
            [PowerService.ProcThrottleMax] = (m.CpuMax, m.CpuMax),
            [PowerService.PerfBoostMode] = (m.Turbo, m.Turbo),
            [PowerService.PerfEpp] = (m.Epp, m.Epp),
            [PowerService.CpMinCores] = (m.CoresMinAc, m.CoresMinDc),
            [PowerService.DiskIdle] = (m.DiskIdleSeconds, m.DiskIdleSeconds),
        };
        return valores.TryGetValue(setting, out var v) ? v : null;
    }

    [Fact]
    public void Valores_iguais_ao_modo_ficam_ok()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => Esperado(Equilibrado, setting));
        Assert.Equal(6, rows.Count);
        Assert.All(rows, r => Assert.True(r.Ok));
    }

    [Fact]
    public void Configuracao_ausente_fica_null_e_aparece_no_texto()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, _) => null);
        Assert.All(rows, r => Assert.Null(r.Ok));
        Assert.Contains("ausente no hardware", PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay));
    }

    [Fact]
    public void So_a_linha_diferente_fica_marcada()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado,
            (_, setting) => setting == PowerService.ProcThrottleMax ? (0u, 0u) : Esperado(Equilibrado, setting));
        var diferentes = rows.Where(r => r.Ok == false).ToList();
        Assert.Single(diferentes);
        Assert.Equal("CPU máxima (%)", diferentes[0].Name);
        Assert.Equal(5, rows.Count(r => r.Ok == true));

        var texto = PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay);
        Assert.Contains("DIFERENTE", texto);
        Assert.Contains("DIFERENTE", texto.Split('\n').Single(l => l.StartsWith("CPU máxima")));
    }

    [Fact]
    public void Overlay_diferente_e_marcado_e_igual_fica_ok()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => Esperado(Equilibrado, setting));
        Assert.Contains("(DIFERENTE)", PowerDiagnostics.Format(Equilibrado, rows, PowerService.OverlayMaxPerformance));

        var igual = PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay);
        Assert.Contains("(ok)", igual);
        Assert.DoesNotContain("(DIFERENTE)", igual);
    }
}

public class QuickPanelTests
{
    private static readonly Color Destaque = Color.FromArgb(0x40, 0x9C, 0xFF), Neutro = Color.FromArgb(0x14, 0x14, 0x14);

    private static QuickPanel Abrir(Action<PowerMode>? modo = null, Action? segundoPlano = null, Action? tela = null, Action? completo = null, Action? ferramentas = null)
    {
        var painel = new QuickPanel(modo ?? (_ => { }), segundoPlano ?? (() => { }), tela ?? (() => { }), completo ?? (() => { }), ferramentas ?? (() => { }));
        painel.Location = new Point(-3000, -3000); // mostra de verdade, mas fora da tela
        painel.Show();
        Application.DoEvents();
        return painel;
    }

    private static QuickPanel AbrirComPresets(Action<TimeSpan?>? ativar = null, Action? desativar = null)
    {
        var painel = new QuickPanel(_ => { }, ativar ?? (_ => { }), desativar ?? (() => { }), () => { }, () => { }, () => { });
        painel.Location = new Point(-3000, -3000); // mostra de verdade, mas fora da tela
        painel.Show();
        Application.DoEvents();
        return painel;
    }

    private static void SimularDesativacao(QuickPanel painel) =>
        typeof(Form).GetMethod("OnDeactivate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(painel, [EventArgs.Empty]);

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T match) yield return match;
            foreach (var inner in Descendants<T>(c)) yield return inner;
        }
    }

    private static Button Botao(QuickPanel painel, string texto) =>
        Descendants<Button>(painel).Single(b => b.Text == texto);

    // O texto do botão de segundo plano muda com o estado ("Segundo\nplano ligado").
    private static Button Segundo(QuickPanel painel) =>
        Descendants<Button>(painel).Single(b => b.Text.StartsWith("Segundo"));

    [Fact]
    public void Cada_botao_de_modo_aplica_o_seu_modo_na_ordem_de_Modes()
    {
        var aplicados = new List<PowerMode>();
        using var painel = Abrir(modo: aplicados.Add);

        foreach (var m in PowerService.Modes) Botao(painel, m.Name).PerformClick();

        Assert.Equal(PowerService.Modes.Select(m => m.Name), aplicados.Select(m => m.Name));
    }

    [Fact]
    public void Desligar_tela_chama_a_acao_e_esconde_o_painel()
    {
        var chamadas = 0;
        using var painel = Abrir(tela: () => chamadas++);

        Botao(painel, "Desligar tela").PerformClick();

        Assert.Equal(1, chamadas);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Ferramentas_abre_a_aba_Ferramentas_e_esconde_o_painel()
    {
        int ferramentas = 0, completo = 0;
        using var painel = Abrir(completo: () => completo++, ferramentas: () => ferramentas++);

        Botao(painel, "Ferramentas").PerformClick();

        Assert.Equal(1, ferramentas);
        Assert.Equal(0, completo);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Abrir_painel_completo_chama_a_acao_e_esconde_o_painel()
    {
        var chamadas = 0;
        using var painel = Abrir(completo: () => chamadas++);

        Botao(painel, "Abrir painel completo").PerformClick();

        Assert.Equal(1, chamadas);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Segundo_plano_chama_a_acao_e_mostra_o_estado()
    {
        var chamadas = 0;
        using var painel = Abrir(segundoPlano: () => chamadas++);

        Segundo(painel).PerformClick();
        Assert.Equal(1, chamadas);

        painel.SetState(null, true);
        Assert.Contains("ligado", Segundo(painel).Text);
        Assert.DoesNotContain("desligado", Segundo(painel).Text);

        painel.SetState(null, false);
        Assert.Contains("desligado", Segundo(painel).Text);
    }

    [Fact]
    public void SetState_destaca_so_o_modo_atual()
    {
        using var painel = Abrir();
        var frio = PowerService.ModeByName("Frio")!;

        painel.SetState(frio, false);
        foreach (var m in PowerService.Modes)
            Assert.Equal(m == frio ? Destaque : Neutro, Botao(painel, m.Name).BackColor);

        painel.SetState(null, false);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);
    }

    [Fact]
    public void Titulo_mostra_quando_o_modo_e_automatico()
    {
        using var painel = Abrir();
        var frio = PowerService.ModeByName("Frio")!;
        Label Titulo() => Descendants<Label>(painel).Single(l => l.Text.StartsWith("Modo de energia"));

        painel.SetState(frio, false, auto: true);
        Assert.Equal("Modo de energia · automático", Titulo().Text);
        painel.SetState(frio, false);
        Assert.Equal("Modo de energia", Titulo().Text);
    }

    [Fact]
    public void SetState_mostra_Personalizado_quando_nenhum_modo_casa()
    {
        using var painel = Abrir();
        Label Titulo() => Descendants<Label>(painel).Single(l => l.Text.StartsWith("Modo de energia"));

        painel.SetState(null, false);
        Assert.Equal("Modo de energia · Personalizado", Titulo().Text);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);

        painel.SetState(null, false, auto: true);
        Assert.Equal("Modo de energia · Personalizado · automático", Titulo().Text);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);
    }

    [Fact]
    public void Desligar_tela_expoe_tooltip_e_descricao_acessivel()
    {
        const string esperado = "Desliga o monitor sem suspender o PC. Mexer o mouse religa.";
        using var painel = Abrir();
        var botao = Botao(painel, "Desligar tela");

        Assert.Equal(esperado, botao.AccessibleDescription);
        Assert.Equal(esperado, painel.GetToolTip(botao));
    }

    [Fact]
    public void QuickPanel_usa_fontes_em_pontos_e_TableLayoutPanel_auto_ajustavel()
    {
        using var painel = Abrir();
        Assert.True(painel.AutoSize);
        Assert.Equal(GraphicsUnit.Point, painel.Font.Unit);
        var layout = Assert.Single(painel.Controls.OfType<TableLayoutPanel>());
        Assert.True(layout.AutoSize);
        Assert.All(Descendants<Button>(painel), b => Assert.Equal(GraphicsUnit.Point, b.Font.Unit));
        Assert.All(Descendants<Label>(painel), l => Assert.Equal(GraphicsUnit.Point, l.Font.Unit));
    }

    [Fact]
    public void Painel_rapido_pode_receber_foco_e_tem_TOOLWINDOW()
    {
        using var painel = Abrir();
        int ex = PillTests.GetWindowLongW(painel.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.Equal(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
    }

    [Fact]
    public void Pilula_e_flyout_continuam_sem_foco()
    {
        using var pill = new PillForm();
        using var flyout = new FlyoutForm();
        foreach (var janela in new Form[] { pill, flyout })
        {
            int ex = PillTests.GetWindowLongW(janela.Handle, -20 /* GWL_EXSTYLE */);
            Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
            Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        }
    }

    [Fact]
    public void Tab_percorre_modos_depois_acoes_e_rodape()
    {
        using var painel = Abrir();
        var botoes = Descendants<Button>(painel).ToList();
        Assert.All(botoes, b => Assert.True(b.TabStop));
        Assert.Equal(botoes.Count, botoes.Select(b => b.TabIndex).Distinct().Count()); // TabIndex definido, não empatado

        var esperado = PowerService.Modes.Select(m => m.Name)
            .Concat(new[] { "Retomar automático", "Segundo plano", "Desligar tela", "Ferramentas", "Tela: -- Hz", "Abrir painel completo" });
        Assert.Equal(esperado, botoes.OrderBy(b => b.TabIndex).Select(b => b.Text));
    }

    [Theory]
    [InlineData(ToolStripDropDownCloseReason.AppFocusChange, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppFocusChange, true, true, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, true, false, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, false, true, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, true, true, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.Keyboard, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Reactivate))]
    [InlineData(ToolStripDropDownCloseReason.ItemClicked, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Reactivate))]
    [InlineData(ToolStripDropDownCloseReason.CloseCalled, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    public void ClassifyBackgroundMenuClose_classifica_motivos_de_fechamento(
        ToolStripDropDownCloseReason reason,
        bool containsFocus,
        bool pointerInsidePanel,
        string expected) =>
        Assert.Equal(
            Enum.Parse<QuickPanel.BackgroundMenuCloseAction>(expected),
            QuickPanel.ClassifyBackgroundMenuClose(reason, containsFocus, pointerInsidePanel));

    [Fact]
    public void Menu_segundo_plano_AppFocusChange_esconde_o_painel()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);

        Segundo(painel).PerformClick();
        Application.DoEvents();
        SimularDesativacao(painel);
        Assert.True(painel.Visible);

        menu.Close(ToolStripDropDownCloseReason.AppFocusChange);
        Application.DoEvents();
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_AppClicked_fora_do_painel_esconde_o_painel()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.AppClicked, containsFocus: false, pointerInsidePanel: false);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_AppClicked_dentro_do_painel_mantem_visivel_sem_roubar_foco()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        // Sem fechamento automático: o motivo do fechamento vem só do teste, não de uma troca de foco do SO.
        menu.AutoClose = false;
        var frio = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.ActiveControl = frio;
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.AppClicked, containsFocus: false, pointerInsidePanel: true);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.True(painel.Visible);
        Assert.Same(frio, painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_Keyboard_mantem_visivel_e_devolve_foco_ao_botao()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        // Sem fechamento automático: o motivo do fechamento vem só do teste, não de uma troca de foco do SO.
        menu.AutoClose = false;
        painel.ActiveControl = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.Keyboard, containsFocus: false, pointerInsidePanel: false);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.True(painel.Visible);
        Assert.Same(Segundo(painel), painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_ItemClicked_ativa_preset_mantem_visivel_e_permite_fechar_depois()
    {
        var duracoes = new List<TimeSpan?>();
        using var painel = AbrirComPresets(ativar: duracoes.Add);
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        // Sem fechamento automático: o motivo do fechamento vem só do teste, não de uma troca de foco do SO.
        menu.AutoClose = false;
        painel.ActiveControl = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        var primeiroItem = menu.Items.OfType<ToolStripMenuItem>().First();
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.ItemClicked, containsFocus: false, pointerInsidePanel: false);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        primeiroItem.PerformClick();
        Application.DoEvents();

        Assert.Equal([BackgroundMode.Presets[0].Duration], duracoes);
        Assert.True(painel.Visible);
        Assert.Same(Segundo(painel), painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }
}

public class ModeStoreTests
{
    // Modo null = Personalizado. Os argumentos são sempre passados explicitamente.
    private static ModeState Estado(PowerMode? modo, uint turbo = 1, uint limite = 100, bool segundo = false) =>
        new(modo, turbo, limite, segundo);

    // Uma "janela" da interface: conta os avisos e guarda o último estado recebido.
    private sealed class Janela
    {
        public int Avisos;
        public ModeState? Ultimo;

        public void Ao(ModeState s)
        {
            Avisos++;
            Ultimo = s;
        }
    }

    [Fact]
    public void Estado_comeca_nulo_e_o_primeiro_Set_devolve_true_e_dispara_uma_vez()
    {
        var store = new ModeStore();
        Assert.Null(store.State);

        var recebidos = new List<ModeState>();
        store.Changed += recebidos.Add;

        var estado = Estado(PowerService.ModeByName("Equilibrado"));
        Assert.True(store.Set(estado));
        Assert.Equal(new[] { estado }, recebidos);
        Assert.Equal<ModeState?>(estado, store.State);
    }

    [Fact]
    public void Set_com_estado_igual_devolve_false_e_nao_dispara_de_novo()
    {
        var store = new ModeStore();
        var disparos = 0;
        store.Changed += _ => disparos++;

        store.Set(Estado(PowerService.ModeByName("Equilibrado")));
        Assert.False(store.Set(Estado(PowerService.ModeByName("Equilibrado"))));
        Assert.Equal(1, disparos);
    }

    [Fact]
    public void Mudar_segundo_plano_modo_personalizado_turbo_ou_limite_dispara()
    {
        var store = new ModeStore();
        var disparos = 0;
        store.Changed += _ => disparos++;

        Assert.True(store.Set(Estado(PowerService.ModeByName("Frio"), 0, 50, false)));
        Assert.True(store.Set(Estado(PowerService.ModeByName("Frio"), 0, 50, true)));         // só o segundo plano
        Assert.True(store.Set(Estado(PowerService.ModeByName("Equilibrado"), 0, 50, true)));  // só o modo (Frio -> Equilibrado)
        Assert.True(store.Set(Estado(null, 0, 50, true)));                                    // modo vira Personalizado
        Assert.True(store.Set(Estado(null, 2, 50, true)));                                    // só o turbo
        Assert.True(store.Set(Estado(null, 2, 80, true)));                                    // só o limite
        Assert.Equal(6, disparos);
    }

    [Fact]
    public void Varios_assinantes_recebem_o_mesmo_estado_na_ordem_e_o_removido_deixa_de_receber()
    {
        var store = new ModeStore();
        var recebidos = new List<(string Quem, ModeState Estado)>();
        Action<ModeState> a = s => recebidos.Add(("A", s));
        Action<ModeState> b = s => recebidos.Add(("B", s));
        Action<ModeState> c = s => recebidos.Add(("C", s));
        store.Changed += a;
        store.Changed += b;
        store.Changed += c;

        var primeiro = Estado(PowerService.ModeByName("Frio"));
        store.Set(primeiro);
        Assert.Equal(new[] { ("A", primeiro), ("B", primeiro), ("C", primeiro) }, recebidos);

        recebidos.Clear();
        store.Changed -= b;
        var segundo = Estado(PowerService.ModeByName("Alto"), 2);
        store.Set(segundo);
        Assert.Equal(new[] { ("A", segundo), ("C", segundo) }, recebidos);
    }

    [Fact]
    public void Um_Set_atualiza_as_quatro_janelas_com_o_mesmo_estado()
    {
        // Bandeja, pílula, painel rápido e painel completo: todas assinam o mesmo ModeStore.
        var store = new ModeStore();
        var bandeja = new Janela();
        var pilula = new Janela();
        var rapido = new Janela();
        var completo = new Janela();
        store.Changed += bandeja.Ao;
        store.Changed += pilula.Ao;
        store.Changed += rapido.Ao;
        store.Changed += completo.Ao;

        var estado = Estado(PowerService.ModeByName("Máximo"), 4, 100, true);
        store.Set(estado);

        foreach (var janela in new[] { bandeja, pilula, rapido, completo })
        {
            Assert.Equal(1, janela.Avisos);
            Assert.Equal<ModeState?>(estado, janela.Ultimo);
        }
    }
}

public class AutoModeTests
{
    private static readonly AutoRules Regras = new(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado",
        Programs: [new("ffmpeg", "Frio"), new("HandBrake.exe", "Máximo")]);

    private static string? Nome(PowerMode? m) => m?.Name;

    [Theory]
    [InlineData(false, false, new string[0], "Economia")]
    [InlineData(true, false, new string[0], "Equilibrado")]
    [InlineData(true, false, new[] { "explorer", "ffmpeg" }, "Frio")]
    [InlineData(false, false, new[] { "FFMPEG" }, "Frio")] // nome sem diferença de maiúsculas
    [InlineData(true, false, new[] { "handbrake" }, "Máximo")] // ".exe" na regra é ignorado
    [InlineData(true, false, new[] { "handbrake", "ffmpeg" }, "Frio")] // vale o primeiro da lista de regras
    [InlineData(true, true, new[] { "handbrake" }, "Frio")] // temperatura alta vence o programa
    public void Target_segue_a_prioridade(bool tomada, bool quente, string[] abertos, string esperado)
    {
        Assert.Equal(esperado, Nome(AutoMode.Target(Regras, tomada, quente, AutoMode.NormalizeSet(abertos))));
    }

    [Fact]
    public void Regra_sem_modo_ou_com_modo_desconhecido_nao_vale()
    {
        var regras = Regras with { OnBattery = null, Programs = [new("ffmpeg", "Turbo"), new("x", "Alto")] };
        Assert.Null(AutoMode.Target(regras, onAc: false, hot: false, AutoMode.NormalizeSet(["ffmpeg"])));
        Assert.Equal("Alto", Nome(AutoMode.Target(regras, false, false, AutoMode.NormalizeSet(["ffmpeg", "x.exe"]))));
    }

    [Fact]
    public void Regras_vazias_nao_pedem_nada()
    {
        var vazias = new AutoRules(Enabled: true, OnBattery: null, OnAc: null);
        var comFfmpeg = AutoMode.NormalizeSet(["ffmpeg"]);
        Assert.Null(AutoMode.Target(vazias, true, false, comFfmpeg));
        Assert.Null(new AutoMode().Decide(vazias, true, false, comFfmpeg));
    }

    [Fact]
    public void So_pede_troca_quando_o_modo_desejado_muda()
    {
        var auto = new AutoMode();
        var comFfmpeg = AutoMode.NormalizeSet(["ffmpeg"]);
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)); // nada mudou: não reaplica (troca manual continua valendo)
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, false, comFfmpeg)));
        Assert.Null(auto.Decide(Regras, false, false, comFfmpeg)); // tirou da tomada, mas o programa ainda manda: Frio de novo não
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Temperatura_alta_segura_o_frio_e_depois_volta()
    {
        var auto = new AutoMode();
        auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, true, AutoMode.EmptyProcessSet)));
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Desligado_nao_pede_nada_e_ao_religar_aplica_de_novo()
    {
        var auto = new AutoMode();
        Assert.Null(auto.Decide(null, true, false, AutoMode.EmptyProcessSet));
        Assert.Null(auto.Decide(Regras with { Enabled = false }, true, false, AutoMode.EmptyProcessSet));
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        auto.Decide(Regras with { Enabled = false }, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet))); // mesmo modo de antes, mas religou
    }

    [Fact]
    public void Editar_as_regras_aplica_se_o_modo_desejado_mudar()
    {
        var auto = new AutoMode();
        auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Alto", Nome(auto.Decide(Regras with { OnAc = "Alto" }, true, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Padrao_vem_desligado_com_as_regras_do_backlog()
    {
        var d = AutoRules.Default;
        Assert.False(d.Enabled);
        Assert.Equal("Economia", d.OnBattery);
        Assert.Equal("Equilibrado", d.OnAc);
        Assert.Equal(new ProgramRule("ffmpeg", "Frio"), Assert.Single(d.Programs!));
    }

    [Fact]
    public void NormalizeSet_normaliza_nomes_e_funciona_com_Target_e_Decide()
    {
        var casos = new (bool Tomada, bool Quente, string[] Abertos, string Esperado)[]
        {
            (false, false, [], "Economia"),
            (true, false, [], "Equilibrado"),
            (true, false, ["explorer", "ffmpeg"], "Frio"),
            (false, false, [" FFMPEG.EXE "], "Frio"),
            (true, false, ["handbrake.exe"], "Máximo"),
            (true, false, ["handbrake", "ffmpeg"], "Frio"),
            (true, true, ["handbrake"], "Frio"),
        };

        foreach (var (tomada, quente, abertos, esperado) in casos)
        {
            var conjunto = abertos.Length == 0 ? AutoMode.EmptyProcessSet : AutoMode.NormalizeSet(abertos);
            Assert.Equal(esperado, Nome(AutoMode.Target(Regras, tomada, quente, conjunto)));
        }

        var auto = new AutoMode();
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet));
        var comFfmpeg = AutoMode.NormalizeSet(["  FFMPEG.EXE  "]);
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, false, comFfmpeg)));
        Assert.Null(auto.Decide(Regras, false, false, comFfmpeg));
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras with { Enabled = false }, false, false, AutoMode.EmptyProcessSet));
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
    }

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void Settings_antigo_carrega_sem_regras()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio", "AutoCool": true }""");
        Assert.Null(new SettingsStore(path).Load().Auto);
    }

    [Fact]
    public void Regras_vao_e_voltam_do_settings()
    {
        var store = new SettingsStore(TempFile());
        store.Save(new Settings(Auto: Regras));
        var lido = store.Load().Auto!;
        Assert.True(lido.Enabled);
        Assert.Equal("Equilibrado", lido.OnAc);
        Assert.Equal(Regras.Programs, lido.Programs);
    }

    [Fact]
    public void Regras_com_campos_faltando_ganham_o_padrao()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Auto": { "Enabled": true } }""");
        var lido = new SettingsStore(path).Load().Auto!;
        Assert.Equal(("Economia", "Equilibrado"), (lido.OnBattery, lido.OnAc));
        Assert.Null(lido.Programs);
    }

    [Fact]
    public void Alerta_fica_ativo_ate_esfriar_5_graus()
    {
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var alerta = new TempAlert(90, TimeSpan.FromSeconds(30));
        alerta.Check(95, t0);
        Assert.False(alerta.Active);
        alerta.Check(95, t0.AddSeconds(30));
        Assert.True(alerta.Active);
        alerta.Check(87, t0.AddSeconds(40));
        Assert.True(alerta.Active);
        alerta.Check(84, t0.AddSeconds(50));
        Assert.False(alerta.Active);
    }

    [Fact]
    public void Reset_limpa_Wanted_uma_vez_e_permite_reaplicar_ao_religar()
    {
        var auto = new AutoMode();
        Assert.False(auto.Reset());
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Equal("Equilibrado", Nome(auto.Wanted));

        Assert.True(auto.Reset());
        Assert.Null(auto.Wanted);
        Assert.False(auto.Reset()); // chamadas repetidas com AutoMode desligado não sinalizam mudança

        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
    }
}

public class ConsolidatedIntegrationTests
{
    [Fact]
    public void WmiSessions_ActiveError_por_SensorDemand_filtra_GpuMemory_e_Disk_separadamente()
    {
        var sessions = new SensorService.WmiSessions();
        sessions.GpuMemory.RecordComError();
        sessions.Disk.RecordManagementError(System.Management.ManagementStatus.Timedout);

        Assert.Null(sessions.ActiveError(SensorDemand.None));
        Assert.Null(sessions.ActiveError(SensorDemand.ActiveCadence));

        var diskOnly = sessions.ActiveError(SensorDemand.ActiveCadence | SensorDemand.Disk);
        Assert.NotNull(diskOnly);
        Assert.Contains("disco", diskOnly);
        Assert.DoesNotContain("memória da GPU", diskOnly);

        var gpuMemOnly = sessions.ActiveError(SensorDemand.ActiveCadence | SensorDemand.GpuMemory);
        Assert.NotNull(gpuMemOnly);
        Assert.Contains("memória da GPU", gpuMemOnly);
        Assert.DoesNotContain("disco", gpuMemOnly);

        var all = sessions.ActiveError(SensorDemand.All);
        Assert.NotNull(all);
        Assert.Contains("memória da GPU", all);
        Assert.Contains("disco", all);
    }

    [Fact]
    public void SensorService_com_demanda_e_cancelamento_respeita_NvidiaTemp_e_encerra_ao_cancelar()
    {
        int nvmlReads = 0;
        using var readStarted = new ManualResetEventSlim(false);
        using var tokenCanceled = new ManualResetEventSlim(false);
        var nvml = new CountingNvmlApi(() => { Interlocked.Increment(ref nvmlReads); return 61; });
        var nvidia = new NvidiaSensor(() => nvml);

        var service = new SensorService(
            readSnapshot: (demand, ct) =>
            {
                if (demand.HasFlag(SensorDemand.NvidiaTemp))
                {
                    readStarted.Set();
                    ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
                    if (ct.IsCancellationRequested)
                    {
                        tokenCanceled.Set();
                        ct.ThrowIfCancellationRequested();
                    }
                }
                return new Snapshot(10, 2.0, 100, 5, 5, 0, 0, 4, 16, 0, 0, 0, 100, [50]);
            },
            nvidia: nvidia,
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence | SensorDemand.Disk);

        // Sem NvidiaTemp, NVML não é lida.
        Assert.True(SpinWait.SpinUntil(() => service.Latest is not null, TimeSpan.FromSeconds(10)));
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
        Assert.Null(service.Latest!.GpuTemp);

        // Ao ativar NvidiaTemp, a thread acorda e recebe o CancellationToken que é cancelado em Dispose().
        service.SetDemand(SensorDemand.All);
        Assert.True(readStarted.Wait(TimeSpan.FromSeconds(10)));

        service.Dispose();
        Assert.True(tokenCanceled.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
    }

    [Fact]
    public void TrayApp_PrepareTrayText_com_Snapshot_combina_leituras_anulaveis_erro_WMI_e_deduplicacao()
    {
        string? shownStatus = null;
        string? shownTip = null;
        var missing = new Snapshot(15, 2.1, 100, 8, 8, 0, 0, 0, 0, 0, 0, 0, 0, []);

        var first = TrayApp.PrepareTrayText(missing, "Equilibrado", "Erro WMI simulado", ref shownStatus, ref shownTip);
        Assert.True(first.StatusChanged);
        Assert.True(first.TipChanged);
        Assert.Contains("--", first.Summary);
        Assert.Contains("Erro WMI", first.Summary);
        Assert.Contains("Aviso: erro nos sensores", first.Tip);

        var same = TrayApp.PrepareTrayText(missing, "Equilibrado", "Erro WMI simulado", ref shownStatus, ref shownTip);
        Assert.False(same.StatusChanged);
        Assert.False(same.TipChanged);

        var recovered = TrayApp.PrepareTrayText(missing with { Temps = [58], RamUsed = 8e9, RamTotal = 16e9 }, "Equilibrado", null, ref shownStatus, ref shownTip);
        Assert.True(recovered.StatusChanged);
        Assert.True(recovered.TipChanged);
        Assert.DoesNotContain("Erro WMI", recovered.Summary);
        Assert.Contains("58 °C", recovered.Summary);
        Assert.Contains("RAM 50%", recovered.Summary);
    }

    [Fact]
    public void SensorService_SnapshotUpdated_respeita_SensorDemand_sem_ler_NVML_quando_desligado()
    {
        int nvmlReads = 0;
        var nvml = new CountingNvmlApi(() => { Interlocked.Increment(ref nvmlReads); return 64; });
        var nvidia = new NvidiaSensor(() => nvml);
        using var firstEvent = new ManualResetEventSlim(false);
        Snapshot? received = null;

        using var service = new SensorService(
            readSnapshot: (SensorDemand _, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return new Snapshot(12, 2.0, 100, 4, 4, 0, 0, 4e9, 16e9, 0, 0, 0, 100e9, [52]);
            },
            nvidia: nvidia,
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence | SensorDemand.Disk,
            onSnapshot: snap =>
            {
                received = snap;
                firstEvent.Set();
            });

        Assert.True(firstEvent.Wait(TimeSpan.FromSeconds(10)));
        Assert.NotNull(received);
        Assert.Null(received!.GpuTemp);
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
    }

    [Fact]
    public void MainForm_GraphAccessible_calcula_resumo_sob_demanda_sem_formatar_no_Render()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        Assert.Equal(0, form.TotalGraphSummaryFormats);

        form.Push(new Snapshot(35, 2.8, 100, 10, 10, 0, 1e9, 12e9, 32e9, 15, 1e6, 2e6, 300e9, [61, 59]));
        form.Push(new Snapshot(48, 3.1, 105, 18, 18, 0, 2e9, 14e9, 32e9, 22, 1e6, 2e6, 300e9, [67, 64]));
        Assert.Equal(0, form.TotalGraphSummaryFormats);

        string? name = form.TempGraph.AccessibilityObject.Name;
        Assert.Equal(1, form.TotalGraphSummaryFormats);
        Assert.Contains("Gráfico de Temperatura", name);
        Assert.Contains("atual 67 °C", name);

        string? desc = form.TempGraph.AccessibilityObject.Description;
        Assert.Equal(2, form.TotalGraphSummaryFormats);
        Assert.Contains("mínimo 61 °C", desc);
        Assert.Contains("máximo 67 °C", desc);

        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.SetDayMode(true);
        form.ApplyDay([new(now.AddMinutes(-5), 52, 20, 10, 40), new(now, 71, 55, 12, 45)], now);
        Assert.Equal(2, form.TotalGraphSummaryFormats);

        string? dayVal = form.TempGraph.AccessibilityObject.Value;
        Assert.Equal(3, form.TotalGraphSummaryFormats);
        Assert.Contains("últimas 24 horas", dayVal);
        Assert.Contains("mínimo 52 °C", dayVal);
        Assert.Contains("máximo 71 °C", dayVal);
    }

    [Fact]
    public void MainForm_UpdateStatusBar_so_atualiza_tooltip_quando_mensagem_de_erro_muda()
    {
        string? applied = null;
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, null));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, "Falha WMI"));
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, "Falha WMI"));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, "Timeout WMI"));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, null));
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, null));

        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        form.Push(new Snapshot(30, 2.5, 100, 10, 10, 0, 1e9, 10e9, 32e9, 5, 0, 0, 300e9, [55]));
        form.Push(new Snapshot(32, 2.6, 100, 12, 12, 0, 1e9, 10e9, 32e9, 6, 0, 0, 300e9, [56]));
        Assert.Equal(0, form.StatusToolTipUpdateCount);

        form.SetSensorError("Falha WMI");
        Assert.Equal(1, form.StatusToolTipUpdateCount);
        Assert.Equal("Falha WMI", form.StatusToolTip);

        form.Push(new Snapshot(34, 2.7, 100, 14, 14, 0, 1e9, 10e9, 32e9, 7, 0, 0, 300e9, [57]));
        form.SetSensorError("Falha WMI");
        Assert.Equal(1, form.StatusToolTipUpdateCount);

        form.SetSensorError("Outro erro WMI");
        Assert.Equal(2, form.StatusToolTipUpdateCount);
        Assert.Equal("Outro erro WMI", form.StatusToolTip);

        form.SetSensorError(null);
        Assert.Equal(3, form.StatusToolTipUpdateCount);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));

        form.Push(new Snapshot(36, 2.8, 100, 15, 15, 0, 1e9, 10e9, 32e9, 8, 0, 0, 300e9, [58]));
        Assert.Equal(3, form.StatusToolTipUpdateCount);
    }

    [Fact]
    public void MainForm_DecimateDaySegment_preserva_picos_min_max_e_limita_vertices_a_duas_vezes_a_largura()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        var from = now.AddHours(-24);
        const float width = 300f;
        const float height = 100f;
        const double min = 30, max = 100;

        static float ExpectedY(double v) => (float)(height - 1 - Math.Clamp((v - min) / (max - min), 0, 1) * (height - 3));

        // 1.440 pontos (1 por minuto) com picos globais e picos locais na mesma coluna de pixel.
        var segment = new List<(DateTime Time, double Value)>(1440);
        for (int m = 0; m < 1440; m++)
        {
            double v = 55 + 10 * Math.Sin(m / 30.0);
            if (m == 200) v = 31; // mínimo global
            if (m == 201) v = 99; // máximo global na mesma coluna de pixel (~col 41)
            if (m == 720) v = 95; // pico local antes do vale
            if (m == 722) v = 35; // vale local depois do pico na mesma coluna (~col 150)
            segment.Add((from.AddMinutes(m), v));
        }

        var buckets = Array.Empty<MainForm.DayBucket>();
        var output = Array.Empty<PointF>();
        int count = MainForm.DecimateDaySegment(segment, from, width, height, min, max, ref buckets, ref output);

        Assert.InRange(count, 2, (int)(2 * width));
        Assert.Equal(count, output.Length);

        float globalMaxY = ExpectedY(99);
        float globalMinY = ExpectedY(31);
        Assert.Contains(output, p => Math.Abs(p.Y - globalMaxY) < 0.01f);
        Assert.Contains(output, p => Math.Abs(p.Y - globalMinY) < 0.01f);

        // Verifica preservação do pico/vale por coluna e ordem cronológica (min antes de max em col 41; max antes de min em col 150).
        int idxGlobalMin = Array.FindIndex(output, p => Math.Abs(p.Y - globalMinY) < 0.01f);
        int idxGlobalMax = Array.FindIndex(output, p => Math.Abs(p.Y - globalMaxY) < 0.01f);
        Assert.True(idxGlobalMin < idxGlobalMax);

        float localPeakY = ExpectedY(95);
        float localTroughY = ExpectedY(35);
        int idxLocalPeak = Array.FindIndex(output, p => Math.Abs(p.Y - localPeakY) < 0.01f);
        int idxLocalTrough = Array.FindIndex(output, p => Math.Abs(p.Y - localTroughY) < 0.01f);
        Assert.True(idxLocalPeak >= 0 && idxLocalTrough >= 0 && idxLocalPeak < idxLocalTrough);

        // Segmento de 1 ponto permanece com 1 ponto.
        int singleCount = MainForm.DecimateDaySegment([(now, 60)], from, width, height, min, max, ref buckets, ref output);
        Assert.Equal(1, singleCount);
        Assert.Single(output);
    }

    [Fact]
    public void MainForm_buffers_do_grafico_ao_vivo_e_24h_reutilizam_arrays_sem_alocar_em_regime_estavel()
    {
        var history = Enumerable.Range(0, 60).Select(i => 40.0 + i * 0.5).ToList();
        var liveLine = new PointF[history.Count];
        var livePoly = new PointF[history.Count + 2];

        // Aquecimento
        MainForm.FillLiveBuffers(history, 300f, 100f, 30, 100, liveLine, livePoly);

        long liveBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
            MainForm.FillLiveBuffers(history, 300f, 100f, 30, 100, liveLine, livePoly);
        long liveAllocated = GC.GetAllocatedBytesForCurrentThread() - liveBefore;
        Assert.Equal(0, liveAllocated);

        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        var from = now.AddHours(-24);
        var daySeg = Enumerable.Range(0, 1440).Select(m => (from.AddMinutes(m), 50.0 + (m % 20))).ToList();
        var buckets = Array.Empty<MainForm.DayBucket>();
        var dayOut = Array.Empty<PointF>();

        // Aquecimento
        int count = MainForm.DecimateDaySegment(daySeg, from, 300f, 100f, 30, 100, ref buckets, ref dayOut);
        Assert.True(count > 0 && count <= 600);

        long dayBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
            MainForm.DecimateDaySegment(daySeg, from, 300f, 100f, 30, 100, ref buckets, ref dayOut);
        long dayAllocated = GC.GetAllocatedBytesForCurrentThread() - dayBefore;
        Assert.Equal(0, dayAllocated);
    }

    [Fact]
    public void TrayApp_PlanTickDispatch_pula_pill_e_flyout_sem_mudanca_e_sincroniza_pill_ao_ficar_visivel()
    {
        static Snapshot Snap(double temp) =>
            new(25, 2.5, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [temp]);

        Snapshot? lastPushed = null;
        Snapshot? lastPill = null;
        string? lastError = null;

        // Sem snapshot e sem erro: nada dispara.
        var empty = TrayApp.PlanTickDispatch(null, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, empty);

        // Sem snapshot, erro novo: atualiza ícone e erro do flyout uma única vez.
        var firstErr = TrayApp.PlanTickDispatch(null, "WMI falhou", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(firstErr.UpdateIcon);
        Assert.True(firstErr.UpdateFlyoutError);
        var sameErr = TrayApp.PlanTickDispatch(null, "WMI falhou", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, sameErr);

        // Snapshot novo com pílula visível: atualiza painel, pílula e flyout.
        var s1 = Snap(60);
        var d1 = TrayApp.PlanTickDispatch(s1, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(d1.UpdateIcon);
        Assert.True(d1.PushPanel);
        Assert.True(d1.PushPill);
        Assert.True(d1.UpdateFlyout);

        // Mesmo snapshot e mesmo erro: pula painel, pílula e flyout.
        var dSame = TrayApp.PlanTickDispatch(s1, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, dSame);

        // Mesmo snapshot mas erro mudou: atualiza ícone e flyout, mantendo painel e pílula parados.
        var dErrChange = TrayApp.PlanTickDispatch(s1, "Erro novo", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(dErrChange.UpdateIcon);
        Assert.False(dErrChange.PushPanel);
        Assert.False(dErrChange.PushPill);
        Assert.True(dErrChange.UpdateFlyout);

        // Snapshot novo com pílula oculta: pula a pílula.
        var s2 = Snap(68);
        var dHidden = TrayApp.PlanTickDispatch(s2, null, pillVisible: false, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(dHidden.PushPanel);
        Assert.False(dHidden.PushPill);
        Assert.True(dHidden.UpdateFlyout);

        // Pílula volta a ficar visível com o mesmo snapshot s2: sincroniza a pílula imediatamente sem repetir painel nem flyout.
        var dShown = TrayApp.PlanTickDispatch(s2, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.False(dShown.UpdateIcon);
        Assert.False(dShown.PushPanel);
        Assert.True(dShown.PushPill);
        Assert.False(dShown.UpdateFlyout);

        // Tick seguinte com s2 ainda igual e pílula já sincronizada: nada dispara.
        var dAfterShown = TrayApp.PlanTickDispatch(s2, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, dAfterShown);
    }

    [Fact]
    public void PillFlyout_NeedsRefresh_so_dispara_quando_dados_ou_estado_mudam()
    {
        var s1 = new Snapshot(20, 2.4, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [58]);
        var s2 = new Snapshot(22, 2.4, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [59]);
        var top1 = TopApps.Empty;
        var top2 = new TopApps([new("chrome", 12, 500_000_000, 0)], [], []);
        var frio = PowerService.ModeByName("Frio");
        var alto = PowerService.ModeByName("Alto");

        Assert.True(PillFlyout.NeedsRefresh(false, s1, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.False(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s2, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, "WMI", null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top2, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, alto, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, true, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, false, false, true, false));
    }

    private sealed class CountingNvmlApi(Func<uint> readTemp) : INvmlApi
    {
        private int _disposeCalls;
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);
        public int Init() => 0;
        public int DeviceCount(out uint count) { count = 1; return 0; }
        public int Temperature(uint index, out uint celsius) { celsius = readTemp(); return 0; }
        public void Dispose() => Interlocked.Increment(ref _disposeCalls);
    }
}

public class QuickPanelModesMonitorUiStateTests
{
    private static void PaintToBitmap(Control control)
    {
        int w = Math.Max(160, control.ClientSize.Width);
        int h = Math.Max(80, control.ClientSize.Height);
        using var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        var paint = typeof(Control).GetMethod("OnPaint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        paint.Invoke(control, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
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
    public void MainForm_RescaleDpi_escala_limitLabel_para_caber_100_por_cento_em_150_e_200_dpi()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        var baseSize = form.LimitLabelSize;

        form.RescaleDpi(96, 144);
        Assert.True(form.LimitLabelSize.Width >= 72, $"Largura em 144 DPI insuficiente: {form.LimitLabelSize.Width}");
        Assert.True(form.LimitLabelSize.Height >= 35, $"Altura em 144 DPI insuficiente: {form.LimitLabelSize.Height}");

        form.RescaleDpi(96, 192);
        using var font200 = Theme.DpiFontSet.RescaleFont(form.LimitLabelFont, 2f);
        var measured200 = TextRenderer.MeasureText("100%", font200);
        Assert.True(form.LimitLabelSize.Width >= 96, $"Largura em 192 DPI insuficiente: {form.LimitLabelSize.Width}");
        Assert.True(form.LimitLabelSize.Height >= 46, $"Altura em 192 DPI insuficiente: {form.LimitLabelSize.Height}");
        Assert.True(form.LimitLabelSize.Width >= measured200.Width, $"100% cortado em 200% DPI: {form.LimitLabelSize.Width} < {measured200.Width}");
        Assert.True(form.LimitLabelSize.Height >= measured200.Height, $"Altura cortada em 200% DPI: {form.LimitLabelSize.Height} < {measured200.Height}");
        Assert.True(form.LimitLabelSize.Width > baseSize.Width);
    }

    [Fact]
    public void MainForm_ShowPowerError_mostra_aviso_limpa_destaques_e_desabilita_Aplicar_ate_selecao_valida()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        var frio = PowerService.ModeByName("Frio")!;

        // Antes de qualquer leitura, TurboCombo não tem seleção e Aplicar fica desabilitado.
        Assert.Equal(-1, form.TurboCombo.SelectedIndex);
        Assert.False(form.ApplyButton.Enabled);

        // Em erro inicial: aviso em âmbar, nenhum modo destacado e Aplicar desabilitado.
        form.ShowPowerError("Acesso negado ao plano ativo\ndetalhe interno");
        Assert.Equal(Theme.TempWarm, form.CurrentPowerColor);
        Assert.Contains("Aviso:", form.CurrentPowerText);
        Assert.Contains("Acesso negado ao plano ativo", form.CurrentPowerText);
        Assert.DoesNotContain("detalhe interno", form.CurrentPowerText);
        Assert.False(form.ApplyButton.Enabled);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(Theme.Raised, btn.BackColor);
        }

        // Selecionar manualmente um item válido no ComboBox reabilita Aplicar.
        form.TurboCombo.SelectedIndex = 0;
        Assert.True(form.ApplyButton.Enabled);

        // ShowPower restaura cor normal, destaca o modo e mantém Aplicar habilitado.
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true);
        Assert.Equal(Theme.Fg, form.CurrentPowerColor);
        Assert.Contains("Ativo agora:", form.CurrentPowerText);
        Assert.True(form.ApplyButton.Enabled);
        Assert.Equal(Theme.Accent, Descendants<Button>(form).Single(b => b.Text == frio.Name).BackColor);

        // Novo erro após modo destacado limpa destaques de presets e volta para âmbar.
        form.ShowPowerError("Falha temporária");
        Assert.Equal(Theme.TempWarm, form.CurrentPowerColor);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Theme.Raised, Descendants<Button>(form).Single(b => b.Text == m.Name).BackColor);

        // Recuperação via ShowPower com syncControls: false restaura cor normal.
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false);
        Assert.Equal(Theme.Fg, form.CurrentPowerColor);
        Assert.True(form.ApplyButton.Enabled);
    }

    [Fact]
    public void TrayApp_RefreshPowerStateCore_propaga_excecao_para_onError_e_recupera_no_sucesso()
    {
        string? capturedError = null;
        PowerService.PowerState? capturedState = null;

        bool failed = TrayApp.RefreshPowerStateCore(
            readPower: () => throw new InvalidOperationException("Falha no PowerReadACValueIndex"),
            onSuccess: s => capturedState = s,
            onError: err => capturedError = err);

        Assert.False(failed);
        Assert.Null(capturedState);
        Assert.Equal("Falha no PowerReadACValueIndex", capturedError);

        var expected = new PowerService.PowerState(PowerService.ModeByName("Frio"), 0, 100, 75, 5);
        bool ok = TrayApp.RefreshPowerStateCore(
            readPower: () => expected,
            onSuccess: s => capturedState = s,
            onError: _ => Assert.Fail("Não deveria chamar onError em leitura válida"));

        Assert.True(ok);
        Assert.Equal(expected, capturedState);
    }

    [Fact]
    public void MainForm_NoSystemBattery_nao_grava_zero_exibe_Sem_bateria_e_nao_anuncia_zero_por_cento()
    {
        var semBateria = new MainForm.BatteryReading(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => [], readBattery: () => semBateria);
        form.Show();

        var s1 = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e6, 2e6, 400e9, [55]);
        var s2 = s1 with { CpuUse = 30, Temps = [56] };
        form.Push(s1);
        form.Push(s2);

        Assert.Equal(0, form.BatteryHistoryCount);
        Assert.Equal(2, form.MinCardHistoryCount);
        Assert.Equal("--", form.BatteryValueText);
        Assert.Equal("Sem bateria", form.BatteryDetailText);
        Assert.Equal("Sem bateria", form.BatteryLiveEmptyText);

        string summary = form.BatteryGraph.AccessibilityObject.Name ?? "";
        Assert.Contains("Sem bateria", summary);
        Assert.DoesNotContain("0%", summary);

        PaintToBitmap(form.BatteryGraph);
    }

    [Fact]
    public void MainForm_FormatGraphSummary_anuncia_motivo_quando_nao_ha_leituras_ao_vivo()
    {
        Assert.Equal("Bateria, último minuto: Sem bateria",
            MainForm.FormatGraphSummary("Bateria", "%", [], null, "Sem bateria"));
        Assert.Equal("Temperatura, último minuto: Sensor indisponível",
            MainForm.FormatGraphSummary("Temperatura", " °C", [], null, "Sensor indisponível"));
        Assert.Equal("Temperatura, último minuto: aguardando leituras",
            MainForm.FormatGraphSummary("Temperatura", " °C", [], null));
        Assert.Contains("atual 58 °C",
            MainForm.FormatGraphSummary("Temperatura", " °C", [50, 58], null, "Sensor indisponível"));
    }

    [Fact]
    public void MainForm_grafico_ao_vivo_com_menos_de_duas_leituras_exibe_estado_vazio_e_repinta_sem_erro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        // 0 leituras: texto padrão de espera.
        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal("Aguardando leituras...", form.TempLiveEmptyText);
        PaintToBitmap(form.TempGraph);

        // Sensor de temperatura ausente: texto específico do motivo.
        var semTemp = new Snapshot(20, 2.4, 95, 5, 5, 0, 1e9, 8e9, 16e9, 3, 1e5, 2e5, 200e9, []);
        form.Push(semTemp);
        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal("Sensor indisponível", form.TempLiveEmptyText);
        Assert.Contains("Sensor indisponível", form.TempGraph.AccessibilityObject.Name);
        PaintToBitmap(form.TempGraph);

        // 1 leitura válida: ainda < 2 pontos, volta para texto de espera.
        form.Push(semTemp with { Temps = [52] });
        Assert.Equal(1, form.TempHistoryCount);
        Assert.Equal("Aguardando leituras...", form.TempLiveEmptyText);
        PaintToBitmap(form.TempGraph);
    }
}

public class RefreshRateTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    private static void SendCmdKey(Form form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [Fact]
    public void DevModeW_tem_tamanho_exato_da_Win32()
    {
        Assert.Equal(220, System.Runtime.InteropServices.Marshal.SizeOf<DisplayService.DevModeW>());
    }

    [Fact]
    public void SelectRates_calcula_baixa_60_Hz_e_alta_maxima()
    {
        var info = DisplayService.SelectRates(120, [48, 60, 120, 60]);
        Assert.NotNull(info);
        Assert.Equal(120, info.Value.CurrentHz);
        Assert.Equal(60, info.Value.LowHz);
        Assert.Equal(120, info.Value.HighHz);
        Assert.True(info.Value.CanToggle);
        Assert.Equal(60, info.Value.ToggleTarget);
        Assert.Equal([48, 60, 120], info.Value.SupportedRates);

        var em60 = info.Value with { CurrentHz = 60 };
        Assert.Equal(120, em60.ToggleTarget);

        var em90 = DisplayService.SelectRates(90, [60, 90, 144])!.Value;
        Assert.Equal(60, em90.LowHz);
        Assert.Equal(144, em90.HighHz);
        Assert.Equal(60, em90.ToggleTarget);
    }

    [Fact]
    public void SelectRates_escolhe_menor_taxa_acima_de_60_quando_60_nao_existe()
    {
        var info = DisplayService.SelectRates(144, [50, 75, 144]);
        Assert.NotNull(info);
        Assert.Equal(75, info.Value.LowHz);
        Assert.Equal(144, info.Value.HighHz);
        Assert.True(info.Value.CanToggle);
    }

    [Fact]
    public void SelectRates_detecta_monitor_de_taxa_unica_e_ignora_valores_invalidos()
    {
        var unico = DisplayService.SelectRates(60, [60]);
        Assert.NotNull(unico);
        Assert.Equal(60, unico.Value.LowHz);
        Assert.Equal(60, unico.Value.HighHz);
        Assert.False(unico.Value.CanToggle);

        var semAlta = DisplayService.SelectRates(60, [48, 60]);
        Assert.NotNull(semAlta);
        Assert.Equal(60, semAlta.Value.LowHz);
        Assert.Equal(60, semAlta.Value.HighHz);
        Assert.False(semAlta.Value.CanToggle);

        Assert.Null(DisplayService.SelectRates(0, [0, 1]));
    }

    [Fact]
    public void ApplyRefreshRateCore_evita_troca_redundante_e_valida_com_CDS_TEST()
    {
        int testCalls = 0, applyCalls = 0;

        // Já está na taxa alvo: não chama CDS_TEST nem ChangeDisplaySettings.
        var noOp = DisplayService.ApplyRefreshRateCore(
            60,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.True(noOp.Succeeded);
        Assert.False(noOp.Changed);
        Assert.Equal(60, noOp.AppliedHz);
        Assert.Equal(0, testCalls);
        Assert.Equal(0, applyCalls);

        // Falha no CDS_TEST: não chama applyMode e devolve erro não bloqueante.
        var badTest = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_BADMODE; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.False(badTest.Succeeded);
        Assert.False(badTest.Changed);
        Assert.Equal(60, badTest.AppliedHz);
        Assert.Contains("modo não suportado", badTest.Error);
        Assert.Equal(1, testCalls);
        Assert.Equal(0, applyCalls);

        // Falha na aplicação após CDS_TEST passar.
        var badApply = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_FAILED; });
        Assert.False(badApply.Succeeded);
        Assert.False(badApply.Changed);
        Assert.Contains("recusou", badApply.Error);
        Assert.Equal(2, testCalls);
        Assert.Equal(1, applyCalls);

        // Sucesso completo.
        var ok = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.True(ok.Succeeded);
        Assert.True(ok.Changed);
        Assert.Equal(120, ok.AppliedHz);
        Assert.Null(ok.Error);
        Assert.Equal(3, testCalls);
        Assert.Equal(2, applyCalls);
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_deduplica_e_preserva_troca_manual_ate_mudar_energia()
    {
        var auto = new AutoMode();

        // Desligado não pede nada.
        Assert.Null(auto.DecideRefreshRate(enabled: false, onAc: true));
        Assert.Null(auto.WantedRefreshRate);

        // Ligou na tomada: pede High uma vez.
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));
        Assert.Equal(RefreshRateTarget.High, auto.WantedRefreshRate);

        // Ticks seguintes na tomada não revertem eventual troca manual para 60 Hz.
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true));
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true));

        // Tirou da tomada (bateria): pede Low uma vez.
        Assert.Equal(RefreshRateTarget.Low, auto.DecideRefreshRate(enabled: true, onAc: false));
        Assert.Equal(RefreshRateTarget.Low, auto.WantedRefreshRate);
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: false));

        // Voltou para a tomada: pede High novamente.
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));

        // Desligar e religar na mesma fonte reaplica o alvo.
        Assert.Null(auto.DecideRefreshRate(enabled: false, onAc: true));
        Assert.Null(auto.WantedRefreshRate);
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));

        // ResetRefreshRate limpa uma única vez.
        Assert.True(auto.ResetRefreshRate());
        Assert.Null(auto.WantedRefreshRate);
        Assert.False(auto.ResetRefreshRate());
    }

    [Fact]
    public void AutoMode_ResolveRefreshRate_ignora_painel_de_taxa_unica()
    {
        var multi = DisplayService.SelectRates(60, [60, 144]);
        var unico = DisplayService.SelectRates(60, [60]);

        Assert.Equal(60, AutoMode.ResolveRefreshRate(RefreshRateTarget.Low, multi));
        Assert.Equal(144, AutoMode.ResolveRefreshRate(RefreshRateTarget.High, multi));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRateTarget.High, unico));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRateTarget.Low, null));
    }

    [Fact]
    public void ShouldShowRefreshRateAuto_reflete_override_manual_e_monitor_unico()
    {
        var em120 = DisplayService.SelectRates(120, [60, 120]);
        var em60 = DisplayService.SelectRates(60, [60, 120]);
        var unico = DisplayService.SelectRates(60, [60]);

        Assert.True(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.High, em120));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.High, em60)); // override manual na tomada
        Assert.True(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.Low, em60));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(false, RefreshRateTarget.High, em120));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.Low, unico));
    }

    [Fact]
    public void SettingsStore_salva_e_carrega_AutoRefreshRate_com_retrocompatibilidade()
    {
        var path = TempFile();
        var store = new SettingsStore(path);
        store.Save(new Settings(AutoRefreshRate: true));
        Assert.True(store.Load().AutoRefreshRate);

        var legacyPath = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, """{ "Profile": "Frio" }""");
        Assert.False(new SettingsStore(legacyPath).Load().AutoRefreshRate);
    }

    [Fact]
    public void QuickPanel_botao_de_taxa_mostra_estado_navega_com_setas_e_desabilita_em_60_Hz_unico()
    {
        int cliques = 0;
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { }, toggleRefreshRate: () => cliques++);
        panel.Location = new Point(-3000, -3000);
        panel.Show();
        Application.DoEvents();

        // Painel de taxa única: botão desabilitado com rótulo claro e setas pulam sem prender foco.
        var unico = DisplayService.SelectRates(60, [60]);
        panel.SetRefreshRate(unico, autoActive: false);
        Assert.False(panel.RefreshRateButton.Enabled);
        Assert.Equal("Tela: 60 Hz (única)", panel.RefreshRateButton.Text);
        Assert.Contains("só suporta 60 Hz", panel.GetToolTip(panel.RefreshRateButton));

        // Painel multi-taxa: botão habilitado, mostra automático, dispara callback e recebe foco via setas.
        var multi = DisplayService.SelectRates(120, [60, 120]);
        panel.SetRefreshRate(multi, autoActive: true);
        Assert.True(panel.RefreshRateButton.Enabled);
        Assert.Equal("Tela: 120 Hz · automático", panel.RefreshRateButton.Text);
        panel.RefreshRateButton.PerformClick();
        Assert.Equal(1, cliques);

        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, false);
        panel.FocusActiveMode();
        SendCmdKey(panel, Keys.Right); // Eficiência
        SendCmdKey(panel, Keys.Down);  // Máximo
        SendCmdKey(panel, Keys.Down);  // Ferramentas
        SendCmdKey(panel, Keys.Down);  // Tela: 120 Hz · automático
        Assert.Same(panel.RefreshRateButton, panel.ActiveControl);
        SendCmdKey(panel, Keys.Down);  // Abrir painel completo
        Assert.Equal("Abrir painel completo", panel.ActiveControl?.Text);
        SendCmdKey(panel, Keys.Up);    // Tela: 120 Hz · automático
        Assert.Same(panel.RefreshRateButton, panel.ActiveControl);
    }

    [Fact]
    public void SettingsPage_AutoRefreshRate_sincroniza_e_mostra_status_do_monitor()
    {
        List<Settings> salvas = [];
        var atual = new Settings();
        SettingsPage? page = null;
        page = new SettingsPage(edit =>
        {
            atual = edit(atual);
            salvas.Add(atual);
            page!.Show(atual, startup: false);
            return null;
        }, _ => { });
        using var _ = page;
        page.Show(atual, startup: false);

        Assert.False(page.AutoRefreshRate.Checked);
        Assert.Empty(salvas);

        page.AutoRefreshRate.Checked = true;
        Assert.True(Assert.Single(salvas).AutoRefreshRate);

        page.ShowRefreshRate(DisplayService.SelectRates(60, [60]));
        Assert.Contains("só suporta 60 Hz", page.RefreshRateStatus.Text);

        page.ShowRefreshRate(DisplayService.SelectRates(120, [60, 120]));
        Assert.Contains("60 Hz na bateria", page.RefreshRateStatus.Text);
        Assert.Contains("120 Hz na tomada", page.RefreshRateStatus.Text);
    }
}

public class ModeToastFormTests
{
    private static void PaintToast(ModeToastForm toast)
    {
        int w = Math.Max(1, toast.Width);
        int h = Math.Max(1, toast.Height);
        using var bmp = new Bitmap(w, h);
        toast.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
    }

    [Fact]
    public void CreateParams_inclui_WS_EX_NOACTIVATE_e_WS_EX_TRANSPARENT()
    {
        using var toast = new ModeToastForm();
        int exStyle = toast.WindowCreateParams.ExStyle;
        Assert.Equal(ModeToastForm.WsExToolWindow, exStyle & ModeToastForm.WsExToolWindow);
        Assert.Equal(ModeToastForm.WsExNoActivate, exStyle & ModeToastForm.WsExNoActivate);
        Assert.Equal(ModeToastForm.WsExLayered, exStyle & ModeToastForm.WsExLayered);
        Assert.Equal(ModeToastForm.WsExTransparent, exStyle & ModeToastForm.WsExTransparent);
        Assert.True(toast.AllowTransparency);
        Assert.Equal(1.0, toast.Opacity);
        Assert.Equal(ModeToastForm.DefaultDurationMs, toast.DismissIntervalMs);
    }

    [Fact]
    public void ShowMode_atualiza_texto_reinicia_temporizador_e_repinta_sem_erro()
    {
        using var toast = new ModeToastForm();

        toast.ShowMode("Frio", isAuto: false);
        Assert.True(toast.Visible);
        Assert.Equal("Frio", toast.ModeName);
        Assert.False(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(1, toast.TimerRestartCount);
        PaintToast(toast);

        // Atualizações rápidas substituem o texto no lugar e reiniciam o temporizador.
        toast.ShowMode("Equilibrado", isAuto: true);
        Assert.True(toast.Visible);
        Assert.Equal("Equilibrado", toast.ModeName);
        Assert.True(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(2, toast.TimerRestartCount);
        PaintToast(toast);

        toast.ShowMode("Máximo", isAuto: false);
        Assert.True(toast.Visible);
        Assert.Equal("Máximo", toast.ModeName);
        Assert.False(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(3, toast.TimerRestartCount);
        PaintToast(toast);

        toast.TriggerDismissTick();
        Assert.False(toast.Visible);
        Assert.False(toast.IsDismissTimerRunning);
    }

    [Fact]
    public void ShowMode_apos_Dispose_ou_texto_vazio_e_no_op()
    {
        var toast = new ModeToastForm();
        toast.ShowMode("");
        toast.ShowMode("   ");
        Assert.False(toast.Visible);
        Assert.False(toast.IsDismissTimerRunning);
        Assert.Equal(0, toast.TimerRestartCount);

        toast.Dispose();
        toast.ShowMode("Alto", isAuto: true);
        toast.HideToast();
        toast.TriggerDismissTick();
    }
}

public class MetricThresholdTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0);

    [Theory]
    [InlineData(64.9, 80, "ok")]
    [InlineData(65.0, 80, "quente")]
    [InlineData(79.9, 80, "quente")]
    [InlineData(80.0, 80, "quente demais")]
    [InlineData(74.9, 90, "ok")]
    [InlineData(75.0, 90, "quente")]
    [InlineData(90.0, 90, "quente demais")]
    public void TempState_e_TempColor_respeitam_AlertCelsius_personalizado(double celsius, double alertCelsius, string expectedState)
    {
        Assert.Equal(expectedState, MainForm.TempState(celsius, alertCelsius));
        Color expectedColor = expectedState switch
        {
            "quente demais" => Theme.TempHot,
            "quente" => Theme.TempWarm,
            _ => Theme.TempOk,
        };
        Assert.Equal(expectedColor, TrayIconRenderer.TempColor(celsius, alertCelsius));
    }

    [Fact]
    public void ComputeTempThresholds_deriva_limiar_quente_a_15_graus_abaixo_do_alerta()
    {
        var custom = MainForm.ComputeTempThresholds(80);
        Assert.Equal(2, custom.Length);
        Assert.Equal((65, Theme.TempWarm, "65°"), custom[0]);
        Assert.Equal((80, Theme.TempHot, "80°"), custom[1]);
    }

    [Fact]
    public void TempAlert_limite_inferior_com_histerese_e_supressao_na_tomada()
    {
        var alert = new TempAlert(20, TimeSpan.FromSeconds(30), hysteresis: 5, direction: ThresholdDirection.Below);

        // Acima do limite não dispara.
        Assert.False(alert.Check(25, T0));
        Assert.False(alert.Active);

        // Na tomada (suppressed: true) não dispara mesmo abaixo do limite.
        Assert.False(alert.Check(15, T0.AddSeconds(10), suppressed: true));
        Assert.False(alert.Check(15, T0.AddSeconds(50), suppressed: true));
        Assert.False(alert.Active);

        // Fora da tomada abaixo do limite dispara após a duração.
        Assert.False(alert.Check(20, T0.AddSeconds(60)));
        Assert.False(alert.Check(18, T0.AddSeconds(89)));
        Assert.True(alert.Check(18, T0.AddSeconds(90)));
        Assert.True(alert.Active);

        // Subir pouco (<= 25) não rearma.
        Assert.False(alert.Check(24, T0.AddSeconds(100)));
        Assert.True(alert.Active);
        Assert.False(alert.Check(15, T0.AddSeconds(140)));

        // Carregar acima de limit + hysteresis (> 25) rearma mesmo na tomada.
        Assert.False(alert.Check(26, T0.AddSeconds(150), suppressed: true));
        Assert.False(alert.Active);

        // Fora da tomada novamente volta a disparar.
        Assert.False(alert.Check(19, T0.AddSeconds(160)));
        Assert.True(alert.Check(19, T0.AddSeconds(190)));
    }

    [Fact]
    public void TempAlert_ignora_leituras_nao_finitas_sem_disparar()
    {
        var upper = new TempAlert(85, TimeSpan.FromSeconds(10));
        Assert.False(upper.Check(double.NaN, T0));
        Assert.False(upper.Check(double.PositiveInfinity, T0.AddSeconds(20)));
        Assert.False(upper.Active);

        var lower = new TempAlert(20, TimeSpan.FromSeconds(10), hysteresis: 5, direction: ThresholdDirection.Below);
        Assert.False(lower.Check(double.NaN, T0));
        Assert.False(lower.Check(double.NegativeInfinity, T0.AddSeconds(20)));
        Assert.False(lower.Active);
    }

    [Fact]
    public void ComputeDemand_solicita_NvidiaTemp_e_Battery_quando_alertas_estao_habilitados()
    {
        var baseDemand = SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false);
        Assert.Equal(SensorDemand.None, baseDemand);

        var gpuDemand = SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false, gpuAlertEnabled: true);
        Assert.True(gpuDemand.HasFlag(SensorDemand.NvidiaTemp));
        Assert.False(gpuDemand.HasFlag(SensorDemand.Battery));

        var batDemand = SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false, batteryAlertEnabled: true);
        Assert.True(batDemand.HasFlag(SensorDemand.Battery));
        Assert.False(batDemand.HasFlag(SensorDemand.NvidiaTemp));
    }

    [Fact]
    public void MainForm_SetThresholds_aplica_cores_de_aviso_em_Temp_Gpu_Ram_e_Bateria()
    {
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            null,
            new ToolsPage(new([]), _ => { }),
            new SettingsPage(_ => null, _ => { }));
        form.Show();

        var snap = new Snapshot(
            CpuUse: 30, CpuGHz: 2.5, CpuPerf: 100,
            Gpu: 40, Gpu3D: 35, GpuVideo: 5, GpuMem: 2e9,
            RamUsed: 28e9, RamTotal: 32e9, // 87.5%
            DiskActive: 5, DiskRead: 1e6, DiskWrite: 1e6, CFree: 300e9,
            Temps: [78],
            GpuTemp: 82,
            Battery: new BatteryTelemetry(HasBattery: true, Percent: 18, Plugged: false, Charging: false, SecondsLeft: 1800));
        form.Push(snap);

        // Com limites padrão (CPU 90, demais desligados): Temp 78 é Warm, GPU/RAM/Bateria mantêm cor padrão.
        Assert.Equal(Theme.TempWarm, form.TempCardMeta.Color);
        Assert.Equal(Theme.Gpu, form.GpuCardMeta.Color);
        Assert.Equal(Theme.Ram, form.RamCardMeta.Color);
        Assert.Equal(Theme.Fg, form.BatteryCardMeta.Color);

        // Com limites personalizados, redesenha imediatamente todos os cartões violados.
        form.SetThresholds(new MetricThresholds(CpuAlertCelsius: 75, GpuAlertCelsius: 80, RamAlertPercent: 85, LowBatteryAlertPercent: 20));
        Assert.Equal(Theme.TempHot, form.TempCardMeta.Color);
        Assert.Equal(Theme.TempHot, form.GpuCardMeta.Color);
        Assert.Equal(Theme.TempHot, form.RamCardMeta.Color);
        Assert.Equal(Theme.TempHot, form.BatteryCardMeta.Color);

        // Na tomada, o aviso de bateria baixa é suprimido.
        form.Push(snap with { Battery = snap.Battery! with { Plugged = true, Charging = true } });
        Assert.Equal(Theme.Fg, form.BatteryCardMeta.Color);
    }
}
