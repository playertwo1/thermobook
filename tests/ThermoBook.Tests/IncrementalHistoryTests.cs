using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using ThermoBook.Services;
using Xunit.Abstractions;

namespace ThermoBook.Tests;

public sealed class IncrementalHistoryTests : IDisposable
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thermobook-inc-hist-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public IncrementalHistoryTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string FormatRow(DateTime t, double temp, double cpu, double gpu, double ram, string mode = "Equilibrado")
    {
        static string F(double v) => double.IsNaN(v) ? "" : v.ToString("0.0", Pt);
        return $"{t:yyyy-MM-dd HH:mm};{F(temp)};{F(cpu)};{F(gpu)};;{F(ram)};{mode}";
    }

    private string WriteDayCsv(DateTime day, IEnumerable<string> rows, bool includeHeader = true, bool trailingNewline = true)
    {
        string path = HistoryReader.PathFor(_dir, day);
        var sb = new StringBuilder();
        if (includeHeader) sb.Append(HistoryWriter.Header).Append("\r\n");
        bool first = true;
        foreach (var r in rows)
        {
            if (!first) sb.Append("\r\n");
            sb.Append(r);
            first = false;
        }
        if (trailingNewline && (!first || includeHeader)) sb.Append("\r\n");
        File.WriteAllText(path, sb.ToString(), Utf8Bom);
        return path;
    }

    private string AppendRows(DateTime day, params string[] rows)
    {
        string path = HistoryReader.PathFor(_dir, day);
        bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var w = new StreamWriter(fs, Utf8Bom);
        if (isNew) w.WriteLine(HistoryWriter.Header);
        foreach (var r in rows) w.WriteLine(r);
        return path;
    }

    private static void AssertSamePoints(IReadOnlyList<HistoryPoint> expected, IReadOnlyList<HistoryPoint> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Time, actual[i].Time);
            AssertSameDouble(expected[i].Temp, actual[i].Temp);
            AssertSameDouble(expected[i].Cpu, actual[i].Cpu);
            AssertSameDouble(expected[i].Gpu, actual[i].Gpu);
            AssertSameDouble(expected[i].Ram, actual[i].Ram);
        }
    }

    private static void AssertSameDouble(double expected, double actual)
    {
        if (double.IsNaN(expected)) Assert.True(double.IsNaN(actual));
        else Assert.Equal(expected, actual, precision: 6);
    }

    private static void AssertSameSegments(
        IReadOnlyList<List<(DateTime Time, double Value)>> expected,
        IReadOnlyList<List<(DateTime Time, double Value)>> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int s = 0; s < expected.Count; s++)
        {
            Assert.Equal(expected[s].Count, actual[s].Count);
            for (int i = 0; i < expected[s].Count; i++)
            {
                Assert.Equal(expected[s][i].Time, actual[s][i].Time);
                Assert.Equal(expected[s][i].Value, actual[s][i].Value, precision: 6);
            }
        }
    }

    [Fact]
    public void HistoryReader_Parse_com_span_valida_colunas_NaN_e_janela()
    {
        var valid = HistoryReader.Parse("2026-11-18 12:00;62,5;15,0;;45,0;51,2;Frio");
        Assert.NotNull(valid);
        Assert.Equal(new DateTime(2026, 11, 18, 12, 0, 0), valid!.Value.Time);
        Assert.Equal(62.5, valid.Value.Temp);
        Assert.Equal(15.0, valid.Value.Cpu);
        Assert.True(double.IsNaN(valid.Value.Gpu));
        Assert.Equal(51.2, valid.Value.Ram);

        // Colunas a menos ou a mais são rejeitadas.
        Assert.Null(HistoryReader.Parse("2026-11-18 12:00;1;2;3;4;5"));
        Assert.Null(HistoryReader.Parse("2026-11-18 12:00;1;2;3;4;5;6;extra"));
        Assert.Null(HistoryReader.Parse("hora;temperatura_c;cpu_pct;gpu_pct;gpu_temperatura_c;ram_pct;modo"));
        Assert.Null(HistoryReader.Parse(""));

        // TryParseInWindow rejeita timestamps fora de [from, now] antes de interpretar números.
        var from = new DateTime(2026, 11, 18, 10, 0, 0);
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.False(HistoryReader.TryParseInWindow("2026-11-18 09:59;50,0;10,0;5,0;;40,0;Frio".AsSpan(), from, now, out _, out bool afterOld));
        Assert.False(afterOld);

        Assert.False(HistoryReader.TryParseInWindow("2026-11-18 12:01;50,0;10,0;5,0;;40,0;Frio".AsSpan(), from, now, out _, out bool afterFuture));
        Assert.True(afterFuture);

        Assert.True(HistoryReader.TryParseInWindow("2026-11-18 11:00;50,0;10,0;5,0;;40,0;Frio".AsSpan(), from, now, out var inWin, out bool afterIn));
        Assert.False(afterIn);
        Assert.Equal(50.0, inWin.Temp);
    }

    [Fact]
    public void IncrementalHistoryReader_regime_estavel_le_apenas_bytes_novos_sem_reparsear_arquivo_inteiro()
    {
        var day1 = new DateTime(2026, 11, 18);
        var day2 = new DateTime(2026, 11, 19);

        // Dois dias completos (2.880 linhas): dia 1 inteiro + dia 2 até 11:59.
        WriteDayCsv(day1, Enumerable.Range(0, 1440).Select(m => FormatRow(day1.AddMinutes(m), 50 + (m % 20), 20 + (m % 30), 10 + (m % 15), 45 + (m % 10))));
        WriteDayCsv(day2, Enumerable.Range(0, 720).Select(m => FormatRow(day2.AddMinutes(m), 55 + (m % 15), 25 + (m % 25), 12 + (m % 10), 48 + (m % 10))));

        var now = day2.AddHours(12).AddMinutes(-1); // 2026-11-19 11:59
        var reader = new IncrementalHistoryReader(_dir);

        var initial = reader.ReadLast24h(now);
        Assert.Equal(1, reader.FullReloadCount);
        Assert.Equal(0, reader.IncrementalRefreshCount);
        AssertSamePoints(HistoryReader.Last24h(_dir, now), initial);

        long initialBytes = reader.LastRefreshBytesRead;
        Assert.True(initialBytes > 50_000);

        // Regime estável: anexa 1 linha por minuto durante 10 minutos.
        for (int step = 1; step <= 10; step++)
        {
            now = now.AddMinutes(1);
            string newLine = FormatRow(now, 61.5 + step * 0.1, 33.0, 14.0, 52.0);
            AppendRows(day2, newLine);

            var updated = reader.ReadLast24h(now);

            // Regressão: nunca deve recarregar tudo nem reler o arquivo inteiro.
            Assert.Equal(1, reader.FullReloadCount);
            Assert.Equal(step, reader.IncrementalRefreshCount);
            Assert.Equal(1, reader.LastRefreshLinesParsed);
            Assert.InRange(reader.LastRefreshBytesRead, Encoding.UTF8.GetByteCount(newLine), Encoding.UTF8.GetByteCount(newLine) + 4);
            AssertSamePoints(HistoryReader.Last24h(_dir, now), updated);
        }

        // Snapshot inicial permanece imutável após atualizações subsequentes.
        Assert.Equal(day2.AddHours(12).AddMinutes(-1), initial[^1].Time);
    }

    [Fact]
    public void IncrementalHistoryReader_virada_da_meia_noite_troca_arquivo_e_descarta_pontos_antigos()
    {
        var day1 = new DateTime(2026, 11, 17);
        var day2 = new DateTime(2026, 11, 18);
        var day3 = new DateTime(2026, 11, 19);

        WriteDayCsv(day1, Enumerable.Range(1400, 40).Select(m => FormatRow(day1.AddMinutes(m), 50, 20, 10, 40)));
        WriteDayCsv(day2, Enumerable.Range(0, 1439).Select(m => FormatRow(day2.AddMinutes(m), 52 + (m % 10), 22, 11, 42)));

        var reader = new IncrementalHistoryReader(_dir);
        var tBeforeMidnight = new DateTime(2026, 11, 18, 23, 58, 0);
        var before = reader.ReadLast24h(tBeforeMidnight);
        AssertSamePoints(HistoryReader.Last24h(_dir, tBeforeMidnight), before);
        Assert.Equal(1, reader.FullReloadCount);

        // Anexa 23:59 no dia 18 e cruza para 00:00 e 00:01 do dia 19.
        AppendRows(day2, FormatRow(new DateTime(2026, 11, 18, 23, 59, 0), 63.0, 30.0, 15.0, 50.0));
        AppendRows(day3, FormatRow(new DateTime(2026, 11, 19, 0, 0, 0), 64.0, 31.0, 16.0, 51.0));

        var tMidnight = new DateTime(2026, 11, 19, 0, 0, 0);
        var atMidnight = reader.ReadLast24h(tMidnight);
        AssertSamePoints(HistoryReader.Last24h(_dir, tMidnight), atMidnight);
        Assert.All(atMidnight, p => Assert.True(p.Time >= tMidnight.AddHours(-24) && p.Time <= tMidnight));
        Assert.Equal(1, reader.FullReloadCount);

        AppendRows(day3, FormatRow(new DateTime(2026, 11, 19, 0, 1, 0), 65.0, 32.0, 17.0, 52.0));
        var tAfter = new DateTime(2026, 11, 19, 0, 1, 0);
        var after = reader.ReadLast24h(tAfter);
        AssertSamePoints(HistoryReader.Last24h(_dir, tAfter), after);
        Assert.DoesNotContain(after, p => p.Time < tAfter.AddHours(-24));
        Assert.Equal(1, reader.FullReloadCount);
    }

    [Fact]
    public void IncrementalHistoryReader_encolhimento_reescrita_e_remocao_disparam_recarga_completa()
    {
        var day = new DateTime(2026, 11, 18);
        var now = new DateTime(2026, 11, 18, 12, 10, 0);

        string path = WriteDayCsv(day,
            Enumerable.Range(0, 10).Select(m => FormatRow(new DateTime(2026, 11, 18, 12, m, 0), 50 + m, 20, 10, 40)));

        var reader = new IncrementalHistoryReader(_dir);
        var initial = reader.ReadLast24h(now);
        Assert.Equal(10, initial.Count);
        Assert.Equal(1, reader.FullReloadCount);

        // 1) Encolhimento do arquivo (truncamento externo).
        WriteDayCsv(day,
            Enumerable.Range(0, 4).Select(m => FormatRow(new DateTime(2026, 11, 18, 12, m, 0), 70 + m, 35, 15, 55)));

        var afterShrink = reader.ReadLast24h(now.AddMinutes(1));
        Assert.Equal(2, reader.FullReloadCount);
        AssertSamePoints(HistoryReader.Last24h(_dir, now.AddMinutes(1)), afterShrink);
        Assert.Equal(70.0, afterShrink[0].Temp);

        // 2) Reescrita in-place com exatamente o mesmo tamanho em bytes, mas conteúdo e timestamp de modificação diferentes.
        long prevLen = new FileInfo(path).Length;
        DateTime prevWrite = File.GetLastWriteTimeUtc(path);
        WriteDayCsv(day,
            Enumerable.Range(0, 4).Select(m => FormatRow(new DateTime(2026, 11, 18, 12, m, 0), 80 + m, 45, 25, 65)));
        Assert.Equal(prevLen, new FileInfo(path).Length);
        File.SetLastWriteTimeUtc(path, prevWrite.AddSeconds(5));

        var afterRewrite = reader.ReadLast24h(now.AddMinutes(2));
        Assert.Equal(3, reader.FullReloadCount);
        AssertSamePoints(HistoryReader.Last24h(_dir, now.AddMinutes(2)), afterRewrite);
        Assert.Equal(80.0, afterRewrite[0].Temp);

        // 3) Remoção do arquivo.
        File.Delete(path);
        var afterDelete = reader.ReadLast24h(now.AddMinutes(3));
        Assert.Equal(4, reader.FullReloadCount);
        Assert.Empty(afterDelete);
    }

    [Fact]
    public void IncrementalHistoryReader_linha_fora_de_ordem_e_linha_parcial_sao_tratadas_corretamente()
    {
        var day = new DateTime(2026, 11, 18);
        string path = WriteDayCsv(day, [
            FormatRow(new DateTime(2026, 11, 18, 12, 0, 0), 50, 10, 5, 40),
            FormatRow(new DateTime(2026, 11, 18, 12, 5, 0), 55, 15, 6, 42),
        ]);

        var reader = new IncrementalHistoryReader(_dir);
        var now = new DateTime(2026, 11, 18, 12, 10, 0);
        var first = reader.ReadLast24h(now);
        Assert.Equal(2, first.Count);

        // Anexa linha fora de ordem (12:02 depois de 12:05).
        AppendRows(day, FormatRow(new DateTime(2026, 11, 18, 12, 2, 0), 52, 12, 5, 41));
        var sorted = reader.ReadLast24h(now.AddMinutes(1));
        AssertSamePoints(HistoryReader.Last24h(_dir, now.AddMinutes(1)), sorted);
        Assert.Equal([new DateTime(2026, 11, 18, 12, 0, 0), new DateTime(2026, 11, 18, 12, 2, 0), new DateTime(2026, 11, 18, 12, 5, 0)],
            sorted.Select(p => p.Time));
        // Snapshot anterior permanece intacto.
        Assert.Equal(2, first.Count);

        // Linha parcial sem '\n' (escrita em andamento): não perde a linha quando completada depois.
        File.AppendAllText(path, "2026-11-18 12:07;60,0;", Encoding.UTF8);
        var midWrite = reader.ReadLast24h(now.AddMinutes(2));
        Assert.Equal(3, midWrite.Count);

        File.AppendAllText(path, "20,0;8,0;;45,0;Frio\r\n", Encoding.UTF8);
        var completed = reader.ReadLast24h(now.AddMinutes(3));
        Assert.Equal(4, completed.Count);
        Assert.Equal(60.0, completed[^1].Temp);
        AssertSamePoints(HistoryReader.Last24h(_dir, now.AddMinutes(3)), completed);
    }

    [Fact]
    public void IncrementalHistoryReader_arquivo_travado_nao_lanca_e_preserva_cache()
    {
        var day = new DateTime(2026, 11, 18);
        string path = WriteDayCsv(day, [
            FormatRow(new DateTime(2026, 11, 18, 12, 0, 0), 55, 20, 10, 45),
        ]);

        var reader = new IncrementalHistoryReader(_dir);
        var now = new DateTime(2026, 11, 18, 12, 5, 0);
        var initial = reader.ReadLast24h(now);
        Assert.Single(initial);

        // Trava o arquivo (no Windows FileShare.None gera IOException ao abrir; no Linux é inofensivo e também não lança).
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var duringLock = reader.ReadLast24h(now.AddMinutes(1));
            Assert.Single(duringLock);
            Assert.Equal(55.0, duringLock[0].Temp);
        }

        // Após liberar a trava e anexar nova linha, retoma o tail normalmente.
        AppendRows(day, FormatRow(new DateTime(2026, 11, 18, 12, 6, 0), 61, 25, 12, 48));
        var afterUnlock = reader.ReadLast24h(now.AddMinutes(2));
        Assert.Equal(2, afterUnlock.Count);
        Assert.Equal(61.0, afterUnlock[1].Temp);
    }

    [Fact]
    public void DaySeriesState_atualizacao_incremental_equivale_a_recarga_completa_em_segmentos_decimacao_e_resumo()
    {
        var day1 = new DateTime(2026, 11, 18);
        var day2 = new DateTime(2026, 11, 19);

        // Série com NaNs e buracos > 3 minutos para exercitar segmentação.
        var rows1 = new List<string>();
        for (int m = 0; m < 1440; m++)
        {
            if (m is >= 100 and <= 110) continue; // buraco de 11 min
            double temp = (m % 25 == 0) ? double.NaN : 45 + (m % 40);
            double cpu = (m % 30 == 0) ? double.NaN : 15 + (m % 70);
            double gpu = (m % 40 == 0) ? double.NaN : 5 + (m % 50);
            double ram = 40 + (m % 30);
            rows1.Add(FormatRow(day1.AddMinutes(m), temp, cpu, gpu, ram));
        }
        WriteDayCsv(day1, rows1);
        WriteDayCsv(day2, Enumerable.Range(0, 60).Select(m => FormatRow(day2.AddMinutes(m), 52 + (m % 20), 25 + (m % 40), 10 + (m % 20), 50 + (m % 15))));

        var reader = new IncrementalHistoryReader(_dir);
        var states = new Dictionary<HistoryMetric, DaySeriesState>
        {
            [HistoryMetric.Temp] = new(),
            [HistoryMetric.Cpu] = new(),
            [HistoryMetric.Gpu] = new(),
            [HistoryMetric.Ram] = new(),
        };

        var now = day2.AddMinutes(59);
        var initialPoints = reader.ReadLast24h(now);
        foreach (var (metric, state) in states)
            state.Update(initialPoints, metric);

        // Avança 15 minutos incluindo um buraco de 6 minutos e valores NaN.
        int[] minuteOffsets = [1, 2, 3, 4, 10, 11, 12, 13, 14, 15];
        foreach (int offset in minuteOffsets)
        {
            var t = day2.AddMinutes(59 + offset);
            double temp = offset == 2 ? double.NaN : 60 + offset;
            double cpu = offset == 11 ? double.NaN : 30 + offset;
            double gpu = 12 + offset;
            double ram = 55 + offset * 0.5;
            AppendRows(day2, FormatRow(t, temp, cpu, gpu, ram));

            var updatedPoints = reader.ReadLast24h(t);
            foreach (var (metric, state) in states)
            {
                state.Update(updatedPoints, metric);

                // Deve atualizar incrementalmente (apenas 1 rebuild inicial).
                Assert.Equal(1, state.FullRebuildCount);
                Assert.True(state.IncrementalUpdateCount > 0);

                // Compara segmentos com HistoryReader.Segments completo.
                var fullSeries = updatedPoints.Select(p => (p.Time, HistoryReader.SelectMetric(in p, metric))).ToList();
                var expectedSegments = HistoryReader.Segments(fullSeries);
                AssertSameSegments(expectedSegments, state.Segments);

                // Compara resumo de acessibilidade.
                string title = metric.ToString();
                string unit = metric == HistoryMetric.Temp ? " °C" : "%";
                string expectedSummary = MainForm.FormatGraphSummary(title, unit, [], fullSeries);
                string actualSummary = MainForm.FormatGraphSummary(title, unit, [], state.Segments, state.IsActive);
                Assert.Equal(expectedSummary, actualSummary);

                // Compara decimação de cada segmento.
                var from = t.AddHours(-24);
                double min = metric == HistoryMetric.Temp ? 30 : 0;
                const double max = 100;
                for (int s = 0; s < expectedSegments.Count; s++)
                {
                    var b1 = Array.Empty<MainForm.DayBucket>();
                    var o1 = Array.Empty<PointF>();
                    var b2 = Array.Empty<MainForm.DayBucket>();
                    var o2 = Array.Empty<PointF>();
                    int c1 = MainForm.DecimateDaySegment(expectedSegments[s], from, 300f, 100f, min, max, ref b1, ref o1);
                    int c2 = MainForm.DecimateDaySegment(state.Segments[s], from, 300f, 100f, min, max, ref b2, ref o2);
                    Assert.Equal(c1, c2);
                    Assert.Equal(o1, o2);
                }
            }
        }

        // Desativar volta ao modo ao vivo limpando estado.
        foreach (var (metric, state) in states)
        {
            state.Update(null, metric);
            Assert.False(state.IsActive);
            Assert.Equal(0, state.PointCount);
            Assert.Empty(state.Segments);
        }
    }

    [Fact]
    public void DaySeriesState_com_lista_generica_atualiza_incrementalmente_e_reconstroi_em_substituicao()
    {
        var t0 = new DateTime(2026, 11, 18, 12, 0, 0);
        var list = new List<HistoryPoint>
        {
            new(t0, 50, 20, 10, 40),
            new(t0.AddMinutes(1), 52, 22, 11, 41),
            new(t0.AddMinutes(2), double.NaN, 24, 12, 42),
            new(t0.AddMinutes(3), 55, 25, 13, 43),
        };

        var state = new DaySeriesState();
        state.Update(list, HistoryMetric.Temp);
        Assert.Equal(1, state.FullRebuildCount);
        Assert.Equal(0, state.IncrementalUpdateCount);
        AssertSameSegments(HistoryReader.Segments(list.Select(p => (p.Time, p.Temp))), state.Segments);

        // Anexa um ponto no final e descarta o primeiro (janela deslizante).
        var next = new List<HistoryPoint>(list.Skip(1)) { new(t0.AddMinutes(8), 61, 30, 15, 45) };
        state.Update(next, HistoryMetric.Temp);
        Assert.Equal(1, state.FullRebuildCount);
        Assert.Equal(1, state.IncrementalUpdateCount);
        AssertSameSegments(HistoryReader.Segments(next.Select(p => (p.Time, p.Temp))), state.Segments);
        Assert.Equal(2, state.Segments.Count); // buraco de 5 minutos (12:03 -> 12:08)

        // Substituição com novos valores no meio dispara rebuild completo.
        var replaced = new List<HistoryPoint>(next) { [1] = new(next[1].Time, 77, 30, 15, 45) };
        state.Update(replaced, HistoryMetric.Temp);
        Assert.Equal(2, state.FullRebuildCount);
        AssertSameSegments(HistoryReader.Segments(replaced.Select(p => (p.Time, p.Temp))), state.Segments);
    }

    [Fact]
    public void IncrementalHistory_benchmark_2880_linhas_reduz_latencia_e_alocacoes()
    {
        var day1 = new DateTime(2026, 11, 18);
        var day2 = new DateTime(2026, 11, 19);

        // Fixture de dois dias com 2.880 linhas (1.440 no dia 1 + 1.440 no dia 2).
        WriteDayCsv(day1, Enumerable.Range(0, 1440).Select(m => FormatRow(day1.AddMinutes(m), 52 + (m % 25), 22 + (m % 40), 10 + (m % 25), 46 + (m % 20))));
        WriteDayCsv(day2, Enumerable.Range(0, 1440).Select(m => FormatRow(day2.AddMinutes(m), 54 + (m % 25), 24 + (m % 40), 12 + (m % 25), 48 + (m % 20))));

        var now = day2.AddMinutes(1439);
        const int iterations = 20;

        // ---- Baseline: releitura completa + 4 cópias + 4 HistoryReader.Segments ----
        // Aquecimento
        var warmBase = HistoryReader.Last24h(_dir, now);
        _ = HistoryReader.Segments(warmBase.Select(p => (p.Time, p.Temp)).ToList());

        long baseAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var swBase = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            var pts = HistoryReader.Last24h(_dir, now);
            var sTemp = HistoryReader.Segments([.. pts.Select(p => (p.Time, p.Temp))]);
            var sCpu = HistoryReader.Segments([.. pts.Select(p => (p.Time, p.Cpu))]);
            var sGpu = HistoryReader.Segments([.. pts.Select(p => (p.Time, p.Gpu))]);
            var sRam = HistoryReader.Segments([.. pts.Select(p => (p.Time, p.Ram))]);
            Assert.NotEmpty(sTemp);
            Assert.NotEmpty(sCpu);
            Assert.NotEmpty(sGpu);
            Assert.NotEmpty(sRam);
        }
        swBase.Stop();
        long baseAllocPerRefresh = (GC.GetAllocatedBytesForCurrentThread() - baseAllocBefore) / iterations;
        double baseMsPerRefresh = swBase.Elapsed.TotalMilliseconds / iterations;

        // ---- Pós-correção: IncrementalHistoryReader + 4 DaySeriesState ----
        var reader = new IncrementalHistoryReader(_dir);
        var stTemp = new DaySeriesState();
        var stCpu = new DaySeriesState();
        var stGpu = new DaySeriesState();
        var stRam = new DaySeriesState();

        // Carga inicial (fora do regime estável)
        var initPts = reader.ReadLast24h(now);
        stTemp.Update(initPts, HistoryMetric.Temp);
        stCpu.Update(initPts, HistoryMetric.Cpu);
        stGpu.Update(initPts, HistoryMetric.Gpu);
        stRam.Update(initPts, HistoryMetric.Ram);

        // Prepara arquivos para 20 atualizações de 1 minuto no regime estável (dia 3 após 23:59)
        var day3 = day2.AddDays(1);
        var nextTime = day3;
        AppendRows(day3, FormatRow(nextTime, 60.0, 30.0, 15.0, 50.0));
        var warmInc = reader.ReadLast24h(nextTime);
        stTemp.Update(warmInc, HistoryMetric.Temp);
        stCpu.Update(warmInc, HistoryMetric.Cpu);
        stGpu.Update(warmInc, HistoryMetric.Gpu);
        stRam.Update(warmInc, HistoryMetric.Ram);

        long totalIncAlloc = 0;
        long totalIncBytesRead = 0;
        var swInc = new Stopwatch();
        for (int i = 1; i <= iterations; i++)
        {
            nextTime = nextTime.AddMinutes(1);
            AppendRows(day3, FormatRow(nextTime, 60.0 + (i % 5), 30.0 + i, 15.0, 50.0));

            long allocStart = GC.GetAllocatedBytesForCurrentThread();
            swInc.Start();
            var pts = reader.ReadLast24h(nextTime);
            stTemp.Update(pts, HistoryMetric.Temp);
            stCpu.Update(pts, HistoryMetric.Cpu);
            stGpu.Update(pts, HistoryMetric.Gpu);
            stRam.Update(pts, HistoryMetric.Ram);
            swInc.Stop();
            totalIncAlloc += GC.GetAllocatedBytesForCurrentThread() - allocStart;
            totalIncBytesRead += reader.LastRefreshBytesRead;
        }

        long incAllocPerRefresh = totalIncAlloc / iterations;
        double incMsPerRefresh = swInc.Elapsed.TotalMilliseconds / iterations;
        long incBytesPerRefresh = totalIncBytesRead / iterations;

        _output.WriteLine($"Baseline (2.880 linhas): {baseMsPerRefresh:F3} ms/refresh, {baseAllocPerRefresh:N0} B alocados/refresh");
        _output.WriteLine($"Incremental (regime estável): {incMsPerRefresh:F3} ms/refresh, {incAllocPerRefresh:N0} B alocados/refresh, {incBytesPerRefresh:N0} B lidos do disco/refresh");

        Assert.Equal(1, reader.FullReloadCount);
        Assert.Equal(1, stTemp.FullRebuildCount);
        Assert.True(incBytesPerRefresh < 256, $"Esperado < 256 bytes lidos do disco por refresh, obtido {incBytesPerRefresh}");
        Assert.True(incAllocPerRefresh < baseAllocPerRefresh / 20, $"Esperado redução >= 20x em alocações (baseline={baseAllocPerRefresh}, incremental={incAllocPerRefresh})");
        Assert.True(incMsPerRefresh < baseMsPerRefresh, $"Esperado menor latência (baseline={baseMsPerRefresh:F3}ms, incremental={incMsPerRefresh:F3}ms)");
    }

    [Fact]
    public void MainForm_FormatGraphSummary_mantem_paridade_entre_sobrecargas_em_estados_e_extremos()
    {
        var t0 = new DateTime(2026, 11, 18, 12, 0, 0);
        List<(DateTime Time, double Value)> sampleDay = [(t0.AddMinutes(-5), 42), (t0, 68)];
        List<List<(DateTime Time, double Value)>> sampleSegments = [sampleDay];

        // CardDayState.Loading prevalece sobre dados de 24h e modo ao vivo em ambas as sobrecargas.
        string loadingFlat = MainForm.FormatGraphSummary("Temperatura", " °C", [50], sampleDay, dayState: CardDayState.Loading);
        string loadingSegmented = MainForm.FormatGraphSummary("Temperatura", " °C", [50], sampleSegments, dayActive: true, dayState: CardDayState.Loading);
        Assert.Equal("Temperatura, últimas 24 horas: carregando histórico", loadingFlat);
        Assert.Equal(loadingFlat, loadingSegmented);

        string loadingFlatNull = MainForm.FormatGraphSummary("Temperatura", " °C", [50], null, dayState: CardDayState.Loading);
        string loadingSegmentedNull = MainForm.FormatGraphSummary("Temperatura", " °C", [50], null, dayActive: false, dayState: CardDayState.Loading);
        Assert.Equal(loadingFlat, loadingFlatNull);
        Assert.Equal(loadingFlat, loadingSegmentedNull);

        // CardDayState.Error prevalece sobre dados de 24h e modo ao vivo em ambas as sobrecargas.
        string errorFlat = MainForm.FormatGraphSummary("Processador", "%", [20], sampleDay, dayState: CardDayState.Error);
        string errorSegmented = MainForm.FormatGraphSummary("Processador", "%", [20], sampleSegments, dayActive: true, dayState: CardDayState.Error);
        Assert.Equal("Processador, últimas 24 horas: erro ao ler histórico", errorFlat);
        Assert.Equal(errorFlat, errorSegmented);

        string errorFlatNull = MainForm.FormatGraphSummary("Processador", "%", [20], null, dayState: CardDayState.Error);
        string errorSegmentedNull = MainForm.FormatGraphSummary("Processador", "%", [20], null, dayActive: false, dayState: CardDayState.Error);
        Assert.Equal(errorFlat, errorFlatNull);
        Assert.Equal(errorFlat, errorSegmentedNull);

        // Segmentos de 24h vazios ou nulos em modo 24h produzem a mensagem vazia de 24h.
        string emptyFlat = MainForm.FormatGraphSummary("Memória", "%", [40], []);
        string emptySegmentedList = MainForm.FormatGraphSummary("Memória", "%", [40], [], dayActive: true);
        string emptyInnerSegment = MainForm.FormatGraphSummary("Memória", "%", [40], [[]], dayActive: true);
        string emptySegmentedNullActive = MainForm.FormatGraphSummary("Memória", "%", [40], null, dayActive: true);
        string emptySegmentedNullLoaded = MainForm.FormatGraphSummary("Memória", "%", [40], null, dayActive: false, dayState: CardDayState.Loaded);
        Assert.Equal("Memória, últimas 24 horas: sem histórico disponível", emptyFlat);
        Assert.Equal(emptyFlat, emptySegmentedList);
        Assert.Equal(emptyFlat, emptyInnerSegment);
        Assert.Equal(emptyFlat, emptySegmentedNullActive);
        Assert.Equal(emptyFlat, emptySegmentedNullLoaded);

        // Valores apenas não finitos em 24h também retornam a mensagem de histórico indisponível.
        List<(DateTime Time, double Value)> nonFiniteFlatList =
        [
            (t0.AddMinutes(-3), double.NaN),
            (t0.AddMinutes(-2), double.PositiveInfinity),
            (t0.AddMinutes(-1), double.NegativeInfinity)
        ];
        List<List<(DateTime Time, double Value)>> nonFiniteSegments =
        [
            [(t0.AddMinutes(-3), double.NaN)],
            [(t0.AddMinutes(-2), double.PositiveInfinity), (t0.AddMinutes(-1), double.NegativeInfinity)]
        ];
        string nonFiniteFlat = MainForm.FormatGraphSummary("GPU", "%", [10], nonFiniteFlatList);
        string nonFiniteSegmented = MainForm.FormatGraphSummary("GPU", "%", [10], nonFiniteSegments, dayActive: true);
        Assert.Equal("GPU, últimas 24 horas: sem histórico disponível", nonFiniteFlat);
        Assert.Equal(nonFiniteFlat, nonFiniteSegmented);

        // Mistura de valores finitos e não finitos em múltiplos segmentos mantém mínimo, máximo e contagem idênticos.
        List<(DateTime Time, double Value)> mixedFlatList =
        [
            (t0.AddMinutes(-4), double.NaN),
            (t0.AddMinutes(-3), 25),
            (t0.AddMinutes(-2), double.PositiveInfinity),
            (t0.AddMinutes(-1), 75),
            (t0, double.NegativeInfinity)
        ];
        List<List<(DateTime Time, double Value)>> mixedSegments =
        [
            [(t0.AddMinutes(-4), double.NaN), (t0.AddMinutes(-3), 25)],
            [(t0.AddMinutes(-2), double.PositiveInfinity), (t0.AddMinutes(-1), 75), (t0, double.NegativeInfinity)]
        ];
        string mixedFlat = MainForm.FormatGraphSummary("Temperatura", " °C", [], mixedFlatList);
        string mixedSegmented = MainForm.FormatGraphSummary("Temperatura", " °C", [], mixedSegments, dayActive: true);
        Assert.Equal("Temperatura, últimas 24 horas: mínimo 25 °C, máximo 75 °C (2 leituras)", mixedFlat);
        Assert.Equal(mixedFlat, mixedSegmented);

        // Fallback ao vivo mantém paridade inclusive com liveOnlyInDayMode, valores não finitos e mensagem personalizada.
        string liveFlat = MainForm.FormatGraphSummary("Bateria", "%", [double.NaN, 80, double.PositiveInfinity, 76], null, liveOnlyInDayMode: true);
        string liveSegmented = MainForm.FormatGraphSummary("Bateria", "%", [double.NaN, 80, double.PositiveInfinity, 76], null, dayActive: false, liveOnlyInDayMode: true);
        Assert.Equal("Bateria, ao vivo (último minuto, sem histórico de 24 h): atual 76%, mínimo 76%, máximo 80% (2 leituras)", liveFlat);
        Assert.Equal(liveFlat, liveSegmented);

        string liveEmptyFlat = MainForm.FormatGraphSummary("Bateria", "%", [double.NaN], null, emptyMessage: "  Sem bateria  ", liveOnlyInDayMode: true);
        string liveEmptySegmented = MainForm.FormatGraphSummary("Bateria", "%", [double.NaN], null, dayActive: false, liveOnlyInDayMode: true, emptyMessage: "  Sem bateria  ");
        Assert.Equal("Bateria, ao vivo (último minuto, sem histórico de 24 h): Sem bateria", liveEmptyFlat);
        Assert.Equal(liveEmptyFlat, liveEmptySegmented);

        // Sobrecarga plana com day == null e CardDayState.Loaded preserva fallback ao vivo existente.
        string loadedNullDayFlat = MainForm.FormatGraphSummary("Temperatura", " °C", [50, 62], null, dayState: CardDayState.Loaded);
        Assert.Equal("Temperatura, último minuto: atual 62 °C, mínimo 50 °C, máximo 62 °C (2 leituras)", loadedNullDayFlat);
    }
}
