using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class NetworkSensorTests
{
    private sealed class FakeNetworkApi : INetworkApi
    {
        public IReadOnlyList<NetworkInterfaceSample> Interfaces { get; set; } = [];
        public bool ThrowOnRead { get; set; }

        public IReadOnlyList<NetworkInterfaceSample> ReadInterfaces()
        {
            if (ThrowOnRead) throw new InvalidOperationException("Falha simulada");
            return Interfaces;
        }
    }

    private static NetworkInterfaceSample Physical(string name, ulong inBytes, ulong outBytes, bool up = true) =>
        new(name, name, IfType: 71, IsOperational: up, IsHardwareInterface: true, IsFilterInterface: false, InOctets: inBytes, OutOctets: outBytes);

    [Fact]
    public void NetworkSensor_calcula_delta_filtra_virtuais_e_ignora_reset_ou_gap_de_suspensao()
    {
        var api = new FakeNetworkApi();
        double nowSec = 100.0;
        var sensor = new NetworkSensor(api, () => nowSec);

        api.Interfaces =
        [
            Physical("Wi-Fi", 1_000_000, 500_000),
            new("Loopback", "Loopback", IfType: 24, IsOperational: true, IsHardwareInterface: false, IsFilterInterface: false, InOctets: 99_999_999, OutOctets: 99_999_999),
            new("Filtro Virtual", "Filtro Virtual", IfType: 6, IsOperational: true, IsHardwareInterface: true, IsFilterInterface: true, InOctets: 88_888_888, OutOctets: 88_888_888),
        ];

        // Primeira leitura estabelece baseline (0 B/s).
        var first = sensor.Read();
        Assert.True(first.Available);
        Assert.Equal("Wi-Fi", first.AdapterName);
        Assert.Equal(0, first.DownloadBytesPerSec);
        Assert.Equal(0, first.UploadBytesPerSec);
        Assert.Equal(["Wi-Fi"], first.AvailableAdapters);

        // 2 segundos depois: +2 MB down, +500 KB up -> 1 MB/s down, 250 KB/s up.
        nowSec += 2.0;
        api.Interfaces = [Physical("Wi-Fi", 1_000_000 + 2_000_000, 500_000 + 500_000)];
        var second = sensor.Read();
        Assert.True(second.Available);
        Assert.Equal(1_000_000, second.DownloadBytesPerSec, precision: 1);
        Assert.Equal(250_000, second.UploadBytesPerSec, precision: 1);

        // Reset de contador (octets menores que o anterior) não gera número negativo nem pico falso.
        nowSec += 1.0;
        api.Interfaces = [Physical("Wi-Fi", 100_000, 50_000)];
        var afterReset = sensor.Read();
        Assert.True(afterReset.Available);
        Assert.Equal(0, afterReset.DownloadBytesPerSec);
        Assert.Equal(0, afterReset.UploadBytesPerSec);

        // Gap > 10 s (ex.: suspensão do notebook) reinicia baseline sem pico falso.
        nowSec += 30.0;
        api.Interfaces = [Physical("Wi-Fi", 100_000 + 50_000_000, 50_000 + 10_000_000)];
        var afterSleep = sensor.Read();
        Assert.True(afterSleep.Available);
        Assert.Equal(0, afterSleep.DownloadBytesPerSec);
        Assert.Equal(0, afterSleep.UploadBytesPerSec);
    }

    [Fact]
    public void NetworkSensor_fixa_adaptador_e_faz_fallback_para_automatico_se_desconectado()
    {
        var api = new FakeNetworkApi
        {
            Interfaces =
            [
                Physical("Ethernet", 1_000, 1_000),
                Physical("Wi-Fi", 2_000, 2_000),
            ],
        };
        double nowSec = 10.0;
        var sensor = new NetworkSensor(api, () => nowSec) { SelectedAdapter = "Ethernet" };

        var s1 = sensor.Read();
        Assert.Equal("Ethernet", s1.AdapterName);

        nowSec += 1.0;
        api.Interfaces =
        [
            Physical("Ethernet", 1_000 + 500_000, 1_000 + 100_000),
            Physical("Wi-Fi", 2_000 + 9_000_000, 2_000 + 9_000_000),
        ];
        var s2 = sensor.Read();
        Assert.Equal("Ethernet", s2.AdapterName);
        Assert.Equal(500_000, s2.DownloadBytesPerSec, precision: 1);

        // Se Ethernet cair, cai graciosamente no Wi-Fi ativo.
        nowSec += 1.0;
        api.Interfaces = [Physical("Wi-Fi", 11_002_000, 11_002_000)];
        var fallback = sensor.Read();
        Assert.True(fallback.Available);
        Assert.Equal("Wi-Fi", fallback.AdapterName);
    }

    [Fact]
    public void NetworkFormatter_formata_KB_MB_GB_pilula_e_flyout()
    {
        Assert.Equal("512 KB/s", NetworkFormatter.FormatRate(512 * 1024));
        Assert.Contains("MB/s", NetworkFormatter.FormatRate(3.5 * 1024 * 1024));
        Assert.Contains("GB/s", NetworkFormatter.FormatRate(1.2 * 1024 * 1024 * 1024));
        Assert.Equal("–", NetworkFormatter.FormatRate(double.NaN));

        Assert.StartsWith("↓", NetworkFormatter.FormatCompactPill("↓", 500 * 1024));
        Assert.EndsWith("K", NetworkFormatter.FormatCompactPill("↓", 500 * 1024));
        Assert.EndsWith("M", NetworkFormatter.FormatCompactPill("↑", 12 * 1024 * 1024));

        var net = new NetworkTelemetry(true, 2 * 1024 * 1024, 512 * 1024, "Wi-Fi", ["Wi-Fi"]);
        string flyoutLine = NetworkFormatter.FormatFlyoutLine(net);
        Assert.Contains("Rede:", flyoutLine);
        Assert.Contains("Wi-Fi", flyoutLine);
        Assert.Equal("Rede: indisponível", NetworkFormatter.FormatFlyoutLine(null));
    }

    [Fact]
    public void SensorService_ComputeDemand_ativa_Network_apenas_quando_Monitor_Flyout_ou_Pilula_pede()
    {
        var idle = SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false);
        Assert.False(idle.HasFlag(SensorDemand.Network));

        var pillWithoutNet = SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsNetwork: false);
        Assert.False(pillWithoutNet.HasFlag(SensorDemand.Network));

        var pillWithNet = SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsNetwork: true);
        Assert.True(pillWithNet.HasFlag(SensorDemand.Network));

        var monitor = SensorService.ComputeDemand(monitorVisible: true, pillVisible: false, flyoutActive: false);
        Assert.True(monitor.HasFlag(SensorDemand.Network));

        var flyout = SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: true);
        Assert.True(flyout.HasFlag(SensorDemand.Network));
    }

    [Fact]
    public void PillState_FlyoutText_e_MainForm_exibem_telemetria_de_rede()
    {
        var net = new NetworkTelemetry(true, 2 * 1024 * 1024, 512 * 1024, "Wi-Fi", ["Wi-Fi"]);
        var snap = new Snapshot(25, 2.5, 90, 10, 10, 0, 1e9, 8e9, 16e9, 10, 0, 0, 100e9, [55], Network: net);

        var st = PillState.From(snap);
        Assert.True(st.NetAvailable);
        Assert.NotNull(st.NetDown);
        Assert.NotNull(st.NetUp);
        Assert.Contains("Rede: download", PillForm.RowName(PillMetric.Network, st, mode: null, background: false));

        var lines = FlyoutText.Lines(snap, mode: null, background: false);
        Assert.Contains(lines, l => l.Text.StartsWith("Rede:", StringComparison.Ordinal) && l.Text.Contains("Wi-Fi"));

        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        form.Push(snap);
        Assert.Equal(7, form.AllCardHeaders.Length);
        Assert.Equal("Rede", form.AllCardHeaders[^1].FullTitle);
    }
}
