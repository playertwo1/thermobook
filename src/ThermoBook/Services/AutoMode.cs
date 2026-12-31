using System.Globalization;

namespace ThermoBook.Services;

/// <summary>Programa que, aberto, pede um modo de energia, mantém o PC acordado e/ou define uma taxa de atualização da tela. <paramref name="Process"/> é o nome do executável, com ou sem ".exe".</summary>
internal sealed record ProgramRule(string Process, string? Mode, bool KeepAwake = false, bool KeepScreenOn = false, string? RefreshRate = null);

/// <summary>Decisão de taxa de atualização retornada pelo modo automático (preset Low/High ou valor concreto em Hz).</summary>
internal readonly record struct RefreshRateDecision(
    string? TargetSpec,
    bool IsProgramRule = false,
    string? ProcessName = null,
    bool IsRestore = false);

/// <summary>Resultado da avaliação de regras de manter acordado por processo aberto.</summary>
internal readonly record struct KeepAwakeDecision(bool KeepAwake, bool KeepScreenOn, string? ProcessName = null);

/// <summary>Regras do modo automático (fase 13). Nome de modo nulo ou desconhecido = sem regra para aquela condição.</summary>
/// <param name="Programs">Em ordem de prioridade: vale o primeiro programa da lista que estiver aberto.</param>
/// <param name="OnSessionLock">Modo aplicado enquanto a sessão do Windows estiver bloqueada.</param>
/// <param name="OnIdle">Modo aplicado após inatividade contínua de teclado e mouse.</param>
/// <param name="IdleMinutes">Tempo contínuo de inatividade em minutos (1 a 120).</param>
/// <param name="OnSchedule">Modo aplicado durante a janela de horário agendado.</param>
/// <param name="ScheduleStart">Hora local de início do agendamento no formato "HH:mm".</param>
/// <param name="ScheduleEnd">Hora local de fim do agendamento no formato "HH:mm" (pode ser menor que o início para janelas noturnas).</param>
/// <param name="ScheduleDays">Dias da semana ativos para o agendamento; null = todos os dias, lista vazia = nenhum dia.</param>
internal sealed record AutoRules(bool Enabled = false, string? OnBattery = "Economia", string? OnAc = "Equilibrado",
    List<ProgramRule>? Programs = null, string? OnFullscreen = null, string? OnExternalDisplay = null,
    string? OnSessionLock = null, string? OnIdle = null, int IdleMinutes = AutoMode.DefaultIdleMinutes,
    string? OnSchedule = null, string? ScheduleStart = AutoMode.DefaultScheduleStart,
    string? ScheduleEnd = AutoMode.DefaultScheduleEnd, List<DayOfWeek>? ScheduleDays = null)
{
    /// <summary>Regras de exemplo do backlog, mostradas quando o usuário ainda não configurou nada.</summary>
    public static AutoRules Default => new(Programs: [new("ffmpeg", "Frio")]);
}

/// <summary>Motivo que acionou a decisão atual do modo automático.</summary>
internal enum AutoModeTrigger
{
    None,
    ThermalProtection,
    ProcessRule,
    SessionLock,
    UserIdle,
    FullscreenApp,
    ExternalDisplay,
    ScheduledWindow,
    AcDefault,
    BatteryDefault,
}

/// <summary>Estado visível do modo automático nas superfícies da interface.</summary>
internal enum AutoModeState
{
    Disabled,
    Active,
    Overridden,
}

/// <summary>Decisão estruturada do modo automático com o modo alvo e o motivo que a acionou.</summary>
internal readonly record struct AutoModeDecision(
    PowerMode? Mode,
    AutoModeTrigger Trigger = AutoModeTrigger.None,
    string? ProcessName = null)
{
    /// <summary>Formata o motivo em português do Brasil para toasts, selos e dicas.</summary>
    public string? FormatReason() => Trigger switch
    {
        AutoModeTrigger.ThermalProtection => "proteção térmica",
        AutoModeTrigger.ProcessRule => string.IsNullOrWhiteSpace(ProcessName) ? "programa aberto" : ProcessName.Trim(),
        AutoModeTrigger.SessionLock => "sessão bloqueada",
        AutoModeTrigger.UserIdle => "inatividade",
        AutoModeTrigger.FullscreenApp => "tela cheia",
        AutoModeTrigger.ExternalDisplay => "monitor externo",
        AutoModeTrigger.ScheduledWindow => "horário agendado",
        AutoModeTrigger.AcDefault => "na tomada",
        AutoModeTrigger.BatteryDefault => "na bateria",
        _ => null,
    };
}

/// <summary>Alvo de taxa de atualização da tela escolhido pela fonte de energia (bateria = baixa, tomada = máxima).</summary>
internal enum RefreshRateTarget
{
    Low,
    High,
}

/// <summary>
/// Decide o modo pelas regras. Prioridade: temperatura alta (Frio automático do alerta) > programa aberto > sessão bloqueada > inatividade > tela cheia > monitor externo > horário agendado > tomada/bateria.
/// Só pede troca quando o modo que as regras querem <b>muda</b>: assim uma troca manual (pelo app ou pelo Windows)
/// vale até as regras pedirem outro modo. Lógica pura; quem lê o sistema e aplica é o <c>TrayApp</c>.
/// </summary>
internal sealed class AutoMode
{
    public const int MinIdleMinutes = 1;
    public const int MaxIdleMinutes = 120;
    public const int DefaultIdleMinutes = 10;
    public const string DefaultScheduleStart = "22:00";
    public const string DefaultScheduleEnd = "07:00";
    public const int MinRefreshRateHz = 24;
    public const int MaxRefreshRateHz = 1000;
    public const string RefreshRateLowSpec = "Low";
    public const string RefreshRateHighSpec = "High";

    private static readonly string[] ScheduleTimeFormats = ["HH:mm", "H:mm"];

    /// <summary>Ordem semanal canônica (segunda a domingo) usada na normalização e na interface.</summary>
    public static readonly DayOfWeek[] WeekDaysOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    /// <summary>Limita o tempo de inatividade à faixa segura (1 a 120 minutos).</summary>
    public static int ClampIdleMinutes(int minutes) => Math.Clamp(minutes, MinIdleMinutes, MaxIdleMinutes);

    /// <summary>Interpreta uma hora local no formato 24h ("HH:mm" ou "H:mm").</summary>
    public static bool TryParseScheduleTime(string? text, out TimeOnly time)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            time = default;
            return false;
        }
        return TimeOnly.TryParseExact(text.Trim(), ScheduleTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    /// <summary>Formata uma hora local como "HH:mm".</summary>
    public static string FormatScheduleTime(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Formata hora e minuto (limitados a 0..23 e 0..59) como "HH:mm".</summary>
    public static string FormatScheduleTime(int hour, int minute) =>
        FormatScheduleTime(new TimeOnly(Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59)));

    /// <summary>Normaliza uma string de horário para "HH:mm", ou devolve null se inválida.</summary>
    public static string? NormalizeScheduleTime(string? text) =>
        TryParseScheduleTime(text, out var parsed) ? FormatScheduleTime(parsed) : null;

    /// <summary>Filtra dias válidos, remove duplicatas e ordena em ordem canônica; preserva null (todos os dias) e lista vazia (nenhum dia).</summary>
    public static List<DayOfWeek>? NormalizeScheduleDays(IEnumerable<DayOfWeek>? days)
    {
        if (days is null) return null;
        var valid = new HashSet<DayOfWeek>();
        foreach (var day in days)
        {
            if (Enum.IsDefined(day))
                valid.Add(day);
        }
        var result = new List<DayOfWeek>(valid.Count);
        foreach (var day in WeekDaysOrder)
        {
            if (valid.Contains(day))
                result.Add(day);
        }
        return result;
    }

    /// <summary>Avalia se <paramref name="localNow"/> cai na janela de horário agendado e nos dias selecionados, incluindo janelas noturnas que cruzam a meia-noite.</summary>
    public static bool IsWithinSchedule(AutoRules rules, DateTime localNow)
    {
        if (string.IsNullOrWhiteSpace(rules.OnSchedule))
            return false;
        if (!TryParseScheduleTime(rules.ScheduleStart, out var start)
            || !TryParseScheduleTime(rules.ScheduleEnd, out var end)
            || start == end)
        {
            return false;
        }

        bool MatchesDay(DayOfWeek day) => rules.ScheduleDays is null || rules.ScheduleDays.Contains(day);

        var current = TimeOnly.FromDateTime(localNow);
        if (start < end)
            return MatchesDay(localNow.DayOfWeek) && current >= start && current < end;

        // Janela noturna (ex.: 22:00 até 07:00): antes da meia-noite vale o dia atual; após a meia-noite vale o dia anterior.
        if (current >= start)
            return MatchesDay(localNow.DayOfWeek);
        if (current < end)
            return MatchesDay(PreviousDay(localNow.DayOfWeek));
        return false;
    }

    private static DayOfWeek PreviousDay(DayOfWeek day) => (DayOfWeek)(((int)day + 6) % 7);
    private PowerMode? _last;
    private AutoModeDecision _lastDecision;
    private bool _active;
    private RefreshRateTarget? _lastRefreshRate;
    private string? _lastRefreshRateSpec;
    private string? _lastRefreshRateTopology;
    private bool _refreshRateActive;
    private bool _wasProgramRefreshRuleActive;
    private int? _preRuleRefreshRateHz;
    private int? _lastBrightness;
    private bool _lastBrightnessOnAc;
    private bool _brightnessActive;

    /// <summary>O modo que as regras querem desde a última <see cref="Decide"/>; null se desligado ou sem regra.</summary>
    public PowerMode? Wanted => _active ? _last : null;

    /// <summary>A decisão completa (modo e motivo) desde a última avaliação; vazio se desligado.</summary>
    public AutoModeDecision WantedDecision => _active ? _lastDecision : default;

    /// <summary>O alvo de taxa de atualização desde a última <see cref="DecideRefreshRate"/>; null se desligado.</summary>
    public RefreshRateTarget? WantedRefreshRate => _refreshRateActive ? _lastRefreshRate : null;

    /// <summary>A especificação do alvo de taxa de atualização ("Low", "High" ou Hz concreto) desde a última avaliação; null se desligado.</summary>
    public string? WantedRefreshRateSpec => _refreshRateActive ? _lastRefreshRateSpec : null;

    /// <summary>O brilho alvo (0..100%) desde a última <see cref="DecideBrightness"/>; null se desligado.</summary>
    public int? WantedBrightness => _brightnessActive ? _lastBrightness : null;

    /// <summary>Deriva o estado visível do modo automático a partir da configuração, do modo atual e do alvo desejado.</summary>
    public static AutoModeState ResolveState(bool enabled, PowerMode? currentMode, PowerMode? wantedMode)
    {
        if (!enabled || wantedMode is null)
            return AutoModeState.Disabled;
        return currentMode is not null && currentMode == wantedMode
            ? AutoModeState.Active
            : AutoModeState.Overridden;
    }

    /// <summary>Resolve o estado efetivo do modo automático, considerando o sinalizador legado <paramref name="auto"/>.</summary>
    public static AutoModeState ResolveEffectiveState(AutoModeState autoState, bool auto) =>
        autoState != AutoModeState.Disabled
            ? autoState
            : (auto ? AutoModeState.Active : AutoModeState.Disabled);

    /// <summary>Formata o sufixo de status do modo automático para superfícies de texto da interface.</summary>
    public static string FormatSuffix(
        AutoModeState autoState,
        bool auto,
        string? autoReason,
        string separator,
        string overriddenLabel) =>
        ResolveEffectiveState(autoState, auto) switch
        {
            AutoModeState.Active when !string.IsNullOrWhiteSpace(autoReason) => $"{separator}automático ({autoReason})",
            AutoModeState.Active => $"{separator}automático",
            AutoModeState.Overridden => $"{separator}{overriddenLabel}",
            _ => "",
        };

    /// <summary>Desativa o estado interno; ao religar, aplica de novo o que as regras querem. Devolve true se <see cref="Wanted"/> estava definido.</summary>
    public bool Reset()
    {
        bool hadWanted = Wanted is not null;
        _active = false;
        _lastDecision = default;
        return hadWanted;
    }

    /// <summary>Desativa o estado interno de taxa de atualização; ao religar, aplica de novo. Devolve true se <see cref="WantedRefreshRateSpec"/> estava definido.</summary>
    public bool ResetRefreshRate()
    {
        bool hadWanted = WantedRefreshRateSpec is not null || _wasProgramRefreshRuleActive;
        _refreshRateActive = false;
        _lastRefreshRate = null;
        _lastRefreshRateSpec = null;
        _lastRefreshRateTopology = null;
        _wasProgramRefreshRuleActive = false;
        _preRuleRefreshRateHz = null;
        return hadWanted;
    }

    /// <summary>Desativa o estado interno de brilho automático; ao religar, aplica de novo. Devolve true se <see cref="WantedBrightness"/> estava definido.</summary>
    public bool ResetBrightness()
    {
        bool hadWanted = WantedBrightness is not null;
        _brightnessActive = false;
        _lastBrightness = null;
        return hadWanted;
    }

    /// <summary>Brilho alvo (0..100%) para a fonte de energia atual.</summary>
    public static int BrightnessForPower(bool onAc, int batteryPercent, int acPercent) =>
        DisplayService.ClampBrightness(onAc ? acPercent : batteryPercent);

    /// <returns>O brilho alvo (0..100%) a aplicar agora, ou null se desligado ou sem mudança na fonte de energia nem no alvo ativo.</returns>
    public int? DecideBrightness(bool enabled, bool onAc, int batteryPercent, int acPercent)
    {
        if (!enabled)
        {
            _brightnessActive = false; // ao religar, aplica de novo o alvo da fonte de energia atual
            _lastBrightness = null;
            return null;
        }
        int target = BrightnessForPower(onAc, batteryPercent, acPercent);
        bool changed = !_brightnessActive || onAc != _lastBrightnessOnAc || target != _lastBrightness;
        _brightnessActive = true;
        _lastBrightnessOnAc = onAc;
        _lastBrightness = target;
        return changed ? target : null;
    }

    /// <summary>Alvo de taxa de atualização para a fonte de energia atual: máxima na tomada, baixa (60 Hz) na bateria.</summary>
    public static RefreshRateTarget RefreshRateForPower(bool onAc) => onAc ? RefreshRateTarget.High : RefreshRateTarget.Low;

    /// <summary>Normaliza um alvo de taxa de atualização ("Low", "High" ou Hz inteiro válido); devolve null se inválido.</summary>
    public static string? NormalizeRefreshRateTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (string.Equals(trimmed, RefreshRateLowSpec, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Baixa", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Baixa (60 Hz)", StringComparison.OrdinalIgnoreCase))
        {
            return RefreshRateLowSpec;
        }
        if (string.Equals(trimmed, RefreshRateHighSpec, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Alta", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Máxima", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Maxima", StringComparison.OrdinalIgnoreCase))
        {
            return RefreshRateHighSpec;
        }

        string numeric = trimmed.EndsWith("Hz", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^2].Trim()
            : trimmed;
        if (int.TryParse(numeric, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz)
            && hz >= MinRefreshRateHz
            && hz <= MaxRefreshRateHz)
        {
            return hz.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    /// <summary>Interpreta uma especificação de alvo de taxa em preset (Low/High) ou Hz concreto.</summary>
    public static bool TryParseRefreshRateTarget(string? raw, out RefreshRateTarget? preset, out int? concreteHz)
    {
        preset = null;
        concreteHz = null;
        string? normalized = NormalizeRefreshRateTarget(raw);
        if (normalized is null) return false;
        if (string.Equals(normalized, RefreshRateLowSpec, StringComparison.Ordinal))
        {
            preset = RefreshRateTarget.Low;
            return true;
        }
        if (string.Equals(normalized, RefreshRateHighSpec, StringComparison.Ordinal))
        {
            preset = RefreshRateTarget.High;
            return true;
        }
        if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz))
        {
            concreteHz = hz;
            return true;
        }
        return false;
    }

    /// <summary>Formata um alvo de taxa de atualização para exibição na interface em português do Brasil.</summary>
    public static string FormatRefreshRateTargetLabel(string? raw)
    {
        if (!TryParseRefreshRateTarget(raw, out var preset, out var concreteHz))
            return "(nenhuma)";
        if (preset == RefreshRateTarget.Low) return "Baixa (60 Hz)";
        if (preset == RefreshRateTarget.High) return "Máxima";
        return string.Create(CultureInfo.InvariantCulture, $"{concreteHz!.Value} Hz");
    }

    /// <summary>Indica se há ao menos uma regra por programa ativa com alvo de taxa de atualização válido.</summary>
    public static bool HasProgramRefreshRateRules(AutoRules? rules) =>
        rules is { Enabled: true, Programs: { Count: > 0 } programs }
        && programs.Any(p => !string.IsNullOrWhiteSpace(p.Process) && NormalizeRefreshRateTarget(p.RefreshRate) is not null);

    /// <summary>Traduz o alvo de taxa em Hz concretos para o monitor atual; devolve null se o monitor tiver apenas uma taxa.</summary>
    public static int? ResolveRefreshRate(RefreshRateTarget target, RefreshRateInfo? info)
    {
        if (info is not { CanToggle: true } rates) return null;
        return target == RefreshRateTarget.High ? rates.HighHz : rates.LowHz;
    }

    /// <summary>Traduz uma especificação de alvo ("Low", "High" ou Hz concreto) em uma taxa suportada pelo monitor atual.</summary>
    public static int? ResolveRefreshRate(string? targetSpec, RefreshRateInfo? info)
    {
        if (info is not { SupportedRates.Count: > 0 } rates) return null;
        if (!TryParseRefreshRateTarget(targetSpec, out var preset, out var concreteHz)) return null;
        if (preset is { } p) return ResolveRefreshRate(p, info);

        int desired = concreteHz!.Value;
        int closest = rates.SupportedRates[0];
        int minDistance = Math.Abs(closest - desired);
        for (int i = 1; i < rates.SupportedRates.Count; i++)
        {
            int candidate = rates.SupportedRates[i];
            int distance = Math.Abs(candidate - desired);
            if (distance < minDistance)
            {
                closest = candidate;
                minDistance = distance;
            }
        }
        return closest;
    }

    /// <returns>O alvo de taxa de atualização a aplicar agora, ou null se desligado ou sem mudança na fonte de energia nem na topologia do monitor principal.</returns>
    public RefreshRateTarget? DecideRefreshRate(bool enabled, bool onAc, string? topologyKey = null)
    {
        if (!enabled)
        {
            _refreshRateActive = false; // ao religar, aplica de novo o alvo da fonte de energia atual
            _lastRefreshRate = null;
            _lastRefreshRateSpec = null;
            _lastRefreshRateTopology = null;
            _wasProgramRefreshRuleActive = false;
            _preRuleRefreshRateHz = null;
            return null;
        }
        var target = RefreshRateForPower(onAc);
        string targetSpec = target == RefreshRateTarget.High ? RefreshRateHighSpec : RefreshRateLowSpec;
        bool topologyChanged = !string.Equals(topologyKey, _lastRefreshRateTopology, StringComparison.OrdinalIgnoreCase);
        bool changed = !_refreshRateActive || !string.Equals(targetSpec, _lastRefreshRateSpec, StringComparison.OrdinalIgnoreCase) || topologyChanged;
        _refreshRateActive = true;
        _lastRefreshRate = target;
        _lastRefreshRateSpec = targetSpec;
        _lastRefreshRateTopology = topologyKey;
        _wasProgramRefreshRuleActive = false;
        _preRuleRefreshRateHz = null;
        return changed ? target : null;
    }

    /// <summary>
    /// Avalia regras por programa (em ordem de prioridade) antes da fonte de energia (AC/bateria).
    /// Quando <paramref name="globalEnabled"/> é falso, captura e restaura a taxa anterior ao encerrar o programa.
    /// </summary>
    public RefreshRateDecision? DecideRefreshRate(
        bool globalEnabled,
        AutoRules? rules,
        bool onAc,
        IReadOnlySet<string> running,
        string? topologyKey = null,
        int? currentHz = null)
    {
        string? matchedSpec = null;
        string? matchedProcess = null;
        if (rules is { Enabled: true, Programs: { Count: > 0 } programs })
        {
            foreach (var rule in programs)
            {
                if (string.IsNullOrWhiteSpace(rule.Process)) continue;
                string? normalizedSpec = NormalizeRefreshRateTarget(rule.RefreshRate);
                if (normalizedSpec is null) continue;
                if (!running.Contains(Normalize(rule.Process))) continue;
                matchedSpec = normalizedSpec;
                matchedProcess = rule.Process.Trim();
                break;
            }
        }

        if (matchedSpec is not null)
        {
            if (!globalEnabled && !_wasProgramRefreshRuleActive && currentHz is > 1)
                _preRuleRefreshRateHz = currentHz;
            _wasProgramRefreshRuleActive = true;

            bool topologyChanged = !string.Equals(topologyKey, _lastRefreshRateTopology, StringComparison.OrdinalIgnoreCase);
            bool changed = !_refreshRateActive
                || !string.Equals(matchedSpec, _lastRefreshRateSpec, StringComparison.OrdinalIgnoreCase)
                || topologyChanged;
            _refreshRateActive = true;
            _lastRefreshRateSpec = matchedSpec;
            _lastRefreshRate = TryParseRefreshRateTarget(matchedSpec, out var preset, out _) ? preset : null;
            _lastRefreshRateTopology = topologyKey;
            return changed ? new RefreshRateDecision(matchedSpec, IsProgramRule: true, ProcessName: matchedProcess) : null;
        }

        if (globalEnabled)
        {
            _wasProgramRefreshRuleActive = false;
            _preRuleRefreshRateHz = null;
            var target = RefreshRateForPower(onAc);
            string targetSpec = target == RefreshRateTarget.High ? RefreshRateHighSpec : RefreshRateLowSpec;
            bool topologyChanged = !string.Equals(topologyKey, _lastRefreshRateTopology, StringComparison.OrdinalIgnoreCase);
            bool changed = !_refreshRateActive
                || !string.Equals(targetSpec, _lastRefreshRateSpec, StringComparison.OrdinalIgnoreCase)
                || topologyChanged;
            _refreshRateActive = true;
            _lastRefreshRate = target;
            _lastRefreshRateSpec = targetSpec;
            _lastRefreshRateTopology = topologyKey;
            return changed ? new RefreshRateDecision(targetSpec, IsProgramRule: false) : null;
        }

        if (_wasProgramRefreshRuleActive)
        {
            int? restoreHz = _preRuleRefreshRateHz;
            _wasProgramRefreshRuleActive = false;
            _preRuleRefreshRateHz = null;
            _refreshRateActive = false;
            _lastRefreshRate = null;
            _lastRefreshRateSpec = null;
            _lastRefreshRateTopology = topologyKey;
            return restoreHz is > 1
                ? new RefreshRateDecision(restoreHz.Value.ToString(CultureInfo.InvariantCulture), IsProgramRule: false, IsRestore: true)
                : null;
        }

        _refreshRateActive = false;
        _lastRefreshRate = null;
        _lastRefreshRateSpec = null;
        _lastRefreshRateTopology = null;
        return null;
    }

    /// <summary>Conjunto vazio de nomes de processos já normalizados.</summary>
    public static IReadOnlySet<string> EmptyProcessSet { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Normaliza os nomes dos processos (remove espaços e ".exe") uma única vez para consultas em O(1).</summary>
    public static IReadOnlySet<string> NormalizeSet(IEnumerable<string> running)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in running)
            set.Add(Normalize(name));
        return set;
    }

    /// <summary>Decisão estruturada (modo + motivo) que as regras querem agora usando processos já normalizados por <see cref="NormalizeSet"/>.</summary>
    public static AutoModeDecision TargetDecision(AutoRules rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false,
        bool sessionLocked = false, TimeSpan? userIdleDuration = null, DateTime? localNow = null)
    {
        if (hot)
            return new AutoModeDecision(PowerService.ModeByName("Frio"), AutoModeTrigger.ThermalProtection);
        if (rules.Programs is { Count: > 0 } programs)
        {
            foreach (var rule in programs)
            {
                if (!string.IsNullOrWhiteSpace(rule.Mode)
                    && running.Contains(Normalize(rule.Process))
                    && PowerService.ModeByName(rule.Mode, customProfiles) is { } mode)
                {
                    return new AutoModeDecision(mode, AutoModeTrigger.ProcessRule, rule.Process.Trim());
                }
            }
        }
        if (sessionLocked
            && !string.IsNullOrWhiteSpace(rules.OnSessionLock)
            && PowerService.ModeByName(rules.OnSessionLock, customProfiles) is { } sessionLockMode)
        {
            return new AutoModeDecision(sessionLockMode, AutoModeTrigger.SessionLock);
        }
        if (userIdleDuration is { } idle
            && idle >= TimeSpan.FromMinutes(ClampIdleMinutes(rules.IdleMinutes))
            && !string.IsNullOrWhiteSpace(rules.OnIdle)
            && PowerService.ModeByName(rules.OnIdle, customProfiles) is { } idleMode)
        {
            return new AutoModeDecision(idleMode, AutoModeTrigger.UserIdle);
        }
        if (fullscreenApp
            && !string.IsNullOrWhiteSpace(rules.OnFullscreen)
            && PowerService.ModeByName(rules.OnFullscreen, customProfiles) is { } fullscreenMode)
        {
            return new AutoModeDecision(fullscreenMode, AutoModeTrigger.FullscreenApp);
        }
        if (hasExternalDisplay
            && !string.IsNullOrWhiteSpace(rules.OnExternalDisplay)
            && PowerService.ModeByName(rules.OnExternalDisplay, customProfiles) is { } externalDisplayMode)
        {
            return new AutoModeDecision(externalDisplayMode, AutoModeTrigger.ExternalDisplay);
        }
        if (localNow is { } now
            && IsWithinSchedule(rules, now)
            && PowerService.ModeByName(rules.OnSchedule, customProfiles) is { } scheduleMode)
        {
            return new AutoModeDecision(scheduleMode, AutoModeTrigger.ScheduledWindow);
        }
        var fallback = PowerService.ModeByName(onAc ? rules.OnAc : rules.OnBattery, customProfiles);
        return fallback is not null
            ? new AutoModeDecision(fallback, onAc ? AutoModeTrigger.AcDefault : AutoModeTrigger.BatteryDefault)
            : default;
    }

    /// <summary>O modo que as regras querem agora usando processos já normalizados por <see cref="NormalizeSet"/>.</summary>
    public static PowerMode? Target(AutoRules rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false,
        bool sessionLocked = false, TimeSpan? userIdleDuration = null, DateTime? localNow = null) =>
        TargetDecision(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay, sessionLocked, userIdleDuration, localNow).Mode;

    /// <returns>A decisão a aplicar agora usando processos já normalizados por <see cref="NormalizeSet"/>, ou <c>default</c> para não mexer.</returns>
    public AutoModeDecision DecideWithReason(AutoRules? rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false,
        bool sessionLocked = false, TimeSpan? userIdleDuration = null, DateTime? localNow = null)
    {
        if (rules is not { Enabled: true })
        {
            _active = false; // ao religar, aplica de novo o que as regras querem
            _lastDecision = default;
            return default;
        }
        return ApplyDecision(TargetDecision(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay, sessionLocked, userIdleDuration, localNow));
    }

    /// <returns>O modo a aplicar agora usando processos já normalizados por <see cref="NormalizeSet"/>, ou null para não mexer.</returns>
    public PowerMode? Decide(AutoRules? rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false,
        bool sessionLocked = false, TimeSpan? userIdleDuration = null, DateTime? localNow = null) =>
        DecideWithReason(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay, sessionLocked, userIdleDuration, localNow).Mode;

    private AutoModeDecision ApplyDecision(AutoModeDecision decision)
    {
        bool changed = !_active || decision.Mode != _last;
        _active = true;
        _last = decision.Mode;
        _lastDecision = decision;
        return changed ? decision : default;
    }

    /// <summary>Avalia se algum programa aberto solicita manter o sistema (e opcionalmente a tela) acordado.</summary>
    public static KeepAwakeDecision EvaluateKeepAwake(AutoRules? rules, IReadOnlySet<string> running)
    {
        if (rules is not { Enabled: true, Programs: { Count: > 0 } programs })
            return default;

        string? matchedProcess = null;
        bool keepScreenOn = false;
        foreach (var rule in programs)
        {
            if (!rule.KeepAwake || string.IsNullOrWhiteSpace(rule.Process))
                continue;

            if (!running.Contains(Normalize(rule.Process)))
                continue;

            matchedProcess ??= rule.Process.Trim();
            if (rule.KeepScreenOn)
                keepScreenOn = true;
        }

        return matchedProcess is not null
            ? new KeepAwakeDecision(KeepAwake: true, KeepScreenOn: keepScreenOn, ProcessName: matchedProcess)
            : default;
    }

    private static string Normalize(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}

/// <summary>Ação de transição solicitada pela coordenação entre sessões manuais e leases automáticos por processo.</summary>
internal enum BackgroundLeaseAction
{
    None,
    ActivateAutoLease,
    ReleaseAutoLease,
}

/// <summary>
/// Coordena sessões manuais de modo segundo plano e leases automáticos acionados por processos do Modo automático.
/// Uma sessão manual ativa nunca é sobrescrita nem encerrada por um lease automático.
/// </summary>
internal sealed class BackgroundLeaseCoordinator
{
    public bool IsAutoLeaseActive { get; private set; }
    public string? AutoProcessName { get; private set; }
    public bool AutoKeepScreenOn { get; private set; }

    /// <summary>Registra que o usuário iniciou ou alterou manualmente uma sessão de segundo plano.</summary>
    public void NotifyManualSessionStarted()
    {
        IsAutoLeaseActive = false;
        AutoProcessName = null;
        AutoKeepScreenOn = false;
    }

    /// <summary>Registra que o modo segundo plano foi desligado manualmente ou por expiração.</summary>
    public void NotifySessionStopped()
    {
        IsAutoLeaseActive = false;
        AutoProcessName = null;
        AutoKeepScreenOn = false;
    }

    /// <summary>Confirma a ativação do lease automático após a gravação no plano de energia ter sucesso.</summary>
    public void CommitAutoLeaseActivated(KeepAwakeDecision decision)
    {
        IsAutoLeaseActive = true;
        AutoProcessName = decision.ProcessName;
        AutoKeepScreenOn = decision.KeepScreenOn;
    }

    /// <summary>Confirma a liberação do lease automático após o desligamento do modo segundo plano ter sucesso.</summary>
    public void CommitAutoLeaseReleased()
    {
        IsAutoLeaseActive = false;
        AutoProcessName = null;
        AutoKeepScreenOn = false;
    }

    /// <summary>Avalia o estado atual de processos e indica se o lease automático deve ligar ou desligar o modo segundo plano.</summary>
    public BackgroundLeaseAction Reconcile(bool backgroundCurrentlyOn, KeepAwakeDecision decision)
    {
        if (decision.KeepAwake)
        {
            // Se já existe uma sessão manual ativa (não iniciada por lease), preserva integralmente a sessão manual.
            if (backgroundCurrentlyOn && !IsAutoLeaseActive)
                return BackgroundLeaseAction.None;

            if (!IsAutoLeaseActive || !backgroundCurrentlyOn)
                return BackgroundLeaseAction.ActivateAutoLease;

            AutoProcessName = decision.ProcessName;
            AutoKeepScreenOn = decision.KeepScreenOn;
            return BackgroundLeaseAction.None;
        }

        if (IsAutoLeaseActive)
        {
            if (backgroundCurrentlyOn)
                return BackgroundLeaseAction.ReleaseAutoLease;

            IsAutoLeaseActive = false;
            AutoProcessName = null;
            AutoKeepScreenOn = false;
            return BackgroundLeaseAction.None;
        }

        return BackgroundLeaseAction.None;
    }
}
