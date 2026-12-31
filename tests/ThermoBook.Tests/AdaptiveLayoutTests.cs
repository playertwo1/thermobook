using ThermoBook.Services;

namespace ThermoBook.Tests;

public class AdaptiveLayoutTests
{
    private static Snapshot SampleSnapshot(double diskActive = 18, double diskRead = 30 * 1024 * 1024, double diskWrite = 12.5 * 1024 * 1024, double cFree = 82e9) =>
        new(
            CpuUse: 35,
            CpuGHz: 3.25,
            CpuPerf: 110,
            Gpu: 22,
            Gpu3D: 20,
            GpuVideo: 5,
            GpuMem: 2e9,
            RamUsed: 9.1e9,
            RamTotal: 16e9,
            DiskActive: diskActive,
            DiskRead: diskRead,
            DiskWrite: diskWrite,
            CFree: cFree,
            Temps: [54, 60]);

    [Fact]
    public void FormatDiskExtra_formata_taxa_e_espaco_livre_e_lida_com_valores_ausentes()
    {
        string full = DetailModel.FormatDiskExtra(30 * 1024 * 1024, 12.5 * 1024 * 1024, 82e9);
        Assert.Contains("MB/s", full, StringComparison.Ordinal);
        Assert.Contains("C:", full, StringComparison.Ordinal);
        Assert.Contains("livre", full, StringComparison.Ordinal);

        string idleRate = DetailModel.FormatDiskExtra(0, 0, 82e9);
        Assert.DoesNotContain("KB/s", idleRate, StringComparison.Ordinal);
        Assert.StartsWith("C:", idleRate, StringComparison.Ordinal);

        string noFree = DetailModel.FormatDiskExtra(512 * 1024, 0, double.NaN);
        Assert.Equal("512 KB/s", noFree);

        Assert.Equal("", DetailModel.FormatDiskExtra(double.NaN, double.NaN, double.NaN));
    }

    [Fact]
    public void DetailModel_e_FlyoutText_incluem_complemento_de_disco_quando_disponivel_e_preservam_traco_quando_NaN()
    {
        var active = SampleSnapshot();
        var model = DetailModel.From(active, null, false, "");
        var diskRow = Assert.Single(model.Rows, r => r.Metric == PillMetric.Disk);
        Assert.Contains("MB/s", diskRow.Extra, StringComparison.Ordinal);
        Assert.Contains("livre", diskRow.Extra, StringComparison.Ordinal);

        var lines = FlyoutText.Lines(active, null, false);
        Assert.Contains(lines, l => l.Text.StartsWith("Disco: 18% · ", StringComparison.Ordinal) && l.Text.Contains("livre", StringComparison.Ordinal));

        var hiddenDisk = SampleSnapshot(diskActive: double.NaN, diskRead: double.NaN, diskWrite: double.NaN, cFree: 100e9);
        var hiddenLines = FlyoutText.Lines(hiddenDisk, null, false);
        Assert.Contains(hiddenLines, l => l.Text == "Disco: –");
    }

    [Fact]
    public void ComputeCardAndExtraWidth_expande_ate_limite_e_preserva_largura_minima_da_barra()
    {
        const int defaultCard = 348;
        const int maxCard = 380;
        const int fixedPrefix = 36 + 22 + 50 + 4 + 38; // 150
        const int minBar = 52;
        const int defaultExtra = 106;

        // Complemento curto mantém largura padrão
        var (wShort, extraShort) = FlyoutForm.ComputeCardAndExtraWidth(defaultCard, maxCard, 90, fixedPrefix, minBar, defaultExtra);
        Assert.Equal(defaultCard, wShort);
        Assert.Equal(defaultExtra, extraShort);

        // Complemento médio expande o cartão até acomodar sem comprimir a barra
        var (wMed, extraMed) = FlyoutForm.ComputeCardAndExtraWidth(defaultCard, maxCard, 165, fixedPrefix, minBar, defaultExtra);
        Assert.Equal(367, wMed);
        Assert.Equal(165, extraMed);
        Assert.True(wMed - fixedPrefix - extraMed >= minBar);

        // Complemento muito longo limita o cartão a maxCard e preserva minBar
        var (wLong, extraLong) = FlyoutForm.ComputeCardAndExtraWidth(defaultCard, maxCard, 260, fixedPrefix, minBar, defaultExtra);
        Assert.Equal(maxCard, wLong);
        Assert.Equal(maxCard - fixedPrefix - minBar, extraLong);
        Assert.True(wLong - fixedPrefix - extraLong >= minBar);
    }

    [Fact]
    public void ComputeWrappedInfoHeight_cresce_para_multiplas_linhas_e_limita_ao_teto()
    {
        // Linha única usa altura mínima
        Assert.Equal(21, FlyoutForm.ComputeWrappedInfoHeight(measuredHeight: 14, minLineHeight: 21, lineHeight: 15, maxLines: 3, verticalGap: 4));

        // Duas linhas expandem
        Assert.Equal(34, FlyoutForm.ComputeWrappedInfoHeight(measuredHeight: 30, minLineHeight: 21, lineHeight: 15, maxLines: 3, verticalGap: 4));

        // Texto de 5 linhas é limitado a 3 linhas + espaçamento (49)
        Assert.Equal(49, FlyoutForm.ComputeWrappedInfoHeight(measuredHeight: 75, minLineHeight: 21, lineHeight: 15, maxLines: 3, verticalGap: 4));
    }

    [Fact]
    public void ComputeModeCaptionMaxWidth_desconta_temperatura_e_margens_com_piso_seguro()
    {
        int w = QuickPanel.ComputeModeCaptionMaxWidth(
            maxPanelBodyWidth: 380,
            horizontalPadding: 24,
            temperatureWidth: 34,
            captionMarginHorizontal: 8,
            temperatureMarginHorizontal: 8);
        Assert.Equal(306, w);

        // Largura muito pequena respeita o piso de 60 px
        Assert.Equal(60, QuickPanel.ComputeModeCaptionMaxWidth(100, 24, 50, 8, 8));
    }
}
