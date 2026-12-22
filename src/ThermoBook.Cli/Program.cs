using System.IO.Pipes;
using System.Text;
using ThermoBook.Services;

namespace ThermoBook.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        return await RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        string pipeName = IpcProtocol.DefaultPipeName,
        int connectTimeoutMs = IpcProtocol.DefaultConnectTimeoutMs,
        int commandTimeoutMs = IpcProtocol.DefaultCommandTimeoutMs)
    {
        var parsed = IpcProtocol.ParseArgs(args);
        if (parsed.IsHelp)
        {
            await stdout.WriteLineAsync(IpcProtocol.HelpText).ConfigureAwait(false);
            return IpcExitCodes.Ok;
        }

        if (parsed.Request is null)
        {
            string message = parsed.Error ?? "Argumentos inválidos.";
            if (parsed.Json)
            {
                var errResp = new IpcResponse(false, parsed.ExitCode, message);
                await stderr.WriteLineAsync(IpcProtocol.SerializeResponse(errResp)).ConfigureAwait(false);
            }
            else
            {
                await stderr.WriteLineAsync(message).ConfigureAwait(false);
            }
            return parsed.ExitCode;
        }

        var response = await SendAsync(parsed.Request, pipeName, connectTimeoutMs, commandTimeoutMs).ConfigureAwait(false);
        string output = IpcProtocol.FormatOutput(response, parsed.Json);
        if (response.Ok)
            await stdout.WriteLineAsync(output).ConfigureAwait(false);
        else
            await stderr.WriteLineAsync(output).ConfigureAwait(false);

        return response.ExitCode;
    }

    internal static async Task<IpcResponse> SendAsync(
        IpcRequest request,
        string pipeName = IpcProtocol.DefaultPipeName,
        int connectTimeoutMs = IpcProtocol.DefaultConnectTimeoutMs,
        int commandTimeoutMs = IpcProtocol.DefaultCommandTimeoutMs)
    {
        using var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        try
        {
            using var connectCts = new CancellationTokenSource(connectTimeoutMs);
            await client.ConnectAsync(connectTimeoutMs, connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
        {
            return new IpcResponse(
                false,
                IpcExitCodes.NotRunning,
                "O ThermoBook não está em execução. Abra o ThermoBook na bandeja antes de usar a CLI.");
        }

        using var cmdCts = new CancellationTokenSource(commandTimeoutMs);
        try
        {
            using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true)
            {
                AutoFlush = true,
            };
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

            await writer.WriteLineAsync(IpcProtocol.SerializeRequest(request).AsMemory(), cmdCts.Token).ConfigureAwait(false);
            string? line = await reader.ReadLineAsync(cmdCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
                return new IpcResponse(false, IpcExitCodes.CommandFailed, "O ThermoBook encerrou a conexão sem responder.");

            return IpcProtocol.DeserializeResponse(line)
                ?? new IpcResponse(false, IpcExitCodes.CommandFailed, "Resposta inválida recebida do ThermoBook.");
        }
        catch (OperationCanceledException)
        {
            return new IpcResponse(false, IpcExitCodes.Timeout, "Tempo esgotado aguardando resposta do ThermoBook.");
        }
        catch (IOException) when (cmdCts.IsCancellationRequested)
        {
            return new IpcResponse(false, IpcExitCodes.Timeout, "Tempo esgotado aguardando resposta do ThermoBook.");
        }
        catch (IOException ex)
        {
            return new IpcResponse(false, IpcExitCodes.CommandFailed, $"Erro de comunicação com o ThermoBook: {ex.Message}");
        }
    }
}
