using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class CustomPowerProfileTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");

    [Fact]
    public void SettingsStore_salva_e_carrega_CustomProfiles_com_retrocompatibilidade()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var legacyPath = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacyPath, """{ "Profile": "Frio" }""");
            var legacy = new SettingsStore(legacyPath).Load();
            Assert.Null(legacy.CustomProfiles);
            Assert.Equal("Frio", legacy.Profile);

            var nullPath = Path.Combine(dir, "null-custom.json");
            File.WriteAllText(nullPath, """{ "Profile": "Programação", "CustomProfiles": null }""");
            var withNull = new SettingsStore(nullPath).Load();
            Assert.Null(withNull.CustomProfiles);

            var path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            var saved = new Settings(
                Profile: "Programação",
                CustomProfiles:
                [
                    new CustomPowerProfile("Programação", 3, 80),
                    new CustomPowerProfile("Reunião", 0, 65),
                ]);
            store.Save(saved);

            var loaded = store.Load();
            Assert.Equal("Programação", loaded.Profile);
            Assert.NotNull(loaded.CustomProfiles);
            Assert.Equal(2, loaded.CustomProfiles!.Count);
            Assert.Equal(new CustomPowerProfile("Programação", 3, 80), loaded.CustomProfiles[0]);
            Assert.Equal(new CustomPowerProfile("Reunião", 0, 65), loaded.CustomProfiles[1]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Economia")]
    [InlineData("economia")]
    [InlineData("FRIO")]
    [InlineData("Eficiência")]
    [InlineData("Equilibrado")]
    [InlineData("Alto")]
    [InlineData("Máximo")]
    [InlineData("Silencioso")]
    [InlineData("silencioso")]
    [InlineData("Normal")]
    [InlineData("normal")]
    [InlineData("Personalizado")]
    [InlineData("personalizado")]
    public void PowerService_rejeita_nomes_vazios_ou_reservados(string name)
    {
        Assert.True(PowerService.IsReservedName(name));
        Assert.NotNull(PowerService.ValidateCustomProfileName(name));

        var (next, saved, error) = PowerService.SaveCustomProfile(new Settings(), name, 3, 80);
        Assert.Null(saved);
        Assert.NotNull(error);
        Assert.Null(next.CustomProfiles);
    }

    [Fact]
    public void PowerService_salva_sobrescreve_renomeia_respeita_limite_e_exclui_com_limpeza()
    {
        var settings = new Settings(
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Equilibrado", Programs: [new("code", "Equilibrado")]));

        // Criar novo perfil (com espaços ao redor e valores fora da faixa para testar clamping)
        var (s1, p1, err1) = PowerService.SaveCustomProfile(settings, "  Programação  ", 99, 10);
        Assert.Null(err1);
        Assert.NotNull(p1);
        Assert.Equal("Programação", p1!.Name);
        Assert.True(p1.IsCustom);
        Assert.Equal(4u, p1.Turbo);
        Assert.Equal(50u, p1.CpuMax);

        // Criar com nome duplicado (case-insensitive) sem replaceName deve ser rejeitado sem sobrescrever
        var (sDup, pDup, errDup) = PowerService.SaveCustomProfile(s1, "programação", 3, 80);
        Assert.NotNull(errDup);
        Assert.Null(pDup);
        Assert.Single(sDup.CustomProfiles!);
        Assert.Equal("Programação", sDup.CustomProfiles![0].Name);
        Assert.Equal(4u, sDup.CustomProfiles[0].Turbo);
        Assert.Equal(50u, sDup.CustomProfiles[0].CpuMax);

        // Atualizar explicitamente via replaceName (case-insensitive)
        var (s2, p2, err2) = PowerService.SaveCustomProfile(s1, "programação", 3, 80, replaceName: "Programação");
        Assert.Null(err2);
        Assert.Single(s2.CustomProfiles!);
        Assert.Equal("programação", p2!.Name);
        Assert.Equal(3u, p2.Turbo);
        Assert.Equal(80u, p2.CpuMax);

        // Referenciar o perfil em Profile e AutoMode e renomear
        var sRef = s2 with
        {
            Profile = "programação",
            Auto = new AutoRules(Enabled: true, OnBattery: "programação", OnAc: "programação", Programs: [new("code", "programação"), new("ffmpeg", "Frio")]),
        };
        var (sRenamed, pRenamed, errRename) = PowerService.SaveCustomProfile(sRef, "Código", 3, 85, replaceName: "programação");
        Assert.Null(errRename);
        Assert.Equal("Código", pRenamed!.Name);
        Assert.Equal("Código", sRenamed.Profile);
        Assert.Equal("Código", sRenamed.Auto!.OnBattery);
        Assert.Equal("Código", sRenamed.Auto.OnAc);
        Assert.Equal("Código", sRenamed.Auto.Programs![0].Mode);
        Assert.Equal("Frio", sRenamed.Auto.Programs[1].Mode);

        // Respeitar o teto de MaxCustomProfiles
        var sFull = sRenamed;
        for (int i = 2; i <= PowerService.MaxCustomProfiles; i++)
        {
            var (next, _, err) = PowerService.SaveCustomProfile(sFull, $"Perfil {i}", 1, 90);
            Assert.Null(err);
            sFull = next;
        }
        Assert.Equal(PowerService.MaxCustomProfiles, sFull.CustomProfiles!.Count);

        var (sOver, pOver, errOver) = PowerService.SaveCustomProfile(sFull, "Excedente", 1, 90);
        Assert.Null(pOver);
        Assert.NotNull(errOver);
        Assert.Equal(PowerService.MaxCustomProfiles, sOver.CustomProfiles!.Count);

        // Renomear colidindo com outro perfil existente deve falhar
        var (_, _, errCollision) = PowerService.SaveCustomProfile(sFull, "Perfil 2", 1, 90, replaceName: "Código");
        Assert.NotNull(errCollision);

        // Excluir perfil referenciado limpa Profile, OnBattery, OnAc e regras de programa associadas
        var (sDeleted, removed) = PowerService.DeleteCustomProfile(sRenamed, "Código");
        Assert.True(removed);
        Assert.Null(sDeleted.CustomProfiles);
        Assert.Null(sDeleted.Profile);
        Assert.Null(sDeleted.Auto!.OnBattery);
        Assert.Null(sDeleted.Auto.OnAc);
        Assert.Single(sDeleted.Auto.Programs!);
        Assert.Equal("ffmpeg", sDeleted.Auto.Programs![0].Process);
        Assert.Equal("Frio", sDeleted.Auto.Programs[0].Mode);
    }

    [Fact]
    public void PowerService_ModeByName_Match_e_ReadCurrentState_resolvem_perfis_personalizados_e_preservam_legado()
    {
        List<CustomPowerProfile> custom =
        [
            new("Programação", 3, 80),
            new("Silêncio Total", 0, 100),
        ];

        // Aliases da v0.1 e modos internos continuam iguais (agora também case-insensitive)
        Assert.Same(PowerService.Modes[0], PowerService.ModeByName("Silencioso", custom));
        Assert.Same(PowerService.Modes[0], PowerService.ModeByName("silencioso", custom));
        Assert.Same(PowerService.Modes[2], PowerService.ModeByName("Normal", custom));
        Assert.Same(PowerService.Modes[2], PowerService.ModeByName("normal", custom));
        Assert.Same(PowerService.Modes[1], PowerService.ModeByName("Frio", custom));
        Assert.Same(PowerService.Modes[1], PowerService.ModeByName("frio", custom));
        Assert.Same(PowerService.Modes[0], PowerService.ModeByName("ECONOMIA", custom));
        Assert.Same(PowerService.Modes[3], PowerService.ModeByName("equilibrado", custom));

        // Perfil personalizado resolve case-insensitively
        var prog = PowerService.ModeByName("programação", custom);
        Assert.NotNull(prog);
        Assert.True(prog!.IsCustom);
        Assert.Equal("Programação", prog.Name);
        Assert.Equal(3u, prog.Turbo);
        Assert.Equal(80u, prog.CpuMax);

        // Match sem sobreposição resolve o perfil personalizado
        Assert.Equal("Programação", PowerService.Match(3, 80, 50, 5, custom)?.Name);

        // Match com mesma combinação do Frio (turbo 0, cpuMax 100) prefere Frio quando não há preferredName,
        // e prefere o perfil personalizado quando ele é o perfil salvo ativo.
        Assert.Equal("Frio", PowerService.Match(0, 100, 50, 5, custom)?.Name);
        Assert.Equal("Silêncio Total", PowerService.Match(0, 100, 50, 5, custom, preferredName: "Silêncio Total")?.Name);

        // ReadCurrentState resolve o perfil personalizado
        var state = PowerService.ReadCurrentState(
            () => Guid.Empty,
            (_, _, setting) =>
                setting == PowerService.PerfBoostMode ? 3u
                : setting == PowerService.ProcThrottleMax ? 80u
                : setting == PowerService.PerfEpp ? 50u
                : setting == PowerService.ProcThrottleMin ? 5u
                : null,
            custom,
            preferredName: "Programação");
        Assert.Equal("Programação", state.Mode?.Name);
        Assert.Equal(3u, state.Turbo);
        Assert.Equal(80u, state.Limit);
    }

    [Fact]
    public void NextPowerMode_inclui_perfis_personalizados_e_envolve_para_Economia()
    {
        List<CustomPowerProfile> custom =
        [
            new("Programação", 3, 80),
            new("Jogos", 2, 95),
        ];

        var all = PowerService.AllModes(custom);
        Assert.Equal(8, all.Length);
        Assert.Equal("Economia", TrayApp.NextPowerMode(null, custom).Name);

        for (int i = 0; i < all.Length - 1; i++)
            Assert.Equal(all[i + 1], TrayApp.NextPowerMode(all[i], custom));

        Assert.Equal("Economia", TrayApp.NextPowerMode(all[^1], custom).Name);
    }

    [Fact]
    public void AutoMode_Target_e_Decide_resolvem_perfis_personalizados_e_retornam_null_quando_excluidos()
    {
        List<CustomPowerProfile> custom =
        [
            new("Programação", 3, 80),
            new("Viagem", 0, 65),
            new("Compilação", 2, 95),
        ];
        var rules = new AutoRules(
            Enabled: true,
            OnBattery: "Viagem",
            OnAc: "Programação",
            Programs: [new("msbuild", "Compilação")]);

        // Regras de bateria, tomada e programa
        Assert.Equal("Viagem", AutoMode.Target(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, custom)?.Name);
        Assert.Equal("Programação", AutoMode.Target(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, custom)?.Name);
        Assert.Equal("Compilação", AutoMode.Target(rules, onAc: false, hot: false, AutoMode.NormalizeSet(["msbuild.exe"]), custom)?.Name);

        // Calor continua vencendo tudo com Frio
        Assert.Equal("Frio", AutoMode.Target(rules, onAc: true, hot: true, AutoMode.NormalizeSet(["msbuild"]), custom)?.Name);

        // Perfil excluído: Target retorna null com segurança e regra de programa cai para tomada/bateria
        Assert.Null(AutoMode.Target(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, customProfiles: null));
        Assert.Null(AutoMode.Target(rules, onAc: false, hot: false, AutoMode.EmptyProcessSet, customProfiles: null));
        Assert.Equal("Programação", AutoMode.Target(rules, onAc: true, hot: false, AutoMode.NormalizeSet(["msbuild"]), [new("Programação", 3, 80)])?.Name);

        // Decide detecta atualização nos valores de um perfil personalizado com o mesmo nome
        var auto = new AutoMode();
        var first = auto.Decide(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, custom);
        Assert.Equal(80u, first?.CpuMax);
        Assert.Null(auto.Decide(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, custom));
        var updatedCustom = new List<CustomPowerProfile> { new("Programação", 3, 75) };
        var second = auto.Decide(rules, onAc: true, hot: false, AutoMode.EmptyProcessSet, updatedCustom);
        Assert.Equal(75u, second?.CpuMax);
    }

    [Fact]
    public void QuickPanel_atualiza_grade_e_navegacao_ao_alterar_perfis_personalizados()
    {
        using var panel = new QuickPanel(_ => { }, () => { }, () => { }, () => { }, () => { });
        Assert.Equal(PowerService.Modes.Length, panel.ModeButtons.Count);
        Assert.Equal(5, panel.NavRows.Length); // 2 linhas de modos + ações + taxa + painel completo

        List<CustomPowerProfile> custom =
        [
            new("Programação", 3, 80),
            new("Reunião", 0, 70),
        ];
        panel.SetCustomProfiles(custom);

        Assert.Equal(PowerService.Modes.Length + 2, panel.ModeButtons.Count);
        Assert.Equal(6, panel.NavRows.Length); // 3 linhas de modos (3, 3, 2) + 3 linhas de ações
        Assert.Equal(2, panel.NavRows[2].Length);
        Assert.Contains(panel.ModeButtons.Keys, m => m.Name == "Programação" && m.IsCustom);

        panel.SetCustomProfiles(null);
        Assert.Equal(PowerService.Modes.Length, panel.ModeButtons.Count);
        Assert.Equal(5, panel.NavRows.Length);
    }

    [Fact]
    public void SettingsPage_atualiza_seletores_de_modo_com_perfis_personalizados_e_limpa_ao_excluir()
    {
        using var page = new SettingsPage(_ => null, _ => { });
        var withCustom = new Settings(
            CustomProfiles: [new("Programação", 3, 80)],
            Auto: new AutoRules(Enabled: true, OnBattery: "Economia", OnAc: "Programação", Programs: [new("code", "Programação")]));

        page.Show(withCustom, startup: false);

        Assert.Contains("Programação", page.OnBattery.Items.Cast<string>());
        Assert.Contains("Programação", page.OnAc.Items.Cast<string>());
        Assert.Contains("Programação", page.ProgramMode.Items.Cast<string>());
        Assert.Equal("Programação", page.OnAc.SelectedItem);

        // Após excluir o perfil, volta com segurança para "(nenhum)"
        var (afterDelete, _) = PowerService.DeleteCustomProfile(withCustom, "Programação");
        page.Show(afterDelete, startup: false);

        Assert.DoesNotContain("Programação", page.OnAc.Items.Cast<string>());
        Assert.Equal("(nenhum)", page.OnAc.SelectedItem);
    }

    [Fact]
    public void MainForm_exibe_perfis_personalizados_e_destaca_o_ativo()
    {
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            saveCustomProfile: (_, _, _, _) => null,
            deleteCustomProfile: _ => { });

        var custom = new CustomPowerProfile("Programação", 3, 80);
        var mode = PowerService.ToPowerMode(custom);
        form.SetCustomProfiles([custom]);
        form.ShowPower(3, 80, mode, syncControls: true);

        Assert.Single(form.CustomProfileButtons);
        Assert.Contains("(Programação)", form.CurrentPowerText);
        Assert.Equal(Theme.Accent, form.CustomProfileButtons[mode].BackColor);
    }

    [Fact]
    public void MainForm_SetCustomProfiles_descarta_todos_os_controles_anteriores_em_reconstrucoes_repetidas()
    {
        using var form = new MainForm(
            _ => { },
            (_, _) => { },
            openFan: null,
            new Panel(),
            new Panel(),
            _ => [],
            saveCustomProfile: (_, _, _, _) => null,
            deleteCustomProfile: _ => { });

        var firstBatch = new[]
        {
            new CustomPowerProfile("Programação", 3, 80),
            new CustomPowerProfile("Render", 2, 95),
        };
        form.SetCustomProfiles(firstBatch);
        var firstControls = form.CustomProfilesTable.Controls.Cast<Control>().ToArray();
        Assert.Equal(8, firstControls.Length);
        Assert.All(firstControls, c => Assert.False(c.IsDisposed));

        var secondBatch = new[]
        {
            new CustomPowerProfile("Compilação", 4, 85),
        };
        form.SetCustomProfiles(secondBatch);
        Assert.All(firstControls, c => Assert.True(c.IsDisposed));

        var secondControls = form.CustomProfilesTable.Controls.Cast<Control>().ToArray();
        Assert.Equal(4, secondControls.Length);
        Assert.All(secondControls, c => Assert.False(c.IsDisposed));

        form.SetCustomProfiles([]);
        Assert.All(secondControls, c => Assert.True(c.IsDisposed));
        Assert.Empty(form.CustomProfilesTable.Controls);
    }
}
