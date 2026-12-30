using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class PillShapeTests
{
    private const float Ear = 12, Radius = 17;

    private static bool Inside(GraphicsPath path, float x, float y) => path.IsVisible(x, y);

    [Theory]
    [InlineData((int)DockEdges.Top)]
    [InlineData((int)DockEdges.Bottom)]
    [InlineData((int)DockEdges.Left)]
    [InlineData((int)DockEdges.Right)]
    public void Presa_a_borda_abre_curvas_do_lado_da_tela_e_arredonda_so_o_lado_de_dentro(int borda)
    {
        var edge = (DockEdges)borda;
        bool lying = edge is DockEdges.Top or DockEdges.Bottom;
        var window = lying ? new SizeF(224, 34) : new SizeF(34, 224);
        var body = PillShape.Body(window, lying, Ear);
        using var path = PillShape.Create(body, edge, Radius, Ear);

        // (u, v): u ao longo da borda a partir do corpo, v da borda para dentro da tela.
        PointF At(float u, float v) => edge switch
        {
            DockEdges.Top => new(body.Left + u, body.Top + v),
            DockEdges.Bottom => new(body.Left + u, body.Bottom - v),
            DockEdges.Left => new(body.Left + v, body.Top + u),
            _ => new(body.Right - v, body.Top + u),
        };
        bool Hit(float u, float v) { var p = At(u, v); return Inside(path, p.X, p.Y); }

        Assert.True(Hit(100, 17), "centro");
        Assert.True(Hit(2, 1), "canto junto à borda é cheio");
        Assert.True(Hit(-3, 1.5f), "a curva se estende além do corpo, rente à borda");
        Assert.True(Hit(203, 1.5f), "a curva da outra ponta também");
        Assert.False(Hit(-8, 8), "fora da curva é vazio");
        Assert.False(Hit(1, 33), "canto de dentro é arredondado");
        Assert.False(Hit(199, 33), "o outro canto de dentro também");

        var bounds = path.GetBounds();
        Assert.True(bounds.Left >= -0.1f && bounds.Top >= -0.1f && bounds.Right <= window.Width + 0.1f && bounds.Bottom <= window.Height + 0.1f,
            $"forma {bounds} fora da janela {window}");
    }

    [Fact]
    public void Solta_vira_capsula_e_tamanho_vazio_nao_lanca()
    {
        using var path = PillShape.Create(new RectangleF(12, 0, 200, 34), DockEdges.None, Radius, Ear);
        Assert.True(Inside(path, 112, 17));
        Assert.False(Inside(path, 13, 1));
        Assert.False(Inside(path, 13, 33));
        Assert.False(Inside(path, 5, 1));

        using var fina = PillShape.Create(new RectangleF(0, 0, 200, 20), DockEdges.None, Radius, Ear); // raio maior que a metade: no meio da animação
        Assert.True(Inside(fina, 3, 10), "as pontas da cápsula continuam cheias");

        using var vazio = PillShape.Create(RectangleF.Empty, DockEdges.Top, Radius, Ear);
        Assert.Equal(0, vazio.PointCount);
        using var minimo = PillShape.Create(new RectangleF(0, 0, 3, 3), DockEdges.Right, Radius, Ear);
        Assert.True(minimo.PointCount > 0);
    }

    [Fact]
    public void Lerp_e_curvas_de_animacao_comecam_e_terminam_exatos()
    {
        RectangleF a = new(10, 0, 100, 34), b = new(0, 0, 372, 300);
        Assert.Equal(a, PillShape.Lerp(a, b, Motion.Ease(0)));
        Assert.Equal(b, PillShape.Lerp(a, b, Motion.Ease(1)));
        Assert.Equal(1f, Motion.Ease(7));
        Assert.Equal(0f, Motion.Ease(-1));
        Assert.True(Motion.Ease(0.3) > 0.7f, "a maior parte do crescimento vem logo no começo");
        Assert.Equal(0f, Motion.Ramp(0.1, 0.2, 0.6));
        Assert.Equal(0.5f, Motion.Ramp(0.4, 0.2, 0.6), 3);
        Assert.Equal(1f, Motion.Ramp(0.9, 0.2, 0.6));
    }
}

public class PillDragAndCoverTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);
    private static readonly Size Vertical = new(48, 270), Horizontal = new(330, 34);

    [Theory]
    [InlineData(900, 30, Orientation.Horizontal, 735, 0)]        // perto do topo
    [InlineData(900, 1100, Orientation.Horizontal, 735, 1006)]   // cursor já em cima da barra de tarefas
    [InlineData(20, 500, Orientation.Vertical, 0, 365)]
    [InlineData(1900, 500, Orientation.Vertical, 1872, 365)]
    [InlineData(900, 500, Orientation.Horizontal, 735, 483)]     // solta no meio: horizontal, sob o cursor
    [InlineData(10, 5, Orientation.Horizontal, 0, 0)]            // canto: vale a borda mais próxima
    [InlineData(5, 10, Orientation.Vertical, 0, 0)]
    public void Arraste_gruda_na_borda_mais_proxima_do_cursor(int x, int y, Orientation o, int ex, int ey) =>
        Assert.Equal(new DockResult(new Point(ex, ey), o), PillDock.Drag(new Point(x, y), Vertical, Horizontal, Area, 56));

    [Fact]
    public void Borda_principal_segue_a_orientacao_inclusive_no_canto()
    {
        const DockEdges corner = DockEdges.Top | DockEdges.Right;
        Assert.Equal(DockEdges.Top, PillDock.MainEdge(corner, Orientation.Horizontal));
        Assert.Equal(DockEdges.Right, PillDock.MainEdge(corner, Orientation.Vertical));
        Assert.Equal(DockEdges.None, PillDock.MainEdge(DockEdges.Left, Orientation.Horizontal));
        Assert.Equal(DockEdges.None, PillDock.MainEdge(DockEdges.None, Orientation.Vertical));
    }

    [Theory]
    [InlineData((int)DockEdges.Top, 0, 0)]
    [InlineData((int)DockEdges.Top, 1590, 0)]
    [InlineData((int)DockEdges.Bottom, 800, 1006)]
    [InlineData((int)DockEdges.Left, 0, 0)]
    [InlineData((int)DockEdges.Right, 1872, 770)]
    [InlineData((int)DockEdges.None, 700, 480)]
    public void Detalhes_cobrem_a_pilula_na_mesma_borda_e_ficam_na_area(int borda, int x, int y)
    {
        var edge = (DockEdges)borda;
        var pill = new Rectangle(new Point(x, y), edge is DockEdges.Left or DockEdges.Right ? Vertical : Horizontal);
        var window = new Rectangle(FlyoutPlacement.Cover(pill, edge, new Size(372, 324), Area), new Size(372, 324));
        Assert.True(Area.Contains(window), $"{window} fora da área");
        Assert.True(window.Contains(pill), $"{window} não cobre {pill}");
        Assert.True(edge == DockEdges.None || PillDock.Edges(window, Area).HasFlag(edge), "descolou da borda");
    }

    [Fact]
    public void Janela_maior_que_a_area_fica_no_canto_sem_lancar() =>
        Assert.Equal(new Point(0, 0), FlyoutPlacement.Cover(new Rectangle(0, 400, 48, 270), DockEdges.Left, new Size(3000, 2000), Area));

    [Theory]
    [InlineData(1000, 1006)]  // salva pela versão anterior: 40 px de altura, rente à base
    [InlineData(600, 600)]    // solta no meio não se mexe
    [InlineData(0, 0)]        // topo
    public void Posicao_horizontal_salva_pela_versao_anterior_continua_encostada_na_base(int salva, int esperada)
    {
        var telas = new[] { (Key: "A", Area) };
        var posicoes = new Dictionary<string, PillPosition> { ["A"] = new(300, salva, true) };
        var (_, r) = PillDock.Resolve("A", posicoes, telas, "A", Vertical, Horizontal);
        Assert.Equal(new DockResult(new Point(300, esperada), Orientation.Horizontal), r);
    }
}

public class DetailModelTests
{
    private static Snapshot Snap(double temp = 54, BatteryTelemetry? battery = null) =>
        new(12, 2.1, 90, 3, 2, 0, 0, 9e9, 16e9, 8, 1e6, 2e6, 500e9, [temp, temp - 3]) { Battery = battery };

    [Fact]
    public void Junta_cabecalho_indicadores_e_estado()
    {
        var m = DetailModel.From(Snap(), PowerService.ModeByName("Frio"), background: true, "ligado (45 min restantes)");
        Assert.Equal("54°", m.Temp);
        Assert.Equal(Theme.TempOk, m.TempColor);
        Assert.Equal("Normal", m.Heat);
        Assert.Equal("Zona 1: 54° · Zona 2: 51°", m.Zones);
        Assert.Equal("Frio", m.Mode);
        Assert.Equal([PillMetric.Cpu, PillMetric.Gpu, PillMetric.Ram, PillMetric.Disk], m.Rows.Select(r => r.Metric));
        Assert.Equal([12, 3, 56, 8], m.Rows.Select(r => r.Percent!.Value));
        Assert.Contains(m.Infos, i => i is { Label: "2º plano", Value: "ligado (45 min restantes)" });
    }

    [Fact]
    public void Mantem_o_que_nao_aparecia_no_prototipo_bateria_gpu_nvidia_tampa_automatico_e_erro()
    {
        var battery = new BatteryTelemetry(HasBattery: true, Percent: 12, Plugged: false, Charging: false, SecondsLeft: 600);
        var m = DetailModel.From(Snap(94, battery) with { GpuTemp = 62 }, PowerService.ModeByName("Economia"), background: false, "", auto: true,
            sensorError: "WMI", clamshell: true, autoState: AutoModeState.Active, autoReason: "na bateria",
            thresholds: new MetricThresholds(90, LowBatteryAlertPercent: 20));
        Assert.Equal("Quente demais", m.Heat);
        Assert.Contains("62 °C", m.Rows.Single(r => r.Metric == PillMetric.Gpu).Extra);
        var bat = m.Rows.Single(r => r.Metric == PillMetric.Battery);
        Assert.Equal((12, Theme.TempHot, true), (bat.Percent!.Value, bat.Color, bat.Warning));
        Assert.Contains(m.Infos, i => i.Label == "Modo" && i.Value == "Economia · automático (na bateria)");
        Assert.Contains(m.Infos, i => i is { Label: "2º plano", Value: "desligado" });
        Assert.Contains(m.Infos, i => i.Label == "Tampa");
        Assert.Contains(m.Infos, i => i.Label == "Sensores" && i.Value.Contains("WMI"));
    }

    [Fact]
    public void Leitura_ausente_vira_travessao_sem_NaN()
    {
        var m = DetailModel.From(Snap() with { Temps = [], CpuUse = double.NaN, RamTotal = 0, GpuVideo = double.NaN }, null, false, "");
        Assert.Equal("–", m.Temp);
        Assert.Equal("Temperatura indisponível", m.Heat);
        Assert.Equal("Personalizado", m.Mode);
        Assert.Null(m.Rows[0].Percent);
        Assert.Null(m.Rows[2].Percent);
        Assert.EndsWith("GB", DetailModel.Usage(9e9, 16e9));
        Assert.Equal(1, DetailModel.Usage(9e9, 16e9).Split("GB").Length - 1);
        Assert.Contains("MB", DetailModel.Usage(500e6, 16e9)); // unidades diferentes: mostra as duas
        Assert.DoesNotContain("NaN", string.Join("|", m.Rows.Select(r => r.Extra)));
    }
}

public class PillMorphWindowTests
{
    private static readonly System.Reflection.BindingFlags NonPublic = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    private static void Invoke(Control control, string method, params object[] args) =>
        typeof(Control).GetMethod(method, NonPublic)!.Invoke(control, args);

    [Fact]
    public void Clique_nos_detalhes_vale_como_clique_na_pilula_e_fechar_descobre_a_pilula()
    {
        using var pill = new PillForm();
        pill.Show();
        using var flyout = new PillFlyout(pill);
        flyout.Update(new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]));
        int clicks = 0;
        pill.Clicked += () => clicks++;

        typeof(PillFlyout).GetMethod("ShowNow", NonPublic)!.Invoke(flyout, null);
        Assert.True(flyout.IsVisible);
        Assert.NotNull(flyout.OpenBody);
        Assert.True((bool)typeof(PillForm).GetProperty("SurfaceHidden", NonPublic)!.GetValue(pill)!);

        var form = (FlyoutForm)typeof(PillFlyout).GetField("_form", NonPublic)!.GetValue(flyout)!;
        Assert.True(form.Bounds.Contains(pill.ScreenBody));
        Invoke(form, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
        Invoke(form, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
        Assert.Equal(1, clicks);

        flyout.Hide();
        Assert.False(flyout.IsVisible);
        Assert.Null(flyout.OpenBody);
        Assert.False((bool)typeof(PillForm).GetProperty("SurfaceHidden", NonPublic)!.GetValue(pill)!);
    }

    [Theory]
    [InlineData((int)DockEdges.None)]
    [InlineData((int)DockEdges.Top)]
    [InlineData((int)DockEdges.Right)]
    public void Painel_rapido_reserva_a_sobra_das_curvas_so_ao_longo_da_borda(int borda)
    {
        var edge = (DockEdges)borda;
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        _ = panel.Handle;
        var before = panel.Padding;
        panel.SetEdge(edge);
        int ear = Theme.Scale(PillShape.EarLogical, panel.DeviceDpi);
        Assert.Equal(before.Left + (edge == DockEdges.Top ? ear : 0), panel.Padding.Left);
        Assert.Equal(before.Top + (edge == DockEdges.Right ? ear : 0), panel.Padding.Top);

        panel.SetTemperature(92, MetricThresholds.Default);
        Assert.Equal("92°", panel.TemperatureLabel.Text);
        Assert.Equal(Theme.TempHot, panel.TemperatureLabel.ForeColor);
        panel.SetTemperature(null, MetricThresholds.Default);
        Assert.Equal("", panel.TemperatureLabel.Text);
    }

    [Theory]
    [InlineData((int)DockEdges.None)]
    [InlineData((int)DockEdges.Top)]
    [InlineData((int)DockEdges.Right)]
    public void Fundo_liso_acompanha_o_painel_rapido_e_esconde_o_recorte(int borda)
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        panel.SetEdge((DockEdges)borda);
        panel.Show();
        Assert.True(panel.Backdrop.Visible);
        Assert.Equal(panel.Bounds, panel.Backdrop.Bounds);

        panel.Location = new Point(panel.Left + 30, panel.Top + 20);
        Assert.Equal(panel.Bounds, panel.Backdrop.Bounds);

        // O recorte nunca passa da forma lisa: senão o serrilhado voltaria a aparecer.
        var shape = panel.Backdrop.Shape;
        using var smooth = PillShape.Create(shape.Body, shape.Edge, shape.Radius, shape.Ear);
        using var region = panel.Region!.Clone();
        region.Exclude(smooth);
        using var g = panel.CreateGraphics();
        Assert.True(region.IsEmpty(g), $"recorte fora da forma: {region.GetBounds(g)}");

        panel.Hide();
        Assert.False(panel.Backdrop.Visible);
    }

    [Fact]
    public void Criar_pilula_detalhes_ou_fundo_nao_desativa_a_janela_em_uso_e_eles_ficam_no_topo()
    {
        using var other = new Form();
        int lost = 0;
        other.Show();
        other.Activate();
        other.Deactivate += (_, _) => lost++;

        using var pill = new PillForm();
        using var flyout = new FlyoutForm();
        using var backdrop = new ShapeBackdrop();
        foreach (var form in new Form[] { pill, flyout, backdrop })
        {
            form.Show();
            Assert.NotEqual(0, PillTests.GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */);
        }
        Assert.Equal(0, lost);
    }
}
