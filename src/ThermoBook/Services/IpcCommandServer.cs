using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace ThermoBook.Services;

/// <summary>
/// Servidor de named pipe por usuário (<see cref="PipeOptions.CurrentUserOnly"/>) hospedado pelo <see cref="TrayApp"/>.
/// Aceita conexões assíncronas da CLI complementar e despacha comandos sem expor ações elevadas (<c>--tarefa</c>).
/// </summary>
internal sealed class IpcCommandServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<IpcRequest, CancellationToken, Task<IpcResponse>> _handleRequest;
    private readonly int _readTimeoutMs;
    private readonly int _maxRequestBytes;
    private readonly AppLogger _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _sync = new();
    private readonly Dictionary<NamedPipeServerStream, Task> _activeClients = [];
    private readonly Task _listenTask;
    private NamedPipeServerStream? _listeningServer;
    private bool _disposed;

    public IpcCommandServer(
        Func<IpcRequest, CancellationToken, Task<IpcResponse>> handleRequest,
        string pipeName = IpcProtocol.DefaultPipeName,
        int readTimeoutMs = IpcProtocol.DefaultCommandTimeoutMs,
        int maxRequestBytes = IpcProtocol.MaxRequestBytes,
        AppLogger? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readTimeoutMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequestBytes);

        _handleRequest = handleRequest;
        _pipeName = pipeName;
        _readTimeoutMs = readTimeoutMs;
        _maxRequestBytes = maxRequestBytes;
        _logger = logger ?? AppLogger.Shared;
        NamedPipeServerStream? initialServer = null;
        try
        {
            initialServer = CreateServerStream();
            _listeningServer = initialServer;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _logger.Error("IpcCommandServer", "Falha ao criar o servidor de named pipe IPC.", ex);
        }

        _listenTask = Task.Run(() => ListenLoopAsync(initialServer, _cts.Token));
    }

    private const int PipeBufferSize = 4096;

    private NamedPipeServerStream CreateServerStream() => new(
        _pipeName,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
        inBufferSize: PipeBufferSize,
        outBufferSize: PipeBufferSize);

    private async Task ListenLoopAsync(NamedPipeServerStream? initialServer, CancellationToken ct)
    {
        NamedPipeServerStream? pendingInitial = initialServer;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                lock (_sync)
                {
                    if (_disposed || ct.IsCancellationRequested)
                        break;

                    if (pendingInitial is not null)
                    {
                        server = pendingInitial;
                        pendingInitial = null;
                        _listeningServer = server;
                    }
                    else
                    {
                        server = CreateServerStream();
                        _listeningServer = server;
                    }
                }

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                bool accepted;
                lock (_sync)
                {
                    if (ReferenceEquals(_listeningServer, server))
                        _listeningServer = null;
                    accepted = !_disposed && !ct.IsCancellationRequested;
                    if (accepted)
                    {
                        NamedPipeServerStream connected = server;
                        server = null;
                        _activeClients[connected] = Task.Run(() => HandleClientAsync(connected, ct), CancellationToken.None);
                    }
                }

                if (!accepted)
                {
                    server?.Dispose();
                    break;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                DisposeListeningServer(server);
                break;
            }
            catch (Exception ex)
            {
                DisposeListeningServer(server);
                if (ct.IsCancellationRequested)
                    break;
                Debug.WriteLine(ex);
                _logger.Error("IpcCommandServer", "Falha no loop de escuta IPC.", ex);
                try { await Task.Delay(250, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        DisposeListeningServer(pendingInitial);
    }

    private void DisposeListeningServer(NamedPipeServerStream? server)
    {
        if (server is null)
            return;

        lock (_sync)
        {
            if (ReferenceEquals(_listeningServer, server))
                _listeningServer = null;
        }

        try { server.Dispose(); }
        catch { }
    }

    private readonly record struct BoundedLineResult(string? Line, bool TooLarge);

    private static async Task<BoundedLineResult> ReadBoundedLineAsync(
        Stream stream,
        int maxRequestBytes,
        CancellationToken ct)
    {
        // Permite 1 byte extra temporariamente caso um payload no limite termine com \r\n dividido entre leituras.
        int maxBufferBytes = maxRequestBytes == int.MaxValue ? int.MaxValue : maxRequestBytes + 1;
        byte[] buffer = new byte[Math.Min(1024, maxBufferBytes)];
        using var ms = new MemoryStream(Math.Min(256, maxBufferBytes));

        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (ms.Length == 0)
                    return new BoundedLineResult(null, TooLarge: false);

                if (ms.Length > maxRequestBytes)
                    return new BoundedLineResult(null, TooLarge: true);

                return new BoundedLineResult(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length), TooLarge: false);
            }

            int newlineIndex = Array.IndexOf(buffer, (byte)'\n', 0, read);
            if (newlineIndex >= 0)
            {
                long totalLen = ms.Length + newlineIndex;
                if (totalLen > maxBufferBytes)
                    return new BoundedLineResult(null, TooLarge: true);

                if (newlineIndex > 0)
                    ms.Write(buffer, 0, newlineIndex);

                int lineLen = (int)ms.Length;
                byte[] raw = ms.GetBuffer();
                if (lineLen > 0 && raw[lineLen - 1] == (byte)'\r')
                    lineLen--;

                if (lineLen > maxRequestBytes)
                    return new BoundedLineResult(null, TooLarge: true);

                return new BoundedLineResult(Encoding.UTF8.GetString(raw, 0, lineLen), TooLarge: false);
            }

            if (ms.Length + read > maxBufferBytes)
                return new BoundedLineResult(null, TooLarge: true);

            ms.Write(buffer, 0, read);

            // Se atingiu maxRequestBytes + 1 sem '\n', só pode caber se o último byte for '\r' seguido de '\n'.
            if (ms.Length == maxBufferBytes && ms.GetBuffer()[ms.Length - 1] != (byte)'\r')
                return new BoundedLineResult(null, TooLarge: true);
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream stream, CancellationToken ct)
    {
        try
        {
            await using (stream.ConfigureAwait(false))
            {
                IpcResponse response;
                try
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(_readTimeoutMs);

                    BoundedLineResult readResult = await ReadBoundedLineAsync(stream, _maxRequestBytes, readCts.Token).ConfigureAwait(false);
                    if (readResult.TooLarge)
                    {
                        response = new IpcResponse(false, IpcExitCodes.InvalidArguments, $"Requisição IPC excede o limite de {_maxRequestBytes} bytes.");
                    }
                    else if (string.IsNullOrWhiteSpace(readResult.Line))
                    {
                        response = new IpcResponse(false, IpcExitCodes.InvalidArguments, "Requisição IPC vazia.");
                    }
                    else
                    {
                        IpcRequest? request = IpcProtocol.DeserializeRequest(readResult.Line);
                        if (request is null || string.IsNullOrWhiteSpace(request.Command))
                        {
                            response = new IpcResponse(false, IpcExitCodes.InvalidArguments, "Requisição IPC inválida.");
                        }
                        else
                        {
                            response = await _handleRequest(request, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    response = ct.IsCancellationRequested
                        ? new IpcResponse(false, IpcExitCodes.Timeout, "ThermoBook está encerrando.")
                        : new IpcResponse(false, IpcExitCodes.Timeout, "Tempo esgotado aguardando requisição IPC.");
                }
                catch (Exception ex) when (ct.IsCancellationRequested && ex is ObjectDisposedException or IOException)
                {
                    response = new IpcResponse(false, IpcExitCodes.Timeout, "ThermoBook está encerrando.");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    _logger.Error("IpcCommandServer", "Falha ao processar comando IPC.", ex);
                    response = new IpcResponse(false, IpcExitCodes.CommandFailed, $"Erro ao processar comando: {ex.Message}");
                }

                try
                {
                    using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    writeCts.CancelAfter(_readTimeoutMs);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true)
                    {
                        AutoFlush = true,
                    };
                    await writer.WriteLineAsync(IpcProtocol.SerializeResponse(response).AsMemory(), writeCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    _logger.Error("IpcCommandServer", "Falha ao enviar resposta IPC.", ex);
                }
            }
        }
        finally
        {
            lock (_sync)
                _activeClients.Remove(stream);
        }
    }

    public void Dispose()
    {
        NamedPipeServerStream? listener;
        NamedPipeServerStream[] activeStreams;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            listener = _listeningServer;
            _listeningServer = null;
            activeStreams = [.. _activeClients.Keys];
        }

        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }

        try { listener?.Dispose(); }
        catch { }

        foreach (NamedPipeServerStream client in activeStreams)
        {
            try { client.Dispose(); }
            catch { }
        }

        var shutdownBudget = TimeSpan.FromSeconds(5);
        var elapsed = Stopwatch.StartNew();

        bool listenCompleted;
        try { listenCompleted = _listenTask.Wait(shutdownBudget); }
        catch { listenCompleted = true; }

        bool clientsCompleted = false;
        if (listenCompleted)
        {
            Task[] clientTasks;
            lock (_sync)
                clientTasks = [.. _activeClients.Values];

            if (clientTasks.Length == 0)
            {
                clientsCompleted = true;
            }
            else
            {
                TimeSpan remaining = shutdownBudget - elapsed.Elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    try { clientsCompleted = Task.WaitAll(clientTasks, remaining); }
                    catch { clientsCompleted = clientTasks.All(t => t.IsCompleted); }
                }
                else
                {
                    clientsCompleted = clientTasks.All(t => t.IsCompleted);
                }
            }
        }

        if (listenCompleted && clientsCompleted)
            _cts.Dispose();
    }
}

/// <summary>Dependências de runtime injetadas para despachar comandos IPC de forma testável.</summary>
internal sealed record IpcCommandHandlers(
    Func<IpcStatusData> GetStatus,
    Func<string[]> ListModes,
    Func<string> GetMode,
    Func<string, (bool Ok, string Message, string? AppliedMode)> SetMode,
    Func<int?, bool, bool?, (bool Ok, string Message, IpcBackgroundData State)> BackgroundOn,
    Func<int, (bool Ok, string Message, IpcBackgroundData State)> BackgroundExtend,
    Func<(bool Ok, string Message, IpcBackgroundData State)> BackgroundOff,
    Func<IpcBackgroundData> BackgroundStatus,
    Func<IpcRefreshData?> GetRefresh,
    Func<(bool Ok, string Message, IpcRefreshData? State)> ToggleRefresh,
    Func<int, (bool Ok, string Message, IpcRefreshData? State)> SetRefresh,
    Func<(bool Ok, string Message)> TurnOffDisplay);

/// <summary>Roteia comandos IPC validados para os manipuladores do <see cref="TrayApp"/> sem expor tarefas elevadas.</summary>
internal static class IpcCommandDispatcher
{
    public static IpcResponse Dispatch(IpcRequest request, IpcCommandHandlers h)
    {
        switch (request.Command.Trim().ToLowerInvariant())
        {
            case "status":
                {
                    var status = h.GetStatus();
                    string bgText = FormatBackgroundSummary(status.Background);
                    string refreshText = status.Refresh is { } r ? $"{r.CurrentHz} Hz" : "indisponível";
                    string msg = $"Modo: {status.Mode} (turbo {status.Turbo}, limite {status.Limit}%)\nSegundo plano: {bgText}\nTaxa da tela: {refreshText}";
                    return new IpcResponse(true, IpcExitCodes.Ok, msg, Status: status);
                }
            case "mode.list":
                {
                    var modes = h.ListModes();
                    return new IpcResponse(true, IpcExitCodes.Ok, string.Join(Environment.NewLine, modes), Modes: modes);
                }
            case "mode.get":
                {
                    string mode = h.GetMode();
                    return new IpcResponse(true, IpcExitCodes.Ok, mode, Mode: mode);
                }
            case "mode.set":
                {
                    if (string.IsNullOrWhiteSpace(request.Mode))
                        return new IpcResponse(false, IpcExitCodes.InvalidArguments, "Informe o nome do modo.");
                    var (ok, message, appliedMode) = h.SetMode(request.Mode);
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Mode: appliedMode);
                }
            case "background.on":
                {
                    if (!request.Indefinite && (request.Minutes is null || request.Minutes <= 0))
                        return new IpcResponse(false, IpcExitCodes.InvalidArguments, "Informe --minutes positivo ou --indefinite.");
                    var (ok, message, state) = h.BackgroundOn(request.Minutes, request.Indefinite, request.KeepScreenOn);
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Background: state);
                }
            case "background.extend":
                {
                    if (request.Minutes is not { } minutes || minutes <= 0)
                        return new IpcResponse(false, IpcExitCodes.InvalidArguments, "Informe --minutes positivo.");
                    var (ok, message, state) = h.BackgroundExtend(minutes);
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Background: state);
                }
            case "background.off":
                {
                    var (ok, message, state) = h.BackgroundOff();
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Background: state);
                }
            case "background.status":
                {
                    var state = h.BackgroundStatus();
                    return new IpcResponse(true, IpcExitCodes.Ok, FormatBackgroundSummary(state), Background: state);
                }
            case "refresh.get":
                {
                    var info = h.GetRefresh();
                    if (info is null)
                        return new IpcResponse(false, IpcExitCodes.CommandFailed, "Não foi possível ler a taxa de atualização do monitor.");
                    return new IpcResponse(true, IpcExitCodes.Ok, $"{info.CurrentHz} Hz", Refresh: info);
                }
            case "refresh.toggle":
                {
                    var (ok, message, state) = h.ToggleRefresh();
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Refresh: state);
                }
            case "refresh.set":
                {
                    if (request.RefreshHz is not { } hz || hz <= 1)
                        return new IpcResponse(false, IpcExitCodes.InvalidArguments, "Taxa de atualização inválida.");
                    var (ok, message, state) = h.SetRefresh(hz);
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message, Refresh: state);
                }
            case "display.off":
                {
                    var (ok, message) = h.TurnOffDisplay();
                    return new IpcResponse(ok, ok ? IpcExitCodes.Ok : IpcExitCodes.CommandFailed, message);
                }
            default:
                return new IpcResponse(false, IpcExitCodes.InvalidArguments, $"Comando IPC não suportado: '{request.Command}'.");
        }
    }

    internal static string FormatBackgroundSummary(IpcBackgroundData bg)
    {
        if (!bg.Active)
            return "desligado";

        string screen = bg.KeepScreenOn ? " · tela ligada" : "";
        if (bg.AutoLease)
        {
            string proc = string.IsNullOrWhiteSpace(bg.AutoProcess) ? "automático" : $"automático ({bg.AutoProcess})";
            return $"ativo · {proc}{screen}";
        }
        if (bg.Indefinite || bg.UntilUtc is null)
            return $"ativo · indefinido{screen}";

        string rem = bg.RemainingMinutes is { } m ? $"{m} min restantes" : "ativo";
        return $"ativo ({rem}){screen}";
    }
}
