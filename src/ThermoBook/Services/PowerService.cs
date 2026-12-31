using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Modo de energia do catálogo ou perfil personalizado salvo pelo usuário.</summary>
/// <param name="DiskIdleSeconds">0 = nunca desligar o disco.</param>
/// <param name="IsCustom">true quando o modo veio de um perfil personalizado salvo pelo usuário.</param>
internal sealed record PowerMode(string Name, string Description, Guid Overlay,
    uint CpuMinAc, uint CpuMinDc, uint CpuMax, uint Turbo, uint Epp, uint CoresMinAc, uint CoresMinDc, uint DiskIdleSeconds,
    bool IsCustom = false);

/// <summary>Regras do modo automático que referenciam um perfil personalizado.</summary>
internal sealed record CustomProfileAutoImpact(
    bool OnBattery,
    bool OnAc,
    IReadOnlyList<string> Programs,
    IReadOnlyList<string>? PreservedKeepAwakePrograms = null,
    bool OnFullscreen = false,
    bool OnExternalDisplay = false,
    bool OnSessionLock = false,
    bool OnIdle = false,
    bool OnSchedule = false,
    IReadOnlyList<string>? PreservedRefreshRatePrograms = null)
{
    public IReadOnlyList<string> PreservedPrograms => PreservedKeepAwakePrograms ?? [];
    public IReadOnlyList<string> PreservedRefreshPrograms => PreservedRefreshRatePrograms ?? [];
    public bool HasAny => OnBattery || OnAc || OnFullscreen || OnExternalDisplay || OnSessionLock || OnIdle || OnSchedule
        || Programs.Count > 0 || PreservedPrograms.Count > 0 || PreservedRefreshPrograms.Count > 0;
}

/// <summary>
/// Lê e grava configurações do plano de energia ativo (tomada e bateria) e aplica o catálogo de modos,
/// pela mesma API que o powercfg usa. Não precisa de administrador.
/// </summary>
internal static partial class PowerService
{
    public const int MaxCustomProfiles = 10;
    public const int MaxCustomProfileNameLength = 32;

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

    /// <summary>Indica se o nome é vazio ou reservado (modos internos, apelidos da v0.1 ou "Personalizado").</summary>
    public static bool IsReservedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        string trimmed = name.Trim();
        if (string.Equals(trimmed, "Silencioso", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Normal", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Personalizado", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var m in Modes)
            if (string.Equals(m.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Valida um nome de perfil personalizado; devolve a mensagem de erro ou null se válido.</summary>
    public static string? ValidateCustomProfileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Digite um nome para o perfil.";
        string trimmed = name.Trim();
        if (trimmed.Length > MaxCustomProfileNameLength)
            return $"O nome pode ter no máximo {MaxCustomProfileNameLength} caracteres.";
        if (IsReservedName(trimmed))
            return "Esse nome é reservado pelo ThermoBook. Escolha outro nome.";
        return null;
    }

    /// <summary>Descrição curta exibida em botões, menus e dicas de um perfil personalizado.</summary>
    public static string CustomDescription(uint turbo, uint cpuMax) =>
        $"Perfil personalizado: turbo {TurboNames.GetValueOrDefault(turbo, turbo.ToString(System.Globalization.CultureInfo.InvariantCulture))}, CPU máx. {cpuMax}%.";

    /// <summary>Converte um perfil personalizado salvo em <see cref="PowerMode"/>.</summary>
    public static PowerMode ToPowerMode(CustomPowerProfile profile)
    {
        uint turbo = Math.Clamp(profile.Turbo, 0u, 4u);
        uint cpuMax = Math.Clamp(profile.CpuMax, 50u, 100u);
        string name = profile.Name.Trim();
        return new PowerMode(name, CustomDescription(turbo, cpuMax), OverlayBalanced,
            5, 5, cpuMax, turbo, 50, 75, 25, 900, IsCustom: true);
    }

    /// <summary>Filtra nomes inválidos/duplicados, limita valores a faixas válidas e aplica o teto de perfis personalizados.</summary>
    public static List<CustomPowerProfile> NormalizeCustomProfiles(IEnumerable<CustomPowerProfile>? customProfiles)
    {
        var result = new List<CustomPowerProfile>();
        if (customProfiles is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in customProfiles)
        {
            if (profile is null || ValidateCustomProfileName(profile.Name) is not null) continue;
            string trimmed = profile.Name.Trim();
            if (!seen.Add(trimmed)) continue;
            result.Add(new CustomPowerProfile(trimmed, Math.Clamp(profile.Turbo, 0u, 4u), Math.Clamp(profile.CpuMax, 50u, 100u)));
            if (result.Count >= MaxCustomProfiles) break;
        }
        return result;
    }

    /// <summary>Combina os 6 modos internos com os perfis personalizados salvos.</summary>
    public static PowerMode[] AllModes(IEnumerable<CustomPowerProfile>? customProfiles = null)
    {
        var custom = NormalizeCustomProfiles(customProfiles);
        if (custom.Count == 0) return Modes;
        var all = new PowerMode[Modes.Length + custom.Count];
        Array.Copy(Modes, all, Modes.Length);
        for (int i = 0; i < custom.Count; i++)
            all[Modes.Length + i] = ToPowerMode(custom[i]);
        return all;
    }

    /// <summary>
    /// Cria, sobrescreve ou renomeia um perfil personalizado em <see cref="Settings"/>.
    /// Ao renomear (<paramref name="replaceName"/> informado), atualiza referências em <see cref="Settings.Profile"/> e <see cref="Settings.Auto"/>.
    /// </summary>
    public static (Settings Settings, PowerMode? SavedMode, string? Error) SaveCustomProfile(
        Settings settings, string? name, uint turbo, uint cpuMax, string? replaceName = null)
    {
        if (ValidateCustomProfileName(name) is { } validationError)
            return (settings, null, validationError);

        string trimmed = name!.Trim();
        var updated = new CustomPowerProfile(trimmed, Math.Clamp(turbo, 0u, 4u), Math.Clamp(cpuMax, 50u, 100u));
        var list = NormalizeCustomProfiles(settings.CustomProfiles);

        string? replaceTrimmed = string.IsNullOrWhiteSpace(replaceName) ? null : replaceName.Trim();
        int replaceIndex = replaceTrimmed is null
            ? -1
            : list.FindIndex(p => string.Equals(p.Name, replaceTrimmed, StringComparison.OrdinalIgnoreCase));
        int existingIndex = list.FindIndex(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));

        if (replaceIndex >= 0)
        {
            if (existingIndex >= 0 && existingIndex != replaceIndex)
                return (settings, null, "Já existe um perfil personalizado com esse nome.");
            list[replaceIndex] = updated;
        }
        else if (existingIndex >= 0)
        {
            return (settings, null, "Já existe um perfil personalizado com esse nome. Use Editar para alterá-lo ou escolha outro nome.");
        }
        else
        {
            if (list.Count >= MaxCustomProfiles)
                return (settings, null, $"Limite de {MaxCustomProfiles} perfis personalizados atingido. Exclua um perfil antes de criar outro.");
            list.Add(updated);
        }

        string? nextProfile = settings.Profile;
        AutoRules? nextAuto = settings.Auto;
        if (replaceIndex >= 0 && replaceTrimmed is not null && !string.Equals(replaceTrimmed, trimmed, StringComparison.Ordinal))
        {
            if (string.Equals(nextProfile, replaceTrimmed, StringComparison.OrdinalIgnoreCase))
                nextProfile = trimmed;
            if (nextAuto is not null)
            {
                string? onBattery = string.Equals(nextAuto.OnBattery, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnBattery;
                string? onAc = string.Equals(nextAuto.OnAc, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnAc;
                string? onFullscreen = string.Equals(nextAuto.OnFullscreen, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnFullscreen;
                string? onExternalDisplay = string.Equals(nextAuto.OnExternalDisplay, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnExternalDisplay;
                string? onSessionLock = string.Equals(nextAuto.OnSessionLock, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnSessionLock;
                string? onIdle = string.Equals(nextAuto.OnIdle, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnIdle;
                string? onSchedule = string.Equals(nextAuto.OnSchedule, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : nextAuto.OnSchedule;
                List<ProgramRule>? programs = nextAuto.Programs is null
                    ? null
                    : nextAuto.Programs.Select(r => string.Equals(r.Mode, replaceTrimmed, StringComparison.OrdinalIgnoreCase) ? r with { Mode = trimmed } : r).ToList();
                nextAuto = nextAuto with
                {
                    OnBattery = onBattery,
                    OnAc = onAc,
                    OnFullscreen = onFullscreen,
                    OnExternalDisplay = onExternalDisplay,
                    OnSessionLock = onSessionLock,
                    OnIdle = onIdle,
                    OnSchedule = onSchedule,
                    Programs = programs,
                };
            }
        }

        var nextSettings = settings with
        {
            Profile = nextProfile,
            Auto = nextAuto,
            CustomProfiles = list.Count > 0 ? list : null,
        };
        return (nextSettings, ToPowerMode(updated), null);
    }

    /// <summary>Lista as regras do modo automático (<see cref="Settings.Auto"/>) que referenciam o perfil informado.</summary>
    public static CustomProfileAutoImpact GetCustomProfileAutoImpact(Settings? settings, string? name)
    {
        if (settings?.Auto is not { } auto || string.IsNullOrWhiteSpace(name))
            return new CustomProfileAutoImpact(false, false, []);

        string trimmed = name.Trim();
        bool onBattery = string.Equals(auto.OnBattery, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onAc = string.Equals(auto.OnAc, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onFullscreen = string.Equals(auto.OnFullscreen, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onExternalDisplay = string.Equals(auto.OnExternalDisplay, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onSessionLock = string.Equals(auto.OnSessionLock, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onIdle = string.Equals(auto.OnIdle, trimmed, StringComparison.OrdinalIgnoreCase);
        bool onSchedule = string.Equals(auto.OnSchedule, trimmed, StringComparison.OrdinalIgnoreCase);
        List<string> programs = [];
        List<string> preservedKeepAwake = [];
        List<string> preservedRefreshRate = [];
        if (auto.Programs is not null)
        {
            foreach (var rule in auto.Programs)
            {
                if (rule is not null && string.Equals(rule.Mode, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    string process = string.IsNullOrWhiteSpace(rule.Process) ? "(programa)" : rule.Process.Trim();
                    if (rule.KeepAwake || rule.KeepScreenOn)
                        preservedKeepAwake.Add(process);
                    else if (AutoMode.HasValidRefreshRate(rule))
                        preservedRefreshRate.Add(process);
                    else
                        programs.Add(process);
                }
            }
        }
        return new CustomProfileAutoImpact(onBattery, onAc, programs, preservedKeepAwake.Count > 0 ? preservedKeepAwake : null,
            onFullscreen, onExternalDisplay, onSessionLock, onIdle, onSchedule,
            preservedRefreshRate.Count > 0 ? preservedRefreshRate : null);
    }

    /// <summary>Formata a mensagem de confirmação para exclusão de um perfil personalizado, listando regras do modo automático afetadas.</summary>
    public static string FormatDeleteCustomProfileConfirmation(string name, CustomProfileAutoImpact impact)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
        if (!impact.HasAny)
            return $"Excluir o perfil personalizado \"{trimmed}\"?";

        List<string> affected = [];
        if (impact.OnBattery) affected.Add("Na bateria (modo será limpo)");
        if (impact.OnAc) affected.Add("Na tomada (modo será limpo)");
        if (impact.OnFullscreen) affected.Add("Em tela cheia (modo será limpo)");
        if (impact.OnExternalDisplay) affected.Add("Em monitor externo (modo será limpo)");
        if (impact.OnSessionLock) affected.Add("Ao bloquear a sessão (modo será limpo)");
        if (impact.OnIdle) affected.Add("Após inatividade (modo será limpo)");
        if (impact.OnSchedule) affected.Add("Em horário agendado (modo será limpo)");
        foreach (var program in impact.Programs)
            affected.Add($"Programa: {program} (regra será removida)");
        foreach (var program in impact.PreservedPrograms)
            affected.Add($"Programa: {program} (modo será limpo, mas manter acordado será preservado)");
        foreach (var program in impact.PreservedRefreshPrograms)
            affected.Add($"Programa: {program} (modo será limpo, mas taxa de atualização será preservada)");

        string rulesList = string.Join("\n", affected.Select(item => $"• {item}"));
        return $"Excluir o perfil personalizado \"{trimmed}\"?\n\nEste perfil está em uso nas seguintes regras do modo automático:\n{rulesList}";
    }

    /// <summary>Remove um perfil personalizado de <see cref="Settings"/> e limpa referências em <see cref="Settings.Profile"/> e <see cref="Settings.Auto"/>.</summary>
    public static (Settings Settings, bool Removed) DeleteCustomProfile(Settings settings, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (settings, false);
        string trimmed = name.Trim();
        var list = NormalizeCustomProfiles(settings.CustomProfiles);
        int removedCount = list.RemoveAll(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (removedCount == 0) return (settings, false);

        string? nextProfile = string.Equals(settings.Profile, trimmed, StringComparison.OrdinalIgnoreCase) ? null : settings.Profile;
        AutoRules? nextAuto = settings.Auto;
        if (nextAuto is not null)
        {
            string? onBattery = string.Equals(nextAuto.OnBattery, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnBattery;
            string? onAc = string.Equals(nextAuto.OnAc, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnAc;
            string? onFullscreen = string.Equals(nextAuto.OnFullscreen, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnFullscreen;
            string? onExternalDisplay = string.Equals(nextAuto.OnExternalDisplay, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnExternalDisplay;
            string? onSessionLock = string.Equals(nextAuto.OnSessionLock, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnSessionLock;
            string? onIdle = string.Equals(nextAuto.OnIdle, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnIdle;
            string? onSchedule = string.Equals(nextAuto.OnSchedule, trimmed, StringComparison.OrdinalIgnoreCase) ? null : nextAuto.OnSchedule;
            List<ProgramRule>? programs = null;
            if (nextAuto.Programs is not null)
            {
                programs = [];
                foreach (var rule in nextAuto.Programs)
                {
                    if (!string.Equals(rule.Mode, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        programs.Add(rule);
                        continue;
                    }
                    if (rule.KeepAwake || rule.KeepScreenOn || AutoMode.HasValidRefreshRate(rule))
                        programs.Add(rule with { Mode = null });
                }
            }
            nextAuto = nextAuto with
            {
                OnBattery = onBattery,
                OnAc = onAc,
                OnFullscreen = onFullscreen,
                OnExternalDisplay = onExternalDisplay,
                OnSessionLock = onSessionLock,
                OnIdle = onIdle,
                OnSchedule = onSchedule,
                Programs = programs,
            };
        }

        var nextSettings = settings with
        {
            Profile = nextProfile,
            Auto = nextAuto,
            CustomProfiles = list.Count > 0 ? list : null,
        };
        return (nextSettings, true);
    }

    /// <summary>Modo pelo nome salvo; aceita os nomes da v0.1 (Silencioso → Economia, Normal → Eficiência) e perfis personalizados.</summary>
    public static PowerMode? ModeByName(string? name, IEnumerable<CustomPowerProfile>? customProfiles = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();
        PowerMode? builtIn = string.Equals(trimmed, "Silencioso", StringComparison.OrdinalIgnoreCase)
            ? Modes[0]
            : string.Equals(trimmed, "Normal", StringComparison.OrdinalIgnoreCase)
                ? Modes[2]
                : Modes.FirstOrDefault(m => string.Equals(m.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (builtIn is not null) return builtIn;
        if (customProfiles is null) return null;
        foreach (var profile in NormalizeCustomProfiles(customProfiles))
            if (string.Equals(profile.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                return ToPowerMode(profile);
        return null;
    }

    public static readonly Dictionary<uint, string> TurboNames = new()
    {
        [0] = "desligado",
        [1] = "ligado",
        [2] = "agressivo",
        [3] = "eficiência",
        [4] = "eficiência agressiva",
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
    public static PowerState ReadCurrentState(IEnumerable<CustomPowerProfile>? customProfiles = null, string? preferredName = null) =>
        ReadCurrentState(ActiveScheme, ReadPlanAc, customProfiles, preferredName);

    internal static PowerState ReadCurrentState(Func<Guid> activeScheme, Func<Guid, Guid, Guid, uint?> readAc,
        IEnumerable<CustomPowerProfile>? customProfiles = null, string? preferredName = null)
    {
        var scheme = activeScheme();
        uint turbo = readAc(scheme, SubProcessor, PerfBoostMode) ?? 0;
        uint limit = readAc(scheme, SubProcessor, ProcThrottleMax) ?? 100;
        uint? epp = readAc(scheme, SubProcessor, PerfEpp);
        uint? cpuMin = readAc(scheme, SubProcessor, ProcThrottleMin);
        return new PowerState(Match(turbo, limit, epp, cpuMin, customProfiles, preferredName), turbo, limit, epp, cpuMin);
    }

    /// <summary>Modo cujos valores batem com o plano ativo, ou null ("Personalizado").</summary>
    public static PowerMode? Current(IEnumerable<CustomPowerProfile>? customProfiles = null, string? preferredName = null) =>
        ReadCurrentState(customProfiles, preferredName).Mode;

    // shortcut: o overlay não entra na comparação porque fora do plano Equilibrado ele não pega e o modo nunca bateria. Upgrade: comparar o overlay só quando o plano ativo for o Equilibrado.
    /// <param name="cpuMin">null = não comparar (hardware sem a configuração).</param>
    public static PowerMode? Match(uint turbo, uint limit, uint? epp, uint? cpuMin = null,
        IEnumerable<CustomPowerProfile>? customProfiles = null, string? preferredName = null)
    {
        List<CustomPowerProfile>? normalized = customProfiles is null ? null : NormalizeCustomProfiles(customProfiles);
        if (normalized is { Count: > 0 } && !string.IsNullOrWhiteSpace(preferredName))
        {
            string trimmedPreferred = preferredName.Trim();
            foreach (var p in normalized)
                if (string.Equals(p.Name, trimmedPreferred, StringComparison.OrdinalIgnoreCase) && p.Turbo == turbo && p.CpuMax == limit)
                    return ToPowerMode(p);
        }

        var builtIn = Modes.FirstOrDefault(m => m.Turbo == turbo && m.CpuMax == limit && m.Epp == epp && (cpuMin is null || m.CpuMinAc == cpuMin));
        if (builtIn is not null) return builtIn;

        if (normalized is { Count: > 0 })
            foreach (var p in normalized)
                if (p.Turbo == turbo && p.CpuMax == limit)
                    return ToPowerMode(p);

        return null;
    }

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

    /// <summary>Aplica um modo inteiro (ou turbo + limite quando for perfil personalizado). Configuração que não existe neste hardware é pulada (Write devolve false).</summary>
    public static void Apply(PowerMode m)
    {
        if (m.IsCustom)
        {
            Apply(m.Turbo, m.CpuMax);
            return;
        }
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
