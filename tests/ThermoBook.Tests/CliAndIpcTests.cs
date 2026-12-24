extern alias Cli;

using System.IO.Pipes;
using System.Text;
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
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await CliProgram.RunAsync(["status", "--json"], stdout, stderr, pipeName, connectTimeoutMs: 3000, commandTimeoutMs: 5000);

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
        int code = await CliProgram.RunAsync(["status"], stdout, stderr, pipeName, connectTimeoutMs: 3000, commandTimeoutMs: 250);

        Assert.Equal(IpcExitCodes.Timeout, code);
        Assert.Contains("Tempo esgotado", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NamedPipe_servidor_encerra_cliente_travado_sem_quebra_de_linha_por_timeout()
    {
        string pipeName = $"ThermoBook.Test.Stalled.{Guid.NewGuid():N}";
        using var server = new IpcCommandServer(
            (_, _) => Task.FromResult(new IpcResponse(true, IpcExitCodes.Ok, "OK")),
            pipeName,
            readTimeoutMs: 200);

        using (var stalledClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await stalledClient.ConnectAsync(3000);
            byte[] partial = Encoding.UTF8.GetBytes("{\"command\":\"status\"");
            await stalledClient.WriteAsync(partial);
            await stalledClient.FlushAsync();

            using var reader = new StreamReader(stalledClient, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            string? line = await reader.ReadLineAsync(readCts.Token);

            Assert.NotNull(line);
            IpcResponse? response = IpcProtocol.DeserializeResponse(line);
            Assert.NotNull(response);
            Assert.False(response.Ok);
            Assert.Equal(IpcExitCodes.Timeout, response.ExitCode);
        }

        // O servidor deve continuar saudável para atender requisições seguintes.
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = await CliProgram.RunAsync(["status"], stdout, stderr, pipeName, connectTimeoutMs: 3000, commandTimeoutMs: 3000);

        Assert.Equal(IpcExitCodes.Ok, code);
        Assert.Equal("OK", stdout.ToString().Trim());
    }

    [Fact]
    public async Task NamedPipe_servidor_rejeita_requisicao_acima_do_limite_de_bytes()
    {
        string pipeName = $"ThermoBook.Test.Oversized.{Guid.NewGuid():N}";
        bool handlerInvoked = false;
        using var server = new IpcCommandServer(
            (_, _) =>
            {
                handlerInvoked = true;
                return Task.FromResult(new IpcResponse(true, IpcExitCodes.Ok, "OK"));
            },
            pipeName,
            readTimeoutMs: 2000,
            maxRequestBytes: 128);

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(3000);

        string oversizedJson = IpcProtocol.SerializeRequest(new IpcRequest("mode.set", Mode: new string('A', 256))) + "\n";
        byte[] payload = Encoding.UTF8.GetBytes(oversizedJson);
        try
        {
            await client.WriteAsync(payload);
            await client.FlushAsync();
        }
        catch (IOException)
        {
            // O servidor pode encerrar a leitura e fechar o pipe assim que detecta o excesso de bytes,
            // deixando a resposta de erro no buffer de saída do pipe para leitura abaixo.
        }

        using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        string? line = await reader.ReadLineAsync(readCts.Token);

        Assert.NotNull(line);
        IpcResponse? response = IpcProtocol.DeserializeResponse(line);
        Assert.NotNull(response);
        Assert.False(response.Ok);
        Assert.Equal(IpcExitCodes.InvalidArguments, response.ExitCode);
        Assert.False(handlerInvoked);
    }

    [Fact]
    public async Task NamedPipe_servidor_decodifica_utf8_multibyte_fragmentado_com_crlf()
    {
        string pipeName = $"ThermoBook.Test.Utf8Split.{Guid.NewGuid():N}";
        const string expectedMode = "Estudo Silencioso — ação ótima";
        string? receivedMode = null;

        using var server = new IpcCommandServer(
            (req, _) =>
            {
                receivedMode = req.Mode;
                return Task.FromResult(new IpcResponse(true, IpcExitCodes.Ok, req.Mode ?? string.Empty));
            },
            pipeName,
            readTimeoutMs: 2000,
            maxRequestBytes: 256);

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(3000);

        byte[] payload = Encoding.UTF8.GetBytes(IpcProtocol.SerializeRequest(new IpcRequest("mode.set", Mode: expectedMode)) + "\r\n");
        // Envia byte a byte para dividir sequências UTF-8 multibyte e o par \r\n entre leituras.
        for (int i = 0; i < payload.Length; i++)
        {
            await client.WriteAsync(payload.AsMemory(i, 1));
            await client.FlushAsync();
        }

        using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        string? line = await reader.ReadLineAsync(readCts.Token);

        Assert.NotNull(line);
        IpcResponse? response = IpcProtocol.DeserializeResponse(line);
        Assert.NotNull(response);
        Assert.True(response.Ok);
        Assert.Equal(expectedMode, receivedMode);
        Assert.Equal(expectedMode, response.Message);
    }

    [Fact]
    public async Task NamedPipe_dispose_aguarda_handler_ativo_e_evita_ObjectDisposedException_no_ct_register()
    {
        string pipeName = $"ThermoBook.Test.DisposeRace.{Guid.NewGuid():N}";
        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? registrationException = null;

        var server = new IpcCommandServer(
            async (_, ct) =>
            {
                handlerEntered.TrySetResult();
                // Aguarda um breve intervalo enquanto Dispose cancela _cts e encerra _listenTask,
                // reproduzindo o cenário em que TrayApp.HandleIpcRequestAsync chama ct.Register.
                await Task.Delay(100);
                try
                {
                    using CancellationTokenRegistration reg = ct.Register(() => { });
                }
                catch (Exception ex)
                {
                    registrationException = ex;
                }
                return new IpcResponse(false, IpcExitCodes.Timeout, "ThermoBook está encerrando.");
            },
            pipeName,
            readTimeoutMs: 2000);

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(3000);

        byte[] requestBytes = Encoding.UTF8.GetBytes(IpcProtocol.SerializeRequest(new IpcRequest("status")) + "\n");
        await client.WriteAsync(requestBytes);
        await client.FlushAsync();

        await handlerEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Task disposeTask = Task.Run(() => server.Dispose());
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Null(registrationException);
    }
}
