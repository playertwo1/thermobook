using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class GpuAggregatorTests
{
    private const string Luid = "luid_0x00000000_0x00012ADC_phys_0";

    [Fact]
    public void Sums_processes_on_the_same_engine_and_takes_max_per_type()
    {
        var usage = GpuAggregator.Aggregate(
        [
            ($"pid_100_{Luid}_eng_0_engtype_3D", 10),
            ($"pid_200_{Luid}_eng_0_engtype_3D", 15),   // mesmo motor: soma 25
            ($"pid_300_{Luid}_eng_1_engtype_3D", 20),   // outro motor 3D: 20
            ($"pid_400_{Luid}_eng_2_engtype_VideoDecode", 60),
            ($"pid_400_{Luid}_eng_3_engtype_VideoProcessing", 30),
        ]);

        Assert.Equal(25, usage.ThreeD);
        Assert.Equal(60, usage.Video);
        Assert.Equal(60, usage.All);
    }

    [Fact]
    public void Caps_at_100_and_ignores_unknown_names()
    {
        var usage = GpuAggregator.Aggregate(
        [
            ($"pid_1_{Luid}_eng_0_engtype_3D", 80),
            ($"pid_2_{Luid}_eng_0_engtype_3D", 70),
            ("_Total", 999),
        ]);

        Assert.Equal(100, usage.All);
        Assert.Equal(0, usage.Video);
    }

    [Fact]
    public void Empty_input_is_zero()
    {
        Assert.Equal(new GpuAggregator.GpuUsage(0, 0, 0), GpuAggregator.Aggregate([]));
    }
}

public partial class SensorServiceTests
{
    [Fact]
    public void Reads_real_counters_from_this_machine()
    {
        var s = SensorService.Read();
        Assert.True(s.RamTotal > 0);
        Assert.InRange(s.RamUsed, 0, s.RamTotal);
        Assert.InRange(s.CpuUse, 0, 100);
        Assert.InRange(s.DiskActive, 0, 100);
    }

    [Fact]
    public void MapSnapshot_degrada_para_zero_quando_consultas_WMI_vem_vazias()
    {
        var s = SensorService.MapSnapshot(
            cpu: null,
            gpuEngines: [],
            gpuMemorySamples: [],
            memory: null,
            disk: null,
            cFreeBytes: 0,
            rawThermalTenthsKelvin: []);

        Assert.Equal(0, s.CpuUse);
        Assert.Equal(0, s.CpuGHz);
        Assert.Equal(0, s.CpuPerf);
        Assert.Equal(0, s.Gpu);
        Assert.Equal(0, s.Gpu3D);
        Assert.Equal(0, s.GpuVideo);
        Assert.Equal(0, s.GpuMem);
        Assert.Equal(0, s.RamUsed);
        Assert.Equal(0, s.RamTotal);
        Assert.Null(s.RamPercent);
        Assert.Equal(0, s.DiskActive);
        Assert.Equal(0, s.DiskRead);
        Assert.Equal(0, s.DiskWrite);
        Assert.Equal(0, s.CFree);
        Assert.Empty(s.Temps);
        Assert.Null(s.TempMax);
        Assert.Null(s.GpuTemp);
    }

    [Fact]
    public void MapSnapshot_converte_leituras_validas_corretamente()
    {
        var s = SensorService.MapSnapshot(
            cpu: new CpuSample(110, 125, 2400),
            gpuEngines: [("pid_1_luid_0x0_eng_0_engtype_3D", 35)],
            gpuMemorySamples: [512e6, 1.5e9],
            memory: new MemorySample(32e9, 12e9),
            disk: new DiskSample(82, 5e6, 3e6),
            cFreeBytes: 250e9,
            rawThermalTenthsKelvin: [3282, 2500, 5000], // 55 °C válido; -23 °C e 227 °C descartados
            gpuTemp: 61);

        Assert.Equal(100, s.CpuUse); // clamped
        Assert.Equal(3.0, s.CpuGHz, 3);
        Assert.Equal(125, s.CpuPerf);
        Assert.True(s.InTurbo);
        Assert.Equal(35, s.Gpu);
        Assert.Equal(35, s.Gpu3D);
        Assert.Equal(1.5e9, s.GpuMem);
        Assert.Equal(20e9, s.RamUsed);
        Assert.Equal(32e9, s.RamTotal);
        Assert.Equal(18, s.DiskActive);
        Assert.Equal(5e6, s.DiskRead);
        Assert.Equal(3e6, s.DiskWrite);
        Assert.Equal(250e9, s.CFree);
        Assert.Equal([55.0], s.Temps);
        Assert.Equal(61, s.GpuTemp);
    }

    [Fact]
    public void Intervalo_de_coleta_alinha_com_1s_visivel_e_desacelera_na_bandeja()
    {
        Assert.Equal(1000, SensorService.PollIntervalMs(uiVisible: true));
        Assert.True(SensorService.PollIntervalMs(uiVisible: false) > 1000);
    }

    [Fact]
    public void DiskSpaceCache_reaproveita_leitura_dentro_do_intervalo()
    {
        int reads = 0;
        var cache = new DiskSpaceCache(TimeSpan.FromSeconds(30), () => ++reads * 100.0);
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(100.0, cache.Get(t0));
        Assert.Equal(100.0, cache.Get(t0.AddSeconds(15)));
        Assert.Equal(1, reads);
        Assert.Equal(200.0, cache.Get(t0.AddSeconds(30)));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void GpuAggregator_mantem_mesmo_resultado_quando_instancias_com_utilizacao_zero_sao_omitidas()
    {
        const string luid = "luid_0x00000000_0x00012ADC_phys_0";
        (string Name, double Util)[] allInstances =
        [
            ($"pid_100_{luid}_eng_0_engtype_3D", 0),
            ($"pid_101_{luid}_eng_0_engtype_3D", 12),
            ($"pid_102_{luid}_eng_0_engtype_3D", 18),
            ($"pid_200_{luid}_eng_1_engtype_3D", 0),
            ($"pid_300_{luid}_eng_2_engtype_VideoDecode", 0),
            ($"pid_301_{luid}_eng_2_engtype_VideoDecode", 45),
            ($"pid_400_{luid}_eng_3_engtype_Copy", 0),
        ];

        var withZeros = GpuAggregator.Aggregate(allInstances);
        var onlyActive = GpuAggregator.Aggregate(allInstances.Where(i => i.Util > 0));

        Assert.Equal(withZeros, onlyActive);

        // Todas zeradas também produzem (0, 0, 0) com ou sem filtro.
        (string Name, double Util)[] allIdle =
        [
            ($"pid_100_{luid}_eng_0_engtype_3D", 0),
            ($"pid_300_{luid}_eng_2_engtype_VideoDecode", 0),
        ];
        Assert.Equal(GpuAggregator.Aggregate(allIdle), GpuAggregator.Aggregate(allIdle.Where(i => i.Util > 0)));
    }

    [Fact]
    public void ReadParallel_executa_consultas_em_paralelo_e_preserva_campos_do_Snapshot()
    {
        int started = 0;
        using var twoRunning = new ManualResetEventSlim(false);
        void SyncParallel()
        {
            if (Interlocked.Increment(ref started) >= 2)
                twoRunning.Set();
            Assert.True(twoRunning.Wait(TimeSpan.FromSeconds(10)), "As consultas WMI não executaram em paralelo.");
        }

        var cpu = new CpuSample(42, 115, 2400);
        List<(string Name, double Util)> engines =
        [
            ("pid_10_luid_0x0_eng_0_engtype_3D", 28),
            ("pid_20_luid_0x0_eng_1_engtype_VideoDecode", 54),
        ];
        List<double> gpuMem = [256e6, 1.2e9];
        var memory = new MemorySample(16e9, 6e9);
        var disk = new DiskSample(75, 4e6, 2e6);
        const double cFree = 180e9;
        List<double> rawTemps = [3332, 3382]; // 60 °C e 65 °C

        var actual = SensorService.ReadParallel(
            readCpu: () => { SyncParallel(); return cpu; },
            readGpuEngines: () => { SyncParallel(); return engines; },
            readGpuMemory: () => { SyncParallel(); return gpuMem; },
            readDisk: () => { SyncParallel(); return disk; },
            readThermal: () => { SyncParallel(); return rawTemps; },
            readMemory: () => memory,
            readCFree: () => cFree);

        var expected = SensorService.MapSnapshot(cpu, engines, gpuMem, memory, disk, cFree, rawTemps);

        Assert.Equal(5, started);
        Assert.Equal(expected.CpuUse, actual.CpuUse);
        Assert.Equal(expected.CpuGHz, actual.CpuGHz);
        Assert.Equal(expected.CpuPerf, actual.CpuPerf);
        Assert.Equal(expected.Gpu, actual.Gpu);
        Assert.Equal(expected.Gpu3D, actual.Gpu3D);
        Assert.Equal(expected.GpuVideo, actual.GpuVideo);
        Assert.Equal(expected.GpuMem, actual.GpuMem);
        Assert.Equal(expected.RamUsed, actual.RamUsed);
        Assert.Equal(expected.RamTotal, actual.RamTotal);
        Assert.Equal(expected.DiskActive, actual.DiskActive);
        Assert.Equal(expected.DiskRead, actual.DiskRead);
        Assert.Equal(expected.DiskWrite, actual.DiskWrite);
        Assert.Equal(expected.CFree, actual.CFree);
        Assert.Equal(expected.Temps, actual.Temps);
        Assert.Equal(expected.GpuTemp, actual.GpuTemp);
    }

    [Fact]
    public void ReadParallel_isola_consulta_vazia_sem_afetar_demais_campos()
    {
        var actual = SensorService.ReadParallel(
            readCpu: () => new CpuSample(30, 100, 2000),
            readGpuEngines: () => [],
            readGpuMemory: () => [],
            readDisk: () => new DiskSample(90, 1e6, 5e5),
            readThermal: () => [],
            readMemory: () => new MemorySample(16e9, 8e9),
            readCFree: () => 100e9);

        Assert.Equal(30, actual.CpuUse);
        Assert.Equal(0, actual.Gpu);
        Assert.Equal(0, actual.GpuMem);
        Assert.Equal(10, actual.DiskActive);
        Assert.Empty(actual.Temps);
        Assert.Equal(8e9, actual.RamUsed);
    }

    [Theory]
    [InlineData(true, 0, 1000)]
    [InlineData(true, 350, 650)]
    [InlineData(true, 950, 100)]
    [InlineData(true, 2500, 100)]
    [InlineData(false, 400, 1600)]
    [InlineData(false, 3000, 100)]
    [InlineData(true, -50, 1000)]
    public void RemainingWaitMs_compensa_duracao_da_leitura_com_piso_de_100ms(bool activeCadence, long elapsedMs, int expectedWaitMs)
    {
        var demand = activeCadence ? SensorDemand.ActiveCadence : SensorDemand.None;
        Assert.Equal(expectedWaitMs, SensorService.RemainingWaitMs(demand, elapsedMs));
    }

    [Fact]
    public void Opcoes_WMI_e_filtro_GPU_estao_configurados_para_leitura_rapida()
    {
        var opts = SensorService.CreateFastEnumerationOptions();
        Assert.False(opts.Rewindable);
        Assert.True(opts.ReturnImmediately);
        Assert.Contains("WHERE UtilizationPercentage > 0", SensorService.GpuEngineWql);
    }

    [Fact]
    public void ReadCore_pula_memoria_GPU_e_disco_quando_UI_esta_oculta()
    {
        int cpuCalls = 0, gpuEngineCalls = 0, gpuMemCalls = 0, diskCalls = 0, thermalCalls = 0;

        var hidden = SensorService.ReadCore(
            demand: SensorDemand.None,
            readCpu: () => { cpuCalls++; return new CpuSample(30, 100, 2400); },
            readGpuEngines: () => { gpuEngineCalls++; return [("pid_1_luid_0x0_eng_0_engtype_3D", 12)]; },
            readGpuMemory: () => { gpuMemCalls++; return [2e9]; },
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => { diskCalls++; return new DiskSample(80, 1e6, 2e6); },
            readCFree: () => 100e9,
            readThermal: () => { thermalCalls++; return [3282]; });

        Assert.Equal(1, cpuCalls);
        Assert.Equal(1, gpuEngineCalls);
        Assert.Equal(0, gpuMemCalls);
        Assert.Equal(0, diskCalls);
        Assert.Equal(1, thermalCalls);
        Assert.True(double.IsNaN(hidden.GpuMem));
        Assert.True(double.IsNaN(hidden.DiskActive));
        Assert.True(double.IsNaN(hidden.DiskRead));
        Assert.True(double.IsNaN(hidden.DiskWrite));
        Assert.Equal(30, hidden.CpuUse);
        Assert.Equal(12, hidden.Gpu);
        Assert.Equal([55.0], hidden.Temps);

        // Consumidores da UI tratam o snapshot oculto como indisponível (sem 0% nem NaN).
        var pill = PillState.From(hidden);
        Assert.Null(pill.Disk);
        var flyoutLines = FlyoutText.Lines(hidden, null, false);
        Assert.Contains(flyoutLines, l => l.Text == "Disco: –");
        Assert.DoesNotContain("NaN", string.Join("\n", flyoutLines.Select(l => l.Text)));

        var visible = SensorService.ReadCore(
            demand: SensorDemand.All,
            readCpu: () => { cpuCalls++; return new CpuSample(30, 100, 2400); },
            readGpuEngines: () => { gpuEngineCalls++; return [("pid_1_luid_0x0_eng_0_engtype_3D", 12)]; },
            readGpuMemory: () => { gpuMemCalls++; return [2e9]; },
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => { diskCalls++; return new DiskSample(80, 1e6, 2e6); },
            readCFree: () => 100e9,
            readThermal: () => { thermalCalls++; return [3282]; });

        Assert.Equal(2, cpuCalls);
        Assert.Equal(2, gpuEngineCalls);
        Assert.Equal(1, gpuMemCalls);
        Assert.Equal(1, diskCalls);
        Assert.Equal(2, thermalCalls);
        Assert.Equal(2e9, visible.GpuMem);
        Assert.Equal(20, visible.DiskActive);
        Assert.Equal(1e6, visible.DiskRead);
        Assert.Equal(2e6, visible.DiskWrite);
    }

    [Theory]
    [InlineData(ManagementStatus.InvalidClass, false)]
    [InlineData(ManagementStatus.NotFound, false)]
    [InlineData(ManagementStatus.InvalidQuery, false)]
    [InlineData(ManagementStatus.NotSupported, false)]
    [InlineData(ManagementStatus.Failed, true)]
    [InlineData(ManagementStatus.CallCanceled, true)]
    [InlineData(ManagementStatus.TransportFailure, true)]
    [InlineData(ManagementStatus.Timedout, true)]
    [InlineData(ManagementStatus.ProviderFailure, true)]
    [InlineData(ManagementStatus.ServerTooBusy, true)]
    public void ShouldResetScope_classifica_erros_permanentes_e_transitorios(ManagementStatus status, bool expected)
    {
        Assert.Equal(expected, SensorService.ShouldResetScope(status));
    }

    [Fact]
    public void ReadCore_nao_agenda_tarefas_no_ThreadPool_para_consultas_puladas_com_UI_oculta()
    {
        int hiddenScheduled = 0;
        var hidden = SensorService.ReadCore(
            demand: SensorDemand.None,
            readCpu: () => new CpuSample(25, 100, 2400),
            readGpuEngines: () => [("pid_1_luid_0x0_eng_0_engtype_3D", 10)],
            readGpuMemory: () => [2e9],
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => new DiskSample(80, 1e6, 2e6),
            readCFree: () => 100e9,
            readThermal: () => [3282],
            onTaskScheduled: () => Interlocked.Increment(ref hiddenScheduled));

        Assert.Equal(3, hiddenScheduled);
        Assert.True(double.IsNaN(hidden.GpuMem));
        Assert.True(double.IsNaN(hidden.DiskActive));

        int visibleScheduled = 0;
        var visible = SensorService.ReadCore(
            demand: SensorDemand.All,
            readCpu: () => new CpuSample(25, 100, 2400),
            readGpuEngines: () => [("pid_1_luid_0x0_eng_0_engtype_3D", 10)],
            readGpuMemory: () => [2e9],
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => new DiskSample(80, 1e6, 2e6),
            readCFree: () => 100e9,
            readThermal: () => [3282],
            onTaskScheduled: () => Interlocked.Increment(ref visibleScheduled));

        Assert.Equal(5, visibleScheduled);
        Assert.Equal(2e9, visible.GpuMem);
        Assert.Equal(20, visible.DiskActive);

        int nullDelegatesScheduled = 0;
        var directNull = SensorService.ReadParallel(
            readCpu: () => new CpuSample(25, 100, 2400),
            readGpuEngines: () => [],
            readGpuMemory: null,
            readDisk: null,
            readThermal: () => [],
            readMemory: () => new MemorySample(16e9, 8e9),
            readCFree: () => 50e9,
            onTaskScheduled: () => Interlocked.Increment(ref nullDelegatesScheduled));

        Assert.Equal(3, nullDelegatesScheduled);
        Assert.Equal(0, directNull.GpuMem);
        Assert.Equal(0, directNull.DiskActive);
    }

    [Fact]
    public async Task ReadParallel_interrompe_prontamente_quando_cancelado()
    {
        using var cts = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cancelTask = Task.Factory.StartNew(() =>
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            cts.Cancel();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            Assert.ThrowsAny<OperationCanceledException>(() => SensorService.ReadParallel(
                readCpu: () =>
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(15));
                    return new CpuSample(10, 100, 2000);
                },
                readGpuEngines: () => [],
                readGpuMemory: () => [],
                readDisk: () => null,
                readThermal: () => [],
                readMemory: () => null,
                readCFree: () => 0,
                cancellationToken: cts.Token));

            Assert.True(sw.ElapsedMilliseconds < 5000, $"Cancelamento demorou demais: {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            release.Set();
            await cancelTask;
        }
    }

    private sealed class TrackingNvmlApi(ManualResetEventSlim disposedEvent) : INvmlApi
    {
        public int InitCalls;
        public int ReadCalls;
        public int DisposeCalls;
        public int InitThreadId;
        public int ReadThreadId;
        public int DisposeThreadId;

        public int Init()
        {
            Interlocked.Increment(ref InitCalls);
            InitThreadId = Environment.CurrentManagedThreadId;
            return 0;
        }

        public int DeviceCount(out uint count)
        {
            Interlocked.Increment(ref ReadCalls);
            ReadThreadId = Environment.CurrentManagedThreadId;
            count = 1;
            return 0;
        }

        public int Temperature(uint index, out uint celsius)
        {
            celsius = 62;
            return 0;
        }

        public void Dispose()
        {
            Interlocked.Increment(ref DisposeCalls);
            DisposeThreadId = Environment.CurrentManagedThreadId;
            disposedEvent.Set();
        }
    }

    [Fact]
    public void Dispose_encerra_prontamente_fecha_NVML_na_thread_de_fundo_e_e_idempotente()
    {
        using var nvmlDisposed = new ManualResetEventSlim(false);
        var api = new TrackingNvmlApi(nvmlDisposed);
        using var firstReadDone = new ManualResetEventSlim(false);
        var sample = new Snapshot(10, 2.0, 100, 5, 5, 0, 0, 4e9, 16e9, 0, 0, 0, 100e9, [50]);

        var svc = new SensorService(
            readSnapshot: (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                firstReadDone.Set();
                return sample;
            },
            nvidia: new NvidiaSensor(() => api),
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.All);

        Assert.True(firstReadDone.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(SpinWait.SpinUntil(() => svc.Latest is { GpuTemp: 62 }, TimeSpan.FromSeconds(10)));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        svc.Dispose();
        svc.Dispose(); // idempotente
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 4000, $"Dispose demorou demais: {sw.ElapsedMilliseconds} ms");
        Assert.Equal(1, Volatile.Read(ref api.DisposeCalls));
        Assert.Equal(api.ReadThreadId, api.DisposeThreadId);
        Assert.NotEqual(Environment.CurrentManagedThreadId, api.DisposeThreadId);
        Assert.True(svc.IsWakeDisposed);
    }

    [Fact]
    public void Dispose_com_timeout_no_Join_e_idempotente_e_descarta_NVML_so_na_thread_de_fundo()
    {
        using var firstPollDone = new ManualResetEventSlim(false);
        using var blockedInSecondPoll = new ManualResetEventSlim(false);
        using var releaseSecondPoll = new ManualResetEventSlim(false);
        using var nvmlDisposed = new ManualResetEventSlim(false);

        var nvmlApi = new TrackingNvmlApi(nvmlDisposed);
        int pollCount = 0;
        int loopThreadId = 0;

        var service = new SensorService(
            readSnapshot: (_, _) =>
            {
                loopThreadId = Environment.CurrentManagedThreadId;
                int n = Interlocked.Increment(ref pollCount);
                if (n == 1)
                {
                    firstPollDone.Set();
                }
                else
                {
                    blockedInSecondPoll.Set();
                    releaseSecondPoll.Wait(TimeSpan.FromSeconds(15));
                }
                return new Snapshot(10, 2.4, 100, 5, 5, 0, 0, 8e9, 16e9, 0, 0, 0, 100e9, [50]);
            },
            nvidia: new NvidiaSensor(() => nvmlApi),
            joinTimeoutMs: 50,
            initialDemand: SensorDemand.All);

        try
        {
            Assert.True(firstPollDone.Wait(TimeSpan.FromSeconds(10)));
            // Acorda a segunda coleta imediatamente e aguarda a thread bloquear dentro dela.
            service.SetDemand(SensorDemand.None);
            service.SetDemand(SensorDemand.All);
            Assert.True(blockedInSecondPoll.Wait(TimeSpan.FromSeconds(10)));

            int readsBeforeDispose = Volatile.Read(ref nvmlApi.ReadCalls);

            // Dispose expira no Join(50), não deve lançar nem descartar a NVML enquanto a thread está viva.
            service.Dispose();
            service.Dispose(); // idempotente
            service.SetDemand(SensorDemand.All); // chamada concorrente/pós-Dispose não lança

            Assert.Equal(0, Volatile.Read(ref nvmlApi.DisposeCalls));
            Assert.False(service.IsWakeDisposed);

            // Libera a leitura bloqueada: Loop() vê cancelamento antes de chamar _nvidia.Read() e descarta NVML/_wake no finally.
            releaseSecondPoll.Set();
            Assert.True(nvmlDisposed.Wait(TimeSpan.FromSeconds(10)));

            Assert.Equal(1, Volatile.Read(ref nvmlApi.DisposeCalls));
            Assert.Equal(readsBeforeDispose, Volatile.Read(ref nvmlApi.ReadCalls));
            Assert.Equal(loopThreadId, nvmlApi.InitThreadId);
            Assert.Equal(loopThreadId, nvmlApi.DisposeThreadId);
            Assert.NotEqual(Environment.CurrentManagedThreadId, nvmlApi.DisposeThreadId);
            Assert.True(SpinWait.SpinUntil(() => service.IsWakeDisposed, TimeSpan.FromSeconds(10)));
        }
        finally
        {
            releaseSecondPoll.Set();
        }
    }

    [Fact]
    public void Snapshot_TempMax_e_RamPercent_retornam_null_quando_ausentes_e_valor_quando_presentes()
    {
        var semDados = new Snapshot(10, 2.0, 90, 5, 5, 0, 0, 0, 0, 0, 0, 0, 0, []);
        Assert.Null(semDados.TempMax);
        Assert.Null(semDados.RamPercent);

        var comDados = semDados with { Temps = [52, 68, 61], RamUsed = 12e9, RamTotal = 24e9 };
        Assert.Equal(68.0, comDados.TempMax);
        Assert.Equal(50.0, comDados.RamPercent);
    }

    [Fact]
    public void WmiSession_registra_erros_transitorios_e_COM_desabilita_InvalidClass_e_limpa_ao_recuperar()
    {
        var sessions = new SensorService.WmiSessions();
        Assert.Null(sessions.ActiveError(SensorDemand.All));

        sessions.Thermal.RecordManagementError(ManagementStatus.Timedout);
        Assert.False(sessions.Thermal.IsDisabled);
        Assert.Equal("Tempo esgotado ao ler temperatura via WMI.", sessions.Thermal.LastError);
        Assert.Equal("Tempo esgotado ao ler temperatura via WMI.", sessions.ActiveError(SensorDemand.None));

        sessions.Disk.RecordComError();
        Assert.Equal("Falha de comunicação WMI ao ler disco.", sessions.Disk.LastError);
        Assert.DoesNotContain("disco", sessions.ActiveError(SensorDemand.None)!);
        Assert.Contains("disco", sessions.ActiveError(SensorDemand.All)!);

        sessions.Thermal.ClearError();
        sessions.Disk.ClearError();
        Assert.Null(sessions.ActiveError(SensorDemand.All));

        sessions.GpuEngines.RecordManagementError(ManagementStatus.InvalidClass);
        Assert.True(sessions.GpuEngines.IsDisabled);
        Assert.Null(sessions.GpuEngines.LastError);
        Assert.Null(sessions.ActiveError(SensorDemand.All));
    }

    [Fact]
    public void SensorService_LastError_propaga_falha_e_limpa_na_leitura_seguinte()
    {
        using var failed = new ManualResetEventSlim(false);
        using var recovered = new ManualResetEventSlim(false);
        int call = 0;

        using var service = new SensorService(
            readSnapshot: (_, _) =>
            {
                if (Interlocked.Increment(ref call) == 1)
                {
                    failed.Set();
                    throw new InvalidOperationException("Falha simulada no WMI\ndetalhe interno");
                }
                recovered.Set();
                return new Snapshot(10, 2.4, 100, 5, 5, 0, 0, 8e9, 16e9, 0, 0, 0, 100e9, [50]);
            },
            nvidia: new NvidiaSensor(() => null),
            joinTimeoutMs: 500,
            initialDemand: SensorDemand.All);

        Assert.True(failed.Wait(TimeSpan.FromSeconds(10)));
        SpinWait.SpinUntil(() => service.LastError is not null, TimeSpan.FromSeconds(10));
        Assert.Equal("Falha simulada no WMI", service.LastError);

        // Acorda o loop para a segunda leitura bem-sucedida.
        service.SetDemand(SensorDemand.None);
        service.SetDemand(SensorDemand.All);

        Assert.True(recovered.Wait(TimeSpan.FromSeconds(10)));
        SpinWait.SpinUntil(() => service.Latest is not null && service.LastError is null, TimeSpan.FromSeconds(10));
        Assert.NotNull(service.Latest);
        Assert.Null(service.LastError);
    }

    [Fact]
    public void RemainingWaitMs_por_demanda_respeita_cadencia_ativa_e_repouso()
    {
        (SensorDemand Demand, long ElapsedMs, int ExpectedWaitMs)[] cases =
        [
            (SensorDemand.None, 0, 2000),
            (SensorDemand.None, 400, 1600),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, 0, 1000),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, 350, 650),
            (SensorDemand.All, 950, 100),
        ];

        foreach (var (demand, elapsedMs, expectedWaitMs) in cases)
            Assert.Equal(expectedWaitMs, SensorService.RemainingWaitMs(demand, elapsedMs));
    }

    [Fact]
    public void ReadCore_por_demanda_separa_consultas_de_disco_e_memoria_da_GPU()
    {
        int idleScheduled = 0, idleGpuMem = 0, idleDisk = 0;
        var idle = SensorService.ReadCore(
            SensorDemand.None,
            readCpu: () => new CpuSample(20, 100, 2400),
            readGpuEngines: () => [("pid_1_luid_0x0_eng_0_engtype_3D", 10)],
            readGpuMemory: () => { idleGpuMem++; return [2e9]; },
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => { idleDisk++; return new DiskSample(75, 1e6, 2e6); },
            readCFree: () => 100e9,
            readThermal: () => [3282],
            onTaskScheduled: () => Interlocked.Increment(ref idleScheduled));

        Assert.Equal(3, idleScheduled);
        Assert.Equal(0, idleGpuMem);
        Assert.Equal(0, idleDisk);
        Assert.True(double.IsNaN(idle.GpuMem));
        Assert.True(double.IsNaN(idle.DiskActive));
        Assert.True(double.IsNaN(idle.DiskRead));
        Assert.True(double.IsNaN(idle.DiskWrite));

        int pillScheduled = 0, pillGpuMem = 0, pillDisk = 0;
        var pillOnly = SensorService.ReadCore(
            SensorDemand.ActiveCadence | SensorDemand.Disk,
            readCpu: () => new CpuSample(20, 100, 2400),
            readGpuEngines: () => [("pid_1_luid_0x0_eng_0_engtype_3D", 10)],
            readGpuMemory: () => { pillGpuMem++; return [2e9]; },
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => { pillDisk++; return new DiskSample(75, 1e6, 2e6); },
            readCFree: () => 100e9,
            readThermal: () => [3282],
            onTaskScheduled: () => Interlocked.Increment(ref pillScheduled));

        Assert.Equal(4, pillScheduled);
        Assert.Equal(0, pillGpuMem);
        Assert.Equal(1, pillDisk);
        Assert.True(double.IsNaN(pillOnly.GpuMem));
        Assert.Equal(25, pillOnly.DiskActive);
        Assert.Equal(1e6, pillOnly.DiskRead);
        Assert.Equal(2e6, pillOnly.DiskWrite);
        Assert.Equal(25, PillState.From(pillOnly).Disk);

        int monitorScheduled = 0, monitorGpuMem = 0, monitorDisk = 0;
        var monitor = SensorService.ReadCore(
            SensorDemand.All,
            readCpu: () => new CpuSample(20, 100, 2400),
            readGpuEngines: () => [("pid_1_luid_0x0_eng_0_engtype_3D", 10)],
            readGpuMemory: () => { monitorGpuMem++; return [2e9]; },
            readMemory: () => new MemorySample(32e9, 16e9),
            readDisk: () => { monitorDisk++; return new DiskSample(75, 1e6, 2e6); },
            readCFree: () => 100e9,
            readThermal: () => [3282],
            onTaskScheduled: () => Interlocked.Increment(ref monitorScheduled));

        Assert.Equal(5, monitorScheduled);
        Assert.Equal(1, monitorGpuMem);
        Assert.Equal(1, monitorDisk);
        Assert.Equal(2e9, monitor.GpuMem);
        Assert.Equal(25, monitor.DiskActive);
    }

    [Fact]
    public void Loop_gating_NVML_so_consulta_quando_NvidiaTemp_esta_ativo_e_acorda_na_transicao()
    {
        using var nvmlDisposed = new ManualResetEventSlim(false);
        using var pollSeen = new AutoResetEvent(false);
        var nvmlApi = new TrackingNvmlApi(nvmlDisposed);
        var seenDemands = new System.Collections.Concurrent.ConcurrentQueue<SensorDemand>();

        using var service = new SensorService(
            readSnapshot: (demand, _) =>
            {
                seenDemands.Enqueue(demand);
                pollSeen.Set();
                return new Snapshot(15, 2.4, 100, 8, 8, 0, double.NaN, 8e9, 16e9, double.NaN, double.NaN, double.NaN, 100e9, [52]);
            },
            nvidia: new NvidiaSensor(() => nvmlApi),
            initialDemand: SensorDemand.None);

        // 1. Repouso (None): 0 chamadas à NVML e GpuTemp nulo.
        Assert.True(pollSeen.WaitOne(TimeSpan.FromSeconds(10)));
        SpinWait.SpinUntil(() => service.Latest is not null, TimeSpan.FromSeconds(10));
        Assert.Equal(0, Volatile.Read(ref nvmlApi.InitCalls));
        Assert.Equal(0, Volatile.Read(ref nvmlApi.ReadCalls));
        Assert.Null(service.Latest?.GpuTemp);

        // 2. Somente pílula (ActiveCadence | Disk): acorda imediatamente, mas mantém 0 chamadas à NVML.
        service.SetDemand(SensorDemand.ActiveCadence | SensorDemand.Disk);
        Assert.True(pollSeen.WaitOne(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, Volatile.Read(ref nvmlApi.InitCalls));
        Assert.Equal(0, Volatile.Read(ref nvmlApi.ReadCalls));
        Assert.Null(service.Latest?.GpuTemp);

        // 3. Hover da pílula / Flyout (adiciona NvidiaTemp): acorda imediatamente e lê NVML na thread de fundo.
        service.SetDemand(SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp);
        Assert.True(SpinWait.SpinUntil(() => service.Latest?.GpuTemp == 62, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, Volatile.Read(ref nvmlApi.InitCalls));
        Assert.True(Volatile.Read(ref nvmlApi.ReadCalls) >= 1);
        Assert.NotEqual(Environment.CurrentManagedThreadId, nvmlApi.InitThreadId);

        // 4. Volta para repouso (None): próxima leitura limpa GpuTemp e não chama NVML novamente.
        service.SetDemand(SensorDemand.None);
        Assert.True(SpinWait.SpinUntil(() => service.Latest?.GpuTemp is null, TimeSpan.FromSeconds(10)));
        int readsAfterIdle = Volatile.Read(ref nvmlApi.ReadCalls);
        Assert.True(pollSeen.WaitOne(TimeSpan.FromSeconds(10)));
        Assert.Equal(readsAfterIdle, Volatile.Read(ref nvmlApi.ReadCalls));
        Assert.Contains(SensorDemand.None, seenDemands);
        Assert.Contains(SensorDemand.ActiveCadence | SensorDemand.Disk, seenDemands);
        Assert.Contains(SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp, seenDemands);
    }

    [Fact]
    public void HistoryWriter_mantem_schema_e_celula_vazia_quando_GpuTemp_e_nulo()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var writer = new HistoryWriter(dir);
            var snap = new Snapshot(25, 2.4, 100, 12, 12, 0, double.NaN, 8e9, 16e9, double.NaN, double.NaN, double.NaN, 100e9, [58], GpuTemp: null);
            var t = new DateTime(2026, 12, 14, 15, 30, 0);
            writer.Add(t, HistorySample.From(snap, "Equilibrado"));
            writer.Flush();

            var lines = File.ReadAllLines(writer.PathFor(t));
            Assert.Equal(2, lines.Length);
            Assert.Equal(HistoryWriter.Header, lines[0]);
            var cols = lines[1].Split(';');
            Assert.Equal(7, cols.Length);
            Assert.Equal("", cols[4]); // gpu_temperatura_c vazia quando NVML está desligada
            Assert.Equal("Equilibrado", cols[6]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SnapshotUpdated_dispara_uma_vez_por_coleta_na_thread_de_sensores_e_nao_duplica_historico()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "sensor-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var history = new HistoryWriter(dir);
            var sampleTime = new DateTime(2026, 11, 18, 12, 0, 10);
            using var nvmlDisposed = new ManualResetEventSlim(false);
            var nvmlApi = new TrackingNvmlApi(nvmlDisposed);
            using var twoRecorded = new ManualResetEventSlim(false);
            using var allowSecond = new ManualResetEventSlim(false);

            int pollCount = 0;
            int callbackCount = 0;
            int callbackThreadId = 0;
            int loopThreadId = 0;
            bool latestMatched = true;
            SensorService? service = null;

            service = new SensorService(
                readSnapshot: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    loopThreadId = Environment.CurrentManagedThreadId;
                    int n = Interlocked.Increment(ref pollCount);
                    if (n == 2) allowSecond.Wait(TimeSpan.FromSeconds(10));
                    if (n > 2)
                    {
                        ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                        ct.ThrowIfCancellationRequested();
                    }
                    double cpu = n == 1 ? 10 : 30;
                    return new Snapshot(cpu, 2.4, 100, 20, 15, 5, double.NaN, 8e9, 16e9, double.NaN, double.NaN, double.NaN, 100e9, [55 + n]);
                },
                nvidia: new NvidiaSensor(() => nvmlApi),
                joinTimeoutMs: 5000,
                initialDemand: SensorDemand.All,
                onSnapshot: snap =>
                {
                    callbackThreadId = Environment.CurrentManagedThreadId;
                    if (service is not null && !ReferenceEquals(service.Latest, snap))
                        latestMatched = false;
                    int c = Interlocked.Increment(ref callbackCount);
                    if (c <= 2)
                    {
                        history.Add(sampleTime.AddSeconds(c * 2), HistorySample.From(snap, "Economia"));
                        if (c == 2) twoRecorded.Set();
                    }
                });
            using var _ = service;

            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref callbackCount) >= 1, TimeSpan.FromSeconds(10)));
            Assert.NotNull(service.Latest);
            Assert.Equal(62, service.Latest!.GpuTemp);
            // Acorda a segunda coleta (simulando transicao de visibilidade).
            service.SetDemand(SensorDemand.None);
            allowSecond.Set();
            service.SetDemand(SensorDemand.All);
            Assert.True(twoRecorded.Wait(TimeSpan.FromSeconds(10)));

            service.Dispose();
            history.Flush();

            Assert.True(latestMatched);
            Assert.Equal(2, Volatile.Read(ref callbackCount));
            Assert.Equal(loopThreadId, callbackThreadId);
            Assert.NotEqual(Environment.CurrentManagedThreadId, callbackThreadId);

            var lines = File.ReadAllLines(history.PathFor(sampleTime));
            Assert.Equal(2, lines.Length);
            // Temp max = 57,0; CPU avg = (10 + 30) / 2 = 20,0; GPU = 20,0; GpuTemp = 62,0; RAM = 50,0
            Assert.Equal("2026-11-18 12:00;57,0;20,0;20,0;62,0;50,0;Economia", lines[1]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SnapshotUpdated_com_excecao_nao_derruba_loop_nem_sobrescreve_LastError()
    {
        using var nvmlDisposed = new ManualResetEventSlim(false);
        var nvmlApi = new TrackingNvmlApi(nvmlDisposed);
        using var secondCallback = new ManualResetEventSlim(false);
        int polls = 0;
        int callbacks = 0;

        using var service = new SensorService(
            readSnapshot: (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                int n = Interlocked.Increment(ref polls);
                if (n > 2)
                {
                    ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    ct.ThrowIfCancellationRequested();
                }
                return new Snapshot(10 * n, 2.0, 100, 5, 5, 0, 0, 4e9, 16e9, 0, 0, 0, 100e9, [50 + n]);
            },
            nvidia: new NvidiaSensor(() => nvmlApi),
            joinTimeoutMs: 2000,
            initialDemand: SensorDemand.All,
            onSnapshot: _ =>
            {
                int c = Interlocked.Increment(ref callbacks);
                if (c == 1) throw new IOException("falha simulada de disco");
                if (c == 2) secondCallback.Set();
            });

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref callbacks) >= 1, TimeSpan.FromSeconds(10)));
        service.SetDemand(SensorDemand.None);
        service.SetDemand(SensorDemand.All);
        Assert.True(secondCallback.Wait(TimeSpan.FromSeconds(10)));

        Assert.Null(service.LastError);
        Assert.Equal(20, service.Latest!.CpuUse);
    }

    [Fact]
    public async Task Dispose_do_SensorService_espera_callback_de_historico_terminar_antes_do_Flush()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "sensor-drain-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var history = new HistoryWriter(dir);
            var sampleTime = new DateTime(2026, 11, 18, 13, 0, 0);
            using var nvmlDisposed = new ManualResetEventSlim(false);
            var nvmlApi = new TrackingNvmlApi(nvmlDisposed);
            using var enteredCallback = new ManualResetEventSlim(false);
            using var releaseCallback = new ManualResetEventSlim(false);
            using var disposeStarted = new ManualResetEventSlim(false);
            int flushed = 0;
            int writesAfterFlush = 0;

            var service = new SensorService(
                readSnapshot: (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return new Snapshot(25, 2.5, 100, 10, 10, 0, 0, 8e9, 16e9, 0, 0, 0, 100e9, [60]);
                },
                nvidia: new NvidiaSensor(() => nvmlApi),
                joinTimeoutMs: 10_000,
                initialDemand: SensorDemand.All,
                onSnapshot: snap =>
                {
                    enteredCallback.Set();
                    releaseCallback.Wait(TimeSpan.FromSeconds(15));
                    if (Volatile.Read(ref flushed) != 0) Interlocked.Increment(ref writesAfterFlush);
                    history.Add(sampleTime, HistorySample.From(snap, "Equilibrado"));
                });

            try
            {
                Assert.True(enteredCallback.Wait(TimeSpan.FromSeconds(10)));
                var disposeTask = Task.Factory.StartNew(() =>
                {
                    disposeStarted.Set();
                    service.Dispose();
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                Assert.True(disposeStarted.Wait(TimeSpan.FromSeconds(10)));
                Thread.Sleep(50);
                Assert.False(disposeTask.IsCompleted);

                releaseCallback.Set();
                await disposeTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                releaseCallback.Set();
            }

            Interlocked.Exchange(ref flushed, 1);
            history.Flush();

            Assert.Equal(0, Volatile.Read(ref writesAfterFlush));
            var lines = File.ReadAllLines(history.PathFor(sampleTime));
            Assert.Equal(2, lines.Length);
            Assert.Equal("2026-11-18 13:00;60,0;25,0;10,0;62,0;50,0;Equilibrado", lines[1]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(true, 200, 200)]
    [InlineData(true, 500, 500)]
    [InlineData(true, 1000, 1000)]
    [InlineData(true, 5000, 5000)]
    [InlineData(true, 30000, 30000)]
    [InlineData(true, 50, 200)]
    [InlineData(true, 60000, 30000)]
    [InlineData(false, 200, 2000)]
    [InlineData(false, 1000, 2000)]
    [InlineData(false, 5000, 5000)]
    [InlineData(false, 30000, 30000)]
    [InlineData(false, 60000, 30000)]
    public void PollIntervalMs_respeita_intervalo_configurado_limites_e_cadencia_em_repouso(
        bool activeCadence,
        int configuredMs,
        int expectedMs)
    {
        var demand = activeCadence ? SensorDemand.ActiveCadence : SensorDemand.None;
        Assert.Equal(expectedMs, SensorService.PollIntervalMs(demand, configuredMs));
        Assert.Equal(expectedMs, SensorService.PollIntervalMs(activeCadence, configuredMs));
    }

    [Theory]
    [InlineData(true, 200, 0, 200)]
    [InlineData(true, 200, 150, 100)]
    [InlineData(true, 200, 400, 100)]
    [InlineData(true, 5000, 1200, 3800)]
    [InlineData(false, 200, 500, 1500)]
    [InlineData(false, 5000, 1000, 4000)]
    public void RemainingWaitMs_usa_intervalo_configurado_e_mantem_piso_de_100ms(
        bool activeCadence,
        int configuredMs,
        long elapsedMs,
        int expectedWaitMs)
    {
        var demand = activeCadence ? SensorDemand.ActiveCadence : SensorDemand.None;
        Assert.Equal(expectedWaitMs, SensorService.RemainingWaitMs(demand, elapsedMs, configuredMs));
    }

    [Theory]
    [InlineData(true, 200, 200)]
    [InlineData(true, 1000, 1000)]
    [InlineData(true, 2000, 2000)]
    [InlineData(true, 5000, 2000)]
    [InlineData(true, 30000, 2000)]
    [InlineData(false, 200, 2000)]
    [InlineData(false, 1000, 2000)]
    [InlineData(false, 5000, 2000)]
    public void ComputeUiTimerIntervalMs_acompanha_coleta_rapida_e_limita_timer_da_UI_ao_teto_de_repouso(
        bool activeCadence,
        int configuredMs,
        int expectedTimerMs)
    {
        Assert.Equal(expectedTimerMs, TrayApp.ComputeUiTimerIntervalMs(activeCadence, configuredMs));
    }

    [Fact]
    public void SetPollIntervalMs_limita_valor_e_acorda_loop_imediatamente_ao_encurtar()
    {
        int readCount = 0;
        using var firstRead = new ManualResetEventSlim(false);
        using var secondRead = new ManualResetEventSlim(false);

        using var service = new SensorService(
            readSnapshot: (_, _) =>
            {
                int n = Interlocked.Increment(ref readCount);
                if (n == 1) firstRead.Set();
                else if (n >= 2) secondRead.Set();
                return new Snapshot(10, 2.0, 100, 0, 0, 0, 0, 4e9, 16e9, 0, 0, 0, 100e9, [50], Battery: new BatteryTelemetry(false, 0, true, false, -1));
            },
            nvidia: new NvidiaSensor(() => null),
            initialDemand: SensorDemand.ActiveCadence,
            initialPollIntervalMs: SettingsStore.MaxSensorPollIntervalMs);

        Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, service.ActiveIntervalMs);
        Assert.True(firstRead.Wait(TimeSpan.FromSeconds(10)));

        // Aumentar além do teto é limitado sem lançar; encurtar acorda o loop imediatamente (sem esperar 30 s).
        service.SetPollIntervalMs(99999);
        Assert.Equal(SettingsStore.MaxSensorPollIntervalMs, service.ActiveIntervalMs);

        service.SetPollIntervalMs(50);
        Assert.Equal(SettingsStore.MinSensorPollIntervalMs, service.ActiveIntervalMs);
        Assert.True(secondRead.Wait(TimeSpan.FromSeconds(5)), "Encurtar o intervalo deveria acordar o loop imediatamente.");
    }
}

public class NvidiaSensorTests
{
    private sealed class FakeNvml(int init = 0, int count = 0, params (int Code, uint Celsius)[] gpus) : INvmlApi
    {
        public int Inits, Disposed, CountCalls;
        public Exception? Throw;
        public int Init() { Inits++; return init; }
        public int DeviceCount(out uint c)
        {
            CountCalls++;
            if (Throw is not null) throw Throw;
            c = (uint)gpus.Length;
            return count;
        }
        public int Temperature(uint i, out uint celsius) { (int code, celsius) = gpus[i]; return code; }
        public void Dispose() => Disposed++;
    }

    [Fact]
    public void Sem_driver_NVIDIA_e_nulo_e_nao_procura_de_novo()
    {
        int tentativas = 0;
        using var s = new NvidiaSensor(() => { tentativas++; return null; });
        Assert.Null(s.Read());
        Assert.Null(s.Read());
        Assert.Equal(1, tentativas);
    }

    [Fact]
    public void Uma_placa_devolve_a_temperatura()
    {
        var api = new FakeNvml(gpus: [(0, 67u)]);
        using var s = new NvidiaSensor(() => api);
        Assert.Equal(67.0, s.Read());
        Assert.Equal(67.0, s.Read());
        Assert.Equal(1, api.Inits); // inicia uma vez só
    }

    [Fact]
    public void Duas_placas_vale_a_mais_quente()
    {
        using var s = new NvidiaSensor(() => new FakeNvml(gpus: [(0, 48u), (0, 71u)]));
        Assert.Equal(71.0, s.Read());
    }

    [Fact]
    public void Placa_com_erro_ou_leitura_absurda_e_pulada()
    {
        using var s = new NvidiaSensor(() => new FakeNvml(gpus: [(15, 99u), (0, 0u), (0, 300u), (0, 55u)]));
        Assert.Equal(55.0, s.Read());
        using var so_erro = new NvidiaSensor(() => new FakeNvml(gpus: [(15, 0u)]));
        Assert.Null(so_erro.Read());
    }

    [Fact]
    public void Zero_placas_e_nulo()
    {
        using var s = new NvidiaSensor(() => new FakeNvml());
        Assert.Null(s.Read());
    }

    [Fact]
    public void Erro_da_NVML_na_contagem_e_nulo_mas_tenta_de_novo()
    {
        var api = new FakeNvml(count: 999, gpus: [(0, 60u)]);
        using var s = new NvidiaSensor(() => api);
        Assert.Null(s.Read());
        Assert.Null(s.Read());
        Assert.Equal(2, api.CountCalls); // erro passageiro não desliga a leitura
    }

    [Fact]
    public void Falha_ao_iniciar_a_NVML_desliga_e_libera()
    {
        var api = new FakeNvml(init: 9);
        using var s = new NvidiaSensor(() => api);
        Assert.Null(s.Read());
        Assert.Null(s.Read());
        Assert.Equal(1, api.Inits);
        Assert.Equal(1, api.Disposed);
    }

    [Fact]
    public void Excecao_da_biblioteca_nunca_sobe_e_desliga_a_leitura()
    {
        var api = new FakeNvml(gpus: [(0, 60u)]) { Throw = new EntryPointNotFoundException() };
        using var s = new NvidiaSensor(() => api);
        Assert.Null(s.Read());
        api.Throw = null;
        Assert.Null(s.Read()); // desligada: não volta a chamar a biblioteca
        Assert.Equal(1, api.CountCalls);
    }

    [Fact]
    public void Dispose_fecha_a_NVML_uma_vez()
    {
        var api = new FakeNvml(gpus: [(0, 60u)]);
        var s = new NvidiaSensor(() => api);
        s.Read();
        s.Dispose();
        s.Dispose();
        Assert.Equal(1, api.Disposed);
    }

    private static Snapshot Snap(double? gpuTemp) => new(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, [50], gpuTemp);

    [Fact]
    public void Flyout_mostra_a_temperatura_da_GPU_so_quando_ha()
    {
        Assert.DoesNotContain(FlyoutText.Lines(Snap(null), null, false), l => l.Text.StartsWith("GPU NVIDIA"));
        var linha = Assert.Single(FlyoutText.Lines(Snap(78), null, false), l => l.Text.StartsWith("GPU NVIDIA"));
        Assert.Equal("GPU NVIDIA: 78 °C, quente", linha.Text);
        Assert.Equal(78.0, linha.Temp); // pinta pela cor de temperatura
    }

    [Fact]
    public void Historico_leva_a_temperatura_da_GPU_na_coluna_propria_ou_vazia()
    {
        Assert.Equal(66.0, HistorySample.From(Snap(66), "Frio").GpuTemp);
        Assert.True(double.IsNaN(HistorySample.From(Snap(null), "Frio").GpuTemp));
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "nv-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var w = new HistoryWriter(dir);
            var t = new DateTime(2026, 11, 18, 12, 0, 0);
            w.Add(t, HistorySample.From(Snap(64), "Frio"));
            w.Add(t.AddSeconds(1), HistorySample.From(Snap(66), "Frio"));
            w.Flush();
            var campos = File.ReadAllLines(w.PathFor(t))[1].Split(';');
            Assert.Equal("65,0", campos[4]); // gpu_temperatura_c: média do minuto
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Snapshot_aceita_temperatura_da_GPU_opcional()
    {
        var snap = new Snapshot(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, [50]);
        Assert.Null(snap.GpuTemp);
        Assert.Equal(66.0, (snap with { GpuTemp = 66 }).GpuTemp);
    }

    [Fact]
    public void NVML_real_nao_lanca_nesta_maquina()
    {
        // Sem placa NVIDIA (este notebook é Intel Arc) o resultado é null; com ela, uma temperatura plausível.
        using var s = new NvidiaSensor();
        var t = s.Read();
        Assert.True(t is null or (> 0 and < 150));
    }

    private sealed class StrictConcurrentNvml : INvmlApi
    {
        private int _activeReads;
        private int _disposed;
        public int DisposedCount => Volatile.Read(ref _disposed);
        public int OverlapViolations;

        public int Init() => 0;

        public int DeviceCount(out uint count)
        {
            if (Volatile.Read(ref _disposed) != 0) Interlocked.Increment(ref OverlapViolations);
            Interlocked.Increment(ref _activeReads);
            try
            {
                Thread.SpinWait(50);
                count = 1;
                return 0;
            }
            finally
            {
                Interlocked.Decrement(ref _activeReads);
            }
        }

        public int Temperature(uint index, out uint celsius)
        {
            if (Volatile.Read(ref _disposed) != 0) Interlocked.Increment(ref OverlapViolations);
            Interlocked.Increment(ref _activeReads);
            try
            {
                Thread.SpinWait(50);
                celsius = 64;
                return 0;
            }
            finally
            {
                Interlocked.Decrement(ref _activeReads);
            }
        }

        public void Dispose()
        {
            if (Volatile.Read(ref _activeReads) != 0) Interlocked.Increment(ref OverlapViolations);
            Interlocked.Increment(ref _disposed);
        }
    }

    [Fact]
    public async Task Read_e_Dispose_concorrentes_nunca_lancam_nem_fazem_double_free()
    {
        for (int round = 0; round < 40; round++)
        {
            var api = new StrictConcurrentNvml();
            var sensor = new NvidiaSensor(() => api);
            using var gate = new ManualResetEventSlim(false);

            var reader = Task.Run(() =>
            {
                gate.Wait();
                for (int i = 0; i < 10; i++)
                {
                    var t = sensor.Read();
                    Assert.True(t is null or 64.0);
                }
            });

            var disposer1 = Task.Run(() => { gate.Wait(); sensor.Dispose(); });
            var disposer2 = Task.Run(() => { gate.Wait(); sensor.Dispose(); });

            gate.Set();
            await Task.WhenAll(reader, disposer1, disposer2);
            sensor.Dispose(); // Dispose repetido após encerramento continua seguro

            Assert.Equal(0, Volatile.Read(ref api.OverlapViolations));
            Assert.InRange(api.DisposedCount, 0, 1);
            Assert.Null(sensor.Read());
        }
    }

    [Fact]
    public async Task NvmlApi_Dispose_repetido_e_concorrente_chama_shutdown_e_free_no_maximo_uma_vez()
    {
        int shutdowns = 0, frees = 0;
        var api = new NvmlApi(
            init: () => 0,
            shutdown: () => Interlocked.Increment(ref shutdowns),
            freeLib: () => Interlocked.Increment(ref frees));

        Assert.Equal(0, api.Init());

        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(api.Dispose)).ToArray();
        await Task.WhenAll(tasks);
        api.Dispose();

        Assert.Equal(1, shutdowns);
        Assert.Equal(1, frees);

        // Quando Init() falhou ou não rodou, nvmlShutdown não é chamado, mas NativeLibrary.Free roda uma única vez.
        int shutdownsNotStarted = 0, freesNotStarted = 0;
        var notStarted = new NvmlApi(
            init: () => 9,
            shutdown: () => Interlocked.Increment(ref shutdownsNotStarted),
            freeLib: () => Interlocked.Increment(ref freesNotStarted));
        Assert.Equal(9, notStarted.Init());
        notStarted.Dispose();
        notStarted.Dispose();
        Assert.Equal(0, shutdownsNotStarted);
        Assert.Equal(1, freesNotStarted);
    }
}

public class TopAppsTests
{
    private static ProcRaw P(int pid, string name, long cpu, long mem, ulong io) => new(pid, name, cpu, mem, io);

    [Fact]
    public void SomaProcessosDeMesmoNomeEOrdenaPorCpu()
    {
        // 2 s, 4 núcleos: 8 s de CPU disponíveis. chrome usou 1 s + 1 s = 25%; code usou 0,4 s = 5%.
        var prev = new[] { P(10, "chrome", 0, 100, 0), P(11, "chrome", 0, 50, 0), P(20, "code", 0, 70, 0) };
        var cur = new[] { P(10, "chrome", 10_000_000, 100, 0), P(11, "chrome", 10_000_000, 50, 0), P(20, "code", 4_000_000, 70, 0) };
        var top = TopAppsCalc.Compute(prev, cur, 2, 4);
        Assert.Equal(["chrome", "code"], top.Cpu.Select(a => a.Name));
        Assert.Equal(25, top.Cpu[0].Cpu, 3);
        Assert.Equal(5, top.Cpu[1].Cpu, 3);
        Assert.Equal(150, top.Memory[0].Memory);
    }

    [Fact]
    public void DiscoEmBytesPorSegundoEIgnoraRuido()
    {
        var prev = new[] { P(1, "a", 0, 1, 0), P(2, "b", 0, 1, 0) };
        var cur = new[] { P(1, "a", 0, 1, 20_000_000), P(2, "b", 0, 1, 100) };
        var top = TopAppsCalc.Compute(prev, cur, 2, 4);
        Assert.Single(top.Disk);
        Assert.Equal(10_000_000, top.Disk[0].Disk, 3);
        Assert.Empty(top.Cpu);
    }

    [Fact]
    public void ProcessoNovoOuPidReaproveitadoNaoContaCpuNemDisco()
    {
        var prev = new[] { P(1, "a", 50_000_000, 1, 5_000_000_000) };
        var cur = new[] { P(1, "outro", 100, 1, 10), P(2, "novo", 90_000_000, 5, 9_000_000_000) };
        var top = TopAppsCalc.Compute(prev, cur, 1, 1);
        Assert.Empty(top.Cpu);
        Assert.Empty(top.Disk);
        Assert.Equal("novo", top.Memory[0].Name);
    }

    [Fact]
    public void LimitaAosTresMaiores()
    {
        var prev = Enumerable.Range(1, 6).Select(i => P(i, $"p{i}", 0, 0, 0)).ToArray();
        var cur = Enumerable.Range(1, 6).Select(i => P(i, $"p{i}", i * 10_000_000, i, 0)).ToArray();
        Assert.Equal(["p6", "p5", "p4"], TopAppsCalc.Compute(prev, cur, 10, 1).Cpu.Select(a => a.Name));
    }

    [Fact]
    public void FlyoutMostraAppsEOmiteCategoriaVazia()
    {
        var top = new TopApps([new("chrome", 12.4, 0, 0)], [new("code", 0, 1_500_000_000, 0)], []);
        var texts = FlyoutText.AppLines(top).Select(l => l.Text).ToList();
        Assert.Equal(2, texts.Count);
        Assert.StartsWith("Mais CPU: chrome 12%", texts[0]);
        Assert.StartsWith("Mais RAM: code", texts[1]);
        Assert.Empty(FlyoutText.AppLines(null));
    }
}

public class ProcessSnapshotReaderTests
{
    private readonly record struct SyntheticEntry(
        long Pid,
        string? Name,
        long KernelTime = 0,
        long UserTime = 0,
        ulong WorkingSet = 0,
        ulong ReadBytes = 0,
        ulong WriteBytes = 0);

    private static (byte[] Buffer, int Length) BuildSnapshot(
        IReadOnlyList<SyntheticEntry> entries,
        out System.Runtime.InteropServices.GCHandle pin)
    {
        int structSize = ProcessSnapshotReader.SystemProcessInformationSize;
        int totalSize = 0;
        foreach (var e in entries)
        {
            int nameBytes = e.Name is null ? 0 : e.Name.Length * 2;
            int stride = Align8(structSize + nameBytes);
            totalSize += stride;
        }

        byte[] buffer = new byte[Math.Max(totalSize, 16)];
        pin = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
        IntPtr baseAddr = pin.AddrOfPinnedObject();

        int offset = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int nameBytes = e.Name is null ? 0 : e.Name.Length * 2;
            int stride = Align8(structSize + nameBytes);
            bool isLast = i == entries.Count - 1;

            IntPtr namePtr = IntPtr.Zero;
            if (e.Name is { Length: > 0 })
            {
                int nameOffset = offset + structSize;
                System.Text.Encoding.Unicode.GetBytes(e.Name, buffer.AsSpan(nameOffset, nameBytes));
                namePtr = baseAddr + nameOffset;
            }

            var info = new ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION
            {
                NextEntryOffset = isLast ? 0u : (uint)stride,
                KernelTime = e.KernelTime,
                UserTime = e.UserTime,
                ImageName = new ProcessSnapshotReader.UNICODE_STRING
                {
                    Length = (ushort)nameBytes,
                    MaximumLength = (ushort)nameBytes,
                    Buffer = namePtr,
                },
                UniqueProcessId = new IntPtr(e.Pid),
                WorkingSetSize = (UIntPtr)e.WorkingSet,
                ReadTransferCount = e.ReadBytes,
                WriteTransferCount = e.WriteBytes,
            };

            System.Runtime.InteropServices.MemoryMarshal.Write(buffer.AsSpan(offset, structSize), in info);
            offset += stride;
        }

        return (buffer, totalSize);
    }

    private static int Align8(int value) => (value + 7) & ~7;

    private static int WriteSnapshotInto(IReadOnlyList<SyntheticEntry> entries, IntPtr dest, int destLength, out int requiredLength, byte[]? scratch = null)
    {
        int structSize = ProcessSnapshotReader.SystemProcessInformationSize;
        int totalSize = 0;
        foreach (var e in entries)
        {
            int nameBytes = e.Name is null ? 0 : e.Name.Length * 2;
            totalSize += Align8(structSize + nameBytes);
        }

        requiredLength = totalSize;
        if (destLength < totalSize)
            return ProcessSnapshotReader.StatusInfoLengthMismatch;

        byte[] temp = scratch is not null && scratch.Length >= totalSize ? scratch : new byte[totalSize];
        int offset = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int nameBytes = e.Name is null ? 0 : e.Name.Length * 2;
            int stride = Align8(structSize + nameBytes);
            bool isLast = i == entries.Count - 1;

            IntPtr namePtr = IntPtr.Zero;
            if (e.Name is { Length: > 0 })
            {
                int nameOffset = offset + structSize;
                System.Text.Encoding.Unicode.GetBytes(e.Name, temp.AsSpan(nameOffset, nameBytes));
                namePtr = dest + nameOffset;
            }

            var info = new ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION
            {
                NextEntryOffset = isLast ? 0u : (uint)stride,
                KernelTime = e.KernelTime,
                UserTime = e.UserTime,
                ImageName = new ProcessSnapshotReader.UNICODE_STRING
                {
                    Length = (ushort)nameBytes,
                    MaximumLength = (ushort)nameBytes,
                    Buffer = namePtr,
                },
                UniqueProcessId = new IntPtr(e.Pid),
                WorkingSetSize = (UIntPtr)e.WorkingSet,
                ReadTransferCount = e.ReadBytes,
                WriteTransferCount = e.WriteBytes,
            };

            System.Runtime.InteropServices.MemoryMarshal.Write(temp.AsSpan(offset, structSize), in info);
            offset += stride;
        }

        System.Runtime.InteropServices.Marshal.Copy(temp, 0, dest, totalSize);
        return 0;
    }

    [Fact]
    public void SystemProcessInformation_tem_tamanho_compativel_com_ABI_do_Windows()
    {
        int expected = IntPtr.Size == 8 ? 256 : 184;
        Assert.Equal(expected, ProcessSnapshotReader.SystemProcessInformationSize);
    }

    [Theory]
    [InlineData("chrome.exe", "chrome")]
    [InlineData("FFMPEG.EXE", "FFMPEG")]
    [InlineData("Code.Exe", "Code")]
    [InlineData("Registry", "Registry")]
    [InlineData("Memory Compression", "Memory Compression")]
    [InlineData("app.exe.host", "app.exe.host")]
    [InlineData(".exe", "")]
    public void StripExeSuffix_remove_apenas_sufixo_exe_sem_sensibilidade_a_caixa(string input, string expected)
    {
        Assert.Equal(expected, ProcessSnapshotReader.StripExeSuffix(input).ToString());
    }

    [Fact]
    public void ParseMetrics_extrai_campos_remove_exe_e_filtra_pid_ate_4()
    {
        var entries = new[]
        {
            new SyntheticEntry(0, null, KernelTime: 999, UserTime: 999, WorkingSet: 4096, ReadBytes: 100, WriteBytes: 200),
            new SyntheticEntry(4, "System", KernelTime: 500, UserTime: 100, WorkingSet: 8192, ReadBytes: 300, WriteBytes: 400),
            new SyntheticEntry(-1, "invalid.exe", KernelTime: 10, UserTime: 10, WorkingSet: 100, ReadBytes: 1, WriteBytes: 1),
            new SyntheticEntry(120, "chrome.exe", KernelTime: 3_000_000, UserTime: 7_000_000, WorkingSet: 256_000_000, ReadBytes: 1_000_000, WriteBytes: 2_500_000),
            new SyntheticEntry(240, "FFMPEG.EXE", KernelTime: 1_500_000, UserTime: 500_000, WorkingSet: 64_000_000, ReadBytes: 500, WriteBytes: 700),
            new SyntheticEntry(360, "Registry", KernelTime: 100, UserTime: 200, WorkingSet: 12_000_000, ReadBytes: 0, WriteBytes: 0),
        };

        var (_, length) = BuildSnapshot(entries, out var pin);
        try
        {
            var metrics = ProcessSnapshotReader.ParseMetrics(pin.AddrOfPinnedObject(), length);
            Assert.Equal(3, metrics.Count);

            Assert.Equal(new ProcRaw(120, "chrome", 10_000_000, 256_000_000, 3_500_000), metrics[0]);
            Assert.Equal(new ProcRaw(240, "FFMPEG", 2_000_000, 64_000_000, 1_200), metrics[1]);
            Assert.Equal(new ProcRaw(360, "Registry", 300, 12_000_000, 0), metrics[2]);

            // Compatibilidade com TopAppsCalc.Compute
            var cur = new[]
            {
                metrics[0] with { CpuTicks = metrics[0].CpuTicks + 10_000_000, IoBytes = metrics[0].IoBytes + 20_000_000 },
                metrics[1],
                metrics[2],
            };
            var top = TopAppsCalc.Compute(metrics, cur, seconds: 2, cpuCount: 4);
            Assert.Equal("chrome", Assert.Single(top.Cpu).Name);
            Assert.Equal("chrome", Assert.Single(top.Disk).Name);
            Assert.Equal("chrome", top.Memory[0].Name);
        }
        finally
        {
            pin.Free();
        }
    }

    [Fact]
    public void ParseProcessNames_caminha_snapshot_remove_exe_filtra_pid_e_casa_com_AutoMode()
    {
        var entries = new[]
        {
            new SyntheticEntry(0, null),
            new SyntheticEntry(4, "System"),
            new SyntheticEntry(100, "chrome.exe"),
            new SyntheticEntry(101, "CHROME.EXE"),
            new SyntheticEntry(200, "ffmpeg.Exe"),
            new SyntheticEntry(300, ".exe"), // vazio após strip: ignorado
            new SyntheticEntry(400, "Registry"),
        };

        var (_, length) = BuildSnapshot(entries, out var pin);
        try
        {
            var names = ProcessSnapshotReader.ParseProcessNames(pin.AddrOfPinnedObject(), length);
            Assert.Equal(["chrome", "CHROME", "ffmpeg", "Registry"], names);

            var normalized = AutoMode.NormalizeSet(names);
            Assert.Contains("chrome", normalized);
            Assert.Contains("ffmpeg", normalized);
            Assert.Contains("Registry", normalized);
            Assert.DoesNotContain("System", normalized);
        }
        finally
        {
            pin.Free();
        }
    }

    [Fact]
    public void Parse_rejeita_offsets_e_ponteiros_malformados_sem_ler_memoria_fora_dos_limites()
    {
        Assert.Empty(ProcessSnapshotReader.ParseMetrics(IntPtr.Zero, 1024));
        Assert.Empty(ProcessSnapshotReader.ParseProcessNames(IntPtr.Zero, 1024));

        int structSize = ProcessSnapshotReader.SystemProcessInformationSize;

        // 1. Buffer truncado menor que SYSTEM_PROCESS_INFORMATION
        byte[] tiny = new byte[structSize - 1];
        var tinyPin = System.Runtime.InteropServices.GCHandle.Alloc(tiny, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            Assert.Empty(ProcessSnapshotReader.ParseMetrics(tinyPin.AddrOfPinnedObject(), tiny.Length));
            Assert.Empty(ProcessSnapshotReader.ParseProcessNames(tinyPin.AddrOfPinnedObject(), tiny.Length));
        }
        finally
        {
            tinyPin.Free();
        }

        // 2. NextEntryOffset estoura o tamanho do buffer: retorna apenas a primeira entrada válida e para.
        var (bufOverflow, lenOverflow) = BuildSnapshot(
            [new SyntheticEntry(100, "ok.exe", KernelTime: 10), new SyntheticEntry(200, "segundo.exe")],
            out var pinOverflow);
        try
        {
            var first = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufOverflow);
            first.NextEntryOffset = (uint)(lenOverflow + 1024);
            System.Runtime.InteropServices.MemoryMarshal.Write(bufOverflow, in first);

            Assert.Equal("ok", Assert.Single(ProcessSnapshotReader.ParseMetrics(pinOverflow.AddrOfPinnedObject(), lenOverflow)).Name);
            Assert.Equal("ok", Assert.Single(ProcessSnapshotReader.ParseProcessNames(pinOverflow.AddrOfPinnedObject(), lenOverflow)));
        }
        finally
        {
            pinOverflow.Free();
        }

        // 3. NextEntryOffset menor que sizeof(SYSTEM_PROCESS_INFORMATION): não entra em loop nem lê entrada sobreposta.
        var (bufSmall, lenSmall) = BuildSnapshot(
            [new SyntheticEntry(100, "ok.exe"), new SyntheticEntry(200, "segundo.exe")],
            out var pinSmall);
        try
        {
            var first = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufSmall);
            first.NextEntryOffset = 8;
            System.Runtime.InteropServices.MemoryMarshal.Write(bufSmall, in first);

            Assert.Equal("ok", Assert.Single(ProcessSnapshotReader.ParseMetrics(pinSmall.AddrOfPinnedObject(), lenSmall)).Name);
            Assert.Equal("ok", Assert.Single(ProcessSnapshotReader.ParseProcessNames(pinSmall.AddrOfPinnedObject(), lenSmall)));
        }
        finally
        {
            pinSmall.Free();
        }

        // 4. ImageName.Buffer fora dos limites (antes do início, após o fim, comprimento estourando fim e comprimento ímpar)
        var (bufBadPtr, lenBadPtr) = BuildSnapshot(
            [
                new SyntheticEntry(101, "a.exe"),
                new SyntheticEntry(102, "b.exe"),
                new SyntheticEntry(103, "c.exe"),
                new SyntheticEntry(104, "d.exe"),
                new SyntheticEntry(105, "valido.exe"),
            ],
            out var pinBadPtr);
        try
        {
            IntPtr baseAddr = pinBadPtr.AddrOfPinnedObject();
            int offset = 0;

            // Entrada 0: Buffer antes do início do snapshot
            var e0 = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufBadPtr.AsSpan(offset));
            e0.ImageName.Buffer = baseAddr - 16;
            System.Runtime.InteropServices.MemoryMarshal.Write(bufBadPtr.AsSpan(offset), in e0);
            offset += (int)e0.NextEntryOffset;

            // Entrada 1: Buffer além do final do snapshot
            var e1 = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufBadPtr.AsSpan(offset));
            e1.ImageName.Buffer = baseAddr + lenBadPtr + 16;
            System.Runtime.InteropServices.MemoryMarshal.Write(bufBadPtr.AsSpan(offset), in e1);
            offset += (int)e1.NextEntryOffset;

            // Entrada 2: Buffer dentro, mas Length ultrapassa o final do snapshot
            var e2 = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufBadPtr.AsSpan(offset));
            e2.ImageName.Buffer = baseAddr + lenBadPtr - 2;
            e2.ImageName.Length = 16;
            System.Runtime.InteropServices.MemoryMarshal.Write(bufBadPtr.AsSpan(offset), in e2);
            offset += (int)e2.NextEntryOffset;

            // Entrada 3: Length ímpar (UTF-16 inválido)
            var e3 = System.Runtime.InteropServices.MemoryMarshal.Read<ProcessSnapshotReader.SYSTEM_PROCESS_INFORMATION>(bufBadPtr.AsSpan(offset));
            e3.ImageName.Length = 5;
            System.Runtime.InteropServices.MemoryMarshal.Write(bufBadPtr.AsSpan(offset), in e3);

            Assert.Equal("valido", Assert.Single(ProcessSnapshotReader.ParseMetrics(baseAddr, lenBadPtr)).Name);
            Assert.Equal("valido", Assert.Single(ProcessSnapshotReader.ParseProcessNames(baseAddr, lenBadPtr)));
        }
        finally
        {
            pinBadPtr.Free();
        }
    }

    [Fact]
    public void ReadMetrics_cresce_buffer_em_STATUS_INFO_LENGTH_MISMATCH_e_retorna_vazio_em_falha_persistente()
    {
        var entries = Enumerable.Range(10, 40)
            .Select(pid => new SyntheticEntry(pid, $"app{pid}.exe", KernelTime: pid * 100, UserTime: pid * 50, WorkingSet: (ulong)pid * 1024))
            .ToArray();

        int calls = 0;
        var reader = new ProcessSnapshotReader(
            (int infoClass, IntPtr buffer, int length, out int returnLength) =>
            {
                Assert.Equal(ProcessSnapshotReader.SystemProcessInformation, infoClass);
                calls++;
                return WriteSnapshotInto(entries, buffer, length, out returnLength);
            },
            initialBufferSize: 4096); // menor que 40 * ~272 bytes -> força retry

        var first = reader.ReadMetrics();
        Assert.Equal(40, first.Count);
        Assert.Equal(2, calls); // 1 mismatch + 1 sucesso

        // Próxima chamada já usa o tamanho lembrado: exatamente 1 chamada
        calls = 0;
        var second = reader.ReadMetrics();
        Assert.Equal(40, second.Count);
        Assert.Equal(1, calls);

        // Falha persistente de STATUS_INFO_LENGTH_MISMATCH respeita MaxRetries e devolve vazio
        int mismatchCalls = 0;
        var alwaysMismatch = new ProcessSnapshotReader(
            (int _, IntPtr _, int length, out int returnLength) =>
            {
                mismatchCalls++;
                returnLength = length + 4096;
                return ProcessSnapshotReader.StatusInfoLengthMismatch;
            },
            initialBufferSize: 4096);

        Assert.Empty(alwaysMismatch.ReadMetrics());
        Assert.Equal(ProcessSnapshotReader.MaxRetries, mismatchCalls);

        // Outro erro NTSTATUS (ex.: STATUS_ACCESS_DENIED) devolve vazio na primeira tentativa sem retry
        int errorCalls = 0;
        var accessDenied = new ProcessSnapshotReader(
            (int _, IntPtr _, int _, out int returnLength) =>
            {
                errorCalls++;
                returnLength = 0;
                return unchecked((int)0xC0000022);
            });

        Assert.Empty(accessDenied.ReadProcessNames());
        Assert.Equal(1, errorCalls);
    }

    [Fact]
    public void Diagnostico_300_processos_usa_uma_chamada_por_amostra_e_reutiliza_buffer_do_pool()
    {
        const int processCount = 300;
        var entries = Enumerable.Range(100, processCount)
            .Select(pid => new SyntheticEntry(
                pid,
                $"worker{pid % 25}.exe",
                KernelTime: pid * 1_000,
                UserTime: pid * 2_000,
                WorkingSet: (ulong)pid * 4096,
                ReadBytes: (ulong)pid * 512,
                WriteBytes: (ulong)pid * 256))
            .ToArray();

        byte[] scratch = new byte[512 * 1024];
        int queryCalls = 0;
        var reader = new ProcessSnapshotReader(
            (int _, IntPtr buffer, int length, out int returnLength) =>
            {
                queryCalls++;
                return WriteSnapshotInto(entries, buffer, length, out returnLength, scratch);
            });

        // Aquecimento para estabilizar tamanho do buffer e pool
        Assert.Equal(processCount, reader.ReadMetrics().Count);
        Assert.Equal(processCount, reader.ReadProcessNames().Count);

        queryCalls = 0;
        long beforeMetrics = GC.GetAllocatedBytesForCurrentThread();
        var metrics = reader.ReadMetrics();
        long metricsAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeMetrics;

        Assert.Equal(processCount, metrics.Count);
        Assert.Equal(1, queryCalls); // 1 chamada em vez de 1 + 4 * 300 = 1201 chamadas de kernel

        queryCalls = 0;
        long beforeNames = GC.GetAllocatedBytesForCurrentThread();
        var names = reader.ReadProcessNames();
        long namesAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeNames;

        Assert.Equal(processCount, names.Count);
        Assert.Equal(1, queryCalls);

        // O buffer do snapshot (256 KB alugado) é reutilizado do ArrayPool e não realocado por amostra.
        // Apenas a lista de saída e as strings de nome (sem ".exe") são alocadas.
        Assert.True(metricsAlloc < 64 * 1024, $"Alocação inesperada em ReadMetrics: {metricsAlloc} bytes");
        Assert.True(namesAlloc < 64 * 1024, $"Alocação inesperada em ReadProcessNames: {namesAlloc} bytes");
    }
}
