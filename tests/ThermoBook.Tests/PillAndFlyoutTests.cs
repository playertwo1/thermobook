using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class NotchTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);

    [Theory]
    [InlineData(1884, 500, (int)DockEdges.Right)]             // borda direita: vertical
    [InlineData(0, 500, (int)DockEdges.Left)]
    [InlineData(900, 0, (int)DockEdges.Top)]
    [InlineData(900, 1004, (int)DockEdges.Bottom)]
    [InlineData(1884, 0, (int)(DockEdges.Top | DockEdges.Right))] // canto: toca as duas
    [InlineData(900, 500, (int)DockEdges.None)]               // solta no meio
    public void Bordas_que_a_pilula_toca(int x, int y, int esperado) =>
        Assert.Equal((DockEdges)esperado, PillDock.Edges(new Rectangle(x, y, 36, 36), Area));

    [Fact]
    public void Cantos_do_lado_da_tela_ficam_retos()
    {
        Assert.Equal((18, 0, 0, 18), PillDock.Corners(18, DockEdges.Right));
        Assert.Equal((0, 0, 18, 18), PillDock.Corners(18, DockEdges.Top));
        Assert.Equal((0, 0, 0, 18), PillDock.Corners(18, DockEdges.Top | DockEdges.Right));
        Assert.Equal((18, 18, 18, 18), PillDock.Corners(18, DockEdges.None));
    }

    [Fact]
    public void CreateRoundedPath_gera_caminho_fechado_e_tolera_limites_vazios()
    {
        using var path = FloatingForm.CreateRoundedPath(new RectangleF(0.5f, 0.5f, 279f, 243f), 13.5f, 13.5f, 13.5f, 13.5f);
        Assert.True(path.PointCount > 0);
        var bounds = path.GetBounds();
        Assert.InRange(bounds.Left, 0.4f, 0.6f);
        Assert.InRange(bounds.Top, 0.4f, 0.6f);
        Assert.InRange(bounds.Right, 279.4f, 279.6f);
        Assert.InRange(bounds.Bottom, 243.4f, 243.6f);

        using var clamped = FloatingForm.CreateRoundedPath(new RectangleF(0f, 0f, 20f, 10f), 50f, 50f, 50f, 50f);
        Assert.True(clamped.PointCount > 0);

        using var empty = FloatingForm.CreateRoundedPath(RectangleF.Empty, 14f, 14f, 14f, 14f);
        Assert.Equal(0, empty.PointCount);
    }
}

public class PillTests
{
    private static Snapshot Snap(double cpu, double gpu, double ramUsed, double temp) =>
        new(cpu, 2.1, 90, gpu, 0, 0, 0, ramUsed, 100, 0, 0, 0, 0, [temp]);

    [Fact]
    public void Arredonda_os_valores_mostrados()
    {
        var a = PillState.From(Snap(cpu: 12.6, gpu: 2.4, ramUsed: 60.6, temp: 54.4) with { DiskActive = 14.6 });
        Assert.Equal(new PillState(54, 13, 2, 61, 15), a);

        // Valores que arredondam igual geram estado igual: a pílula não redesenha.
        var b = PillState.From(Snap(cpu: 12.9, gpu: 1.6, ramUsed: 60.9, temp: 54.2) with { DiskActive = 15.2 });
        Assert.True(a == b);
    }

    [Fact]
    public void Estilos_da_janela_nao_roubam_foco_nem_aparecem_na_barra()
    {
        using var form = new PillForm();
        _ = form.Handle;
        int ex = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        Assert.Equal(0, ex & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.Equal(0, ex & 0x80000 /* WS_EX_LAYERED */);
        Assert.False(form.ShowInTaskbar);
        Assert.True(form.TopMost);
    }

    [Fact]
    public void ClickThrough_alterna_WS_EX_TRANSPARENT_e_WS_EX_LAYERED_em_tempo_de_execucao_e_na_criacao()
    {
        using var form = new PillForm();
        _ = form.Handle;

        form.ClickThrough = true;
        int exOn = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, exOn & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.NotEqual(0, exOn & 0x80000 /* WS_EX_LAYERED */);
        Assert.NotEqual(0, exOn & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, exOn & 0x08000000 /* WS_EX_NOACTIVATE */);

        form.ClickThrough = false;
        int exOff = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.Equal(0, exOff & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.Equal(0, exOff & 0x80000 /* WS_EX_LAYERED */);
        Assert.NotEqual(0, exOff & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, exOff & 0x08000000 /* WS_EX_NOACTIVATE */);

        using var preEnabled = new PillForm { ClickThrough = true };
        _ = preEnabled.Handle;
        int exPre = GetWindowLongW(preEnabled.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, exPre & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.NotEqual(0, exPre & 0x80000 /* WS_EX_LAYERED */);
    }

    [Theory]
    [InlineData(100, 255)]
    [InlineData(80, 204)]
    [InlineData(60, 153)]
    [InlineData(40, 102)]
    [InlineData(10, 102)]
    [InlineData(150, 255)]
    public void OpacityPercentToAlpha_limita_intervalo_e_converte_para_byte(int percent, byte expected)
    {
        Assert.Equal(expected, FloatingForm.OpacityPercentToAlpha(percent));
    }

    [Fact]
    public void OpacityPercent_desacopla_WS_EX_LAYERED_de_WS_EX_TRANSPARENT()
    {
        using var form = new PillForm();
        _ = form.Handle;

        // Opacidade < 100 sem click-through: ativa WS_EX_LAYERED sem WS_EX_TRANSPARENT.
        form.OpacityPercent = 60;
        Assert.Equal(60, form.OpacityPercent);
        int exDim = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.Equal(0, exDim & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.NotEqual(0, exDim & 0x80000 /* WS_EX_LAYERED */);

        // Ativar e desativar click-through com opacidade < 100 preserva WS_EX_LAYERED.
        form.ClickThrough = true;
        int exBoth = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, exBoth & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.NotEqual(0, exBoth & 0x80000 /* WS_EX_LAYERED */);

        form.ClickThrough = false;
        int exStillDim = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.Equal(0, exStillDim & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.NotEqual(0, exStillDim & 0x80000 /* WS_EX_LAYERED */);

        // Voltar a 100% sem click-through remove WS_EX_LAYERED.
        form.OpacityPercent = 100;
        int exOpaque = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.Equal(0, exOpaque & 0x20 /* WS_EX_TRANSPARENT */);
        Assert.Equal(0, exOpaque & 0x80000 /* WS_EX_LAYERED */);

        // Valores fora do intervalo são limitados a 40..100.
        form.OpacityPercent = 5;
        Assert.Equal(SettingsStore.MinPillOpacityPercent, form.OpacityPercent);
        form.OpacityPercent = 250;
        Assert.Equal(SettingsStore.MaxPillOpacityPercent, form.OpacityPercent);
    }

    [Fact]
    public void LockPosition_impede_arraste_preserva_clique_e_cancela_arraste_em_andamento()
    {
        using var form = new PillForm();
        _ = form.Handle;
        var initialLocation = new Point(120, 140);
        form.Location = initialLocation;

        int clickedCount = 0;
        int placementCount = 0;
        form.Clicked += () => clickedCount++;
        form.PlacementChanged += (_, _) => placementCount++;

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var onMouseDown = typeof(Control).GetMethod("OnMouseDown", flags)!;
        var onMouseMove = typeof(Control).GetMethod("OnMouseMove", flags)!;
        var onMouseUp = typeof(Control).GetMethod("OnMouseUp", flags)!;
        var leftDown = new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0);
        var leftMove = new MouseEventArgs(MouseButtons.Left, 0, 60, 60, 0);
        var leftUp = new MouseEventArgs(MouseButtons.Left, 1, 60, 60, 0);

        // Travado: não move e não emite PlacementChanged, mas dispara Clicked ao soltar
        form.LockPosition = true;
        onMouseDown.Invoke(form, [leftDown]);
        onMouseMove.Invoke(form, [leftMove]);
        onMouseUp.Invoke(form, [leftUp]);
        Assert.Equal(initialLocation, form.Location);
        Assert.Equal(0, placementCount);
        Assert.Equal(1, clickedCount);

        // Ativar LockPosition no meio de um arraste cancela o arraste sem emitir PlacementChanged nem Clicked
        form.LockPosition = false;
        onMouseDown.Invoke(form, [leftDown]);
        form.LockPosition = true;
        onMouseUp.Invoke(form, [leftUp]);
        Assert.Equal(initialLocation, form.Location);
        Assert.Equal(0, placementCount);
        Assert.Equal(1, clickedCount);

        // Ativar ClickThrough no meio de um arraste também cancela o arraste
        form.LockPosition = false;
        onMouseDown.Invoke(form, [leftDown]);
        form.ClickThrough = true;
        onMouseUp.Invoke(form, [leftUp]);
        Assert.Equal(0, placementCount);
        Assert.Equal(1, clickedCount);
    }

    [Fact]
    public void PillFlyout_esconde_e_ignora_hover_quando_ClickThrough_esta_ativo()
    {
        using var pill = new PillForm();
        _ = pill.Handle;
        using var flyout = new PillFlyout(pill);
        flyout.Update(Snap(cpu: 20, gpu: 5, ramUsed: 50, temp: 55));

        var onMouseEnter = typeof(Control).GetMethod("OnMouseEnter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        onMouseEnter.Invoke(pill, [EventArgs.Empty]);
        Assert.True(flyout.IsActive);

        pill.ClickThrough = true;
        flyout.Hide();
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);

        onMouseEnter.Invoke(pill, [EventArgs.Empty]);
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);
    }

    [Fact]
    public void Push_repetido_nao_quebra_a_janela()
    {
        using var form = new PillForm();
        _ = form.Handle;
        var s = Snap(cpu: 12.6, gpu: 2.4, ramUsed: 60.6, temp: 54.4);
        form.Push(s);
        form.Push(s);
        Assert.False(form.IsDisposed);
        Assert.True(form.IsHandleCreated);
    }

    [Fact]
    public void Restore_apos_descarte_ignora_sem_erro()
    {
        var form = new PillForm();
        _ = form.Handle;
        form.Dispose();

        form.Restore(null, null);
        Assert.True(form.IsDisposed);
    }

    [Theory]
    [InlineData(Orientation.Vertical, 1f)]
    [InlineData(Orientation.Vertical, 1.25f)]
    [InlineData(Orientation.Vertical, 1.5f)]
    [InlineData(Orientation.Vertical, 2f)]
    [InlineData(Orientation.Horizontal, 1f)]
    [InlineData(Orientation.Horizontal, 1.25f)]
    [InlineData(Orientation.Horizontal, 1.5f)]
    [InlineData(Orientation.Horizontal, 2f)]
    public void Linhas_nao_se_sobrepoem_e_cabem_na_janela(Orientation o, float scale)
    {
        var (size, items) = PillLayout.Compute(o, scale);
        var bounds = new Rectangle(Point.Empty, size);
        Assert.Equal(PillLayout.ItemCount, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            var it = items[i];
            Assert.True(bounds.Contains(it.Row), $"linha {i} fora da janela");
            Assert.True(it.Row.Contains(it.Value), $"valor {i} fora da linha");
            Assert.Equal(i is PillLayout.Cpu or PillLayout.Gpu or PillLayout.Ram or PillLayout.Disk, it.Meter is not null);
            if (it.Meter is { } m)
            {
                Assert.True(it.Row.Contains(m), $"medidor {i} fora da linha");
                Assert.False(m.IntersectsWith(it.Value), $"medidor {i} sobrepõe o valor");
            }
            for (int j = i + 1; j < items.Length; j++)
                Assert.False(it.Row.IntersectsWith(items[j].Row), $"linhas {i} e {j} se sobrepõem");
        }
    }

    [Fact]
    public void Vertical_tem_40_px_de_largura_e_linhas_de_metrica_de_32()
    {
        var (size, items) = PillLayout.Compute(Orientation.Vertical, 1f);
        Assert.Equal(40, size.Width);
        foreach (var i in new[] { PillLayout.Cpu, PillLayout.Gpu, PillLayout.Ram, PillLayout.Disk })
            Assert.Equal(32, items[i].Row.Height);
    }

    [Fact]
    public void Horizontal_tem_40_px_de_altura()
    {
        var (size, _) = PillLayout.Compute(Orientation.Horizontal, 1f);
        Assert.Equal(40, size.Height);
    }

    [Fact]
    public void Indisponivel_vira_null_no_estado()
    {
        var semTemp = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { Temps = [] });
        Assert.Null(semTemp.Temp);
        var semRam = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { RamTotal = 0 });
        Assert.Null(semRam.Ram);
        var semCpu = PillState.From(Snap(cpu: double.NaN, gpu: 2, ramUsed: 60, temp: 54));
        Assert.Null(semCpu.Cpu);
        var semDisco = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { DiskActive = double.NaN });
        Assert.Null(semDisco.Disk);
    }

    [Fact]
    public void Nome_acessivel_de_cada_linha()
    {
        var st = new PillState(54, 13, 2, 61, 8);
        Assert.Equal("Temperatura: 54 graus", PillForm.RowName(PillLayout.Temp, st, null, false));
        Assert.Equal("Processador: 13 por cento", PillForm.RowName(PillLayout.Cpu, st, null, false));
        Assert.Equal("Memória RAM: indisponível", PillForm.RowName(PillLayout.Ram, st with { Ram = null }, null, false));
        Assert.Equal("Disco: 8 por cento", PillForm.RowName(PillLayout.Disk, st, null, false));
        Assert.Equal("Modo de energia: Personalizado", PillForm.RowName(PillLayout.Mode, st, null, false));
        Assert.Equal("Modo de energia: Frio, segundo plano ligado",
            PillForm.RowName(PillLayout.Mode, st, PowerService.ModeByName("Frio"), true));
        Assert.Equal("Modo de energia: Economia, automático",
            PillForm.RowName(PillLayout.Mode, st, PowerService.ModeByName("Economia"), false, auto: true));
        Assert.Equal(string.Empty, PillForm.RowName(-1, st, null, false));
        Assert.Equal(string.Empty, PillForm.RowName(PillLayout.ItemCount, st, null, false));
    }

    [Fact]
    public void Acessibilidade_expoe_linhas_e_valida_indices()
    {
        AccessibleObject? firstChild;
        using (var form = new PillForm())
        {
            _ = form.Handle;
            var snap = Snap(cpu: 13, gpu: 2, ramUsed: 61, temp: 54);
            var mode = PowerService.ModeByName("Frio");
            form.Push(snap);
            form.SetMode(mode, background: true);

            var ao = form.AccessibilityObject;
            Assert.Equal(PillLayout.ItemCount, ao.GetChildCount());
            Assert.Null(ao.GetChild(-1));
            Assert.Null(ao.GetChild(PillLayout.ItemCount));

            var expectedState = PillState.From(snap);
            for (int i = 0; i < PillLayout.ItemCount; i++)
            {
                var child = ao.GetChild(i);
                Assert.NotNull(child);
                Assert.Equal(PillForm.RowName(i, expectedState, mode, background: true), child!.Name);
                Assert.Equal(AccessibleRole.StaticText, child.Role);
                Assert.Same(ao, child.Parent);
                Assert.True(child.Bounds.Width > 0 && child.Bounds.Height > 0);
            }

            firstChild = ao.GetChild(0);
        }

        Assert.NotNull(firstChild);
        Assert.Equal(Rectangle.Empty, firstChild!.Bounds);
    }

    [Fact]
    public void Nome_acessivel_da_pilula_combina_titulo_e_resumo_ao_vivo()
    {
        using var form = new PillForm();
        _ = form.Handle;
        Assert.False(string.IsNullOrWhiteSpace(form.Text));
        Assert.Equal(form.Text, form.AccessibleName);

        var snap1 = Snap(cpu: 13, gpu: 2, ramUsed: 61, temp: 54);
        var mode1 = PowerService.ModeByName("Frio");
        form.Push(snap1);
        form.SetMode(mode1, background: true);

        var ao = form.AccessibilityObject;
        Assert.NotNull(ao.Name);
        Assert.StartsWith(form.Text, ao.Name);
        var st1 = PillState.From(snap1);
        for (int i = 0; i < PillLayout.ItemCount; i++)
            Assert.Contains(PillForm.RowName(i, st1, mode1, background: true), ao.Name);

        var snap2 = Snap(cpu: 77, gpu: 48, ramUsed: 82, temp: 81);
        var mode2 = PowerService.ModeByName("Economia");
        form.Push(snap2);
        form.SetMode(mode2, background: false, auto: true);

        var st2 = PillState.From(snap2);
        for (int i = 0; i < PillLayout.ItemCount; i++)
            Assert.Contains(PillForm.RowName(i, st2, mode2, background: false, auto: true), ao.Name);
    }

    [Fact]
    public void Janela_acompanha_a_orientacao()
    {
        using var form = new PillForm();
        _ = form.Handle;
        float k = form.DeviceDpi / 96f;
        form.PillOrientation = Orientation.Horizontal;
        Assert.Equal(PillLayout.Compute(Orientation.Horizontal, k).Size, form.ClientSize);
        form.PillOrientation = Orientation.Vertical;
        Assert.Equal(PillLayout.Compute(Orientation.Vertical, k).Size, form.ClientSize);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static extern int GetWindowLongW(IntPtr hwnd, int index);
}

public class TrayIconRendererTests
{
    [Theory]
    [InlineData(55, 90, 210, 120)]
    [InlineData(80, 255, 165, 60)]
    [InlineData(95, 255, 85, 85)]
    public void Color_by_temperature(double celsius, int r, int g, int b)
    {
        var c = TrayIconRenderer.TempColor(celsius);
        Assert.Equal((r, g, b), (c.R, c.G, c.B));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(54.0)]
    [InlineData(105.0)]
    public void Renders_icon_of_requested_size(double? celsius)
    {
        using var icon = TrayIconRenderer.Render(celsius, 24);
        Assert.Equal(24, icon.Width);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void Both_digits_are_drawn_without_wrapping(int size)
    {
        // Regressão: o texto quebrava de linha e só o primeiro dígito aparecia.
        using var icon = TrayIconRenderer.Render(57, size);
        using var bmp = icon.ToBitmap();
        int Colored(int x0, int x1)
        {
            int n = 0;
            for (int x = x0; x < x1; x++)
                for (int y = 0; y < size; y++)
                    if (bmp.GetPixel(x, y).G > 120) n++;
            return n;
        }
        Assert.True(Colored(0, size / 4) > 0, "primeiro dígito ausente");
        Assert.True(Colored(size * 3 / 4, size) > 0, "segundo dígito ausente");
    }

    [Fact]
    public void FormatTrayStatus_formata_tracos_para_sensores_ausentes_e_erros_WMI_inclusive_sem_snapshot()
    {
        var (initStatus, initTip) = TrayApp.FormatTrayStatus(null, "Equilibrado", null);
        Assert.Equal("Lendo sensores...", initStatus);
        Assert.Equal("ThermoBook", initTip);

        var (errNoSnapStatus, errNoSnapTip) = TrayApp.FormatTrayStatus(null, "Equilibrado", "Tempo esgotado ao ler temperatura via WMI.");
        Assert.Equal("Erro ao ler sensores (WMI)", errNoSnapStatus);
        Assert.Contains("Erro nos sensores", errNoSnapTip);
        Assert.Contains("Tempo esgotado", errNoSnapTip);
        Assert.True(errNoSnapTip.Length <= 127);

        var missing = new Snapshot(12, 2.0, 90, 5, 5, 0, 1e9, 0, 0, 2, 0, 0, 100e9, []);
        var (missingStatus, missingTip) = TrayApp.FormatTrayStatus(missing, "Frio", null);
        Assert.Equal("-- · CPU 12% · GPU 5% · RAM --", missingStatus);
        Assert.DoesNotContain("0 °C", missingStatus);
        Assert.DoesNotContain("RAM 0%", missingStatus);
        Assert.Contains("ThermoBook - --", missingTip);
        Assert.Contains("RAM --", missingTip);

        var (errSnapStatus, errSnapTip) = TrayApp.FormatTrayStatus(missing, new string('A', 140), "Falha WMI");
        Assert.Contains("Erro WMI", errSnapStatus);
        Assert.Contains("Aviso: erro nos sensores", errSnapTip);
        Assert.Equal(127, errSnapTip.Length);
    }
}

public class PillDockTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);
    private static readonly Size VerticalSize = new(36, 132);
    private static readonly Size HorizontalSize = new(152, 36);
    private const int Limiar = 24;
    private const string Primaria = "A|1920x1080";
    private const string Externa = "B|2560x1440";

    private static DockResult Solta(int x, int y, Orientation atual) => PillDock.Snap(
        new Point(x, y), atual == Orientation.Vertical ? VerticalSize : HorizontalSize, atual,
        VerticalSize, HorizontalSize, Area, Limiar);

    [Theory]
    [InlineData(10, 500, Orientation.Vertical, 0, 500, Orientation.Vertical)]           // esquerda
    [InlineData(1874, 500, Orientation.Vertical, 1884, 500, Orientation.Vertical)]      // direita
    [InlineData(900, 10, Orientation.Horizontal, 900, 0, Orientation.Horizontal)]       // topo
    [InlineData(900, 994, Orientation.Horizontal, 900, 1004, Orientation.Horizontal)]   // base
    public void Encaixa_em_cada_borda(int x, int y, Orientation atual, int ex, int ey, Orientation eo)
    {
        Assert.Equal(new DockResult(new Point(ex, ey), eo), Solta(x, y, atual));
    }

    [Theory]
    [InlineData(5, 10, Orientation.Vertical, 0, 0, Orientation.Vertical)]                // sup. esq.: lateral mais perto
    [InlineData(10, 3, Orientation.Vertical, 0, 0, Orientation.Horizontal)]              // sup. esq.: topo mais perto
    [InlineData(5, 5, Orientation.Vertical, 0, 0, Orientation.Vertical)]                 // empate: vertical
    [InlineData(1874, 15, Orientation.Vertical, 1884, 0, Orientation.Vertical)]          // sup. dir.: lateral mais perto
    [InlineData(1874, 3, Orientation.Vertical, 1768, 0, Orientation.Horizontal)]         // sup. dir.: topo mais perto
    [InlineData(10, 893, Orientation.Vertical, 0, 908, Orientation.Vertical)]            // inf. esq.: lateral mais perto
    [InlineData(10, 905, Orientation.Vertical, 0, 1004, Orientation.Horizontal)]         // inf. esq.: base mais perto
    [InlineData(1874, 893, Orientation.Vertical, 1884, 908, Orientation.Vertical)]       // inf. dir.: lateral mais perto
    [InlineData(1874, 905, Orientation.Vertical, 1768, 1004, Orientation.Horizontal)]    // inf. dir.: base mais perto
    public void Encaixa_no_canto_com_o_tamanho_da_orientacao_final(int x, int y, Orientation atual, int ex, int ey, Orientation eo)
    {
        var r = Solta(x, y, atual);
        Assert.Equal(new DockResult(new Point(ex, ey), eo), r);

        var size = eo == Orientation.Vertical ? VerticalSize : HorizontalSize;
        Assert.True(r.Location.X == 0 || r.Location.X + size.Width == Area.Right, "não encosta na lateral");
        Assert.True(r.Location.Y == 0 || r.Location.Y + size.Height == Area.Bottom, "não encosta em topo/base");
    }

    [Theory]
    [InlineData(Orientation.Vertical)]
    [InlineData(Orientation.Horizontal)]
    public void Meio_da_tela_nao_encaixa_e_mantem_a_orientacao(Orientation atual)
    {
        Assert.Equal(new DockResult(new Point(900, 500), atual), Solta(900, 500, atual));
    }

    [Fact]
    public void Solta_fora_da_area_encaixa_ou_fica_dentro()
    {
        Assert.Equal(new DockResult(new Point(0, 500), Orientation.Vertical), Solta(-50, 500, Orientation.Vertical));
        Assert.Equal(new DockResult(new Point(900, 1004), Orientation.Horizontal), Solta(900, 2000, Orientation.Horizontal));
    }

    [Theory]
    [InlineData(24, 0)]   // dentro do limite: encaixa
    [InlineData(25, 25)]  // fora do limite: mantém
    public void Limiar_de_24_px_na_borda_esquerda(int x, int esperadoX)
    {
        Assert.Equal(new DockResult(new Point(esperadoX, 500), Orientation.Vertical), Solta(x, 500, Orientation.Vertical));
    }

    [Fact]
    public void Limiar_de_24_px_vale_para_topo_e_direita()
    {
        Assert.Equal(new DockResult(new Point(900, 0), Orientation.Horizontal), Solta(900, 24, Orientation.Horizontal));
        Assert.Equal(new DockResult(new Point(900, 25), Orientation.Horizontal), Solta(900, 25, Orientation.Horizontal));
        Assert.Equal(new DockResult(new Point(1884, 500), Orientation.Vertical), Solta(1860, 500, Orientation.Vertical));
        Assert.Equal(new DockResult(new Point(1859, 500), Orientation.Vertical), Solta(1859, 500, Orientation.Vertical));
    }

    [Fact]
    public void Resolve_usa_a_posicao_salva_do_monitor()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Primaria] = new(300, 400, true) };

        var (monitor, r) = PillDock.Resolve(Primaria, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(new Point(300, 400), Orientation.Horizontal), r);
    }

    [Fact]
    public void Resolve_limita_posicao_salva_fora_da_area()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Primaria] = new(5000, -300, false) };

        var (_, r) = PillDock.Resolve(Primaria, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(new DockResult(new Point(Area.Right - VerticalSize.Width, 0), Orientation.Vertical), r);
    }

    [Fact]
    public void Monitor_salvo_ausente_volta_ao_canto_padrao_do_principal()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Externa] = new(3000, 300, false) };

        var (monitor, r) = PillDock.Resolve(Externa, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(
            new Point(Area.Right - VerticalSize.Width, Area.Top + (Area.Height - VerticalSize.Height) / 2),
            Orientation.Vertical), r);
    }

    [Fact]
    public void Sem_monitor_salvo_e_sem_posicoes_usa_o_canto_padrao()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };

        var (monitor, r) = PillDock.Resolve(null, null, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(new Point(1884, 454), Orientation.Vertical), r);
    }

    [Fact]
    public void Duas_telas_usa_a_externa_e_sem_ela_volta_ao_principal()
    {
        var externa = new Rectangle(1920, 0, 2560, 1400);
        var duas = new[] { (Key: Primaria, Area: Area), (Key: Externa, Area: externa) };
        var posicoes = new Dictionary<string, PillPosition> { [Externa] = new(3000, 300, false) };

        var (monitor, r) = PillDock.Resolve(Externa, posicoes, duas, Primaria, VerticalSize, HorizontalSize);
        Assert.Equal(Externa, monitor);
        Assert.Equal(new DockResult(new Point(3000, 300), Orientation.Vertical), r);

        var soPrincipal = new[] { (Key: Primaria, Area: Area) };
        var (volta, padrao) = PillDock.Resolve(Externa, posicoes, soPrincipal, Primaria, VerticalSize, HorizontalSize);
        Assert.Equal(Primaria, volta);
        Assert.Equal(new DockResult(new Point(1884, 454), Orientation.Vertical), padrao);
    }

    [Fact]
    public void Chave_do_monitor_junta_nome_e_resolucao()
    {
        Assert.Equal("\\\\.\\DISPLAY1|1920x1080", PillDock.MonitorKey("\\\\.\\DISPLAY1", new Rectangle(0, 0, 1920, 1080)));
    }

    [Fact]
    public void Posicao_da_pilula_sobrevive_a_JSON()
    {
        var s = new Settings(PillMonitor: Externa, PillPositions: new() { [Externa] = new PillPosition(3000, 300, false) });
        var volta = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(s))!;
        Assert.Equal(Externa, volta.PillMonitor);
        Assert.Equal(new PillPosition(3000, 300, false), volta.PillPositions![Externa]);

        var antigo = System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!;
        Assert.Null(antigo.PillMonitor);
        Assert.Null(antigo.PillPositions);
    }
}

public class FullscreenGuardTests
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(0, false)]
    public void ShouldHide_so_nos_estados_ocupado_e_tela_cheia(int state, bool expected) =>
        Assert.Equal(expected, FullscreenGuard.ShouldHide(state));

    [Fact]
    public void IsFullscreenAppActive_nao_lanca() => _ = FullscreenGuard.IsFullscreenAppActive();

    [Fact]
    public void ShowPill_liga_por_padrao_e_sobrevive_ao_JSON()
    {
        Assert.True(new Settings().ShowPill);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!.ShowPill);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "ShowPill": false }""")!.ShowPill);
    }
}

public class FlyoutTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);
    private static readonly Size FlyoutSize = new(300, 220);
    private static readonly Size PillV = new(36, 132), PillH = new(152, 36);

    private static Size PillSize(Orientation o) => o == Orientation.Vertical ? PillV : PillH;

    private static Snapshot Snap(double[] temps) => new(12, 2.1, 90, 2, 5, 1, 0, 2e9, 8e9, 3, 1e6, 2e6, 500e9, temps);

    [Theory]
    [InlineData(54.0, "normal")]
    [InlineData(74.9, "normal")]
    [InlineData(75.0, "quente")]
    [InlineData(89.9, "quente")]
    [InlineData(90.0, "quente demais")]
    [InlineData(100.0, "quente demais")]
    public void Heat_classifica_pela_faixa(double celsius, string expected) =>
        Assert.Equal(expected, FlyoutText.Heat(celsius));

    [Fact]
    public void Duas_zonas_de_temperatura_com_nivel_e_valor()
    {
        var temps = FlyoutText.Lines(Snap([54.0, 78.0]), null, false).Where(l => l.Text.StartsWith("Temperatura")).ToList();
        Assert.Equal(2, temps.Count);
        Assert.Contains("zona 1", temps[0].Text);
        Assert.Contains("zona 2", temps[1].Text);
        Assert.Contains("54 °C, normal", temps[0].Text);
        Assert.Contains("78 °C, quente", temps[1].Text);
        Assert.Equal(54.0, temps[0].Temp);
        Assert.Equal(78.0, temps[1].Temp);
    }

    [Fact]
    public void Uma_zona_nao_mostra_numero_de_zona()
    {
        var lines = FlyoutText.Lines(Snap([54.0]), null, false);
        Assert.Contains(lines, l => l.Text == "Temperatura: 54 °C, normal" && l.Temp == 54.0);
        Assert.DoesNotContain(lines, l => l.Text.Contains("zona"));
    }

    [Fact]
    public void Sem_sensor_de_temperatura_fica_indisponivel()
    {
        var lines = FlyoutText.Lines(Snap([]), null, false);
        Assert.Null(lines.Single(l => l.Text == "Temperatura: indisponível").Temp);
    }

    [Fact]
    public void Sem_RAM_total_fica_indisponivel()
    {
        var lines = FlyoutText.Lines(Snap([54.0]) with { RamTotal = 0 }, null, false);
        Assert.Contains(lines, l => l.Text == "RAM: indisponível");
    }

    [Fact]
    public void Erro_WMI_aparece_como_aviso_no_flyout_e_some_quando_limpo()
    {
        var comErro = FlyoutText.Lines(Snap([54.0]), null, false, sensorError: "Tempo esgotado ao ler temperatura via WMI.");
        var aviso = Assert.Single(comErro, l => l.IsWarning);
        Assert.Contains("Sensores: erro na leitura", aviso.Text);
        Assert.Contains("Tempo esgotado", aviso.Text);

        var semErro = FlyoutText.Lines(Snap([54.0]), null, false, sensorError: null);
        Assert.DoesNotContain(semErro, l => l.IsWarning);
    }

    [Fact]
    public void Modo_e_segundo_plano()
    {
        var s = Snap([54.0]);
        var semModo = FlyoutText.Lines(s, null, false);
        Assert.Contains(semModo, l => l.Text == "Modo: Personalizado");
        Assert.Contains(semModo, l => l.Text == "Segundo plano: desligado");

        var comModo = FlyoutText.Lines(s, PowerService.ModeByName("Frio"), true);
        Assert.Contains(comModo, l => l.Text == "Modo: Frio");
        Assert.Contains(comModo, l => l.Text == "Segundo plano: ligado");

        var automatico = FlyoutText.Lines(s, PowerService.ModeByName("Economia"), false, auto: true);
        Assert.Contains(automatico, l => l.Text == "Modo: Economia · automático");
    }

    [Fact]
    public void Turbo_aparece_so_acima_de_101()
    {
        var s = Snap([54.0]);
        Assert.Contains(FlyoutText.Lines(s with { CpuPerf = 102 }, null, false), l => l.Text.StartsWith("CPU:") && l.Text.Contains("em turbo"));
        Assert.DoesNotContain(FlyoutText.Lines(s with { CpuPerf = 101 }, null, false), l => l.Text.Contains("em turbo"));
    }

    [Fact]
    public void Valor_NaN_vira_travessao_e_nao_aparece_NaN()
    {
        var s = Snap([54.0]) with { Gpu3D = double.NaN, CpuUse = double.NaN, DiskActive = double.NaN, GpuVideo = double.NaN };
        var lines = FlyoutText.Lines(s, null, false);
        Assert.Contains("GPU: 3D – · vídeo –", lines.Single(l => l.Text.StartsWith("GPU")).Text);
        Assert.DoesNotContain("NaN", string.Join("\n", lines.Select(l => l.Text)));
    }

    [Theory]
    [InlineData(0, 400, Orientation.Vertical, 44, 356)]        // encostada à esquerda: abre à direita
    [InlineData(1884, 400, Orientation.Vertical, 1576, 356)]   // encostada à direita: abre à esquerda
    [InlineData(900, 0, Orientation.Horizontal, 826, 44)]      // encostada no topo: abre embaixo
    [InlineData(900, 1004, Orientation.Horizontal, 826, 776)]  // encostada na base: abre em cima
    public void Place_abre_do_lado_oposto_a_borda(int x, int y, Orientation o, int ex, int ey)
    {
        var p = FlyoutPlacement.Place(new Rectangle(new Point(x, y), PillSize(o)), o, FlyoutSize, Area, 8);
        Assert.Equal(new Point(ex, ey), p);
    }

    [Theory]
    [InlineData(0, 0, Orientation.Vertical)]
    [InlineData(1884, 0, Orientation.Vertical)]
    [InlineData(0, 908, Orientation.Vertical)]
    [InlineData(1884, 908, Orientation.Vertical)]
    [InlineData(0, 0, Orientation.Horizontal)]
    [InlineData(1768, 0, Orientation.Horizontal)]
    [InlineData(0, 1004, Orientation.Horizontal)]
    [InlineData(1768, 1004, Orientation.Horizontal)]
    public void Nos_quatro_cantos_o_flyout_fica_dentro_da_area_e_fora_da_pilula(int x, int y, Orientation o)
    {
        var pill = new Rectangle(new Point(x, y), PillSize(o));
        var flyout = new Rectangle(FlyoutPlacement.Place(pill, o, FlyoutSize, Area, 8), FlyoutSize);
        Assert.True(Area.Contains(flyout), $"flyout {flyout} fora da área");
        Assert.False(flyout.IntersectsWith(pill), $"flyout {flyout} sobrepõe a pílula {pill}");
    }

    [Fact]
    public void Flyout_maior_que_a_area_fica_no_canto_sem_lancar()
    {
        var p = FlyoutPlacement.Place(new Rectangle(0, 400, 36, 132), Orientation.Vertical, new Size(3000, 2000), Area, 8);
        Assert.Equal(new Point(Area.Left, Area.Top), p);
    }

    [Fact]
    public void Janela_nao_rouba_foco_nem_aparece_na_barra_e_cresce_com_as_linhas()
    {
        using var form = new FlyoutForm();
        _ = form.Handle;
        int ex = PillTests.GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        Assert.False(form.ShowInTaskbar);

        form.SetLines(FlyoutText.Lines(Snap([54.0]), null, false), 1f);
        Assert.True(form.Size.Width > 0 && form.Size.Height > 0);
        int altura = form.Height;

        form.SetLines(FlyoutText.Lines(Snap([54.0, 78.0]), null, false), 1f);
        Assert.True(form.Height > altura);
    }

    [Theory]
    [InlineData(1.0f, null, 380)]
    [InlineData(1.5f, null, 570)]
    [InlineData(1.0f, 1920, 380)]
    [InlineData(1.5f, 1920, 570)]
    [InlineData(2.0f, 1280, 576)] // 45% de 1280 = 576 < 760
    [InlineData(1.0f, 800, 360)]  // 45% de 800 = 360 < 380
    public void ComputeMaxWidth_respeita_teto_por_DPI_e_45_por_cento_da_area(float scale, int? areaWidth, int esperado) =>
        Assert.Equal(esperado, FlyoutForm.ComputeMaxWidth(scale, areaWidth));

    [Theory]
    [InlineData(280, 244, 96, 144, 420, 366)]
    [InlineData(420, 366, 144, 96, 280, 244)]
    [InlineData(280, 244, 96, 96, 280, 244)]
    public void ScaleSizeForDpi_ajusta_tamanho_entre_monitores_com_DPI_diferente(int w, int h, int fromDpi, int toDpi, int ew, int eh) =>
        Assert.Equal(new Size(ew, eh), FlyoutPlacement.ScaleSizeForDpi(new Size(w, h), fromDpi, toDpi));

    [Fact]
    public void FlyoutForm_limita_largura_quando_linha_de_processos_e_longa()
    {
        using var form = new FlyoutForm();
        var longLine = new FlyoutLine("Mais CPU: ProcessoComNomeExtremamenteLongoParaEstourarLargura 45% · OutroProcessoMuitoLongoTambem 32% · TerceiroProcessoLongo 18%");
        form.SetLines([longLine], 1f, maxWidth: 320);
        Assert.True(form.ClientSize.Width <= 320);

        form.SetLines([longLine], 1f);
        Assert.True(form.ClientSize.Width <= FlyoutForm.MaxWidthLogical);
    }
}

public class PillFlyoutAndProcessSamplerTests
{
    private static void InvokeControlMethod(Control control, string methodName, params object[] args) =>
        typeof(Control).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(control, args);

    private static void InvokeFlyoutTimerTick(PillFlyout flyout, string fieldName)
    {
        var timer = (System.Windows.Forms.Timer)typeof(PillFlyout)
            .GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(flyout)!;
        typeof(System.Windows.Forms.Timer)
            .GetMethod("OnTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(timer, [EventArgs.Empty]);
    }

    [Fact]
    public void PillFlyout_descartado_antes_da_PillForm_nao_chama_Hide_nem_lanca_excecao()
    {
        int reads = 0;
        using var pill = new PillForm();
        pill.Show();
        var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; });
        var flyout = new PillFlyout(pill, sampler);

        int activityEvents = 0;
        flyout.ActivityChanged += () => activityEvents++;

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.True(flyout.IsActive);
        Assert.Equal(1, activityEvents);

        // Descarta o flyout antes da pílula, reproduzindo a ordem de TrayApp.ExitThreadCore().
        flyout.Dispose();
        activityEvents = 0;

        pill.Hide();
        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        InvokeControlMethod(pill, "OnMouseLeave", EventArgs.Empty);
        InvokeControlMethod(pill, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        pill.Dispose();

        var snap = new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]);
        flyout.Update(snap);
        flyout.UpdateError("erro");
        flyout.Dispose();

        Assert.Equal(0, activityEvents);
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public void PillFlyout_hover_curto_nao_inicia_ProcessSampler_mas_mantem_IsActive_no_aquecimento()
    {
        int reads = 0;
        using var pill = new PillForm();
        pill.Show();
        using var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; });
        using var flyout = new PillFlyout(pill, sampler);
        flyout.Update(new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]));

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.True(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));

        InvokeControlMethod(pill, "OnMouseLeave", EventArgs.Empty);
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public void PillFlyout_abrir_apos_timer_de_hover_inicia_ProcessSampler()
    {
        int reads = 0;
        using var sampled = new ManualResetEventSlim(false);
        using var pill = new PillForm();
        pill.Show();
        using var sampler = new ProcessSampler(() =>
        {
            Interlocked.Increment(ref reads);
            sampled.Set();
            return [];
        });
        using var flyout = new PillFlyout(pill, sampler);
        flyout.Update(new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]));

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));

        InvokeFlyoutTimerTick(flyout, "_show");
        Assert.True(flyout.IsVisible);
        Assert.True(sampler.IsRunning);
        Assert.True(sampled.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(Volatile.Read(ref reads) >= 1);
    }

    [Fact]
    public void ProcessSampler_Start_apos_Dispose_nao_cria_nem_agenda_timer()
    {
        int reads = 0;
        var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; }, periodMs: 20);
        sampler.Dispose();

        sampler.Start();
        Assert.False(sampler.IsRunning);
        Thread.Sleep(60);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public async Task ProcessSampler_Dispose_aguarda_callback_ativo_dentro_do_prazo()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var disposeStarted = new ManualResetEventSlim(false);

        var sampler = new ProcessSampler(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
            return [];
        }, disposeDrainTimeoutMs: 10_000, periodMs: 50);

        try
        {
            sampler.Start();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var disposeTask = Task.Factory.StartNew(() =>
            {
                disposeStarted.Set();
                return sampler.Dispose(10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(disposeStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(50);
            Assert.False(disposeTask.IsCompleted);

            release.Set();
            Assert.True(await disposeTask.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(sampler.IsRunning);
        }
        finally
        {
            release.Set();
            sampler.Dispose();
        }
    }

    [Fact]
    public void ProcessSampler_Dispose_retorna_falso_sem_travar_quando_callback_excede_limite()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var sampler = new ProcessSampler(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
            return [];
        }, disposeDrainTimeoutMs: 120, periodMs: 50);

        try
        {
            sampler.Start();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool drained = sampler.Dispose(120);
            sw.Stop();

            Assert.False(drained);
            Assert.False(sampler.IsRunning);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Dispose ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            release.Set();
        }

        // Dá tempo para o callback tardio concluir e sinalizar o evento sem lançar ObjectDisposedException.
        Thread.Sleep(50);
    }
}

public class TrayAppBalloonAndVisibilityTests
{
    [Fact]
    public void ComputeAnyUiVisible_conta_QuickPanel_ativo_mesmo_com_pilula_e_painel_ocultos()
    {
        Assert.True(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Active,
            panelVisible: false,
            FormWindowState.Normal,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: true));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Active,
            panelVisible: true,
            FormWindowState.Minimized,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: false));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Idle,
            panelVisible: false,
            FormWindowState.Normal,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: true));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Suspended,
            panelVisible: true,
            FormWindowState.Normal,
            pillVisible: true,
            flyoutActive: true,
            menuOpen: true,
            quickVisible: true));
    }

    [Fact]
    public void Balao_de_temperatura_apos_atualizacao_limpa_estado_e_nao_dispara_instalador()
    {
        TrayBalloonKind active = TrayBalloonKind.UpdateAvailable;

        // Com AutoCool ligado, o balão de alerta é apenas informativo e sobrescreve o balão de atualização.
        var (autoCoolKind, autoCoolText) = TrayApp.PrepareOverheatBalloon(92, 15, turboOn: true, autoCooled: true);
        active = autoCoolKind;
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.Contains("Troquei para o perfil Frio.", autoCoolText);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));

        // Com turbo já desligado, também limpa para None.
        active = TrayBalloonKind.UpdateAvailable;
        var (noTurboKind, noTurboText) = TrayApp.PrepareOverheatBalloon(90, 15, turboOn: false, autoCooled: false);
        active = noTurboKind;
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.DoesNotContain("Clique aqui", noTurboText);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));
    }

    [Fact]
    public void Balao_de_temperatura_com_turbo_ligado_e_consumido_no_clique_e_limpo_ao_fechar()
    {
        var (kind, text) = TrayApp.PrepareOverheatBalloon(94, 20, turboOn: true, autoCooled: false);
        Assert.Equal(TrayBalloonKind.OverheatAlert, kind);
        Assert.Contains("Clique aqui para trocar para o perfil Frio.", text);

        TrayBalloonKind active = kind;
        Assert.Equal(TrayBalloonKind.OverheatAlert, TrayApp.ConsumeBalloonClick(ref active));
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));

        // Fechar qualquer balão (BalloonTipClosed) zera o estado ativo.
        active = TrayBalloonKind.UpdateAvailable;
        TrayApp.ClearBalloon(ref active);
        Assert.Equal(TrayBalloonKind.None, active);

        active = TrayBalloonKind.OverheatAlert;
        TrayApp.ClearBalloon(ref active);
        Assert.Equal(TrayBalloonKind.None, active);
    }

    [Fact]
    public void PillForm_ColorFor_aplica_cores_de_aviso_por_metrica_e_suprime_bateria_na_tomada()
    {
        var thresholds = new MetricThresholds(
            CpuAlertCelsius: 80,
            GpuAlertCelsius: 80,
            RamAlertPercent: 85,
            LowBatteryAlertPercent: 20);

        // Faixa normal
        var normal = new PillState(Temp: 60, Cpu: 50, Gpu: 40, Ram: 70, Disk: 10, Battery: 50, GpuTemp: 60, BatteryPlugged: false);
        Assert.Equal(Theme.TempOk, PillForm.ColorFor(PillMetric.Temp, normal, thresholds));
        Assert.Equal(Theme.Gpu, PillForm.ColorFor(PillMetric.Gpu, normal, thresholds));
        Assert.Equal(Theme.Ram, PillForm.ColorFor(PillMetric.Ram, normal, thresholds));
        Assert.Equal(Theme.TempOk, PillForm.ColorFor(PillMetric.Battery, normal, thresholds));

        // Faixa de alerta intermediário (Warm)
        var warm = new PillState(Temp: 68, Cpu: 50, Gpu: 40, Ram: 78, Disk: 10, Battery: 25, GpuTemp: 68, BatteryPlugged: false);
        Assert.Equal(Theme.TempWarm, PillForm.ColorFor(PillMetric.Temp, warm, thresholds));
        Assert.Equal(Theme.TempWarm, PillForm.ColorFor(PillMetric.Gpu, warm, thresholds));
        Assert.Equal(Theme.TempWarm, PillForm.ColorFor(PillMetric.Ram, warm, thresholds));
        Assert.Equal(Theme.TempWarm, PillForm.ColorFor(PillMetric.Battery, warm, thresholds));

        // Faixa crítica (Hot)
        var hot = new PillState(Temp: 82, Cpu: 50, Gpu: 40, Ram: 90, Disk: 10, Battery: 15, GpuTemp: 85, BatteryPlugged: false);
        Assert.Equal(Theme.TempHot, PillForm.ColorFor(PillMetric.Temp, hot, thresholds));
        Assert.Equal(Theme.TempHot, PillForm.ColorFor(PillMetric.Gpu, hot, thresholds));
        Assert.Equal(Theme.TempHot, PillForm.ColorFor(PillMetric.Ram, hot, thresholds));
        Assert.Equal(Theme.TempHot, PillForm.ColorFor(PillMetric.Battery, hot, thresholds));

        // Na tomada, aviso de bateria baixa é suprimido mesmo em 15%.
        var plugged = hot with { BatteryPlugged = true };
        Assert.Equal(Theme.TempOk, PillForm.ColorFor(PillMetric.Battery, plugged, thresholds));

        // Sem limites extras configurados, GPU/RAM/Bateria mantêm as cores estáticas.
        Assert.Equal(Theme.Gpu, PillForm.ColorFor(PillMetric.Gpu, hot, MetricThresholds.Default));
        Assert.Equal(Theme.Ram, PillForm.ColorFor(PillMetric.Ram, hot, MetricThresholds.Default));
        Assert.Equal(Theme.TempOk, PillForm.ColorFor(PillMetric.Battery, hot, MetricThresholds.Default));
    }

    [Fact]
    public void FlyoutText_usa_limites_personalizados_em_Heat_e_Lines()
    {
        Assert.Equal("normal", FlyoutText.Heat(64.9, 80));
        Assert.Equal("quente", FlyoutText.Heat(65.0, 80));
        Assert.Equal("quente demais", FlyoutText.Heat(80.0, 80));

        var snap = new Snapshot(
            CpuUse: 35, CpuGHz: 2.8, CpuPerf: 100,
            Gpu: 55, Gpu3D: 50, GpuVideo: 5, GpuMem: 3e9,
            RamUsed: 29e9, RamTotal: 32e9,
            DiskActive: 10, DiskRead: 1e6, DiskWrite: 1e6, CFree: 200e9,
            Temps: [82],
            GpuTemp: 81,
            Battery: new BatteryTelemetry(HasBattery: true, Percent: 15, Plugged: false, Charging: false, SecondsLeft: 1200));

        var thresholds = new MetricThresholds(CpuAlertCelsius: 80, GpuAlertCelsius: 80, RamAlertPercent: 90, LowBatteryAlertPercent: 20);
        var lines = FlyoutText.Lines(snap, PowerService.ModeByName("Equilibrado"), background: false, thresholds: thresholds);

        var tempLine = Assert.Single(lines, l => l.Text.StartsWith("Temperatura:"));
        Assert.Contains("quente demais", tempLine.Text);
        Assert.Equal(Theme.TempHot, tempLine.TextColor);

        var gpuLine = Assert.Single(lines, l => l.Text.StartsWith("GPU NVIDIA:"));
        Assert.Contains("quente demais", gpuLine.Text);
        Assert.Equal(Theme.TempHot, gpuLine.TextColor);

        var ramLine = Assert.Single(lines, l => l.Text.StartsWith("RAM:"));
        Assert.Equal(Theme.TempHot, ramLine.TextColor);

        var batLine = Assert.Single(lines, l => l.Text.StartsWith("Bateria:"));
        Assert.Equal(Theme.TempHot, batLine.TextColor);

        // Na tomada, a linha de bateria não recebe cor de aviso.
        var pluggedLines = FlyoutText.Lines(snap with { Battery = snap.Battery! with { Plugged = true } }, null, false, thresholds: thresholds);
        Assert.Null(Assert.Single(pluggedLines, l => l.Text.StartsWith("Bateria:")).TextColor);
    }
}
