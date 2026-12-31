using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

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
    public void PillLockPosition_e_PillClickThrough_padrao_false_no_json_antigo_e_persistem_true()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Profile": "Frio" }""");
        var loaded = new SettingsStore(path).Load();
        Assert.False(loaded.PillLockPosition);
        Assert.False(loaded.PillClickThrough);

        var store = new SettingsStore(TempFile());
        store.Save(new Settings(PillLockPosition: true, PillClickThrough: true));
        var roundTrip = store.Load();
        Assert.True(roundTrip.PillLockPosition);
        Assert.True(roundTrip.PillClickThrough);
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

        Assert.Equal(13, calls.Count);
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
            if (string.IsNullOrWhiteSpace(text)) return true;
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
        pagina.FlushNumericDebounceForTest();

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
        Assert.Contains("modificador", pagina.HotkeyStatus.Text, StringComparison.OrdinalIgnoreCase);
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
        pagina.FlushNumericDebounceForTest();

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
        Assert.Contains("modificador", pagina.HotkeyStatus.Text, StringComparison.OrdinalIgnoreCase);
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
        Assert.Contains("modificador", pagina.HotkeyStatus.Text, StringComparison.OrdinalIgnoreCase);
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
        Assert.Equal(761, SettingsPage.ComputeWrapWidth(viewportWidth: 800, paddingHorizontal: 24, marginHorizontal: 15));
        Assert.Equal(120, SettingsPage.ComputeWrapWidth(viewportWidth: 100, paddingHorizontal: 24, marginHorizontal: 15));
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
        Assert.Contains("modificador", pagina.CycleModeHotkeyStatus.Text, StringComparison.OrdinalIgnoreCase);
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
    public void FormatProgramRule_omite_taxa_quando_ausente_e_exibe_quando_configurada()
    {
        Assert.Equal("ffmpeg → Frio", SettingsPage.FormatProgramRule(new ProgramRule("ffmpeg", "Frio")));
        Assert.Equal("ffmpeg → Frio", SettingsPage.FormatProgramRule(new ProgramRule("ffmpeg", "Frio", RefreshRate: "  ")));
        Assert.Equal("game.exe → Alto · 120 Hz", SettingsPage.FormatProgramRule(new ProgramRule("game.exe", "Alto", RefreshRate: "120")));
        Assert.Equal("movie.exe → Baixa (60 Hz)", SettingsPage.FormatProgramRule(new ProgramRule("movie.exe", null, RefreshRate: "Low")));
        Assert.Equal("app.exe → Máximo · Máxima · manter acordado", SettingsPage.FormatProgramRule(new ProgramRule("app.exe", "Máximo", KeepAwake: true, RefreshRate: "High")));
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
        pagina.AutoOn.Checked = true;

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
        pagina.AutoOn.Checked = true;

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
        pagina.AutoOn.Checked = true;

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

        Assert.Equal(35, pagina.WrapRows.Count); // 19 linhas de opções (indicadores da pílula, opacidade da pílula, adaptador de rede, duração dos alertas, alerta CPU, GPU, RAM, bateria, tomada/bateria, tela cheia, monitor externo, bloqueio, inatividade, horário, dias da semana, programa, taxa/manter acordado, brilho, intervalo de leitura ativa) + 13 linhas de captura de atalhos + 1 linha de botões de atualização + 1 linha de backup/restauração + 1 linha de diagnóstico/logs
        Assert.Equal(13, pagina.WrapChecks.Count);
        int viewportW = pagina.ListPanel.ClientSize.Width;
        foreach (var row in pagina.WrapRows)
        {
            Assert.True(row.WrapContents);
            Assert.True(row.AutoSize);
            Assert.Equal(AutoSizeMode.GrowAndShrink, row.AutoSizeMode);
            Assert.InRange(row.MaximumSize.Width, 120, viewportW);
        }
        foreach (var check in pagina.WrapChecks)
            Assert.InRange(check.MaximumSize.Width, 120, viewportW);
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
        foreach (var check in pagina.WrapChecks)
            Assert.InRange(check.MaximumSize.Width, 120, viewportAfterDpi);
        int programsCap144 = Theme.Scale(SettingsPage.ProgramsMaxWidth, 144);
        int progressCap144 = Theme.Scale(SettingsPage.UpdateProgressMaxWidth, 144);
        Assert.Equal(
            Math.Min(programsCap144, SettingsPage.ComputeWrapWidth(viewportAfterDpi, pagina.ListPanel.Padding.Horizontal, pagina.Programs.Margin.Horizontal)),
            pagina.Programs.Width);
        Assert.Equal(
            Math.Min(progressCap144, SettingsPage.ComputeWrapWidth(viewportAfterDpi, pagina.ListPanel.Padding.Horizontal, pagina.UpdateProgress.Margin.Horizontal)),
            pagina.UpdateProgress.Width);
        Assert.False(pagina.ListPanel.HorizontalScroll.Visible);

        pagina.RescaleDpi(144, 192);
        pagina.PerformLayout();
        pagina.ListPanel.PerformLayout();
        int viewportAfter192 = pagina.ListPanel.ClientSize.Width;
        foreach (var row in pagina.WrapRows)
            Assert.InRange(row.MaximumSize.Width, 120, viewportAfter192);
        foreach (var check in pagina.WrapChecks)
            Assert.InRange(check.MaximumSize.Width, 120, viewportAfter192);
        Assert.False(pagina.ListPanel.HorizontalScroll.Visible);

        // Em viewport estreito, Programs, UpdateProgress e entradas com largura fixa encolhem abaixo dos limites escalados pelo DPI.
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
        foreach (var check in paginaEstreita.WrapChecks)
            Assert.True(check.MaximumSize.Width <= paginaEstreita.ListPanel.ClientSize.Width);
        foreach (Control input in new Control[]
        {
            paginaEstreita.Hotkey,
            paginaEstreita.CycleModeHotkey,
            paginaEstreita.QuickPanelHotkey,
            paginaEstreita.ProgramName,
            paginaEstreita.OnBattery,
            paginaEstreita.OnAc,
            paginaEstreita.OnFullscreen,
            paginaEstreita.OnExternalDisplay,
            paginaEstreita.OnSessionLock,
            paginaEstreita.OnIdle,
            paginaEstreita.OnSchedule,
            paginaEstreita.ProgramMode,
        })
        {
            Assert.True(input.Width <= paginaEstreita.ListPanel.ClientSize.Width);
        }
    }

    [Fact]
    public void UpdateWrap_escala_limites_de_Programs_e_UpdateProgress_em_150_e_200_por_cento_e_limita_ao_viewport()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Size = new Size(1000, 600);
        pagina.ListPanel.Size = new Size(1000, 600);
        pagina.UpdateWrap(force: true);
        int height96 = pagina.Programs.Height;

        pagina.RescaleDpi(96, 144);
        Assert.Equal(144, pagina.CurrentDpi);
        Assert.Equal(495, pagina.Programs.Width);
        Assert.True(pagina.Programs.Height > height96);
        int height144 = pagina.Programs.Height;
        Assert.Equal(630, pagina.UpdateProgress.Width);
        Assert.Equal(Theme.Scale(SettingsPage.HotkeyInputMaxWidth, 144), pagina.Hotkey.Width);
        Assert.Equal(Theme.Scale(SettingsPage.HotkeyInputMaxWidth, 144), pagina.CycleModeHotkey.Width);
        Assert.Equal(Theme.Scale(SettingsPage.HotkeyInputMaxWidth, 144), pagina.QuickPanelHotkey.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ProgramNameMaxWidth, 144), pagina.ProgramName.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 144), pagina.OnBattery.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 144), pagina.OnAc.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 144), pagina.ProgramMode.Width);

        pagina.RescaleDpi(144, 192);
        Assert.Equal(192, pagina.CurrentDpi);
        Assert.Equal(660, pagina.Programs.Width);
        Assert.True(pagina.Programs.Height > height144);
        Assert.Equal(840, pagina.UpdateProgress.Width);
        Assert.Equal(Theme.Scale(SettingsPage.HotkeyInputMaxWidth, 192), pagina.Hotkey.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ProgramNameMaxWidth, 192), pagina.ProgramName.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 192), pagina.OnBattery.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 192), pagina.OnAc.Width);
        Assert.Equal(Theme.Scale(SettingsPage.ModeBoxMaxWidth, 192), pagina.ProgramMode.Width);

        // Quando o viewport fica menor que os tetos escalados, os controles encolhem para não criar rolagem horizontal.
        pagina.Size = new Size(260, 600);
        pagina.ListPanel.Size = new Size(260, 600);
        pagina.UpdateWrap(force: true);
        int limiteViewport = SettingsPage.ComputeWrapWidth(
            pagina.ListPanel.ClientSize.Width,
            pagina.ListPanel.Padding.Horizontal,
            pagina.Programs.Margin.Horizontal);
        Assert.Equal(limiteViewport, pagina.Programs.Width);
        Assert.Equal(limiteViewport, pagina.UpdateProgress.Width);
        Assert.True(pagina.Hotkey.Width < Theme.Scale(SettingsPage.HotkeyInputMaxWidth, 192));
        Assert.True(pagina.ProgramName.Width < Theme.Scale(SettingsPage.ProgramNameMaxWidth, 192));
        Assert.True(pagina.OnBattery.Width < Theme.Scale(SettingsPage.ModeBoxMaxWidth, 192));
    }

    [Fact]
    public void Regras_de_programa_suportam_edicao_feedback_estado_vazio_rolagem_horizontal_e_tooltip()
    {
        var current = new Settings(Auto: new AutoRules(Enabled: true, Programs: []));
        using var pagina = new SettingsPage(edit => { current = edit(current); return null; }, _ => { });

        // Estado vazio visível quando não há regras cadastradas
        pagina.Show(current, startup: false);
        Assert.True(pagina.ProgramsEmptyState.Visible);
        Assert.False(pagina.Programs.Visible);
        Assert.True(pagina.Programs.HorizontalScrollbar);
        Assert.False(pagina.ProgramEdit.Enabled);
        Assert.False(pagina.ProgramRemove.Enabled);

        // Adiciona uma regra e verifica saída do estado vazio e feedback
        pagina.ProgramName.Text = "ffmpeg.exe";
        pagina.ProgramMode.SelectedItem = "Frio";
        pagina.ProgramKeepAwake.Checked = true;
        pagina.ProgramAdd.PerformClick();
        pagina.Show(current, startup: false);

        Assert.False(pagina.ProgramsEmptyState.Visible);
        Assert.True(pagina.Programs.Visible);
        Assert.Single(pagina.Programs.Items);
        Assert.Contains("adicionada", pagina.ProgramStatus.Text, StringComparison.OrdinalIgnoreCase);

        // Sobrescreve o mesmo processo (normalizado sem .exe) e confirma feedback de atualização
        pagina.ProgramName.Text = "FFMPEG";
        pagina.ProgramMode.SelectedItem = "Economia";
        pagina.ProgramKeepAwake.Checked = true;
        pagina.ProgramKeepScreenOn.Checked = true;
        pagina.ProgramAdd.PerformClick();
        pagina.Show(current, startup: false);

        Assert.Single(pagina.Programs.Items);
        Assert.Contains("atualizada", pagina.ProgramStatus.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Single(current.Auto!.Programs!);
        Assert.Equal("Economia", current.Auto.Programs![0].Mode);
        Assert.True(current.Auto.Programs[0].KeepScreenOn);

        // Seleciona a regra e carrega para edição
        pagina.Programs.SelectedIndex = 0;
        Assert.True(pagina.ProgramEdit.Enabled);
        Assert.True(pagina.ProgramRemove.Enabled);
        pagina.ProgramEdit.PerformClick();

        Assert.Equal("FFMPEG", pagina.ProgramName.Text);
        Assert.Equal("Economia", pagina.ProgramMode.SelectedItem);
        Assert.True(pagina.ProgramKeepAwake.Checked);
        Assert.True(pagina.ProgramKeepScreenOn.Checked);
        Assert.Contains("Editando", pagina.ProgramStatus.Text, StringComparison.OrdinalIgnoreCase);

        // Remove a única regra e verifica retorno ao estado vazio
        pagina.Programs.SelectedIndex = 0;
        pagina.ProgramRemove.PerformClick();
        pagina.Show(current, startup: false);
        Assert.Empty(current.Auto.Programs!);
        Assert.True(pagina.ProgramsEmptyState.Visible);
        Assert.False(pagina.Programs.Visible);
    }

    [Fact]
    public void SettingsPage_AutoBrightness_sincroniza_controles_e_status_wmi()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Show(new Settings(AutoBrightness: false, AutoBrightnessBattery: 40, AutoBrightnessAc: 80), startup: false);

        Assert.False(pagina.AutoBrightness.Checked);
        Assert.Equal(40m, pagina.AutoBrightnessBattery.Value);
        Assert.Equal(80m, pagina.AutoBrightnessAc.Value);
        Assert.Contains(pagina.AutoBrightness, pagina.WrapChecks);
        Assert.Contains(pagina.WrapRows, row =>
            row.Controls.Contains(pagina.AutoBrightnessBattery)
            && row.Controls.Contains(pagina.AutoBrightnessAc));

        pagina.AutoBrightness.Checked = true;
        Assert.True(salvas[^1].AutoBrightness);

        pagina.AutoBrightnessBattery.Value = 35;
        pagina.FlushNumericDebounceForTest();
        Assert.Equal(35, salvas[^1].AutoBrightnessBattery);

        pagina.AutoBrightnessAc.Value = 90;
        pagina.FlushNumericDebounceForTest();
        Assert.Equal(90, salvas[^1].AutoBrightnessAc);

        pagina.ShowBrightnessStatus(null);
        Assert.Contains("não expõe controle de brilho via WMI", pagina.BrightnessStatus.Text);

        pagina.ShowBrightnessStatus(new BrightnessInfo(75, [0, 50, 75, 100]));
        Assert.Contains("75%", pagina.BrightnessStatus.Text);
        Assert.Contains("35%", pagina.BrightnessStatus.Text);
        Assert.Contains("90%", pagina.BrightnessStatus.Text);
    }

    [Fact]
    public void SettingsPage_PillLockPosition_e_PillClickThrough_sincronizam_e_persistem()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Show(new Settings(PillLockPosition: false, PillClickThrough: false), startup: false);

        Assert.False(pagina.PillLockPosition.Checked);
        Assert.False(pagina.PillClickThrough.Checked);
        Assert.Contains(pagina.PillLockPosition, pagina.WrapChecks);
        Assert.Contains(pagina.PillClickThrough, pagina.WrapChecks);

        pagina.PillLockPosition.Checked = true;
        Assert.True(salvas[^1].PillLockPosition);

        pagina.PillClickThrough.Checked = true;
        Assert.True(salvas[^1].PillClickThrough);

        int countBeforeSync = salvas.Count;
        pagina.Show(new Settings(PillLockPosition: false, PillClickThrough: false), startup: false);
        Assert.False(pagina.PillLockPosition.Checked);
        Assert.False(pagina.PillClickThrough.Checked);
        Assert.Equal(countBeforeSync, salvas.Count);
    }

    [Fact]
    public void SettingsPage_PillOpacity_sincroniza_debounce_e_presets()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Show(new Settings(PillOpacityPercent: 80), startup: false);

        Assert.Equal(80m, pagina.PillOpacity.Value);
        Assert.Equal(SettingsStore.MinPillOpacityPercent, (int)pagina.PillOpacity.Minimum);
        Assert.Equal(SettingsStore.MaxPillOpacityPercent, (int)pagina.PillOpacity.Maximum);
        Assert.Contains(pagina.WrapRows, row => row.Controls.Contains(pagina.PillOpacity));

        pagina.PillOpacity.Value = 65;
        Assert.True(pagina.HasPendingNumericChanges);
        pagina.FlushNumericDebounceForTest();
        Assert.Equal(65, salvas[^1].PillOpacityPercent);

        pagina.PillOpacityPresetButtons[40].PerformClick();
        Assert.Equal(40m, pagina.PillOpacity.Value);
        Assert.Equal(40, salvas[^1].PillOpacityPercent);
        Assert.False(pagina.HasPendingNumericChanges);
    }

    [Fact]
    public void SettingsPage_novos_atalhos_opcionais_e_nota_click_through_sincronizam()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Show(new Settings(), startup: false);

        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.CycleModeBackward).Text);
        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.TogglePill).Text);
        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.TogglePillClickThrough).Text);
        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.ToggleBackground).Text);
        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.ModeEconomia).Text);
        Assert.Equal("", pagina.GetHotkeyInput(TrayApp.HotkeyAction.ModeMaximo).Text);
        Assert.Contains("atalho opcional", pagina.PillClickThroughNote.Text, StringComparison.OrdinalIgnoreCase);

        pagina.GetHotkeyInput(TrayApp.HotkeyAction.TogglePillClickThrough).Text = "Ctrl+Alt+Shift+C";
        pagina.ApplyHotkeyAction(TrayApp.HotkeyAction.TogglePillClickThrough);
        Assert.Equal("Ctrl+Alt+Shift+C", salvas[^1].TogglePillClickThroughHotkey);

        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.TogglePillClickThrough] = HotkeySlotState.Active(),
        };
        pagina.Show(salvas[^1], startup: false, states);
        Assert.Contains("Ctrl+Alt+Shift+C", pagina.PillClickThroughNote.Text);

        pagina.GetHotkeyInput(TrayApp.HotkeyAction.ModeAlto).Text = "Ctrl+Alt+Shift+5";
        pagina.ApplyHotkeyAction(TrayApp.HotkeyAction.ModeAlto);
        Assert.Equal("Ctrl+Alt+Shift+5", salvas[^1].ModeAltoHotkey);
    }

    [Fact]
    public void Separadores_entre_secoes_e_subheaders_do_modo_automatico_escalam_no_UpdateWrap()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        Assert.Equal(9, pagina.Separators.Count);
        Assert.All(pagina.Separators, sep =>
        {
            Assert.Equal(1, sep.Height);
            Assert.Equal(Theme.Bg, sep.BackColor); // o vão preto entre dois cartões
            Assert.Same(pagina.ListPanel, sep.Parent);
        });

        var expectedHeaders = new[]
        {
            "Pílula",
            "Rede",
            "Atalhos globais",
            "Alertas e limites",
            "Modo automático",
            "Histórico",
            "Atualizações",
            "Inicialização",
            "Backup e restauração",
            "Diagnóstico e logs",
        };
        var headerIndices = expectedHeaders
            .Select(title => pagina.ListPanel.Controls.Cast<Control>().ToList()
                .FindIndex(c => c is Label lbl && lbl.Text == title && ReferenceEquals(lbl.Font, pagina.HeaderFont)))
            .ToArray();
        Assert.All(headerIndices, idx => Assert.True(idx >= 0));
        for (int i = 0; i < pagina.Separators.Count; i++)
        {
            int sepIndex = pagina.ListPanel.Controls.GetChildIndex(pagina.Separators[i]);
            Assert.True(sepIndex > headerIndices[i] && sepIndex < headerIndices[i + 1]);
        }

        int autoStart = headerIndices[4];
        int autoEnd = headerIndices[5];
        var autoSubHeaders = pagina.ListPanel.Controls.Cast<Control>()
            .Skip(autoStart + 1)
            .Take(autoEnd - autoStart - 1)
            .OfType<Label>()
            .Where(lbl => ReferenceEquals(lbl.Font, pagina.SubHeaderFont))
            .Select(lbl => lbl.Text)
            .ToArray();
        Assert.Equal(
            ["Modos por energia", "Regras por programa", "Taxa de atualização", "Brilho da tela", "Modo tampa fechada"],
            autoSubHeaders);

        pagina.Size = new Size(1000, 600);
        pagina.ListPanel.Size = new Size(1000, 600);
        pagina.UpdateWrap(force: true);
        int expectedWide = SettingsPage.ComputeWrapWidth(
            pagina.ListPanel.ClientSize.Width,
            pagina.ListPanel.Padding.Horizontal,
            pagina.Separators[0].Margin.Horizontal);
        Assert.All(pagina.Separators, sep => Assert.Equal(expectedWide, sep.Width));

        pagina.Size = new Size(280, 600);
        pagina.ListPanel.Size = new Size(280, 600);
        pagina.UpdateWrap(force: true);
        int expectedNarrow = SettingsPage.ComputeWrapWidth(
            pagina.ListPanel.ClientSize.Width,
            pagina.ListPanel.Padding.Horizontal,
            pagina.Separators[0].Margin.Horizontal);
        Assert.All(pagina.Separators, sep => Assert.Equal(expectedNarrow, sep.Width));
    }

    [Fact]
    public void AutoOn_desabilita_e_reabilita_controles_dependentes_imediatamente()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        Assert.False(pagina.AutoOn.Checked);
        Assert.False(pagina.OnBattery.Enabled);
        Assert.False(pagina.OnAc.Enabled);
        Assert.False(pagina.OnFullscreen.Enabled);
        Assert.False(pagina.OnExternalDisplay.Enabled);
        Assert.False(pagina.OnSessionLock.Enabled);
        Assert.False(pagina.OnIdle.Enabled);
        Assert.False(pagina.IdleMinutes.Enabled);
        Assert.False(pagina.OnSchedule.Enabled);
        Assert.False(pagina.ScheduleStartHour.Enabled);
        Assert.False(pagina.ScheduleStartMinute.Enabled);
        Assert.False(pagina.ScheduleEndHour.Enabled);
        Assert.False(pagina.ScheduleEndMinute.Enabled);
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.False(cb.Enabled));
        Assert.False(pagina.Programs.Enabled);
        Assert.False(pagina.ProgramName.Enabled);
        Assert.False(pagina.ProgramMode.Enabled);
        Assert.False(pagina.ProgramKeepAwake.Enabled);
        Assert.False(pagina.ProgramKeepScreenOn.Enabled);
        Assert.False(pagina.ProgramAdd.Enabled);
        Assert.False(pagina.ProgramCancel.Enabled);
        Assert.False(pagina.ProgramEdit.Enabled);
        Assert.False(pagina.ProgramRemove.Enabled);
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.False(pagina.ProgramMoveDown.Enabled);

        pagina.AutoOn.Checked = true;
        Assert.True(pagina.OnBattery.Enabled);
        Assert.True(pagina.OnAc.Enabled);
        Assert.True(pagina.OnFullscreen.Enabled);
        Assert.True(pagina.OnExternalDisplay.Enabled);
        Assert.True(pagina.OnSessionLock.Enabled);
        Assert.True(pagina.OnIdle.Enabled);
        Assert.False(pagina.IdleMinutes.Enabled);
        Assert.True(pagina.OnSchedule.Enabled);
        Assert.False(pagina.ScheduleStartHour.Enabled);
        Assert.False(pagina.ScheduleStartMinute.Enabled);
        Assert.False(pagina.ScheduleEndHour.Enabled);
        Assert.False(pagina.ScheduleEndMinute.Enabled);
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.False(cb.Enabled));
        Assert.True(pagina.Programs.Enabled);
        Assert.True(pagina.ProgramName.Enabled);
        Assert.True(pagina.ProgramMode.Enabled);
        Assert.True(pagina.ProgramKeepAwake.Enabled);
        Assert.False(pagina.ProgramKeepScreenOn.Enabled);

        pagina.OnIdle.SelectedItem = "Economia";
        Assert.True(pagina.IdleMinutes.Enabled);

        pagina.OnSchedule.SelectedItem = "Economia";
        Assert.True(pagina.ScheduleStartHour.Enabled);
        Assert.True(pagina.ScheduleStartMinute.Enabled);
        Assert.True(pagina.ScheduleEndHour.Enabled);
        Assert.True(pagina.ScheduleEndMinute.Enabled);
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.True(cb.Enabled));

        pagina.ProgramKeepAwake.Checked = true;
        Assert.True(pagina.ProgramKeepScreenOn.Enabled);

        pagina.Programs.SelectedIndex = 0;
        Assert.True(pagina.ProgramEdit.Enabled);
        Assert.True(pagina.ProgramRemove.Enabled);

        pagina.AutoOn.Checked = false;
        Assert.False(pagina.OnBattery.Enabled);
        Assert.False(pagina.OnAc.Enabled);
        Assert.False(pagina.OnFullscreen.Enabled);
        Assert.False(pagina.OnExternalDisplay.Enabled);
        Assert.False(pagina.OnSessionLock.Enabled);
        Assert.False(pagina.OnIdle.Enabled);
        Assert.False(pagina.IdleMinutes.Enabled);
        Assert.False(pagina.OnSchedule.Enabled);
        Assert.False(pagina.ScheduleStartHour.Enabled);
        Assert.False(pagina.ScheduleStartMinute.Enabled);
        Assert.False(pagina.ScheduleEndHour.Enabled);
        Assert.False(pagina.ScheduleEndMinute.Enabled);
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.False(cb.Enabled));
        Assert.False(pagina.Programs.Enabled);
        Assert.False(pagina.ProgramName.Enabled);
        Assert.False(pagina.ProgramMode.Enabled);
        Assert.False(pagina.ProgramKeepAwake.Enabled);
        Assert.False(pagina.ProgramKeepScreenOn.Enabled);
        Assert.False(pagina.ProgramAdd.Enabled);
        Assert.False(pagina.ProgramEdit.Enabled);
        Assert.False(pagina.ProgramRemove.Enabled);
        Assert.False(pagina.ProgramMoveUp.Enabled);
        Assert.False(pagina.ProgramMoveDown.Enabled);
    }

    [Fact]
    public void AutoBrightness_e_status_WMI_controlam_habilitacao_dos_campos_de_brilho()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        Assert.False(pagina.AutoBrightness.Checked);
        Assert.False(pagina.AutoBrightnessBattery.Enabled);
        Assert.False(pagina.AutoBrightnessAc.Enabled);

        pagina.AutoBrightness.Checked = true;
        Assert.True(pagina.AutoBrightnessBattery.Enabled);
        Assert.True(pagina.AutoBrightnessAc.Enabled);

        pagina.ShowBrightnessStatus(null);
        Assert.False(pagina.AutoBrightnessBattery.Enabled);
        Assert.False(pagina.AutoBrightnessAc.Enabled);

        pagina.Show(new Settings(AutoBrightness: true), startup: false);
        Assert.False(pagina.AutoBrightnessBattery.Enabled);
        Assert.False(pagina.AutoBrightnessAc.Enabled);

        pagina.ShowBrightnessStatus(new BrightnessInfo(70, [0, 50, 70, 100]));
        Assert.True(pagina.AutoBrightnessBattery.Enabled);
        Assert.True(pagina.AutoBrightnessAc.Enabled);

        pagina.AutoBrightness.Checked = false;
        Assert.False(pagina.AutoBrightnessBattery.Enabled);
        Assert.False(pagina.AutoBrightnessAc.Enabled);
    }

    [Fact]
    public void Editar_regra_de_programa_renomeia_no_lugar_remove_duplicata_e_suporta_cancelar_e_Escape()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.AutoOn.Checked = true;
        pagina.ProgramName.Text = "obs";
        pagina.ProgramMode.SelectedItem = "Alto";
        pagina.AddProgram();
        pagina.ProgramName.Text = "vlc";
        pagina.ProgramMode.SelectedItem = "Economia";
        pagina.AddProgram();

        // Renomeia a regra no índice 0 sem duplicar.
        pagina.Programs.SelectedIndex = 0;
        pagina.LoadSelectedProgramForEdit();
        Assert.Equal(0, pagina.EditingProgramIndex);
        Assert.True(pagina.ProgramCancel.Visible);
        Assert.True(pagina.ProgramCancel.Enabled);
        Assert.Equal("Atualizar", pagina.ProgramAdd.Text);

        pagina.ProgramName.Text = "handbrake";
        pagina.ProgramMode.SelectedItem = "Máximo";
        Assert.Equal("Atualizar", pagina.ProgramAdd.Text);
        pagina.AddProgram();

        Assert.Null(pagina.EditingProgramIndex);
        Assert.False(pagina.ProgramCancel.Visible);
        Assert.Equal(
            [new ProgramRule("handbrake", "Máximo"), new ProgramRule("obs", "Alto"), new ProgramRule("vlc", "Economia")],
            salvas[^1].Auto!.Programs!);

        // Renomear para um processo que já existe em outra linha substitui no índice editado e remove a duplicata.
        pagina.Programs.SelectedIndex = 0;
        pagina.LoadSelectedProgramForEdit();
        pagina.ProgramName.Text = "VLC.exe";
        pagina.ProgramMode.SelectedItem = "Frio";
        pagina.AddProgram();

        Assert.Equal(
            [new ProgramRule("VLC.exe", "Frio"), new ProgramRule("obs", "Alto")],
            salvas[^1].Auto!.Programs!);

        // Cancelar pelo botão ProgramCancel restaura o editor sem alterar regras salvas.
        int salvasAntesCancelar = salvas.Count;
        pagina.Programs.SelectedIndex = 1;
        pagina.LoadSelectedProgramForEdit();
        pagina.ProgramName.Text = "editado";
        pagina.ProgramKeepAwake.Checked = true;
        pagina.ProgramCancel.PerformClick();

        Assert.Null(pagina.EditingProgramIndex);
        Assert.False(pagina.ProgramCancel.Visible);
        Assert.Equal("", pagina.ProgramName.Text);
        Assert.Equal("Frio", pagina.ProgramMode.SelectedItem);
        Assert.False(pagina.ProgramKeepAwake.Checked);
        Assert.False(pagina.ProgramKeepScreenOn.Checked);
        Assert.False(pagina.ProgramStatus.Visible);
        Assert.Equal(salvasAntesCancelar, salvas.Count);

        // Cancelar via Escape nos campos do editor.
        foreach (Control editorInput in new Control[] { pagina.ProgramName, pagina.ProgramMode, pagina.ProgramKeepAwake, pagina.ProgramKeepScreenOn })
        {
            pagina.Programs.SelectedIndex = 0;
            pagina.LoadSelectedProgramForEdit();
            Assert.Equal(0, pagina.EditingProgramIndex);

            var esc = EnviarKeyDown(editorInput, Keys.Escape);
            Assert.True(esc.Handled);
            Assert.True(esc.SuppressKeyPress);
            Assert.Null(pagina.EditingProgramIndex);
            Assert.False(pagina.ProgramCancel.Visible);
            Assert.Equal("", pagina.ProgramName.Text);
            Assert.Equal(salvasAntesCancelar, salvas.Count);
        }
    }

    [Fact]
    public void Remover_mover_ou_Show_externo_invalida_indice_de_edicao_de_regra()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.AutoOn.Checked = true;
        pagina.ProgramName.Text = "obs";
        pagina.ProgramMode.SelectedItem = "Alto";
        pagina.AddProgram();
        var inicial = salvas[^1];

        // Show com as mesmas regras preserva o índice em edição.
        pagina.Programs.SelectedIndex = 0;
        pagina.LoadSelectedProgramForEdit();
        pagina.Show(inicial with { ShowModeOsd = false }, startup: false);
        Assert.Equal(0, pagina.EditingProgramIndex);
        Assert.True(pagina.ProgramCancel.Visible);

        // MoveProgram invalida o índice em edição.
        pagina.Programs.SelectedIndex = 0;
        pagina.MoveProgram(1);
        Assert.Null(pagina.EditingProgramIndex);
        Assert.False(pagina.ProgramCancel.Visible);

        // RemoveProgram invalida o índice em edição.
        pagina.Programs.SelectedIndex = 0;
        pagina.LoadSelectedProgramForEdit();
        pagina.Programs.SelectedIndex = 0;
        pagina.RemoveProgram();
        Assert.Null(pagina.EditingProgramIndex);
        Assert.False(pagina.ProgramCancel.Visible);

        // Show externo com lista alterada invalida o índice em edição.
        pagina.Programs.SelectedIndex = 0;
        pagina.LoadSelectedProgramForEdit();
        Assert.Equal(0, pagina.EditingProgramIndex);
        pagina.Show(new Settings(Auto: new AutoRules(Enabled: true, Programs: [])), startup: false);
        Assert.Null(pagina.EditingProgramIndex);
        Assert.False(pagina.ProgramCancel.Visible);
        Assert.False(pagina.ProgramStatus.Visible);
    }

    [Fact]
    public void Atalhos_opcionais_iniciam_recolhidos_alternam_expansao_e_contam_configurados()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        pagina.Size = new Size(820, 600);
        pagina.ListPanel.Size = new Size(820, 600);
        pagina.UpdateWrap(force: true);

        Assert.False(pagina.OptionalHotkeysExpanded);
        Assert.False(pagina.OptionalHotkeysPanel.Visible);
        Assert.Contains("Mais atalhos opcionais (0/10 configurados)", pagina.OptionalHotkeysToggle.Text);
        Assert.Same(pagina.ListPanel, pagina.HotkeyStatus.Parent);
        Assert.Same(pagina.ListPanel, pagina.CycleModeHotkeyStatus.Parent);
        Assert.Same(pagina.ListPanel, pagina.QuickPanelHotkeyStatus.Parent);
        Assert.Same(pagina.OptionalHotkeysPanel, pagina.GetHotkeyStatus(TrayApp.HotkeyAction.CycleModeBackward).Parent);
        Assert.Same(pagina.OptionalHotkeysPanel, pagina.GetHotkeyStatus(TrayApp.HotkeyAction.TogglePill).Parent);
        Assert.Same(pagina.OptionalHotkeysPanel, pagina.GetHotkeyStatus(TrayApp.HotkeyAction.ModeMaximo).Parent);

        pagina.OptionalHotkeysToggle.PerformClick();
        Assert.True(pagina.OptionalHotkeysExpanded);
        Assert.True(pagina.OptionalHotkeysPanel.Visible);
        Assert.Contains("Ocultar atalhos opcionais (0/10 configurados)", pagina.OptionalHotkeysToggle.Text);
        Assert.InRange(pagina.OptionalHotkeysPanel.MaximumSize.Width, 120, pagina.ListPanel.ClientSize.Width);

        pagina.Show(new Settings(TogglePillHotkey: "Ctrl+Alt+T", ModeFrioHotkey: "Ctrl+Alt+2"), startup: false);
        Assert.True(pagina.OptionalHotkeysExpanded);
        Assert.Contains("Ocultar atalhos opcionais (2/10 configurados)", pagina.OptionalHotkeysToggle.Text);

        pagina.OptionalHotkeysToggle.PerformClick();
        Assert.False(pagina.OptionalHotkeysExpanded);
        Assert.False(pagina.OptionalHotkeysPanel.Visible);
        Assert.Contains("Mais atalhos opcionais (2/10 configurados)", pagina.OptionalHotkeysToggle.Text);
    }

    [Fact]
    public void Erro_em_atalho_opcional_no_Show_ou_ImportSettingsClick_expande_grupo_automaticamente()
    {
        List<Settings> salvas = [];
        using var paginaShow = Pagina(salvas);
        Assert.False(paginaShow.OptionalHotkeysExpanded);

        // Erro em atalho principal não expande o grupo opcional.
        paginaShow.Show(
            new Settings(),
            startup: false,
            new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
            {
                [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Conflict("Conflito no atalho principal."),
            });
        Assert.False(paginaShow.OptionalHotkeysExpanded);
        Assert.False(paginaShow.OptionalHotkeysPanel.Visible);

        // Erro em atalho opcional expande automaticamente e exibe o status inline.
        paginaShow.Show(
            new Settings(ModeFrioHotkey: "Ctrl+Alt+2"),
            startup: false,
            new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
            {
                [TrayApp.HotkeyAction.ModeFrio] = HotkeySlotState.Conflict("Ctrl+Alt+2 já está em uso."),
            });
        Assert.True(paginaShow.OptionalHotkeysExpanded);
        Assert.True(paginaShow.OptionalHotkeysPanel.Visible);
        var modeFrioStatus = paginaShow.GetHotkeyStatus(TrayApp.HotkeyAction.ModeFrio);
        Assert.True(modeFrioStatus.Visible);
        Assert.Equal("Ctrl+Alt+2 já está em uso.", modeFrioStatus.Text);
        Assert.Equal(Theme.TempHot, modeFrioStatus.ForeColor);

        // Erro em atalho opcional retornado por ImportSettingsClick também expande automaticamente.
        using var paginaImport = new SettingsPage(
            change: _ => null,
            setStartup: _ => { },
            importSettings: _ => new SettingsImportResult(
                Success: true,
                Message: "Configurações importadas com aviso nos atalhos.",
                IsWarning: true,
                HotkeyWarnings: new Dictionary<TrayApp.HotkeyAction, string>
                {
                    [TrayApp.HotkeyAction.ToggleBackground] = "Conflito em Ctrl+Alt+B.",
                }),
            pickImportPath: () => @"C:\temp\backup.json");
        Assert.False(paginaImport.OptionalHotkeysExpanded);
        Assert.False(paginaImport.OptionalHotkeysPanel.Visible);

        paginaImport.ImportSettingsClick();
        Assert.True(paginaImport.OptionalHotkeysExpanded);
        Assert.True(paginaImport.OptionalHotkeysPanel.Visible);
        var bgStatus = paginaImport.GetHotkeyStatus(TrayApp.HotkeyAction.ToggleBackground);
        Assert.True(bgStatus.Visible);
        Assert.Equal("Conflito em Ctrl+Alt+B.", bgStatus.Text);
        Assert.Equal(Theme.TempHot, bgStatus.ForeColor);
    }

    [Fact]
    public void Barra_de_salto_fixa_destaca_secao_ativa_e_rola_para_o_cabecalho_alvo()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);
        using var form = new MainForm(_ => { }, (_, _) => { }, openFan: null, new Panel(), pagina);
        form.Size = new Size(820, 600);
        form.Show();
        form.ShowTab(PanelTab.Settings);

        Assert.Equal(DockStyle.Top, pagina.SectionJumpBar.Dock);
        Assert.Equal(6, pagina.SectionJumpButtons.Count);
        Assert.Equal("Pílula", pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].Text);
        Assert.Equal("Atalhos", pagina.SectionJumpButtons[SettingsPage.SettingsSection.Hotkeys].Text);
        Assert.Equal("Alertas", pagina.SectionJumpButtons[SettingsPage.SettingsSection.Alerts].Text);
        Assert.Equal("Automático", pagina.SectionJumpButtons[SettingsPage.SettingsSection.AutoMode].Text);
        Assert.Equal("Sistema", pagina.SectionJumpButtons[SettingsPage.SettingsSection.System].Text);
        Assert.Equal("Diagnóstico", pagina.SectionJumpButtons[SettingsPage.SettingsSection.Diagnostics].Text);

        Assert.Equal(SettingsPage.SettingsSection.Pill, pagina.ActiveSection);
        Assert.Equal(Theme.Accent, pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].BackColor);
        Assert.Equal(Color.Black, pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].ForeColor);
        Assert.Equal(Theme.Raised, pagina.SectionJumpButtons[SettingsPage.SettingsSection.Alerts].BackColor);

        pagina.SectionJumpButtons[SettingsPage.SettingsSection.System].PerformClick();
        Assert.Equal(SettingsPage.SettingsSection.System, pagina.ActiveSection);
        Assert.Equal(Theme.Accent, pagina.SectionJumpButtons[SettingsPage.SettingsSection.System].BackColor);
        Assert.Equal(Theme.Raised, pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].BackColor);
        Assert.True(pagina.ListPanel.AutoScrollPosition.Y < 0);

        pagina.SectionJumpButtons[SettingsPage.SettingsSection.AutoMode].PerformClick();
        Assert.Equal(SettingsPage.SettingsSection.AutoMode, pagina.ActiveSection);
        Assert.Equal(Theme.Accent, pagina.SectionJumpButtons[SettingsPage.SettingsSection.AutoMode].BackColor);
        Assert.Equal(Theme.Raised, pagina.SectionJumpButtons[SettingsPage.SettingsSection.System].BackColor);

        pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].PerformClick();
        Assert.Equal(SettingsPage.SettingsSection.Pill, pagina.ActiveSection);
        Assert.Equal(Theme.Accent, pagina.SectionJumpButtons[SettingsPage.SettingsSection.Pill].BackColor);
        Assert.Equal(0, pagina.ListPanel.AutoScrollPosition.Y);
    }

    [Fact]
    public void PillOpacityPresetButtons_destacam_preset_ativo_em_Show_clique_e_edicao_numerica()
    {
        List<Settings> salvas = [];
        using var pagina = Pagina(salvas);

        void AssertPresetHighlight(int? expectedPreset)
        {
            foreach (var (preset, button) in pagina.PillOpacityPresetButtons)
            {
                bool active = expectedPreset == preset;
                Assert.Equal(active ? Theme.Accent : Theme.Raised, button.BackColor);
                Assert.Equal(active ? Color.Black : Theme.Fg, button.ForeColor);
                string expectedName = active
                    ? $"Definir opacidade da pílula em {preset}%, selecionado"
                    : $"Definir opacidade da pílula em {preset}%";
                Assert.Equal(expectedName, button.AccessibleName);
            }
        }

        // Show com 80% destaca 80%.
        pagina.Show(new Settings(PillOpacityPercent: 80), startup: false);
        AssertPresetHighlight(80);

        // Clique em 60% destaca 60%.
        pagina.PillOpacityPresetButtons[60].PerformClick();
        Assert.Equal(60m, pagina.PillOpacity.Value);
        AssertPresetHighlight(60);

        // Edição numérica para valor fora dos presets (75%) limpa todos os destaques imediatamente.
        pagina.PillOpacity.Value = 75;
        AssertPresetHighlight(null);

        // Edição numérica de volta para um preset (100%) volta a destacar 100%.
        pagina.PillOpacity.Value = 100;
        AssertPresetHighlight(100);
    }

    [Fact]
    public void OnIdle_e_OnSchedule_descartam_edicoes_numericas_pendentes_ao_voltar_para_nenhum()
    {
        var atual = new Settings(Auto: new AutoRules(Enabled: true, OnIdle: "Economia", IdleMinutes: 10, OnSchedule: "Economia", ScheduleStart: "22:00", ScheduleEnd: "07:00"));
        using var pagina = new SettingsPage(
            edit =>
            {
                atual = edit(atual);
                return null;
            },
            _ => { });
        pagina.Show(atual, startup: false);

        pagina.IdleMinutes.Value = 30;
        Assert.True(pagina.HasPendingNumericChanges);
        pagina.OnIdle.SelectedIndex = 0;
        Assert.False(pagina.IdleMinutes.Enabled);
        Assert.False(pagina.HasPendingNumericChanges);
        pagina.FlushNumericDebounceForTest();
        Assert.Null(atual.Auto?.OnIdle);
        Assert.Equal(10, atual.Auto?.IdleMinutes);

        pagina.ScheduleStartHour.Value = 21;
        pagina.ScheduleEndHour.Value = 6;
        Assert.True(pagina.HasPendingNumericChanges);
        pagina.OnSchedule.SelectedIndex = 0;
        Assert.False(pagina.ScheduleStartHour.Enabled);
        Assert.False(pagina.ScheduleStartMinute.Enabled);
        Assert.False(pagina.ScheduleEndHour.Enabled);
        Assert.False(pagina.ScheduleEndMinute.Enabled);
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.False(cb.Enabled));
        Assert.False(pagina.HasPendingNumericChanges);
        pagina.FlushNumericDebounceForTest();
        Assert.Null(atual.Auto?.OnSchedule);
        Assert.Equal("22:00", atual.Auto?.ScheduleStart);
        Assert.Equal("07:00", atual.Auto?.ScheduleEnd);
    }

    [Fact]
    public void ScheduleDayChecks_impede_desmarcar_ultimo_dia_ativo()
    {
        var atual = new Settings(Auto: new AutoRules(
            Enabled: true,
            OnSchedule: "Economia",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00",
            ScheduleDays: [DayOfWeek.Monday]));
        int mudancas = 0;
        using var pagina = new SettingsPage(
            edit =>
            {
                atual = edit(atual);
                mudancas++;
                return null;
            },
            _ => { });
        pagina.Show(atual, startup: false);

        Assert.True(pagina.ScheduleDayChecks[DayOfWeek.Monday].Checked);
        Assert.False(pagina.ScheduleDayChecks[DayOfWeek.Monday].Enabled);
        foreach (var day in AutoMode.WeekDaysOrder.Where(d => d != DayOfWeek.Monday))
        {
            Assert.False(pagina.ScheduleDayChecks[day].Checked);
            Assert.True(pagina.ScheduleDayChecks[day].Enabled);
        }

        // Tentar desmarcar o último dia ativo reverte e não persiste lista vazia.
        int antes = mudancas;
        pagina.ScheduleDayChecks[DayOfWeek.Monday].Checked = false;
        Assert.True(pagina.ScheduleDayChecks[DayOfWeek.Monday].Checked);
        Assert.False(pagina.ScheduleDayChecks[DayOfWeek.Monday].Enabled);
        Assert.Equal(antes, mudancas);
        Assert.Equal([DayOfWeek.Monday], atual.Auto?.ScheduleDays);

        // Marcar um segundo dia reabilita todos os dias; desmarcar novamente trava o último.
        pagina.ScheduleDayChecks[DayOfWeek.Tuesday].Checked = true;
        Assert.All(pagina.ScheduleDayChecks.Values, cb => Assert.True(cb.Enabled));
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Tuesday], atual.Auto?.ScheduleDays);

        pagina.ScheduleDayChecks[DayOfWeek.Tuesday].Checked = false;
        Assert.False(pagina.ScheduleDayChecks[DayOfWeek.Monday].Enabled);
        Assert.True(pagina.ScheduleDayChecks[DayOfWeek.Tuesday].Enabled);
        Assert.Equal([DayOfWeek.Monday], atual.Auto?.ScheduleDays);
    }

    [Fact]
    public void ScheduleStatus_exibe_alerta_inline_para_horarios_iguais_e_oculta_quando_valido_ou_inativo()
    {
        var atual = new Settings(Auto: new AutoRules(
            Enabled: true,
            OnSchedule: "Economia",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00"));
        using var pagina = new SettingsPage(
            edit =>
            {
                atual = edit(atual);
                return null;
            },
            _ => { });
        pagina.Show(atual, startup: false);

        Assert.False(pagina.ScheduleStatus.Visible);

        // Igualar início e fim mostra alerta imediatamente durante a edição (sem esperar debounce).
        pagina.ScheduleEndHour.Value = 22;
        Assert.True(pagina.ScheduleStatus.Visible);
        Assert.Equal(Theme.TempHot, pagina.ScheduleStatus.ForeColor);
        Assert.Equal(AccessibleRole.Alert, pagina.ScheduleStatus.AccessibleRole);
        Assert.Contains("Horário de início e fim iguais", pagina.ScheduleStatus.Text);

        // Desativar OnSchedule ou AutoOn oculta o alerta.
        pagina.OnSchedule.SelectedIndex = 0;
        Assert.False(pagina.ScheduleStatus.Visible);

        pagina.OnSchedule.SelectedItem = "Economia";
        Assert.True(pagina.ScheduleStatus.Visible);

        pagina.AutoOn.Checked = false;
        Assert.False(pagina.ScheduleStatus.Visible);

        pagina.AutoOn.Checked = true;
        Assert.True(pagina.ScheduleStatus.Visible);

        // Diferenciar os horários oculta o alerta imediatamente.
        pagina.ScheduleEndMinute.Value = 30;
        Assert.False(pagina.ScheduleStatus.Visible);
    }

    [Fact]
    public void ScheduleDays_vazio_legado_mantem_dias_habilitados_e_exibe_alerta_ate_marcar_um_dia()
    {
        var atual = new Settings(Auto: new AutoRules(
            Enabled: true,
            OnSchedule: "Economia",
            ScheduleStart: "22:00",
            ScheduleEnd: "07:00",
            ScheduleDays: []));
        using var pagina = new SettingsPage(
            edit =>
            {
                atual = edit(atual);
                return null;
            },
            _ => { });
        pagina.Show(atual, startup: false);

        Assert.All(pagina.ScheduleDayChecks.Values, cb =>
        {
            Assert.False(cb.Checked);
            Assert.True(cb.Enabled);
        });
        Assert.True(pagina.ScheduleStatus.Visible);
        Assert.Equal(Theme.TempHot, pagina.ScheduleStatus.ForeColor);
        Assert.Equal(AccessibleRole.Alert, pagina.ScheduleStatus.AccessibleRole);
        Assert.Contains("Nenhum dia selecionado", pagina.ScheduleStatus.Text);

        // Ao marcar o primeiro dia, o alerta some e esse único dia passa a ficar protegido.
        pagina.ScheduleDayChecks[DayOfWeek.Monday].Checked = true;
        Assert.False(pagina.ScheduleStatus.Visible);
        Assert.False(pagina.ScheduleDayChecks[DayOfWeek.Monday].Enabled);
        foreach (var day in AutoMode.WeekDaysOrder.Where(d => d != DayOfWeek.Monday))
            Assert.True(pagina.ScheduleDayChecks[day].Enabled);
        Assert.Equal([DayOfWeek.Monday], atual.Auto?.ScheduleDays);
    }
}
