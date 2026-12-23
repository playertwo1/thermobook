using System.Runtime.InteropServices;
using ThermoBook.Services;

namespace ThermoBook;

static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Antes de tudo: o processo elevado não abre bandeja nem janela, e argumento inválido não cai no app normal.
        if (args.Contains("--tarefa")) return ElevatedTask.RunElevated(args);
        if (args is [ScheduledCleanup.Flag]) return ScheduledCleanup.RunScheduled(); // tarefa do Agendador: sem bandeja nem janela
        if (args.Contains("--diagnostico")) return Diagnose();
        if (args.Contains("--restaurar")) return Restore();

        using var mutex = new Mutex(true, @"Local\ThermoBook", out bool createdNew);
        using var openPanel = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ThermoBook.AbrirPainel");
        if (!createdNew)
        {
            // Já está na bandeja: pede para ela abrir o painel (ex.: atalho do Menu Iniciar clicado de novo).
            AllowSetForegroundWindow(-1); // ASFW_ANY: deixa a outra instância trazer a janela para a frente
            openPanel.Set();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp(new SettingsStore(SettingsStore.DefaultPath), openPanel, showPanel: !args.Contains("--bandeja")));
        return 0;
    }

    /// <summary>Imprime uma leitura dos sensores e do plano de energia, para conferir sem abrir a bandeja.</summary>
    private static int Diagnose()
    {
        AttachConsole(-1); // WinExe não tem console próprio: usa o do terminal que chamou
        var s = SensorService.Read();
        double? gpuTemp;
        using (var nvidia = new NvidiaSensor()) gpuTemp = nvidia.Read();
        uint turbo = PowerService.GetTurbo(), limit = PowerService.GetLimit();
        var settings = new SettingsStore(SettingsStore.DefaultPath).Load();
        var current = PowerService.Current(settings.CustomProfiles, settings.Profile);
        Console.WriteLine($"""

            ThermoBook {Application.ProductVersion} - diagnostico
            Temperaturas: {(s.TempMax is { } tMax ? $"{string.Join(" / ", s.Temps)} C (max {tMax:N0} C)" : "indisponivel")}
            CPU: {s.CpuUse:N0}% | {s.CpuGHz:N2} GHz | {s.CpuPerf:N0}% da base{(s.InTurbo ? " (turbo)" : "")}
            GPU: {s.Gpu:N0}% | 3D {s.Gpu3D:N0}% | video {s.GpuVideo:N0}% | mem {s.GpuMem / 1e9:N2} GB | temperatura {(gpuTemp is { } g ? $"{g:N0} C" : "indisponivel (sem NVIDIA)")}
            RAM: {(s.RamPercent is { } ramPct ? $"{MainForm.Bytes(s.RamUsed)} / {MainForm.Bytes(s.RamTotal)} ({ramPct:N0}%)" : "indisponivel")}
            Disco: {s.DiskActive:N0}% | ler {s.DiskRead / 1e6:N1} MB/s | gravar {s.DiskWrite / 1e6:N1} MB/s | C: livre {s.CFree / 1e9:N0} GB
            Bateria: {(s.Battery is { HasBattery: true } bat ? $"{(double.IsFinite(bat.Percent) ? $"{bat.Percent:N0}%" : "--")} | {MainForm.BatteryText(bat)}" : "sem bateria")}
            Energia: turbo {turbo} ({PowerService.TurboNames.GetValueOrDefault(turbo, "?")}), limite {limit}% -> modo {current?.Name ?? "Personalizado"}
            """);
        // Plano personalizado: compara com o modo salvo, que é o que o app reaplicaria.
        var mode = current ?? PowerService.ModeByName(settings.Profile, settings.CustomProfiles);
        Console.WriteLine();
        if (mode is null) Console.WriteLine("Sem modo para comparar (plano personalizado e nenhum modo salvo).");
        else
        {
            var rows = PowerDiagnostics.Rows(mode, PowerService.Read);
            Console.WriteLine(PowerDiagnostics.Format(mode, rows, PowerService.GetOverlay()));
        }
        return 0;
    }

    /// <summary>Usado pelo desinstalador: desliga o segundo plano e a tampa fechada, desfaz a otimização e volta ao modo Eficiência (padrão de fábrica).</summary>
    private static int Restore() => Uninstall.Run(new SettingsStore(SettingsStore.DefaultPath), Microsoft.Win32.Registry.CurrentUser,
        Microsoft.Win32.Registry.LocalMachine, PowerService.WritePlan, PowerService.WritePlanAc,
        () => PowerService.Apply(PowerService.ModeByName("Eficiência")!),
        task => ElevatedTask.LaunchAsync(task).GetAwaiter().GetResult(), PowerService.Commit);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
