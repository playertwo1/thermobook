using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;

namespace ThermoBook.Services;

/// <summary>
/// Gravador de log rotativo em UTF-8 em <c>%AppData%\ThermoBook\log.txt</c>, limitado a <see cref="DefaultMaxLines"/> linhas.
/// Seguro para múltiplas threads e tolerante a falhas de disco ou bloqueio por outros programas.
/// </summary>
internal sealed class AppLogger
{
    internal const int DefaultMaxLines = 2000;
    internal const int DefaultTailLines = 80;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string UserProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermoBook");

    public static string DefaultPath => Path.Combine(DefaultDir, "log.txt");

    public static AppLogger Shared { get; } = new(DefaultPath);

    private readonly string _path;
    private readonly string? _dir;
    private readonly int _maxLines;
    private readonly int _trimTargetLines;
    private readonly Func<DateTime> _now;
    private readonly Lock _sync = new();
    private bool _dirEnsured;
    private int? _lineCount;
    private int _trimCount;

    public string FilePath => _path;
    public int MaxLines => _maxLines;
    internal int TrimTargetLines => _trimTargetLines;
    internal int TrimCount => Volatile.Read(ref _trimCount);

    internal static int ComputeTrimTarget(int maxLines) =>
        maxLines <= 1 ? maxLines : Math.Clamp(maxLines * 3 / 4, 1, maxLines);

    internal AppLogger(string path, int maxLines = DefaultMaxLines, Func<DateTime>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLines);

        _path = path;
        _dir = Path.GetDirectoryName(path);
        _maxLines = maxLines;
        _trimTargetLines = ComputeTrimTarget(maxLines);
        _now = now ?? (() => DateTime.Now);
    }

    public void Info(string source, string message) => Write("INFO", source, message, ex: null);

    public void Warn(string source, string message) => Write("AVISO", source, message, ex: null);

    public void Error(string source, string message, Exception? ex = null) => Write("ERRO", source, message, ex);

    /// <summary>Lê as últimas <paramref name="maxLines"/> linhas do arquivo de log sem bloquear ou lançar exceção.</summary>
    public IReadOnlyList<string> ReadTail(int maxLines = DefaultTailLines)
    {
        if (maxLines <= 0) return [];

        lock (_sync)
        {
            try
            {
                if (!File.Exists(_path)) return [];

                var tail = new Queue<string>(Math.Min(maxLines, 256));
                using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (line.Length == 0) continue;
                    if (tail.Count == maxLines) tail.Dequeue();
                    tail.Enqueue(line);
                }

                return [.. tail];
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                Debug.WriteLine(ex);
                return [];
            }
        }
    }

    private void Write(string level, string source, string message, Exception? ex)
    {
        string formatted = FormatEntry(_now(), level, source, message, ex);

        lock (_sync)
        {
            try
            {
                if (!_dirEnsured)
                {
                    if (!string.IsNullOrEmpty(_dir))
                        Directory.CreateDirectory(_dir);
                    _dirEnsured = true;
                }

                if (_lineCount is null)
                    _lineCount = CountLinesLocked();

                try
                {
                    using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    using var writer = new StreamWriter(fs, Utf8NoBom);
                    writer.WriteLine(formatted);
                }
                catch (DirectoryNotFoundException)
                {
                    _dirEnsured = false;
                    if (!string.IsNullOrEmpty(_dir))
                        Directory.CreateDirectory(_dir);
                    _dirEnsured = true;
                    _lineCount = 0;
                    using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    using var writer = new StreamWriter(fs, Utf8NoBom);
                    writer.WriteLine(formatted);
                }

                _lineCount++;
                if (_lineCount > _maxLines)
                    TrimLocked();
            }
            catch (Exception ioEx) when (IsIoException(ioEx))
            {
                _dirEnsured = false;
                Debug.WriteLine(ioEx);
            }
        }
    }

    private int CountLinesLocked()
    {
        if (!File.Exists(_path)) return 0;

        int count = 0;
        using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is not null)
            count++;
        return count;
    }

    private void TrimLocked()
    {
        var kept = new Queue<string>(_trimTargetLines);
        using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (kept.Count == _trimTargetLines) kept.Dequeue();
                kept.Enqueue(line);
            }
        }

        string tempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs, Utf8NoBom))
            {
                foreach (string line in kept)
                    writer.WriteLine(line);
                writer.Flush();
            }

            File.Move(tempPath, _path, overwrite: true);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (Exception cleanupEx) when (IsIoException(cleanupEx)) { }

            // Fallback se outro processo mantiver leitura aberta impedindo File.Move: reescreve no local.
            using var fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var writer = new StreamWriter(fs, Utf8NoBom);
            foreach (string line in kept)
                writer.WriteLine(line);
            writer.Flush();
        }

        _lineCount = kept.Count;
        Volatile.Write(ref _trimCount, _trimCount + 1);
    }

    internal static string FormatEntry(DateTime timestamp, string level, string source, string message, Exception? ex = null)
    {
        string cleanSource = SanitizeInline(string.IsNullOrWhiteSpace(source) ? "App" : source);
        string cleanMessage = SanitizeInline(message);

        if (ex is not null)
        {
            string exMessage = SanitizeInline(FirstLine(ex.Message));
            string exDetail = exMessage.Length > 0 ? $"{ex.GetType().Name}: {exMessage}" : ex.GetType().Name;
            cleanMessage = cleanMessage.Length > 0 ? $"{cleanMessage} ({exDetail})" : exDetail;
        }

        if (cleanMessage.Length == 0)
            cleanMessage = "(sem detalhes)";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{timestamp:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{cleanSource}] {cleanMessage}");
    }

    private static string SanitizeInline(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return RedactUserProfile(text)
            .Replace("\r\n", " | ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
    }

    /// <summary>Troca a pasta do usuário (que leva o nome da conta do Windows) por %USERPROFILE%: o log vai em relatórios compartilháveis.</summary>
    private static string RedactUserProfile(string text) =>
        UserProfilePath.Length > 3 ? text.Replace(UserProfilePath, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase) : text;

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        int nl = text.IndexOfAny(['\r', '\n']);
        return (nl >= 0 ? text[..nl] : text).Trim();
    }

    private static bool IsIoException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or SecurityException or ArgumentException;
}

/// <summary>
/// Controla a frequência de erros repetitivos do loop de sensores: registra na transição de estado,
/// suprime repetições idênticas durante o intervalo configurado e registra a recuperação quando o erro cessa.
/// </summary>
internal sealed class SensorErrorLogThrottle
{
    internal static readonly TimeSpan DefaultRepeatInterval = TimeSpan.FromMinutes(5);

    private readonly AppLogger _logger;
    private readonly TimeSpan _repeatInterval;
    private readonly string _source;
    private string? _activeError;
    private DateTime _lastLoggedUtc;
    private int _suppressedCount;

    internal SensorErrorLogThrottle(AppLogger logger, TimeSpan? repeatInterval = null, string source = "SensorService")
    {
        _logger = logger;
        _repeatInterval = repeatInterval ?? DefaultRepeatInterval;
        _source = source;
    }

    /// <summary>Avalia o erro atual da leitura de sensores e grava no log apenas quando há transição ou intervalo expirado.</summary>
    public void Report(string? currentError, DateTime utcNow, Exception? exception = null)
    {
        string? normalized = string.IsNullOrWhiteSpace(currentError) ? null : currentError.Trim();

        if (normalized is null)
        {
            if (_activeError is not null)
            {
                string suffix = _suppressedCount > 0
                    ? string.Create(CultureInfo.InvariantCulture, $" ({_suppressedCount} repetições suprimidas antes da recuperação)")
                    : string.Empty;
                _logger.Info(_source, $"Leitura de sensores recuperada{suffix}.");
                _activeError = null;
                _suppressedCount = 0;
            }
            return;
        }

        if (!string.Equals(normalized, _activeError, StringComparison.Ordinal))
        {
            _activeError = normalized;
            _lastLoggedUtc = utcNow;
            _suppressedCount = 0;
            _logger.Error(_source, normalized, exception);
            return;
        }

        if (_repeatInterval <= TimeSpan.Zero || utcNow - _lastLoggedUtc >= _repeatInterval)
        {
            int suppressed = _suppressedCount;
            _lastLoggedUtc = utcNow;
            _suppressedCount = 0;
            string msg = suppressed > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{normalized} (erro persistente; {suppressed} repetições suprimidas)")
                : $"{normalized} (erro persistente)";
            _logger.Warn(_source, msg);
            return;
        }

        _suppressedCount++;
    }
}
