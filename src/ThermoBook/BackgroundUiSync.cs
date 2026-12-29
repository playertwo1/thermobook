using ThermoBook.Services;

namespace ThermoBook;

/// <summary>Estilo de texto do botão de modo segundo plano (uma linha no painel principal, duas linhas no painel rápido).</summary>
internal enum BackgroundUiLayoutStyle
{
    SingleLine,
    CompactTwoLine,
}

/// <summary>Estado normalizado do modo segundo plano compartilhado entre o painel principal e o painel rápido.</summary>
internal readonly record struct BackgroundUiState(
    bool IsActive,
    DateTime? UntilUtc,
    bool KeepScreenOn,
    bool IsAutoLease,
    string? AutoProcessName)
{
    /// <summary>Normaliza os cinco campos garantindo consistência entre estado ativo, prazo e lease automático.</summary>
    public static BackgroundUiState Normalize(
        bool isActive,
        DateTime? untilUtc,
        bool keepScreenOn,
        bool isAutoLease,
        string? autoProcessName)
    {
        bool normalizedAutoLease = isActive && isAutoLease;
        return new BackgroundUiState(
            IsActive: isActive,
            UntilUtc: isActive ? untilUtc : null,
            KeepScreenOn: keepScreenOn,
            IsAutoLease: normalizedAutoLease,
            AutoProcessName: normalizedAutoLease ? autoProcessName : null);
    }
}

/// <summary>
/// Controlador compartilhado que sincroniza texto, destaque, selo opcional, tooltip com throttling,
/// acessibilidade e menu de contexto do modo segundo plano entre <see cref="MainForm"/> e <see cref="QuickPanel"/>.
/// </summary>
internal sealed class BackgroundUiSync
{
    private readonly Button _button;
    private readonly ToolTip _toolTip;
    private readonly BackgroundUiLayoutStyle _layoutStyle;
    private readonly BackgroundMenuItems? _menuItems;
    private readonly Label? _badge;
    private readonly bool _dynamicToolTipEnabled;
    private BackgroundUiState _state;
    private string? _lastToolTip;
    private string? _toggleShortcut;

    public BackgroundUiSync(
        Button button,
        ToolTip toolTip,
        BackgroundUiLayoutStyle layoutStyle,
        BackgroundMenuItems? menuItems = null,
        Label? badge = null,
        bool dynamicToolTipEnabled = true)
    {
        _button = button;
        _toolTip = toolTip;
        _layoutStyle = layoutStyle;
        _menuItems = menuItems;
        _badge = badge;
        _dynamicToolTipEnabled = dynamicToolTipEnabled;
    }

    public BackgroundUiState State => _state;

    public int ToolTipUpdateCount { get; private set; }

    /// <summary>Indica se o texto do tooltip mudou em relação ao último valor aplicado.</summary>
    internal static bool ShouldUpdateToolTip(ref string? appliedTip, string? nextTip)
    {
        if (string.Equals(appliedTip, nextTip, StringComparison.Ordinal)) return false;
        appliedTip = nextTip;
        return true;
    }

    /// <summary>Formata o texto do botão de segundo plano conforme o estilo de layout da superfície.</summary>
    internal static string FormatButtonText(
        BackgroundUiLayoutStyle style,
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false)
    {
        if (style == BackgroundUiLayoutStyle.CompactTwoLine)
        {
            if (!background) return "Segundo\nplano desligado";
            string suffix = keepScreenOn ? " · tela" : "";
            if (backgroundUntilUtc is not { } until)
                return isAutoProcessLease ? $"Segundo plano\nautomático{suffix}" : $"Segundo\nplano ligado{suffix}";
            var rem = BackgroundMode.Remaining(until, nowUtc) ?? TimeSpan.Zero;
            return $"Segundo plano\n{BackgroundMode.FormatRemaining(rem)}{suffix}";
        }

        if (!background) return "Modo segundo plano";
        string singleSuffix = keepScreenOn ? " · tela ligada" : "";
        if (backgroundUntilUtc is not { } singleUntil)
            return isAutoProcessLease ? $"Modo segundo plano: automático{singleSuffix}" : $"Modo segundo plano: ligado{singleSuffix}";
        var singleRem = BackgroundMode.Remaining(singleUntil, nowUtc) ?? TimeSpan.Zero;
        return $"Modo segundo plano: {BackgroundMode.FormatRemaining(singleRem)}{singleSuffix}";
    }

    /// <summary>Formata o selo de estado do modo segundo plano na barra de status do painel principal.</summary>
    internal static string FormatBadgeText(
        bool background,
        DateTime? backgroundUntilUtc,
        DateTime? nowUtc = null,
        bool keepScreenOn = false,
        bool isAutoProcessLease = false,
        string? autoProcessName = null)
    {
        if (!background) return "";
        string screenSuffix = keepScreenOn ? " · tela ligada" : "";
        if (backgroundUntilUtc is not { } until)
        {
            if (isAutoProcessLease)
            {
                string proc = string.IsNullOrWhiteSpace(autoProcessName) ? "automático" : $"automático ({autoProcessName})";
                return $"Segundo plano · {proc}{screenSuffix}";
            }
            return $"Segundo plano ativo{screenSuffix}";
        }
        var rem = BackgroundMode.Remaining(until, nowUtc) ?? TimeSpan.Zero;
        return $"Segundo plano · {BackgroundMode.FormatRemaining(rem)}{screenSuffix}";
    }

    /// <summary>Aplica um novo estado normalizado aos controles vinculados.</summary>
    public void Apply(BackgroundUiState state, DateTime? nowUtc = null)
    {
        _state = BackgroundUiState.Normalize(state.IsActive, state.UntilUtc, state.KeepScreenOn, state.IsAutoLease, state.AutoProcessName);
        _button.Text = FormatButtonText(_layoutStyle, _state.IsActive, _state.UntilUtc, nowUtc, _state.KeepScreenOn, _state.IsAutoLease);
        Theme.Highlight(_button, _state.IsActive);
        SyncMenu(nowUtc);
        UpdateToolTip(nowUtc);

        if (_badge is not null)
        {
            string badgeText = FormatBadgeText(_state.IsActive, _state.UntilUtc, nowUtc, _state.KeepScreenOn, _state.IsAutoLease, _state.AutoProcessName);
            _badge.Visible = _state.IsActive;
            if (_state.IsActive)
            {
                _badge.Text = badgeText;
                _badge.AccessibleName = badgeText;
            }
        }
    }

    /// <summary>Atualiza apenas a contagem regressiva ativa sem mexer em outros controles.</summary>
    public void RefreshCountdown(DateTime? nowUtc = null)
    {
        if (!_state.IsActive || _state.UntilUtc is null) return;

        string nextButton = FormatButtonText(_layoutStyle, true, _state.UntilUtc, nowUtc, _state.KeepScreenOn, _state.IsAutoLease);
        if (!string.Equals(_button.Text, nextButton, StringComparison.Ordinal))
        {
            _button.Text = nextButton;
            Theme.Highlight(_button, true);
        }

        if (_badge is not null)
        {
            string nextBadge = FormatBadgeText(true, _state.UntilUtc, nowUtc, _state.KeepScreenOn, _state.IsAutoLease, _state.AutoProcessName);
            if (!string.Equals(_badge.Text, nextBadge, StringComparison.Ordinal))
            {
                _badge.Text = nextBadge;
                _badge.AccessibleName = nextBadge;
            }
        }

        UpdateToolTip(nowUtc);
        SyncMenu(nowUtc);
    }

    /// <summary>Sincroniza os itens do menu de contexto de segundo plano com o estado atual.</summary>
    public void SyncMenu(DateTime? nowUtc = null) =>
        _menuItems?.Sync(
            _state.IsActive,
            _state.UntilUtc,
            nowUtc,
            keepScreenOn: _state.KeepScreenOn,
            isAutoProcessLease: _state.IsAutoLease,
            autoProcessName: _state.AutoProcessName);

    /// <summary>Atualiza a dica de atalho global do modo segundo plano exibida no tooltip dinâmico.</summary>
    public void SetToggleShortcut(string? shortcut)
    {
        string? normalized = HotkeyHintSet.Normalize(shortcut);
        if (string.Equals(_toggleShortcut, normalized, StringComparison.Ordinal)) return;
        _toggleShortcut = normalized;
        if (_dynamicToolTipEnabled)
            UpdateToolTip();
    }

    /// <summary>Atualiza o tooltip dinâmico e a descrição acessível com throttling para evitar piscadas.</summary>
    public void UpdateToolTip(DateTime? nowUtc = null)
    {
        if (!_dynamicToolTipEnabled) return;
        string tip = BackgroundMode.FormatToolTip(
            _state.IsActive,
            _state.UntilUtc,
            nowUtc,
            keepScreenOn: _state.KeepScreenOn,
            isAutoProcessLease: _state.IsAutoLease,
            autoProcessName: _state.AutoProcessName);
        if (_toggleShortcut is not null)
            tip = $"{tip}\nAtalho: {_toggleShortcut}.";
        if (!ShouldUpdateToolTip(ref _lastToolTip, tip)) return;
        _toolTip.SetToolTip(_button, tip);
        _button.AccessibleDescription = tip.Replace('\n', ' ');
        ToolTipUpdateCount++;
    }
}
