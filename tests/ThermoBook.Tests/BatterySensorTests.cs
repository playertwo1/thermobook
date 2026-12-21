using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class BatterySensorTests
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static Snapshot BaseSnapshot(BatteryTelemetry? battery = null) =>
        new(CpuUse: 18, CpuGHz: 2.4, CpuPerf: 100,
            Gpu: 7, Gpu3D: 6, GpuVideo: 1, GpuMem: 1e9,
            RamUsed: 8e9, RamTotal: 16e9,
            DiskActive: 4, DiskRead: 1e6, DiskWrite: 2e6, CFree: 200e9,
            Temps: [56], GpuTemp: null, Battery: battery);

    private sealed class FakeBatteryDevice(
        Func<uint> getTag,
        Func<uint, BatteryStaticInfo?> getInfo,
        Func<uint, BatteryDynamicStatus?> getStatus) : IBatteryDevice
    {
        public int TagQueries { get; private set; }
        public int InfoQueries { get; private set; }
        public int StatusQueries { get; private set; }
        public int DisposeCalls { get; private set; }

        public bool TryQueryTag(out uint tag)
        {
            TagQueries++;
            tag = getTag();
            return tag != BatterySensor.BatteryTagInvalid;
        }

        public bool TryQueryInformation(uint tag, out BatteryStaticInfo info)
        {
            InfoQueries++;
            var res = getInfo(tag);
            if (res is { } value)
            {
                info = value;
                return true;
            }
            info = default;
            return false;
        }

        public bool TryQueryStatus(uint tag, out BatteryDynamicStatus status)
        {
            StatusQueries++;
            var res = getStatus(tag);
            if (res is { } value)
            {
                status = value;
                return true;
            }
            status = default;
            return false;
        }

        public void Dispose() => DisposeCalls++;
    }

    private sealed class FakeBatteryApi : IBatteryApi
    {
        public IReadOnlyList<string> DevicePaths { get; set; } = [];
        public Func<string, IBatteryDevice?> OpenDeviceFunc { get; set; } = _ => null;
        public SystemPowerFallback Fallback { get; set; } = new(false, double.NaN, true, false, -1);
        public bool ThrowOnEnumerate { get; set; }
        public int LastEnumerateThreadId { get; private set; }

        public IReadOnlyList<string> EnumerateBatteryDevices()
        {
            LastEnumerateThreadId = Environment.CurrentManagedThreadId;
            if (ThrowOnEnumerate) throw new SEHException("Falha simulada de SetupAPI");
            return DevicePaths;
        }

        public IBatteryDevice? OpenDevice(string devicePath) => OpenDeviceFunc(devicePath);

        public SystemPowerFallback ReadSystemPowerStatus() => Fallback;
    }

    [Theory]
    [InlineData(18.4, "+18,4 W")]
    [InlineData(-12.5, "-12,5 W")]
    [InlineData(0.0, "0,0 W")]
    [InlineData(-0.02, "0,0 W")]
    [InlineData(0.04, "0,0 W")]
    public void FormatWatts_formata_sinal_de_carga_descarga_e_evita_zero_negativo(double watts, string expected)
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            Assert.Equal(expected, BatteryFormatter.FormatWatts(watts));
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void Read_normaliza_sinal_de_taxa_quando_firmware_reporta_positivo_em_descarga()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["\\\\?\\acpi#pnp0c0a#0"],
            Fallback = new(HasBattery: true, Percent: 74, Plugged: false, Charging: false, SecondsLeft: 7500),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => 1,
                getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 76000, FullChargedCapacity: 68400, CycleCount: 142),
                getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 50600, Voltage: 15200, Rate: 12500))
        };

        var sensor = new BatterySensor(api);
        var reading = sensor.Read();

        Assert.True(reading.HasBattery);
        Assert.Equal(74, reading.Percent);
        Assert.False(reading.Plugged);
        Assert.False(reading.Charging);
        Assert.Equal(-12.5, reading.PowerWatts);
        Assert.Equal(50.6, reading.RemainingWh);
        Assert.Equal(68.4, reading.FullChargedWh);
        Assert.Equal(76.0, reading.DesignWh);
        Assert.Equal(90.0, reading.HealthPercent);
        Assert.Equal(142u, reading.CycleCount);
    }

    [Fact]
    public void Read_trata_sentinelas_de_taxa_e_capacidade_desconhecidas_e_suprime_ciclos_zero()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["\\\\?\\acpi#pnp0c0a#0"],
            Fallback = new(HasBattery: true, Percent: 85, Plugged: true, Charging: false, SecondsLeft: -1),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => 2,
                getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 60000, FullChargedCapacity: 54000, CycleCount: 0),
                getStatus: _ => new BatteryDynamicStatus(
                    BatterySensor.BatteryPowerOnLine,
                    Capacity: BatterySensor.BatteryUnknownCapacity,
                    Voltage: 12000,
                    Rate: BatterySensor.BatteryUnknownRate))
        };

        var sensor = new BatterySensor(api);
        var reading = sensor.Read();

        Assert.True(reading.HasBattery);
        Assert.Equal(85, reading.Percent);
        Assert.Null(reading.PowerWatts);
        Assert.Null(reading.RemainingWh);
        Assert.Equal(54.0, reading.FullChargedWh);
        Assert.Equal(90.0, reading.HealthPercent);
        Assert.Null(reading.CycleCount);

        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            string detail = MainForm.BatteryText(reading);
            Assert.Contains("Na tomada", detail);
            Assert.Contains("Saúde 90%", detail);
            Assert.DoesNotMatch(@" W(?!h)", detail); // sem potência; "54,0 Wh" da capacidade cheia continua permitido
            Assert.DoesNotContain("ciclo", detail);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void Read_ignora_wh_e_watts_quando_capacidade_e_relativa()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["\\\\?\\acpi#pnp0c0a#0"],
            Fallback = new(HasBattery: true, Percent: 60, Plugged: false, Charging: false, SecondsLeft: 3600),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => 1,
                getInfo: _ => new BatteryStaticInfo(BatterySensor.BatteryCapacityRelative, DesignedCapacity: 100, FullChargedCapacity: 100, CycleCount: 0),
                getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 60, Voltage: 11000, Rate: -10))
        };

        var reading = new BatterySensor(api).Read();

        Assert.True(reading.HasBattery);
        Assert.Equal(60, reading.Percent);
        Assert.Null(reading.PowerWatts);
        Assert.Null(reading.RemainingWh);
        Assert.Null(reading.FullChargedWh);
        Assert.Null(reading.HealthPercent);
    }

    [Fact]
    public void Read_faz_cache_de_propriedades_estaticas_por_tag_e_atualiza_ao_trocar_tag_ou_expirar_intervalo()
    {
        DateTime now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        uint currentTag = 10;
        uint currentFullMwh = 60000;
        int rateMw = -9000;
        int infoQueries = 0;
        int statusQueries = 0;

        var api = new FakeBatteryApi
        {
            DevicePaths = ["\\\\?\\acpi#pnp0c0a#0"],
            Fallback = new(HasBattery: true, Percent: 70, Plugged: false, Charging: false, SecondsLeft: 5000),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => currentTag,
                getInfo: _ =>
                {
                    infoQueries++;
                    return new BatteryStaticInfo(0x80000000, DesignedCapacity: 60000, FullChargedCapacity: currentFullMwh, CycleCount: 50);
                },
                getStatus: _ =>
                {
                    statusQueries++;
                    return new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 42000, Voltage: 15000, Rate: rateMw);
                })
        };

        var sensor = new BatterySensor(api, staticRefreshInterval: TimeSpan.FromMinutes(5), utcNow: () => now);

        // 1ª leitura: consulta estática + dinâmica.
        var r1 = sensor.Read();
        Assert.Equal(1, infoQueries);
        Assert.Equal(1, statusQueries);
        Assert.Equal(-9.0, r1.PowerWatts);
        Assert.Equal(60.0, r1.FullChargedWh);

        // 2ª leitura dentro da janela: reutiliza cache estático, atualiza taxa dinâmica.
        now = now.AddSeconds(1);
        rateMw = -14500;
        var r2 = sensor.Read();
        Assert.Equal(1, infoQueries);
        Assert.Equal(2, statusQueries);
        Assert.Equal(-14.5, r2.PowerWatts);

        // Troca de BatteryTag: invalida cache e relê propriedades estáticas imediatamente.
        currentTag = 11;
        currentFullMwh = 57000;
        var r3 = sensor.Read();
        Assert.Equal(2, infoQueries);
        Assert.Equal(57.0, r3.FullChargedWh);
        Assert.Equal(95.0, r3.HealthPercent);

        // Após expirar o intervalo lento: relê propriedades estáticas mesmo com a mesma tag.
        now = now.AddMinutes(5);
        currentFullMwh = 54000;
        var r4 = sensor.Read();
        Assert.Equal(3, infoQueries);
        Assert.Equal(54.0, r4.FullChargedWh);
        Assert.Equal(90.0, r4.HealthPercent);
    }

    [Fact]
    public void Read_agrega_multiplas_baterias_somando_capacidades_e_taxas_com_sinal()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0", "bat1", "emptyBay"],
            Fallback = new(HasBattery: true, Percent: 65, Plugged: false, Charging: false, SecondsLeft: 9000),
            OpenDeviceFunc = path => path switch
            {
                "bat0" => new FakeBatteryDevice(
                    () => 1,
                    _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 40000, FullChargedCapacity: 36000, CycleCount: 120),
                    _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 20000, Voltage: 11400, Rate: -8000)),
                "bat1" => new FakeBatteryDevice(
                    () => 2,
                    _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 60000, FullChargedCapacity: 54000, CycleCount: 85),
                    _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 45000, Voltage: 11400, Rate: -4500)),
                _ => new FakeBatteryDevice(
                    () => BatterySensor.BatteryTagInvalid,
                    _ => null,
                    _ => null),
            }
        };

        var reading = new BatterySensor(api).Read();

        Assert.True(reading.HasBattery);
        Assert.Equal(65, reading.Percent);
        Assert.Equal(-12.5, reading.PowerWatts);
        Assert.Equal(65.0, reading.RemainingWh);
        Assert.Equal(90.0, reading.FullChargedWh);
        Assert.Equal(100.0, reading.DesignWh);
        Assert.Equal(90.0, reading.HealthPercent);
        Assert.Equal(120u, reading.CycleCount);
    }

    [Fact]
    public void Read_degrada_para_desktop_sem_bateria_e_faz_fallback_em_erro_nativo()
    {
        var desktopApi = new FakeBatteryApi
        {
            DevicePaths = [],
            Fallback = new(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1)
        };
        var desktop = new BatterySensor(desktopApi).Read();
        Assert.False(desktop.HasBattery);
        Assert.True(double.IsNaN(desktop.Percent));
        Assert.Null(desktop.PowerWatts);
        Assert.Equal("Sem bateria", MainForm.BatteryText(desktop));

        var failingApi = new FakeBatteryApi
        {
            ThrowOnEnumerate = true,
            Fallback = new(HasBattery: true, Percent: 52, Plugged: true, Charging: true, SecondsLeft: -1)
        };
        var fallback = new BatterySensor(failingApi).Read();
        Assert.True(fallback.HasBattery);
        Assert.Equal(52, fallback.Percent);
        Assert.True(fallback.Plugged);
        Assert.True(fallback.Charging);
        Assert.Null(fallback.PowerWatts);
        Assert.Equal("Na tomada, carregando", MainForm.BatteryText(fallback));
    }

    [Fact]
    public void FlyoutText_inclui_linha_de_bateria_quando_presente_e_omite_em_desktop()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            var bat = new BatteryTelemetry(
                HasBattery: true, Percent: 78, Plugged: false, Charging: false, SecondsLeft: 7200,
                PowerWatts: -12.5, RemainingWh: 53.4, FullChargedWh: 68.5, DesignWh: 76.0, HealthPercent: 90, CycleCount: 142);

            var withBat = FlyoutText.Lines(BaseSnapshot(bat), PowerService.ModeByName("Economia"), background: false);
            var batLine = Assert.Single(withBat, l => l.Text.StartsWith("Bateria:"));
            Assert.Equal("Bateria: 78% · -12,5 W · saúde 90%", batLine.Text);

            var noBat = new BatteryTelemetry(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1);
            Assert.DoesNotContain(FlyoutText.Lines(BaseSnapshot(noBat), null, false), l => l.Text.StartsWith("Bateria:"));
            Assert.DoesNotContain(FlyoutText.Lines(BaseSnapshot(null), null, false), l => l.Text.StartsWith("Bateria:"));
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void FormatTrayStatus_inclui_bateria_e_watts_respeitando_limite_de_127_caracteres()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            var charging = new BatteryTelemetry(
                HasBattery: true, Percent: 82, Plugged: true, Charging: true, SecondsLeft: -1,
                PowerWatts: 24.5, RemainingWh: 56.0, FullChargedWh: 68.0, DesignWh: 76.0, HealthPercent: 89, CycleCount: 88);

            var (_, tip) = TrayApp.FormatTrayStatus(BaseSnapshot(charging), "Equilibrado", null);
            Assert.Contains("Bateria 82% (+24,5 W)", tip);
            Assert.True(tip.Length <= 127);

            // Perfil muito longo + erro WMI: continua estritamente limitado a 127 caracteres.
            var (_, longTip) = TrayApp.FormatTrayStatus(BaseSnapshot(charging), new string('P', 140), "Falha WMI");
            Assert.Equal(127, longTip.Length);

            // Sem bateria: não adiciona linha de bateria.
            var noBat = new BatteryTelemetry(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1);
            var (_, desktopTip) = TrayApp.FormatTrayStatus(BaseSnapshot(noBat), "Equilibrado", null);
            Assert.DoesNotContain("Bateria", desktopTip);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void MainForm_consome_Snapshot_Battery_sem_consultar_PowerStatus_na_UI_e_renderiza_detalhes()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            var bat = new BatteryTelemetry(
                HasBattery: true, Percent: 64, Plugged: false, Charging: false, SecondsLeft: 2 * 3600 + 15 * 60,
                PowerWatts: -11.2, RemainingWh: 43.8, FullChargedWh: 68.5, DesignWh: 76.0, HealthPercent: 90, CycleCount: 142);

            using var form = new MainForm(
                _ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => [],
                readBattery: () => throw new InvalidOperationException("Não deve consultar PowerStatus na thread da UI quando Snapshot.Battery está preenchido"));
            form.Show();
            form.Push(BaseSnapshot(bat));

            Assert.Equal(0, form.PowerStatusReadCount);
            Assert.Equal("64%", form.BatteryValueText);
            Assert.Equal("Na bateria, ~2h15 restantes · -11,2 W · 43,8/68,5 Wh · Saúde 90% · 142 ciclos", form.BatteryDetailText);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void SensorService_coleta_bateria_na_thread_de_fundo_e_expoe_no_Snapshot()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 91, Plugged: true, Charging: true, SecondsLeft: -1),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                () => 1,
                _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 33),
                _ => new BatteryDynamicStatus(BatterySensor.BatteryPowerOnLine | BatterySensor.BatteryCharging, Capacity: 57300, Voltage: 16400, Rate: 19200))
        };

        using var service = new SensorService(
            readSnapshot: (_, _) => BaseSnapshot(battery: null),
            nvidia: new NvidiaSensor(() => null),
            initialDemand: SensorDemand.ActiveCadence,
            battery: new BatterySensor(api));

        Assert.True(SpinWait.SpinUntil(() => service.Latest?.Battery is { HasBattery: true }, TimeSpan.FromSeconds(10)));
        var bat = service.Latest!.Battery!;
        Assert.Equal(91, bat.Percent);
        Assert.Equal(19.2, bat.PowerWatts);
        Assert.Equal(90.0, bat.HealthPercent);
        Assert.Equal(33u, bat.CycleCount);
        Assert.NotEqual(Environment.CurrentManagedThreadId, api.LastEnumerateThreadId);
    }
}
