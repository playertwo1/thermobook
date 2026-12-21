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

public class PowerModeTests
{
    [Theory]
    [InlineData("Silencioso", "Economia")]
    [InlineData("Normal", "Eficiência")]
    [InlineData("Frio", "Frio")]
    [InlineData("Máximo", "Máximo")]
    [InlineData(null, null)]
    public void ModeByName_migra_nomes_antigos(string? name, string? expected)
    {
        Assert.Equal(expected, PowerService.ModeByName(name)?.Name);
    }

    [Fact]
    public void Catalogo_tem_os_6_modos_na_ordem()
    {
        Assert.Equal(
            new[] { "Economia", "Frio", "Eficiência", "Equilibrado", "Alto", "Máximo" },
            PowerService.Modes.Select(m => m.Name));
    }

    [Fact]
    public void Cada_modo_tem_combinacao_propria_e_Match_devolve_ele_mesmo()
    {
        var keys = PowerService.Modes.Select(m => (m.Turbo, m.CpuMax, m.Epp)).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var m in PowerService.Modes)
            Assert.Same(m, PowerService.Match(m.Turbo, m.CpuMax, m.Epp));
    }

    [Fact]
    public void Combinacao_sem_modo_nao_casa()
    {
        Assert.Null(PowerService.Match(2, 100, null));
    }

    [Fact]
    public void Cada_modo_casa_tambem_com_a_CPU_minima()
    {
        foreach (var m in PowerService.Modes)
            Assert.Same(m, PowerService.Match(m.Turbo, m.CpuMax, m.Epp, m.CpuMinAc));
    }

    [Fact]
    public void Alto_nao_casa_quando_CPU_minima_e_5()
    {
        var alto = PowerService.ModeByName("Alto")!;
        Assert.Null(PowerService.Match(alto.Turbo, alto.CpuMax, alto.Epp, 5));
    }

    [Fact]
    public void EPP_diferente_vira_Personalizado()
    {
        Assert.Equal("Equilibrado", PowerService.Match(1, 100, 50, 5)?.Name);
        Assert.Null(PowerService.Match(1, 100, 51, 5));
    }
}

public class SettingsStoreTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void Round_trip()
    {
        var store = new SettingsStore(TempFile());
        store.Save(new Settings(Profile: "Frio"));
        Assert.Equal("Frio", store.Load().Profile);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        Assert.Null(new SettingsStore(TempFile()).Load().Profile);
    }

    [Fact]
    public void Corrupt_file_gives_defaults()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ isto nao e json");
        Assert.Null(new SettingsStore(path).Load().Profile);
    }

    [Fact]
    public void Alert_fields_round_trip()
    {
        var store = new SettingsStore(TempFile());
        store.Save(new Settings(Profile: null, AlertCelsius: 85, AlertSeconds: 10, AutoCool: true));
        Assert.Equal(new Settings(null, 85, 10, true), store.Load());
    }

    [Fact]
    public void File_from_older_version_gets_alert_defaults()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        Assert.Equal(new Settings("Frio", 90, 30, false), new SettingsStore(path).Load());
    }

    [Fact]
    public void ShowModeOsd_padrao_e_true_quando_omitido_no_json_e_persiste_false()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        var loaded = new SettingsStore(path).Load();
        Assert.True(loaded.ShowModeOsd);

        var store = new SettingsStore(TempFile());
        store.Save(new Settings(ShowModeOsd: false));
        Assert.False(store.Load().ShowModeOsd);
    }

    [Fact]
    public void Overwrite_is_atomic_and_leaves_no_temp_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            store.Save(new Settings(Profile: "Frio", AlertCelsius: 85));
            store.Save(new Settings(Profile: "Alto", AlertCelsius: 95));

            var loaded = store.Load();
            Assert.Equal("Alto", loaded.Profile);
            Assert.Equal(95, loaded.AlertCelsius);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.Equal([path], Directory.GetFiles(dir));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Locked_file_gives_defaults()
    {
        var path = TempFile();
        var store = new SettingsStore(path);
        store.Save(new Settings(Profile: "Frio"));

        using var lockStream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(new Settings(), store.Load());
    }

    [Fact]
    public void WriteAtomic_cleans_up_temp_file_on_move_failure()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid().ToString("N"));
        var targetDir = Path.Combine(dir, "settings.json");
        Directory.CreateDirectory(targetDir);
        try
        {
            Assert.ThrowsAny<Exception>(() => SettingsStore.WriteAtomic(targetDir, "{}"));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Shift+D", 7u, 'D')]
    [InlineData("ctrl+alt+d", 3u, 'D')]
    [InlineData("Win+F12", 8u, 0x7Bu)]
    [InlineData(" Shift + 5 ", 4u, '5')]
    public void Aceita_texto_valido(string text, uint mods, uint vk)
    {
        Assert.True(HotkeyService.TryParse(text, out uint m, out uint k));
        Assert.Equal((mods, vk), (m, k));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("D")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Ctrl+F25")]
    [InlineData("Banana+D")]
    [InlineData("Ctrl+Alt+Shift+Win")]
    public void Rejeita_texto_invalido(string? text) =>
        Assert.False(HotkeyService.TryParse(text, out _, out _));

    [Fact]
    public void Padrao_e_Ctrl_Alt_Shift_D_e_e_valido()
    {
        Assert.Equal("Ctrl+Alt+Shift+D", new Settings().Hotkey);
        Assert.True(HotkeyService.TryParse(new Settings().Hotkey, out _, out _));
    }

    [Fact]
    public void Settings_antigo_sem_Hotkey_usa_o_padrao()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!;
        Assert.Equal("Ctrl+Alt+Shift+D", s.Hotkey);
        Assert.Equal(HotkeyService.DefaultCycleMode, s.CycleModeHotkey);
        Assert.Equal(HotkeyService.DefaultQuickPanel, s.QuickPanelHotkey);
    }

    [Fact]
    public void Padroes_dos_tres_atalhos_sao_validos_e_nao_colidem()
    {
        var s = new Settings();
        Assert.Equal("Ctrl+Alt+Shift+M", s.CycleModeHotkey);
        Assert.Equal("Ctrl+Alt+Shift+P", s.QuickPanelHotkey);
        Assert.True(HotkeyService.TryParse(s.Hotkey, out _, out _));
        Assert.True(HotkeyService.TryParse(s.CycleModeHotkey, out _, out _));
        Assert.True(HotkeyService.TryParse(s.QuickPanelHotkey, out _, out _));
        Assert.False(HotkeyService.SameBinding(s.Hotkey, s.CycleModeHotkey));
        Assert.False(HotkeyService.SameBinding(s.Hotkey, s.QuickPanelHotkey));
        Assert.False(HotkeyService.SameBinding(s.CycleModeHotkey, s.QuickPanelHotkey));
    }

    [Theory]
    [InlineData("Ctrl+Alt+Shift+M", "ctrl+alt+shift+m")]
    [InlineData("Ctrl+Alt+Shift+M", "Shift+Alt+Control+m")]
    [InlineData(" Win + F12 ", "win+f12")]
    public void SameBinding_detecta_colisao_independente_de_caixa_espacos_e_ordem(string a, string b) =>
        Assert.True(HotkeyService.SameBinding(a, b));

    [Theory]
    [InlineData("", "")]
    [InlineData(null, null)]
    [InlineData("Ctrl+Alt+Shift+D", "")]
    [InlineData("invalido", "invalido")]
    [InlineData("Ctrl+Alt+D", "Ctrl+Shift+D")]
    [InlineData("Ctrl+Alt+D", "Ctrl+Alt+M")]
    public void SameBinding_ignora_vazio_invalido_e_combinacoes_diferentes(string? a, string? b) =>
        Assert.False(HotkeyService.SameBinding(a, b));

    [Fact]
    public void Novos_atalhos_fazem_round_trip_inclusive_desligados()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ThermoBookTests", Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(Path.Combine(dir, "settings.json"));
        try
        {
            var saved = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "", QuickPanelHotkey: "Win+F11");
            store.Save(saved);
            var loaded = store.Load();
            Assert.Equal("Ctrl+Alt+D", loaded.Hotkey);
            Assert.Equal("", loaded.CycleModeHotkey);
            Assert.Equal("Win+F11", loaded.QuickPanelHotkey);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void NextPowerMode_percorre_catalogo_envolve_Maximo_para_Economia_e_cai_em_Economia_no_Personalizado()
    {
        var modes = PowerService.Modes;
        Assert.Equal("Economia", TrayApp.NextPowerMode(null).Name);
        for (int i = 0; i < modes.Length - 1; i++)
            Assert.Equal(modes[i + 1], TrayApp.NextPowerMode(modes[i]));
        Assert.Equal(modes[0], TrayApp.NextPowerMode(modes[^1]));
        Assert.Equal("Economia", TrayApp.NextPowerMode(PowerService.ModeByName("Máximo")).Name);
    }

    [Fact]
    public void RegisterInitialHotkeys_registra_restantes_e_junta_falhas_num_unico_aviso()
    {
        List<(TrayApp.HotkeyAction Action, string? Text)> calls = [];
        var settings = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "");
        string? err = TrayApp.RegisterInitialHotkeys(settings, (action, text) =>
        {
            calls.Add((action, text));
            return action != TrayApp.HotkeyAction.CycleMode;
        });

        Assert.Equal(3, calls.Count);
        Assert.Contains((TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+D"), calls);
        Assert.Contains((TrayApp.HotkeyAction.CycleMode, "Ctrl+Alt+M"), calls);
        Assert.Contains((TrayApp.HotkeyAction.QuickPanel, ""), calls);
        Assert.NotNull(err);
        Assert.Contains("alternar modo", err);
        Assert.Contains("Ctrl+Alt+M", err);
    }

    [Fact]
    public void RegisterInitialHotkeys_rejeita_duplicados_no_settings_e_combina_multiplas_falhas()
    {
        List<TrayApp.HotkeyAction> registered = [];
        var settings = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "alt+ctrl+d", QuickPanelHotkey: "Ctrl+Alt+P");
        string? err = TrayApp.RegisterInitialHotkeys(settings, (action, text) =>
        {
            if (action == TrayApp.HotkeyAction.QuickPanel) return false;
            registered.Add(action);
            return true;
        });

        Assert.Equal([TrayApp.HotkeyAction.DisplayOff], registered);
        Assert.NotNull(err);
        Assert.Contains("alternar modo", err);
        Assert.Contains("painel rápido", err);
    }

    [Fact]
    public void ReconcileHotkeys_rejeita_colisao_normalizada_e_reverte_so_o_campo_falho()
    {
        List<(TrayApp.HotkeyAction Action, string? Text)> calls = [];
        var prev = new Settings();
        var next = prev with { CycleModeHotkey = "shift+alt+ctrl+d" };

        var (resolved, error) = TrayApp.ReconcileHotkeys(prev, next, (a, t) => { calls.Add((a, t)); return true; });

        Assert.NotNull(error);
        Assert.Contains("desligar a tela", error);
        Assert.Equal(prev.CycleModeHotkey, resolved.CycleModeHotkey);
        Assert.Equal(prev.Hotkey, resolved.Hotkey);
        Assert.Empty(calls);
    }

    [Fact]
    public void ReconcileHotkeys_reverte_e_reregistra_so_o_atalho_que_falha_no_sistema()
    {
        List<(TrayApp.HotkeyAction Action, string? Text)> calls = [];
        var prev = new Settings();
        var next = prev with { CycleModeHotkey = "Ctrl+Alt+1", QuickPanelHotkey = "Ctrl+Alt+2" };

        var (resolved, error) = TrayApp.ReconcileHotkeys(prev, next, (a, t) =>
        {
            calls.Add((a, t));
            return !(a == TrayApp.HotkeyAction.QuickPanel && t == "Ctrl+Alt+2");
        });

        Assert.NotNull(error);
        Assert.Contains("Ctrl+Alt+2", error);
        Assert.Equal("Ctrl+Alt+1", resolved.CycleModeHotkey);
        Assert.Equal(prev.QuickPanelHotkey, resolved.QuickPanelHotkey);
        Assert.Contains((TrayApp.HotkeyAction.QuickPanel, prev.QuickPanelHotkey), calls);
    }

    [Fact]
    public void ReconcileHotkeys_permite_desligar_multiplos_atalhos_e_mudar_caixa_do_mesmo()
    {
        var prev = new Settings();
        var disabled = prev with { CycleModeHotkey = "", QuickPanelHotkey = "" };
        var (r1, e1) = TrayApp.ReconcileHotkeys(prev, disabled, (_, _) => true);
        Assert.Null(e1);
        Assert.Equal("", r1.CycleModeHotkey);
        Assert.Equal("", r1.QuickPanelHotkey);

        var recased = prev with { Hotkey = "ctrl+alt+shift+d" };
        var (r2, e2) = TrayApp.ReconcileHotkeys(prev, recased, (_, _) => true);
        Assert.Null(e2);
        Assert.Equal("ctrl+alt+shift+d", r2.Hotkey);
    }

    [Fact]
    public void ReconcileHotkeys_tenta_novamente_atalho_nao_registrado_e_ignora_em_edicoes_nao_relacionadas()
    {
        var prev = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "Ctrl+Alt+P");
        HashSet<TrayApp.HotkeyAction> live = [TrayApp.HotkeyAction.CycleMode, TrayApp.HotkeyAction.QuickPanel];

        List<(TrayApp.HotkeyAction Action, string? Text)> unrelatedCalls = [];
        var (unrelatedResolved, unrelatedError) = TrayApp.ReconcileHotkeys(
            prev,
            prev with { AlertCelsius = 85 },
            (a, t) => { unrelatedCalls.Add((a, t)); return true; },
            isRegistered: live.Contains,
            retryAction: null);
        Assert.Null(unrelatedError);
        Assert.Empty(unrelatedCalls);
        Assert.Equal("Ctrl+Alt+D", unrelatedResolved.Hotkey);

        List<(TrayApp.HotkeyAction Action, string? Text)> failedRetryCalls = [];
        var (failedResolved, failedError) = TrayApp.ReconcileHotkeys(
            prev,
            prev,
            (a, t) => { failedRetryCalls.Add((a, t)); return false; },
            isRegistered: live.Contains,
            retryAction: TrayApp.HotkeyAction.DisplayOff);
        Assert.NotNull(failedError);
        Assert.Contains("desativado", failedError);
        Assert.Equal("", failedResolved.Hotkey);
        Assert.Equal([(TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+D")], failedRetryCalls);

        List<(TrayApp.HotkeyAction Action, string? Text)> okRetryCalls = [];
        var (okResolved, okError) = TrayApp.ReconcileHotkeys(
            prev,
            prev,
            (a, t) => { okRetryCalls.Add((a, t)); return true; },
            isRegistered: live.Contains,
            retryAction: TrayApp.HotkeyAction.DisplayOff);
        Assert.Null(okError);
        Assert.Equal("Ctrl+Alt+D", okResolved.Hotkey);
        Assert.Equal([(TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+D")], okRetryCalls);
    }

    [Fact]
    public void ReconcileHotkeys_limpa_atalho_quando_rollback_falha()
    {
        List<(TrayApp.HotkeyAction Action, string? Text)> calls = [];
        var prev = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "Ctrl+Alt+P");
        var next = prev with { Hotkey = "Ctrl+Alt+K" };

        var (resolved, error) = TrayApp.ReconcileHotkeys(
            prev,
            next,
            (a, t) =>
            {
                calls.Add((a, t));
                return string.IsNullOrWhiteSpace(t);
            },
            isRegistered: _ => true);

        Assert.NotNull(error);
        Assert.Contains("Ctrl+Alt+K", error);
        Assert.Contains("Ctrl+Alt+D", error);
        Assert.Contains("desativado", error);
        Assert.Equal("", resolved.Hotkey);
        Assert.Contains((TrayApp.HotkeyAction.DisplayOff, ""), calls);
        Assert.Contains((TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+K"), calls);
        Assert.Contains((TrayApp.HotkeyAction.DisplayOff, "Ctrl+Alt+D"), calls);
    }

    [Fact]
    public void ReconcileHotkeys_permite_reatribuir_atalho_de_slot_nao_registrado_e_limpa_duplicado_obsoleto()
    {
        var prev = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "Ctrl+Alt+P");
        var next = prev with { CycleModeHotkey = "alt+ctrl+d" };
        HashSet<TrayApp.HotkeyAction> live = [TrayApp.HotkeyAction.CycleMode, TrayApp.HotkeyAction.QuickPanel];

        var (resolved, error) = TrayApp.ReconcileHotkeys(
            prev,
            next,
            (_, _) => true,
            isRegistered: live.Contains);

        Assert.Null(error);
        Assert.Equal("alt+ctrl+d", resolved.CycleModeHotkey);
        Assert.Equal("", resolved.Hotkey);
        Assert.Equal("Ctrl+Alt+P", resolved.QuickPanelHotkey);
    }

    [Fact]
    public void ReconcileHotkeys_permite_trocar_dois_atalhos_ativos_e_trata_falha_parcial_na_troca()
    {
        var prev = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", QuickPanelHotkey: "Ctrl+Alt+P");
        var swapped = prev with { Hotkey = "Ctrl+Alt+M", CycleModeHotkey = "Ctrl+Alt+D" };

        Dictionary<TrayApp.HotkeyAction, string> registry = new()
        {
            [TrayApp.HotkeyAction.DisplayOff] = "Ctrl+Alt+D",
            [TrayApp.HotkeyAction.CycleMode] = "Ctrl+Alt+M",
            [TrayApp.HotkeyAction.QuickPanel] = "Ctrl+Alt+P",
        };

        bool SimulateRegister(TrayApp.HotkeyAction action, string? text, Func<TrayApp.HotkeyAction, string, bool>? allow = null)
        {
            registry.Remove(action);
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (allow is not null && !allow(action, text)) return false;
            if (registry.Values.Any(existing => HotkeyService.SameBinding(existing, text))) return false;
            registry[action] = text;
            return true;
        }

        var (okResolved, okError) = TrayApp.ReconcileHotkeys(
            prev,
            swapped,
            (a, t) => SimulateRegister(a, t),
            isRegistered: registry.ContainsKey);

        Assert.Null(okError);
        Assert.Equal("Ctrl+Alt+M", okResolved.Hotkey);
        Assert.Equal("Ctrl+Alt+D", okResolved.CycleModeHotkey);
        Assert.Equal("Ctrl+Alt+M", registry[TrayApp.HotkeyAction.DisplayOff]);
        Assert.Equal("Ctrl+Alt+D", registry[TrayApp.HotkeyAction.CycleMode]);

        // Falha no segundo slot durante a troca: o primeiro já tomou o atalho antigo do segundo, então o rollback falha e limpa o segundo.
        registry[TrayApp.HotkeyAction.DisplayOff] = "Ctrl+Alt+D";
        registry[TrayApp.HotkeyAction.CycleMode] = "Ctrl+Alt+M";
        registry[TrayApp.HotkeyAction.QuickPanel] = "Ctrl+Alt+P";

        var (partialResolved, partialError) = TrayApp.ReconcileHotkeys(
            prev,
            swapped,
            (a, t) => SimulateRegister(a, t, (act, txt) => !(act == TrayApp.HotkeyAction.CycleMode && txt == "Ctrl+Alt+D")),
            isRegistered: registry.ContainsKey);

        Assert.NotNull(partialError);
        Assert.Contains("Ctrl+Alt+D", partialError);
        Assert.Contains("desativado", partialError);
        Assert.Equal("Ctrl+Alt+M", partialResolved.Hotkey);
        Assert.Equal("", partialResolved.CycleModeHotkey);
        Assert.Equal("Ctrl+Alt+M", registry[TrayApp.HotkeyAction.DisplayOff]);
        Assert.False(registry.ContainsKey(TrayApp.HotkeyAction.CycleMode));
    }

    [Fact]
    public void PlaceCentered_centraliza_e_limita_na_area_util()
    {
        var area = new Rectangle(100, 50, 1920, 1040);
        Assert.Equal(new Point(910, 420), FlyoutPlacement.PlaceCentered(new Size(300, 300), area));

        var smallArea = new Rectangle(10, 20, 200, 150);
        Assert.Equal(new Point(10, 20), FlyoutPlacement.PlaceCentered(new Size(320, 280), smallArea));
    }
}

public class TempAlertTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0);

    [Fact]
    public void Fires_once_after_staying_above_limit()
    {
        var alert = new TempAlert(90, TimeSpan.FromSeconds(30));
        Assert.False(alert.Check(95, T0));
        Assert.False(alert.Check(95, T0.AddSeconds(29)));
        Assert.True(alert.Check(95, T0.AddSeconds(30)));
        Assert.False(alert.Check(95, T0.AddSeconds(60)));
    }

    [Fact]
    public void Dip_below_limit_restarts_the_count()
    {
        var alert = new TempAlert(90, TimeSpan.FromSeconds(30));
        alert.Check(95, T0);
        alert.Check(90, T0.AddSeconds(20)); // igual ao limite não conta como "passou"
        Assert.False(alert.Check(95, T0.AddSeconds(31)));
        Assert.True(alert.Check(95, T0.AddSeconds(61)));
    }

    [Fact]
    public void Rearms_only_after_cooling_5_degrees()
    {
        var alert = new TempAlert(90, TimeSpan.FromSeconds(30));
        alert.Check(95, T0);
        Assert.True(alert.Check(95, T0.AddSeconds(30)));

        alert.Check(87, T0.AddSeconds(40)); // esfriou pouco: continua desarmado
        alert.Check(95, T0.AddSeconds(50));
        Assert.False(alert.Check(95, T0.AddSeconds(90)));

        alert.Check(84, T0.AddSeconds(100)); // 6 °C abaixo: rearma
        alert.Check(95, T0.AddSeconds(110));
        Assert.True(alert.Check(95, T0.AddSeconds(140)));
    }
}

public class StartupServiceTests
{
    [Fact]
    public void Enable_and_disable_in_a_test_key()
    {
        string key = $@"Software\ThermoBookTests\{Guid.NewGuid()}";
        var startup = new StartupService(key);
        try
        {
            Assert.False(startup.IsEnabled);
            startup.Set(true, @"C:\Apps\ThermoBook.exe");
            Assert.True(startup.IsEnabled);
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                Assert.Equal("\"C:\\Apps\\ThermoBook.exe\" --bandeja", k!.GetValue("ThermoBook"));
            startup.Set(false, @"C:\Apps\ThermoBook.exe");
            Assert.False(startup.IsEnabled);
            startup.Set(false, @"C:\Apps\ThermoBook.exe"); // desligar de novo não dá erro
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\ThermoBookTests", throwOnMissingSubKey: false);
        }
    }
}

public class MainFormTests
{
    [Theory]
    [InlineData(512.0 * 1024, "512 KB")]
    [InlineData(1.5 * 1024 * 1024, "1,5 MB")]
    [InlineData(31.94 * 1024 * 1024 * 1024, "31,9 GB")]
    [InlineData(double.NaN, "–")]
    public void Formats_bytes(double bytes, string expected)
    {
        System.Globalization.CultureInfo.CurrentCulture = new("pt-BR");
        Assert.Equal(expected, MainForm.Bytes(bytes));
    }

    [Theory]
    [InlineData(true, true, -1, "Na tomada, carregando")]
    [InlineData(true, false, -1, "Na tomada")]
    [InlineData(false, false, 2 * 3600 + 5 * 60, "Na bateria, ~2h05 restantes")]
    [InlineData(false, false, -1, "Na bateria")]
    public void Battery_text(bool plugged, bool charging, int secondsLeft, string expected)
    {
        Assert.Equal(expected, MainForm.BatteryText(plugged, charging, secondsLeft));
    }

    [Theory]
    [InlineData(60, "ok")]
    [InlineData(75, "quente")]
    [InlineData(90, "quente demais")]
    public void Temp_state_uses_the_icon_thresholds(double celsius, string expected)
    {
        Assert.Equal(expected, MainForm.TempState(celsius));
    }

    [Fact]
    public void Builds_and_takes_more_than_a_minute_of_readings()
    {
        using var form = Painel();
        var s = new Snapshot(12, 2.1, 90, 5, 4, 1, 2e9, 8e9, 32e9, 3, 1e6, 2e6, 500e9, [55, 52]);
        for (int i = 0; i < 70; i++) form.Push(s);
        form.ShowPower(0, 100, current: null, syncControls: true);
        form.ShowPower(7, 42, current: null, syncControls: true); // valores fora da lista e da faixa do TrackBar não quebram
    }

    [Fact]
    public void Escondido_guarda_60_pontos_sem_tocar_labels_nem_invalidar_graficos_e_atualiza_ao_abrir()
    {
        using var form = Painel();
        int beforeInvalidations = form.TotalGraphInvalidations;
        string initialStatus = form.StatusText;

        for (int i = 1; i <= 65; i++)
        {
            var s = new Snapshot(i, 2.5, 100, 10, 8, 2, 1e9, 8e9, 32e9, 5, 1e6, 2e6, 400e9, [40 + i % 30]);
            form.Push(s);
        }

        // Enquanto escondido: ring buffer retém 60 pontos, zero mutação de texto e zero Invalidate nos gráficos.
        Assert.Equal(60, form.MinCardHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("--", form.CpuValueText);
        Assert.Equal(initialStatus, form.StatusText);
        Assert.Equal(beforeInvalidations, form.TotalGraphInvalidations);

        // Ao mostrar o painel: renderiza imediatamente a última leitura e invalida os 6 gráficos.
        form.Show();
        Assert.Equal("65%", form.CpuValueText);
        Assert.Equal("45 °C", form.TempValueText);
        Assert.NotEqual(initialStatus, form.StatusText);
        Assert.Equal(beforeInvalidations + 6, form.TotalGraphInvalidations);
    }

    [Fact]
    public void Fora_da_aba_Monitor_nao_atualiza_controles_e_atualiza_ao_voltar()
    {
        using var form = Painel();
        form.Show();
        form.ShowTab(PanelTab.Tools);

        int beforeInvalidations = form.TotalGraphInvalidations;
        var s = new Snapshot(42, 3.1, 110, 15, 15, 0, 2e9, 16e9, 32e9, 20, 1e6, 2e6, 300e9, [73, 70]);
        form.Push(s);

        Assert.Equal(1, form.MinCardHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("--", form.CpuValueText);
        Assert.Equal(beforeInvalidations, form.TotalGraphInvalidations);

        form.ShowTab(PanelTab.Monitor);
        Assert.Equal("73 °C", form.TempValueText);
        Assert.Equal("42%", form.CpuValueText);
        Assert.Equal(beforeInvalidations + 6, form.TotalGraphInvalidations);
    }

    [Fact]
    public void Push_ignora_mesma_referencia_de_Snapshot_sem_duplicar_pontos_nem_reler_bateria()
    {
        using var form = Painel();
        var s1 = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 8e9, 32e9, 5, 1e6, 2e6, 400e9, [55]);
        form.Push(s1);
        form.Push(s1);
        form.Push(s1);

        Assert.Equal(1, form.MinCardHistoryCount);
        Assert.Equal(1, form.PowerStatusReadCount);

        var s2 = s1 with { CpuUse = 30 };
        form.Push(s2);
        Assert.Equal(2, form.MinCardHistoryCount);
        Assert.Equal(2, form.PowerStatusReadCount);
    }

    [Fact]
    public void Leituras_ocultas_com_NaN_preservam_historico_de_disco_e_mostram_indisponivel_ao_abrir()
    {
        System.Globalization.CultureInfo.CurrentCulture = new("pt-BR");
        using var form = Painel();

        // Leituras visíveis gravam amostras reais no buffer do disco.
        for (int i = 1; i <= 3; i++)
            form.Push(new Snapshot(20 + i, 2.5, 100, 10, 8, 2, 2e9, 8e9, 32e9, 15 + i, 1e6, 2e6, 400e9, [50]));

        Assert.Equal(3, form.DiskHistoryCount);

        // Leituras em modo oculto emitem NaN nas métricas omitidas: o buffer de disco não cresce nem descarta amostras reais.
        for (int i = 0; i < 65; i++)
            form.Push(new Snapshot(30, 2.4, 95, 12, 10, 2, double.NaN, 8e9, 32e9, double.NaN, double.NaN, double.NaN, 400e9, [55]));

        Assert.Equal(3, form.DiskHistoryCount);

        form.Show();
        Assert.Equal("--", form.DiskValueText);
        Assert.Contains("Ler –", form.DiskDetailText);
        Assert.Contains("Gravar –", form.DiskDetailText);
        Assert.DoesNotContain("0 KB/s", form.DiskDetailText);
        Assert.DoesNotContain("NaN", form.DiskDetailText);
        Assert.Contains("Mem –", form.GpuDetailText);
        Assert.DoesNotContain("0 KB", form.GpuDetailText);
        Assert.DoesNotContain("NaN", form.GpuDetailText);
    }

    [Fact]
    public void Abrir_com_apenas_leituras_ocultas_mantem_disco_vazio_e_mostra_tracos()
    {
        using var form = Painel();
        form.Push(new Snapshot(30, 2.4, 95, 12, 10, 2, double.NaN, 8e9, 32e9, double.NaN, double.NaN, double.NaN, 400e9, [55]));

        Assert.Equal(0, form.DiskHistoryCount);

        form.Show();
        Assert.Equal("--", form.DiskValueText);
        Assert.Contains("Ler –", form.DiskDetailText);
        Assert.Contains("Gravar –", form.DiskDetailText);
        Assert.Contains("Mem –", form.GpuDetailText);
    }

    [Fact]
    public void Sensores_ausentes_mostram_tracos_em_cinza_e_nao_gravam_zero_no_grafico()
    {
        using var form = Painel();
        form.Show();

        var semSensores = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 0, 0, 5, 1e6, 2e6, 400e9, []);
        form.Push(semSensores);

        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal(0, form.RamHistoryCount);
        Assert.Equal("--", form.TempValueText);
        Assert.Equal("Sensor indisponível", form.TempDetailText);
        Assert.Equal(Theme.Muted, form.TempCardMeta.Color);
        Assert.Equal("--", form.RamValueText);
        Assert.Equal("Leitura indisponível", form.RamDetailText);
        Assert.Equal(Theme.Muted, form.RamCardMeta.Color);

        // Quando os sensores voltam, o cartão restaura a cor e volta a gravar pontos.
        var normal = semSensores with { Temps = [55], RamUsed = 16e9, RamTotal = 32e9 };
        form.Push(normal);

        Assert.Equal(1, form.TempHistoryCount);
        Assert.Equal(1, form.RamHistoryCount);
        Assert.Equal("55 °C", form.TempValueText);
        Assert.Equal(Theme.TempOk, form.TempCardMeta.Color);
        Assert.Equal("50%", form.RamValueText);
        Assert.Equal(Theme.Ram, form.RamCardMeta.Color);
    }

    [Fact]
    public void SetSensorError_mostra_aviso_em_ambar_com_tooltip_e_limpa_ao_recuperar()
    {
        using var form = Painel();
        form.Show();

        form.SetSensorError("Tempo esgotado ao ler temperatura via WMI.");
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Equal("Aviso: erro ao ler sensores (WMI)", form.StatusText);
        Assert.Equal("Tempo esgotado ao ler temperatura via WMI.", form.StatusToolTip);

        form.Push(new Snapshot(20, 2.4, 95, 5, 5, 0, 1e9, 8e9, 16e9, 3, 1e5, 2e5, 200e9, [50]));
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("Aviso: erro ao ler sensores (WMI)", form.StatusText);
        Assert.Contains("Última leitura", form.StatusText);

        form.SetSensorError(null);
        Assert.Equal(Theme.Muted, form.StatusColor);
        Assert.Contains("Atualizado", form.StatusText);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));
    }

    [Fact]
    public void Close_from_another_program_only_hides()
    {
        // Regressão: WM_CLOSE sem SC_CLOSE chega como TaskManagerClosing; o painel era descartado e o "abrir" seguinte derrubava o app.
        using var form = Painel();
        form.Show();
        SendMessage(form.Handle, 0x0010 /* WM_CLOSE */, 0, 0);
        Assert.False(form.IsDisposed);
        Assert.False(form.Visible);
    }

    // Ferramentas e Configurações entram como painéis vazios: nada de registro, UAC ou settings.json reais.
    private static MainForm Painel() => new(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());

    [Fact]
    public void Abre_no_Monitor_e_mostra_uma_aba_por_vez()
    {
        using var form = Painel();
        Assert.Equal(PanelTab.Monitor, form.Tab);
        form.Show();

        form.ShowTab(PanelTab.Tools);
        var host = form.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Fill);
        Assert.Single(host.Controls.Cast<Control>(), c => c.Visible);
        Assert.Equal(PanelTab.Tools, form.Tab);
    }

    [Fact]
    public void Ctrl_Tab_troca_de_aba_e_da_a_volta()
    {
        using var form = Painel();
        form.Show();
        SendKeysTo(form, Keys.Control | Keys.Shift | Keys.Tab);
        Assert.Equal(PanelTab.Settings, form.Tab);
        SendKeysTo(form, Keys.Control | Keys.Tab);
        Assert.Equal(PanelTab.Monitor, form.Tab);
    }

    // ---- gráfico de 24 h (16.2) ----

    private static MainForm PainelComHistorico(Func<DateTime, IReadOnlyList<HistoryPoint>> le, Action? abrir = null) =>
        new(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), le, abrir);

    [Fact]
    public void Abre_ao_vivo_e_alterna_para_24h_lendo_o_historico()
    {
        int leituras = 0;
        using var form = PainelComHistorico(_ => { leituras++; return []; });
        Assert.False(form.DayMode);
        Assert.Equal(0, leituras);
        form.SetDayMode(true);
        Assert.True(form.DayMode);
        form.SetDayMode(false);
        Assert.False(form.DayMode);
    }

    [Fact]
    public void Aplicar_o_dia_com_ou_sem_pontos_nao_quebra_e_ao_vivo_ignora()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40), new(agora, double.NaN, 11, double.NaN, 41)], agora); // ao vivo: ignora
        form.SetDayMode(true);
        form.Show();
        form.ApplyDay([], agora);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40), new(agora, double.NaN, 11, double.NaN, 41), new(agora.AddHours(-30), 1, 1, 1, 1)], agora);
    }

    [Fact]
    public void ApplyDay_apos_descarte_ignora_sem_erro()
    {
        var form = PainelComHistorico(_ => []);
        form.SetDayMode(true);
        form.Show();
        form.Dispose();

        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(agora.AddMinutes(-5), 50, 10, 5, 40)], agora);
        Assert.True(form.IsDisposed);
    }

    [Fact]
    public async Task LoadDay_com_descarte_durante_leitura_conclui_sem_erro()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var form = PainelComHistorico(_ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            return [new(agora.AddMinutes(-5), 50, 10, 5, 40)];
        });
        try
        {
            form.Show();
            form.SetDayMode(true);
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

            form.Dispose();
            release.Set();

            await form.LastDayLoadTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(form.IsDisposed);
        }
        finally
        {
            release.Set();
            form.Dispose();
        }
    }

    [Fact]
    public void Pasta_do_historico_abre_pelo_botao()
    {
        int abriu = 0;
        using var form = PainelComHistorico(_ => [], () => abriu++);
        form.Show(); // PerformClick só age em botão visível
        var botao = FindButton(form, "Abrir pasta do histórico");
        botao.PerformClick();
        Assert.Equal(1, abriu);
    }

    [Fact]
    public async Task Modo_24h_mostra_carregamento_e_descarta_leitura_obsoleta_ao_voltar_ao_vivo()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        using var form = PainelComHistorico(_ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            return [new(agora.AddMinutes(-5), 52, 22, 8, 41)];
        });
        try
        {
            form.Show();
            form.SetDayMode(true);
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

            Assert.Equal(DayViewState.Loading, form.DayState);
            Assert.True(form.BannerVisible);
            Assert.Equal(MonitorBannerKind.Info, form.BannerKind);
            Assert.Contains("Carregando", form.BannerText);
            Assert.Equal("Carregando histórico de 24 h...", form.TempChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.CpuChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.GpuChartMessage);
            Assert.Equal("Carregando histórico de 24 h...", form.RamChartMessage);
            Assert.True(form.DiskLiveBadgeVisible);
            Assert.True(form.BatteryLiveBadgeVisible);

            // Volta ao vivo antes de a leitura terminar: resultado antigo deve ser descartado.
            form.SetDayMode(false);
            release.Set();
            await form.LastDayLoadTask.WaitAsync(TimeSpan.FromSeconds(5));
            Application.DoEvents();

            Assert.False(form.DayMode);
            Assert.Equal(DayViewState.Idle, form.DayState);
            Assert.False(form.BannerVisible);
            Assert.False(form.DiskLiveBadgeVisible);
            Assert.False(form.BatteryLiveBadgeVisible);
            Assert.Null(form.TempChartMessage);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// Espera a leitura de 24 h terminar e bombeia a fila de mensagens desta thread (a do formulário) até o resultado
    /// postado via BeginInvoke ser aplicado. Um único DoEvents após um await podia rodar em outra thread ou antes do post.
    /// </summary>
    private static void AguardarLeituraDoDia(MainForm form, Func<bool> aplicado)
    {
        Assert.True(form.LastDayLoadTask.Wait(TimeSpan.FromSeconds(5)));
        var limite = DateTime.UtcNow.AddSeconds(5);
        while (!aplicado() && DateTime.UtcNow < limite)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Modo_24h_exibe_erro_com_tentar_novamente_quando_leitura_lanca_excecao()
    {
        int tentativas = 0;
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        using var form = new MainForm(
            _ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(),
            readHistoryResult: _ =>
            {
                if (Interlocked.Increment(ref tentativas) == 1)
                    throw new IOException("arquivo bloqueado pelo Excel");
                return new HistoryReadResult([new(agora.AddMinutes(-5), 58, 25, 10, 44)], []);
            });
        form.Show();

        form.SetDayMode(true);
        AguardarLeituraDoDia(form, () => form.DayState == DayViewState.Error);

        Assert.Equal(DayViewState.Error, form.DayState);
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("arquivo bloqueado pelo Excel", form.BannerText);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Equal("Não foi possível ler o histórico de 24 h", form.TempChartMessage);

        FindButton(form, "Tentar novamente").PerformClick();
        AguardarLeituraDoDia(form, () => form.DayState == DayViewState.Loaded);

        Assert.Equal(2, tentativas);
        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.False(form.BannerVisible);
        Assert.Null(form.TempChartMessage);
    }

    [Fact]
    public void Modo_24h_trata_erros_totais_e_parciais_do_HistoryReadResult()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetDayMode(true);

        form.ApplyDay(new HistoryReadResult([], [new HistoryReadError(@"C:\hist\2026-11-18.csv", "Acesso negado")]), agora);
        Assert.Equal(DayViewState.Error, form.DayState);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("2026-11-18.csv", form.BannerText);
        Assert.Contains("Acesso negado", form.BannerText);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Equal("Não foi possível ler o histórico de 24 h", form.TempChartMessage);

        form.ApplyDay(new HistoryReadResult(
            [new(agora.AddMinutes(-5), 55, 20, 10, 40)],
            [new HistoryReadError(@"C:\hist\2026-11-18.csv", "Em uso")]), agora);
        Assert.Equal(DayViewState.PartialError, form.DayState);
        Assert.Equal(MonitorBannerKind.Warning, form.BannerKind);
        Assert.True(form.BannerRetryVisible);
        Assert.True(form.BannerFolderVisible);
        Assert.Null(form.TempChartMessage);
    }

    [Fact]
    public void Modo_24h_com_temperatura_toda_NaN_exibe_estado_vazio_enquanto_outras_metricas_desenham()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetDayMode(true);
        form.ApplyDay([
            new(agora.AddMinutes(-10), double.NaN, 20, 10, 40),
            new(agora.AddMinutes(-5), double.NaN, 30, 15, 45),
        ], agora);

        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.Equal("Sem histórico nas últimas 24 h", form.TempChartMessage);
        Assert.Null(form.CpuChartMessage);
        Assert.Null(form.GpuChartMessage);
        Assert.Null(form.RamChartMessage);
        Assert.Contains("sem histórico disponível", form.TempGraph.AccessibilityObject.Description);
    }

    [Fact]
    public void Modo_24h_exibe_selo_ao_vivo_em_Disco_e_Bateria_com_acessibilidade_correspondente()
    {
        using var form = PainelComHistorico(_ => []);
        form.Show();
        form.Push(new Snapshot(30, 2.5, 100, 10, 10, 0, 1e9, 10e9, 32e9, 18, 1e6, 2e6, 300e9, [55]));

        Assert.False(form.DiskLiveBadgeVisible);
        Assert.False(form.BatteryLiveBadgeVisible);

        form.SetDayMode(true);
        Assert.True(form.DiskLiveBadgeVisible);
        Assert.True(form.BatteryLiveBadgeVisible);
        Assert.Equal("Ao vivo (1 min)", form.DiskLiveBadgeText);
        Assert.Equal("Ao vivo (1 min)", form.BatteryLiveBadgeText);
        Assert.Contains("ao vivo (último minuto, sem histórico de 24 h)", form.DiskGraph.AccessibilityObject.Name);
        Assert.Contains("ao vivo (último minuto, sem histórico de 24 h)", form.BatteryGraph.AccessibilityObject.Name);

        form.SetDayMode(false);
        Assert.False(form.DiskLiveBadgeVisible);
        Assert.False(form.BatteryLiveBadgeVisible);
        Assert.Contains("último minuto", form.DiskGraph.AccessibilityObject.Name);
        Assert.DoesNotContain("sem histórico de 24 h", form.DiskGraph.AccessibilityObject.Name);
    }

    [Fact]
    public void Historico_desligado_exibe_banner_em_24h_com_botao_para_Configuracoes_e_colapsa_ao_vivo()
    {
        using var form = PainelComHistorico(_ => []);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        form.Show();
        form.SetHistoryEnabled(false);

        Assert.False(form.BannerVisible); // ao vivo sem erro: banner colapsado

        form.SetDayMode(true);
        form.ApplyDay([new(agora.AddMinutes(-5), 54, 22, 9, 41)], agora);

        Assert.Equal(DayViewState.Loaded, form.DayState);
        Assert.Null(form.TempChartMessage); // dados anteriores ainda renderizam
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Info, form.BannerKind);
        Assert.Contains("desligada", form.BannerText);
        Assert.True(form.BannerSettingsVisible);

        FindButton(form, "Abrir Configurações").PerformClick();
        Assert.Equal(PanelTab.Settings, form.Tab);
    }

    [Fact]
    public void Status_de_gravacao_do_historico_aparece_no_banner_e_na_barra_e_limpa_ao_recuperar()
    {
        using var form = PainelComHistorico(_ => []);
        form.Show();

        form.SetHistoryWriteStatus(new HistoryWriteStatus("Arquivo aberto no Excel", PendingRows: 1440, DroppedRows: 12));
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Warning, form.BannerKind);
        Assert.Contains("1440", form.BannerText);
        Assert.Contains("12", form.BannerText);
        Assert.Contains("Arquivo aberto no Excel", form.BannerText);
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("falha ao gravar histórico", form.StatusText);
        Assert.Equal("Arquivo aberto no Excel", form.StatusToolTip);

        form.SetHistoryWriteStatus(HistoryWriteStatus.Healthy);
        Assert.False(form.BannerVisible);
        Assert.Equal(Theme.Muted, form.StatusColor);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));
    }

    [Fact]
    public void Falha_ao_abrir_pasta_do_historico_nao_lanca_e_exibe_erro_acionavel()
    {
        int chamadas = 0;
        using var form = PainelComHistorico(_ => [], () =>
        {
            if (Interlocked.Increment(ref chamadas) == 1)
                throw new UnauthorizedAccessException("Acesso negado à pasta");
        });
        form.Show();

        var botao = FindButton(form, "Abrir pasta do histórico");
        botao.PerformClick();

        Assert.Equal(1, chamadas);
        Assert.True(form.BannerVisible);
        Assert.Equal(MonitorBannerKind.Error, form.BannerKind);
        Assert.Contains("Acesso negado à pasta", form.BannerText);
        Assert.Equal(Theme.TempWarm, form.StatusColor);
        Assert.Contains("erro ao abrir pasta do histórico", form.StatusText);

        botao.PerformClick();
        Assert.Equal(2, chamadas);
        Assert.False(form.BannerVisible);
        Assert.Equal(Theme.Muted, form.StatusColor);
    }

    [Fact]
    public void ComputeModesWrapWidths_calcula_larguras_sem_estourar_viewport()
    {
        var (descMax, advMax) = MainForm.ComputeModesWrapWidths(
            viewportWidth: 800, paddingHorizontal: 24, tableMarginHorizontal: 8, buttonColWidth: 138, descMarginHorizontal: 11, advancedMarginHorizontal: 8);
        Assert.Equal(800 - 24 - 8 - 138 - 11, descMax);
        Assert.Equal(800 - 24 - 8, advMax);

        var (minDesc, minAdv) = MainForm.ComputeModesWrapWidths(100, 24, 8, 138, 11, 8);
        Assert.Equal(120, minDesc);
        Assert.Equal(120, minAdv);
    }

    [Fact]
    public void MainForm_usa_AutoSize_nos_rotulos_e_WrapContents_no_Avancado()
    {
        using var form = Painel();
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Modes);

        var status = form.Controls.OfType<Label>().Single(l => l.Dock == DockStyle.Bottom);
        Assert.True(status.AutoSize);

        var host = form.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Fill);
        var modes = host.Controls.OfType<FlowLayoutPanel>().Single(p => p.Visible);
        var advanced = modes.Controls.OfType<FlowLayoutPanel>().Single();
        Assert.True(advanced.WrapContents);
        Assert.True(advanced.MaximumSize.Width > 0);

        var table = modes.Controls.OfType<TableLayoutPanel>().Single();
        var descriptions = table.Controls.OfType<Label>().ToList();
        Assert.Equal(PowerService.Modes.Length, descriptions.Count);
        Assert.All(descriptions, d => Assert.True(d.MaximumSize.Width > 0));
    }

    private static Button FindButton(Control root, string text) =>
        FindButtonOrNull(root, text) ?? throw new InvalidOperationException(text);

    private static Button? FindButtonOrNull(Control root, string text)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Button b && b.Text == text) return b;
            if (FindButtonOrNull(c, text) is { } inner) return inner;
        }
        return null;
    }

    private static void SendKeysTo(MainForm form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}

public class NotchTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);

    [Theory]
    [InlineData(1884, 500, (int)DockEdges.Right)]             // borda direita: vertical
    [InlineData(0, 500, (int)DockEdges.Left)]
    [InlineData(900, 0, (int)DockEdges.Top)]
    [InlineData(900, 1004, (int)DockEdges.Bottom)]
    [InlineData(1884, 0, (int)(DockEdges.Top | DockEdges.Right))] // canto: toca as duas
    [InlineData(900, 500, (int)DockEdges.None)]               // solta no meio
    public void Bordas_que_a_pilula_toca(int x, int y, int esperado) =>
        Assert.Equal((DockEdges)esperado, PillDock.Edges(new Rectangle(x, y, 36, 36), Area));

    [Fact]
    public void Cantos_do_lado_da_tela_ficam_retos()
    {
        Assert.Equal((18, 0, 0, 18), PillDock.Corners(18, DockEdges.Right));
        Assert.Equal((0, 0, 18, 18), PillDock.Corners(18, DockEdges.Top));
        Assert.Equal((0, 0, 0, 18), PillDock.Corners(18, DockEdges.Top | DockEdges.Right));
        Assert.Equal((18, 18, 18, 18), PillDock.Corners(18, DockEdges.None));
    }

    [Fact]
    public void CreateRoundedPath_gera_caminho_fechado_e_tolera_limites_vazios()
    {
        using var path = FloatingForm.CreateRoundedPath(new RectangleF(0.5f, 0.5f, 279f, 243f), 13.5f, 13.5f, 13.5f, 13.5f);
        Assert.True(path.PointCount > 0);
        var bounds = path.GetBounds();
        Assert.InRange(bounds.Left, 0.4f, 0.6f);
        Assert.InRange(bounds.Top, 0.4f, 0.6f);
        Assert.InRange(bounds.Right, 279.4f, 279.6f);
        Assert.InRange(bounds.Bottom, 243.4f, 243.6f);

        using var clamped = FloatingForm.CreateRoundedPath(new RectangleF(0f, 0f, 20f, 10f), 50f, 50f, 50f, 50f);
        Assert.True(clamped.PointCount > 0);

        using var empty = FloatingForm.CreateRoundedPath(RectangleF.Empty, 14f, 14f, 14f, 14f);
        Assert.Equal(0, empty.PointCount);
    }
}

public class SettingsPageTests
{
    private static SettingsPage Pagina(List<Settings> salvas, Func<Settings, string?>? erro = null)
    {
        SettingsPage? pagina = null;
        var atual = new Settings();
        pagina = new SettingsPage(edit =>
        {
            var next = edit(atual);
            string? e = erro?.Invoke(next);
            if (e is null) atual = next;
            salvas.Add(atual);
            pagina!.Show(atual, startup: false); // como o TrayApp: devolve o que ficou salvo
            return e;
        }, _ => { });
        pagina.Show(atual, startup: false);
        return pagina;
    }

    [Fact]
    public void Mostrar_nao_dispara_mudanca()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Show(new Settings(AlertCelsius: 80, AlertSeconds: 10, AutoCool: true, ShowPill: false, Hotkey: "Ctrl+Alt+K"), startup: true);
        Assert.Empty(salvas);
        Assert.False(pagina.Pill.Checked);
        Assert.True(pagina.Startup.Checked);
        Assert.Equal(80, pagina.AlertCelsius.Value);
        Assert.Equal("Ctrl+Alt+K", pagina.Hotkey.Text);
    }

    [Fact]
    public void Cada_controle_muda_so_o_seu_campo()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Pill.Checked = false;
        pagina.AutoCool.Checked = true;
        pagina.AlertCelsius.Value = 85;
        pagina.AlertSeconds.Value = 45;

        var s = salvas[^1];
        Assert.Equal(new Settings(ShowPill: false, AutoCool: true, AlertCelsius: 85, AlertSeconds: 45), s);
    }

    [Fact]
    public void ModeOsd_sincroniza_e_altera_ShowModeOsd()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        Assert.True(pagina.ModeOsd.Checked);

        pagina.Show(new Settings(ShowModeOsd: false), startup: false);
        Assert.Empty(salvas);
        Assert.False(pagina.ModeOsd.Checked);

        pagina.ModeOsd.Checked = true;
        Assert.True(salvas[^1].ShowModeOsd);

        pagina.ModeOsd.Checked = false;
        Assert.False(salvas[^1].ShowModeOsd);
    }

    [Theory]
    [InlineData("Ctrl+Alt+K", "Ctrl+Alt+K", "Atalho registrado.")]
    [InlineData("", "", "Atalho desligado.")]
    public void Atalho_valido_e_salvo(string texto, string salvo, string aviso)
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Hotkey.Text = texto;
        pagina.ApplyHotkey();
        Assert.Equal(salvo, Assert.Single(salvas).Hotkey);
        Assert.Equal(aviso, pagina.HotkeyStatus.Text);
    }

    [Fact]
    public void Atalho_invalido_nem_chega_ao_TrayApp()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Hotkey.Text = "K";
        pagina.ApplyHotkey();
        Assert.Empty(salvas);
        Assert.Equal("Atalho inválido.", pagina.HotkeyStatus.Text);
    }

    [Fact]
    public void Atalho_em_uso_mostra_o_erro_e_volta_ao_anterior()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas, next => next.Hotkey == "Ctrl+Alt+K" ? "em uso" : null);
        pagina.Hotkey.Text = "Ctrl+Alt+K";
        pagina.ApplyHotkey();
        Assert.Equal("em uso", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
        Assert.Equal(HotkeyService.Default, pagina.Hotkey.Text);
    }

    [Fact]
    public void ApplyHotkey_usa_callback_direcionado_com_a_acao_certa()
    {
        List<TrayApp.HotkeyAction> retried = [];
        int genericChanges = 0;
        var atual = new Settings();
        SettingsPage? pagina = null;
        pagina = new SettingsPage(
            edit =>
            {
                genericChanges++;
                atual = edit(atual);
                pagina!.Show(atual, startup: false);
                return null;
            },
            _ => { },
            applyHotkey: (action, edit) =>
            {
                retried.Add(action);
                atual = edit(atual);
                pagina!.Show(atual, startup: false);
                return null;
            });
        pagina.Show(atual, startup: false);

        pagina.ApplyHotkey();
        pagina.ApplyCycleModeHotkey();
        pagina.ApplyQuickPanelHotkey();
        pagina.AlertCelsius.Value = 85;

        Assert.Equal(
            [TrayApp.HotkeyAction.DisplayOff, TrayApp.HotkeyAction.CycleMode, TrayApp.HotkeyAction.QuickPanel],
            retried);
        Assert.Equal(1, genericChanges);
    }

    [Fact]
    public void Atalho_invalido_e_conflito_usam_TempHot_e_sucesso_usa_Muted()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas, next => next.Hotkey == "Ctrl+Alt+J" ? "em uso" : null);

        pagina.Hotkey.Text = "K";
        pagina.ApplyHotkey();
        Assert.Equal("Atalho inválido.", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
        Assert.True(pagina.HotkeyStatus.Visible);

        pagina.Hotkey.Text = "Ctrl+Alt+J";
        pagina.ApplyHotkey();
        Assert.Equal("em uso", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
        Assert.True(pagina.HotkeyStatus.Visible);

        pagina.Hotkey.Text = "Ctrl+Alt+K";
        pagina.ApplyHotkey();
        Assert.Equal("Atalho registrado.", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.Muted, pagina.HotkeyStatus.ForeColor);
        Assert.True(pagina.HotkeyStatus.Visible);

        pagina.Hotkey.Text = "";
        pagina.ApplyHotkey();
        Assert.Equal("Atalho desligado.", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.Muted, pagina.HotkeyStatus.ForeColor);
        Assert.True(pagina.HotkeyStatus.Visible);
    }

    [Fact]
    public void Mostrar_com_atalho_sem_foco_restaura_texto_e_limpa_erro_invalido()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Hotkey.Text = "K";
        pagina.ApplyHotkey();
        Assert.Equal("Atalho inválido.", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);

        pagina.Show(new Settings(Hotkey: "Ctrl+Alt+Shift+D"), startup: false);

        Assert.Equal("Ctrl+Alt+Shift+D", pagina.Hotkey.Text);
        Assert.Equal("", pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.Muted, pagina.HotkeyStatus.ForeColor);
        Assert.False(pagina.HotkeyStatus.Visible);
    }

    [Fact]
    public void ComputeWrapWidth_calcula_largura_responsiva_e_respeita_minimo()
    {
        Assert.Equal(761, SettingsPage.ComputeWrapWidth(viewportWidth: 800, paddingHorizontal: 24, labelMarginHorizontal: 15));
        Assert.Equal(120, SettingsPage.ComputeWrapWidth(viewportWidth: 100, paddingHorizontal: 24, labelMarginHorizontal: 15));
    }

    [Fact]
    public void Conflito_longo_de_atalho_em_820x600_quebra_sem_rolagem_horizontal()
    {
        const string conflito = "Não consegui registrar Ctrl+Alt+Shift+F12 (já em uso por outro programa). Ficou o atalho anterior.";
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas, _ => conflito);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), pagina);
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Settings);

        pagina.Hotkey.Text = "Ctrl+Alt+Shift+F12";
        pagina.ApplyHotkey();
        pagina.PerformLayout();
        pagina.ListPanel.PerformLayout();

        Assert.Same(pagina.ListPanel, pagina.HotkeyStatus.Parent);
        Assert.True(pagina.HotkeyStatus.Visible);
        Assert.Equal(conflito, pagina.HotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.HotkeyStatus.ForeColor);
        Assert.True(pagina.HotkeyStatus.MaximumSize.Width > 0);
        Assert.True(pagina.HotkeyStatus.MaximumSize.Width <= pagina.ListPanel.ClientSize.Width);
        Assert.False(pagina.ListPanel.HorizontalScroll.Visible);
    }

    [Fact]
    public void Novos_atalhos_mostram_salvam_desligam_e_mostram_erros_independentemente()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas, next =>
            next.CycleModeHotkey == "Ctrl+Alt+J" ? "em uso" :
            next.QuickPanelHotkey == "Ctrl+Alt+Shift+D" ? "colisão" : null);

        Assert.Equal(HotkeyService.DefaultCycleMode, pagina.CycleModeHotkey.Text);
        Assert.Equal(HotkeyService.DefaultQuickPanel, pagina.QuickPanelHotkey.Text);

        pagina.CycleModeHotkey.Text = "M";
        pagina.ApplyCycleModeHotkey();
        Assert.Empty(salvas);
        Assert.Equal("Atalho inválido.", pagina.CycleModeHotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.CycleModeHotkeyStatus.ForeColor);
        Assert.False(pagina.HotkeyStatus.Visible);

        pagina.CycleModeHotkey.Text = "Ctrl+Alt+J";
        pagina.ApplyCycleModeHotkey();
        Assert.Equal("em uso", pagina.CycleModeHotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.CycleModeHotkeyStatus.ForeColor);
        Assert.Equal(HotkeyService.DefaultCycleMode, pagina.CycleModeHotkey.Text);

        pagina.CycleModeHotkey.Text = "Ctrl+Alt+1";
        pagina.ApplyCycleModeHotkey();
        Assert.Equal("Ctrl+Alt+1", salvas[^1].CycleModeHotkey);
        Assert.Equal("Atalho registrado.", pagina.CycleModeHotkeyStatus.Text);
        Assert.Equal(Theme.Muted, pagina.CycleModeHotkeyStatus.ForeColor);

        pagina.QuickPanelHotkey.Text = "Ctrl+Alt+Shift+D";
        pagina.ApplyQuickPanelHotkey();
        Assert.Equal("colisão", pagina.QuickPanelHotkeyStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.QuickPanelHotkeyStatus.ForeColor);
        Assert.Equal(HotkeyService.DefaultQuickPanel, pagina.QuickPanelHotkey.Text);

        pagina.QuickPanelHotkey.Text = "";
        pagina.ApplyQuickPanelHotkey();
        Assert.Equal("", salvas[^1].QuickPanelHotkey);
        Assert.Equal("Atalho desligado.", pagina.QuickPanelHotkeyStatus.Text);
        Assert.Equal(Theme.Muted, pagina.QuickPanelHotkeyStatus.ForeColor);
    }

    [Fact]
    public void Novos_atalhos_tem_AccessibleName_em_portugues()
    {
        using var pagina = new SettingsPage(_ => null, _ => { });
        Assert.Equal("Atalho para desligar a tela", pagina.Hotkey.AccessibleName);
        Assert.Equal("Atalho para alternar modo de energia", pagina.CycleModeHotkey.AccessibleName);
        Assert.Equal("Atalho para abrir ou fechar o painel rápido", pagina.QuickPanelHotkey.AccessibleName);
    }

    [Fact]
    public void Modo_automatico_mostra_o_padrao_sem_salvar()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        Assert.Empty(salvas);
        Assert.False(pagina.AutoOn.Checked);
        Assert.Equal("Economia", pagina.OnBattery.SelectedItem);
        Assert.Equal("Equilibrado", pagina.OnAc.SelectedItem);
        Assert.Equal("ffmpeg → Frio", Assert.Single(pagina.Programs.Items));
    }

    [Fact]
    public void Ligar_o_modo_automatico_grava_com_as_regras_de_exemplo()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.AutoOn.Checked = true;
        var regras = salvas[^1].Auto!;
        Assert.True(regras.Enabled);
        Assert.Equal(new ProgramRule("ffmpeg", "Frio"), Assert.Single(regras.Programs!));
    }

    [Fact]
    public void Modos_de_tomada_e_bateria_mudam_so_o_seu_campo_e_nenhum_vira_null()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.OnAc.SelectedItem = "Alto";
        Assert.Equal(("Economia", "Alto"), (salvas[^1].Auto!.OnBattery, salvas[^1].Auto!.OnAc));
        pagina.OnBattery.SelectedItem = "(nenhum)";
        Assert.Null(salvas[^1].Auto!.OnBattery);
        Assert.Equal("Alto", salvas[^1].Auto!.OnAc);
    }

    [Fact]
    public void Adicionar_e_remover_programa()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.ProgramName.Text = "  HandBrake.exe ";
        pagina.ProgramMode.SelectedItem = "Máximo";
        pagina.AddProgram();
        Assert.Equal(["ffmpeg → Frio", "HandBrake.exe → Máximo"], pagina.Programs.Items.Cast<string>());
        Assert.Equal("", pagina.ProgramName.Text);

        pagina.ProgramName.Text = "handbrake"; // mesmo programa: troca o modo em vez de duplicar
        pagina.ProgramMode.SelectedItem = "Alto";
        pagina.AddProgram();
        Assert.Equal(["ffmpeg → Frio", "handbrake → Alto"], pagina.Programs.Items.Cast<string>());

        pagina.Programs.SelectedIndex = 0;
        pagina.RemoveProgram();
        Assert.Equal(new ProgramRule("handbrake", "Alto"), Assert.Single(salvas[^1].Auto!.Programs!));
    }

    [Fact]
    public void Nome_vazio_nao_adiciona_e_remover_sem_selecao_nao_faz_nada()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.ProgramName.Text = "   ";
        pagina.AddProgram();
        pagina.RemoveProgram();
        Assert.Empty(salvas);
    }

    private static KeyEventArgs EnviarKeyDown(Control control, Keys keyData)
    {
        var args = new KeyEventArgs(keyData);
        typeof(Control)
            .GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, [args]);
        return args;
    }

    [Fact]
    public void Enter_em_ProgramName_salva_regra_limpa_campo_e_suprime_beep()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.ProgramName.Text = "  obs64.exe ";
        pagina.ProgramMode.SelectedItem = "Alto";

        var ok = EnviarKeyDown(pagina.ProgramName, Keys.Enter);

        Assert.True(ok.SuppressKeyPress);
        Assert.Equal("", pagina.ProgramName.Text);
        Assert.False(pagina.ProgramAdd.Enabled);
        Assert.Equal(["ffmpeg → Frio", "obs64.exe → Alto"], pagina.Programs.Items.Cast<string>());
        Assert.Equal([new ProgramRule("ffmpeg", "Frio"), new ProgramRule("obs64.exe", "Alto")], salvas[^1].Auto!.Programs!);

        int totalAntes = salvas.Count;
        pagina.ProgramName.Text = "   ";
        var vazio = EnviarKeyDown(pagina.ProgramName, Keys.Enter);
        Assert.True(vazio.SuppressKeyPress);
        Assert.Equal(totalAntes, salvas.Count);
    }

    [Fact]
    public void Botoes_de_regras_refletem_estados_habilitados_e_desabilitados()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        Assert.False(pagina.ProgramAdd.Enabled);
        Assert.False(pagina.ProgramRemove.Enabled);
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.False(pagina.ProgramMoveDown.Enabled);

        pagina.ProgramName.Text = "   ";
        Assert.False(pagina.ProgramAdd.Enabled);

        pagina.ProgramName.Text = "obs";
        Assert.True(pagina.ProgramAdd.Enabled);

        pagina.ProgramMode.SelectedIndex = -1;
        Assert.False(pagina.ProgramAdd.Enabled);

        pagina.ProgramMode.SelectedItem = "Alto";
        Assert.True(pagina.ProgramAdd.Enabled);

        pagina.AddProgram();
        Assert.False(pagina.ProgramAdd.Enabled);
        Assert.False(pagina.ProgramRemove.Enabled);

        pagina.ProgramName.Text = "vlc";
        pagina.ProgramMode.SelectedItem = "Economia";
        pagina.AddProgram();

        pagina.Programs.SelectedIndex = 0;
        Assert.True(pagina.ProgramRemove.Enabled);
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.True(pagina.ProgramMoveDown.Enabled);

        pagina.Programs.SelectedIndex = 1;
        Assert.True(pagina.ProgramRemove.Enabled);
        Assert.True(pagina.ProgramMoveUp.Enabled);
        Assert.True(pagina.ProgramMoveDown.Enabled);

        pagina.Programs.SelectedIndex = 2;
        Assert.True(pagina.ProgramRemove.Enabled);
        Assert.True(pagina.ProgramMoveUp.Enabled);
        Assert.False(pagina.ProgramMoveDown.Enabled);

        pagina.Show(salvas[^1], startup: false);
        Assert.False(pagina.ProgramRemove.Enabled);
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.False(pagina.ProgramMoveDown.Enabled);
    }

    [Fact]
    public void Atualizar_regra_existente_preserva_posicao_na_lista_com_ou_sem_exe()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        pagina.ProgramName.Text = "obs.exe";
        pagina.ProgramMode.SelectedItem = "Alto";
        pagina.AddProgram();

        pagina.ProgramName.Text = "vlc";
        pagina.ProgramMode.SelectedItem = "Economia";
        pagina.AddProgram();

        // Atualiza a primeira regra (com .exe) mantendo índice 0.
        pagina.ProgramName.Text = "ffmpeg.exe";
        pagina.ProgramMode.SelectedItem = "Máximo";
        pagina.AddProgram();

        Assert.Equal(
            [new ProgramRule("ffmpeg.exe", "Máximo"), new ProgramRule("obs.exe", "Alto"), new ProgramRule("vlc", "Economia")],
            salvas[^1].Auto!.Programs!);

        // Atualiza a segunda regra (sem .exe) mantendo índice 1.
        pagina.ProgramName.Text = "OBS";
        pagina.ProgramMode.SelectedItem = "Frio";
        pagina.AddProgram();

        Assert.Equal(
            [new ProgramRule("ffmpeg.exe", "Máximo"), new ProgramRule("OBS", "Frio"), new ProgramRule("vlc", "Economia")],
            salvas[^1].Auto!.Programs!);
    }

    [Fact]
    public void Reordenar_regras_com_Subir_Descer_e_Alt_mantem_selecao_e_persiste_ordem()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        pagina.ProgramName.Text = "obs";
        pagina.ProgramMode.SelectedItem = "Alto";
        pagina.AddProgram();

        pagina.ProgramName.Text = "vlc";
        pagina.ProgramMode.SelectedItem = "Economia";
        pagina.AddProgram();

        // Seleciona o último item e sobe via MoveProgram(-1).
        pagina.Programs.SelectedIndex = 2;
        pagina.MoveProgram(-1);
        Assert.Equal(1, pagina.Programs.SelectedIndex);
        Assert.Equal(["ffmpeg", "vlc", "obs"], salvas[^1].Auto!.Programs!.Select(p => p.Process));
        Assert.True(pagina.ProgramMoveUp.Enabled);
        Assert.True(pagina.ProgramMoveDown.Enabled);

        // Sobe até o topo com Alt+Up.
        var altUp = EnviarKeyDown(pagina.Programs, Keys.Alt | Keys.Up);
        Assert.True(altUp.Handled);
        Assert.True(altUp.SuppressKeyPress);
        Assert.Equal(0, pagina.Programs.SelectedIndex);
        Assert.Equal(["vlc", "ffmpeg", "obs"], salvas[^1].Auto!.Programs!.Select(p => p.Process));
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.True(pagina.ProgramMoveDown.Enabled);

        // Tentar subir além do topo não salva novamente.
        int salvosNoTopo = salvas.Count;
        pagina.MoveProgram(-1);
        Assert.Equal(salvosNoTopo, salvas.Count);

        // Desce com Alt+Down.
        var altDown = EnviarKeyDown(pagina.Programs, Keys.Alt | Keys.Down);
        Assert.True(altDown.Handled);
        Assert.True(altDown.SuppressKeyPress);
        Assert.Equal(1, pagina.Programs.SelectedIndex);
        Assert.Equal(["ffmpeg", "vlc", "obs"], salvas[^1].Auto!.Programs!.Select(p => p.Process));

        // Desce até o fim e valida limite inferior.
        pagina.MoveProgram(1);
        Assert.Equal(2, pagina.Programs.SelectedIndex);
        Assert.False(pagina.ProgramMoveDown.Enabled);
        int salvosNoFim = salvas.Count;
        pagina.MoveProgram(1);
        Assert.Equal(salvosNoFim, salvas.Count);
    }

    [Fact]
    public void FillRunning_ordena_sem_duplicar_e_ignora_falha_sem_quebrar_ProgramName()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        pagina.FillRunning(() => ["obs", "OBS", "ffmpeg", "  ", "blender"]);
        Assert.Equal(["blender", "ffmpeg", "obs"], pagina.ProgramName.Items.Cast<string>());

        var ex = Record.Exception(() => pagina.FillRunning(() => throw new InvalidOperationException("falha ao listar processos")));
        Assert.Null(ex);
        Assert.Equal(["blender", "ffmpeg", "obs"], pagina.ProgramName.Items.Cast<string>());

        pagina.ProgramName.Text = "obs";
        Assert.True(pagina.ProgramAdd.Enabled);
    }

    [Fact]
    public void Theme_WrapRow_e_UpdateWrap_respeitam_viewport_em_820x600_estreito_e_RescaleDpi()
    {
        var label = Theme.Caption("Teste");
        using var wrapRow = Theme.WrapRow(label);
        Assert.True(wrapRow.AutoSize);
        Assert.Equal(AutoSizeMode.GrowAndShrink, wrapRow.AutoSizeMode);
        Assert.True(wrapRow.WrapContents);
        Assert.Equal(new Padding(8, 0, 0, 0), wrapRow.Margin);

        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), pagina);
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Settings);

        pagina.UpdateWrap(force: true);
        pagina.PerformLayout();
        pagina.ListPanel.PerformLayout();

        Assert.Equal(3, pagina.WrapRows.Count);
        int viewportW = pagina.ListPanel.ClientSize.Width;
        foreach (var row in pagina.WrapRows)
        {
            Assert.True(row.WrapContents);
            Assert.True(row.AutoSize);
            Assert.Equal(AutoSizeMode.GrowAndShrink, row.AutoSizeMode);
            Assert.InRange(row.MaximumSize.Width, 120, viewportW);
        }
        int programsCapInicial = Theme.Scale(SettingsPage.ProgramsMaxWidth, pagina.CurrentDpi);
        int progressCapInicial = Theme.Scale(SettingsPage.UpdateProgressMaxWidth, pagina.CurrentDpi);
        Assert.InRange(pagina.Programs.Width, 120, Math.Min(programsCapInicial, viewportW));
        Assert.InRange(pagina.UpdateProgress.Width, 120, Math.Min(progressCapInicial, viewportW));
        Assert.False(pagina.ListPanel.HorizontalScroll.Visible);

        pagina.RescaleDpi(96, 144);
        pagina.PerformLayout();
        pagina.ListPanel.PerformLayout();
        int viewportAfterDpi = pagina.ListPanel.ClientSize.Width;
        foreach (var row in pagina.WrapRows)
            Assert.InRange(row.MaximumSize.Width, 120, viewportAfterDpi);
        int programsCap144 = Theme.Scale(SettingsPage.ProgramsMaxWidth, 144);
        int progressCap144 = Theme.Scale(SettingsPage.UpdateProgressMaxWidth, 144);
        Assert.Equal(
            Math.Min(programsCap144, SettingsPage.ComputeWrapWidth(viewportAfterDpi, pagina.ListPanel.Padding.Horizontal, pagina.Programs.Margin.Horizontal)),
            pagina.Programs.Width);
        Assert.Equal(
            Math.Min(progressCap144, SettingsPage.ComputeWrapWidth(viewportAfterDpi, pagina.ListPanel.Padding.Horizontal, pagina.UpdateProgress.Margin.Horizontal)),
            pagina.UpdateProgress.Width);
        Assert.False(pagina.ListPanel.HorizontalScroll.Visible);

        // Em viewport estreito, Programs e UpdateProgress encolhem abaixo dos limites escalados pelo DPI.
        using var paginaEstreita = Pagina(salvas);
        paginaEstreita.Size = new Size(280, 600);
        paginaEstreita.ListPanel.Size = new Size(280, 600);
        paginaEstreita.UpdateWrap(force: true);
        int limiteEsperado = SettingsPage.ComputeWrapWidth(
            paginaEstreita.ListPanel.ClientSize.Width,
            paginaEstreita.ListPanel.Padding.Horizontal,
            paginaEstreita.Programs.Margin.Horizontal);
        int programsCapEstreito = Theme.Scale(SettingsPage.ProgramsMaxWidth, paginaEstreita.CurrentDpi);
        int progressCapEstreito = Theme.Scale(SettingsPage.UpdateProgressMaxWidth, paginaEstreita.CurrentDpi);
        Assert.Equal(limiteEsperado, paginaEstreita.Programs.Width);
        Assert.True(paginaEstreita.Programs.Width < programsCapEstreito);
        Assert.Equal(limiteEsperado, paginaEstreita.UpdateProgress.Width);
        Assert.True(paginaEstreita.UpdateProgress.Width < progressCapEstreito);
        foreach (var row in paginaEstreita.WrapRows)
            Assert.True(row.MaximumSize.Width <= paginaEstreita.ListPanel.ClientSize.Width);
    }

    [Fact]
    public void UpdateWrap_escala_limites_de_Programs_e_UpdateProgress_em_150_e_200_por_cento_e_limita_ao_viewport()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Size = new Size(1000, 600);
        pagina.ListPanel.Size = new Size(1000, 600);

        pagina.RescaleDpi(96, 144);
        Assert.Equal(144, pagina.CurrentDpi);
        Assert.Equal(495, pagina.Programs.Width);
        Assert.Equal(630, pagina.UpdateProgress.Width);

        pagina.RescaleDpi(144, 192);
        Assert.Equal(192, pagina.CurrentDpi);
        Assert.Equal(660, pagina.Programs.Width);
        Assert.Equal(840, pagina.UpdateProgress.Width);

        // Quando o viewport fica menor que os tetos escalados, ambos encolhem para não criar rolagem horizontal.
        pagina.Size = new Size(500, 600);
        pagina.ListPanel.Size = new Size(500, 600);
        pagina.UpdateWrap(force: true);
        int limiteViewport = SettingsPage.ComputeWrapWidth(
            pagina.ListPanel.ClientSize.Width,
            pagina.ListPanel.Padding.Horizontal,
            pagina.Programs.Margin.Horizontal);
        Assert.Equal(limiteViewport, pagina.Programs.Width);
        Assert.Equal(limiteViewport, pagina.UpdateProgress.Width);
    }
}

public class PillTests
{
    private static Snapshot Snap(double cpu, double gpu, double ramUsed, double temp) =>
        new(cpu, 2.1, 90, gpu, 0, 0, 0, ramUsed, 100, 0, 0, 0, 0, [temp]);

    [Fact]
    public void Arredonda_os_valores_mostrados()
    {
        var a = PillState.From(Snap(cpu: 12.6, gpu: 2.4, ramUsed: 60.6, temp: 54.4) with { DiskActive = 14.6 });
        Assert.Equal(new PillState(54, 13, 2, 61, 15), a);

        // Valores que arredondam igual geram estado igual: a pílula não redesenha.
        var b = PillState.From(Snap(cpu: 12.9, gpu: 1.6, ramUsed: 60.9, temp: 54.2) with { DiskActive = 15.2 });
        Assert.True(a == b);
    }

    [Fact]
    public void Estilos_da_janela_nao_roubam_foco_nem_aparecem_na_barra()
    {
        using var form = new PillForm();
        _ = form.Handle;
        int ex = GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        Assert.False(form.ShowInTaskbar);
        Assert.True(form.TopMost);
    }

    [Fact]
    public void Push_repetido_nao_quebra_a_janela()
    {
        using var form = new PillForm();
        _ = form.Handle;
        var s = Snap(cpu: 12.6, gpu: 2.4, ramUsed: 60.6, temp: 54.4);
        form.Push(s);
        form.Push(s);
        Assert.False(form.IsDisposed);
        Assert.True(form.IsHandleCreated);
    }

    [Fact]
    public void Restore_apos_descarte_ignora_sem_erro()
    {
        var form = new PillForm();
        _ = form.Handle;
        form.Dispose();

        form.Restore(null, null);
        Assert.True(form.IsDisposed);
    }

    [Theory]
    [InlineData(Orientation.Vertical, 1f)]
    [InlineData(Orientation.Vertical, 1.25f)]
    [InlineData(Orientation.Vertical, 1.5f)]
    [InlineData(Orientation.Vertical, 2f)]
    [InlineData(Orientation.Horizontal, 1f)]
    [InlineData(Orientation.Horizontal, 1.25f)]
    [InlineData(Orientation.Horizontal, 1.5f)]
    [InlineData(Orientation.Horizontal, 2f)]
    public void Linhas_nao_se_sobrepoem_e_cabem_na_janela(Orientation o, float scale)
    {
        var (size, items) = PillLayout.Compute(o, scale);
        var bounds = new Rectangle(Point.Empty, size);
        Assert.Equal(PillLayout.ItemCount, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            var it = items[i];
            Assert.True(bounds.Contains(it.Row), $"linha {i} fora da janela");
            Assert.True(it.Row.Contains(it.Value), $"valor {i} fora da linha");
            Assert.Equal(i is PillLayout.Cpu or PillLayout.Gpu or PillLayout.Ram or PillLayout.Disk, it.Meter is not null);
            if (it.Meter is { } m)
            {
                Assert.True(it.Row.Contains(m), $"medidor {i} fora da linha");
                Assert.False(m.IntersectsWith(it.Value), $"medidor {i} sobrepõe o valor");
            }
            for (int j = i + 1; j < items.Length; j++)
                Assert.False(it.Row.IntersectsWith(items[j].Row), $"linhas {i} e {j} se sobrepõem");
        }
    }

    [Fact]
    public void Vertical_tem_40_px_de_largura_e_linhas_de_metrica_de_32()
    {
        var (size, items) = PillLayout.Compute(Orientation.Vertical, 1f);
        Assert.Equal(40, size.Width);
        foreach (var i in new[] { PillLayout.Cpu, PillLayout.Gpu, PillLayout.Ram, PillLayout.Disk })
            Assert.Equal(32, items[i].Row.Height);
    }

    [Fact]
    public void Horizontal_tem_40_px_de_altura()
    {
        var (size, _) = PillLayout.Compute(Orientation.Horizontal, 1f);
        Assert.Equal(40, size.Height);
    }

    [Fact]
    public void Indisponivel_vira_null_no_estado()
    {
        var semTemp = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { Temps = [] });
        Assert.Null(semTemp.Temp);
        var semRam = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { RamTotal = 0 });
        Assert.Null(semRam.Ram);
        var semCpu = PillState.From(Snap(cpu: double.NaN, gpu: 2, ramUsed: 60, temp: 54));
        Assert.Null(semCpu.Cpu);
        var semDisco = PillState.From(Snap(cpu: 12, gpu: 2, ramUsed: 60, temp: 54) with { DiskActive = double.NaN });
        Assert.Null(semDisco.Disk);
    }

    [Fact]
    public void Nome_acessivel_de_cada_linha()
    {
        var st = new PillState(54, 13, 2, 61, 8);
        Assert.Equal("Temperatura: 54 graus", PillForm.RowName(PillLayout.Temp, st, null, false));
        Assert.Equal("Processador: 13 por cento", PillForm.RowName(PillLayout.Cpu, st, null, false));
        Assert.Equal("Memória RAM: indisponível", PillForm.RowName(PillLayout.Ram, st with { Ram = null }, null, false));
        Assert.Equal("Disco: 8 por cento", PillForm.RowName(PillLayout.Disk, st, null, false));
        Assert.Equal("Modo de energia: Personalizado", PillForm.RowName(PillLayout.Mode, st, null, false));
        Assert.Equal("Modo de energia: Frio, segundo plano ligado",
            PillForm.RowName(PillLayout.Mode, st, PowerService.ModeByName("Frio"), true));
        Assert.Equal("Modo de energia: Economia, automático",
            PillForm.RowName(PillLayout.Mode, st, PowerService.ModeByName("Economia"), false, auto: true));
        Assert.Equal(string.Empty, PillForm.RowName(-1, st, null, false));
        Assert.Equal(string.Empty, PillForm.RowName(PillLayout.ItemCount, st, null, false));
    }

    [Fact]
    public void Acessibilidade_expoe_linhas_e_valida_indices()
    {
        AccessibleObject? firstChild;
        using (var form = new PillForm())
        {
            _ = form.Handle;
            var snap = Snap(cpu: 13, gpu: 2, ramUsed: 61, temp: 54);
            var mode = PowerService.ModeByName("Frio");
            form.Push(snap);
            form.SetMode(mode, background: true);

            var ao = form.AccessibilityObject;
            Assert.Equal(PillLayout.ItemCount, ao.GetChildCount());
            Assert.Null(ao.GetChild(-1));
            Assert.Null(ao.GetChild(PillLayout.ItemCount));

            var expectedState = PillState.From(snap);
            for (int i = 0; i < PillLayout.ItemCount; i++)
            {
                var child = ao.GetChild(i);
                Assert.NotNull(child);
                Assert.Equal(PillForm.RowName(i, expectedState, mode, background: true), child!.Name);
                Assert.Equal(AccessibleRole.StaticText, child.Role);
                Assert.Same(ao, child.Parent);
                Assert.True(child.Bounds.Width > 0 && child.Bounds.Height > 0);
            }

            firstChild = ao.GetChild(0);
        }

        Assert.NotNull(firstChild);
        Assert.Equal(Rectangle.Empty, firstChild!.Bounds);
    }

    [Fact]
    public void Nome_acessivel_da_pilula_combina_titulo_e_resumo_ao_vivo()
    {
        using var form = new PillForm();
        _ = form.Handle;
        Assert.False(string.IsNullOrWhiteSpace(form.Text));
        Assert.Equal(form.Text, form.AccessibleName);

        var snap1 = Snap(cpu: 13, gpu: 2, ramUsed: 61, temp: 54);
        var mode1 = PowerService.ModeByName("Frio");
        form.Push(snap1);
        form.SetMode(mode1, background: true);

        var ao = form.AccessibilityObject;
        Assert.NotNull(ao.Name);
        Assert.StartsWith(form.Text, ao.Name);
        var st1 = PillState.From(snap1);
        for (int i = 0; i < PillLayout.ItemCount; i++)
            Assert.Contains(PillForm.RowName(i, st1, mode1, background: true), ao.Name);

        var snap2 = Snap(cpu: 77, gpu: 48, ramUsed: 82, temp: 81);
        var mode2 = PowerService.ModeByName("Economia");
        form.Push(snap2);
        form.SetMode(mode2, background: false, auto: true);

        var st2 = PillState.From(snap2);
        for (int i = 0; i < PillLayout.ItemCount; i++)
            Assert.Contains(PillForm.RowName(i, st2, mode2, background: false, auto: true), ao.Name);
    }

    [Fact]
    public void Janela_acompanha_a_orientacao()
    {
        using var form = new PillForm();
        _ = form.Handle;
        float k = form.DeviceDpi / 96f;
        form.PillOrientation = Orientation.Horizontal;
        Assert.Equal(PillLayout.Compute(Orientation.Horizontal, k).Size, form.ClientSize);
        form.PillOrientation = Orientation.Vertical;
        Assert.Equal(PillLayout.Compute(Orientation.Vertical, k).Size, form.ClientSize);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static extern int GetWindowLongW(IntPtr hwnd, int index);
}

public class TrayIconRendererTests
{
    [Theory]
    [InlineData(55, 90, 210, 120)]
    [InlineData(80, 255, 165, 60)]
    [InlineData(95, 255, 85, 85)]
    public void Color_by_temperature(double celsius, int r, int g, int b)
    {
        var c = TrayIconRenderer.TempColor(celsius);
        Assert.Equal((r, g, b), (c.R, c.G, c.B));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(54.0)]
    [InlineData(105.0)]
    public void Renders_icon_of_requested_size(double? celsius)
    {
        using var icon = TrayIconRenderer.Render(celsius, 24);
        Assert.Equal(24, icon.Width);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void Both_digits_are_drawn_without_wrapping(int size)
    {
        // Regressão: o texto quebrava de linha e só o primeiro dígito aparecia.
        using var icon = TrayIconRenderer.Render(57, size);
        using var bmp = icon.ToBitmap();
        int Colored(int x0, int x1)
        {
            int n = 0;
            for (int x = x0; x < x1; x++)
                for (int y = 0; y < size; y++)
                    if (bmp.GetPixel(x, y).G > 120) n++;
            return n;
        }
        Assert.True(Colored(0, size / 4) > 0, "primeiro dígito ausente");
        Assert.True(Colored(size * 3 / 4, size) > 0, "segundo dígito ausente");
    }

    [Fact]
    public void FormatTrayStatus_formata_tracos_para_sensores_ausentes_e_erros_WMI_inclusive_sem_snapshot()
    {
        var (initStatus, initTip) = TrayApp.FormatTrayStatus(null, "Equilibrado", null);
        Assert.Equal("Lendo sensores...", initStatus);
        Assert.Equal("ThermoBook", initTip);

        var (errNoSnapStatus, errNoSnapTip) = TrayApp.FormatTrayStatus(null, "Equilibrado", "Tempo esgotado ao ler temperatura via WMI.");
        Assert.Equal("Erro ao ler sensores (WMI)", errNoSnapStatus);
        Assert.Contains("Erro nos sensores", errNoSnapTip);
        Assert.Contains("Tempo esgotado", errNoSnapTip);
        Assert.True(errNoSnapTip.Length <= 127);

        var missing = new Snapshot(12, 2.0, 90, 5, 5, 0, 1e9, 0, 0, 2, 0, 0, 100e9, []);
        var (missingStatus, missingTip) = TrayApp.FormatTrayStatus(missing, "Frio", null);
        Assert.Equal("-- · CPU 12% · GPU 5% · RAM --", missingStatus);
        Assert.DoesNotContain("0 °C", missingStatus);
        Assert.DoesNotContain("RAM 0%", missingStatus);
        Assert.Contains("ThermoBook - --", missingTip);
        Assert.Contains("RAM --", missingTip);

        var (errSnapStatus, errSnapTip) = TrayApp.FormatTrayStatus(missing, new string('A', 140), "Falha WMI");
        Assert.Contains("Erro WMI", errSnapStatus);
        Assert.Contains("Aviso: erro nos sensores", errSnapTip);
        Assert.Equal(127, errSnapTip.Length);
    }
}

public class SensorServiceTests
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
    public void ComputeDemand_mapeia_consumidores_para_perfis_de_sensores()
    {
        (bool Monitor, bool Pill, bool Flyout, SensorDemand Expected)[] cases =
        [
            (false, false, false, SensorDemand.None),
            (false, true, false, SensorDemand.ActiveCadence | SensorDemand.Disk),
            (false, true, true, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp),
            (false, false, true, SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp),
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
            (SensorDemand.ActiveCadence | SensorDemand.Disk, SensorDemand.All, true),
            (SensorDemand.None, SensorDemand.All, true),
            (SensorDemand.All, SensorDemand.ActiveCadence | SensorDemand.Disk, false),
            (SensorDemand.All, SensorDemand.None, false),
            (SensorDemand.ActiveCadence | SensorDemand.Disk | SensorDemand.NvidiaTemp, SensorDemand.ActiveCadence | SensorDemand.Disk, false),
        ];

        foreach (var (previous, next, expectedWake) in cases)
            Assert.Equal(expectedWake, SensorService.ShouldWake(previous, next));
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
}

public class PowerServiceTests
{
    [Theory]
    [InlineData(2u, true)]
    [InlineData(0x57u, true)]
    [InlineData(5u, false)] // acesso negado não é "ausente"
    public void IsMissing_classifies_errors(uint err, bool expected) =>
        Assert.Equal(expected, PowerService.IsMissing(err));

    [Fact]
    public void Missing_setting_is_ignored_without_throwing()
    {
        var bogus = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Null(PowerService.Read(PowerService.SubProcessor, bogus));
        Assert.False(PowerService.Write(PowerService.SubProcessor, bogus, 1, 1));
    }

    [Fact]
    public void Write_then_Read_round_trips_and_restores()
    {
        var old = PowerService.Read(PowerService.SubProcessor, PowerService.ProcThrottleMax);
        if (old is null) return; // máquina sem a configuração
        try
        {
            Assert.True(PowerService.Write(PowerService.SubProcessor, PowerService.ProcThrottleMax, 77, 66));
            Assert.Equal((77u, 66u), PowerService.Read(PowerService.SubProcessor, PowerService.ProcThrottleMax));
        }
        finally { PowerService.Write(PowerService.SubProcessor, PowerService.ProcThrottleMax, old.Value.Ac, old.Value.Dc); }
    }

    public static IEnumerable<object[]> AllSettings() =>
    [
        [PowerService.SubProcessor, PowerService.ProcThrottleMin], [PowerService.SubProcessor, PowerService.ProcThrottleMax],
        [PowerService.SubProcessor, PowerService.PerfBoostMode], [PowerService.SubProcessor, PowerService.PerfEpp],
        [PowerService.SubProcessor, PowerService.CpMinCores], [PowerService.SubDisk, PowerService.DiskIdle],
    ];

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void Each_guid_reads_and_rewrites_same_value(Guid sub, Guid setting)
    {
        var v = PowerService.Read(sub, setting);
        if (v is null) return; // ausente neste hardware: ignorado
        Assert.True(PowerService.Write(sub, setting, v.Value.Ac, v.Value.Dc));
        Assert.Equal(v, PowerService.Read(sub, setting));
    }

    [Fact]
    public void ReadCurrentState_consulta_plano_ativo_uma_vez_e_le_so_AC()
    {
        var expectedScheme = Guid.NewGuid();
        foreach (var mode in PowerService.Modes)
        {
            int schemeCalls = 0;
            var readSettings = new List<(Guid Scheme, Guid Sub, Guid Setting)>();
            var values = new Dictionary<Guid, uint>
            {
                [PowerService.PerfBoostMode] = mode.Turbo,
                [PowerService.ProcThrottleMax] = mode.CpuMax,
                [PowerService.PerfEpp] = mode.Epp,
                [PowerService.ProcThrottleMin] = mode.CpuMinAc,
            };

            var state = PowerService.ReadCurrentState(
                activeScheme: () => { schemeCalls++; return expectedScheme; },
                readAc: (scheme, sub, setting) =>
                {
                    readSettings.Add((scheme, sub, setting));
                    return values.TryGetValue(setting, out var v) ? v : null;
                });

            Assert.Equal(1, schemeCalls);
            Assert.Equal(4, readSettings.Count);
            Assert.All(readSettings, r =>
            {
                Assert.Equal(expectedScheme, r.Scheme);
                Assert.Equal(PowerService.SubProcessor, r.Sub);
            });
            Assert.Equal(
                [PowerService.PerfBoostMode, PowerService.ProcThrottleMax, PowerService.PerfEpp, PowerService.ProcThrottleMin],
                readSettings.Select(r => r.Setting));
            Assert.Same(mode, state.Mode);
            Assert.Equal(PowerService.Match(state.Turbo, state.Limit, state.Epp, state.CpuMin), state.Mode);
        }

        // Quando todas as configurações estão ausentes, degrada para os mesmos padrões de GetTurbo/GetLimit/Match.
        var missing = PowerService.ReadCurrentState(() => expectedScheme, (_, _, _) => null);
        Assert.Equal(0u, missing.Turbo);
        Assert.Equal(100u, missing.Limit);
        Assert.Null(missing.Epp);
        Assert.Null(missing.CpuMin);
        Assert.Null(missing.Mode);
    }

    [Fact]
    public void Overlay_can_be_read() => _ = PowerService.GetOverlay();
}

public class PowerDiagnosticsTests
{
    private static readonly PowerMode Equilibrado = PowerService.ModeByName("Equilibrado")!;

    // Valor que o modo grava em cada configuração da tabela de diagnóstico.
    private static (uint, uint)? Esperado(PowerMode m, Guid setting)
    {
        var valores = new Dictionary<Guid, (uint, uint)>
        {
            [PowerService.ProcThrottleMin] = (m.CpuMinAc, m.CpuMinDc),
            [PowerService.ProcThrottleMax] = (m.CpuMax, m.CpuMax),
            [PowerService.PerfBoostMode] = (m.Turbo, m.Turbo),
            [PowerService.PerfEpp] = (m.Epp, m.Epp),
            [PowerService.CpMinCores] = (m.CoresMinAc, m.CoresMinDc),
            [PowerService.DiskIdle] = (m.DiskIdleSeconds, m.DiskIdleSeconds),
        };
        return valores.TryGetValue(setting, out var v) ? v : null;
    }

    [Fact]
    public void Valores_iguais_ao_modo_ficam_ok()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => Esperado(Equilibrado, setting));
        Assert.Equal(6, rows.Count);
        Assert.All(rows, r => Assert.True(r.Ok));
    }

    [Fact]
    public void Configuracao_ausente_fica_null_e_aparece_no_texto()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, _) => null);
        Assert.All(rows, r => Assert.Null(r.Ok));
        Assert.Contains("ausente no hardware", PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay));
    }

    [Fact]
    public void So_a_linha_diferente_fica_marcada()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado,
            (_, setting) => setting == PowerService.ProcThrottleMax ? (0u, 0u) : Esperado(Equilibrado, setting));
        var diferentes = rows.Where(r => r.Ok == false).ToList();
        Assert.Single(diferentes);
        Assert.Equal("CPU máxima (%)", diferentes[0].Name);
        Assert.Equal(5, rows.Count(r => r.Ok == true));

        var texto = PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay);
        Assert.Contains("DIFERENTE", texto);
        Assert.Contains("DIFERENTE", texto.Split('\n').Single(l => l.StartsWith("CPU máxima")));
    }

    [Fact]
    public void Overlay_diferente_e_marcado_e_igual_fica_ok()
    {
        var rows = PowerDiagnostics.Rows(Equilibrado, (_, setting) => Esperado(Equilibrado, setting));
        Assert.Contains("(DIFERENTE)", PowerDiagnostics.Format(Equilibrado, rows, PowerService.OverlayMaxPerformance));

        var igual = PowerDiagnostics.Format(Equilibrado, rows, Equilibrado.Overlay);
        Assert.Contains("(ok)", igual);
        Assert.DoesNotContain("(DIFERENTE)", igual);
    }
}

public class BackgroundModeTests
{
    private static readonly Guid P1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid P2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid P3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Lid = PowerService.LidAction;
    private static readonly Guid Standby = PowerService.StandbyIdle;
    private static readonly Guid Hibernate = PowerService.HibernateIdle;

    private static readonly (Guid Plan, Guid Setting, uint Ac, uint Dc)[] ValoresP1 =
    [
        (P1, Lid, 1, 2), (P1, Standby, 900, 300), (P1, Hibernate, 3600, 1800),
    ];

    private static readonly (Guid Plan, Guid Setting, uint Ac, uint Dc)[] ValoresP2 =
    [
        (P2, Lid, 4, 4), (P2, Standby, 120, 60), (P2, Hibernate, 1800, 900),
    ];

    /// <summary>Sistema falso: leitura e gravação num dicionário. Configuração ausente devolve null / false, como no hardware.</summary>
    private sealed class FakeSystem
    {
        public readonly Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)> Values = new();
        public readonly List<(Settings Settings, Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)> Estado)> Saves = new();

        public (uint Ac, uint Dc)? Read(Guid plan, Guid sub, Guid setting) =>
            Values.TryGetValue((plan, setting), out var v) ? v : null;

        public bool Write(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (!Values.ContainsKey((plan, setting))) return false;
            Values[(plan, setting)] = (ac, dc);
            return true;
        }

        public void Save(Settings s)
        {
            var estado = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>(Values);
            Saves.Add((s, estado));
        }
    }

    private static FakeSystem Sistema(params (Guid Plan, Guid Setting, uint Ac, uint Dc)[] valores)
    {
        var sys = new FakeSystem();
        foreach (var (plan, setting, ac, dc) in valores) sys.Values[(plan, setting)] = (ac, dc);
        return sys;
    }

    private static void AssertPlano(FakeSystem sys, Guid plan, (uint Ac, uint Dc) lid, (uint Ac, uint Dc) standby, (uint Ac, uint Dc) hibernate)
    {
        Assert.Equal(lid, sys.Values[(plan, Lid)]);
        Assert.Equal(standby, sys.Values[(plan, Standby)]);
        Assert.Equal(hibernate, sys.Values[(plan, Hibernate)]);
    }

    [Fact]
    public void Ligar_e_desligar_devolve_o_original()
    {
        var sys = Sistema(ValoresP1);
        var s = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save);
        AssertPlano(sys, P1, (0, 0), (0, 0), (0, 0));
        Assert.True(BackgroundMode.IsOn(s));

        s = BackgroundMode.Disable(s, sys.Write, sys.Save);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        Assert.False(BackgroundMode.IsOn(s));
        Assert.Null(s.BackgroundPlans);
    }

    [Fact]
    public void Snapshot_e_salvo_antes_de_gravar()
    {
        var sys = Sistema(ValoresP1);
        BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save);

        var (salvo, estado) = sys.Saves[0];
        Assert.True(BackgroundMode.IsOn(salvo));
        Assert.Equal((1u, 2u), estado[(P1, Lid)]);
        Assert.Equal((900u, 300u), estado[(P1, Standby)]);
        Assert.Equal((3600u, 1800u), estado[(P1, Hibernate)]);
    }

    [Fact]
    public void Ligar_duas_vezes_nao_sobrescreve_o_snapshot()
    {
        var sys = Sistema(ValoresP1);
        var s1 = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save);
        var s2 = BackgroundMode.Enable(s1, P1, sys.Read, sys.Write, sys.Save);
        Assert.Equal(new PairValue(1, 2), s2.BackgroundPlans![P1.ToString()]["lid"]);

        BackgroundMode.Disable(s2, sys.Write, sys.Save);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
    }

    [Fact]
    public void Dois_planos_sao_restaurados()
    {
        var sys = Sistema([.. ValoresP1, .. ValoresP2]);
        var s = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save);
        s = BackgroundMode.Enable(s, P2, sys.Read, sys.Write, sys.Save);
        Assert.Equal(2, s.BackgroundPlans!.Count);

        BackgroundMode.Disable(s, sys.Write, sys.Save);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        AssertPlano(sys, P2, (4, 4), (120, 60), (1800, 900));
    }

    [Fact]
    public void Configuracao_ausente_no_hardware_e_ignorada()
    {
        // P3 não tem a chave de tampa (lid) neste hardware.
        var sys = Sistema((P3, Standby, 900, 300), (P3, Hibernate, 3600, 1800));
        var s = BackgroundMode.Enable(new Settings(), P3, sys.Read, sys.Write, sys.Save);
        Assert.False(s.BackgroundPlans![P3.ToString()].ContainsKey("lid"));
        Assert.Equal(2, s.BackgroundPlans[P3.ToString()].Count);

        s = BackgroundMode.Disable(s, sys.Write, sys.Save);
        Assert.Null(s.BackgroundPlans);
        Assert.False(sys.Values.ContainsKey((P3, Lid)));
        Assert.Equal((900u, 300u), sys.Values[(P3, Standby)]);
    }

    [Fact]
    public void Settings_com_snapshot_sobrevive_a_JSON()
    {
        var s = new Settings("Frio", BackgroundPlans: new Dictionary<string, Dictionary<string, PairValue>>
        {
            [P1.ToString()] = new() { ["lid"] = new(1, 2), ["standby"] = new(900, 300), ["hibernate"] = new(3600, 1800) },
        });

        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var volta = System.Text.Json.JsonSerializer.Deserialize<Settings>(json)!;

        Assert.True(BackgroundMode.IsOn(volta));
        var plano = volta.BackgroundPlans![P1.ToString()];
        Assert.Equal(new PairValue(1, 2), plano["lid"]);
        Assert.Equal(new PairValue(900, 300), plano["standby"]);
        Assert.Equal(new PairValue(3600, 1800), plano["hibernate"]);
        Assert.Equal("Frio", volta.Profile);

        var antigo = System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!;
        Assert.False(BackgroundMode.IsOn(antigo));
        Assert.Null(antigo.BackgroundUntilUtc);
    }

    [Fact]
    public void Ligar_temporizado_salva_prazo_utc_antes_de_gravar_e_desligar_limpa_tudo()
    {
        var sys = Sistema(ValoresP1);
        var agora = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

        var s = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save, TimeSpan.FromMinutes(30), agora);

        Assert.True(BackgroundMode.IsOn(s));
        Assert.Equal(agora.AddMinutes(30), s.BackgroundUntilUtc);
        Assert.Single(sys.Saves);
        var (salvo, estadoAntes) = sys.Saves[0];
        Assert.Equal(agora.AddMinutes(30), salvo.BackgroundUntilUtc);
        Assert.Equal((1u, 2u), estadoAntes[(P1, Lid)]);
        AssertPlano(sys, P1, (0, 0), (0, 0), (0, 0));

        var desligado = BackgroundMode.Disable(s, sys.Write, sys.Save);
        Assert.False(BackgroundMode.IsOn(desligado));
        Assert.Null(desligado.BackgroundPlans);
        Assert.Null(desligado.BackgroundUntilUtc);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
    }

    [Fact]
    public void Trocar_duracao_ou_mudar_para_indefinido_preserva_snapshot_original()
    {
        var sys = Sistema(ValoresP1);
        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var t1 = t0.AddMinutes(10);

        var s1 = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save, TimeSpan.FromMinutes(30), t0);
        var s2 = BackgroundMode.Enable(s1, P1, sys.Read, sys.Write, sys.Save, TimeSpan.FromHours(2), t1);
        Assert.Equal(t1.AddHours(2), s2.BackgroundUntilUtc);
        Assert.Equal(new PairValue(1, 2), s2.BackgroundPlans![P1.ToString()]["lid"]);

        var s3 = BackgroundMode.Enable(s2, P1, sys.Read, sys.Write, sys.Save, duration: null, nowUtc: t1.AddMinutes(5));
        Assert.Null(s3.BackgroundUntilUtc);
        Assert.Equal(new PairValue(1, 2), s3.BackgroundPlans![P1.ToString()]["lid"]);

        BackgroundMode.Disable(s3, sys.Write, sys.Save);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
    }

    [Fact]
    public void EnableUntil_em_novo_plano_captura_snapshot_e_mantem_prazo()
    {
        var sys = Sistema([.. ValoresP1, .. ValoresP2]);
        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var prazo = t0.AddHours(1);

        var s1 = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save, TimeSpan.FromHours(1), t0);
        var s2 = BackgroundMode.EnableUntil(s1, P2, sys.Read, sys.Write, sys.Save, s1.BackgroundUntilUtc);

        Assert.Equal(prazo, s2.BackgroundUntilUtc);
        Assert.Equal(2, s2.BackgroundPlans!.Count);
        AssertPlano(sys, P2, (0, 0), (0, 0), (0, 0));

        BackgroundMode.Disable(s2, sys.Write, sys.Save);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        AssertPlano(sys, P2, (4, 4), (120, 60), (1800, 900));
    }

    [Fact]
    public void IsExpired_e_Remaining_cobrem_desligado_indefinido_ativo_e_expirado()
    {
        var sys = Sistema(ValoresP1);
        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

        var off = new Settings();
        Assert.False(BackgroundMode.IsExpired(off, t0));
        Assert.Null(BackgroundMode.Remaining(off, t0));

        var indefinido = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save);
        Assert.False(BackgroundMode.IsExpired(indefinido, t0.AddDays(5)));
        Assert.Null(BackgroundMode.Remaining(indefinido, t0.AddDays(5)));

        var timed = BackgroundMode.Enable(new Settings(), P1, sys.Read, sys.Write, sys.Save, TimeSpan.FromMinutes(30), t0);
        Assert.False(BackgroundMode.IsExpired(timed, t0.AddMinutes(29)));
        Assert.Equal(TimeSpan.FromMinutes(1), BackgroundMode.Remaining(timed, t0.AddMinutes(29)));

        Assert.True(BackgroundMode.IsExpired(timed, t0.AddMinutes(30)));
        Assert.Equal(TimeSpan.Zero, BackgroundMode.Remaining(timed, t0.AddMinutes(30)));

        Assert.True(BackgroundMode.IsExpired(timed, t0.AddMinutes(45)));
        Assert.Equal(TimeSpan.Zero, BackgroundMode.Remaining(timed, t0.AddMinutes(45)));
    }

    [Theory]
    [InlineData(-5, "0 min")]
    [InlineData(0, "0 min")]
    [InlineData(1, "< 1 min")]
    [InlineData(59, "< 1 min")]
    [InlineData(60, "1 min")]
    [InlineData(1800, "30 min")]
    [InlineData(3570, "1h")]
    [InlineData(3600, "1h")]
    [InlineData(3900, "1h 05m")]
    [InlineData(5400, "1h 30m")]
    [InlineData(7200, "2h")]
    public void FormatRemaining_formata_contagem_compacta(int segundos, string esperado)
    {
        Assert.Equal(esperado, BackgroundMode.FormatRemaining(TimeSpan.FromSeconds(segundos)));
    }

    [Fact]
    public void SettingsStore_carrega_legado_sem_BackgroundUntilUtc_e_persiste_com_prazo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-bg-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);

            File.WriteAllText(path, $$"""
            {
              "Profile": "Frio",
              "BackgroundPlans": {
                "{{P1}}": { "lid": { "Ac": 1, "Dc": 2 } }
              }
            }
            """);
            var legado = store.Load();
            Assert.True(BackgroundMode.IsOn(legado));
            Assert.Null(legado.BackgroundUntilUtc);

            var prazo = new DateTime(2026, 12, 18, 15, 30, 0, DateTimeKind.Utc);
            store.Save(legado with { BackgroundUntilUtc = prazo });
            var recarregado = store.Load();
            Assert.True(BackgroundMode.IsOn(recarregado));
            Assert.Equal(prazo, recarregado.BackgroundUntilUtc);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ExpiryDueTimeMs_calcula_atraso_para_timer_unico()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(Timeout.Infinite, BackgroundTimers.ExpiryDueTimeMs(null, now));
        Assert.Equal(0, BackgroundTimers.ExpiryDueTimeMs(now, now));
        Assert.Equal(0, BackgroundTimers.ExpiryDueTimeMs(now.AddMinutes(-5), now));
        Assert.Equal(30_000, BackgroundTimers.ExpiryDueTimeMs(now.AddSeconds(30), now));
        Assert.Equal(int.MaxValue, BackgroundTimers.ExpiryDueTimeMs(now.AddDays(60), now));
    }

    [Fact]
    public void Falha_ao_salvar_no_Enable_aborta_antes_de_gravar_ou_comitar()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        int writeCalls = 0, commitCalls = 0;

        bool WriteSpy(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            writeCalls++;
            return sys.Write(plan, sub, setting, ac, dc);
        }

        void FailingSave(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, _ => throw new IOException("disco cheio"), s => committed = s);

        Assert.Throws<IOException>(() =>
            BackgroundMode.Enable(committed, P1, sys.Read, WriteSpy, FailingSave, TimeSpan.FromMinutes(30), commit: () => commitCalls++));

        Assert.Equal(0, writeCalls);
        Assert.Equal(0, commitCalls);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        Assert.False(BackgroundMode.IsOn(committed));
        Assert.Null(committed.BackgroundPlans);
        Assert.Null(committed.BackgroundUntilUtc);
    }

    [Fact]
    public void Falha_parcial_em_Write_no_Enable_restaura_itens_e_reverte_settings()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        var disk = new Settings();
        int commitCalls = 0;

        bool FailingWrite(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (setting == Standby && ac == 0 && dc == 0)
                throw new InvalidOperationException("erro powrprof");
            return sys.Write(plan, sub, setting, ac, dc);
        }

        void Save(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Enable(committed, P1, sys.Read, FailingWrite, Save, TimeSpan.FromMinutes(30), commit: () => commitCalls++));

        Assert.Equal(0, commitCalls);
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        Assert.Equal(2, sys.Saves.Count);
        Assert.True(BackgroundMode.IsOn(sys.Saves[0].Settings));
        Assert.False(BackgroundMode.IsOn(sys.Saves[1].Settings));
        Assert.False(BackgroundMode.IsOn(disk));
        Assert.False(BackgroundMode.IsOn(committed));
        Assert.Null(committed.BackgroundUntilUtc);
    }

    [Fact]
    public void Falha_em_Commit_no_Enable_restaura_todos_os_itens_e_reverte_settings()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        var disk = new Settings();

        void Save(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Enable(committed, P1, sys.Read, sys.Write, Save, TimeSpan.FromHours(1),
                commit: () => throw new InvalidOperationException("commit falhou")));

        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
        Assert.Equal(2, sys.Saves.Count);
        Assert.False(BackgroundMode.IsOn(disk));
        Assert.False(BackgroundMode.IsOn(committed));
        Assert.Null(committed.BackgroundUntilUtc);
    }

    [Fact]
    public void Falha_na_restauracao_durante_rollback_mantem_snapshot_salvo()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        var disk = new Settings();
        bool lidWrittenZero = false;

        bool FailingRollbackWrite(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (setting == Lid && ac == 0 && dc == 0)
            {
                lidWrittenZero = true;
                return sys.Write(plan, sub, setting, ac, dc);
            }
            if (setting == Standby && ac == 0 && dc == 0)
                throw new InvalidOperationException("falha no standby");
            if (setting == Lid && lidWrittenZero)
                throw new InvalidOperationException("falha ao restaurar lid");
            return sys.Write(plan, sub, setting, ac, dc);
        }

        void Save(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Enable(committed, P1, sys.Read, FailingRollbackWrite, Save));

        Assert.Equal("falha no standby", ex.Message);
        Assert.Single(sys.Saves);
        Assert.True(BackgroundMode.IsOn(disk));
        Assert.True(BackgroundMode.IsOn(committed));
        Assert.Equal(new PairValue(1, 2), disk.BackgroundPlans![P1.ToString()]["lid"]);

        // Usuário consegue tentar Desligar depois e restaurar o valor original.
        committed = BackgroundMode.Disable(committed, sys.Write, Save);
        Assert.False(BackgroundMode.IsOn(committed));
        AssertPlano(sys, P1, (1, 2), (900, 300), (3600, 1800));
    }

    [Fact]
    public void Reaplicar_em_plano_ativo_com_falha_reverte_apenas_prazo_sem_desligar_plano()
    {
        var sys = Sistema(ValoresP1);
        var t0 = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var committed = new Settings();
        var disk = new Settings();

        void Save(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        committed = BackgroundMode.Enable(committed, P1, sys.Read, sys.Write, Save, TimeSpan.FromMinutes(30), t0);
        var prazoOriginal = committed.BackgroundUntilUtc;

        Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Enable(committed, P1, sys.Read, sys.Write, Save, TimeSpan.FromHours(2), t0.AddMinutes(5),
                commit: () => throw new InvalidOperationException("commit falhou")));

        AssertPlano(sys, P1, (0, 0), (0, 0), (0, 0));
        Assert.True(BackgroundMode.IsOn(disk));
        Assert.True(BackgroundMode.IsOn(committed));
        Assert.Equal(prazoOriginal, disk.BackgroundUntilUtc);
        Assert.Equal(prazoOriginal, committed.BackgroundUntilUtc);
    }

    [Fact]
    public void Falha_ao_salvar_no_Disable_mantem_settings_sincronizado_com_disco()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        var disk = new Settings();

        void SaveOk(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        committed = BackgroundMode.Enable(committed, P1, sys.Read, sys.Write, SaveOk, TimeSpan.FromMinutes(30));

        void SaveFail(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, _ => throw new IOException("permissão negada"), s => committed = s);

        Assert.Throws<IOException>(() =>
            BackgroundMode.Disable(committed, sys.Write, SaveFail));

        Assert.True(BackgroundMode.IsOn(committed));
        Assert.Equal(disk, committed);
    }

    [Fact]
    public void Falha_em_Commit_no_Disable_nao_apaga_snapshot()
    {
        var sys = Sistema(ValoresP1);
        var committed = new Settings();
        var disk = new Settings();

        void Save(Settings candidate) =>
            TrayApp.PersistSettingsCore(candidate, s => { sys.Save(s); disk = s; }, s => committed = s);

        committed = BackgroundMode.Enable(committed, P1, sys.Read, sys.Write, Save);
        int savesAntes = sys.Saves.Count;

        Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Disable(committed, sys.Write, Save, commit: () => throw new InvalidOperationException("commit falhou")));

        Assert.Equal(savesAntes, sys.Saves.Count);
        Assert.True(BackgroundMode.IsOn(disk));
        Assert.True(BackgroundMode.IsOn(committed));
    }

    [Fact]
    public void PersistSettingsCore_e_TryPersistSettings_so_confirmam_em_memoria_apos_salvar_em_disco()
    {
        var initial = new Settings(Profile: "Frio");
        var updated = initial with { Profile = "Alto" };
        var current = initial;
        var order = new List<string>();

        TrayApp.PersistSettingsCore(
            updated,
            save: s => { order.Add("save"); Assert.Equal(initial, current); },
            commit: s => { order.Add("commit"); current = s; });

        Assert.Equal(["save", "commit"], order);
        Assert.Equal(updated, current);

        string? error = null;
        bool ok = TrayApp.TryPersistSettings(
            updated with { ShowPill = false },
            save: _ => throw new IOException("falha no disco"),
            commit: s => current = s,
            onError: msg => error = msg);

        Assert.False(ok);
        Assert.Equal("falha no disco", error);
        Assert.Equal(updated, current);
    }

    [Fact]
    public void Flyout_Pill_e_QuickPanel_mostram_contagem_regressiva_do_segundo_plano()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var until = now.AddMinutes(45);
        var snap = new Snapshot(20, 2.4, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [54]);
        var frio = PowerService.ModeByName("Frio");

        var flyoutTimed = FlyoutText.Lines(snap, frio, background: true, backgroundUntilUtc: until, nowUtc: now);
        Assert.Contains(flyoutTimed, l => l.Text == "Segundo plano: ligado (45 min restantes)");

        var flyoutIndef = FlyoutText.Lines(snap, frio, background: true, backgroundUntilUtc: null, nowUtc: now);
        Assert.Contains(flyoutIndef, l => l.Text == "Segundo plano: ligado");

        Assert.True(PillFlyout.NeedsRefresh(true, snap, snap, null, null, TopApps.Empty, TopApps.Empty, frio, frio, true, true, false, false, "44 min", "45 min"));
        Assert.False(PillFlyout.NeedsRefresh(true, snap, snap, null, null, TopApps.Empty, TopApps.Empty, frio, frio, true, true, false, false, "45 min", "45 min"));

        var pillState = new PillState(54, 13, 2, 61, 8);
        Assert.Equal("Modo de energia: Frio, segundo plano ligado (45 min restantes)",
            PillForm.RowName(PillLayout.Mode, pillState, frio, background: true, backgroundUntilUtc: until, nowUtc: now));
        Assert.Equal("Modo de energia: Frio, segundo plano ligado",
            PillForm.RowName(PillLayout.Mode, pillState, frio, background: true, backgroundUntilUtc: null, nowUtc: now));

        Assert.Equal("Segundo\nplano desligado", QuickPanel.FormatBackgroundButtonText(false, until, now));
        Assert.Equal("Segundo\nplano ligado", QuickPanel.FormatBackgroundButtonText(true, null, now));
        Assert.Equal("Segundo plano\n45 min", QuickPanel.FormatBackgroundButtonText(true, until, now));
    }
}

public class PillDockTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);
    private static readonly Size VerticalSize = new(36, 132);
    private static readonly Size HorizontalSize = new(152, 36);
    private const int Limiar = 24;
    private const string Primaria = "A|1920x1080";
    private const string Externa = "B|2560x1440";

    private static DockResult Solta(int x, int y, Orientation atual) => PillDock.Snap(
        new Point(x, y), atual == Orientation.Vertical ? VerticalSize : HorizontalSize, atual,
        VerticalSize, HorizontalSize, Area, Limiar);

    [Theory]
    [InlineData(10, 500, Orientation.Vertical, 0, 500, Orientation.Vertical)]           // esquerda
    [InlineData(1874, 500, Orientation.Vertical, 1884, 500, Orientation.Vertical)]      // direita
    [InlineData(900, 10, Orientation.Horizontal, 900, 0, Orientation.Horizontal)]       // topo
    [InlineData(900, 994, Orientation.Horizontal, 900, 1004, Orientation.Horizontal)]   // base
    public void Encaixa_em_cada_borda(int x, int y, Orientation atual, int ex, int ey, Orientation eo)
    {
        Assert.Equal(new DockResult(new Point(ex, ey), eo), Solta(x, y, atual));
    }

    [Theory]
    [InlineData(5, 10, Orientation.Vertical, 0, 0, Orientation.Vertical)]                // sup. esq.: lateral mais perto
    [InlineData(10, 3, Orientation.Vertical, 0, 0, Orientation.Horizontal)]              // sup. esq.: topo mais perto
    [InlineData(5, 5, Orientation.Vertical, 0, 0, Orientation.Vertical)]                 // empate: vertical
    [InlineData(1874, 15, Orientation.Vertical, 1884, 0, Orientation.Vertical)]          // sup. dir.: lateral mais perto
    [InlineData(1874, 3, Orientation.Vertical, 1768, 0, Orientation.Horizontal)]         // sup. dir.: topo mais perto
    [InlineData(10, 893, Orientation.Vertical, 0, 908, Orientation.Vertical)]            // inf. esq.: lateral mais perto
    [InlineData(10, 905, Orientation.Vertical, 0, 1004, Orientation.Horizontal)]         // inf. esq.: base mais perto
    [InlineData(1874, 893, Orientation.Vertical, 1884, 908, Orientation.Vertical)]       // inf. dir.: lateral mais perto
    [InlineData(1874, 905, Orientation.Vertical, 1768, 1004, Orientation.Horizontal)]    // inf. dir.: base mais perto
    public void Encaixa_no_canto_com_o_tamanho_da_orientacao_final(int x, int y, Orientation atual, int ex, int ey, Orientation eo)
    {
        var r = Solta(x, y, atual);
        Assert.Equal(new DockResult(new Point(ex, ey), eo), r);

        var size = eo == Orientation.Vertical ? VerticalSize : HorizontalSize;
        Assert.True(r.Location.X == 0 || r.Location.X + size.Width == Area.Right, "não encosta na lateral");
        Assert.True(r.Location.Y == 0 || r.Location.Y + size.Height == Area.Bottom, "não encosta em topo/base");
    }

    [Theory]
    [InlineData(Orientation.Vertical)]
    [InlineData(Orientation.Horizontal)]
    public void Meio_da_tela_nao_encaixa_e_mantem_a_orientacao(Orientation atual)
    {
        Assert.Equal(new DockResult(new Point(900, 500), atual), Solta(900, 500, atual));
    }

    [Fact]
    public void Solta_fora_da_area_encaixa_ou_fica_dentro()
    {
        Assert.Equal(new DockResult(new Point(0, 500), Orientation.Vertical), Solta(-50, 500, Orientation.Vertical));
        Assert.Equal(new DockResult(new Point(900, 1004), Orientation.Horizontal), Solta(900, 2000, Orientation.Horizontal));
    }

    [Theory]
    [InlineData(24, 0)]   // dentro do limite: encaixa
    [InlineData(25, 25)]  // fora do limite: mantém
    public void Limiar_de_24_px_na_borda_esquerda(int x, int esperadoX)
    {
        Assert.Equal(new DockResult(new Point(esperadoX, 500), Orientation.Vertical), Solta(x, 500, Orientation.Vertical));
    }

    [Fact]
    public void Limiar_de_24_px_vale_para_topo_e_direita()
    {
        Assert.Equal(new DockResult(new Point(900, 0), Orientation.Horizontal), Solta(900, 24, Orientation.Horizontal));
        Assert.Equal(new DockResult(new Point(900, 25), Orientation.Horizontal), Solta(900, 25, Orientation.Horizontal));
        Assert.Equal(new DockResult(new Point(1884, 500), Orientation.Vertical), Solta(1860, 500, Orientation.Vertical));
        Assert.Equal(new DockResult(new Point(1859, 500), Orientation.Vertical), Solta(1859, 500, Orientation.Vertical));
    }

    [Fact]
    public void Resolve_usa_a_posicao_salva_do_monitor()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Primaria] = new(300, 400, true) };

        var (monitor, r) = PillDock.Resolve(Primaria, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(new Point(300, 400), Orientation.Horizontal), r);
    }

    [Fact]
    public void Resolve_limita_posicao_salva_fora_da_area()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Primaria] = new(5000, -300, false) };

        var (_, r) = PillDock.Resolve(Primaria, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(new DockResult(new Point(Area.Right - VerticalSize.Width, 0), Orientation.Vertical), r);
    }

    [Fact]
    public void Monitor_salvo_ausente_volta_ao_canto_padrao_do_principal()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };
        var posicoes = new Dictionary<string, PillPosition> { [Externa] = new(3000, 300, false) };

        var (monitor, r) = PillDock.Resolve(Externa, posicoes, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(
            new Point(Area.Right - VerticalSize.Width, Area.Top + (Area.Height - VerticalSize.Height) / 2),
            Orientation.Vertical), r);
    }

    [Fact]
    public void Sem_monitor_salvo_e_sem_posicoes_usa_o_canto_padrao()
    {
        var telas = new[] { (Key: Primaria, Area: Area) };

        var (monitor, r) = PillDock.Resolve(null, null, telas, Primaria, VerticalSize, HorizontalSize);

        Assert.Equal(Primaria, monitor);
        Assert.Equal(new DockResult(new Point(1884, 454), Orientation.Vertical), r);
    }

    [Fact]
    public void Duas_telas_usa_a_externa_e_sem_ela_volta_ao_principal()
    {
        var externa = new Rectangle(1920, 0, 2560, 1400);
        var duas = new[] { (Key: Primaria, Area: Area), (Key: Externa, Area: externa) };
        var posicoes = new Dictionary<string, PillPosition> { [Externa] = new(3000, 300, false) };

        var (monitor, r) = PillDock.Resolve(Externa, posicoes, duas, Primaria, VerticalSize, HorizontalSize);
        Assert.Equal(Externa, monitor);
        Assert.Equal(new DockResult(new Point(3000, 300), Orientation.Vertical), r);

        var soPrincipal = new[] { (Key: Primaria, Area: Area) };
        var (volta, padrao) = PillDock.Resolve(Externa, posicoes, soPrincipal, Primaria, VerticalSize, HorizontalSize);
        Assert.Equal(Primaria, volta);
        Assert.Equal(new DockResult(new Point(1884, 454), Orientation.Vertical), padrao);
    }

    [Fact]
    public void Chave_do_monitor_junta_nome_e_resolucao()
    {
        Assert.Equal("\\\\.\\DISPLAY1|1920x1080", PillDock.MonitorKey("\\\\.\\DISPLAY1", new Rectangle(0, 0, 1920, 1080)));
    }

    [Fact]
    public void Posicao_da_pilula_sobrevive_a_JSON()
    {
        var s = new Settings(PillMonitor: Externa, PillPositions: new() { [Externa] = new PillPosition(3000, 300, false) });
        var volta = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(s))!;
        Assert.Equal(Externa, volta.PillMonitor);
        Assert.Equal(new PillPosition(3000, 300, false), volta.PillPositions![Externa]);

        var antigo = System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!;
        Assert.Null(antigo.PillMonitor);
        Assert.Null(antigo.PillPositions);
    }
}

public class FullscreenGuardTests
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(0, false)]
    public void ShouldHide_so_nos_estados_ocupado_e_tela_cheia(int state, bool expected) =>
        Assert.Equal(expected, FullscreenGuard.ShouldHide(state));

    [Fact]
    public void IsFullscreenAppActive_nao_lanca() => _ = FullscreenGuard.IsFullscreenAppActive();

    [Fact]
    public void ShowPill_liga_por_padrao_e_sobrevive_ao_JSON()
    {
        Assert.True(new Settings().ShowPill);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "Profile": "Frio" }""")!.ShowPill);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<Settings>("""{ "ShowPill": false }""")!.ShowPill);
    }
}

public class FlyoutTests
{
    private static readonly Rectangle Area = new(0, 0, 1920, 1040);
    private static readonly Size FlyoutSize = new(300, 220);
    private static readonly Size PillV = new(36, 132), PillH = new(152, 36);

    private static Size PillSize(Orientation o) => o == Orientation.Vertical ? PillV : PillH;

    private static Snapshot Snap(double[] temps) => new(12, 2.1, 90, 2, 5, 1, 0, 2e9, 8e9, 3, 1e6, 2e6, 500e9, temps);

    [Theory]
    [InlineData(54.0, "normal")]
    [InlineData(74.9, "normal")]
    [InlineData(75.0, "quente")]
    [InlineData(89.9, "quente")]
    [InlineData(90.0, "quente demais")]
    [InlineData(100.0, "quente demais")]
    public void Heat_classifica_pela_faixa(double celsius, string expected) =>
        Assert.Equal(expected, FlyoutText.Heat(celsius));

    [Fact]
    public void Duas_zonas_de_temperatura_com_nivel_e_valor()
    {
        var temps = FlyoutText.Lines(Snap([54.0, 78.0]), null, false).Where(l => l.Text.StartsWith("Temperatura")).ToList();
        Assert.Equal(2, temps.Count);
        Assert.Contains("zona 1", temps[0].Text);
        Assert.Contains("zona 2", temps[1].Text);
        Assert.Contains("54 °C, normal", temps[0].Text);
        Assert.Contains("78 °C, quente", temps[1].Text);
        Assert.Equal(54.0, temps[0].Temp);
        Assert.Equal(78.0, temps[1].Temp);
    }

    [Fact]
    public void Uma_zona_nao_mostra_numero_de_zona()
    {
        var lines = FlyoutText.Lines(Snap([54.0]), null, false);
        Assert.Contains(lines, l => l.Text == "Temperatura: 54 °C, normal" && l.Temp == 54.0);
        Assert.DoesNotContain(lines, l => l.Text.Contains("zona"));
    }

    [Fact]
    public void Sem_sensor_de_temperatura_fica_indisponivel()
    {
        var lines = FlyoutText.Lines(Snap([]), null, false);
        Assert.Null(lines.Single(l => l.Text == "Temperatura: indisponível").Temp);
    }

    [Fact]
    public void Sem_RAM_total_fica_indisponivel()
    {
        var lines = FlyoutText.Lines(Snap([54.0]) with { RamTotal = 0 }, null, false);
        Assert.Contains(lines, l => l.Text == "RAM: indisponível");
    }

    [Fact]
    public void Erro_WMI_aparece_como_aviso_no_flyout_e_some_quando_limpo()
    {
        var comErro = FlyoutText.Lines(Snap([54.0]), null, false, sensorError: "Tempo esgotado ao ler temperatura via WMI.");
        var aviso = Assert.Single(comErro, l => l.IsWarning);
        Assert.Contains("Sensores: erro na leitura", aviso.Text);
        Assert.Contains("Tempo esgotado", aviso.Text);

        var semErro = FlyoutText.Lines(Snap([54.0]), null, false, sensorError: null);
        Assert.DoesNotContain(semErro, l => l.IsWarning);
    }

    [Fact]
    public void Modo_e_segundo_plano()
    {
        var s = Snap([54.0]);
        var semModo = FlyoutText.Lines(s, null, false);
        Assert.Contains(semModo, l => l.Text == "Modo: Personalizado");
        Assert.Contains(semModo, l => l.Text == "Segundo plano: desligado");

        var comModo = FlyoutText.Lines(s, PowerService.ModeByName("Frio"), true);
        Assert.Contains(comModo, l => l.Text == "Modo: Frio");
        Assert.Contains(comModo, l => l.Text == "Segundo plano: ligado");

        var automatico = FlyoutText.Lines(s, PowerService.ModeByName("Economia"), false, auto: true);
        Assert.Contains(automatico, l => l.Text == "Modo: Economia · automático");
    }

    [Fact]
    public void Turbo_aparece_so_acima_de_101()
    {
        var s = Snap([54.0]);
        Assert.Contains(FlyoutText.Lines(s with { CpuPerf = 102 }, null, false), l => l.Text.StartsWith("CPU:") && l.Text.Contains("em turbo"));
        Assert.DoesNotContain(FlyoutText.Lines(s with { CpuPerf = 101 }, null, false), l => l.Text.Contains("em turbo"));
    }

    [Fact]
    public void Valor_NaN_vira_travessao_e_nao_aparece_NaN()
    {
        var s = Snap([54.0]) with { Gpu3D = double.NaN, CpuUse = double.NaN, DiskActive = double.NaN, GpuVideo = double.NaN };
        var lines = FlyoutText.Lines(s, null, false);
        Assert.Contains("GPU: 3D – · vídeo –", lines.Single(l => l.Text.StartsWith("GPU")).Text);
        Assert.DoesNotContain("NaN", string.Join("\n", lines.Select(l => l.Text)));
    }

    [Theory]
    [InlineData(0, 400, Orientation.Vertical, 44, 356)]        // encostada à esquerda: abre à direita
    [InlineData(1884, 400, Orientation.Vertical, 1576, 356)]   // encostada à direita: abre à esquerda
    [InlineData(900, 0, Orientation.Horizontal, 826, 44)]      // encostada no topo: abre embaixo
    [InlineData(900, 1004, Orientation.Horizontal, 826, 776)]  // encostada na base: abre em cima
    public void Place_abre_do_lado_oposto_a_borda(int x, int y, Orientation o, int ex, int ey)
    {
        var p = FlyoutPlacement.Place(new Rectangle(new Point(x, y), PillSize(o)), o, FlyoutSize, Area, 8);
        Assert.Equal(new Point(ex, ey), p);
    }

    [Theory]
    [InlineData(0, 0, Orientation.Vertical)]
    [InlineData(1884, 0, Orientation.Vertical)]
    [InlineData(0, 908, Orientation.Vertical)]
    [InlineData(1884, 908, Orientation.Vertical)]
    [InlineData(0, 0, Orientation.Horizontal)]
    [InlineData(1768, 0, Orientation.Horizontal)]
    [InlineData(0, 1004, Orientation.Horizontal)]
    [InlineData(1768, 1004, Orientation.Horizontal)]
    public void Nos_quatro_cantos_o_flyout_fica_dentro_da_area_e_fora_da_pilula(int x, int y, Orientation o)
    {
        var pill = new Rectangle(new Point(x, y), PillSize(o));
        var flyout = new Rectangle(FlyoutPlacement.Place(pill, o, FlyoutSize, Area, 8), FlyoutSize);
        Assert.True(Area.Contains(flyout), $"flyout {flyout} fora da área");
        Assert.False(flyout.IntersectsWith(pill), $"flyout {flyout} sobrepõe a pílula {pill}");
    }

    [Fact]
    public void Flyout_maior_que_a_area_fica_no_canto_sem_lancar()
    {
        var p = FlyoutPlacement.Place(new Rectangle(0, 400, 36, 132), Orientation.Vertical, new Size(3000, 2000), Area, 8);
        Assert.Equal(new Point(Area.Left, Area.Top), p);
    }

    [Fact]
    public void Janela_nao_rouba_foco_nem_aparece_na_barra_e_cresce_com_as_linhas()
    {
        using var form = new FlyoutForm();
        _ = form.Handle;
        int ex = PillTests.GetWindowLongW(form.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        Assert.False(form.ShowInTaskbar);

        form.SetLines(FlyoutText.Lines(Snap([54.0]), null, false), 1f);
        Assert.True(form.Size.Width > 0 && form.Size.Height > 0);
        int altura = form.Height;

        form.SetLines(FlyoutText.Lines(Snap([54.0, 78.0]), null, false), 1f);
        Assert.True(form.Height > altura);
    }

    [Theory]
    [InlineData(1.0f, null, 380)]
    [InlineData(1.5f, null, 570)]
    [InlineData(1.0f, 1920, 380)]
    [InlineData(1.5f, 1920, 570)]
    [InlineData(2.0f, 1280, 576)] // 45% de 1280 = 576 < 760
    [InlineData(1.0f, 800, 360)]  // 45% de 800 = 360 < 380
    public void ComputeMaxWidth_respeita_teto_por_DPI_e_45_por_cento_da_area(float scale, int? areaWidth, int esperado) =>
        Assert.Equal(esperado, FlyoutForm.ComputeMaxWidth(scale, areaWidth));

    [Theory]
    [InlineData(280, 244, 96, 144, 420, 366)]
    [InlineData(420, 366, 144, 96, 280, 244)]
    [InlineData(280, 244, 96, 96, 280, 244)]
    public void ScaleSizeForDpi_ajusta_tamanho_entre_monitores_com_DPI_diferente(int w, int h, int fromDpi, int toDpi, int ew, int eh) =>
        Assert.Equal(new Size(ew, eh), FlyoutPlacement.ScaleSizeForDpi(new Size(w, h), fromDpi, toDpi));

    [Fact]
    public void FlyoutForm_limita_largura_quando_linha_de_processos_e_longa()
    {
        using var form = new FlyoutForm();
        var longLine = new FlyoutLine("Mais CPU: ProcessoComNomeExtremamenteLongoParaEstourarLargura 45% · OutroProcessoMuitoLongoTambem 32% · TerceiroProcessoLongo 18%");
        form.SetLines([longLine], 1f, maxWidth: 320);
        Assert.True(form.ClientSize.Width <= 320);

        form.SetLines([longLine], 1f);
        Assert.True(form.ClientSize.Width <= FlyoutForm.MaxWidthLogical);
    }
}

public class QuickPanelTests
{
    private static readonly Color Destaque = Color.FromArgb(0x40, 0x9C, 0xFF), Neutro = Color.FromArgb(0x14, 0x14, 0x14);

    private static QuickPanel Abrir(Action<PowerMode>? modo = null, Action? segundoPlano = null, Action? tela = null, Action? completo = null, Action? ferramentas = null)
    {
        var painel = new QuickPanel(modo ?? (_ => { }), segundoPlano ?? (() => { }), tela ?? (() => { }), completo ?? (() => { }), ferramentas ?? (() => { }));
        painel.Location = new Point(-3000, -3000); // mostra de verdade, mas fora da tela
        painel.Show();
        Application.DoEvents();
        return painel;
    }

    private static QuickPanel AbrirComPresets(Action<TimeSpan?>? ativar = null, Action? desativar = null)
    {
        var painel = new QuickPanel(_ => { }, ativar ?? (_ => { }), desativar ?? (() => { }), () => { }, () => { }, () => { });
        painel.Location = new Point(-3000, -3000); // mostra de verdade, mas fora da tela
        painel.Show();
        Application.DoEvents();
        return painel;
    }

    private static void SimularDesativacao(QuickPanel painel) =>
        typeof(Form).GetMethod("OnDeactivate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(painel, [EventArgs.Empty]);

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T match) yield return match;
            foreach (var inner in Descendants<T>(c)) yield return inner;
        }
    }

    private static Button Botao(QuickPanel painel, string texto) =>
        Descendants<Button>(painel).Single(b => b.Text == texto);

    // O texto do botão de segundo plano muda com o estado ("Segundo\nplano ligado").
    private static Button Segundo(QuickPanel painel) =>
        Descendants<Button>(painel).Single(b => b.Text.StartsWith("Segundo"));

    [Fact]
    public void Cada_botao_de_modo_aplica_o_seu_modo_na_ordem_de_Modes()
    {
        var aplicados = new List<PowerMode>();
        using var painel = Abrir(modo: aplicados.Add);

        foreach (var m in PowerService.Modes) Botao(painel, m.Name).PerformClick();

        Assert.Equal(PowerService.Modes.Select(m => m.Name), aplicados.Select(m => m.Name));
    }

    [Fact]
    public void Desligar_tela_chama_a_acao_e_esconde_o_painel()
    {
        var chamadas = 0;
        using var painel = Abrir(tela: () => chamadas++);

        Botao(painel, "Desligar tela").PerformClick();

        Assert.Equal(1, chamadas);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Ferramentas_abre_a_aba_Ferramentas_e_esconde_o_painel()
    {
        int ferramentas = 0, completo = 0;
        using var painel = Abrir(completo: () => completo++, ferramentas: () => ferramentas++);

        Botao(painel, "Ferramentas").PerformClick();

        Assert.Equal(1, ferramentas);
        Assert.Equal(0, completo);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Abrir_painel_completo_chama_a_acao_e_esconde_o_painel()
    {
        var chamadas = 0;
        using var painel = Abrir(completo: () => chamadas++);

        Botao(painel, "Abrir painel completo").PerformClick();

        Assert.Equal(1, chamadas);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Segundo_plano_chama_a_acao_e_mostra_o_estado()
    {
        var chamadas = 0;
        using var painel = Abrir(segundoPlano: () => chamadas++);

        Segundo(painel).PerformClick();
        Assert.Equal(1, chamadas);

        painel.SetState(null, true);
        Assert.Contains("ligado", Segundo(painel).Text);
        Assert.DoesNotContain("desligado", Segundo(painel).Text);

        painel.SetState(null, false);
        Assert.Contains("desligado", Segundo(painel).Text);
    }

    [Fact]
    public void SetState_destaca_so_o_modo_atual()
    {
        using var painel = Abrir();
        var frio = PowerService.ModeByName("Frio")!;

        painel.SetState(frio, false);
        foreach (var m in PowerService.Modes)
            Assert.Equal(m == frio ? Destaque : Neutro, Botao(painel, m.Name).BackColor);

        painel.SetState(null, false);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);
    }

    [Fact]
    public void Titulo_mostra_quando_o_modo_e_automatico()
    {
        using var painel = Abrir();
        var frio = PowerService.ModeByName("Frio")!;
        Label Titulo() => Descendants<Label>(painel).Single(l => l.Text.StartsWith("Modo de energia"));

        painel.SetState(frio, false, auto: true);
        Assert.Equal("Modo de energia · automático", Titulo().Text);
        painel.SetState(frio, false);
        Assert.Equal("Modo de energia", Titulo().Text);
    }

    [Fact]
    public void SetState_mostra_Personalizado_quando_nenhum_modo_casa()
    {
        using var painel = Abrir();
        Label Titulo() => Descendants<Label>(painel).Single(l => l.Text.StartsWith("Modo de energia"));

        painel.SetState(null, false);
        Assert.Equal("Modo de energia · Personalizado", Titulo().Text);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);

        painel.SetState(null, false, auto: true);
        Assert.Equal("Modo de energia · Personalizado · automático", Titulo().Text);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Neutro, Botao(painel, m.Name).BackColor);
    }

    [Fact]
    public void Desligar_tela_expoe_tooltip_e_descricao_acessivel()
    {
        const string esperado = "Desliga o monitor sem suspender o PC. Mexer o mouse religa.";
        using var painel = Abrir();
        var botao = Botao(painel, "Desligar tela");

        Assert.Equal(esperado, botao.AccessibleDescription);
        Assert.Equal(esperado, painel.GetToolTip(botao));
    }

    [Fact]
    public void QuickPanel_usa_fontes_em_pontos_e_TableLayoutPanel_auto_ajustavel()
    {
        using var painel = Abrir();
        Assert.True(painel.AutoSize);
        Assert.Equal(GraphicsUnit.Point, painel.Font.Unit);
        var layout = Assert.Single(painel.Controls.OfType<TableLayoutPanel>());
        Assert.True(layout.AutoSize);
        Assert.All(Descendants<Button>(painel), b => Assert.Equal(GraphicsUnit.Point, b.Font.Unit));
        Assert.All(Descendants<Label>(painel), l => Assert.Equal(GraphicsUnit.Point, l.Font.Unit));
    }

    [Fact]
    public void Painel_rapido_pode_receber_foco_e_tem_TOOLWINDOW()
    {
        using var painel = Abrir();
        int ex = PillTests.GetWindowLongW(painel.Handle, -20 /* GWL_EXSTYLE */);
        Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
        Assert.Equal(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
    }

    [Fact]
    public void Pilula_e_flyout_continuam_sem_foco()
    {
        using var pill = new PillForm();
        using var flyout = new FlyoutForm();
        foreach (var janela in new Form[] { pill, flyout })
        {
            int ex = PillTests.GetWindowLongW(janela.Handle, -20 /* GWL_EXSTYLE */);
            Assert.NotEqual(0, ex & 0x80 /* WS_EX_TOOLWINDOW */);
            Assert.NotEqual(0, ex & 0x08000000 /* WS_EX_NOACTIVATE */);
        }
    }

    [Fact]
    public void Tab_percorre_modos_depois_acoes_e_rodape()
    {
        using var painel = Abrir();
        var botoes = Descendants<Button>(painel).ToList();
        Assert.All(botoes, b => Assert.True(b.TabStop));
        Assert.Equal(botoes.Count, botoes.Select(b => b.TabIndex).Distinct().Count()); // TabIndex definido, não empatado

        var esperado = PowerService.Modes.Select(m => m.Name)
            .Concat(new[] { "Segundo plano", "Desligar tela", "Ferramentas", "Tela: -- Hz", "Abrir painel completo" });
        Assert.Equal(esperado, botoes.OrderBy(b => b.TabIndex).Select(b => b.Text));
    }

    [Theory]
    [InlineData(ToolStripDropDownCloseReason.AppFocusChange, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppFocusChange, true, true, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Hide))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, true, false, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, false, true, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.AppClicked, true, true, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    [InlineData(ToolStripDropDownCloseReason.Keyboard, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Reactivate))]
    [InlineData(ToolStripDropDownCloseReason.ItemClicked, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.Reactivate))]
    [InlineData(ToolStripDropDownCloseReason.CloseCalled, false, false, nameof(QuickPanel.BackgroundMenuCloseAction.None))]
    public void ClassifyBackgroundMenuClose_classifica_motivos_de_fechamento(
        ToolStripDropDownCloseReason reason,
        bool containsFocus,
        bool pointerInsidePanel,
        string expected) =>
        Assert.Equal(
            Enum.Parse<QuickPanel.BackgroundMenuCloseAction>(expected),
            QuickPanel.ClassifyBackgroundMenuClose(reason, containsFocus, pointerInsidePanel));

    [Fact]
    public void Menu_segundo_plano_AppFocusChange_esconde_o_painel()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);

        Segundo(painel).PerformClick();
        Application.DoEvents();
        SimularDesativacao(painel);
        Assert.True(painel.Visible);

        menu.Close(ToolStripDropDownCloseReason.AppFocusChange);
        Application.DoEvents();
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_AppClicked_fora_do_painel_esconde_o_painel()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.AppClicked, containsFocus: false, pointerInsidePanel: false);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_AppClicked_dentro_do_painel_mantem_visivel_sem_roubar_foco()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        // Sem fechamento automático: o motivo do fechamento vem só do teste, não de uma troca de foco do SO.
        menu.AutoClose = false;
        var frio = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.ActiveControl = frio;
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.AppClicked, containsFocus: false, pointerInsidePanel: true);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.True(painel.Visible);
        Assert.Same(frio, painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_Keyboard_mantem_visivel_e_devolve_foco_ao_botao()
    {
        using var painel = AbrirComPresets();
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        // Sem fechamento automático: o motivo do fechamento vem só do teste, não de uma troca de foco do SO.
        menu.AutoClose = false;
        painel.ActiveControl = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        painel.HandleBackgroundMenuClosed(ToolStripDropDownCloseReason.Keyboard, containsFocus: false, pointerInsidePanel: false);
        menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        Application.DoEvents();

        Assert.True(painel.Visible);
        Assert.Same(Segundo(painel), painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }

    [Fact]
    public void Menu_segundo_plano_ItemClicked_ativa_preset_mantem_visivel_e_permite_fechar_depois()
    {
        var duracoes = new List<TimeSpan?>();
        using var painel = AbrirComPresets(ativar: duracoes.Add);
        var menu = Assert.IsType<ContextMenuStrip>(painel.BackgroundMenu);
        painel.ActiveControl = Botao(painel, "Frio");

        Segundo(painel).PerformClick();
        Application.DoEvents();
        var primeiroItem = menu.Items.OfType<ToolStripMenuItem>().First();
        menu.Close(ToolStripDropDownCloseReason.ItemClicked);
        primeiroItem.PerformClick();
        Application.DoEvents();

        Assert.Equal([BackgroundMode.Presets[0].Duration], duracoes);
        Assert.True(painel.Visible);
        Assert.Same(Segundo(painel), painel.ActiveControl);

        SimularDesativacao(painel);
        Assert.False(painel.Visible);
    }
}

public class ModeStoreTests
{
    // Modo null = Personalizado. Os argumentos são sempre passados explicitamente.
    private static ModeState Estado(PowerMode? modo, uint turbo = 1, uint limite = 100, bool segundo = false) =>
        new(modo, turbo, limite, segundo);

    // Uma "janela" da interface: conta os avisos e guarda o último estado recebido.
    private sealed class Janela
    {
        public int Avisos;
        public ModeState? Ultimo;

        public void Ao(ModeState s)
        {
            Avisos++;
            Ultimo = s;
        }
    }

    [Fact]
    public void Estado_comeca_nulo_e_o_primeiro_Set_devolve_true_e_dispara_uma_vez()
    {
        var store = new ModeStore();
        Assert.Null(store.State);

        var recebidos = new List<ModeState>();
        store.Changed += recebidos.Add;

        var estado = Estado(PowerService.ModeByName("Equilibrado"));
        Assert.True(store.Set(estado));
        Assert.Equal(new[] { estado }, recebidos);
        Assert.Equal<ModeState?>(estado, store.State);
    }

    [Fact]
    public void Set_com_estado_igual_devolve_false_e_nao_dispara_de_novo()
    {
        var store = new ModeStore();
        var disparos = 0;
        store.Changed += _ => disparos++;

        store.Set(Estado(PowerService.ModeByName("Equilibrado")));
        Assert.False(store.Set(Estado(PowerService.ModeByName("Equilibrado"))));
        Assert.Equal(1, disparos);
    }

    [Fact]
    public void Mudar_segundo_plano_modo_personalizado_turbo_ou_limite_dispara()
    {
        var store = new ModeStore();
        var disparos = 0;
        store.Changed += _ => disparos++;

        Assert.True(store.Set(Estado(PowerService.ModeByName("Frio"), 0, 50, false)));
        Assert.True(store.Set(Estado(PowerService.ModeByName("Frio"), 0, 50, true)));         // só o segundo plano
        Assert.True(store.Set(Estado(PowerService.ModeByName("Equilibrado"), 0, 50, true)));  // só o modo (Frio -> Equilibrado)
        Assert.True(store.Set(Estado(null, 0, 50, true)));                                    // modo vira Personalizado
        Assert.True(store.Set(Estado(null, 2, 50, true)));                                    // só o turbo
        Assert.True(store.Set(Estado(null, 2, 80, true)));                                    // só o limite
        Assert.Equal(6, disparos);
    }

    [Fact]
    public void Varios_assinantes_recebem_o_mesmo_estado_na_ordem_e_o_removido_deixa_de_receber()
    {
        var store = new ModeStore();
        var recebidos = new List<(string Quem, ModeState Estado)>();
        Action<ModeState> a = s => recebidos.Add(("A", s));
        Action<ModeState> b = s => recebidos.Add(("B", s));
        Action<ModeState> c = s => recebidos.Add(("C", s));
        store.Changed += a;
        store.Changed += b;
        store.Changed += c;

        var primeiro = Estado(PowerService.ModeByName("Frio"));
        store.Set(primeiro);
        Assert.Equal(new[] { ("A", primeiro), ("B", primeiro), ("C", primeiro) }, recebidos);

        recebidos.Clear();
        store.Changed -= b;
        var segundo = Estado(PowerService.ModeByName("Alto"), 2);
        store.Set(segundo);
        Assert.Equal(new[] { ("A", segundo), ("C", segundo) }, recebidos);
    }

    [Fact]
    public void Um_Set_atualiza_as_quatro_janelas_com_o_mesmo_estado()
    {
        // Bandeja, pílula, painel rápido e painel completo: todas assinam o mesmo ModeStore.
        var store = new ModeStore();
        var bandeja = new Janela();
        var pilula = new Janela();
        var rapido = new Janela();
        var completo = new Janela();
        store.Changed += bandeja.Ao;
        store.Changed += pilula.Ao;
        store.Changed += rapido.Ao;
        store.Changed += completo.Ao;

        var estado = Estado(PowerService.ModeByName("Máximo"), 4, 100, true);
        store.Set(estado);

        foreach (var janela in new[] { bandeja, pilula, rapido, completo })
        {
            Assert.Equal(1, janela.Avisos);
            Assert.Equal<ModeState?>(estado, janela.Ultimo);
        }
    }
}

public class ElevatedTaskTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "ThermoBook-teste.json");

    // Tarefa falsa: os testes nunca podem rodar a limpeza de verdade na máquina de quem testa.
    static ElevatedTaskTests() => ElevatedTask.Tasks["teste"] = () => new(TaskOutcome.Ok, "feito");

    [Theory]
    [InlineData("limpeza")]
    [InlineData("limpeza-lixeira")]
    [InlineData("otimizacao-entrega")]
    [InlineData("otimizacao-trim")]
    [InlineData("otimizacao-entrega-trim")]
    [InlineData("otimizacao-desfazer")]
    public void Aceita_so_tarefas_conhecidas(string task) =>
        Assert.Equal(new ElevatedTask.Args(task, Report), ElevatedTask.Parse(["--tarefa", task, "--relatorio", Report]));

    public static TheoryData<string[]> Invalidos => new()
    {
        Array.Empty<string>(),
        new[] { "--tarefa", "limpeza" },
        new[] { "--tarefa", "formatar", "--relatorio", Report },
        new[] { "--tarefa", "Limpeza", "--relatorio", Report },
        new[] { "--relatorio", Report, "--tarefa", "limpeza" },
        new[] { "--tarefa", "limpeza", "--relatorio", Report, "--extra" },
        new[] { "--tarefa", "limpeza", "--relatorio", "relatorio.json" },
        new[] { "--tarefa", "limpeza", "--relatorio", @"C:\Windows\System32\drivers\etc\hosts" },
        new[] { "--tarefa", "limpeza", "--relatorio", "C:\\x\0.json" },
    };

    [Theory]
    [MemberData(nameof(Invalidos))]
    public void Rejeita_qualquer_outro_argumento(string[] args)
    {
        Assert.Null(ElevatedTask.Parse(args));
        Assert.Equal(2, ElevatedTask.RunElevated(args));
    }

    [Fact]
    public void Lado_elevado_nao_sobrescreve_arquivo_existente()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ThermoBook-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "original");
        try
        {
            Assert.Equal(3, ElevatedTask.RunElevated(["--tarefa", "teste", "--relatorio", path]));
            Assert.Equal("original", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task UAC_cancelado_vira_Cancelado_sem_excecao()
    {
        var r = await ElevatedTask.LaunchAsync("limpeza", _ => throw new System.ComponentModel.Win32Exception(1223));
        Assert.Equal(new TaskReport(TaskOutcome.Cancelled, "Cancelado"), r);
    }

    [Fact]
    public async Task Tarefa_desconhecida_nem_pede_UAC()
    {
        bool started = false;
        var r = await ElevatedTask.LaunchAsync("formatar", _ => { started = true; return null; });
        Assert.False(started);
        Assert.Equal(TaskOutcome.Failed, r.Outcome);
    }

    [Fact]
    public async Task Le_o_relatorio_do_processo_elevado_e_apaga_o_arquivo()
    {
        string? report = null;
        var r = await ElevatedTask.LaunchAsync("teste", psi =>
        {
            Assert.Equal("runas", psi.Verb);
            string[] args = [.. psi.ArgumentList];
            report = args[3];
            ElevatedTask.RunElevated(args); // faz o papel do processo elevado
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true });
        });
        Assert.Equal(new TaskReport(TaskOutcome.Ok, "feito"), r);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public async Task Processo_sem_relatorio_vira_falha()
    {
        var r = await ElevatedTask.LaunchAsync("limpeza", _ =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true }));
        Assert.Equal(new TaskReport(TaskOutcome.Failed, "A tarefa terminou sem relatório."), r);
    }
}

[Collection("RegistroDeTeste")] // não rodam em paralelo: as duas apagam a chave pai Software\ThermoBook\Teste ao terminar
public class UninstallTests : IDisposable
{
    // Chave falsa no lugar de HKCU e HKLM; settings.json numa pasta temporária.
    private readonly string _regPath = $@"Software\ThermoBook\Teste\{Guid.NewGuid():N}";
    private readonly Microsoft.Win32.RegistryKey _root;
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"ThermoBook-{Guid.NewGuid():N}", "settings.json");
    private readonly SettingsStore _store;
    private readonly List<(Guid Plan, uint Ac)> _writes = [];
    private readonly List<string> _elevated = [];
    private int _applied;

    public UninstallTests()
    {
        _root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_regPath, writable: true);
        _store = new SettingsStore(_file);
    }

    public void Dispose()
    {
        _root.Dispose();
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_regPath, throwOnMissingSubKey: false);
        foreach (var k in new[] { @"Software\ThermoBook\Teste", @"Software\ThermoBook" }) // some quando vazias, como no TweaksTests
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(k, throwOnMissingSubKey: false); } catch (InvalidOperationException) { break; }
        if (Directory.Exists(Path.GetDirectoryName(_file)))
            Directory.Delete(Path.GetDirectoryName(_file)!, recursive: true);
    }

    private int Run(Action? apply = null, TaskOutcome uac = TaskOutcome.Ok) => Uninstall.Run(_store, _root, _root,
        (plan, _, _, ac, _) => { _writes.Add((plan, ac)); return true; },
        apply ?? (() => _applied++), task => { _elevated.Add(task); return new(uac, ""); });

    [Fact]
    public void Desfaz_segundo_plano_ajustes_da_conta_e_de_maquina_e_volta_o_modo()
    {
        var plan = Guid.NewGuid();
        var t = Tweaks.All.First(x => !x.Machine);
        var backup = new Dictionary<string, int?>();
        Tweaks.Apply(_root, t, backup, () => { });
        using (var k = _root.CreateSubKey(@"SOFTWARE\ThermoBook")) k.SetValue("Desfazer", "{\"x\":1}");
        _store.Save(new Settings(TweakBackup: backup,
            BackgroundPlans: new() { [plan.ToString()] = new() { ["lid"] = new PairValue(1, 1) } }));

        Assert.Equal(0, Run());

        Assert.Contains((plan, 1u), _writes);
        using (var k = _root.OpenSubKey(t.Path)) Assert.Null(k?.GetValue(t.Name));
        Assert.Equal(1, _applied);
        Assert.Equal(["otimizacao-desfazer"], _elevated);
        var s = _store.Load();
        Assert.Null(s.BackgroundPlans);
        Assert.Empty(s.TweakBackup!);
    }

    [Fact]
    public void Sem_nada_ligado_so_volta_o_modo_e_nao_pede_UAC()
    {
        Assert.Equal(0, Run());
        Assert.Empty(_writes);
        Assert.Empty(_elevated);
        Assert.Equal(1, _applied);
    }

    [Fact]
    public void Passo_que_falha_nao_impede_os_outros()
    {
        var plan = Guid.NewGuid();
        using (var k = _root.CreateSubKey(@"SOFTWARE\ThermoBook")) k.SetValue("Desfazer", "{\"x\":1}");
        _store.Save(new Settings(BackgroundPlans: new() { [plan.ToString()] = new() { ["lid"] = new PairValue(1, 1) } }));

        Assert.Equal(1, Run(apply: () => throw new InvalidOperationException()));
        Assert.Contains((plan, 1u), _writes);
        Assert.Equal(["otimizacao-desfazer"], _elevated);
    }

    [Fact]
    public void UAC_recusado_devolve_1()
    {
        using (var k = _root.CreateSubKey(@"SOFTWARE\ThermoBook")) k.SetValue("Desfazer", "{\"x\":1}");
        Assert.Equal(1, Run(uac: TaskOutcome.Cancelled));
    }

    [Fact]
    public void Limpeza_agendada_sozinha_pede_so_o_desagendar()
    {
        _store.Save(new Settings(CleanupAuto: CleanupSchedule.Default));
        Assert.Equal(0, Run());
        Assert.Equal(["limpeza-desagendar"], _elevated);
    }

    [Fact]
    public void Limpeza_agendada_e_ajustes_de_maquina_dividem_um_so_UAC()
    {
        using (var k = _root.CreateSubKey(@"SOFTWARE\ThermoBook")) k.SetValue("Desfazer", "{\"x\":1}");
        _store.Save(new Settings(CleanupAuto: CleanupSchedule.Default));
        Assert.Equal(0, Run());
        Assert.Equal(["desinstalar-tudo"], _elevated);
    }

    [Fact]
    public void Tarefa_combinada_existe_na_lista_fechada()
    {
        Assert.NotNull(ElevatedTask.Resolve("desinstalar-tudo"));
    }
}

public class CleanupTests
{
    private static string NewDir()
    {
        string d = Path.Combine(Path.GetTempPath(), $"ThermoBook-limpeza-{Guid.NewGuid():N}");
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Apaga_o_conteudo_e_mantem_a_pasta_raiz()
    {
        string root = NewDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.tmp"), "x");
            Directory.CreateDirectory(Path.Combine(root, "sub", "vazia"));
            File.WriteAllText(Path.Combine(root, "sub", "b.tmp"), "y");
            var ro = Path.Combine(root, "somente-leitura.tmp");
            File.WriteAllText(ro, "z");
            File.SetAttributes(ro, FileAttributes.ReadOnly);

            Assert.True(Cleanup.DeleteContents(root) >= 4);
            Assert.True(Directory.Exists(root));
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.Equal(0, Cleanup.DeleteContents(root)); // segunda vez: já estava limpo
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Nao_toca_em_nada_fora_da_pasta_listada()
    {
        string root = NewDir(), outside = NewDir();
        try
        {
            string keep = Path.Combine(outside, "fica.txt");
            File.WriteAllText(keep, "x");
            File.WriteAllText(Path.Combine(root, "vai.tmp"), "x");
            Cleanup.DeleteContents(root);
            Assert.True(File.Exists(keep));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }

    [Fact]
    public void Item_em_uso_e_pulado_sem_erro()
    {
        string root = NewDir();
        try
        {
            string busy = Path.Combine(root, "em-uso.tmp");
            using (new FileStream(busy, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                File.WriteAllText(Path.Combine(root, "livre.tmp"), "x");
                Cleanup.DeleteContents(root);
                Assert.True(File.Exists(busy));
                Assert.False(File.Exists(Path.Combine(root, "livre.tmp")));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Junction_e_removida_sem_apagar_o_destino()
    {
        string root = NewDir(), target = NewDir();
        try
        {
            string keep = Path.Combine(target, "fica.txt");
            File.WriteAllText(keep, "x");
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), target);
            Cleanup.DeleteContents(root);
            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.True(File.Exists(keep));
        }
        catch (UnauthorizedAccessException) { /* sem permissão para criar link simbólico nesta máquina */ }
        finally { Directory.Delete(root, true); Directory.Delete(target, true); }
    }

    [Theory]
    [InlineData(@"C:")]
    [InlineData(@"C:\")]
    [InlineData(@"relativa")]
    [InlineData(@"")]
    public void Recusa_raiz_de_disco_e_caminho_relativo(string root) => Assert.Equal(0, Cleanup.DeleteContents(root));

    [Fact]
    public void Lista_padrao_so_tem_pastas_de_temporarios_e_nenhuma_raiz()
    {
        var roots = Cleanup.DefaultRoots();
        Assert.Equal(7, roots.Count);
        Assert.All(roots, r => Assert.NotNull(Path.GetDirectoryName(r.TrimEnd('\\'))));
    }

    [Theory]
    [InlineData(0L, "Já estava limpo.")]
    [InlineData(-5L, "Já estava limpo.")]
    [InlineData(52_428_800L, "50 MB liberados")]
    [InlineData(1_288_490_189L, "1,2 GB liberados")]
    public void Texto_do_resultado(long bytes, string expected) => Assert.Equal(expected, Cleanup.Describe(bytes));
}

[Collection("RegistroDeTeste")]
public class TweaksTests
{
    // Nunca as chaves reais do Windows: cada teste usa HKCU\Software\ThermoBook\Teste\<guid> como raiz (no lugar de HKCU e HKLM).
    private sealed class Raiz : IDisposable
    {
        private readonly string _path = $@"Software\ThermoBook\Teste\{Guid.NewGuid():N}";
        public readonly Microsoft.Win32.RegistryKey Key;
        public Raiz() => Key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_path, writable: true);
        public object? Valor(Tweak t) { using var k = Key.OpenSubKey(t.Path); return k?.GetValue(t.Name); }
        public void Gravar(Tweak t, object v) { using var k = Key.CreateSubKey(t.Path); k.SetValue(t.Name, v); }
        public void Dispose()
        {
            Key.Dispose();
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
            // Some com a Teste (e a ThermoBook) quando ficam vazias; se outro teste ainda usa, DeleteSubKey lança e fica para ele.
            foreach (var k in new[] { @"Software\ThermoBook\Teste", @"Software\ThermoBook" })
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(k, throwOnMissingSubKey: false); } catch (InvalidOperationException) { break; }
        }
    }

    public static TheoryData<int> Ajustes => new(Enumerable.Range(0, Tweaks.All.Length));

    [Theory]
    [MemberData(nameof(Ajustes))]
    public void Aplicar_e_desfazer_volta_o_valor_original_quando_existia(int i)
    {
        var t = Tweaks.All[i];
        using var raiz = new Raiz();
        raiz.Gravar(t, 7);
        var backup = new Dictionary<string, int?>();

        Assert.True(Tweaks.Apply(raiz.Key, t, backup, () => { }));
        Assert.Equal(t.Value, raiz.Valor(t));
        Assert.Equal(7, backup[t.Key]);

        Assert.Equal(1, Tweaks.Undo(raiz.Key, [t], backup, () => { }));
        Assert.Equal(7, raiz.Valor(t));
        Assert.Empty(backup);
    }

    [Theory]
    [MemberData(nameof(Ajustes))]
    public void Aplicar_e_desfazer_apaga_o_valor_quando_nao_existia(int i)
    {
        var t = Tweaks.All[i];
        using var raiz = new Raiz();
        var backup = new Dictionary<string, int?>();

        Assert.True(Tweaks.Apply(raiz.Key, t, backup, () => { }));
        Assert.Equal(t.Value, raiz.Valor(t));
        Assert.Equal(1, Tweaks.Undo(raiz.Key, [t], backup, () => { }));
        Assert.Null(raiz.Valor(t));
    }

    [Fact]
    public void Aplicar_duas_vezes_nao_sobrescreve_o_backup()
    {
        var t = Tweaks.All[0];
        using var raiz = new Raiz();
        raiz.Gravar(t, 1);
        var backup = new Dictionary<string, int?>();
        Tweaks.Apply(raiz.Key, t, backup, () => { });
        Tweaks.Apply(raiz.Key, t, backup, () => { });
        Tweaks.Undo(raiz.Key, [t], backup, () => { });
        Assert.Equal(1, raiz.Valor(t));
    }

    [Fact]
    public void Backup_e_salvo_antes_de_gravar()
    {
        var t = Tweaks.All[0];
        using var raiz = new Raiz();
        raiz.Gravar(t, 5);
        object? naHoraDeSalvar = null;
        Tweaks.Apply(raiz.Key, t, new(), () => naHoraDeSalvar = raiz.Valor(t));
        Assert.Equal(5, naHoraDeSalvar);
    }

    [Fact]
    public void Valor_de_outro_tipo_nao_e_tocado()
    {
        var t = Tweaks.All[0];
        using var raiz = new Raiz();
        raiz.Gravar(t, "texto");
        var backup = new Dictionary<string, int?>();
        Assert.False(Tweaks.Apply(raiz.Key, t, backup, () => { }));
        Assert.Equal("texto", raiz.Valor(t));
        Assert.Empty(backup);
    }

    [Fact]
    public void Falha_ao_salvar_no_Apply_limpa_backup_e_nao_grava_no_registro()
    {
        var t = Tweaks.All[0];
        using var raiz = new Raiz();
        raiz.Gravar(t, 5);
        var backup = new Dictionary<string, int?>();

        bool ok = Tweaks.Apply(raiz.Key, t, backup, () => throw new IOException("disco cheio"));

        Assert.False(ok);
        Assert.Equal(5, raiz.Valor(t));
        Assert.DoesNotContain(t.Key, backup.Keys);
    }

    [Fact]
    public void Falha_ao_salvar_no_Undo_mantem_backup_alinhado_com_disco()
    {
        var t = Tweaks.All[0];
        using var raiz = new Raiz();
        raiz.Gravar(t, 5);
        var backup = new Dictionary<string, int?>();
        Assert.True(Tweaks.Apply(raiz.Key, t, backup, () => { }));

        int undone = Tweaks.Undo(raiz.Key, [t], backup, () => throw new IOException("erro de escrita"));

        Assert.Equal(0, undone);
        Assert.True(backup.ContainsKey(t.Key));
        Assert.Equal(5, backup[t.Key]);
    }

    [Fact]
    public void Ajustes_de_maquina_guardam_o_backup_na_raiz_e_desfazem()
    {
        var t = Tweaks.All.Single(x => x.Machine);
        using var raiz = new Raiz();
        raiz.Gravar(t, 3);

        Assert.True(Tweaks.ApplyMachine(raiz.Key));
        Assert.Equal(0, raiz.Valor(t));
        Assert.Equal(3, Tweaks.LoadMachineBackup(raiz.Key)[t.Key]);

        Assert.Equal(1, Tweaks.UndoMachine(raiz.Key));
        Assert.Equal(3, raiz.Valor(t));
        Assert.Empty(Tweaks.LoadMachineBackup(raiz.Key));
    }

    [Fact]
    public void So_Delivery_Optimization_e_de_maquina_e_os_grupos_sao_os_do_ps1()
    {
        Assert.Equal([@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization\DODownloadMode"], Tweaks.All.Where(t => t.Machine).Select(t => t.Key));
        Assert.Equal([Tweaks.Privacy, Tweaks.Performance], Tweaks.All.Select(t => t.Group).Distinct());
    }

    [Theory]
    [InlineData(true, true, "Defender ativo, proteção em tempo real ligada.")]
    [InlineData(true, false, "Defender ativo, mas a proteção em tempo real está DESLIGADA.")]
    [InlineData(false, false, "Defender desligado.")]
    public void Texto_do_Defender(bool av, bool rt, string esperado) => Assert.Equal(esperado, Tweaks.DescribeDefender(av, rt, null));

    // Tela com dependências falsas: nenhum UAC, nenhum app real, registro só na raiz de teste.
    private static ToolsPage Tela(Raiz raiz, List<string> elevadas, List<string> removidos, bool confirma, List<string>? perguntas = null) =>
        new(new(), _ => { }, raiz.Key,
            elevated: task => { elevadas.Add(task); return Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")); },
            listApps: () => [], removeApp: n => { removidos.Add(n); return Task.CompletedTask; },
            defenderStatus: () => "", confirm: q => { perguntas?.Add(q); return confirma; });

    private static readonly BloatApp[] Apps = [new("A", "App A", "A_1"), new("B", "App B", "B_1")];

    [Fact]
    public async Task Abrir_ToolsPage_deixa_tudo_desmarcado_e_rodape_so_com_Defender()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);
        tela.ShowApps(Apps);

        Assert.All(tela.TweakBoxes.Values, b => Assert.False(b.Checked));
        Assert.False(tela.Trim.Checked);
        Assert.False(tela.Recycle.Checked);
        Assert.All(tela.AppBoxes, a => Assert.False(a.Box.Checked));
        Assert.Same(tela.DefenderLabel, Assert.Single(tela.BottomBar.Controls.Cast<Control>()));

        await tela.ApplyTweaksAsync();
        Assert.Equal("Nada marcado.", tela.TweaksStatus.Text);
        Assert.Empty(elevadas);

        await tela.RemoveAppsAsync();
        Assert.Equal("Nenhum app marcado.", tela.AppsStatus.Text);
        Assert.Empty(removidos);
        Assert.Empty(perguntas);
        Assert.Empty(elevadas);
    }

    // ---- limpeza automática (14.2) ----

    private sealed class Agenda
    {
        public CleanupSchedule? Salva;
        public CleanupLog? Log;
        public TaskReport Resposta = new(TaskOutcome.Ok, "Limpeza agendada.");
    }

    private static ToolsPage TelaAgenda(Raiz raiz, Agenda ag, List<string> elevadas) =>
        new(new(), _ => { }, raiz.Key,
            elevated: task => { elevadas.Add(task); return Task.FromResult(ag.Resposta); },
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true,
            getSchedule: () => ag.Salva, setSchedule: s => ag.Salva = s, readLog: () => ag.Log);

    [Fact]
    public void Comeca_desligada_e_mostra_que_nunca_rodou()
    {
        using var raiz = new Raiz();
        using var tela = TelaAgenda(raiz, new(), []);
        Assert.Equal(0, tela.ScheduleKind.SelectedIndex);
        Assert.False(tela.ScheduleDay.Enabled);
        Assert.Null(tela.ChosenSchedule());
        Assert.Equal("Última limpeza automática: ainda não rodou.", tela.ScheduleLast.Text);
    }

    [Fact]
    public void Mostra_o_horario_salvo_e_o_ultimo_resultado()
    {
        using var raiz = new Raiz();
        var ag = new Agenda
        {
            Salva = new(ScheduleFrequency.Monthly, 15, 7, 5),
            Log = new(new DateTime(2026, 11, 15, 7, 5, 30), TaskOutcome.Ok, "1,2 GB liberados"),
        };
        using var tela = TelaAgenda(raiz, ag, []);
        Assert.Equal(2, tela.ScheduleKind.SelectedIndex);
        Assert.Equal(14, tela.ScheduleDay.SelectedIndex);
        Assert.Equal((7, 5), ((int)tela.ScheduleHour.Value, (int)tela.ScheduleMinute.Value));
        Assert.Equal(ag.Salva, tela.ChosenSchedule());
        Assert.Equal("Última limpeza automática: 15/11/2026 07:05, 1,2 GB liberados", tela.ScheduleLast.Text);
    }

    [Fact]
    public void Resultado_com_falha_aparece_como_falha()
    {
        using var raiz = new Raiz();
        using var tela = TelaAgenda(raiz, new() { Log = new(new DateTime(2026, 1, 2, 3, 4, 0), TaskOutcome.Failed, "sem espaço") }, []);
        Assert.Equal("Última limpeza automática: 02/01/2026 03:04, falhou (sem espaço)", tela.ScheduleLast.Text);
    }

    [Fact]
    public async Task Mostrar_ou_mexer_nos_campos_nao_pede_UAC_so_o_botao()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        var ag = new Agenda();
        using var tela = TelaAgenda(raiz, ag, elevadas);
        tela.ScheduleKind.SelectedIndex = 1;
        tela.ScheduleDay.SelectedIndex = 3;
        tela.ScheduleHour.Value = 8;
        tela.ScheduleMinute.Value = 30;
        Assert.Empty(elevadas);
        Assert.Null(ag.Salva);

        await tela.ApplyScheduleAsync();
        Assert.Equal(["limpeza-agendar:semanal:3:8:30"], elevadas);
        Assert.Equal(new CleanupSchedule(ScheduleFrequency.Weekly, 3, 8, 30), ag.Salva);
        Assert.Equal("Limpeza agendada.", tela.ScheduleStatus.Text);
    }

    [Fact]
    public async Task Mensal_usa_o_dia_do_mes_de_1_a_28()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        using var tela = TelaAgenda(raiz, new(), elevadas);
        tela.ScheduleKind.SelectedIndex = 2;
        Assert.Equal(28, tela.ScheduleDay.Items.Count);
        tela.ScheduleDay.SelectedIndex = 0;
        await tela.ApplyScheduleAsync();
        Assert.Equal(["limpeza-agendar:mensal:1:12:00"], elevadas);
    }

    [Fact]
    public async Task UAC_cancelado_mantem_o_horario_anterior_e_volta_a_tela()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        var anterior = new CleanupSchedule(ScheduleFrequency.Weekly, 0, 12, 0);
        var ag = new Agenda { Salva = anterior, Resposta = new(TaskOutcome.Cancelled, "Cancelado") };
        using var tela = TelaAgenda(raiz, ag, elevadas);
        tela.ScheduleKind.SelectedIndex = 2;
        await tela.ApplyScheduleAsync();
        Assert.Equal(anterior, ag.Salva);
        Assert.Equal(1, tela.ScheduleKind.SelectedIndex); // voltou ao que está valendo
        Assert.Equal("Cancelado", tela.ScheduleStatus.Text);
    }

    [Fact]
    public async Task Desligar_agendada_remove_a_tarefa_e_apaga_o_horario()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        var ag = new Agenda { Salva = CleanupSchedule.Default };
        using var tela = TelaAgenda(raiz, ag, elevadas);
        tela.ScheduleKind.SelectedIndex = 0;
        await tela.ApplyScheduleAsync();
        Assert.Equal(["limpeza-desagendar"], elevadas);
        Assert.Null(ag.Salva);
    }

    [Fact]
    public async Task Desligada_e_ja_desligada_nao_pede_UAC()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        using var tela = TelaAgenda(raiz, new(), elevadas);
        await tela.ApplyScheduleAsync();
        Assert.Empty(elevadas);
        Assert.Equal("A limpeza automática já está desligada.", tela.ScheduleStatus.Text);
    }

    [Fact]
    public void Horario_salvo_e_gravado_no_settings_e_sobrevive()
    {
        var path = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");
        var store = new SettingsStore(path);
        store.Save(new Settings(CleanupAuto: new(ScheduleFrequency.Monthly, 5, 9, 0)));
        Assert.Equal(new CleanupSchedule(ScheduleFrequency.Monthly, 5, 9, 0), store.Load().CleanupAuto);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        Assert.Null(store.Load().CleanupAuto); // settings antigo
    }

    [Fact]
    public async Task Remove_so_o_marcado_depois_de_confirmar_sem_tocar_registro_nem_UAC()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);
        tela.ShowApps(Apps);
        tela.AppBoxes[1].Box.Checked = true;

        await tela.RemoveAppsAsync();
        Assert.Equal(["B_1"], removidos);
        Assert.Contains(ToolsPage.RemoveWarning, Assert.Single(perguntas));
        Assert.Empty(elevadas);
        Assert.All(Tweaks.All, t => Assert.Null(raiz.Valor(t)));
        Assert.Contains("Removido: App B.", tela.AppsStatus.Text);
    }

    [Fact]
    public async Task Confirmacao_negada_nao_remove_nem_aplica_nada()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: false);
        tela.ShowApps(Apps);
        tela.AppBoxes[0].Box.Checked = true;

        await tela.RemoveAppsAsync();
        Assert.Empty(removidos);
        Assert.Empty(elevadas);
        Assert.Null(raiz.Valor(Tweaks.All[0]));
    }

    [Fact]
    public async Task Limpeza_sem_Lixeira_nao_pergunta_e_roda_limpeza()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: false, perguntas);
        Assert.False(tela.Recycle.Checked); // desmarcada por padrão: não tem volta

        await tela.CleanAsync();
        Assert.Equal(["limpeza"], elevadas);
        Assert.Empty(perguntas);
        Assert.Equal("ok", tela.CleanStatus.Text);
    }

    [Theory]
    [InlineData(true, "limpeza-lixeira")]
    [InlineData(false, null)]
    public async Task Lixeira_so_depois_de_confirmar(bool confirma, string? esperada)
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma, perguntas);
        tela.Recycle.Checked = true;

        await tela.CleanAsync();
        Assert.Equal(ToolsPage.RecycleWarning, Assert.Single(perguntas));
        Assert.Equal(esperada is null ? [] : [esperada], elevadas);
    }

    [Fact]
    public async Task Tela_aplica_e_desfaz_os_ajustes_da_conta_sem_UAC()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);
        foreach (var (t, box) in tela.TweakBoxes) box.Checked = !t.Machine;
        tela.Trim.Checked = false;

        await tela.ApplyTweaksAsync();
        Assert.Empty(elevadas);
        Assert.All(Tweaks.All.Where(t => !t.Machine), t => Assert.Equal(t.Value, raiz.Valor(t)));
        Assert.All(Tweaks.All.Where(t => !t.Machine), t =>
        {
            Assert.EndsWith("(aplicado)", tela.TweakBoxes[t].Text);
            Assert.False(tela.TweakBoxes[t].Checked);
        });

        await tela.UndoAsync();
        Assert.Single(perguntas);
        Assert.Contains("Não pede permissão de administrador", perguntas[0]);
        Assert.Empty(elevadas); // nada de máquina no backup: não pede UAC
        Assert.All(Tweaks.All, t => Assert.Null(raiz.Valor(t)));
        Assert.All(Tweaks.All.Where(t => !t.Machine), t => Assert.DoesNotContain("(aplicado)", tela.TweakBoxes[t].Text));
    }

    [Fact]
    public async Task Tela_nao_marca_ajuste_como_aplicado_quando_persistencia_falha()
    {
        using var raiz = new Raiz();
        var t = Tweaks.All.First(x => !x.Machine);
        raiz.Gravar(t, 9);
        var backup = new Dictionary<string, int?>();
        using var tela = new ToolsPage(backup, _ => throw new IOException("disco protegido"), raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);

        tela.TweakBoxes[t].Checked = true;
        await tela.ApplyTweaksAsync();

        Assert.Equal(9, raiz.Valor(t));
        Assert.DoesNotContain(t.Key, backup.Keys);
        Assert.DoesNotContain("(aplicado)", tela.TweakBoxes[t].Text);
        Assert.True(tela.TweakBoxes[t].Checked);
        Assert.Contains($"Não aplicado: {t.Label}.", tela.TweaksStatus.Text);
    }

    [Fact]
    public async Task Marcar_nao_aplicados_marca_so_HKCU_pendentes_sem_elevados()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true);
        var primeiro = Tweaks.All.First(t => !t.Machine);
        tela.TweakBoxes[primeiro].Checked = true;
        await tela.ApplyTweaksAsync();

        tela.SelectUnappliedTweaks();

        Assert.False(tela.TweakBoxes[primeiro].Checked);
        Assert.All(Tweaks.All.Where(t => !t.Machine && t != primeiro), t => Assert.True(tela.TweakBoxes[t].Checked));
        Assert.All(Tweaks.All.Where(t => t.Machine), t => Assert.False(tela.TweakBoxes[t].Checked));
        Assert.False(tela.Trim.Checked);
        Assert.Empty(elevadas);
    }

    [Fact]
    public async Task Desfazer_seletivo_reverte_so_marcados_e_so_usa_UAC_com_ajuste_de_maquina()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);

        var hkcu = Tweaks.All.Where(t => !t.Machine).Take(2).ToArray();
        var machine = Tweaks.All.First(t => t.Machine);
        tela.TweakBoxes[hkcu[0]].Checked = true;
        tela.TweakBoxes[hkcu[1]].Checked = true;
        await tela.ApplyTweaksAsync();
        Assert.True(Tweaks.ApplyMachine(raiz.Key));

        // Marca só o primeiro ajuste HKCU aplicado: não deve desfazer o segundo nem pedir UAC
        tela.TweakBoxes[hkcu[0]].Checked = true;
        await tela.UndoAsync();
        Assert.Single(perguntas);
        Assert.Empty(elevadas);
        Assert.Null(raiz.Valor(hkcu[0]));
        Assert.Equal(hkcu[1].Value, raiz.Valor(hkcu[1]));
        Assert.False(tela.TweakBoxes[hkcu[0]].Checked);

        // Marca o ajuste de máquina aplicado: deve confirmar com aviso de UAC e chamar otimizacao-desfazer
        tela.TweakBoxes[machine].Checked = true;
        await tela.UndoAsync();
        Assert.Equal(2, perguntas.Count);
        Assert.Contains("administrador", perguntas[1]);
        Assert.Equal(["otimizacao-desfazer"], elevadas);
        Assert.False(tela.TweakBoxes[machine].Checked);
    }

    [Fact]
    public async Task Desfazer_sem_marcados_pede_confirmacao_e_respeita_cancelamento()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        bool confirma = false;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: task => { elevadas.Add(task); return Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")); },
            listApps: () => [], removeApp: n => { removidos.Add(n); return Task.CompletedTask; },
            defenderStatus: () => "", confirm: q => { perguntas.Add(q); return confirma; });

        // Sem nenhum backup: não pergunta nada nem chama UAC
        await tela.UndoAsync();
        Assert.Empty(perguntas);
        Assert.Equal("Nenhum ajuste aplicado para desfazer.", tela.TweaksStatus.Text);

        var primeiro = Tweaks.All.First(t => !t.Machine);
        tela.TweakBoxes[primeiro].Checked = true;
        await tela.ApplyTweaksAsync();
        Assert.True(Tweaks.ApplyMachine(raiz.Key));

        // Cancelar confirmação mantém tudo aplicado e não chama UAC
        await tela.UndoAsync();
        Assert.Single(perguntas);
        Assert.Contains("administrador", perguntas[0]);
        Assert.Equal(primeiro.Value, raiz.Valor(primeiro));
        Assert.Empty(elevadas);

        // Confirmar reverte HKCU e chama otimizacao-desfazer
        confirma = true;
        await tela.UndoAsync();
        Assert.Null(raiz.Valor(primeiro));
        Assert.Equal(["otimizacao-desfazer"], elevadas);
    }

    [Fact]
    public async Task Limpeza_e_agendamento_mostram_Trabalhando_e_desabilitam_botoes_enquanto_rodam()
    {
        using var raiz = new Raiz();
        var pendente = new TaskCompletionSource<TaskReport>();
        CleanupSchedule? salva = null;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => pendente.Task,
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true,
            getSchedule: () => salva, setSchedule: s => salva = s, readLog: () => null);
        tela.ShowApps(Apps);

        Button[] acoes = [tela.CleanButton, tela.ScheduleApply, tela.ApplyTweaksButton, tela.UndoTweaksButton, tela.SelectUnappliedButton, tela.RemoveAppsButton];

        var limpeza = tela.CleanAsync();
        Assert.Equal("Trabalhando...", tela.CleanStatus.Text);
        Assert.Equal(Theme.Accent, tela.CleanStatus.ForeColor);
        Assert.All(acoes, b => Assert.False(b.Enabled));
        pendente.SetResult(new(TaskOutcome.Ok, "1,2 GB liberados"));
        await limpeza;
        Assert.Equal("1,2 GB liberados", tela.CleanStatus.Text);
        Assert.Equal(Theme.TempOk, tela.CleanStatus.ForeColor);
        Assert.All(acoes, b => Assert.True(b.Enabled));

        pendente = new();
        tela.ScheduleKind.SelectedIndex = 1;
        var agendamento = tela.ApplyScheduleAsync();
        Assert.Equal("Trabalhando...", tela.ScheduleStatus.Text);
        Assert.Equal(Theme.Accent, tela.ScheduleStatus.ForeColor);
        Assert.All(acoes, b => Assert.False(b.Enabled));
        pendente.SetResult(new(TaskOutcome.Ok, "Agendamento salvo."));
        await agendamento;
        Assert.Equal("Agendamento salvo.", tela.ScheduleStatus.Text);
        Assert.Equal(Theme.TempOk, tela.ScheduleStatus.ForeColor);
        Assert.All(acoes, b => Assert.True(b.Enabled));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nao-e-data")]
    [InlineData("00000000000000.000000+000")]
    [InlineData("20261399000000.000000+000")]
    public void ParseDmtfDate_devolve_nulo_para_data_vazia_ou_invalida(string? dmtf) =>
        Assert.Null(Tweaks.ParseDmtfDate(dmtf));

    [Fact]
    public void ParseDmtfDate_interpreta_data_DMTF_valida()
    {
        var parsed = Tweaks.ParseDmtfDate("20261115070530.000000+000");
        Assert.NotNull(parsed);
        Assert.Contains("Assinaturas de ", Tweaks.DescribeDefender(true, true, parsed));
    }

    [Fact]
    public async Task LoadInitialData_com_erro_no_Defender_mostra_fallback_sem_quebrar()
    {
        using var raiz = new Raiz();
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => Apps,
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => throw new InvalidOperationException("WMI indisponível"),
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.Contains("Defender", tela.DefenderLabel.Text);
        Assert.DoesNotContain("WMI indisponível", tela.DefenderLabel.Text);
        Assert.Equal(Theme.TempHot, tela.DefenderLabel.ForeColor);
        Assert.True(tela.RetryDefenderButton.Visible);
        Assert.True(tela.RetryDefenderButton.Enabled);
        Assert.Equal("Tentar novamente", tela.RetryDefenderButton.Text);
        Assert.Equal(Apps.Length, tela.AppBoxes.Count);
    }

    [Fact]
    public async Task LoadApps_falha_mostra_erro_em_TempHot_desabilita_remover_e_permite_tentar_novamente()
    {
        using var raiz = new Raiz();
        int chamadasApps = 0, chamadasDefender = 0;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => ++chamadasApps == 1 ? throw new InvalidOperationException("COM 0x80070005") : Apps,
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => { chamadasDefender++; return "Defender ativo."; },
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.Equal(Theme.TempHot, tela.AppsNote.ForeColor);
        Assert.DoesNotContain("0x80070005", tela.AppsNote.Text);
        Assert.False(tela.RemoveAppsButton.Enabled);
        Assert.True(tela.RetryAppsButton.Visible);
        Assert.True(tela.RetryAppsButton.Enabled);
        Assert.Equal("Tentar novamente", tela.RetryAppsButton.Text);
        Assert.Equal("Defender ativo.", tela.DefenderLabel.Text);
        Assert.Equal(Theme.Muted, tela.DefenderLabel.ForeColor);
        Assert.False(tela.RetryDefenderButton.Visible);

        tela.RetryAppsButton.PerformClick();
        await tela.AppsLoadTask;

        Assert.Equal(2, chamadasApps);
        Assert.Equal(1, chamadasDefender); // seção saudável não é recarregada
        Assert.Equal(Apps.Length, tela.AppBoxes.Count);
        Assert.Equal(Theme.Muted, tela.AppsNote.ForeColor);
        Assert.False(tela.RetryAppsButton.Visible);
        Assert.True(tela.RemoveAppsButton.Enabled);
    }

    [Fact]
    public async Task LoadDefender_falha_e_tentar_novamente_recarrega_so_o_Defender()
    {
        using var raiz = new Raiz();
        int chamadasApps = 0, chamadasDefender = 0;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => { chamadasApps++; return Apps; },
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => ++chamadasDefender == 1 ? throw new InvalidOperationException("WMI timeout") : "Defender ativo.",
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.Equal(Theme.TempHot, tela.DefenderLabel.ForeColor);
        Assert.DoesNotContain("WMI timeout", tela.DefenderLabel.Text);
        Assert.True(tela.RetryDefenderButton.Visible);
        Assert.Contains(tela.RetryDefenderButton, tela.BottomBar.Controls.Cast<Control>());

        tela.RetryDefenderButton.PerformClick();
        await tela.DefenderLoadTask;

        Assert.Equal(1, chamadasApps); // apps saudáveis não são recarregados
        Assert.Equal(2, chamadasDefender);
        Assert.Equal("Defender ativo.", tela.DefenderLabel.Text);
        Assert.Equal(Theme.Muted, tela.DefenderLabel.ForeColor);
        Assert.False(tela.RetryDefenderButton.Visible);
        Assert.DoesNotContain(tela.RetryDefenderButton, tela.BottomBar.Controls.Cast<Control>());
    }

    [Fact]
    public async Task RemoveAppsButton_fica_desabilitado_durante_carga_inicial_e_quando_lista_vazia()
    {
        using var raiz = new Raiz();
        var iniciou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var liberar = new ManualResetEventSlim();
        IReadOnlyList<BloatApp> retorno = [];
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => { iniciou.TrySetResult(); liberar.Wait(); return retorno; },
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => "Defender ativo.",
            confirm: _ => true);

        Assert.False(tela.RemoveAppsButton.Enabled);

        var carga = tela.LoadInitialDataAsync();
        await iniciou.Task;
        Assert.False(tela.RemoveAppsButton.Enabled);
        Assert.Equal(Theme.Accent, tela.AppsNote.ForeColor);

        liberar.Set();
        await carga;
        Assert.False(tela.RemoveAppsButton.Enabled);
        Assert.Equal(Theme.Muted, tela.AppsNote.ForeColor);

        retorno = Apps;
        await tela.LoadAppsAsync();
        Assert.True(tela.RemoveAppsButton.Enabled);
    }

    [Fact]
    public async Task Acoes_elevadas_aplicam_cores_semanticas_por_TaskOutcome()
    {
        foreach (var (outcome, corEsperada) in new[]
        {
            (TaskOutcome.Ok, Theme.TempOk),
            (TaskOutcome.Cancelled, Theme.TempWarm),
            (TaskOutcome.Failed, Theme.TempHot),
        })
        {
            using var raiz = new Raiz();
            CleanupSchedule? salva = null;
            using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
                elevated: _ => Task.FromResult(new TaskReport(outcome, "resultado")),
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true,
                getSchedule: () => salva, setSchedule: s => salva = s, readLog: () => null);

            await tela.CleanAsync();
            Assert.Equal(corEsperada, tela.CleanStatus.ForeColor);

            tela.ScheduleKind.SelectedIndex = 1;
            await tela.ApplyScheduleAsync();
            Assert.Equal(corEsperada, tela.ScheduleStatus.ForeColor);

            tela.Trim.Checked = true;
            await tela.ApplyTweaksAsync();
            Assert.Equal(corEsperada, tela.TweaksStatus.ForeColor);

            Assert.True(Tweaks.ApplyMachine(raiz.Key));
            var machine = Tweaks.All.First(t => t.Machine);
            tela.TweakBoxes[machine].Checked = true;
            await tela.UndoAsync();
            Assert.Equal(corEsperada, tela.TweaksStatus.ForeColor);
        }
    }

    [Fact]
    public async Task RemoveApps_mostra_progresso_por_app_e_colore_resumo_final()
    {
        BloatApp[] tres = [new("A", "App A", "A_1"), new("B", "App B", "B_1"), new("C", "App C", "C_1")];

        // Sucesso total: progresso 1..3 em Theme.Accent e resumo final em Theme.TempOk
        {
            using var raiz = new Raiz();
            List<(string Text, Color Color)> passos = [];
            ToolsPage? telaRef = null;
            using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
                elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
                listApps: () => tres,
                removeApp: _ =>
                {
                    passos.Add((telaRef!.AppsStatus.Text, telaRef.AppsStatus.ForeColor));
                    return Task.CompletedTask;
                },
                defenderStatus: () => "", confirm: _ => true);
            telaRef = tela;
            tela.ShowApps(tres);
            foreach (var (_, box) in tela.AppBoxes) box.Checked = true;

            await tela.RemoveAppsAsync();

            Assert.Equal([
                ("Removendo 1 de 3: App A...", Theme.Accent),
                ("Removendo 2 de 3: App B...", Theme.Accent),
                ("Removendo 3 de 3: App C...", Theme.Accent),
            ], passos);
            Assert.Equal(Theme.TempOk, tela.AppsStatus.ForeColor);
            Assert.False(tela.RemoveAppsButton.Enabled); // todos removidos
        }

        // Sucesso parcial: resumo em Theme.TempWarm e sem ex.Message cru
        {
            using var raiz = new Raiz();
            using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
                elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
                listApps: () => tres,
                removeApp: fullName => fullName == "B_1"
                    ? Task.FromException(new InvalidOperationException("HRESULT 0x80073CFA"))
                    : Task.CompletedTask,
                defenderStatus: () => "", confirm: _ => true);
            tela.ShowApps(tres);
            foreach (var (_, box) in tela.AppBoxes) box.Checked = true;

            await tela.RemoveAppsAsync();

            Assert.Equal(Theme.TempWarm, tela.AppsStatus.ForeColor);
            Assert.Contains("Removido: App A.", tela.AppsStatus.Text);
            Assert.Contains("App B", tela.AppsStatus.Text);
            Assert.DoesNotContain("0x80073CFA", tela.AppsStatus.Text);
            Assert.True(tela.RemoveAppsButton.Enabled); // ainda resta App B
        }

        // Falha total: resumo em Theme.TempHot e sem ex.Message cru
        {
            using var raiz = new Raiz();
            using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
                elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
                listApps: () => Apps,
                removeApp: _ => Task.FromException(new InvalidOperationException("deployment blocked")),
                defenderStatus: () => "", confirm: _ => true);
            tela.ShowApps(Apps);
            tela.AppBoxes[0].Box.Checked = true;

            await tela.RemoveAppsAsync();

            Assert.Equal(Theme.TempHot, tela.AppsStatus.ForeColor);
            Assert.DoesNotContain("deployment blocked", tela.AppsStatus.Text);
        }
    }

    [Fact]
    public async Task Desfazer_com_apenas_ajustes_nao_aplicados_marcados_avisa_sem_confirmar_nem_desfazer()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);

        var hkcu = Tweaks.All.Where(t => !t.Machine).Take(2).ToArray();
        tela.TweakBoxes[hkcu[0]].Checked = true;
        await tela.ApplyTweaksAsync();

        // Marca apenas um ajuste ainda NÃO aplicado e clica em Desfazer
        tela.TweakBoxes[hkcu[1]].Checked = true;
        await tela.UndoAsync();

        Assert.Empty(perguntas);
        Assert.Equal(hkcu[0].Value, raiz.Valor(hkcu[0]));
        Assert.Equal(Theme.TempWarm, tela.TweaksStatus.ForeColor);
        Assert.Contains("Nenhum dos ajustes marcados", tela.TweaksStatus.Text);

        // Desmarcando tudo, preserva o fluxo de confirmação para desfazer todos os aplicados
        tela.TweakBoxes[hkcu[1]].Checked = false;
        await tela.UndoAsync();

        Assert.Single(perguntas);
        Assert.Null(raiz.Valor(hkcu[0]));
        Assert.Equal(Theme.TempOk, tela.TweaksStatus.ForeColor);
    }

    [Fact]
    public async Task LoadInitialData_apos_descarte_termina_sem_lancar()
    {
        using var raiz = new Raiz();
        var iniciar = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var liberar = new ManualResetEventSlim();
        var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => { iniciar.TrySetResult(); liberar.Wait(); return Apps; },
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => { liberar.Wait(); return "Defender ativo."; },
            confirm: _ => true);

        var carga = tela.LoadInitialDataAsync();
        await iniciar.Task;
        tela.Dispose();
        liberar.Set();
        await carga;
    }

    [Fact]
    public void RunMachine_propaga_falha_de_ApplyMachine_ou_Trim()
    {
        bool trimChamado = false;
        var falhaEntrega = Tweaks.RunMachine(delivery: true, trim: false,
            applyMachine: () => false,
            runTrim: () => { trimChamado = true; return (true, "TRIM: C: ok."); });
        Assert.Equal(TaskOutcome.Failed, falhaEntrega.Outcome);
        Assert.Equal("Não consegui desligar o Delivery Optimization.", falhaEntrega.Message);
        Assert.False(trimChamado);

        bool entregaChamada = false;
        var falhaTrim = Tweaks.RunMachine(delivery: false, trim: true,
            applyMachine: () => { entregaChamada = true; return true; },
            runTrim: () => (false, "TRIM falhou: acesso negado"));
        Assert.Equal(TaskOutcome.Failed, falhaTrim.Outcome);
        Assert.Equal("TRIM falhou: acesso negado", falhaTrim.Message);
        Assert.False(entregaChamada);

        var entregaOkTrimFalhou = Tweaks.RunMachine(delivery: true, trim: true,
            applyMachine: () => true,
            runTrim: () => (false, "TRIM falhou: erro WMI"));
        Assert.Equal(TaskOutcome.Failed, entregaOkTrimFalhou.Outcome);
        Assert.Equal("Delivery Optimization desligado. TRIM falhou: erro WMI", entregaOkTrimFalhou.Message);

        var entregaFalhouTrimOk = Tweaks.RunMachine(delivery: true, trim: true,
            applyMachine: () => false,
            runTrim: () => (true, "TRIM: C: ok."));
        Assert.Equal(TaskOutcome.Failed, entregaFalhouTrimOk.Outcome);
        Assert.Equal("Não consegui desligar o Delivery Optimization. TRIM: C: ok.", entregaFalhouTrimOk.Message);

        var ambosOk = Tweaks.RunMachine(delivery: true, trim: true,
            applyMachine: () => true,
            runTrim: () => (true, "TRIM: C: ok."));
        Assert.Equal(TaskOutcome.Ok, ambosOk.Outcome);
        Assert.Equal("Delivery Optimization desligado. TRIM: C: ok.", ambosOk.Message);
    }

    [Fact]
    public async Task ApplyTweaks_mantem_caixas_de_maquina_marcadas_quando_tarefa_elevada_falha()
    {
        using var raiz = new Raiz();
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Failed, "Delivery Optimization desligado. TRIM falhou: erro WMI")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);

        var machine = Tweaks.All.First(t => t.Machine);
        tela.TweakBoxes[machine].Checked = true;
        tela.Trim.Checked = true;

        await tela.ApplyTweaksAsync();

        Assert.True(tela.TweakBoxes[machine].Checked);
        Assert.True(tela.Trim.Checked);
        Assert.Contains("TRIM falhou", tela.TweaksStatus.Text);
    }

    [Fact]
    public async Task Handlers_assincronos_nao_quebram_apos_Dispose_e_agendamento_persiste_em_Ok()
    {
        using var raiz = new Raiz();

        // CleanAsync após Dispose
        {
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            var task = tela.CleanAsync();
            tela.Dispose();
            tcs.SetResult(new(TaskOutcome.Ok, "ok"));
            await task;
        }

        // ApplyScheduleAsync após Dispose: ainda chama _setSchedule(chosen) em Ok
        {
            var tcs = new TaskCompletionSource<TaskReport>();
            CleanupSchedule? salva = null;
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true,
                getSchedule: () => salva, setSchedule: s => salva = s, readLog: () => null);
            tela.ScheduleKind.SelectedIndex = 1;
            tela.ScheduleDay.SelectedIndex = 2;
            tela.ScheduleHour.Value = 10;
            tela.ScheduleMinute.Value = 15;
            var task = tela.ApplyScheduleAsync();
            tela.Dispose();
            tcs.SetResult(new(TaskOutcome.Ok, "Agendado"));
            await task;
            Assert.Equal(new CleanupSchedule(ScheduleFrequency.Weekly, 2, 10, 15), salva);
        }

        // ApplyTweaksAsync após Dispose
        {
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            tela.Trim.Checked = true;
            var task = tela.ApplyTweaksAsync();
            tela.Dispose();
            tcs.SetResult(new(TaskOutcome.Ok, "ok"));
            await task;
        }

        // UndoAsync após Dispose
        {
            Assert.True(Tweaks.ApplyMachine(raiz.Key));
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            var machine = Tweaks.All.First(t => t.Machine);
            tela.TweakBoxes[machine].Checked = true;
            var task = tela.UndoAsync();
            tela.Dispose();
            tcs.SetResult(new(TaskOutcome.Ok, "ok"));
            await task;
        }

        // RemoveAppsAsync após Dispose (sucesso e erro)
        foreach (bool falhar in new[] { false, true })
        {
            var tcs = new TaskCompletionSource();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key,
                elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
                listApps: () => [], removeApp: _ => tcs.Task, defenderStatus: () => "", confirm: _ => true);
            tela.ShowApps(Apps);
            tela.AppBoxes[0].Box.Checked = true;
            tela.AppBoxes[1].Box.Checked = true;
            var task = tela.RemoveAppsAsync();
            tela.Dispose();
            if (falhar) tcs.SetException(new InvalidOperationException("em uso"));
            else tcs.SetResult();
            await task;
        }
    }

    [Fact]
    public void SubHeaders_reutilizam_a_mesma_instancia_de_Font()
    {
        using var raiz = new Raiz();
        using var tela1 = Tela(raiz, [], [], confirma: true);
        using var tela2 = Tela(raiz, [], [], confirma: true);

        static Label[] SubHeaders(ToolsPage p)
        {
            string[] titles = [Tweaks.Privacy, Tweaks.Performance, "Disco"];
            var list = p.Controls.OfType<FlowLayoutPanel>().First(c => c != p.BottomBar);
            return list.Controls.OfType<Label>().Where(l => titles.Contains(l.Text)).ToArray();
        }

        var subs1 = SubHeaders(tela1);
        var subs2 = SubHeaders(tela2);
        Assert.Equal(3, subs1.Length);
        Assert.Equal(3, subs2.Length);
        var shared = subs1[0].Font;
        Assert.All(subs1, l => Assert.Same(shared, l.Font));
        var shared2 = subs2[0].Font;
        Assert.All(subs2, l => Assert.Same(shared2, l.Font));
    }
}

public class ScheduledCleanupTests
{
    private sealed class FakeBackend : ISchedulerBackend
    {
        public List<TaskDef> Registered = [];
        public bool Exists = true;
        public bool Delete(string folder, string name) { var e = Exists; Exists = false; return e; }
        public void Register(TaskDef def) => Registered.Add(def);
    }

    [Fact]
    public void Horario_vai_e_volta_pela_gramatica_fechada()
    {
        foreach (var s in new[] { CleanupSchedule.Default, new(ScheduleFrequency.Monthly, 28, 0, 5), new(ScheduleFrequency.Weekly, 6, 23, 59) })
        {
            Assert.True(CleanupSchedule.TryParse(s.Format(), out var lido));
            Assert.Equal(s, lido);
        }
        Assert.Equal("semanal:0:12:00", CleanupSchedule.Default.Format());
    }

    [Theory]
    [InlineData("")]
    [InlineData("diario:0:12:00")]
    [InlineData("semanal:7:12:00")]   // dia da semana 0–6
    [InlineData("mensal:0:12:00")]    // dia do mês 1–28
    [InlineData("mensal:29:12:00")]
    [InlineData("semanal:0:24:00")]
    [InlineData("semanal:0:12:60")]
    [InlineData("semanal:0:12:00 ")]
    [InlineData("semanal:-1:12:00")]
    [InlineData("semanal:0:12:00:00")]
    [InlineData("semanal:0:12;calc")]
    public void Horario_invalido_e_recusado(string texto) => Assert.False(CleanupSchedule.TryParse(texto, out _));

    [Fact]
    public void Tarefa_elevada_com_horario_so_vale_se_o_horario_for_valido()
    {
        Assert.NotNull(ElevatedTask.Resolve("limpeza-agendar:semanal:0:12:00"));
        Assert.Null(ElevatedTask.Resolve("limpeza-agendar:semanal:0:99:00"));
        Assert.Null(ElevatedTask.Resolve("limpeza-agendar:"));
        Assert.Null(ElevatedTask.Resolve("limpeza-agendar"));
        Assert.NotNull(ElevatedTask.Resolve("limpeza-desagendar"));
        var report = @"C:\Temp\r.json";
        Assert.NotNull(ElevatedTask.Parse(["--tarefa", "limpeza-agendar:mensal:1:08:30", "--relatorio", report]));
        Assert.Null(ElevatedTask.Parse(["--tarefa", "limpeza-agendar:mensal:1:08:30;x", "--relatorio", report]));
    }

    [Fact]
    public void Definicao_tem_gatilho_acao_privilegio_e_condicoes()
    {
        var d = ScheduledCleanup.Definition(CleanupSchedule.Default, @"C:\Program Files\ThermoBook\ThermoBook.exe", @"PC\ana");
        Assert.Equal(@"\ThermoBook", d.Folder);
        Assert.Equal("Limpeza", d.Name);
        Assert.Equal("--limpeza-agendada", d.Arguments);
        Assert.Equal(@"C:\Program Files\ThermoBook\ThermoBook.exe", d.Exe);
        Assert.Equal(@"PC\ana", d.UserId);
        Assert.True(d.Highest);
        Assert.True(d.OnlyOnAc);
        Assert.True(d.StartWhenAvailable);
        Assert.Equal("PT1H", d.TimeLimit);
        Assert.Equal(CleanupSchedule.Default, d.Schedule);
    }

    [Fact]
    public void Agendar_copia_o_app_e_registra_a_tarefa_apontando_para_a_copia()
    {
        var backend = new FakeBackend();
        var r = ScheduledCleanup.Schedule(new(ScheduleFrequency.Monthly, 1, 8, 30), backend, () => @"C:\PF\ThermoBook.exe", @"PC\ana");
        Assert.Equal(TaskOutcome.Ok, r.Outcome);
        Assert.Contains("todo dia 1 do mês às 8:30", r.Message);
        Assert.Equal(@"C:\PF\ThermoBook.exe", Assert.Single(backend.Registered).Exe);
    }

    [Fact]
    public void Falha_ao_copiar_nao_registra_tarefa()
    {
        var backend = new FakeBackend();
        Assert.ThrowsAny<IOException>(() => ScheduledCleanup.Schedule(CleanupSchedule.Default, backend, () => throw new IOException("em uso"), "u"));
        Assert.Empty(backend.Registered);
    }

    [Fact]
    public void Desagendar_remove_a_tarefa_e_a_copia_e_aceita_nao_existir()
    {
        var backend = new FakeBackend();
        int copias = 0;
        Assert.Equal("Limpeza agendada desligada.", ScheduledCleanup.Unschedule(backend, () => copias++).Message);
        var de_novo = ScheduledCleanup.Unschedule(backend, () => copias++);
        Assert.Equal(TaskOutcome.Ok, de_novo.Outcome);
        Assert.Equal("Não havia limpeza agendada.", de_novo.Message);
        Assert.Equal(2, copias);
    }

    [Fact]
    public void Copia_em_uso_nao_impede_desagendar()
    {
        var r = ScheduledCleanup.Unschedule(new FakeBackend(), () => throw new IOException("em uso"));
        Assert.Equal(TaskOutcome.Ok, r.Outcome);
        Assert.Contains("em uso", r.Message);
    }

    private static string TempLog() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void Limpeza_agendada_grava_o_resultado_e_o_codigo_de_saida()
    {
        var path = TempLog();
        var quando = new DateTime(2026, 11, 22, 12, 0, 5);
        Assert.Equal(0, ScheduledCleanup.RunScheduled(path, () => new(TaskOutcome.Ok, "1,2 GB liberados"), quando));
        Assert.Equal(new CleanupLog(quando, TaskOutcome.Ok, "1,2 GB liberados"), ScheduledCleanup.ReadLog(path));

        Assert.Equal(1, ScheduledCleanup.RunScheduled(path, () => throw new InvalidOperationException("quebrou"), quando));
        var log = ScheduledCleanup.ReadLog(path)!;
        Assert.Equal((TaskOutcome.Failed, "quebrou"), (log.Outcome, log.Message));
    }

    [Fact]
    public void Log_ausente_ou_corrompido_e_nulo()
    {
        var path = TempLog();
        Assert.Null(ScheduledCleanup.ReadLog(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ nao e json");
        Assert.Null(ScheduledCleanup.ReadLog(path));
    }

    [Fact]
    public void WriteLog_substitui_limpeza_json_sem_deixar_temporarios()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "limpeza.json");
        try
        {
            var t1 = new DateTime(2026, 11, 22, 12, 0, 5);
            var t2 = new DateTime(2026, 11, 29, 12, 0, 10);
            ScheduledCleanup.WriteLog(path, new(t1, TaskOutcome.Ok, "500 MB liberados"));
            ScheduledCleanup.WriteLog(path, new(t2, TaskOutcome.Ok, "1,2 GB liberados"));

            Assert.Equal(new CleanupLog(t2, TaskOutcome.Ok, "1,2 GB liberados"), ScheduledCleanup.ReadLog(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.Equal([path], Directory.GetFiles(dir));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Limpeza_agendada_nao_esvazia_a_Lixeira()
    {
        // A tarefa agendada chama Cleanup.Run(emptyRecycleBin: false) (RunScheduled()); a Lixeira não tem volta (D6).
        var fonte = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ThermoBook", "Services", "CleanupSchedule.cs"));
        Assert.Contains("Cleanup.Run(emptyRecycleBin: false)", fonte);
        Assert.DoesNotContain("emptyRecycleBin: true", fonte);
    }

    // Verificação única contra o Agendador de verdade, sem administrador (tarefa não elevada, pasta de teste, removida no fim).
    [Fact]
    public void Agendador_real_registra_e_remove_uma_tarefa_sem_privilegio()
    {
        var backend = new ComScheduler();
        string pasta = @"\ThermoBookTeste" + Guid.NewGuid().ToString("N")[..6];
        var def = ScheduledCleanup.Definition(new(ScheduleFrequency.Weekly, 3, 9, 15), @"C:\Windows\System32\cmd.exe",
            System.Security.Principal.WindowsIdentity.GetCurrent().Name) with { Folder = pasta, Highest = false };
        try
        {
            backend.Register(def);
            backend.Register(def); // criar ou atualizar: repetir não falha
            Type t = Type.GetTypeFromProgID("Schedule.Service")!;
            dynamic svc = Activator.CreateInstance(t)!;
            svc.Connect();
            dynamic tarefa = svc.GetFolder(pasta).GetTask("Limpeza");
            Assert.Equal(1, (int)tarefa.Definition.Triggers.Count);
            Assert.Equal(8, (int)tarefa.Definition.Triggers[1].DaysOfWeek); // quarta (3) = bit 1<<3
            Assert.Equal("--limpeza-agendada", (string)tarefa.Definition.Actions[1].Arguments);
            Assert.True((bool)tarefa.Definition.Settings.DisallowStartIfOnBatteries);
        }
        finally
        {
            Assert.True(backend.Delete(pasta, "Limpeza") || true);
        }
        Assert.False(backend.Delete(pasta, "Limpeza")); // já não existe
    }
}

public class UpdateServiceTests
{
    private const string Dl = "https://github.com/playertwo1/thermobook/releases/download/";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF";

    private static string Rel(string tag, bool pre = false, bool draft = false, string? asset = "default", string digest = "sha256:" + Hash)
    {
        string name = asset == "default" ? $"ThermoBook-Setup-{tag.TrimStart('v')}.exe" : asset ?? "";
        string assets = asset is null ? "[]" :
            $$"""[{ "name": "{{name}}", "browser_download_url": "{{Dl}}{{tag}}/{{name}}", "size": 141000000, "digest": "{{digest}}" }]""";
        return $$"""{ "tag_name": "{{tag}}", "prerelease": {{pre.ToString().ToLower()}}, "draft": {{draft.ToString().ToLower()}}, "html_url": "https://github.com/playertwo1/thermobook/releases/tag/{{tag}}", "assets": {{assets}} }""";
    }

    private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";

    private static AppVersion V(string s) => AppVersion.Parse(s)!;

    [Theory]
    [InlineData("0.2.0-beta.1", "0.2.0")]
    [InlineData("0.2.0", "0.2.1")]
    [InlineData("0.2.1", "0.3.0")]
    [InlineData("0.9.0", "0.10.0")]       // numérico, não por texto
    [InlineData("0.3.0", "1.0.0")]
    [InlineData("0.2.0-beta.1", "0.2.0-beta.2")]
    [InlineData("0.2.0-beta.2", "0.2.0-beta.10")]
    [InlineData("0.2.0-alpha", "0.2.0-beta")]
    [InlineData("0.2.0-1", "0.2.0-alpha")] // número < texto (SemVer)
    [InlineData("0.2.0-beta", "0.2.0-beta.1")]
    public void Ordem_das_versoes(string menor, string maior)
    {
        Assert.True(V(menor) < V(maior));
        Assert.True(V(maior) > V(menor));
    }

    [Fact]
    public void Versao_aceita_v_e_o_commit_do_dotnet_e_recusa_lixo()
    {
        Assert.Equal(V("0.1.0"), V("v0.1.0"));
        Assert.Equal(V("0.1.0"), V("0.1.0+dd4974863a6043177b7a4c55f5dc3a2451e0b771"));
        Assert.Equal("0.2.0-beta.1", V("v0.2.0-beta.1").ToString());
        foreach (var ruim in new[] { "", "abc", "1.2", "1.2.3.4", "v", "latest", "1.2.x" }) Assert.Null(AppVersion.Parse(ruim));
        Assert.Null(AppVersion.Parse(null));
    }

    [Fact]
    public void Acha_a_mais_nova_com_instalador_e_o_digest_em_minusculo()
    {
        var info = UpdateService.Pick(List(Rel("v0.2.1"), Rel("v0.3.0"), Rel("v0.2.0")), V("0.2.0"), includeBeta: false)!;
        Assert.Equal("v0.3.0", info.Tag);
        Assert.Equal(V("0.3.0"), info.Version);
        Assert.Equal("ThermoBook-Setup-0.3.0.exe", info.FileName);
        Assert.Equal(Dl + "v0.3.0/ThermoBook-Setup-0.3.0.exe", info.DownloadUrl);
        Assert.Equal(141000000, info.Size);
        Assert.Equal(Hash.ToLowerInvariant(), info.Sha256);
        Assert.EndsWith("/tag/v0.3.0", info.PageUrl);
    }

    [Fact]
    public void Sem_versao_mais_nova_nao_ha_atualizacao()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.2.0"), Rel("v0.1.0")), V("0.2.0"), false)); // igual não conta
        Assert.Null(UpdateService.Pick("[]", V("0.2.0"), false));
    }

    [Fact]
    public void Pre_lancamento_so_com_a_opcao_ligada()
    {
        string json = List(Rel("v0.3.0-beta.1", pre: true), Rel("v0.2.0"));
        Assert.Null(UpdateService.Pick(json, V("0.2.0"), includeBeta: false));
        Assert.Equal("v0.3.0-beta.1", UpdateService.Pick(json, V("0.2.0"), includeBeta: true)!.Tag);
    }

    [Fact]
    public void Beta_nao_oferece_a_beta_anterior_e_a_final_vence_a_beta_da_mesma_versao()
    {
        Assert.Equal("v0.2.0", UpdateService.Pick(List(Rel("v0.2.0"), Rel("v0.2.0-beta.2", pre: true)), V("0.2.0-beta.1"), true)!.Tag);
        Assert.Null(UpdateService.Pick(List(Rel("v0.2.0-beta.1", pre: true)), V("0.2.0-beta.1"), true));
    }

    [Fact]
    public void Tag_com_hifen_sem_flag_de_pre_lancamento_tambem_conta_como_beta()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0-rc.1", pre: false)), V("0.2.0"), includeBeta: false));
    }

    [Fact]
    public void Rascunho_e_release_sem_instalador_ou_com_instalador_estranho_sao_ignorados()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", draft: true)), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: null)), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: "ThermoBook-source.zip")), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: "evil.exe")), V("0.2.0"), true));
        // a mais nova não tem instalador: oferece a anterior que tem
        Assert.Equal("v0.2.5", UpdateService.Pick(List(Rel("v0.3.0", asset: null), Rel("v0.2.5")), V("0.2.0"), false)!.Tag);
    }

    [Theory]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]  // sem HTTPS
    [InlineData("https://evil.example/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://github.com/outro/repo/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://github.com/playertwo1/thermobook-evil/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    public void Download_so_do_proprio_repositorio_por_https(string url)
    {
        string json = $$"""[{ "tag_name": "v0.3.0", "prerelease": false, "draft": false, "html_url": "x", "assets": [{ "name": "ThermoBook-Setup-0.3.0.exe", "browser_download_url": "{{url}}", "size": 1 }] }]""";
        Assert.Null(UpdateService.Pick(json, V("0.2.0"), true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("md5:abc")]
    [InlineData("sha256:curto")]
    [InlineData("sha256:zzzz456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF")]
    public void Digest_ausente_ou_invalido_vira_null_mas_a_release_continua(string digest)
    {
        var info = UpdateService.Pick(List(Rel("v0.3.0", digest: digest)), V("0.2.0"), false)!;
        Assert.Null(info.Sha256);
    }

    [Theory]
    [InlineData("{ \"message\": \"Not Found\" }")] // objeto no lugar de lista
    [InlineData("[1, \"x\", null, {}]")]
    [InlineData("[{ \"tag_name\": 5 }]")]
    [InlineData("[{ \"tag_name\": \"v9.0.0\", \"assets\": \"x\" }]")]
    public void Resposta_estranha_nao_lanca_e_nao_oferece_nada(string json) => Assert.Null(UpdateService.Pick(json, V("0.2.0"), true));

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    [Fact]
    public async Task Consulta_a_API_com_user_agent_generico_e_devolve_a_atualizacao()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(List(Rel("v0.3.0"))) });
        var result = await UpdateService.CheckAsync("0.2.0+abc123", false, fake);
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.Equal("v0.3.0", result.Info!.Tag);
        Assert.Null(result.Error);
        var req = Assert.Single(fake.Requests);
        Assert.Equal(UpdateService.ReleasesUrl, req.RequestUri!.ToString());
        Assert.Equal("ThermoBook/1", req.Headers.UserAgent.ToString()); // nada do usuário, da máquina ou da versão instalada
        Assert.Null(req.Headers.Authorization);
    }

    [Fact]
    public async Task Sem_versao_nova_na_API_devolve_UpToDate()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(List(Rel("v0.2.0"))) });
        var result = await UpdateService.CheckAsync("0.2.0", false, fake);
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.Info);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "Limite de consultas")]  // limite de consultas (403)
    [InlineData(System.Net.HttpStatusCode.NotFound, "404")]
    [InlineData(System.Net.HttpStatusCode.InternalServerError, "500")]
    public async Task Erro_da_API_devolve_Failed_com_motivo_em_PT_BR(System.Net.HttpStatusCode status, string esperado)
    {
        var result = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => new(status)));
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(result.Info);
        Assert.Contains(esperado, result.Error);
    }

    [Fact]
    public async Task Sem_rede_timeout_ou_json_quebrado_devolvem_Failed_em_PT_BR()
    {
        var semRede = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => throw new HttpRequestException("sem rede")));
        Assert.Equal(UpdateCheckStatus.Failed, semRede.Status);
        Assert.Contains("conexão", semRede.Error!, StringComparison.OrdinalIgnoreCase);

        var timeout = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => throw new TaskCanceledException("timeout")));
        Assert.Equal(UpdateCheckStatus.Failed, timeout.Status);
        Assert.Contains("Tempo esgotado", timeout.Error!, StringComparison.OrdinalIgnoreCase);

        var jsonRuim = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent("{ nao e json") }));
        Assert.Equal(UpdateCheckStatus.Failed, jsonRuim.Status);
        Assert.Contains("inválida", jsonRuim.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Versao_atual_ilegivel_nem_chama_a_rede()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK));
        var result = await UpdateService.CheckAsync("dev", true, fake);
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public void Verifica_ao_abrir_e_depois_uma_vez_por_dia()
    {
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.True(UpdateService.Due(null, agora));
        Assert.False(UpdateService.Due(agora.AddHours(-23), agora));
        Assert.True(UpdateService.Due(agora.AddHours(-24), agora));
        Assert.True(UpdateService.Due(agora.AddHours(2), agora)); // relógio voltou: não fica sem verificar
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource RequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task CheckAsync_cancelado_aborta_prontamente_sem_aplicar_resultado_na_UI()
    {
        using var cts = new CancellationTokenSource();
        var handler = new BlockingHandler();
        bool uiUpdated = false;

        async Task RunCheck()
        {
            var result = await UpdateService.CheckAsync("0.2.0", includeBeta: false, handler: handler, cancel: cts.Token);
            if (!cts.IsCancellationRequested)
                uiUpdated = result.Status == UpdateCheckStatus.Available;
        }

        var checkTask = RunCheck();

        await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checkTask.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.False(uiUpdated);
    }

    [Theory]
    [InlineData("https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", true)]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("HTTPS://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("https://github.com/playertwo1/thermobook-evil/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("https://evil.example/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("", false)]
    public void IsTrustedDownloadUrl_valida_prefixo_ordinal_do_repositorio(string url, bool esperado)
    {
        Assert.Equal(esperado, UpdateService.IsTrustedDownloadUrl(url));
    }

    private sealed class TrackedHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void ResolveHttpClient_reaproveita_compartilhado_ou_cria_cliente_proprio_sem_descartar_handler()
    {
        var (sharedClient, sharedOwned) = UpdateService.ResolveHttpClient(UpdateService.SharedHttp, handler: null);
        Assert.Same(UpdateService.SharedHttp, sharedClient);
        Assert.Null(sharedOwned);

        using var handler = new TrackedHandler();
        var (clientWithAccept, ownedWithAccept) = UpdateService.ResolveHttpClient(UpdateService.SharedHttp, handler);
        Assert.Same(clientWithAccept, ownedWithAccept);
        Assert.NotSame(UpdateService.SharedHttp, clientWithAccept);
        Assert.Equal(TimeSpan.FromSeconds(10), clientWithAccept.Timeout);
        Assert.Contains(clientWithAccept.DefaultRequestHeaders.UserAgent, ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Contains(clientWithAccept.DefaultRequestHeaders.Accept, a => a.MediaType == "application/vnd.github+json");
        ownedWithAccept!.Dispose();
        Assert.False(handler.Disposed);

        var (clientNoAccept, ownedNoAccept) = UpdateService.ResolveHttpClient(UpdateInstaller.SharedHttp, handler);
        Assert.Same(clientNoAccept, ownedNoAccept);
        Assert.NotSame(UpdateInstaller.SharedHttp, clientNoAccept);
        Assert.Equal(TimeSpan.FromMinutes(10), clientNoAccept.Timeout);
        Assert.Contains(clientNoAccept.DefaultRequestHeaders.UserAgent, ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Empty(clientNoAccept.DefaultRequestHeaders.Accept);
        ownedNoAccept!.Dispose();
        Assert.False(handler.Disposed);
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

public class UpdateInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "upd-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly byte[] Bytes = System.Text.Encoding.ASCII.GetBytes(new string('x', 200_000) + "instalador");
    private static readonly string Sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Bytes));
    private const string Url = "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe";

    private static UpdateInfo Info(string? sha = "ok", long? size = null, string url = Url, string file = "ThermoBook-Setup-0.3.0.exe") =>
        new(AppVersion.Parse("0.3.0")!, "v0.3.0", url, file, size ?? Bytes.Length, sha == "ok" ? Sha : sha, "https://github.com/playertwo1/thermobook/releases/tag/v0.3.0");

    private sealed class Fake(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(reply());
        }
    }

    private static Fake Serve(byte[]? body = null, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) =>
        new(() => new(status) { Content = new ByteArrayContent(body ?? Bytes) });

    [Fact]
    public async Task Baixa_confere_o_hash_e_guarda_o_instalador()
    {
        var progresso = new List<int>();
        var r = await UpdateInstaller.DownloadAsync(Info(), _dir, new Progress<int>(progresso.Add), Serve());
        Assert.Null(r.Error);
        Assert.Equal(Path.Combine(_dir, "ThermoBook-Setup-0.3.0.exe"), r.Path);
        Assert.Equal(Bytes, File.ReadAllBytes(r.Path!));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task Hash_diferente_apaga_tudo_e_nao_entrega_caminho()
    {
        var r = await UpdateInstaller.DownloadAsync(Info(sha: new string('0', 64)), _dir, null, Serve());
        Assert.Null(r.Path);
        Assert.Contains("SHA-256", r.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Sem_hash_na_Release_nem_baixa()
    {
        var fake = Serve();
        var r = await UpdateInstaller.DownloadAsync(Info(sha: null), _dir, null, fake);
        Assert.Null(r.Path);
        Assert.Equal(0, fake.Calls);
        Assert.False(Directory.Exists(_dir));
    }

    [Theory]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://evil.example/ThermoBook-Setup-0.3.0.exe")]
    public async Task Endereco_fora_do_repositorio_nao_baixa(string url)
    {
        var fake = Serve();
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(url: url), _dir, null, fake)).Path);
        Assert.Equal(0, fake.Calls);
    }

    [Theory]
    [InlineData(@"..\ThermoBook-Setup-0.3.0.exe")]
    [InlineData(@"sub\ThermoBook-Setup-0.3.0.exe")]
    [InlineData("")]
    public async Task Nome_com_caminho_nao_baixa(string file)
    {
        var fake = Serve();
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(file: file), _dir, null, fake)).Path);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Tamanho_diferente_do_da_Release_e_recusado()
    {
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(size: Bytes.Length + 1), _dir, null, Serve())).Path);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Erro_de_HTTP_ou_de_rede_vira_mensagem_sem_excecao()
    {
        var r = await UpdateInstaller.DownloadAsync(Info(), _dir, null, Serve(status: System.Net.HttpStatusCode.NotFound));
        Assert.Contains("404", r.Error);
        var r2 = await UpdateInstaller.DownloadAsync(Info(), _dir, null, new Fake(() => throw new HttpRequestException("sem rede")));
        Assert.Contains("sem rede", r2.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Instalador_roda_silencioso_sem_UAC_e_fechando_o_app()
    {
        System.Diagnostics.ProcessStartInfo? visto = null;
        Assert.True(UpdateInstaller.Start(@"C:\Temp\x.exe", psi => { visto = psi; return System.Diagnostics.Process.GetCurrentProcess(); }));
        Assert.Equal(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS"], visto!.ArgumentList);
        Assert.NotEqual("runas", visto.Verb);
        Assert.False(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => throw new System.ComponentModel.Win32Exception(2)));
    }

    private sealed class TrackedProcess : System.Diagnostics.Process
    {
        public bool IsDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ChunkedContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);
        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    [Fact]
    public async Task Stream_acima_do_limite_fecha_arquivo_e_nao_deixa_part_orfao()
    {
        byte[] excesso = new byte[4096];
        Array.Fill(excesso, (byte)'a');
        var fake = new Fake(() => new(System.Net.HttpStatusCode.OK) { Content = new ChunkedContent(excesso) });

        var r = await UpdateInstaller.DownloadAsync(Info(size: 0), _dir, null, fake, maxBytes: 1024);

        Assert.Null(r.Path);
        Assert.Contains("maior do que o esperado", r.Error);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Start_descarta_o_handle_do_Process_apos_iniciar()
    {
        var proc = new TrackedProcess();
        Assert.True(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => proc));
        Assert.True(proc.IsDisposed);

        Assert.False(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => null));
    }

    [Fact]
    public void HttpClient_compartilhado_reaproveita_instancia_e_mantem_cabecalhos()
    {
        Assert.Same(UpdateInstaller.SharedHttp, UpdateInstaller.SharedHttp);
        Assert.Equal(TimeSpan.FromMinutes(10), UpdateInstaller.SharedHttp.Timeout);
        Assert.Contains(UpdateInstaller.SharedHttp.DefaultRequestHeaders.UserAgent,
            ua => ua.Product is { Name: "ThermoBook", Version: "1" });

        Assert.Same(UpdateService.SharedHttp, UpdateService.SharedHttp);
        Assert.Equal(TimeSpan.FromSeconds(10), UpdateService.SharedHttp.Timeout);
        Assert.Contains(UpdateService.SharedHttp.DefaultRequestHeaders.UserAgent,
            ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Contains(UpdateService.SharedHttp.DefaultRequestHeaders.Accept,
            a => a.MediaType == "application/vnd.github+json");
    }

    [Fact]
    public void Release_com_nome_de_instalador_com_caminho_e_ignorada()
    {
        string json = """[{ "tag_name": "v0.3.0", "assets": [{ "name": "ThermoBook-Setup-..\\x.exe", "browser_download_url": "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/a.exe", "size": 1 }] }]""";
        Assert.Null(UpdateService.Pick(json, AppVersion.Parse("0.2.0")!, true));
    }

    [Fact]
    public void Configuracoes_de_atualizacao_vem_ligadas_para_avisar_e_beta_desligado()
    {
        var s = new Settings();
        Assert.True(s.CheckUpdates);
        Assert.False(s.UpdateBeta);
        Assert.Null(s.LastUpdateCheck);
        var path = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");
        var store = new SettingsStore(path);
        var quando = new DateTime(2026, 11, 18, 9, 30, 0);
        store.Save(new Settings(CheckUpdates: false, UpdateBeta: true, LastUpdateCheck: quando, NotifiedVersion: "v0.3.0"));
        var lido = store.Load();
        Assert.Equal((false, true, quando, "v0.3.0"), (lido.CheckUpdates, lido.UpdateBeta, lido.LastUpdateCheck, lido.NotifiedVersion));
    }

    [Fact]
    public void Aba_Configuracoes_mostra_a_versao_e_cada_caixa_muda_so_o_seu_campo()
    {
        List<Settings> salvas = [];
        var atual = new Settings();
        SettingsPage? pagina = null;
        int cliquesInstalar = 0, cliquesVerificar = 0;
        pagina = new SettingsPage(
            edit => { atual = edit(atual); salvas.Add(atual); pagina!.Show(atual, false); return null; },
            _ => { },
            installUpdate: () => cliquesInstalar++,
            checkUpdate: () => cliquesVerificar++);
        using (pagina)
        {
            pagina.Show(atual, false); // como o TrayApp: mostra o que está salvo antes de o usuário mexer
            Assert.True(pagina.CheckUpdates.Checked);
            Assert.Equal("Ainda não verificado.", pagina.UpdateStatus.Text);
            Assert.True(pagina.CheckNow.Enabled);
            Assert.False(pagina.UpdateNow.Visible);
            Assert.False(pagina.UpdateProgress.Visible);

            pagina.CheckNow.PerformClick();
            Assert.Equal(1, cliquesVerificar);

            var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", Url, "ThermoBook-Setup-0.3.0.exe", 1, Sha, "x");
            pagina.ShowUpdate(UpdateUiState.Available(info));
            Assert.Equal("Versão 0.3.0 disponível.", pagina.UpdateStatus.Text);
            Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
            Assert.True(pagina.UpdateNow.Visible);
            Assert.True(pagina.UpdateNow.Enabled);
            pagina.UpdateNow.PerformClick();
            Assert.Equal(1, cliquesInstalar);

            pagina.CheckUpdates.Checked = false;
            pagina.UpdateBeta.Checked = true;
            Assert.Equal(new Settings(CheckUpdates: false, UpdateBeta: true), salvas[^1]);
        }
    }

    [Fact]
    public void SettingsPage_ShowUpdate_renderiza_todos_os_estados_inline()
    {
        using var pagina = new SettingsPage(_ => null, _ => { });
        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", Url, "ThermoBook-Setup-0.3.0.exe", 1024, Sha, "x");

        pagina.ShowUpdate(UpdateUiState.Disabled());
        Assert.Equal("Verificação automática desativada.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateProgress.Visible);

        pagina.ShowUpdate(UpdateUiState.Idle());
        Assert.Equal("Ainda não verificado.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);

        pagina.ShowUpdate(UpdateUiState.Checking());
        Assert.Equal("Verificando atualizações...", pagina.UpdateStatus.Text);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateProgress.Visible);

        var quando = DateTime.Today.AddHours(14).AddMinutes(30);
        pagina.ShowUpdate(UpdateUiState.UpToDate(quando, "0.2.0+abc123"));
        Assert.Contains("0.2.0", pagina.UpdateStatus.Text);
        Assert.Contains("14:30", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet."));
        Assert.Equal("Sem conexão com a internet.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet.", info));
        Assert.Equal("Sem conexão com a internet.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet.", info), installing: true);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.False(pagina.CheckNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.Downloading(info, 64));
        Assert.Equal("Versão 0.3.0 disponível · Baixando atualização... 64%", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(64, pagina.UpdateProgress.Percent);
        Assert.Equal("64%", pagina.UpdateProgress.AccessibilityObject.Value);
        Assert.Equal(3, pagina.UpdateProgress.Height);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.Equal("Baixando 64%...", pagina.UpdateNow.Text);

        pagina.ShowUpdate(UpdateUiState.InstallFailed(info, "SHA-256 inválido."));
        Assert.Equal("SHA-256 inválido.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.False(pagina.UpdateProgress.Visible);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);
    }

    [Fact]
    public void UpdateProgressBar_expoe_porcentagem_e_notifica_acessibilidade()
    {
        using var bar = new SettingsPage.UpdateProgressBar
        {
            Width = 420,
            Height = 3,
            AccessibleName = "Progresso do download da atualização",
        };
        _ = bar.Handle;

        Assert.Equal(AccessibleRole.ProgressBar, bar.AccessibilityObject.Role);
        Assert.Equal("Progresso do download da atualização", bar.AccessibilityObject.Name);
        Assert.Equal("0%", bar.AccessibilityObject.Value);

        bar.Percent = 42;
        Assert.Equal(42, bar.Percent);
        Assert.Equal("42%", bar.AccessibilityObject.Value);

        bar.Percent = 150;
        Assert.Equal(100, bar.Percent);
        Assert.Equal("100%", bar.AccessibilityObject.Value);

        bar.Percent = -10;
        Assert.Equal(0, bar.Percent);
        Assert.Equal("0%", bar.AccessibilityObject.Value);
    }

    private sealed class CancellableDownloadHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task DownloadAsync_cancelado_aborta_limpa_parcial_e_nao_inicia_instalador()
    {
        using var cts = new CancellationTokenSource();
        var handler = new CancellableDownloadHandler();
        bool installerStarted = false;
        bool uiTouchedAfterCancel = false;

        async Task<DownloadResult> RunDownload()
        {
            var r = await UpdateInstaller.DownloadAsync(Info(), _dir, progress: null, handler: handler, cancel: cts.Token);
            if (cts.IsCancellationRequested)
                return r;
            if (r.Path is not null) installerStarted = true;
            uiTouchedAfterCancel = true;
            return r;
        }

        var downloadTask = RunDownload();

        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var result = await downloadTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(result.Path);
        Assert.False(installerStarted);
        Assert.False(uiTouchedAfterCancel);
        Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir, "*.part").Length > 0);
    }
}

public class HistoryWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "hist-" + Guid.NewGuid().ToString("N"));
    private readonly HistoryWriter _w;
    public HistoryWriterTests() => _w = new HistoryWriter(_dir);
    public void Dispose() { _w.Dispose(); if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly DateTime T = new(2026, 11, 18, 12, 0, 0);
    private static HistorySample S(double temp, double cpu, double gpu = 0, double ram = 50, string modo = "Equilibrado") =>
        new(temp, cpu, gpu, double.NaN, ram, modo);

    private string[] Lines(DateTime day) => File.ReadAllLines(_w.PathFor(day));

    [Fact]
    public async Task Grava_uma_linha_por_minuto_com_temperatura_maxima_e_media_do_resto()
    {
        _w.Add(T.AddSeconds(1), S(50, 10, 0, 40));
        _w.Add(T.AddSeconds(2), S(58.5, 30, 10, 60));
        Assert.False(File.Exists(_w.PathFor(T))); // minuto ainda aberto
        _w.Add(T.AddMinutes(1), S(40, 0));         // minuto novo fecha o anterior
        await _w.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var l = Lines(T);
        Assert.Equal(HistoryWriter.Header, l[0]);
        Assert.Equal("2026-11-18 12:00;58,5;20,0;5,0;;50,0;Equilibrado", l[1]);
        Assert.Equal(2, l.Length);
    }

    [Fact]
    public void Flush_grava_o_minuto_em_andamento()
    {
        _w.Add(T, S(61, 5));
        _w.Flush();
        Assert.Equal("2026-11-18 12:00;61,0;5,0;0,0;;50,0;Equilibrado", Lines(T)[1]);
    }

    [Fact]
    public void Virada_do_dia_vai_para_o_arquivo_do_dia_certo()
    {
        var meiaNoite = new DateTime(2026, 11, 18, 23, 59, 30);
        _w.Add(meiaNoite, S(50, 1));
        _w.Add(meiaNoite.AddSeconds(45), S(51, 2)); // 00:00 do dia 19
        _w.Flush();
        Assert.Equal("2026-11-18 23:59;50,0;1,0;0,0;;50,0;Equilibrado", Assert.Single(Lines(meiaNoite).Skip(1)));
        Assert.Equal("2026-11-19 00:00;51,0;2,0;0,0;;50,0;Equilibrado", Assert.Single(Lines(meiaNoite.AddDays(1)).Skip(1)));
    }

    [Fact]
    public void Valores_ausentes_viram_celula_vazia_e_nao_entram_na_media()
    {
        _w.Add(T, new(double.NaN, 10, double.NaN, double.NaN, double.NaN, "Frio"));
        _w.Add(T.AddSeconds(1), new(double.NaN, 20, double.NaN, double.NaN, double.NaN, "Frio"));
        _w.Flush();
        Assert.Equal("2026-11-18 12:00;;15,0;;;;Frio", Lines(T)[1]);
    }

    [Fact]
    public void Nome_do_modo_nao_quebra_o_csv()
    {
        _w.Add(T, S(50, 1, modo: "a;b\nc"));
        _w.Flush();
        Assert.Equal(7, Lines(T)[1].Split(';').Length);
    }

    [Fact]
    public void Segunda_sessao_no_mesmo_dia_acrescenta_sem_repetir_o_cabecalho()
    {
        _w.Add(T, S(50, 1));
        _w.Flush();
        using var outra = new HistoryWriter(_dir);
        outra.Add(T.AddMinutes(5), S(52, 2));
        outra.Flush();
        var l = Lines(T);
        Assert.Equal(3, l.Length);
        Assert.Single(l, x => x == HistoryWriter.Header);
    }

    [Fact]
    public void Arquivo_aberto_em_outro_programa_nao_perde_a_linha()
    {
        _w.Add(T, S(50, 1));
        _w.Flush();
        string path = _w.PathFor(T);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // como o Excel
        {
            _w.Add(T.AddMinutes(1), S(55, 2));
            _w.Flush(); // falha em silêncio e guarda
        }
        _w.Add(T.AddMinutes(2), S(56, 3)); // próxima chance: grava o que ficou
        _w.Flush();
        var l = Lines(T);
        Assert.Contains(l, x => x.StartsWith("2026-11-18 12:01;55,0"));
        Assert.Contains(l, x => x.StartsWith("2026-11-18 12:02;56,0"));
    }

    [Fact]
    public void Apaga_so_csv_de_data_com_mais_de_30_dias()
    {
        Directory.CreateDirectory(_dir);
        string Make(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, "x"); return p; }
        var velho = Make("2026-10-18.csv");      // 31 dias
        var limite = Make("2026-10-19.csv");     // 30 dias: fica
        var novo = Make("2026-11-18.csv");
        var alheio = Make("anotacoes.csv");
        var alheio2 = Make("2020-01-01.txt");
        var falso = Make("2026-13-45.csv");      // data impossível: não é nosso
        _w.Prune(new DateTime(2026, 11, 18, 8, 0, 0));
        Assert.False(File.Exists(velho));
        Assert.True(File.Exists(limite) && File.Exists(novo) && File.Exists(alheio) && File.Exists(alheio2) && File.Exists(falso));
    }

    [Fact]
    public void Poda_sem_pasta_nao_lanca() => _w.Prune(T);

    // ---- leitura para o gráfico de 24 h (16.2) ----

    [Fact]
    public void Le_o_que_foi_gravado_atravessando_dois_arquivos_e_so_as_24_horas()
    {
        var agora = new DateTime(2026, 11, 19, 0, 30, 0);
        _w.Add(agora.AddHours(-25), S(40, 1));            // fora da janela
        _w.Add(agora.AddHours(-24).AddMinutes(1), S(50, 10, 5, 40)); // dentro, no arquivo do dia 18
        _w.Add(agora.AddMinutes(-31), S(58.5, 30, 10, 60));       // 23:59 do dia 18
        _w.Add(agora, S(60, 20));                          // dia 19
        _w.Flush();

        var p = HistoryReader.Last24h(_dir, agora);
        Assert.Equal(3, p.Count);
        Assert.Equal(agora.AddHours(-24).AddMinutes(1), p[0].Time);
        Assert.Equal((50.0, 10.0, 5.0, 40.0), (p[0].Temp, p[0].Cpu, p[0].Gpu, p[0].Ram));
        Assert.Equal(58.5, p[1].Temp);
        Assert.Equal(agora, p[2].Time);
        Assert.True(p.Zip(p.Skip(1)).All(x => x.First.Time < x.Second.Time));
    }

    [Fact]
    public void Leitura_sem_pasta_ou_com_linha_quebrada_nao_lanca()
    {
        Assert.Empty(HistoryReader.Last24h(_dir, T));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_w.PathFor(T), HistoryWriter.Header + "\nlixo\n2026-11-18 11:00;55,5;1;2;;3;Frio\n2026-11-18 xx:00;1;1;1;;1;Frio\n");
        var p = Assert.Single(HistoryReader.Last24h(_dir, T));
        Assert.Equal(55.5, p.Temp);
    }

    [Fact]
    public void Leitura_funciona_com_o_arquivo_aberto_por_outro_programa()
    {
        Directory.CreateDirectory(_dir);
        _w.Add(T.AddMinutes(-5), S(50, 1));
        _w.Flush();
        using var aberto = new FileStream(_w.PathFor(T), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Single(HistoryReader.Last24h(_dir, T));
    }

    [Fact]
    public void Celula_vazia_vira_NaN_e_sai_da_linha()
    {
        var p = HistoryReader.Parse("2026-11-18 12:00;;15,0;;;;Frio")!.Value;
        Assert.True(double.IsNaN(p.Temp) && double.IsNaN(p.Gpu) && double.IsNaN(p.Ram));
        Assert.Equal(15.0, p.Cpu);
        Assert.Null(HistoryReader.Parse("2026-11-18 12:00;1;2"));
    }

    [Fact]
    public void Linha_so_liga_pontos_proximos_e_ignora_NaN()
    {
        var t = new DateTime(2026, 11, 18, 10, 0, 0);
        var seg = HistoryReader.Segments([(t, 1.0), (t.AddMinutes(1), 2), (t.AddMinutes(2), double.NaN), (t.AddMinutes(3), 3),
            (t.AddMinutes(30), 4), (t.AddMinutes(31), 5)]);
        Assert.Equal(2, seg.Count);
        Assert.Equal([1.0, 2, 3], seg[0].Select(x => x.Value));
        Assert.Equal([4.0, 5], seg[1].Select(x => x.Value));
        Assert.Empty(HistoryReader.Segments([]));
    }

    [Fact]
    public void Amostra_vem_do_snapshot()
    {
        var snap = new Snapshot(12, 2, 100, 30, 0, 0, 0, 4e9, 8e9, 0, 0, 0, 0, [50, 61]);
        var a = HistorySample.From(snap, "Frio");
        Assert.Equal((61.0, 12.0, 30.0, 50.0, "Frio"), (a.Temp, a.Cpu, a.Gpu, a.Ram, a.Mode));
        Assert.True(double.IsNaN(HistorySample.From(snap with { Temps = [] }, "x").Temp));
        Assert.True(double.IsNaN(HistorySample.From(snap with { RamTotal = 0 }, "x").Ram));
    }

    [Fact]
    public void Historico_vem_ligado_por_padrao_e_settings_antigo_carrega()
    {
        Assert.True(new Settings().History);
        var path = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        Assert.True(new SettingsStore(path).Load().History);
    }

    [Fact]
    public void Add_acumula_todas_as_metricas_inclusive_gpu_temp_sem_perder_precisao()
    {
        _w.Add(T.AddSeconds(2), new HistorySample(60, 10, 20, 50, 40, "Equilibrado"));
        _w.Add(T.AddSeconds(4), new HistorySample(64, 30, double.NaN, 70, 60, "Equilibrado"));
        _w.Flush();

        var lines = Lines(T);
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-11-18 12:00;64,0;20,0;20,0;60,0;50,0;Equilibrado", lines[1]);
    }

    [Fact]
    public async Task Add_nao_executa_IO_na_thread_chamadora_e_retorna_imediatamente_com_disco_bloqueado()
    {
        int callerThreadId = Environment.CurrentManagedThreadId;
        int writeThreadId = -1;
        var writtenLines = new List<string>();
        using var writeStarted = new ManualResetEventSlim(false);
        using var allowWrite = new ManualResetEventSlim(false);

        using var writer = new HistoryWriter(
            _dir,
            writeDay: (_, lines) =>
            {
                Volatile.Write(ref writeThreadId, Environment.CurrentManagedThreadId);
                writeStarted.Set();
                allowWrite.Wait(TimeSpan.FromSeconds(5));
                lock (writtenLines) writtenLines.AddRange(lines);
            });

        try
        {
            writer.Add(T, S(50, 10));
            writer.Add(T.AddMinutes(1), S(52, 20)); // fecha 12:00 e acorda o worker em segundo plano

            Assert.True(writeStarted.Wait(TimeSpan.FromSeconds(5)));

            // Enquanto a gravação em disco está travada no worker, novas chamadas a Add não bloqueiam.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            writer.Add(T.AddMinutes(2), S(54, 30)); // fecha 12:01
            for (int sec = 1; sec <= 5; sec++)
                writer.Add(T.AddMinutes(2).AddSeconds(sec), S(55, 35));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"Add bloqueou por {sw.ElapsedMilliseconds} ms");
            Assert.NotEqual(callerThreadId, Volatile.Read(ref writeThreadId));
        }
        finally
        {
            allowWrite.Set();
        }

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        lock (writtenLines)
        {
            Assert.Equal(2, writtenLines.Count);
            Assert.StartsWith("2026-11-18 12:00;50,0;", writtenLines[0]);
            Assert.StartsWith("2026-11-18 12:01;52,0;", writtenLines[1]);
        }
    }

    [Fact]
    public async Task Arquivo_bloqueado_aplica_backoff_exponencial_e_persiste_tudo_ao_liberar()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 1, 0, TimeSpan.Zero));
        int openAttempts = 0;
        var attemptSeconds = new List<double>();
        var t0 = fakeTime.GetUtcNow();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (day, lines) =>
            {
                Interlocked.Increment(ref openAttempts);
                lock (attemptSeconds) attemptSeconds.Add((fakeTime.GetUtcNow() - t0).TotalSeconds);

                Directory.CreateDirectory(_dir);
                string path = Path.Combine(_dir, day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".csv");
                bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                using var sw = new StreamWriter(file, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                if (isNew) sw.WriteLine(HistoryWriter.Header);
                foreach (var line in lines) sw.WriteLine(line);
            });

        // Cria o arquivo inicial para simular Excel segurando o CSV do dia aberto.
        writer.Add(T, S(50, 10));
        writer.Flush();
        Interlocked.Exchange(ref openAttempts, 0);
        lock (attemptSeconds) attemptSeconds.Clear();

        string csvPath = writer.PathFor(T);
        using (new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Fecha o minuto 12:01 em t=0s e continua alimentando 1 Hz por 60 segundos.
            writer.Add(T.AddMinutes(1), S(55, 20));
            writer.Add(T.AddMinutes(2), S(56, 25)); // fecha 12:01 -> tentativa #1 em t=0s (backoff 5s)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

            for (int sec = 1; sec <= 60; sec++)
            {
                fakeTime.Advance(TimeSpan.FromSeconds(1));
                writer.Add(T.AddMinutes(2).AddSeconds(sec), S(56 + (sec % 3), 25));
                await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }

            // Em 60 s sob lock: tentativas em 0 s, 5 s, 15 s e 35 s (4 <= 5, contra 60 antes).
            Assert.Equal(4, Volatile.Read(ref openAttempts));
            lock (attemptSeconds) Assert.Equal([0, 5, 15, 35], attemptSeconds);

            // Próximo retry ocorre aos 75 s (+40 s) e depois estabiliza no teto de 60 s (135 s).
            fakeTime.Advance(TimeSpan.FromSeconds(14)); // t = 74 s
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(4, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(1));  // t = 75 s -> tentativa #5 (backoff passa ao teto de 60 s)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(59)); // t = 134 s
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, Volatile.Read(ref openAttempts));

            fakeTime.Advance(TimeSpan.FromSeconds(1));  // t = 135 s -> tentativa #6 (1 por minuto no teto)
            await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(6, Volatile.Read(ref openAttempts));
        }

        // Lock liberado: ao expirar o backoff de 60 s, todas as linhas pendentes são gravadas e o backoff zera.
        fakeTime.Advance(TimeSpan.FromSeconds(60)); // t = 195 s
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(7, Volatile.Read(ref openAttempts));

        // Sucesso zerou o backoff: próximo minuto fechado grava imediatamente sem precisar avançar o relógio.
        writer.Add(T.AddMinutes(4), S(60, 30)); // fecha 12:03
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(8, Volatile.Read(ref openAttempts));

        var lines = File.ReadAllLines(csvPath);
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:01;55,0;"));
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:02;58,0;"));
        Assert.Contains(lines, x => x.StartsWith("2026-11-18 12:03;"));
    }

    [Fact]
    public async Task SchedulePrune_executa_limpeza_em_segundo_plano_sem_bloquear_chamador()
    {
        Directory.CreateDirectory(_dir);
        string velho = Path.Combine(_dir, "2026-10-18.csv");
        string novo = Path.Combine(_dir, "2026-11-18.csv");
        File.WriteAllText(velho, "x");
        File.WriteAllText(novo, "x");

        int callerThreadId = Environment.CurrentManagedThreadId;
        int pruneThreadId = -1;
        using var pruneStarted = new ManualResetEventSlim(false);
        using var allowPrune = new ManualResetEventSlim(false);

        using var writer = new HistoryWriter(
            _dir,
            pruneDay: today =>
            {
                Volatile.Write(ref pruneThreadId, Environment.CurrentManagedThreadId);
                pruneStarted.Set();
                allowPrune.Wait(TimeSpan.FromSeconds(5));
                new HistoryWriter(_dir).Prune(today);
            });

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            writer.SchedulePrune(new DateTime(2026, 11, 18, 8, 0, 0));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"SchedulePrune bloqueou por {sw.ElapsedMilliseconds} ms");
            Assert.True(pruneStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(callerThreadId, Volatile.Read(ref pruneThreadId));
        }
        finally
        {
            allowPrune.Set();
        }

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(File.Exists(velho));
        Assert.True(File.Exists(novo));
    }

    [Fact]
    public async Task Flush_e_Dispose_nao_travam_com_arquivo_bloqueado_e_respeitam_timeout()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        int attempts = 0;

        using (var lockedWriter = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                throw new IOException("arquivo em uso");
            }))
        {
            lockedWriter.Add(T, S(50, 10));
            lockedWriter.Add(T.AddMinutes(1), S(55, 20)); // fecha 12:00 -> falha e entra em backoff de 5 s
            await lockedWriter.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, Volatile.Read(ref attempts));

            // Flush fura o backoff ativo, tenta imediatamente e retorna false sem travar.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool flushed = lockedWriter.Flush();
            lockedWriter.Dispose();
            sw.Stop();

            Assert.False(flushed);
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Flush/Dispose levou {sw.ElapsedMilliseconds} ms");
        }

        // Quando o disco trava de verdade, Flush respeita o timeout limitado.
        using var writeStarted = new ManualResetEventSlim(false);
        using var releaseWrite = new ManualResetEventSlim(false);
        using var stalledWriter = new HistoryWriter(
            _dir,
            writeDay: (_, _) =>
            {
                writeStarted.Set();
                releaseWrite.Wait(TimeSpan.FromSeconds(5));
            });

        try
        {
            stalledWriter.Add(T, S(50, 10));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            stalledWriter.Flush(timeoutMs: 120);
            sw.Stop();

            Assert.True(writeStarted.IsSet);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Flush ignorou timeout ({sw.ElapsedMilliseconds} ms)");
        }
        finally
        {
            releaseWrite.Set();
        }
    }

    [Fact]
    public async Task Fila_pendente_mantem_limite_de_1440_linhas_e_ordem_cronologica_apos_falha()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                if (Volatile.Read(ref shouldFail)) throw new IOException("bloqueado");
                lock (written) written.AddRange(lines);
            });

        // Gera 1.450 minutos fechados enquanto o disco falha: apenas os 1.440 mais recentes devem sobreviver em ordem.
        var start = new DateTime(2026, 11, 18, 0, 0, 0);
        for (int i = 0; i <= 1450; i++)
            writer.Add(start.AddMinutes(i), S(40 + (i % 10), 10));

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref shouldFail, false);
        writer.Flush(); // fecha o minuto 1450 também -> mantém os últimos 1.440

        lock (written)
        {
            Assert.Equal(HistoryWriter.MaxPendingRows, written.Count);
            Assert.StartsWith(start.AddMinutes(11).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ";", written[0]);
            Assert.StartsWith(start.AddMinutes(1450).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ";", written[^1]);
        }
    }

    [Fact]
    public void ReadLast24h_reporta_erro_quando_arquivo_esta_bloqueado_e_preserva_outro_dia()
    {
        var agora = new DateTime(2026, 11, 19, 0, 30, 0);
        _w.Add(agora.AddHours(-2), S(52, 15, 5, 40)); // dia 18
        _w.Add(agora, S(61, 25, 10, 45));             // dia 19
        _w.Flush();

        using var bloqueio = new FileStream(_w.PathFor(agora), FileMode.Open, FileAccess.Read, FileShare.None);
        var result = HistoryReader.ReadLast24h(_dir, agora);

        Assert.True(result.HasErrors);
        var err = Assert.Single(result.Errors);
        Assert.Equal(_w.PathFor(agora), err.Path);
        Assert.False(string.IsNullOrWhiteSpace(err.Message));
        var point = Assert.Single(result.Points);
        Assert.Equal(52.0, point.Temp);
    }

    [Fact]
    public async Task WriteStatusChanged_reporta_falha_descarte_acima_de_1440_e_limpa_apos_sucesso()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        var events = new List<HistoryWriteStatus>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, _) =>
            {
                if (Volatile.Read(ref shouldFail))
                    throw new IOException("arquivo travado");
            });

        writer.WriteStatusChanged += s => { lock (events) events.Add(s); };

        var start = new DateTime(2026, 11, 18, 0, 0, 0);
        for (int i = 0; i <= 1450; i++)
            writer.Add(start.AddMinutes(i), S(45, 10));

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var failedStatus = writer.WriteStatus;
        Assert.True(failedStatus.HasError);
        Assert.Equal("arquivo travado", failedStatus.LastError);
        Assert.Equal(HistoryWriter.MaxPendingRows, failedStatus.PendingRows);
        Assert.True(failedStatus.DroppedRows > 0);

        Volatile.Write(ref shouldFail, false);
        writer.Flush();

        Assert.Equal(HistoryWriteStatus.Healthy, writer.WriteStatus);
        lock (events)
        {
            Assert.Contains(events, e => e.HasError && e.DroppedRows > 0);
            Assert.Equal(HistoryWriteStatus.Healthy, events[^1]);
        }
    }

    [Fact]
    public void Flush_conclui_em_thread_dedicada_mesmo_com_ThreadPool_saturado()
    {
        ThreadPool.GetMinThreads(out int minWorker, out _);
        int activeWorkers = Math.Clamp(minWorker, 2, 32);
        int queuedFlood = activeWorkers * 4;
        using var poolStarted = new CountdownEvent(activeWorkers);
        using var poolExited = new CountdownEvent(activeWorkers + queuedFlood);
        using var releasePool = new ManualResetEventSlim(false);

        for (int i = 0; i < activeWorkers; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    poolStarted.Signal();
                    releasePool.Wait(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    poolExited.Signal();
                }
            }, null);
        }

        poolStarted.Wait(TimeSpan.FromSeconds(15));

        for (int i = 0; i < queuedFlood; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    releasePool.Wait(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    poolExited.Signal();
                }
            }, null);
        }

        try
        {
            using var writer = new HistoryWriter(_dir);
            writer.Add(T, S(63.5, 42, 15, 55, "Desempenho"));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool flushed = writer.Flush();
            sw.Stop();

            Assert.True(flushed);
            Assert.True(
                sw.Elapsed < TimeSpan.FromMilliseconds(BackgroundTimers.ShutdownDrainTimeoutMs),
                $"Flush levou {sw.ElapsedMilliseconds} ms com ThreadPool saturado");

            string path = writer.PathFor(T);
            Assert.True(File.Exists(path));
            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Equal(HistoryWriter.Header, lines[0]);
            Assert.Equal("2026-11-18 12:00;63,5;42,0;15,0;;55,0;Desempenho", lines[1]);
        }
        finally
        {
            releasePool.Set();
            poolExited.Wait(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void Dispose_transfere_limpeza_para_thread_dedicada_quando_gravacao_ultrapassa_timeout()
    {
        using var writeStarted = new ManualResetEventSlim(false);
        using var releaseWrite = new ManualResetEventSlim(false);
        bool isThreadPool = true;
        bool isBackground = false;
        Exception? workerException = null;

        var writer = new HistoryWriter(
            _dir,
            writeDay: (_, _) =>
            {
                try
                {
                    isThreadPool = Thread.CurrentThread.IsThreadPoolThread;
                    isBackground = Thread.CurrentThread.IsBackground;
                    writeStarted.Set();
                    releaseWrite.Wait(TimeSpan.FromSeconds(10));
                }
                catch (Exception ex)
                {
                    workerException = ex;
                    throw;
                }
            },
            disposeTimeoutMs: 80);

        try
        {
            writer.Add(T, S(50, 10));
            bool flushed = writer.Flush(timeoutMs: 80);

            Assert.False(flushed);
            Assert.True(writeStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(isThreadPool);
            Assert.True(isBackground);

            writer.Dispose();
            writer.Dispose(); // idempotente
            Assert.False(writer.Flush(timeoutMs: 50));
            Assert.False(writer.IsSignalDisposed);

            releaseWrite.Set();

            Assert.True(SpinWait.SpinUntil(() => writer.IsSignalDisposed, TimeSpan.FromSeconds(5)));
            Assert.Null(workerException);
        }
        finally
        {
            releaseWrite.Set();
            writer.Dispose();
        }
    }

    [Fact]
    public void Writer_nao_utilizado_nao_cria_thread_e_descarta_wait_handle()
    {
        var writer = new HistoryWriter(_dir);
        Assert.False(writer.HasWorkerThread);
        Assert.True(writer.Flush());
        Assert.False(writer.HasWorkerThread);

        writer.Dispose();
        Assert.False(writer.HasWorkerThread);
        Assert.True(writer.IsSignalDisposed);
    }

    [Fact]
    public async Task Excecao_inesperada_no_writeDay_retorna_false_no_Flush_mantem_fila_e_permite_recuperacao()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        bool shouldFail = true;
        int attempts = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                Interlocked.Increment(ref attempts);
                if (Volatile.Read(ref shouldFail))
                    throw new InvalidOperationException("falha inesperada ao gravar");
                lock (written) written.AddRange(lines);
            });

        writer.Add(T, S(50, 10));
        bool firstFlush = writer.Flush();

        Assert.False(firstFlush);
        Assert.Equal(1, Volatile.Read(ref attempts));
        Assert.True(writer.HasWorkerThread);

        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref shouldFail, false);
        writer.Add(T.AddMinutes(1), S(55, 20));
        bool secondFlush = writer.Flush();

        Assert.True(secondFlush);
        Assert.Equal(2, Volatile.Read(ref attempts));
        lock (written)
        {
            Assert.Equal(2, written.Count);
            Assert.StartsWith("2026-11-18 12:00;50,0;", written[0]);
            Assert.StartsWith("2026-11-18 12:01;55,0;", written[1]);
        }
    }

    [Fact]
    public async Task Excecao_inesperada_no_pruneDay_nao_encerra_worker_e_gravacoes_seguem_funcionando()
    {
        int pruneCalls = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            writeDay: (_, lines) =>
            {
                lock (written) written.AddRange(lines);
            },
            pruneDay: _ =>
            {
                Interlocked.Increment(ref pruneCalls);
                throw new InvalidOperationException("falha inesperada na poda");
            });

        writer.SchedulePrune(T);
        await writer.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref pruneCalls));
        Assert.True(writer.HasWorkerThread);

        writer.Add(T, S(61.5, 30));
        bool flushed = writer.Flush();

        Assert.True(flushed);
        lock (written)
        {
            Assert.Single(written);
            Assert.StartsWith("2026-11-18 12:00;61,5;", written[0]);
        }
    }

    [Fact]
    public async Task Segundo_Flush_durante_lote_com_falha_tenta_nova_gravacao_para_o_segundo_chamador()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
        using var firstAttemptStarted = new ManualResetEventSlim(false);
        using var releaseFirstAttempt = new ManualResetEventSlim(false);
        int attempts = 0;
        var written = new List<string>();

        using var writer = new HistoryWriter(
            _dir,
            timeProvider: fakeTime,
            writeDay: (_, lines) =>
            {
                int attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1)
                {
                    firstAttemptStarted.Set();
                    releaseFirstAttempt.Wait(TimeSpan.FromSeconds(5));
                    throw new IOException("arquivo bloqueado na primeira tentativa");
                }
                lock (written) written.AddRange(lines);
            });

        writer.Add(T, S(52, 15));
        var firstFlushTask = Task.Run(() => writer.Flush());
        Assert.True(firstAttemptStarted.Wait(TimeSpan.FromSeconds(5)));

        var secondFlushTask = Task.Run(() => writer.Flush());
        // Garante que o segundo Flush entrou na fila antes de liberar a primeira tentativa.
        await Task.Delay(50);
        releaseFirstAttempt.Set();

        Assert.False(await firstFlushTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await secondFlushTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, Volatile.Read(ref attempts));
        lock (written)
        {
            Assert.Single(written);
            Assert.StartsWith("2026-11-18 12:00;52,0;", written[0]);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utcNow = start;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _utcNow;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            lock (_lock)
            {
                if (dueTime != Timeout.InfiniteTimeSpan)
                    _timers.Add(timer);
            }
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<FakeTimer>? due = null;
            lock (_lock)
            {
                _utcNow += delta;
                for (int i = _timers.Count - 1; i >= 0; i--)
                {
                    var t = _timers[i];
                    if (t.Disposed)
                    {
                        _timers.RemoveAt(i);
                        continue;
                    }
                    if (t.FireAt <= _utcNow)
                    {
                        due ??= [];
                        due.Add(t);
                        if (t.Period == Timeout.InfiniteTimeSpan || t.Period <= TimeSpan.Zero)
                            _timers.RemoveAt(i);
                        else
                            t.FireAt = _utcNow + t.Period;
                    }
                }
            }

            if (due is null) return;
            foreach (var t in due) t.Invoke();
        }

        internal void UpdateTimer(FakeTimer timer, TimeSpan dueTime, TimeSpan period)
        {
            lock (_lock)
            {
                if (timer.Disposed) return;
                timer.Period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    _timers.Remove(timer);
                }
                else
                {
                    timer.FireAt = _utcNow + dueTime;
                    if (!_timers.Contains(timer)) _timers.Add(timer);
                }
            }
        }

        internal void RemoveTimer(FakeTimer timer)
        {
            lock (_lock)
            {
                timer.Disposed = true;
                _timers.Remove(timer);
            }
        }

        internal sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public DateTimeOffset FireAt;
            public TimeSpan Period;
            public bool Disposed;

            public FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Period = period;
                FireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner.GetUtcNow() + dueTime;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                _owner.UpdateTimer(this, dueTime, period);
                return true;
            }

            public void Invoke()
            {
                if (!Disposed) _callback(_state);
            }

            public void Dispose() => _owner.RemoveTimer(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}

public class AutoModeTests
{
    private static readonly AutoRules Regras = new(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado",
        Programs: [new("ffmpeg", "Frio"), new("HandBrake.exe", "Máximo")]);

    private static string? Nome(PowerMode? m) => m?.Name;

    [Theory]
    [InlineData(false, false, new string[0], "Economia")]
    [InlineData(true, false, new string[0], "Equilibrado")]
    [InlineData(true, false, new[] { "explorer", "ffmpeg" }, "Frio")]
    [InlineData(false, false, new[] { "FFMPEG" }, "Frio")] // nome sem diferença de maiúsculas
    [InlineData(true, false, new[] { "handbrake" }, "Máximo")] // ".exe" na regra é ignorado
    [InlineData(true, false, new[] { "handbrake", "ffmpeg" }, "Frio")] // vale o primeiro da lista de regras
    [InlineData(true, true, new[] { "handbrake" }, "Frio")] // temperatura alta vence o programa
    public void Target_segue_a_prioridade(bool tomada, bool quente, string[] abertos, string esperado)
    {
        Assert.Equal(esperado, Nome(AutoMode.Target(Regras, tomada, quente, AutoMode.NormalizeSet(abertos))));
    }

    [Fact]
    public void Regra_sem_modo_ou_com_modo_desconhecido_nao_vale()
    {
        var regras = Regras with { OnBattery = null, Programs = [new("ffmpeg", "Turbo"), new("x", "Alto")] };
        Assert.Null(AutoMode.Target(regras, onAc: false, hot: false, AutoMode.NormalizeSet(["ffmpeg"])));
        Assert.Equal("Alto", Nome(AutoMode.Target(regras, false, false, AutoMode.NormalizeSet(["ffmpeg", "x.exe"]))));
    }

    [Fact]
    public void Regras_vazias_nao_pedem_nada()
    {
        var vazias = new AutoRules(Enabled: true, OnBattery: null, OnAc: null);
        var comFfmpeg = AutoMode.NormalizeSet(["ffmpeg"]);
        Assert.Null(AutoMode.Target(vazias, true, false, comFfmpeg));
        Assert.Null(new AutoMode().Decide(vazias, true, false, comFfmpeg));
    }

    [Fact]
    public void So_pede_troca_quando_o_modo_desejado_muda()
    {
        var auto = new AutoMode();
        var comFfmpeg = AutoMode.NormalizeSet(["ffmpeg"]);
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)); // nada mudou: não reaplica (troca manual continua valendo)
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, false, comFfmpeg)));
        Assert.Null(auto.Decide(Regras, false, false, comFfmpeg)); // tirou da tomada, mas o programa ainda manda: Frio de novo não
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Temperatura_alta_segura_o_frio_e_depois_volta()
    {
        var auto = new AutoMode();
        auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, true, AutoMode.EmptyProcessSet)));
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Desligado_nao_pede_nada_e_ao_religar_aplica_de_novo()
    {
        var auto = new AutoMode();
        Assert.Null(auto.Decide(null, true, false, AutoMode.EmptyProcessSet));
        Assert.Null(auto.Decide(Regras with { Enabled = false }, true, false, AutoMode.EmptyProcessSet));
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        auto.Decide(Regras with { Enabled = false }, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet))); // mesmo modo de antes, mas religou
    }

    [Fact]
    public void Editar_as_regras_aplica_se_o_modo_desejado_mudar()
    {
        var auto = new AutoMode();
        auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet);
        Assert.Equal("Alto", Nome(auto.Decide(Regras with { OnAc = "Alto" }, true, false, AutoMode.EmptyProcessSet)));
    }

    [Fact]
    public void Padrao_vem_desligado_com_as_regras_do_backlog()
    {
        var d = AutoRules.Default;
        Assert.False(d.Enabled);
        Assert.Equal("Economia", d.OnBattery);
        Assert.Equal("Equilibrado", d.OnAc);
        Assert.Equal(new ProgramRule("ffmpeg", "Frio"), Assert.Single(d.Programs!));
    }

    [Fact]
    public void NormalizeSet_normaliza_nomes_e_funciona_com_Target_e_Decide()
    {
        var casos = new (bool Tomada, bool Quente, string[] Abertos, string Esperado)[]
        {
            (false, false, [], "Economia"),
            (true, false, [], "Equilibrado"),
            (true, false, ["explorer", "ffmpeg"], "Frio"),
            (false, false, [" FFMPEG.EXE "], "Frio"),
            (true, false, ["handbrake.exe"], "Máximo"),
            (true, false, ["handbrake", "ffmpeg"], "Frio"),
            (true, true, ["handbrake"], "Frio"),
        };

        foreach (var (tomada, quente, abertos, esperado) in casos)
        {
            var conjunto = abertos.Length == 0 ? AutoMode.EmptyProcessSet : AutoMode.NormalizeSet(abertos);
            Assert.Equal(esperado, Nome(AutoMode.Target(Regras, tomada, quente, conjunto)));
        }

        var auto = new AutoMode();
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet));
        var comFfmpeg = AutoMode.NormalizeSet(["  FFMPEG.EXE  "]);
        Assert.Equal("Frio", Nome(auto.Decide(Regras, true, false, comFfmpeg)));
        Assert.Null(auto.Decide(Regras, false, false, comFfmpeg));
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
        Assert.Null(auto.Decide(Regras with { Enabled = false }, false, false, AutoMode.EmptyProcessSet));
        Assert.Equal("Economia", Nome(auto.Decide(Regras, false, false, AutoMode.EmptyProcessSet)));
    }

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void Settings_antigo_carrega_sem_regras()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio", "AutoCool": true }""");
        Assert.Null(new SettingsStore(path).Load().Auto);
    }

    [Fact]
    public void Regras_vao_e_voltam_do_settings()
    {
        var store = new SettingsStore(TempFile());
        store.Save(new Settings(Auto: Regras));
        var lido = store.Load().Auto!;
        Assert.True(lido.Enabled);
        Assert.Equal("Equilibrado", lido.OnAc);
        Assert.Equal(Regras.Programs, lido.Programs);
    }

    [Fact]
    public void Regras_com_campos_faltando_ganham_o_padrao()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Auto": { "Enabled": true } }""");
        var lido = new SettingsStore(path).Load().Auto!;
        Assert.Equal(("Economia", "Equilibrado"), (lido.OnBattery, lido.OnAc));
        Assert.Null(lido.Programs);
    }

    [Fact]
    public void Alerta_fica_ativo_ate_esfriar_5_graus()
    {
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var alerta = new TempAlert(90, TimeSpan.FromSeconds(30));
        alerta.Check(95, t0);
        Assert.False(alerta.Active);
        alerta.Check(95, t0.AddSeconds(30));
        Assert.True(alerta.Active);
        alerta.Check(87, t0.AddSeconds(40));
        Assert.True(alerta.Active);
        alerta.Check(84, t0.AddSeconds(50));
        Assert.False(alerta.Active);
    }

    [Fact]
    public void Reset_limpa_Wanted_uma_vez_e_permite_reaplicar_ao_religar()
    {
        var auto = new AutoMode();
        Assert.False(auto.Reset());
        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
        Assert.Equal("Equilibrado", Nome(auto.Wanted));

        Assert.True(auto.Reset());
        Assert.Null(auto.Wanted);
        Assert.False(auto.Reset()); // chamadas repetidas com AutoMode desligado não sinalizam mudança

        Assert.Equal("Equilibrado", Nome(auto.Decide(Regras, true, false, AutoMode.EmptyProcessSet)));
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

public class AccessibilityAndNavigationTests
{
    private static void SendCmdKey(Form form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [Fact]
    public void SettingsPage_todos_os_campos_tem_AccessibleName_em_portugues()
    {
        using var page = new SettingsPage(_ => null, _ => { });
        Control[] inputs = [page.Hotkey, page.AlertCelsius, page.AlertSeconds, page.OnBattery, page.OnAc, page.Programs, page.ProgramName, page.ProgramMode];
        Assert.All(inputs, c => Assert.False(string.IsNullOrWhiteSpace(c.AccessibleName)));
        Assert.Equal("Atalho para desligar a tela", page.Hotkey.AccessibleName);
        Assert.Equal("Temperatura limite do alerta em graus Celsius", page.AlertCelsius.AccessibleName);
        Assert.Equal("Duração do alerta em segundos", page.AlertSeconds.AccessibleName);
        Assert.Equal("Modo na bateria", page.OnBattery.AccessibleName);
        Assert.Equal("Modo na tomada", page.OnAc.AccessibleName);
        Assert.Equal("Regras por programa", page.Programs.AccessibleName);
        Assert.Equal("Nome do programa", page.ProgramName.AccessibleName);
        Assert.Equal("Modo para o programa", page.ProgramMode.AccessibleName);
    }

    [Fact]
    public void ToolsPage_controles_de_agendamento_tem_AccessibleName_em_portugues()
    {
        using var page = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);
        Control[] inputs = [page.ScheduleKind, page.ScheduleDay, page.ScheduleHour, page.ScheduleMinute];
        Assert.All(inputs, c => Assert.False(string.IsNullOrWhiteSpace(c.AccessibleName)));
        Assert.Equal("Frequência da limpeza automática", page.ScheduleKind.AccessibleName);
        Assert.Equal("Dia da limpeza automática", page.ScheduleDay.AccessibleName);
        Assert.Equal("Hora da limpeza automática", page.ScheduleHour.AccessibleName);
        Assert.Equal("Minuto da limpeza automática", page.ScheduleMinute.AccessibleName);
    }

    [Fact]
    public void Theme_FocusBorderColor_usa_Accent_quando_neutro_e_Fg_quando_destacado()
    {
        using var b = Theme.Button("Teste");
        Assert.Equal(Theme.Accent, Theme.FocusBorderColor(b));

        Theme.Highlight(b, true);
        Assert.Equal(Theme.Accent, b.BackColor);
        Assert.Equal(Theme.Fg, Theme.FocusBorderColor(b));

        Theme.Highlight(b, false);
        Assert.Equal(Theme.Raised, b.BackColor);
        Assert.Equal(Theme.Accent, Theme.FocusBorderColor(b));
    }

    [Fact]
    public void Theme_Combo_aplica_estilo_escuro_largura_e_itens()
    {
        using var empty = Theme.Combo(110);
        Assert.Equal(ComboBoxStyle.DropDownList, empty.DropDownStyle);
        Assert.Equal(110, empty.Width);
        Assert.Equal(Theme.Raised, empty.BackColor);
        Assert.Equal(Theme.Fg, empty.ForeColor);
        Assert.Equal(FlatStyle.Flat, empty.FlatStyle);
        Assert.Equal(new Padding(4, 6, 4, 3), empty.Margin);
        Assert.Empty(empty.Items);

        using var withItems = Theme.Combo(130, "Desligada", "Toda semana");
        Assert.Equal(130, withItems.Width);
        Assert.Equal(["Desligada", "Toda semana"], withItems.Items.Cast<string>().ToArray());
    }

    [Fact]
    public void Theme_Number_aplica_limites_largura_padrao_e_largura_customizada()
    {
        using var def = Theme.Number(60, 105);
        Assert.Equal(60, def.Minimum);
        Assert.Equal(105, def.Maximum);
        Assert.Equal(64, def.Width);
        Assert.Equal(Theme.Raised, def.BackColor);
        Assert.Equal(Theme.Fg, def.ForeColor);
        Assert.Equal(BorderStyle.FixedSingle, def.BorderStyle);
        Assert.Equal(new Padding(4, 6, 4, 3), def.Margin);

        using var narrow = Theme.Number(0, 59, width: 52);
        Assert.Equal(0, narrow.Minimum);
        Assert.Equal(59, narrow.Maximum);
        Assert.Equal(52, narrow.Width);
    }

    [Fact]
    public void Theme_Check_Caption_e_Row_aplicam_padroes_e_estado_marcado()
    {
        using var uncheckedBox = Theme.Check("Desmarcado");
        Assert.Equal("Desmarcado", uncheckedBox.Text);
        Assert.True(uncheckedBox.AutoSize);
        Assert.False(uncheckedBox.Checked);
        Assert.Equal(new Padding(12, 2, 3, 2), uncheckedBox.Margin);

        using var checkedBox = Theme.Check("Marcado", @checked: true);
        Assert.True(checkedBox.Checked);

        var caption = Theme.Caption("Rótulo");
        Assert.Equal("Rótulo", caption.Text);
        Assert.True(caption.AutoSize);
        Assert.Equal(Theme.Fg, caption.ForeColor);
        Assert.Equal(new Padding(4, 9, 4, 0), caption.Margin);

        var childCheck = Theme.Check("Item");
        using var row = Theme.Row(caption, childCheck);
        Assert.True(row.AutoSize);
        Assert.False(row.WrapContents);
        Assert.Equal(new Padding(8, 0, 0, 0), row.Margin);
        Assert.Equal(2, row.Controls.Count);
        Assert.Same(caption, row.Controls[0]);
        Assert.Same(childCheck, row.Controls[1]);
    }

    [Fact]
    public void Theme_UiFont_preserva_tamanho_estilo_unidade_e_familia_esperada()
    {
        using var pt = Theme.UiFont(9.75f);
        Assert.Equal(9.75f, pt.Size);
        Assert.Equal(FontStyle.Regular, pt.Style);
        Assert.Equal(GraphicsUnit.Point, pt.Unit);
        Assert.Contains(pt.Name, new[] { "Segoe UI Variable", "Segoe UI" });

        using var px = Theme.UiFont(13f, FontStyle.Bold, GraphicsUnit.Pixel);
        Assert.Equal(13f, px.Size);
        Assert.Equal(FontStyle.Bold, px.Style);
        Assert.Equal(GraphicsUnit.Pixel, px.Unit);
        Assert.Contains(px.Name, new[] { "Segoe UI Variable", "Segoe UI" });
    }

    [Theory]
    [InlineData(0, 0, Keys.Right, 0, 1)]
    [InlineData(0, 2, Keys.Right, 0, 2)]
    [InlineData(0, 0, Keys.Left, 0, 0)]
    [InlineData(0, 1, Keys.Down, 1, 1)]
    [InlineData(1, 2, Keys.Down, 2, 2)]
    [InlineData(2, 2, Keys.Down, 3, 0)]
    [InlineData(3, 0, Keys.Down, 3, 0)]
    [InlineData(3, 0, Keys.Left, 3, 0)]
    [InlineData(3, 0, Keys.Right, 3, 0)]
    [InlineData(3, 0, Keys.Up, 2, 0)]
    [InlineData(0, 1, Keys.Up, 0, 1)]
    public void QuickPanel_NavigateGrid_move_dentro_das_linhas_sem_sair_do_painel(int r, int c, Keys key, int er, int ec)
    {
        int[] rows = [3, 3, 3, 1];
        Assert.Equal((er, ec), QuickPanel.NavigateGrid(r, c, rows, key));
    }

    [Fact]
    public void QuickPanel_FocusActiveMode_e_setas_navegam_entre_todas_as_linhas()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        panel.Location = new Point(-3000, -3000);
        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, false);
        panel.Show();
        panel.FocusActiveMode();
        Assert.Equal("Frio", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Right);
        Assert.Equal("Eficiência", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Máximo", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Ferramentas", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Down);
        Assert.Equal("Abrir painel completo", panel.ActiveControl?.Text);

        SendCmdKey(panel, Keys.Up);
        Assert.StartsWith("Segundo", panel.ActiveControl?.Text);

        // Quando Personalizado (null), FocusActiveMode cai no primeiro modo ("Economia").
        panel.SetState(null, false);
        panel.FocusActiveMode();
        Assert.Equal("Economia", panel.ActiveControl?.Text);
    }

    [Theory]
    [InlineData(0, Keys.Right, 1)]
    [InlineData(3, Keys.Right, 0)]
    [InlineData(0, Keys.Left, 3)]
    [InlineData(2, Keys.Home, 0)]
    [InlineData(0, Keys.End, 3)]
    public void MainForm_NextTabIndex_calcula_proxima_aba(int cur, Keys key, int expected) =>
        Assert.Equal(expected, MainForm.NextTabIndex(cur, 4, key));

    [Fact]
    public void MainForm_setas_Home_e_End_trocam_de_aba_quando_foco_esta_na_faixa_de_abas()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        form.Show();
        Assert.Equal(PanelTab.Monitor, form.Tab);

        SendCmdKey(form, Keys.Right);
        Assert.Equal(PanelTab.Modes, form.Tab);
        Assert.Equal("Modos", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.End);
        Assert.Equal(PanelTab.Settings, form.Tab);
        Assert.Equal("Configurações", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.Home);
        Assert.Equal(PanelTab.Monitor, form.Tab);
        Assert.Equal("Monitor", form.ActiveControl?.Text);

        SendCmdKey(form, Keys.Left);
        Assert.Equal(PanelTab.Settings, form.Tab);
        Assert.Equal("Configurações", form.ActiveControl?.Text);
    }

    [Fact]
    public void MainForm_IsMonitorVisible_e_MonitorVisibilityChanged_acompanham_aba_visibilidade_e_minimizacao()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());
        int changes = 0;
        form.MonitorVisibilityChanged += () => changes++;

        Assert.False(form.IsMonitorVisible);
        Assert.Equal(SensorDemand.None, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));

        form.Show();
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(1, changes);
        Assert.Equal(SensorDemand.All, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));

        foreach (var hiddenTab in new[] { PanelTab.Modes, PanelTab.Tools, PanelTab.Settings })
        {
            form.ShowTab(hiddenTab);
            Assert.False(form.IsMonitorVisible);
            Assert.Equal(SensorDemand.None, SensorService.ComputeDemand(form.IsMonitorVisible, pillVisible: false, flyoutActive: false));
        }
        Assert.Equal(2, changes); // só disparou uma vez ao sair da aba Monitor

        form.ShowTab(PanelTab.Monitor);
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(3, changes);

        form.WindowState = FormWindowState.Minimized;
        Assert.False(form.IsMonitorVisible);
        Assert.Equal(4, changes);

        form.WindowState = FormWindowState.Normal;
        Assert.True(form.IsMonitorVisible);
        Assert.Equal(5, changes);

        form.Hide();
        Assert.False(form.IsMonitorVisible);
        Assert.Equal(6, changes);
    }

    [Fact]
    public void MainForm_FormatGraphSummary_formata_ao_vivo_e_24h()
    {
        Assert.Contains("aguardando leituras", MainForm.FormatGraphSummary("Temperatura", " °C", [], null));
        string live = MainForm.FormatGraphSummary("Temperatura", " °C", [50, 62, 58], null);
        Assert.Contains("atual 58 °C", live);
        Assert.Contains("mínimo 50 °C", live);
        Assert.Contains("máximo 62 °C", live);

        var t0 = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.Contains("sem histórico disponível", MainForm.FormatGraphSummary("Processador", "%", [], []));
        string day = MainForm.FormatGraphSummary("Processador", "%", [], [(t0.AddMinutes(-10), 15), (t0, 80)]);
        Assert.Contains("últimas 24 horas", day);
        Assert.Contains("mínimo 15%", day);
        Assert.Contains("máximo 80%", day);
    }

    [Fact]
    public void MainForm_Card_e_Graph_atualizam_acessibilidade_sem_invalidacoes_extras()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();
        int before = form.TotalGraphInvalidations;

        var s = new Snapshot(42, 3.1, 110, 15, 15, 0, 2e9, 16e9, 32e9, 20, 1e6, 2e6, 300e9, [73, 70]);
        form.Push(s);

        Assert.Equal(before + 6, form.TotalGraphInvalidations);
        Assert.Equal("Temperatura: 73 °C", form.TempCard.AccessibleName);
        Assert.Contains("73°", form.TempCard.AccessibleDescription);
        Assert.Equal(AccessibleRole.Graphic, form.TempGraph.AccessibilityObject.Role);
        Assert.Contains("73 °C", form.TempGraph.AccessibilityObject.Description);
        Assert.Contains("atual 73 °C", form.TempGraph.AccessibilityObject.Name);
        Assert.Equal("Processador: 42%", form.CpuCard.AccessibleName);
        Assert.Contains("42%", form.CpuGraph.AccessibilityObject.Value);

        int beforeDay = form.TotalGraphInvalidations;
        form.SetDayMode(true);
        Assert.Equal(beforeDay + 4, form.TotalGraphInvalidations); // 4 cartões de histórico entram em estado de carregamento
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(now.AddMinutes(-5), 55, 25, 10, 40), new(now, 68, 60, 12, 45)], now);
        Assert.Equal(beforeDay + 8, form.TotalGraphInvalidations);
        Assert.Contains("últimas 24 horas", form.TempGraph.AccessibilityObject.Name);
        Assert.Contains("mínimo 55 °C", form.TempGraph.AccessibilityObject.Description);
        Assert.Contains("máximo 68 °C", form.TempGraph.AccessibilityObject.Description);
    }

    [Fact]
    public void MainForm_DayMode_Push_so_invalida_graficos_ao_vivo_e_temperatura_ao_mudar_faixa()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        form.Push(new Snapshot(40, 3.0, 105, 12, 12, 0, 2e9, 16e9, 32e9, 15, 1e6, 2e6, 300e9, [65, 62]));
        form.SetDayMode(true);
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.ApplyDay([new(now.AddMinutes(-5), 55, 25, 10, 40), new(now, 68, 60, 12, 45)], now);

        string? dayTempAccessibleName = form.TempGraph.AccessibilityObject.Name;
        string? dayCpuAccessibleName = form.CpuGraph.AccessibilityObject.Name;

        // Mesma faixa de cor da temperatura (< 75 °C): só Disco e Bateria (ao vivo) invalidam.
        int beforeSameColor = form.TotalGraphInvalidations;
        form.Push(new Snapshot(45, 3.1, 108, 18, 18, 0, 2e9, 17e9, 32e9, 25, 1e6, 2e6, 300e9, [70, 66]));
        Assert.Equal(beforeSameColor + 2, form.TotalGraphInvalidations);
        Assert.Equal("70 °C", form.TempValueText);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);
        Assert.Equal(dayCpuAccessibleName, form.CpuGraph.AccessibilityObject.Name);

        // Cruzou 75 °C (TempOk -> TempWarm): Disco, Bateria e Temperatura invalidam, preservando resumo de 24 h.
        int beforeWarm = form.TotalGraphInvalidations;
        form.Push(new Snapshot(55, 3.4, 115, 30, 30, 0, 2e9, 18e9, 32e9, 30, 1e6, 2e6, 300e9, [78, 74]));
        Assert.Equal(beforeWarm + 3, form.TotalGraphInvalidations);
        Assert.Equal(Theme.TempWarm, form.TempCardMeta.Color);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);

        // Cruzou 90 °C (TempWarm -> TempHot): invalida Temperatura junto dos 2 cartões ao vivo.
        int beforeHot = form.TotalGraphInvalidations;
        form.Push(new Snapshot(80, 3.6, 120, 50, 50, 0, 2e9, 20e9, 32e9, 35, 1e6, 2e6, 300e9, [92, 88]));
        Assert.Equal(beforeHot + 3, form.TotalGraphInvalidations);
        Assert.Equal(Theme.TempHot, form.TempCardMeta.Color);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);

        // Permaneceu acima de 90 °C (TempHot -> TempHot): volta a invalidar apenas Disco e Bateria.
        int beforeStillHot = form.TotalGraphInvalidations;
        form.Push(new Snapshot(82, 3.6, 120, 52, 52, 0, 2e9, 20e9, 32e9, 36, 1e6, 2e6, 300e9, [94, 90]));
        Assert.Equal(beforeStillHot + 2, form.TotalGraphInvalidations);
        Assert.Equal(dayTempAccessibleName, form.TempGraph.AccessibilityObject.Name);
    }

    [Fact]
    public void TrayApp_PrepareTrayText_pula_escritas_quando_texto_nao_muda_e_respeita_limite_de_127()
    {
        static Snapshot Snap(double temp, double cpu, double gpu, double ramPercent) =>
            new(cpu, 2.4, 100, gpu, gpu, 0, 0, ramPercent, 100, 0, 0, 0, 100e9, [temp]);

        string? shownStatus = null;
        string? shownTip = null;

        var first = TrayApp.PrepareTrayText(Snap(65, 20.1, 10.2, 45.3), "Equilibrado", sensorError: null, ref shownStatus, ref shownTip);
        Assert.True(first.StatusChanged);
        Assert.True(first.TipChanged);
        Assert.Equal("65 °C · CPU 20% · GPU 10% · RAM 45%", first.Summary);
        Assert.Equal("ThermoBook - 65 °C\nCPU 20% · GPU 10% · RAM 45%\nPerfil: Equilibrado", first.Tip);

        // Valores que arredondam para o mesmo texto não devem disparar escrita.
        var unchanged = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), "Equilibrado", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(unchanged.StatusChanged);
        Assert.False(unchanged.TipChanged);

        // Mudança apenas no rótulo do perfil atualiza só o tooltip da bandeja.
        var profileChanged = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), "Frio · automático", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(profileChanged.StatusChanged);
        Assert.True(profileChanged.TipChanged);
        Assert.Contains("Perfil: Frio · automático", profileChanged.Tip);

        // Tooltip maior que 127 caracteres é cortado antes da comparação.
        string longProfile = new('A', 140);
        var clipped = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), longProfile, sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(clipped.StatusChanged);
        Assert.True(clipped.TipChanged);
        Assert.Equal(127, clipped.Tip.Length);

        var clippedAgain = TrayApp.PrepareTrayText(Snap(65, 20.4, 10.1, 45.4), longProfile + "BBB", sensorError: null, ref shownStatus, ref shownTip);
        Assert.False(clippedAgain.StatusChanged);
        Assert.False(clippedAgain.TipChanged);
    }

    [Fact]
    public void FlyoutForm_expoe_linhas_na_arvore_de_acessibilidade_sem_roubar_foco()
    {
        using var form = new FlyoutForm();
        _ = form.Handle;
        var snap = new Snapshot(12, 2.1, 90, 2, 5, 1, 0, 2e9, 8e9, 3, 1e6, 2e6, 500e9, [54.0]);
        var lines = FlyoutText.Lines(snap, PowerService.ModeByName("Frio"), background: true);
        form.SetLines(lines, 1f);

        var ao = form.AccessibilityObject;
        Assert.Equal(lines.Count, ao.GetChildCount());
        for (int i = 0; i < lines.Count; i++)
        {
            var child = ao.GetChild(i);
            Assert.NotNull(child);
            Assert.Equal(lines[i].Text, child!.Name);
            Assert.Equal(AccessibleRole.StaticText, child.Role);
            Assert.Same(ao, child.Parent);
            Assert.True(child.Bounds.Width > 0 && child.Bounds.Height > 0);
        }
        Assert.All(lines, l => Assert.Contains(l.Text, ao.Name));
        Assert.Null(ao.GetChild(-1));
        Assert.Null(ao.GetChild(lines.Count));
    }

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T match) yield return match;
            foreach (var inner in Descendants<T>(c)) yield return inner;
        }
    }

    [Fact]
    public void Theme_Highlight_atualiza_AccessibleName_sem_perder_AccessibleDescription()
    {
        using var b = Theme.Button("Frio");
        b.AccessibleDescription = "Menos calor e ventoinha mais calma.";

        Theme.Highlight(b, true);
        Assert.Equal("Frio, selecionado", b.AccessibleName);
        Assert.Equal("Menos calor e ventoinha mais calma.", b.AccessibleDescription);

        // Idempotente: chamar novamente não duplica o sufixo.
        Theme.Highlight(b, true);
        Assert.Equal("Frio, selecionado", b.AccessibleName);

        Theme.Highlight(b, false);
        Assert.Equal("Frio", b.AccessibleName);
        Assert.Equal("Menos calor e ventoinha mais calma.", b.AccessibleDescription);
    }

    [Fact]
    public void MainForm_controles_avancados_e_botoes_ativos_expoem_acessibilidade()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);

        var turbo = Assert.Single(Descendants<ComboBox>(form));
        var limit = Assert.Single(Descendants<TrackBar>(form));
        Assert.False(string.IsNullOrWhiteSpace(turbo.AccessibleName));
        Assert.False(string.IsNullOrWhiteSpace(limit.AccessibleName));
        Assert.Equal("Turbo Boost", turbo.AccessibleName);
        Assert.Equal("Limite da CPU em porcentagem", limit.AccessibleName);

        var live = Descendants<Button>(form).Single(b => b.Text == "Ao vivo");
        var day = Descendants<Button>(form).Single(b => b.Text == "24 h");
        Assert.Equal("Ao vivo, selecionado", live.AccessibleName);
        Assert.Equal("24 h", day.AccessibleName);

        form.SetDayMode(true);
        Assert.Equal("Ao vivo", live.AccessibleName);
        Assert.Equal("24 h, selecionado", day.AccessibleName);

        form.SetDayMode(false);
        Assert.Equal("Ao vivo, selecionado", live.AccessibleName);
        Assert.Equal("24 h", day.AccessibleName);

        var frio = PowerService.ModeByName("Frio")!;
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(m == frio ? $"{m.Name}, selecionado" : m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }

        form.ShowPower(1, 85, current: null, syncControls: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }
    }

    [Fact]
    public void QuickPanel_expoe_nome_da_janela_descricoes_e_estado_selecionado()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        Assert.False(string.IsNullOrWhiteSpace(panel.Text));
        Assert.Equal(panel.Text, panel.AccessibleName);

        var buttons = Descendants<Button>(panel).ToList();
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }

        var background = buttons.Single(b => b.Text.StartsWith("Segundo"));
        var tools = buttons.Single(b => b.Text == "Ferramentas");
        Assert.Equal("Tampa fechada e inatividade não suspendem o PC.", background.AccessibleDescription);
        Assert.Equal("Limpeza e otimização (abre o painel completo na aba Ferramentas)", tools.AccessibleDescription);

        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, background: true);
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m == frio ? $"{m.Name}, selecionado" : m.Name, btn.AccessibleName);
            Assert.Equal(m.Description, btn.AccessibleDescription);
        }
        Assert.Equal("Segundo plano ligado, selecionado", background.AccessibleName);
        Assert.Equal("Tampa fechada e inatividade não suspendem o PC.", background.AccessibleDescription);

        panel.SetState(null, background: false);
        foreach (var m in PowerService.Modes)
        {
            var btn = buttons.Single(b => b.Text == m.Name);
            Assert.Equal(m.Name, btn.AccessibleName);
        }
        Assert.Equal("Segundo plano desligado", background.AccessibleName);
    }
}

public class ThemeTests
{
    [Fact]
    public void Theme_tokens_seguem_paleta_exata_do_DESIGN_md()
    {
        Assert.Equal(Color.Black, Theme.Bg);
        Assert.Equal(Color.FromArgb(0x14, 0x14, 0x14), Theme.Raised);
        Assert.Equal(Color.FromArgb(0x24, 0x24, 0x24), Theme.Border);
        Assert.Equal(Color.FromArgb(0xF4, 0xF4, 0xF6), Theme.Fg);
        Assert.Equal(Color.FromArgb(0xA9, 0xAB, 0xB5), Theme.Muted);
        Assert.Equal(Color.FromArgb(0x40, 0x9C, 0xFF), Theme.Accent);
        Assert.Equal(Color.FromArgb(0x5A, 0xD2, 0x78), Theme.TempOk);
        Assert.Equal(Color.FromArgb(0xFF, 0xA5, 0x3C), Theme.TempWarm);
        Assert.Equal(Color.FromArgb(0xFF, 0x55, 0x55), Theme.TempHot);
        Assert.Equal(Color.FromArgb(0x40, 0x9C, 0xFF), Theme.Cpu);
        Assert.Equal(Color.FromArgb(0xB4, 0x82, 0xFF), Theme.Gpu);
        Assert.Equal(Color.FromArgb(0x3C, 0xC8, 0xC8), Theme.Ram);
        Assert.Equal(Color.FromArgb(0xF0, 0xC8, 0x3C), Theme.Disk);

        Assert.Equal(Theme.TempOk, TrayIconRenderer.TempColor(60));
        Assert.Equal(Theme.TempWarm, TrayIconRenderer.TempColor(80));
        Assert.Equal(Theme.TempHot, TrayIconRenderer.TempColor(95));
    }

    [Fact]
    public void Theme_Scale_escala_pixels_logicos_com_piso_de_96_DPI()
    {
        Assert.Equal(330, Theme.Scale(330, 0));
        Assert.Equal(330, Theme.Scale(330, 72));
        Assert.Equal(330, Theme.Scale(330, 96));
        Assert.Equal(413, Theme.Scale(330, 120));
        Assert.Equal(495, Theme.Scale(330, 144));
        Assert.Equal(660, Theme.Scale(330, 192));

        Assert.Equal(420, Theme.Scale(420, 96));
        Assert.Equal(525, Theme.Scale(420, 120));
        Assert.Equal(630, Theme.Scale(420, 144));
        Assert.Equal(840, Theme.Scale(420, 192));
        Assert.Equal(0, Theme.Scale(0, 192));
    }

    [Fact]
    public void Theme_StyleMenu_aplica_renderizador_e_cores_AMOLED()
    {
        using var menu = new ContextMenuStrip();
        Theme.StyleMenu(menu);

        Assert.IsType<Theme.DarkMenuRenderer>(menu.Renderer);
        Assert.Equal(Theme.Bg, menu.BackColor);
        Assert.Equal(Theme.Fg, menu.ForeColor);

        var table = new Theme.DarkMenuColorTable();
        Assert.False(table.UseSystemColors);
        Assert.Equal(Theme.Bg, table.ToolStripDropDownBackground);
        Assert.Equal(Theme.Bg, table.ImageMarginGradientBegin);
        Assert.Equal(Theme.Bg, table.ImageMarginGradientEnd);
        Assert.Equal(Theme.Border, table.MenuBorder);
        Assert.Equal(Theme.Border, table.SeparatorDark);
        Assert.Equal(Theme.Bg, table.SeparatorLight);
        Assert.Equal(Theme.Raised, table.MenuItemSelected);
    }

    private sealed class FakeMenuItem : ToolStripMenuItem
    {
        private readonly bool _selected;
        public FakeMenuItem(string text, bool selected, bool enabled = true) : base(text)
        {
            _selected = selected;
            Enabled = enabled;
            Size = new Size(120, 24);
        }
        public override bool Selected => _selected;
    }

    [Fact]
    public void DarkMenuRenderer_desenha_borda_de_foco_Accent_de_2px_com_preenchimento_Raised()
    {
        var renderer = new Theme.DarkMenuRenderer();

        using (var bmp = new Bitmap(120, 24))
        using (var g = Graphics.FromImage(bmp))
        using (var item = new FakeMenuItem("Frio", selected: true, enabled: true))
        {
            g.Clear(Theme.Bg);
            renderer.DrawMenuItemBackground(new ToolStripItemRenderEventArgs(g, item));

            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 0).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 1).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(2, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(3, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(117, 12).ToArgb());
            Assert.Equal(Theme.Accent.ToArgb(), bmp.GetPixel(60, 22).ToArgb());
            Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(60, 12).ToArgb());
            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(0, 12).ToArgb());
        }

        foreach (var (selected, enabled) in new[] { (false, true), (true, false) })
        {
            using var bmp = new Bitmap(120, 24);
            using var g = Graphics.FromImage(bmp);
            using var item = new FakeMenuItem("Frio", selected, enabled);
            g.Clear(Theme.Bg);
            renderer.DrawMenuItemBackground(new ToolStripItemRenderEventArgs(g, item));

            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(60, 0).ToArgb());
            Assert.Equal(Theme.Bg.ToArgb(), bmp.GetPixel(60, 12).ToArgb());
        }
    }

    [Fact]
    public void Theme_Button_retorna_DarkButton_e_pinta_desabilitado_em_Muted_sobre_Raised()
    {
        using var b = Theme.Button("Baixando 64%...", 160);
        Assert.IsType<Theme.DarkButton>(b);
        Assert.Equal(Theme.Muted, Theme.DarkButton.DisabledForeColor);
        Assert.Equal(Theme.Raised, Theme.DarkButton.DisabledBackColor);
        Assert.Equal(Theme.Raised, b.BackColor);
        Assert.Equal(Theme.Fg, b.ForeColor);
        Assert.Equal(Theme.Border, b.FlatAppearance.MouseOverBackColor);

        b.Enabled = false;
        using var bmp = new Bitmap(b.Width, b.Height);
        b.DrawToBitmap(bmp, new Rectangle(0, 0, b.Width, b.Height));

        Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
        Assert.Equal(Theme.Raised.ToArgb(), bmp.GetPixel(b.Width - 1, b.Height - 1).ToArgb());

        bool encontrouTextoMuted = false;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                var px = bmp.GetPixel(x, y);
                // Garante que não há sombra gravada (#0D0D0D) do WinForms abaixo de Theme.Raised (#141414).
                Assert.True(px.R >= Theme.Raised.R && px.G >= Theme.Raised.G && px.B >= Theme.Raised.B,
                    $"Pixel ({x},{y}) mais escuro que Theme.Raised: {px}");
                // Texto em Theme.Muted (#A9ABB5) produz pixels bem acima do realce gravado (#282828).
                if (px.R >= 120 && px.G >= 120 && px.B >= 120)
                    encontrouTextoMuted = true;
            }
        }

        Assert.True(encontrouTextoMuted);

        // Ao reabilitar, preserva destaque e cor da borda de foco.
        b.Enabled = true;
        Theme.Highlight(b, true);
        Assert.Equal(Theme.Accent, b.BackColor);
        Assert.Equal(Color.Black, b.ForeColor);
        Assert.Equal(Theme.Fg, Theme.FocusBorderColor(b));
    }

    [Fact]
    public void Theme_Header_com_DpiFontSet_reutiliza_fonte_por_formulario_e_preserva_estilo_apos_descarte()
    {
        using var fontsA = new Theme.DpiFontSet();
        using var fontsB = new Theme.DpiFontSet();
        using var first = Theme.Header("Seção 1", fontsA);
        using var second = Theme.Header("Seção 2", fontsA);
        using var other = Theme.Header("Outra", fontsB);

        Assert.Same(first.Font, second.Font);
        Assert.NotSame(first.Font, other.Font);
        Assert.Equal("Seção 1", first.Text);
        Assert.Equal("Seção 2", second.Text);
        Assert.True(first.AutoSize);
        Assert.Equal("Segoe UI Semibold", first.Font.FontFamily.Name);
        Assert.Equal(11f, first.Font.Size);
        Assert.Equal(Theme.Fg, first.ForeColor);
        Assert.Equal(new Padding(0, 10, 0, 4), first.Margin);

        first.Dispose();

        Assert.Equal("Segoe UI Semibold", second.Font.FontFamily.Name);
        Assert.Equal(11f, second.Font.Size);
        Assert.True(second.Font.Height > 0);

        using var third = Theme.Header("Seção 3", fontsA);
        Assert.Same(second.Font, third.Font);
    }

    [Fact]
    public void DpiFontSet_ScaleFactor_retorna_fator_valido_e_ignora_dpi_igual()
    {
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(96, 96));
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(0, 144));
        Assert.Equal(1f, Theme.DpiFontSet.ScaleFactor(96, 0));
        Assert.Equal(1.5f, Theme.DpiFontSet.ScaleFactor(96, 144), precision: 4);
        Assert.Equal(2f / 3f, Theme.DpiFontSet.ScaleFactor(144, 96), precision: 4);
    }

    [Fact]
    public void DpiFontSet_Rescale_atualiza_controles_antes_de_descartar_fonte_anterior()
    {
        using var fonts = new Theme.DpiFontSet();
        using var header = Theme.Header("Seção", fonts);
        var initialFont = header.Font;

        Assert.False(fonts.Rescale(96, 96));
        Assert.Same(initialFont, header.Font);

        Assert.True(fonts.Rescale(96, 144));
        Assert.NotSame(initialFont, header.Font);
        Assert.Equal(16.5f, header.Font.Size, precision: 2);
        Assert.True(header.Font.Height > 0);
        Assert.Throws<ArgumentException>(() => initialFont.Height);
    }

    [Fact]
    public void MainForm_RescaleDpi_reescala_aba_ativa_cartoes_graficos_e_cabecalhos_das_paginas()
    {
        using var tools = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);
        using var settings = new SettingsPage(_ => null, _ => { });
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, tools, settings, _ => []);

        var initialTabFont = form.ActiveTabFont;
        var initialModesHeader = form.ModesHeaderFont;
        var initialToolsHeader = tools.HeaderFont;
        var initialToolsSubHeader = tools.SubHeaderFont;
        var initialSettingsHeader = settings.HeaderFont;
        float initialTabSize = initialTabFont.Size;
        float initialModesHeaderSize = initialModesHeader.Size;
        float initialToolsHeaderSize = initialToolsHeader.Size;
        float initialToolsSubHeaderSize = initialToolsSubHeader.Size;
        float initialSettingsHeaderSize = initialSettingsHeader.Size;
        var initialCardSizes = form.AllCardFonts.Select(c => (c.Value.Size, c.Title.Size, c.Day.Size)).ToArray();
        int invalidationsBefore = form.TotalGraphInvalidations;

        Assert.NotSame(initialModesHeader, initialToolsHeader);
        Assert.NotSame(initialModesHeader, initialSettingsHeader);
        Assert.NotSame(initialToolsHeader, initialSettingsHeader);

        // Mesmo DPI não troca nem descarta fontes em uso.
        form.RescaleDpi(96, 96);
        Assert.Same(initialTabFont, form.ActiveTabFont);
        Assert.Same(initialModesHeader, form.ModesHeaderFont);
        Assert.Equal(invalidationsBefore, form.TotalGraphInvalidations);

        // Transição 96 -> 144 DPI (1.5x)
        form.RescaleDpi(96, 144);

        Assert.NotSame(initialTabFont, form.ActiveTabFont);
        Assert.Equal(initialTabSize * 1.5f, form.ActiveTabFont.Size, precision: 2);

        form.ShowTab(PanelTab.Modes);
        Assert.Equal(initialTabSize * 1.5f, form.ActiveTabFont.Size, precision: 2);

        Assert.Equal(initialModesHeaderSize * 1.5f, form.ModesHeaderFont.Size, precision: 2);
        Assert.Equal(initialToolsHeaderSize * 1.5f, tools.HeaderFont.Size, precision: 2);
        Assert.Equal(initialToolsSubHeaderSize * 1.5f, tools.SubHeaderFont.Size, precision: 2);
        Assert.Equal(initialSettingsHeaderSize * 1.5f, settings.HeaderFont.Size, precision: 2);

        var scaledCards = form.AllCardFonts;
        Assert.Equal(6, scaledCards.Length);
        for (int i = 0; i < scaledCards.Length; i++)
        {
            Assert.Equal(initialCardSizes[i].Item1 * 1.5f, scaledCards[i].Value.Size, precision: 2);
            Assert.Equal(initialCardSizes[i].Item2 * 1.5f, scaledCards[i].Title.Size, precision: 2);
            Assert.Equal(initialCardSizes[i].Item3 * 1.5f, scaledCards[i].Day.Size, precision: 2);
        }

        Assert.Equal(invalidationsBefore + 6, form.TotalGraphInvalidations);
    }

    [Fact]
    public void MainForm_cartoes_do_Monitor_usam_tokens_do_DESIGN_md_e_titulo_GPU_neutro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel());

        Assert.Equal(("Temperatura", Theme.TempOk), form.TempCardMeta);
        Assert.Equal(("Processador", Theme.Cpu), form.CpuCardMeta);
        Assert.Equal(("GPU", Theme.Gpu), form.GpuCardMeta);
        Assert.Equal(("Memória RAM", Theme.Ram), form.RamCardMeta);
        Assert.Equal(("Disco (SSD)", Theme.Disk), form.DiskCardMeta);
        Assert.Equal(("Bateria", Theme.Fg), form.BatteryCardMeta);
    }

    [Fact]
    public void ToolsPage_esconde_controles_de_agendamento_quando_Desligada_e_exibe_quando_ativa()
    {
        using var page = new ToolsPage([], _ => { }, elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "ok", confirm: _ => true,
            getSchedule: () => null, setSchedule: _ => { }, readLog: () => null);

        Assert.Equal(0, page.ScheduleKind.SelectedIndex);
        Assert.False(page.ScheduleDay.Enabled);
        Assert.False(page.ScheduleHour.Enabled);
        Assert.False(page.ScheduleMinute.Enabled);
        Assert.False(page.ScheduleDay.Visible);
        Assert.False(page.ScheduleHour.Visible);
        Assert.False(page.ScheduleMinute.Visible);

        page.ScheduleKind.SelectedIndex = 1;
        Assert.True(page.ScheduleDay.Enabled);
        Assert.True(page.ScheduleHour.Enabled);
        Assert.True(page.ScheduleMinute.Enabled);
        Assert.True(page.ScheduleDay.Visible);
        Assert.True(page.ScheduleHour.Visible);
        Assert.True(page.ScheduleMinute.Visible);

        page.ScheduleKind.SelectedIndex = 0;
        Assert.False(page.ScheduleDay.Enabled);
        Assert.False(page.ScheduleDay.Visible);
        Assert.False(page.ScheduleHour.Visible);
        Assert.False(page.ScheduleMinute.Visible);
    }

    [Fact]
    public void Program_nao_ativa_SetColorMode_global_para_preservar_bordas_de_foco()
    {
        var fonte = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ThermoBook", "Program.cs"));
        Assert.DoesNotContain("SetColorMode", fonte);
    }
}

public class WinFormsLifecycleTests
{
    private static void PaintControl(Control control)
    {
        int w = Math.Max(1, control.Width);
        int h = Math.Max(1, control.Height);
        using var bmp = new Bitmap(w, h);
        control.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
    }

    [Fact]
    public void FloatingForm_subclasses_redimensionam_e_descartam_sem_erro()
    {
        using (var pill = new PillForm())
        {
            _ = pill.Handle;
            pill.PillOrientation = Orientation.Horizontal;
            pill.PillOrientation = Orientation.Vertical;
            pill.Size = new Size(pill.Width + 10, pill.Height + 10);
            Assert.NotNull(pill.Region);
            pill.Dispose();
            pill.Dispose(); // Dispose repetido deve ser seguro
        }

        using (var flyout = new FlyoutForm())
        {
            _ = flyout.Handle;
            flyout.ClientSize = new Size(160, 80);
            flyout.ClientSize = new Size(220, 120);
            Assert.NotNull(flyout.Region);
            flyout.Dispose();
            flyout.Dispose();
        }

        using (var quick = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { }))
        {
            _ = quick.Handle;
            quick.Size = new Size(300, 220);
            quick.Size = new Size(340, 260);
            Assert.NotNull(quick.Region);
            quick.Dispose();
            quick.Dispose();
        }
    }

    [Fact]
    public void FlyoutForm_troca_escala_repinta_e_descarta_sem_erro()
    {
        var snap = new Snapshot(25, 2.4, 95, 10, 12, 2, 1e9, 8e9, 16e9, 5, 1e6, 2e6, 200e9, [62.0, 78.0]);
        var lines = FlyoutText.Lines(snap, PowerService.ModeByName("Frio"), background: true);

        using var form = new FlyoutForm();
        _ = form.Handle;
        foreach (float scale in new[] { 1.0f, 1.5f, 2.0f, 1.25f, 1.0f })
        {
            form.SetLines(lines, scale);
            Assert.NotNull(form.Font);
            Assert.NotNull(form.Region);
            PaintControl(form);
        }
        form.Dispose();
    }

    [Fact]
    public void PillForm_repinta_com_estados_modos_e_orientacoes_e_descarta_sem_erro()
    {
        using var pill = new PillForm();
        _ = pill.Handle;

        PaintControl(pill); // estado inicial nulo

        var modes = new PowerMode?[] { null, PowerService.ModeByName("Economia"), PowerService.ModeByName("Frio"), PowerService.ModeByName("Máximo") };
        double[] temps = [52.0, 80.0, 94.0];

        for (int i = 0; i < temps.Length; i++)
        {
            pill.SetMode(modes[i], background: i % 2 == 1, auto: i == 1);
            pill.Push(new Snapshot(30 + i * 20, 2.8, 100, 15 + i * 10, 10, 5, 1e9, 8e9, 16e9, 10 + i * 20, 1e6, 2e6, 200e9, [temps[i]]));
            PaintControl(pill);
        }

        pill.PillOrientation = Orientation.Horizontal;
        pill.SetMode(modes[^1], background: true);
        PaintControl(pill);

        pill.PillOrientation = Orientation.Vertical;
        PaintControl(pill);

        pill.Dispose();
    }

    [Fact]
    public void MainForm_repinta_graficos_ao_vivo_e_24h_e_descarta_sem_erro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        // Ao vivo: pelo menos 2 leituras para desenhar a linha e variações de cor da temperatura.
        double[] temps = [55.0, 78.0, 93.0];
        for (int i = 0; i < temps.Length; i++)
        {
            form.Push(new Snapshot(20 + i * 25, 2.9, 105, 10 + i * 15, 10, 2, 1e9, 8e9, 16e9, 15 + i * 10, 1e6, 2e6, 200e9, [temps[i]]));
            PaintControl(form.TempGraph);
            PaintControl(form.CpuGraph);
        }

        // Modo 24 h: primeiro sem pontos, depois com série populada.
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.SetDayMode(true);
        form.ApplyDay([], now);
        PaintControl(form.TempGraph);

        form.ApplyDay([new(now.AddMinutes(-15), 54, 20, 10, 40), new(now.AddMinutes(-5), 76, 45, 15, 42), new(now, 91, 70, 20, 45)], now);
        PaintControl(form.TempGraph);
        PaintControl(form.CpuGraph);

        // Volta ao vivo e troca de aba antes de descartar.
        form.SetDayMode(false);
        form.ShowTab(PanelTab.Modes);
        form.ShowTab(PanelTab.Monitor);
        PaintControl(form.TempGraph);

        form.Dispose();
    }
}

public class BackgroundTimersTests
{
    [Fact]
    public void Politica_pausa_timers_quando_recursos_estao_desligados()
    {
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: null)));
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: false, Programs: [new("ffmpeg", "Frio")]))));
        Assert.False(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: true, Programs: []))));
        Assert.True(BackgroundTimers.ShouldPollProcesses(new Settings(Auto: new AutoRules(Enabled: true, Programs: [new("ffmpeg", "Frio")]))));

        Assert.Equal((Timeout.Infinite, Timeout.Infinite), BackgroundTimers.Schedule(false, 0, 5000));
        Assert.Equal((0, 5000), BackgroundTimers.Schedule(true, 0, 5000));
        Assert.Equal((Timeout.Infinite, Timeout.Infinite), BackgroundTimers.Schedule(false, 1000, 1000));
        Assert.Equal((1000, 1000), BackgroundTimers.Schedule(true, 1000, 1000));
    }

    [Fact]
    public void Apply_pausa_e_retoma_timer_real_somente_quando_estado_muda()
    {
        int ticks = 0;
        using var fired = new ManualResetEventSlim(false);
        bool active = false;
        var (due, period) = BackgroundTimers.Schedule(active, 0, 25);
        using var timer = new System.Threading.Timer(_ =>
        {
            Interlocked.Increment(ref ticks);
            fired.Set();
        }, null, due, period);

        Thread.Sleep(60);
        Assert.Equal(0, Volatile.Read(ref ticks));

        Assert.False(BackgroundTimers.Apply(timer, ref active, enabled: false, 0, 25));
        Assert.True(BackgroundTimers.Apply(timer, ref active, enabled: true, 0, 25));
        Assert.True(fired.Wait(10_000)); // folga para runner de CI com thread pool ocupado
        Assert.True(Volatile.Read(ref ticks) >= 1);

        Assert.True(BackgroundTimers.Apply(timer, ref active, enabled: false, 0, 25));
        Thread.Sleep(40);
        int pausedCount = Volatile.Read(ref ticks);
        Thread.Sleep(80);
        Assert.Equal(pausedCount, Volatile.Read(ref ticks));
    }

    [Fact]
    public async Task DrainAll_drena_timer_de_historico_antes_do_Flush_sem_gravacoes_tardias()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "drain-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var history = new HistoryWriter(dir);
            var sampleTime = new DateTime(2026, 11, 18, 12, 30, 0);
            int exiting = 0;
            int busy = 0;
            int writesAfterFlush = 0;
            int flushed = 0;
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            using var drainStarted = new ManualResetEventSlim(false);

            var timer = new System.Threading.Timer(_ =>
            {
                if (Volatile.Read(ref exiting) != 0) return;
                if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
                try
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(15));
                    if (Volatile.Read(ref flushed) != 0)
                        Interlocked.Increment(ref writesAfterFlush);
                    history.Add(sampleTime, new HistorySample(65, 30, 15, double.NaN, 50, "Eficiência"));
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
            }, null, 0, 10);

            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

                // Inicia a drenagem em thread dedicada enquanto o callback ainda está em execução;
                // evita starvation do thread pool no CI e garante que ela só termina após o callback concluir.
                Interlocked.Exchange(ref exiting, 1);
                var drainTask = Task.Factory.StartNew(() =>
                {
                    drainStarted.Set();
                    return BackgroundTimers.DrainAll([timer], [], totalTimeoutMs: 10_000);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
                Thread.Sleep(50);
                Assert.False(drainTask.IsCompleted);

                release.Set();
                Assert.True(await drainTask.WaitAsync(TimeSpan.FromSeconds(10)));

                Interlocked.Exchange(ref flushed, 1);
                history.Flush();
                Thread.Sleep(60);

                Assert.Equal(0, Volatile.Read(ref writesAfterFlush));
                var lines = File.ReadAllLines(history.PathFor(sampleTime));
                Assert.Equal(2, lines.Length); // cabeçalho + 1 minuto fechado no Flush
                Assert.StartsWith("2026-11-18 12:30;65,0;", lines[1]);
            }
            finally
            {
                release.Set();
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task DrainAll_drena_wait_handle_e_respeita_orcamento_quando_callback_trava()
    {
        using var signal = new AutoResetEvent(false);
        using var waitEntered = new ManualResetEventSlim(false);
        using var waitRelease = new ManualResetEventSlim(false);
        using var drainStarted = new ManualResetEventSlim(false);
        var registered = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            waitEntered.Set();
            waitRelease.Wait(TimeSpan.FromSeconds(15));
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        try
        {
            signal.Set();
            Assert.True(waitEntered.Wait(TimeSpan.FromSeconds(10)));

            // Thread dedicada + espera síncrona: evita que starvation do thread pool no CI
            // atrase a retomada de Task.Delay além do orçamento do DrainAll.
            var drainOkTask = Task.Factory.StartNew(() =>
            {
                drainStarted.Set();
                return BackgroundTimers.DrainAll([], [registered], totalTimeoutMs: 10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(40);
            Assert.False(drainOkTask.IsCompleted);
            waitRelease.Set();
            Assert.True(await drainOkTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            waitRelease.Set();
        }

        // Callback travado além do orçamento retorna false dentro do limite sem travar nem lançar exceção ao terminar depois.
        using var stuckEntered = new ManualResetEventSlim(false);
        using var stuckRelease = new ManualResetEventSlim(false);
        var stuckTimer = new System.Threading.Timer(_ =>
        {
            stuckEntered.Set();
            stuckRelease.Wait(TimeSpan.FromSeconds(15));
        }, null, 0, Timeout.Infinite);

        try
        {
            Assert.True(stuckEntered.Wait(TimeSpan.FromSeconds(10)));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool drained = BackgroundTimers.DrainAll([stuckTimer], [], totalTimeoutMs: 120);
            sw.Stop();

            Assert.False(drained);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"DrainAll ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            stuckRelease.Set();
        }
    }

    [Fact]
    public void UiTickScheduler_bloqueia_polls_ocultos_e_usa_tempo_decorrido()
    {
        var scheduler = new UiTickScheduler(initialTickMs: 1000);

        // Oculto: nunca dispara RefreshPowerState nem FullscreenGuard com ShowPill = false.
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: false, nowMs: 1000 + 60_000));
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: false, nowMs: 1000 + 60_000));

        // Visível: RefreshPowerState respeita 5000 ms por tempo decorrido e MarkPowerRefreshed reinicia a janela.
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 5999));
        Assert.True(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 6000));
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 10999));
        scheduler.MarkPowerRefreshed(nowMs: 8000);
        Assert.False(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 12999));
        Assert.True(scheduler.ShouldRefreshPower(isAnyUiVisible: true, nowMs: 13000));

        // ShowPill = true: FullscreenGuard respeita 2000 ms tanto em ticks de 1000 ms quanto de 2000 ms.
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 2000));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 3000));
        Assert.True(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 5000));
        Assert.False(scheduler.ShouldCheckFullscreen(showPill: true, nowMs: 6000));
    }

    [Fact]
    public async Task DrainAll_drena_timers_restantes_sem_timer_de_historico()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var drainStarted = new ManualResetEventSlim(false);
        var processTimer = new System.Threading.Timer(_ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
        }, null, 0, Timeout.Infinite);
        var updateTimer = new System.Threading.Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);

        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var drainTask = Task.Factory.StartNew(() =>
            {
                drainStarted.Set();
                return BackgroundTimers.DrainAll([processTimer, updateTimer], [], totalTimeoutMs: 10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(drainStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(40);
            Assert.False(drainTask.IsCompleted);
            release.Set();
            Assert.True(await drainTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task RunUpdateCheckAsync_cancela_no_encerramento_e_drena_sem_notificar_nem_lancar()
    {
        using var shutdown = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(false);
        int exiting = 0;
        int notified = 0;

        var checkTask = TrayApp.RunUpdateCheckAsync(
            isExiting: () => Volatile.Read(ref exiting) != 0,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: async (_, token) =>
            {
                started.Set();
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                return UpdateCheckResult.UpToDate();
            },
            onChecked: _ => Interlocked.Increment(ref notified));

        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

        Interlocked.Exchange(ref exiting, 1);
        shutdown.Cancel();

        Assert.True(TrayApp.WaitTask(checkTask, 10_000));
        await checkTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, Volatile.Read(ref notified));
    }

    [Fact]
    public async Task RunUpdateCheckAsync_tolera_shutdown_ja_descartado_ao_sair()
    {
        var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        shutdown.Dispose();

        // Simula a corrida: passa pelo primeiro isExiting() como falso e, ao ler shutdown.Token, já está saindo.
        int checks = 0;
        int calledCheck = 0;
        int notified = 0;

        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => Interlocked.Increment(ref checks) > 1,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: (_, _) =>
            {
                Interlocked.Increment(ref calledCheck);
                return Task.FromResult(UpdateCheckResult.UpToDate());
            },
            onChecked: _ => Interlocked.Increment(ref notified));

        Assert.Equal(0, calledCheck);
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task RunUpdateCheckAsync_manual_ignora_cooldown_e_CheckUpdates_desligado_e_sinaliza_checking()
    {
        using var shutdown = new CancellationTokenSource();
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var recente = new Settings(CheckUpdates: false, LastUpdateCheck: agora.AddMinutes(-5));
        int checking = 0, chamou = 0;
        UpdateCheckResult? recebido = null;

        // Automático com CheckUpdates = false não faz chamada de rede.
        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => false,
            shutdown: shutdown,
            getSettings: () => recente,
            isInstalling: () => false,
            checkAsync: (_, _) => { chamou++; return Task.FromResult(UpdateCheckResult.UpToDate()); },
            onChecked: r => recebido = r,
            now: agora,
            manual: false,
            onChecking: () => checking++);
        Assert.Equal(0, checking);
        Assert.Equal(0, chamou);
        Assert.Null(recebido);

        // Manual ignora CheckUpdates = false e cooldown de 24 h.
        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => false,
            shutdown: shutdown,
            getSettings: () => recente,
            isInstalling: () => false,
            checkAsync: (_, _) => { chamou++; return Task.FromResult(UpdateCheckResult.UpToDate()); },
            onChecked: r => recebido = r,
            now: agora,
            manual: true,
            onChecking: () => checking++);
        Assert.Equal(1, checking);
        Assert.Equal(1, chamou);
        Assert.Equal(UpdateCheckStatus.UpToDate, recebido?.Status);
    }

    [Fact]
    public void ApplyUpdateCheckResult_preserva_LastUpdateCheck_em_falha_e_atualiza_em_sucesso()
    {
        var anterior = new DateTime(2026, 11, 17, 10, 0, 0);
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        var settings = new Settings(CheckUpdates: true, LastUpdateCheck: anterior);

        var falha = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Failed("Sem conexão."), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.False(falha.SettingsChanged);
        Assert.Equal(anterior, falha.NextSettings.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.CheckFailed, falha.UiState.Kind);
        Assert.Equal("Sem conexão.", falha.UiState.Error);
        Assert.False(falha.NotifyBalloon);

        var emDia = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.UpToDate(), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.True(emDia.SettingsChanged);
        Assert.Equal(agora, emDia.NextSettings.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.UpToDate, emDia.UiState.Kind);
        Assert.Equal(agora, emDia.UiState.CheckedAt);
        Assert.Null(emDia.NextUpdate);

        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", "ThermoBook-Setup-0.3.0.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.3.0");
        var disponivel = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Available(info), agora, "0.2.0", manual: false, currentUpdate: null);
        Assert.True(disponivel.SettingsChanged);
        Assert.Equal(agora, disponivel.NextSettings.LastUpdateCheck);
        Assert.Equal("v0.3.0", disponivel.NextSettings.NotifiedVersion);
        Assert.Equal(UpdateUiKind.Available, disponivel.UiState.Kind);
        Assert.Equal(info, disponivel.NextUpdate);
        Assert.True(disponivel.NotifyBalloon);

        var falhaComUpdateConhecido = TrayApp.ApplyUpdateCheckResult(settings, UpdateCheckResult.Failed("Sem conexão."), agora, "0.2.0", manual: true, currentUpdate: info);
        Assert.False(falhaComUpdateConhecido.SettingsChanged);
        Assert.Equal(anterior, falhaComUpdateConhecido.NextSettings.LastUpdateCheck);
        Assert.Equal(info, falhaComUpdateConhecido.NextUpdate);
        Assert.Equal(UpdateUiKind.CheckFailed, falhaComUpdateConhecido.UiState.Kind);
        Assert.Equal("Sem conexão.", falhaComUpdateConhecido.UiState.Error);
        Assert.Equal(info, falhaComUpdateConhecido.UiState.Info);
        Assert.False(falhaComUpdateConhecido.NotifyBalloon);
    }

    [Fact]
    public void PrepareUpdateSettingsChange_limpa_LastUpdateCheck_e_cache_e_dispara_verificacao_ao_alternar()
    {
        var quando = new DateTime(2026, 11, 18, 10, 0, 0);
        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", "ThermoBook-Setup-0.3.0.exe", 10, null, "x");
        var ligado = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: quando);

        // Desligar CheckUpdates limpa LastUpdateCheck e cache, mostra Disabled e não chama rede.
        var desligou = TrayApp.PrepareUpdateSettingsChange(ligado, ligado with { CheckUpdates = false }, installing: false, info, UpdateUiState.Available(info));
        Assert.Null(desligou.AdjustedNext.LastUpdateCheck);
        Assert.Null(desligou.NextUpdate);
        Assert.Equal(UpdateUiKind.Disabled, desligou.NextUiState.Kind);
        Assert.False(desligou.TriggerCheck);

        // Ligar CheckUpdates limpa LastUpdateCheck e dispara nova verificação.
        var desligado = new Settings(CheckUpdates: false, UpdateBeta: false, LastUpdateCheck: quando);
        var religou = TrayApp.PrepareUpdateSettingsChange(desligado, desligado with { CheckUpdates = true }, installing: false, null, UpdateUiState.Disabled());
        Assert.Null(religou.AdjustedNext.LastUpdateCheck);
        Assert.True(religou.TriggerCheck);

        // Alternar UpdateBeta com CheckUpdates ligado limpa cache e dispara verificação.
        var trocouCanal = TrayApp.PrepareUpdateSettingsChange(ligado, ligado with { UpdateBeta = true }, installing: false, info, UpdateUiState.Available(info));
        Assert.Null(trocouCanal.AdjustedNext.LastUpdateCheck);
        Assert.Null(trocouCanal.NextUpdate);
        Assert.True(trocouCanal.TriggerCheck);

        // Alternar UpdateBeta com CheckUpdates desligado não dispara chamada de rede.
        var betaDesligado = TrayApp.PrepareUpdateSettingsChange(desligado, desligado with { UpdateBeta = true }, installing: false, null, UpdateUiState.Disabled());
        Assert.Null(betaDesligado.AdjustedNext.LastUpdateCheck);
        Assert.Equal(UpdateUiKind.Disabled, betaDesligado.NextUiState.Kind);
        Assert.False(betaDesligado.TriggerCheck);
    }

    private sealed class UpdateCheckTestState
    {
        public readonly object Lock = new();
        public Task ActiveTask = Task.CompletedTask;
        public long Generation;
        public CancellationTokenSource? ActiveCts;
    }

    [Fact]
    public async Task UpdateCheck_desligar_CheckUpdates_no_meio_cancela_verificacao_e_preserva_estado_Disabled()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        int onCheckedCalls = 0;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        bool startedFirst = TrayApp.TryStartUpdateCheck(
            state.Lock,
            ref state.ActiveTask,
            ref state.Generation,
            ref state.ActiveCts,
            isBlocked: () => false,
            supersede: false,
            startCheck: (gen, checkCts) => RunTrackedAsync(
                state,
                checkCts,
                () => TrayApp.RunUpdateCheckAsync(
                    isExiting: () => false,
                    shutdown: shutdown,
                    getSettings: () => settings,
                    isInstalling: () => false,
                    checkAsync: async (_, token) =>
                    {
                        started.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            canceled.TrySetResult();
                            throw;
                        }
                        return UpdateCheckResult.UpToDate();
                    },
                    onChecked: _ => Interlocked.Increment(ref onCheckedCalls),
                    manual: false,
                    checkToken: checkCts.Token)));

        Assert.True(startedFirst);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Usuário desliga CheckUpdates enquanto a requisição está em andamento.
        long invalidatedGen = TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { CheckUpdates = false }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await state.ActiveTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, invalidatedGen);
        Assert.Null(state.ActiveCts);
        Assert.Equal(0, Volatile.Read(ref onCheckedCalls));
        Assert.False(change.TriggerCheck);
        Assert.Equal(UpdateUiKind.Disabled, uiState.Kind);
        Assert.Null(currentUpdate);
        Assert.Null(settings.LastUpdateCheck);
    }

    [Fact]
    public async Task UpdateCheck_alternar_UpdateBeta_no_meio_cancela_anterior_e_executa_nova_verificacao()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        var betaInfo = new UpdateInfo(AppVersion.Parse("0.4.0-beta.1")!, "v0.4.0-beta.1",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0-beta.1/ThermoBook-Setup-0.4.0-beta.1.exe",
            "ThermoBook-Setup-0.4.0-beta.1.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0-beta.1");

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedBetaFlags = new List<bool>();

        Task StartCheck(bool manual, long gen, CancellationTokenSource checkCts) => RunTrackedAsync(
            state,
            checkCts,
            () => TrayApp.RunUpdateCheckAsync(
                isExiting: () => false,
                shutdown: shutdown,
                getSettings: () => settings,
                isInstalling: () => false,
                checkAsync: async (s, token) =>
                {
                    lock (checkedBetaFlags) checkedBetaFlags.Add(s.UpdateBeta);
                    if (!s.UpdateBeta)
                    {
                        firstStarted.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            firstCanceled.TrySetResult();
                            throw;
                        }
                    }
                    return UpdateCheckResult.Available(betaInfo);
                },
                onChecked: result =>
                {
                    if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                    var applied = TrayApp.ApplyUpdateCheckResult(settings, result, new DateTime(2026, 11, 18, 12, 0, 0), "0.3.0", manual, currentUpdate);
                    currentUpdate = applied.NextUpdate;
                    uiState = applied.UiState;
                    if (applied.SettingsChanged) settings = applied.NextSettings;
                },
                manual: manual,
                checkToken: checkCts.Token));

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        var firstTask = state.ActiveTask;
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Usuário liga UpdateBeta no meio da busca estável: invalida a anterior e dispara nova com supersede.
        TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { UpdateBeta = true }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;
        Assert.True(change.TriggerCheck);

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: true, (g, c) => StartCheck(false, g, c)));
        var secondTask = state.ActiveTask;

        await firstCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([false, true], checkedBetaFlags);
        Assert.Equal(UpdateUiKind.Available, uiState.Kind);
        Assert.Equal(betaInfo, currentUpdate);
        Assert.NotNull(settings.LastUpdateCheck);
        Assert.Null(state.ActiveCts);
    }

    [Fact]
    public async Task UpdateCheck_manual_substitui_automatica_em_andamento_enquanto_timer_nao_sobrepoe()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        var autoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var autoCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var appliedResults = new List<(bool Manual, UpdateCheckStatus Status)>();

        Task StartCheck(bool manual, long gen, CancellationTokenSource checkCts) => RunTrackedAsync(
            state,
            checkCts,
            () => TrayApp.RunUpdateCheckAsync(
                isExiting: () => false,
                shutdown: shutdown,
                getSettings: () => settings,
                isInstalling: () => false,
                checkAsync: async (_, token) =>
                {
                    if (!manual)
                    {
                        autoStarted.TrySetResult();
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        catch (OperationCanceledException)
                        {
                            autoCanceled.TrySetResult();
                            throw;
                        }
                    }
                    return UpdateCheckResult.UpToDate();
                },
                onChecked: result =>
                {
                    if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                    appliedResults.Add((manual, result.Status));
                },
                manual: manual,
                checkToken: checkCts.Token));

        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        var autoTask = state.ActiveTask;
        long genAfterAuto = Interlocked.Read(ref state.Generation);
        await autoStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Timer horário (supersede: false) não interrompe nem avança geração enquanto uma busca está rodando.
        Assert.False(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: false, (g, c) => StartCheck(false, g, c)));
        Assert.Equal(genAfterAuto, Interlocked.Read(ref state.Generation));

        // Clique manual (supersede: true) cancela a busca automática e conclui imediatamente.
        Assert.True(TrayApp.TryStartUpdateCheck(state.Lock, ref state.ActiveTask, ref state.Generation, ref state.ActiveCts, () => false, supersede: true, (g, c) => StartCheck(true, g, c)));
        var manualTask = state.ActiveTask;

        await autoCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(autoTask, manualTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(appliedResults);
        Assert.Equal((true, UpdateCheckStatus.UpToDate), appliedResults[0]);
        Assert.Null(state.ActiveCts);
    }

    [Fact]
    public async Task UpdateCheck_ignora_callbacks_enfileirados_antes_do_cancelamento()
    {
        using var shutdown = new CancellationTokenSource();
        var state = new UpdateCheckTestState();

        var settings = new Settings(CheckUpdates: true, UpdateBeta: false, LastUpdateCheck: null);
        UpdateInfo? currentUpdate = null;
        var uiState = UpdateUiState.Idle();
        bool balloonShown = false;
        var uiQueue = new List<Action>();

        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 10, null, "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");

        // Simula uma verificação que enfileira OnUpdateChecking e OnUpdateChecked na UI antes de ser invalidada.
        Assert.True(TrayApp.TryStartUpdateCheck(
            state.Lock,
            ref state.ActiveTask,
            ref state.Generation,
            ref state.ActiveCts,
            isBlocked: () => false,
            supersede: false,
            startCheck: (gen, checkCts) => RunTrackedAsync(
                state,
                checkCts,
                () => TrayApp.RunUpdateCheckAsync(
                    isExiting: () => false,
                    shutdown: shutdown,
                    getSettings: () => settings,
                    isInstalling: () => false,
                    checkAsync: (_, _) => Task.FromResult(UpdateCheckResult.Available(info)),
                    onChecking: () => uiQueue.Add(() =>
                    {
                        if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                        uiState = UpdateUiState.Checking();
                    }),
                    onChecked: result => uiQueue.Add(() =>
                    {
                        if (!TrayApp.IsCurrentUpdateCheckGeneration(gen, ref state.Generation)) return;
                        var applied = TrayApp.ApplyUpdateCheckResult(settings, result, new DateTime(2026, 11, 18, 12, 0, 0), "0.3.0", manual: false, currentUpdate);
                        currentUpdate = applied.NextUpdate;
                        uiState = applied.UiState;
                        if (applied.SettingsChanged) settings = applied.NextSettings;
                        if (applied.NotifyBalloon) balloonShown = true;
                    }),
                    manual: false,
                    checkToken: checkCts.Token))));

        await state.ActiveTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, uiQueue.Count);

        // Antes dos callbacks rodarem na thread da UI, o usuário desliga CheckUpdates.
        TrayApp.InvalidateUpdateCheck(state.Lock, ref state.Generation, ref state.ActiveCts);
        var change = TrayApp.PrepareUpdateSettingsChange(settings, settings with { CheckUpdates = false }, installing: false, currentUpdate, uiState);
        settings = change.AdjustedNext;
        currentUpdate = change.NextUpdate;
        uiState = change.NextUiState;

        // Agora a fila da UI drena os callbacks obsoletos: ambos devem ser descartados pela geração.
        foreach (var callback in uiQueue) callback();

        Assert.Equal(UpdateUiKind.Disabled, uiState.Kind);
        Assert.Null(currentUpdate);
        Assert.Null(settings.LastUpdateCheck);
        Assert.False(balloonShown);
    }

    [Fact]
    public async Task RunUpdateCheckAsync_tolera_shutdown_descartado_com_checkToken_ativo()
    {
        var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        shutdown.Dispose();
        using var checkCts = new CancellationTokenSource();

        int checks = 0;
        int calledCheck = 0;

        await TrayApp.RunUpdateCheckAsync(
            isExiting: () => Interlocked.Increment(ref checks) > 1,
            shutdown: shutdown,
            getSettings: () => new Settings(CheckUpdates: true, LastUpdateCheck: null),
            isInstalling: () => false,
            checkAsync: (_, _) =>
            {
                Interlocked.Increment(ref calledCheck);
                return Task.FromResult(UpdateCheckResult.UpToDate());
            },
            onChecked: _ => { },
            checkToken: checkCts.Token);

        Assert.Equal(0, calledCheck);
    }

    private static async Task RunTrackedAsync(
        UpdateCheckTestState state,
        CancellationTokenSource checkCts,
        Func<Task> body)
    {
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            TrayApp.ReleaseUpdateCheckCts(state.Lock, ref state.ActiveCts, checkCts);
        }
    }

    [Fact]
    public void InitialUpdateState_mostra_Idle_antes_da_primeira_verificacao_e_Disabled_quando_desligado()
    {
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.Equal(UpdateUiKind.Idle, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: null), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.Idle, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: agora.AddDays(-2)), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.UpToDate, TrayApp.InitialUpdateState(new Settings(CheckUpdates: true, LastUpdateCheck: agora.AddHours(-2)), agora, "0.2.0").Kind);
        Assert.Equal(UpdateUiKind.Disabled, TrayApp.InitialUpdateState(new Settings(CheckUpdates: false, LastUpdateCheck: null), agora, "0.2.0").Kind);
    }

    [Fact]
    public void WaitTask_e_ShouldDisposeShutdown_respeitam_orcamento_e_instalacao_ativa()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool drained = TrayApp.WaitTask(tcs.Task, timeoutMs: 80);
        sw.Stop();

        Assert.False(drained);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"WaitTask ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");

        tcs.SetResult();
        Assert.True(TrayApp.WaitTask(tcs.Task, timeoutMs: 2000));

        Assert.True(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: false, updateCheckDrained: true, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: false, installDrained: true));
        Assert.False(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: false));
    }

    [Fact]
    public async Task RunInstallUpdateAsync_bloqueia_reentrancia_na_confirmacao_e_preserva_update_nas_configuracoes()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        bool installing = false;
        int confirmCalls = 0, downloadCalls = 0;
        List<bool> refreshStates = [];
        UpdateInfo? updateAfterSettingsChange = null;

        await TrayApp.RunInstallUpdateAsync(
            info,
            isExiting: () => false,
            getInstalling: () => installing,
            setInstalling: v => installing = v,
            refreshUi: () => refreshStates.Add(installing),
            confirm: () =>
            {
                confirmCalls++;
                Assert.True(installing);

                // Tentativa reentrante enquanto o diálogo modal está aberto retorna imediatamente.
                var reentrant = TrayApp.RunInstallUpdateAsync(
                    info,
                    isExiting: () => false,
                    getInstalling: () => installing,
                    setInstalling: v => installing = v,
                    refreshUi: () => refreshStates.Add(installing),
                    confirm: () => { confirmCalls++; return true; },
                    getShutdownToken: () => CancellationToken.None,
                    onDownloadStart: () => { },
                    downloadAsync: (_, _) => { downloadCalls++; return Task.FromResult(new DownloadResult(null, "erro")); },
                    startInstaller: _ => true,
                    onExit: () => { },
                    onError: _ => { });
                Assert.True(reentrant.IsCompletedSuccessfully);

                // Troca de configurações durante a confirmação observa installing == true e preserva _update.
                var prev = new Settings(CheckUpdates: true, UpdateBeta: false);
                var change = TrayApp.PrepareUpdateSettingsChange(prev, prev with { CheckUpdates = false }, installing, info, UpdateUiState.Available(info));
                updateAfterSettingsChange = change.NextUpdate;

                return false; // usuário cancela o diálogo
            },
            getShutdownToken: () => CancellationToken.None,
            onDownloadStart: () => { },
            downloadAsync: (_, _) => { downloadCalls++; return Task.FromResult(new DownloadResult(null, "erro")); },
            startInstaller: _ => true,
            onExit: () => { },
            onError: _ => { });

        Assert.Equal(1, confirmCalls);
        Assert.Equal(0, downloadCalls);
        Assert.Same(info, updateAfterSettingsChange);
        Assert.False(installing);
        Assert.Equal([true, false], refreshStates);
    }

    [Fact]
    public async Task RunInstallUpdateAsync_drena_no_encerramento_e_permite_descartar_shutdown()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var shutdown = new CancellationTokenSource();
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool exiting = false, installing = false, onExitCalled = false, onErrorCalled = false;

        var installTask = TrayApp.RunInstallUpdateAsync(
            info,
            isExiting: () => exiting,
            getInstalling: () => installing,
            setInstalling: v => installing = v,
            refreshUi: () => { },
            confirm: () => true,
            getShutdownToken: () => shutdown.Token,
            onDownloadStart: () => { },
            downloadAsync: async (_, token) =>
            {
                downloadStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new DownloadResult(null, "cancelado");
            },
            startInstaller: _ => true,
            onExit: () => onExitCalled = true,
            onError: _ => onErrorCalled = true);

        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        exiting = true;
        shutdown.Cancel();

        bool installDrained = TrayApp.WaitTask(installTask, BackgroundTimers.ShutdownDrainTimeoutMs);
        Assert.True(installDrained);
        Assert.True(TrayApp.ShouldDisposeShutdown(timersDrained: true, updateCheckDrained: true, installDrained: installDrained));
        Assert.False(installing);
        Assert.False(onExitCalled);
        Assert.False(onErrorCalled);
    }

    [Fact]
    public void SettingsPage_ShowUpdate_desabilita_e_reabilita_botoes_conforme_installing()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var pagina = new SettingsPage(_ => null, _ => { });

        pagina.ShowUpdate(UpdateUiState.Available(info), installing: true);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.False(pagina.CheckNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.Available(info), installing: false);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.True(pagina.CheckNow.Enabled);
    }

    [Fact]
    public void SettingsPage_ShowUpdate_usa_fallbacks_e_mantem_progresso_visivel_em_downloading()
    {
        var info = new UpdateInfo(AppVersion.Parse("0.4.0")!, "v0.4.0",
            "https://github.com/playertwo1/thermobook/releases/download/v0.4.0/ThermoBook-Setup-0.4.0.exe",
            "ThermoBook-Setup-0.4.0.exe", 1024, new string('a', 64),
            "https://github.com/playertwo1/thermobook/releases/tag/v0.4.0");
        using var pagina = new SettingsPage(_ => null, _ => { });

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.Available));
        Assert.Equal("Nova versão disponível.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.False(pagina.UpdateProgress.Visible);
        Assert.Equal(0, pagina.UpdateProgress.Percent);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.CheckFailed, Error: "   "));
        Assert.Equal("Não foi possível verificar atualizações.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.InstallFailed, Error: "\t "));
        Assert.Equal("Não foi possível instalar a atualização.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(new UpdateUiState(UpdateUiKind.Downloading, ProgressPercent: 25));
        Assert.Equal("Baixando atualização... 25%", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(25, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 25%...", pagina.UpdateNow.Text);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        int visibleChanges = 0;
        pagina.UpdateProgress.VisibleChanged += (_, _) => visibleChanges++;
        pagina.ShowUpdate(UpdateUiState.Downloading(info, 80));
        Assert.Equal(0, visibleChanges);
        Assert.Equal("Versão 0.4.0 disponível · Baixando atualização... 80%", pagina.UpdateStatus.Text);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(80, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 80%...", pagina.UpdateNow.Text);

        // Valor desconhecido não lança exceção nem altera os controles atuais.
        pagina.ShowUpdate(new UpdateUiState((UpdateUiKind)999));
        Assert.Equal("Versão 0.4.0 disponível · Baixando atualização... 80%", pagina.UpdateStatus.Text);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(80, pagina.UpdateProgress.Percent);
        Assert.Equal("Baixando 80%...", pagina.UpdateNow.Text);
    }
}

public class ConsolidatedIntegrationTests
{
    [Fact]
    public void WmiSessions_ActiveError_por_SensorDemand_filtra_GpuMemory_e_Disk_separadamente()
    {
        var sessions = new SensorService.WmiSessions();
        sessions.GpuMemory.RecordComError();
        sessions.Disk.RecordManagementError(System.Management.ManagementStatus.Timedout);

        Assert.Null(sessions.ActiveError(SensorDemand.None));
        Assert.Null(sessions.ActiveError(SensorDemand.ActiveCadence));

        var diskOnly = sessions.ActiveError(SensorDemand.ActiveCadence | SensorDemand.Disk);
        Assert.NotNull(diskOnly);
        Assert.Contains("disco", diskOnly);
        Assert.DoesNotContain("memória da GPU", diskOnly);

        var gpuMemOnly = sessions.ActiveError(SensorDemand.ActiveCadence | SensorDemand.GpuMemory);
        Assert.NotNull(gpuMemOnly);
        Assert.Contains("memória da GPU", gpuMemOnly);
        Assert.DoesNotContain("disco", gpuMemOnly);

        var all = sessions.ActiveError(SensorDemand.All);
        Assert.NotNull(all);
        Assert.Contains("memória da GPU", all);
        Assert.Contains("disco", all);
    }

    [Fact]
    public void SensorService_com_demanda_e_cancelamento_respeita_NvidiaTemp_e_encerra_ao_cancelar()
    {
        int nvmlReads = 0;
        using var readStarted = new ManualResetEventSlim(false);
        using var tokenCanceled = new ManualResetEventSlim(false);
        var nvml = new CountingNvmlApi(() => { Interlocked.Increment(ref nvmlReads); return 61; });
        var nvidia = new NvidiaSensor(() => nvml);

        var service = new SensorService(
            readSnapshot: (demand, ct) =>
            {
                if (demand.HasFlag(SensorDemand.NvidiaTemp))
                {
                    readStarted.Set();
                    ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
                    if (ct.IsCancellationRequested)
                    {
                        tokenCanceled.Set();
                        ct.ThrowIfCancellationRequested();
                    }
                }
                return new Snapshot(10, 2.0, 100, 5, 5, 0, 0, 4, 16, 0, 0, 0, 100, [50]);
            },
            nvidia: nvidia,
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence | SensorDemand.Disk);

        // Sem NvidiaTemp, NVML não é lida.
        Assert.True(SpinWait.SpinUntil(() => service.Latest is not null, TimeSpan.FromSeconds(10)));
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
        Assert.Null(service.Latest!.GpuTemp);

        // Ao ativar NvidiaTemp, a thread acorda e recebe o CancellationToken que é cancelado em Dispose().
        service.SetDemand(SensorDemand.All);
        Assert.True(readStarted.Wait(TimeSpan.FromSeconds(10)));

        service.Dispose();
        Assert.True(tokenCanceled.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
    }

    [Fact]
    public void TrayApp_PrepareTrayText_com_Snapshot_combina_leituras_anulaveis_erro_WMI_e_deduplicacao()
    {
        string? shownStatus = null;
        string? shownTip = null;
        var missing = new Snapshot(15, 2.1, 100, 8, 8, 0, 0, 0, 0, 0, 0, 0, 0, []);

        var first = TrayApp.PrepareTrayText(missing, "Equilibrado", "Erro WMI simulado", ref shownStatus, ref shownTip);
        Assert.True(first.StatusChanged);
        Assert.True(first.TipChanged);
        Assert.Contains("--", first.Summary);
        Assert.Contains("Erro WMI", first.Summary);
        Assert.Contains("Aviso: erro nos sensores", first.Tip);

        var same = TrayApp.PrepareTrayText(missing, "Equilibrado", "Erro WMI simulado", ref shownStatus, ref shownTip);
        Assert.False(same.StatusChanged);
        Assert.False(same.TipChanged);

        var recovered = TrayApp.PrepareTrayText(missing with { Temps = [58], RamUsed = 8e9, RamTotal = 16e9 }, "Equilibrado", null, ref shownStatus, ref shownTip);
        Assert.True(recovered.StatusChanged);
        Assert.True(recovered.TipChanged);
        Assert.DoesNotContain("Erro WMI", recovered.Summary);
        Assert.Contains("58 °C", recovered.Summary);
        Assert.Contains("RAM 50%", recovered.Summary);
    }

    [Fact]
    public void SensorService_SnapshotUpdated_respeita_SensorDemand_sem_ler_NVML_quando_desligado()
    {
        int nvmlReads = 0;
        var nvml = new CountingNvmlApi(() => { Interlocked.Increment(ref nvmlReads); return 64; });
        var nvidia = new NvidiaSensor(() => nvml);
        using var firstEvent = new ManualResetEventSlim(false);
        Snapshot? received = null;

        using var service = new SensorService(
            readSnapshot: (SensorDemand _, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return new Snapshot(12, 2.0, 100, 4, 4, 0, 0, 4e9, 16e9, 0, 0, 0, 100e9, [52]);
            },
            nvidia: nvidia,
            joinTimeoutMs: 5000,
            initialDemand: SensorDemand.ActiveCadence | SensorDemand.Disk,
            onSnapshot: snap =>
            {
                received = snap;
                firstEvent.Set();
            });

        Assert.True(firstEvent.Wait(TimeSpan.FromSeconds(10)));
        Assert.NotNull(received);
        Assert.Null(received!.GpuTemp);
        Assert.Equal(0, Volatile.Read(ref nvmlReads));
    }

    [Fact]
    public void MainForm_GraphAccessible_calcula_resumo_sob_demanda_sem_formatar_no_Render()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        Assert.Equal(0, form.TotalGraphSummaryFormats);

        form.Push(new Snapshot(35, 2.8, 100, 10, 10, 0, 1e9, 12e9, 32e9, 15, 1e6, 2e6, 300e9, [61, 59]));
        form.Push(new Snapshot(48, 3.1, 105, 18, 18, 0, 2e9, 14e9, 32e9, 22, 1e6, 2e6, 300e9, [67, 64]));
        Assert.Equal(0, form.TotalGraphSummaryFormats);

        string? name = form.TempGraph.AccessibilityObject.Name;
        Assert.Equal(1, form.TotalGraphSummaryFormats);
        Assert.Contains("Gráfico de Temperatura", name);
        Assert.Contains("atual 67 °C", name);

        string? desc = form.TempGraph.AccessibilityObject.Description;
        Assert.Equal(2, form.TotalGraphSummaryFormats);
        Assert.Contains("mínimo 61 °C", desc);
        Assert.Contains("máximo 67 °C", desc);

        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        form.SetDayMode(true);
        form.ApplyDay([new(now.AddMinutes(-5), 52, 20, 10, 40), new(now, 71, 55, 12, 45)], now);
        Assert.Equal(2, form.TotalGraphSummaryFormats);

        string? dayVal = form.TempGraph.AccessibilityObject.Value;
        Assert.Equal(3, form.TotalGraphSummaryFormats);
        Assert.Contains("últimas 24 horas", dayVal);
        Assert.Contains("mínimo 52 °C", dayVal);
        Assert.Contains("máximo 71 °C", dayVal);
    }

    [Fact]
    public void MainForm_UpdateStatusBar_so_atualiza_tooltip_quando_mensagem_de_erro_muda()
    {
        string? applied = null;
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, null));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, "Falha WMI"));
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, "Falha WMI"));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, "Timeout WMI"));
        Assert.True(MainForm.ShouldUpdateToolTip(ref applied, null));
        Assert.False(MainForm.ShouldUpdateToolTip(ref applied, null));

        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        form.Push(new Snapshot(30, 2.5, 100, 10, 10, 0, 1e9, 10e9, 32e9, 5, 0, 0, 300e9, [55]));
        form.Push(new Snapshot(32, 2.6, 100, 12, 12, 0, 1e9, 10e9, 32e9, 6, 0, 0, 300e9, [56]));
        Assert.Equal(0, form.StatusToolTipUpdateCount);

        form.SetSensorError("Falha WMI");
        Assert.Equal(1, form.StatusToolTipUpdateCount);
        Assert.Equal("Falha WMI", form.StatusToolTip);

        form.Push(new Snapshot(34, 2.7, 100, 14, 14, 0, 1e9, 10e9, 32e9, 7, 0, 0, 300e9, [57]));
        form.SetSensorError("Falha WMI");
        Assert.Equal(1, form.StatusToolTipUpdateCount);

        form.SetSensorError("Outro erro WMI");
        Assert.Equal(2, form.StatusToolTipUpdateCount);
        Assert.Equal("Outro erro WMI", form.StatusToolTip);

        form.SetSensorError(null);
        Assert.Equal(3, form.StatusToolTipUpdateCount);
        Assert.True(string.IsNullOrEmpty(form.StatusToolTip));

        form.Push(new Snapshot(36, 2.8, 100, 15, 15, 0, 1e9, 10e9, 32e9, 8, 0, 0, 300e9, [58]));
        Assert.Equal(3, form.StatusToolTipUpdateCount);
    }

    [Fact]
    public void MainForm_DecimateDaySegment_preserva_picos_min_max_e_limita_vertices_a_duas_vezes_a_largura()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        var from = now.AddHours(-24);
        const float width = 300f;
        const float height = 100f;
        const double min = 30, max = 100;

        static float ExpectedY(double v) => (float)(height - 1 - Math.Clamp((v - min) / (max - min), 0, 1) * (height - 3));

        // 1.440 pontos (1 por minuto) com picos globais e picos locais na mesma coluna de pixel.
        var segment = new List<(DateTime Time, double Value)>(1440);
        for (int m = 0; m < 1440; m++)
        {
            double v = 55 + 10 * Math.Sin(m / 30.0);
            if (m == 200) v = 31; // mínimo global
            if (m == 201) v = 99; // máximo global na mesma coluna de pixel (~col 41)
            if (m == 720) v = 95; // pico local antes do vale
            if (m == 722) v = 35; // vale local depois do pico na mesma coluna (~col 150)
            segment.Add((from.AddMinutes(m), v));
        }

        var buckets = Array.Empty<MainForm.DayBucket>();
        var output = Array.Empty<PointF>();
        int count = MainForm.DecimateDaySegment(segment, from, width, height, min, max, ref buckets, ref output);

        Assert.InRange(count, 2, (int)(2 * width));
        Assert.Equal(count, output.Length);

        float globalMaxY = ExpectedY(99);
        float globalMinY = ExpectedY(31);
        Assert.Contains(output, p => Math.Abs(p.Y - globalMaxY) < 0.01f);
        Assert.Contains(output, p => Math.Abs(p.Y - globalMinY) < 0.01f);

        // Verifica preservação do pico/vale por coluna e ordem cronológica (min antes de max em col 41; max antes de min em col 150).
        int idxGlobalMin = Array.FindIndex(output, p => Math.Abs(p.Y - globalMinY) < 0.01f);
        int idxGlobalMax = Array.FindIndex(output, p => Math.Abs(p.Y - globalMaxY) < 0.01f);
        Assert.True(idxGlobalMin < idxGlobalMax);

        float localPeakY = ExpectedY(95);
        float localTroughY = ExpectedY(35);
        int idxLocalPeak = Array.FindIndex(output, p => Math.Abs(p.Y - localPeakY) < 0.01f);
        int idxLocalTrough = Array.FindIndex(output, p => Math.Abs(p.Y - localTroughY) < 0.01f);
        Assert.True(idxLocalPeak >= 0 && idxLocalTrough >= 0 && idxLocalPeak < idxLocalTrough);

        // Segmento de 1 ponto permanece com 1 ponto.
        int singleCount = MainForm.DecimateDaySegment([(now, 60)], from, width, height, min, max, ref buckets, ref output);
        Assert.Equal(1, singleCount);
        Assert.Single(output);
    }

    [Fact]
    public void MainForm_buffers_do_grafico_ao_vivo_e_24h_reutilizam_arrays_sem_alocar_em_regime_estavel()
    {
        var history = Enumerable.Range(0, 60).Select(i => 40.0 + i * 0.5).ToList();
        var liveLine = new PointF[history.Count];
        var livePoly = new PointF[history.Count + 2];

        // Aquecimento
        MainForm.FillLiveBuffers(history, 300f, 100f, 30, 100, liveLine, livePoly);

        long liveBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
            MainForm.FillLiveBuffers(history, 300f, 100f, 30, 100, liveLine, livePoly);
        long liveAllocated = GC.GetAllocatedBytesForCurrentThread() - liveBefore;
        Assert.Equal(0, liveAllocated);

        var now = new DateTime(2026, 11, 18, 12, 0, 0);
        var from = now.AddHours(-24);
        var daySeg = Enumerable.Range(0, 1440).Select(m => (from.AddMinutes(m), 50.0 + (m % 20))).ToList();
        var buckets = Array.Empty<MainForm.DayBucket>();
        var dayOut = Array.Empty<PointF>();

        // Aquecimento
        int count = MainForm.DecimateDaySegment(daySeg, from, 300f, 100f, 30, 100, ref buckets, ref dayOut);
        Assert.True(count > 0 && count <= 600);

        long dayBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
            MainForm.DecimateDaySegment(daySeg, from, 300f, 100f, 30, 100, ref buckets, ref dayOut);
        long dayAllocated = GC.GetAllocatedBytesForCurrentThread() - dayBefore;
        Assert.Equal(0, dayAllocated);
    }

    [Fact]
    public void TrayApp_PlanTickDispatch_pula_pill_e_flyout_sem_mudanca_e_sincroniza_pill_ao_ficar_visivel()
    {
        static Snapshot Snap(double temp) =>
            new(25, 2.5, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [temp]);

        Snapshot? lastPushed = null;
        Snapshot? lastPill = null;
        string? lastError = null;

        // Sem snapshot e sem erro: nada dispara.
        var empty = TrayApp.PlanTickDispatch(null, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, empty);

        // Sem snapshot, erro novo: atualiza ícone e erro do flyout uma única vez.
        var firstErr = TrayApp.PlanTickDispatch(null, "WMI falhou", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(firstErr.UpdateIcon);
        Assert.True(firstErr.UpdateFlyoutError);
        var sameErr = TrayApp.PlanTickDispatch(null, "WMI falhou", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, sameErr);

        // Snapshot novo com pílula visível: atualiza painel, pílula e flyout.
        var s1 = Snap(60);
        var d1 = TrayApp.PlanTickDispatch(s1, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(d1.UpdateIcon);
        Assert.True(d1.PushPanel);
        Assert.True(d1.PushPill);
        Assert.True(d1.UpdateFlyout);

        // Mesmo snapshot e mesmo erro: pula painel, pílula e flyout.
        var dSame = TrayApp.PlanTickDispatch(s1, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, dSame);

        // Mesmo snapshot mas erro mudou: atualiza ícone e flyout, mantendo painel e pílula parados.
        var dErrChange = TrayApp.PlanTickDispatch(s1, "Erro novo", pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(dErrChange.UpdateIcon);
        Assert.False(dErrChange.PushPanel);
        Assert.False(dErrChange.PushPill);
        Assert.True(dErrChange.UpdateFlyout);

        // Snapshot novo com pílula oculta: pula a pílula.
        var s2 = Snap(68);
        var dHidden = TrayApp.PlanTickDispatch(s2, null, pillVisible: false, ref lastPushed, ref lastPill, ref lastError);
        Assert.True(dHidden.PushPanel);
        Assert.False(dHidden.PushPill);
        Assert.True(dHidden.UpdateFlyout);

        // Pílula volta a ficar visível com o mesmo snapshot s2: sincroniza a pílula imediatamente sem repetir painel nem flyout.
        var dShown = TrayApp.PlanTickDispatch(s2, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.False(dShown.UpdateIcon);
        Assert.False(dShown.PushPanel);
        Assert.True(dShown.PushPill);
        Assert.False(dShown.UpdateFlyout);

        // Tick seguinte com s2 ainda igual e pílula já sincronizada: nada dispara.
        var dAfterShown = TrayApp.PlanTickDispatch(s2, null, pillVisible: true, ref lastPushed, ref lastPill, ref lastError);
        Assert.Equal(default, dAfterShown);
    }

    [Fact]
    public void PillFlyout_NeedsRefresh_so_dispara_quando_dados_ou_estado_mudam()
    {
        var s1 = new Snapshot(20, 2.4, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [58]);
        var s2 = new Snapshot(22, 2.4, 100, 10, 10, 0, 0, 8e9, 32e9, 5, 0, 0, 200e9, [59]);
        var top1 = TopApps.Empty;
        var top2 = new TopApps([new("chrome", 12, 500_000_000, 0)], [], []);
        var frio = PowerService.ModeByName("Frio");
        var alto = PowerService.ModeByName("Alto");

        Assert.True(PillFlyout.NeedsRefresh(false, s1, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.False(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s2, s1, null, null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, "WMI", null, top1, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top2, top1, frio, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, alto, frio, false, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, true, false, false, false));
        Assert.True(PillFlyout.NeedsRefresh(true, s1, s1, null, null, top1, top1, frio, frio, false, false, true, false));
    }

    private sealed class CountingNvmlApi(Func<uint> readTemp) : INvmlApi
    {
        private int _disposeCalls;
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);
        public int Init() => 0;
        public int DeviceCount(out uint count) { count = 1; return 0; }
        public int Temperature(uint index, out uint celsius) { celsius = readTemp(); return 0; }
        public void Dispose() => Interlocked.Increment(ref _disposeCalls);
    }
}

public class UiDispatchTests
{
    [Fact]
    public void Post_ignora_quando_shouldSkip_retorna_true_antes_do_despacho()
    {
        using var control = new Control();
        _ = control.Handle;
        int checks = 0;
        bool ran = false;

        control.Post(() => ran = true, () => { checks++; return true; });
        Application.DoEvents();

        Assert.False(ran);
        Assert.Equal(1, checks);
    }

    [Fact]
    public void Post_ignora_quando_controle_nao_tem_handle_criado()
    {
        using var control = new Control();
        bool ran = false;

        Assert.False(control.IsHandleCreated);
        control.Post(() => ran = true);
        Application.DoEvents();

        Assert.False(ran);
        Assert.False(control.IsHandleCreated);
    }

    [Fact]
    public void Post_ignora_quando_controle_foi_descartado()
    {
        var control = new Control();
        _ = control.Handle;
        control.Dispose();
        bool ran = false;

        Assert.True(control.IsDisposed);
        control.Post(() => ran = true);
        Application.DoEvents();

        Assert.False(ran);
    }

    [Fact]
    public void Post_ignora_no_callback_quando_shouldSkip_muda_para_true_apos_enfileirar()
    {
        using var control = new Control();
        _ = control.Handle;
        bool skip = false;
        int checks = 0;
        bool ran = false;

        control.Post(() => ran = true, () => { checks++; return skip; });
        Assert.Equal(1, checks);
        Assert.False(ran);

        skip = true;
        Application.DoEvents();

        Assert.Equal(2, checks);
        Assert.False(ran);
    }

    [Fact]
    public void Post_executa_acao_em_fluxo_normal()
    {
        using var control = new Control();
        _ = control.Handle;
        bool ran = false;
        int checks = 0;
        bool ranWithPredicate = false;

        control.Post(() => ran = true);
        control.Post(() => ranWithPredicate = true, () => { checks++; return false; });
        Application.DoEvents();

        Assert.True(ran);
        Assert.True(ranWithPredicate);
        Assert.Equal(2, checks);
    }
}

public class PillFlyoutAndProcessSamplerTests
{
    private static void InvokeControlMethod(Control control, string methodName, params object[] args) =>
        typeof(Control).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(control, args);

    private static void InvokeFlyoutTimerTick(PillFlyout flyout, string fieldName)
    {
        var timer = (System.Windows.Forms.Timer)typeof(PillFlyout)
            .GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(flyout)!;
        typeof(System.Windows.Forms.Timer)
            .GetMethod("OnTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(timer, [EventArgs.Empty]);
    }

    [Fact]
    public void PillFlyout_descartado_antes_da_PillForm_nao_chama_Hide_nem_lanca_excecao()
    {
        int reads = 0;
        using var pill = new PillForm();
        pill.Show();
        var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; });
        var flyout = new PillFlyout(pill, sampler);

        int activityEvents = 0;
        flyout.ActivityChanged += () => activityEvents++;

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.True(flyout.IsActive);
        Assert.Equal(1, activityEvents);

        // Descarta o flyout antes da pílula, reproduzindo a ordem de TrayApp.ExitThreadCore().
        flyout.Dispose();
        activityEvents = 0;

        pill.Hide();
        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        InvokeControlMethod(pill, "OnMouseLeave", EventArgs.Empty);
        InvokeControlMethod(pill, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        pill.Dispose();

        var snap = new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]);
        flyout.Update(snap);
        flyout.UpdateError("erro");
        flyout.Dispose();

        Assert.Equal(0, activityEvents);
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public void PillFlyout_hover_curto_nao_inicia_ProcessSampler_mas_mantem_IsActive_no_aquecimento()
    {
        int reads = 0;
        using var pill = new PillForm();
        pill.Show();
        using var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; });
        using var flyout = new PillFlyout(pill, sampler);
        flyout.Update(new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]));

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.True(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));

        InvokeControlMethod(pill, "OnMouseLeave", EventArgs.Empty);
        Assert.False(flyout.IsActive);
        Assert.False(flyout.IsVisible);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public void PillFlyout_abrir_apos_timer_de_hover_inicia_ProcessSampler()
    {
        int reads = 0;
        using var sampled = new ManualResetEventSlim(false);
        using var pill = new PillForm();
        pill.Show();
        using var sampler = new ProcessSampler(() =>
        {
            Interlocked.Increment(ref reads);
            sampled.Set();
            return [];
        });
        using var flyout = new PillFlyout(pill, sampler);
        flyout.Update(new Snapshot(15, 2.2, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e5, 1e5, 100e9, [55]));

        InvokeControlMethod(pill, "OnMouseEnter", EventArgs.Empty);
        Assert.False(sampler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref reads));

        InvokeFlyoutTimerTick(flyout, "_show");
        Assert.True(flyout.IsVisible);
        Assert.True(sampler.IsRunning);
        Assert.True(sampled.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(Volatile.Read(ref reads) >= 1);
    }

    [Fact]
    public void ProcessSampler_Start_apos_Dispose_nao_cria_nem_agenda_timer()
    {
        int reads = 0;
        var sampler = new ProcessSampler(() => { Interlocked.Increment(ref reads); return []; }, periodMs: 20);
        sampler.Dispose();

        sampler.Start();
        Assert.False(sampler.IsRunning);
        Thread.Sleep(60);
        Assert.Equal(0, Volatile.Read(ref reads));
    }

    [Fact]
    public async Task ProcessSampler_Dispose_aguarda_callback_ativo_dentro_do_prazo()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var disposeStarted = new ManualResetEventSlim(false);

        var sampler = new ProcessSampler(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
            return [];
        }, disposeDrainTimeoutMs: 10_000, periodMs: 50);

        try
        {
            sampler.Start();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var disposeTask = Task.Factory.StartNew(() =>
            {
                disposeStarted.Set();
                return sampler.Dispose(10_000);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.True(disposeStarted.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(50);
            Assert.False(disposeTask.IsCompleted);

            release.Set();
            Assert.True(await disposeTask.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(sampler.IsRunning);
        }
        finally
        {
            release.Set();
            sampler.Dispose();
        }
    }

    [Fact]
    public void ProcessSampler_Dispose_retorna_falso_sem_travar_quando_callback_excede_limite()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var sampler = new ProcessSampler(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(15));
            return [];
        }, disposeDrainTimeoutMs: 120, periodMs: 50);

        try
        {
            sampler.Start();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool drained = sampler.Dispose(120);
            sw.Stop();

            Assert.False(drained);
            Assert.False(sampler.IsRunning);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Dispose ultrapassou o limite esperado: {sw.ElapsedMilliseconds} ms");
        }
        finally
        {
            release.Set();
        }

        // Dá tempo para o callback tardio concluir e sinalizar o evento sem lançar ObjectDisposedException.
        Thread.Sleep(50);
    }
}

public class SystemActivityMonitorTests
{
    private sealed class CountingNvmlApi : INvmlApi
    {
        public int TemperatureCalls;

        public int Init() => 0;

        public int DeviceCount(out uint count)
        {
            count = 1;
            return 0;
        }

        public int Temperature(uint index, out uint celsius)
        {
            Interlocked.Increment(ref TemperatureCalls);
            celsius = 62;
            return 0;
        }

        public void Dispose() { }
    }

    [Fact]
    public void SystemActivityPolicy_transicoes_de_tela_bloqueio_e_suspensao_sobrepostas()
    {
        var policy = new SystemActivityPolicy();
        Assert.Equal(SystemActivityMode.Active, policy.Mode);
        Assert.False(policy.DisplayOff);
        Assert.False(policy.SessionLocked);
        Assert.False(policy.Suspended);

        // Tela desligada -> Idle; tela religada -> Active.
        Assert.True(policy.SetDisplayOff(true, out var prev, out var curr));
        Assert.Equal(SystemActivityMode.Active, prev);
        Assert.Equal(SystemActivityMode.Idle, curr);
        Assert.True(policy.DisplayOff);

        Assert.True(policy.SetDisplayOff(false, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, prev);
        Assert.Equal(SystemActivityMode.Active, curr);

        // Sessão bloqueada -> Idle; monitor desligar e religar na tela de bloqueio mantém Idle até desbloquear.
        Assert.True(policy.SetSessionLocked(true, out prev, out curr));
        Assert.Equal(SystemActivityMode.Active, prev);
        Assert.Equal(SystemActivityMode.Idle, curr);

        Assert.False(policy.SetDisplayOff(true, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, curr);

        Assert.False(policy.SetDisplayOff(false, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, curr);
        Assert.True(policy.SessionLocked);

        Assert.True(policy.SetSessionLocked(false, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, prev);
        Assert.Equal(SystemActivityMode.Active, curr);

        // Suspensão sobrepõe tela desligada e bloqueio; ao acordar ainda bloqueado volta para Idle, não Active.
        Assert.True(policy.SetSessionLocked(true, out _, out _));
        Assert.True(policy.SetSuspended(true, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, prev);
        Assert.Equal(SystemActivityMode.Suspended, curr);

        // Mudanças de tela enquanto suspenso não tiram de Suspended.
        Assert.False(policy.SetDisplayOff(true, out _, out curr));
        Assert.Equal(SystemActivityMode.Suspended, curr);
        Assert.False(policy.SetDisplayOff(false, out _, out curr));
        Assert.Equal(SystemActivityMode.Suspended, curr);

        // Acorda da suspensão mas sessão segue bloqueada -> Idle.
        Assert.True(policy.SetSuspended(false, out prev, out curr));
        Assert.Equal(SystemActivityMode.Suspended, prev);
        Assert.Equal(SystemActivityMode.Idle, curr);

        // Desbloqueio final -> Active.
        Assert.True(policy.SetSessionLocked(false, out prev, out curr));
        Assert.Equal(SystemActivityMode.Idle, prev);
        Assert.Equal(SystemActivityMode.Active, curr);

        // Mapeamentos auxiliares de tela e troca de sessão.
        Assert.True(SystemActivityPolicy.IsDisplayOffState(0));
        Assert.False(SystemActivityPolicy.IsDisplayOffState(1));
        Assert.False(SystemActivityPolicy.IsDisplayOffState(2));

        Assert.Equal(true, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.SessionLock));
        Assert.Equal(true, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect));
        Assert.Equal(true, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.RemoteDisconnect));
        Assert.Equal(false, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.SessionUnlock));
        Assert.Equal(false, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.ConsoleConnect));
        Assert.Equal(false, SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.RemoteConnect));
        Assert.Null(SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.SessionLogon));
        Assert.Null(SystemActivityPolicy.SessionSwitchToLocked(Microsoft.Win32.SessionSwitchReason.SessionRemoteControl));
    }

    [Fact]
    public void SystemActivityPolicy_ShouldPauseSensors_respeita_recursos_de_segundo_plano()
    {
        var allOff = new Settings(History: false, AutoCool: false, Auto: null);
        var autoDisabled = new Settings(History: false, AutoCool: false, Auto: new AutoRules(Enabled: false));
        var onlyHistory = new Settings(History: true, AutoCool: false, Auto: null);
        var onlyAutoCool = new Settings(History: false, AutoCool: true, Auto: null);
        var onlyAutoMode = new Settings(History: false, AutoCool: false, Auto: new AutoRules(Enabled: true));
        var allOn = new Settings(History: true, AutoCool: true, Auto: new AutoRules(Enabled: true));

        // Em Active nunca pausa.
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOff, SystemActivityMode.Active));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOn, SystemActivityMode.Active));

        // Em Suspended sempre pausa.
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(allOff, SystemActivityMode.Suspended));
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(allOn, SystemActivityMode.Suspended));

        // Em Idle pausa apenas quando histórico, AutoCool e Auto estão desligados.
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(allOff, SystemActivityMode.Idle));
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(autoDisabled, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyHistory, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyAutoCool, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyAutoMode, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOn, SystemActivityMode.Idle));
    }

    [Fact]
    public void SystemActivityMonitor_trata_powerbroadcast_session_switch_e_guarda_de_laco()
    {
        var initialPlan = Guid.NewGuid();
        var nextPlan = Guid.NewGuid();
        var currentPlan = initialPlan;
        int planChanges = 0;
        var transitions = new List<(SystemActivityMode Prev, SystemActivityMode Curr)>();

        using var monitor = new SystemActivityMonitor(
            onPlanChanged: () => planChanges++,
            onModeChanged: (prev, curr) => transitions.Add((prev, curr)),
            getActivePlan: () => currentPlan,
            createWindow: false);

        // Notificação inicial de registro com o mesmo plano deve ser ignorada (guarda de laço).
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ActivePowerScheme);
        Assert.Equal(0, planChanges);

        // Troca real de plano dispara uma vez; repetição do mesmo plano é ignorada.
        currentPlan = nextPlan;
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ActivePowerScheme);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ActivePowerScheme);
        Assert.Equal(1, planChanges);

        // GUID_CONSOLE_DISPLAY_STATE: 0 -> Idle, 1 -> Active, 2 (dimmed) -> mantém Active.
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 0);
        Assert.Equal(SystemActivityMode.Idle, monitor.Mode);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 1);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 2);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);

        // Suspensão e retomada automática / por usuário.
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMSUSPEND);
        Assert.Equal(SystemActivityMode.Suspended, monitor.Mode);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMRESUMEAUTOMATIC);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);

        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMSUSPEND);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMRESUMESUSPEND);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);

        // Bloqueio + tela acorda na tela de bloqueio -> permanece Idle até SessionUnlock.
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.SessionLock);
        Assert.Equal(SystemActivityMode.Idle, monitor.Mode);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 0);
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_POWERSETTINGCHANGE, PowerService.ConsoleDisplayState, 1);
        Assert.Equal(SystemActivityMode.Idle, monitor.Mode);
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.SessionUnlock);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);

        // ConsoleDisconnect / ConsoleConnect e RemoteDisconnect / RemoteConnect.
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect);
        Assert.Equal(SystemActivityMode.Idle, monitor.Mode);
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.ConsoleConnect);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.RemoteDisconnect);
        Assert.Equal(SystemActivityMode.Idle, monitor.Mode);
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.RemoteConnect);
        Assert.Equal(SystemActivityMode.Active, monitor.Mode);

        Assert.Equal(
        [
            (SystemActivityMode.Active, SystemActivityMode.Idle),
            (SystemActivityMode.Idle, SystemActivityMode.Active),
            (SystemActivityMode.Active, SystemActivityMode.Suspended),
            (SystemActivityMode.Suspended, SystemActivityMode.Active),
            (SystemActivityMode.Active, SystemActivityMode.Suspended),
            (SystemActivityMode.Suspended, SystemActivityMode.Active),
            (SystemActivityMode.Active, SystemActivityMode.Idle),
            (SystemActivityMode.Idle, SystemActivityMode.Active),
            (SystemActivityMode.Active, SystemActivityMode.Idle),
            (SystemActivityMode.Idle, SystemActivityMode.Active),
            (SystemActivityMode.Active, SystemActivityMode.Idle),
            (SystemActivityMode.Idle, SystemActivityMode.Active),
        ], transitions);

        // Após Dispose(), novos eventos são ignorados.
        monitor.Dispose();
        int beforeDisposeCount = transitions.Count;
        monitor.HandlePowerBroadcastEvent(SystemActivityMonitor.PBT_APMSUSPEND);
        monitor.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.SessionLock);
        Assert.Equal(beforeDisposeCount, transitions.Count);
    }

    [Fact]
    public void SensorService_SetPaused_bloqueia_coleta_e_NVML_e_retoma_imediatamente()
    {
        int readCalls = 0;
        using var firstSnapshot = new ManualResetEventSlim(false);
        using var resumedSnapshot = new ManualResetEventSlim(false);
        var nvml = new CountingNvmlApi();
        var nvidia = new NvidiaSensor(() => nvml);

        using var service = new SensorService(
            readSnapshot: (_, _) =>
            {
                int count = Interlocked.Increment(ref readCalls);
                if (count == 1) firstSnapshot.Set();
                return new Snapshot(20, 2.5, 100, 10, 8, 2, 1e9, 8e9, 16e9, 5, 0, 0, 100e9, [50]);
            },
            nvidia: nvidia,
            initialDemand: SensorDemand.All,
            onSnapshot: _ =>
            {
                if (Volatile.Read(ref readCalls) >= 1) resumedSnapshot.Set();
            },
            initialPaused: true);

        Assert.True(service.IsPaused);

        // Enquanto pausado, nem o loop inicial nem SetDemand disparam leitura WMI ou NVML.
        service.SetDemand(SensorDemand.None);
        service.SetDemand(SensorDemand.All);
        Thread.Sleep(120);
        Assert.Equal(0, Volatile.Read(ref readCalls));
        Assert.Equal(0, Volatile.Read(ref nvml.TemperatureCalls));

        // Ao retomar, acorda imediatamente e executa leitura + NVML.
        service.SetPaused(false);
        Assert.False(service.IsPaused);
        Assert.True(firstSnapshot.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(resumedSnapshot.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(Volatile.Read(ref readCalls) >= 1);
        Assert.True(Volatile.Read(ref nvml.TemperatureCalls) >= 1);

        // Pausar novamente trava novas leituras e Dispose() encerra sem travar.
        service.SetPaused(true);
        Assert.True(service.IsPaused);
        Thread.Sleep(60);
        int pausedReads = Volatile.Read(ref readCalls);
        int pausedNvml = Volatile.Read(ref nvml.TemperatureCalls);
        Thread.Sleep(150);
        Assert.Equal(pausedReads, Volatile.Read(ref readCalls));
        Assert.Equal(pausedNvml, Volatile.Read(ref nvml.TemperatureCalls));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        service.Dispose();
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Dispose em pausa demorou demais: {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void BackgroundTimers_ShouldPollProcesses_respeita_suspensao()
    {
        var enabledAuto = new Settings(Auto: new AutoRules(Enabled: true, Programs: [new("ffmpeg", "Frio")]));
        var disabledAuto = new Settings(Auto: new AutoRules(Enabled: false, Programs: [new("ffmpeg", "Frio")]));

        Assert.True(BackgroundTimers.ShouldPollProcesses(enabledAuto, SystemActivityMode.Active));
        Assert.True(BackgroundTimers.ShouldPollProcesses(enabledAuto, SystemActivityMode.Idle));
        Assert.False(BackgroundTimers.ShouldPollProcesses(enabledAuto, SystemActivityMode.Suspended));

        Assert.False(BackgroundTimers.ShouldPollProcesses(disabledAuto, SystemActivityMode.Active));
        Assert.False(BackgroundTimers.ShouldPollProcesses(disabledAuto, SystemActivityMode.Idle));
        Assert.False(BackgroundTimers.ShouldPollProcesses(disabledAuto, SystemActivityMode.Suspended));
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

public class QuickPanelModesMonitorUiStateTests
{
    private static void PaintToBitmap(Control control)
    {
        int w = Math.Max(160, control.ClientSize.Width);
        int h = Math.Max(80, control.ClientSize.Height);
        using var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        var paint = typeof(Control).GetMethod("OnPaint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        paint.Invoke(control, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
    }

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T match) yield return match;
            foreach (var inner in Descendants<T>(c)) yield return inner;
        }
    }

    [Fact]
    public void MainForm_RescaleDpi_escala_limitLabel_para_caber_100_por_cento_em_150_e_200_dpi()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        var baseSize = form.LimitLabelSize;

        form.RescaleDpi(96, 144);
        Assert.True(form.LimitLabelSize.Width >= 72, $"Largura em 144 DPI insuficiente: {form.LimitLabelSize.Width}");
        Assert.True(form.LimitLabelSize.Height >= 35, $"Altura em 144 DPI insuficiente: {form.LimitLabelSize.Height}");

        form.RescaleDpi(96, 192);
        using var font200 = Theme.DpiFontSet.RescaleFont(form.LimitLabelFont, 2f);
        var measured200 = TextRenderer.MeasureText("100%", font200);
        Assert.True(form.LimitLabelSize.Width >= 96, $"Largura em 192 DPI insuficiente: {form.LimitLabelSize.Width}");
        Assert.True(form.LimitLabelSize.Height >= 46, $"Altura em 192 DPI insuficiente: {form.LimitLabelSize.Height}");
        Assert.True(form.LimitLabelSize.Width >= measured200.Width, $"100% cortado em 200% DPI: {form.LimitLabelSize.Width} < {measured200.Width}");
        Assert.True(form.LimitLabelSize.Height >= measured200.Height, $"Altura cortada em 200% DPI: {form.LimitLabelSize.Height} < {measured200.Height}");
        Assert.True(form.LimitLabelSize.Width > baseSize.Width);
    }

    [Fact]
    public void MainForm_ShowPowerError_mostra_aviso_limpa_destaques_e_desabilita_Aplicar_ate_selecao_valida()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        var frio = PowerService.ModeByName("Frio")!;

        // Antes de qualquer leitura, TurboCombo não tem seleção e Aplicar fica desabilitado.
        Assert.Equal(-1, form.TurboCombo.SelectedIndex);
        Assert.False(form.ApplyButton.Enabled);

        // Em erro inicial: aviso em âmbar, nenhum modo destacado e Aplicar desabilitado.
        form.ShowPowerError("Acesso negado ao plano ativo\ndetalhe interno");
        Assert.Equal(Theme.TempWarm, form.CurrentPowerColor);
        Assert.Contains("Aviso:", form.CurrentPowerText);
        Assert.Contains("Acesso negado ao plano ativo", form.CurrentPowerText);
        Assert.DoesNotContain("detalhe interno", form.CurrentPowerText);
        Assert.False(form.ApplyButton.Enabled);
        foreach (var m in PowerService.Modes)
        {
            var btn = Descendants<Button>(form).Single(b => b.Text == m.Name);
            Assert.Equal(Theme.Raised, btn.BackColor);
        }

        // Selecionar manualmente um item válido no ComboBox reabilita Aplicar.
        form.TurboCombo.SelectedIndex = 0;
        Assert.True(form.ApplyButton.Enabled);

        // ShowPower restaura cor normal, destaca o modo e mantém Aplicar habilitado.
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: true);
        Assert.Equal(Theme.Fg, form.CurrentPowerColor);
        Assert.Contains("Ativo agora:", form.CurrentPowerText);
        Assert.True(form.ApplyButton.Enabled);
        Assert.Equal(Theme.Accent, Descendants<Button>(form).Single(b => b.Text == frio.Name).BackColor);

        // Novo erro após modo destacado limpa destaques de presets e volta para âmbar.
        form.ShowPowerError("Falha temporária");
        Assert.Equal(Theme.TempWarm, form.CurrentPowerColor);
        foreach (var m in PowerService.Modes)
            Assert.Equal(Theme.Raised, Descendants<Button>(form).Single(b => b.Text == m.Name).BackColor);

        // Recuperação via ShowPower com syncControls: false restaura cor normal.
        form.ShowPower(frio.Turbo, frio.CpuMax, frio, syncControls: false);
        Assert.Equal(Theme.Fg, form.CurrentPowerColor);
        Assert.True(form.ApplyButton.Enabled);
    }

    [Fact]
    public void TrayApp_RefreshPowerStateCore_propaga_excecao_para_onError_e_recupera_no_sucesso()
    {
        string? capturedError = null;
        PowerService.PowerState? capturedState = null;

        bool failed = TrayApp.RefreshPowerStateCore(
            readPower: () => throw new InvalidOperationException("Falha no PowerReadACValueIndex"),
            onSuccess: s => capturedState = s,
            onError: err => capturedError = err);

        Assert.False(failed);
        Assert.Null(capturedState);
        Assert.Equal("Falha no PowerReadACValueIndex", capturedError);

        var expected = new PowerService.PowerState(PowerService.ModeByName("Frio"), 0, 100, 75, 5);
        bool ok = TrayApp.RefreshPowerStateCore(
            readPower: () => expected,
            onSuccess: s => capturedState = s,
            onError: _ => Assert.Fail("Não deveria chamar onError em leitura válida"));

        Assert.True(ok);
        Assert.Equal(expected, capturedState);
    }

    [Fact]
    public void MainForm_NoSystemBattery_nao_grava_zero_exibe_Sem_bateria_e_nao_anuncia_zero_por_cento()
    {
        var semBateria = new MainForm.BatteryReading(HasBattery: false, Percent: double.NaN, Plugged: true, Charging: false, SecondsLeft: -1);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => [], readBattery: () => semBateria);
        form.Show();

        var s1 = new Snapshot(25, 2.4, 95, 10, 8, 2, 1e9, 8e9, 16e9, 5, 1e6, 2e6, 400e9, [55]);
        var s2 = s1 with { CpuUse = 30, Temps = [56] };
        form.Push(s1);
        form.Push(s2);

        Assert.Equal(0, form.BatteryHistoryCount);
        Assert.Equal(2, form.MinCardHistoryCount);
        Assert.Equal("--", form.BatteryValueText);
        Assert.Equal("Sem bateria", form.BatteryDetailText);
        Assert.Equal("Sem bateria", form.BatteryLiveEmptyText);

        string summary = form.BatteryGraph.AccessibilityObject.Name ?? "";
        Assert.Contains("Sem bateria", summary);
        Assert.DoesNotContain("0%", summary);

        PaintToBitmap(form.BatteryGraph);
    }

    [Fact]
    public void MainForm_FormatGraphSummary_anuncia_motivo_quando_nao_ha_leituras_ao_vivo()
    {
        Assert.Equal("Bateria, último minuto: Sem bateria",
            MainForm.FormatGraphSummary("Bateria", "%", [], null, "Sem bateria"));
        Assert.Equal("Temperatura, último minuto: Sensor indisponível",
            MainForm.FormatGraphSummary("Temperatura", " °C", [], null, "Sensor indisponível"));
        Assert.Equal("Temperatura, último minuto: aguardando leituras",
            MainForm.FormatGraphSummary("Temperatura", " °C", [], null));
        Assert.Contains("atual 58 °C",
            MainForm.FormatGraphSummary("Temperatura", " °C", [50, 58], null, "Sensor indisponível"));
    }

    [Fact]
    public void MainForm_grafico_ao_vivo_com_menos_de_duas_leituras_exibe_estado_vazio_e_repinta_sem_erro()
    {
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), new Panel(), _ => []);
        form.Show();

        // 0 leituras: texto padrão de espera.
        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal("Aguardando leituras...", form.TempLiveEmptyText);
        PaintToBitmap(form.TempGraph);

        // Sensor de temperatura ausente: texto específico do motivo.
        var semTemp = new Snapshot(20, 2.4, 95, 5, 5, 0, 1e9, 8e9, 16e9, 3, 1e5, 2e5, 200e9, []);
        form.Push(semTemp);
        Assert.Equal(0, form.TempHistoryCount);
        Assert.Equal("Sensor indisponível", form.TempLiveEmptyText);
        Assert.Contains("Sensor indisponível", form.TempGraph.AccessibilityObject.Name);
        PaintToBitmap(form.TempGraph);

        // 1 leitura válida: ainda < 2 pontos, volta para texto de espera.
        form.Push(semTemp with { Temps = [52] });
        Assert.Equal(1, form.TempHistoryCount);
        Assert.Equal("Aguardando leituras...", form.TempLiveEmptyText);
        PaintToBitmap(form.TempGraph);
    }
}

public class RefreshRateTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    private static void SendCmdKey(Form form, Keys keys)
    {
        var msg = new Message { HWnd = form.Handle, Msg = 0x0100 /* WM_KEYDOWN */ };
        typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(form, [msg, keys]);
    }

    [Fact]
    public void DevModeW_tem_tamanho_exato_da_Win32()
    {
        Assert.Equal(220, System.Runtime.InteropServices.Marshal.SizeOf<DisplayService.DevModeW>());
    }

    [Fact]
    public void SelectRates_calcula_baixa_60_Hz_e_alta_maxima()
    {
        var info = DisplayService.SelectRates(120, [48, 60, 120, 60]);
        Assert.NotNull(info);
        Assert.Equal(120, info.Value.CurrentHz);
        Assert.Equal(60, info.Value.LowHz);
        Assert.Equal(120, info.Value.HighHz);
        Assert.True(info.Value.CanToggle);
        Assert.Equal(60, info.Value.ToggleTarget);
        Assert.Equal([48, 60, 120], info.Value.SupportedRates);

        var em60 = info.Value with { CurrentHz = 60 };
        Assert.Equal(120, em60.ToggleTarget);

        var em90 = DisplayService.SelectRates(90, [60, 90, 144])!.Value;
        Assert.Equal(60, em90.LowHz);
        Assert.Equal(144, em90.HighHz);
        Assert.Equal(60, em90.ToggleTarget);
    }

    [Fact]
    public void SelectRates_escolhe_menor_taxa_acima_de_60_quando_60_nao_existe()
    {
        var info = DisplayService.SelectRates(144, [50, 75, 144]);
        Assert.NotNull(info);
        Assert.Equal(75, info.Value.LowHz);
        Assert.Equal(144, info.Value.HighHz);
        Assert.True(info.Value.CanToggle);
    }

    [Fact]
    public void SelectRates_detecta_monitor_de_taxa_unica_e_ignora_valores_invalidos()
    {
        var unico = DisplayService.SelectRates(60, [60]);
        Assert.NotNull(unico);
        Assert.Equal(60, unico.Value.LowHz);
        Assert.Equal(60, unico.Value.HighHz);
        Assert.False(unico.Value.CanToggle);

        var semAlta = DisplayService.SelectRates(60, [48, 60]);
        Assert.NotNull(semAlta);
        Assert.Equal(60, semAlta.Value.LowHz);
        Assert.Equal(60, semAlta.Value.HighHz);
        Assert.False(semAlta.Value.CanToggle);

        Assert.Null(DisplayService.SelectRates(0, [0, 1]));
    }

    [Fact]
    public void ApplyRefreshRateCore_evita_troca_redundante_e_valida_com_CDS_TEST()
    {
        int testCalls = 0, applyCalls = 0;

        // Já está na taxa alvo: não chama CDS_TEST nem ChangeDisplaySettings.
        var noOp = DisplayService.ApplyRefreshRateCore(
            60,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.True(noOp.Succeeded);
        Assert.False(noOp.Changed);
        Assert.Equal(60, noOp.AppliedHz);
        Assert.Equal(0, testCalls);
        Assert.Equal(0, applyCalls);

        // Falha no CDS_TEST: não chama applyMode e devolve erro não bloqueante.
        var badTest = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_BADMODE; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.False(badTest.Succeeded);
        Assert.False(badTest.Changed);
        Assert.Equal(60, badTest.AppliedHz);
        Assert.Contains("modo não suportado", badTest.Error);
        Assert.Equal(1, testCalls);
        Assert.Equal(0, applyCalls);

        // Falha na aplicação após CDS_TEST passar.
        var badApply = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_FAILED; });
        Assert.False(badApply.Succeeded);
        Assert.False(badApply.Changed);
        Assert.Contains("recusou", badApply.Error);
        Assert.Equal(2, testCalls);
        Assert.Equal(1, applyCalls);

        // Sucesso completo.
        var ok = DisplayService.ApplyRefreshRateCore(
            120,
            readCurrentHz: () => 60,
            testMode: _ => { testCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; },
            applyMode: _ => { applyCalls++; return DisplayService.DISP_CHANGE_SUCCESSFUL; });
        Assert.True(ok.Succeeded);
        Assert.True(ok.Changed);
        Assert.Equal(120, ok.AppliedHz);
        Assert.Null(ok.Error);
        Assert.Equal(3, testCalls);
        Assert.Equal(2, applyCalls);
    }

    [Fact]
    public void AutoMode_DecideRefreshRate_deduplica_e_preserva_troca_manual_ate_mudar_energia()
    {
        var auto = new AutoMode();

        // Desligado não pede nada.
        Assert.Null(auto.DecideRefreshRate(enabled: false, onAc: true));
        Assert.Null(auto.WantedRefreshRate);

        // Ligou na tomada: pede High uma vez.
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));
        Assert.Equal(RefreshRateTarget.High, auto.WantedRefreshRate);

        // Ticks seguintes na tomada não revertem eventual troca manual para 60 Hz.
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true));
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: true));

        // Tirou da tomada (bateria): pede Low uma vez.
        Assert.Equal(RefreshRateTarget.Low, auto.DecideRefreshRate(enabled: true, onAc: false));
        Assert.Equal(RefreshRateTarget.Low, auto.WantedRefreshRate);
        Assert.Null(auto.DecideRefreshRate(enabled: true, onAc: false));

        // Voltou para a tomada: pede High novamente.
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));

        // Desligar e religar na mesma fonte reaplica o alvo.
        Assert.Null(auto.DecideRefreshRate(enabled: false, onAc: true));
        Assert.Null(auto.WantedRefreshRate);
        Assert.Equal(RefreshRateTarget.High, auto.DecideRefreshRate(enabled: true, onAc: true));

        // ResetRefreshRate limpa uma única vez.
        Assert.True(auto.ResetRefreshRate());
        Assert.Null(auto.WantedRefreshRate);
        Assert.False(auto.ResetRefreshRate());
    }

    [Fact]
    public void AutoMode_ResolveRefreshRate_ignora_painel_de_taxa_unica()
    {
        var multi = DisplayService.SelectRates(60, [60, 144]);
        var unico = DisplayService.SelectRates(60, [60]);

        Assert.Equal(60, AutoMode.ResolveRefreshRate(RefreshRateTarget.Low, multi));
        Assert.Equal(144, AutoMode.ResolveRefreshRate(RefreshRateTarget.High, multi));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRateTarget.High, unico));
        Assert.Null(AutoMode.ResolveRefreshRate(RefreshRateTarget.Low, null));
    }

    [Fact]
    public void ShouldShowRefreshRateAuto_reflete_override_manual_e_monitor_unico()
    {
        var em120 = DisplayService.SelectRates(120, [60, 120]);
        var em60 = DisplayService.SelectRates(60, [60, 120]);
        var unico = DisplayService.SelectRates(60, [60]);

        Assert.True(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.High, em120));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.High, em60)); // override manual na tomada
        Assert.True(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.Low, em60));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(false, RefreshRateTarget.High, em120));
        Assert.False(TrayApp.ShouldShowRefreshRateAuto(true, RefreshRateTarget.Low, unico));
    }

    [Fact]
    public void SettingsStore_salva_e_carrega_AutoRefreshRate_com_retrocompatibilidade()
    {
        var path = TempFile();
        var store = new SettingsStore(path);
        store.Save(new Settings(AutoRefreshRate: true));
        Assert.True(store.Load().AutoRefreshRate);

        var legacyPath = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, """{ "Profile": "Frio" }""");
        Assert.False(new SettingsStore(legacyPath).Load().AutoRefreshRate);
    }

    [Fact]
    public void QuickPanel_botao_de_taxa_mostra_estado_navega_com_setas_e_desabilita_em_60_Hz_unico()
    {
        int cliques = 0;
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { }, toggleRefreshRate: () => cliques++);
        panel.Location = new Point(-3000, -3000);
        panel.Show();
        Application.DoEvents();

        // Painel de taxa única: botão desabilitado com rótulo claro e setas pulam sem prender foco.
        var unico = DisplayService.SelectRates(60, [60]);
        panel.SetRefreshRate(unico, autoActive: false);
        Assert.False(panel.RefreshRateButton.Enabled);
        Assert.Equal("Tela: 60 Hz (única)", panel.RefreshRateButton.Text);
        Assert.Contains("só suporta 60 Hz", panel.GetToolTip(panel.RefreshRateButton));

        // Painel multi-taxa: botão habilitado, mostra automático, dispara callback e recebe foco via setas.
        var multi = DisplayService.SelectRates(120, [60, 120]);
        panel.SetRefreshRate(multi, autoActive: true);
        Assert.True(panel.RefreshRateButton.Enabled);
        Assert.Equal("Tela: 120 Hz · automático", panel.RefreshRateButton.Text);
        panel.RefreshRateButton.PerformClick();
        Assert.Equal(1, cliques);

        var frio = PowerService.ModeByName("Frio")!;
        panel.SetState(frio, false);
        panel.FocusActiveMode();
        SendCmdKey(panel, Keys.Right); // Eficiência
        SendCmdKey(panel, Keys.Down);  // Máximo
        SendCmdKey(panel, Keys.Down);  // Ferramentas
        SendCmdKey(panel, Keys.Down);  // Tela: 120 Hz · automático
        Assert.Same(panel.RefreshRateButton, panel.ActiveControl);
        SendCmdKey(panel, Keys.Down);  // Abrir painel completo
        Assert.Equal("Abrir painel completo", panel.ActiveControl?.Text);
        SendCmdKey(panel, Keys.Up);    // Tela: 120 Hz · automático
        Assert.Same(panel.RefreshRateButton, panel.ActiveControl);
    }

    [Fact]
    public void SettingsPage_AutoRefreshRate_sincroniza_e_mostra_status_do_monitor()
    {
        List<Settings> salvas = [];
        var atual = new Settings();
        SettingsPage? page = null;
        page = new SettingsPage(edit =>
        {
            atual = edit(atual);
            salvas.Add(atual);
            page!.Show(atual, startup: false);
            return null;
        }, _ => { });
        using var _ = page;
        page.Show(atual, startup: false);

        Assert.False(page.AutoRefreshRate.Checked);
        Assert.Empty(salvas);

        page.AutoRefreshRate.Checked = true;
        Assert.True(Assert.Single(salvas).AutoRefreshRate);

        page.ShowRefreshRate(DisplayService.SelectRates(60, [60]));
        Assert.Contains("só suporta 60 Hz", page.RefreshRateStatus.Text);

        page.ShowRefreshRate(DisplayService.SelectRates(120, [60, 120]));
        Assert.Contains("60 Hz na bateria", page.RefreshRateStatus.Text);
        Assert.Contains("120 Hz na tomada", page.RefreshRateStatus.Text);
    }
}

public class ModeToastFormTests
{
    private static void PaintToast(ModeToastForm toast)
    {
        int w = Math.Max(1, toast.Width);
        int h = Math.Max(1, toast.Height);
        using var bmp = new Bitmap(w, h);
        toast.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
    }

    [Fact]
    public void CreateParams_inclui_WS_EX_NOACTIVATE_e_WS_EX_TRANSPARENT()
    {
        using var toast = new ModeToastForm();
        int exStyle = toast.WindowCreateParams.ExStyle;
        Assert.Equal(ModeToastForm.WsExToolWindow, exStyle & ModeToastForm.WsExToolWindow);
        Assert.Equal(ModeToastForm.WsExNoActivate, exStyle & ModeToastForm.WsExNoActivate);
        Assert.Equal(ModeToastForm.WsExTransparent, exStyle & ModeToastForm.WsExTransparent);
        Assert.Equal(ModeToastForm.DefaultDurationMs, toast.DismissIntervalMs);
    }

    [Fact]
    public void ShowMode_atualiza_texto_reinicia_temporizador_e_repinta_sem_erro()
    {
        using var toast = new ModeToastForm();

        toast.ShowMode("Frio", isAuto: false);
        Assert.True(toast.Visible);
        Assert.Equal("Frio", toast.ModeName);
        Assert.False(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(1, toast.TimerRestartCount);
        PaintToast(toast);

        // Atualizações rápidas substituem o texto no lugar e reiniciam o temporizador.
        toast.ShowMode("Equilibrado", isAuto: true);
        Assert.True(toast.Visible);
        Assert.Equal("Equilibrado", toast.ModeName);
        Assert.True(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(2, toast.TimerRestartCount);
        PaintToast(toast);

        toast.ShowMode("Máximo", isAuto: false);
        Assert.True(toast.Visible);
        Assert.Equal("Máximo", toast.ModeName);
        Assert.False(toast.IsAuto);
        Assert.True(toast.IsDismissTimerRunning);
        Assert.Equal(3, toast.TimerRestartCount);
        PaintToast(toast);

        toast.TriggerDismissTick();
        Assert.False(toast.Visible);
        Assert.False(toast.IsDismissTimerRunning);
    }

    [Fact]
    public void ShowMode_apos_Dispose_ou_texto_vazio_e_no_op()
    {
        var toast = new ModeToastForm();
        toast.ShowMode("");
        toast.ShowMode("   ");
        Assert.False(toast.Visible);
        Assert.False(toast.IsDismissTimerRunning);
        Assert.Equal(0, toast.TimerRestartCount);

        toast.Dispose();
        toast.ShowMode("Alto", isAuto: true);
        toast.HideToast();
        toast.TriggerDismissTick();
    }
}

public class TrayAppBalloonAndVisibilityTests
{
    [Fact]
    public void ComputeAnyUiVisible_conta_QuickPanel_ativo_mesmo_com_pilula_e_painel_ocultos()
    {
        Assert.True(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Active,
            panelVisible: false,
            FormWindowState.Normal,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: true));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Active,
            panelVisible: true,
            FormWindowState.Minimized,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: false));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Idle,
            panelVisible: false,
            FormWindowState.Normal,
            pillVisible: false,
            flyoutActive: false,
            menuOpen: false,
            quickVisible: true));

        Assert.False(TrayApp.ComputeAnyUiVisible(
            SystemActivityMode.Suspended,
            panelVisible: true,
            FormWindowState.Normal,
            pillVisible: true,
            flyoutActive: true,
            menuOpen: true,
            quickVisible: true));
    }

    [Fact]
    public void Balao_de_temperatura_apos_atualizacao_limpa_estado_e_nao_dispara_instalador()
    {
        TrayBalloonKind active = TrayBalloonKind.UpdateAvailable;

        // Com AutoCool ligado, o balão de alerta é apenas informativo e sobrescreve o balão de atualização.
        var (autoCoolKind, autoCoolText) = TrayApp.PrepareOverheatBalloon(92, 15, turboOn: true, autoCooled: true);
        active = autoCoolKind;
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.Contains("Troquei para o perfil Frio.", autoCoolText);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));

        // Com turbo já desligado, também limpa para None.
        active = TrayBalloonKind.UpdateAvailable;
        var (noTurboKind, noTurboText) = TrayApp.PrepareOverheatBalloon(90, 15, turboOn: false, autoCooled: false);
        active = noTurboKind;
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.DoesNotContain("Clique aqui", noTurboText);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));
    }

    [Fact]
    public void Balao_de_temperatura_com_turbo_ligado_e_consumido_no_clique_e_limpo_ao_fechar()
    {
        var (kind, text) = TrayApp.PrepareOverheatBalloon(94, 20, turboOn: true, autoCooled: false);
        Assert.Equal(TrayBalloonKind.OverheatAlert, kind);
        Assert.Contains("Clique aqui para trocar para o perfil Frio.", text);

        TrayBalloonKind active = kind;
        Assert.Equal(TrayBalloonKind.OverheatAlert, TrayApp.ConsumeBalloonClick(ref active));
        Assert.Equal(TrayBalloonKind.None, active);
        Assert.Equal(TrayBalloonKind.None, TrayApp.ConsumeBalloonClick(ref active));

        // Fechar qualquer balão (BalloonTipClosed) zera o estado ativo.
        active = TrayBalloonKind.UpdateAvailable;
        TrayApp.ClearBalloon(ref active);
        Assert.Equal(TrayBalloonKind.None, active);

        active = TrayBalloonKind.OverheatAlert;
        TrayApp.ClearBalloon(ref active);
        Assert.Equal(TrayBalloonKind.None, active);
    }
}



