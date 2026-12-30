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
        public int EnumerateCalls { get; private set; }
        public int OpenDeviceCalls { get; private set; }

        public IReadOnlyList<string> EnumerateBatteryDevices()
        {
            EnumerateCalls++;
            LastEnumerateThreadId = Environment.CurrentManagedThreadId;
            if (ThrowOnEnumerate) throw new SEHException("Falha simulada de SetupAPI");
            return DevicePaths;
        }

        public IBatteryDevice? OpenDevice(string devicePath)
        {
            OpenDeviceCalls++;
            return OpenDeviceFunc(devicePath);
        }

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

    [Theory]
    [InlineData(18.4, "+18 W")]
    [InlineData(18.6, "+19 W")]
    [InlineData(-12.6, "-13 W")]
    [InlineData(0.0, "0 W")]
    [InlineData(-0.4, "0 W")]
    [InlineData(0.4, "0 W")]
    public void FormatWholeWatts_arredonda_para_watts_inteiros_e_evita_zero_negativo(double watts, string expected)
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = PtBr;
            Assert.Equal(expected, BatteryFormatter.FormatWholeWatts(watts));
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
            Assert.Contains("Bateria 82% (+24 W)", tip);
            Assert.True(tip.Length <= 127);

            // Potência próxima de zero negativo não exibe "-0 W".
            var nearZero = charging with { PowerWatts = -0.3 };
            Assert.Equal("Bateria 82% (0 W)", BatteryFormatter.FormatTraySegment(nearZero));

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

    [Fact]
    public void Read_curto_circuita_desktop_sem_enumerar_dispositivos()
    {
        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1),
            OpenDeviceFunc = _ => throw new InvalidOperationException("Não deve abrir dispositivo quando HasBattery é falso")
        };

        var sensor = new BatterySensor(api);
        var r1 = sensor.Read();
        var r2 = sensor.Read();

        Assert.False(r1.HasBattery);
        Assert.False(r2.HasBattery);
        Assert.Equal(0, api.EnumerateCalls);
        Assert.Equal(0, api.OpenDeviceCalls);
    }

    [Fact]
    public void Read_faz_cache_de_caminhos_de_dispositivos_e_re_enumera_apos_InvalidateDeviceCache()
    {
        int infoQueries = 0;
        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 80, Plugged: false, Charging: false, SecondsLeft: 6000),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => 1,
                getInfo: _ =>
                {
                    infoQueries++;
                    return new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 40);
                },
                getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 50000, Voltage: 15000, Rate: -10000))
        };

        var sensor = new BatterySensor(api);
        var r1 = sensor.Read();
        var r2 = sensor.Read();

        Assert.True(r1.HasBattery);
        Assert.True(r2.HasBattery);
        Assert.Equal(1, api.EnumerateCalls);
        Assert.Equal(1, infoQueries);

        sensor.InvalidateDeviceCache();
        var r3 = sensor.Read();

        Assert.True(r3.HasBattery);
        Assert.Equal(2, api.EnumerateCalls);
        Assert.Equal(2, infoQueries);
    }

    [Fact]
    public void Read_invalida_cache_e_tenta_novamente_uma_vez_em_falha_de_OpenDevice_ou_TryQueryTag()
    {
        string activePath = "bat0";
        bool failTagForBat1 = false;
        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 75, Plugged: false, Charging: false, SecondsLeft: 5400),
            OpenDeviceFunc = path =>
            {
                if (path != activePath) return null;
                return new FakeBatteryDevice(
                    getTag: () => path == "bat1" && failTagForBat1 ? BatterySensor.BatteryTagInvalid : 7u,
                    getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 60000, FullChargedCapacity: 54000, CycleCount: 20),
                    getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 40500, Voltage: 15000, Rate: -11000));
            }
        };

        var sensor = new BatterySensor(api);

        // 1ª leitura: enumera e coloca "bat0" em cache.
        var r1 = sensor.Read();
        Assert.Equal(-11.0, r1.PowerWatts);
        Assert.Equal(1, api.EnumerateCalls);

        // Hot-swap: "bat0" falha no OpenDevice; invalida cache, re-enumera uma vez e encontra "bat1".
        activePath = "bat1";
        api.DevicePaths = ["bat1"];
        var r2 = sensor.Read();
        Assert.Equal(-11.0, r2.PowerWatts);
        Assert.Equal(2, api.EnumerateCalls);

        // Falha no TryQueryTag em "bat1": invalida cache, re-enumera uma vez e encontra "bat2".
        failTagForBat1 = true;
        activePath = "bat2";
        api.DevicePaths = ["bat2"];
        var r3 = sensor.Read();
        Assert.Equal(-11.0, r3.PowerWatts);
        Assert.Equal(3, api.EnumerateCalls);

        // Sem dispositivos retornados após invalidar: degrada para fallback e limpa cache.
        api.DevicePaths = [];
        sensor.InvalidateDeviceCache();
        var r4 = sensor.Read();
        Assert.True(r4.HasBattery);
        Assert.Null(r4.PowerWatts);
        Assert.Equal(4, api.EnumerateCalls);
    }

    [Fact]
    public void SensorService_aplica_cooldown_de_30s_para_bateria_em_segundo_plano_e_atualiza_sob_demanda_ou_invalidacao()
    {
        long nowTicks = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc).Ticks;
        DateTime ReadNowUtc() => new(Interlocked.Read(ref nowTicks), DateTimeKind.Utc);
        void AdvanceSeconds(int seconds) => Interlocked.Add(ref nowTicks, TimeSpan.FromSeconds(seconds).Ticks);

        uint powerState = BatterySensor.BatteryDischarging;
        int rateMw = -10000;
        int snapshotCount = 0;

        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 80, Plugged: false, Charging: false, SecondsLeft: 6000),
            OpenDeviceFunc = _ => new FakeBatteryDevice(
                getTag: () => 1,
                getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 15),
                getStatus: _ => new BatteryDynamicStatus(Volatile.Read(ref powerState), Capacity: 50000, Voltage: 15000, Rate: Volatile.Read(ref rateMw)))
        };

        using var service = new SensorService(
            readSnapshot: (_, _) => BaseSnapshot(battery: null),
            nvidia: new NvidiaSensor(() => null),
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence,
            onSnapshot: _ => Interlocked.Increment(ref snapshotCount),
            battery: new BatterySensor(api, utcNow: ReadNowUtc),
            batteryBackgroundCooldown: TimeSpan.FromSeconds(30),
            utcNow: ReadNowUtc);

        // 1º ciclo sem SensorDemand.Battery: popula Snapshot.Battery inicialmente.
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref snapshotCount) >= 1, TimeSpan.FromSeconds(10)));
        Assert.NotNull(service.Latest?.Battery);
        Assert.Equal(-10.0, service.Latest!.Battery!.PowerWatts);
        Assert.Equal(1, api.OpenDeviceCalls);
        Assert.Equal(1, api.EnumerateCalls);

        // 2º ciclo dentro do cooldown de 30 s: reutiliza BatteryTelemetry em cache sem chamar IOCTL.
        AdvanceSeconds(5);
        Volatile.Write(ref rateMw, -15000);
        int beforeSecond = Volatile.Read(ref snapshotCount);
        service.Wake();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref snapshotCount) > beforeSecond, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, api.OpenDeviceCalls);
        Assert.Equal(-10.0, service.Latest!.Battery!.PowerWatts);

        // Após 30 s de cooldown: realiza nova leitura em segundo plano usando caminho em cache.
        AdvanceSeconds(26);
        int beforeCooldown = Volatile.Read(ref snapshotCount);
        service.Wake();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref snapshotCount) > beforeCooldown, TimeSpan.FromSeconds(10)));
        Assert.Equal(2, api.OpenDeviceCalls);
        Assert.Equal(1, api.EnumerateCalls);
        Assert.Equal(-15.0, service.Latest!.Battery!.PowerWatts);

        // InvalidateBatteryCache limpa cache de dispositivo e cooldown imediatamente (ex.: conectou na tomada).
        Volatile.Write(ref powerState, BatterySensor.BatteryPowerOnLine | BatterySensor.BatteryCharging);
        Volatile.Write(ref rateMw, 22000);
        int beforeInvalidate = Volatile.Read(ref snapshotCount);
        service.InvalidateBatteryCache();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref snapshotCount) > beforeInvalidate, TimeSpan.FromSeconds(10)));
        Assert.Equal(3, api.OpenDeviceCalls);
        Assert.Equal(2, api.EnumerateCalls);
        Assert.Equal(22.0, service.Latest!.Battery!.PowerWatts);

        // Com SensorDemand.Battery ativo: lê imediatamente sem esperar cooldown.
        Volatile.Write(ref rateMw, 18500);
        int beforeDemand = Volatile.Read(ref snapshotCount);
        service.SetDemand(SensorDemand.ActiveCadence | SensorDemand.Battery);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref snapshotCount) > beforeDemand, TimeSpan.FromSeconds(10)));
        Assert.True(api.OpenDeviceCalls >= 4);
        Assert.Equal(18.5, service.Latest!.Battery!.PowerWatts);
    }

    [Fact]
    public void SystemActivityMonitor_notifica_mudanca_de_energia_em_PBT_APMPOWERSTATUSCHANGE_e_retomada()
    {
        var plan = Guid.NewGuid();
        int powerStatusChanges = 0;

        using var monitor = new SystemActivityMonitor(
            onPlanChanged: () => { },
            onModeChanged: (_, _) => { },
            getActivePlan: () => plan,
            createWindow: false,
            onPowerStatusChanged: () => powerStatusChanges++);

        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMPOWERSTATUSCHANGE);
        Assert.Equal(1, powerStatusChanges);

        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMSUSPEND);
        Assert.Equal(1, powerStatusChanges);

        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMRESUMEAUTOMATIC);
        Assert.Equal(2, powerStatusChanges);

        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMSUSPEND);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMRESUMESUSPEND);
        Assert.Equal(3, powerStatusChanges);

        // Após Dispose(), eventos de energia são ignorados.
        monitor.Dispose();
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMPOWERSTATUSCHANGE);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMRESUMESUSPEND);
        Assert.Equal(3, powerStatusChanges);
    }

    [Fact]
    public void TrayApp_PrepareTrayText_com_throttle_respeita_intervalo_de_5s_e_libera_em_mudancas_relevantes()
    {
        static Snapshot Snap(double temp, double cpu, double? batPct = 82, double? watts = -12.1) =>
            new(cpu, 2.4, 100, 10, 10, 0, 0, 50, 100, 0, 0, 0, 100e9, [temp],
                Battery: batPct is { } pct
                    ? new BatteryTelemetry(true, pct, false, false, 3600, PowerWatts: watts)
                    : null);

        string? shownStatus = null;
        TrayApp.TrayTooltipThrottleState tipState = default;
        long nowMs = 10_000;

        // Primeira escrita sempre atualiza o tooltip.
        var first = TrayApp.PrepareTrayText(Snap(65, 20, 82, -12.1), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(first.StatusChanged);
        Assert.True(first.TipChanged);

        // Dentro de 5 s, oscilação apenas de CPU/watts não dispara IPC do tooltip (mas atualiza resumo do menu).
        nowMs += 1_000;
        var throttled = TrayApp.PrepareTrayText(Snap(65, 35, 82, -14.8), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(throttled.StatusChanged);
        Assert.False(throttled.TipChanged);

        // Passados 5 s desde a última escrita, atualiza normalmente.
        nowMs += 4_000;
        var afterCooldown = TrayApp.PrepareTrayText(Snap(65, 35, 82, -14.8), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.False(afterCooldown.StatusChanged);
        Assert.True(afterCooldown.TipChanged);

        // Dentro de 5 s, mudança de temperatura arredondada libera atualização imediata.
        nowMs += 1_000;
        var tempChanged = TrayApp.PrepareTrayText(Snap(66, 35, 82, -14.8), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(tempChanged.TipChanged);

        // Dentro de 5 s, mudança no percentual da bateria libera atualização imediata.
        nowMs += 1_000;
        var batChanged = TrayApp.PrepareTrayText(Snap(66, 35, 81, -14.8), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(batChanged.TipChanged);

        // Dentro de 5 s, surgimento ou limpeza de erro libera atualização imediata.
        nowMs += 1_000;
        var errorAppeared = TrayApp.PrepareTrayText(Snap(66, 35, 81, -14.8), "Equilibrado", "Erro WMI", force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(errorAppeared.TipChanged);

        nowMs += 1_000;
        var errorCleared = TrayApp.PrepareTrayText(Snap(66, 35, 81, -14.8), "Equilibrado", null, force: false, nowMs, ref shownStatus, ref tipState);
        Assert.True(errorCleared.TipChanged);

        // Dentro de 5 s, force=true (ex.: troca de perfil) libera atualização imediata.
        nowMs += 1_000;
        var forced = TrayApp.PrepareTrayText(Snap(66, 35, 81, -14.8), "Frio", null, force: true, nowMs, ref shownStatus, ref tipState);
        Assert.True(forced.TipChanged);
    }

    [Fact]
    public void TrayApp_PrepareTrayText_adia_status_com_menu_fechado_e_sincroniza_ao_abrir()
    {
        static Snapshot Snap(double temp, double cpu) =>
            new(cpu, 2.4, 100, 10, 10, 0, 0, 50, 100, 0, 0, 0, 100e9, [temp]);

        string? shownStatus = null;
        TrayApp.TrayTooltipThrottleState tipState = default;

        // Com menu fechado (includeStatus: false), não atualiza shownStatus nem formata resumo do menu.
        var closed1 = TrayApp.PrepareTrayText(Snap(60, 20), "Equilibrado", null, force: false, 10_000, ref shownStatus, ref tipState, includeStatus: false);
        Assert.False(closed1.StatusChanged);
        Assert.Null(shownStatus);
        Assert.True(closed1.TipChanged);

        // Dentro da janela de 5 s sem mudança urgente, nem tooltip nem status são formatados.
        var closed2 = TrayApp.PrepareTrayText(Snap(60, 45), "Equilibrado", null, force: false, 11_000, ref shownStatus, ref tipState, includeStatus: false);
        Assert.False(closed2.StatusChanged);
        Assert.False(closed2.TipChanged);
        Assert.Equal(closed1.Tip, closed2.Tip);
        Assert.Null(shownStatus);

        // Ao abrir o menu, SyncMenuStatus sincroniza imediatamente o texto mais recente.
        Assert.True(TrayApp.SyncMenuStatus(Snap(60, 45), null, ref shownStatus, out string synced));
        Assert.Contains("60 °C", synced);
        Assert.Contains("CPU 45%", synced);
        Assert.Equal(synced, shownStatus);

        // Chamada repetida com mesmo snapshot não marca mudança.
        Assert.False(TrayApp.SyncMenuStatus(Snap(60, 45), null, ref shownStatus, out _));
    }

    [Fact]
    public async Task InvalidateDeviceCache_retorna_sem_bloquear_durante_Read_e_forca_reenumeracao_na_proxima_leitura()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        int openAttempt = 0;

        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 75, Plugged: false, Charging: false, SecondsLeft: 5000),
            OpenDeviceFunc = _ =>
            {
                if (Interlocked.Increment(ref openAttempt) == 1)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                }
                return new FakeBatteryDevice(
                    getTag: () => 1,
                    getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 12),
                    getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 48000, Voltage: 15000, Rate: -11000));
            }
        };

        var sensor = new BatterySensor(api);
        var readTask = Task.Run(() => sensor.Read());
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            // InvalidateDeviceCache não pode bloquear em _gate enquanto Read() está preso no IOCTL Win32.
            var invalidateTask = Task.Run(() => sensor.InvalidateDeviceCache());
            await invalidateTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(readTask.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        await readTask;
        Assert.Equal(1, api.EnumerateCalls);

        // A leitura seguinte observa a geração incrementada e re-enumera os dispositivos.
        sensor.Read();
        Assert.Equal(2, api.EnumerateCalls);
    }

    [Fact]
    public async Task SensorService_InvalidateBatteryCache_durante_leitura_em_andamento_nao_grava_telemetria_obsoleta_no_cooldown()
    {
        var nowUtc = new DateTime(2026, 4, 18, 12, 0, 0, DateTimeKind.Utc);
        DateTime ReadNowUtc() => nowUtc;

        using var enteredFirstRead = new ManualResetEventSlim(false);
        using var releaseFirstRead = new ManualResetEventSlim(false);
        int openAttempt = 0;
        uint powerState = BatterySensor.BatteryDischarging;
        int rateMw = -10000;

        var api = new FakeBatteryApi
        {
            DevicePaths = ["bat0"],
            Fallback = new(HasBattery: true, Percent: 80, Plugged: false, Charging: false, SecondsLeft: 6000),
            OpenDeviceFunc = _ =>
            {
                int call = Interlocked.Increment(ref openAttempt);
                if (call == 1)
                {
                    enteredFirstRead.Set();
                    releaseFirstRead.Wait(TimeSpan.FromSeconds(10));
                    return new FakeBatteryDevice(
                        getTag: () => 1,
                        getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 15),
                        getStatus: _ => new BatteryDynamicStatus(BatterySensor.BatteryDischarging, Capacity: 50000, Voltage: 15000, Rate: -10000));
                }

                return new FakeBatteryDevice(
                    getTag: () => 1,
                    getInfo: _ => new BatteryStaticInfo(0x80000000, DesignedCapacity: 70000, FullChargedCapacity: 63000, CycleCount: 15),
                    getStatus: _ => new BatteryDynamicStatus(Volatile.Read(ref powerState), Capacity: 50000, Voltage: 15000, Rate: Volatile.Read(ref rateMw)));
            }
        };

        using var service = new SensorService(
            readSnapshot: (_, _) => BaseSnapshot(battery: null),
            nvidia: new NvidiaSensor(() => null),
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence,
            battery: new BatterySensor(api, utcNow: ReadNowUtc),
            batteryBackgroundCooldown: TimeSpan.FromSeconds(30),
            utcNow: ReadNowUtc);

        try
        {
            Assert.True(enteredFirstRead.Wait(TimeSpan.FromSeconds(10)));

            // Evento de energia chega enquanto a leitura antiga ainda está em andamento:
            // InvalidateBatteryCache deve retornar sem bloquear e impedir que a leitura antiga preencha o cooldown.
            Volatile.Write(ref powerState, BatterySensor.BatteryPowerOnLine | BatterySensor.BatteryCharging);
            Volatile.Write(ref rateMw, 24000);

            var invalidateTask = Task.Run(() => service.InvalidateBatteryCache());
            await invalidateTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            releaseFirstRead.Set();
        }

        // O ciclo acordado pela invalidação não pode reutilizar -10 W em cache; precisa buscar +24 W e re-enumerar.
        Assert.True(SpinWait.SpinUntil(() => service.Latest?.Battery?.PowerWatts == 24.0, TimeSpan.FromSeconds(10)));
        Assert.True(api.OpenDeviceCalls >= 2);
        Assert.True(api.EnumerateCalls >= 2);
        Assert.True(service.Latest!.Battery!.Plugged);
        Assert.True(service.Latest!.Battery!.Charging);
    }
}

public partial class SensorServiceTests
{
    [Fact]
    public void ComputeDemand_mapeia_consumidores_para_perfis_de_sensores()
    {
        (bool Monitor, bool Pill, bool Flyout, SensorDemand Expected)[] cases =
        [
            (false, false, false, SensorDemand.None),
            (false, true, false, SensorDemand.ActiveCadence | SensorDemand.Disk),
            (false, true, true, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp | SensorDemand.Battery | SensorDemand.Network),
            (false, false, true, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp | SensorDemand.Battery | SensorDemand.Network),
            (true, false, false, SensorDemand.All),
            (true, true, false, SensorDemand.All),
            (true, false, true, SensorDemand.All),
            (true, true, true, SensorDemand.All),
        ];

        foreach (var (monitor, pill, flyout, expected) in cases)
            Assert.Equal(expected, SensorService.ComputeDemand(monitor, pill, flyout));
    }

    [Fact]
    public void ShouldWake_acorda_apenas_quando_transicao_adiciona_demanda_ou_cadencia_ativa()
    {
        (SensorDemand Previous, SensorDemand Next, bool ExpectedWake)[] cases =
        [
            (SensorDemand.None, SensorDemand.None, false),
            (SensorDemand.None, SensorDemand.ActiveCadence | SensorDemand.Disk, true),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, SensorDemand.ActiveCadence | SensorDemand.Disk, false),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp, true),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.Battery, true),
            (SensorDemand.ActiveCadence | SensorDemand.Disk, SensorDemand.All, true),
            (SensorDemand.None, SensorDemand.All, true),
            (SensorDemand.All, SensorDemand.ActiveCadence | SensorDemand.Disk, false),
            (SensorDemand.All, SensorDemand.None, false),
            (SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp, SensorDemand.ActiveCadence | SensorDemand.Disk, false),
        ];

        foreach (var (previous, next, expectedWake) in cases)
            Assert.Equal(expectedWake, SensorService.ShouldWake(previous, next));
    }
}
