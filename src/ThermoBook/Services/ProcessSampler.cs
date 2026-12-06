using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Leitura crua de um processo num instante: tempo de CPU (100 ns), memória e bytes de leitura+escrita acumulados.</summary>
internal readonly record struct ProcRaw(int Pid, string Name, long CpuTicks, long Memory, ulong IoBytes);

/// <summary>Uso de um aplicativo (todos os processos de mesmo nome somados). Cpu em % da máquina inteira, Disk em bytes/s.</summary>
internal readonly record struct AppUsage(string Name, double Cpu, long Memory, double Disk);

/// <summary>Os maiores consumidores de cada recurso.</summary>
internal sealed record TopApps(IReadOnlyList<AppUsage> Cpu, IReadOnlyList<AppUsage> Memory, IReadOnlyList<AppUsage> Disk)
{
    public static readonly TopApps Empty = new([], [], []);
}

/// <summary>Cálculo puro dos maiores consumidores a partir de duas leituras (testável sem processos reais).</summary>
internal static class TopAppsCalc
{
    private const double MinCpu = 0.5, MinDisk = 10 * 1024; // abaixo disso é ruído

    public static TopApps Compute(IReadOnlyList<ProcRaw> prev, IReadOnlyList<ProcRaw> cur, double seconds, int cpuCount, int take = 3)
    {
        if (seconds <= 0 || cpuCount <= 0) return TopApps.Empty;
        var before = new Dictionary<int, ProcRaw>(prev.Count);
        foreach (var p in prev) before[p.Pid] = p;

        var apps = new Dictionary<string, (double cpu, long mem, double disk)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in cur)
        {
            double cpu = 0, disk = 0;
            // Só compara o mesmo processo (mesmo PID e contadores que não voltaram atrás: PID reaproveitado).
            if (before.TryGetValue(p.Pid, out var b) && p.CpuTicks >= b.CpuTicks && p.IoBytes >= b.IoBytes)
            {
                cpu = (p.CpuTicks - b.CpuTicks) / 1e7 / seconds / cpuCount * 100;
                disk = (p.IoBytes - b.IoBytes) / seconds;
            }
            apps.TryGetValue(p.Name, out var a);
            apps[p.Name] = (a.cpu + cpu, a.mem + p.Memory, a.disk + disk);
        }

        var all = apps.Select(kv => new AppUsage(kv.Key, Math.Min(kv.Value.cpu, 100), kv.Value.mem, kv.Value.disk)).ToList();
        return new TopApps(
            all.Where(a => a.Cpu >= MinCpu).OrderByDescending(a => a.Cpu).Take(take).ToList(),
            all.Where(a => a.Memory > 0).OrderByDescending(a => a.Memory).Take(take).ToList(),
            all.Where(a => a.Disk >= MinDisk).OrderByDescending(a => a.Disk).Take(take).ToList());
    }
}

/// <summary>
/// Amostra os processos em segundo plano, só enquanto alguém pede (o flyout aberto). Nunca roda na thread da interface;
/// a UI lê <see cref="Latest"/>. Sem administrador: processos protegidos são ignorados.
/// </summary>
internal sealed partial class ProcessSampler : IDisposable
{
    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private List<ProcRaw>? _prev;
    private long _prevAt;
    private volatile TopApps _latest = TopApps.Empty;
    private int _busy;

    public TopApps Latest => _latest;

    public void Start()
    {
        lock (_gate) _timer ??= new System.Threading.Timer(_ => Tick(), null, 0, 2000);
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _prev = null;
            _latest = TopApps.Empty; // dado velho não vale na próxima abertura
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return; // amostra anterior ainda rodando
        try
        {
            var cur = Read();
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_timer is null) return; // parou durante a leitura
                if (_prev is not null)
                    _latest = TopAppsCalc.Compute(_prev, cur, Stopwatch.GetElapsedTime(_prevAt, now).TotalSeconds, Environment.ProcessorCount);
                _prev = cur;
                _prevAt = now;
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); } // exceção no timer derrubaria o app
        finally { Volatile.Write(ref _busy, 0); }
    }

    private static List<ProcRaw> Read()
    {
        var list = new List<ProcRaw>(256);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4) continue; // Idle e System
                long mem = 0;
                try { mem = p.WorkingSet64; } catch { /* processo acabou de sair */ }
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                long cpu = 0; ulong io = 0;
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        if (GetProcessTimes(h, out _, out _, out long kernel, out long user)) cpu = kernel + user;
                        if (GetProcessIoCounters(h, out var c)) io = c.ReadTransferCount + c.WriteTransferCount;
                    }
                    finally { CloseHandle(h); }
                }
                list.Add(new ProcRaw(p.Id, p.ProcessName, cpu, mem, io));
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            finally { p.Dispose(); }
        }
        return list;
    }

    public void Dispose() => Stop();

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS counters);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr h);
}
