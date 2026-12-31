using System.Drawing;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class FlyoutAndQuickPanelWrapTests
{
    private static Snapshot MakeSnapshot(
        double[]? temps = null,
        double? gpuTemp = null,
        double gpuVideo = 0,
        double diskActive = 18,
        double diskRead = 20 * 1024 * 1024,
        double diskWrite = 22 * 1024 * 1024,
        double cFree = 84d * 1024 * 1024 * 1024) =>
        new(
            CpuUse: 78,
            CpuGHz: 3.85,
            CpuPerf: 120,
            Gpu: 91,
            Gpu3D: 91,
            GpuVideo: gpuVideo,
            GpuMem: 4e9,
            RamUsed: 9.1 * 1024 * 1024 * 1024,
            RamTotal: 14.9 * 1024 * 1024 * 1024,
            DiskActive: diskActive,
            DiskRead: diskRead,
            DiskWrite: diskWrite,
            CFree: cFree,
            Temps: temps ?? [88, 92],
            GpuTemp: gpuTemp);

    [Fact]
    public void DiskExtra_formata_taxa_e_espaco_livre_e_tolera_valores_ausentes()
    {
        double read = 20 * 1048576d;
        double write = 22 * 1048576d;
        double free84Gb = 84d * 1024 * 1024 * 1024;

        Assert.Equal("42 MB/s · 84 GB", DetailModel.DiskExtra(read, write, free84Gb));
        Assert.Equal("42 MB/s", DetailModel.DiskExtra(read, write, 0));
        Assert.Equal("42 MB/s", DetailModel.DiskExtra(read, write, double.NaN));
        Assert.Equal("84 GB livres", DetailModel.DiskExtra(0, 0, free84Gb));
        Assert.Equal("84 GB livres", DetailModel.DiskExtra(double.NaN, double.NaN, free84Gb));
        Assert.Equal("512 KB/s · 84 GB", DetailModel.DiskExtra(512 * 1024d, double.NaN, free84Gb));
        Assert.Equal("", DetailModel.DiskExtra(double.NaN, double.NaN, double.NaN));
        Assert.Equal("", DetailModel.DiskExtra(0, 0, 0));
    }

    [Fact]
    public void DetailModel_e_FlyoutText_preenchem_complemento_do_Disco_e_mantem_indisponivel_limpo()
    {
        var snap = MakeSnapshot(gpuTemp: 82, gpuVideo: 100);
        var model = DetailModel.From(snap, mode: null, background: true, "ligado (45 min restantes)");
        var diskRow = Assert.Single(model.Rows, r => r.Metric == PillMetric.Disk);
        Assert.Equal("42 MB/s · 84 GB", diskRow.Extra);

        var gpuRow = Assert.Single(model.Rows, r => r.Metric == PillMetric.Gpu);
        Assert.Equal("82 °C · vídeo 100%", gpuRow.Extra);

        var lines = FlyoutText.Lines(snap, mode: null, background: true);
        Assert.Contains(lines, l => l.Text == "Disco: 18% · 42 MB/s · 84 GB");

        // Quando Disco está indisponível (NaN), FlyoutText continua emitindo "Disco: –" sem NaN.
        var hiddenDisk = snap with { DiskActive = double.NaN, DiskRead = double.NaN, DiskWrite = double.NaN };
        var hiddenLines = FlyoutText.Lines(hiddenDisk, mode: null, background: false);
        Assert.Contains(hiddenLines, l => l.Text == "Disco: –");
        Assert.DoesNotContain("NaN", string.Join("\n", hiddenLines.Select(l => l.Text)));
    }

    [Fact]
    public void ComputeCardWidths_expande_ate_maxWidth_e_preserva_largura_minima_da_barra()
    {
        // Conteúdo curto mantém largura base (348 px).
        var (baseW, baseExtra) = FlyoutForm.ComputeCardWidths(
            baseWidth: 348,
            maxWidth: 380,
            padX: 18,
            headerRequiredInnerWidth: 220,
            zonesWidth: 160,
            measuredExtraWidth: 80,
            fixedMetricColumnsWidth: 122,
            minBarWidth: 48,
            minExtraWidth: 92);
        Assert.Equal(348, baseW);
        Assert.Equal(92, baseExtra);

        // Complemento longo (ex.: GPU NVIDIA) expande o cartão até 380 px sem esmagar a barra.
        var (expandedW, expandedExtra) = FlyoutForm.ComputeCardWidths(
            baseWidth: 348,
            maxWidth: 380,
            padX: 18,
            headerRequiredInnerWidth: 310,
            zonesWidth: 240,
            measuredExtraWidth: 155,
            fixedMetricColumnsWidth: 122,
            minBarWidth: 48,
            minExtraWidth: 92);
        Assert.InRange(expandedW, 349, 380);
        Assert.Equal(155, expandedExtra);
        Assert.True(expandedW - 36 - 122 - expandedExtra >= 48);

        // Monitor estreito (maxWidth = 300): limita o complemento para preservar a barra mínima de 48 px.
        var (clampedW, clampedExtra) = FlyoutForm.ComputeCardWidths(
            baseWidth: 348,
            maxWidth: 300,
            padX: 18,
            headerRequiredInnerWidth: 330,
            zonesWidth: 260,
            measuredExtraWidth: 160,
            fixedMetricColumnsWidth: 122,
            minBarWidth: 48,
            minExtraWidth: 92);
        Assert.Equal(300, clampedW);
        Assert.Equal(300 - 36 - 122 - 48, clampedExtra);
        Assert.True(clampedW - 36 - 122 - clampedExtra >= 48);
    }

    [Fact]
    public void MeasureWrappedHeight_cresce_com_texto_longo_e_respeita_teto_de_3_linhas()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = Theme.UiFont(12f, FontStyle.Regular, GraphicsUnit.Pixel);

        int oneLine = FlyoutForm.MeasureWrappedHeight(g, "ligado", font, maxWidth: 220, minHeight: 16);
        int multiLine = FlyoutForm.MeasureWrappedHeight(
            g,
            "ffmpeg 44% · chrome 21% · Code 11%",
            font,
            maxWidth: 160,
            minHeight: 16);
        int veryLong = FlyoutForm.MeasureWrappedHeight(
            g,
            "erro na leitura dos sensores térmicos via WMI e NVML com mensagem extensa repetida várias vezes para ultrapassar três linhas completas no rodapé do cartão de detalhes",
            font,
            maxWidth: 160,
            minHeight: 16);

        Assert.True(multiLine > oneLine, $"Esperava múltiplas linhas ({multiLine}) > uma linha ({oneLine}).");
        Assert.True(veryLong >= multiLine);

        int maxThreeLines = (int)Math.Ceiling(font.GetHeight(g) * FlyoutForm.MaxInfoLines) + 2;
        Assert.True(veryLong <= maxThreeLines, $"Altura medida ({veryLong}) excedeu o teto de 3 linhas ({maxThreeLines}).");
    }

    [Theory]
    [InlineData(1.0f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    public void FlyoutForm_expande_altura_com_rodape_quebrado_e_respeita_limites_em_MultiDpi(float scale)
    {
        using var form = new FlyoutForm();
        int maxWidth = FlyoutForm.ComputeMaxWidth(scale, 1920);

        var shortSnap = MakeSnapshot(temps: [54], gpuTemp: null, gpuVideo: 0);
        var shortModel = DetailModel.From(shortSnap, PowerService.ModeByName("Frio"), background: false, "");
        var shortLines = FlyoutText.Lines(shortSnap, PowerService.ModeByName("Frio"), background: false);

        form.SetContent(shortModel, shortLines, scale, maxWidth, DockEdges.None, Size.Empty);
        int shortHeight = form.ClientSize.Height;

        var topApps = new TopApps(
            Cpu: [new("ffmpeg", 44, 0, 0), new("chrome", 21, 0, 0), new("VisualStudioCode", 11, 0, 0)],
            Memory: [new("chrome", 0, 4_200_000_000, 0), new("Code", 0, 1_800_000_000, 0), new("docker-desktop", 0, 1_100_000_000, 0)],
            Disk: [new("ffmpeg", 0, 0, 24 * 1048576d), new("chrome", 0, 0, 12 * 1048576d), new("MsMpEng", 0, 0, 6 * 1048576d)]);

        var richSnap = MakeSnapshot(temps: [88, 92, 85], gpuTemp: 82, gpuVideo: 100);
        var richModel = DetailModel.From(
            richSnap,
            mode: null,
            background: true,
            "ligado (45 min restantes)",
            auto: true,
            top: topApps,
            sensorError: "NVML indisponível após reinicialização do driver de vídeo",
            autoState: AutoModeState.Active,
            autoReason: new AutoModeDecision(PowerService.ModeByName("Frio"), AutoModeTrigger.ThermalProtection).FormatReason());
        var richLines = FlyoutText.Lines(
            richSnap,
            mode: null,
            background: true,
            auto: true,
            top: topApps,
            sensorError: "NVML indisponível após reinicialização do driver de vídeo",
            autoState: AutoModeState.Active,
            autoReason: "proteção térmica");

        form.SetContent(richModel, richLines, scale, maxWidth, DockEdges.None, Size.Empty);

        Assert.True(form.ClientSize.Width <= maxWidth, $"Largura {form.ClientSize.Width} excedeu o limite {maxWidth} na escala {scale}.");
        Assert.True(form.ClientSize.Height > shortHeight, $"Altura ({form.ClientSize.Height}) deveria crescer acima da versão curta ({shortHeight}).");

        // Temperatura indisponível também respeita o limite de largura.
        var unavailableSnap = MakeSnapshot(temps: [], gpuTemp: 82, gpuVideo: 100);
        var unavailableModel = DetailModel.From(unavailableSnap, mode: null, background: false, "");
        var unavailableLines = FlyoutText.Lines(unavailableSnap, mode: null, background: false);
        form.SetContent(unavailableModel, unavailableLines, scale, maxWidth, DockEdges.None, Size.Empty);
        Assert.True(form.ClientSize.Width <= maxWidth);

        // Respeita limite de altura da área de trabalho.
        int heightCap = (int)Math.Round(220 * scale);
        form.SetContent(richModel, richLines, scale, maxWidth, DockEdges.None, Size.Empty, maxHeight: heightCap);
        Assert.True(form.ClientSize.Height <= heightCap);
    }

    [Fact]
    public void ComputeModeCaptionMaxWidth_subtrai_padding_temperatura_e_margens_com_piso()
    {
        Assert.Equal(300, QuickPanel.ComputeModeCaptionMaxWidth(
            panelMaxBodyWidth: 380,
            panelPaddingHorizontal: 24,
            temperatureWidth: 40,
            captionMarginHorizontal: 8,
            temperatureMarginHorizontal: 8,
            minWidth: 80));

        Assert.Equal(80, QuickPanel.ComputeModeCaptionMaxWidth(
            panelMaxBodyWidth: 140,
            panelPaddingHorizontal: 24,
            temperatureWidth: 60,
            captionMarginHorizontal: 8,
            temperatureMarginHorizontal: 8,
            minWidth: 80));
    }

    [Fact]
    public void QuickPanel_atualiza_ModeCaption_MaximumSize_em_temperatura_borda_e_DPI_e_quebra_sem_sobrepor()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        _ = panel.Handle;

        int initialMax = panel.ModeCaptionLabel.MaximumSize.Width;
        Assert.True(initialMax > 0, "ModeCaptionLabel.MaximumSize.Width deve ser vinculado na criação.");

        string? reason = new AutoModeDecision(PowerService.ModeByName("Frio"), AutoModeTrigger.ThermalProtection).FormatReason();
        panel.SetState(current: null, background: false, auto: true, autoState: AutoModeState.Active, autoReason: reason);
        panel.SetShortcuts(displayOff: null, cycleMode: "Ctrl+Alt+M", quickPanel: null);
        panel.SetTemperature(92, MetricThresholds.Default);
        panel.PerformLayout();

        int withTempMax = panel.ModeCaptionLabel.MaximumSize.Width;
        Assert.True(withTempMax > 0 && withTempMax < initialMax, $"Esperava redução de MaximumSize ao exibir temperatura ({withTempMax} < {initialMax}).");

        // Caption longa quebra em múltiplas linhas, não sobrepõe a temperatura e não excede LogicalMaxWidth (380).
        int singleLineH = TextRenderer.MeasureText("Modo de energia", panel.ModeCaptionLabel.Font).Height;
        Assert.True(panel.ModeCaptionLabel.Height > singleLineH, "Caption longa deveria quebrar em mais de uma linha.");
        Assert.True(panel.ModeCaptionLabel.Right <= panel.TemperatureLabel.Left,
            $"Caption ({panel.ModeCaptionLabel.Right}) sobrepôs a temperatura ({panel.TemperatureLabel.Left}).");
        Assert.True(panel.Width <= panel.MaximumSize.Width);

        // Troca de borda mantém o limite coerente.
        panel.SetEdge(DockEdges.Top);
        Assert.Equal(withTempMax, panel.ModeCaptionLabel.MaximumSize.Width);

        // Reescala para 125% (120 DPI) e 150% (144 DPI): MaximumSize cresce proporcionalmente e volta em 96 DPI.
        panel.RescaleDpi(96, 120);
        int dpi120Max = panel.ModeCaptionLabel.MaximumSize.Width;
        Assert.True(dpi120Max > withTempMax, $"Esperava MaximumSize maior em 120 DPI ({dpi120Max} > {withTempMax}).");

        panel.RescaleDpi(120, 144);
        int dpi144Max = panel.ModeCaptionLabel.MaximumSize.Width;
        Assert.True(dpi144Max > dpi120Max, $"Esperava MaximumSize maior em 144 DPI ({dpi144Max} > {dpi120Max}).");

        panel.RescaleDpi(144, 96);
        int restored96Max = panel.ModeCaptionLabel.MaximumSize.Width;
        Assert.InRange(restored96Max, withTempMax - 4, withTempMax + 4);
    }
}
