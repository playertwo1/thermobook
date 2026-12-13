using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ThermoBook.Services;

/// <summary>Uma leitura de todos os sensores.</summary>
internal sealed record Snapshot(
    double CpuUse, double CpuGHz, double CpuPerf,
    double Gpu, double Gpu3D, double GpuVideo, double GpuMem,
    double RamUsed, double RamTotal,
    double DiskActive, double DiskRead, double DiskWrite, double CFree,
    double[] Temps, double? GpuTemp = null)
{
    public double TempMax => Temps.Length > 0 ? Temps.Max() : 0;
    public double RamPercent => RamTotal > 0 ? RamUsed / RamTotal * 100 : 0;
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

    private static readonly DiskSpaceCache CDriveCache = new(TimeSpan.FromSeconds(30), ReadCDriveFreeBytes);

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly WmiSession _wmi = new();
    private volatile bool _stop;
    private volatile bool _uiVisible = true;
    private volatile Snapshot? _latest;
    private readonly NvidiaSensor _nvidia = new();

    public Snapshot? Latest => _latest;
    public string? LastError { get; private set; }

    public SensorService()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "ThermoBook sensores", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    internal static int PollIntervalMs(bool uiVisible) => uiVisible ? ActivePollIntervalMs : IdlePollIntervalMs;

    /// <summary>Informa se alguma janela (painel, pílula ou flyout) está visível para ajustar o intervalo de coleta.</summary>
    public void SetUiVisible(bool visible)
    {
        bool wasVisible = _uiVisible;
        _uiVisible = visible;
        if (visible && !wasVisible)
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    private void Loop()
    {
        while (!_stop)
        {
            try
            {
                _latest = Read(_wmi, _uiVisible) with { GpuTemp = _nvidia.Read() }; // NVML só nesta thread
                LastError = null;
            }
            catch (Exception ex)
            {
                _wmi.Reset();
                LastError = ex.Message;
            }
            if (_stop) break;
            _wake.WaitOne(PollIntervalMs(_uiVisible));
        }
    }

    public static Snapshot Read(bool uiVisible = true) => Read(new WmiSession(), uiVisible);

    private static Snapshot Read(WmiSession wmi, bool uiVisible) => ReadCore(
        uiVisible,
        readCpu: () => wmi.First(
            "SELECT PercentProcessorTime, PercentProcessorPerformance, ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'",
            o => new CpuSample(D(o["PercentProcessorTime"]), D(o["PercentProcessorPerformance"]), D(o["ProcessorFrequency"]))),
        readGpuEngines: () => wmi.Query(
            "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine",
            o => ((string)(o["Name"] ?? ""), D(o["UtilizationPercentage"]))),
        readGpuMemory: () => wmi.Query(
            "SELECT DedicatedUsage, SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory",
            o => D(o["DedicatedUsage"]) + D(o["SharedUsage"])),
        readMemory: ReadMemory,
        readDisk: () => wmi.First(
            "SELECT PercentIdleTime, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'",
            o => new DiskSample(D(o["PercentIdleTime"]), D(o["DiskReadBytesPersec"]), D(o["DiskWriteBytesPersec"]))),
        readCFree: () => CDriveCache.Get(DateTime.UtcNow),
        readThermal: () => wmi.Query(
            "SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation",
            o => D(o["HighPrecisionTemperature"])));

    /// <summary>Executa a coleta omitindo memória de GPU e disco quando nenhuma janela está visível.</summary>
    internal static Snapshot ReadCore(
        bool uiVisible,
        Func<CpuSample?> readCpu,
        Func<IEnumerable<(string Name, double Util)>> readGpuEngines,
        Func<IEnumerable<double>> readGpuMemory,
        Func<MemorySample?> readMemory,
        Func<DiskSample?> readDisk,
        Func<double> readCFree,
        Func<IEnumerable<double>> readThermal)
    {
        var cpu = readCpu();
        var engines = readGpuEngines();
        IEnumerable<double> gpuMemSamples = uiVisible ? readGpuMemory() : [];
        var memory = readMemory();
        DiskSample? disk = uiVisible ? readDisk() : null;
        double cFree = readCFree();
        var rawTemps = readThermal();

        return MapSnapshot(cpu, engines, gpuMemSamples, memory, disk, cFree, rawTemps);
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

    /// <summary>Mantém um único <see cref="ManagementScope"/> conectado na thread de coleta, reconectando só após falha.</summary>
    private sealed class WmiSession
    {
        private ManagementScope? _scope;

        private ManagementScope Connect()
        {
            if (_scope is { IsConnected: true }) return _scope;
            var scope = new ManagementScope(@"\\.\root\cimv2");
            scope.Connect();
            _scope = scope;
            return scope;
        }

        public List<T> Query<T>(string wql, Func<ManagementBaseObject, T> project)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Connect(), new ObjectQuery(wql));
                using var results = searcher.Get();
                var list = new List<T>();
                foreach (ManagementBaseObject obj in results)
                {
                    using (obj)
                    {
                        list.Add(project(obj));
                    }
                }
                return list;
            }
            catch (Exception ex) when (ex is ManagementException or COMException)
            {
                _scope = null;
                return []; // classe inexistente nesta máquina (ex.: VM sem contadores de GPU): só esse cartão fica zerado
            }
        }

        public T? First<T>(string wql, Func<ManagementBaseObject, T> project) where T : struct
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Connect(), new ObjectQuery(wql));
                using var results = searcher.Get();
                foreach (ManagementBaseObject obj in results)
                {
                    using (obj)
                    {
                        return project(obj);
                    }
                }
                return null;
            }
            catch (Exception ex) when (ex is ManagementException or COMException)
            {
                _scope = null;
                return null;
            }
        }

        public void Reset() => _scope = null;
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

    private static double D(object? v) => v is null ? 0 : Convert.ToDouble(v);

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000); // a NVML só pode ser fechada depois que a thread de leitura parar
        _nvidia.Dispose();
        _wake.Dispose();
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
