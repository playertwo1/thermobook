using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ThermoBook.Services;

/// <summary>Quais sensores extras e cadência de coleta os consumidores visíveis pedem no momento.</summary>
[Flags]
internal enum SensorDemand
{
    /// <summary>Somente os contadores básicos de WMI (CPU, motores de GPU e zonas térmicas) a cada 2 s.</summary>
    None = 0,
    /// <summary>Cadência ativa de 1 s (em vez de 2 s em repouso).</summary>
    ActiveCadence = 1 << 0,
    /// <summary>Consulta WMI de PhysicalDisk (uso, leitura e gravação de disco).</summary>
    Disk = 1 << 1,
    /// <summary>Consulta WMI de GPUAdapterMemory (memória dedicada e compartilhada de GPU).</summary>
    GpuMemory = 1 << 2,
    /// <summary>Leitura de temperatura da GPU NVIDIA via NVML (apenas na thread de fundo).</summary>
    NvidiaTemp = 1 << 3,
    /// <summary>Leitura contínua de telemetria detalhada de bateria via IOCTLs Win32.</summary>
    Battery = 1 << 4,
    /// <summary>Leitura de velocidade de rede via IP Helper API (<c>GetIfTable2</c>).</summary>
    Network = 1 << 5,
    /// <summary>Todos os sensores e cadência ativa (ex.: aba Monitor visível ou diagnóstico).</summary>
    All = ActiveCadence | Disk | GpuMemory | NvidiaTemp | Battery | Network,
}

/// <summary>Uma leitura de todos os sensores.</summary>
internal sealed record Snapshot(
    double CpuUse, double CpuGHz, double CpuPerf,
    double Gpu, double Gpu3D, double GpuVideo, double GpuMem,
    double RamUsed, double RamTotal,
    double DiskActive, double DiskRead, double DiskWrite, double CFree,
    double[] Temps, double? GpuTemp = null, BatteryTelemetry? Battery = null, NetworkTelemetry? Network = null)
{
    public double? TempMax => Temps.Length > 0 ? Temps.Max() : null;
    public double? RamPercent => RamTotal > 0 ? RamUsed / RamTotal * 100 : null;
    public bool InTurbo => CpuPerf > 101;
}

internal readonly record struct CpuSample(double PercentProcessorTime, double PercentProcessorPerformance, double ProcessorFrequency);
internal readonly record struct DiskSample(double PercentIdleTime, double DiskReadBytesPerSec, double DiskWriteBytesPerSec);
internal readonly record struct MemorySample(double TotalBytes, double AvailableBytes);

/// <summary>Cache simples para espaço livre em disco, evitando consultar o volume a cada segundo.</summary>
internal sealed class DiskSpaceCache(TimeSpan refreshInterval, Func<double> readBytes)
{
    private readonly object _lock = new();
    private DateTime _lastRead = DateTime.MinValue;
    private double _cached;

    public double Get(DateTime utcNow)
    {
        lock (_lock)
        {
            if (_lastRead == DateTime.MinValue || utcNow - _lastRead >= refreshInterval)
            {
                _cached = Math.Max(0, readBytes());
                _lastRead = utcNow;
            }
            return _cached;
        }
    }
}

/// <summary>
/// Lê os contadores de desempenho do Windows via WMI numa thread de fundo
/// (as consultas de GPU e disco levam ~1 s e travariam a interface).
/// Não precisa de administrador nem de driver.
/// </summary>
internal sealed partial class SensorService : IDisposable
{
    internal const int ActivePollIntervalMs = 1000;
    internal const int IdlePollIntervalMs = 2000;
    internal const int MinPollWaitMs = 100;
    internal const int DefaultJoinTimeoutMs = 2000;
    internal static readonly TimeSpan DefaultBatteryBackgroundCooldown = TimeSpan.FromSeconds(30);
    internal const string CimV2Namespace = @"\\.\root\cimv2";
    internal const string GpuEngineWql =
        "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine WHERE UtilizationPercentage > 0";

    private static readonly DiskSpaceCache CDriveCache = new(TimeSpan.FromSeconds(30), ReadCDriveFreeBytes);

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly WmiSessions _wmi = new();
    private readonly Func<SensorDemand, CancellationToken, Snapshot> _readSnapshot;
    private readonly int _joinTimeoutMs;
    private int _demand;
    private int _paused;
    private int _activePollIntervalMs = ActivePollIntervalMs;
    private int _networkAdaptersRequested;
    private volatile Snapshot? _latest;
    private volatile string? _lastError;
    private readonly NvidiaSensor _nvidia;
    private readonly BatterySensor _battery;
    private readonly NetworkSensor _network;
    private readonly TimeSpan _batteryBackgroundCooldown;
    private readonly Func<DateTime> _utcNow;
    private readonly AppLogger _logger;
    private readonly SensorErrorLogThrottle _errorThrottle;
    private readonly object _batteryCacheGate = new();
    private BatteryTelemetry? _cachedBattery;
    private DateTime _lastBatteryReadUtc = DateTime.MinValue;
    private long _batteryCacheGeneration;
    private int _disposed;
    private int _wakeCleanup; // 0 = ativo, 1 = posse transferida para Loop(), 2 = Loop() já encerrou

    public Snapshot? Latest => _latest;
    public string? LastError => _lastError;
    internal bool IsWakeDisposed => _wake.SafeWaitHandle.IsClosed;
    internal SensorDemand Demand => (SensorDemand)Volatile.Read(ref _demand);
    internal bool IsPaused => Volatile.Read(ref _paused) != 0;
    internal int CurrentActivePollIntervalMs => Volatile.Read(ref _activePollIntervalMs);

    /// <summary>Disparado na thread de sensores logo após <see cref="Latest"/> receber uma nova leitura.</summary>
    public event Action<Snapshot>? SnapshotUpdated;

    /// <summary>Disparado na thread de sensores com os adaptadores de rede pedidos por <see cref="RequestNetworkAdapters"/>.</summary>
    public event Action<IReadOnlyList<string>>? NetworkAdaptersListed;

    public SensorService() : this((Func<SensorDemand, CancellationToken, Snapshot>?)null, null, DefaultJoinTimeoutMs, SensorDemand.None) { }

    /// <summary>Só nos testes: injeta leitor cancelável por demanda, sensor NVIDIA e tempo limite de espera no encerramento.</summary>
    internal SensorService(
        Func<SensorDemand, CancellationToken, Snapshot>? readSnapshot,
        NvidiaSensor? nvidia = null,
        int joinTimeoutMs = DefaultJoinTimeoutMs,
        SensorDemand initialDemand = SensorDemand.None,
        Action<Snapshot>? onSnapshot = null,
        bool initialPaused = false,
        BatterySensor? battery = null,
        TimeSpan? batteryBackgroundCooldown = null,
        Func<DateTime>? utcNow = null,
        NetworkSensor? network = null,
        AppLogger? logger = null,
        TimeSpan? errorLogRepeatInterval = null,
        int initialPollIntervalMs = ActivePollIntervalMs)
    {
        _demand = (int)initialDemand;
        _paused = initialPaused ? 1 : 0;
        _activePollIntervalMs = SettingsStore.ClampSensorPollIntervalMs(initialPollIntervalMs);
        _readSnapshot = readSnapshot ?? ((demand, ct) => Read(_wmi, demand, ct));
        _nvidia = nvidia ?? new NvidiaSensor();
        _battery = battery ?? new BatterySensor();
        _network = network ?? new NetworkSensor();
        _batteryBackgroundCooldown = batteryBackgroundCooldown ?? DefaultBatteryBackgroundCooldown;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _logger = logger ?? AppLogger.Shared;
        _errorThrottle = new SensorErrorLogThrottle(_logger, errorLogRepeatInterval);
        _joinTimeoutMs = joinTimeoutMs;
        if (onSnapshot is not null) SnapshotUpdated += onSnapshot;
        _thread = new Thread(Loop) { IsBackground = true, Name = "ThermoBook sensores", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Calcula o perfil de coleta a partir dos consumidores de telemetria atualmente ativos.</summary>
    internal static SensorDemand ComputeDemand(
        bool monitorVisible,
        bool pillVisible,
        bool flyoutActive,
        bool pillShowsDisk = true,
        bool pillShowsBattery = false,
        bool gpuAlertEnabled = false,
        bool batteryAlertEnabled = false,
        bool pillShowsNetwork = false)
    {
        var demand = SensorDemand.None;
        if (monitorVisible || pillVisible || flyoutActive)
            demand |= SensorDemand.ActiveCadence;
        if (monitorVisible || flyoutActive || (pillVisible && pillShowsDisk))
            demand |= SensorDemand.Disk;
        if (monitorVisible)
            demand |= SensorDemand.GpuMemory | SensorDemand.NvidiaTemp | SensorDemand.Battery | SensorDemand.Network;
        if (flyoutActive)
            demand |= SensorDemand.NvidiaTemp | SensorDemand.Battery | SensorDemand.Network;
        if (pillVisible && pillShowsBattery)
            demand |= SensorDemand.Battery;
        if (pillVisible && pillShowsNetwork)
            demand |= SensorDemand.Network;
        if (gpuAlertEnabled)
            demand |= SensorDemand.NvidiaTemp;
        if (batteryAlertEnabled)
            demand |= SensorDemand.Battery;
        return demand;
    }

    /// <summary>Indica se a transição adiciona algum sensor novo ou troca de repouso para cadência ativa.</summary>
    internal static bool ShouldWake(SensorDemand previous, SensorDemand next) => (next & ~previous) != SensorDemand.None;

    internal static int PollIntervalMs(SensorDemand demand, int activeIntervalMs = ActivePollIntervalMs)
    {
        int active = SettingsStore.ClampSensorPollIntervalMs(activeIntervalMs);
        return demand.HasFlag(SensorDemand.ActiveCadence) ? active : Math.Max(IdlePollIntervalMs, active);
    }

    internal static int PollIntervalMs(bool uiVisible, int activeIntervalMs = ActivePollIntervalMs) =>
        PollIntervalMs(uiVisible ? SensorDemand.ActiveCadence : SensorDemand.None, activeIntervalMs);

    internal static int RemainingWaitMs(SensorDemand demand, long elapsedMs, int activeIntervalMs = ActivePollIntervalMs)
    {
        int interval = PollIntervalMs(demand, activeIntervalMs);
        long remaining = interval - Math.Max(0L, elapsedMs);
        return (int)Math.Max(MinPollWaitMs, remaining);
    }

    /// <summary>Atualiza o intervalo ativo de leitura dos sensores (200 a 30000 ms) e acorda o loop imediatamente quando o intervalo encurta.</summary>
    public void SetPollIntervalMs(int intervalMs)
    {
        int clamped = SettingsStore.ClampSensorPollIntervalMs(intervalMs);
        int previous = Interlocked.Exchange(ref _activePollIntervalMs, clamped);
        if (clamped < previous && Volatile.Read(ref _paused) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Atualiza os sensores e a cadência exigidos pelos consumidores visíveis, acordando a coleta quando há nova demanda.</summary>
    public void SetDemand(SensorDemand demand)
    {
        var previous = (SensorDemand)Interlocked.Exchange(ref _demand, (int)demand);
        if (ShouldWake(previous, demand) && Volatile.Read(ref _paused) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Pausa ou retoma o loop de coleta sem encerrar a thread de sensores.</summary>
    public void SetPaused(bool paused)
    {
        int next = paused ? 1 : 0;
        int previous = Interlocked.Exchange(ref _paused, next);
        if (previous != next && !paused && Volatile.Read(ref _disposed) == 0)
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Acorda a thread de coleta imediatamente para produzir uma nova leitura quando não está pausada.</summary>
    public void Wake()
    {
        if (Volatile.Read(ref _paused) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Limpa o cache de dispositivos e o intervalo de espera da bateria, forçando nova leitura imediata.</summary>
    public void InvalidateBatteryCache()
    {
        _battery.InvalidateDeviceCache();
        lock (_batteryCacheGate)
        {
            _batteryCacheGeneration++;
            _lastBatteryReadUtc = DateTime.MinValue;
        }
        Wake();
    }

    /// <summary>Define o adaptador de rede monitorado (<c>null</c> = Automático) e acorda a coleta se a rede estiver em demanda.</summary>
    public void SetNetworkAdapter(string? adapterName)
    {
        _network.SetPreferredAdapter(adapterName);
        if (Demand.HasFlag(SensorDemand.Network))
            Wake();
    }

    /// <summary>Pede a lista de adaptadores físicos para as Configurações. A leitura (~10 ms) roda na thread de sensores.</summary>
    public void RequestNetworkAdapters()
    {
        Interlocked.Exchange(ref _networkAdaptersRequested, 1);
        Wake();
    }

    private void PublishNetworkAdaptersIfRequested()
    {
        if (Interlocked.Exchange(ref _networkAdaptersRequested, 0) == 0) return;
        try
        {
            NetworkAdaptersListed?.Invoke(_network.ListAdapters());
        }
        catch (Exception ex)
        {
            _logger.Error("SensorService", "Falha ao listar adaptadores de rede.", ex);
        }
    }

    private BatteryTelemetry ReadBatteryWithCooldown(SensorDemand demand)
    {
        var nowUtc = _utcNow();
        long generation;
        lock (_batteryCacheGate)
        {
            generation = _batteryCacheGeneration;
            if (!demand.HasFlag(SensorDemand.Battery)
                && _cachedBattery is not null
                && _lastBatteryReadUtc != DateTime.MinValue
                && nowUtc - _lastBatteryReadUtc < _batteryBackgroundCooldown)
            {
                return _cachedBattery;
            }
        }

        var reading = _battery.Read();
        lock (_batteryCacheGate)
        {
            if (_batteryCacheGeneration == generation)
            {
                _cachedBattery = reading;
                _lastBatteryReadUtc = nowUtc;
            }
        }
        return reading;
    }

    private void Loop()
    {
        var token = _cts.Token;
        var waitHandles = new WaitHandle[] { token.WaitHandle, _wake };
        var sw = new Stopwatch();
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (Volatile.Read(ref _paused) != 0)
                {
                    try
                    {
                        if (WaitHandle.WaitAny(waitHandles) == 0)
                            break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    continue;
                }

                sw.Restart();
                PublishNetworkAdaptersIfRequested();
                Snapshot? published = null;
                try
                {
                    var demand = (SensorDemand)Volatile.Read(ref _demand);
                    var snapshot = _readSnapshot(demand, token);
                    if (token.IsCancellationRequested) break;
                    if (Volatile.Read(ref _paused) != 0) continue;
                    double? gpuTemp = demand.HasFlag(SensorDemand.NvidiaTemp) ? _nvidia.Read() : null; // NVML só nesta thread e só sob demanda
                    var battery = snapshot.Battery ?? ReadBatteryWithCooldown(demand);
                    var network = snapshot.Network ?? (demand.HasFlag(SensorDemand.Network) ? _network.Read() : null);
                    published = snapshot with { GpuTemp = gpuTemp, Battery = battery, Network = network };
                    _latest = published;
                    string? activeError = _wmi.ActiveError(demand);
                    _lastError = activeError;
                    _errorThrottle.Report(activeError, _utcNow());
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _wmi.ResetAll();
                    string formatted = FormatLoopError(ex);
                    _lastError = formatted;
                    _errorThrottle.Report(formatted, _utcNow(), ex);
                }
                if (token.IsCancellationRequested) break;
                if (published is not null)
                {
                    try
                    {
                        SnapshotUpdated?.Invoke(published);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(ex);
                        _logger.Error("SensorService", "Falha ao notificar atualização de sensores.", ex);
                    }
                }
                if (token.IsCancellationRequested) break;
                if (Volatile.Read(ref _paused) != 0) continue;
                try
                {
                    var waitDemand = (SensorDemand)Volatile.Read(ref _demand);
                    int activeIntervalMs = Volatile.Read(ref _activePollIntervalMs);
                    if (WaitHandle.WaitAny(waitHandles, RemainingWaitMs(waitDemand, sw.ElapsedMilliseconds, activeIntervalMs)) == 0)
                        break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }
        finally
        {
            _nvidia.Dispose(); // a NVML é sempre fechada pela mesma thread que a lê
            // Se Dispose() expirou no Join e transferiu a posse (1), descartamos _wake e _cts aqui.
            if (Interlocked.CompareExchange(ref _wakeCleanup, 2, 0) == 1)
            {
                _wake.Dispose();
                _cts.Dispose();
            }
        }
    }

    public static Snapshot Read(SensorDemand demand = SensorDemand.All) =>
        Read(new WmiSessions(), demand, CancellationToken.None) with
        {
            Battery = new BatterySensor().Read(),
            Network = demand.HasFlag(SensorDemand.Network) ? new NetworkSensor().Read() : null,
        };

    private static Snapshot Read(WmiSessions wmi, SensorDemand demand, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadCore(
            demand,
            readCpu: () => wmi.Cpu.First(
                "SELECT PercentProcessorTime, PercentProcessorPerformance, ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'",
                o => new CpuSample(D(o["PercentProcessorTime"]), D(o["PercentProcessorPerformance"]), D(o["ProcessorFrequency"]))),
            readGpuEngines: () => wmi.GpuEngines.Query(
                GpuEngineWql,
                o => ((string)(o["Name"] ?? ""), D(o["UtilizationPercentage"]))),
            readGpuMemory: () => wmi.GpuMemory.Query(
                "SELECT DedicatedUsage, SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory",
                o => D(o["DedicatedUsage"]) + D(o["SharedUsage"])),
            readMemory: ReadMemory,
            readDisk: () => wmi.Disk.First(
                "SELECT PercentIdleTime, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'",
                o => new DiskSample(D(o["PercentIdleTime"]), D(o["DiskReadBytesPersec"]), D(o["DiskWriteBytesPersec"]))),
            readCFree: () => CDriveCache.Get(DateTime.UtcNow),
            // HighPrecisionTemperature vem em décimos de Kelvin.
            readThermal: () => wmi.Thermal.Query(
                "SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation",
                o => D(o["HighPrecisionTemperature"])),
            cancellationToken: cancellationToken);
    }

    /// <summary>Executa a coleta em paralelo, pulando memória de GPU e/ou disco conforme a demanda ativa.</summary>
    internal static Snapshot ReadCore(
        SensorDemand demand,
        Func<CpuSample?> readCpu,
        Func<IEnumerable<(string Name, double Util)>> readGpuEngines,
        Func<IEnumerable<double>> readGpuMemory,
        Func<MemorySample?> readMemory,
        Func<DiskSample?> readDisk,
        Func<double> readCFree,
        Func<IEnumerable<double>> readThermal,
        Action? onTaskScheduled = null,
        CancellationToken cancellationToken = default)
    {
        bool needGpuMemory = demand.HasFlag(SensorDemand.GpuMemory);
        bool needDisk = demand.HasFlag(SensorDemand.Disk);

        var snapshot = ReadParallel(
            readCpu,
            () => readGpuEngines().ToList(),
            needGpuMemory ? () => readGpuMemory().ToList() : null,
            needDisk ? readDisk : null,
            () => readThermal().ToList(),
            readMemory,
            readCFree,
            onTaskScheduled,
            cancellationToken);

        if (needGpuMemory && needDisk)
            return snapshot;

        return snapshot with
        {
            GpuMem = needGpuMemory ? snapshot.GpuMem : double.NaN,
            DiskActive = needDisk ? snapshot.DiskActive : double.NaN,
            DiskRead = needDisk ? snapshot.DiskRead : double.NaN,
            DiskWrite = needDisk ? snapshot.DiskWrite : double.NaN,
        };
    }

    internal static Snapshot ReadParallel(
        Func<CpuSample?> readCpu,
        Func<List<(string Name, double Util)>> readGpuEngines,
        Func<List<double>>? readGpuMemory,
        Func<DiskSample?>? readDisk,
        Func<List<double>> readThermal,
        Func<MemorySample?> readMemory,
        Func<double> readCFree,
        Action? onTaskScheduled = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var cpuTask = Schedule(readCpu, onTaskScheduled, cancellationToken);
        var enginesTask = Schedule(readGpuEngines, onTaskScheduled, cancellationToken);
        var gpuMemTask = readGpuMemory is not null
            ? Schedule(readGpuMemory, onTaskScheduled, cancellationToken)
            : Task.FromResult<List<double>>([]);
        var diskTask = readDisk is not null
            ? Schedule(readDisk, onTaskScheduled, cancellationToken)
            : Task.FromResult<DiskSample?>(null);
        var tempsTask = Schedule(readThermal, onTaskScheduled, cancellationToken);

        var memory = readMemory();
        double cFree = readCFree();

        var all = Task.WhenAll(cpuTask, enginesTask, gpuMemTask, diskTask, tempsTask);
        try
        {
            all.WaitAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            _ = all.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            throw;
        }

        return MapSnapshot(
            cpuTask.Result,
            enginesTask.Result,
            gpuMemTask.Result,
            memory,
            diskTask.Result,
            cFree,
            tempsTask.Result);
    }

    private static Task<T> Schedule<T>(Func<T> work, Action? onTaskScheduled, CancellationToken cancellationToken)
    {
        onTaskScheduled?.Invoke();
        return Task.Run(work, cancellationToken);
    }

    /// <summary>Converte leituras brutas em <see cref="Snapshot"/>; consultas vazias degradam para zero sem lançar exceção.</summary>
    internal static Snapshot MapSnapshot(
        CpuSample? cpu,
        IEnumerable<(string Name, double Util)> gpuEngines,
        IEnumerable<double> gpuMemorySamples,
        MemorySample? memory,
        DiskSample? disk,
        double cFreeBytes,
        IEnumerable<double> rawThermalTenthsKelvin,
        double? gpuTemp = null)
    {
        double perf = cpu?.PercentProcessorPerformance ?? 0;
        var gpu = GpuAggregator.Aggregate(gpuEngines);
        double gpuMem = gpuMemorySamples.DefaultIfEmpty(0).Max();

        double ramTotal = memory is { } m ? Math.Max(0, m.TotalBytes) : 0;
        double ramUsed = memory is { } mem ? Math.Clamp(ramTotal - Math.Max(0, mem.AvailableBytes), 0, ramTotal) : 0;

        double diskActive = disk is { } d ? Math.Clamp(100 - d.PercentIdleTime, 0, 100) : 0;
        double diskRead = disk is { } dr ? Math.Max(0, dr.DiskReadBytesPerSec) : 0;
        double diskWrite = disk is { } dw ? Math.Max(0, dw.DiskWriteBytesPerSec) : 0;

        var temps = rawThermalTenthsKelvin
            .Select(raw => Math.Round((raw - 2732) / 10.0))
            .Where(t => t > 0 && t < 150)
            .ToArray();

        return new Snapshot(
            CpuUse: cpu is { } c ? Math.Clamp(c.PercentProcessorTime, 0, 100) : 0,
            CpuGHz: cpu is { } cf ? Math.Max(0, cf.ProcessorFrequency) * Math.Max(0, perf) / 100_000.0 : 0,
            CpuPerf: perf,
            Gpu: gpu.All, Gpu3D: gpu.ThreeD, GpuVideo: gpu.Video, GpuMem: Math.Max(0, gpuMem),
            RamUsed: ramUsed, RamTotal: ramTotal,
            DiskActive: diskActive,
            DiskRead: diskRead,
            DiskWrite: diskWrite,
            CFree: Math.Max(0, cFreeBytes),
            Temps: temps,
            GpuTemp: gpuTemp);
    }

    internal static System.Management.EnumerationOptions CreateFastEnumerationOptions() => new()
    {
        Rewindable = false,
        ReturnImmediately = true,
    };

    /// <summary>Indica se um erro WMI é transitório e justifica descartar o <see cref="ManagementScope"/> para reconectar.</summary>
    internal static bool ShouldResetScope(ManagementStatus status) => status is not (
        ManagementStatus.InvalidClass or
        ManagementStatus.NotFound or
        ManagementStatus.InvalidQuery or
        ManagementStatus.NotSupported);

    /// <summary>Transforma erros de coleta em mensagem curta em português, sem pilha técnica nem código COM bruto.</summary>
    internal static string FormatLoopError(Exception ex) => ex switch
    {
        ManagementException mex => FormatWmiStatusError("sensores", mex.ErrorCode),
        COMException => "Falha de comunicação WMI ao ler sensores.",
        _ => FirstLine(ex.Message) is { Length: > 0 } msg ? msg : "Falha ao ler sensores.",
    };

    internal static string FormatWmiStatusError(string sensorName, ManagementStatus status) => status switch
    {
        ManagementStatus.AccessDenied => $"Sem permissão para ler {sensorName} via WMI.",
        ManagementStatus.Timedout => $"Tempo esgotado ao ler {sensorName} via WMI.",
        ManagementStatus.ServerTooBusy => $"Serviço WMI ocupado ao ler {sensorName}.",
        ManagementStatus.TransportFailure or ManagementStatus.ProviderFailure or ManagementStatus.Failed =>
            $"Falha de comunicação WMI ao ler {sensorName}.",
        _ => $"Falha ao ler {sensorName} via WMI ({status}).",
    };

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        int nl = text.IndexOfAny(['\r', '\n']);
        return (nl >= 0 ? text[..nl] : text).Trim();
    }

    /// <summary>Cinco sessões WMI isoladas (uma por consulta paralela) para evitar compartilhamento de <see cref="ManagementScope"/> entre threads.</summary>
    internal sealed class WmiSessions
    {
        public WmiSession Cpu { get; } = new("CPU");
        public WmiSession GpuEngines { get; } = new("GPU");
        public WmiSession GpuMemory { get; } = new("memória da GPU");
        public WmiSession Disk { get; } = new("disco");
        public WmiSession Thermal { get; } = new("temperatura");

        public string? ActiveError(SensorDemand demand)
        {
            List<WmiSession> active = [Thermal, Cpu, GpuEngines];
            if (demand.HasFlag(SensorDemand.GpuMemory)) active.Add(GpuMemory);
            if (demand.HasFlag(SensorDemand.Disk)) active.Add(Disk);

            List<string>? errors = null;
            foreach (var session in active)
            {
                if (session.LastError is not { Length: > 0 } err) continue;
                errors ??= [];
                if (!errors.Contains(err)) errors.Add(err);
            }
            return errors is null ? null : string.Join(" ", errors);
        }

        public void ResetAll()
        {
            Cpu.Reset();
            GpuEngines.Reset();
            GpuMemory.Reset();
            Disk.Reset();
            Thermal.Reset();
        }
    }

    /// <summary>Mantém um <see cref="ManagementScope"/> dedicado a uma consulta, reconectando apenas em falhas transitórias.</summary>
    internal sealed class WmiSession(string sensorName = "sensores")
    {
        private readonly object _gate = new();
        private ManagementScope? _scope;
        private volatile bool _disabled;
        private volatile string? _lastError;

        public string SensorName { get; } = sensorName;
        public bool IsDisabled => _disabled;
        public string? LastError => _lastError;

        public ManagementScope Connect()
        {
            lock (_gate)
            {
                if (_scope is { IsConnected: true }) return _scope;
                var scope = new ManagementScope(CimV2Namespace);
                scope.Connect();
                _scope = scope;
                return scope;
            }
        }

        public List<T> Query<T>(string wql, Func<ManagementBaseObject, T> project)
        {
            List<T>? list = null;
            if (!Execute(wql, obj =>
            {
                (list ??= []).Add(project(obj));
                return true;
            }))
            {
                return [];
            }

            return list ?? [];
        }

        public T? First<T>(string wql, Func<ManagementBaseObject, T> project) where T : struct
        {
            T? result = null;
            if (!Execute(wql, obj =>
            {
                result = project(obj);
                return false;
            }))
            {
                return null;
            }

            return result;
        }

        private bool Execute(string wql, Func<ManagementBaseObject, bool> onRow)
        {
            if (_disabled) return false;
            try
            {
                using var searcher = new ManagementObjectSearcher(Connect(), new ObjectQuery(wql), CreateFastEnumerationOptions());
                using var results = searcher.Get();
                foreach (ManagementBaseObject obj in results)
                {
                    using (obj)
                    {
                        if (!onRow(obj)) break;
                    }
                }
                ClearError();
                return true;
            }
            catch (ManagementException ex)
            {
                HandleManagementException(ex);
                return false; // classe inexistente nesta máquina (ex.: VM sem contadores de GPU): só esse cartão fica sem leitura
            }
            catch (COMException)
            {
                RecordComError();
                return false;
            }
        }

        private void HandleManagementException(ManagementException ex) => RecordManagementError(ex.ErrorCode);

        internal void RecordManagementError(ManagementStatus status)
        {
            if (status == ManagementStatus.InvalidClass)
            {
                _disabled = true;
                _lastError = null;
            }
            else
            {
                if (ShouldResetScope(status))
                    Reset();
                _lastError = FormatWmiStatusError(SensorName, status);
            }
        }

        internal void RecordComError()
        {
            Reset();
            _lastError = $"Falha de comunicação WMI ao ler {SensorName}.";
        }

        internal void ClearError() => _lastError = null;

        public void Reset()
        {
            lock (_gate) _scope = null;
        }
    }

    private static MemorySample? ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status)
            ? new MemorySample(status.TotalPhys, status.AvailPhys)
            : null;
    }

    private static double ReadCDriveFreeBytes()
    {
        try
        {
            var drive = new DriveInfo("C");
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DriveNotFoundException or ArgumentException)
        {
            return 0;
        }
    }

    private static double D(object? v) => v is null ? 0 : Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        if (_thread.Join(_joinTimeoutMs))
        {
            // Thread já encerrou (e descartou _nvidia no finally): descartamos _wake e _cts aqui.
            _wake.Dispose();
            _cts.Dispose();
        }
        else if (Interlocked.CompareExchange(ref _wakeCleanup, 1, 0) == 2)
        {
            // Join expirou, mas Loop() já passou pelo finally: descartamos _wake e _cts agora.
            _wake.Dispose();
            _cts.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

/// <summary>Uso da GPU como no Gerenciador de Tarefas: soma por motor, máximo por tipo.</summary>
internal static partial class GpuAggregator
{
    public readonly record struct GpuUsage(double All, double ThreeD, double Video);

    private static readonly string[] VideoTypes = ["VideoDecode", "VideoEncode", "VideoProcessing", "Video Codec"];

    [GeneratedRegex(@"(luid_.+_eng_\d+)_engtype_(.*)$")]
    private static partial Regex EngineName();

    public static GpuUsage Aggregate(IEnumerable<(string Name, double Util)> instances)
    {
        var perEngine = new Dictionary<string, (string Type, double Sum)>();
        foreach (var (name, util) in instances)
        {
            var m = EngineName().Match(name);
            if (!m.Success) continue;
            var key = m.Groups[1].Value;
            var prev = perEngine.GetValueOrDefault(key, (m.Groups[2].Value, 0));
            perEngine[key] = (prev.Item1, prev.Item2 + util);
        }

        double MaxOf(Func<string, bool> typeFilter) =>
            Math.Min(100, perEngine.Values.Where(e => typeFilter(e.Type)).Select(e => e.Sum).DefaultIfEmpty(0).Max());

        return new GpuUsage(
            All: MaxOf(_ => true),
            ThreeD: MaxOf(t => t == "3D"),
            Video: MaxOf(t => VideoTypes.Contains(t)));
    }
}
