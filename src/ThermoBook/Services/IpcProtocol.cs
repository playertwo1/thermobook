using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThermoBook.Services;

/// <summary>Códigos de saída determinísticos da CLI complementar do ThermoBook.</summary>
internal static class IpcExitCodes
{
    public const int Ok = 0;
    public const int InvalidArguments = 2;
    public const int NotRunning = 3;
    public const int CommandFailed = 4;
    public const int Timeout = 5;
}

internal sealed record IpcRequest(
    string Command,
    string? Mode = null,
    int? Minutes = null,
    bool Indefinite = false,
    bool? KeepScreenOn = null,
    int? RefreshHz = null);

internal sealed record IpcBackgroundData(
    bool Active,
    bool Indefinite,
    DateTime? UntilUtc,
    int? RemainingMinutes,
    bool KeepScreenOn,
    bool AutoLease,
    string? AutoProcess);

internal sealed record IpcRefreshData(
    int CurrentHz,
    int LowHz,
    int HighHz,
    bool CanToggle,
    int[] SupportedRates);

internal sealed record IpcStatusData(
    string Mode,
    uint Turbo,
    uint Limit,
    IpcBackgroundData Background,
    IpcRefreshData? Refresh);

internal sealed record IpcResponse(
    bool Ok,
    int ExitCode,
    string Message,
    IpcStatusData? Status = null,
    string[]? Modes = null,
    string? Mode = null,
    IpcBackgroundData? Background = null,
    IpcRefreshData? Refresh = null);

internal readonly record struct IpcCliParseResult(
    bool IsHelp,
    bool Json,
    IpcRequest? Request,
    string? Error,
    int ExitCode);

/// <summary>Constantes, serialização JSON e parser de linha de comando compartilhados entre ThermoBook e thermobook-cli.</summary>
internal static class IpcProtocol
{
    public const string DefaultPipeName = "ThermoBook.Ipc";
    public const int DefaultConnectTimeoutMs = 1500;
    public const int DefaultCommandTimeoutMs = 5000;
    public const int MaxRequestBytes = 16 * 1024;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string SerializeRequest(IpcRequest request) =>
        JsonSerializer.Serialize(request, JsonOptions);

    public static IpcRequest? DeserializeRequest(string json) =>
        JsonSerializer.Deserialize<IpcRequest>(json, JsonOptions);

    public static string SerializeResponse(IpcResponse response) =>
        JsonSerializer.Serialize(response, JsonOptions);

    public static IpcResponse? DeserializeResponse(string json) =>
        JsonSerializer.Deserialize<IpcResponse>(json, JsonOptions);

    public static string HelpText => """
        ThermoBook CLI — controle sem administrador do ThermoBook em execução.

        Uso:
          thermobook-cli status [--json]
          thermobook-cli mode list [--json]
          thermobook-cli mode get [--json]
          thermobook-cli mode set <nome> [--json]
          thermobook-cli background on [--minutes <n> | --indefinite] [--keep-screen-on] [--json]
          thermobook-cli background extend --minutes <n> [--json]
          thermobook-cli background off [--json]
          thermobook-cli background status [--json]
          thermobook-cli refresh get [--json]
          thermobook-cli refresh toggle [--json]
          thermobook-cli refresh set <hz> [--json]
          thermobook-cli display off [--json]

        Códigos de saída:
          0  Sucesso
          2  Argumentos inválidos
          3  ThermoBook não está em execução
          4  Comando falhou
          5  Tempo esgotado na comunicação
        """;

    public static IpcCliParseResult ParseArgs(string[] args)
    {
        if (args.Length == 0)
            return new IpcCliParseResult(IsHelp: true, Json: false, Request: null, Error: null, ExitCode: IpcExitCodes.Ok);

        bool json = false;
        var tokens = new List<string>(args.Length);
        foreach (string arg in args)
        {
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }
            if (arg is "-h" or "--help" or "help")
                return new IpcCliParseResult(IsHelp: true, Json: json, Request: null, Error: null, ExitCode: IpcExitCodes.Ok);
            tokens.Add(arg);
        }

        if (tokens.Count == 0)
            return new IpcCliParseResult(IsHelp: true, Json: json, Request: null, Error: null, ExitCode: IpcExitCodes.Ok);

        string root = tokens[0].ToLowerInvariant();
        return root switch
        {
            "status" => tokens.Count == 1
                ? Ok(json, new IpcRequest("status"))
                : Fail(json, "Uso: thermobook-cli status [--json]"),
            "mode" => ParseMode(tokens, json),
            "background" => ParseBackground(tokens, json),
            "refresh" => ParseRefresh(tokens, json),
            "display" => ParseDisplay(tokens, json),
            _ => Fail(json, $"Comando desconhecido: '{tokens[0]}'. Use --help para ver os comandos disponíveis."),
        };
    }

    private static IpcCliParseResult ParseMode(List<string> tokens, bool json)
    {
        if (tokens.Count < 2)
            return Fail(json, "Subcomando ausente. Use: mode list | mode get | mode set <nome>.");

        string sub = tokens[1].ToLowerInvariant();
        return sub switch
        {
            "list" when tokens.Count == 2 => Ok(json, new IpcRequest("mode.list")),
            "get" when tokens.Count == 2 => Ok(json, new IpcRequest("mode.get")),
            "set" when tokens.Count >= 3 => Ok(json, new IpcRequest("mode.set", Mode: string.Join(' ', tokens.Skip(2)).Trim())),
            "set" => Fail(json, "Informe o nome do modo. Uso: thermobook-cli mode set <nome>."),
            _ => Fail(json, $"Subcomando inválido para mode: '{tokens[1]}'. Use list, get ou set."),
        };
    }

    private static IpcCliParseResult ParseBackground(List<string> tokens, bool json)
    {
        if (tokens.Count < 2)
            return Fail(json, "Subcomando ausente. Use: background on | extend | off | status.");

        string sub = tokens[1].ToLowerInvariant();
        switch (sub)
        {
            case "off" when tokens.Count == 2:
                return Ok(json, new IpcRequest("background.off"));
            case "status" when tokens.Count == 2:
                return Ok(json, new IpcRequest("background.status"));
            case "on":
                return ParseBackgroundOn(tokens, json);
            case "extend":
                return ParseBackgroundExtend(tokens, json);
            default:
                return Fail(json, $"Subcomando inválido para background: '{tokens[1]}'. Use on, extend, off ou status.");
        }
    }

    private static IpcCliParseResult ParseBackgroundOn(List<string> tokens, bool json)
    {
        int? minutes = null;
        bool indefinite = false;
        bool? keepScreenOn = null;

        for (int i = 2; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            if (string.Equals(tok, "--minutes", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= tokens.Count || !int.TryParse(tokens[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
                    return Fail(json, "O valor de --minutes precisa ser um número inteiro positivo.");
                minutes = parsed;
            }
            else if (string.Equals(tok, "--indefinite", StringComparison.OrdinalIgnoreCase))
            {
                indefinite = true;
            }
            else if (string.Equals(tok, "--keep-screen-on", StringComparison.OrdinalIgnoreCase))
            {
                keepScreenOn = true;
            }
            else
            {
                return Fail(json, $"Opção desconhecida em background on: '{tok}'.");
            }
        }

        if (minutes is not null && indefinite)
            return Fail(json, "Não é possível combinar --minutes e --indefinite.");

        if (minutes is null)
            indefinite = true;

        return Ok(json, new IpcRequest("background.on", Minutes: minutes, Indefinite: indefinite, KeepScreenOn: keepScreenOn));
    }

    private static IpcCliParseResult ParseBackgroundExtend(List<string> tokens, bool json)
    {
        int? minutes = null;
        for (int i = 2; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            if (string.Equals(tok, "--minutes", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= tokens.Count || !int.TryParse(tokens[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
                    return Fail(json, "O valor de --minutes precisa ser um número inteiro positivo.");
                minutes = parsed;
            }
            else
            {
                return Fail(json, $"Opção desconhecida em background extend: '{tok}'.");
            }
        }

        if (minutes is null)
            return Fail(json, "Informe --minutes <n>. Uso: thermobook-cli background extend --minutes <n>.");

        return Ok(json, new IpcRequest("background.extend", Minutes: minutes));
    }

    private static IpcCliParseResult ParseRefresh(List<string> tokens, bool json)
    {
        if (tokens.Count < 2)
            return Fail(json, "Subcomando ausente. Use: refresh get | toggle | set <hz>.");

        string sub = tokens[1].ToLowerInvariant();
        return sub switch
        {
            "get" when tokens.Count == 2 => Ok(json, new IpcRequest("refresh.get")),
            "toggle" when tokens.Count == 2 => Ok(json, new IpcRequest("refresh.toggle")),
            "set" when tokens.Count == 3 && int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz) && hz > 1
                => Ok(json, new IpcRequest("refresh.set", RefreshHz: hz)),
            "set" => Fail(json, "Informe uma taxa válida em Hz. Uso: thermobook-cli refresh set <hz>."),
            _ => Fail(json, $"Subcomando inválido para refresh: '{tokens[1]}'. Use get, toggle ou set."),
        };
    }

    private static IpcCliParseResult ParseDisplay(List<string> tokens, bool json)
    {
        if (tokens.Count == 2 && string.Equals(tokens[1], "off", StringComparison.OrdinalIgnoreCase))
            return Ok(json, new IpcRequest("display.off"));
        return Fail(json, "Uso: thermobook-cli display off [--json]");
    }

    private static IpcCliParseResult Ok(bool json, IpcRequest request) =>
        new(IsHelp: false, Json: json, Request: request, Error: null, ExitCode: IpcExitCodes.Ok);

    private static IpcCliParseResult Fail(bool json, string error) =>
        new(IsHelp: false, Json: json, Request: null, Error: error, ExitCode: IpcExitCodes.InvalidArguments);

    public static string FormatOutput(IpcResponse response, bool json)
    {
        if (json)
            return SerializeResponse(response);
        return response.Message;
    }
}
