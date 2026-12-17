using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ThermoBook.Services;

/// <summary>Uma leitura para o histórico. Valor ausente = NaN (vira célula vazia).</summary>
internal readonly record struct HistorySample(double Temp, double Cpu, double Gpu, double GpuTemp, double Ram, string Mode)
{
    public static HistorySample From(Snapshot s, string mode) => new(
        s.TempMax ?? double.NaN, s.CpuUse, s.Gpu, s.GpuTemp ?? double.NaN,
        s.RamPercent ?? double.NaN, mode);
}

/// <summary>Uma linha do histórico lida do CSV. Célula vazia = NaN.</summary>
internal readonly record struct HistoryPoint(DateTime Time, double Temp, double Cpu, double Gpu, double Ram);

/// <summary>Erro de leitura em um arquivo diário de histórico.</summary>
internal sealed record HistoryReadError(string Path, string Message);

/// <summary>Resultado estruturado da leitura de 24 h: pontos lidos e eventuais erros de E/S ou permissão por arquivo.</summary>
internal sealed record HistoryReadResult(
    IReadOnlyList<HistoryPoint> Points,
    IReadOnlyList<HistoryReadError> Errors)
{
    public bool HasErrors => Errors.Count > 0;
    public bool HasPoints => Points.Count > 0;
}

/// <summary>Estado de saúde da gravação do histórico em segundo plano.</summary>
internal sealed record HistoryWriteStatus(
    string? LastError,
    int PendingRows,
    int DroppedRows)
{
    public static readonly HistoryWriteStatus Healthy = new(null, 0, 0);
    public bool HasError => !string.IsNullOrWhiteSpace(LastError);
    public bool HasWarning => HasError || DroppedRows > 0;
}

/// <summary>Lê os CSVs do <see cref="HistoryWriter"/> para o gráfico de 24 h. Linhas quebradas e arquivos ausentes são pulados; falhas de E/S e permissão são reportadas.</summary>
internal static class HistoryReader
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Pontos das 24 h até <paramref name="now"/>, em ordem de hora. Pode atravessar dois arquivos.</summary>
    public static List<HistoryPoint> Last24h(string dir, DateTime now) => [.. ReadLast24h(dir, now).Points];

    /// <summary>Lê as últimas 24 h até <paramref name="now"/> retornando os pontos válidos e os erros de leitura por arquivo.</summary>
    public static HistoryReadResult ReadLast24h(string dir, DateTime now)
    {
        var from = now.AddHours(-24);
        var points = new List<HistoryPoint>();
        var errors = new List<HistoryReadError>();
        for (var day = from.Date; day <= now.Date; day = day.AddDays(1))
        {
            string path = Path.Combine(dir, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");
            var (lines, error) = ReadLines(path);
            if (error is not null)
            {
                errors.Add(error);
                continue;
            }
            foreach (var line in lines)
                if (Parse(line) is { } p && p.Time >= from && p.Time <= now) points.Add(p);
        }
        points.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new HistoryReadResult(points, errors);
    }

    private static (List<string> Lines, HistoryReadError? Error) ReadLines(string path)
    {
        try
        {
            if (!File.Exists(path)) return ([], null);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(file, Encoding.UTF8);
            var lines = new List<string>();
            while (r.ReadLine() is { } l) lines.Add(l);
            return (lines, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            string message = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
            return ([], new HistoryReadError(path, message));
        }
    }

    internal static HistoryPoint? Parse(string line)
    {
        var c = line.Split(';');
        if (c.Length != 7 || !DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        double N(string s) => double.TryParse(s, NumberStyles.Float, Pt, out var v) ? v : double.NaN;
        return new(t, N(c[1]), N(c[2]), N(c[3]), N(c[5]));
    }

    /// <summary>Parte a série onde há buraco (app fechado): linha só liga pontos a até <paramref name="gapMinutes"/> minutos um do outro. NaN sai.</summary>
    public static List<List<(DateTime Time, double Value)>> Segments(IEnumerable<(DateTime Time, double Value)> series, int gapMinutes = 3)
    {
        var result = new List<List<(DateTime, double)>>();
        DateTime? last = null;
        foreach (var (time, value) in series)
        {
            if (!double.IsFinite(value)) continue;
            if (last is null || (time - last.Value).TotalMinutes > gapMinutes) result.Add([]);
            result[^1].Add((time, value));
            last = time;
        }
        return result;
    }
}

/// <summary>
/// Histórico (fase 16): junta as leituras de cada minuto e grava uma linha em <c>AAAA-MM-DD.csv</c> (um arquivo por dia).
/// Formato para o Excel em português: <c>;</c> entre colunas e vírgula decimal. Temperatura = máxima do minuto; o resto, a média.
/// Não consulta sensor: só recebe leituras em memória em <see cref="Add"/> e grava/limpa em segundo plano com backoff exponencial.
/// </summary>
internal sealed partial class HistoryWriter : IDisposable
{
    internal const string Header = "hora;temperatura_c;cpu_pct;gpu_pct;gpu_temperatura_c;ram_pct;modo";
    internal const int KeepDays = 30;
    internal const int MaxPendingRows = 1440;
    internal static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})\.csv$", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    private readonly string _dir;
    private readonly TimeProvider _timeProvider;
    private readonly Action<DateTime, IReadOnlyList<string>> _writeDay;
    private readonly Action<DateTime> _pruneDay;

    private readonly object _gate = new();
    private readonly List<(DateTime Minute, string Line)> _pending = []; // linhas que ainda não foram para o disco (ex.: arquivo aberto no Excel)
    private readonly List<TaskCompletionSource<bool>> _flushWaiters = [];
    private readonly List<TaskCompletionSource<bool>> _idleWaiters = [];
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly int _disposeTimeoutMs;

    private DateTime? _minute;
    private double _tempMax = double.NaN;
    private readonly double[] _sum = new double[4]; // cpu, gpu, gpu°C, ram
    private readonly int[] _count = new int[4];
    private string _mode = "";

    private DateTime? _pendingPruneDate;
    private TimeSpan _backoff = TimeSpan.Zero;
    private DateTimeOffset? _nextRetryAt;
    private string? _lastWriteError;
    private int _droppedRows;
    private HistoryWriteStatus _writeStatus = HistoryWriteStatus.Healthy;
    private bool _flushRequested;
    private bool _writing;
    private bool _isIdle = true;
    private bool _disposed;
    private Thread? _workerThread;
    private int _cleanupState; // 0 = ativo, 1 = posse transferida para WorkerLoop(), 2 = WorkerLoop() já encerrou

    internal bool IsSignalDisposed => _signal.SafeWaitHandle.IsClosed;
    internal bool HasWorkerThread => Volatile.Read(ref _workerThread) is not null;

    /// <summary>Estado atual de saúde da gravação (erro ativo, linhas pendentes e linhas descartadas).</summary>
    public HistoryWriteStatus WriteStatus
    {
        get { lock (_gate) return _writeStatus; }
    }

    /// <summary>Disparado quando o estado de erro/pendentes/descartados da gravação muda (fora do lock interno).</summary>
    public event Action<HistoryWriteStatus>? WriteStatusChanged;

    public HistoryWriter(string dir)
        : this(dir, TimeProvider.System, writeDay: null, pruneDay: null)
    {
    }

    internal HistoryWriter(
        string dir,
        TimeProvider? timeProvider = null,
        Action<DateTime, IReadOnlyList<string>>? writeDay = null,
        Action<DateTime>? pruneDay = null,
        int disposeTimeoutMs = BackgroundTimers.ShutdownDrainTimeoutMs)
    {
        _dir = dir;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _writeDay = writeDay ?? WriteDayToDisk;
        _pruneDay = pruneDay ?? ExecutePrune;
        _disposeTimeoutMs = Math.Max(0, disposeTimeoutMs);
    }

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermoBook", "historico");

    internal string PathFor(DateTime day) => Path.Combine(_dir, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");

    internal static TimeSpan NextBackoff(TimeSpan current) =>
        current <= TimeSpan.Zero
            ? InitialBackoff
            : TimeSpan.FromTicks(Math.Min(current.Ticks * 2, MaxBackoff.Ticks));

    /// <summary>Soma a leitura ao minuto de <paramref name="now"/>; ao entrar num minuto novo, enfileira o anterior para gravação em segundo plano.</summary>
    public void Add(DateTime now, HistorySample sample)
    {
        bool shouldSignal = false;
        HistoryWriteStatus? statusToNotify = null;
        lock (_gate)
        {
            if (_disposed) return;
            var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            if (_minute is { } m && minute != m)
            {
                CloseLocked();
                statusToNotify = UpdateWriteStatusLocked();
                _isIdle = false;
                EnsureWorkerStartedLocked();
                shouldSignal = true;
            }
            _minute = minute;
            if (double.IsFinite(sample.Temp) && (double.IsNaN(_tempMax) || sample.Temp > _tempMax)) _tempMax = sample.Temp;
            Accumulate(0, sample.Cpu);
            Accumulate(1, sample.Gpu);
            Accumulate(2, sample.GpuTemp);
            Accumulate(3, sample.Ram);
            _mode = sample.Mode;
        }

        NotifyWriteStatus(statusToNotify);
        if (shouldSignal) SignalWorker();
    }

    private void Accumulate(int index, double value)
    {
        if (double.IsFinite(value)) { _sum[index] += value; _count[index]++; }
    }

    /// <summary>Agenda a limpeza de arquivos com mais de <see cref="KeepDays"/> dias no worker em segundo plano sem bloquear quem chama.</summary>
    public void SchedulePrune(DateTime today)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pendingPruneDate = today.Date;
            _isIdle = false;
            EnsureWorkerStartedLocked();
        }
        SignalWorker();
    }

    /// <summary>Fecha o minuto em andamento (ao sair do app), fura qualquer backoff ativo e aguarda a tentativa de gravação até o limite informado.</summary>
    public bool Flush(int timeoutMs = BackgroundTimers.ShutdownDrainTimeoutMs)
    {
        TaskCompletionSource<bool>? waiter = null;
        HistoryWriteStatus? statusToNotify = null;
        lock (_gate)
        {
            if (_disposed) return false;
            if (_minute is not null)
            {
                CloseLocked();
                statusToNotify = UpdateWriteStatusLocked();
            }
            if (_pending.Count == 0 && !_writing)
            {
                // Sem trabalho pendente; ainda assim notifica caso algum status tenha mudado.
                goto Done;
            }

            waiter = new TaskCompletionSource<bool>();
            _flushWaiters.Add(waiter);
            _flushRequested = true;
            _isIdle = false;
            EnsureWorkerStartedLocked();
        }

    Done:
        NotifyWriteStatus(statusToNotify);
        if (waiter is null) return true;
        SignalWorker();
        return waiter.Task.Wait(Math.Max(0, timeoutMs)) && waiter.Task.Result;
    }

    /// <summary>Aguarda o worker em segundo plano concluir qualquer gravação/poda imediata sem fechar o minuto em andamento.</summary>
    internal Task WaitForIdleAsync(CancellationToken ct = default)
    {
        TaskCompletionSource<bool> waiter;
        lock (_gate)
        {
            if (_disposed || (_isIdle && IsIdleLocked(_timeProvider.GetUtcNow())))
                return Task.CompletedTask;

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idleWaiters.Add(waiter);
        }

        return ct.CanBeCanceled ? waiter.Task.WaitAsync(ct) : waiter.Task;
    }

    private void CloseLocked()
    {
        string Avg(int i) => _count[i] == 0 ? "" : (_sum[i] / _count[i]).ToString("0.0", Pt);
        string temp = double.IsNaN(_tempMax) ? "" : _tempMax.ToString("0.0", Pt);
        string mode = _mode.Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ');
        var minute = _minute!.Value;
        _pending.Add((minute, $"{minute:yyyy-MM-dd HH:mm};{temp};{Avg(0)};{Avg(1)};{Avg(2)};{Avg(3)};{mode}"));
        _minute = null;
        _tempMax = double.NaN;
        Array.Clear(_sum);
        Array.Clear(_count);
        TrimPendingLocked();
    }

    private void TrimPendingLocked()
    {
        if (_pending.Count > MaxPendingRows)
        {
            int dropped = _pending.Count - MaxPendingRows;
            _pending.RemoveRange(0, dropped); // no máximo um dia de espera
            _droppedRows += dropped;
        }
    }

    private HistoryWriteStatus? UpdateWriteStatusLocked()
    {
        var next = _lastWriteError is not null || _droppedRows > 0
            ? new HistoryWriteStatus(_lastWriteError, _pending.Count, _droppedRows)
            : HistoryWriteStatus.Healthy;
        if (next == _writeStatus) return null;
        _writeStatus = next;
        return next;
    }

    private void NotifyWriteStatus(HistoryWriteStatus? status)
    {
        if (status is not null) WriteStatusChanged?.Invoke(status);
    }

    private void EnsureWorkerStartedLocked()
    {
        if (_workerThread is null && !_disposed)
        {
            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "ThermoBook histórico",
            };
            Volatile.Write(ref _workerThread, thread);
            thread.Start();
        }
    }

    private void SignalWorker()
    {
        try { _signal.Set(); }
        catch (ObjectDisposedException) { }
    }

    private bool IsIdleLocked(DateTimeOffset now) =>
        !_writing
        && _pendingPruneDate is null
        && !_flushRequested
        && (_pending.Count == 0 || (_nextRetryAt is { } retryAt && now < retryAt));

    private void WorkerLoop()
    {
        var ct = _cts.Token;
        var waitHandles = new WaitHandle[] { ct.WaitHandle, _signal };
        try
        {
            while (!ct.IsCancellationRequested)
            {
                DateTime? pruneDate = null;
                List<(DateTime Minute, string Line)>? batch = null;
                List<TaskCompletionSource<bool>>? activeFlushWaiters = null;
                TimeSpan? waitDelay = null;

                lock (_gate)
                {
                    var now = _timeProvider.GetUtcNow();

                    if (_pendingPruneDate is { } pd)
                    {
                        pruneDate = pd;
                        _pendingPruneDate = null;
                        _writing = true;
                        _isIdle = false;
                    }
                    else if (_pending.Count > 0 && (_flushRequested || _nextRetryAt is null || now >= _nextRetryAt.Value))
                    {
                        batch = [.. _pending];
                        _pending.Clear();
                        if (_flushWaiters.Count > 0)
                        {
                            activeFlushWaiters = [.. _flushWaiters];
                            _flushWaiters.Clear();
                        }
                        _flushRequested = false;
                        _writing = true;
                        _isIdle = false;
                    }
                    else
                    {
                        if (_pending.Count == 0 && _flushWaiters.Count > 0)
                        {
                            activeFlushWaiters = [.. _flushWaiters];
                            _flushWaiters.Clear();
                            _flushRequested = false;
                        }

                        if (_pending.Count > 0 && _nextRetryAt is { } retryAt)
                        {
                            var remaining = retryAt - now;
                            waitDelay = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
                        }
                    }
                }

                if (pruneDate is { } dateToPrune)
                {
                    _pruneDay(dateToPrune);
                    lock (_gate) _writing = false;
                    continue;
                }

                if (batch is not null)
                {
                    var (failed, batchError) = WriteBatch(batch);
                    List<TaskCompletionSource<bool>>? extraFlushWaiters = null;
                    HistoryWriteStatus? statusToNotify;

                    lock (_gate)
                    {
                        _writing = false;
                        if (failed.Count > 0)
                        {
                            _pending.InsertRange(0, failed);
                            TrimPendingLocked();
                            _lastWriteError = batchError ?? "Falha ao gravar o arquivo de histórico.";
                            _backoff = NextBackoff(_backoff);
                            _nextRetryAt = _timeProvider.GetUtcNow() + _backoff;
                        }
                        else
                        {
                            _lastWriteError = null;
                            _droppedRows = 0;
                            _backoff = TimeSpan.Zero;
                            _nextRetryAt = null;
                            if (_pending.Count == 0 && _flushWaiters.Count > 0)
                            {
                                extraFlushWaiters = [.. _flushWaiters];
                                _flushWaiters.Clear();
                                _flushRequested = false;
                            }
                        }
                        statusToNotify = UpdateWriteStatusLocked();
                    }

                    NotifyWriteStatus(statusToNotify);
                    CompleteAll(activeFlushWaiters, result: true);
                    CompleteAll(extraFlushWaiters, result: true);
                    continue;
                }

                CompleteAll(activeFlushWaiters, result: true);

                WaitForSignalOrDelay(waitDelay, waitHandles, ct);
            }
        }
        finally
        {
            CompleteAllPendingWaiters();
            // Se Dispose() expirou no Join e transferiu a posse (1), descartamos _signal e _cts aqui.
            if (Interlocked.CompareExchange(ref _cleanupState, 2, 0) == 1)
            {
                _signal.Dispose();
                _cts.Dispose();
            }
        }
    }

    private void PublishIdleIfReady()
    {
        List<TaskCompletionSource<bool>>? doneIdle = null;
        lock (_gate)
        {
            if (IsIdleLocked(_timeProvider.GetUtcNow()))
            {
                _isIdle = true;
                if (_idleWaiters.Count > 0)
                {
                    doneIdle = [.. _idleWaiters];
                    _idleWaiters.Clear();
                }
            }
        }
        CompleteAll(doneIdle, result: true);
    }

    private void WaitForSignalOrDelay(TimeSpan? delay, WaitHandle[] waitHandles, CancellationToken ct)
    {
        if (delay is not null && delay.Value <= TimeSpan.Zero) return;

        using var retryTimer = delay is { } d
            ? _timeProvider.CreateTimer(static state => ((HistoryWriter)state!).SignalWorker(), this, d, Timeout.InfiniteTimeSpan)
            : null;

        PublishIdleIfReady();
        if (ct.IsCancellationRequested) return;

        try
        {
            if (WaitHandle.WaitAny(waitHandles) == 0)
                return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        lock (_gate) _isIdle = false;
    }

    private (List<(DateTime Minute, string Line)> Failed, string? LastError) WriteBatch(List<(DateTime Minute, string Line)> batch)
    {
        var failed = new List<(DateTime Minute, string Line)>();
        string? lastError = null;
        foreach (var day in batch.GroupBy(p => p.Minute.Date))
        {
            var rows = day.ToList();
            var lines = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++) lines[i] = rows[i].Line;

            try
            {
                _writeDay(day.Key, lines);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.AddRange(rows);
                lastError = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
            }
        }
        return (failed, lastError);
    }

    private void WriteDayToDisk(DateTime day, IReadOnlyList<string> lines)
    {
        Directory.CreateDirectory(_dir);
        string path = PathFor(day);
        bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
        // UTF-8 com BOM: o Excel reconhece os acentos do nome do modo.
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var w = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (isNew) w.WriteLine(Header);
        foreach (var line in lines) w.WriteLine(line);
    }

    /// <summary>Apaga os arquivos com mais de <see cref="KeepDays"/> dias (pelo nome da data). Só mexe em <c>AAAA-MM-DD.csv</c>.</summary>
    public void Prune(DateTime today) => _pruneDay(today);

    private void ExecutePrune(DateTime today)
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            foreach (var path in Directory.EnumerateFiles(_dir))
            {
                var m = FileName().Match(Path.GetFileName(path));
                if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
                if (today.Date - day > TimeSpan.FromDays(KeepDays))
                    try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void CompleteAllPendingWaiters()
    {
        List<TaskCompletionSource<bool>> flushWaiters;
        List<TaskCompletionSource<bool>> idleWaiters;
        lock (_gate)
        {
            flushWaiters = [.. _flushWaiters];
            _flushWaiters.Clear();
            idleWaiters = [.. _idleWaiters];
            _idleWaiters.Clear();
            _flushRequested = false;
            _writing = false;
        }
        CompleteAll(flushWaiters, result: false);
        CompleteAll(idleWaiters, result: true);
    }

    private static void CompleteAll(List<TaskCompletionSource<bool>>? waiters, bool result)
    {
        if (waiters is null) return;
        foreach (var waiter in waiters) waiter.TrySetResult(result);
    }

    public void Dispose()
    {
        Thread? worker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _workerThread;
        }

        _cts.Cancel();
        SignalWorker();

        if (worker is null)
        {
            CompleteAllPendingWaiters();
            _signal.Dispose();
            _cts.Dispose();
            return;
        }

        bool workerExited = worker.Join(_disposeTimeoutMs);
        CompleteAllPendingWaiters();

        if (workerExited || Interlocked.CompareExchange(ref _cleanupState, 1, 0) == 2)
        {
            _signal.Dispose();
            _cts.Dispose();
        }
    }
}
