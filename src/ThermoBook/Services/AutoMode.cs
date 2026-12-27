namespace ThermoBook.Services;

/// <summary>Programa que, aberto, pede um modo de energia e/ou mantém o PC acordado. <paramref name="Process"/> é o nome do executável, com ou sem ".exe".</summary>
internal sealed record ProgramRule(string Process, string? Mode, bool KeepAwake = false, bool KeepScreenOn = false);

/// <summary>Resultado da avaliação de regras de manter acordado por processo aberto.</summary>
internal readonly record struct KeepAwakeDecision(bool KeepAwake, bool KeepScreenOn, string? ProcessName = null);

/// <summary>Regras do modo automático (fase 13). Nome de modo nulo ou desconhecido = sem regra para aquela condição.</summary>
/// <param name="Programs">Em ordem de prioridade: vale o primeiro programa da lista que estiver aberto.</param>
internal sealed record AutoRules(bool Enabled = false, string? OnBattery = "Economia", string? OnAc = "Equilibrado",
    List<ProgramRule>? Programs = null, string? OnFullscreen = null, string? OnExternalDisplay = null)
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
    FullscreenApp,
    ExternalDisplay,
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
        AutoModeTrigger.FullscreenApp => "tela cheia",
        AutoModeTrigger.ExternalDisplay => "monitor externo",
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
/// Decide o modo pelas regras. Prioridade: temperatura alta (Frio automático do alerta) > programa aberto > tela cheia > monitor externo > tomada/bateria.
/// Só pede troca quando o modo que as regras querem <b>muda</b>: assim uma troca manual (pelo app ou pelo Windows)
/// vale até as regras pedirem outro modo. Lógica pura; quem lê o sistema e aplica é o <c>TrayApp</c>.
/// </summary>
internal sealed class AutoMode
{
    private PowerMode? _last;
    private AutoModeDecision _lastDecision;
    private bool _active;
    private RefreshRateTarget? _lastRefreshRate;
    private string? _lastRefreshRateTopology;
    private bool _refreshRateActive;
    private int? _lastBrightness;
    private bool _lastBrightnessOnAc;
    private bool _brightnessActive;

    /// <summary>O modo que as regras querem desde a última <see cref="Decide"/>; null se desligado ou sem regra.</summary>
    public PowerMode? Wanted => _active ? _last : null;

    /// <summary>A decisão completa (modo e motivo) desde a última avaliação; vazio se desligado.</summary>
    public AutoModeDecision WantedDecision => _active ? _lastDecision : default;

    /// <summary>O alvo de taxa de atualização desde a última <see cref="DecideRefreshRate"/>; null se desligado.</summary>
    public RefreshRateTarget? WantedRefreshRate => _refreshRateActive ? _lastRefreshRate : null;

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

    /// <summary>Desativa o estado interno de taxa de atualização; ao religar, aplica de novo. Devolve true se <see cref="WantedRefreshRate"/> estava definido.</summary>
    public bool ResetRefreshRate()
    {
        bool hadWanted = WantedRefreshRate is not null;
        _refreshRateActive = false;
        _lastRefreshRateTopology = null;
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

    /// <summary>Traduz o alvo de taxa em Hz concretos para o monitor atual; devolve null se o monitor tiver apenas uma taxa.</summary>
    public static int? ResolveRefreshRate(RefreshRateTarget target, RefreshRateInfo? info)
    {
        if (info is not { CanToggle: true } rates) return null;
        return target == RefreshRateTarget.High ? rates.HighHz : rates.LowHz;
    }

    /// <returns>O alvo de taxa de atualização a aplicar agora, ou null se desligado ou sem mudança na fonte de energia nem na topologia do monitor principal.</returns>
    public RefreshRateTarget? DecideRefreshRate(bool enabled, bool onAc, string? topologyKey = null)
    {
        if (!enabled)
        {
            _refreshRateActive = false; // ao religar, aplica de novo o alvo da fonte de energia atual
            _lastRefreshRateTopology = null;
            return null;
        }
        var target = RefreshRateForPower(onAc);
        bool topologyChanged = !string.Equals(topologyKey, _lastRefreshRateTopology, StringComparison.OrdinalIgnoreCase);
        bool changed = !_refreshRateActive || target != _lastRefreshRate || topologyChanged;
        _refreshRateActive = true;
        _lastRefreshRate = target;
        _lastRefreshRateTopology = topologyKey;
        return changed ? target : null;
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
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false)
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
        var fallback = PowerService.ModeByName(onAc ? rules.OnAc : rules.OnBattery, customProfiles);
        return fallback is not null
            ? new AutoModeDecision(fallback, onAc ? AutoModeTrigger.AcDefault : AutoModeTrigger.BatteryDefault)
            : default;
    }

    /// <summary>O modo que as regras querem agora usando processos já normalizados por <see cref="NormalizeSet"/>.</summary>
    public static PowerMode? Target(AutoRules rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false) =>
        TargetDecision(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay).Mode;

    /// <returns>A decisão a aplicar agora usando processos já normalizados por <see cref="NormalizeSet"/>, ou <c>default</c> para não mexer.</returns>
    public AutoModeDecision DecideWithReason(AutoRules? rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false)
    {
        if (rules is not { Enabled: true })
        {
            _active = false; // ao religar, aplica de novo o que as regras querem
            _lastDecision = default;
            return default;
        }
        return ApplyDecision(TargetDecision(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay));
    }

    /// <returns>O modo a aplicar agora usando processos já normalizados por <see cref="NormalizeSet"/>, ou null para não mexer.</returns>
    public PowerMode? Decide(AutoRules? rules, bool onAc, bool hot, IReadOnlySet<string> running,
        IEnumerable<CustomPowerProfile>? customProfiles = null, bool fullscreenApp = false, bool hasExternalDisplay = false) =>
        DecideWithReason(rules, onAc, hot, running, customProfiles, fullscreenApp, hasExternalDisplay).Mode;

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
