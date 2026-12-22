extern alias Cli;

using ThermoBook.Services;
using CliProgram = Cli::ThermoBook.Cli.Program;

namespace ThermoBook.Tests;

public sealed class CliAndIpcTests
{
    [Fact]
    public void ParseArgs_reconhece_comandos_validos_e_rejeita_invalidos()
    {
        var help = IpcProtocol.ParseArgs(["--help"]);
        Assert.True(help.IsHelp);
        Assert.Equal(IpcExitCodes.Ok, help.ExitCode);

        var statusJson = IpcProtocol.ParseArgs(["status", "--json"]);
        Assert.True(statusJson.Json);
        Assert.Equal("status", statusJson.Request?.Command);

        var modeSet = IpcProtocol.ParseArgs(["mode", "set", "Estudo", "Silencioso"]);
        Assert.Equal("mode.set", modeSet.Request?.Command);
        Assert.Equal("Estudo Silencioso", modeSet.Request?.Mode);

        var bgOn = IpcProtocol.ParseArgs(["background", "on", "--minutes", "90", "--keep-screen-on"]);
        Assert.Equal("background.on", bgOn.Request?.Command);
        Assert.Equal(90, bgOn.Request?.Minutes);
        Assert.False(bgOn.Request?.Indefinite);
        Assert.True(bgOn.Request?.KeepScreenOn);

        var bgDefaultIndef = IpcProtocol.ParseArgs(["background", "on"]);
        Assert.Equal("background.on", bgDefaultIndef.Request?.Command);
        Assert.True(bgDefaultIndef.Request?.Indefinite);

        var conflict = IpcProtocol.ParseArgs(["background", "on", "--minutes", "30", "--indefinite"]);
        Assert.Null(conflict.Request);
        Assert.Equal(IpcExitCodes.InvalidArguments, conflict.ExitCode);

        var refreshSet = IpcProtocol.ParseArgs(["refresh", "set", "120"]);
        Assert.Equal("refresh.set", refreshSet.Request?.Command);
        Assert.Equal(120, refreshSet.Request?.RefreshHz);

        var displayOff = IpcProtocol.ParseArgs(["display", "off"]);
        Assert.Equal("display.off", displayOff.Request?.Command);

        // Nunca aceita comandos elevados como --tarefa
        var forbidden = IpcProtocol.ParseArgs(["--tarefa"]);
        Assert.Null(forbidden.Request);
        Assert.Equal(IpcExitCodes.InvalidArguments, forbidden.ExitCode);
    }

    [Fact]
    public void IpcCommandDispatcher_roteia_comandos_e_bloqueia_desconhecidos()
    {
        var bgState = new IpcBackgroundData(true, false, new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc), 30, true, false, null);
        var refreshState = new IpcRefreshData(120, 60, 120, true, [60, 120]);
        var status = new IpcStatusData("Frio", 0, 99, bgState, refreshState);

        var handlers = new IpcCommandHandlers(
            GetStatus: () => status,
            ListModes: () => ["Frio", "Equilibrado", "Máximo"],
            GetMode: () => "Frio",
            SetMode: m => (true, $"Modo alterado para {m}.", m),
            BackgroundOn: (mins, indef, screen) => (true, "Segundo plano ativado.", bgState),
            BackgroundExtend: mins => (true, $"Estendido +{mins} min.", bgState),
            BackgroundOff: () => (true, "Segundo plano desligado.", new IpcBackgroundData(false, false, null, null, false, false, null)),
            BackgroundStatus: () => bgState,
            GetRefresh: () => refreshState,
            ToggleRefresh: () => (true, "Taxa alterada para 60 Hz.", refreshState with { CurrentHz = 60 }),
            SetRefresh: hz => (true, $"Taxa alterada para {hz} Hz.", refreshState with { CurrentHz = hz }),
            TurnOffDisplay: () => (true, "Tela desligada."));

        var statusResp = IpcCommandDispatcher.Dispatch(new IpcRequest("status"), handlers);
        Assert.True(statusResp.Ok);
        Assert.Equal(IpcExitCodes.Ok, statusResp.ExitCode);
        Assert.Equal("Frio", statusResp.Status?.Mode);
        Assert.Contains("tela ligada", statusResp.Message);

        var modesResp = IpcCommandDispatcher.Dispatch(new IpcRequest("mode.list"), handlers);
        Assert.NotNull(modesResp.Modes);
        Assert.Equal(["Frio", "Equilibrado", "Máximo"], modesResp.Modes);

        var unknownResp = IpcCommandDispatcher.Dispatch(new IpcRequest("tarefa.instalar"), handlers);
        Assert.False(unknownResp.Ok);
        Assert.Equal(IpcExitCodes.InvalidArguments, unknownResp.ExitCode);
    }

    [Fact]
    public async Task NamedPipe_server_e_cli_trocam_status_em_json_e_falham_rapido_quando_fechado()
    {
        string pipeName = $"ThermoBook.Test.{Guid.NewGuid():N}";
        var bgState = new IpcBackgroundData(false, false, null, null, false, false, null);
        var status = new IpcStatusData("Frio", 0, 99, bgState, null);

        using (var server = new IpcCommandServer((req, _) =>
        {
            if (req.Command == "status")
                return Task.FromResult(new IpcResponse(true, IpcExitCodes.Ok, "Modo: Frio", Status: status));
            return Task.FromResult(new IpcResponse(false, IpcExitCodes.InvalidArguments, "Não suportado"));
        }, pipeName))
        {
            await Task.Delay(50);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await CliProgram.RunAsync(["status", "--json"], stdout, stderr, pipeName, connectTimeoutMs: 1500, commandTimeoutMs: 2000);

            Assert.Equal(IpcExitCodes.Ok, code);
            Assert.Equal(string.Empty, stderr.ToString());
            var deserialized = IpcProtocol.DeserializeResponse(stdout.ToString().Trim());
            Assert.NotNull(deserialized);
            Assert.True(deserialized.Ok);
            Assert.Equal("Frio", deserialized.Status?.Mode);
        }

        // Após encerrar o servidor, a CLI deve falhar rapidamente com código NotRunning (3)
        using var closedOut = new StringWriter();
        using var closedErr = new StringWriter();
        int closedCode = await CliProgram.RunAsync(["status"], closedOut, closedErr, pipeName, connectTimeoutMs: 250, commandTimeoutMs: 500);

        Assert.Equal(IpcExitCodes.NotRunning, closedCode);
        Assert.Contains("não está em execução", closedErr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NamedPipe_cli_retorna_timeout_quando_servidor_nao_responde_no_prazo()
    {
        string pipeName = $"ThermoBook.Test.Timeout.{Guid.NewGuid():N}";
        using var server = new IpcCommandServer(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new IpcResponse(true, IpcExitCodes.Ok, "OK");
        }, pipeName);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = await CliProgram.RunAsync(["status"], stdout, stderr, pipeName, connectTimeoutMs: 1500, commandTimeoutMs: 150);

        Assert.Equal(IpcExitCodes.Timeout, code);
        Assert.Contains("Tempo esgotado", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
