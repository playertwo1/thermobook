using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class PillMetricsTests
{
    private static Snapshot Snap(
        double cpu = 25,
        double gpu = 10,
        double ramUsed = 50,
        double temp = 60,
        double disk = 12,
        BatteryTelemetry? battery = null) =>
        new(cpu, 2.4, 95, gpu, gpu, 0, 0, ramUsed, 100, disk, 0, 0, 0, [temp], Battery: battery);

    [Fact]
    public void Catalogo_padrao_mantem_os_seis_indicadores_originais_em_ordem_canonica()
    {
        Assert.Equal(
            [PillMetric.Temp, PillMetric.Cpu, PillMetric.Gpu, PillMetric.Ram, PillMetric.Disk, PillMetric.Battery, PillMetric.Network, PillMetric.Mode],
            PillMetrics.All);
        Assert.Equal(
            [PillMetric.Temp, PillMetric.Cpu, PillMetric.Gpu, PillMetric.Ram, PillMetric.Disk, PillMetric.Mode],
            PillMetrics.Default);
        Assert.Equal(["temp", "cpu", "gpu", "ram", "disk", "mode"], PillMetrics.DefaultIds);
    }

    [Fact]
    public void Resolve_normaliza_ordem_remove_duplicatas_e_restaura_padrao_quando_vazio_ou_invalido()
    {
        Assert.Equal(PillMetrics.Default, PillMetrics.Resolve(null));
        Assert.Equal(PillMetrics.Default, PillMetrics.Resolve([]));
        Assert.Equal(PillMetrics.Default, PillMetrics.Resolve(["invalido", "", "   "]));

        var resolved = PillMetrics.Resolve(["mode", "BATTERY", " temp ", "battery", "desconhecido"]);
        Assert.Equal([PillMetric.Temp, PillMetric.Battery, PillMetric.Mode], resolved);
    }

    [Fact]
    public void Toggle_alterna_indicadores_em_ordem_fixa_e_bloqueia_remocao_do_ultimo()
    {
        var withBattery = PillMetrics.Toggle(null, PillMetric.Battery);
        Assert.Equal(["temp", "cpu", "gpu", "ram", "disk", "battery", "mode"], withBattery);

        var withoutDisk = PillMetrics.Toggle(withBattery, PillMetric.Disk);
        Assert.Equal(["temp", "cpu", "gpu", "ram", "battery", "mode"], withoutDisk);

        // Último indicador restante não pode ser desativado
        Assert.Null(PillMetrics.Toggle(["temp"], PillMetric.Temp));
        Assert.Equal(["temp", "battery"], PillMetrics.Toggle(["temp"], PillMetric.Battery));
    }

    [Theory]
    [InlineData(Orientation.Vertical, 1f)]
    [InlineData(Orientation.Vertical, 1.5f)]
    [InlineData(Orientation.Horizontal, 1f)]
    [InlineData(Orientation.Horizontal, 2f)]
    public void PillLayout_Compute_calcula_dimensoes_e_medidores_para_subconjuntos_e_bateria(Orientation orientation, float scale)
    {
        PillMetric[][] subsets =
        [
            [PillMetric.Temp],
            [PillMetric.Battery],
            [PillMetric.Temp, PillMetric.Battery, PillMetric.Mode],
            PillMetrics.All,
        ];

        foreach (var subset in subsets)
        {
            var (size, items) = PillLayout.Compute(orientation, scale, subset);
            var bounds = new Rectangle(Point.Empty, size);
            Assert.Equal(subset.Length, items.Length);

            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                var metric = subset[i];
                Assert.True(bounds.Contains(it.Row), $"item {metric} fora da janela");
                Assert.True(it.Row.Contains(it.Value), $"valor {metric} fora da linha");

                bool expectsMeter = metric is PillMetric.Cpu or PillMetric.Gpu or PillMetric.Ram or PillMetric.Disk or PillMetric.Battery;
                Assert.Equal(expectsMeter, it.Meter is not null);
                if (it.Meter is { } m)
                {
                    Assert.True(it.Row.Contains(m), $"medidor {metric} fora da linha");
                    Assert.False(m.IntersectsWith(it.Value), $"medidor {metric} sobrepõe o valor");
                }

                for (int j = i + 1; j < items.Length; j++)
                    Assert.False(it.Row.IntersectsWith(items[j].Row), $"itens {i} e {j} se sobrepõem");
            }
        }

        // Subconjunto menor ocupa menos espaço que o padrão de 6 itens
        var (minimalSize, _) = PillLayout.Compute(orientation, scale, [PillMetric.Temp, PillMetric.Battery, PillMetric.Mode]);
        var (defaultSize, _) = PillLayout.Compute(orientation, scale, PillMetrics.Default);
        var (allSize, _) = PillLayout.Compute(orientation, scale, PillMetrics.All);
        if (orientation == Orientation.Vertical)
        {
            Assert.True(minimalSize.Height < defaultSize.Height);
            Assert.True(allSize.Height > defaultSize.Height);
        }
        else
        {
            Assert.True(minimalSize.Width < defaultSize.Width);
            Assert.True(allSize.Width > defaultSize.Width);
        }
    }

    [Fact]
    public void PillState_arredonda_percentual_de_bateria_e_trata_ausencia_como_null()
    {
        var withBattery = PillState.From(Snap(battery: new BatteryTelemetry(HasBattery: true, Percent: 84.6, Plugged: false, Charging: false, SecondsLeft: 3600)));
        Assert.Equal(85, withBattery.Battery);

        var withoutBattery = PillState.From(Snap(battery: new BatteryTelemetry(HasBattery: false, Percent: 100, Plugged: true, Charging: false, SecondsLeft: -1)));
        Assert.Null(withoutBattery.Battery);

        var nanBattery = PillState.From(Snap(battery: new BatteryTelemetry(HasBattery: true, Percent: double.NaN, Plugged: false, Charging: false, SecondsLeft: -1)));
        Assert.Null(nanBattery.Battery);

        var nullBattery = PillState.From(Snap(battery: null));
        Assert.Null(nullBattery.Battery);
    }

    [Fact]
    public void PillForm_RowName_formata_bateria_disponivel_e_indisponivel()
    {
        var st = new PillState(54, 13, 2, 61, 8, Battery: 85);
        Assert.Equal("Bateria: 85 por cento", PillForm.RowName(PillMetric.Battery, st, null, background: false));
        Assert.Equal("Bateria: indisponível", PillForm.RowName(PillMetric.Battery, st with { Battery = null }, null, background: false));
        Assert.Equal("Temperatura: 54 graus", PillForm.RowName(PillMetric.Temp, st, null, background: false));
        Assert.Equal("Modo de energia: Frio", PillForm.RowName(PillMetric.Mode, st, PowerService.ModeByName("Frio"), background: false));
    }

    [Fact]
    public void PillForm_SetMetrics_redimensiona_e_atualiza_acessibilidade_dinamicamente()
    {
        using var form = new PillForm();
        _ = form.Handle;
        float scale = form.DeviceDpi / 96f;

        var battery = new BatteryTelemetry(HasBattery: true, Percent: 73.4, Plugged: false, Charging: false, SecondsLeft: 5400);
        var snap = Snap(cpu: 40, gpu: 20, ramUsed: 65, temp: 58, disk: 15, battery: battery);
        var mode = PowerService.ModeByName("Economia");
        form.Push(snap);
        form.SetMode(mode, background: false);

        PillMetric[] minimal = [PillMetric.Temp, PillMetric.Battery, PillMetric.Mode];
        form.SetMetrics(minimal);

        Assert.Equal(minimal, form.Metrics);
        Assert.Equal(PillLayout.Compute(form.PillOrientation, scale, minimal).Size, form.ClientSize);

        var ao = form.AccessibilityObject;
        Assert.Equal(3, ao.GetChildCount());
        Assert.Null(ao.GetChild(3));

        var st = PillState.From(snap);
        Assert.Equal(PillForm.RowName(PillMetric.Temp, st, mode, background: false), ao.GetChild(0)!.Name);
        Assert.Equal(PillForm.RowName(PillMetric.Battery, st, mode, background: false), ao.GetChild(1)!.Name);
        Assert.Equal(PillForm.RowName(PillMetric.Mode, st, mode, background: false), ao.GetChild(2)!.Name);

        Assert.Contains("Temperatura: 58 graus", ao.Name);
        Assert.Contains("Bateria: 73 por cento", ao.Name);
        Assert.Contains("Modo de energia: Economia", ao.Name);
        Assert.DoesNotContain("Processador:", ao.Name);
        Assert.DoesNotContain("Disco:", ao.Name);

        // Em orientação horizontal o tamanho também acompanha o subconjunto
        var area = Screen.FromControl(form).WorkingArea;
        form.Location = new Point(area.Left + area.Width / 2, area.Top);
        form.PillOrientation = Orientation.Horizontal;
        form.SetMetrics([PillMetric.Temp, PillMetric.Battery]);
        Assert.Equal(Orientation.Horizontal, form.PillOrientation);
        Assert.Equal(PillLayout.Compute(Orientation.Horizontal, scale, [PillMetric.Temp, PillMetric.Battery]).Size, form.ClientSize);
        Assert.Equal(2, ao.GetChildCount());
    }

    [Fact]
    public void SettingsStore_preserva_padrao_quando_omitido_sanitiza_lista_vazia_e_preserva_posicoes_no_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-pill-metrics-tests", Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(dir, "settings.json");
        var exportPath = Path.Combine(dir, "backup.json");
        try
        {
            Directory.CreateDirectory(dir);

            // JSON antigo sem PillMetrics mantém o padrão de 6 indicadores
            File.WriteAllText(settingsPath, """{ "Profile": "Frio" }""");
            var legacy = new SettingsStore(settingsPath).Load();
            Assert.Null(legacy.PillMetrics);
            Assert.Equal(PillMetrics.Default, PillMetrics.Resolve(legacy.PillMetrics));

            // Sanitização restaura os 6 padrões para lista vazia ou sem IDs válidos
            var emptySanitized = SettingsStore.SanitizePortableSettings(new PortableSettings(PillMetrics: []));
            Assert.Equal(PillMetrics.DefaultIds, emptySanitized.PillMetrics);

            var invalidSanitized = SettingsStore.SanitizePortableSettings(new PortableSettings(PillMetrics: ["foo", "bar"]));
            Assert.Equal(PillMetrics.DefaultIds, invalidSanitized.PillMetrics);

            // Sanitização normaliza ordem e remove duplicatas/inválidos
            var mixedSanitized = SettingsStore.SanitizePortableSettings(new PortableSettings(PillMetrics: ["mode", "BATTERY", "temp", "temp", "nope"]));
            Assert.Equal(["temp", "battery", "mode"], mixedSanitized.PillMetrics);

            // Export/Import preserva PillMetrics sem sobrescrever coordenadas locais da pílula
            var exported = new Settings(PillMetrics: ["temp", "battery", "mode"]);
            SettingsStore.ExportPortable(exportPath, exported, "0.5.0");

            var localPos = new Dictionary<string, PillPosition> { ["DISPLAY1|1920x1080"] = new(1880, 420, Horizontal: false) };
            var local = new Settings(PillMonitor: "DISPLAY1|1920x1080", PillPositions: localPos, PillMetrics: ["cpu"]);

            Assert.True(SettingsStore.TryImportPortableFile(exportPath, local, out var merged, out var error), error);
            Assert.Equal(["temp", "battery", "mode"], merged.PillMetrics);
            Assert.Equal("DISPLAY1|1920x1080", merged.PillMonitor);
            Assert.Same(localPos, merged.PillPositions);

            // Round-trip via SettingsStore.Save / Load
            var store = new SettingsStore(settingsPath);
            store.Save(merged);
            var reloaded = store.Load();
            Assert.Equal(["temp", "battery", "mode"], reloaded.PillMetrics);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SensorService_ComputeDemand_respeita_visibilidade_de_disco_e_bateria_na_pilula()
    {
        // Pílula sem disco e sem bateria: omite Disk e Battery
        Assert.Equal(
            SensorDemand.ActiveCadence,
            SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsDisk: false, pillShowsBattery: false));

        // Pílula com bateria e sem disco: pede Battery e omite Disk
        Assert.Equal(
            SensorDemand.ActiveCadence | SensorDemand.Battery,
            SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsDisk: false, pillShowsBattery: true));

        // Pílula com disco e bateria: pede ambos
        Assert.Equal(
            SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.Battery,
            SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: false, pillShowsDisk: true, pillShowsBattery: true));

        // Pílula oculta: não pede nenhum sensor mesmo com bateria e disco habilitados nas preferências
        Assert.Equal(
            SensorDemand.None,
            SensorService.ComputeDemand(monitorVisible: false, pillVisible: false, flyoutActive: false, pillShowsDisk: true, pillShowsBattery: true));

        // Flyout ativo continua pedindo Disk, Battery e Network mesmo se ocultos na pílula
        Assert.Equal(
            SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp | SensorDemand.Battery | SensorDemand.Network,
            SensorService.ComputeDemand(monitorVisible: false, pillVisible: true, flyoutActive: true, pillShowsDisk: false, pillShowsBattery: false));

        // Monitor visível continua pedindo All mesmo se ocultos na pílula
        Assert.Equal(
            SensorDemand.All,
            SensorService.ComputeDemand(monitorVisible: true, pillVisible: true, flyoutActive: false, pillShowsDisk: false, pillShowsBattery: false));
    }

    [Fact]
    public void SettingsPage_checkboxes_de_metricas_sincronizam_e_bloqueiam_desmarcar_o_ultimo()
    {
        Settings current = new();
        int changes = 0;
        using var page = new SettingsPage(
            change: edit =>
            {
                current = edit(current);
                changes++;
                return null;
            },
            setStartup: _ => { });

        page.Show(current, startup: false);
        Assert.Equal(PillMetrics.All.Length, page.PillMetricChecks.Count);
        Assert.True(page.PillMetricChecks[PillMetric.Temp].Checked);
        Assert.False(page.PillMetricChecks[PillMetric.Battery].Checked);

        // Ativar bateria persiste ordem canônica
        page.PillMetricChecks[PillMetric.Battery].Checked = true;
        Assert.Equal(["temp", "cpu", "gpu", "ram", "disk", "battery", "mode"], current.PillMetrics);

        // Quando resta apenas um indicador, o checkbox fica desabilitado e rejeita desmarcar
        current = current with { PillMetrics = ["temp"] };
        page.Show(current, startup: false);
        Assert.True(page.PillMetricChecks[PillMetric.Temp].Checked);
        Assert.False(page.PillMetricChecks[PillMetric.Temp].Enabled);
        Assert.True(page.PillMetricChecks[PillMetric.Battery].Enabled);

        int before = changes;
        page.PillMetricChecks[PillMetric.Temp].Checked = false;
        Assert.True(page.PillMetricChecks[PillMetric.Temp].Checked);
        Assert.Equal(before, changes);
    }

    [Fact]
    public void TrayApp_submenu_de_indicadores_sincroniza_marca_e_bloqueia_ultimo_item()
    {
        using var submenu = new ToolStripMenuItem("Indicadores da pílula");
        var items = new Dictionary<PillMetric, ToolStripMenuItem>();
        List<string>? configured = null;

        TrayApp.BuildPillMetricsMenuCore(submenu, items, metric =>
        {
            var next = PillMetrics.Toggle(configured, metric);
            if (next is not null)
                configured = next;
            TrayApp.SyncPillMetricsMenuCore(items, configured);
        });

        Assert.Equal(PillMetrics.All.Length, submenu.DropDownItems.Count);
        TrayApp.SyncPillMetricsMenuCore(items, configured);
        Assert.True(items[PillMetric.Disk].Checked);
        Assert.False(items[PillMetric.Battery].Checked);

        // Alternar Disco desmarca e atualiza lista
        items[PillMetric.Disk].PerformClick();
        Assert.Equal(["temp", "cpu", "gpu", "ram", "mode"], configured);
        Assert.False(items[PillMetric.Disk].Checked);

        // Alternar Bateria inclui na posição canônica
        items[PillMetric.Battery].PerformClick();
        Assert.Equal(["temp", "cpu", "gpu", "ram", "battery", "mode"], configured);
        Assert.True(items[PillMetric.Battery].Checked);

        // Com apenas um item restante, fica desabilitado e não pode ser removido
        configured = ["battery"];
        TrayApp.SyncPillMetricsMenuCore(items, configured);
        Assert.True(items[PillMetric.Battery].Checked);
        Assert.False(items[PillMetric.Battery].Enabled);
        Assert.True(items[PillMetric.Temp].Enabled);

        items[PillMetric.Battery].PerformClick();
        Assert.Equal(["battery"], configured);
        Assert.True(items[PillMetric.Battery].Checked);
    }

    [Fact]
    public void PillForm_Push_ignora_repintura_de_metricas_ocultas_e_exibe_valor_atual_ao_habilitar()
    {
        static Snapshot Snap(double temp, double cpu, double gpu, double disk, double? gpuTemp = null, double? bat = null, bool plugged = false) =>
            new(cpu, 2.4, 100, gpu, 0, 0, 0, disk, 100, 0, 0, 8e9, 16e9, [temp],
                GpuTemp: gpuTemp,
                Battery: bat is { } p ? new BatteryTelemetry(true, p, plugged, false, 3600) : null);

        using var pill = new PillForm();
        pill.SetMetrics([PillMetric.Temp, PillMetric.Cpu]);

        pill.Push(Snap(temp: 55, cpu: 20, gpu: 10, disk: 5, gpuTemp: 50, bat: 80));
        Assert.Equal(1, pill.PushInvalidationCount);

        // Mudanças apenas em GPU, Disco e Bateria (ocultas) não repintam a pílula.
        pill.Push(Snap(temp: 55, cpu: 20, gpu: 90, disk: 85, gpuTemp: 82, bat: 40));
        Assert.Equal(1, pill.PushInvalidationCount);

        // Mudança em métrica visível (CPU) dispara repintura.
        pill.Push(Snap(temp: 55, cpu: 25, gpu: 90, disk: 85, gpuTemp: 82, bat: 40));
        Assert.Equal(2, pill.PushInvalidationCount);

        // Ao habilitar GPU com alerta configurado, mudança apenas de GpuTemp repinta para atualizar cor de aviso.
        pill.SetThresholds(new MetricThresholds(CpuAlertCelsius: 85, GpuAlertCelsius: 80, RamAlertPercent: null, LowBatteryAlertPercent: 20));
        pill.SetMetrics([PillMetric.Temp, PillMetric.Gpu, PillMetric.Battery]);
        pill.Push(Snap(temp: 55, cpu: 25, gpu: 90, disk: 85, gpuTemp: 84, bat: 40, plugged: false));
        Assert.Equal(3, pill.PushInvalidationCount);

        // Mudança de BatteryPlugged com alerta de bateria configurado também repinta quando Bateria está visível.
        pill.Push(Snap(temp: 55, cpu: 25, gpu: 90, disk: 85, gpuTemp: 84, bat: 40, plugged: true));
        Assert.Equal(4, pill.PushInvalidationCount);
    }
}
