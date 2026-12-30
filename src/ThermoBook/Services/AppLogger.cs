using System.Globalization;
using System.Text;

namespace ThermoBook.Services;

/// <summary>
/// Logger rotativo simples em arquivo texto UTF-8 (%AppData%\ThermoBook\log.txt), thread-safe e limitado a 2.000 linhas.
/// Nunca lança exceção nem bloqueia a UI/sensores caso o arquivo esteja travado ou inacessível.
/// </summary>
internal sealed class AppLogger
{
    internal const int DefaultMaxLines = 2000;
    internal static readonly TimeSpan DefaultRateLimitInterval = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly string _path;
    private readonly int _maxLines;
    private readonly Func<DateTime> _now;
    private readonly Dictionary<string, (string Message, DateTime LoggedAt)> _rateLimitState = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? LastError, DateTime LoggedAt)> _transitionState = new(StringComparer.Ordinal);
    private int _writesSinceTrim;

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermoBook");

    public static string DefaultPath => Path.Combine(DefaultDir, "log.txt");

    public static AppLogger Default { get; } = new(DefaultPath);

    public string FilePath => _path;

    public AppLogger(string path, int maxLines = DefaultMaxLines, Func<DateTime>? now = null)
    {
        _path = path;
        _maxLines = Math.Max(10, maxLines);
        _now = now ?? (() => DateTime.Now);
    }

    public void Info(string category, string message) => Write("INFO", category, message);

    public void Warn(string category, string message) => Write("AVISO", category, message);

    public void Error(string category, string message, Exception? ex = null)
    {
        string full = ex is null ? message : $"{message} ({ex.GetType().Name}: {FirstLine(ex.Message)})";
        Write("ERRO", category, full);
    }

    /// <summary>
    /// Registra uma mensagem repetitiva apenas quando o texto muda ou quando o intervalo mínimo expira,
    /// evitando inundar o log em loops de polling.
    /// </summary>
    public bool LogRateLimited(string category, string message, TimeSpan? interval = null, string level = "ERRO")
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        string normalized = FirstLine(message);
        TimeSpan cooldown = interval ?? DefaultRateLimitInterval;
        DateTime now = _now();

        lock (_gate)
        {
            if (_rateLimitState.TryGetValue(category, out var prev)
                && string.Equals(prev.Message, normalized, StringComparison.Ordinal)
                && now - prev.LoggedAt < cooldown)
            {
                return false;
            }
            _rateLimitState[category] = (normalized, now);
            WriteUnlocked(now, level, category, normalized);
            return true;
        }
    }

    /// <summary>
    /// Registra transições de erro em sensores (início de falha, mudança de falha, recuperação ou reaviso periódico).
    /// </summary>
    public bool LogStateTransition(string category, string? error, TimeSpan? repeatInterval = null)
    {
        string? normalized = string.IsNullOrWhiteSpace(error) ? null : FirstLine(error);
        TimeSpan cooldown = repeatInterval ?? DefaultRateLimitInterval;
        DateTime now = _now();

        lock (_gate)
        {
            bool hasPrev = _transitionState.TryGetValue(category, out var prev);
            if (normalized is null)
            {
                if (!hasPrev || prev.LastError is null)
                    return false;
                _transitionState[category] = (null, now);
                WriteUnlocked(now, "INFO", category, "Leitura recuperada.");
                return true;
            }

            if (hasPrev
                && string.Equals(prev.LastError, normalized, StringComparison.Ordinal)
                && now - prev.LoggedAt < cooldown)
            {
                return false;
            }

            _transitionState[category] = (normalized, now);
            WriteUnlocked(now, "ERRO", category, normalized);
            return true;
        }
    }

    /// <summary>Lê as últimas <paramref name="maxLines"/> linhas do arquivo de log (lista vazia se não existir ou falhar).</summary>
    public IReadOnlyList<string> ReadTail(int maxLines = 80)
    {
        if (maxLines <= 0) return [];
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return [];
                var lines = ReadAllLinesShared(_path);
                if (lines.Count <= maxLines) return lines;
                return lines.GetRange(lines.Count - maxLines, maxLines);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    private void Write(string level, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        string clean = FirstLine(message);
        DateTime now = _now();
        lock (_gate)
        {
            WriteUnlocked(now, level, category, clean);
        }
    }

    private void WriteUnlocked(DateTime now, string level, string category, string message)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string line = string.Create(
                CultureInfo.InvariantCulture,
                $"{now:yyyy-MM-dd HH:mm:ss} [{level}] [{category}] {message}{Environment.NewLine}");

            using (var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                sw.Write(line);
            }

            _writesSinceTrim++;
            if (_writesSinceTrim >= 50 || ShouldCheckTrimBySize(_path, _maxLines))
            {
                _writesSinceTrim = 0;
                TrimIfNeededUnlocked();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço: log bloqueado ou sem permissão nunca deve travar ou derrubar o app.
        }
    }

    private static bool ShouldCheckTrimBySize(string path, int maxLines)
    {
        try
        {
            // Heurística conservadora: ~40 bytes/linha mínimo para disparar checagem imediata em arquivos pequenos de teste.
            return new FileInfo(path).Length > maxLines * 40L;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void TrimIfNeededUnlocked()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var lines = ReadAllLinesShared(_path);
            if (lines.Count <= _maxLines) return;
            var kept = lines.GetRange(lines.Count - _maxLines, _maxLines);
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            string content = string.Join(Environment.NewLine, kept) + Environment.NewLine;
            using var fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read);
            using var sw = new StreamWriter(fs, utf8NoBom);
            sw.Write(content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço: se outro processo estiver lendo com trava exclusiva, tenta novamente na próxima escrita.
        }
    }

    private static List<string> ReadAllLinesShared(string path)
    {
        var lines = new List<string>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (sr.ReadLine() is { } line)
            lines.Add(line);
        return lines;
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        int nl = text.IndexOfAny(['\r', '\n']);
        return (nl >= 0 ? text[..nl] : text).Trim();
    }
}
