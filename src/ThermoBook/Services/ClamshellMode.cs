namespace ThermoBook.Services;

/// <summary>Transição de estado do modo tampa fechada automático após uma conciliação.</summary>
internal enum ClamshellTransition
{
    None,
    Activated,
    Deactivated,
}

/// <summary>Resultado de uma conciliação do modo tampa fechada automático.</summary>
internal readonly record struct ClamshellResult(Settings Settings, ClamshellTransition Transition);

/// <summary>Resumo em tempo real exibido na aba Configurações e no menu da bandeja.</summary>
internal readonly record struct ClamshellStatus(bool Enabled, bool OnAc, bool HasExternalDisplay, bool Active);

/// <summary>
/// Controlador puro do modo tampa fechada automático (clamshell):
/// quando há monitor externo ativo e o notebook está na tomada (AC), guarda a ação AC original da tampa
/// em <see cref="Settings.ClamshellPlans"/> (separado de <see cref="Settings.BackgroundPlans"/>) e grava 0 (não fazer nada) apenas em AC.
/// Ao desconectar o monitor/tomada, trocar o plano de energia, desligar a opção ou sair do app, restaura o valor salvo.
/// </summary>
internal static class ClamshellMode
{
    public const uint LidActionDoNothing = 0;

    public delegate uint? ReadAcFn(Guid plan, Guid sub, Guid setting);
    public delegate bool WriteAcFn(Guid plan, Guid sub, Guid setting, uint ac);

    /// <summary>Indica se o modo tampa fechada automático tem algum plano atualmente sobrescrito.</summary>
    public static bool IsActive(Settings s) => s.ClamshellPlans is { Count: > 0 };

    /// <summary>Condição para ativação: recurso ligado, conectado à tomada (AC) e monitor externo ativo.</summary>
    public static bool ShouldActivate(bool autoClamshell, bool onAc, bool hasExternalDisplay) =>
        autoClamshell && onAc && hasExternalDisplay;

    /// <summary>
    /// Concilia o estado atual com a condição desejada (dock/undock, troca de plano, ligar/desligar ou retomada).
    /// </summary>
    /// <param name="reapply">Quando true, garante que o valor 0 em AC está aplicado no plano ativo mesmo se o snapshot já existia (ex.: startup ou após encerrar o modo segundo plano).</param>
    public static ClamshellResult Reconcile(
        Settings s,
        bool onAc,
        bool hasExternalDisplay,
        Guid activePlan,
        ReadAcFn readAc,
        WriteAcFn writeAc,
        Action<Settings> save,
        Action? commit = null,
        bool reapply = false)
    {
        bool shouldBeActive = ShouldActivate(s.AutoClamshell, onAc, hasExternalDisplay);
        bool wasActive = IsActive(s);

        if (shouldBeActive)
            return Activate(s, activePlan, readAc, writeAc, save, commit, reapply);

        if (wasActive)
            return Deactivate(s, writeAc, save, commit);

        return new ClamshellResult(s, ClamshellTransition.None);
    }

    /// <summary>
    /// Ativa o modo tampa fechada no plano ativo (apenas AC).
    /// Se houver snapshots de outros planos (troca de plano com o notebook docado), restaura os planos antigos antes de aplicar o novo.
    /// </summary>
    public static ClamshellResult Activate(
        Settings s,
        Guid activePlan,
        ReadAcFn readAc,
        WriteAcFn writeAc,
        Action<Settings> save,
        Action? commit = null,
        bool reapply = false)
    {
        bool wasActive = IsActive(s);
        string activeKey = activePlan.ToString();
        var existing = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (s.ClamshellPlans is not null)
        {
            foreach (var (key, originalAc) in s.ClamshellPlans)
                existing.TryAdd(key, originalAc);
        }

        // Se já está ativo exatamente neste plano e não há outros planos pendentes:
        if (existing.Count == 1 && existing.ContainsKey(activeKey))
        {
            if (reapply)
            {
                if (readAc(activePlan, PowerService.SubButtons, PowerService.LidAction) != LidActionDoNothing)
                {
                    if (writeAc(activePlan, PowerService.SubButtons, PowerService.LidAction, LidActionDoNothing))
                        commit?.Invoke();
                }
            }
            return new ClamshellResult(s, ClamshellTransition.None);
        }

        var previous = s;
        var nextPlans = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

        // Restaura planos antigos caso o usuário tenha trocado de plano de energia enquanto docado.
        var restoredOtherPlans = new List<(string Key, Guid Plan, uint OriginalAc)>();
        foreach (var (key, originalAc) in existing)
        {
            if (string.Equals(key, activeKey, StringComparison.OrdinalIgnoreCase))
            {
                nextPlans[activeKey] = originalAc;
                continue;
            }
            if (Guid.TryParse(key, out var otherPlan) && !IsLidOwnedByBackground(s, key))
            {
                if (writeAc(otherPlan, PowerService.SubButtons, PowerService.LidAction, originalAc))
                    restoredOtherPlans.Add((key, otherPlan, originalAc));
                else
                    nextPlans[key] = originalAc;
            }
        }
        bool restoredOtherPlan = restoredOtherPlans.Count > 0;

        bool capturedNewPlan = !nextPlans.ContainsKey(activeKey);
        uint originalActiveAc;
        if (capturedNewPlan)
        {
            uint? resolvedOriginal = ResolveOriginalAcLid(s, activePlan, activeKey, readAc);
            if (resolvedOriginal is not { } original)
            {
                // Hardware/plano sem configuração de tampa: limpa apenas os planos antigos restaurados e mantém os pendentes.
                if (wasActive || restoredOtherPlan)
                {
                    if (restoredOtherPlan) commit?.Invoke();
                    Dictionary<string, uint>? remainingPlans = nextPlans.Count > 0 ? nextPlans : null;
                    if (remainingPlans is not null && AreSamePlans(s.ClamshellPlans, remainingPlans))
                        return new ClamshellResult(s, ClamshellTransition.None);

                    var cleaned = s with { ClamshellPlans = remainingPlans };
                    save(cleaned);
                    return new ClamshellResult(
                        cleaned,
                        wasActive && remainingPlans is null ? ClamshellTransition.Deactivated : ClamshellTransition.None);
                }
                return new ClamshellResult(s, ClamshellTransition.None);
            }
            originalActiveAc = original;
            nextPlans[activeKey] = originalActiveAc;
        }
        else
        {
            originalActiveAc = nextPlans[activeKey];
        }

        // Salva o snapshot ANTES de gravar no plano para garantir recuperação segura em caso de queda.
        var updated = s with { ClamshellPlans = nextPlans };
        bool savedUpdated = false;
        bool wroteActive = false;
        try
        {
            save(updated);
            savedUpdated = true;

            wroteActive = writeAc(activePlan, PowerService.SubButtons, PowerService.LidAction, LidActionDoNothing);
            if (!wroteActive)
            {
                if (restoredOtherPlan) commit?.Invoke();
                var fallbackPlans = new Dictionary<string, uint>(nextPlans, StringComparer.OrdinalIgnoreCase);
                if (capturedNewPlan)
                    fallbackPlans.Remove(activeKey);
                Dictionary<string, uint>? remainingPlans = fallbackPlans.Count > 0 ? fallbackPlans : null;
                var fallback = previous with { ClamshellPlans = remainingPlans };
                save(fallback);
                return new ClamshellResult(
                    fallback,
                    wasActive && remainingPlans is null ? ClamshellTransition.Deactivated : ClamshellTransition.None);
            }
            commit?.Invoke();
        }
        catch
        {
            bool activeStillOverridden = false;
            if (wroteActive && capturedNewPlan && !IsLidOwnedByBackground(previous, activeKey))
            {
                try
                {
                    if (!writeAc(activePlan, PowerService.SubButtons, PowerService.LidAction, originalActiveAc))
                        activeStillOverridden = true;
                }
                catch
                {
                    activeStillOverridden = true;
                }
            }

            var failedOtherRollbacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, otherPlan, _) in restoredOtherPlans)
            {
                try
                {
                    if (!writeAc(otherPlan, PowerService.SubButtons, PowerService.LidAction, LidActionDoNothing))
                        failedOtherRollbacks.Add(key);
                }
                catch
                {
                    failedOtherRollbacks.Add(key);
                }
            }

            if (!activeStillOverridden && failedOtherRollbacks.Count == 0)
            {
                if (savedUpdated)
                {
                    try { save(previous); }
                    catch { }
                }
            }
            else
            {
                var remainingPlans = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, originalAc) in existing)
                {
                    if (!failedOtherRollbacks.Contains(key))
                        remainingPlans[key] = originalAc;
                }
                if (activeStillOverridden)
                    remainingPlans[activeKey] = originalActiveAc;

                var remaining = previous with { ClamshellPlans = remainingPlans.Count > 0 ? remainingPlans : null };
                try { save(remaining); }
                catch { }
            }
            throw;
        }

        return new ClamshellResult(updated, wasActive ? ClamshellTransition.None : ClamshellTransition.Activated);
    }

    /// <summary>
    /// Desativa o modo tampa fechada: restaura o valor AC salvo dos planos em <see cref="Settings.ClamshellPlans"/>
    /// que não estejam sob controle de <see cref="Settings.BackgroundPlans"/>, aplica o plano se houve escrita
    /// e só então limpa o snapshot (mantendo <see cref="Settings.BackgroundPlans"/> intacto).
    /// </summary>
    public static ClamshellResult Deactivate(
        Settings s,
        WriteAcFn writeAc,
        Action<Settings> save,
        Action? commit = null)
    {
        if (!IsActive(s))
            return new ClamshellResult(s, ClamshellTransition.None);

        bool wroteAny = false;
        var remainingPlans = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, originalAc) in s.ClamshellPlans!)
        {
            if (!Guid.TryParse(key, out var plan)) continue;
            if (IsLidOwnedByBackground(s, key)) continue;
            if (writeAc(plan, PowerService.SubButtons, PowerService.LidAction, originalAc))
                wroteAny = true;
            else
                remainingPlans.TryAdd(key, originalAc);
        }
        if (wroteAny)
            commit?.Invoke();

        Dictionary<string, uint>? nextPlans = remainingPlans.Count > 0 ? remainingPlans : null;
        if (nextPlans is not null && AreSamePlans(s.ClamshellPlans, nextPlans))
            return new ClamshellResult(s, ClamshellTransition.None);

        var updated = s with { ClamshellPlans = nextPlans };
        save(updated);
        return new ClamshellResult(
            updated,
            nextPlans is null ? ClamshellTransition.Deactivated : ClamshellTransition.None);
    }

    /// <summary>Formata a nota de status em tempo real para a aba Configurações.</summary>
    public static string FormatStatus(ClamshellStatus status)
    {
        string displayText = status.HasExternalDisplay ? "conectado" : "não detectado";
        string powerText = status.OnAc ? "tomada" : "bateria";

        if (status.Active)
            return "Ativo agora · Monitor externo conectado · Na tomada (fechar a tampa não suspende).";
        if (status.Enabled)
            return $"Aguardando · Monitor externo: {displayText} · Energia: {powerText}. Só altera a ação da tampa na tomada.";
        return $"Desativado · Monitor externo: {displayText} · Energia: {powerText}. Quando ligado, evita suspender ao fechar a tampa na tomada com monitor externo.";
    }

    /// <summary>
    /// Se o modo segundo plano manual já estiver ativo neste plano, usa o valor AC original guardado lá
    /// para não capturar 0 como se fosse a preferência do usuário.
    /// </summary>
    private static uint? ResolveOriginalAcLid(Settings s, Guid plan, string planKey, ReadAcFn readAc) =>
        TryGetBackgroundLid(s, planKey, out var pair)
            ? pair.Ac
            : readAc(plan, PowerService.SubButtons, PowerService.LidAction);

    private static bool IsLidOwnedByBackground(Settings s, string planKey) =>
        TryGetBackgroundLid(s, planKey, out _);

    private static bool TryGetBackgroundLid(Settings s, string planKey, out PairValue pair)
    {
        if (s.BackgroundPlans is not null)
        {
            foreach (var (bgKey, snap) in s.BackgroundPlans)
            {
                if (string.Equals(bgKey, planKey, StringComparison.OrdinalIgnoreCase)
                    && snap.TryGetValue("lid", out var found))
                {
                    pair = found;
                    return true;
                }
            }
        }
        pair = default!;
        return false;
    }

    private static bool AreSamePlans(Dictionary<string, uint>? current, Dictionary<string, uint> next)
    {
        if (current is null || current.Count != next.Count)
            return false;

        foreach (var (key, value) in current)
        {
            if (!next.TryGetValue(key, out uint nextValue) || nextValue != value)
                return false;
        }
        return true;
    }
}
