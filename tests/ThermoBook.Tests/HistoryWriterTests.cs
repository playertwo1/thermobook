using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public partial class HistoryWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "hist-" + Guid.NewGuid().ToString("N"));
    private readonly HistoryWriter _w;
    public HistoryWriterTests() => _w = new HistoryWriter(_dir);
    public void Dispose() { _w.Dispose(); if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly DateTime T = new(2026, 11, 18, 12, 0, 0);
    private static HistorySample S(double temp, double cpu, double gpu = 0, double ram = 50, string modo = "Equilibrado") =>
        new(temp, cpu, gpu, double.NaN, ram, modo);

    private string[] Lines(DateTime day) => File.ReadAllLines(_w.PathFor(day));

    [Fact]
    public async Task Grava_uma_linha_por_minuto_com_temperatura_maxima_e_media_do_resto()
    {
        _w.Add(T.AddSeconds(1), S(50, 10, 0, 40));
        _w.Add(T.AddSeconds(2), S(58.5, 30, 10, 60));
        Assert.False(File.Exists(_w.PathFor(T))); // minuto ainda aberto
        _w.Add(T.AddMinutes(1), S(40, 0));         // minuto novo fecha o anterior
        await _w.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var l = Lines(T);
        Assert.Equal(HistoryWriter.Header, l[0]);
        Assert.Equal("2026-11-18 12:00;58,5;20,0;5,0;;50,0;Equilibrado", l[1]);
        Assert.Equal(2, l.Length);
    }

    [Fact]
    public void Flush_grava_o_minuto_em_andamento()
    {
        _w.Add(T, S(61, 5));
        _w.Flush();
        Assert.Equal("2026-11-18 12:00;61,0;5,0;0,0;;50,0;Equilibrado", Lines(T)[1]);
    }

    [Fact]
    public void Virada_do_dia_vai_para_o_arquivo_do_dia_certo()
    {
        var meiaNoite = new DateTime(2026, 11, 18, 23, 59, 30);
        _w.Add(meiaNoite, S(50, 1));
        _w.Add(meiaNoite.AddSeconds(45), S(51, 2)); // 00:00 do dia 19
        _w.Flush();
        Assert.Equal("2026-11-18 23:59;50,0;1,0;0,0;;50,0;Equilibrado", Assert.Single(Lines(meiaNoite).Skip(1)));
        Assert.Equal("2026-11-19 00:00;51,0;2,0;0,0;;50,0;Equilibrado", Assert.Single(Lines(meiaNoite.AddDays(1)).Skip(1)));
    }

    [Fact]
    public void Valores_ausentes_viram_celula_vazia_e_nao_entram_na_media()
    {
        _w.Add(T, new(double.NaN, 10, double.NaN, double.NaN, double.NaN, "Frio"));
        _w.Add(T.AddSeconds(1), new(double.NaN, 20, double.NaN, double.NaN, double.NaN, "Frio"));
        _w.Flush();
        Assert.Equal("2026-11-18 12:00;;15,0;;;;Frio", Lines(T)[1]);
    }

    [Fact]
    public void Nome_do_modo_nao_quebra_o_csv()
    {
        _w.Add(T, S(50, 1, modo: "a;b\nc"));
        _w.Flush();
        Assert.Equal(7, Lines(T)[1].Split(';').Length);
    }

    [Fact]
    public void Segunda_sessao_no_mesmo_dia_acrescenta_sem_repetir_o_cabecalho()
    {
        _w.Add(T, S(50, 1));
        _w.Flush();
        using var outra = new HistoryWriter(_dir);
        outra.Add(T.AddMinutes(5), S(52, 2));
        outra.Flush();
        var l = Lines(T);
        Assert.Equal(3, l.Length);
        Assert.Single(l, x => x == HistoryWriter.Header);
    }

    [Fact]
    public void Arquivo_aberto_em_outro_programa_nao_perde_a_linha()
    {
        _w.Add(T, S(50, 1));
        _w.Flush();
        string path = _w.PathFor(T);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // como o Excel
        {
            _w.Add(T.AddMinutes(1), S(55, 2));
            _w.Flush(); // falha em silêncio e guarda
        }
        _w.Add(T.AddMinutes(2), S(56, 3)); // próxima chance: grava o que ficou
        _w.Flush();
        var l = Lines(T);
        Assert.Contains(l, x => x.StartsWith("2026-11-18 12:01;55,0"));
        Assert.Contains(l, x => x.StartsWith("2026-11-18 12:02;56,0"));
    }

    [Fact]
    public void Apaga_so_csv_de_data_com_mais_de_30_dias()
    {
        Directory.CreateDirectory(_dir);
        string Make(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, "x"); return p; }
        var velho = Make("2026-10-18.csv");      // 31 dias
        var limite = Make("2026-10-19.csv");     // 30 dias: fica
        var novo = Make("2026-11-18.csv");
        var alheio = Make("anotacoes.csv");
        var alheio2 = Make("2020-01-01.txt");
        var falso = Make("2026-13-45.csv");      // data impossível: não é nosso
        _w.Prune(new DateTime(2026, 11, 18, 8, 0, 0));
        Assert.False(File.Exists(velho));
        Assert.True(File.Exists(limite) && File.Exists(novo) && File.Exists(alheio) && File.Exists(alheio2) && File.Exists(falso));
    }

    [Fact]
    public void Poda_sem_pasta_nao_lanca() => _w.Prune(T);

    // ---- leitura para o gráfico de 24 h (16.2) ----

    [Fact]
    public void Le_o_que_foi_gravado_atravessando_dois_arquivos_e_so_as_24_horas()
    {
        var agora = new DateTime(2026, 11, 19, 0, 30, 0);
        _w.Add(agora.AddHours(-25), S(40, 1));            // fora da janela
        _w.Add(agora.AddHours(-24).AddMinutes(1), S(50, 10, 5, 40)); // dentro, no arquivo do dia 18
        _w.Add(agora.AddMinutes(-31), S(58.5, 30, 10, 60));       // 23:59 do dia 18
        _w.Add(agora, S(60, 20));                          // dia 19
        _w.Flush();

        var p = HistoryReader.Last24h(_dir, agora);
        Assert.Equal(3, p.Count);
        Assert.Equal(agora.AddHours(-24).AddMinutes(1), p[0].Time);
        Assert.Equal((50.0, 10.0, 5.0, 40.0), (p[0].Temp, p[0].Cpu, p[0].Gpu, p[0].Ram));
        Assert.Equal(58.5, p[1].Temp);
        Assert.Equal(agora, p[2].Time);
        Assert.True(p.Zip(p.Skip(1)).All(x => x.First.Time < x.Second.Time));
    }

    [Fact]
    public void Leitura_sem_pasta_ou_com_linha_quebrada_nao_lanca()
    {
        Assert.Empty(HistoryReader.Last24h(_dir, T));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_w.PathFor(T), HistoryWriter.Header + "\nlixo\n2026-11-18 11:00;55,5;1;2;;3;Frio\n2026-11-18 xx:00;1;1;1;;1;Frio\n");
        var p = Assert.Single(HistoryReader.Last24h(_dir, T));
        Assert.Equal(55.5, p.Temp);
    }

    [Fact]
    public void Leitura_funciona_com_o_arquivo_aberto_por_outro_programa()
    {
        Directory.CreateDirectory(_dir);
        _w.Add(T.AddMinutes(-5), S(50, 1));
        _w.Flush();
        using var aberto = new FileStream(_w.PathFor(T), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Single(HistoryReader.Last24h(_dir, T));
    }

    [Fact]
    public void Celula_vazia_vira_NaN_e_sai_da_linha()
    {
        var p = HistoryReader.Parse("2026-11-18 12:00;;15,0;;;;Frio")!.Value;
        Assert.True(double.IsNaN(p.Temp) && double.IsNaN(p.Gpu) && double.IsNaN(p.Ram));
        Assert.Equal(15.0, p.Cpu);
        Assert.Null(HistoryReader.Parse("2026-11-18 12:00;1;2"));
    }

    [Fact]
    public void Linha_so_liga_pontos_proximos_e_ignora_NaN()
    {
        var t = new DateTime(2026, 11, 18, 10, 0, 0);
        var seg = HistoryReader.Segments([(t, 1.0), (t.AddMinutes(1), 2), (t.AddMinutes(2), double.NaN), (t.AddMinutes(3), 3),
            (t.AddMinutes(30), 4), (t.AddMinutes(31), 5)]);
        Assert.Equal(2, seg.Count);
        Assert.Equal([1.0, 2, 3], seg[0].Select(x => x.Value));
        Assert.Equal([4.0, 5], seg[1].Select(x => x.Value));
        Assert.Empty(HistoryReader.Segments([]));
    }

    [Fact]
    public void Amostra_vem_do_snapshot()
    {
        var snap = new Snapshot(12, 2, 100, 30, 0, 0, 0, 4e9, 8e9, 0, 0, 0, 0, [50, 61]);
        var a = HistorySample.From(snap, "Frio");
        Assert.Equal((61.0, 12.0, 30.0, 50.0, "Frio"), (a.Temp, a.Cpu, a.Gpu, a.Ram, a.Mode));
        Assert.True(double.IsNaN(HistorySample.From(snap with { Temps = [] }, "x").Temp));
        Assert.True(double.IsNaN(HistorySample.From(snap with { RamTotal = 0 }, "x").Ram));
    }

    [Fact]
    public void Historico_vem_ligado_por_padrao_e_settings_antigo_carrega()
    {
        Assert.True(new Settings().History);
        var path = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        Assert.True(new SettingsStore(path).Load().History);
    }

    [Fact]
    public void Add_acumula_todas_as_metricas_inclusive_gpu_temp_sem_perder_precisao()
    {
        _w.Add(T.AddSeconds(2), new HistorySample(60, 10, 20, 50, 40, "Equilibrado"));
        _w.Add(T.AddSeconds(4), new HistorySample(64, 30, double.NaN, 70, 60, "Equilibrado"));
        _w.Flush();

        var lines = Lines(T);
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-11-18 12:00;64,0;20,0;20,0;60,0;50,0;Equilibrado", lines[1]);
    }

    [Fact]
    public async Task Add_nao_executa_IO_na_thread_chamadora_e_retorna_imediatamente_com_disco_bloqueado()
    {
        int callerThreadId = Environment.CurrentManagedThreadId;
        int writeThreadId = -1;
        var writtenLines = new List<string>();
        using var writeStarted = new ManualResetEventSlim(false);
        using var allowWrite = new ManualResetEventSlim(false);

        using var writer = new HistoryWriter(
            _dir,
            writeDay: (_, lines) =>
            {
                Volatile.Write(ref writeThreadId, Environment.CurrentManagedThreadId);
                writeStarted.Set();
                allowWrite.Wait(TimeSpan.FromSeconds(5));
                lock (writtenLines) writtenLines.AddRange(lines);
            });

        try
        {
            writer.Add(T, S(50, 10));
            writer.Add(T.AddMinutes(1), S(52, 20)); // fecha 12:00 e acorda o worker em segundo plano

            Assert.True(writeStarted.Wait(TimeSpan.FromSeconds(5)));

            // Enquanto a gravação em disco está travada no worker, novas chamadas a Add não bloqueiam.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            writer.Add(T.AddMinutes(2), S(54, 30)); // fecha 12:01
            for (int sec = 1; sec <= 5; sec++)
                writer.Add(T.AddMinutes(2).AddSeconds(sec), S(55, 35));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"Add bloqueou por {sw.ElapsedMilliseconds} ms");
            Assert.NotEqual(callerThreadId, Volatile.Read(ref writeThreadId));
        }
        finally
        {
            allowWrite.Set();
        }

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        lock (writtenLines)
        {
            Assert.Equal(2, writtenLines.Count);
            Assert.StartsWith("2026-11-18 12:00;50,0;", writtenLines[0]);
            Assert.StartsWith("2026-11-18 12:01;52,0;", writtenLines[1]);
        }
    }

    [Fact]
    public async Task Arquivo_bloqueado_aplica_backoff_exponencial_e_persiste_tudo_ao_liberar()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 1, 0, TimeSpan.Zero));
        int openAttempts = 0;
        var attemptSeconds = new List<double>();
        var t0 = fakeTime.GetUtcNow();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (day, lines) =>
            {
                Interlocked.Increment(ref openAttempts);
                lock (attemptSeconds) attemptSeconds.Add((fakeTime.GetUtcNow() - t0).TotalSeconds);

                Directory.CreateDirectory(_dir);
                string path = Path.Combine(_dir, day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".csv");
                bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                using var sw = new StreamWriter(file, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                if (isNew) sw.WriteLine(HistoryWriter.Header);
                foreach (var line in lines) sw.WriteLine(line);
            });

        // Cria o arquivo inicial para simular Excel segurando o CSV do dia aberto.
        writer.Add(T, S(50, 10));
        writer.Flush();
        Interlocked.Exchange(ref openAttempts, 0);
        lock (attemptSeconds) attemptSeconds.Clear();

        string csvPath = writer.PathFor(T);
        using (new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Fecha o minuto 12:01 em t=0s e continua alimentando 1 Hz por 60 segundos.
            writer.Add(T.AddMinutes(1), S(55, 20));
            writer.Add(T.AddMinutes(2), S(56, 25)); // fecha 12:01 -> tentativa #1 em t=0s (backoff 5s)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

            for (int sec = 1; sec <= 60; sec++)
            {
                fakeTime.Advance(TimeSpan.FromSeconds(1));
                writer.Add(T.AddMinutes(2).AddSeconds(sec), S(56 + (sec % 3), 25));
                await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }

            // Em 60 s sob lock: tentativas em 0 s, 5 s, 15 s e 35 s (4 <= 5, contra 60 antes).
            Assert.Equal(4, Volatile.Read(ref openAttempts));
            lock (attemptSeconds) Assert.Equal([0, 5, 15, 35], attemptSeconds);

            // Próximo retry ocorre aos 75 s (+40 s) e depois estabiliza no teto de 60 s (135 s).
            fakeTime.Advance(TimeSpan.FromSeconds(14)); // t = 74 s
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(4, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(1));  // t = 75 s -> tentativa #5 (backoff passa ao teto de 60 s)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(59)); // t = 134 s
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(1));  // t = 135 s -> tentativa #6 (1 por minuto no teto)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(6, Volatile.Read(ref openAttempts));
        }

        // Lock liberado: ao expirar o backoff de 60 s, todas as linhas pendentes são gravadas e o backoff zera.
        fakeTime.Advance(TimeSpan.FromSeconds(60)); // t = 195 s
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(7, Volatile.Read(ref openAttempts));

        // Sucesso zerou o backoff: próximo minuto fechado grava imediatamente sem precisar avançar o relógio.
        writer.Add(T.AddMinutes(4), S(60, 30)); // fecha 12:03
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(8, Volatile.Read(ref openAttempts));

        var lines = File.ReadAllLines(csvPath);
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:01;55,0;"));
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:02;58,0;"));
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:03;"));
    }

    [Fact]
    public async Task SchedulePrune_executa_limpeza_em_segundo_plano_sem_bloquear_chamador()
    {
        Directory.CreateDirectory(_dir);
        string velho = Path.Combine(_dir, "2026-10-18.csv");
        string novo = Path.Combine(_dir, "2026-11-18.csv");
        File.WriteAllText(velho, "x");
        File.WriteAllText(novo, "x");

        int callerThreadId = Environment.CurrentManagedThreadId;
        int pruneThreadId = -1;
        using var pruneStarted = new ManualResetEventSlim(false);
        using var allowPrune = new ManualResetEventSlim(false);

        using var writer = new HistoryWriter(
            _dir,
            pruneDay: today =>
            {
                Volatile.Write(ref pruneThreadId, Environment.CurrentManagedThreadId);
                pruneStarted.Set();
                allowPrune.Wait(TimeSpan.FromSeconds(5));
                new HistoryWriter(_dir).Prune(today);
            });

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            writer.SchedulePrune(new DateTime(2026, 11, 18, 8, 0, 0));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"SchedulePrune bloqueou por {sw.ElapsedMilliseconds} ms");
            Assert.True(pruneStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(callerThreadId, Volatile.Read(ref pruneThreadId));
        }
        finally
        {
            allowPrune.Set();
        }

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(File.Exists(velho));
        Assert.True(File.Exists(novo));
    }

    [Fact]
    public async Task Flush_e_Dispose_nao_travam_com_arquivo_bloqueado_e_respeitam_timeout()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        int attempts = 0;

        using (var lockedWriter = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                throw new IOException("arquivo em uso");
            }))
        {
            lockedWriter.Add(T, S(50, 10));
            lockedWriter.Add(T.AddMinutes(1), S(55, 20)); // fecha 12:00 -> falha e entra em backoff de 5 s
            await lockedWriter.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, Volatile.Read(ref attempts));

            // Flush fura o backoff ativo, tenta imediatamente e retorna false sem travar.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool flushed = lockedWriter.Flush();
            lockedWriter.Dispose();
            sw.Stop();

            Assert.False(flushed);
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Flush/Dispose levou {sw.ElapsedMilliseconds} ms");
        }

        // Quando o disco trava de verdade, Flush respeita o timeout limitado.
        using var writeStarted = new ManualResetEventSlim(false);
        using var releaseWrite = new ManualResetEventSlim(false);
        using var stalledWriter = new HistoryWriter(
            _dir,
            writeDay: (_, _) =>
            {
                writeStarted.Set();
                releaseWrite.Wait(TimeSpan.FromSeconds(5));
            });

        try
        {
            stalledWriter.Add(T, S(50, 10));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            stalledWriter.Flush(timeoutMs: 120);
            sw.Stop();

            Assert.True(writeStarted.IsSet);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Flush ignorou timeout ({sw.ElapsedMilliseconds} ms)");
        }
        finally
        {
            releaseWrite.Set();
        }
    }

    [Fact]
    public async Task Fila_pendente_mantem_limite_de_1440_linhas_e_ordem_cronologica_apos_falha()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                if (Volatile.Read(ref shouldFail)) throw new IOException("bloqueado");
                lock (written) written.AddRange(lines);
            });

        // Gera 1.450 minutos fechados enquanto o disco falha: apenas os 1.440 mais recentes devem sobreviver em ordem.
        var start = new DateTime(2026, 11, 18, 0, 0, 0);
        for (int i = 0; i <= 1450; i++)
            writer.Add(start.AddMinutes(i), S(40 + (i % 10), 10));

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref shouldFail, false);
        writer.Flush(); // fecha o minuto 1450 também -> mantém os últimos 1.440

        lock (written)
        {
            Assert.Equal(HistoryWriter.MaxPendingRows, written.Count);
            Assert.StartsWith(start.AddMinutes(11).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ";", written[0]);
            Assert.StartsWith(start.AddMinutes(1450).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ";", written[^1]);
        }
    }

    [Fact]
    public void Flush_conclui_em_thread_dedicada_mesmo_com_ThreadPool_saturado()
    {
        ThreadPool.GetMinThreads(out int minWorker, out _);
        int activeWorkers = Math.Clamp(minWorker, 2, 32);
        int queuedFlood = activeWorkers * 4;
        using var poolStarted = new CountdownEvent(activeWorkers);
        using var poolExited = new CountdownEvent(activeWorkers + queuedFlood);
        using var releasePool = new ManualResetEventSlim(false);

        for (int i = 0; i < activeWorkers; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    poolStarted.Signal();
                    releasePool.Wait(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    poolExited.Signal();
                }
            }, null);
        }

        poolStarted.Wait(TimeSpan.FromSeconds(15));

        for (int i = 0; i < queuedFlood; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    releasePool.Wait(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    poolExited.Signal();
                }
            }, null);
        }

        try
        {
            using var writer = new HistoryWriter(_dir);
            writer.Add(T, S(63.5, 42, 15, 55, "Desempenho"));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool flushed = writer.Flush();
            sw.Stop();

            Assert.True(flushed);
            Assert.True(
                sw.Elapsed < TimeSpan.FromMilliseconds(BackgroundTimers.ShutdownDrainTimeoutMs),
                $"Flush levou {sw.ElapsedMilliseconds} ms com ThreadPool saturado");

            string path = writer.PathFor(T);
            Assert.True(File.Exists(path));
            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Equal(HistoryWriter.Header, lines[0]);
            Assert.Equal("2026-11-18 12:00;63,5;42,0;15,0;;55,0;Desempenho", lines[1]);
        }
        finally
        {
            releasePool.Set();
            poolExited.Wait(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void Dispose_transfere_limpeza_para_thread_dedicada_quando_gravacao_ultrapassa_timeout()
    {
        using var writeStarted = new ManualResetEventSlim(false);
        using var releaseWrite = new ManualResetEventSlim(false);
        bool isThreadPool = true;
        bool isBackground = false;
        Exception? workerException = null;

        var writer = new HistoryWriter(
            _dir,
            writeDay: (_, _) =>
            {
                try
                {
                    isThreadPool = Thread.CurrentThread.IsThreadPoolThread;
                    isBackground = Thread.CurrentThread.IsBackground;
                    writeStarted.Set();
                    releaseWrite.Wait(TimeSpan.FromSeconds(10));
                }
                catch (Exception ex)
                {
                    workerException = ex;
                    throw;
                }
            },
            disposeTimeoutMs: 80);

        try
        {
            writer.Add(T, S(50, 10));
            bool flushed = writer.Flush(timeoutMs: 80);

            Assert.False(flushed);
            Assert.True(writeStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(isThreadPool);
            Assert.True(isBackground);

            writer.Dispose();
            writer.Dispose(); // idempotente
            Assert.False(writer.Flush(timeoutMs: 50));
            Assert.False(writer.IsSignalDisposed);

            releaseWrite.Set();

            Assert.True(SpinWait.SpinUntil(() => writer.IsSignalDisposed, TimeSpan.FromSeconds(5)));
            Assert.Null(workerException);
        }
        finally
        {
            releaseWrite.Set();
            writer.Dispose();
        }
    }

    [Fact]
    public void Writer_nao_utilizado_nao_cria_thread_e_descarta_wait_handle()
    {
        var writer = new HistoryWriter(_dir);
        Assert.False(writer.HasWorkerThread);
        Assert.True(writer.Flush());
        Assert.False(writer.HasWorkerThread);

        writer.Dispose();
        Assert.False(writer.HasWorkerThread);
        Assert.True(writer.IsSignalDisposed);
    }

    [Fact]
    public async Task Excecao_inesperada_no_writeDay_retorna_false_no_Flush_mantem_fila_e_permite_recuperacao()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        int attempts = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                Interlocked.Increment(ref attempts);
                if (Volatile.Read(ref shouldFail))
                    throw new InvalidOperationException("falha inesperada ao gravar");
                lock (written) written.AddRange(lines);
            });

        writer.Add(T, S(50, 10));
        bool firstFlush = writer.Flush();

        Assert.False(firstFlush);
        Assert.Equal(1, Volatile.Read(ref attempts));
        Assert.True(writer.HasWorkerThread);

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref shouldFail, false);
        writer.Add(T.AddMinutes(1), S(55, 20));
        bool secondFlush = writer.Flush();

        Assert.True(secondFlush);
        Assert.Equal(2, Volatile.Read(ref attempts));
        lock (written)
        {
            Assert.Equal(2, written.Count);
            Assert.StartsWith("2026-11-18 12:00;50,0;", written[0]);
            Assert.StartsWith("2026-11-18 12:01;55,0;", written[1]);
        }
    }

    [Fact]
    public async Task Excecao_inesperada_no_pruneDay_nao_encerra_worker_e_gravacoes_seguem_funcionando()
    {
        int pruneCalls = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            writeDay: (_, lines) =>
            {
                lock (written) written.AddRange(lines);
            },
            pruneDay: _ =>
            {
                Interlocked.Increment(ref pruneCalls);
                throw new InvalidOperationException("falha inesperada na poda");
            });

        writer.SchedulePrune(T);
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref pruneCalls));
        Assert.True(writer.HasWorkerThread);

        writer.Add(T, S(61.5, 30));
        bool flushed = writer.Flush();

        Assert.True(flushed);
        lock (written)
        {
            Assert.Single(written);
            Assert.StartsWith("2026-11-18 12:00;61,5;", written[0]);
        }
    }

    [Fact]
    public async Task Segundo_Flush_durante_lote_com_falha_tenta_nova_gravacao_para_o_segundo_chamador()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        using var firstAttemptStarted = new ManualResetEventSlim(false);
        using var releaseFirstAttempt = new ManualResetEventSlim(false);
        int attempts = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                int attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1)
                {
                    firstAttemptStarted.Set();
                    releaseFirstAttempt.Wait(TimeSpan.FromSeconds(5));
                    throw new IOException("arquivo bloqueado na primeira tentativa");
                }
                lock (written) written.AddRange(lines);
            });

        writer.Add(T, S(52, 15));
        var firstFlushTask = Task.Run(() => writer.Flush());
        Assert.True(firstAttemptStarted.Wait(TimeSpan.FromSeconds(5)));

        var secondFlushTask = Task.Run(() => writer.Flush());
        // Garante que o segundo Flush entrou na fila antes de liberar a primeira tentativa.
        await Task.Delay(50);
        releaseFirstAttempt.Set();

        Assert.False(await firstFlushTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await secondFlushTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, Volatile.Read(ref attempts));
        lock (written)
        {
            Assert.Single(written);
            Assert.StartsWith("2026-11-18 12:00;52,0;", written[0]);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utcNow = start;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _utcNow;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            lock (_lock)
            {
                if (dueTime != Timeout.InfiniteTimeSpan)
                    _timers.Add(timer);
            }
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<FakeTimer>? due = null;
            lock (_lock)
            {
                _utcNow += delta;
                for (int i = _timers.Count - 1; i >= 0; i--)
                {
                    var t = _timers[i];
                    if (t.Disposed)
                    {
                        _timers.RemoveAt(i);
                        continue;
                    }
                    if (t.FireAt <= _utcNow)
                    {
                        due ??= [];
                        due.Add(t);
                        if (t.Period == Timeout.InfiniteTimeSpan || t.Period <= TimeSpan.Zero)
                            _timers.RemoveAt(i);
                        else
                            t.FireAt = _utcNow + t.Period;
                    }
                }
            }

            if (due is null) return;
            foreach (var t in due) t.Invoke();
        }

        internal void UpdateTimer(FakeTimer timer, TimeSpan dueTime, TimeSpan period)
        {
            lock (_lock)
            {
                if (timer.Disposed) return;
                timer.Period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    _timers.Remove(timer);
                }
                else
                {
                    timer.FireAt = _utcNow + dueTime;
                    if (!_timers.Contains(timer)) _timers.Add(timer);
                }
            }
        }

        internal void RemoveTimer(FakeTimer timer)
        {
            lock (_lock)
            {
                timer.Disposed = true;
                _timers.Remove(timer);
            }
        }

        internal sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public DateTimeOffset FireAt;
            public TimeSpan Period;
            public bool Disposed;

            public FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Period = period;
                FireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner.GetUtcNow() + dueTime;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                _owner.UpdateTimer(this, dueTime, period);
                return true;
            }

            public void Invoke()
            {
                if (!Disposed) _callback(_state);
            }

            public void Dispose() => _owner.RemoveTimer(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
