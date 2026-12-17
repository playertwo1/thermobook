using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThermoBook.Services;

/// <summary>Versão no formato das tags (<c>v0.2.0</c>, <c>0.2.0-beta.1</c>). Pré-lançamento é menor que a versão final, como no SemVer.</summary>
internal sealed partial record AppVersion(int Major, int Minor, int Patch, string[] Pre) : IComparable<AppVersion>
{
    [GeneratedRegex(@"^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    public bool IsPrerelease => Pre.Length > 0;

    /// <summary>Aceita o "+commit" que o .NET põe na versão do app (<c>0.1.0+dd49748…</c>); ignora-o.</summary>
    public static AppVersion? Parse(string? text)
    {
        if (text is null || Format().Match(text.Trim()) is not { Success: true } m) return null;
        return new(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), m.Groups[4].Success ? m.Groups[4].Value.Split('.') : []);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        int c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (Pre.Length == 0 || other.Pre.Length == 0) return other.Pre.Length.CompareTo(Pre.Length); // sem sufixo vale mais
        for (int i = 0; i < Math.Min(Pre.Length, other.Pre.Length); i++)
        {
            bool an = int.TryParse(Pre[i], out int x), bn = int.TryParse(other.Pre[i], out int y);
            c = an && bn ? x.CompareTo(y) : an ? -1 : bn ? 1 : string.CompareOrdinal(Pre[i], other.Pre[i]); // número < texto
            if (c != 0) return c;
        }
        return Pre.Length.CompareTo(other.Pre.Length);
    }

    public bool Equals(AppVersion? other) => other is not null && CompareTo(other) == 0;

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', Pre));

    public override string ToString() => $"{Major}.{Minor}.{Patch}{(Pre.Length > 0 ? "-" + string.Join('.', Pre) : "")}";

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
}

/// <summary>Release mais nova com instalador. <paramref name="Sha256"/> (hex minúsculo) vem do <c>digest</c> da API; null = a API não deu.</summary>
internal sealed record UpdateInfo(AppVersion Version, string Tag, string DownloadUrl, string FileName, long Size, string? Sha256, string PageUrl);

/// <summary>Resultado tipado da consulta de atualizações no GitHub.</summary>
internal enum UpdateCheckStatus { UpToDate, Available, Failed }

/// <summary>Retorno de <see cref="UpdateService.CheckAsync"/>, distinguindo em dia, nova versão disponível e falha legível em PT-BR.</summary>
internal sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateInfo? Info = null, string? Error = null)
{
    public static UpdateCheckResult UpToDate() => new(UpdateCheckStatus.UpToDate);
    public static UpdateCheckResult Available(UpdateInfo info) => new(UpdateCheckStatus.Available, Info: info);
    public static UpdateCheckResult Failed(string error) => new(UpdateCheckStatus.Failed, Error: error);
}

/// <summary>
/// Atualização automática, parte 1 (fase 17): pergunta à API de Releases do GitHub se há versão mais nova. Não baixa nem instala nada.
/// Nenhum dado do usuário vai junto (User-Agent genérico). Erros voltam como <see cref="UpdateCheckStatus.Failed"/> com motivo claro em PT-BR.
/// </summary>
internal static partial class UpdateService
{
    internal const string Repo = "playertwo1/thermobook";
    internal const string ReleasesUrl = $"https://api.github.com/repos/{Repo}/releases?per_page=10";
    internal const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";

    [GeneratedRegex(@"^ThermoBook-Setup-.+\.exe$", RegexOptions.CultureInvariant)]
    private static partial Regex Installer();

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})$", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    internal static readonly HttpClient SharedHttp = CreateHttpClient(TimeSpan.FromSeconds(10), "application/vnd.github+json");

    internal static HttpClient CreateHttpClient(TimeSpan timeout, string? accept = null, HttpMessageHandler? handler = null)
    {
        var http = handler is null
            ? new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            : new HttpClient(handler, disposeHandler: false);
        http.Timeout = timeout;
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ThermoBook", "1"));
        if (!string.IsNullOrEmpty(accept))
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        return http;
    }

    internal static (HttpClient Client, HttpClient? Owned) ResolveHttpClient(HttpClient shared, HttpMessageHandler? handler)
    {
        var owned = handler is null ? null : CreateHttpClient(shared.Timeout, shared.DefaultRequestHeaders.Accept.FirstOrDefault()?.MediaType, handler);
        return (owned ?? shared, owned);
    }

    internal static bool IsTrustedDownloadUrl(string url) => url.StartsWith(DownloadPrefix, StringComparison.Ordinal);

    /// <summary>Hora de olhar de novo: nunca olhou, ou já passou um dia (também se o relógio foi para trás).</summary>
    internal static bool Due(DateTime? lastCheck, DateTime now) => lastCheck is not { } t || now - t >= TimeSpan.FromDays(1) || t > now;

    /// <param name="current">Versão em uso (ex.: <c>Application.ProductVersion</c>).</param>
    /// <param name="includeBeta">Considera também os pré-lançamentos.</param>
    /// <param name="handler">Só nos testes: troca a rede.</param>
    internal static async Task<UpdateCheckResult> CheckAsync(string current, bool includeBeta, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        if (AppVersion.Parse(current) is not { } mine)
            return UpdateCheckResult.Failed("Não foi possível identificar a versão atual do aplicativo.");
        try
        {
            var (http, ownedHttp) = ResolveHttpClient(SharedHttp, handler);
            using var _ = ownedHttp;
            using var response = await http.GetAsync(ReleasesUrl, cancel);
            if (!response.IsSuccessStatusCode)
                return UpdateCheckResult.Failed(FormatHttpError(response.StatusCode));
            var info = Pick(await response.Content.ReadAsStringAsync(cancel), mine, includeBeta);
            return info is not null ? UpdateCheckResult.Available(info) : UpdateCheckResult.UpToDate();
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            return UpdateCheckResult.Failed("Tempo esgotado ao consultar o GitHub. Tente novamente.");
        }
        catch (HttpRequestException)
        {
            return UpdateCheckResult.Failed("Sem conexão com a internet ou falha ao acessar o GitHub.");
        }
        catch (JsonException)
        {
            return UpdateCheckResult.Failed("Resposta inválida da API de Releases do GitHub.");
        }
        catch (InvalidOperationException)
        {
            return UpdateCheckResult.Failed("Não foi possível consultar as atualizações agora.");
        }
    }

    private static string FormatHttpError(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
            $"Limite de consultas do GitHub atingido (HTTP {(int)status}). Tente novamente mais tarde.",
        HttpStatusCode.NotFound =>
            "Página de Releases não encontrada no GitHub (HTTP 404).",
        _ =>
            $"Erro ao consultar o GitHub (HTTP {(int)status}). Tente novamente mais tarde.",
    };

    /// <summary>Da lista de releases da API, a mais nova que <paramref name="mine"/> e que tenha instalador; null se nenhuma.</summary>
    internal static UpdateInfo? Pick(string json, AppVersion mine, bool includeBeta)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        UpdateInfo? best = null;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object || Flag(r, "draft") || (Flag(r, "prerelease") && !includeBeta)) continue;
            string tag = Str(r, "tag_name");
            if (AppVersion.Parse(tag) is not { } version || (version.IsPrerelease && !includeBeta)) continue;
            if (!(version > mine) || (best is not null && !(version > best.Version))) continue;
            if (Asset(r) is not { } asset) continue;
            best = new(version, tag, asset.Url, asset.Name, asset.Size, asset.Sha256, Str(r, "html_url"));
        }
        return best;
    }

    private static (string Name, string Url, long Size, string? Sha256)? Asset(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            string name = Str(a, "name"), url = Str(a, "browser_download_url");
            // Só instalador com o nome esperado e baixado do próprio repositório, por HTTPS.
            if (!Installer().IsMatch(name) || name.IndexOfAny(['\\', '/', ':']) >= 0 || !IsTrustedDownloadUrl(url)) continue; // nome vira arquivo: sem caminho
            long size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out long n) ? n : 0;
            var m = Digest().Match(Str(a, "digest"));
            return (name, url, size, m.Success ? m.Groups[1].Value.ToLowerInvariant() : null);
        }
        return null;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
