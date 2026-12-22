using System.Runtime.InteropServices;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class ClamshellModeTests
{
    private static readonly Guid PlanA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PlanB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void DisplayConfig_structs_tem_tamanhos_exatos_da_API_Win32()
    {
        Assert.Equal(72, Marshal.SizeOf<DisplayService.DisplayConfigPathInfo>());
        Assert.Equal(64, Marshal.SizeOf<DisplayService.DisplayConfigModeInfo>());
        Assert.Equal(420, Marshal.SizeOf<DisplayService.DisplayConfigTargetDeviceName>());
    }

    [Theory]
    [InlineData(0x80000000u, true)]  // Internal
    [InlineData(6u, true)]           // Lvds
    [InlineData(11u, true)]          // DisplayPortEmbedded (eDP)
    [InlineData(13u, true)]          // UdiEmbedded
    [InlineData(5u, false)]          // Hdmi
    [InlineData(10u, false)]         // DisplayPortExternal
    [InlineData(4u, false)]          // Dvi
    [InlineData(16u, false)]         // IndirectWired (USB-C / DisplayLink)
    public void DisplayService_classifica_tecnologias_internas_e_externas(uint rawTech, bool expectedInternal)
    {
        Assert.Equal(expectedInternal, DisplayService.IsInternalTechnology((DisplayOutputTechnology)rawTech));
    }

    [Fact]
    public void DisplayService_detecta_monitor_externo_somente_quando_ativo_disponivel_e_nao_interno()
    {
        var internalOnly = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.DisplayPortEmbedded, "Internal"),
        };
        Assert.False(DisplayService.HasExternalDisplay(internalOnly));

        var inactiveExternal = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.Internal),
            new DisplayTargetInfo(IsActive: false, TargetAvailable: true, DisplayOutputTechnology.Hdmi, "LG UltraGear"),
        };
        Assert.False(DisplayService.HasExternalDisplay(inactiveExternal));

        var unavailableExternal = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: false, DisplayOutputTechnology.DisplayPortExternal, "Dell"),
        };
        Assert.False(DisplayService.HasExternalDisplay(unavailableExternal));

        var virtualOnly = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.IndirectVirtual, "Virtual"),
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.Other, "Other"),
        };
        Assert.False(DisplayService.HasExternalDisplay(virtualOnly));

        var activeHdmi = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.DisplayPortEmbedded, "eDP"),
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.Hdmi, "Samsung"),
        };
        Assert.True(DisplayService.HasExternalDisplay(activeHdmi));

        var activeUsbCDock = new[]
        {
            new DisplayTargetInfo(IsActive: true, TargetAvailable: true, DisplayOutputTechnology.IndirectWired, "USB-C Dock"),
        };
        Assert.True(DisplayService.HasExternalDisplay(activeUsbCDock));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public void ClamshellMode_ShouldActivate_exige_recurso_tomada_e_monitor_externo(
        bool enabled, bool onAc, bool hasExternal, bool expected)
    {
        Assert.Equal(expected, ClamshellMode.ShouldActivate(enabled, onAc, hasExternal));
    }

    [Fact]
    public void ClamshellMode_ativa_no_dock_salva_snapshot_antes_de_gravar_e_restaura_no_undock()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 1 }; // 1 = Suspender
        var events = new List<string>();
        Settings persisted = new(AutoClamshell: true);
        int commits = 0;

        var activated = ClamshellMode.Reconcile(
            persisted,
            onAc: true,
            hasExternalDisplay: true,
            PlanA,
            readAc: (p, sub, set) => sub == PowerService.SubButtons && set == PowerService.LidAction && acLid.TryGetValue(p, out var v) ? v : null,
            writeAc: (p, sub, set, v) =>
            {
                Assert.Equal(PowerService.SubButtons, sub);
                Assert.Equal(PowerService.LidAction, set);
                events.Add($"write:{v}");
                acLid[p] = v;
                return true;
            },
            save: s =>
            {
                events.Add($"save:{(s.ClamshellPlans is { Count: > 0 } ? "on" : "off")}");
                persisted = s;
            },
            commit: () =>
            {
                events.Add("commit");
                commits++;
            });

        Assert.Equal(ClamshellTransition.Activated, activated.Transition);
        Assert.True(ClamshellMode.IsActive(activated.Settings));
        Assert.Equal(1u, activated.Settings.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal(0u, acLid[PlanA]);
        Assert.Equal(1, commits);
        Assert.Equal(["save:on", "write:0", "commit"], events);

        // Nova conciliação no mesmo estado não grava nem dispara transição duplicada.
        events.Clear();
        var noop = ClamshellMode.Reconcile(
            activated.Settings,
            onAc: true,
            hasExternalDisplay: true,
            PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (_, _, _, _) => { events.Add("unexpected-write"); return true; },
            save: _ => events.Add("unexpected-save"),
            commit: () => events.Add("unexpected-commit"));
        Assert.Equal(ClamshellTransition.None, noop.Transition);
        Assert.Empty(events);

        // Desconectar monitor externo restaura exatamente 1 e remove snapshot.
        var deactivated = ClamshellMode.Reconcile(
            activated.Settings,
            onAc: true,
            hasExternalDisplay: false,
            PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { events.Add($"write:{v}"); acLid[p] = v; return true; },
            save: s => { events.Add("save:off"); persisted = s; },
            commit: () => { events.Add("commit"); commits++; });

        Assert.Equal(ClamshellTransition.Deactivated, deactivated.Transition);
        Assert.False(ClamshellMode.IsActive(deactivated.Settings));
        Assert.Null(deactivated.Settings.ClamshellPlans);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.Equal(2, commits);
        Assert.Equal(["write:1", "commit", "save:off"], events);
    }

    [Fact]
    public void ClamshellMode_restaura_ao_tirar_da_tomada_ou_desligar_recurso()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 2 }; // 2 = Hibernar
        Settings current = new(AutoClamshell: true);

        var docked = ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);
        Assert.Equal(0u, acLid[PlanA]);

        // Tira da tomada (bateria): restaura 2.
        var onBattery = ClamshellMode.Reconcile(
            docked.Settings, onAc: false, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);
        Assert.Equal(ClamshellTransition.Deactivated, onBattery.Transition);
        Assert.Equal(2u, acLid[PlanA]);
        Assert.Null(onBattery.Settings.ClamshellPlans);

        // Liga novamente no dock e desliga a configuração AutoClamshell.
        var redocked = ClamshellMode.Reconcile(
            onBattery.Settings, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);
        Assert.Equal(0u, acLid[PlanA]);

        var disabled = ClamshellMode.Reconcile(
            redocked.Settings with { AutoClamshell = false }, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);
        Assert.Equal(ClamshellTransition.Deactivated, disabled.Transition);
        Assert.Equal(2u, acLid[PlanA]);
        Assert.Null(disabled.Settings.ClamshellPlans);
    }

    [Fact]
    public void ClamshellMode_restaura_plano_anterior_e_aplica_no_novo_ao_trocar_plano_docado()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 1, [PlanB] = 3 };
        Settings current = new(AutoClamshell: true);

        var onA = ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);
        Assert.Equal(0u, acLid[PlanA]);
        Assert.Equal(3u, acLid[PlanB]);

        var switchedToB = ClamshellMode.Reconcile(
            onA.Settings, onAc: true, hasExternalDisplay: true, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => current = s);

        Assert.Equal(ClamshellTransition.None, switchedToB.Transition); // já estava ativo
        Assert.Equal(1u, acLid[PlanA]); // plano A restaurado
        Assert.Equal(0u, acLid[PlanB]); // plano B em Do Nothing
        Assert.Single(switchedToB.Settings.ClamshellPlans!);
        Assert.Equal(3u, switchedToB.Settings.ClamshellPlans![PlanB.ToString()]);
    }

    [Fact]
    public void ClamshellMode_recupera_snapshot_residual_na_inicializacao_e_reaplica_sem_sobrescrever_original()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 1 };
        var leftover = new Settings(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });

        // Reiniciou ainda docado: reaplica 0 sem perder o original 1.
        var reapplied = ClamshellMode.Reconcile(
            leftover, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: _ => { },
            reapply: true);
        Assert.Equal(ClamshellTransition.None, reapplied.Transition);
        Assert.Equal(0u, acLid[PlanA]);
        Assert.Equal(1u, reapplied.Settings.ClamshellPlans![PlanA.ToString()]);

        // Reiniciou fora do dock com snapshot residual: restaura 1 e limpa snapshot.
        Settings persisted = leftover;
        var recovered = ClamshellMode.Reconcile(
            leftover, onAc: false, hasExternalDisplay: false, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => persisted = s,
            reapply: true);
        Assert.Equal(ClamshellTransition.Deactivated, recovered.Transition);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.Null(persisted.ClamshellPlans);
    }

    [Fact]
    public void ClamshellMode_faz_rollback_se_commit_falhar_na_ativacao()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 1 };
        Settings persisted = new(AutoClamshell: true);

        Assert.Throws<InvalidOperationException>(() => ClamshellMode.Reconcile(
            persisted, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => persisted = s,
            commit: () => throw new InvalidOperationException("falha simulada")));

        Assert.Equal(1u, acLid[PlanA]);
        Assert.Null(persisted.ClamshellPlans);
    }

    [Fact]
    public void ClamshellMode_ignora_graciosamente_quando_plano_nao_tem_configuracao_de_tampa()
    {
        Settings persisted = new(AutoClamshell: true);
        bool saved = false;

        var result = ClamshellMode.Reconcile(
            persisted, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (_, _, _) => null,
            writeAc: (_, _, _, _) => true,
            save: _ => saved = true);

        Assert.Equal(ClamshellTransition.None, result.Transition);
        Assert.False(saved);
        Assert.Null(result.Settings.ClamshellPlans);
    }

    [Fact]
    public void BackgroundMode_manual_e_ClamshellMode_mantem_snapshots_e_timer_isolados()
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (1, 1),
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (0, 0),
        };
        Settings current = new(AutoClamshell: true);
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

        // 1. Docado: ClamshellMode ativa (altera apenas AC da tampa; DC continua 1).
        var docked = ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s);
        Assert.Equal((0u, 1u), power[(PlanA, PowerService.LidAction)]);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]);

        // 2. Usuário inicia BackgroundMode manual de 1 hora enquanto docado.
        current = BackgroundMode.Enable(
            current, PlanA,
            read: (p, _, set) => power[(p, set)],
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s,
            duration: TimeSpan.FromHours(1),
            nowUtc: now);
        Assert.True(BackgroundMode.IsOn(current));
        Assert.Equal(now.AddHours(1), current.BackgroundUntilUtc);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]); // snapshot do clamshell intacto

        // 3. Usuário desdoca antes do timer de 1 hora acabar: BackgroundMode e timer seguem intactos.
        var undocked = ClamshellMode.Reconcile(
            current, onAc: false, hasExternalDisplay: false, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s);
        Assert.Equal(ClamshellTransition.Deactivated, undocked.Transition);
        Assert.Null(current.ClamshellPlans);
        Assert.True(BackgroundMode.IsOn(current));
        Assert.Equal(now.AddHours(1), current.BackgroundUntilUtc);
        Assert.Equal(0u, power[(PlanA, PowerService.LidAction)].Dc); // DC do BackgroundMode não foi alterado
    }

    [Fact]
    public void ClamshellMode_ao_ativar_com_BackgroundMode_ja_ligado_usa_valor_AC_original_do_BackgroundPlans()
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (1, 1),
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (0, 0),
        };
        Settings current = new(AutoClamshell: true);

        // BackgroundMode liga antes de docar (salva 1 em BackgroundPlans e grava 0 em Windows).
        current = BackgroundMode.Enable(
            current, PlanA,
            read: (p, _, set) => power[(p, set)],
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s);
        Assert.Equal(0u, power[(PlanA, PowerService.LidAction)].Ac);

        // Agora doca: ClamshellMode deve guardar 1 (não 0!) em ClamshellPlans.
        var docked = ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s);
        Assert.Equal(ClamshellTransition.Activated, docked.Transition);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]);

        // Usuário desliga o BackgroundMode ainda docado e o controlador reaplica clamshell.
        current = BackgroundMode.Disable(
            current,
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s);
        Assert.Equal(1u, power[(PlanA, PowerService.LidAction)].Ac);

        ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s,
            reapply: true);
        Assert.Equal(0u, power[(PlanA, PowerService.LidAction)].Ac);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]);
    }

    [Fact]
    public void SettingsStore_salva_e_carrega_AutoClamshell_e_ClamshellPlans_com_retrocompatibilidade()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"thermobook-clamshell-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            store.Save(new Settings(
                AutoClamshell: true,
                ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 }));

            var loaded = store.Load();
            Assert.True(loaded.AutoClamshell);
            Assert.NotNull(loaded.ClamshellPlans);
            Assert.Equal(1u, loaded.ClamshellPlans![PlanA.ToString()]);

            string legacyPath = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacyPath, """{"Profile":"Frio","ShowPill":true}""");
            var legacy = new SettingsStore(legacyPath).Load();
            Assert.False(legacy.AutoClamshell);
            Assert.Null(legacy.ClamshellPlans);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ClamshellMode_FormatStatus_mostra_monitor_energia_e_estado_ativo()
    {
        string active = ClamshellMode.FormatStatus(new ClamshellStatus(Enabled: true, OnAc: true, HasExternalDisplay: true, Active: true));
        Assert.Contains("Ativo", active);
        Assert.Contains("Monitor externo", active);
        Assert.Contains("tomada", active, StringComparison.OrdinalIgnoreCase);

        string waiting = ClamshellMode.FormatStatus(new ClamshellStatus(Enabled: true, OnAc: false, HasExternalDisplay: false, Active: false));
        Assert.Contains("Aguardando", waiting);
        Assert.Contains("não detectado", waiting);
        Assert.Contains("bateria", waiting);

        string disabled = ClamshellMode.FormatStatus(new ClamshellStatus(Enabled: false, OnAc: true, HasExternalDisplay: true, Active: false));
        Assert.Contains("Desativado", disabled);
        Assert.Contains("conectado", disabled);
        Assert.Contains("tomada", disabled);
    }
}
