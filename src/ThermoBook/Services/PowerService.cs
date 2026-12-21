using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Modo de energia do catálogo. Valores tirados do Ativar_Segundo_Plano.bat (ROADMAP 7.2).</summary>
/// <param name="DiskIdleSeconds">0 = nunca desligar o disco.</param>
internal sealed record PowerMode(string Name, string Description, Guid Overlay,
    uint CpuMinAc, uint CpuMinDc, uint CpuMax, uint Turbo, uint Epp, uint CoresMinAc, uint CoresMinDc, uint DiskIdleSeconds);

/// <summary>
/// Lê e grava configurações do plano de energia ativo (tomada e bateria) e aplica o catálogo de modos,
/// pela mesma API que o powercfg usa. Não precisa de administrador.
/// </summary>
internal static partial class PowerService
{
    // Frio = Equilibrado com turbo desligado (ROADMAP A1).
    public static readonly PowerMode[] Modes =
    [
        new("Economia", "Mais frio e econômico: CPU limitada a 70%, turbo desligado.", OverlayBestEfficiency, 5, 5, 70, 0, 80, 25, 25, 300),
        new("Frio", "Turbo desligado. Bem mais frio, quase sem perda no dia a dia.", OverlayBalanced, 5, 5, 100, 0, 50, 75, 25, 900),
        new("Eficiência", "Padrão de fábrica: turbo em modo eficiência.", OverlayBestEfficiency, 5, 5, 100, 3, 50, 25, 25, 600),
        new("Equilibrado", "Turbo ligado, equilíbrio entre desempenho e temperatura.", OverlayBalanced, 5, 5, 100, 1, 50, 75, 25, 900),
        new("Alto", "Turbo agressivo e mais desempenho. Esquenta mais.", OverlayBestPerformance, 100, 50, 100, 2, 25, 100, 75, 0),
        new("Máximo", "Desempenho máximo, sem economia. O mais quente.", OverlayMaxPerformance, 100, 100, 100, 2, 0, 100, 100, 0),
    ];

    /// <summary>Modo pelo nome salvo; aceita os nomes da v0.1 (Silencioso → Economia, Normal → Eficiência).</summary>
    public static PowerMode? ModeByName(string? name) => name switch
    {
        "Silencioso" => ModeByName("Economia"),
        "Normal" => ModeByName("Eficiência"),
        _ => Modes.FirstOrDefault(m => m.Name == name),
    };

    public static readonly Dictionary<uint, string> TurboNames = new()
    {
        [0] = "desligado", [1] = "ligado", [2] = "agressivo", [3] = "eficiência", [4] = "eficiência agressiva",
    };

    // Subgrupos
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid SubDisk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    // Configurações do processador
    public static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid CpMinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");
    // Botões/tampa e suspensão (modo segundo plano)
    public static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    public static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");
    public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    public static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    public static readonly Guid HibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    // Disco
    public static readonly Guid DiskIdle = new("6738e2c4-e8a5-4a42-b16a-e040e769756e");
    // GUID_ACTIVE_POWERSCHEME: avisa a cada troca de plano
    public static readonly Guid ActivePowerScheme = new("31f9f286-5084-42fe-b720-2b0264993763");
    // GUID_CONSOLE_DISPLAY_STATE: avisa quando o monitor desliga (0), liga (1) ou esmaece (2)
    public static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    // Overlays do modo de energia do Windows
    public static readonly Guid OverlayBestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid OverlayBalanced = Guid.Empty;
    public static readonly Guid OverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");
    public static readonly Guid OverlayMaxPerformance = new("3af9b8d9-7c97-431d-ad78-34a8bfea439f");

    private const uint ErrorFileNotFound = 2;

    /// <summary>Configuração ausente neste hardware/plano (ex.: PERFEPP1 sem núcleos E).</summary>
    internal static bool IsMissing(uint err) => err is ErrorFileNotFound or 0x57 /* INVALID_PARAMETER */ or 0x490 /* NOT_FOUND */;

    /// <summary>Leitura consolidada do plano ativo (apenas AC) para a interface.</summary>
    internal readonly record struct PowerState(PowerMode? Mode, uint Turbo, uint Limit, uint? Epp, uint? CpuMin);

    public static uint GetTurbo() => Read(SubProcessor, PerfBoostMode)?.Ac ?? 0;
    public static uint GetLimit() => Read(SubProcessor, ProcThrottleMax)?.Ac ?? 100;

    /// <summary>Lê turbo, limite, EPP, CPU mínima (apenas AC) e resolve o modo ativo com uma única consulta ao plano ativo.</summary>
    public static PowerState ReadCurrentState() => ReadCurrentState(ActiveScheme, ReadPlanAc);

    internal static PowerState ReadCurrentState(Func<Guid> activeScheme, Func<Guid, Guid, Guid, uint?> readAc)
    {
        var scheme = activeScheme();
        uint turbo = readAc(scheme, SubProcessor, PerfBoostMode) ?? 0;
        uint limit = readAc(scheme, SubProcessor, ProcThrottleMax) ?? 100;
        uint? epp = readAc(scheme, SubProcessor, PerfEpp);
        uint? cpuMin = readAc(scheme, SubProcessor, ProcThrottleMin);
        return new PowerState(Match(turbo, limit, epp, cpuMin), turbo, limit, epp, cpuMin);
    }

    /// <summary>Modo cujos valores batem com o plano ativo, ou null ("Personalizado").</summary>
    public static PowerMode? Current() => ReadCurrentState().Mode;

    // shortcut: o overlay não entra na comparação porque fora do plano Equilibrado ele não pega e o modo nunca bateria. Upgrade: comparar o overlay só quando o plano ativo for o Equilibrado.
    /// <param name="cpuMin">null = não comparar (hardware sem a configuração).</param>
    public static PowerMode? Match(uint turbo, uint limit, uint? epp, uint? cpuMin = null) =>
        Modes.FirstOrDefault(m => m.Turbo == turbo && m.CpuMax == limit && m.Epp == epp && (cpuMin is null || m.CpuMinAc == cpuMin));

    /// <summary>Lê apenas o valor em tomada (AC) no plano informado; null se a configuração não existe.</summary>
    internal static uint? ReadPlanAc(Guid scheme, Guid sub, Guid setting)
    {
        var err = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac);
        if (IsMissing(err)) return null;
        Check(err);
        return ac;
    }

    /// <summary>Grava apenas o valor em tomada (AC) no plano informado (não altera DC nem ativa o plano). Devolve false se a configuração não existe.</summary>
    internal static bool WritePlanAc(Guid scheme, Guid sub, Guid setting, uint ac)
    {
        var err = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac);
        if (IsMissing(err)) return false;
        Check(err);
        return true;
    }

    /// <summary>Lê o valor em tomada (AC) e bateria (DC) no plano ativo; null se a configuração não existe.</summary>
    public static (uint Ac, uint Dc)? Read(Guid sub, Guid setting) => ReadPlan(ActiveScheme(), sub, setting);

    /// <summary>Igual a <see cref="Read"/>, mas num plano qualquer (não só o ativo).</summary>
    public static (uint Ac, uint Dc)? ReadPlan(Guid scheme, Guid sub, Guid setting)
    {
        var e1 = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac);
        var e2 = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint dc);
        if (IsMissing(e1) || IsMissing(e2)) return null;
        Check(e1); Check(e2);
        return (ac, dc);
    }

    /// <summary>Grava AC e DC no plano ativo (não ativa o plano). Devolve false se a configuração não existe.</summary>
    public static bool Write(Guid sub, Guid setting, uint ac, uint dc) => WritePlan(ActiveScheme(), sub, setting, ac, dc);

    /// <summary>Igual a <see cref="Write"/>, mas num plano qualquer. Plano apagado conta como configuração ausente (false).</summary>
    public static bool WritePlan(Guid scheme, Guid sub, Guid setting, uint ac, uint dc)
    {
        var e1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac);
        if (IsMissing(e1)) return false;
        Check(e1);
        Check(PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc));
        return true;
    }

    /// <summary>Faz o plano ativo valer agora; sem isso a mudança só vale no próximo boot.</summary>
    public static void Commit()
    {
        var scheme = ActiveScheme();
        Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme));
    }

    public static Guid GetOverlay()
    {
        Check(PowerGetEffectiveOverlayScheme(out Guid g));
        return g;
    }

    public static void SetOverlay(Guid overlay) => Check(PowerSetActiveOverlayScheme(overlay));

    /// <summary>Aplica só turbo e limite (combinação personalizada do painel).</summary>
    public static void Apply(uint turbo, uint limit)
    {
        Write(SubProcessor, PerfBoostMode, turbo, turbo);
        Write(SubProcessor, ProcThrottleMax, limit, limit);
        Commit();
    }

    /// <summary>Aplica um modo inteiro. Configuração que não existe neste hardware é pulada (Write devolve false).</summary>
    public static void Apply(PowerMode m)
    {
        // shortcut: o overlay só pega com o plano Equilibrado ativo (RISCO no STATE.md); fora dele os valores abaixo valem mesmo assim. Upgrade: avisar na bandeja.
        try { SetOverlay(m.Overlay); } catch (System.ComponentModel.Win32Exception) { }
        Write(SubProcessor, CpMinCores, m.CoresMinAc, m.CoresMinDc);
        Write(SubProcessor, ProcThrottleMin, m.CpuMinAc, m.CpuMinDc);
        Write(SubProcessor, ProcThrottleMax, m.CpuMax, m.CpuMax);
        Write(SubProcessor, PerfBoostMode, m.Turbo, m.Turbo);
        Write(SubProcessor, PerfEpp, m.Epp, m.Epp);
        Write(SubDisk, DiskIdle, m.DiskIdleSeconds, m.DiskIdleSeconds);
        Commit();
    }

    private static Guid ActiveScheme()
    {
        Check(PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr));
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    private static void Check(uint err)
    {
        if (err != 0) throw new System.ComponentModel.Win32Exception((int)err);
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveOverlayScheme(Guid overlay);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);

    /// <summary>Pede WM_POWERBROADCAST/PBT_POWERSETTINGCHANGE na janela para a configuração de energia informada.</summary>
    public static IntPtr RegisterPowerSetting(IntPtr hwnd, Guid setting) =>
        RegisterPowerSettingNotification(hwnd, ref setting, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);

    /// <summary>Cancela uma notificação aberta com <see cref="RegisterPowerSetting"/>.</summary>
    public static void UnregisterPowerSetting(IntPtr handle)
    {
        if (handle != IntPtr.Zero) UnregisterPowerSettingNotification(handle);
    }

    /// <summary>Pede WM_POWERBROADCAST/PBT_POWERSETTINGCHANGE na janela quando o plano ativo mudar.</summary>
    public static IntPtr RegisterPlanChange(IntPtr hwnd) => RegisterPowerSetting(hwnd, ActivePowerScheme);

    /// <summary>Pede WM_POWERBROADCAST/PBT_POWERSETTINGCHANGE na janela quando o estado do monitor mudar.</summary>
    public static IntPtr RegisterConsoleDisplayState(IntPtr hwnd) => RegisterPowerSetting(hwnd, ConsoleDisplayState);

    public static Guid ActivePlan() => ActiveScheme();

    [LibraryImport("user32.dll")]
    private static partial IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterPowerSettingNotification(IntPtr handle);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr mem);
}
