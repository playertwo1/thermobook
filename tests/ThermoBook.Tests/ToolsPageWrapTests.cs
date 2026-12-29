using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class ToolsPageWrapTests
{
    private sealed class TempRegistryRoot : IDisposable
    {
        private readonly string _subKeyPath = $@"Software\ThermoBookTest\Wrap_{Guid.NewGuid():N}";
        public RegistryKey Key { get; }

        public TempRegistryRoot() => Key = Registry.CurrentUser.CreateSubKey(_subKeyPath);

        public void Dispose()
        {
            Key.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_subKeyPath, throwOnMissingSubKey: false);
        }
    }

    private static ToolsPage CreateToolsPage(
        Dictionary<string, int?>? backup = null,
        RegistryKey? root = null,
        Func<IReadOnlyList<BloatApp>>? listApps = null,
        Func<string>? defenderStatus = null,
        Func<CleanupSchedule?>? getSchedule = null) =>
        new(
            backup ?? [],
            _ => { },
            root: root,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: listApps ?? (() => []),
            removeApp: _ => Task.CompletedTask,
            defenderStatus: defenderStatus ?? (() => "Defender ativo, proteção em tempo real ligada."),
            confirm: _ => true,
            getSchedule: getSchedule ?? (() => CleanupSchedule.Default),
            setSchedule: _ => { },
            readLog: () => null);

    [Theory]
    [InlineData(800, 24, 6, 770)]
    [InlineData(1400, 24, 0, 1376)]
    [InlineData(140, 24, 15, 120)]
    [InlineData(0, 24, 15, 120)]
    public void ComputeWrapWidth_respeita_padding_margem_e_piso_de_120px(int viewport, int paddingH, int marginH, int expected)
    {
        Assert.Equal(expected, ToolsPage.ComputeWrapWidth(viewport, paddingH, marginH));
    }

    [Fact]
    public void UpdateWrap_e_RescaleDpi_respeitam_viewport_em_820x600_1040x680_e_1400x800()
    {
        using var root = new TempRegistryRoot();
        using var tools = CreateToolsPage(root: root.Key);
        using var settings = new Panel();
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, tools, settings, _ => []);

        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Tools);

        tools.UpdateWrap(force: true);
        tools.PerformLayout();
        tools.ListPanel.PerformLayout();

        // Linha de agendamento usa Theme.WrapRow; ActionRows e appsNoteRow usam GrowAndShrink + WrapContents.
        Assert.True(tools.ScheduleRow.WrapContents);
        Assert.True(tools.ScheduleRow.AutoSize);
        Assert.Equal(AutoSizeMode.GrowAndShrink, tools.ScheduleRow.AutoSizeMode);
        Assert.Contains(tools.ScheduleRow, tools.WrapRows);
        Assert.Equal(7, tools.WrapRows.Count); // scheduleRow + appsNoteRow + 5 ActionRows
        Assert.Equal(3, tools.Separators.Count);
        Assert.All(tools.WrapRows, row =>
        {
            Assert.True(row.WrapContents);
            Assert.True(row.AutoSize);
            Assert.Equal(AutoSizeMode.GrowAndShrink, row.AutoSizeMode);
        });

        AssertBoundsWithinViewport(tools);
        Assert.False(tools.ListPanel.HorizontalScroll.Visible);

        // 150% DPI (96 -> 144)
        tools.RescaleDpi(96, 144);
        tools.PerformLayout();
        tools.ListPanel.PerformLayout();
        AssertBoundsWithinViewport(tools);
        Assert.False(tools.ListPanel.HorizontalScroll.Visible);

        // 200% DPI (144 -> 192)
        tools.RescaleDpi(144, 192);
        tools.PerformLayout();
        tools.ListPanel.PerformLayout();
        AssertBoundsWithinViewport(tools);
        Assert.False(tools.ListPanel.HorizontalScroll.Visible);

        // 1040x680 e 1400x800 (sem limite de monitor virtual no CI): notas, status inline, linhas, separadores e rodapé expandem além de 640/620/420 px.
        using var larga = CreateToolsPage(root: root.Key);
        larga.Size = new Size(1040, 680);
        larga.ListPanel.Size = new Size(1040, 680);
        larga.BottomBar.Size = new Size(1040, 40);
        larga.UpdateWrap(force: true);
        AssertBoundsWithinViewport(larga);

        larga.Size = new Size(1400, 800);
        larga.ListPanel.Size = new Size(1400, 800);
        larga.BottomBar.Size = new Size(1400, 40);
        larga.UpdateWrap(force: true);
        AssertBoundsWithinViewport(larga);

        Assert.True(larga.ScheduleLast.MaximumSize.Width > 640);
        Assert.True(larga.AppsNote.MaximumSize.Width > 640);
        Assert.True(larga.CleanStatus.MaximumSize.Width > 420);
        Assert.True(larga.ScheduleStatus.MaximumSize.Width > 420);
        Assert.True(larga.TweaksStatus.MaximumSize.Width > 420);
        Assert.True(larga.TrimStatus.MaximumSize.Width > 420);
        Assert.True(larga.AppsStatus.MaximumSize.Width > 420);
        Assert.All(larga.WrapRows, row => Assert.True(row.MaximumSize.Width > 640));
        Assert.All(larga.Separators, sep => Assert.True(sep.Width > 620));
        Assert.True(larga.DefenderLabel.MaximumSize.Width > 640);

        // Encolher novamente para viewport estreito reduz todos os limites sem exceder o viewport.
        using var estreita = CreateToolsPage(root: root.Key);
        estreita.Size = new Size(280, 600);
        estreita.ListPanel.Size = new Size(280, 600);
        estreita.BottomBar.Size = new Size(280, 40);
        estreita.UpdateWrap(force: true);
        AssertBoundsWithinViewport(estreita);
    }

    [Fact]
    public void ShowApps_e_RefreshApplied_aplicam_wrap_em_DeliveryOptimization_e_AppBoxes_dinamicos()
    {
        using var root = new TempRegistryRoot();
        var deliveryTweak = Tweaks.All.Single(t => t.Machine);
        Assert.True(Tweaks.ApplyMachine(root.Key));

        using var tools = CreateToolsPage(root: root.Key);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, tools, new Panel(), _ => []);
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Tools);
        tools.UpdateWrap(force: true);

        var deliveryBox = tools.TweakBoxes[deliveryTweak];
        Assert.EndsWith(" (aplicado)", deliveryBox.Text);

        int viewportW = tools.ListPanel.ClientSize.Width;
        int expectedDeliveryMax = ToolsPage.ComputeWrapWidth(viewportW, tools.ListPanel.Padding.Horizontal, deliveryBox.Margin.Horizontal);
        Assert.Equal(expectedDeliveryMax, deliveryBox.MaximumSize.Width);
        Assert.InRange(deliveryBox.MaximumSize.Width, 120, viewportW);

        // Carrega apps pré-instalados com nomes longos dinamicamente via ShowApps.
        var longApps = new[]
        {
            new BloatApp("LongApp1", "Aplicativo pré-instalado com nome extremamente longo para validar quebra automática de linha no viewport", "LongApp1_1.0"),
            new BloatApp("LongApp2", "Outro utilitário pré-instalado com descrição extensa para testar rolagem horizontal", "LongApp2_1.0"),
        };
        tools.ShowApps(longApps);
        tools.PerformLayout();
        tools.ListPanel.PerformLayout();

        int viewportAfterApps = tools.ListPanel.ClientSize.Width;
        Assert.Equal(2, tools.AppBoxes.Count);
        foreach (var (_, box) in tools.AppBoxes)
        {
            int expectedBoxMax = ToolsPage.ComputeWrapWidth(viewportAfterApps, tools.ListPanel.Padding.Horizontal, box.Margin.Horizontal);
            Assert.Equal(expectedBoxMax, box.MaximumSize.Width);
            Assert.InRange(box.MaximumSize.Width, 120, viewportAfterApps);
        }
        Assert.False(tools.ListPanel.HorizontalScroll.Visible);

        // Redimensionar para largura maior atualiza também os AppBoxes já criados.
        using var larga = CreateToolsPage(root: root.Key);
        larga.Size = new Size(600, 600);
        larga.ListPanel.Size = new Size(600, 600);
        larga.UpdateWrap(force: true);
        larga.ShowApps(longApps);
        larga.Size = new Size(1400, 800);
        larga.ListPanel.Size = new Size(1400, 800);
        larga.UpdateWrap(force: true);
        int wideViewportW = larga.ListPanel.ClientSize.Width;
        foreach (var (_, box) in larga.AppBoxes)
        {
            int expectedWideMax = ToolsPage.ComputeWrapWidth(wideViewportW, larga.ListPanel.Padding.Horizontal, box.Margin.Horizontal);
            Assert.Equal(expectedWideMax, box.MaximumSize.Width);
            Assert.True(box.MaximumSize.Width > 640);
        }
    }

    [Fact]
    public async Task Rodape_Defender_respeita_largura_com_e_sem_botao_de_retry()
    {
        using var root = new TempRegistryRoot();
        using var tools = CreateToolsPage(
            root: root.Key,
            defenderStatus: () => throw new InvalidOperationException("WMI indisponível"));

        tools.Size = new Size(820, 600);
        tools.BottomBar.Size = new Size(820, 40);
        tools.UpdateWrap(force: true);

        int expected820 = ToolsPage.ComputeWrapWidth(
            tools.BottomBar.ClientSize.Width,
            tools.BottomBar.Padding.Horizontal,
            tools.DefenderLabel.Margin.Horizontal);
        Assert.Equal(expected820, tools.DefenderLabel.MaximumSize.Width);

        // Falha no Defender adiciona o botão de retry ao rodapé; o limite de quebra continua vinculado ao viewport do rodapé.
        await tools.LoadDefenderAsync();
        Assert.True(tools.RetryDefenderButton.Visible);
        Assert.True(tools.BottomBar.Controls.Contains(tools.RetryDefenderButton));

        tools.Size = new Size(1400, 800);
        tools.BottomBar.Size = new Size(1400, 40);
        tools.UpdateWrap(force: true);

        int expected1400 = ToolsPage.ComputeWrapWidth(
            tools.BottomBar.ClientSize.Width,
            tools.BottomBar.Padding.Horizontal,
            tools.DefenderLabel.Margin.Horizontal);
        Assert.Equal(expected1400, tools.DefenderLabel.MaximumSize.Width);
        Assert.True(tools.DefenderLabel.MaximumSize.Width > 640);
    }

    [Fact]
    public void UpdateWrap_e_RescaleDpi_escalam_e_limitam_largura_dos_controles_de_agendamento()
    {
        using var root = new TempRegistryRoot();
        using var tools = CreateToolsPage(root: root.Key);
        tools.Size = new Size(1000, 600);
        tools.ListPanel.Size = new Size(1000, 600);
        tools.UpdateWrap(force: true);

        int kind96 = tools.ScheduleKind.Width;
        int day96 = tools.ScheduleDay.Width;
        int hour96 = tools.ScheduleHour.Width;
        int minute96 = tools.ScheduleMinute.Width;

        // 150% DPI (96 -> 144)
        tools.RescaleDpi(96, 144);
        Assert.Equal(144, tools.CurrentDpi);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 144), tools.ScheduleKind.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 144), tools.ScheduleDay.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleNumberMaxWidth, 144), tools.ScheduleHour.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleNumberMaxWidth, 144), tools.ScheduleMinute.Width);
        Assert.True(tools.ScheduleKind.Width > kind96);
        Assert.True(tools.ScheduleDay.Width > day96);
        Assert.True(tools.ScheduleHour.Width > hour96);
        Assert.True(tools.ScheduleMinute.Width > minute96);

        // 200% DPI (144 -> 192)
        tools.RescaleDpi(144, 192);
        Assert.Equal(192, tools.CurrentDpi);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 192), tools.ScheduleKind.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 192), tools.ScheduleDay.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleNumberMaxWidth, 192), tools.ScheduleHour.Width);
        Assert.Equal(Theme.Scale(ToolsPage.ScheduleNumberMaxWidth, 192), tools.ScheduleMinute.Width);

        // Viewport estreito limita os combos abaixo do teto escalado sem ativar rolagem horizontal.
        tools.Size = new Size(260, 600);
        tools.ListPanel.Size = new Size(260, 600);
        tools.UpdateWrap(force: true);
        int extraH = tools.ScheduleRow.Margin.Horizontal + tools.ScheduleRow.Padding.Horizontal;
        int expectedComboCap = ToolsPage.ComputeWrapWidth(
            tools.ListPanel.ClientSize.Width,
            tools.ListPanel.Padding.Horizontal,
            tools.ScheduleKind.Margin.Horizontal + extraH);
        Assert.Equal(expectedComboCap, tools.ScheduleKind.Width);
        Assert.Equal(expectedComboCap, tools.ScheduleDay.Width);
        Assert.True(tools.ScheduleKind.Width < Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 192));
        Assert.True(tools.ScheduleDay.Width < Theme.Scale(ToolsPage.ScheduleComboMaxWidth, 192));
        Assert.True(tools.ScheduleHour.Width <= tools.ListPanel.ClientSize.Width);
        Assert.True(tools.ScheduleMinute.Width <= tools.ListPanel.ClientSize.Width);
        Assert.False(tools.ListPanel.HorizontalScroll.Visible);
    }

    private static void AssertBoundsWithinViewport(ToolsPage tools)
    {
        int viewportW = tools.ListPanel.ClientSize.Width;
        int padH = tools.ListPanel.Padding.Horizontal;
        Assert.True(viewportW > 0);

        foreach (var label in tools.WrapLabels)
        {
            int extraH = label.Parent is FlowLayoutPanel parent && parent != tools.ListPanel
                ? parent.Margin.Horizontal + parent.Padding.Horizontal
                : 0;
            int expected = ToolsPage.ComputeWrapWidth(viewportW, padH, label.Margin.Horizontal + extraH);
            Assert.Equal(expected, label.MaximumSize.Width);
            Assert.InRange(label.MaximumSize.Width, 120, Math.Max(120, viewportW));
        }

        foreach (var check in tools.WrapChecks)
        {
            int expected = ToolsPage.ComputeWrapWidth(viewportW, padH, check.Margin.Horizontal);
            Assert.Equal(expected, check.MaximumSize.Width);
            Assert.InRange(check.MaximumSize.Width, 120, Math.Max(120, viewportW));
        }

        foreach (var row in tools.WrapRows)
        {
            int expected = ToolsPage.ComputeWrapWidth(viewportW, padH, row.Margin.Horizontal);
            Assert.Equal(expected, row.MaximumSize.Width);
            Assert.InRange(row.MaximumSize.Width, 120, Math.Max(120, viewportW));
        }

        foreach (var sep in tools.Separators)
        {
            int expected = ToolsPage.ComputeWrapWidth(viewportW, padH, sep.Margin.Horizontal);
            Assert.Equal(expected, sep.Width);
            Assert.InRange(sep.Width, 120, Math.Max(120, viewportW));
        }

        int bottomW = tools.BottomBar.ClientSize.Width;
        if (bottomW > 0)
        {
            int expectedDefender = ToolsPage.ComputeWrapWidth(bottomW, tools.BottomBar.Padding.Horizontal, tools.DefenderLabel.Margin.Horizontal);
            Assert.Equal(expectedDefender, tools.DefenderLabel.MaximumSize.Width);
            Assert.InRange(tools.DefenderLabel.MaximumSize.Width, 120, Math.Max(120, bottomW));
        }
    }
}
