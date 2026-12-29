using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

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
    public void ChangeSettingsCore_em_falha_ao_salvar_reverte_atalhos_e_preserva_estado_e_hooks()
    {
        var previous = new Settings(Hotkey: "Ctrl+Alt+D", CycleModeHotkey: "Ctrl+Alt+M", AlertCelsius: 85, ShowModeOsd: true, AutoRefreshRate: false, CheckUpdates: false);
        var live = new Dictionary<TrayApp.HotkeyAction, string>
        {
            [TrayApp.HotkeyAction.DisplayOff] = "Ctrl+Alt+D",
            [TrayApp.HotkeyAction.CycleMode] = "Ctrl+Alt+M",
        };
        var states = new Dictionary<TrayApp.HotkeyAction, HotkeySlotState>
        {
            [TrayApp.HotkeyAction.DisplayOff] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.CycleMode] = HotkeySlotState.Active(),
            [TrayApp.HotkeyAction.QuickPanel] = HotkeySlotState.Disabled(),
        };
        bool Register(TrayApp.HotkeyAction a, string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) { live.Remove(a); return true; }
            if (t == "Ctrl+Alt+X") return false;
            live[a] = t;
            return true;
        }

        int committed = 0, postSave = 0, synced = 0;
        var initialUpdate = new UpdateInfo(AppVersion.Parse("1.2.3")!, "v1.2.3", "https://example.invalid/setup.exe", "ThermoBook-Setup.exe", 1, null, "x");
        var initialUi = UpdateUiState.Available(initialUpdate);

        // Falha ao salvar: reverte atalho, não commita runtime/update, pula hooks pós-save, sincroniza UI e retorna erro.
        string? err = TrayApp.ChangeSettingsCore(
            previous,
            s => s with { Hotkey = "Ctrl+Alt+K", AlertCelsius = 92, ShowModeOsd = false, AutoRefreshRate = true, CheckUpdates = true },
            Register, live.ContainsKey, states,
            installing: false, initialUpdate, initialUi,
            trySave: _ => false,
            commitRuntime: (_, _, _, _) => committed++,
            applyPostSave: (_, _) => postSave++,
            syncViews: () => synced++);

        Assert.NotNull(err);
        Assert.Equal("Ctrl+Alt+D", live[TrayApp.HotkeyAction.DisplayOff]);
        Assert.Equal(HotkeyRegistrationStatus.Active, states[TrayApp.HotkeyAction.DisplayOff].Status);
        Assert.Equal(0, committed);
        Assert.Equal(0, postSave);
        Assert.Equal(1, synced);

        // Falha ao salvar mesmo quando ReconcileHotkeys retornou aviso: ainda retorna erro não-nulo.
        string? errWarn = TrayApp.ChangeSettingsCore(
            previous,
            s => s with { Hotkey = "Ctrl+Alt+X" },
            Register, live.ContainsKey, states,
            installing: false, initialUpdate, initialUi,
            trySave: _ => false,
            commitRuntime: (_, _, _, _) => committed++,
            applyPostSave: (_, _) => postSave++,
            syncViews: () => synced++);

        Assert.NotNull(errWarn);
        Assert.Contains("salvar", errWarn, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, committed);
        Assert.Equal(0, postSave);

        // Sucesso ao salvar: commita runtime e executa hooks pós-save.
        bool invalidated = false, triggered = false;
        string? okErr = TrayApp.ChangeSettingsCore(
            previous,
            s => s with { Hotkey = "Ctrl+Alt+K", CheckUpdates = true },
            Register, live.ContainsKey, states,
            installing: false, initialUpdate, initialUi,
            trySave: _ => true,
            commitRuntime: (_, _, _, inv) => { committed++; invalidated = inv; },
            applyPostSave: (_, trig) => { postSave++; triggered = trig; },
            syncViews: () => synced++);

        Assert.Null(okErr);
        Assert.Equal("Ctrl+Alt+K", live[TrayApp.HotkeyAction.DisplayOff]);
        Assert.Equal(1, committed);
        Assert.Equal(1, postSave);
        Assert.True(invalidated);
        Assert.True(triggered);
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

        // Em Idle pausa apenas quando histórico, AutoCool, Auto e os alertas opcionais estão desligados.
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(allOff, SystemActivityMode.Idle));
        Assert.True(SystemActivityPolicy.ShouldPauseSensors(autoDisabled, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyHistory, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyAutoCool, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(onlyAutoMode, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOff with { GpuAlertCelsius = 85 }, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOff with { RamAlertPercent = 90 }, SystemActivityMode.Idle));
        Assert.False(SystemActivityPolicy.ShouldPauseSensors(allOff with { LowBatteryAlertPercent = 20 }, SystemActivityMode.Idle));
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
