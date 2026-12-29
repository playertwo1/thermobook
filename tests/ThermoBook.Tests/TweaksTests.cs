using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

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
    private readonly List<(Guid Plan, uint Ac)> _acWrites = [];
    private readonly List<string> _elevated = [];
    private int _applied;
    private int _commits;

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

    private int Run(Action? apply = null, TaskOutcome uac = TaskOutcome.Ok, BackgroundMode.WriteFn? writePlan = null) =>
        Uninstall.Run(_store, _root, _root,
            writePlan ?? ((plan, _, _, ac, _) => { _writes.Add((plan, ac)); return true; }),
            (plan, _, _, ac) => { _acWrites.Add((plan, ac)); return true; },
            apply ?? (() => _applied++), task => { _elevated.Add(task); return new(uac, ""); }, () => _commits++);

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

    [Fact]
    public void Desfaz_clamshell_sozinho_e_aplica_o_plano()
    {
        var plan = Guid.NewGuid();
        _store.Save(new Settings(AutoClamshell: true, ClamshellPlans: new() { [plan.ToString()] = 2 }));

        Assert.Equal(0, Run());

        Assert.Empty(_writes);
        Assert.Equal([(plan, 2u)], _acWrites);
        Assert.Equal(1, _commits);
        Assert.Null(_store.Load().ClamshellPlans);
    }

    [Fact]
    public void Desfaz_segundo_plano_e_clamshell_juntos_e_limpa_ambos()
    {
        var plan = Guid.NewGuid();
        _store.Save(new Settings(AutoClamshell: true,
            BackgroundPlans: new() { [plan.ToString()] = new() { ["lid"] = new PairValue(2, 1) } },
            ClamshellPlans: new() { [plan.ToString()] = 2 }));

        Assert.Equal(0, Run());

        Assert.Equal([(plan, 0u)], _writes);
        Assert.Equal([(plan, 2u)], _acWrites);
        Assert.Equal(2, _commits);
        var s = _store.Load();
        Assert.Null(s.BackgroundPlans);
        Assert.Null(s.ClamshellPlans);
    }

    [Fact]
    public void Falha_no_segundo_plano_nao_impede_desfazer_clamshell_de_outro_plano()
    {
        var bgPlan = Guid.NewGuid();
        var csPlan = Guid.NewGuid();
        _store.Save(new Settings(AutoClamshell: true,
            BackgroundPlans: new() { [bgPlan.ToString()] = new() { ["lid"] = new PairValue(1, 1) } },
            ClamshellPlans: new() { [csPlan.ToString()] = 3 }));

        Assert.Equal(1, Run(writePlan: (_, _, _, _, _) => throw new InvalidOperationException()));
        Assert.Equal([(csPlan, 3u)], _acWrites);
        Assert.Equal(1, _commits);
        Assert.Null(_store.Load().ClamshellPlans);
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
    public void Apply_em_lote_salva_uma_unica_vez_antes_de_gravar_no_registro()
    {
        var tweaks = Tweaks.All.Where(t => !t.Machine).Take(3).ToArray();
        using var raiz = new Raiz();
        raiz.Gravar(tweaks[0], 10);
        raiz.Gravar(tweaks[1], 20);
        // tweaks[2] não existe previamente (null no backup)

        var backup = new Dictionary<string, int?>();
        int saveCount = 0;
        object?[] valoresNaHoraDeSalvar = [];
        var results = Tweaks.Apply(raiz.Key, tweaks, backup, () =>
        {
            saveCount++;
            valoresNaHoraDeSalvar = [raiz.Valor(tweaks[0]), raiz.Valor(tweaks[1]), raiz.Valor(tweaks[2])];
        });

        Assert.Equal(1, saveCount);
        Assert.Equal(new object?[] { 10, 20, null }, valoresNaHoraDeSalvar);
        Assert.All(results, r => Assert.True(r.Applied));
        Assert.Equal(3, backup.Count);
        Assert.Equal(10, backup[tweaks[0].Key]);
        Assert.Equal(20, backup[tweaks[1].Key]);
        Assert.Null(backup[tweaks[2].Key]);
        foreach (var t in tweaks) Assert.Equal(t.Value, raiz.Valor(t));
    }

    [Fact]
    public void Apply_em_lote_nao_chama_save_quando_todos_ja_estao_no_backup_ou_sao_invalidos()
    {
        var tweaks = Tweaks.All.Where(t => !t.Machine).Take(2).ToArray();
        using var raiz = new Raiz();
        raiz.Gravar(tweaks[0], 1);
        raiz.Gravar(tweaks[1], "texto-nao-dword");

        var backup = new Dictionary<string, int?> { [tweaks[0].Key] = 1 };
        int saveCount = 0;
        var results = Tweaks.Apply(raiz.Key, tweaks, backup, () => saveCount++);

        Assert.Equal(0, saveCount);
        Assert.True(results[0].Applied);
        Assert.False(results[1].Applied);
        Assert.Equal(tweaks[0].Value, raiz.Valor(tweaks[0]));
        Assert.Equal("texto-nao-dword", raiz.Valor(tweaks[1]));
    }

    [Fact]
    public void Falha_ao_salvar_no_Apply_em_lote_remove_novos_backups_e_nao_grava_no_registro()
    {
        var tweaks = Tweaks.All.Where(t => !t.Machine).Take(3).ToArray();
        using var raiz = new Raiz();
        raiz.Gravar(tweaks[0], 7);
        raiz.Gravar(tweaks[1], 8);
        var backup = new Dictionary<string, int?>();

        var results = Tweaks.Apply(raiz.Key, tweaks, backup, () => throw new IOException("disco cheio"));

        Assert.All(results, r => Assert.False(r.Applied));
        Assert.Empty(backup);
        Assert.Equal(7, raiz.Valor(tweaks[0]));
        Assert.Equal(8, raiz.Valor(tweaks[1]));
        Assert.Null(raiz.Valor(tweaks[2]));
    }

    [Fact]
    public void RollbackFailedFresh_restaura_backup_em_memoria_quando_save_lanca_IOException()
    {
        var t0 = Tweaks.All[0];
        var t1 = Tweaks.All[1];
        var backup = new Dictionary<string, int?>
        {
            [t0.Key] = 10,
            [t1.Key] = null,
            ["existente"] = 99,
        };
        var failedFresh = new Dictionary<string, int?>
        {
            [t0.Key] = 10,
            [t1.Key] = null,
        };

        // swallowExpectedErrors: true absorve IOException mas devolve entradas ao backup em memória
        Tweaks.RollbackFailedFresh(backup, failedFresh, () => throw new IOException("disco cheio"), swallowExpectedErrors: true);
        Assert.Equal(3, backup.Count);
        Assert.Equal(10, backup[t0.Key]);
        Assert.Null(backup[t1.Key]);
        Assert.Equal(99, backup["existente"]);

        // swallowExpectedErrors: false também restaura entradas e repropaga a exceção
        Assert.Throws<IOException>(() =>
            Tweaks.RollbackFailedFresh(backup, failedFresh, () => throw new IOException("disco cheio"), swallowExpectedErrors: false));
        Assert.Equal(3, backup.Count);
        Assert.Equal(10, backup[t0.Key]);
        Assert.Null(backup[t1.Key]);
        Assert.Equal(99, backup["existente"]);
    }

    [Fact]
    public void Undo_em_lote_salva_uma_unica_vez_e_restaura_backup_em_caso_de_falha()
    {
        var tweaks = Tweaks.All.Where(t => !t.Machine).Take(3).ToArray();
        using var raiz = new Raiz();
        raiz.Gravar(tweaks[0], 11);
        raiz.Gravar(tweaks[1], 22);
        var backup = new Dictionary<string, int?>();
        Tweaks.Apply(raiz.Key, tweaks, backup, () => { });

        // Falha ao salvar no Undo: devolve todos os itens restaurados ao backup em memória e retorna 0
        int failedUndone = Tweaks.Undo(raiz.Key, tweaks, backup, () => throw new IOException("falha de disco"));
        Assert.Equal(0, failedUndone);
        Assert.Equal(3, backup.Count);
        Assert.Equal(11, backup[tweaks[0].Key]);
        Assert.Equal(22, backup[tweaks[1].Key]);
        Assert.Null(backup[tweaks[2].Key]);

        // Reaplica e desfaz com sucesso: apenas 1 chamada a save()
        Tweaks.Apply(raiz.Key, tweaks, backup, () => { });
        int undoSaves = 0;
        int okUndone = Tweaks.Undo(raiz.Key, tweaks, backup, () => undoSaves++);
        Assert.Equal(3, okUndone);
        Assert.Equal(1, undoSaves);
        Assert.Empty(backup);
        Assert.Equal(11, raiz.Valor(tweaks[0]));
        Assert.Equal(22, raiz.Valor(tweaks[1]));
        Assert.Null(raiz.Valor(tweaks[2]));
    }

    [Fact]
    public async Task ToolsPage_Apply_e_Undo_com_varios_ajustes_HKCU_persistem_uma_unica_vez()
    {
        using var raiz = new Raiz();
        var backup = new Dictionary<string, int?>();
        int persistCalls = 0;
        using var pagina = new ToolsPage(
            backup,
            _ => persistCalls++,
            raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => [],
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => "",
            confirm: _ => true);

        var userTweaks = Tweaks.All.Where(t => !t.Machine).Take(4).ToArray();
        foreach (var t in userTweaks) pagina.TweakBoxes[t].Checked = true;

        await pagina.ApplyTweaksAsync();
        Assert.Equal(1, persistCalls);
        Assert.Equal(4, backup.Count);
        Assert.All(userTweaks, t => Assert.False(pagina.TweakBoxes[t].Checked));

        persistCalls = 0;
        await pagina.UndoAllAsync();
        Assert.Equal(1, persistCalls);
        Assert.Empty(backup);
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
        Assert.False(tela.Recycle.Checked);
        Assert.All(tela.AppBoxes, a => Assert.False(a.Box.Checked));
        Assert.Same(tela.DefenderLabel, Assert.Single(tela.BottomBar.Controls.Cast<Control>()));
        Assert.True(tela.TrimButton.Enabled);
        Assert.False(tela.ApplyTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);
        Assert.True(tela.SelectUnappliedButton.Enabled);
        Assert.False(tela.RemoveAppsButton.Enabled);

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

        await tela.ApplyTweaksAsync();
        Assert.Empty(elevadas);
        Assert.All(Tweaks.All.Where(t => !t.Machine), t => Assert.Equal(t.Value, raiz.Valor(t)));
        Assert.All(Tweaks.All.Where(t => !t.Machine), t =>
        {
            Assert.EndsWith("(aplicado)", tela.TweakBoxes[t].Text);
            Assert.False(tela.TweakBoxes[t].Checked);
        });
        Assert.False(tela.SelectUnappliedButton.Enabled);
        Assert.True(tela.UndoAllTweaksButton.Enabled);

        await tela.UndoAllAsync();
        Assert.Single(perguntas);
        Assert.Contains("Não pede permissão de administrador", perguntas[0]);
        Assert.Empty(elevadas); // nada de máquina no backup: não pede UAC
        Assert.All(Tweaks.All, t => Assert.Null(raiz.Valor(t)));
        Assert.All(Tweaks.All.Where(t => !t.Machine), t => Assert.DoesNotContain("(aplicado)", tela.TweakBoxes[t].Text));
        Assert.True(tela.SelectUnappliedButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);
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
        Assert.True(tela.ApplyTweaksButton.Enabled);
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
    public async Task Desfazer_todos_pede_confirmacao_e_respeita_cancelamento()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        bool confirma = false;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: task => { elevadas.Add(task); return Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")); },
            listApps: () => [], removeApp: n => { removidos.Add(n); return Task.CompletedTask; },
            defenderStatus: () => "", confirm: q => { perguntas.Add(q); return confirma; });

        // Sem nenhum backup: botão desabilitado, não pergunta nada nem chama UAC
        Assert.False(tela.UndoAllTweaksButton.Enabled);
        await tela.UndoAllAsync();
        Assert.Empty(perguntas);
        Assert.Equal("Nenhum ajuste aplicado para desfazer.", tela.TweaksStatus.Text);

        var primeiro = Tweaks.All.First(t => !t.Machine);
        tela.TweakBoxes[primeiro].Checked = true;
        await tela.ApplyTweaksAsync();
        Assert.True(Tweaks.ApplyMachine(raiz.Key));

        // UndoAsync sem seleção não cai mais em desfazer todos
        await tela.UndoAsync();
        Assert.Empty(perguntas);
        Assert.Equal(primeiro.Value, raiz.Valor(primeiro));
        Assert.Empty(elevadas);

        // Cancelar confirmação no UndoAll mantém tudo aplicado e não chama UAC
        Assert.True(tela.UndoAllTweaksButton.Enabled);
        await tela.UndoAllAsync();
        Assert.Single(perguntas);
        Assert.Contains("2 ajuste(s) aplicados", perguntas[0]);
        Assert.Contains("administrador", perguntas[0]);
        Assert.Equal(primeiro.Value, raiz.Valor(primeiro));
        Assert.Empty(elevadas);

        // Confirmar reverte HKCU e chama otimizacao-desfazer
        confirma = true;
        await tela.UndoAllAsync();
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
        var primeiro = Tweaks.All.First(t => !t.Machine);
        tela.TweakBoxes[primeiro].Checked = true;
        await tela.ApplyTweaksAsync();
        tela.TweakBoxes[primeiro].Checked = true;
        tela.AppBoxes[0].Box.Checked = true;

        Button[] acoes = [tela.CleanButton, tela.ScheduleApply, tela.TrimButton, tela.ApplyTweaksButton, tela.UndoTweaksButton, tela.UndoAllTweaksButton, tela.SelectUnappliedButton, tela.RemoveAppsButton];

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
        Assert.False(tela.RemoveAppsButton.Enabled);
        tela.AppBoxes[0].Box.Checked = true;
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
        Assert.False(tela.RemoveAppsButton.Enabled);
        tela.AppBoxes[0].Box.Checked = true;
        Assert.True(tela.RemoveAppsButton.Enabled);
        tela.AppBoxes[0].Box.Checked = false;
        Assert.False(tela.RemoveAppsButton.Enabled);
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

            await tela.RunTrimAsync();
            Assert.Equal(corEsperada, tela.TrimStatus.ForeColor);

            var machine = Tweaks.All.First(t => t.Machine);
            tela.TweakBoxes[machine].Checked = true;
            await tela.ApplyTweaksAsync();
            Assert.Equal(corEsperada, tela.TweaksStatus.ForeColor);

            Assert.True(Tweaks.ApplyMachine(raiz.Key));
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

        // Desmarcando tudo, UndoAsync não desfaz todos; UndoAllAsync faz o fluxo explícito de confirmação
        tela.TweakBoxes[hkcu[1]].Checked = false;
        await tela.UndoAsync();
        Assert.Empty(perguntas);
        Assert.Equal(hkcu[0].Value, raiz.Valor(hkcu[0]));

        await tela.UndoAllAsync();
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
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Failed, "Não consegui desligar o Delivery Optimization.")),
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);

        var machine = Tweaks.All.First(t => t.Machine);
        tela.TweakBoxes[machine].Checked = true;

        await tela.ApplyTweaksAsync();

        Assert.True(tela.TweakBoxes[machine].Checked);
        Assert.Contains("Delivery Optimization", tela.TweaksStatus.Text);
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

        // RunTrimAsync após Dispose
        {
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            var task = tela.RunTrimAsync();
            tela.Dispose();
            tcs.SetResult(new(TaskOutcome.Ok, "TRIM: C: ok."));
            await task;
        }

        // ApplyTweaksAsync após Dispose
        {
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            var machine = Tweaks.All.First(t => t.Machine);
            tela.TweakBoxes[machine].Checked = true;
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

        // UndoAllAsync após Dispose
        {
            Assert.True(Tweaks.ApplyMachine(raiz.Key));
            var tcs = new TaskCompletionSource<TaskReport>();
            var tela = new ToolsPage(new(), _ => { }, raiz.Key, elevated: _ => tcs.Task,
                listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);
            var task = tela.UndoAllAsync();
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

    [Fact]
    public async Task Trim_dedicado_roda_otimizacao_trim_com_status_proprio_e_bloqueio_de_acoes()
    {
        using var raiz = new Raiz();
        var pendente = new TaskCompletionSource<TaskReport>();
        List<string> elevadas = [];
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: task => { elevadas.Add(task); return pendente.Task; },
            listApps: () => [], removeApp: _ => Task.CompletedTask, defenderStatus: () => "", confirm: _ => true);

        Assert.True(tela.TrimButton.Enabled);
        var execucao = tela.RunTrimAsync();
        Assert.Equal(["otimizacao-trim"], elevadas);
        Assert.Equal("Trabalhando...", tela.TrimStatus.Text);
        Assert.Equal(Theme.Accent, tela.TrimStatus.ForeColor);
        Assert.False(tela.TrimButton.Enabled);
        Assert.False(tela.CleanButton.Enabled);
        Assert.False(tela.SelectUnappliedButton.Enabled);

        pendente.SetResult(new(TaskOutcome.Ok, "TRIM: C: ok."));
        await execucao;

        Assert.Equal("TRIM: C: ok.", tela.TrimStatus.Text);
        Assert.Equal(Theme.TempOk, tela.TrimStatus.ForeColor);
        Assert.Equal("", tela.TweaksStatus.Text);
        Assert.True(tela.TrimButton.Enabled);
        Assert.True(tela.CleanButton.Enabled);
        Assert.True(tela.SelectUnappliedButton.Enabled);
        Assert.All(Tweaks.All, t => Assert.Null(raiz.Valor(t)));
    }

    [Fact]
    public async Task Botoes_de_ajustes_e_apps_habilitam_conforme_selecao_e_estado_aplicado()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [], removidos = [], perguntas = [];
        using var tela = Tela(raiz, elevadas, removidos, confirma: true, perguntas);
        var hkcu = Tweaks.All.Where(t => !t.Machine).ToArray();
        var machine = Tweaks.All.Single(t => t.Machine);

        // Estado inicial: nada marcado e nada aplicado
        Assert.False(tela.ApplyTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);
        Assert.True(tela.SelectUnappliedButton.Enabled);
        Assert.True(tela.TrimButton.Enabled);
        Assert.False(tela.RemoveAppsButton.Enabled);

        // Marcar ajuste não aplicado habilita só Aplicar
        tela.TweakBoxes[hkcu[0]].Checked = true;
        Assert.True(tela.ApplyTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);

        // Desmarcar volta Aplicar para desabilitado
        tela.TweakBoxes[hkcu[0]].Checked = false;
        Assert.False(tela.ApplyTweaksButton.Enabled);

        // Aplicar 1 ajuste HKCU: caixa desmarca, Aplicar e Desfazer selecionados desabilitam, Desfazer todos habilita
        tela.TweakBoxes[hkcu[0]].Checked = true;
        await tela.ApplyTweaksAsync();
        Assert.False(tela.ApplyTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.True(tela.UndoAllTweaksButton.Enabled);
        Assert.True(tela.SelectUnappliedButton.Enabled);

        // Marcar ajuste já aplicado habilita Desfazer selecionados (e Aplicar)
        tela.TweakBoxes[hkcu[0]].Checked = true;
        Assert.True(tela.ApplyTweaksButton.Enabled);
        Assert.True(tela.UndoTweaksButton.Enabled);

        // Desfazer selecionados reverte só o marcado e volta tudo para estado inicial
        await tela.UndoAsync();
        Assert.False(tela.ApplyTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);
        Assert.True(tela.SelectUnappliedButton.Enabled);

        // Aplicar todos os HKCU desabilita Marcar não aplicados automaticamente
        tela.SelectUnappliedTweaks();
        Assert.True(tela.ApplyTweaksButton.Enabled);
        await tela.ApplyTweaksAsync();
        Assert.False(tela.SelectUnappliedButton.Enabled);
        Assert.True(tela.UndoAllTweaksButton.Enabled);

        // Desfazer todos reabilita Marcar não aplicados e desabilita Desfazer todos
        await tela.UndoAllAsync();
        Assert.True(tela.SelectUnappliedButton.Enabled);
        Assert.False(tela.UndoAllTweaksButton.Enabled);
        Assert.False(tela.UndoTweaksButton.Enabled);

        // Ajuste de máquina aplicado no backup habilita Desfazer todos e, quando marcado, Desfazer selecionados
        Assert.True(Tweaks.ApplyMachine(raiz.Key));
        tela.TweakBoxes[machine].Checked = true;
        Assert.True(tela.UndoTweaksButton.Enabled);
        Assert.True(tela.UndoAllTweaksButton.Enabled);
        tela.TweakBoxes[machine].Checked = false;
        Assert.False(tela.UndoTweaksButton.Enabled);
        Assert.True(tela.UndoAllTweaksButton.Enabled);

        // Apps: só habilita quando pelo menos um app está marcado, e desabilita após remover os marcados
        tela.ShowApps(Apps);
        Assert.False(tela.RemoveAppsButton.Enabled);
        tela.AppBoxes[0].Box.Checked = true;
        Assert.True(tela.RemoveAppsButton.Enabled);
        await tela.RemoveAppsAsync();
        Assert.Single(tela.AppBoxes);
        Assert.False(tela.RemoveAppsButton.Enabled);
    }

    [Theory]
    [InlineData(false, 3, 8, 30)]
    [InlineData(true, 15, 7, 5)]
    public async Task Agendamento_igual_ao_salvo_nao_pede_UAC(bool mensal, int day, int hour, int minute)
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        var salvo = new CleanupSchedule(mensal ? ScheduleFrequency.Monthly : ScheduleFrequency.Weekly, day, hour, minute);
        var ag = new Agenda { Salva = salvo };
        using var tela = TelaAgenda(raiz, ag, elevadas);

        await tela.ApplyScheduleAsync();

        Assert.Empty(elevadas);
        Assert.Equal(salvo, ag.Salva);
        Assert.Equal(ToolsPage.ScheduleUnchangedMessage, tela.ScheduleStatus.Text);
        Assert.Equal(Theme.Muted, tela.ScheduleStatus.ForeColor);
        Assert.False(tela.IsScheduleDirty);
    }

    [Fact]
    public async Task Alterar_controles_de_agendamento_marca_estado_sujo_e_limpa_ao_salvar_ou_ressincronizar()
    {
        using var raiz = new Raiz();
        List<string> elevadas = [];
        var ag = new Agenda { Salva = new CleanupSchedule(ScheduleFrequency.Weekly, 0, 12, 0) };
        using var tela = TelaAgenda(raiz, ag, elevadas);

        Assert.False(tela.IsScheduleDirty);
        Assert.Equal("", tela.ScheduleStatus.Text);

        // Alterar hora marca pendente de salvamento
        tela.ScheduleHour.Value = 14;
        Assert.True(tela.IsScheduleDirty);
        Assert.Equal(ToolsPage.ScheduleDirtyMessage, tela.ScheduleStatus.Text);
        Assert.Equal(Theme.TempWarm, tela.ScheduleStatus.ForeColor);

        // Voltar ao valor salvo limpa o estado sujo
        tela.ScheduleHour.Value = 12;
        Assert.False(tela.IsScheduleDirty);
        Assert.Equal(Theme.Muted, tela.ScheduleStatus.ForeColor);

        // Alterar minuto e ressincronizar com ShowSchedule limpa estado sujo e status
        tela.ScheduleMinute.Value = 45;
        Assert.True(tela.IsScheduleDirty);
        tela.ShowSchedule();
        Assert.False(tela.IsScheduleDirty);
        Assert.Equal("", tela.ScheduleStatus.Text);
        Assert.Equal(0, (int)tela.ScheduleMinute.Value);

        // Alterar dia e salvar limpa estado sujo e mantém mensagem de retorno
        tela.ScheduleDay.SelectedIndex = 4;
        Assert.True(tela.IsScheduleDirty);
        await tela.ApplyScheduleAsync();
        Assert.False(tela.IsScheduleDirty);
        Assert.Equal("Limpeza agendada.", tela.ScheduleStatus.Text);
        Assert.Equal(Theme.TempOk, tela.ScheduleStatus.ForeColor);
        Assert.Single(elevadas);
    }

    [Fact]
    public async Task Erros_de_carga_mostram_motivo_sanitizado_e_detalhe_no_ToolTip_e_limpam_no_sucesso()
    {
        using var raiz = new Raiz();
        int chamadasApps = 0, chamadasDefender = 0;
        using var tela = new ToolsPage(new(), _ => { }, raiz.Key,
            elevated: _ => Task.FromResult(new TaskReport(TaskOutcome.Ok, "ok")),
            listApps: () => ++chamadasApps == 1 ? throw new UnauthorizedAccessException("Pacotes bloqueados 0x80070005") : Apps,
            removeApp: _ => Task.CompletedTask,
            defenderStatus: () => ++chamadasDefender == 1 ? throw new TimeoutException("WMI timeout 30s") : "Defender ativo.",
            confirm: _ => true);

        await tela.LoadInitialDataAsync();

        Assert.Contains("acesso negado", tela.AppsNote.Text);
        Assert.DoesNotContain("0x80070005", tela.AppsNote.Text);
        Assert.Contains("UnauthorizedAccessException", tela.GetToolTip(tela.AppsNote));
        Assert.Contains("Pacotes bloqueados 0x80070005", tela.GetToolTip(tela.AppsNote));

        Assert.Contains("tempo esgotado", tela.DefenderLabel.Text);
        Assert.DoesNotContain("WMI timeout 30s", tela.DefenderLabel.Text);
        Assert.Contains("TimeoutException", tela.GetToolTip(tela.DefenderLabel));
        Assert.Contains("WMI timeout 30s", tela.GetToolTip(tela.DefenderLabel));

        tela.RetryAppsButton.PerformClick();
        await tela.AppsLoadTask;
        Assert.Equal("", tela.GetToolTip(tela.AppsNote));

        tela.RetryDefenderButton.PerformClick();
        await tela.DefenderLoadTask;
        Assert.Equal("", tela.GetToolTip(tela.DefenderLabel));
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
            System.Security.Principal.WindowsIdentity.GetCurrent().Name) with
        { Folder = pasta, Highest = false };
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
