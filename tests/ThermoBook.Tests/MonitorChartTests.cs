using System.Drawing;
using ThermoBook;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class MonitorChartTests
{
    [Theory]
    [InlineData(240f, 90f, 38f, 16f)]
    [InlineData(360f, 135f, 57f, 24f)]
    [InlineData(480f, 180f, 76f, 32f)]
    public void ComputeGraphLayout_reserva_calhas_para_eixos_Y_e_X_em_100_150_e_200_dpi(
        float width, float height, float leftGutter, float bottomGutter)
    {
        var layout = MainForm.ComputeGraphLayout(width, height, leftGutter, bottomGutter, topPadding: 4f, rightPadding: 4f);

        Assert.Equal(leftGutter, layout.PlotRect.Left, precision: 3);
        Assert.Equal(4f, layout.PlotRect.Top, precision: 3);
        Assert.Equal(width - leftGutter - 4f, layout.PlotRect.Width, precision: 3);
        Assert.Equal(height - bottomGutter - 4f, layout.PlotRect.Height, precision: 3);
        Assert.True(layout.PlotRect.Right <= width);
        Assert.True(layout.PlotRect.Bottom <= height - bottomGutter + 0.01f);
    }

    [Fact]
    public void ComputeGraphLayout_nao_produz_dimensoes_negativas_em_controle_muito_pequeno()
    {
        var layout = MainForm.ComputeGraphLayout(18f, 16f, leftGutter: 50f, bottomGutter: 30f);

        Assert.True(layout.PlotRect.Width >= 1f);
        Assert.True(layout.PlotRect.Height >= 1f);
        Assert.True(layout.PlotRect.Left >= 0f);
        Assert.True(layout.PlotRect.Top >= 0f);
    }

    [Fact]
    public void ValueToPlotY_mapeia_limiares_de_temperatura_75_e_90_e_escala_percentual()
    {
        var plot = new RectangleF(40f, 4f, 200f, 103f); // usableH = 100

        float yMin = MainForm.ValueToPlotY(30, 30, 100, plot);
        float yMax = MainForm.ValueToPlotY(100, 30, 100, plot);
        float y75 = MainForm.ValueToPlotY(75, 30, 100, plot);
        float y90 = MainForm.ValueToPlotY(90, 30, 100, plot);

        Assert.Equal(plot.Bottom - 1f, yMin, precision: 2);
        Assert.Equal(plot.Top + 2f, yMax, precision: 2);
        Assert.True(yMax < y90 && y90 < y75 && y75 < yMin);

        // Verifica que os limiares canônicos batem com DESIGN.md / TrayIconRenderer.
        Assert.Equal(2, MainForm.TempThresholds.Length);
        Assert.Equal(75, MainForm.TempThresholds[0].Value);
        Assert.Equal(Theme.TempWarm, MainForm.TempThresholds[0].Color);
        Assert.Equal(90, MainForm.TempThresholds[1].Value);
        Assert.Equal(Theme.TempHot, MainForm.TempThresholds[1].Color);

        // Valores fora da faixa são limitados ao retângulo de plotagem.
        Assert.Equal(yMin, MainForm.ValueToPlotY(-10, 30, 100, plot), precision: 2);
        Assert.Equal(yMax, MainForm.ValueToPlotY(120, 30, 100, plot), precision: 2);

        // Escala 0-100% para demais cartões.
        float y50Pct = MainForm.ValueToPlotY(50, 0, 100, plot);
        Assert.Equal(plot.Top + 2f + 50f, y50Pct, precision: 2);
    }

    [Fact]
    public void ComputeStats_e_FormatMinMaxBadge_batem_com_FormatGraphSummary_no_ao_vivo_e_24h()
    {
        double[] live = [double.NaN, 44.2, 87.9, 61.0, double.PositiveInfinity];
        var liveStats = MainForm.ComputeLiveStats(live);
        Assert.True(liveStats.HasData);
        Assert.Equal(3, liveStats.Count);
        Assert.Equal("Mín 44 °C · Máx 88 °C", MainForm.FormatMinMaxBadge(liveStats, " °C"));

        string liveSummary = MainForm.FormatGraphSummary("Temperatura", " °C", live, null);
        Assert.Contains("mínimo 44 °C", liveSummary);
        Assert.Contains("máximo 88 °C", liveSummary);

        var t0 = new DateTime(2026, 4, 18, 12, 0, 0);
        IReadOnlyList<(DateTime Time, double Value)>[] segments =
        [
            [(t0.AddHours(-3), 12.0), (t0.AddHours(-2), double.NaN)],
            [(t0.AddHours(-1), 91.4)],
        ];
        var dayStats = MainForm.ComputeDayStats(segments);
        Assert.True(dayStats.HasData);
        Assert.Equal(2, dayStats.Count);
        Assert.Equal("Mín 12% · Máx 91%", MainForm.FormatMinMaxBadge(dayStats, "%"));

        string daySummary = MainForm.FormatGraphSummary("Processador", "%", [], [segments[0].ToList(), segments[1].ToList()], dayActive: true);
        Assert.Contains("mínimo 12%", daySummary);
        Assert.Contains("máximo 91%", daySummary);

        Assert.Null(MainForm.FormatMinMaxBadge(MainForm.ComputeLiveStats([]), " °C"));
        Assert.Null(MainForm.FormatMinMaxBadge(MainForm.ComputeDayStats(null), "%"));
    }

    [Fact]
    public void FillLiveBuffers_e_DecimateDaySegment_mantem_pontos_dentro_do_plotRect()
    {
        var plot = new RectangleF(42f, 4f, 180f, 68f);
        double[] live = [30, 55, 75, 90, 100];
        var lineBuf = new PointF[live.Length];
        var polyBuf = new PointF[live.Length + 2];

        MainForm.FillLiveBuffers(live, plot, 30, 100, lineBuf, polyBuf);
        foreach (var pt in lineBuf)
        {
            Assert.InRange(pt.X, plot.Left - 0.1f, plot.Right + 0.1f);
            Assert.InRange(pt.Y, plot.Top - 0.1f, plot.Bottom + 0.1f);
        }
        Assert.Equal(plot.Bottom, polyBuf[live.Length].Y, precision: 2);
        Assert.Equal(plot.Bottom, polyBuf[live.Length + 1].Y, precision: 2);

        var from = new DateTime(2026, 4, 17, 12, 0, 0);
        var seg = new List<(DateTime Time, double Value)>
        {
            (from.AddHours(1), 40),
            (from.AddHours(12), 85),
            (from.AddHours(23), 60),
        };
        var buckets = Array.Empty<MainForm.DayBucket>();
        var output = Array.Empty<PointF>();
        int count = MainForm.DecimateDaySegment(seg, from, plot, 30, 100, ref buckets, ref output);
        Assert.Equal(3, count);
        for (int i = 0; i < count; i++)
        {
            Assert.InRange(output[i].X, plot.Left - 0.1f, plot.Right + 0.1f);
            Assert.InRange(output[i].Y, plot.Top - 0.1f, plot.Bottom + 0.1f);
        }
    }

    [Fact]
    public void BuildDayXAxisLabels_adapta_quantidade_de_marcadores_a_largura_disponivel()
    {
        var now = new DateTime(2026, 4, 18, 18, 0, 0);
        var from = now.AddHours(-24);

        var wide = MainForm.BuildDayXAxisLabels(from, now, plotWidth: 300f);
        Assert.Equal(5, wide.Length);
        Assert.Equal("24 h atrás", wide[0].Label);
        Assert.Equal("agora", wide[^1].Label);
        Assert.Equal(0.5f, wide[2].Ratio);

        var medium = MainForm.BuildDayXAxisLabels(from, now, plotWidth: 180f);
        Assert.Equal(3, medium.Length);
        Assert.Equal("-12 h", medium[1].Label);

        var narrow = MainForm.BuildDayXAxisLabels(from, now, plotWidth: 100f);
        Assert.Equal(2, narrow.Length);
        Assert.Equal("24 h atrás", narrow[0].Label);
        Assert.Equal("agora", narrow[1].Label);
    }

    [Fact]
    public void HitTestLive_e_HitTestDay_encontram_amostra_mais_proxima_e_ignoram_fora_do_plot()
    {
        var plot = new RectangleF(40f, 4f, 200f, 80f);
        var now = new DateTime(2026, 4, 18, 14, 30, 0);
        double[] live = [50, 65, 82];
        DateTime[] times = [now.AddSeconds(-2), now.AddSeconds(-1), now];

        // Fora do plotRect (na calha esquerda ou abaixo do eixo X) retorna null.
        Assert.Null(MainForm.HitTestLive(live, times, plot, 30, 100, mouseX: 10f, mouseY: 40f));
        Assert.Null(MainForm.HitTestLive(live, times, plot, 30, 100, mouseX: 100f, mouseY: 95f));
        Assert.Null(MainForm.HitTestLive([50], [now], plot, 30, 100, mouseX: 200f, mouseY: 40f));

        // Próximo à borda direita seleciona a última amostra (82 °C, agora).
        var liveHit = MainForm.HitTestLive(live, times, plot, 30, 100, mouseX: plot.Right - 1f, mouseY: 40f);
        Assert.NotNull(liveHit);
        Assert.Equal(2, liveHit!.Value.SampleIndex);
        Assert.Equal(82, liveHit.Value.Value);
        Assert.Equal("82 °C · agora", MainForm.FormatHoverReadout(liveHit.Value, " °C", now));

        var prevSample = liveHit.Value with { Timestamp = now.AddSeconds(-15), Value = 65 };
        Assert.Equal("65 °C · -15 s", MainForm.FormatHoverReadout(prevSample, " °C", now));

        // Modo 24 h com dois segmentos.
        var from = now.AddHours(-24);
        IReadOnlyList<(DateTime Time, double Value)>[] segments =
        [
            [(from.AddHours(6), 45), (from.AddHours(12), 78)],
            [(from.AddHours(18), 92)],
        ];
        Assert.Null(MainForm.HitTestDay(segments, from, plot, 30, 100, mouseX: 5f, mouseY: 40f));

        float x12h = plot.Left + plot.Width * 0.5f;
        var dayHit = MainForm.HitTestDay(segments, from, plot, 30, 100, mouseX: x12h + 2f, mouseY: 40f);
        Assert.NotNull(dayHit);
        Assert.Equal(78, dayHit!.Value.Value);
        Assert.True(dayHit.Value.IsDayMode);
        Assert.Equal($"78 °C · {from.AddHours(12):HH:mm}", MainForm.FormatHoverReadout(dayHit.Value, " °C", now));
    }

    [Fact]
    public void ComputeReadoutPillRect_mantem_pilula_dentro_dos_limites_do_controle()
    {
        var bounds = new RectangleF(0, 0, 240, 100);
        var pillSize = new SizeF(90, 22);

        // Canto superior direito: vira para a esquerda e para baixo sem cortar.
        var topRight = MainForm.ComputeReadoutPillRect(new PointF(235, 6), pillSize, bounds, margin: 4f);
        Assert.True(topRight.Left >= bounds.Left + 4f);
        Assert.True(topRight.Right <= bounds.Right - 4f);
        Assert.True(topRight.Top >= bounds.Top + 4f);
        Assert.True(topRight.Bottom <= bounds.Bottom - 4f);

        // Canto inferior esquerdo: permanece dentro das bordas.
        var bottomLeft = MainForm.ComputeReadoutPillRect(new PointF(2, 96), pillSize, bounds, margin: 4f);
        Assert.True(bottomLeft.Left >= bounds.Left + 4f);
        Assert.True(bottomLeft.Right <= bounds.Right - 4f);
        Assert.True(bottomLeft.Top >= bounds.Top + 4f);
        Assert.True(bottomLeft.Bottom <= bounds.Bottom - 4f);
    }

    [Fact]
    public void HitTestDay_busca_binaria_bate_exatamente_com_varredura_linear_em_lacunas_NaN_e_empates()
    {
        var plot = new RectangleF(40f, 4f, 240f, 80f);
        var from = new DateTime(2026, 4, 17, 12, 0, 0);

        IReadOnlyList<(DateTime Time, double Value)>[] segments =
        [
            [],
            [
                (from.AddMinutes(-30), 40), // clamped para plot.Left
                (from.AddMinutes(-10), 42), // mesmo X clamped: empate deve escolher índice 0
                (from.AddHours(2), double.NaN),
                (from.AddHours(4), 55),
                (from.AddHours(6), double.NaN),
            ],
            [
                (from.AddHours(10), 68),
                (from.AddHours(12), 75),
                (from.AddHours(12), 80), // mesmo timestamp: empate deve escolher o primeiro (75)
                (from.AddHours(18), double.NaN),
                (from.AddHours(22), 91),
                (from.AddHours(25), 95), // clamped para plot.Right
            ],
        ];

        MainForm.HoverSample? LinearHitTest(float mx, float my)
        {
            if (mx < plot.Left || mx > plot.Right || my < plot.Top || my > plot.Bottom) return null;
            int flat = 0, bestIdx = -1;
            float bestDist = float.PositiveInfinity, bestX = 0;
            double bestVal = 0;
            DateTime bestTime = default;
            foreach (var seg in segments)
            {
                for (int i = 0; i < seg.Count; i++, flat++)
                {
                    var p = seg[i];
                    if (!double.IsFinite(p.Value)) continue;
                    float x = plot.Left + (float)(Math.Clamp((p.Time - from).TotalMinutes / (24 * 60.0), 0, 1) * plot.Width);
                    float dist = Math.Abs(x - mx);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = flat;
                        bestX = x;
                        bestVal = p.Value;
                        bestTime = p.Time;
                    }
                }
            }
            return bestIdx < 0 ? null : new MainForm.HoverSample(bestIdx, bestX, MainForm.ValueToPlotY(bestVal, 30, 100, plot), bestVal, bestTime, true);
        }

        // Testa 49 posições X cobrindo bordas, lacunas, pontos NaN e empates exatos
        for (int step = 0; step <= 48; step++)
        {
            float mx = plot.Left + plot.Width * (step / 48f);
            var expected = LinearHitTest(mx, plot.Top + 20f);
            var actual = MainForm.HitTestDay(segments, from, plot, 30, 100, mx, plot.Top + 20f);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void MainForm_Push_oculto_adia_atualizacao_de_StatsText_ate_RefreshMonitor()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new System.Windows.Forms.Panel(), new System.Windows.Forms.Panel(), _ => []);
        var snap1 = new Snapshot(25, 2.5, 60, 10, 8, 2, 1_000_000, 8_000_000_000, 16_000_000_000, 10, 0, 0, 100_000_000_000, [55]);
        var snap2 = new Snapshot(40, 3.0, 80, 20, 15, 5, 1_000_000, 8_000_000_000, 16_000_000_000, 10, 0, 0, 100_000_000_000, [72]);

        // Formulário oculto: Push grava histórico numérico mas não atualiza StatsText
        form.Push(snap1);
        form.Push(snap2);
        Assert.Equal(2, form.TempHistoryCount);
        Assert.Equal("", form.TempStatsText);

        // Ao exibir a aba Monitor, RefreshMonitor renderiza e atualiza StatsText
        form.Show();
        form.ShowTab(PanelTab.Monitor);
        form.RefreshMonitor();
        Assert.Equal("Mín 55 °C · Máx 72 °C", form.TempStatsText);
    }

    [Theory]
    [InlineData(1.0f, 220f)]
    [InlineData(1.0f, 260f)]
    [InlineData(1.0f, 300f)]
    [InlineData(1.5f, 220f)]
    [InlineData(1.5f, 300f)]
    [InlineData(2.0f, 220f)]
    [InlineData(2.0f, 300f)]
    [InlineData(2.0f, 420f)]
    public void BuildDayXAxisLabels_e_LayoutXAxisLabels_filtram_colisoes_em_100_150_e_200_dpi(
        float dpiScale, float plotWidth)
    {
        var now = new DateTime(2026, 4, 18, 18, 0, 0);
        var from = now.AddHours(-24);
        float minGap = 6f * dpiScale;

        // Simula largura medida de _dayFont escalada por DPI (Segoe UI 8pt em 96 DPI).
        float MeasureScaled(string text) => text.Length * 5.6f * dpiScale + 4f * dpiScale;

        var labels = MainForm.BuildDayXAxisLabels(from, now, plotWidth, dpiScale, MeasureScaled);
        var placed = MainForm.LayoutXAxisLabels(labels, plotLeft: 40f, plotWidth, MeasureScaled, minGap);

        Assert.Equal(labels.Length, placed.Length);
        Assert.True(placed.Length >= 1);
        Assert.Equal("agora", placed[^1].Label);
        if (placed.Length >= 2)
            Assert.Equal("24 h atrás", placed[0].Label);

        // Nenhum par adjacente pode se sobrepor ou violar o espaçamento mínimo escalado por DPI.
        for (int i = 1; i < placed.Length; i++)
        {
            float prevRight = placed[i - 1].X + placed[i - 1].Width;
            Assert.True(
                prevRight + minGap <= placed[i].X + 0.01f,
                $"Colisão entre '{placed[i - 1].Label}' (fim={prevRight:0.0}) e '{placed[i].Label}' (início={placed[i].X:0.0}) em DPI {dpiScale:0.0}x, largura={plotWidth}");
        }

        // Em 150% e 200% DPI na largura padrão (300 px), não deve manter 5 rótulos colidindo.
        if (dpiScale >= 1.5f && plotWidth <= 300f)
            Assert.True(placed.Length <= 3);
    }

    [Fact]
    public void FormatHoverReadout_inclui_ontem_para_amostras_do_dia_anterior_em_24h()
    {
        var now = new DateTime(2026, 4, 18, 14, 30, 0);
        var yesterday = new MainForm.HoverSample(0, 60f, 20f, 78, new DateTime(2026, 4, 17, 22, 15, 0), IsDayMode: true);
        var today = new MainForm.HoverSample(1, 120f, 30f, 64, new DateTime(2026, 4, 18, 10, 5, 0), IsDayMode: true);

        Assert.Equal("78 °C · ontem 22:15", MainForm.FormatHoverReadout(yesterday, " °C", now));
        Assert.Equal("64 °C · 10:05", MainForm.FormatHoverReadout(today, " °C", now));

        // Virada de meia-noite: 23:55 do dia anterior recebe "ontem"; 00:05 de hoje mantém HH:mm.
        var afterMidnight = new DateTime(2026, 4, 19, 0, 10, 0);
        var lateYesterday = yesterday with { Timestamp = new DateTime(2026, 4, 18, 23, 55, 0) };
        var earlyToday = today with { Timestamp = new DateTime(2026, 4, 19, 0, 5, 0) };

        Assert.Equal("78 °C · ontem 23:55", MainForm.FormatHoverReadout(lateYesterday, " °C", afterMidnight));
        Assert.Equal("64 °C · 00:05", MainForm.FormatHoverReadout(earlyToday, " °C", afterMidnight));
    }

    [Fact]
    public void SinglePointDotDiameter_escala_por_DPI_e_navegacao_resolve_amostras_com_NaN()
    {
        Assert.Equal(5f, MainForm.SinglePointDotDiameter(96));
        Assert.Equal(8f, MainForm.SinglePointDotDiameter(144));
        Assert.Equal(10f, MainForm.SinglePointDotDiameter(192));

        var plot = new RectangleF(40f, 4f, 200f, 80f);
        var now = new DateTime(2026, 4, 18, 14, 0, 0);
        var from = now.AddHours(-24);
        IReadOnlyList<(DateTime Time, double Value)>[] segments =
        [
            [(from.AddHours(2), double.NaN), (from.AddHours(4), 52)],
            [(from.AddHours(12), 77), (from.AddHours(20), 63)],
        ];

        var first = MainForm.StepDaySample(segments, from, plot, 30, 100, currentFlatIndex: null, System.Windows.Forms.Keys.Right);
        Assert.NotNull(first);
        Assert.Equal(52, first!.Value.Value);

        var second = MainForm.StepDaySample(segments, from, plot, 30, 100, first.Value.SampleIndex, System.Windows.Forms.Keys.Right);
        Assert.NotNull(second);
        Assert.Equal(77, second!.Value.Value);

        var last = MainForm.StepDaySample(segments, from, plot, 30, 100, second.Value.SampleIndex, System.Windows.Forms.Keys.End);
        Assert.NotNull(last);
        Assert.Equal(63, last!.Value.Value);

        var backToFirst = MainForm.StepDaySample(segments, from, plot, 30, 100, last.Value.SampleIndex, System.Windows.Forms.Keys.Home);
        Assert.NotNull(backToFirst);
        Assert.Equal(52, backToFirst!.Value.Value);

        var cleared = MainForm.StepDaySample(segments, from, plot, 30, 100, backToFirst.Value.SampleIndex, System.Windows.Forms.Keys.Escape);
        Assert.Null(cleared);

        // Re-resolução por timestamp encontra o ponto exato mesmo após deslocamento de índices.
        var resolved = MainForm.ResolveDaySampleByTimestamp(segments, from, plot, 30, 100, from.AddHours(12));
        Assert.NotNull(resolved);
        Assert.Equal(77, resolved!.Value.Value);
        Assert.Equal(from.AddHours(12), resolved.Value.Timestamp);
    }

    [Fact]
    public void MainForm_ShowDay_preserva_hover_e_inspecao_por_teclado_na_recarga_e_limpa_ao_trocar_modo_ou_sair()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new System.Windows.Forms.Panel(), new System.Windows.Forms.Panel(), _ => []);
        form.Show();
        form.SetDayMode(true);

        var now = new DateTime(2026, 4, 18, 15, 0, 0);
        var p1 = new HistoryPoint(now.AddHours(-18), 58, 20, 10, 40);
        var p2 = new HistoryPoint(now.AddHours(-6), 79, 45, 25, 55);
        var p3 = new HistoryPoint(now.AddMinutes(-2), 66, 30, 15, 50);
        form.ApplyDay([p1, p2, p3], now);

        // Pinta uma vez para preencher _lastLayout.PlotRect.
        using (var bmp = new Bitmap(Math.Max(1, form.TempGraph.Width), Math.Max(1, form.TempGraph.Height)))
            form.TempGraph.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));

        // 1) Hover por mouse sobre a região central-direita do gráfico (perto de p2).
        float hoverX = form.TempGraph.Width * 0.72f;
        float hoverY = form.TempGraph.Height * 0.5f;
        form.SimulateTempGraphHover(hoverX, hoverY);
        Assert.NotNull(form.TempHoverSample);
        Assert.Equal(79, form.TempHoverSample!.Value.Value);

        // Recarga em segundo plano de 1 minuto preserva o hover ativo.
        var nextNow = now.AddMinutes(1);
        var p4 = new HistoryPoint(nextNow, 70, 35, 20, 52);
        form.ApplyDay([p1, p2, p3, p4], nextNow);
        Assert.NotNull(form.TempHoverSample);
        Assert.Equal(79, form.TempHoverSample!.Value.Value);

        // Sair do gráfico com o mouse limpa o hover.
        form.SimulateTempGraphMouseLeave();
        Assert.Null(form.TempHoverSample);

        // 2) Inspeção por teclado seleciona p2 e sobrevive a uma recarga de 1 minuto.
        Assert.True(form.HandleTempGraphKey(System.Windows.Forms.Keys.Home));
        Assert.Equal(58, form.TempHoverSample!.Value.Value);
        Assert.True(form.HandleTempGraphKey(System.Windows.Forms.Keys.Right));
        Assert.Equal(79, form.TempHoverSample!.Value.Value);
        Assert.Equal(p2.Time, form.TempHoverSample.Value.Timestamp);

        var nextNow2 = nextNow.AddMinutes(1);
        var p5 = new HistoryPoint(nextNow2, 72, 38, 22, 53);
        form.ApplyDay([p2, p3, p4, p5], nextNow2);
        Assert.NotNull(form.TempHoverSample);
        Assert.Equal(79, form.TempHoverSample!.Value.Value);
        Assert.Equal(p2.Time, form.TempHoverSample.Value.Timestamp);

        // Voltar ao modo Ao vivo limpa a inspeção.
        form.SetDayMode(false);
        Assert.Null(form.TempHoverSample);
    }

    [Fact]
    public void MainForm_segmento_24h_de_ponto_unico_desenha_com_cor_opaca_da_serie()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new System.Windows.Forms.Panel(), new System.Windows.Forms.Panel(), _ => []);
        form.Show();
        form.SetDayMode(true);

        var now = new DateTime(2026, 4, 18, 15, 0, 0);
        form.ApplyDay([new HistoryPoint(now.AddHours(-12), 62, 30, 15, 45)], now);

        using var bmp = new Bitmap(Math.Max(1, form.TempGraph.Width), Math.Max(1, form.TempGraph.Height));
        form.TempGraph.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));

        // O ponto único deve usar o pincel opaco Theme.TempOk (#5AD278), não o preenchimento translúcido (alpha 50 -> G ~57).
        bool foundOpaqueDot = false;
        for (int y = 0; y < bmp.Height && !foundOpaqueDot; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                var px = bmp.GetPixel(x, y);
                if (px.G >= 180 && px.R >= 70 && px.B >= 100)
                {
                    foundOpaqueDot = true;
                    break;
                }
            }
        }
        Assert.True(foundOpaqueDot, "Ponto isolado de 24 h deve ser desenhado com o pincel opaco da série.");
    }
}
