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
        int undockCommits = 0;

        // 1. Docado: ClamshellMode ativa (altera apenas AC da tampa; DC continua 1).
        var docked = ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s);
        Assert.Equal(ClamshellTransition.Activated, docked.Transition);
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
        Assert.Equal(new PairValue(1, 1), current.BackgroundPlans![PlanA.ToString()]["lid"]); // AC original preservado (não 0)
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        // 3. Usuário desdoca antes do timer de 1 hora acabar: BackgroundMode, timer e AC=0 seguem intactos.
        var undocked = ClamshellMode.Reconcile(
            current, onAc: false, hasExternalDisplay: false, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s,
            commit: () => undockCommits++);
        Assert.Equal(ClamshellTransition.Deactivated, undocked.Transition);
        Assert.Null(current.ClamshellPlans);
        Assert.Equal(0, undockCommits);
        Assert.True(BackgroundMode.IsOn(current));
        Assert.Equal(now.AddHours(1), current.BackgroundUntilUtc);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]); // AC e DC do BackgroundMode intactos

        // 4. Quando o BackgroundMode desliga depois, restaura exatamente (1, 1).
        current = BackgroundMode.Disable(
            current,
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s);
        Assert.False(BackgroundMode.IsOn(current));
        Assert.Equal((1u, 1u), power[(PlanA, PowerService.LidAction)]);
    }

    [Theory]
    [InlineData(true, true)]   // Clamshell -> Background -> Clamshell off -> Background off
    [InlineData(true, false)]  // Clamshell -> Background -> Background off -> Clamshell off
    [InlineData(false, true)]  // Background -> Clamshell -> Clamshell off -> Background off
    [InlineData(false, false)] // Background -> Clamshell -> Background off -> Clamshell off
    public void Sobreposicao_ClamshellMode_e_BackgroundMode_preserva_AC_original_em_todas_as_ordens(
        bool clamshellFirst, bool clamshellOffFirst)
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (2, 1), // AC=Hibernar, DC=Suspender
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (3600, 1800),
        };
        Settings current = new(AutoClamshell: true);

        (uint Ac, uint Dc)? Read(Guid p, Guid _, Guid set) => power[(p, set)];
        bool Write(Guid p, Guid _, Guid set, uint ac, uint dc) { power[(p, set)] = (ac, dc); return true; }
        uint? ReadAc(Guid p, Guid _, Guid set) => power[(p, set)].Ac;
        bool WriteAc(Guid p, Guid _, Guid set, uint ac) { power[(p, set)] = (ac, power[(p, set)].Dc); return true; }

        if (clamshellFirst)
        {
            var docked = ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s);
            Assert.Equal(ClamshellTransition.Activated, docked.Transition);
            Assert.Equal((0u, 1u), power[(PlanA, PowerService.LidAction)]);

            current = BackgroundMode.Enable(current, PlanA, Read, Write, s => current = s);
        }
        else
        {
            current = BackgroundMode.Enable(current, PlanA, Read, Write, s => current = s);
            Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

            var docked = ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s);
            Assert.Equal(ClamshellTransition.Activated, docked.Transition);
        }

        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);
        Assert.Equal(2u, current.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal(new PairValue(2, 1), current.BackgroundPlans![PlanA.ToString()]["lid"]);

        if (clamshellOffFirst)
        {
            int commits = 0;
            var undocked = ClamshellMode.Reconcile(current, onAc: false, hasExternalDisplay: false, PlanA, ReadAc, WriteAc, s => current = s, commit: () => commits++);
            Assert.Equal(ClamshellTransition.Deactivated, undocked.Transition);
            Assert.Equal(0, commits);
            Assert.Null(current.ClamshellPlans);
            Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]); // BackgroundMode segue intacto

            current = BackgroundMode.Disable(current, Write, s => current = s);
        }
        else
        {
            current = BackgroundMode.Disable(current, Write, s => current = s);
            // Assim como TrayApp.DisableBackground, reaplica clamshell enquanto continua docado.
            ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s, reapply: true);
            Assert.Equal((0u, 1u), power[(PlanA, PowerService.LidAction)]);
            Assert.Equal(2u, current.ClamshellPlans![PlanA.ToString()]);

            var undocked = ClamshellMode.Reconcile(current, onAc: false, hasExternalDisplay: false, PlanA, ReadAc, WriteAc, s => current = s);
            Assert.Equal(ClamshellTransition.Deactivated, undocked.Transition);
        }

        Assert.Null(current.ClamshellPlans);
        Assert.Null(current.BackgroundPlans);
        Assert.Equal((2u, 1u), power[(PlanA, PowerService.LidAction)]);
    }

    [Fact]
    public void ClamshellMode_troca_de_plano_docado_nao_sobrescreve_plano_sob_BackgroundMode()
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (1, 1),
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (0, 0),
            [(PlanB, PowerService.LidAction)] = (3, 2),
        };
        Settings current = new(AutoClamshell: true);

        (uint Ac, uint Dc)? Read(Guid p, Guid _, Guid set) => power[(p, set)];
        bool Write(Guid p, Guid _, Guid set, uint ac, uint dc) { power[(p, set)] = (ac, dc); return true; }
        uint? ReadAc(Guid p, Guid _, Guid set) => power[(p, set)].Ac;
        bool WriteAc(Guid p, Guid _, Guid set, uint ac) { power[(p, set)] = (ac, power[(p, set)].Dc); return true; }

        // Docado no PlanA com Clamshell + BackgroundMode ativos.
        ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s);
        current = BackgroundMode.Enable(current, PlanA, Read, Write, s => current = s);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        // Troca para PlanB enquanto docado: PlanA continua em (0, 0) por estar no BackgroundPlans; PlanB vai para AC=0.
        var switched = ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanB, ReadAc, WriteAc, s => current = s);
        Assert.Equal(ClamshellTransition.None, switched.Transition);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);
        Assert.Equal((0u, 2u), power[(PlanB, PowerService.LidAction)]);
        Assert.Single(current.ClamshellPlans!);
        Assert.Equal(3u, current.ClamshellPlans![PlanB.ToString()]);

        // Desdoca: restaura PlanB para AC=3 sem tocar no PlanA.
        int undockCommits = 0;
        var undocked = ClamshellMode.Reconcile(current, onAc: false, hasExternalDisplay: false, PlanB, ReadAc, WriteAc, s => current = s, commit: () => undockCommits++);
        Assert.Equal(ClamshellTransition.Deactivated, undocked.Transition);
        Assert.Equal(1, undockCommits);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);
        Assert.Equal((3u, 2u), power[(PlanB, PowerService.LidAction)]);

        // Desliga BackgroundMode: restaura PlanA para (1, 1).
        current = BackgroundMode.Disable(current, Write, s => current = s);
        Assert.Equal((1u, 1u), power[(PlanA, PowerService.LidAction)]);
        Assert.Equal((3u, 2u), power[(PlanB, PowerService.LidAction)]);
    }

    [Fact]
    public void Saida_e_recuperacao_na_inicializacao_preservam_BackgroundMode_e_valor_AC_original()
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (1, 2),
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (0, 0),
        };
        Settings current = new(AutoClamshell: true);

        (uint Ac, uint Dc)? Read(Guid p, Guid _, Guid set) => power[(p, set)];
        bool Write(Guid p, Guid _, Guid set, uint ac, uint dc) { power[(p, set)] = (ac, dc); return true; }
        uint? ReadAc(Guid p, Guid _, Guid set) => power[(p, set)].Ac;
        bool WriteAc(Guid p, Guid _, Guid set, uint ac) { power[(p, set)] = (ac, power[(p, set)].Dc); return true; }

        // Docado com ambos ativos.
        ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s);
        current = BackgroundMode.Enable(current, PlanA, Read, Write, s => current = s);

        // Saída do app (RestoreClamshellOnExit): desativa Clamshell sem desfazer AC=0 do BackgroundMode.
        int exitCommits = 0;
        var onExit = ClamshellMode.Deactivate(current, WriteAc, s => current = s, commit: () => exitCommits++);
        Assert.Equal(ClamshellTransition.Deactivated, onExit.Transition);
        Assert.Equal(0, exitCommits);
        Assert.Null(current.ClamshellPlans);
        Assert.True(BackgroundMode.IsOn(current));
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        // Reinicialização ainda docado (TrayApp reaplica Background e concilia Clamshell):
        current = BackgroundMode.EnableUntil(current, PlanA, Read, Write, s => current = s, current.BackgroundUntilUtc);
        var restartedDocked = ClamshellMode.Reconcile(current, onAc: true, hasExternalDisplay: true, PlanA, ReadAc, WriteAc, s => current = s, reapply: true);
        Assert.Equal(ClamshellTransition.Activated, restartedDocked.Transition);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        // Queda abrupta e reinicialização fora do dock com snapshots residuais de ambos os modos:
        int recoveryCommits = 0;
        var restartedUndocked = ClamshellMode.Reconcile(current, onAc: false, hasExternalDisplay: false, PlanA, ReadAc, WriteAc, s => current = s, commit: () => recoveryCommits++, reapply: true);
        Assert.Equal(ClamshellTransition.Deactivated, restartedUndocked.Transition);
        Assert.Equal(0, recoveryCommits);
        Assert.Null(current.ClamshellPlans);
        Assert.True(BackgroundMode.IsOn(current));
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        // Ao desligar o BackgroundMode, restaura (1, 2).
        current = BackgroundMode.Disable(current, Write, s => current = s);
        Assert.Equal((1u, 2u), power[(PlanA, PowerService.LidAction)]);
    }

    [Fact]
    public void Comparacao_de_chaves_GUID_entre_ClamshellPlans_e_BackgroundPlans_ignora_maiusculas_e_minusculas()
    {
        var plan = Guid.Parse("abcdef11-1111-1111-1111-111111111111");
        string upperKey = plan.ToString().ToUpperInvariant();
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(plan, PowerService.LidAction)] = (0, 2), // AC já está em 0 pelo ClamshellMode
            [(plan, PowerService.StandbyIdle)] = (900, 300),
            [(plan, PowerService.HibernateIdle)] = (0, 0),
        };

        // Simula JSON desserializado com chave GUID em maiúsculas em ClamshellPlans.
        Settings current = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [upperKey] = 3 });

        current = BackgroundMode.Enable(
            current, plan,
            read: (p, _, set) => power[(p, set)],
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s);

        Assert.Equal(new PairValue(3, 2), current.BackgroundPlans![plan.ToString()]["lid"]);

        // Simula JSON desserializado com chave GUID em maiúsculas em BackgroundPlans ao desativar ClamshellMode.
        var deserialized = current with
        {
            BackgroundPlans = new Dictionary<string, Dictionary<string, PairValue>>
            {
                [upperKey] = current.BackgroundPlans![plan.ToString()],
            },
        };
        int commits = 0;
        var deactivated = ClamshellMode.Deactivate(
            deserialized,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.Deactivated, deactivated.Transition);
        Assert.Equal(0, commits);
        Assert.Equal((0u, 0u), power[(plan, PowerService.LidAction)]);
    }

    [Fact]
    public void Rollback_de_BackgroundMode_e_ClamshellMode_nao_sobrescreve_o_outro_modo_ativo()
    {
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(PlanA, PowerService.LidAction)] = (1, 2),
            [(PlanA, PowerService.StandbyIdle)] = (900, 300),
            [(PlanA, PowerService.HibernateIdle)] = (3600, 1800),
        };

        // Caso 1: Clamshell ativo; BackgroundMode.Enable falha após gravar "lid" -> rollback mantém AC=0 e restaura DC=2.
        Settings withClamshell = new(AutoClamshell: true);
        ClamshellMode.Reconcile(
            withClamshell, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => withClamshell = s);
        Assert.Equal((0u, 2u), power[(PlanA, PowerService.LidAction)]);

        Assert.Throws<InvalidOperationException>(() => BackgroundMode.Enable(
            withClamshell, PlanA,
            read: (p, _, set) => power[(p, set)],
            write: (p, _, set, ac, dc) =>
            {
                if (set == PowerService.StandbyIdle && ac == 0 && dc == 0)
                    throw new InvalidOperationException("falha simulada");
                power[(p, set)] = (ac, dc);
                return true;
            },
            save: s => withClamshell = s));

        Assert.Equal((0u, 2u), power[(PlanA, PowerService.LidAction)]);
        Assert.False(BackgroundMode.IsOn(withClamshell));
        Assert.True(ClamshellMode.IsActive(withClamshell));

        // Caso 2: BackgroundMode ativo; ClamshellMode.Activate falha no commit -> rollback não restaura AC=1.
        power[(PlanA, PowerService.LidAction)] = (1, 2);
        Settings withBackground = new(AutoClamshell: true);
        withBackground = BackgroundMode.Enable(
            withBackground, PlanA,
            read: (p, _, set) => power[(p, set)],
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => withBackground = s);
        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);

        Assert.Throws<InvalidOperationException>(() => ClamshellMode.Reconcile(
            withBackground, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => withBackground = s,
            commit: () => throw new InvalidOperationException("falha simulada no commit")));

        Assert.Equal((0u, 0u), power[(PlanA, PowerService.LidAction)]);
        Assert.True(BackgroundMode.IsOn(withBackground));
        Assert.False(ClamshellMode.IsActive(withBackground));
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

        // Usuário desliga o BackgroundMode ainda docado: mantém AC=0 (posse do clamshell) e restaura DC=1.
        current = BackgroundMode.Disable(
            current,
            write: (p, _, set, ac, dc) => { power[(p, set)] = (ac, dc); return true; },
            save: s => current = s);
        Assert.Equal((0u, 1u), power[(PlanA, PowerService.LidAction)]);

        ClamshellMode.Reconcile(
            current, onAc: true, hasExternalDisplay: true, PlanA,
            readAc: (p, _, set) => power[(p, set)].Ac,
            writeAc: (p, _, set, ac) => { power[(p, set)] = (ac, power[(p, set)].Dc); return true; },
            save: s => current = s,
            reapply: true);
        Assert.Equal(0u, power[(PlanA, PowerService.LidAction)].Ac);
        Assert.Equal(1u, current.ClamshellPlans![PlanA.ToString()]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackgroundMode_Disable_mantem_AC_zero_e_restaura_DC_quando_clamshell_possui_o_plano(bool upperCaseClamshellKey)
    {
        var plan = Guid.Parse("abcdef11-1111-1111-1111-111111111111");
        string clamshellKey = upperCaseClamshellKey ? plan.ToString().ToUpperInvariant() : plan.ToString();
        var lidWrites = new List<(uint Ac, uint Dc)>();
        var power = new Dictionary<(Guid Plan, Guid Setting), (uint Ac, uint Dc)>
        {
            [(plan, PowerService.LidAction)] = (0, 0),
            [(plan, PowerService.StandbyIdle)] = (0, 0),
            [(plan, PowerService.HibernateIdle)] = (0, 0),
        };
        Settings current = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [clamshellKey] = 2 },
            BackgroundPlans: new Dictionary<string, Dictionary<string, PairValue>>
            {
                [plan.ToString()] = new()
                {
                    ["lid"] = new PairValue(2, 1),
                    ["standby"] = new PairValue(900, 300),
                    ["hibernate"] = new PairValue(3600, 1800),
                },
            });
        int commits = 0;

        current = BackgroundMode.Disable(
            current,
            write: (p, _, set, ac, dc) =>
            {
                if (set == PowerService.LidAction) lidWrites.Add((ac, dc));
                power[(p, set)] = (ac, dc);
                return true;
            },
            save: s => current = s,
            commit: () => commits++);

        Assert.Equal(1, commits);
        Assert.Null(current.BackgroundPlans);
        Assert.True(ClamshellMode.IsActive(current));
        Assert.Equal([(0u, 1u)], lidWrites);
        Assert.Equal((0u, 1u), power[(plan, PowerService.LidAction)]);
        Assert.Equal((900u, 300u), power[(plan, PowerService.StandbyIdle)]);
        Assert.Equal((3600u, 1800u), power[(plan, PowerService.HibernateIdle)]);
    }

    [Fact]
    public void ClamshellMode_Activate_usa_caminho_rapido_para_chave_GUID_em_maiusculas()
    {
        var plan = Guid.Parse("abcdef11-1111-1111-1111-111111111111");
        string upperKey = plan.ToString().ToUpperInvariant();
        uint acLid = 0;
        var events = new List<string>();
        Settings current = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [upperKey] = 1 });

        var noop = ClamshellMode.Activate(
            current, plan,
            readAc: (_, _, _) => { events.Add("read"); return acLid; },
            writeAc: (_, _, _, v) => { events.Add($"write:{v}"); acLid = v; return true; },
            save: _ => events.Add("save"),
            commit: () => events.Add("commit"));

        Assert.Equal(ClamshellTransition.None, noop.Transition);
        Assert.Same(current, noop.Settings);
        Assert.Empty(events);

        // Com reapply=true e valor AC divergente, reaplica 0 sem reescrever o snapshot.
        acLid = 1;
        var reapplied = ClamshellMode.Activate(
            current, plan,
            readAc: (_, _, _) => acLid,
            writeAc: (_, _, _, v) => { events.Add($"write:{v}"); acLid = v; return true; },
            save: _ => events.Add("save"),
            commit: () => events.Add("commit"),
            reapply: true);

        Assert.Equal(ClamshellTransition.None, reapplied.Transition);
        Assert.Equal(0u, acLid);
        Assert.Equal(["write:0", "commit"], events);
    }

    [Fact]
    public void ClamshellMode_Activate_ignora_outro_plano_quando_writeAc_retorna_false()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanB] = 3 };
        Settings persisted = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        int commits = 0;

        // PlanA não restaurado (writeAc retorna false) e PlanB sem configuração de tampa: mantém PlanA e não faz commit.
        var noLid = ClamshellMode.Activate(
            persisted, PlanB,
            readAc: (_, _, _) => null,
            writeAc: (p, _, _, _) => p != PlanA,
            save: s => persisted = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, noLid.Transition);
        Assert.NotNull(noLid.Settings.ClamshellPlans);
        Assert.Single(noLid.Settings.ClamshellPlans!);
        Assert.Equal(1u, noLid.Settings.ClamshellPlans![PlanA.ToString()]);
        Assert.NotNull(persisted.ClamshellPlans);
        Assert.Equal(1u, persisted.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal(0, commits);

        // PlanA ausente (writeAc retorna false) e PlanB falha no commit: não tenta reaplicar 0 no PlanA.
        var planAWrites = new List<uint>();
        persisted = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        Assert.Throws<InvalidOperationException>(() => ClamshellMode.Activate(
            persisted, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanA) { planAWrites.Add(v); return false; }
                acLid[p] = v;
                return true;
            },
            save: s => persisted = s,
            commit: () => throw new InvalidOperationException("falha no commit")));

        Assert.Equal([1u], planAWrites);
        Assert.Equal(3u, acLid[PlanB]);
        Assert.Equal(1u, persisted.ClamshellPlans![PlanA.ToString()]);
    }

    [Fact]
    public void ClamshellMode_Activate_troca_de_plano_mantem_plano_anterior_quando_writeAc_retorna_false_e_retenta_depois()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 0, [PlanB] = 3 };
        Settings persisted = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        bool failPlanA = true;
        int commits = 0;

        // Troca para PlanB enquanto PlanA retorna false no writeAc: ativa PlanB e mantém PlanA pendente.
        var switched = ClamshellMode.Reconcile(
            persisted, onAc: true, hasExternalDisplay: true, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanA && failPlanA) return false;
                acLid[p] = v;
                return true;
            },
            save: s => persisted = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, switched.Transition);
        Assert.Equal(0u, acLid[PlanA]);
        Assert.Equal(0u, acLid[PlanB]);
        Assert.Equal(1, commits);
        Assert.NotNull(persisted.ClamshellPlans);
        Assert.Equal(2, persisted.ClamshellPlans!.Count);
        Assert.Equal(1u, persisted.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal(3u, persisted.ClamshellPlans![PlanB.ToString()]);

        // Próxima conciliação docado no PlanB: retenta restaurar PlanA e remove-o do snapshot.
        failPlanA = false;
        var retried = ClamshellMode.Reconcile(
            switched.Settings, onAc: true, hasExternalDisplay: true, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => persisted = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, retried.Transition);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.Equal(0u, acLid[PlanB]);
        Assert.Equal(2, commits);
        Assert.Single(persisted.ClamshellPlans!);
        Assert.Equal(3u, persisted.ClamshellPlans![PlanB.ToString()]);
    }

    [Fact]
    public void ClamshellMode_Activate_fallback_quando_writeAc_do_plano_ativo_retorna_false_preserva_planos_pendentes()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 0, [PlanB] = 3 };

        // Caso 1: ativação inicial no PlanB retorna false -> mantém ClamshellPlans null.
        Settings fresh = new(AutoClamshell: true);
        int commits = 0;
        var freshResult = ClamshellMode.Activate(
            fresh, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (_, _, _, _) => false,
            save: s => fresh = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, freshResult.Transition);
        Assert.Null(fresh.ClamshellPlans);
        Assert.Equal(0, commits);

        // Caso 2: troca PlanA -> PlanB, PlanA restaurado (true) e PlanB retorna false -> desativa e faz commit do PlanA.
        Settings switchRestored = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        commits = 0;
        var switchRestoredResult = ClamshellMode.Activate(
            switchRestored, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanB) return false;
                acLid[p] = v;
                return true;
            },
            save: s => switchRestored = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.Deactivated, switchRestoredResult.Transition);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.Null(switchRestored.ClamshellPlans);
        Assert.Equal(1, commits);

        // Caso 3: troca PlanA -> PlanB, ambos retornam false -> PlanA permanece no snapshot, PlanB é descartado.
        acLid[PlanA] = 0;
        Settings switchUnrestored = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        commits = 0;
        var switchUnrestoredResult = ClamshellMode.Activate(
            switchUnrestored, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (_, _, _, _) => false,
            save: s => switchUnrestored = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, switchUnrestoredResult.Transition);
        Assert.NotNull(switchUnrestored.ClamshellPlans);
        Assert.Single(switchUnrestored.ClamshellPlans!);
        Assert.Equal(1u, switchUnrestored.ClamshellPlans![PlanA.ToString()]);
        Assert.Equal(0, commits);

        // Caso 4: PlanB já estava em ClamshellPlans (capturedNewPlan == false), PlanA restaura e PlanB retorna false -> PlanB é mantido.
        Settings alreadyCaptured = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint>
            {
                [PlanA.ToString()] = 1,
                [PlanB.ToString()] = 3,
            });
        commits = 0;
        var alreadyCapturedResult = ClamshellMode.Activate(
            alreadyCaptured, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanB) return false;
                acLid[p] = v;
                return true;
            },
            save: s => alreadyCaptured = s,
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, alreadyCapturedResult.Transition);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.NotNull(alreadyCaptured.ClamshellPlans);
        Assert.Single(alreadyCaptured.ClamshellPlans!);
        Assert.Equal(3u, alreadyCaptured.ClamshellPlans![PlanB.ToString()]);
        Assert.Equal(1, commits);
    }

    [Fact]
    public void ClamshellMode_Deactivate_retem_planos_quando_writeAc_retorna_false_e_restaura_em_conciliacao_futura()
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 0, [PlanB] = 0 };
        var planC = Guid.Parse("33333333-3333-3333-3333-333333333333");
        Settings current = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint>
            {
                [PlanA.ToString()] = 1,
                [PlanB.ToString()] = 2,
                [planC.ToString()] = 3,
                ["guid-invalido"] = 1,
            },
            BackgroundPlans: new Dictionary<string, Dictionary<string, PairValue>>
            {
                [planC.ToString()] = new() { ["lid"] = new PairValue(3, 1) },
            });

        // Falha parcial: PlanA restaura, PlanB retorna false; guid-invalido e planC (BackgroundPlans) são descartados.
        int saves = 0;
        int commits = 0;
        var partial = ClamshellMode.Reconcile(
            current, onAc: false, hasExternalDisplay: false, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanB) return false;
                acLid[p] = v;
                return true;
            },
            save: s => { saves++; current = s; },
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, partial.Transition);
        Assert.Equal(1u, acLid[PlanA]);
        Assert.Equal(0u, acLid[PlanB]);
        Assert.Equal(1, commits);
        Assert.Equal(1, saves);
        Assert.NotNull(current.ClamshellPlans);
        Assert.Single(current.ClamshellPlans!);
        Assert.Equal(2u, current.ClamshellPlans![PlanB.ToString()]);

        // Falha total em nova tentativa: PlanB segue retornando false -> não faz save redundante nem commit.
        saves = 0;
        commits = 0;
        var stillPending = ClamshellMode.Deactivate(
            current,
            writeAc: (_, _, _, _) => false,
            save: s => { saves++; current = s; },
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.None, stillPending.Transition);
        Assert.Equal(0, saves);
        Assert.Equal(0, commits);
        Assert.Single(current.ClamshellPlans!);
        Assert.Equal(2u, current.ClamshellPlans![PlanB.ToString()]);

        // Conciliação futura consegue gravar PlanB -> restaura 2, limpa snapshot e desativa.
        var recovered = ClamshellMode.Reconcile(
            stillPending.Settings, onAc: false, hasExternalDisplay: false, PlanA,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) => { acLid[p] = v; return true; },
            save: s => { saves++; current = s; },
            commit: () => commits++);

        Assert.Equal(ClamshellTransition.Deactivated, recovered.Transition);
        Assert.Equal(2u, acLid[PlanB]);
        Assert.Equal(1, commits);
        Assert.Equal(1, saves);
        Assert.Null(current.ClamshellPlans);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("writeActive")]
    [InlineData("commit")]
    public void ClamshellMode_Activate_troca_de_plano_reaplica_plano_anterior_em_erro_e_mantem_settings_sincronizado(string failureStage)
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 0, [PlanB] = 3 };
        Settings persisted = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });
        int saveCalls = 0;

        Assert.Throws<InvalidOperationException>(() => ClamshellMode.Activate(
            persisted, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (failureStage == "writeActive" && p == PlanB && v == 0)
                    throw new InvalidOperationException("falha ao gravar plano ativo");
                acLid[p] = v;
                return true;
            },
            save: s =>
            {
                saveCalls++;
                if (failureStage == "save" && saveCalls == 1)
                    throw new InvalidOperationException("falha ao salvar");
                persisted = s;
            },
            commit: () =>
            {
                if (failureStage == "commit")
                    throw new InvalidOperationException("falha no commit");
            }));

        Assert.Equal(0u, acLid[PlanA]);
        Assert.Equal(3u, acLid[PlanB]);
        Assert.NotNull(persisted.ClamshellPlans);
        Assert.Single(persisted.ClamshellPlans!);
        Assert.Equal(1u, persisted.ClamshellPlans![PlanA.ToString()]);
    }

    [Theory]
    [InlineData(false, true)]  // PlanB voltou para 3, mas PlanA não conseguiu voltar para 0 -> ClamshellPlans = null
    [InlineData(true, false)]  // PlanB ficou em 0 e PlanA voltou para 0 -> ClamshellPlans = { PlanA, PlanB }
    [InlineData(true, true)]   // PlanB ficou em 0 e PlanA ficou restaurado em 1 -> ClamshellPlans = { PlanB }
    public void ClamshellMode_Activate_troca_de_plano_persiste_apenas_planos_ainda_sobrescritos_se_rollback_falhar(
        bool activeRollbackFails, bool otherReapplyFails)
    {
        var acLid = new Dictionary<Guid, uint> { [PlanA] = 0, [PlanB] = 3 };
        Settings persisted = new(
            AutoClamshell: true,
            ClamshellPlans: new Dictionary<string, uint> { [PlanA.ToString()] = 1 });

        Assert.Throws<InvalidOperationException>(() => ClamshellMode.Activate(
            persisted, PlanB,
            readAc: (p, _, _) => acLid[p],
            writeAc: (p, _, _, v) =>
            {
                if (p == PlanB && v == 3 && activeRollbackFails) return false;
                if (p == PlanA && v == 0 && otherReapplyFails) return false;
                acLid[p] = v;
                return true;
            },
            save: s => persisted = s,
            commit: () => throw new InvalidOperationException("falha no commit")));

        if (!activeRollbackFails && otherReapplyFails)
        {
            Assert.Equal(1u, acLid[PlanA]);
            Assert.Equal(3u, acLid[PlanB]);
            Assert.Null(persisted.ClamshellPlans);
        }
        else if (activeRollbackFails && !otherReapplyFails)
        {
            Assert.Equal(0u, acLid[PlanA]);
            Assert.Equal(0u, acLid[PlanB]);
            Assert.Equal(2, persisted.ClamshellPlans!.Count);
            Assert.Equal(1u, persisted.ClamshellPlans![PlanA.ToString()]);
            Assert.Equal(3u, persisted.ClamshellPlans![PlanB.ToString()]);
        }
        else
        {
            Assert.Equal(1u, acLid[PlanA]);
            Assert.Equal(0u, acLid[PlanB]);
            Assert.Single(persisted.ClamshellPlans!);
            Assert.Equal(3u, persisted.ClamshellPlans![PlanB.ToString()]);
        }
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
