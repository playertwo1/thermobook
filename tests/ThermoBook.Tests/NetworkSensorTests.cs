using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class NetworkSensorTests
{
    private const byte PhysicalFlags = NetworkSensor.FlagHardwareInterface | NetworkSensor.FlagConnectorPresent;
    private const byte FilterFlags = NetworkSensor.FlagHardwareInterface | NetworkSensor.FlagFilterInterface;
    private const byte VirtualFlags = 0;

    private sealed class FakeNetworkApi : INetworkApi
    {
        public int ReadCount { get; private set; }
        public IReadOnlyList<NetworkInterfaceSample> Samples { get; set; } = [];
        public bool ThrowOnRead { get; set; }

        public IReadOnlyList<NetworkInterfaceSample> ReadInterfaces()
        {
            ReadCount++;
            if (ThrowOnRead) throw new InvalidOperationException("Falha simulada na IP Helper API.");
            return Samples;
        }
    }

    private static NetworkInterfaceSample PhysicalAdapter(
        ulong luid,
        string alias,
        ulong inOctets,
        ulong outOctets,
        uint operStatus = NetworkSensor.IfOperStatusUp,
        byte flags = PhysicalFlags,
        uint type = 71, // IF_TYPE_IEEE80211
        uint tunnelType = NetworkSensor.TunnelTypeNone,
        string description = "") =>
        new(luid, alias, description, type, tunnelType, flags, operStatus, inOctets, outOctets);

    private static Snapshot SnapWithNetwork(NetworkTelemetry? network) =>
        new(18, 2.4, 95, 10, 8, 2, 0, 8L << 30, 16L << 30, 5, 0, 0, 100L << 30, [54.0], Network: network);

    [Fact]
    public void MibIfRow2_tem_tamanho_e_alinhamento_exatos_do_sdk_windows()
    {
        Assert.Equal(1352, Marshal.SizeOf<Win32NetworkApi.MibIfRow2>());
        Assert.Equal(0, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.InterfaceLuid)));
        Assert.Equal(28, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.Alias)));
        Assert.Equal(542, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.Description)));
        Assert.Equal(1128, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.Type)));
        Assert.Equal(1152, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.InterfaceAndOperStatusFlags)));
        Assert.Equal(1156, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.OperStatus)));
        Assert.Equal(1208, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.InOctets)));
        Assert.Equal(1280, (int)Marshal.OffsetOf<Win32NetworkApi.MibIfRow2>(nameof(Win32NetworkApi.MibIfRow2.OutOctets)));
    }

    [Fact]
    public void Read_calcula_velocidade_de_download_e_upload_com_relogio_monotonico()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples = [PhysicalAdapter(100, "Wi-Fi", inOctets: 1_000_000, outOctets: 200_000)],
        };
        var sensor = new NetworkSensor(api, () => nowMs);

        // Primeira amostra estabelece linha de base com taxa 0
        var first = sensor.Read();
        Assert.True(first.IsAvailable);
        Assert.Equal(0, first.DownloadBytesPerSec);
        Assert.Equal(0, first.UploadBytesPerSec);
        Assert.Equal("Wi-Fi", first.AdapterName);

        // +1 s: 12,4 MB baixados, 1,2 MB enviados
        nowMs = 2_000;
        ulong deltaDown = (ulong)(12.4 * 1024 * 1024);
        ulong deltaUp = (ulong)(1.2 * 1024 * 1024);
        api.Samples = [PhysicalAdapter(100, "Wi-Fi", inOctets: 1_000_000 + deltaDown, outOctets: 200_000 + deltaUp)];

        var second = sensor.Read();
        Assert.True(second.IsAvailable);
        Assert.Equal(deltaDown, second.DownloadBytesPerSec, precision: 1);
        Assert.Equal(deltaUp, second.UploadBytesPerSec, precision: 1);
        Assert.Equal("Wi-Fi", second.AdapterName);
        Assert.Equal("Rede: ↓ 12,4 MB/s · ↑ 1,2 MB/s · Wi-Fi", NetworkFormatter.FormatFlyoutLine(second));
    }

    [Theory]
    [InlineData(6u, NetworkSensor.TunnelTypeNone, PhysicalFlags, true)]
    [InlineData(71u, NetworkSensor.TunnelTypeNone, PhysicalFlags, true)]
    [InlineData(71u, NetworkSensor.TunnelTypeNone, NetworkSensor.FlagHardwareInterface, true)]
    [InlineData(NetworkSensor.IfTypeSoftwareLoopback, NetworkSensor.TunnelTypeNone, PhysicalFlags, false)]
    [InlineData(NetworkSensor.IfTypeTunnel, NetworkSensor.TunnelTypeNone, PhysicalFlags, false)]
    [InlineData(53u, 1u, PhysicalFlags, false)]
    [InlineData(6u, NetworkSensor.TunnelTypeNone, VirtualFlags, false)]
    [InlineData(71u, NetworkSensor.TunnelTypeNone, FilterFlags, false)]
    public void IsEligiblePhysicalAdapter_numerico_aplica_mesmas_regras_de_elegibilidade(
        uint type,
        uint tunnelType,
        byte flags,
        bool expected)
    {
        Assert.Equal(expected, NetworkSensor.IsEligiblePhysicalAdapter(type, tunnelType, flags));

        var sample = PhysicalAdapter(1, "Adaptador", 0, 0, flags: flags, type: type, tunnelType: tunnelType);
        Assert.Equal(expected, NetworkSensor.IsEligiblePhysicalAdapter(sample));
    }

    [Fact]
    public void Read_remove_baseline_de_adaptador_desconectado_e_reinicia_ao_reconectar()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples =
            [
                PhysicalAdapter(1, "Wi-Fi", 1_000, 500),
                PhysicalAdapter(2, "Ethernet", 2_000, 1_000, type: 6),
            ],
        };
        var sensor = new NetworkSensor(api, () => nowMs);
        _ = sensor.Read();

        // Ethernet desaparece da lista -> baseline de LUID 2 deve ser podada
        nowMs = 2_000;
        api.Samples = [PhysicalAdapter(1, "Wi-Fi", 1_000 + 100_000, 500 + 50_000)];
        var onlyWifi = sensor.Read();
        Assert.True(onlyWifi.IsAvailable);
        Assert.Equal(100_000, onlyWifi.DownloadBytesPerSec, precision: 1);
        Assert.Equal(50_000, onlyWifi.UploadBytesPerSec, precision: 1);
        Assert.Equal("Wi-Fi", onlyWifi.AdapterName);

        // Ethernet retorna com contadores muito maiores -> como a baseline foi podada, não gera pico falso
        nowMs = 3_000;
        api.Samples =
        [
            PhysicalAdapter(1, "Wi-Fi", 1_000 + 200_000, 500 + 100_000),
            PhysicalAdapter(2, "Ethernet", 9_000_000, 4_000_000, type: 6),
        ];
        var returned = sensor.Read();
        Assert.True(returned.IsAvailable);
        Assert.Equal(100_000, returned.DownloadBytesPerSec, precision: 1);
        Assert.Equal(50_000, returned.UploadBytesPerSec, precision: 1);
    }

    [Fact]
    public void Read_filtra_loopback_tuneis_filtros_ndis_e_interfaces_nao_fisicas()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples =
            [
                PhysicalAdapter(1, "Wi-Fi", 1000, 500, flags: PhysicalFlags, type: 71),
                PhysicalAdapter(2, "Wi-Fi-WFP Filter", 1000, 500, flags: FilterFlags, type: 71),
                PhysicalAdapter(3, "Loopback Pseudo-Interface 1", 999999, 999999, flags: PhysicalFlags, type: NetworkSensor.IfTypeSoftwareLoopback),
                PhysicalAdapter(4, "VPN Tunnel", 888888, 888888, flags: PhysicalFlags, type: NetworkSensor.IfTypeTunnel),
                PhysicalAdapter(5, "WireGuard", 777777, 777777, flags: PhysicalFlags, type: 53, tunnelType: 1),
                PhysicalAdapter(6, "vEthernet (WSL)", 666666, 666666, flags: VirtualFlags, type: 6),
            ],
        };
        var sensor = new NetworkSensor(api, () => nowMs);
        _ = sensor.Read();

        nowMs = 2_000;
        api.Samples =
        [
            PhysicalAdapter(1, "Wi-Fi", 1000 + 204_800, 500 + 51_200, flags: PhysicalFlags, type: 71),
            PhysicalAdapter(2, "Wi-Fi-WFP Filter", 1000 + 204_800, 500 + 51_200, flags: FilterFlags, type: 71),
            PhysicalAdapter(3, "Loopback Pseudo-Interface 1", 999999 + 10_000_000, 999999 + 10_000_000, flags: PhysicalFlags, type: NetworkSensor.IfTypeSoftwareLoopback),
            PhysicalAdapter(4, "VPN Tunnel", 888888 + 10_000_000, 888888 + 10_000_000, flags: PhysicalFlags, type: NetworkSensor.IfTypeTunnel),
            PhysicalAdapter(5, "WireGuard", 777777 + 10_000_000, 777777 + 10_000_000, flags: PhysicalFlags, type: 53, tunnelType: 1),
            PhysicalAdapter(6, "vEthernet (WSL)", 666666 + 10_000_000, 666666 + 10_000_000, flags: VirtualFlags, type: 6),
        ];

        var reading = sensor.Read();
        Assert.True(reading.IsAvailable);
        Assert.Equal(204_800, reading.DownloadBytesPerSec, precision: 1);
        Assert.Equal(51_200, reading.UploadBytesPerSec, precision: 1);
        Assert.Equal("Wi-Fi", reading.AdapterName);
        Assert.Equal(["Wi-Fi"], sensor.ListAdapters());
    }

    [Fact]
    public void Read_protege_contra_reset_de_contador_sem_underflow()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples = [PhysicalAdapter(10, "Ethernet", inOctets: 50_000_000, outOctets: 20_000_000, type: 6)],
        };
        var sensor = new NetworkSensor(api, () => nowMs);
        _ = sensor.Read();

        // Driver reiniciou e os contadores voltaram para valores menores
        nowMs = 2_000;
        api.Samples = [PhysicalAdapter(10, "Ethernet", inOctets: 5_000, outOctets: 1_000, type: 6)];
        var afterReset = sensor.Read();
        Assert.True(afterReset.IsAvailable);
        Assert.Equal(0, afterReset.DownloadBytesPerSec);
        Assert.Equal(0, afterReset.UploadBytesPerSec);

        // Próxima leitura volta a medir normalmente a partir da nova base
        nowMs = 3_000;
        api.Samples = [PhysicalAdapter(10, "Ethernet", inOctets: 5_000 + 102_400, outOctets: 1_000 + 25_600, type: 6)];
        var recovered = sensor.Read();
        Assert.Equal(102_400, recovered.DownloadBytesPerSec, precision: 1);
        Assert.Equal(25_600, recovered.UploadBytesPerSec, precision: 1);
    }

    [Fact]
    public void Read_descarta_lacuna_de_suspensao_acima_do_limite_e_reinicia_base()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples = [PhysicalAdapter(10, "Wi-Fi", inOctets: 100_000, outOctets: 50_000)],
        };
        var sensor = new NetworkSensor(api, () => nowMs);
        _ = sensor.Read();

        // Lacuna de 30 s (ex.: notebook suspendeu)
        nowMs = 31_000;
        api.Samples = [PhysicalAdapter(10, "Wi-Fi", inOctets: 500_000_000, outOctets: 100_000_000)];
        var wake = sensor.Read();
        Assert.True(wake.IsAvailable);
        Assert.Equal(0, wake.DownloadBytesPerSec);
        Assert.Equal(0, wake.UploadBytesPerSec);

        // 1 s após acordar mede corretamente sem pico residual
        nowMs = 32_000;
        api.Samples = [PhysicalAdapter(10, "Wi-Fi", inOctets: 500_000_000 + 1_048_576, outOctets: 100_000_000 + 524_288)];
        var normal = sensor.Read();
        Assert.Equal(1_048_576, normal.DownloadBytesPerSec, precision: 1);
        Assert.Equal(524_288, normal.UploadBytesPerSec, precision: 1);
    }

    [Fact]
    public void Read_degrada_para_indisponivel_quando_adaptadores_estao_desconectados_ou_api_falha()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples =
            [
                PhysicalAdapter(10, "Wi-Fi", 100, 100, operStatus: 2), // Down
                PhysicalAdapter(11, "Ethernet", 100, 100, operStatus: NetworkSensor.IfOperStatusUp, flags: PhysicalFlags | NetworkSensor.FlagNotMediaConnected),
            ],
        };
        var sensor = new NetworkSensor(api, () => nowMs);

        var disconnected = sensor.Read();
        Assert.False(disconnected.IsAvailable);
        Assert.True(double.IsNaN(disconnected.DownloadBytesPerSec));
        Assert.True(double.IsNaN(disconnected.UploadBytesPerSec));
        Assert.Null(disconnected.AdapterName);
        Assert.Equal("Rede: indisponível", NetworkFormatter.FormatFlyoutLine(disconnected));
        Assert.Equal("Rede: indisponível", NetworkFormatter.FormatAccessiblePillText(disconnected));

        var pillState = PillState.From(SnapWithNetwork(disconnected));
        Assert.Null(pillState.NetDown);
        Assert.Null(pillState.NetUp);
        Assert.Equal("Rede: indisponível", PillForm.RowName(PillMetric.Network, pillState, null, false));

        api.ThrowOnRead = true;
        var onError = sensor.Read();
        Assert.False(onError.IsAvailable);
    }

    [Fact]
    public void Read_agrega_multiplos_adaptadores_em_automatico_e_isola_quando_fixado()
    {
        long nowMs = 1_000;
        var api = new FakeNetworkApi
        {
            Samples =
            [
                PhysicalAdapter(1, "Wi-Fi", 1_000, 1_000),
                PhysicalAdapter(2, "Ethernet", 2_000, 2_000, type: 6),
            ],
        };
        var sensor = new NetworkSensor(api, () => nowMs);
        _ = sensor.Read();

        nowMs = 2_000;
        api.Samples =
        [
            PhysicalAdapter(1, "Wi-Fi", 1_000 + 2_000_000, 1_000 + 500_000),
            PhysicalAdapter(2, "Ethernet", 2_000 + 3_000_000, 2_000 + 1_000_000, type: 6),
        ];

        var aggregated = sensor.Read();
        Assert.True(aggregated.IsAvailable);
        Assert.Equal(5_000_000, aggregated.DownloadBytesPerSec, precision: 1);
        Assert.Equal(1_500_000, aggregated.UploadBytesPerSec, precision: 1);
        Assert.Equal("Ethernet (+1)", aggregated.AdapterName);

        // Fixar somente Wi-Fi reinicia a base e isola o tráfego
        sensor.SetPreferredAdapter("Wi-Fi");
        var pinnedFirst = sensor.Read();
        Assert.True(pinnedFirst.IsAvailable);
        Assert.Equal(0, pinnedFirst.DownloadBytesPerSec);
        Assert.Equal("Wi-Fi", pinnedFirst.AdapterName);

        nowMs = 3_000;
        api.Samples =
        [
            PhysicalAdapter(1, "Wi-Fi", 1_000 + 2_000_000 + 500_000, 1_000 + 500_000 + 100_000),
            PhysicalAdapter(2, "Ethernet", 2_000 + 3_000_000 + 9_000_000, 2_000 + 1_000_000 + 9_000_000, type: 6),
        ];
        var pinnedSecond = sensor.Read();
        Assert.Equal(500_000, pinnedSecond.DownloadBytesPerSec, precision: 1);
        Assert.Equal(100_000, pinnedSecond.UploadBytesPerSec, precision: 1);
        Assert.Equal("Wi-Fi", pinnedSecond.AdapterName);

        // Voltar para Automático aceita tanto null quanto "Automático"
        sensor.SetPreferredAdapter("Automático");
        Assert.Null(sensor.PreferredAdapter);
    }

    [Fact]
    public void SensorService_omite_Network_quando_superficies_estao_ocultas_e_nao_chama_api()
    {
        // Sem monitor, sem flyout e sem rede na pílula -> SensorDemand.Network ausente
        Assert.False(SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false).HasFlag(SensorDemand.Network));
        Assert.False(SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsNetwork: false).HasFlag(SensorDemand.Network));

        // Com rede opt-in na pílula, flyout ou monitor -> SensorDemand.Network presente
        Assert.True(SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsNetwork: true).HasFlag(SensorDemand.Network));
        Assert.True(SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: true, pillShowsNetwork: false).HasFlag(SensorDemand.Network));
        Assert.True(SensorService.ComputeDemand(monitorVisible: true, pillVisible: false, flyoutActive: false, pillShowsNetwork: false).HasFlag(SensorDemand.Network));

        // Loop em segundo plano sem SensorDemand.Network faz ZERO chamadas à INetworkApi
        var netApi = new FakeNetworkApi
        {
            Samples = [PhysicalAdapter(1, "Wi-Fi", 1000, 1000)],
        };
        var netSensor = new NetworkSensor(netApi, () => 1_000);
        var batSensor = new BatterySensor(new StubBatteryApi());
        using var firstPublished = new ManualResetEventSlim(false);
        using var service = new SensorService(
            readSnapshot: (_, _) => new Snapshot(10, 2.0, 90, 5, 5, 0, 0, 4, 16, 1, 0, 0, 100, [50.0]),
            initialDemand: SensorDemand.ActiveCadence | SensorDemand.Disk,
            onSnapshot: _ => firstPublished.Set(),
            battery: batSensor,
            network: netSensor);

        Assert.True(firstPublished.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, netApi.ReadCount);
        Assert.Null(service.Latest?.Network);

        // Ativar SensorDemand.Network acorda e coleta pela INetworkApi
        using var networkPublished = new ManualResetEventSlim(false);
        service.SnapshotUpdated += s =>
        {
            if (s.Network is not null) networkPublished.Set();
        };
        service.SetDemand(SensorDemand.ActiveCadence | SensorDemand.Network);
        Assert.True(networkPublished.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(netApi.ReadCount > 0);
        Assert.True(service.Latest?.Network?.IsAvailable);
    }

    [Fact]
    public void FormatCompactPillRate_e_PillForm_RowName_e_HasVisibleChange_funcionam_com_rede()
    {
        Assert.Equal("0K", NetworkFormatter.FormatCompactPillRate(0));
        Assert.Equal("850K", NetworkFormatter.FormatCompactPillRate(850 * 1024));
        Assert.Equal("1,2M", NetworkFormatter.FormatCompactPillRate(1.2 * 1024 * 1024));
        Assert.Equal("12M", NetworkFormatter.FormatCompactPillRate(12.4 * 1024 * 1024));
        Assert.Equal("1,5G", NetworkFormatter.FormatCompactPillRate(1.5 * 1024 * 1024 * 1024));

        var s1 = PillState.From(SnapWithNetwork(new NetworkTelemetry(true, 12.4 * 1024 * 1024, 1.2 * 1024 * 1024, "Wi-Fi")));
        Assert.Equal("↓12M", s1.NetDown);
        Assert.Equal("↑1,2M", s1.NetUp);
        Assert.Equal("Rede: download 12,4 MB/s, upload 1,2 MB/s, Wi-Fi", PillForm.RowName(PillMetric.Network, s1, null, false));

        var s2 = PillState.From(SnapWithNetwork(new NetworkTelemetry(true, 25.0 * 1024 * 1024, 1.2 * 1024 * 1024, "Wi-Fi")));
        // Sem PillMetric.Network na pílula padrão, mudança de rede não redesenha a pílula
        Assert.False(PillForm.HasVisibleChange(s1, s2, PillMetrics.Default, MetricThresholds.Default));
        // Com PillMetric.Network ativo, mudança dispara redesenho
        Assert.True(PillForm.HasVisibleChange(s1, s2, [PillMetric.Temp, PillMetric.Network], MetricThresholds.Default));
    }

    [Theory]
    [InlineData(Orientation.Vertical, 1f)]
    [InlineData(Orientation.Vertical, 1.5f)]
    [InlineData(Orientation.Vertical, 2f)]
    [InlineData(Orientation.Horizontal, 1f)]
    [InlineData(Orientation.Horizontal, 1.5f)]
    [InlineData(Orientation.Horizontal, 2f)]
    public void PillLayout_inclui_slot_de_rede_sem_sobreposicao_em_100_a_200_dpi(Orientation orientation, float scale)
    {
        var metrics = PillMetrics.All;
        var (size, items) = PillLayout.Compute(orientation, scale, metrics);
        int netIdx = Array.IndexOf(metrics, PillMetric.Network);
        Assert.True(netIdx >= 0);

        var netItem = items[netIdx];
        Assert.Null(netItem.Meter);
        Assert.True(new Rectangle(Point.Empty, size).Contains(netItem.Row));
        Assert.True(netItem.Row.Contains(netItem.Value));
        Assert.True(netItem.Value.Width >= (int)Math.Round(34 * scale));
        Assert.True(netItem.Value.Height >= (int)Math.Round(26 * scale));
    }

    [Fact]
    public void ComputeAutoRateScaleMax_ajusta_escala_para_kb_mb_e_gb()
    {
        const double kb = 1024.0;
        const double mb = 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;

        Assert.Equal(100 * kb, MainForm.ComputeAutoRateScaleMax([]));
        Assert.Equal(100 * kb, MainForm.ComputeAutoRateScaleMax([10 * kb, 80 * kb]));
        Assert.Equal(500 * kb, MainForm.ComputeAutoRateScaleMax([300 * kb]));
        Assert.Equal(2 * mb, MainForm.ComputeAutoRateScaleMax([1.5 * mb]));
        Assert.Equal(25 * mb, MainForm.ComputeAutoRateScaleMax([12.4 * mb]));
        Assert.Equal(2 * gb, MainForm.ComputeAutoRateScaleMax([1.2 * gb]));
    }

    [Fact]
    public void SettingsStore_persiste_e_higieniza_NetworkAdapter_inclusive_no_backup_portavel()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"thermobook-net-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);

            store.Save(new Settings(NetworkAdapter: "Wi-Fi"));
            Assert.Equal("Wi-Fi", store.Load().NetworkAdapter);

            // "Automático" ou espaços normalizam para null
            store.Save(new Settings(NetworkAdapter: "  Automático  "));
            Assert.Null(store.Load().NetworkAdapter);

            // Backup portável preserva e higieniza NetworkAdapter
            var backupJson = SettingsStore.SerializePortableBackup(new Settings(NetworkAdapter: "Ethernet"), "1.0.0");
            Assert.True(SettingsStore.TryParsePortableBackup(backupJson, out var parsed, out var error));
            Assert.Null(error);
            var merged = SettingsStore.MergePortableSettings(new Settings(), parsed!.Settings);
            Assert.Equal("Ethernet", merged.NetworkAdapter);

            var sanitizedAuto = SettingsStore.SanitizePortableSettings(new PortableSettings(NetworkAdapter: "automático"));
            Assert.Null(sanitizedAuto.NetworkAdapter);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Detalhes_exibem_rede_ativa_ou_indisponivel_e_omitem_antes_da_primeira_leitura()
    {
        var activeSnap = SnapWithNetwork(new NetworkTelemetry(true, 12.4 * 1024 * 1024, 1.2 * 1024 * 1024, "Wi-Fi"));
        var active = FlyoutText.Lines(activeSnap, null, false);
        Assert.Contains(active, l => l.Text == "Rede: ↓ 12,4 MB/s · ↑ 1,2 MB/s · Wi-Fi");
        var activeModel = DetailModel.From(activeSnap, null, false, "");
        Assert.Contains(activeModel.Infos, i => i is { Label: "Rede", Value: "↓ 12,4 MB/s · ↑ 1,2 MB/s · Wi-Fi" });

        var unread = SnapWithNetwork(null);
        Assert.DoesNotContain(FlyoutText.Lines(unread, null, false), l => l.Text.StartsWith("Rede", StringComparison.Ordinal));
        Assert.DoesNotContain(DetailModel.From(unread, null, false, "").Infos, i => i.Label == "Rede");

        var unavailableSnap = SnapWithNetwork(NetworkTelemetry.Unavailable);
        var unavailable = FlyoutText.Lines(unavailableSnap, null, false);
        Assert.Contains(unavailable, l => l.Text == "Rede: indisponível");
        var unavailableModel = DetailModel.From(unavailableSnap, null, false, "");
        Assert.Contains(unavailableModel.Infos, i => i is { Label: "Rede", Value: "indisponível" });
    }

    [Fact]
    public void Lista_de_adaptadores_e_lida_na_thread_de_sensores_e_so_quando_pedida()
    {
        var api = new FakeNetworkApi { Samples = [PhysicalAdapter(1, "Wi-Fi", 0, 0), PhysicalAdapter(2, "Ethernet", 0, 0, operStatus: 2)] };
        using var published = new ManualResetEventSlim(false);
        using var listed = new ManualResetEventSlim(false);
        IReadOnlyList<string>? names = null;
        string? thread = null;
        using var service = new SensorService(
            readSnapshot: (_, _) => SnapWithNetwork(null),
            onSnapshot: _ => published.Set(),
            battery: new BatterySensor(new StubBatteryApi()),
            network: new NetworkSensor(api, () => 1_000));
        service.NetworkAdaptersListed += list =>
        {
            names = list;
            thread = Thread.CurrentThread.Name;
            listed.Set();
        };
        Assert.True(published.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, api.ReadCount);

        service.RequestNetworkAdapters();

        Assert.True(listed.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(["Ethernet", "Wi-Fi"], names);
        Assert.Equal("ThermoBook sensores", thread);
        Assert.Equal(1, api.ReadCount);
    }

    [Fact]
    public void Cor_da_rede_nao_repete_nem_lembra_as_cores_de_temperatura()
    {
        Color[] others = [Theme.TempOk, Theme.TempWarm, Theme.TempHot, Theme.Cpu, Theme.Gpu, Theme.Ram, Theme.Disk];
        Assert.All(others, c => Assert.True(
            Math.Abs(c.R - Theme.Network.R) + Math.Abs(c.G - Theme.Network.G) + Math.Abs(c.B - Theme.Network.B) >= 120, $"{c}"));
    }

    private sealed class StubBatteryApi : IBatteryApi
    {
        public IReadOnlyList<string> EnumerateBatteryDevices() => [];
        public IBatteryDevice? OpenDevice(string devicePath) => null;
        public SystemPowerFallback ReadSystemPowerStatus() => new(false, double.NaN, true, false, -1);
    }
}
