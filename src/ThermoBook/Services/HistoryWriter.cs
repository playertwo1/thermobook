using System.Diagnostics;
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

/// <summary>Métrica selecionada de um <see cref="HistoryPoint"/> para os cartões de 24 h.</summary>
internal enum HistoryMetric { Temp, Cpu, Gpu, Ram }

/// <summary>Lê os CSVs do <see cref="HistoryWriter"/> para o gráfico de 24 h. Linhas quebradas e arquivos ausentes são pulados; falhas de E/S e permissão são reportadas.</summary>
internal static class HistoryReader
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    internal static string PathFor(string dir, DateTime day) =>
        Path.Combine(dir, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");

    internal static double SelectMetric(in HistoryPoint point, HistoryMetric metric) => metric switch
    {
        HistoryMetric.Temp => point.Temp,
        HistoryMetric.Cpu => point.Cpu,
        HistoryMetric.Gpu => point.Gpu,
        HistoryMetric.Ram => point.Ram,
        _ => double.NaN,
    };

    /// <summary>Pontos das 24 h até <paramref name="now"/>, em ordem de hora. Pode atravessar dois arquivos.</summary>
    public static List<HistoryPoint> Last24h(string dir, DateTime now) => [.. ReadLast24h(dir, now).Points];

    /// <summary>Lê as últimas 24 h até <paramref name="now"/> retornando os pontos válidos e os erros de leitura por arquivo.</summary>
    public static HistoryReadResult ReadLast24h(string dir, DateTime now)
    {
        var from = now.AddHours(-24);
        var points = new List<HistoryPoint>();
        var errors = new List<HistoryReadError>();
        var byteBuf = new byte[4096];
        var lineBuf = new byte[256];
        var charBuf = new char[256];
        bool needsSort = false;
        DateTime lastTime = DateTime.MinValue;

        for (var day = from.Date; day <= now.Date; day = day.AddDays(1))
        {
            string path = PathFor(dir, day);
            StreamFile(
                path,
                startOffset: 0,
                from,
                now,
                points.Add,
                ref byteBuf,
                ref lineBuf,
                ref charBuf,
                ref lastTime,
                ref needsSort,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _,
                out var error);
            if (error is not null)
                errors.Add(error);
        }

        if (needsSort) points.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new HistoryReadResult(points, errors);
    }

    internal static HistoryPoint? Parse(string line) => Parse(line.AsSpan());

    internal static HistoryPoint? Parse(ReadOnlySpan<char> line) =>
        TryParseCore(line, filterWindow: false, default, default, out var point, out _) ? point : null;

    internal static bool TryParseInWindow(ReadOnlySpan<char> line, DateTime from, DateTime now, out HistoryPoint point, out bool isAfterNow) =>
        TryParseCore(line, filterWindow: true, from, now, out point, out isAfterNow);

    private static bool TryParseCore(
        ReadOnlySpan<char> line,
        bool filterWindow,
        DateTime from,
        DateTime now,
        out HistoryPoint point,
        out bool isAfterNow)
    {
        point = default;
        isAfterNow = false;

        int s0 = line.IndexOf(';');
        if (s0 <= 0) return false;

        if (!DateTime.TryParseExact(line[..s0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return false;

        if (filterWindow)
        {
            if (t > now)
            {
                isAfterNow = true;
                return false;
            }
            if (t < from) return false;
        }

        var rest = line[(s0 + 1)..];
        int s1 = rest.IndexOf(';');
        if (s1 < 0) return false;
        var c1 = rest[..s1];
        rest = rest[(s1 + 1)..];

        int s2 = rest.IndexOf(';');
        if (s2 < 0) return false;
        var c2 = rest[..s2];
        rest = rest[(s2 + 1)..];

        int s3 = rest.IndexOf(';');
        if (s3 < 0) return false;
        var c3 = rest[..s3];
        rest = rest[(s3 + 1)..];

        int s4 = rest.IndexOf(';');
        if (s4 < 0) return false;
        // c4 = gpu_temperatura_c (não exibida no gráfico de 24 h)
        rest = rest[(s4 + 1)..];

        int s5 = rest.IndexOf(';');
        if (s5 < 0) return false;
        var c5 = rest[..s5];
        rest = rest[(s5 + 1)..];

        // Exatamente 7 colunas: a última coluna (modo) não pode conter outro ';'
        if (rest.IndexOf(';') >= 0) return false;

        static double ParseNumber(ReadOnlySpan<char> s) =>
            !s.IsEmpty && double.TryParse(s, NumberStyles.Float, Pt, out var v) ? v : double.NaN;

        point = new HistoryPoint(t, ParseNumber(c1), ParseNumber(c2), ParseNumber(c3), ParseNumber(c5));
        return true;
    }

    internal static bool StreamFile(
        string path,
        long startOffset,
        DateTime from,
        DateTime now,
        Action<HistoryPoint> onPoint,
        ref byte[] byteBuf,
        ref byte[] lineBuf,
        ref char[] charBuf,
        ref DateTime lastTime,
        ref bool needsSort,
        out long newOffset,
        out long fileLength,
        out long bytesRead,
        out int linesParsed,
        out bool hasFuturePoints,
        out bool opened,
        out HistoryReadError? error)
    {
        newOffset = startOffset;
        fileLength = 0;
        bytesRead = 0;
        linesParsed = 0;
        hasFuturePoints = false;
        opened = false;
        error = null;

        try
        {
            if (!File.Exists(path)) return false;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            opened = true;
            fileLength = file.Length;
            if (startOffset >= fileLength)
            {
                newOffset = fileLength;
                return true;
            }

            if (startOffset > 0)
                file.Seek(startOffset, SeekOrigin.Begin);

            long chunkFilePos = startOffset;
            long lastCommittedOffset = startOffset;
            int pendingLen = 0;
            bool checkBom = startOffset == 0;

            int read;
            while ((read = file.Read(byteBuf, 0, byteBuf.Length)) > 0)
            {
                bytesRead += read;
                int pos = 0;
                if (checkBom)
                {
                    checkBom = false;
                    if (read >= 3 && byteBuf[0] == 0xEF && byteBuf[1] == 0xBB && byteBuf[2] == 0xBF)
                        pos = 3;
                }

                while (pos < read)
                {
                    int nlOffset = byteBuf.AsSpan(pos, read - pos).IndexOf((byte)'\n');
                    if (nlOffset >= 0)
                    {
                        ReadOnlySpan<byte> lineBytes;
                        if (pendingLen == 0)
                        {
                            lineBytes = byteBuf.AsSpan(pos, nlOffset);
                        }
                        else
                        {
                            EnsureCapacity(ref lineBuf, pendingLen + nlOffset);
                            byteBuf.AsSpan(pos, nlOffset).CopyTo(lineBuf.AsSpan(pendingLen));
                            lineBytes = lineBuf.AsSpan(0, pendingLen + nlOffset);
                            pendingLen = 0;
                        }

                        if (!lineBytes.IsEmpty && lineBytes[^1] == (byte)'\r')
                            lineBytes = lineBytes[..^1];

                        linesParsed++;
                        ProcessLineBytes(lineBytes, from, now, onPoint, ref charBuf, ref lastTime, ref needsSort, ref hasFuturePoints);

                        pos += nlOffset + 1;
                        lastCommittedOffset = chunkFilePos + pos;
                    }
                    else
                    {
                        int rem = read - pos;
                        EnsureCapacity(ref lineBuf, pendingLen + rem);
                        byteBuf.AsSpan(pos, rem).CopyTo(lineBuf.AsSpan(pendingLen));
                        pendingLen += rem;
                        pos = read;
                    }
                }

                chunkFilePos += read;
            }

            // Linha final sem '\n': processa se for completa; se for escrita parcial/quebrada, mantém offset no '\n' anterior.
            if (pendingLen > 0)
            {
                ReadOnlySpan<byte> tailBytes = lineBuf.AsSpan(0, pendingLen);
                if (!tailBytes.IsEmpty && tailBytes[^1] == (byte)'\r')
                    tailBytes = tailBytes[..^1];

                linesParsed++;
                if (ProcessTrailingLineBytes(tailBytes, from, now, onPoint, ref charBuf, ref lastTime, ref needsSort, ref hasFuturePoints))
                    lastCommittedOffset = chunkFilePos;
            }

            newOffset = lastCommittedOffset;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            string message = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
            error = new HistoryReadError(path, message);
            return false;
        }
    }

    private static void ProcessLineBytes(
        ReadOnlySpan<byte> lineBytes,
        DateTime from,
        DateTime now,
        Action<HistoryPoint> onPoint,
        ref char[] charBuf,
        ref DateTime lastTime,
        ref bool needsSort,
        ref bool hasFuturePoints)
    {
        if (lineBytes.IsEmpty) return;
        int maxChars = Encoding.UTF8.GetMaxCharCount(lineBytes.Length);
        if (charBuf.Length < maxChars) charBuf = new char[Math.Max(charBuf.Length * 2, maxChars)];
        int charCount = Encoding.UTF8.GetChars(lineBytes, charBuf);

        if (TryParseInWindow(charBuf.AsSpan(0, charCount), from, now, out var p, out bool isAfterNow))
        {
            if (p.Time < lastTime) needsSort = true;
            else lastTime = p.Time;
            onPoint(p);
        }
        else if (isAfterNow)
        {
            hasFuturePoints = true;
        }
    }

    private static bool ProcessTrailingLineBytes(
        ReadOnlySpan<byte> lineBytes,
        DateTime from,
        DateTime now,
        Action<HistoryPoint> onPoint,
        ref char[] charBuf,
        ref DateTime lastTime,
        ref bool needsSort,
        ref bool hasFuturePoints)
    {
        if (lineBytes.IsEmpty) return true;
        int maxChars = Encoding.UTF8.GetMaxCharCount(lineBytes.Length);
        if (charBuf.Length < maxChars) charBuf = new char[Math.Max(charBuf.Length * 2, maxChars)];
        int charCount = Encoding.UTF8.GetChars(lineBytes, charBuf);

        if (!TryParseCore(charBuf.AsSpan(0, charCount), filterWindow: false, default, default, out var p, out _))
            return false;

        if (p.Time > now)
        {
            hasFuturePoints = true;
            return true;
        }
        if (p.Time >= from)
        {
            if (p.Time < lastTime) needsSort = true;
            else lastTime = p.Time;
            onPoint(p);
        }
        return true;
    }

    private static void EnsureCapacity(ref byte[] buffer, int required)
    {
        if (buffer.Length >= required) return;
        int next = Math.Max(buffer.Length * 2, required);
        Array.Resize(ref buffer, next);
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

/// <summary>Visão imutável da janela de 24 h retornada pelo <see cref="IncrementalHistoryReader"/> sem copiar a lista inteira a cada minuto.</summary>
internal sealed class HistoryWindow : IReadOnlyList<HistoryPoint>
{
    private readonly HistoryPoint[] _array;
    private readonly int _offset;
    private readonly int _count;

    internal HistoryWindow(HistoryPoint[] array, int offset, int count, int reloadGeneration, long baseIndex)
    {
        _array = array;
        _offset = offset;
        _count = count;
        ReloadGeneration = reloadGeneration;
        BaseIndex = baseIndex;
    }

    internal int ReloadGeneration { get; }
    internal long BaseIndex { get; }

    public int Count => _count;

    public HistoryPoint this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _array[_offset + index];
        }
    }

    public IEnumerator<HistoryPoint> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
            yield return _array[_offset + i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Leitor incremental das últimas 24 h: mantém a janela em memória, acompanha o offset de bytes e o tamanho de cada CSV diário
/// e lê apenas os bytes novos anexados no regime estável. Recarrega tudo em encolhimento, reescrita ou volta de relógio.
/// </summary>
internal sealed class IncrementalHistoryReader
{
    private const int InitialBufferCapacity = 2880;

    private struct FileCursor
    {
        public long Offset;
        public long LastLength;
        public DateTime LastWriteUtc;
        public bool HasFuturePoints;
    }

    private readonly string _dir;
    private readonly object _gate = new();
    private readonly Dictionary<DateTime, FileCursor> _files = [];
    private readonly List<DateTime> _staleDays = [];
    private readonly Action<HistoryPoint> _appendPoint;

    private byte[] _byteBuf = new byte[4096];
    private byte[] _lineBuf = new byte[256];
    private char[] _charBuf = new char[256];

    private HistoryPoint[] _buffer = [];
    private int _head;
    private int _count;
    private int _reloadGeneration;
    private long _baseIndex;
    private bool _hasPublishedBuffer;
    private HistoryWindow? _lastSnapshot;

    private bool _initialized;
    private DateTime _lastNow;

    internal long LastRefreshBytesRead { get; private set; }
    internal int LastRefreshLinesParsed { get; private set; }
    internal int FullReloadCount { get; private set; }
    internal int IncrementalRefreshCount { get; private set; }

    public IncrementalHistoryReader(string dir)
    {
        _dir = dir;
        _appendPoint = AppendPointLocked;
    }

    /// <summary>Retorna a janela ordenada das últimas 24 h até <paramref name="now"/>, lendo apenas bytes novos quando possível.</summary>
    public IReadOnlyList<HistoryPoint> ReadLast24h(DateTime now) => ReadLast24hCore(now, out _);

    /// <summary>Retorna os pontos das últimas 24 h e eventuais erros de E/S ou permissão por arquivo.</summary>
    public HistoryReadResult ReadLast24hResult(DateTime now)
    {
        var points = ReadLast24hCore(now, out var errors);
        return new HistoryReadResult(points, errors);
    }

    private IReadOnlyList<HistoryPoint> ReadLast24hCore(DateTime now, out IReadOnlyList<HistoryReadError> errors)
    {
        lock (_gate)
        {
            var from = now.AddHours(-24);
            LastRefreshBytesRead = 0;
            LastRefreshLinesParsed = 0;

            bool needsFullReload = !_initialized || now < _lastNow;

            if (!needsFullReload)
                needsFullReload = CheckFilesForReload(from.Date, now.Date);

            if (needsFullReload)
            {
                errors = FullReloadLocked(from, now);
                FullReloadCount++;
            }
            else
            {
                errors = IncrementalRefreshLocked(from, now);
                IncrementalRefreshCount++;
            }

            _initialized = true;
            _lastNow = now;

            if (_count == 0)
            {
                _lastSnapshot = null;
                return [];
            }

            if (_lastSnapshot is { } cached && cached.ReloadGeneration == _reloadGeneration
                && cached.BaseIndex == _baseIndex && cached.Count == _count)
            {
                return cached;
            }

            _hasPublishedBuffer = true;
            _lastSnapshot = new HistoryWindow(_buffer, _head, _count, _reloadGeneration, _baseIndex);
            return _lastSnapshot;
        }
    }

    private bool CheckFilesForReload(DateTime fromDate, DateTime nowDate)
    {
        for (var day = fromDate; day <= nowDate; day = day.AddDays(1))
        {
            if (!_files.TryGetValue(day, out var cursor)) continue;
            if (cursor.HasFuturePoints) return true;

            string path = HistoryReader.PathFor(_dir, day);
            try
            {
                if (!File.Exists(path))
                {
                    if (cursor.LastLength > 0) return true;
                    continue;
                }

                var info = new FileInfo(path);
                long len = info.Length;
                DateTime writeUtc = info.LastWriteTimeUtc;

                if (len < cursor.Offset || len < cursor.LastLength) return true;
                if (len == cursor.LastLength && cursor.LastLength > 0 && writeUtc != cursor.LastWriteUtc) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Arquivo travado/inacessível neste instante: preserva cache atual sem forçar recarga.
            }
        }
        return false;
    }

    private IReadOnlyList<HistoryReadError> FullReloadLocked(DateTime from, DateTime now)
    {
        _files.Clear();
        _buffer = new HistoryPoint[InitialBufferCapacity];
        _head = 0;
        _count = 0;
        _baseIndex = 0;
        _hasPublishedBuffer = false;
        _lastSnapshot = null;
        _reloadGeneration++;

        var (needsSort, errors) = StreamDaysLocked(from, now, useExistingCursors: false);

        if (needsSort && _count > 1)
            Array.Sort(_buffer, _head, _count, HistoryPointTimeComparer.Instance);

        return errors;
    }

    private IReadOnlyList<HistoryReadError> IncrementalRefreshLocked(DateTime from, DateTime now)
    {
        // Remove cursores de dias que já saíram da janela de 24 h (virada da meia-noite).
        _staleDays.Clear();
        foreach (var day in _files.Keys)
        {
            if (day < from.Date || day > now.Date)
                _staleDays.Add(day);
        }
        for (int i = 0; i < _staleDays.Count; i++)
            _files.Remove(_staleDays[i]);

        // Descarta pontos mais antigos que 24 h da frente do buffer (O(evicted), sem copiar).
        int evicted = 0;
        while (_count > 0 && _buffer[_head].Time < from)
        {
            _head++;
            _count--;
            evicted++;
        }
        _baseIndex += evicted;

        var (needsSort, errors) = StreamDaysLocked(from, now, useExistingCursors: true);

        if (needsSort && _count > 1)
        {
            // Ordenar in-place corromperia snapshots anteriores já publicados; copia para novo buffer antes de ordenar.
            if (_hasPublishedBuffer)
            {
                var next = new HistoryPoint[Math.Max(InitialBufferCapacity, _count * 2)];
                Array.Copy(_buffer, _head, next, 0, _count);
                _buffer = next;
                _head = 0;
                _hasPublishedBuffer = false;
            }
            Array.Sort(_buffer, _head, _count, HistoryPointTimeComparer.Instance);
            _baseIndex = 0;
            _reloadGeneration++;
            _lastSnapshot = null;
        }

        return errors;
    }

    private (bool NeedsSort, IReadOnlyList<HistoryReadError> Errors) StreamDaysLocked(DateTime from, DateTime now, bool useExistingCursors)
    {
        bool needsSort = false;
        DateTime lastTime = _count > 0 ? _buffer[_head + _count - 1].Time : DateTime.MinValue;
        long totalBytes = 0;
        int totalLines = 0;
        List<HistoryReadError>? errors = null;

        for (var day = from.Date; day <= now.Date; day = day.AddDays(1))
        {
            string path = HistoryReader.PathFor(_dir, day);
            long startOffset = useExistingCursors && _files.TryGetValue(day, out var cursor)
                ? cursor.Offset
                : 0;

            DateTime writeUtc = TryGetLastWriteTimeUtc(path);
            bool ok = HistoryReader.StreamFile(
                path,
                startOffset,
                from,
                now,
                _appendPoint,
                ref _byteBuf,
                ref _lineBuf,
                ref _charBuf,
                ref lastTime,
                ref needsSort,
                out long newOffset,
                out long fileLength,
                out long bytesRead,
                out int linesParsed,
                out bool hasFuturePoints,
                out bool opened,
                out var error);

            totalBytes += bytesRead;
            totalLines += linesParsed;

            if (error is not null)
                (errors ??= []).Add(error);

            if (ok && opened)
            {
                _files[day] = new FileCursor
                {
                    Offset = newOffset,
                    LastLength = fileLength,
                    LastWriteUtc = writeUtc,
                    HasFuturePoints = hasFuturePoints,
                };
            }
        }

        LastRefreshBytesRead = totalBytes;
        LastRefreshLinesParsed = totalLines;
        return (needsSort, errors is null ? [] : errors);
    }

    private void AppendPointLocked(HistoryPoint point)
    {
        if (_head + _count >= _buffer.Length)
        {
            int nextCapacity = Math.Max(InitialBufferCapacity, Math.Max(_count * 2, _count + 64));
            var next = new HistoryPoint[nextCapacity];
            if (_count > 0)
                Array.Copy(_buffer, _head, next, 0, _count);
            _buffer = next;
            _head = 0;
            _hasPublishedBuffer = false;
        }
        _buffer[_head + _count] = point;
        _count++;
    }

    private static DateTime TryGetLastWriteTimeUtc(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private sealed class HistoryPointTimeComparer : IComparer<HistoryPoint>
    {
        public static readonly HistoryPointTimeComparer Instance = new();
        public int Compare(HistoryPoint x, HistoryPoint y) => x.Time.CompareTo(y.Time);
    }
}

/// <summary>
/// Mantém os segmentos de 24 h de um cartão (temperatura, CPU, GPU ou RAM) com atualização incremental
/// na entrada de novos pontos e descarte pela frente, preservando buracos de 3 min e tratamento de NaN.
/// </summary>
internal sealed class DaySeriesState
{
    internal const int GapMinutes = 3;
    private const int MaxPooledSegments = 16;

    private readonly List<List<(DateTime Time, double Value)>> _segments = [];
    private readonly List<List<(DateTime Time, double Value)>> _pool = [];

    private bool _hasState;
    private int _lastGeneration = -1;
    private long _lastBaseIndex;
    private int _prevCount;
    private DateTime _firstTime;
    private double _firstValue;
    private DateTime _lastTime;
    private double _lastValue;
    private IReadOnlyList<HistoryPoint>? _lastExternalSource;

    public bool IsActive { get; private set; }
    public int PointCount { get; private set; }
    public List<List<(DateTime Time, double Value)>> Segments => _segments;

    internal int FullRebuildCount { get; private set; }
    internal int IncrementalUpdateCount { get; private set; }

    public void Update(IReadOnlyList<HistoryPoint>? points, HistoryMetric metric)
    {
        if (points is null)
        {
            IsActive = false;
            PointCount = 0;
            ClearSegments();
            ResetTracking();
            return;
        }

        IsActive = true;
        int count = points.Count;
        PointCount = count;

        if (count == 0)
        {
            ClearSegments();
            ResetTracking();
            if (points is HistoryWindow emptyHw) _lastGeneration = emptyHw.ReloadGeneration;
            return;
        }

        if (TryUpdateIncremental(points, metric))
        {
            IncrementalUpdateCount++;
            return;
        }

        FullRebuild(points, metric);
        FullRebuildCount++;
    }

    private bool TryUpdateIncremental(IReadOnlyList<HistoryPoint> points, HistoryMetric metric)
    {
        if (!_hasState) return false;

        if (points is HistoryWindow hw)
        {
            if (hw.ReloadGeneration != _lastGeneration) return false;

            long evicted = hw.BaseIndex - _lastBaseIndex;
            long prevEnd = _lastBaseIndex + _prevCount;
            long newEnd = hw.BaseIndex + hw.Count;
            long appended = newEnd - prevEnd;

            if (evicted < 0 || appended < 0 || hw.BaseIndex > prevEnd) return false;

            // Se houve descarte mas o novo primeiro ponto tem a mesma hora do primeiro anterior (timestamps duplicados), recarrega para exatidão.
            if (evicted > 0 && hw[0].Time <= _firstTime) return false;

            if (evicted > 0) EvictBefore(hw[0].Time);

            int appendStart = (int)(prevEnd - hw.BaseIndex);
            for (int i = appendStart; i < hw.Count; i++)
            {
                var p = hw[i];
                AppendPoint(p.Time, HistoryReader.SelectMetric(in p, metric));
            }

            SaveTracking(points, metric, hw.ReloadGeneration, hw.BaseIndex);
            return true;
        }

        // Lista genérica (ex.: injetada por testes via _readHistory ou ApplyDay direto).
        if (_lastGeneration != -1) return false;

        var firstPoint = points[0];
        var lastPoint = points[^1];
        if (firstPoint.Time < _firstTime || lastPoint.Time < _lastTime) return false;

        // Procura de trás para frente o antigo último ponto (_lastTime).
        int anchor = -1;
        for (int i = points.Count - 1; i >= 0; i--)
        {
            var t = points[i].Time;
            if (t == _lastTime)
            {
                anchor = i;
                break;
            }
            if (t < _lastTime) break;
        }

        if (anchor < 0 || anchor + 1 > _prevCount) return false;
        var anchorPoint = points[anchor];
        if (!ValuesEqual(HistoryReader.SelectMetric(in anchorPoint, metric), _lastValue)) return false;

        int evictedGeneric = _prevCount - (anchor + 1);
        int appendedGeneric = points.Count - (anchor + 1);

        if (evictedGeneric == 0)
        {
            if (firstPoint.Time != _firstTime || !ValuesEqual(HistoryReader.SelectMetric(in firstPoint, metric), _firstValue))
                return false;
            if (appendedGeneric == 0 && !ReferenceEquals(points, _lastExternalSource))
                return false;
        }
        else if (firstPoint.Time <= _firstTime)
        {
            return false;
        }

        // Garante ordem cronológica nos novos pontos antes de mutar _segments.
        DateTime prevNew = _lastTime;
        for (int i = anchor + 1; i < points.Count; i++)
        {
            if (points[i].Time < prevNew) return false;
            prevNew = points[i].Time;
        }

        if (evictedGeneric > 0) EvictBefore(firstPoint.Time);

        for (int i = anchor + 1; i < points.Count; i++)
        {
            var p = points[i];
            AppendPoint(p.Time, HistoryReader.SelectMetric(in p, metric));
        }

        SaveTracking(points, metric, generation: -1, baseIndex: 0);
        return true;
    }

    private void FullRebuild(IReadOnlyList<HistoryPoint> points, HistoryMetric metric)
    {
        ClearSegments();
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            AppendPoint(p.Time, HistoryReader.SelectMetric(in p, metric));
        }

        if (points is HistoryWindow hw)
            SaveTracking(points, metric, hw.ReloadGeneration, hw.BaseIndex);
        else
            SaveTracking(points, metric, generation: -1, baseIndex: 0);
    }

    private void EvictBefore(DateTime minTime)
    {
        int removeSegs = 0;
        while (removeSegs < _segments.Count)
        {
            var seg = _segments[removeSegs];
            int drop = 0;
            while (drop < seg.Count && seg[drop].Time < minTime) drop++;
            if (drop == seg.Count)
            {
                ReturnSegment(seg);
                removeSegs++;
            }
            else
            {
                if (drop > 0) seg.RemoveRange(0, drop);
                break;
            }
        }
        if (removeSegs > 0)
            _segments.RemoveRange(0, removeSegs);
    }

    private void AppendPoint(DateTime time, double value)
    {
        if (!double.IsFinite(value)) return;

        if (_segments.Count == 0)
        {
            var seg = RentSegment();
            seg.Add((time, value));
            _segments.Add(seg);
            return;
        }

        var lastSeg = _segments[^1];
        if ((time - lastSeg[^1].Time).TotalMinutes > GapMinutes)
        {
            var seg = RentSegment();
            seg.Add((time, value));
            _segments.Add(seg);
        }
        else
        {
            lastSeg.Add((time, value));
        }
    }

    private List<(DateTime Time, double Value)> RentSegment()
    {
        if (_pool.Count > 0)
        {
            int idx = _pool.Count - 1;
            var seg = _pool[idx];
            _pool.RemoveAt(idx);
            return seg;
        }
        return [];
    }

    private void ReturnSegment(List<(DateTime Time, double Value)> seg)
    {
        seg.Clear();
        if (_pool.Count < MaxPooledSegments)
            _pool.Add(seg);
    }

    private void ClearSegments()
    {
        for (int i = 0; i < _segments.Count; i++)
            ReturnSegment(_segments[i]);
        _segments.Clear();
    }

    private void SaveTracking(IReadOnlyList<HistoryPoint> points, HistoryMetric metric, int generation, long baseIndex)
    {
        var first = points[0];
        var last = points[^1];
        _hasState = true;
        _lastGeneration = generation;
        _lastBaseIndex = baseIndex;
        _prevCount = points.Count;
        _firstTime = first.Time;
        _firstValue = HistoryReader.SelectMetric(in first, metric);
        _lastTime = last.Time;
        _lastValue = HistoryReader.SelectMetric(in last, metric);
        _lastExternalSource = generation == -1 ? points : null;
    }

    private void ResetTracking()
    {
        _hasState = false;
        _lastGeneration = -1;
        _lastBaseIndex = 0;
        _prevCount = 0;
        _firstTime = default;
        _firstValue = double.NaN;
        _lastTime = default;
        _lastValue = double.NaN;
        _lastExternalSource = null;
    }

    private static bool ValuesEqual(double a, double b) =>
        (double.IsNaN(a) && double.IsNaN(b)) || a == b;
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
            Interlocked.Exchange(ref _cleanupState, 0);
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
        List<TaskCompletionSource<bool>>? activeFlushWaiters = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                DateTime? pruneDate = null;
                List<(DateTime Minute, string Line)>? batch = null;
                activeFlushWaiters = null;
                TimeSpan? waitDelay = null;

                try
                {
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
                        try
                        {
                            _pruneDay(dateToPrune);
                        }
                        catch (Exception ex) when (!IsFatal(ex))
                        {
                            Debug.WriteLine(ex);
                        }
                        finally
                        {
                            lock (_gate) _writing = false;
                        }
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
                            batch = null;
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
                        CompleteAll(activeFlushWaiters, result: failed.Count == 0);
                        activeFlushWaiters = null;
                        CompleteAll(extraFlushWaiters, result: true);
                        continue;
                    }

                    CompleteAll(activeFlushWaiters, result: true);
                    activeFlushWaiters = null;

                    WaitForSignalOrDelay(waitDelay, waitHandles, ct);
                }
                catch (Exception ex) when (!IsFatal(ex))
                {
                    Debug.WriteLine(ex);
                    HistoryWriteStatus? statusToNotify = null;
                    lock (_gate)
                    {
                        _writing = false;
                        if (batch is not null)
                        {
                            _pending.InsertRange(0, batch);
                            TrimPendingLocked();
                            _lastWriteError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                            _backoff = NextBackoff(_backoff);
                            _nextRetryAt = _timeProvider.GetUtcNow() + _backoff;
                            batch = null;
                            statusToNotify = UpdateWriteStatusLocked();
                        }
                    }
                    NotifyWriteStatus(statusToNotify);
                    CompleteAll(activeFlushWaiters, result: false);
                    activeFlushWaiters = null;
                }
            }
        }
        finally
        {
            List<TaskCompletionSource<bool>> flushWaiters;
            List<TaskCompletionSource<bool>> idleWaiters;
            bool disposed;
            lock (_gate)
            {
                if (ReferenceEquals(_workerThread, Thread.CurrentThread))
                    Volatile.Write(ref _workerThread, null);
                disposed = _disposed;
                flushWaiters = [.. _flushWaiters];
                _flushWaiters.Clear();
                idleWaiters = [.. _idleWaiters];
                _idleWaiters.Clear();
                _flushRequested = false;
                _writing = false;
            }

            CompleteAll(activeFlushWaiters, result: false);
            CompleteAll(flushWaiters, result: false);
            CompleteAll(idleWaiters, result: true);

            // Se Dispose() expirou no Join e transferiu a posse (1), descartamos _signal e _cts aqui.
            if (disposed && Interlocked.CompareExchange(ref _cleanupState, 2, 0) == 1)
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
            catch (Exception ex) when (!IsFatal(ex))
            {
                Debug.WriteLine(ex);
                failed.AddRange(rows);
                lastError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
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
                    try { File.Delete(path); } catch (Exception ex) when (!IsFatal(ex)) { Debug.WriteLine(ex); }
            }
        }
        catch (Exception ex) when (!IsFatal(ex)) { Debug.WriteLine(ex); }
    }

    private static bool IsFatal(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or AccessViolationException;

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
